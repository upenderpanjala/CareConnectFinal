using CareConnect.Data;
using CareConnect.Models;
using CareConnect.Services;
using CareConnect.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.RegularExpressions;
using Channel = CareConnect.Models.HL7Channel;

namespace CareConnect.Controllers
{
    // ══════════════════════════════════════════════════════════════════════════
    // HOME
    // ══════════════════════════════════════════════════════════════════════════
    // TST-02: HomeController has no [Authorize] — Index and Error must be reachable by unauthenticated users.
    [AllowAnonymous]
    public class HomeController : Controller
    {
        public IActionResult Index()
            => User.Identity?.IsAuthenticated == true
               ? RedirectToAction("Index", "Dashboard")
               : RedirectToAction("Login", "Account");

        [HttpGet]
        public IActionResult Error() { ViewData["Title"] = "Error"; return View(); }

        [HttpGet]
        [AllowAnonymous]
        public IActionResult StatusError(int code = 404)
        {
            Response.StatusCode = code;
            ViewData["Title"] = code == 404 ? "Page Not Found" : code == 403 ? "Access Denied" : "Unauthorised";
            ViewData["Code"]  = code;
            ViewData["Msg"]   = code == 404 ? "The page you're looking for doesn't exist or has been moved."
                              : code == 403 ? "You don't have permission to access this page."
                              : "Please sign in to continue.";
            return View();
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // MONITORING
    // ══════════════════════════════════════════════════════════════════════════
    // #16: [Route("[controller]")] is required so that action-level attribute routes resolve to
    //      Monitoring/MessageDetail/{id} and Monitoring/ReplayMessage/{id} rather than bare paths.
    //      Without it, [HttpGet("MessageDetail/{id:long}")] creates an isolated route "MessageDetail/{id}"
    //      that never matches the JS fetch to "/Monitoring/MessageDetail/{id}".
    [Authorize]
    [Route("[controller]")]
    public class MonitoringController : Controller
    {
        private readonly AppDbContext                 _db;
        private readonly UserManager<ApplicationUser> _users;
        private readonly IAuditService                _audit;

        public MonitoringController(AppDbContext db, UserManager<ApplicationUser> users, IAuditService audit)
        { _db = db; _users = users; _audit = audit; }

        // Tenant scope: SuperAdmin sees all; others only their client; no client = nothing.
        private IQueryable<MessageLog> TenantLogs(int? cid)
        {
            var q = _db.MessageLogs.AsNoTracking().AsQueryable();
            if (User.IsInRole("SuperAdmin")) return q;
            return cid.HasValue ? q.Where(m => m.ClientId == cid.Value) : q.Where(m => false);
        }

        private static IQueryable<MessageLog> ApplyLogFilters(IQueryable<MessageLog> src, string? q, string? status, string? type)
        {
            if (!string.IsNullOrWhiteSpace(status))
            {
                if (status.Equals("Errors", StringComparison.OrdinalIgnoreCase))
                    src = src.Where(m => (m.Status == MessageStatus.Failed || m.Status == MessageStatus.DeadLetter)
                                      && m.TriggerEvent != "DUPLICATE" && m.TriggerEvent != "REJECTED-CHANNEL-DISABLED");
                else if (status.Equals("Rejected", StringComparison.OrdinalIgnoreCase))
                    src = src.Where(m => m.TriggerEvent == "DUPLICATE" || m.TriggerEvent == "REJECTED-CHANNEL-DISABLED");
                else if (Enum.TryParse<MessageStatus>(status, true, out var st))
                    src = src.Where(m => m.Status == st);
            }
            if (!string.IsNullOrWhiteSpace(type))
                src = src.Where(m => m.MessageType == type);
            if (!string.IsNullOrWhiteSpace(q))
            {
                var s = q.Trim();
                src = src.Where(m => (m.PatientMRN ?? "").Contains(s) || m.SendingFacility.Contains(s)
                                  || m.MessageId.Contains(s) || m.Channel.Name.Contains(s)
                                  || (m.Client != null && m.Client.Name.Contains(s)));
            }
            return src;
        }

        [HttpGet("")]
        public async Task<IActionResult> Index(string? q, string? status, string? type, int? channelId,
                                               string? range, int page = 1, int size = 25)
        {
            ViewData["Title"] = "Monitoring";
            var user = await _users.GetUserAsync(User);
            var cid  = user?.ClientId;
            range = LogRange.Normalize(range);
            if (size != 25 && size != 50 && size != 100) size = 25;
            var since = LogRange.Since(range);

            // Range + channel scope drives the KPI cards and the throughput bars.
            var scoped = TenantLogs(cid).Where(m => m.ReceivedAt >= since);
            if (channelId.HasValue) scoped = scoped.Where(m => m.ChannelId == channelId.Value);

            // Cards and the table follow every filter; the throughput bars ignore the type filter
            // (otherwise they would collapse to a single bar).
            var rows = ApplyLogFilters(scoped, q, status, type);

            // One aggregate query: nothing is loaded into memory (no raw payloads).
            var agg = await rows.GroupBy(m => 1).Select(g => new
            {
                Total     = g.Count(),
                Delivered = g.Count(m => m.Status == MessageStatus.Delivered),
                // Duplicates and "channel not active" refusals are rejections, not delivery failures:
                // they stay in the log but do not count towards Failed or the error rate.
                Failed    = g.Count(m => (m.Status == MessageStatus.Failed || m.Status == MessageStatus.DeadLetter)
                                      && m.TriggerEvent != "DUPLICATE" && m.TriggerEvent != "REJECTED-CHANNEL-DISABLED"),
                Rejected  = g.Count(m => m.TriggerEvent == "DUPLICATE" || m.TriggerEvent == "REJECTED-CHANNEL-DISABLED"),
                Retry     = g.Count(m => m.RetryCount > 0),
                Latency   = g.Average(m => (double)m.LatencyMs)
            }).FirstOrDefaultAsync();

            var byType = await ApplyLogFilters(scoped, q, status, null).GroupBy(m => m.MessageType)
                                     .Select(g => new { Key = g.Key, N = g.Count() }).ToListAsync();

            // Table: filtered, counted and paged in SQL, projected to the columns shown.
            var totalRows = agg?.Total ?? 0;
            var pages     = Math.Max(1, (int)Math.Ceiling(totalRows / (double)size));
            page          = Math.Clamp(page, 1, pages);
            var list = await rows.OrderByDescending(m => m.ReceivedAt).ThenByDescending(m => m.Id)
                .Skip((page - 1) * size).Take(size)
                .Select(m => new MessageLogVm
                {
                    Id = m.Id, MessageType = m.MessageType, TriggerEvent = m.TriggerEvent,
                    SendingFacility = m.SendingFacility, PatientMRN = m.PatientMRN,
                    Status = m.Status, LatencyMs = m.LatencyMs, RetryCount = m.RetryCount,
                    ReceivedAt = m.ReceivedAt,
                    ChannelName = m.Channel.Name,
                    ClientName  = m.Client != null ? m.Client.Name : ""
                }).ToListAsync();

            var chQ = _db.Channels.AsNoTracking().AsQueryable();
            if (!User.IsInRole("SuperAdmin"))
                chQ = cid.HasValue ? chQ.Where(c => c.ClientId == cid.Value) : chQ.Where(c => false);
            var channelOptions = await chQ.OrderBy(c => c.Name)
                .Select(c => new ChannelOptionVm { Id = c.Id, Name = c.Name }).ToListAsync();

            var typeOptions = await scoped.Select(m => m.MessageType).Distinct().OrderBy(t => t).ToListAsync();
            if (!string.IsNullOrWhiteSpace(type) && !typeOptions.Contains(type)) typeOptions.Add(type);

            // DEF-11: Load persisted alert thresholds from DB
            var savedAlerts = await _db.AlertSettings.FirstOrDefaultAsync(a => a.ClientId == cid);

            var vm = new MonitoringVm
            {
                TotalToday     = agg?.Total ?? 0,
                DeliveredToday = agg?.Delivered ?? 0,
                FailedToday    = agg?.Failed ?? 0,
                RetryToday     = agg?.Retry ?? 0,
                AvgLatency     = agg != null ? Math.Round(agg.Latency, 0) : 0,
                RejectedToday  = agg?.Rejected ?? 0,
                ErrorRate      = agg != null && agg.Total - agg.Rejected > 0
                                    ? Math.Round((double)agg.Failed / (agg.Total - agg.Rejected) * 100, 1) : 0,
                ThroughputByType = byType.ToDictionary(x => x.Key, x => x.N),
                RecentLogs     = list,
                Q = q?.Trim() ?? "", Status = status ?? "", Type = type ?? "", ChannelId = channelId,
                Range = range, RangeLabel = LogRange.Label(range),
                Page = page, PageSize = size, TotalRows = totalRows, TotalPages = pages,
                ChannelOptions = channelOptions, TypeOptions = typeOptions,
                // DEF-11: Populate from DB if saved; otherwise defaults
                ErrorThresholdPct = savedAlerts?.ErrorThresholdPct ?? 5,
                LatencyAlertMs    = savedAlerts?.LatencyAlertMs    ?? 3000,
                QueueDepthAlert   = savedAlerts?.QueueDepthAlert   ?? 100,
                AlertWebhook      = savedAlerts?.AlertWebhook      ?? "",
                AlertEmail        = savedAlerts?.AlertEmail        ?? ""
            };
            return View(vm);
        }

        // CSV of the filtered log (same filters as the page, newest first, max 5000 rows).
        [HttpGet("ExportCsv"), Authorize(Roles = "SuperAdmin,ClientAdmin,ChannelManager")]
        public async Task<IActionResult> ExportCsv(string? q, string? status, string? type, int? channelId, string? range)
        {
            var user = await _users.GetUserAsync(User);
            range = LogRange.Normalize(range);
            var since = LogRange.Since(range);
            var src = TenantLogs(user?.ClientId).Where(m => m.ReceivedAt >= since);
            if (channelId.HasValue) src = src.Where(m => m.ChannelId == channelId.Value);
            src = ApplyLogFilters(src, q, status, type);

            var logs = await src.OrderByDescending(m => m.ReceivedAt).ThenByDescending(m => m.Id).Take(5000)
                .Select(m => new
                {
                    m.ReceivedAt, m.MessageId, m.MessageType, m.TriggerEvent, m.SendingFacility, m.PatientMRN,
                    Channel = m.Channel.Name, Client = m.Client != null ? m.Client.Name : "",
                    m.Status, m.RetryCount, m.LatencyMs
                }).ToListAsync();

            // Cells starting with = + - @ are prefixed so spreadsheets don't run them as formulas.
            static string Cell(string? v)
            {
                v ??= "";
                if (v.Length > 0 && "=+-@\t\r".IndexOf(v[0]) >= 0) v = "'" + v;
                return "\"" + v.Replace("\"", "\"\"") + "\"";
            }
            var csv = new System.Text.StringBuilder();
            csv.AppendLine("Received (Eastern),Message ID,Type,Event,Facility,MRN,Channel,Client,Status,Retries,Latency ms");
            foreach (var l in logs)
                csv.AppendLine(string.Join(",", new[]
                {
                    Cell(EasternTime.Format(l.ReceivedAt)), Cell(l.MessageId), Cell(l.MessageType),
                    Cell(l.TriggerEvent), Cell(l.SendingFacility), Cell(l.PatientMRN), Cell(l.Channel), Cell(l.Client),
                    Cell(l.Status.ToString()), l.RetryCount.ToString(), l.LatencyMs.ToString()
                }));
            return File(System.Text.Encoding.UTF8.GetBytes(csv.ToString()), "text/csv",
                        $"message_log_{DateTime.UtcNow:yyyyMMdd_HHmm}.csv");
        }

        // BUG-006 fix: SaveAlerts now persists to DB via AlertSettings table.
        // BUG-021 fix: threshold validation (0-100% for error rate, positive values for others).
        // TC-014: ReadOnly must not be able to save alert thresholds
        [HttpPost("SaveAlerts"), ValidateAntiForgeryToken, Authorize(Roles = "SuperAdmin,ClientAdmin,ChannelManager")]
        public async Task<IActionResult> SaveAlerts(MonitoringVm vm)
        {
            // BUG-021: Validate thresholds
            if (vm.ErrorThresholdPct < 0 || vm.ErrorThresholdPct > 100)
                ModelState.AddModelError("ErrorThresholdPct", "Error threshold must be between 0 and 100.");
            if (vm.LatencyAlertMs < 1)
                ModelState.AddModelError("LatencyAlertMs", "Latency alert must be a positive number.");
            if (vm.QueueDepthAlert < 1)
                ModelState.AddModelError("QueueDepthAlert", "Queue depth alert must be a positive number.");

            if (!ModelState.IsValid)
            {
                // Surface the first validation error directly in the alert section
                var firstErr = ModelState.Values.SelectMany(v => v.Errors).FirstOrDefault()?.ErrorMessage;
                TempData["AlertError"] = firstErr ?? "Invalid threshold values — please correct and try again.";
                return RedirectToAction("Index");
            }

            var user = await _users.GetUserAsync(User);
            var cid  = user?.ClientId;

            // BUG-006: Persist alert settings to DB
            var existing = await _db.AlertSettings.FirstOrDefaultAsync(a => a.ClientId == cid);
            if (existing == null)
            {
                _db.AlertSettings.Add(new AlertSetting
                {
                    ClientId          = cid,
                    ErrorThresholdPct = vm.ErrorThresholdPct,
                    LatencyAlertMs    = vm.LatencyAlertMs,
                    QueueDepthAlert   = vm.QueueDepthAlert,
                    AlertWebhook      = vm.AlertWebhook?.Trim(),
                    AlertEmail        = vm.AlertEmail?.Trim(),
                    UpdatedAt         = DateTime.UtcNow
                });
            }
            else
            {
                existing.ErrorThresholdPct = vm.ErrorThresholdPct;
                existing.LatencyAlertMs    = vm.LatencyAlertMs;
                existing.QueueDepthAlert   = vm.QueueDepthAlert;
                existing.AlertWebhook      = vm.AlertWebhook?.Trim();
                existing.AlertEmail        = vm.AlertEmail?.Trim();
                existing.UpdatedAt         = DateTime.UtcNow;
            }
            await _db.SaveChangesAsync();

            // BUG-022: log the update action
            await _audit.LogAsync(cid, user?.Id, user?.FullName ?? User.Identity?.Name ?? "Unknown", "UpdateAlertSettings",
                $"ErrorPct:{vm.ErrorThresholdPct} LatencyMs:{vm.LatencyAlertMs} QueueDepth:{vm.QueueDepthAlert}");

            TempData["Success"] = "Alert thresholds saved successfully.";
            return RedirectToAction("Index");
        }

        // DEF-10: Message detail JSON endpoint — returns full message log row for modal
        // #16: Full template required — without the action name the route collapses to Monitoring/{id}
        [HttpGet("MessageDetail/{id:long}")]
        public async Task<IActionResult> MessageDetail(long id)
        {
            var user = await _users.GetUserAsync(User);
            var cid  = user?.ClientId;

            var m = await _db.MessageLogs
                .Include(x => x.Channel)
                .Include(x => x.Client)
                .FirstOrDefaultAsync(x => x.Id == id);

            if (m == null) return NotFound();
            if (!User.IsInRole("SuperAdmin") && cid.HasValue && m.ClientId != cid.Value)
                return Forbid();

            return Json(new {
                id             = m.Id,
                messageId      = m.MessageId,
                messageType    = m.MessageType,
                triggerEvent   = m.TriggerEvent,
                sendingFacility= m.SendingFacility,
                patientMRN     = m.PatientMRN,
                status         = m.Status.ToString(),
                latencyMs      = m.LatencyMs,
                retryCount     = m.RetryCount,
                errorMessage   = m.ErrorMessage,
                receivedAt     = EasternTime.Format(m.ReceivedAt),
                deliveredAt    = m.DeliveredAt.HasValue ? EasternTime.Format(m.DeliveredAt.Value) : null,
                channelName    = m.Channel?.Name ?? "",
                clientName     = m.Client?.Name ?? "",
                rawMessage     = m.RawMessage
            });
        }

        // UAT-08: Replay — reset a Failed/DeadLetter message to Retrying so the retry worker picks it up
        // #16: Full template required — without the action name the route collapses to Monitoring/{id}
        [HttpPost("ReplayMessage/{id:long}")]
        public async Task<IActionResult> ReplayMessage(long id)
        {
            var user = await _users.GetUserAsync(User);
            var cid  = user?.ClientId;

            var m = await _db.MessageLogs.FindAsync(id);
            if (m == null) return Json(new { ok = false, message = "Message not found" });
            if (!User.IsInRole("SuperAdmin") && cid.HasValue && m.ClientId != cid.Value)
                return Json(new { ok = false, message = "Access denied" });
            if (m.Status != MessageStatus.Failed && m.Status != MessageStatus.DeadLetter)
                return Json(new { ok = false, message = "Only Failed or DeadLetter messages can be replayed" });

            m.Status     = MessageStatus.Retrying;
            m.RetryCount = 0;
            m.ErrorMessage = null;
            await _db.SaveChangesAsync();
            return Json(new { ok = true, message = "Message queued for replay" });
        }

        // BUG-035 fix: AuditLogs now has pagination (page/pageSize) + search + export
        [HttpGet("AuditLogs")]
        public async Task<IActionResult> AuditLogs(string? search, int page = 1, int pageSize = 50)
        {
            ViewData["Title"] = "Audit Logs";
            var user = await _users.GetUserAsync(User);

            // BUG-AUD-05 fix: only SuperAdmin can see all audit logs
            if (!User.IsInRole("SuperAdmin") && !User.IsInRole("ClientAdmin"))
            {
                TempData["Error"] = "Access denied — only admins can view audit logs.";
                return RedirectToAction("Index");
            }

            var cid  = user?.ClientId;
            var q    = _db.AuditLogs.AsQueryable();
            if (cid.HasValue)
                q = q.Where(a => a.ClientId == cid.Value);
            else if (!User.IsInRole("SuperAdmin"))
                // AUTHZ-02: non-SuperAdmin with no ClientId must see nothing, not everything
                q = q.Where(a => false);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.ToLower();
                q = q.Where(a => (a.Action ?? "").ToLower().Contains(s)
                               || (a.Resource ?? "").ToLower().Contains(s)
                               || (a.UserName ?? "").ToLower().Contains(s));
            }

            // GEN-02: clamp page to prevent negative Skip
            page = Math.Max(1, page);

            var total = await q.CountAsync();
            var logs  = await q.OrderByDescending(a => a.Timestamp)
                               .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

            ViewBag.Page      = page;
            ViewBag.PageSize  = pageSize;
            ViewBag.Total     = total;
            ViewBag.Pages     = (int)Math.Ceiling((double)total / pageSize);
            ViewBag.Search    = search;
            return View(logs);
        }

        // BUG-035 export: CSV download of audit logs
        [HttpGet("ExportAuditLogs"), Authorize(Roles = "SuperAdmin,ClientAdmin")]
        public async Task<IActionResult> ExportAuditLogs(string? search)
        {
            var user = await _users.GetUserAsync(User);
            var cid  = user?.ClientId;
            var q    = _db.AuditLogs.AsQueryable();
            if (cid.HasValue) q = q.Where(a => a.ClientId == cid.Value);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.ToLower();
                q = q.Where(a => (a.Action ?? "").ToLower().Contains(s)
                               || (a.Resource ?? "").ToLower().Contains(s)
                               || (a.UserName ?? "").ToLower().Contains(s));
            }
            var logs = await q.OrderByDescending(a => a.Timestamp).Take(5000).ToListAsync();
            var csv  = new System.Text.StringBuilder();
            csv.AppendLine("Timestamp,User,Action,Resource,Details,Success");
            foreach (var l in logs)
                csv.AppendLine($"{l.Timestamp:yyyy-MM-dd HH:mm:ss},{l.UserName},{l.Action},{l.Resource},\"{l.Details?.Replace("\"","\"\"")}\",{l.Success}");
            return File(System.Text.Encoding.UTF8.GetBytes(csv.ToString()), "text/csv", "audit_logs.csv");
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // COMPLIANCE
    // ══════════════════════════════════════════════════════════════════════════
    [Authorize(Roles = "SuperAdmin,ClientAdmin")]
    public class ComplianceController : Controller
    {
        private readonly AppDbContext                 _db;
        private readonly UserManager<ApplicationUser> _users;
        private readonly IAuditService               _audit;

        public ComplianceController(AppDbContext db, UserManager<ApplicationUser> users, IAuditService audit)
        { _db = db; _users = users; _audit = audit; }

        public async Task<IActionResult> Index(int? channelId)
        {
            ViewData["Title"] = "Compliance";
            var user = await _users.GetUserAsync(User);
            var cid  = user?.ClientId;
            var q    = _db.Channels.AsQueryable();
            // #5: scope to client; non-SuperAdmin with no client sees nothing
            if (User.IsInRole("SuperAdmin"))
            { /* all channels */ }
            else if (cid.HasValue)
                q = q.Where(c => c.ClientId == cid.Value);
            else
                q = q.Where(c => false);

            ViewBag.Channels = await q.OrderBy(c => c.Name).ToListAsync();

            if (!channelId.HasValue) return View(new ChannelVm());

            var ch = await q.FirstOrDefaultAsync(c => c.Id == channelId.Value);
            if (ch == null) return NotFound();

            var vm = new ChannelVm
            {
                Id = ch.Id, ClientId = ch.ClientId,
                Name = ch.Name, EncryptAtRest = ch.EncryptAtRest,
                AuditAllMessages = ch.AuditAllMessages, ValidateFhirProfile = ch.ValidateFhirProfile,
                MaskPhiInLogs = ch.MaskPhiInLogs, HL7Version = ch.HL7Version, FHIRVersion = ch.FHIRVersion,
                AuditRetentionDays = ch.AuditRetentionDays,  // DEF-18
                SendSsn = ch.SendSsn,  // TRF-09
                // #12: compliance alert contact — load from channel so view doesn't revert
                ComplianceAlertEmail   = ch.ComplianceAlertEmail,
                ComplianceAlertWebhook = ch.ComplianceAlertWebhook,
                // #12: persist log level so it doesn't revert on page reload
                LogLevel = ch.LogLevel ?? "All messages"
            };

            // CMP-03: surface PHI-processing audit count + last audit time on Compliance page
            try
            {
                ViewBag.AuditCount = await _db.TransformationAuditLogs.CountAsync(a => a.ChannelId == ch.Id);
                var lastAuditEntry = await _db.TransformationAuditLogs
                    .Where(a => a.ChannelId == ch.Id).OrderByDescending(a => a.Timestamp).FirstOrDefaultAsync();
                ViewBag.LastAudit = lastAuditEntry != null
                    ? EasternTime.Format(lastAuditEntry.Timestamp)
                    : "(no events yet)";
            }
            catch { /* tables may not exist on first run */ }

            return View(vm);
        }

        // BUG-023 fix: Save now persists all compliance fields (was only saving 6)
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(ChannelVm vm)
        {
            var user = await _users.GetUserAsync(User);
            var callerCid = user?.ClientId;

            var ch = await _db.Channels.FindAsync(vm.Id);
            if (ch == null) return NotFound();

            // BUG-007 style guard: ClientAdmin can only edit channels in their tenant
            if (!User.IsInRole("SuperAdmin") && ch.ClientId != callerCid)
                return Forbid();

            // Save all compliance fields
            ch.EncryptAtRest       = vm.EncryptAtRest;
            ch.AuditAllMessages    = vm.AuditAllMessages;
            ch.ValidateFhirProfile = vm.ValidateFhirProfile;
            ch.MaskPhiInLogs       = vm.MaskPhiInLogs;
            ch.HL7Version          = vm.HL7Version;
            ch.FHIRVersion         = vm.FHIRVersion;
            ch.AuditRetentionDays  = vm.AuditRetentionDays > 0 ? vm.AuditRetentionDays : 2192;  // DEF-18
            ch.SendSsn             = vm.SendSsn;  // TRF-09
            // Additional compliance fields (BUG-023)
            ch.MaxRetries              = vm.MaxRetries > 0 ? vm.MaxRetries : ch.MaxRetries;
            ch.BackoffStrategy         = vm.BackoffStrategy;
            ch.MaxRetryDelaySeconds    = vm.MaxRetryDelaySeconds > 0 ? vm.MaxRetryDelaySeconds : ch.MaxRetryDelaySeconds;
            ch.FolderPollIntervalSeconds = vm.FolderPollIntervalSeconds > 0 ? vm.FolderPollIntervalSeconds : ch.FolderPollIntervalSeconds;
            // #12: persist compliance alert contact so the page doesn't revert after save+reload
            ch.ComplianceAlertEmail   = vm.ComplianceAlertEmail?.Trim();
            // Bug 10 fix: reject javascript: and data: scheme URLs in webhook field
            var rawWebhook = vm.ComplianceAlertWebhook?.Trim();
            if (!string.IsNullOrEmpty(rawWebhook))
            {
                if (!Uri.TryCreate(rawWebhook, UriKind.Absolute, out var webhookUri) ||
                    (webhookUri.Scheme != "http" && webhookUri.Scheme != "https"))
                {
                    ModelState.AddModelError("ComplianceAlertWebhook", "Webhook URL must be a valid http:// or https:// URL.");
                    return View("Index", vm);
                }
            }
            ch.ComplianceAlertWebhook = rawWebhook;
            // #12: persist log level so it doesn't revert on page reload
            ch.LogLevel = vm.LogLevel?.Trim() ?? "All messages";
            ch.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();

            // BUG-022: log the compliance update
            await _audit.LogAsync(ch.ClientId, user?.Id, user?.FullName ?? User.Identity?.Name ?? "Unknown",
                "UpdateCompliance", $"Channel:{ch.Name} EncryptAtRest:{ch.EncryptAtRest} AuditAll:{ch.AuditAllMessages} MaskPHI:{ch.MaskPhiInLogs}");

            TempData["Success"] = "Compliance settings saved.";
            return RedirectToAction("Index", new { channelId = vm.Id });
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // TRANSFORMATION
    // ══════════════════════════════════════════════════════════════════════════
    [Authorize(Roles = "SuperAdmin,ClientAdmin,ChannelManager")]
    public class TransformationController : Controller
    {
        private readonly AppDbContext                       _db;
        private readonly IFhirMapperService                 _fhir;
        private readonly IHL7ParserService                  _hl7;
        private readonly UserManager<ApplicationUser>       _users;
        private readonly RealTimeTransformationEngine       _engine;
        private readonly ChannelRuntimeManager              _runtime;
        private readonly ILogger<TransformationController>? _logger;
        private readonly IAuditService                      _audit;

        public TransformationController(AppDbContext db, IFhirMapperService fhir,
            IHL7ParserService hl7, UserManager<ApplicationUser> users,
            RealTimeTransformationEngine engine, ChannelRuntimeManager runtime,
            IAuditService audit,
            ILogger<TransformationController>? logger = null)
        { _db = db; _fhir = fhir; _hl7 = hl7; _users = users; _engine = engine; _runtime = runtime; _audit = audit; _logger = logger; }

        // GET /Transformation
        public async Task<IActionResult> Index(int? channelId)
        {
            ViewData["Title"] = "Transformation";
            var user = await _users.GetUserAsync(User);
            var cid  = user?.ClientId;
            var q    = _db.Channels
                .Include(c => c.FieldMappings)
                .Include(c => c.RoutingRules)
                .Include(c => c.Client)
                .AsQueryable();
            if (cid.HasValue) q = q.Where(c => c.ClientId == cid.Value);

            var channels = await q.OrderBy(c => c.Name).ToListAsync();
            ViewBag.Channels = channels;

            if (!channelId.HasValue && channels.Count == 1)
                channelId = channels[0].Id;
            if (!channelId.HasValue) return View((HL7Channel?)null);

            var ch = channels.FirstOrDefault(c => c.Id == channelId.Value)
                  ?? await q.FirstOrDefaultAsync(c => c.Id == channelId.Value);

            if (ch != null)
            {
                try
                {
                    var rt = await _db.ChannelRuntimes.FirstOrDefaultAsync(r => r.ChannelId == ch.Id);
                    ViewBag.Runtime = rt;
                    ViewBag.AuditCount = await _db.TransformationAuditLogs.CountAsync(a => a.ChannelId == ch.Id);
                    var lastAuditEntry = await _db.TransformationAuditLogs
                        .Where(a => a.ChannelId == ch.Id).OrderByDescending(a => a.Timestamp).FirstOrDefaultAsync();
                    // CMP-03: expose last audit timestamp as a readable string
                    ViewBag.LastAudit  = lastAuditEntry != null
                        ? EasternTime.Format(lastAuditEntry.Timestamp)
                        : null;
                }
                catch { /* Tables may not exist yet on first run */ }
            }
            return View(ch);
        }

        // POST /Transformation/AutoMap — fills "Your XML Path" from a pasted client sample.
        // The matching rules run here on the server; the page only sends the sample and the rows.
        [HttpPost, ValidateAntiForgeryToken]
        public IActionResult AutoMap([FromBody] AutoMapRequestVm vm)
        {
            if (vm == null) return Json(new { ok = false, error = "Invalid request" });
            if ((vm.Sample ?? "").Length > 2_000_000)
                return Json(new { ok = false, error = "The sample is too large to map (2 MB maximum)." });
            var r = ClientPathAutoMapper.Map(vm.Sample, vm.Rows);
            return Json(new { ok = r.Ok, format = r.Format, noMappingNeeded = r.NoMappingNeeded,
                              filled = r.Filled, blank = r.Blank, error = r.Error, paths = r.Paths });
        }

        // POST /Transformation/SaveMappings  — saves field mappings + script to DB
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveMappings([FromBody] SaveTransformationVm vm)
        {
            try
            {
                if (vm == null || vm.ChannelId <= 0)
                    return Json(new { ok = false, error = "Invalid request" });

                // Rows without a client path are optional (e.g. insurance or guarantor rows when this
                // client never sends them): they are not stored. At least one row must be mapped.
                var filledRows = (vm.Mappings ?? new()).Where(m => !string.IsNullOrWhiteSpace(m.SourceField)).ToList();
                if (filledRows.Count == 0)
                    return Json(new { ok = false, error = "No mappings to save. Click Map to fill 'Your XML Path' from a sample message first." });

                // Client sends no message type of its own: store the workbench's type as constant rows
                var byPropm = filledRows.Where(m => !string.IsNullOrWhiteSpace(m.TargetField))
                                        .GroupBy(m => m.TargetField.Trim())
                                        .ToDictionary(g => g.Key, g => g.First().SourceField.Trim());
                XmlTemplateParser.AddMessageTypeFallback(byPropm, vm.MessageType);
                foreach (var kv in byPropm.Where(kv => kv.Value.StartsWith("=")
                             && !filledRows.Any(r => r.TargetField.Trim() == kv.Key)))
                    filledRows.Add(new FieldMappingRowVm { SourceField = kv.Value, TargetField = kv.Key, TransformRule = "message type (constant)" });
                vm.Mappings = filledRows;

                // R4: Only load channels the caller is allowed to see
                var caller = await _users.GetUserAsync(User);
                var callerClientId = caller?.ClientId;

                var channel = await _db.Channels
                    .Include(c => c.FieldMappings)
                    .FirstOrDefaultAsync(c => c.Id == vm.ChannelId);

                if (channel == null)
                    return Json(new { ok = false, error = "Channel not found" });

                // R4: Cross-tenant write guard (BUG-003 fix: compare int values explicitly)
                if (!User.IsInRole("SuperAdmin") &&
                    (!callerClientId.HasValue || channel.ClientId != callerClientId.Value))
                    return Json(new { ok = false, error = "Access denied" });

                channel.OutputFormat = vm.Direction switch {
                    "xml2fhir"  => OutputFormat.FHIRR4,
                    "xml2json"  => OutputFormat.JSON,
                    "xml2sql"   => OutputFormat.SQL,
                    "hl72fhir"  => OutputFormat.FHIRR4,   // Bug 27 fix: hl72* directions also update OutputFormat
                    "hl72json"  => OutputFormat.JSON,
                    "hl72sql"   => OutputFormat.SQL,
                    "hl72xml"   => OutputFormat.HL7v2,  // HL7 v2 → XML is still an HL7 pipeline
                    _           => OutputFormat.HL7v2
                };
                channel.TransformerScript = vm.TransformerScript;
                channel.UpdatedAt = DateTime.UtcNow;

                _db.FieldMappings.RemoveRange(channel.FieldMappings);
                for (int i = 0; i < (vm.Mappings?.Count ?? 0); i++)
                {
                    var m = vm.Mappings![i];
                    _db.FieldMappings.Add(new FieldMapping {
                        ChannelId     = channel.Id,
                        SourceField   = m.SourceField,
                        TargetField   = m.TargetField,
                        TransformRule = m.TransformRule,
                        SortOrder     = i
                    });
                }
                await _db.SaveChangesAsync();
                // AUD-07: Audit mapping saves (HIPAA gap)
                await _audit.LogAsync(channel.ClientId, caller?.Id, caller?.FullName ?? User.Identity?.Name ?? "Unknown",
                    "SaveMappings", $"Channel:{channel.Name} Mappings:{vm.Mappings?.Count ?? 0}");
                return Json(new { ok = true, mappingCount = vm.Mappings?.Count ?? 0, channelId = channel.Id });
            }
            catch (Exception ex)
            {
                return Json(new { ok = false, error = "Save failed: " + ex.Message });
            }
        }

        // POST /Transformation/RunTransformation  — full engine pipeline
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> RunTransformation([FromBody] RunTransformationVm vm)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(vm?.RawInput))
                    return Json(new RunTransformationResult { Success = false, ErrorMessage = "Input is empty — paste your HL7 v2 or XML message to begin." });

                // DEF-08: channelId=0 is a valid Preview-mode call — no channel required.
                // Any other negative value is an error.
                bool isPreviewMode = (vm?.ChannelId ?? -1) == 0;
                if (!isPreviewMode && (vm?.ChannelId ?? 0) <= 0)
                    return Json(new RunTransformationResult { Success = false, ErrorMessage = "Select a channel from the dropdown first." });

                // R4: Cross-tenant read guard on RunTransformation (BUG-004 fix: explicit nullable comparison)
                var rtCaller = await _users.GetUserAsync(User);
                if (!isPreviewMode && !User.IsInRole("SuperAdmin"))
                {
                    var rtChannel = await _db.Channels.AsNoTracking().FirstOrDefaultAsync(c => c.Id == vm!.ChannelId);
                    if (rtChannel == null ||
                        !rtCaller?.ClientId.HasValue == true ||
                        rtChannel.ClientId != rtCaller!.ClientId!.Value)
                        return Json(new RunTransformationResult { Success = false, ErrorMessage = "Access denied to this channel." });
                }

                // HL7 v2 XML (any client layout) is converted to pipe HL7 v2 up front: the engine
                // parses it directly, so it needs no client mapping table (same as .hl7 input).
                if (Hl7V2XmlConverter.TryConvertToEr7(vm!.RawInput, out var er7FromXml))
                {
                    vm.RawInput = er7FromXml;
                    vm.ClientMappings?.Clear();
                }

                // BUG-037: Server-side input type validation — must be XML or HL7 v2
                var trimmedInput = (vm!.RawInput ?? "").TrimStart('﻿', '​').TrimStart();
                // Accept XML (<), HL7 v2 (MSH), or JSON ({) — JSON is rewritten to ProPM XML before engine runs
                if (!string.IsNullOrWhiteSpace(trimmedInput) &&
                    !trimmedInput.StartsWith("<") &&
                    !trimmedInput.StartsWith("{") &&
                    !trimmedInput.TrimStart('\u000B').TrimStart().StartsWith("MSH"))
                    return Json(new RunTransformationResult { Success = false,
                        ErrorMessage = "Input must be XML (starts with <), JSON (starts with {), or HL7 v2 (starts with MSH)." });
                if (trimmedInput.StartsWith("<"))
                {
                    try { System.Xml.Linq.XDocument.Parse(trimmedInput); }
                    catch (System.Xml.XmlException xe)
                    { return Json(new RunTransformationResult { Success = false, ErrorMessage = "Invalid XML: " + xe.Message }); }
                }
                if (trimmedInput.StartsWith("{"))
                {
                    try { System.Text.Json.JsonDocument.Parse(trimmedInput); }
                    catch (System.Text.Json.JsonException je)
                    { return Json(new RunTransformationResult { Success = false, ErrorMessage = "Invalid JSON: " + je.Message }); }
                }

                // MAPPING GUARD: XML/JSON input requires client path mappings.
                bool isXmlInput  = trimmedInput.StartsWith("<");
                bool isJsonInput = !isXmlInput && trimmedInput.StartsWith("{");

                // ProPM XML is already the standard model, and a channel may have saved mappings that
                // the engine applies itself; only block when neither is the case.
                bool isProPmInput = isXmlInput && trimmedInput.Contains("<Mainroot");
                bool hasSavedMaps = vm.ChannelId > 0 && await _db.FieldMappings.AnyAsync(f =>
                    f.ChannelId == vm.ChannelId && f.TargetField.Contains("/") && f.SourceField != "");
                if ((isXmlInput || isJsonInput) && !isProPmInput && !hasSavedMaps
                    && (vm.ClientMappings == null || vm.ClientMappings.Count == 0))
                    return Json(new RunTransformationResult { Success = false,
                        ErrorMessage = "No field mappings found. Click Map to fill 'Your XML/JSON Path' from the pasted message, then transform." });

                // Client sends no message type of its own: use the type selected in the workbench
                if (vm.ClientMappings != null && vm.ClientMappings.Count > 0)
                    XmlTemplateParser.AddMessageTypeFallback(vm.ClientMappings, vm.MessageType);

                // CLIENT-MAPPING: Rewrite client XML/JSON to ProPM XML before the engine runs.
                // ProPM is the certified intermediate for all output formats.
                if (vm.ClientMappings != null && vm.ClientMappings.Count > 0)
                {
                    try
                    {
                        System.Xml.Linq.XDocument? propmDoc = null;
                        if (isXmlInput)
                        {
                            var clientDoc = System.Xml.Linq.XDocument.Parse(trimmedInput);
                            propmDoc = XmlTemplateParser.RewriteClientXmlToProPM(clientDoc, vm.ClientMappings);
                        }
                        else if (isJsonInput)
                        {
                            propmDoc = XmlTemplateParser.RewriteClientJsonToProPM(trimmedInput, vm.ClientMappings);
                        }
                        if (propmDoc != null)
                        {
                            trimmedInput = propmDoc.ToString();
                            vm.RawInput  = trimmedInput;
                            vm.ClientMappings.Clear();
                        }
                    }
                    catch (Exception mapEx)
                    {
                        return Json(new RunTransformationResult { Success = false,
                            ErrorMessage = "Client mapping failed: " + mapEx.Message });
                    }
                }

                // H8: Validate direction parameter
            var validDirs = new[]{"xml2hl7","xml2fhir","xml2json","xml2sql","hl72xml","hl72fhir","hl72json","hl72sql"};
            if (!string.IsNullOrEmpty(vm!.Direction) && !validDirs.Contains(vm.Direction))
                return Json(new{success=false,errorMessage=$"Unsupported direction: {vm.Direction}"});

            var outputFmt = (vm!.Direction ?? "xml2hl7") switch {
                    "xml2fhir"  => "FHIRR4",
                    "xml2json"  => "JSON",
                    "xml2sql"   => "SQL",
                    "hl72xml"   => "XML",     // BUG-002: HL7 v2 → XML
                    "hl72fhir"  => "HL7_FHIRR4",   // M-11: HL7 v2 → FHIR R4
                    "hl72json"  => "HL7_JSON",      // M-11: HL7 v2 → JSON
                    "hl72sql"   => "HL7_SQL",       // M-11: HL7 v2 → SQL
                    _           => "HL7v2"
                };

            // BUG-002/M-11: If direction is hl72xml/hl72fhir/hl72json/hl72sql and input looks like HL7 v2 pipe-delimited,
            // validate required fields then convert. For hl72fhir/json/sql: convert to XML first, then run TransformAsync.
            // DEF-30: Strip MLLP framing bytes (0x0B start-block, 0x1C end-block) before StartsWith check
            var rawInputStripped = vm.RawInput?.TrimStart('\u000B').TrimEnd('\u001C', '\r', '\n') ?? "";
            bool isHl7Input = outputFmt == "XML" || outputFmt == "HL7_FHIRR4" || outputFmt == "HL7_JSON" || outputFmt == "HL7_SQL";
            if (isHl7Input && !string.IsNullOrWhiteSpace(rawInputStripped) && rawInputStripped.TrimStart().StartsWith("MSH"))
            {
                // DEF-29: Read field separator from MSH-1 (position 3, 0-based) — may not be '|'
                var rawTrimmed = rawInputStripped.TrimStart();
                char dynFieldSep = rawTrimmed.Length > 3 ? rawTrimmed[3] : '|';

                // DEF-07/08/09/10/11/22/23/24/30: Validate required MSH and PID fields
                var hl7Lines = rawInputStripped.Split(new[]{'\r','\n'}, StringSplitOptions.RemoveEmptyEntries);
                var mshLine  = hl7Lines.FirstOrDefault(l => l.Length > 3 && l[3] == dynFieldSep);
                var pidLine  = hl7Lines.FirstOrDefault(l => l.StartsWith("PID" + dynFieldSep));
                // DEF-33: unknown segment warning (declared here so it stays in scope throughout the block)
                string unknownSegWarning = "";
                // BUG-08-FIX: Pre-extract MSH fields for NACK generation so ALL validation failures return an ACK.
                // These are needed even outside the if(mshLine!=null) block (e.g. PID validation below).
                var mshFouter   = mshLine != null ? mshLine.Split(dynFieldSep) : Array.Empty<string>();
                var msh9outer   = mshFouter.Length > 8  ? mshFouter[8].Trim()  : "";
                var msh10outer  = mshFouter.Length > 9  ? mshFouter[9].Trim()  : "";
                var msh12outer  = mshFouter.Length > 11 ? mshFouter[11].Trim() : "2.5.1";
                if (string.IsNullOrEmpty(msh12outer)) msh12outer = "2.5.1";
                string MakeValNack(string ctrlId, string errMsg) {
                    var nTs  = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                    var sapp = mshFouter.Length > 2 ? mshFouter[2] : "";
                    var sfac = mshFouter.Length > 3 ? mshFouter[3] : "";
                    var msh9ack = !string.IsNullOrEmpty(msh9outer) ? $"ACK^{(msh9outer.Split('^').Length>1?msh9outer.Split('^')[1]:"")}^ACK" : "ACK";
                    return $"MSH|^~\\&|CareConnect|CareConnect|{sapp}|{sfac}|{nTs}||{msh9ack}|{Guid.NewGuid():N}|P|{msh12outer}\r\n"
                         + $"MSA|AR|{ctrlId}|{errMsg}";
                }

                if (mshLine != null)
                {
                    var mshF = mshFouter; // reuse pre-parsed array
                    // MSH-9 (mshF[8] after split, since MSH-1=|, MSH-2=mshF[1]...MSH-9=mshF[8])
                    var msh9 = msh9outer;
                    var msh10early = msh10outer;
                    var msh12early = msh12outer;

                    if (string.IsNullOrEmpty(msh9))
                        return Json(new RunTransformationResult { Success = false,
                            ErrorMessage = "Missing MSH-9 (message type). MSH-9 is required.",
                            Ack = MakeValNack(msh10early, "Missing MSH-9 (message type). MSH-9 is required.") });

                    // Reject unsupported message types
                    var msgType9 = msh9.Split('^')[0];
                    var supportedTypes = new[]{"ADT","DFT","BAR","SIU","ORM","OML","ORU","MFN","ACK","QRY","DSR"};   // BAR and OML are handled by the engine and listed in the designer
                    if (!supportedTypes.Contains(msgType9))
                        return Json(new RunTransformationResult { Success = false,
                            ErrorMessage = $"Unsupported message type '{msgType9}'. Supported: {string.Join(", ", supportedTypes)}.",
                            Ack = MakeValNack(msh10early, $"Unsupported message type '{msgType9}'.") });

                    // MSH-10 (mshF[9])
                    var msh10 = mshF.Length > 9 ? mshF[9].Trim() : "";
                    if (string.IsNullOrEmpty(msh10))
                        return Json(new RunTransformationResult { Success = false,
                            ErrorMessage = "Missing MSH-10 (message control ID). MSH-10 is required.",
                            Ack = MakeValNack("", "Missing MSH-10 (message control ID). MSH-10 is required.") });

                    // MSH-7 timestamp validation (mshF[6])
                    var msh7 = mshF.Length > 6 ? mshF[6].Trim() : "";
                    if (!string.IsNullOrEmpty(msh7))
                    {
                        // HL7 timestamp: YYYYMMDDHHMMSS — basic range check
                        var tsDigits = msh7.Replace("T","").Replace("-","").Replace(":","").Replace("+","").Split('.')[0];
                        if (tsDigits.Length >= 8)
                        {
                            if (!int.TryParse(tsDigits[4..6], out var mon) || mon < 1 || mon > 12)
                                return Json(new RunTransformationResult { Success = false,
                                    ErrorMessage = $"Invalid MSH-7 timestamp '{msh7}': month out of range.",
                                    Ack = MakeValNack(msh10, $"Invalid MSH-7 timestamp: month out of range.") });
                            if (!int.TryParse(tsDigits[6..8], out var day) || day < 1 || day > 31)
                                return Json(new RunTransformationResult { Success = false,
                                    ErrorMessage = $"Invalid MSH-7 timestamp '{msh7}': day out of range.",
                                    Ack = MakeValNack(msh10, $"Invalid MSH-7 timestamp: day out of range.") });
                        }
                        if (tsDigits.Length >= 12)
                        {
                            if (!int.TryParse(tsDigits[8..10], out var hr) || hr > 23)
                                return Json(new RunTransformationResult { Success = false,
                                    ErrorMessage = $"Invalid MSH-7 timestamp '{msh7}': hour out of range.",
                                    Ack = MakeValNack(msh10, $"Invalid MSH-7 timestamp: hour out of range.") });
                            if (!int.TryParse(tsDigits[10..12], out var mn) || mn > 59)
                                return Json(new RunTransformationResult { Success = false,
                                    ErrorMessage = $"Invalid MSH-7 timestamp '{msh7}': minute out of range.",
                                    Ack = MakeValNack(msh10, $"Invalid MSH-7 timestamp: minute out of range.") });
                        }
                    }

                    // MSH-2 encoding chars validation (mshF[1]) — must be ^~\&
                    var msh2 = mshF.Length > 1 ? mshF[1] : "";
                    if (!string.IsNullOrEmpty(msh2) && msh2 != "^~\\&" && msh2 != "^~\\&#")
                        return Json(new RunTransformationResult { Success = false,
                            ErrorMessage = $"Invalid MSH-2 encoding characters '{msh2}'. Expected '^~\\&'.",
                            Ack = MakeValNack(msh10early, $"Invalid MSH-2 encoding characters.") });

                    // MSH-12 version check (mshF[11]) — VAL-12: reject version > 2.x (e.g. 9.9)
                    var msh12 = mshF.Length > 11 ? mshF[11].Trim() : "";
                    if (!string.IsNullOrEmpty(msh12))
                    {
                        // Parse major version number; HL7 v2 valid major versions are 2 only (2.1–2.9)
                        var msh12Major = msh12.Split('.')[0];
                        if (!int.TryParse(msh12Major, out var majorVer) || majorVer < 2 || majorVer > 2)
                            return Json(new RunTransformationResult { Success = false,
                                ErrorMessage = $"Unsupported HL7 version '{msh12}' in MSH-12. Supported: 2.1 – 2.9.",
                                Ack = MakeValNack(msh10early, $"Unsupported HL7 version '{msh12}'.") });
                    }

                    // TRF-05: Accept P (Production), T (Training), and D (Debugging) in MSH-11.
                    // Per HL7 v2 spec §2.9.2, all three are valid processing IDs.
                    var msh11 = mshF.Length > 10 ? mshF[10].Trim() : "";
                    if (!string.IsNullOrEmpty(msh11) && msh11 != "P" && msh11 != "T" && msh11 != "D")
                        return Json(new RunTransformationResult { Success = false,
                            ErrorMessage = $"MSH-11 Processing ID '{msh11}' is not valid. Accepted values: P (Production), T (Training), D (Debugging).",
                            Ack = MakeValNack(msh10early, $"MSH-11 Processing ID must be P, T, or D.") });

                    // DEF-19: Validate MSH-9.2 trigger event is valid for the message type
                    var msh9Parts = msh9.Split('^');
                    var trigEvt = msh9Parts.Length > 1 ? msh9Parts[1].Trim() : "";
                    if (!string.IsNullOrEmpty(trigEvt))
                    {
                        // Expected trigger events per message type (HL7 v2.x table 0003)
                        var validTriggers = new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["ADT"] = new[]{"A01","A02","A03","A04","A05","A06","A07","A08","A09","A10","A11","A12","A13","A14","A15","A16","A17","A18","A19","A20","A21","A22","A23","A24","A25","A26","A27","A28","A29","A30","A31","A32","A33","A34","A35","A36","A37","A38","A39","A40","A41","A42","A43","A44","A45","A46","A47","A48","A49","A50","A51","A52","A53","A54","A55","A60","A61","A62"},
                            ["DFT"] = new[]{"P01","P02","P03","P04","P05","P06","P07","P08","P09","P10","P11","P12"},
                            ["SIU"] = new[]{"S01","S02","S03","S04","S05","S06","S07","S08","S09","S10","S11","S12","S13","S14","S15","S16","S17","S18","S19","S20","S21","S22","S23","S24","S25","S26"},
                            ["ORM"] = new[]{"O01"},
                            ["BAR"] = new[]{"P01","P02","P05","P06","P10","P12"},
                            ["OML"] = new[]{"O21","O33","O35","O39"},
                            ["ORU"] = new[]{"R01","R02","R03","R04","R30","R31","R32","W01","W02"},
                            ["MFN"] = new[]{"M01","M02","M03","M04","M05","M06","M07","M08","M09","M10","M11","M12","M13","M14","M15"},
                        };
                        if (validTriggers.TryGetValue(msh9Parts[0], out var allowed) && !allowed.Contains(trigEvt, StringComparer.OrdinalIgnoreCase))
                            return Json(new RunTransformationResult { Success = false,
                                ErrorMessage = $"Unknown trigger event '{trigEvt}' for message type '{msh9Parts[0]}' (MSH-9.2). Check HL7 table 0003.",
                                Ack = MakeValNack(msh10early, $"Unknown trigger event '{trigEvt}' for {msh9Parts[0]} (MSH-9.2).") });
                    }

                    // DEF-33: Warn on unknown non-Z segments (Z-segments are custom; allowed silently)
                    var knownSegments = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        "MSH","MSA","ERR","BHS","BTS","FHS","FTS","DSC","DSP",
                        "PID","PD1","PV1","PV2","ROL","OBX","OBR","ORC","NTE","TXA",
                        "EVN","NK1","DG1","GT1","IN1","IN2","IN3","PR1","ACC","UB1","UB2",
                        "AL1","IAM","SCH","AIG","AIL","AIP","AIS","RGS","APR","ARQ",
                        "MFI","MFE","STF","PRA","LRL","LDP","LOC",  // BUG-11-FIX: PRA (Practitioner Detail) added
                        "RXA","RXR","RXC","RXE","RXO","RXG","RXD",
                        "CDM","CM0","CM1","CM2","PDC","PCR","PSH","PES","PEO",
                        "FT1","GP1","GP2","BLG","BPO","BPX","BTX","SPM","SAC","SID",
                        "PRT","REL","SFT","UAC","QPD","QAK","QID","QRD","QRF","RDF","RDT","RCP",
                        "ARV","OH1","OH2","OH3","OH4","IVT","ITM","BUI","DON","BPX","BTX"
                    };
                    var unknownSegs = hl7Lines
                        .Select(l => l.Length >= 3 ? l[..3].Trim() : "")
                        .Where(s => !string.IsNullOrEmpty(s) && !s.StartsWith("Z") &&
                               Regex.IsMatch(s, @"^[A-Z][A-Z0-9]{2}$") &&
                               !knownSegments.Contains(s))
                        .Distinct()
                        .ToList();
                    // Non-fatal warning: include in response (not a rejection for compatibility)
                    unknownSegWarning = unknownSegs.Count > 0
                        ? $"WARNING: Unrecognised segment(s) [{string.Join(", ", unknownSegs)}] — treated as custom extensions. "
                        : "";
                }

                // Issue-3: Unknown channel (channelId > 0 but channel not found) → AR NACK
                if (vm!.ChannelId > 0 && !isPreviewMode)
                {
                    try
                    {
                        var chkExists = await _db.Channels.FindAsync(vm.ChannelId);
                        if (chkExists == null)
                        {
                            var noChMshF = (mshLine ?? "").Split(dynFieldSep);
                            var noChCtrl = noChMshF.Length > 9 ? noChMshF[9] : "";
                            var noChTrig = noChMshF.Length > 8 ? (noChMshF[8].Split('^').Length > 1 ? noChMshF[8].Split('^')[1] : "") : "";
                            var noChMsh9 = string.IsNullOrEmpty(noChTrig) ? "ACK" : $"ACK^{noChTrig}^ACK";
                            var noChNak  = !string.IsNullOrEmpty(noChCtrl)
                                ? $"MSH|^~\\&|CareConnect|CareConnect|||{DateTime.UtcNow:yyyyMMddHHmmss}||{noChMsh9}|{Guid.NewGuid():N}|P|2.5.1\rMSA|AR|{noChCtrl}|Unknown channel {vm.ChannelId}."
                                : "";
                            return Json(new RunTransformationResult { Success = false,
                                ErrorMessage = $"Channel {vm.ChannelId} not found. Use a valid channel ID.",
                                Ack = noChNak });
                        }
                    }
                    catch { /* DB not ready */ }
                }

                // DEF-13: Check channel status — Disabled channels must reject incoming messages
                if (vm!.ChannelId > 0)
                {
                    try
                    {
                        var chk13 = await _db.Channels.FindAsync(vm.ChannelId);
                        if (chk13 != null)
                        {
                            var disabledStatuses = new[]{ "Disabled", "Inactive", "Draft" };
                            if (disabledStatuses.Contains(chk13.Status.ToString(), StringComparer.OrdinalIgnoreCase))
                            {
                                // DEF-12: Write failed MessageLog for rejected messages
                                var mshFd = (mshLine ?? "").Split(dynFieldSep);
                                var ctrlD = mshFd.Length > 9 ? mshFd[9] : "";
                                var msgTpD = mshFd.Length > 8 ? mshFd[8].Split('^')[0] : "HL7";
                                try
                                {
                                    _db.MessageLogs.Add(new CareConnect.Models.MessageLog{
                                        ClientId=chk13.ClientId, ChannelId=vm.ChannelId,
                                        MessageId=ctrlD.Length>0?ctrlD:System.Guid.NewGuid().ToString(),
                                        MessageType=msgTpD, TriggerEvent="REJECTED-CHANNEL-DISABLED",
                                        SendingFacility=mshFd.Length>3?mshFd[3]:"",
                                        Status=CareConnect.Models.MessageStatus.Failed,
                                        ReceivedAt=DateTime.UtcNow
                                    });
                                    await _db.SaveChangesAsync();
                                }
                                catch { /* MessageLogs table may not exist yet */ }
                                var disabledTrigEvt = mshFd.Length > 8 ? (mshFd[8].Split('^').Length > 1 ? mshFd[8].Split('^')[1] : "") : "";
                                var disabledAckMsh9 = string.IsNullOrEmpty(disabledTrigEvt) ? "ACK" : $"ACK^{disabledTrigEvt}^ACK";
                                var nakDisabled = !string.IsNullOrEmpty(ctrlD)
                                    ? $"MSH|^~\\&|CareConnect|CareConnect|||{DateTime.UtcNow:yyyyMMddHHmmss}||{disabledAckMsh9}|{Guid.NewGuid():N}|P|2.5.1\rMSA|AR|{ctrlD}|Channel is {chk13.Status} — messages not accepted."
                                    : "";
                                return Json(new RunTransformationResult { Success = false,
                                    ErrorMessage = $"Channel {vm.ChannelId} is {chk13.Status}. Incoming messages are not accepted while the channel is not Active.",
                                    Ack = nakDisabled });
                            }
                        }
                    }
                    catch { /* DB not ready */ }
                }

                // M-19: MSH-3/MSH-4 sender validation — if the channel has AllowedSendingApplication/Facility set,
                //       reject messages that don't match (AR NACK).
                if (vm!.ChannelId > 0 && !isPreviewMode && mshLine != null)
                {
                    try
                    {
                        var chkM19 = await _db.Channels.FindAsync(vm.ChannelId);
                        if (chkM19 != null)
                        {
                            var mshFm19   = mshLine.Split(dynFieldSep);
                            var sndApp19  = mshFm19.Length > 2 ? mshFm19[2].Trim() : "";
                            var sndFac19  = mshFm19.Length > 3 ? mshFm19[3].Trim() : "";
                            var ctrlM19   = mshFm19.Length > 9 ? mshFm19[9] : "";
                            var ver19     = mshFm19.Length > 11 ? mshFm19[11] : "2.5.1";
                            var trig19    = mshFm19.Length > 8 && mshFm19[8].Split('^').Length > 1 ? mshFm19[8].Split('^')[1] : "";
                            var ackM9_19  = string.IsNullOrEmpty(trig19) ? "ACK" : $"ACK^{trig19}^ACK";
                            if (!string.IsNullOrEmpty(chkM19.AllowedSendingApplication) &&
                                !string.Equals(sndApp19, chkM19.AllowedSendingApplication, StringComparison.OrdinalIgnoreCase))
                            {
                                var nak19 = !string.IsNullOrEmpty(ctrlM19)
                                    ? $"MSH|^~\\&|CareConnect|CareConnect|||{DateTime.UtcNow:yyyyMMddHHmmss}||{ackM9_19}|{Guid.NewGuid():N}|P|{ver19}\rMSA|AR|{ctrlM19}|MSH-3 Sending Application '{sndApp19}' not authorised on this channel."
                                    : "";
                                return Json(new RunTransformationResult { Success = false,
                                    ErrorMessage = $"M-19: Sending Application '{sndApp19}' (MSH-3) is not authorised for channel {vm.ChannelId}. Expected: '{chkM19.AllowedSendingApplication}'.",
                                    Ack = nak19 });
                            }
                            if (!string.IsNullOrEmpty(chkM19.AllowedSendingFacility) &&
                                !string.Equals(sndFac19, chkM19.AllowedSendingFacility, StringComparison.OrdinalIgnoreCase))
                            {
                                var nak19f = !string.IsNullOrEmpty(ctrlM19)
                                    ? $"MSH|^~\\&|CareConnect|CareConnect|||{DateTime.UtcNow:yyyyMMddHHmmss}||{ackM9_19}|{Guid.NewGuid():N}|P|{ver19}\rMSA|AR|{ctrlM19}|MSH-4 Sending Facility '{sndFac19}' not authorised on this channel."
                                    : "";
                                return Json(new RunTransformationResult { Success = false,
                                    ErrorMessage = $"M-19: Sending Facility '{sndFac19}' (MSH-4) is not authorised for channel {vm.ChannelId}. Expected: '{chkM19.AllowedSendingFacility}'.",
                                    Ack = nak19f });
                            }
                        }
                    }
                    catch { /* DB not ready */ }
                }

                // DEF-10/11: PID segment required for clinical message types; PID-3 (patient id) required
                var pidRequired = new[]{"ADT","ORU","DFT","SIU"};
                if (mshLine != null && pidRequired.Contains(mshLine.Split(dynFieldSep).ElementAtOrDefault(8)?.Split('^')[0] ?? ""))
                {
                    if (pidLine == null)
                        return Json(new RunTransformationResult { Success = false,
                            ErrorMessage = "Missing PID segment. PID is required for ADT/ORU/DFT/SIU messages.",
                            Ack = MakeValNack(msh10outer, "Missing PID segment.") });
                    var pidF = pidLine.Split(dynFieldSep);
                    var pid3 = pidF.Length > 3 ? pidF[3].Trim() : "";
                    if (string.IsNullOrEmpty(pid3))
                        return Json(new RunTransformationResult { Success = false,
                            ErrorMessage = "Missing PID-3 (patient identifier). PID-3 is required.",
                            Ack = MakeValNack(msh10outer, "Missing PID-3 (patient identifier).") });

                    // DEF-20: Validate PID-8 administrative sex against HL7 table 0001
                    var pid8 = pidF.Length > 8 ? pidF[8].Trim() : "";
                    if (!string.IsNullOrEmpty(pid8))
                    {
                        // HL7 table 0001: F, M, O (Other), U (Unknown), A (Ambiguous), N (Not Applicable)
                        var validGenders = new[]{"F","M","O","U","A","N"};
                        if (!validGenders.Contains(pid8, StringComparer.OrdinalIgnoreCase))
                            return Json(new RunTransformationResult { Success = false,
                                ErrorMessage = $"Invalid PID-8 administrative sex value '{pid8}'. Valid values (HL7 table 0001): F, M, O, U, A, N.",
                                Ack = MakeValNack(msh10outer, $"Invalid PID-8 sex value '{pid8}'.") });
                    }

                    // DEF-32: Reject future date of birth
                    var pid7 = pidF.Length > 7 ? pidF[7].Trim() : "";
                    if (!string.IsNullOrEmpty(pid7) && pid7.Length >= 8)
                    {
                        if (!int.TryParse(pid7[4..6], out var bMon) || bMon < 1 || bMon > 12 ||
                            !int.TryParse(pid7[6..8], out var bDay) || bDay < 1 || bDay > 31)
                            return Json(new RunTransformationResult { Success = false,
                                ErrorMessage = $"Invalid PID-7 date of birth '{pid7}': date out of range.",
                                Ack = MakeValNack(msh10outer, $"Invalid PID-7 DOB: date out of range.") });
                        // DEF-32: future DOB check
                        if (int.TryParse(pid7[..8], out var dobInt))
                        {
                            var today = int.Parse(DateTime.UtcNow.ToString("yyyyMMdd"));
                            if (dobInt > today)
                                return Json(new RunTransformationResult { Success = false,
                                    ErrorMessage = $"Invalid PID-7 date of birth '{pid7}': date of birth cannot be in the future.",
                                    Ack = MakeValNack(msh10outer, $"Invalid PID-7 DOB: cannot be in the future.") });
                        }
                    }

                    // DEF-31: ADT in HL7 v2.5+ requires EVN segment
                    var mshFadtChk = (mshLine ?? "").Split(dynFieldSep);
                    var msgTypAdtChk = mshFadtChk.Length > 8 ? mshFadtChk[8].Split('^')[0] : "";
                    var verAdtChk = mshFadtChk.Length > 11 ? mshFadtChk[11].Trim() : "2.5";
                    if (msgTypAdtChk == "ADT" && !verAdtChk.StartsWith("2.1") && !verAdtChk.StartsWith("2.2") &&
                        !verAdtChk.StartsWith("2.3") && !verAdtChk.StartsWith("2.4"))
                    {
                        var evnLine = hl7Lines.FirstOrDefault(l => l.StartsWith("EVN" + dynFieldSep));
                        if (evnLine == null)
                        {
                            var msh10evn = (mshLine ?? "").Split(dynFieldSep).Length > 9 ? (mshLine ?? "").Split(dynFieldSep)[9] : "";
                            return Json(new RunTransformationResult { Success = false,
                                ErrorMessage = $"ADT message in HL7 v{verAdtChk} requires an EVN segment (Event Type). EVN segment not found.",
                                Ack = MakeValNack(msh10evn, $"ADT message in HL7 v{verAdtChk} requires an EVN segment (Event Type). EVN segment not found.") });
                        }
                    }
                }

                // Issue-4 (hl7 path): A03 (discharge) requires a prior A01 (admit) on same patient+account
                if (!isPreviewMode && vm!.ChannelId > 0 && mshLine != null)
                {
                    var mshFchk4 = mshLine.Split(dynFieldSep);
                    var msgType4 = mshFchk4.Length > 8 ? mshFchk4[8].Split('^')[0] : "";
                    var trigEvt4 = mshFchk4.Length > 8 && mshFchk4[8].Split('^').Length > 1 ? mshFchk4[8].Split('^')[1] : "";
                    if (msgType4 == "ADT" && trigEvt4 == "A03" && pidLine != null)
                    {
                        var pidF4   = pidLine.Split(dynFieldSep);
                        var patMrn4 = pidF4.Length > 3 ? pidF4[3].Trim() : "";
                        if (!string.IsNullOrEmpty(patMrn4))
                        {
                            try
                            {
                                var hasAdmit = await _db.MessageLogs.AnyAsync(m =>
                                    m.ChannelId == vm.ChannelId &&
                                    m.MessageType == "ADT" && m.TriggerEvent == "A01" &&
                                    m.PatientMRN == patMrn4 &&
                                    m.Status != CareConnect.Models.MessageStatus.Failed);
                                if (!hasAdmit)
                                {
                                    var ctrl4   = mshFchk4.Length > 9 ? mshFchk4[9] : "";
                                    var ver4    = mshFchk4.Length > 11 ? mshFchk4[11] : "2.5.1";
                                    var fac4    = mshFchk4.Length > 3 ? mshFchk4[3] : "";
                                    var nak4Msh9 = $"ACK^A03^ACK";
                                    var nak4 = !string.IsNullOrEmpty(ctrl4)
                                        ? $"MSH|^~\\&|CareConnect|CareConnect|{(mshFchk4.Length > 2 ? mshFchk4[2] : "")}|{fac4}|{DateTime.UtcNow:yyyyMMddHHmmss}||{nak4Msh9}|{Guid.NewGuid():N}|P|{ver4}\rMSA|AE|{ctrl4}|Order error: ADT^A03 (discharge) requires a prior ADT^A01 (admit) on this channel."
                                        : "";
                                    return Json(new RunTransformationResult { Success = false,
                                        ErrorMessage = $"Order error: ADT^A03 (discharge) for patient '{patMrn4}' but no prior ADT^A01 (admit) found on this channel. Send A01 first.",
                                        Ack = nak4 });
                                }
                            }
                            catch { /* DB not ready */ }
                        }
                    }
                }

                try
                {
                    var sw2 = System.Diagnostics.Stopwatch.StartNew();
                    var mshF2 = (mshLine ?? "").Split(dynFieldSep);
                    var msgTp = mshF2.Length > 8 ? mshF2[8].Split('^')[0] : "HL7";
                    var ctrl2 = mshF2.Length > 9 ? mshF2[9] : "";
                    var fac2  = mshF2.Length > 3 ? mshF2[3] : "";
                    var ver2  = mshF2.Length > 11 ? mshF2[11] : "2.5.1";
                    var pid3v = pidLine != null ? (pidLine.Split(dynFieldSep).ElementAtOrDefault(3) ?? "") : "";
                    // Honour the channel's "Mask PHI in logs" switch for MRN and audit snippet (default: masked)
                    var maskPhiLog = vm!.ChannelId > 0
                        ? (await _db.Channels.AsNoTracking().Where(c => c.Id == vm.ChannelId)
                              .Select(c => (bool?)c.MaskPhiInLogs).FirstOrDefaultAsync() ?? true)
                        : true;
                    var pid3Log = CareConnect.Services.ConnectorSecurity.MaskMrn(pid3v, maskPhiLog);

                    // DEF-05: ORU requires OBR segment before OBX groups
                    if (msgTp == "ORU")
                    {
                        var obrLine = hl7Lines.FirstOrDefault(l => l.StartsWith("OBR" + dynFieldSep));
                        if (obrLine == null)
                            return Json(new RunTransformationResult { Success = false,
                                ErrorMessage = "ORU message is missing required OBR segment. OBR must precede OBX result segments." });
                    }

                    // DEF-06: SIU requires SCH segment
                    if (msgTp == "SIU")
                    {
                        var schLine = hl7Lines.FirstOrDefault(l => l.StartsWith("SCH" + dynFieldSep));
                        if (schLine == null)
                            return Json(new RunTransformationResult { Success = false,
                                ErrorMessage = "SIU message is missing required SCH segment (Scheduling Activity Information)." });
                    }

                    // PRC-08: Duplicate detection for HL7 v2 path — same control ID on same channel
                    // Issue-2: Only treat as duplicate when the prior log entry Status != Failed (allow retry of failures)
                    // DEF-08: skip dedup in Preview mode (channelId=0) so preview is side-effect free
                    if (!string.IsNullOrEmpty(ctrl2) && vm!.ChannelId > 0 && !isPreviewMode)
                    {
                        try
                        {
                            var isDup = await _db.MessageLogs.AnyAsync(m =>
                                m.ChannelId == vm.ChannelId && m.MessageId == ctrl2 &&
                                m.Status != CareConnect.Models.MessageStatus.Failed);
                            if (isDup)
                            {
                                // Issue-2: Write _DUP_ log entry and return AE NACK
                                var dupTrigEvt2 = mshF2.Length > 8 ? (mshF2[8].Split('^').Length > 1 ? mshF2[8].Split('^')[1] : "") : "";
                                var dupAckMsh9 = string.IsNullOrEmpty(dupTrigEvt2) ? "ACK" : $"ACK^{dupTrigEvt2}^ACK";
                                var dupNak = $"MSH|^~\\&|CareConnect|CareConnect|{(mshF2.Length > 2 ? mshF2[2] : "")}|{fac2}|{DateTime.UtcNow:yyyyMMddHHmmss}||{dupAckMsh9}|{Guid.NewGuid():N}|P|{ver2}\rMSA|AE|{ctrl2}|Duplicate message: control ID '{ctrl2}' has already been processed.";
                                try
                                {
                                    var dupCh = await _db.Channels.FindAsync(vm.ChannelId);
                                    int? dupClientId = dupCh?.ClientId > 0 ? dupCh.ClientId : (int?)null;
                                    _db.MessageLogs.Add(new CareConnect.Models.MessageLog{
                                        ClientId=dupClientId, ChannelId=vm.ChannelId,
                                        MessageId=ctrl2+"_DUP_"+DateTime.UtcNow.Ticks,
                                        MessageType=msgTp, TriggerEvent="DUPLICATE",
                                        SendingFacility=fac2,
                                        Status=CareConnect.Models.MessageStatus.Failed,
                                        ReceivedAt=DateTime.UtcNow
                                    });
                                    await _db.SaveChangesAsync();
                                }
                                catch { /* ignore log failure */ }
                                return Json(new RunTransformationResult { Success = false,
                                    ErrorMessage = $"Duplicate message detected: control ID '{ctrl2}' has already been processed on this channel.",
                                    Ack = dupNak });
                            }
                        }
                        catch { /* MessageLogs may not exist yet */ }
                    }

                    bool maskSsnX = false;
                    try { if (vm!.ChannelId > 0) { var chX = await _db.Channels.FindAsync(vm.ChannelId); maskSsnX = chX != null && !chX.SendSsn; } } catch { }
                    string xmlOut;
                    try { xmlOut = CareConnect.Services.Hl7Processor.Hl7ToCleanXml(rawInputStripped, maskSsnX); }
                    catch { xmlOut = CareConnect.Services.Hl7Processor.Hl7v2ToXml(rawInputStripped); }
                    sw2.Stop();

                    // DEF-21: Audit HL7 v2 inbound (hl72xml) runs — previously not logged
                    // DEF-08: skip all DB writes in Preview mode (channelId=0)
                    if (!isPreviewMode)
                    try
                    {
                        _db.TransformationAuditLogs.Add(new CareConnect.Models.TransformationAuditLog{
                            ChannelId=vm!.ChannelId, MessageType=msgTp, SubMessageType="v2→XML",
                            MessageControlId=ctrl2, PatientMRN=pid3Log, SendingFacility=fac2,
                            TemplateUsed="HL7 v2 XML serialiser", ScriptUsed="Hl7v2ToXml",
                            OutputFormat="XML", Success=true, TransformMs=(int)sw2.ElapsedMilliseconds,
                            InputSnippet=CareConnect.Services.ConnectorSecurity.RedactSnippet(rawInputStripped, maskPhiLog),
                            OutputSnippet=xmlOut.Length>500?xmlOut[..500]:xmlOut
                        });
                        // Also write MessageLog for Monitoring KPIs (hl72xml path).
                        // Skipped for FHIR/JSON/SQL output: those paths log after TransformAsync, and a
                        // pre-written row with the same control ID made the engine's duplicate guard
                        // reject every Run on Channel as "Duplicate message".
                        bool engineLogsItself = outputFmt == "HL7_FHIRR4" || outputFmt == "HL7_JSON" || outputFmt == "HL7_SQL";
                        if (vm!.ChannelId > 0 && !engineLogsItself)
                        {
                            var chk = await _db.Channels.FindAsync(vm.ChannelId);
                            if (chk != null)
                            {
                                // Issue-5: Use nullable ClientId to avoid FK violation for SuperAdmin channels
                                int? chkClientId = chk.ClientId > 0 ? chk.ClientId : (int?)null;
                                _db.MessageLogs.Add(new CareConnect.Models.MessageLog{
                                    ClientId=chkClientId, ChannelId=vm.ChannelId,
                                    MessageId=ctrl2.Length>0?ctrl2:System.Guid.NewGuid().ToString(),
                                    MessageType=msgTp, TriggerEvent="v2→XML",
                                    SendingFacility=fac2, PatientMRN=pid3Log,
                                    Status=CareConnect.Models.MessageStatus.Delivered,
                                    LatencyMs=(int)sw2.ElapsedMilliseconds,
                                    ReceivedAt=DateTime.UtcNow, DeliveredAt=DateTime.UtcNow
                                });
                            }
                        }
                        await _db.SaveChangesAsync();
                    }
                    catch (Exception auditEx)
                    {
                        // Issue-5: Log instead of silently swallowing
                        _logger?.LogWarning(auditEx, "Issue-5: Audit/MessageLog write failed (hl72xml path) for channel {ChannelId}", vm?.ChannelId);
                    }

                    // PRC-10 / Row-15: Generate ACK AA — MSH-9 must be ACK^{trigEvt}^ACK per HL7 v2 spec
                    var ackTs2    = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                    var inTrigEvt = mshF2.Length > 8 ? (mshF2[8].Split('^').Length > 1 ? mshF2[8].Split('^')[1] : "") : "";
                    var ackMsh9   = string.IsNullOrEmpty(inTrigEvt) ? "ACK" : $"ACK^{inTrigEvt}^ACK";
                    var ackMsg    = !string.IsNullOrEmpty(ctrl2)
                        ? $"MSH|^~\\&|CareConnect|CareConnect|{(mshF2.Length > 2 ? mshF2[2] : "")}|{fac2}|{ackTs2}||{ackMsh9}|{System.Guid.NewGuid():N}|P|{ver2}\rMSA|AA|{ctrl2}|Message accepted successfully."
                        : "";

                    // M-11: For hl72fhir / hl72json / hl72sql — pass the ORIGINAL raw HL7 directly to
                    // TransformAsync. The engine runs Hl7v2ToXml + Hl7XmlNormalize internally, so passing
                    // the pre-converted xmlOut (raw <HL7Message> XML) skips normalisation and causes
                    // "Mapping Alert" errors because DemographicEntity/... paths don't exist in that format.
                    if (outputFmt == "HL7_FHIRR4" || outputFmt == "HL7_JSON" || outputFmt == "HL7_SQL")
                    {
                        var innerFmt = outputFmt == "HL7_FHIRR4" ? "FHIRR4" : (outputFmt == "HL7_JSON" ? "JSON" : "SQL");
                        var engineResult = await _engine.TransformAsync(vm!.ChannelId, rawInputStripped, innerFmt);
                        var segCnt2 = hl7Lines.Length;
                        string cStatus2 = "Active", auId2 = "";
                        try
                        {
                            var ch2 = await _db.Channels.FindAsync(vm.ChannelId);
                            cStatus2 = ch2?.Status.ToString() ?? "Active";
                            var lastLog2 = await _db.TransformationAuditLogs
                                .Where(a => a.ChannelId == vm.ChannelId)
                                .OrderByDescending(a => a.Timestamp).FirstOrDefaultAsync();
                            auId2 = lastLog2?.Id.ToString() ?? "";
                        }
                        catch { }
                        // BUG-10-FIX: Warn when the message type detected from MSH-9 differs from the
                        // message type the user selected in the UI dropdown (vm.MessageType).
                        // This prevents silent override — the sender sees a clear warning.
                        var detectedMsgType2 = engineResult.DetectedMessageType ?? msgTp;
                        string typeMismatchWarn = "";
                        if (!string.IsNullOrEmpty(vm.MessageType) &&
                            !string.Equals(vm.MessageType, detectedMsgType2, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(detectedMsgType2, "ADT", StringComparison.OrdinalIgnoreCase)) // ADT is the auto-detected default; skip noise when detection falls back to ADT
                        {
                            typeMismatchWarn = $"NOTE: Selected message type '{vm.MessageType}' differs from MSH-9 detected type '{detectedMsgType2}' — message was processed as '{detectedMsgType2}'. ";
                        }
                        var errMsg2 = !engineResult.Success
                            ? (engineResult.ErrorMessage ?? "")
                            : (typeMismatchWarn + unknownSegWarning);

                        // BUG-03-FIX: Write MessageLog AFTER TransformAsync so the status reflects
                        // the actual result — Delivered on success, Failed on engine error.
                        if (vm!.ChannelId > 0)
                        {
                            try
                            {
                                var chLog3 = await _db.Channels.FindAsync(vm.ChannelId);
                                if (chLog3 != null)
                                {
                                    int? cliId3 = chLog3.ClientId > 0 ? chLog3.ClientId : (int?)null;
                                    _db.MessageLogs.Add(new CareConnect.Models.MessageLog{
                                        ClientId=cliId3, ChannelId=vm.ChannelId,
                                        MessageId=ctrl2.Length>0?ctrl2:System.Guid.NewGuid().ToString(),
                                        MessageType=msgTp, TriggerEvent=$"v2→{innerFmt}",
                                        SendingFacility=fac2, PatientMRN=pid3Log,
                                        Status=engineResult.Success ? CareConnect.Models.MessageStatus.Delivered : CareConnect.Models.MessageStatus.Failed,
                                        LatencyMs=(int)sw2.ElapsedMilliseconds,
                                        ErrorMessage=engineResult.Success?null:engineResult.ErrorMessage,
                                        ReceivedAt=DateTime.UtcNow,
                                        DeliveredAt=engineResult.Success?DateTime.UtcNow:(DateTime?)null
                                    });
                                    await _db.SaveChangesAsync();
                                }
                            }
                            catch (Exception logEx3)
                            {
                                _logger?.LogWarning(logEx3, "BUG-03: MessageLog write failed for channel {ChannelId}", vm.ChannelId);
                            }
                        }

                        return Json(new RunTransformationResult {
                            Success        = engineResult.Success,
                            Output         = engineResult.Output ?? engineResult.ErrorMessage ?? "",
                            ErrorMessage   = errMsg2,
                            DetectedType   = $"HL7v2→{innerFmt}",
                            TemplateUsed   = engineResult.TemplateUsed ?? "Built-in processor",
                            SegmentCount   = segCnt2,
                            ChannelStatus  = cStatus2,
                            AuditLogId     = auId2,
                            Ack            = engineResult.Success ? ackMsg : (engineResult.Ack ?? ""),
                            DeliveryStatus = engineResult.DeliveryStatus ?? ""
                        });
                    }

                    return Json(new RunTransformationResult {
                        Success       = true,
                        Output        = xmlOut,
                        DetectedType  = "HL7v2→XML",
                        TemplateUsed  = "HL7 v2 XML serialiser",
                        SegmentCount  = hl7Lines.Length,
                        TransformMs   = (int)sw2.ElapsedMilliseconds,   // M-20: populate timing
                        ChannelStatus = "Active",
                        AuditLogId    = "",
                        Ack           = ackMsg,
                        // DEF-33: surface unknown-segment warning (non-fatal)
                        ErrorMessage  = unknownSegWarning
                    });
                }
                catch (Exception ex)
                {
                    // PRC-10: Generate NAK AE for HL7 v2 input path errors — Row-15: MSH-9 = ACK^{trigEvt}^ACK
                    var mshFerr   = (mshLine ?? "").Split(dynFieldSep);
                    var ctrlErr   = mshFerr.Length > 9 ? mshFerr[9] : "";
                    var verErr    = mshFerr.Length > 11 ? mshFerr[11] : "2.5.1";
                    var facErr    = mshFerr.Length > 3 ? mshFerr[3] : "";
                    var errTrigEv = mshFerr.Length > 8 ? (mshFerr[8].Split('^').Length > 1 ? mshFerr[8].Split('^')[1] : "") : "";
                    var nakMsh9   = string.IsNullOrEmpty(errTrigEv) ? "ACK" : $"ACK^{errTrigEv}^ACK";
                    var nakMsg    = !string.IsNullOrEmpty(ctrlErr)
                        ? $"MSH|^~\\&|CareConnect|CareConnect|{(mshFerr.Length > 2 ? mshFerr[2] : "")}|{facErr}|{DateTime.UtcNow:yyyyMMddHHmmss}||{nakMsh9}|{System.Guid.NewGuid():N}|P|{verErr}\rMSA|AE|{ctrlErr}|{ex.Message}"
                        : "";
                    // AUD-03: Log failed HL7 v2 runs — DEF-08: skip in Preview mode
                    if (!isPreviewMode)
                    try
                    {
                        _db.TransformationAuditLogs.Add(new CareConnect.Models.TransformationAuditLog{
                            ChannelId=vm!.ChannelId, MessageType="HL7v2", SubMessageType="v2→XML",
                            MessageControlId=ctrlErr, SendingFacility=facErr,
                            TemplateUsed="HL7 v2 XML serialiser", ScriptUsed="Hl7v2ToXml",
                            OutputFormat="XML", Success=false, ErrorDetail=ex.Message,
                            InputSnippet=CareConnect.Services.ConnectorSecurity.RedactSnippet(rawInputStripped, true)
                        });
                        // DEF-12 / Issue-5: Write failed MessageLog for rejected/errored messages
                        if (vm!.ChannelId > 0)
                        {
                            try
                            {
                                var chkErr = await _db.Channels.FindAsync(vm.ChannelId);
                                if (chkErr != null)
                                {
                                    int? errClientId = chkErr.ClientId > 0 ? chkErr.ClientId : (int?)null;
                                    _db.MessageLogs.Add(new CareConnect.Models.MessageLog{
                                        ClientId=errClientId, ChannelId=vm.ChannelId,
                                        MessageId=ctrlErr.Length>0?ctrlErr:Guid.NewGuid().ToString(),
                                        MessageType="HL7v2", TriggerEvent="v2→XML-FAILED",
                                        SendingFacility=facErr,
                                        Status=CareConnect.Models.MessageStatus.Failed,
                                        ReceivedAt=DateTime.UtcNow
                                    });
                                }
                            }
                            catch (Exception chkEx) { _logger?.LogWarning(chkEx, "Issue-5: Failed MessageLog write (v2→XML error path)"); }
                        }
                        await _db.SaveChangesAsync();
                    }
                    catch (Exception auditEx2)
                    {
                        _logger?.LogWarning(auditEx2, "Issue-5: Audit write failed (v2→XML error path) for channel {ChannelId}", vm?.ChannelId);
                    }
                    return Json(new RunTransformationResult { Success = false,
                        ErrorMessage = "HL7→XML conversion failed: " + ex.Message, Ack = nakMsg });
                }
            }

                // TRF-03/TRF-04: When direction is hl72fhir/json/sql but the pasted input is XML
                // (not HL7 v2 — user switched direction without changing sample), outputFmt is still
                // "HL7_FHIRR4" / "HL7_JSON" / "HL7_SQL".  TransformAsync processors only recognise
                // "FHIRR4", "JSON", "SQL" — passing the prefixed form causes them to fall through
                // to HL7 v2 output, producing pipe-delimited text under a FHIR R4 label.
                var innerOutputFmt = outputFmt switch {
                    "HL7_FHIRR4" => "FHIRR4",
                    "HL7_JSON"   => "JSON",
                    "HL7_SQL"    => "SQL",
                    _            => outputFmt
                };
                var result = await _engine.TransformAsync(vm.ChannelId, vm.RawInput, innerOutputFmt);

                var segCount = string.IsNullOrEmpty(result.Output) ? 0
                    : result.Output.Split(new[]{'\r','\n'}, StringSplitOptions.RemoveEmptyEntries).Length;

                string channelStatus = "", auditId = "";
                try
                {
                    var ch = await _db.Channels.FindAsync(vm.ChannelId);
                    channelStatus = ch?.Status.ToString() ?? "";
                    var lastLog = await _db.TransformationAuditLogs
                        .Where(a => a.ChannelId == vm.ChannelId)
                        .OrderByDescending(a => a.Timestamp)
                        .FirstOrDefaultAsync();
                    auditId = lastLog?.Id.ToString() ?? "";
                }
                catch { /* Tables may not exist yet on first run */ }

                return Json(new RunTransformationResult {
                    Success        = result.Success,
                    Output         = result.Output ?? result.ErrorMessage ?? "",
                    ErrorMessage   = result.ErrorMessage ?? "",
                    DetectedType   = result.DetectedMessageType ?? vm.MessageType,
                    TemplateUsed   = result.TemplateUsed ?? "Built-in processor",
                    SegmentCount   = segCount,
                    ChannelStatus  = channelStatus,
                    AuditLogId     = auditId,
                    // DEF-27: Include ACK in response
                    Ack            = result.Ack ?? "",
                    // DEF-16: Include delivery status
                    DeliveryStatus = result.DeliveryStatus ?? ""
                });
            }
            catch (Exception ex)
            {
                return Json(new RunTransformationResult { Success = false, ErrorMessage = "Server error: " + ex.Message });
            }
        }

        // GET /Transformation/AuditLog  — last N audit entries for a channel
        // BUG-TRANS-AUTHZ fix: enforce tenant isolation — a ChannelManager must only see their own channel's audit
        [HttpGet]
        public async Task<IActionResult> AuditLog(int channelId, int take = 25)
        {
            try
            {
                // Tenant guard: verify caller owns this channel (SuperAdmin sees all)
                if (!User.IsInRole("SuperAdmin"))
                {
                    var callerAudit = await _users.GetUserAsync(User);
                    var callerCidAudit = callerAudit?.ClientId;
                    var chAudit = await _db.Channels.FindAsync(channelId);
                    if (chAudit == null || !callerCidAudit.HasValue || chAudit.ClientId != callerCidAudit.Value)
                        return Json(new object[0]);  // return empty — do not reveal cross-tenant data
                }

                var logs = await _db.TransformationAuditLogs
                    .Where(a => a.ChannelId == channelId)
                    .OrderByDescending(a => a.Timestamp)
                    .Take(take)
                    .Select(a => new {
                        a.Id, a.MessageType, a.SubMessageType, a.MessageControlId,
                        a.PatientMRN, a.SendingFacility, a.OutputFormat,
                        a.Success, a.TransformMs, a.ErrorDetail,
                        Timestamp = a.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")
                    })
                    .ToListAsync();
                return Json(logs);
            }
            catch (Exception ex)
            {
                return Json(new[] { new { Error = "Could not load audit log: " + ex.Message } });
            }
        }

        // POST /Transformation/Preview
        // H4: Route through the same RealTimeTransformationEngine as RunTransformation
        //     so Preview and Run always produce identical output.
        [HttpPost]
        public async Task<IActionResult> Preview([FromBody] TransformPreviewVm req)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(req?.RawHl7))
                    return Json(new { error = "Empty message" });

                // H1: Detect obviously invalid XML early so we don't return fake ADT output
                var trimmed = req.RawHl7.TrimStart();
                if (!trimmed.StartsWith("MSH|") && !trimmed.StartsWith("<"))
                    return Json(new { error = "Input is not recognised as XML or HL7 v2." });

                if (!trimmed.StartsWith("MSH|"))
                {
                    try { System.Xml.Linq.XDocument.Parse(trimmed); }
                    catch (System.Xml.XmlException xe)
                    { return Json(new { error = "Invalid XML: " + xe.Message }); }
                }

                // Map the legacy OutputFormat string to the engine's format key
                var fmt = (req.OutputFormat ?? "FHIRR4") switch {
                    "FHIRR4" => "FHIRR4",
                    "JSON"   => "JSON",
                    "SQL"    => "SQL",
                    "HL7v2"  => "HL7v2",
                    _        => "FHIRR4"
                };

                // Use channelId = 0 — the engine falls back to built-in processor
                var result = await _engine.TransformAsync(0, req.RawHl7, fmt);
                if (!result.Success)
                    return Json(new { error = result.ErrorMessage ?? "Transformation failed." });

                return Json(new { output = result.Output });
            }
            catch (Exception ex) { return Json(new { error = ex.Message }); }
        }

        // POST /Transformation/ProxyFetch
        // JS calls this to fetch a remote URL (avoids browser CORS).
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> ProxyFetch([FromBody] ProxyFetchVm req)
        {
            if (string.IsNullOrWhiteSpace(req?.Url) || !Uri.TryCreate(req.Url, UriKind.Absolute, out var uri))
                return Json(new { ok = false, statusCode = 0, error = "Invalid URL" });

            try
            {
                using var http   = new System.Net.Http.HttpClient();
                http.Timeout = TimeSpan.FromSeconds(15);
                var request = new System.Net.Http.HttpRequestMessage(
                    req.Method?.ToUpper() == "POST" ? System.Net.Http.HttpMethod.Post : System.Net.Http.HttpMethod.Get,
                    uri);
                if (!string.IsNullOrWhiteSpace(req.HeaderName) && !string.IsNullOrWhiteSpace(req.HeaderValue))
                    request.Headers.TryAddWithoutValidation(req.HeaderName, req.HeaderValue);

                var resp = await http.SendAsync(request);
                var body = await resp.Content.ReadAsStringAsync();
                return Json(new { ok = resp.IsSuccessStatusCode, statusCode = (int)resp.StatusCode, body, error = resp.IsSuccessStatusCode ? "" : resp.ReasonPhrase });
            }
            catch (Exception ex) { return Json(new { ok = false, statusCode = 0, body = "", error = ex.Message }); }
        }

        // POST /Transformation/ProxyPost
        // JS calls this to deliver transformed output to an outbound API (avoids browser CORS).
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> ProxyPost([FromBody] ProxyPostVm req)
        {
            if (string.IsNullOrWhiteSpace(req?.Url) || !Uri.TryCreate(req.Url, UriKind.Absolute, out var uri))
                return Json(new { ok = false, statusCode = 0, error = "Invalid URL" });

            try
            {
                using var http   = new System.Net.Http.HttpClient();
                http.Timeout = TimeSpan.FromSeconds(20);
                var method  = req.Method?.ToUpper() == "PUT" ? System.Net.Http.HttpMethod.Put : System.Net.Http.HttpMethod.Post;
                var content = new System.Net.Http.StringContent(req.Body ?? "", System.Text.Encoding.UTF8, req.ContentType ?? "text/plain");
                var request = new System.Net.Http.HttpRequestMessage(method, uri) { Content = content };
                if (!string.IsNullOrWhiteSpace(req.HeaderName) && !string.IsNullOrWhiteSpace(req.HeaderValue))
                    request.Headers.TryAddWithoutValidation(req.HeaderName, req.HeaderValue);

                var resp = await http.SendAsync(request);
                var body = await resp.Content.ReadAsStringAsync();
                return Json(new { ok = resp.IsSuccessStatusCode, statusCode = (int)resp.StatusCode, body, error = resp.IsSuccessStatusCode ? "" : resp.ReasonPhrase });
            }
            catch (Exception ex) { return Json(new { ok = false, statusCode = 0, body = "", error = ex.Message }); }
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // MESSAGE BUILDER — Clients define custom message types with field mappings
    // Routes:
    //   GET  /MessageBuilder          → builder UI
    //   POST /MessageBuilder/Build    → produce message string from template + values
    //   POST /MessageBuilder/Save     → persist message template to DB
    //   GET  /MessageBuilder/Templates → list saved templates for the current client
    //   GET  /MessageBuilder/Template/{id} → load a template by ID
    // ══════════════════════════════════════════════════════════════════════════
    // AUTHZ-03: ReadOnly users must not access Message Builder or save schemas
    public class DraftSampleVm { public string? Sample { get; set; } public string? Delimiter { get; set; } public bool HasHeader { get; set; } = true; }

    [Authorize(Roles = "SuperAdmin,ClientAdmin,ChannelManager")]
    public class MessageBuilderController : Controller
    {
        private readonly AppDbContext                   _db;
        private readonly UserManager<ApplicationUser>   _users;
        private readonly IAuditService                  _audit;
        private readonly IConfiguration                 _cfg;

        public MessageBuilderController(AppDbContext db, UserManager<ApplicationUser> users, IAuditService audit, IConfiguration cfg)
        { _db = db; _users = users; _audit = audit; _cfg = cfg; }

        // GET /MessageBuilder
        public IActionResult Index()
        {
            ViewData["Title"] = "Custom Message Builder";
            // The Windows-login option is a testing shortcut; show it only when an admin has switched it on.
            ViewBag.AllowIntegratedDb = _cfg.GetValue<bool>("Security:AllowIntegratedDbAuth");
            return View();
        }

        // POST /MessageBuilder/DraftFromSample
        // Drafts the fields (name, type, DB column) from a client's sample: HL7 v2 message, JSON record or CSV file.
        // Rule based and local: the sample is read, answered and forgotten. Nothing is stored or sent elsewhere.
        [HttpPost, ValidateAntiForgeryToken]
        public IActionResult DraftFromSample([FromBody] DraftSampleVm? vm)
        {
            var text = vm?.Sample;
            if (string.IsNullOrWhiteSpace(text)) return Json(new { ok = false, message = "Paste a sample first." });
            if (text.Length > 200_000) return Json(new { ok = false, message = "The sample is too large (limit 200 KB). Paste the first few records." });
            var r = SchemaDrafter.Draft(text, vm?.Delimiter, vm?.HasHeader ?? true);
            if (r.Fields.Count == 0) return Json(new { ok = false, message = r.Notes.FirstOrDefault() ?? "No fields could be found in that sample." });
            return Json(new
            {
                ok = true, format = r.Format, notes = r.Notes,
                fields = r.Fields.Select(f => new { name = f.Name, type = f.Type, sample = f.Sample, dbCol = f.DbCol, required = f.Required })
            });
        }

        // POST /MessageBuilder/Build
        // Accepts a template + field values and returns the assembled message string.
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Build([FromBody] BuildCustomMessageVm vm)
        {
            if (vm == null || !vm.Segments.Any())
            {
                // DEF-17: audit rejected build attempts
                var uRej  = await _users.GetUserAsync(User);
                await _audit.LogAsync(uRej?.ClientId, uRej?.Id, uRej?.FullName ?? User.Identity?.Name ?? "Unknown",
                    "MsgBuild_Rejected", "No segments provided");
                return Json(new { ok = false, error = "No segments provided." });
            }

            var delim = string.IsNullOrEmpty(vm.Delimiter) ? "|" : vm.Delimiter;
            var lines = new System.Text.StringBuilder();

            foreach (var seg in vm.Segments)
            {
                if (string.IsNullOrWhiteSpace(seg.SegmentName)) continue;
                var fields = seg.Fields ?? new List<string>();
                lines.AppendLine(seg.SegmentName + delim + string.Join(delim, fields));
            }

            var built = lines.ToString().TrimEnd('\r', '\n');
            // DEF-17: audit successful message build
            var uBld = await _users.GetUserAsync(User);
            await _audit.LogAsync(uBld?.ClientId, uBld?.Id, uBld?.FullName ?? User.Identity?.Name ?? "Unknown",
                "MsgBuild_Success", $"Segments:{vm.Segments.Count} Lines:{built.Split('\n').Length}");
            return Json(new { ok = true, message = built, lineCount = built.Split('\n').Length });
        }

        // POST /MessageBuilder/BuildMapped
        // Accepts a mapping-aware payload (produced by the Message Builder JS _mapping envelope)
        // and returns: the flat delimited message, plus a column→value map keyed by target table
        // so the calling system knows exactly which DB column each value belongs in.
        // MAP-API: This is the enforcement point — required fields with no dbCol are rejected here.
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> BuildMapped([FromBody] BuildMappedVm vm)
        {
            if (vm == null || vm.FieldMappings == null || vm.FieldMappings.Count == 0)
                return Json(new { ok = false, error = "No field mappings provided." });

            var user = await _users.GetUserAsync(User);

            // Validate: every entry that declares Required=true must have a DbCol
            var missingCols = vm.FieldMappings
                .Where(kvp => kvp.Value.Required && string.IsNullOrWhiteSpace(kvp.Value.DbCol))
                .Select(kvp => kvp.Key)
                .ToList();

            if (missingCols.Any())
            {
                await _audit.LogAsync(user?.ClientId, user?.Id, user?.FullName ?? User.Identity?.Name ?? "Unknown",
                    "MsgBuild_MappingIncomplete", $"Schema:{vm.SchemaName} MissingCols:{string.Join(",", missingCols)}");
                return Json(new { ok = false, error = "Required fields have no DB column mapping: " + string.Join(", ", missingCols) });
            }

            // Build the flat delimited message (field values in schema order)
            var delim  = string.IsNullOrEmpty(vm.Delimiter) ? "|" : vm.Delimiter;
            var flat   = string.Join(delim, vm.FieldMappings.Values.Select(f => f.Value ?? ""));

            // Group into per-table column→value maps for the receiving system to INSERT/MERGE
            var byTable = new Dictionary<string, Dictionary<string, object?>>(StringComparer.OrdinalIgnoreCase);
            var defaultTable = vm.DefaultTable ?? "JobMessages";
            foreach (var kvp in vm.FieldMappings)
            {
                var fm  = kvp.Value;
                var tbl = !string.IsNullOrWhiteSpace(fm.DbTable) ? fm.DbTable : defaultTable;
                var col = !string.IsNullOrWhiteSpace(fm.DbCol)   ? fm.DbCol   : kvp.Key;
                if (!byTable.ContainsKey(tbl)) byTable[tbl] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                byTable[tbl][col] = fm.Value;
            }

            await _audit.LogAsync(user?.ClientId, user?.Id, user?.FullName ?? User.Identity?.Name ?? "Unknown",
                "MsgBuild_MappedSuccess", $"Schema:{vm.SchemaName} Fields:{vm.FieldMappings.Count} Tables:{byTable.Count}");

            return Json(new { ok = true, flatMessage = flat, tableMap = byTable, schema = vm.SchemaName });
        }

        // POST /MessageBuilder/Save
        // Persists a named template to the MessageTemplates table.
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Save([FromBody] SaveMessageTemplateVm vm)
        {
            if (string.IsNullOrWhiteSpace(vm?.Name))
                return Json(new { ok = false, error = "Template name is required." });

            var user    = await _users.GetUserAsync(User);
            var clientId = user?.ClientId;

            var existing = await _db.MessageTemplates
                .FirstOrDefaultAsync(t => t.Name == vm.Name && t.ClientId == clientId);

            if (existing != null)
            {
                existing.Definition = vm.Definition ?? "";
                existing.UpdatedAt  = DateTime.UtcNow;
            }
            else
            {
                _db.MessageTemplates.Add(new MessageTemplate
                {
                    Name       = vm.Name,
                    MessageType = vm.MessageType ?? "Custom",
                    Delimiter  = vm.Delimiter ?? "|",
                    Description = vm.Description ?? "",
                    Definition = vm.Definition ?? "",
                    ClientId   = clientId,
                    CreatedAt  = DateTime.UtcNow,
                    UpdatedAt  = DateTime.UtcNow
                });
            }

            await _db.SaveChangesAsync();
            // DEF-17: audit template save
            await _audit.LogAsync(clientId, user?.Id, user?.FullName ?? User.Identity?.Name ?? "Unknown",
                existing != null ? "TemplateSave_Updated" : "TemplateSave_Created", $"Name:{vm.Name} Type:{vm.MessageType}");
            return Json(new { ok = true, name = vm.Name });
        }

        // GET /MessageBuilder/Templates
        [HttpGet]
        public async Task<IActionResult> Templates()
        {
            var user     = await _users.GetUserAsync(User);
            var clientId = user?.ClientId;

            var q = _db.MessageTemplates.AsQueryable();
            if (!User.IsInRole("SuperAdmin") && clientId.HasValue)
                q = q.Where(t => t.ClientId == null || t.ClientId == clientId);

            var list = await q.OrderBy(t => t.MessageType).ThenBy(t => t.Name)
                .Select(t => new { t.Id, t.Name, t.MessageType, t.Delimiter, t.Description, t.UpdatedAt })
                .ToListAsync();

            return Json(list);
        }

        // GET /MessageBuilder/Template/{id}
        [HttpGet]
        public async Task<IActionResult> Template(int id)
        {
            var tmpl = await _db.MessageTemplates.FindAsync(id);
            if (tmpl == null) return NotFound();

            var user     = await _users.GetUserAsync(User);
            if (!User.IsInRole("SuperAdmin") && user?.ClientId.HasValue == true && tmpl.ClientId != null && tmpl.ClientId != user.ClientId)
                return Forbid();

            return Json(new { tmpl.Id, tmpl.Name, tmpl.MessageType, tmpl.Delimiter, tmpl.Description, tmpl.Definition });
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // INBOUND API — External clients POST HL7v2, FHIR R4, JSON, or SQL
    // Routes:
    //   POST /api/inbound/hl7v2        → pipe-delimited HL7 v2 → transform → output
    //   POST /api/inbound/fhir         → FHIR R4 Bundle JSON   → transform → output
    //   POST /api/inbound/json         → CareConnect JSON       → transform → output
    //   POST /api/inbound/sql          → SQL INSERT payload     → transform → output
    //   GET  /api/inbound/status/{id}  → poll message log by Id
    // ══════════════════════════════════════════════════════════════════════════
    [ApiController]
    [Route("api/inbound")]
    [Authorize]
    public class InboundApiController : ControllerBase
    {
        private readonly AppDbContext                    _db;
        private readonly RealTimeTransformationEngine    _engine;
        private readonly UserManager<ApplicationUser>    _users;
        private readonly IAuditService                   _audit;

        public InboundApiController(
            AppDbContext db,
            RealTimeTransformationEngine engine,
            UserManager<ApplicationUser> users,
            IAuditService audit)
        {
            _db     = db;
            _engine = engine;
            _users  = users;
            _audit  = audit;
        }

        // ── shared helper ──────────────────────────────────────────────────
        private async Task<IActionResult> ProcessInbound(
            string rawInput,
            string inputFormat,   // "HL7v2" | "FHIRR4" | "JSON" | "SQL"
            int    channelId,
            string outputFormat)  // "HL7v2" | "FHIRR4" | "JSON" | "SQL"
        {
            if (string.IsNullOrWhiteSpace(rawInput))
                return BadRequest(new InboundApiResponse { Success = false, ErrorMessage = "Request body is empty." });

            if (channelId <= 0)
                return BadRequest(new InboundApiResponse { Success = false, ErrorMessage = "channelId header or query param is required." });

            // Tenant guard
            var user = await _users.GetUserAsync(User);
            var channel = await _db.Channels.FindAsync(channelId);
            if (channel == null)
                return NotFound(new InboundApiResponse { Success = false, ErrorMessage = $"Channel {channelId} not found." });
            if (!User.IsInRole("SuperAdmin") && user?.ClientId != null && channel.ClientId != user.ClientId)
                return StatusCode(403, new InboundApiResponse { Success = false, ErrorMessage = "Access denied to this channel." });

            // For FHIR R4, JSON, SQL inputs: convert to ProPM XML first so the engine can process uniformly
            string engineInput = rawInput;
            if (inputFormat != "HL7v2")
            {
                engineInput = ConvertToProPmXml(rawInput, inputFormat);
                if (string.IsNullOrWhiteSpace(engineInput))
                    return UnprocessableEntity(new InboundApiResponse
                    {
                        Success      = false,
                        ErrorMessage = $"Could not parse input as {inputFormat}. Verify the payload structure matches the CareConnect {inputFormat} schema."
                    });
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            TransformationResult result;
            try
            {
                result = await _engine.TransformAsync(channelId, engineInput, outputFormat);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new InboundApiResponse { Success = false, ErrorMessage = "Transform error: " + ex.Message });
            }
            sw.Stop();

            var resp = new InboundApiResponse
            {
                Success        = result.Success,
                Output         = result.Output,
                Ack            = result.Ack,
                DeliveryStatus = result.DeliveryStatus,
                DetectedType   = result.DetectedMessageType ?? "",
                DetectedSubType= result.DetectedSubType    ?? "",
                OutputFormat   = outputFormat,
                InputFormat    = inputFormat,
                ChannelId      = channelId,
                ProcessingMs   = sw.ElapsedMilliseconds,
                ErrorMessage   = result.ErrorMessage
            };

            return result.Success ? Ok(resp) : UnprocessableEntity(resp);
        }

        // BUG-XSS-FHIR fix: escape all user-controlled strings before inserting into XML
        private static string Xe(string? s) =>
            string.IsNullOrEmpty(s) ? "" :
            s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
             .Replace("\"", "&quot;").Replace("'", "&apos;");

        // ── FHIR R4 / JSON / SQL → ProPM XML shim ────────────────────────
        private static string ConvertToProPmXml(string raw, string fmt)
        {
            try
            {
                if (fmt == "FHIRR4" || fmt == "JSON")
                {
                    // Extract key fields from FHIR Bundle or CareConnect JSON envelope
                    using var doc = System.Text.Json.JsonDocument.Parse(raw);
                    var root = doc.RootElement;

                    // Support two shapes:
                    //   1. FHIR R4 Bundle: { "resourceType": "Bundle", "entry": [...] }
                    //   2. CareConnect JSON: { "messageType": "ADT", "subType": "A08", "patient": {...}, ... }
                    if (root.TryGetProperty("resourceType", out var rt) && rt.GetString() == "Bundle")
                        return FhirBundleToProPmXml(root);

                    if (root.TryGetProperty("messageType", out _))
                        return CareConnectJsonToProPmXml(root);

                    return "";
                }

                if (fmt == "SQL")
                {
                    // SQL INSERT payload: INSERT INTO HL7Message (MessageType,SubType,SendingApp,...) VALUES (...)
                    return SqlInsertToProPmXml(raw);
                }

                return "";
            }
            catch { return ""; }
        }

        private static string FhirBundleToProPmXml(System.Text.Json.JsonElement bundle)
        {
            // Extract MessageHeader resource and Patient resource from FHIR Bundle entries
            System.Text.Json.JsonElement? patientRes = null;
            System.Text.Json.JsonElement? msgHeaderRes = null;
            System.Text.Json.JsonElement? obsRes = null;
            System.Text.Json.JsonElement? srRes = null;  // ServiceRequest (ORM)

            if (bundle.TryGetProperty("entry", out var entries))
            {
                foreach (var entry in entries.EnumerateArray())
                {
                    if (!entry.TryGetProperty("resource", out var res)) continue;
                    var resType = res.TryGetProperty("resourceType", out var rp) ? rp.GetString() : "";
                    if (resType == "Patient")        patientRes    = res;
                    if (resType == "MessageHeader")  msgHeaderRes  = res;
                    if (resType == "Observation")    obsRes        = res;
                    if (resType == "ServiceRequest") srRes         = res;
                }
            }

            var sendApp = "FHIR-Client";
            var sendFac = "FHIR-Facility";
            var msgType = "ADT";
            var subType = "A08";
            var ctrlId  = Guid.NewGuid().ToString("N")[..12].ToUpper();

            if (msgHeaderRes.HasValue)
            {
                var mh = msgHeaderRes.Value;
                if (mh.TryGetProperty("source",        out var src) && src.TryGetProperty("name", out var sn)) sendApp = sn.GetString() ?? sendApp;
                if (mh.TryGetProperty("destination",   out var dst) && dst.EnumerateArray().Any())
                {
                    var d0 = dst.EnumerateArray().First();
                    if (d0.TryGetProperty("name", out var dn)) sendFac = dn.GetString() ?? sendFac;
                }
                if (mh.TryGetProperty("eventCoding",   out var ev))
                {
                    if (ev.TryGetProperty("system", out var sys)) { var s = sys.GetString() ?? ""; if (s.Contains("ADT")) msgType = "ADT"; }
                    if (ev.TryGetProperty("code",   out var cd))  subType = cd.GetString() ?? subType;
                }
            }

            // ORU if Observation present, ORM if ServiceRequest present
            if (obsRes.HasValue)   { msgType = "ORU"; subType = "R01"; }
            if (srRes.HasValue)    { msgType = "ORM"; subType = "O01"; }

            var lname = ""; var fname = ""; var dob = ""; var gender = ""; var mrn = "";
            if (patientRes.HasValue)
            {
                var p = patientRes.Value;
                if (p.TryGetProperty("identifier", out var ids) && ids.EnumerateArray().Any())
                    mrn = ids.EnumerateArray().First().TryGetProperty("value", out var iv) ? iv.GetString() ?? "" : "";
                if (p.TryGetProperty("name", out var names) && names.EnumerateArray().Any())
                {
                    var n0 = names.EnumerateArray().First();
                    if (n0.TryGetProperty("family", out var fam)) lname = fam.GetString() ?? "";
                    if (n0.TryGetProperty("given",  out var gvn) && gvn.EnumerateArray().Any())
                        fname = gvn.EnumerateArray().First().GetString() ?? "";
                }
                if (p.TryGetProperty("birthDate", out var bd)) dob = bd.GetString()?.Replace("-","") ?? "";
                if (p.TryGetProperty("gender",    out var gd)) gender = gd.GetString()?.ToUpper().FirstOrDefault().ToString() ?? "U";
            }

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("<Mainroot>");
            sb.AppendLine("  <MessageHeader>");
            sb.AppendLine($"    <SendingApplication>{Xe(sendApp)}</SendingApplication>");
            sb.AppendLine($"    <SendingFacility>{Xe(sendFac)}</SendingFacility>");
            sb.AppendLine("    <MessageType>");
            sb.AppendLine($"      <Message>{Xe(msgType)}</Message>");
            sb.AppendLine($"      <SubMessage>{Xe(subType)}</SubMessage>");
            sb.AppendLine("    </MessageType>");
            sb.AppendLine($"    <MessageControlId>{Xe(ctrlId)}</MessageControlId>");
            sb.AppendLine("    <ProcessingId>P</ProcessingId>");
            sb.AppendLine("    <VersionId>2.5.1</VersionId>");
            sb.AppendLine("  </MessageHeader>");
            sb.AppendLine("  <DemographicEntity><Patient>");
            sb.AppendLine($"    <Account><AccountNumber>{Xe(mrn)}</AccountNumber></Account>");
            sb.AppendLine("    <Person>");
            sb.AppendLine("      <PersonName>");
            sb.AppendLine($"        <LastName>{Xe(lname)}</LastName>");
            sb.AppendLine($"        <FirstName>{Xe(fname)}</FirstName>");
            sb.AppendLine("      </PersonName>");
            sb.AppendLine($"      <DateOfBirth>{Xe(dob)}</DateOfBirth>");
            sb.AppendLine($"      <Gender>{Xe(gender)}</Gender>");
            sb.AppendLine("    </Person>");
            sb.AppendLine("  </Patient></DemographicEntity>");

            if (obsRes.HasValue)
            {
                var obs = obsRes.Value;
                var testCode = ""; var testName = ""; var obsVal = ""; var units = ""; var refRange = ""; var abnFlag = "N";
                if (obs.TryGetProperty("code", out var cd) && cd.TryGetProperty("coding", out var coding) && coding.EnumerateArray().Any())
                {
                    var c0 = coding.EnumerateArray().First();
                    if (c0.TryGetProperty("code",    out var co)) testCode = co.GetString() ?? "";
                    if (c0.TryGetProperty("display", out var di)) testName = di.GetString() ?? "";
                }
                if (obs.TryGetProperty("valueQuantity", out var vq))
                {
                    if (vq.TryGetProperty("value", out var vv)) obsVal = vv.ToString();
                    if (vq.TryGetProperty("unit",  out var vu)) units  = vu.GetString() ?? "";
                }
                if (obs.TryGetProperty("referenceRange", out var rr) && rr.EnumerateArray().Any())
                    if (rr.EnumerateArray().First().TryGetProperty("text", out var rt2)) refRange = rt2.GetString() ?? "";
                if (obs.TryGetProperty("interpretation", out var interp) && interp.EnumerateArray().Any())
                    if (interp.EnumerateArray().First().TryGetProperty("coding", out var ic) && ic.EnumerateArray().Any())
                        if (ic.EnumerateArray().First().TryGetProperty("code", out var ic2)) abnFlag = ic2.GetString() ?? "N";

                sb.AppendLine("  <Observation>");
                sb.AppendLine($"    <OrderedTest><TestCode>{Xe(testCode)}</TestCode><TestName>{Xe(testName)}</TestName></OrderedTest>");
                sb.AppendLine($"    <ObservationDateTime>{DateTime.UtcNow:yyyyMMddHHmmss}</ObservationDateTime>");
                sb.AppendLine("    <Result>");
                sb.AppendLine("      <ValueType>NM</ValueType>");
                sb.AppendLine($"      <TestCode>{Xe(testCode)}</TestCode>");
                sb.AppendLine($"      <ObservationValue>{Xe(obsVal)}</ObservationValue>");
                sb.AppendLine($"      <Units>{Xe(units)}</Units>");
                sb.AppendLine($"      <ReferenceRange>{Xe(refRange)}</ReferenceRange>");
                sb.AppendLine($"      <AbnormalFlag>{Xe(abnFlag)}</AbnormalFlag>");
                sb.AppendLine("      <ObservationStatus>F</ObservationStatus>");
                sb.AppendLine("    </Result>");
                sb.AppendLine("  </Observation>");
            }

            if (srRes.HasValue)
            {
                var sr = srRes.Value;
                var ordCode = ""; var ordName = ""; var ordId = ""; var ordStatus = "NW";
                if (sr.TryGetProperty("code", out var cd) && cd.TryGetProperty("coding", out var coding) && coding.EnumerateArray().Any())
                {
                    var c0 = coding.EnumerateArray().First();
                    if (c0.TryGetProperty("code",    out var co)) ordCode = co.GetString() ?? "";
                    if (c0.TryGetProperty("display", out var di)) ordName = di.GetString() ?? "";
                }
                if (sr.TryGetProperty("identifier", out var ids) && ids.EnumerateArray().Any())
                    ordId = ids.EnumerateArray().First().TryGetProperty("value", out var iv) ? iv.GetString() ?? "" : "";
                if (sr.TryGetProperty("status", out var st)) ordStatus = st.GetString() == "active" ? "NW" : "CA";

                sb.AppendLine("  <Order>");
                sb.AppendLine($"    <PlacerOrderNumber>{Xe(ordId)}</PlacerOrderNumber>");
                sb.AppendLine($"    <OrderedTest><TestCode>{Xe(ordCode)}</TestCode><TestName>{Xe(ordName)}</TestName></OrderedTest>");
                sb.AppendLine($"    <OrderDateTime>{DateTime.UtcNow:yyyyMMddHHmmss}</OrderDateTime>");
                sb.AppendLine($"    <OrderStatus>{Xe(ordStatus)}</OrderStatus>");
                sb.AppendLine("  </Order>");
            }

            sb.AppendLine("</Mainroot>");
            return sb.ToString();
        }

        private static string CareConnectJsonToProPmXml(System.Text.Json.JsonElement root)
        {
            // CareConnect JSON envelope:
            // { "messageType":"ADT","subType":"A08","sendingApp":"X","sendingFacility":"Y",
            //   "controlId":"CTL-001","processingId":"P","version":"2.5.1",
            //   "patient":{ "mrn":"1830","lastName":"Smith","firstName":"John","dob":"19850315","gender":"M",
            //               "address":{"street":"...","city":"...","state":"...","zip":"..."} },
            //   "visit":{ "patientClass":"O","attendingProviderCode":"PRV001" },
            //   "observation":{ "testCode":"CBC","testName":"...","results":[...] },
            //   "order":{ "placerOrderNumber":"ORD-001","testCode":"CBC","orderStatus":"NW" } }

            static string S(System.Text.Json.JsonElement e, string k)
                => e.TryGetProperty(k, out var v) ? v.GetString() ?? "" : "";

            var msgType  = S(root, "messageType");
            var subType  = S(root, "subType");
            var sendApp  = S(root, "sendingApp");
            var sendFac  = S(root, "sendingFacility");
            var ctrlId   = S(root, "controlId");
            if (string.IsNullOrEmpty(ctrlId)) ctrlId = Guid.NewGuid().ToString("N")[..12].ToUpper();
            var procId   = S(root, "processingId"); if (string.IsNullOrEmpty(procId)) procId = "P";
            var version  = S(root, "version");      if (string.IsNullOrEmpty(version)) version = "2.5.1";

            var mrn = ""; var lname = ""; var fname = ""; var dob = ""; var gender = "";
            var street = ""; var city = ""; var state = ""; var zip = "";
            if (root.TryGetProperty("patient", out var pt))
            {
                mrn    = S(pt, "mrn");
                lname  = S(pt, "lastName");
                fname  = S(pt, "firstName");
                dob    = S(pt, "dob");
                gender = S(pt, "gender");
                if (pt.TryGetProperty("address", out var addr))
                {
                    street = S(addr, "street"); city = S(addr, "city");
                    state  = S(addr, "state");  zip  = S(addr, "zip");
                }
            }

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("<Mainroot>");
            sb.AppendLine("  <MessageHeader>");
            sb.AppendLine($"    <SendingApplication>{Xe(sendApp)}</SendingApplication>");
            sb.AppendLine($"    <SendingFacility>{Xe(sendFac)}</SendingFacility>");
            sb.AppendLine("    <MessageType>");
            sb.AppendLine($"      <Message>{Xe(msgType)}</Message>");
            sb.AppendLine($"      <SubMessage>{Xe(subType)}</SubMessage>");
            sb.AppendLine("    </MessageType>");
            sb.AppendLine($"    <MessageControlId>{Xe(ctrlId)}</MessageControlId>");
            sb.AppendLine($"    <ProcessingId>{Xe(procId)}</ProcessingId>");
            sb.AppendLine($"    <VersionId>{Xe(version)}</VersionId>");
            // #4: MRN (PID-3) and Visit/Account number (PID-18) are distinct.
            //     Read visitNumber from JSON "visit.visitNumber"; if absent, auto-generate one
            //     so PID-3 ≠ PID-18 (tester saw both as 1830 when visitNumber was absent).
            var visitNumber = "";
            if (root.TryGetProperty("visit", out var visitPre))
                visitNumber = S(visitPre, "visitNumber");
            if (string.IsNullOrEmpty(visitNumber))
                visitNumber = $"V{ctrlId[..Math.Min(8, ctrlId.Length)]}";

            sb.AppendLine("  </MessageHeader>");
            sb.AppendLine("  <DemographicEntity><Patient>");
            sb.AppendLine($"    <Account><AccountNumber>{Xe(mrn)}</AccountNumber><VisitAccountNumber>{Xe(visitNumber)}</VisitAccountNumber></Account>");
            sb.AppendLine("    <Person>");
            sb.AppendLine("      <PersonName>");
            sb.AppendLine($"        <LastName>{Xe(lname)}</LastName>");
            sb.AppendLine($"        <FirstName>{Xe(fname)}</FirstName>");
            sb.AppendLine("      </PersonName>");
            sb.AppendLine($"      <DateOfBirth>{Xe(dob)}</DateOfBirth>");
            sb.AppendLine($"      <Gender>{Xe(gender)}</Gender>");
            sb.AppendLine("    </Person>");
            if (!string.IsNullOrEmpty(street))
            {
                sb.AppendLine("    <Address>");
                sb.AppendLine($"      <Street1>{Xe(street)}</Street1>");
                sb.AppendLine($"      <City>{Xe(city)}</City>");
                sb.AppendLine($"      <State>{Xe(state)}</State>");
                sb.AppendLine($"      <Zip>{Xe(zip)}</Zip>");
                sb.AppendLine("    </Address>");
            }
            sb.AppendLine("  </Patient></DemographicEntity>");

            if (root.TryGetProperty("visit", out var visit))
            {
                sb.AppendLine("  <Visit>");
                sb.AppendLine($"    <PatientClass>{Xe(S(visit,"patientClass"))}</PatientClass>");
                sb.AppendLine($"    <AttendingProvider><ProviderCode>{Xe(S(visit,"attendingProviderCode"))}</ProviderCode></AttendingProvider>");
                sb.AppendLine("  </Visit>");
            }

            if (root.TryGetProperty("observation", out var obs))
            {
                sb.AppendLine("  <Observation>");
                sb.AppendLine($"    <OrderedTest><TestCode>{Xe(S(obs,"testCode"))}</TestCode><TestName>{Xe(S(obs,"testName"))}</TestName></OrderedTest>");
                sb.AppendLine($"    <ObservationDateTime>{DateTime.UtcNow:yyyyMMddHHmmss}</ObservationDateTime>");
                if (obs.TryGetProperty("results", out var results))
                {
                    foreach (var r in results.EnumerateArray())
                    {
                        sb.AppendLine("    <Result>");
                        sb.AppendLine($"      <ValueType>{Xe(S(r,"valueType"))}</ValueType>");
                        sb.AppendLine($"      <TestCode>{Xe(S(r,"testCode"))}</TestCode>");
                        sb.AppendLine($"      <ObservationValue>{Xe(S(r,"value"))}</ObservationValue>");
                        sb.AppendLine($"      <Units>{Xe(S(r,"units"))}</Units>");
                        sb.AppendLine($"      <ReferenceRange>{Xe(S(r,"referenceRange"))}</ReferenceRange>");
                        sb.AppendLine($"      <AbnormalFlag>{Xe(S(r,"abnormalFlag"))}</AbnormalFlag>");
                        sb.AppendLine("      <ObservationStatus>F</ObservationStatus>");
                        sb.AppendLine("    </Result>");
                    }
                }
                sb.AppendLine("  </Observation>");
            }

            if (root.TryGetProperty("order", out var order))
            {
                sb.AppendLine("  <Order>");
                sb.AppendLine($"    <PlacerOrderNumber>{Xe(S(order,"placerOrderNumber"))}</PlacerOrderNumber>");
                sb.AppendLine($"    <OrderedTest><TestCode>{Xe(S(order,"testCode"))}</TestCode><TestName>{Xe(S(order,"testName"))}</TestName></OrderedTest>");
                sb.AppendLine($"    <OrderDateTime>{DateTime.UtcNow:yyyyMMddHHmmss}</OrderDateTime>");
                sb.AppendLine($"    <OrderStatus>{Xe(S(order,"orderStatus"))}</OrderStatus>");
                sb.AppendLine("  </Order>");
            }

            sb.AppendLine("</Mainroot>");
            return sb.ToString();
        }

        private static string SqlInsertToProPmXml(string sql)
        {
            // Expected format (CareConnect SQL payload):
            // INSERT INTO HL7Message (MessageType,SubType,SendingApp,SendingFacility,ControlId,
            //   PatientMRN,LastName,FirstName,DOB,Gender,TestCode,TestName,ObsValue,Units)
            // VALUES ('ADT','A08','LIS','HOSPITAL','CTL-001','1830','Smith','John','19850315','M','','','','');
            var upper = sql.ToUpperInvariant();
            var valStart = upper.IndexOf("VALUES");
            if (valStart < 0) return "";

            var colStart = upper.IndexOf("(");
            var colEnd   = upper.IndexOf(")");
            var valParen = sql.IndexOf("(", valStart);
            var valEnd   = sql.LastIndexOf(")");

            if (colStart < 0 || colEnd < 0 || valParen < 0 || valEnd < 0) return "";

            var cols = sql.Substring(colStart + 1, colEnd - colStart - 1)
                          .Split(',').Select(c => c.Trim()).ToArray();
            var vals = sql.Substring(valParen + 1, valEnd - valParen - 1)
                          .Split(',').Select(v => v.Trim().Trim('\'')).ToArray();

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Math.Min(cols.Length, vals.Length); i++)
                map[cols[i]] = vals[i];

            static string G(Dictionary<string,string> m, params string[] keys)
            {
                foreach (var k in keys) if (m.TryGetValue(k, out var v) && !string.IsNullOrEmpty(v)) return v;
                return "";
            }

            var ctrlId = G(map, "ControlId", "MessageControlId", "CONTROLID");
            if (string.IsNullOrEmpty(ctrlId)) ctrlId = Guid.NewGuid().ToString("N")[..12].ToUpper();

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("<Mainroot>");
            sb.AppendLine("  <MessageHeader>");
            sb.AppendLine($"    <SendingApplication>{Xe(G(map,"SendingApp","SENDINGAPP"))}</SendingApplication>");
            sb.AppendLine($"    <SendingFacility>{Xe(G(map,"SendingFacility","SENDINGFACILITY"))}</SendingFacility>");
            sb.AppendLine("    <MessageType>");
            sb.AppendLine($"      <Message>{Xe(G(map,"MessageType","MESSAGETYPE"))}</Message>");
            sb.AppendLine($"      <SubMessage>{Xe(G(map,"SubType","SUBTYPE"))}</SubMessage>");
            sb.AppendLine("    </MessageType>");
            sb.AppendLine($"    <MessageControlId>{Xe(ctrlId)}</MessageControlId>");
            sb.AppendLine("    <ProcessingId>P</ProcessingId>");
            sb.AppendLine("    <VersionId>2.5.1</VersionId>");
            sb.AppendLine("  </MessageHeader>");
            sb.AppendLine("  <DemographicEntity><Patient>");
            sb.AppendLine($"    <Account><AccountNumber>{Xe(G(map,"PatientMRN","MRN","PATIENTMRN"))}</AccountNumber></Account>");
            sb.AppendLine("    <Person><PersonName>");
            sb.AppendLine($"      <LastName>{Xe(G(map,"LastName","LASTNAME"))}</LastName>");
            sb.AppendLine($"      <FirstName>{Xe(G(map,"FirstName","FIRSTNAME"))}</FirstName>");
            sb.AppendLine("    </PersonName>");
            sb.AppendLine($"      <DateOfBirth>{Xe(G(map,"DOB","DateOfBirth","DOB"))}</DateOfBirth>");
            sb.AppendLine($"      <Gender>{Xe(G(map,"Gender","GENDER"))}</Gender>");
            sb.AppendLine("    </Person>");
            sb.AppendLine("  </Patient></DemographicEntity>");

            var testCode = G(map, "TestCode","TESTCODE");
            var testName = G(map, "TestName","TESTNAME");
            var obsVal   = G(map, "ObsValue","ObservationValue","OBSVALUE");
            var units    = G(map, "Units","UNITS");
            if (!string.IsNullOrEmpty(testCode))
            {
                sb.AppendLine("  <Observation>");
                sb.AppendLine($"    <OrderedTest><TestCode>{Xe(testCode)}</TestCode><TestName>{Xe(testName)}</TestName></OrderedTest>");
                sb.AppendLine($"    <ObservationDateTime>{DateTime.UtcNow:yyyyMMddHHmmss}</ObservationDateTime>");
                sb.AppendLine("    <Result>");
                sb.AppendLine("      <ValueType>NM</ValueType>");
                sb.AppendLine($"      <TestCode>{Xe(testCode)}</TestCode>");
                sb.AppendLine($"      <ObservationValue>{Xe(obsVal)}</ObservationValue>");
                sb.AppendLine($"      <Units>{Xe(units)}</Units>");
                sb.AppendLine("      <AbnormalFlag>N</AbnormalFlag>");
                sb.AppendLine("      <ObservationStatus>F</ObservationStatus>");
                sb.AppendLine("    </Result>");
                sb.AppendLine("  </Observation>");
            }

            sb.AppendLine("</Mainroot>");
            return sb.ToString();
        }

        // ── Resolve channelId from header or query string ──────────────────
        private int GetChannelId()
        {
            if (Request.Headers.TryGetValue("X-CareConnect-ChannelId", out var hv) && int.TryParse(hv, out var hi)) return hi;
            if (Request.Query.TryGetValue("channelId", out var qv)                 && int.TryParse(qv, out var qi)) return qi;
            return 0;
        }

        private string GetOutputFormat()
        {
            if (Request.Headers.TryGetValue("X-CareConnect-OutputFormat", out var v)) return v.ToString();
            if (Request.Query.TryGetValue("outputFormat", out var q))                  return q.ToString();
            return "HL7v2";
        }

        // ══════════════════════════════════════════════════════════════════════
        // POST /api/inbound/hl7v2
        // Accept: pipe-delimited HL7 v2 message
        // ══════════════════════════════════════════════════════════════════════
        [HttpPost("hl7v2")]
        [Consumes("text/plain", "application/hl7-v2")]
        public async Task<IActionResult> InboundHl7v2()
        {
            using var sr = new System.IO.StreamReader(Request.Body);
            var body = await sr.ReadToEndAsync();
            return await ProcessInbound(body, "HL7v2", GetChannelId(), GetOutputFormat());
        }

        // ══════════════════════════════════════════════════════════════════════
        // POST /api/inbound/fhir
        // Accept: FHIR R4 Bundle (application/fhir+json or application/json)
        // ══════════════════════════════════════════════════════════════════════
        [HttpPost("fhir")]
        [Consumes("application/fhir+json", "application/json")]
        public async Task<IActionResult> InboundFhir()
        {
            using var sr = new System.IO.StreamReader(Request.Body);
            var body = await sr.ReadToEndAsync();
            return await ProcessInbound(body, "FHIRR4", GetChannelId(), GetOutputFormat());
        }

        // ══════════════════════════════════════════════════════════════════════
        // POST /api/inbound/json
        // Accept: CareConnect JSON envelope
        // ══════════════════════════════════════════════════════════════════════
        [HttpPost("json")]
        [Consumes("application/json")]
        public async Task<IActionResult> InboundJson()
        {
            using var sr = new System.IO.StreamReader(Request.Body);
            var body = await sr.ReadToEndAsync();
            return await ProcessInbound(body, "JSON", GetChannelId(), GetOutputFormat());
        }

        // ══════════════════════════════════════════════════════════════════════
        // POST /api/inbound/sql
        // Accept: SQL INSERT payload (text/plain)
        // ══════════════════════════════════════════════════════════════════════
        [HttpPost("sql")]
        [Consumes("text/plain")]
        public async Task<IActionResult> InboundSql()
        {
            using var sr = new System.IO.StreamReader(Request.Body);
            var body = await sr.ReadToEndAsync();
            return await ProcessInbound(body, "SQL", GetChannelId(), GetOutputFormat());
        }

        // ══════════════════════════════════════════════════════════════════════
        // GET /api/inbound/status/{messageId}
        // Poll message log by MessageId (control ID)
        // ══════════════════════════════════════════════════════════════════════
        [HttpGet("status/{messageId}")]
        public async Task<IActionResult> Status(string messageId)
        {
            var user = await _users.GetUserAsync(User);
            var log  = await _db.MessageLogs
                .Where(m => m.MessageId == messageId)
                .OrderByDescending(m => m.ReceivedAt)
                .FirstOrDefaultAsync();

            if (log == null)
                return NotFound(new { success = false, error = $"No message found with control ID '{messageId}'." });

            if (!User.IsInRole("SuperAdmin") && user?.ClientId != null && log.ClientId != user.ClientId)
                return StatusCode(403, new { success = false, error = "Access denied." });

            return Ok(new {
                success        = true,
                messageId      = log.MessageId,
                messageType    = log.MessageType,
                triggerEvent   = log.TriggerEvent,
                status         = log.Status.ToString(),
                latencyMs      = log.LatencyMs,
                retryCount     = log.RetryCount,
                errorMessage   = log.ErrorMessage,
                receivedAt     = EasternTime.Format(log.ReceivedAt),
                deliveredAt    = log.DeliveredAt.HasValue ? EasternTime.Format(log.DeliveredAt.Value) : null
            });
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // MESSAGE RELAY API — used by the Message Builder UI to test connectivity
    // and forward outbound messages to configured destinations.
    //   POST /api/messagerelay/ping  → test reachability of a host
    //   POST /api/messagerelay/send  → forward a payload to a destination
    // MB-02 / MB-05 fixes: these endpoints previously returned 404 (not wired).
    // ══════════════════════════════════════════════════════════════════════════
    [ApiController, Route("api/messagerelay")]
    [Authorize(Roles = "SuperAdmin,ClientAdmin,ChannelManager")]
    public class MessageRelayController : ControllerBase
    {
        private readonly IHttpClientFactory _httpFactory;
        private readonly ILogger<MessageRelayController> _log;
        private readonly AppDbContext _db;
        private readonly UserManager<ApplicationUser> _users;

        public MessageRelayController(IHttpClientFactory httpFactory,
                                      ILogger<MessageRelayController> log,
                                      AppDbContext db,
                                      UserManager<ApplicationUser> users)
        { _httpFactory = httpFactory; _log = log; _db = db; _users = users; }

        // MB-03: Check destination against channel-registered URLs to prevent SSRF
        private async Task<bool> IsAllowedDestinationAsync(string destination)
        {
            var user = await _users.GetUserAsync(User);
            var cid  = user?.ClientId;

            // SuperAdmin may target any registered channel destination
            IQueryable<Channel> query = _db.Channels;
            if (!User.IsInRole("SuperAdmin") && cid.HasValue)
                query = query.Where(c => c.ClientId == cid.Value);

            var allowedUrls = await query
                .Where(c => c.DestinationUrl != null && c.DestinationUrl != "")
                .Select(c => c.DestinationUrl!)
                .ToListAsync();

            if (allowedUrls.Count == 0) return false;

            // Normalise: strip trailing slash for comparison
            var dest = destination.TrimEnd('/').ToLowerInvariant();

            foreach (var url in allowedUrls)
            {
                var norm = url.TrimEnd('/').ToLowerInvariant();
                // For MLLP host:port format, match directly
                if (dest == norm) return true;
                // For HTTP URLs, compare scheme + host + port (ignore path)
                if (Uri.TryCreate(url, UriKind.Absolute, out var u) &&
                    Uri.TryCreate(destination, UriKind.Absolute, out var d))
                {
                    if (string.Equals(u.Host, d.Host, StringComparison.OrdinalIgnoreCase)
                        && u.Port == d.Port
                        && string.Equals(u.Scheme, d.Scheme, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        public class FetchModelRequest { public string Url { get; set; } = ""; public string Method { get; set; } = "GET"; public string? Body { get; set; } public string? AuthHeader { get; set; } }

        // POST /api/messagerelay/fetch-model
        // Message Builder "Import from API": calls the client's GET/POST URL once and returns the JSON sample so the
        // builder can create its fields from it. SSRF guard: registered channel hosts are allowed (local testing);
        // any other host must be https and must resolve only to public addresses.
        [HttpPost("fetch-model"), ValidateAntiForgeryToken]
        public async Task<IActionResult> FetchModel([FromBody] FetchModelRequest req)
        {
            if (req == null || !Uri.TryCreate(req.Url?.Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return Ok(new { ok = false, message = "Enter a full http(s) URL." });

            bool registered = await IsAllowedDestinationAsync(uri.GetLeftPart(UriPartial.Authority));
            if (!registered)
            {
                if (uri.Scheme != Uri.UriSchemeHttps)
                    return Ok(new { ok = false, message = "Only https URLs are allowed for external APIs." });
                try
                {
                    var addrs = uri.HostNameType == UriHostNameType.Dns
                        ? await System.Net.Dns.GetHostAddressesAsync(uri.DnsSafeHost)
                        : new[] { System.Net.IPAddress.Parse(uri.DnsSafeHost) };
                    foreach (var a0 in addrs)
                    {
                        var a = a0.IsIPv4MappedToIPv6 ? a0.MapToIPv4() : a0;
                        var b = a.GetAddressBytes();
                        bool priv = System.Net.IPAddress.IsLoopback(a) || a.IsIPv6LinkLocal || a.IsIPv6SiteLocal ||
                            (b.Length == 4 && (b[0] == 10 || b[0] == 127 || b[0] == 0 ||
                                (b[0] == 169 && b[1] == 254) || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                                (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127))) ||
                            (b.Length == 16 && (b[0] & 0xFE) == 0xFC);
                        if (priv) return Ok(new { ok = false, message = "That address is private or internal and is not allowed." });
                    }
                }
                catch { return Ok(new { ok = false, message = "Could not resolve the host name." }); }
            }

            try
            {
                var client = _httpFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(15);
                var isPost = string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase);
                using var msg = new HttpRequestMessage(isPost ? HttpMethod.Post : HttpMethod.Get, uri);
                msg.Headers.TryAddWithoutValidation("Accept", "application/json");
                if (!string.IsNullOrWhiteSpace(req.AuthHeader))
                {
                    var i = req.AuthHeader.IndexOf(':');
                    if (i > 0) msg.Headers.TryAddWithoutValidation(req.AuthHeader[..i].Trim(), req.AuthHeader[(i + 1)..].Trim());
                }
                if (isPost) msg.Content = new StringContent(req.Body ?? "{}", System.Text.Encoding.UTF8, "application/json");
                using var resp = await client.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead);
                var buf = new byte[262144];
                using var st = await resp.Content.ReadAsStreamAsync();
                int n = 0, r;
                while (n < buf.Length && (r = await st.ReadAsync(buf, n, buf.Length - n)) > 0) n += r;
                var text = System.Text.Encoding.UTF8.GetString(buf, 0, n);
                if (!resp.IsSuccessStatusCode)
                    return Ok(new { ok = false, message = $"The API answered HTTP {(int)resp.StatusCode}." });
                return Ok(new { ok = true, status = (int)resp.StatusCode, body = text });
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "FetchModel failed for {Url}", uri.Host);
                return Ok(new { ok = false, message = "Could not reach the API: " + ex.Message });
            }
        }

        // POST /api/messagerelay/ping
        // BUG-PING-SSRF fix: apply the same allowlist guard as Send — prevents probing internal hosts
        [HttpPost("ping"), ValidateAntiForgeryToken]
        public async Task<IActionResult> Ping([FromBody] RelayPingRequest req)
        {
            if (string.IsNullOrWhiteSpace(req?.Host))
                return BadRequest(new { ok = false, message = "Host is required." });

            if (!await IsAllowedDestinationAsync(req.Host))
            {
                _log.LogWarning("MessageRelay: SSRF blocked on ping — host not in channel allowlist: {Host}", req.Host);
                return BadRequest(new { ok = false, message = "Destination not permitted. Only registered channel endpoints may be pinged." });
            }

            var transport = req.Transport?.ToUpperInvariant() ?? "HTTP";

            if (transport is "MLLP" or "TCP")
            {
                // TCP-level reachability check
                var parts = req.Host.Split(':');
                if (parts.Length < 2 || !int.TryParse(parts[^1], out var tcpPort))
                    return BadRequest(new { ok = false, message = "MLLP host must be in host:port format." });
                var host = string.Join(":", parts[..^1]);
                try
                {
                    using var tcp = new System.Net.Sockets.TcpClient();
                    var cts = new System.Threading.CancellationTokenSource(5000);
                    await tcp.ConnectAsync(host, tcpPort, cts.Token);
                    return Ok(new { ok = true, message = $"TCP connection to {host}:{tcpPort} succeeded." });
                }
                catch (Exception ex)
                {
                    return Ok(new { ok = false, message = $"TCP connection failed: {ex.Message}" });
                }
            }
            else
            {
                // HTTP/HTTPS HEAD ping
                var url = req.Host.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? req.Host : $"https://{req.Host}";
                try
                {
                    var client = _httpFactory.CreateClient();
                    client.Timeout = TimeSpan.FromSeconds(8);
                    using var resp = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, url));
                    // Reachable = server answered with anything below 500 (405/404 on HEAD still prove it is up).
                    // A 5xx means the endpoint is erroring, so do not show a green "Connected".
                    var sc = (int)resp.StatusCode;
                    return Ok(new { ok = sc < 500, statusCode = sc,
                        message = sc < 500 ? $"HTTP {sc} from {url}" : $"server error HTTP {sc} from {url}" });
                }
                catch (Exception ex)
                {
                    return Ok(new { ok = false, message = $"HTTP ping failed: {ex.Message}" });
                }
            }
        }

        // POST /api/messagerelay/send
        [HttpPost("send"), ValidateAntiForgeryToken]
        public async Task<IActionResult> Send([FromBody] RelaySendRequest req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.Destination))
                return BadRequest(new { ok = false, message = "Destination is required." });
            if (string.IsNullOrWhiteSpace(req.Payload))
                return BadRequest(new { ok = false, message = "Payload is required." });

            // MB-03: SSRF guard — only allow destinations registered as channel endpoints
            if (!await IsAllowedDestinationAsync(req.Destination))
            {
                _log.LogWarning("MessageRelay: SSRF blocked — destination not in channel allowlist: {Dest}", req.Destination);
                return BadRequest(new { ok = false, message = "Destination not permitted. Only registered channel endpoints may be used." });
            }

            var transport = req.Transport?.ToUpperInvariant() ?? "HTTP";
            if (transport == "PORT_TCP") transport = "TCP";

            // The builder lists more transports than the relay implements. Say so instead of
            // silently posting the payload over HTTP to a broker or UDP address.
            if (transport is "PORT_UDP" or "AMQP" or "KAFKA" or "FILE")
                return Ok(new { ok = false, message = $"Transport '{req.Transport}' is not supported yet. Use JSON API (HTTP POST) or Port / TCP Socket." });

            try
            {
                if (transport is "MLLP" or "TCP")
                {
                    var tcpDest = (req.Port > 0 && !System.Text.RegularExpressions.Regex.IsMatch(req.Destination, @":\d+$"))
                        ? $"{req.Destination}:{req.Port}" : req.Destination;
                    var parts = tcpDest.Split(':');
                    if (parts.Length < 2 || !int.TryParse(parts[^1], out var tcpPort))
                        return BadRequest(new { ok = false, message = "MLLP destination must be in host:port format." });
                    var host = string.Join(":", parts[..^1]);

                    using var tcp = new System.Net.Sockets.TcpClient();
                    var cts = new System.Threading.CancellationTokenSource(10000);
                    await tcp.ConnectAsync(host, tcpPort, cts.Token);
                    var stream = tcp.GetStream();

                    // Wrap in MLLP framing: 0x0B + data + 0x1C + 0x0D
                    var payload = System.Text.Encoding.UTF8.GetBytes(req.Payload);
                    var framed  = new byte[payload.Length + 3];
                    framed[0] = 0x0B;
                    Array.Copy(payload, 0, framed, 1, payload.Length);
                    framed[^2] = 0x1C;
                    framed[^1] = 0x0D;
                    await stream.WriteAsync(framed);

                    _log.LogInformation("MessageRelay: Sent {Bytes} bytes via MLLP to {Host}:{Port}",
                        payload.Length, host, tcpPort);
                    return Ok(new { ok = true, statusCode = 200,
                        message = $"Sent {payload.Length} bytes via MLLP to {host}:{tcpPort}" });
                }
                else
                {
                    var client = _httpFactory.CreateClient();
                    client.Timeout = TimeSpan.FromSeconds(15);
                    var request = new HttpRequestMessage(HttpMethod.Post, req.Destination)
                    {
                        Content = new StringContent(req.Payload,
                            System.Text.Encoding.UTF8,
                            transport == "JSON_API" ? "application/json" : "text/plain")
                    };
                    // Forward any extra headers supplied by the builder UI
                    if (req.Headers != null)
                        foreach (var kv in req.Headers)
                            if (!string.IsNullOrWhiteSpace(kv.Key) && !kv.Key.Equals("Content-Type",
                                StringComparison.OrdinalIgnoreCase))
                                request.Headers.TryAddWithoutValidation(kv.Key, kv.Value);

                    using var resp = await client.SendAsync(request);
                    var body = await resp.Content.ReadAsStringAsync();
                    _log.LogInformation("MessageRelay: Sent to {Dest}, status {Status}",
                        req.Destination, (int)resp.StatusCode);
                    return Ok(new { ok = resp.IsSuccessStatusCode, statusCode = (int)resp.StatusCode,
                        message = $"HTTP {(int)resp.StatusCode}", response = body[..Math.Min(body.Length, 500)] });
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "MessageRelay send failed to {Dest}", req.Destination);
                return Ok(new { ok = false, message = ex.Message });
            }
        }
    }

    // TST-04: Server-side MLLP test runner — browser cannot open raw TCP connections
    [ApiController, Route("api/mllp")]
    [Authorize(Roles = "SuperAdmin,ClientAdmin,ChannelManager")]
    public class MllpTestController : ControllerBase
    {
        private readonly ILogger<MllpTestController> _log;
        public MllpTestController(ILogger<MllpTestController> log) { _log = log; }

        /// POST /api/mllp/run-tests?host=127.0.0.1&port=2575
        [HttpPost("run-tests")]
        public async Task<IActionResult> RunTests([FromQuery] string host = "127.0.0.1", [FromQuery] int port = 2575)
        {
            var testMessages = new[]
            {
                ("ADT^A01", "MSH|^~\\&|CareConnect|TEST|EHR|HOSP|20240101120000||ADT^A01^ADT_A01|MSG001|P|2.5.1\rEVN|A01|20240101120000\rPID|1||TEST001^^^TEST^MR||Smith^John^A||19800101|M|||123 Main St^^Springfield^IL^62701\rPV1|1|I|1N^101^A"),
                ("ADT^A08", "MSH|^~\\&|CareConnect|TEST|EHR|HOSP|20240101120100||ADT^A08^ADT_A08|MSG002|P|2.5.1\rEVN|A08|20240101120100\rPID|1||TEST001^^^TEST^MR||Smith^John^A||19800101|M\rPV1|1|I"),
                ("ADT^A03", "MSH|^~\\&|CareConnect|TEST|EHR|HOSP|20240101120200||ADT^A03^ADT_A03|MSG003|P|2.5.1\rEVN|A03|20240101120200\rPID|1||TEST001^^^TEST^MR||Smith^John^A||19800101|M\rPV1|1|I")
            };

            // Unique control IDs per run so duplicate detection does not reject re-runs.
            var runTag = DateTime.UtcNow.ToString("HHmmss");
            var results = new List<object>();
            foreach (var (label, rawMsg) in testMessages)
            {
                var msg = System.Text.RegularExpressions.Regex.Replace(rawMsg, @"\|(MSG\d{3})\|", m => "|" + m.Groups[1].Value + "-" + runTag + "|");
                try
                {
                    using var tcp = new System.Net.Sockets.TcpClient();
                    var cts = new System.Threading.CancellationTokenSource(5000);
                    await tcp.ConnectAsync(host, port, cts.Token);
                    var stream = tcp.GetStream();

                    var payload = System.Text.Encoding.UTF8.GetBytes(msg);
                    var framed  = new byte[payload.Length + 3];
                    framed[0] = 0x0B;
                    Array.Copy(payload, 0, framed, 1, payload.Length);
                    framed[^2] = 0x1C;
                    framed[^1] = 0x0D;
                    await stream.WriteAsync(framed);

                    var buf = new byte[4096];
                    stream.ReadTimeout = 3000;
                    int bytesRead = 0;
                    try { bytesRead = await stream.ReadAsync(buf.AsMemory(0, buf.Length)); } catch { /* timeout ok */ }
                    var ack = bytesRead > 0
                        ? System.Text.Encoding.UTF8.GetString(buf, 0, bytesRead).Trim('\u000B','\u001C','\r','\n')
                        : "(no ACK received)";
                    var passed = ack.Contains("MSA|AA") || ack.Contains("MSA|CA");
                    results.Add(new { test = label, passed, ack = ack.Length > 200 ? ack[..200] : ack });
                }
                catch (Exception ex)
                {
                    results.Add(new { test = label, passed = false, ack = $"Error: {ex.Message}" });
                }
            }

            var allPassed = results.All(r => (bool)((dynamic)r).passed);
            return Ok(new { ok = allPassed, results, testedAt = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") + " UTC", host, port });
        }
    }

    public class RelayPingRequest
    {
        public string? Host      { get; set; }
        public string? Transport { get; set; }
    }

    public class RelaySendRequest
    {
        public string?                    Destination { get; set; }
        public string?                    Payload     { get; set; }
        public string?                    Transport   { get; set; }
        public string?                    Schema      { get; set; }
        public string?                    JobId       { get; set; }
        public int                        Port        { get; set; }
        public Dictionary<string,string>? Headers     { get; set; }
    }

    // ── Response DTO ──────────────────────────────────────────────────────────
    public class InboundApiResponse
    {
        public bool    Success         { get; set; }
        public string? Output          { get; set; }
        public string? Ack             { get; set; }
        public string? DeliveryStatus  { get; set; }
        public string  DetectedType    { get; set; } = "";
        public string  DetectedSubType { get; set; } = "";
        public string  OutputFormat    { get; set; } = "";
        public string  InputFormat     { get; set; } = "";
        public int     ChannelId       { get; set; }
        public long    ProcessingMs    { get; set; }
        public string? ErrorMessage    { get; set; }
    }
}
