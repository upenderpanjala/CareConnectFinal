using CareConnect.Data;
using CareConnect.Models;
using CareConnect.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.Text;

// ── Crash diagnostics ─────────────────────────────────────────────────────────
AppDomain.CurrentDomain.UnhandledException += (_, e) =>
{
    var ex = e.ExceptionObject as Exception;
    Console.Error.WriteLine($"[FATAL] Unhandled exception: {ex}");
    try
    {
        File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "crash.log"),
            $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] FATAL:\r\n{ex}\r\n\r\n");
    }
    catch { }
};

var builder = WebApplication.CreateBuilder(args);

// ── PHI-scrubbing log filter (HIPAA) ──────────────────────────────────────────
// Masks SSNs, patient names, DOBs, MRNs, emails and phone numbers in ALL log
// output before they reach any log sink (console, file, Application Insights).
// Enable/disable via "PhiMasking:Enabled" (default: true).
if (builder.Configuration.GetValue<bool>("PhiMasking:Enabled", true))
{
    builder.Logging.AddPhiMasking();
}

// ── Database ──────────────────────────────────────────────────────────────────
var connStr = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connStr))
    throw new InvalidOperationException(
        "CareConnect startup error: 'DefaultConnection' is missing from appsettings.json. " +
        "Copy appsettings.Template.json to appsettings.json and fill in your SQL Server details.");

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(
        connStr,
        sql => sql.MigrationsAssembly("CareConnect")));

// ── Identity ──────────────────────────────────────────────────────────────────
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    options.Password.RequireDigit           = true;
    // USR-02: PHI system — require 12+ character passwords
    options.Password.RequiredLength         = 12;
    options.Password.RequireNonAlphanumeric = true;  // R6: enforce complexity
    options.Password.RequireUppercase       = true;
    options.SignIn.RequireConfirmedAccount  = false;
    // TST-01: Account lockout — 5 wrong passwords triggers a 15-min lockout.
    // lockoutOnFailure: true is set in AccountController.Login.
    options.Lockout.DefaultLockoutTimeSpan  = TimeSpan.FromMinutes(15);
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.AllowedForNewUsers      = true; // explicit: lockout applies to all users
    options.User.RequireUniqueEmail         = true;
})
.AddEntityFrameworkStores<AppDbContext>()
.AddDefaultTokenProviders();

// ── Cookie configuration ──────────────────────────────────────────────────────
builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath         = "/Account/Login";
    options.LogoutPath        = "/Account/Logout";
    options.AccessDeniedPath  = "/Account/AccessDenied";
    options.ExpireTimeSpan    = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;
    options.Cookie.HttpOnly   = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
});

// ── Application services ──────────────────────────────────────────────────────
builder.Services.AddScoped<IHL7ParserService,   HL7ParserService>();
builder.Services.AddScoped<IFhirMapperService,  FhirMapperService>();
builder.Services.AddScoped<IMessageLogService,  MessageLogService>();
builder.Services.AddScoped<IAuditService,       AuditService>();
builder.Services.AddScoped<ClientMappingResolver>();
builder.Services.AddScoped<ChannelRuntimeManager>();
builder.Services.AddScoped<AuditLoggingService>();
builder.Services.AddScoped<RealTimeTransformationEngine>();
builder.Services.AddScoped<MessageJobRunner>();

// Issue-9: Register IHttpClientFactory — reuses connections across messages instead of
// creating/disposing an HttpClient per message (which exhausts sockets under load).
builder.Services.AddHttpClient("CareConnectOutbound", client => {
    client.Timeout = TimeSpan.FromSeconds(30);
})
.SetHandlerLifetime(TimeSpan.FromMinutes(5))  // recycle every 5 min to pick up DNS changes
.ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler {
    AllowAutoRedirect = false
});

// ── InboundStorage options (file-drop fallback for HttpPost channels) ────────
builder.Services.Configure<CareConnect.Models.InboundStorageOptions>(
    builder.Configuration.GetSection("InboundStorage"));

// ── Transport workers ──────────────────────────────────────────────────────
// FolderTransportWorker: polls InboundFolderPath on channels whose
// SourceProtocol == FolderWatch.  Switch a channel to MLLP + port to go live.
// Data Protection encrypts saved secrets (job and channel passwords) and sign-in cookies.
// Single server: nothing to configure. Two or more servers: point every server at the same shared folder
// (DataProtection:KeyPath) and give them the same DataProtection:ApplicationName, or a secret saved on one
// server cannot be read on the other. Only set these on a fresh install, or re-enter the saved secrets afterwards.
var dpBuilder = builder.Services.AddDataProtection();
var dpKeyPath = builder.Configuration["DataProtection:KeyPath"];
var dpAppName = builder.Configuration["DataProtection:ApplicationName"];
if (!string.IsNullOrWhiteSpace(dpAppName)) dpBuilder.SetApplicationName(dpAppName.Trim());
if (!string.IsNullOrWhiteSpace(dpKeyPath)) dpBuilder.PersistKeysToFileSystem(new DirectoryInfo(dpKeyPath.Trim()));

// Health checks for load balancers and monitors: /health/live (process is up), /health/ready (database reachable).
builder.Services.AddHealthChecks()
    .AddCheck<CareConnect.Services.DatabaseHealthCheck>("database", tags: new[] { "ready" });
builder.Services.AddSingleton<SecretProtector>();   // encrypts SFTP / certificate passwords at rest
builder.Services.AddHostedService<FolderTransportWorker>();
// InboundHttpWorker: DEF-20 — listens on the SourcePort of every Active
// channel whose SourceProtocol == HttpPost, transforms inbound messages,
// returns ACK to sender.
builder.Services.AddHostedService<InboundHttpWorker>();
builder.Services.AddHostedService<HttpPollTransportWorker>();
// MllpInboundWorker: TCP socket listener for MLLP channels (SourceProtocol == MLLP).
// Implements MLLP framing (0x0B start-block, 0x1C 0x0D end-block) for direct
// EHR integration (Epic Bridges, Cerner, Meditech, etc. on port 2575 by default).
builder.Services.AddHostedService<MllpInboundWorker>();
// SftpTransportWorker: polls SFTP servers for inbound files on channels whose
// SourceProtocol == Sftp.  Uses the SSH.NET NuGet package (Renci.SshNet).
builder.Services.AddHostedService<SftpTransportWorker>();
// MessageRetryWorker: polls every 10 s for Failed MessageLog rows, re-attempts
// outbound delivery with per-channel backoff, moves to DeadLetter after MaxRetries.
builder.Services.AddHostedService<MessageRetryWorker>();
builder.Services.AddHostedService<MessageJobWorker>();
// LocalEchoServer: lightweight HTTP echo listener on localhost:5999 for local testing.
// Point a channel's Delivery URL to http://localhost:5999/echo during demos/dev.
// Enabled by default in Development/QA; disable via LocalEcho:Enabled=false in appsettings.
builder.Services.AddHostedService<LocalEchoServer>();

builder.Services.AddHttpContextAccessor();

// ── JWT / Bearer token authentication (for API clients & SMART on FHIR) ──────
// API consumers (EHR systems, mobile apps, third-party integrations) authenticate
// with a Bearer token.  The UI uses cookie auth (Identity).
// Configure Jwt:Key, Jwt:Issuer, Jwt:Audience in appsettings.json.
// Generate a key with:  openssl rand -base64 64
var jwtKey     = builder.Configuration["Jwt:Key"];
var jwtIssuer  = builder.Configuration["Jwt:Issuer"]   ?? "CareConnect";
var jwtAudience = builder.Configuration["Jwt:Audience"] ?? "CareConnectApi";

if (!string.IsNullOrWhiteSpace(jwtKey))
{
    // No default-scheme override here: AddIdentity above already makes the Identity
    // cookie ("Identity.Application") the default for browser/MVC flows. API
    // controllers opt in with [Authorize(Policy = "ApiBearer")] or
    // [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)].
    builder.Services.AddAuthentication()
    .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
    {
        options.RequireHttpsMetadata      = !builder.Environment.IsDevelopment();
        options.SaveToken                 = true;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer           = true,
            ValidateAudience         = true,
            ValidateLifetime         = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer              = jwtIssuer,
            ValidAudience            = jwtAudience,
            IssuerSigningKey         = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            ClockSkew                = TimeSpan.FromMinutes(1)
        };
    });
}

// TST-02/TST-03: Require authentication by default on every endpoint.
// Individual actions use [AllowAnonymous] only where explicitly intended (e.g. Login).
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
    // API policy — used by [Authorize(Policy = "ApiBearer")] on REST API controllers
    options.AddPolicy("ApiBearer", policy =>
        policy.AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
              .RequireAuthenticatedUser());
});

builder.Services.AddControllersWithViews();

// SEC-02: Configure HSTS for all environments (not just production).
// MaxAge = 1 year; includeSubDomains and preload ready for HSTS preload list submission.
// On first deployment, start with a short MaxAge (e.g. 300s) and ramp up after confirming TLS works.
builder.Services.AddHsts(options =>
{
    options.MaxAge            = TimeSpan.FromDays(365);
    options.IncludeSubDomains = true;
    options.Preload           = true;
});

// SEC-03: Remove the Server response header to avoid leaking ASP.NET/Kestrel version info.
builder.WebHost.ConfigureKestrel(k => k.AddServerHeader = false);

// Live Test module removed — TestTransactionStore and SignalR hub no longer registered.

var app = builder.Build();

// ── Seed database ─────────────────────────────────────────────────────────────
using (var scope = app.Services.CreateScope())
    await DbSeeder.SeedAsync(scope.ServiceProvider);

// ── Middleware pipeline ───────────────────────────────────────────────────────
// SEC-02: UseHsts on all environments — HSTS should apply on staging/prod.
// In development the browser typically skips it for localhost anyway.
app.UseExceptionHandler("/Home/Error");
app.UseHsts();

// Issue-10: Security headers on every response
app.Use(async (ctx, next) =>
{
    // HIPAA: prevent PHI/HL7 data from being stored in browser or proxy caches
    ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate, private";
    ctx.Response.Headers["Pragma"]        = "no-cache";
    ctx.Response.Headers["Expires"]       = "0";

    ctx.Response.Headers["X-Content-Type-Options"]    = "nosniff";
    ctx.Response.Headers["X-Frame-Options"]           = "SAMEORIGIN";
    ctx.Response.Headers["X-XSS-Protection"]          = "1; mode=block";
    ctx.Response.Headers["Referrer-Policy"]           = "strict-origin-when-cross-origin";
    ctx.Response.Headers["Permissions-Policy"]        = "geolocation=(), microphone=(), camera=()";
    ctx.Response.Headers["Content-Security-Policy"]   =
        // SEC-01/SEC-04: CDN script hosts removed — jQuery/validation now served from wwwroot/lib.
        // Google Fonts stylesheet kept (CSS only, no script execution).
        "default-src 'self'; " +
        "script-src 'self' 'unsafe-inline'; " +
        "style-src 'self' 'unsafe-inline' fonts.googleapis.com; " +
        "font-src 'self' fonts.gstatic.com data:; " +
        "img-src 'self' data:; " +
        "connect-src 'self' ws: wss:; " +
        "frame-ancestors 'self';";
    await next();
});

// Issue-10: Unauthenticated API calls must return 401, not redirect to login page
app.UseStatusCodePages(async statusCtx =>
{
    var resp = statusCtx.HttpContext.Response;
    var req  = statusCtx.HttpContext.Request;
    // API routes: return JSON error
    if (req.Path.StartsWithSegments("/api"))
    {
        resp.ContentType = "application/json";
        await resp.WriteAsync(
            System.Text.Json.JsonSerializer.Serialize(new {
                success   = false,
                status    = resp.StatusCode,
                error     = resp.StatusCode == 401 ? "Unauthorized" : resp.StatusCode == 403 ? "Forbidden" : "Not Found"
            }));
        return;
    }
    // MVC routes: redirect 404 to friendly error page
    if (resp.StatusCode == 404)
    {
        resp.Redirect($"/Home/StatusError?code=404");
    }
    else if (resp.StatusCode == 401 || resp.StatusCode == 403)
    {
        resp.Redirect($"/Home/StatusError?code={resp.StatusCode}");
    }
});

// HTTPS redirect only outside Development — avoids redirect loop on http://localhost:5000
if (!app.Environment.IsDevelopment())
    app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

// Map [ApiController] attribute-routed controllers (e.g. /api/inbound/*)
app.MapControllers();

// Anonymous on purpose (load balancers cannot sign in). They return only "Healthy" / "Unhealthy", never details.
app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();


app.Run();
