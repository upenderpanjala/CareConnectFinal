using CareConnect.Data;
using CareConnect.Models;
using CareConnect.Services;
using CareConnect.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CareConnect.Controllers
{
    public class AccountController : Controller
    {
        private readonly SignInManager<ApplicationUser>  _signIn;
        private readonly UserManager<ApplicationUser>   _users;
        private readonly RoleManager<IdentityRole>      _roles;
        private readonly AppDbContext                   _db;
        private readonly IAuditService                  _audit;
        private readonly IServiceProvider               _sp;

        public AccountController(SignInManager<ApplicationUser> signIn,
            UserManager<ApplicationUser> users, RoleManager<IdentityRole> roles,
            AppDbContext db, IAuditService audit, IServiceProvider sp)
        { _signIn = signIn; _users = users; _roles = roles; _db = db; _audit = audit; _sp = sp; }

        // ── Login ─────────────────────────────────────────────────────────────
        [HttpGet, AllowAnonymous]
        public IActionResult Login(string? returnUrl = null)
        {
            if (User.Identity?.IsAuthenticated == true) return RedirectToAction("Index", "Dashboard");
            ViewBag.ReturnUrl = returnUrl;
            return View();
        }

        [HttpPost, ValidateAntiForgeryToken, AllowAnonymous]
        public async Task<IActionResult> Login(LoginViewModel m, string? returnUrl = null)
        {
            if (!ModelState.IsValid) return View(m);

            var user = await _users.FindByEmailAsync(m.Email?.Trim() ?? "");
            if (user == null || !user.IsActive)
            {
                ModelState.AddModelError("", "Invalid credentials or account is disabled.");
                return View(m);
            }

            var result = await _signIn.PasswordSignInAsync(user, m.Password, m.RememberMe, lockoutOnFailure: true);
            if (result.Succeeded)
            {
                user.LastLogin = DateTime.UtcNow;
                await _users.UpdateAsync(user);
                await _audit.LogAsync(user.ClientId, user.Id, user.FullName, "Login", "Account");
                return string.IsNullOrEmpty(returnUrl) || !Url.IsLocalUrl(returnUrl)
                    ? RedirectToAction("Index", "Dashboard")
                    : LocalRedirect(returnUrl);
            }
            // AUTH-01: use same generic message for lockout and bad credentials to avoid
            // confirming that an account exists (lockout implies the email is valid)
            ModelState.AddModelError("", "Invalid credentials or account is disabled.");

            return View(m);
        }

        // ── Logout ────────────────────────────────────────────────────────────
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            var user = await _users.GetUserAsync(User);
            if (user != null)
                await _audit.LogAsync(user.ClientId, user.Id, user.FullName, "Logout", "Account");
            await _signIn.SignOutAsync();
            return RedirectToAction("Login");
        }

        // ── Access denied ─────────────────────────────────────────────────────
        [HttpGet] public IActionResult AccessDenied() => View();

        // ── User list ─────────────────────────────────────────────────────────
        [HttpGet, Authorize(Roles = "SuperAdmin,ClientAdmin")]
        public async Task<IActionResult> Users()
        {
            var current = await _users.GetUserAsync(User);
            // BUG-005 fix: use _users.Users (UserManager's queryable) not _db.Users
            // to ensure newly created users are included (EF identity tracking)
            IQueryable<ApplicationUser> q = _users.Users.Include(u => u.Client);

            if (!User.IsInRole("SuperAdmin"))
            {
                // R3: null ClientId → show nothing (not everything)
                if (current?.ClientId == null)
                    q = q.Where(u => false);
                else
                    q = q.Where(u => u.ClientId == current.ClientId);
            }

            var users = await q.OrderBy(u => u.FullName).ToListAsync();

            // BUG-11-FIX: If SuperAdmin sees an empty list, the DB was likely reset and the
            // seeder hasn't re-run yet. Re-seed now so the admin account is restored, then reload.
            if (users.Count == 0 && User.IsInRole("SuperAdmin"))
            {
                await CareConnect.Data.DbSeeder.SeedAsync(_sp);
                users = await q.OrderBy(u => u.FullName).ToListAsync();
                if (users.Count == 0)
                    TempData["Info"] = "No users found. The default admin account has been re-created: admin@careconnect.com / Admin@12345";
            }

            ViewBag.Title = "User Management";
            return View(users);
        }

        // ── Create user ───────────────────────────────────────────────────────
        [HttpGet, Authorize(Roles = "SuperAdmin,ClientAdmin")]
        public async Task<IActionResult> CreateUser()
        {
            await LoadDropDowns();
            return View(new RegisterViewModel());
        }

        [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = "SuperAdmin,ClientAdmin")]
        public async Task<IActionResult> CreateUser(RegisterViewModel m)
        {
            if (!ModelState.IsValid) { await LoadDropDowns(); return View(m); }

            // R1: Validate submitted role against caller's permission set
            var callerRoles = User.IsInRole("SuperAdmin")
                ? new[]{"SuperAdmin","ClientAdmin","ChannelManager","ReadOnly"}
                : new[]{"ClientAdmin","ChannelManager","ReadOnly"};
            if (!callerRoles.Contains(m.Role))
            {
                ModelState.AddModelError("Role", "You are not permitted to assign that role.");
                await LoadDropDowns(); return View(m);
            }

            // R2: ClientAdmin can only create users in their own client
            var callerUser = await _users.GetUserAsync(User);
            if (!User.IsInRole("SuperAdmin"))
            {
                if (m.ClientId.HasValue && m.ClientId != callerUser?.ClientId)
                {
                    ModelState.AddModelError("ClientId", "You can only create users within your own organisation.");
                    await LoadDropDowns(); return View(m);
                }
                m.ClientId = callerUser?.ClientId;  // enforce tenant
            }

            // USR-03: client-scoped roles require a ClientId
            if (m.Role != "SuperAdmin" && !m.ClientId.HasValue)
            {
                ModelState.AddModelError("ClientId", $"A Client must be selected for the '{m.Role}' role.");
                await LoadDropDowns(); return View(m);
            }

            // R5: Sanitise FullName (R7: prevent raw HTML storage)
            var safeFullName = System.Net.WebUtility.HtmlEncode(m.FullName?.Trim() ?? "");

            var user = new ApplicationUser
            {
                UserName = m.Email?.Trim(), Email = m.Email?.Trim(),
                FullName = safeFullName, ClientId = m.ClientId,
                Role = m.Role, IsActive = true, EmailConfirmed = true
            };
            var result = await _users.CreateAsync(user, m.Password);
            if (result.Succeeded)
            {
                await _users.AddToRoleAsync(user, m.Role);
                var cur = await _users.GetUserAsync(User);
                await _audit.LogAsync(cur?.ClientId, cur?.Id, cur?.FullName, "CreateUser", $"User:{m.Email}");
                TempData["Success"] = $"User {m.FullName} created successfully.";
                return RedirectToAction("Users");
            }
            foreach (var e in result.Errors)
            {
                // USR-04: map password-complexity errors to the Password field so they
                // appear inline next to the input rather than only in the summary banner
                var isPasswordError = e.Code.StartsWith("Password", StringComparison.OrdinalIgnoreCase);
                ModelState.AddModelError(isPasswordError ? "Password" : "", e.Description);
            }
            await LoadDropDowns();
            return View(m);
        }

        // ── Toggle active ─────────────────────────────────────────────────────
        [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = "SuperAdmin,ClientAdmin")]
        public async Task<IActionResult> ToggleUser(string id)
        {
            var target = await _users.FindByIdAsync(id);
            if (target == null) return NotFound();

            // BUG-020 / BUG-007 style: ClientAdmin can only toggle users in their tenant
            var caller = await _users.GetUserAsync(User);
            if (!User.IsInRole("SuperAdmin") && target.ClientId != caller?.ClientId)
            {
                await _audit.LogAsync(caller?.ClientId, caller?.Id, caller?.FullName, "AccessDenied", $"ToggleUser:{id}");
                return Forbid();
            }

            // USR-01: prevent deactivation of the last active SuperAdmin
            if (target.IsActive && await _users.IsInRoleAsync(target, "SuperAdmin"))
            {
                var activeSuperAdmins = await _users.GetUsersInRoleAsync("SuperAdmin");
                if (activeSuperAdmins.Count(u => u.IsActive) <= 1)
                {
                    TempData["Error"] = "Cannot deactivate the last active SuperAdmin account.";
                    return RedirectToAction("Users");
                }
            }

            target.IsActive = !target.IsActive;
            await _users.UpdateAsync(target);
            // BUG-022: log the toggle action
            await _audit.LogAsync(target.ClientId, caller?.Id, caller?.FullName,
                target.IsActive ? "ActivateUser" : "DeactivateUser", $"User:{target.Email}");
            TempData["Success"] = $"User {(target.IsActive ? "activated" : "deactivated")}.";
            return RedirectToAction("Users");
        }

        // BUG-020 fix: Edit user GET
        [HttpGet, Authorize(Roles = "SuperAdmin,ClientAdmin")]
        public async Task<IActionResult> EditUser(string id)
        {
            var target = await _users.FindByIdAsync(id);
            if (target == null) return NotFound();

            var caller = await _users.GetUserAsync(User);
            if (!User.IsInRole("SuperAdmin") && target.ClientId != caller?.ClientId)
                return Forbid();

            await LoadDropDowns();
            var vm = new RegisterViewModel
            {
                FullName = target.FullName,
                Email    = target.Email ?? "",
                Role     = target.Role,
                ClientId = target.ClientId
            };
            ViewBag.EditUserId = id;
            return View("CreateUser", vm);
        }

        // BUG-020 fix: Edit user POST
        [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = "SuperAdmin,ClientAdmin")]
        public async Task<IActionResult> EditUser(string id, RegisterViewModel m)
        {
            var target = await _users.FindByIdAsync(id);
            if (target == null) return NotFound();

            var caller = await _users.GetUserAsync(User);
            if (!User.IsInRole("SuperAdmin") && target.ClientId != caller?.ClientId)
                return Forbid();

            // R1: Validate role
            var callerRoles = User.IsInRole("SuperAdmin")
                ? new[]{"SuperAdmin","ClientAdmin","ChannelManager","ReadOnly"}
                : new[]{"ClientAdmin","ChannelManager","ReadOnly"};
            if (!callerRoles.Contains(m.Role))
            {
                ModelState.AddModelError("Role", "You are not permitted to assign that role.");
                await LoadDropDowns(); ViewBag.EditUserId = id; return View("CreateUser", m);
            }

            target.FullName = System.Net.WebUtility.HtmlEncode(m.FullName?.Trim() ?? "");
            if (!User.IsInRole("SuperAdmin")) m.ClientId = caller?.ClientId;
            target.ClientId = m.ClientId;
            target.Role     = m.Role;
            await _users.UpdateAsync(target);

            // Update role
            var oldRoles = await _users.GetRolesAsync(target);
            await _users.RemoveFromRolesAsync(target, oldRoles);
            await _users.AddToRoleAsync(target, m.Role);

            await _audit.LogAsync(caller?.ClientId, caller?.Id, caller?.FullName, "UpdateUser", $"User:{target.Email}");
            TempData["Success"] = $"User {m.FullName} updated.";
            return RedirectToAction("Users");
        }

        // BUG-020 fix: Delete user POST
        [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = "SuperAdmin,ClientAdmin")]
        public async Task<IActionResult> DeleteUser(string id)
        {
            var target = await _users.FindByIdAsync(id);
            if (target == null) return NotFound();

            var caller = await _users.GetUserAsync(User);
            if (!User.IsInRole("SuperAdmin") && target.ClientId != caller?.ClientId)
                return Forbid();

            // Prevent self-deletion
            if (target.Id == caller?.Id)
            {
                TempData["Error"] = "You cannot delete your own account.";
                return RedirectToAction("Users");
            }

            // USR-01: prevent deletion of the last SuperAdmin
            if (await _users.IsInRoleAsync(target, "SuperAdmin"))
            {
                var superAdmins = await _users.GetUsersInRoleAsync("SuperAdmin");
                if (superAdmins.Count <= 1)
                {
                    TempData["Error"] = "Cannot delete the last SuperAdmin account.";
                    return RedirectToAction("Users");
                }
            }

            await _users.DeleteAsync(target);
            await _audit.LogAsync(caller?.ClientId, caller?.Id, caller?.FullName, "DeleteUser", $"User:{target.Email}");
            TempData["Success"] = $"User {target.FullName} deleted.";
            return RedirectToAction("Users");
        }

        private async Task LoadDropDowns()
        {
            // R4: Non-SuperAdmin sees only their own client to prevent cross-tenant assignment
            if (User.IsInRole("SuperAdmin"))
            {
                ViewBag.Clients = await _db.Clients.Where(c => c.IsActive).OrderBy(c => c.Name).ToListAsync();
            }
            else
            {
                var cur = await _users.GetUserAsync(User);
                ViewBag.Clients = cur?.ClientId == null
                    ? new List<CareConnect.Models.Client>()
                    : await _db.Clients.Where(c => c.IsActive && c.Id == cur.ClientId).ToListAsync();
            }
            ViewBag.Roles = User.IsInRole("SuperAdmin")
                ? new[] { "SuperAdmin", "ClientAdmin", "ChannelManager", "ReadOnly" }
                : new[] { "ClientAdmin", "ChannelManager", "ReadOnly" };
        }
    }
}
