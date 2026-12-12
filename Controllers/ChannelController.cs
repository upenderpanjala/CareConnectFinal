using CareConnect.Data;
using CareConnect.Models;
using CareConnect.Services;
using CareConnect.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Net.Sockets;

namespace CareConnect.Controllers
{
    [Authorize(Roles = "SuperAdmin,ClientAdmin,ChannelManager")]
    public class ChannelController : Controller
    {
        private readonly AppDbContext                 _db;
        private readonly UserManager<ApplicationUser> _users;
        private readonly IAuditService                _audit;

        private readonly Microsoft.Extensions.Configuration.IConfiguration _cfg;
        private readonly SecretProtector _secrets;

        public ChannelController(AppDbContext db, UserManager<ApplicationUser> users, IAuditService audit,
                                 Microsoft.Extensions.Configuration.IConfiguration cfg, SecretProtector secrets)
        { _db = db; _users = users; _audit = audit; _cfg = cfg; _secrets = secrets; }

        // TC-016/017: Returns null ONLY for SuperAdmin (sees all).
        // ChannelManager/ClientAdmin with no ClientId returns -1 (matches nothing) — not null.
        private async Task<int?> ClientIdAsync()
        {
            if (User.IsInRole("SuperAdmin")) return null;      // null = see all (SuperAdmin only)
            var u = await _users.GetUserAsync(User);
            return u?.ClientId ?? -1;                          // -1 = see nothing (no tenant assigned)
        }

        public async Task<IActionResult> Index()
        {
            ViewData["Title"] = "Channels";
            var cid = await ClientIdAsync();
            var q   = _db.Channels.Include(c => c.Client).AsQueryable();
            if (cid.HasValue) q = q.Where(c => c.ClientId == cid.Value);
            return View(await q.OrderBy(c => c.Client == null ? "" : c.Client.Name).ThenBy(c => c.Name).ToListAsync());
        }

        [HttpGet]
        public async Task<IActionResult> Create()
        {
            ViewData["Title"] = "New Channel";
            await LoadClients();

            // #28: Pre-populate ClientId for ClientAdmin/ChannelManager so the dropdown
            // is pre-selected and the hidden field is set even when only one client is shown.
            // Also surface a friendly error when the user has no tenant assigned.
            var callerCidGet = await ClientIdAsync();
            if (callerCidGet.HasValue && callerCidGet.Value == -1)
            {
                TempData["Error"] = "Your account is not assigned to a client. Contact your administrator.";
                return RedirectToAction("Index");
            }
            var vm = new ChannelVm();
            if (callerCidGet.HasValue)
                vm.ClientId = callerCidGet.Value;   // pre-select the caller's tenant

            // Defaults from appsettings "Mllp" section (inbound port, outbound host:port, TLS)
            if (int.TryParse(_cfg["Mllp:InboundPort"], out var inPort) && inPort is > 0 and <= 65535)
                vm.SourcePort = inPort;
            var outHost = _cfg["Mllp:OutboundHost"];
            if (!string.IsNullOrWhiteSpace(outHost) &&
                int.TryParse(_cfg["Mllp:OutboundPort"], out var outPort) && outPort is > 0 and <= 65535)
            {
                vm.DestProtocol   = TransportProtocol.MLLP;
                vm.DestinationUrl = $"{outHost.Trim()}:{outPort}";
            }
            if (bool.TryParse(_cfg["Mllp:OutboundUseTls"], out var outTls)) vm.MllpDestUseTls = outTls;
            return View(vm);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(ChannelVm vm)
        {
            ViewData["Title"] = "New Channel";

            ValidateConnectorSecurity(vm);
            var transportOffNew = TransportSwitches.CheckSource(_cfg, vm.SourceProtocol);
            if (transportOffNew != null) ModelState.AddModelError("SourceProtocol", transportOffNew);

            // AUTHZ-01: non-SuperAdmin can only create channels for their own client
            var callerCid = await ClientIdAsync();
            if (callerCid.HasValue)
            {
                // callerCid == -1 means non-SuperAdmin with no ClientId assigned — cannot create
                if (callerCid.Value == -1)
                    return Forbid();
                // Force the channel into the caller's tenant regardless of what was posted
                vm.ClientId = callerCid.Value;
            }

            // TC-030: Port range 1–65535 only
            if (vm.SourcePort < 1 || vm.SourcePort > 65535)
                ModelState.AddModelError("SourcePort", "Port must be between 1 and 65535.");

            // TC-031 / DEF-01: Validate destination URL format per protocol.
            // MLLP expects "host:port" (e.g. 127.0.0.1:2575 or myhospital.org:6661).
            // HTTP/HTTPS expect a full URL.
            if (!string.IsNullOrWhiteSpace(vm.DestinationUrl))
            {
                var destIsMllp = vm.DestProtocol == TransportProtocol.MLLP;
                if (destIsMllp)
                {
                    // Accept "host:port" or "mllp://host:port"
                    var mllpAddr = vm.DestinationUrl.Trim();
                    if (mllpAddr.StartsWith("mllp://", StringComparison.OrdinalIgnoreCase))
                        mllpAddr = mllpAddr[7..];
                    var colonIdx = mllpAddr.LastIndexOf(':');
                    bool mllpOk = colonIdx > 0 &&
                        int.TryParse(mllpAddr[(colonIdx + 1)..], out var mllpPort) &&
                        mllpPort > 0 && mllpPort <= 65535 &&
                        mllpAddr[..colonIdx].Trim().Length > 0;
                    if (!mllpOk)
                        ModelState.AddModelError("DestinationUrl",
                            "MLLP destination must be in host:port format (e.g. 127.0.0.1:2575 or myhospital.org:6661).");
                }
                else if (vm.DestProtocol == TransportProtocol.FolderWatch)
                {
                    if (!Path.IsPathFullyQualified(vm.DestinationUrl.Trim()))
                        ModelState.AddModelError("DestinationUrl",
                            "Folder destination must be a full path, e.g. C:\\HL7\\outbound or \\\\server\\share\\hl7.");
                }
                else if (vm.DestProtocol == TransportProtocol.Sftp)
                {
                    if (!(Uri.TryCreate(vm.DestinationUrl.Trim(), UriKind.Absolute, out var sftpUri) &&
                          sftpUri.Scheme.Equals("sftp", StringComparison.OrdinalIgnoreCase) && sftpUri.Host.Length > 0))
                        ModelState.AddModelError("DestinationUrl", "SFTP destination must look like sftp://host:22/remote/folder.");
                    else if (string.IsNullOrWhiteSpace(vm.DestSftpUser))
                        ModelState.AddModelError("DestSftpUser", "SFTP destination needs a username.");
                }
                else if (!(Uri.TryCreate(vm.DestinationUrl, UriKind.Absolute, out var destUri) &&
                          (destUri.Scheme == Uri.UriSchemeHttp || destUri.Scheme == Uri.UriSchemeHttps)))
                {
                    ModelState.AddModelError("DestinationUrl", "Destination URL must be a valid http:// or https:// address.");
                }
            }

            // BUG-03-FIX: Active channels must have a destination URL — without one,
            // messages would be accepted but silently dropped (marked Delivered with no actual delivery).
            if (vm.Status == ChannelStatus.Active && string.IsNullOrWhiteSpace(vm.DestinationUrl))
                ModelState.AddModelError("DestinationUrl",
                    "An Active channel requires a Destination URL. Set a destination or change the status to Inactive.");

            // TC-033: Channel name must be unique within the same client
            if (!string.IsNullOrWhiteSpace(vm.Name))
            {
                var nameExists = await _db.Channels.AnyAsync(c =>
                    c.ClientId == vm.ClientId && c.Name == vm.Name.Trim());
                if (nameExists)
                    ModelState.AddModelError("Name", "A channel with this name already exists for the selected client.");
            }

            // CH-08: Port collision — check globally (ports are OS-level, not per-tenant)
            if (vm.SourcePort > 0)
            {
                var listens = vm.SourceProtocol == TransportProtocol.MLLP || vm.SourceProtocol == TransportProtocol.HttpPost;
                var portInUse = listens && await _db.Channels.AnyAsync(c => c.SourcePort == vm.SourcePort &&
                                    (c.SourceProtocol == TransportProtocol.MLLP || c.SourceProtocol == TransportProtocol.HttpPost));
                if (portInUse)
                    ModelState.AddModelError("SourcePort", "This source port is already in use by another channel. Each channel must listen on a unique port.");
            }

            if (!ModelState.IsValid) { await LoadClients(); return View(vm); }

            if (vm.ContinueToTransform) vm.Status = ChannelStatus.Draft;   // not live until mappings are done
            var ch = new HL7Channel();
            MapVm(vm, ch);
            _db.Channels.Add(ch);
            await _db.SaveChangesAsync();
            await SeedMappings(ch.Id);
            await SeedRules(ch.Id);

            var u = await _users.GetUserAsync(User);
            await _audit.LogAsync(ch.ClientId, u?.Id, u?.FullName, "Create", $"Channel:{ch.Name}");
            if (vm.ContinueToTransform)
            {
                TempData["Success"] = $"Channel '{ch.Name}' saved as Draft. Set up the mapping below, then set the status to Active.";
                return RedirectToAction("Edit", new { id = ch.Id, tab = "transform" });
            }
            TempData["Success"] = $"Channel '{ch.Name}' created.";
            return RedirectToAction("Index");
        }

        [HttpGet]
        public async Task<IActionResult> Edit(int id)
        {
            ViewData["Title"] = "Edit Channel";
            var ch = await _db.Channels
                .Include(c => c.RoutingRules)
                .Include(c => c.FieldMappings)
                .FirstOrDefaultAsync(c => c.Id == id);
            if (ch == null) return NotFound();

            // BUG-007 fix: enforce tenant isolation on Edit GET
            var cid = await ClientIdAsync();
            if (cid.HasValue && ch.ClientId != cid.Value)
                return Forbid();

            await LoadClients();
            return View(ToVm(ch));
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(ChannelVm vm)
        {
            ViewData["Title"] = "Edit Channel";

            ValidateConnectorSecurity(vm);
            var transportOff = TransportSwitches.CheckSource(_cfg, vm.SourceProtocol);
            if (transportOff != null) ModelState.AddModelError("SourceProtocol", transportOff);

            // TC-030: Port range
            if (vm.SourcePort < 1 || vm.SourcePort > 65535)
                ModelState.AddModelError("SourcePort", "Port must be between 1 and 65535.");

            // TC-031 / DEF-01: Destination URL — protocol-aware validation (same as Create)
            if (!string.IsNullOrWhiteSpace(vm.DestinationUrl))
            {
                var destIsMllpEdit = vm.DestProtocol == TransportProtocol.MLLP;
                if (destIsMllpEdit)
                {
                    var mllpAddr = vm.DestinationUrl.Trim();
                    if (mllpAddr.StartsWith("mllp://", StringComparison.OrdinalIgnoreCase))
                        mllpAddr = mllpAddr[7..];
                    var colonIdx = mllpAddr.LastIndexOf(':');
                    bool mllpOk = colonIdx > 0 &&
                        int.TryParse(mllpAddr[(colonIdx + 1)..], out var mllpPort) &&
                        mllpPort > 0 && mllpPort <= 65535 &&
                        mllpAddr[..colonIdx].Trim().Length > 0;
                    if (!mllpOk)
                        ModelState.AddModelError("DestinationUrl",
                            "MLLP destination must be in host:port format (e.g. 127.0.0.1:2575 or myhospital.org:6661).");
                }
                else if (vm.DestProtocol == TransportProtocol.FolderWatch)
                {
                    if (!Path.IsPathFullyQualified(vm.DestinationUrl.Trim()))
                        ModelState.AddModelError("DestinationUrl",
                            "Folder destination must be a full path, e.g. C:\\HL7\\outbound or \\\\server\\share\\hl7.");
                }
                else if (vm.DestProtocol == TransportProtocol.Sftp)
                {
                    if (!(Uri.TryCreate(vm.DestinationUrl.Trim(), UriKind.Absolute, out var sftpUri) &&
                          sftpUri.Scheme.Equals("sftp", StringComparison.OrdinalIgnoreCase) && sftpUri.Host.Length > 0))
                        ModelState.AddModelError("DestinationUrl", "SFTP destination must look like sftp://host:22/remote/folder.");
                    else if (string.IsNullOrWhiteSpace(vm.DestSftpUser))
                        ModelState.AddModelError("DestSftpUser", "SFTP destination needs a username.");
                }
                else if (!(Uri.TryCreate(vm.DestinationUrl, UriKind.Absolute, out var destUri) &&
                          (destUri.Scheme == Uri.UriSchemeHttp || destUri.Scheme == Uri.UriSchemeHttps)))
                {
                    ModelState.AddModelError("DestinationUrl", "Destination URL must be a valid http:// or https:// address.");
                }
            }

            // BUG-03-FIX: Active channels must have a destination URL (Edit path)
            if (vm.Status == ChannelStatus.Active && string.IsNullOrWhiteSpace(vm.DestinationUrl))
                ModelState.AddModelError("DestinationUrl",
                    "An Active channel requires a Destination URL. Set a destination or change the status to Inactive.");

            // TC-033: Duplicate name (excluding self)
            if (!string.IsNullOrWhiteSpace(vm.Name))
            {
                var nameExists = await _db.Channels.AnyAsync(c =>
                    c.ClientId == vm.ClientId && c.Name == vm.Name.Trim() && c.Id != vm.Id);
                if (nameExists)
                    ModelState.AddModelError("Name", "A channel with this name already exists for the selected client.");
            }

            // CH-08: Port collision — check globally, excluding self
            if (vm.SourcePort > 0)
            {
                var listensE = vm.SourceProtocol == TransportProtocol.MLLP || vm.SourceProtocol == TransportProtocol.HttpPost;
                var portInUse = listensE && await _db.Channels.AnyAsync(c =>
                    c.SourcePort == vm.SourcePort && c.Id != vm.Id &&
                    (c.SourceProtocol == TransportProtocol.MLLP || c.SourceProtocol == TransportProtocol.HttpPost));
                if (portInUse)
                    ModelState.AddModelError("SourcePort", "This source port is already in use by another channel. Each channel must listen on a unique port.");
            }

            if (!ModelState.IsValid) { await LoadClients(); return View(vm); }
            var ch = await _db.Channels.FindAsync(vm.Id);
            if (ch == null) return NotFound();

            // BUG-007: tenant check on Edit POST too
            var cidEdit = await ClientIdAsync();
            if (cidEdit.HasValue && ch.ClientId != cidEdit.Value) return Forbid();

            MapVm(vm, ch);
            ch.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            // BUG-022: log the channel update
            var uEdit = await _users.GetUserAsync(User);
            await _audit.LogAsync(ch.ClientId, uEdit?.Id, uEdit?.FullName, "UpdateChannel", $"Channel:{ch.Name}");
            TempData["Success"] = "Channel updated.";
            return RedirectToAction("Index");
        }

        // BUG-008 fix: Delete action (was missing — returns 404)
        // Issue-10: Wrapped in try/catch so FK violations (channel has history) show a
        // friendly message instead of a stack trace.
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var ch = await _db.Channels.FindAsync(id);
            if (ch == null) return NotFound();

            // Tenant check
            var cid = await ClientIdAsync();
            if (cid.HasValue && ch.ClientId != cid.Value) return Forbid();

            try
            {
                // Remove related data
                var mappings = _db.FieldMappings.Where(f => f.ChannelId == id);
                var rules    = _db.RoutingRules.Where(r => r.ChannelId == id);
                var logs     = _db.MessageLogs.Where(m => m.ChannelId == id);
                var auditLogs= _db.TransformationAuditLogs.Where(a => a.ChannelId == id);
                var runtime  = _db.ChannelRuntimes.Where(r => r.ChannelId == id);
                _db.FieldMappings.RemoveRange(mappings);
                _db.RoutingRules.RemoveRange(rules);
                _db.MessageLogs.RemoveRange(logs);
                _db.TransformationAuditLogs.RemoveRange(auditLogs);
                _db.ChannelRuntimes.RemoveRange(runtime);
                _db.Channels.Remove(ch);
                await _db.SaveChangesAsync();

                var u = await _users.GetUserAsync(User);
                await _audit.LogAsync(ch.ClientId, u?.Id, u?.FullName, "DeleteChannel", $"Channel:{ch.Name}");
                TempData["Success"] = $"Channel '{ch.Name}' deleted.";
            }
            catch (Microsoft.EntityFrameworkCore.DbUpdateException dbEx)
            {
                // Issue-10: FK violation means history exists that couldn't be removed
                var inner = dbEx.InnerException?.Message ?? dbEx.Message;
                TempData["Error"] = $"Cannot delete channel '{ch.Name}': it has linked history records that could not be removed. " +
                                    $"Archive or reassign them first. ({(inner.Length > 120 ? inner[..120] + "…" : inner)})";
            }
            catch (Exception ex)
            {
                TempData["Error"] = $"Delete failed: {ex.Message}";
            }
            return RedirectToAction("Index");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SetStatus(int id, string status)
        {
            var ch = await _db.Channels.FindAsync(id);
            if (ch == null) return NotFound();

            // #6: Port-clash check on reactivate — another active channel may already hold this port
            if (status == "Active" && ch.SourcePort > 0)
            {
                var portConflict = await _db.Channels.AnyAsync(c =>
                    c.Id != id &&
                    c.SourcePort == ch.SourcePort &&
                    c.Status == ChannelStatus.Active);
                if (portConflict)
                {
                    TempData["Error"] = $"Cannot activate: port {ch.SourcePort} is already in use by another active channel.";
                    return RedirectToAction("Index");
                }
            }

            // DEF-27: Audit channel status/config changes
            var prevStatus = ch.Status.ToString();
            ch.Status = Enum.Parse<ChannelStatus>(status);
            ch.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            // DEF-27: Write audit log on status change
            var uStatus = await _users.GetUserAsync(User);
            await _audit.LogAsync(ch.ClientId, uStatus?.Id, uStatus?.FullName, "ChannelStatusChange",
                $"Channel:{ch.Name} | Status changed from {prevStatus} to {status}");
            TempData["Success"] = $"Channel set to {status}.";
            return RedirectToAction("Index");
        }

        // ── Routing Rules (AJAX) ──────────────────────────────────────────────
        // BUG-CHAN-TENANT fix: verify channelId belongs to the caller's tenant before writing
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveRules(int channelId, [FromBody] List<RoutingRuleVm> rules)
        {
            var callerRules = await _users.GetUserAsync(User);
            var callerCidR  = callerRules?.ClientId;
            var chRules     = await _db.Channels.FindAsync(channelId);
            if (chRules == null) return Json(new { ok = false, error = "Channel not found" });
            if (!User.IsInRole("SuperAdmin") && (!callerCidR.HasValue || chRules.ClientId != callerCidR.Value))
                return Json(new { ok = false, error = "Access denied" });

            var old = _db.RoutingRules.Where(r => r.ChannelId == channelId);
            _db.RoutingRules.RemoveRange(old);
            if (rules?.Any() == true)
                _db.RoutingRules.AddRange(rules.Select((r, i) => new RoutingRule
                {
                    ChannelId = channelId, Priority = i, Field = r.Field,
                    Operator = r.Operator, Value = r.Value,
                    Destination = r.Destination, IsDefault = r.IsDefault, IsActive = r.IsActive
                }));
            await _db.SaveChangesAsync();
            return Json(new { ok = true });
        }

        // ── Field Mappings (AJAX) ─────────────────────────────────────────────
        // BUG-CHAN-TENANT fix: verify channelId belongs to the caller's tenant before writing
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveMappings(int channelId, [FromBody] List<FieldMappingVm> maps)
        {
            var callerMaps = await _users.GetUserAsync(User);
            var callerCidM = callerMaps?.ClientId;
            var chMaps     = await _db.Channels.FindAsync(channelId);
            if (chMaps == null) return Json(new { ok = false, error = "Channel not found" });
            if (!User.IsInRole("SuperAdmin") && (!callerCidM.HasValue || chMaps.ClientId != callerCidM.Value))
                return Json(new { ok = false, error = "Access denied" });

            var old = _db.FieldMappings.Where(f => f.ChannelId == channelId);
            _db.FieldMappings.RemoveRange(old);
            if (maps?.Any() == true)
                _db.FieldMappings.AddRange(maps.Select((m, i) => new FieldMapping
                {
                    ChannelId = channelId, SourceField = m.SourceField,
                    TargetField = m.TargetField, TransformRule = m.TransformRule, SortOrder = i
                }));
            await _db.SaveChangesAsync();
            return Json(new { ok = true });
        }

        // ── Helpers ───────────────────────────────────────────────────────────
        private void MapVm(ChannelVm vm, HL7Channel ch)
        {
            ch.ClientId = vm.ClientId; ch.Name = vm.Name; ch.Description = vm.Description;
            ch.Status = vm.Status; ch.SourceProtocol = vm.SourceProtocol;
            ch.SourceHost = vm.SourceHost; ch.SourcePort = vm.SourcePort;
            ch.DestProtocol = vm.DestProtocol; ch.DestinationUrl = vm.DestinationUrl;
            ch.InputFormat = vm.InputFormat; ch.OutputFormat = vm.OutputFormat;
            ch.FilterScript = vm.FilterScript; if (vm.TransformerScript != null) ch.TransformerScript = vm.TransformerScript;
            ch.MaxRetries = vm.MaxRetries; ch.RetryDelaySeconds = vm.RetryDelaySeconds;
            ch.BackoffStrategy = vm.BackoffStrategy; ch.MaxRetryDelaySeconds = vm.MaxRetryDelaySeconds;
            ch.EncryptAtRest = vm.EncryptAtRest; ch.AuditAllMessages = vm.AuditAllMessages;
            ch.ValidateFhirProfile = vm.ValidateFhirProfile; ch.MaskPhiInLogs = vm.MaskPhiInLogs;
            ch.HL7Version = vm.HL7Version; ch.FHIRVersion = vm.FHIRVersion;
            ch.AuditRetentionDays = vm.AuditRetentionDays > 0 ? vm.AuditRetentionDays : 2192;
            // Folder transport
            ch.InboundFolderPath         = vm.InboundFolderPath;
            ch.OutboundFolderPath        = vm.OutboundFolderPath;
            ch.ProcessedFolderPath       = vm.ProcessedFolderPath;
            ch.ErrorFolderPath           = vm.ErrorFolderPath;
            ch.FolderPollIntervalSeconds = vm.FolderPollIntervalSeconds;
            // SFTP transport (secrets are only overwritten when a new value is typed)
            ch.SftpHost           = string.IsNullOrWhiteSpace(vm.SftpHost) ? null : vm.SftpHost.Trim();
            ch.SftpPort           = vm.SftpPort > 0 ? vm.SftpPort : 22;
            ch.SftpUser           = string.IsNullOrWhiteSpace(vm.SftpUser) ? null : vm.SftpUser.Trim();
            if (!string.IsNullOrWhiteSpace(vm.SftpPassword))   ch.SftpPassword   = _secrets.Protect(vm.SftpPassword);
            if (!string.IsNullOrWhiteSpace(vm.SftpPrivateKey)) ch.SftpPrivateKey = _secrets.Protect(vm.SftpPrivateKey);
            ch.SftpHostKey        = string.IsNullOrWhiteSpace(vm.SftpHostKey) ? null : vm.SftpHostKey.Trim();
            ch.DestSftpHostKey    = string.IsNullOrWhiteSpace(vm.DestSftpHostKey) ? null : vm.DestSftpHostKey.Trim();
            if (!string.IsNullOrWhiteSpace(vm.DestSftpPrivateKey)) ch.DestSftpPrivateKey = _secrets.Protect(vm.DestSftpPrivateKey);
            ch.SftpInboundPath    = string.IsNullOrWhiteSpace(vm.SftpInboundPath)   ? null : vm.SftpInboundPath.Trim();
            ch.SftpProcessedPath  = string.IsNullOrWhiteSpace(vm.SftpProcessedPath) ? null : vm.SftpProcessedPath.Trim();
            ch.SftpErrorPath      = string.IsNullOrWhiteSpace(vm.SftpErrorPath)     ? null : vm.SftpErrorPath.Trim();
            ch.SftpOutboundPath   = string.IsNullOrWhiteSpace(vm.SftpOutboundPath)  ? null : vm.SftpOutboundPath.Trim();
            // MLLP listener hardening (cert password only overwritten when typed)
            ch.MllpAllowedIps          = string.IsNullOrWhiteSpace(vm.MllpAllowedIps) ? null : vm.MllpAllowedIps.Trim();
            ch.MllpUseTls              = vm.MllpUseTls;
            ch.MllpCertPath            = string.IsNullOrWhiteSpace(vm.MllpCertPath) ? null : vm.MllpCertPath.Trim();
            if (!string.IsNullOrWhiteSpace(vm.MllpCertPassword)) ch.MllpCertPassword = _secrets.Protect(vm.MllpCertPassword);
            ch.MllpMaxConnections      = Math.Max(0, vm.MllpMaxConnections);
            ch.MllpIdleTimeoutSeconds  = Math.Max(0, vm.MllpIdleTimeoutSeconds);
            ch.MllpDestUseTls          = vm.MllpDestUseTls;
            ch.MllpDestSkipCertCheck   = vm.MllpDestSkipCertCheck;
            ch.DestSftpUser            = string.IsNullOrWhiteSpace(vm.DestSftpUser) ? null : vm.DestSftpUser.Trim();
            if (!string.IsNullOrWhiteSpace(vm.DestSftpPassword)) ch.DestSftpPassword = _secrets.Protect(vm.DestSftpPassword);
            // HTTP connectors (tokens only overwritten when typed)
            ch.HttpSourceUrl        = string.IsNullOrWhiteSpace(vm.HttpSourceUrl) ? null : vm.HttpSourceUrl.Trim();
            if (!string.IsNullOrWhiteSpace(vm.SourceHttpAuthToken)) ch.SourceHttpAuthToken = _secrets.Protect(vm.SourceHttpAuthToken.Trim());
            ch.SourceHttpParamName  = string.IsNullOrWhiteSpace(vm.SourceHttpParamName) ? null : vm.SourceHttpParamName.Trim();
            ch.DestHttpAuthHeader   = string.IsNullOrWhiteSpace(vm.DestHttpAuthHeader) ? null : vm.DestHttpAuthHeader.Trim();
            if (!string.IsNullOrWhiteSpace(vm.DestHttpAuthToken)) ch.DestHttpAuthToken = _secrets.Protect(vm.DestHttpAuthToken.Trim());
            ch.DestHttpBodyMode     = vm.DestHttpBodyMode is "Body" or "Parameter" or "File" ? vm.DestHttpBodyMode : null;
            ch.DestHttpParamName    = string.IsNullOrWhiteSpace(vm.DestHttpParamName) ? null : vm.DestHttpParamName.Trim();
            // M-19: sender validation
            ch.AllowedSendingApplication = string.IsNullOrWhiteSpace(vm.AllowedSendingApplication) ? null : vm.AllowedSendingApplication.Trim();
            ch.AllowedSendingFacility    = string.IsNullOrWhiteSpace(vm.AllowedSendingFacility)    ? null : vm.AllowedSendingFacility.Trim();
        }

        private static ChannelVm ToVm(HL7Channel ch) => new()
        {
            Id = ch.Id, ClientId = ch.ClientId, Name = ch.Name, Description = ch.Description,
            HttpSourceUrl = ch.HttpSourceUrl, SourceHttpParamName = ch.SourceHttpParamName,
            DestHttpAuthHeader = ch.DestHttpAuthHeader, DestHttpBodyMode = ch.DestHttpBodyMode, DestHttpParamName = ch.DestHttpParamName,
            Status = ch.Status, SourceProtocol = ch.SourceProtocol,
            SourceHost = ch.SourceHost, SourcePort = ch.SourcePort,
            DestProtocol = ch.DestProtocol, DestinationUrl = ch.DestinationUrl,
            InputFormat = ch.InputFormat, OutputFormat = ch.OutputFormat,
            FilterScript = ch.FilterScript, TransformerScript = ch.TransformerScript,
            MaxRetries = ch.MaxRetries, RetryDelaySeconds = ch.RetryDelaySeconds,
            BackoffStrategy = ch.BackoffStrategy, MaxRetryDelaySeconds = ch.MaxRetryDelaySeconds,
            EncryptAtRest = ch.EncryptAtRest, AuditAllMessages = ch.AuditAllMessages,
            ValidateFhirProfile = ch.ValidateFhirProfile, MaskPhiInLogs = ch.MaskPhiInLogs,
            HL7Version = ch.HL7Version, FHIRVersion = ch.FHIRVersion,
            AuditRetentionDays = ch.AuditRetentionDays,  // DEF-18
            // Folder transport
            InboundFolderPath         = ch.InboundFolderPath,
            OutboundFolderPath        = ch.OutboundFolderPath,
            ProcessedFolderPath       = ch.ProcessedFolderPath,
            ErrorFolderPath           = ch.ErrorFolderPath,
            FolderPollIntervalSeconds = ch.FolderPollIntervalSeconds,
            // SFTP transport (password / key are intentionally not sent back to the browser)
            SftpHost          = ch.SftpHost,
            SftpPort          = ch.SftpPort > 0 ? ch.SftpPort : 22,
            SftpUser          = ch.SftpUser,
            SftpInboundPath   = ch.SftpInboundPath,
            SftpProcessedPath = ch.SftpProcessedPath,
            SftpErrorPath     = ch.SftpErrorPath,
            SftpOutboundPath  = ch.SftpOutboundPath,
            MllpAllowedIps         = ch.MllpAllowedIps,
            MllpUseTls             = ch.MllpUseTls,
            MllpCertPath           = ch.MllpCertPath,
            MllpMaxConnections     = ch.MllpMaxConnections,
            MllpIdleTimeoutSeconds = ch.MllpIdleTimeoutSeconds,
            MllpDestUseTls         = ch.MllpDestUseTls,
            MllpDestSkipCertCheck  = ch.MllpDestSkipCertCheck,
            DestSftpUser           = ch.DestSftpUser,
            DestSftpHostKey        = ch.DestSftpHostKey,
            SftpHostKey            = ch.SftpHostKey,
            // M-19: sender validation
            AllowedSendingApplication = ch.AllowedSendingApplication,
            AllowedSendingFacility    = ch.AllowedSendingFacility,
            RoutingRules = ch.RoutingRules.Select(r => new RoutingRuleVm
            {
                Id=r.Id, ChannelId=r.ChannelId, Priority=r.Priority,
                Field=r.Field, Operator=r.Operator, Value=r.Value,
                Destination=r.Destination, IsDefault=r.IsDefault, IsActive=r.IsActive
            }).OrderBy(r => r.Priority).ToList(),
            FieldMappings = ch.FieldMappings.Select(f => new FieldMappingVm
            {
                Id=f.Id, ChannelId=f.ChannelId, SourceField=f.SourceField,
                TargetField=f.TargetField, TransformRule=f.TransformRule, SortOrder=f.SortOrder
            }).OrderBy(f => f.SortOrder).ToList()
        };

        private async Task SeedMappings(int chId)
        {
            _db.FieldMappings.AddRange(new[]
            {
                new FieldMapping { ChannelId=chId, SourceField="PID.3.1", TargetField="Patient.identifier.value", SortOrder=1 },
                new FieldMapping { ChannelId=chId, SourceField="PID.5.1", TargetField="Patient.name.family",      SortOrder=2 },
                new FieldMapping { ChannelId=chId, SourceField="PID.5.2", TargetField="Patient.name.given[0]",    SortOrder=3 },
                new FieldMapping { ChannelId=chId, SourceField="PID.7.1", TargetField="Patient.birthDate",        TransformRule="YYYYMMDD→YYYY-MM-DD", SortOrder=4 },
                new FieldMapping { ChannelId=chId, SourceField="PID.8",   TargetField="Patient.gender",           TransformRule="M→male, F→female",    SortOrder=5 },
            });
            await _db.SaveChangesAsync();
        }

        private async Task SeedRules(int chId)
        {
            _db.RoutingRules.AddRange(new[]
            {
                new RoutingRule { ChannelId=chId, Priority=1, Field="MSH.9.1", Operator="equals", Value="ADT", Destination="FHIR Server" },
                new RoutingRule { ChannelId=chId, Priority=2, Field="MSH.9.1", Operator="equals", Value="ORU", Destination="FHIR Server" },
                new RoutingRule { ChannelId=chId, Priority=99, IsDefault=true, Destination="Audit DB" },
            });
            await _db.SaveChangesAsync();
        }

        // Security policy for connector settings (paths, hosts, transport encryption).
        private void ValidateConnectorSecurity(ChannelVm vm)
        {
            void Folder(string field, string? value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                var err = ConnectorSecurity.CheckFolder(_cfg, value, out _);
                if (err != null) ModelState.AddModelError(field, err);
            }

            if (vm.SourceProtocol == TransportProtocol.FolderWatch)
            {
                Folder(nameof(vm.InboundFolderPath),   vm.InboundFolderPath);
                Folder(nameof(vm.OutboundFolderPath),  vm.OutboundFolderPath);
                Folder(nameof(vm.ProcessedFolderPath), vm.ProcessedFolderPath);
                Folder(nameof(vm.ErrorFolderPath),     vm.ErrorFolderPath);
            }
            if (vm.SourceProtocol == TransportProtocol.Sftp && !string.IsNullOrWhiteSpace(vm.SftpHost))
            {
                var e = ConnectorSecurity.CheckHost(vm.SftpHost);
                if (e != null) ModelState.AddModelError(nameof(vm.SftpHost), e);
            }

            if (vm.SourceProtocol == TransportProtocol.HttpGet)
            {
                if (!Uri.TryCreate(vm.HttpSourceUrl?.Trim(), UriKind.Absolute, out var gu) ||
                    (gu.Scheme != Uri.UriSchemeHttp && gu.Scheme != Uri.UriSchemeHttps))
                    ModelState.AddModelError(nameof(vm.HttpSourceUrl), "Enter the full http:// or https:// URL that CareConnect should read (GET).");
                else
                {
                    var e = ConnectorSecurity.CheckHttpDestination(_cfg, gu);
                    if (e != null) ModelState.AddModelError(nameof(vm.HttpSourceUrl), e);
                }
            }

            var dest = vm.DestinationUrl?.Trim();
            if (string.IsNullOrEmpty(dest)) return;
            switch (vm.DestProtocol)
            {
                case TransportProtocol.FolderWatch:
                    Folder(nameof(vm.DestinationUrl), dest);
                    break;
                case TransportProtocol.Sftp:
                    if (Uri.TryCreate(dest, UriKind.Absolute, out var su) && su.Host.Length > 0)
                    {
                        var e = ConnectorSecurity.CheckHost(su.Host);
                        if (e != null) ModelState.AddModelError(nameof(vm.DestinationUrl), e);
                    }
                    break;
                case TransportProtocol.MLLP:
                {
                    var a = dest.StartsWith("mllp://", StringComparison.OrdinalIgnoreCase) ? dest[7..] : dest;
                    var ci = a.LastIndexOf(':');
                    if (ci > 0)
                    {
                        var e = ConnectorSecurity.CheckMllpDestination(_cfg, a[..ci].Trim(), vm.MllpDestUseTls);
                        if (e != null) ModelState.AddModelError(nameof(vm.DestinationUrl), e);
                    }
                    break;
                }
                case TransportProtocol.HttpPost:
                case TransportProtocol.HttpGet:
                    if (Uri.TryCreate(dest, UriKind.Absolute, out var hu) &&
                        (hu.Scheme == Uri.UriSchemeHttp || hu.Scheme == Uri.UriSchemeHttps))
                    {
                        var e = ConnectorSecurity.CheckHttpDestination(_cfg, hu);
                        if (e != null) ModelState.AddModelError(nameof(vm.DestinationUrl), e);
                    }
                    break;
            }
        }

        private async Task AuditConnectorTestAsync(string action, string details, bool ok)
        {
            try
            {
                _db.AuditLogs.Add(new AuditLog
                {
                    UserId    = _users.GetUserId(User),
                    UserName  = User.Identity?.Name,
                    Action    = action,
                    Resource  = "Channel connector test",
                    Details   = details.Length > 1000 ? details[..1000] : details,
                    IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                    Success   = ok,
                    Timestamp = DateTime.UtcNow
                });
                await _db.SaveChangesAsync();
            }
            catch { /* auditing must never break the test */ }
        }

        // Source connector test: can this channel actually receive / read what it is configured for?
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> TestSource([FromBody] TestSourceVm vm)
        {
            if (vm == null) return Json(new { ok = false, message = "No data." });
            var proto = (vm.Protocol ?? "").Trim();

            // Security: same policy as saving (paths inside allowed roots, no forbidden hosts).
            string? policy = null;
            if (proto == "FolderWatch") policy = ConnectorSecurity.CheckFolder(_cfg, vm.InboundFolder, out _);
            else if (proto == "Sftp")   policy = ConnectorSecurity.CheckHost(vm.SftpHost);
            if (policy != null)
            {
                await AuditConnectorTestAsync("SOURCE_TEST_BLOCKED", $"{proto}: {policy}", false);
                return Json(new { ok = false, message = "✗ " + policy });
            }
            await AuditConnectorTestAsync("SOURCE_TEST", $"{proto} port={vm.Port} host={vm.SftpHost} folder={vm.InboundFolder}", true);
            try
            {
                switch (proto)
                {
                    case "HttpGet":
                    {
                        if (!Uri.TryCreate((vm.HttpUrl ?? "").Trim(), UriKind.Absolute, out var gu) ||
                            (gu.Scheme != Uri.UriSchemeHttp && gu.Scheme != Uri.UriSchemeHttps))
                            return Json(new { ok = false, message = "✗ Enter the full http:// or https:// URL to read." });
                        var gp = ConnectorSecurity.CheckHttpDestination(_cfg, gu);
                        if (gp != null) return Json(new { ok = false, message = "✗ " + gp });
                        var scopeG = ConnectorSecurity.IsLocalOrPrivateHost(gu.Host) ? "private network" : "public internet";
                        using var gh = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) };
                        using var greq = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, gu);
                        HttpDelivery.AddAuth(greq, null, string.IsNullOrWhiteSpace(vm.HttpToken)
                            ? (vm.ChannelId != null ? _secrets.Unprotect((await _db.Channels.AsNoTracking().Where(c => c.Id == vm.ChannelId).Select(c => c.SourceHttpAuthToken).FirstOrDefaultAsync())) : null)
                            : vm.HttpToken);
                        var gsw = System.Diagnostics.Stopwatch.StartNew();
                        using var gr = await gh.SendAsync(greq, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
                        var code = (int)gr.StatusCode;
                        var okG = gr.IsSuccessStatusCode;
                        var hint = code == 401 || code == 403 ? " The server wants an access token — enter it above."
                                 : code == 404 ? " Nothing there yet; CareConnect treats this as 'no new message'." : "";
                        var plain = gu.Scheme == Uri.UriSchemeHttp && scopeG == "public internet" ? " ⚠ Plain http:// on the public internet is not encrypted." : "";
                        return Json(new { ok = okG || code == 404 || code == 204, message = $"{(okG || code == 404 || code == 204 ? "✓" : "✗")} GET {gu.Host} returned {code} {gr.ReasonPhrase} ({scopeG}, {gsw.ElapsedMilliseconds} ms).{hint}{plain}" });
                    }
                    case "MLLP":
                    case "HttpPost":
                    {
                        if (vm.Port < 1 || vm.Port > 65535)
                            return Json(new { ok = false, message = "✗ Port must be between 1 and 65535." });
                        if (vm.Port == 5000 || vm.Port == 5001)
                            return Json(new { ok = false, message = $"✗ Port {vm.Port} is the CareConnect web app's own port. Choose another." });
                        var dup = await _db.Channels.AnyAsync(c => c.SourcePort == vm.Port && (vm.ChannelId == null || c.Id != vm.ChannelId));
                        if (dup)
                            return Json(new { ok = false, message = $"✗ Another channel already listens on port {vm.Port}." });
                        if (proto == "MLLP" && vm.UseTls && (string.IsNullOrWhiteSpace(vm.CertPath) || !System.IO.File.Exists(vm.CertPath.Trim())))
                            return Json(new { ok = false, message = "✗ TLS is required but the certificate (.pfx) file was not found." });

                        var bind = System.Net.IPAddress.Any;
                        var configured = _cfg["Mllp:BindAddress"];
                        if (System.Net.IPAddress.TryParse(configured, out var cfgIp)) bind = cfgIp;
                        if (System.Net.IPAddress.TryParse(vm.Host?.Trim(), out var listenIp)) bind = listenIp;   // the IP the client chose
                        try
                        {
                            var probe = new TcpListener(bind, vm.Port);
                            probe.Start();
                            probe.Stop();
                        }
                        catch (SocketException sx)
                        {
                            // In Edit, an already-running listener of this same channel is fine.
                            bool mine = vm.ChannelId != null &&
                                        await _db.Channels.AnyAsync(c => c.Id == vm.ChannelId && c.SourcePort == vm.Port && c.Status == ChannelStatus.Active);
                            if (mine) return Json(new { ok = true, message = $"✓ Port {vm.Port} is already being listened on by this channel." });
                            return Json(new { ok = false, message = $"✗ Cannot listen on {bind}:{vm.Port} — {sx.Message}. The port may be in use or need administrator rights." });
                        }
                        return Json(new { ok = true, message = $"✓ Port {vm.Port} is free and can be listened on ({bind}). Remember to open it in the firewall if senders are outside this PC." + (proto == "HttpPost" && !System.Net.IPAddress.IsLoopback(bind) ? " On Windows, listening on a non-local address for HTTP needs administrator rights or: netsh http add urlacl url=http://+:" + vm.Port + "/ user=<service account>." : "") });
                    }
                    case "FolderWatch":
                    {
                        var dir = (vm.InboundFolder ?? "").Trim();
                        if (dir.Length == 0) return Json(new { ok = false, message = "✗ Enter the inbound folder." });
                        if (!Path.IsPathFullyQualified(dir)) return Json(new { ok = false, message = "✗ Folder must be a full path, e.g. C:\\HL7\\inbound." });
                        if (!Directory.Exists(dir)) return Json(new { ok = false, message = $"✗ Folder does not exist: {dir}. Create it first — CareConnect only reads an existing inbound folder." });
                        var n = Directory.EnumerateFiles(dir).Count(f =>
                            new[] { ".hl7", ".xml", ".txt" }.Contains(Path.GetExtension(f).ToLowerInvariant()));
                        return Json(new { ok = true, message = $"✓ Folder is readable ({n} file(s) waiting)." });
                    }
                    case "Sftp":
                    {
                        if (string.IsNullOrWhiteSpace(vm.SftpHost)) return Json(new { ok = false, message = "✗ Enter the SFTP host." });
                        if (string.IsNullOrWhiteSpace(vm.SftpUser)) return Json(new { ok = false, message = "✗ Enter the SFTP username." });
                        var pw = vm.SftpPassword;
                        var key = vm.SftpPrivateKey;
                        if (vm.ChannelId != null && string.IsNullOrEmpty(pw) && string.IsNullOrWhiteSpace(key))
                        {
                            var saved = await _db.Channels.AsNoTracking().FirstOrDefaultAsync(c => c.Id == vm.ChannelId);
                            pw  = _secrets.Unprotect(saved?.SftpPassword);
                            key = _secrets.Unprotect(saved?.SftpPrivateKey);
                        }
                        if (string.IsNullOrEmpty(pw) && string.IsNullOrWhiteSpace(key))
                            return Json(new { ok = false, message = "✗ Enter a password or a private key." });
                        var port = vm.SftpPort > 0 ? vm.SftpPort : 22;
                        var inPath = string.IsNullOrWhiteSpace(vm.SftpInboundPath) ? "/inbound" : vm.SftpInboundPath.Trim();
                        var res = await Task.Run(() =>
                        {
                            try
                            {
                                var ci = new Renci.SshNet.ConnectionInfo(vm.SftpHost!.Trim(), port, vm.SftpUser!.Trim(),
                                    OutboundFileWriter.BuildAuth(vm.SftpUser!.Trim(), pw, key))
                                { Timeout = TimeSpan.FromSeconds(10) };
                                using var sc = new Renci.SshNet.SftpClient(ci);
                                string seen = "";
                                sc.HostKeyReceived += (_, e) =>
                                {
                                    seen = ConnectorSecurity.Fingerprint(e.HostKey);
                                    if (!string.IsNullOrWhiteSpace(vm.SftpHostKey))
                                        e.CanTrust = ConnectorSecurity.FingerprintMatches(vm.SftpHostKey, e.HostKey);
                                };
                                sc.Connect();
                                if (!sc.Exists(inPath)) { sc.Disconnect(); return (false, $"✗ Logged in, but the inbound folder {inPath} does not exist on the server."); }
                                var cnt = sc.ListDirectory(inPath).Count(f => f.IsRegularFile);
                                sc.Disconnect();
                                var pin = string.IsNullOrWhiteSpace(vm.SftpHostKey)
                                    ? $" ⚠ Server not pinned — paste this into 'Host key fingerprint' to lock it: {seen}"
                                    : " Host key matches the pinned fingerprint.";
                                var scopeSrc = ConnectorSecurity.IsLocalOrPrivateHost(vm.SftpHost!.Trim()) ? "private network" : "public internet";
                                return (true, $"✓ Logged in to {vm.SftpHost}:{port} ({scopeSrc}); {inPath} is readable ({cnt} file(s)).{pin}");
                            }
                            catch (Exception ex) { return (false, $"✗ {ex.GetType().Name}: {ex.Message}"); }
                        });
                        return Json(new { ok = res.Item1, message = res.Item2 });
                    }
                    default:
                        return Json(new { ok = true, message = $"No connection test is available for {proto}; skipped." });
                }
            }
            catch (Exception ex)
            {
                return Json(new { ok = false, message = $"✗ {ex.Message}" });
            }
        }

        // DEF-05: Protocol-aware ping — TCP connect for MLLP, HTTP HEAD otherwise
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> PingDestination([FromBody] PingDestinationVm vm)
        {
            if (string.IsNullOrWhiteSpace(vm?.Url))
                return Json(new { ok = false, message = "Destination URL is empty." });

            // Security: this endpoint connects out from the server, so apply the same policy as saving.
            {
                var target = vm.Url.Trim();
                string? pol = null;
                if (string.Equals(vm.Protocol, "FolderWatch", StringComparison.OrdinalIgnoreCase))
                    pol = ConnectorSecurity.CheckFolder(_cfg, target, out _);
                else if (string.Equals(vm.Protocol, "MLLP", StringComparison.OrdinalIgnoreCase))
                {
                    var a = target.StartsWith("mllp://", StringComparison.OrdinalIgnoreCase) ? target[7..] : target;
                    var ci0 = a.LastIndexOf(':');
                    pol = ci0 > 0 ? ConnectorSecurity.CheckHost(a[..ci0].Trim()) : null;
                }
                else if (Uri.TryCreate(target, UriKind.Absolute, out var pu))
                    pol = ConnectorSecurity.CheckHost(pu.Host);
                if (pol != null)
                {
                    await AuditConnectorTestAsync("DESTINATION_TEST_BLOCKED", $"{vm.Protocol} {target}: {pol}", false);
                    return Json(new { ok = false, message = "✗ " + pol });
                }
                await AuditConnectorTestAsync("DESTINATION_TEST", $"{vm.Protocol} {target}", true);
            }

            try
            {
                var isMllp = string.Equals(vm.Protocol, "MLLP", StringComparison.OrdinalIgnoreCase);
                if (isMllp)
                {
                    var addr = vm.Url.Trim();
                    if (addr.StartsWith("mllp://", StringComparison.OrdinalIgnoreCase)) addr = addr[7..];
                    var ci = addr.LastIndexOf(':');
                    if (ci <= 0 || !int.TryParse(addr[(ci + 1)..], out var port))
                        return Json(new { ok = false, message = "MLLP address must be host:port (e.g. 127.0.0.1:2575)." });
                    var host = addr[..ci].Trim().Trim('[', ']');
                    var scopeM = ConnectorSecurity.IsLocalOrPrivateHost(host) ? "private network" : "public internet";
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    using var tcp = new TcpClient();
                    var task = tcp.ConnectAsync(host, port);
                    if (await Task.WhenAny(task, Task.Delay(4000)) == task && tcp.Connected)
                    {
                        sw.Stop();
                        if (vm.UseTls)
                        {
                            try
                            {
                                using var ssl = new System.Net.Security.SslStream(tcp.GetStream(), false,
                                    vm.SkipCert ? (_, _, _, _) => true : null);
                                using var hs = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                                await ssl.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions
                                {
                                    TargetHost = host,
                                    EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13
                                }, hs.Token);
                                var cert = ssl.RemoteCertificate as System.Security.Cryptography.X509Certificates.X509Certificate2
                                           ?? new System.Security.Cryptography.X509Certificates.X509Certificate2(ssl.RemoteCertificate!);
                                return Json(new { ok = true, message = $"✓ TCP + TLS handshake to {host}:{port} succeeded ({scopeM}); certificate {cert.Subject}, expires {cert.NotAfter:yyyy-MM-dd}." });
                            }
                            catch (Exception tx)
                            {
                                return Json(new { ok = false, message = $"✗ Connected to {host}:{port}, but TLS failed: {tx.Message}" });
                            }
                        }
                        return Json(new { ok = true, message = $"✓ TCP connection to {host}:{port} succeeded ({scopeM}, {sw.ElapsedMilliseconds} ms)" +
                            (scopeM == "public internet" ? ". ⚠ Not encrypted — tick 'Send over TLS' for patient data." : "") });
                    }
                    sw.Stop();
                    return Json(new { ok = false, message = $"✗ Could not connect to {host}:{port} within 4 s. Host may be down or port closed." });
                }
                else if (string.Equals(vm.Protocol, "FolderWatch", StringComparison.OrdinalIgnoreCase))
                {
                    var dir = vm.Url.Trim();
                    if (!Path.IsPathFullyQualified(dir))
                        return Json(new { ok = false, message = "Folder must be a full path, e.g. C:\\HL7\\outbound." });
                    if (!Directory.Exists(dir))
                        return Json(new { ok = true, message = $"Folder does not exist yet — CareConnect will create it on the first write ({dir})." });
                    var probe = Path.Combine(dir, ".cc_write_test_" + Guid.NewGuid().ToString("N")[..6]);
                    await System.IO.File.WriteAllTextAsync(probe, "ok");
                    System.IO.File.Delete(probe);
                    return Json(new { ok = true, message = $"✓ Folder exists and is writable ({dir})" });
                }
                else if (string.Equals(vm.Protocol, "Sftp", StringComparison.OrdinalIgnoreCase))
                {
                    if (!(Uri.TryCreate(vm.Url.Trim(), UriKind.Absolute, out var su) && su.Scheme.Equals("sftp", StringComparison.OrdinalIgnoreCase)))
                        return Json(new { ok = false, message = "SFTP address must look like sftp://host:22/remote/folder." });
                    var sport = su.Port > 0 ? su.Port : 22;
                    if (!string.IsNullOrWhiteSpace(vm.User) && (!string.IsNullOrEmpty(vm.Password) || !string.IsNullOrWhiteSpace(vm.PrivateKey)))
                    {
                        var scopeS = ConnectorSecurity.IsLocalOrPrivateHost(su.Host) ? "private network" : "public internet";
                        var res = await Task.Run(() =>
                        {
                            try
                            {
                                var ci = new Renci.SshNet.ConnectionInfo(su.Host, sport, vm.User.Trim(),
                                    OutboundFileWriter.BuildAuth(vm.User.Trim(), vm.Password, vm.PrivateKey))
                                { Timeout = TimeSpan.FromSeconds(10) };
                                using var sc = new Renci.SshNet.SftpClient(ci);
                                string seenKey = "";
                                sc.HostKeyReceived += (_, e) =>
                                {
                                    seenKey = ConnectorSecurity.Fingerprint(e.HostKey);
                                    if (!string.IsNullOrWhiteSpace(vm.HostKey))
                                        e.CanTrust = ConnectorSecurity.FingerprintMatches(vm.HostKey, e.HostKey);
                                };
                                sc.Connect();
                                var rdir = Uri.UnescapeDataString(su.AbsolutePath);
                                var exists = rdir == "/" || sc.Exists(rdir);
                                sc.Disconnect();
                                var pinTxt = string.IsNullOrWhiteSpace(vm.HostKey)
                                    ? $" ⚠ Server not pinned — paste this into 'Host key fingerprint' to lock it: {seenKey}"
                                    : " Host key matches the pinned fingerprint.";
                                return (true, (exists
                                    ? $"✓ Logged in to {su.Host}:{sport} ({scopeS}); folder {rdir} exists."
                                    : $"✓ Logged in to {su.Host}:{sport} ({scopeS}); folder {rdir} does not exist yet — it will be created on the first write.") + pinTxt);
                            }
                            catch (Exception ex) { return (false, $"✗ {ex.GetType().Name}: {ex.Message}"); }
                        });
                        return Json(new { ok = res.Item1, message = res.Item2 });
                    }
                    var sw2 = System.Diagnostics.Stopwatch.StartNew();
                    using var stcp = new TcpClient();
                    var stask = stcp.ConnectAsync(su.Host, sport);
                    if (await Task.WhenAny(stask, Task.Delay(4000)) == stask && stcp.Connected)
                        return Json(new { ok = true, message = $"✓ TCP connection to {su.Host}:{sport} succeeded ({sw2.ElapsedMilliseconds} ms). Credentials are checked on the first real delivery." });
                    return Json(new { ok = false, message = $"✗ Could not connect to {su.Host}:{sport} within 4 s." });
                }
                else
                {
                    if (!Uri.TryCreate(vm.Url, UriKind.Absolute, out var uri))
                        return Json(new { ok = false, message = "Invalid URL — enter a valid http:// or https:// address." });
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    using var http = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false });
                    http.Timeout = TimeSpan.FromSeconds(5);
                    var preq = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Head, uri);
                    HttpDelivery.AddAuth(preq, vm.AuthHeader, vm.AuthToken);
                    var resp = await http.SendAsync(preq);
                    sw.Stop();
                    var pc = (int)resp.StatusCode;
                    var pscope = ConnectorSecurity.IsLocalOrPrivateHost(uri.Host) ? "private network" : "public internet";
                    var pnote = pc == 401 || pc == 403 ? " Reachable, but it asked for credentials — enter the access token."
                              : pc == 405 ? " Reachable (the server just doesn't allow HEAD, which is fine)."
                              : "";
                    var pplain = uri.Scheme == Uri.UriSchemeHttp && pscope == "public internet" ? " ⚠ Plain http:// is not encrypted — use https:// for patient data." : "";
                    if (pc >= 500)
                        return Json(new { ok = false, message = $"⚠ The server is reachable ({pscope}, {sw.ElapsedMilliseconds} ms) but answered {pc} {resp.ReasonPhrase} to a test request. Some endpoints only accept POST, so delivery may still work. Check it with a real test message.{pplain}" });
                    return Json(new { ok = true, message = $"✓ {pc} {resp.ReasonPhrase} ({pscope}, {sw.ElapsedMilliseconds} ms).{pnote}{pplain}" });
                }
            }
            catch (Exception ex)
            {
                return Json(new { ok = false, message = $"✗ {ex.Message}" });
            }
        }

        // ═══════════════════════════════════════════════════════════════════════
        //  MESSAGE MONITOR  — per-channel live folder queue viewer
        // ═══════════════════════════════════════════════════════════════════════

        [HttpGet]
        public async Task<IActionResult> Monitor(int id)
        {
            var cid = await ClientIdAsync();
            var ch  = await _db.Channels
                .FirstOrDefaultAsync(c => c.Id == id && (cid == null || c.ClientId == cid));
            if (ch == null) return NotFound();

            ViewBag.Channel = ch;
            return View(ch);
        }

        /// <summary>
        /// Returns folder listing for the three queues of one channel as JSON.
        /// Folders are resolved from the channel's configured paths or the
        /// InboundStorage:BasePath default.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> MonitorData(int id,
            [FromServices] IOptions<InboundStorageOptions> storageOpts)
        {
            var cid = await ClientIdAsync();
            var ch  = await _db.Channels
                .FirstOrDefaultAsync(c => c.Id == id && (cid == null || c.ClientId == cid));
            if (ch == null) return Json(new { error = "Channel not found" });

            // Resolve inbound folder — channel-level override → appsettings default
            var basePath = storageOpts.Value.BasePath;
            var inboundFolder   = !string.IsNullOrWhiteSpace(ch.InboundFolderPath)
                                    ? ch.InboundFolderPath
                                    : Path.Combine(basePath, ch.Name);
            var processedFolder = !string.IsNullOrWhiteSpace(ch.ProcessedFolderPath)
                                    ? ch.ProcessedFolderPath
                                    : Path.Combine(inboundFolder, "Processed");
            var errorFolder     = !string.IsNullOrWhiteSpace(ch.ErrorFolderPath)
                                    ? ch.ErrorFolderPath
                                    : Path.Combine(inboundFolder, "Failed");

            static List<object> ReadFolder(string path, int maxFiles = 200)
            {
                if (!Directory.Exists(path)) return new();
                return Directory.GetFiles(path, "*.*", SearchOption.TopDirectoryOnly)
                    .OrderByDescending(f => System.IO.File.GetLastWriteTimeUtc(f))
                    .Take(maxFiles)
                    .Select(f =>
                    {
                        var fi = new FileInfo(f);
                        // Try to read first line for quick preview (HL7 MSH or XML root)
                        string preview = "";
                        try
                        {
                            using var sr = new StreamReader(f, System.Text.Encoding.UTF8, true, 256);
                            var line = sr.ReadLine() ?? "";
                            preview = line.Length > 120 ? line[..120] + "…" : line;
                        }
                        catch { /* file locked — skip preview */ }

                        return (object)new
                        {
                            name        = fi.Name,
                            sizeBytes   = fi.Length,
                            modified    = fi.LastWriteTimeUtc.ToString("o"),
                            preview
                        };
                    }).ToList();
            }

            return Json(new
            {
                channelName     = ch.Name,
                channelStatus   = ch.Status.ToString(),
                sourceProtocol  = ch.SourceProtocol.ToString(),
                sourcePort      = ch.SourcePort,
                inboundFolder,
                processedFolder,
                errorFolder,
                inbound   = ReadFolder(inboundFolder),
                processed = ReadFolder(processedFolder),
                errors    = ReadFolder(errorFolder)
            });
        }

        /// <summary>
        /// Returns raw content of a single file in one of the channel's monitor folders.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> MonitorFile(int id, string folder, string file,
            [FromServices] IOptions<InboundStorageOptions> storageOpts)
        {
            var cid = await ClientIdAsync();
            var ch  = await _db.Channels
                .FirstOrDefaultAsync(c => c.Id == id && (cid == null || c.ClientId == cid));
            if (ch == null) return NotFound();

            // Sanitise — file must not escape its folder
            if (string.IsNullOrWhiteSpace(file) || file.Contains("..") || file.Contains('/') || file.Contains('\\'))
                return BadRequest("Invalid file name.");

            var basePath = storageOpts.Value.BasePath;
            var inboundFolder   = !string.IsNullOrWhiteSpace(ch.InboundFolderPath)
                                    ? ch.InboundFolderPath
                                    : Path.Combine(basePath, ch.Name);

            string root = folder switch
            {
                "processed" => !string.IsNullOrWhiteSpace(ch.ProcessedFolderPath)
                                ? ch.ProcessedFolderPath
                                : Path.Combine(inboundFolder, "Processed"),
                "error"     => !string.IsNullOrWhiteSpace(ch.ErrorFolderPath)
                                ? ch.ErrorFolderPath
                                : Path.Combine(inboundFolder, "Failed"),
                _           => inboundFolder
            };

            var fullPath = Path.GetFullPath(Path.Combine(root, file));
            // Extra safety: must be under root
            if (!fullPath.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
                return BadRequest("Path traversal denied.");

            if (!System.IO.File.Exists(fullPath))
                return NotFound();

            var content = await System.IO.File.ReadAllTextAsync(fullPath, System.Text.Encoding.UTF8);
            return Json(new { fileName = file, content });
        }

        private async Task LoadClients()
        {
            // #13: ClientAdmin/ChannelManager must only see their own client in dropdowns
            var q = _db.Clients.Where(c => c.IsActive);
            if (!User.IsInRole("SuperAdmin"))
            {
                var user = await _users.GetUserAsync(User);
                if (user?.ClientId != null)
                    q = q.Where(c => c.Id == user.ClientId.Value);
                else
                    q = q.Where(c => false);
            }
            ViewBag.Clients = await q.OrderBy(c => c.Name).ToListAsync();
        }
    }

    public class PingDestinationVm
    {
        public string? Url { get; set; }
        public string? Protocol { get; set; }
        public string? User { get; set; }
        public string? Password { get; set; }
        public string? HostKey { get; set; }
        public string? PrivateKey { get; set; }
        public string? AuthHeader { get; set; }
        public string? AuthToken { get; set; }
        public bool UseTls { get; set; }
        public bool SkipCert { get; set; }
    }

    public class TestSourceVm
    {
        public string? Protocol { get; set; }
        public string? Host { get; set; }
        public int Port { get; set; }
        public bool UseTls { get; set; }
        public string? CertPath { get; set; }
        public string? InboundFolder { get; set; }
        public string? SftpHost { get; set; }
        public int SftpPort { get; set; }
        public string? SftpUser { get; set; }
        public string? SftpPassword { get; set; }
        public string? SftpPrivateKey { get; set; }
        public string? SftpInboundPath { get; set; }
        public string? SftpHostKey { get; set; }
        public string? HttpUrl { get; set; }
        public string? HttpToken { get; set; }
        public int? ChannelId { get; set; }
    }
}
