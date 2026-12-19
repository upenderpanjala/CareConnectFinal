using CareConnect.Data;
using CareConnect.Models;
using CareConnect.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CareConnect.Controllers
{
    [Authorize]
    public class DashboardController : Controller
    {
        private readonly AppDbContext                 _db;
        private readonly UserManager<ApplicationUser> _users;

        public DashboardController(AppDbContext db, UserManager<ApplicationUser> users)
        { _db = db; _users = users; }

        // Duplicates and "channel not active" refusals are rejections, not delivery failures (same rule as Monitoring)
        private static bool IsRejection(MessageLog m) => m.TriggerEvent == "DUPLICATE" || m.TriggerEvent == "REJECTED-CHANNEL-DISABLED";

        public async Task<IActionResult> Index()
        {
            ViewData["Title"] = "Dashboard";
            var user     = await _users.GetUserAsync(User);
            var clientId = user?.ClientId;
            var since    = CareConnect.Services.EasternTime.TodayStartUtc();

            var clientName = clientId.HasValue
                ? (await _db.Clients.FindAsync(clientId.Value))?.Name ?? "All Clients"
                : "All Clients";

            var chQ = _db.Channels.Include(c => c.MessageLogs).AsQueryable();
            var mQ  = _db.MessageLogs.AsQueryable();
            if (User.IsInRole("SuperAdmin"))
            {
                // SuperAdmin sees all tenants — no filter
            }
            else if (clientId.HasValue)
            {
                // Tenant-scoped user: filter to own client only
                chQ = chQ.Where(c => c.ClientId == clientId.Value);
                mQ  = mQ.Where(m => m.ClientId == clientId.Value);
            }
            else
            {
                // DEF-04 fix: non-SuperAdmin with no assigned client sees nothing (not everything)
                chQ = chQ.Where(c => false);
                mQ  = mQ.Where(m => false);
            }

            var todayLogs = await mQ.Where(m => m.ReceivedAt >= since).ToListAsync();
            var channels  = await chQ.ToListAsync();
            var recent    = await mQ.OrderByDescending(m => m.ReceivedAt).Take(30).Include(m => m.Channel).Include(m => m.Client).ToListAsync();

            var vm = new DashboardViewModel
            {
                ClientName        = clientName,
                TotalMessages     = todayLogs.Count,
                DeliveredMessages = todayLogs.Count(m => m.Status == MessageStatus.Delivered),
                FailedMessages    = todayLogs.Count(m => (m.Status == MessageStatus.Failed || m.Status == MessageStatus.DeadLetter) && !IsRejection(m)),
                RetryMessages     = todayLogs.Count(m => m.RetryCount > 0),
                AvgLatencyMs      = todayLogs.Count > 0 ? Math.Round(todayLogs.Average(m => m.LatencyMs), 0) : 0,
                // UAT-02: use same formula as Monitoring (Failed + DeadLetter) so both pages agree
                ErrorRate         = todayLogs.Count(m => !IsRejection(m)) > 0
                                    ? Math.Round((double)todayLogs.Count(m => (m.Status == MessageStatus.Failed || m.Status == MessageStatus.DeadLetter) && !IsRejection(m))
                                                 / todayLogs.Count(m => !IsRejection(m)) * 100, 1) : 0,
                // CH-07: count all operational statuses, not just Active
                ActiveChannels    = channels.Count(c => c.Status == ChannelStatus.Active
                                                     || c.Status == ChannelStatus.Running
                                                     || c.Status == ChannelStatus.Processing),
                Channels          = channels.Select(c => new ChannelSummaryVm
                {
                    Id = c.Id, Name = c.Name, Status = c.Status,
                    Protocol     = $"{c.SourceProtocol} :{c.SourcePort}",
                    MessageCount = c.MessageLogs.Count(m => m.ReceivedAt >= since),
                    TotalCount   = c.MessageLogs.Count
                }).ToList(),
                RecentMessages = recent.Select(m => new MessageLogVm
                {
                    Id = m.Id, MessageType = m.MessageType, TriggerEvent = m.TriggerEvent,
                    SendingFacility = m.SendingFacility, PatientMRN = m.PatientMRN,
                    Status = m.Status, LatencyMs = m.LatencyMs, RetryCount = m.RetryCount,
                    ErrorMessage = m.ErrorMessage, ReceivedAt = m.ReceivedAt,
                    ChannelName = m.Channel?.Name ?? "", ClientName = m.Client?.Name ?? ""
                }).ToList(),
                ThroughputByType = todayLogs.GroupBy(m => m.MessageType).ToDictionary(g => g.Key, g => g.Count())
            };
            return View(vm);
        }

        [HttpGet]
        public async Task<IActionResult> LiveStats()
        {
            var user = await _users.GetUserAsync(User);
            var q = _db.MessageLogs.AsQueryable();
            if (User.IsInRole("SuperAdmin"))
            {
                // SuperAdmin sees all tenants
            }
            else if (user?.ClientId.HasValue == true)
            {
                q = q.Where(m => m.ClientId == user.ClientId!.Value);
            }
            else
            {
                // DEF-04 fix: non-SuperAdmin with no assigned client sees nothing
                q = q.Where(m => false);
            }
            var since = CareConnect.Services.EasternTime.TodayStartUtc();
            var logs = await q.Where(m => m.ReceivedAt >= since).ToListAsync();
            return Json(new
            {
                total = logs.Count,
                ok    = logs.Count(m => m.Status == MessageStatus.Delivered),
                fail  = logs.Count(m => m.Status == MessageStatus.Failed),
                retry = logs.Count(m => m.RetryCount > 0),
                lat   = logs.Count > 0 ? (int)logs.Average(m => m.LatencyMs) : 0
            });
        }
    }
}
