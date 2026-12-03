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
    [Authorize(Roles = "SuperAdmin")]
    public class ClientController : Controller
    {
        private readonly AppDbContext                 _db;
        private readonly IAuditService                _audit;
        private readonly UserManager<ApplicationUser> _users;

        public ClientController(AppDbContext db, IAuditService audit, UserManager<ApplicationUser> users)
        { _db = db; _audit = audit; _users = users; }

        public async Task<IActionResult> Index()
        {
            ViewData["Title"] = "Client Management";
            var since = DateTime.UtcNow.Date;

            // Load clients WITHOUT Include(Users) — that nav no longer exists.
            // EF cannot join int ClientId to Identity string-keyed AspNetUsers.
            var clients = await _db.Clients
                .Include(c => c.Channels)
                .Include(c => c.MessageLogs)
                .OrderBy(c => c.Name)
                .ToListAsync();

            // Count users per client from AspNetUsers table
            var userCounts = await _db.Users
                .Where(u => u.ClientId != null)
                .GroupBy(u => u.ClientId)
                .Select(g => new { ClientId = g.Key, Count = g.Count() })
                .ToListAsync();

            var userCountDict = userCounts
                .ToDictionary(x => x.ClientId!.Value, x => x.Count);

            var vms = clients.Select(c => new ClientVm
            {
                Id           = c.Id,
                Name         = c.Name,
                Code         = c.Code,
                Description  = c.Description,
                ContactEmail = c.ContactEmail,
                Phone        = c.Phone,
                IsActive     = c.IsActive,
                UserCount    = userCountDict.GetValueOrDefault(c.Id, 0),
                ChannelCount = c.Channels.Count,
                MsgToday     = c.MessageLogs.Count(m => m.ReceivedAt >= since)
            }).ToList();

            return View(vms);
        }

        [HttpGet]
        public IActionResult Create()
        {
            ViewData["Title"] = "New Client";
            // GEN-04: restore posted values after a PRG redirect on duplicate-code error
            var vm = new ClientVm();
            if (TempData["CreateError"] is string err)
            {
                ModelState.AddModelError("Code", err);
                vm.Name         = TempData["CreateName"]  as string ?? "";
                vm.Code         = TempData["CreateCode"]  as string ?? "";
                vm.Description  = TempData["CreateDesc"]  as string;
                vm.ContactEmail = TempData["CreateEmail"] as string;
                vm.Phone        = TempData["CreatePhone"] as string;
                vm.IsActive     = TempData["CreateActive"] is bool b && b;
            }
            return View(vm);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(ClientVm vm)
        {
            ViewData["Title"] = "New Client";
            if (!ModelState.IsValid) return View(vm);
            if (await _db.Clients.AnyAsync(c => c.Code == vm.Code.ToUpper()))
            {
                // GEN-04: use PRG so the second submit is always a clean GET (avoids silent
                // browser double-submit / stale-antiforgery-token failure on re-POST)
                TempData["CreateError"]  = "Code already exists.";
                TempData["CreateName"]   = vm.Name;
                TempData["CreateCode"]   = vm.Code;
                TempData["CreateDesc"]   = vm.Description;
                TempData["CreateEmail"]  = vm.ContactEmail;
                TempData["CreatePhone"]  = vm.Phone;
                TempData["CreateActive"] = vm.IsActive;
                // CMP-04: audit failed create attempts so compliance log captures rejected actions
                var uFail = await _users.GetUserAsync(User);
                await _audit.LogAsync(null, uFail?.Id, uFail?.FullName, "CreateFailed", $"Client:Code={vm.Code.ToUpper()} Reason=DuplicateCode");
                return RedirectToAction("Create");
            }

            var client = new Client
            {
                Name = vm.Name, Code = vm.Code.ToUpper(), Description = vm.Description,
                ContactEmail = vm.ContactEmail, Phone = vm.Phone, IsActive = vm.IsActive
            };
            _db.Clients.Add(client);
            await _db.SaveChangesAsync();
            var u = await _users.GetUserAsync(User);
            await _audit.LogAsync(null, u?.Id, u?.FullName, "Create", $"Client:{client.Name}");
            TempData["Success"] = $"Client '{client.Name}' created.";
            return RedirectToAction("Index");
        }

        [HttpGet]
        public async Task<IActionResult> Edit(int id)
        {
            ViewData["Title"] = "Edit Client";
            var c = await _db.Clients.FindAsync(id);
            if (c == null) return NotFound();
            return View(new ClientVm { Id=c.Id, Name=c.Name, Code=c.Code, Description=c.Description, ContactEmail=c.ContactEmail, Phone=c.Phone, IsActive=c.IsActive });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(ClientVm vm)
        {
            ViewData["Title"] = "Edit Client";
            if (!ModelState.IsValid) return View(vm);
            var c = await _db.Clients.FindAsync(vm.Id);
            if (c == null) return NotFound();
            // Duplicate code check: same as Create, but exclude the client being edited (vm.Id)
            var upperCode = vm.Code.ToUpper();
            if (await _db.Clients.AnyAsync(x => x.Code == upperCode && x.Id != vm.Id))
            { ModelState.AddModelError("Code", "Code already exists."); return View(vm); }
            c.Name = vm.Name; c.Code = upperCode; c.Description = vm.Description;
            c.ContactEmail = vm.ContactEmail; c.Phone = vm.Phone; c.IsActive = vm.IsActive;
            await _db.SaveChangesAsync();
            // AUD-05: Audit client edits (HIPAA gap)
            var u2 = await _users.GetUserAsync(User);
            await _audit.LogAsync(c.Id, u2?.Id, u2?.FullName, "Edit", $"Client:{c.Name} Code:{c.Code}");
            TempData["Success"] = "Client updated.";
            return RedirectToAction("Index");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Toggle(int id)
        {
            var c = await _db.Clients.FindAsync(id);
            if (c == null) return NotFound();
            c.IsActive = !c.IsActive;

            // CLI-01: cascade deactivation — stop channels and block users
            if (!c.IsActive)
            {
                // Disable all channels belonging to this client
                var clientChannels = await _db.Channels
                    .Where(ch => ch.ClientId == id && ch.Status != ChannelStatus.Disabled)
                    .ToListAsync();
                foreach (var ch in clientChannels)
                {
                    ch.Status    = ChannelStatus.Disabled;
                    ch.UpdatedAt = DateTime.UtcNow;
                }

                // Deactivate all users belonging to this client
                var clientUsers = await _users.Users
                    .Where(u => u.ClientId == id && u.IsActive)
                    .ToListAsync();
                foreach (var u in clientUsers)
                {
                    u.IsActive = false;
                    await _users.UpdateAsync(u);
                }
            }
            else
            {
                // Bug 34 fix: re-activation — restore Disabled channels to Inactive so they can be manually re-enabled
                var disabledChannels = await _db.Channels
                    .Where(ch => ch.ClientId == id && ch.Status == ChannelStatus.Disabled)
                    .ToListAsync();
                foreach (var ch in disabledChannels)
                {
                    ch.Status    = ChannelStatus.Inactive;
                    ch.UpdatedAt = DateTime.UtcNow;
                }

                // Re-activate users belonging to this client
                var inactiveUsers = await _users.Users
                    .Where(u => u.ClientId == id && !u.IsActive)
                    .ToListAsync();
                foreach (var u in inactiveUsers)
                {
                    u.IsActive = true;
                    await _users.UpdateAsync(u);
                }
            }

            await _db.SaveChangesAsync();
            // AUD-06: Audit client activation / deactivation (HIPAA gap)
            var u3 = await _users.GetUserAsync(User);
            var action = c.IsActive ? "Activate" : "Deactivate";
            await _audit.LogAsync(c.Id, u3?.Id, u3?.FullName, action, $"Client:{c.Name}");
            TempData["Success"] = $"Client {(c.IsActive ? "activated" : "deactivated")}.";
            return RedirectToAction("Index");
        }
    }
}
