using CareConnect.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

namespace CareConnect.Controllers
{
    // ─────────────────────────────────────────────────────────────────────────
    //  ApiAuthController
    //
    //  Issues JWT Bearer tokens for API consumers (EHR systems, third-party
    //  integrations, SMART on FHIR clients).
    //
    //  POST /api/auth/token
    //    Body: { "email": "...", "password": "..." }
    //    Returns: { "token": "...", "expiresAt": "..." }
    //
    //  The returned Bearer token is used as:
    //    Authorization: Bearer <token>
    //  on API endpoints decorated with [Authorize(Policy = "ApiBearer")].
    //
    //  Token lifespan: 60 minutes (configurable via Jwt:ExpiryMinutes in appsettings).
    // ─────────────────────────────────────────────────────────────────────────

    [ApiController]
    [Route("api/auth")]
    [AllowAnonymous]
    public class ApiAuthController : ControllerBase
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IConfiguration              _config;
        private readonly ILogger<ApiAuthController>  _log;

        public ApiAuthController(
            UserManager<ApplicationUser> userManager,
            IConfiguration              config,
            ILogger<ApiAuthController>  log)
        {
            _userManager = userManager;
            _config      = config;
            _log         = log;
        }

        /// <summary>
        /// Issue a JWT Bearer token.
        /// POST /api/auth/token
        /// </summary>
        [HttpPost("token")]
        public async Task<IActionResult> Token([FromBody] ApiTokenRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
                return BadRequest(new { error = "Email and password are required." });

            var jwtKey = _config["Jwt:Key"];
            if (string.IsNullOrWhiteSpace(jwtKey))
                return StatusCode(503, new { error = "JWT authentication is not configured on this server." });

            // Validate credentials using ASP.NET Core Identity
            var user = await _userManager.FindByEmailAsync(request.Email);
            if (user == null || !await _userManager.CheckPasswordAsync(user, request.Password))
            {
                _log.LogWarning("ApiAuth: failed token request for {Email} from {IP}.",
                    request.Email, HttpContext.Connection.RemoteIpAddress);
                return Unauthorized(new { error = "Invalid credentials." });
            }

            // Check lockout
            if (await _userManager.IsLockedOutAsync(user))
                return Unauthorized(new { error = "Account is locked. Try again later." });

            var roles = await _userManager.GetRolesAsync(user);

            var expiryMinutes = _config.GetValue<int>("Jwt:ExpiryMinutes", 60);
            var expiresAt     = DateTime.UtcNow.AddMinutes(expiryMinutes);

            var claims = new List<Claim>
            {
                new(JwtRegisteredClaimNames.Sub,   user.Id),
                new(JwtRegisteredClaimNames.Email, user.Email ?? ""),
                new(JwtRegisteredClaimNames.Jti,   Guid.NewGuid().ToString()),
                new(JwtRegisteredClaimNames.Iat,   DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
                    ClaimValueTypes.Integer64),
            };
            foreach (var role in roles)
                claims.Add(new Claim(ClaimTypes.Role, role));

            var key   = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));
            var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

            var token = new JwtSecurityToken(
                issuer:             _config["Jwt:Issuer"]   ?? "CareConnect",
                audience:           _config["Jwt:Audience"] ?? "CareConnectApi",
                claims:             claims,
                notBefore:          DateTime.UtcNow,
                expires:            expiresAt,
                signingCredentials: creds);

            var tokenString = new JwtSecurityTokenHandler().WriteToken(token);

            _log.LogInformation("ApiAuth: token issued for {Email}, expires {ExpiresAt}.",
                user.Email, expiresAt);

            return Ok(new ApiTokenResponse
            {
                Token     = tokenString,
                ExpiresAt = expiresAt,
                TokenType = "Bearer",
                Roles     = roles.ToArray()
            });
        }
    }

    // ── DTOs ──────────────────────────────────────────────────────────────────

    public class ApiTokenRequest
    {
        public string Email    { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
    }

    public class ApiTokenResponse
    {
        public string   Token     { get; set; } = string.Empty;
        public string   TokenType { get; set; } = "Bearer";
        public DateTime ExpiresAt { get; set; }
        public string[] Roles     { get; set; } = Array.Empty<string>();
    }
}
