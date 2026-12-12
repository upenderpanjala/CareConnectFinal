using System.Text.Json;
using CareConnect.Data;
using CareConnect.Models;
using CareConnect.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CareConnect.Controllers
{
    public class MessageJobDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string? Description { get; set; }
        public JsonElement Fields { get; set; }
        public string SourceType { get; set; } = "Folder";
        public string SourceLocation { get; set; } = "";
        public string? FilePattern { get; set; }
        public string FileFormat { get; set; } = "Json";
        public string? Delimiter { get; set; }
        public bool HasHeader { get; set; } = true;
        public string? SourceAuthHeader { get; set; }
        public string? SourcePostBody { get; set; }
        public string DbServer { get; set; } = "";
        public int? DbPort { get; set; }
        public string DbName { get; set; } = "";
        public string DbUser { get; set; } = "";
        public string? DbPassword { get; set; }
        public bool DbTrustCert { get; set; } = true;
        public bool DbIntegrated { get; set; }
        public string TargetTable { get; set; } = "";
        public string? KeyColumn { get; set; }
        public bool AutoCreateTable { get; set; }
        public string ScheduleType { get; set; } = "Daily";
        public string ScheduleTime { get; set; } = "02:00";
        public int ScheduleDay { get; set; }
        public int IntervalMinutes { get; set; } = 60;
        public bool IsEnabled { get; set; } = true;
    }

    // Scheduled data-load jobs created from the Message Builder. They hold database credentials, so only admins may manage them.
    [Authorize(Roles = "SuperAdmin,ClientAdmin")]
    public class MessageJobsController : Controller
    {
        private readonly AppDbContext _db;
        private readonly UserManager<ApplicationUser> _users;
        private readonly IAuditService _audit;
        private readonly SecretProtector _secrets;
        private readonly MessageJobRunner _runner;

        public MessageJobsController(AppDbContext db, UserManager<ApplicationUser> users, IAuditService audit,
            SecretProtector secrets, MessageJobRunner runner)
        { _db = db; _users = users; _audit = audit; _secrets = secrets; _runner = runner; }

        private async Task<IQueryable<MessageJob>> ScopedAsync()
        {
            var u = await _users.GetUserAsync(User);
            IQueryable<MessageJob> q = _db.MessageJobs;
            var cid = u?.ClientId;
            if (!User.IsInRole("SuperAdmin")) q = q.Where(j => j.ClientId == cid);
            return q;
        }

        public async Task<IActionResult> Index()
        {
            ViewData["Title"] = "Message Jobs";
            var jobs = await (await ScopedAsync()).OrderBy(j => j.Name).ToListAsync();
            return View(jobs);
        }

        [HttpGet]
        public async Task<IActionResult> Get(int id)
        {
            var j = await (await ScopedAsync()).FirstOrDefaultAsync(x => x.Id == id);
            if (j == null) return NotFound();
            // never return the stored password or the auth header value
            return Json(new
            {
                j.Id, j.Name, j.Description, fields = JsonDocument.Parse(j.SchemaJson).RootElement,
                j.SourceType, j.SourceLocation, j.FilePattern, j.FileFormat, j.Delimiter, j.HasHeader, j.SourcePostBody,
                hasAuthHeader = !string.IsNullOrEmpty(j.SourceAuthHeader),
                j.DbServer, j.DbPort, j.DbName, j.DbUser, j.DbIntegrated, integratedAllowed = IntegratedAllowed, hasDbPassword = !string.IsNullOrEmpty(j.DbPasswordEnc), j.DbTrustCert,
                j.TargetTable, j.KeyColumn, j.AutoCreateTable,
                j.ScheduleType, j.ScheduleTime, j.ScheduleDay, j.IntervalMinutes, j.IsEnabled
            });
        }

        private bool IntegratedAllowed => HttpContext.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("Security:AllowIntegratedDbAuth");

        private string? Validate(MessageJobDto d, out List<MbField> fields)
        {
            fields = new();
            if (d == null) return "No data received.";
            if (string.IsNullOrWhiteSpace(d.Name)) return "Give the job a name.";
            if (d.Name.Trim().Length > 100) return "The job name can be at most 100 characters.";
            if ((d.Description ?? "").Length > 500) return "The description can be at most 500 characters.";
            try { fields = JsonSerializer.Deserialize<List<MbField>>(d.Fields.GetRawText(), MessageJobRunner.JsonOpts) ?? new(); }
            catch { return "The field list is not valid."; }
            fields = fields.Where(f => !string.IsNullOrWhiteSpace(f.Name)).ToList();
            var dupName = fields.GroupBy(f => f.Name.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (dupName != null) return $"Field name '{dupName.Key}' is used more than once.";
            var mapped = fields.Where(f => !string.IsNullOrWhiteSpace(f.DbCol)).ToList();
            var dupCol = mapped.GroupBy(f => f.DbCol.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (dupCol != null) return $"Column '{dupCol.Key}' is mapped by more than one field.";
            var badReq = fields.FirstOrDefault(f => f.Required && string.IsNullOrWhiteSpace(f.DbCol));
            if (badReq != null) return $"Required field '{badReq.Name}' needs a database column.";
            if (mapped.Count == 0) return "Map at least one field to a database column.";
            var bad = mapped.FirstOrDefault(f => !MessageJobRunner.ValidIdent(f.DbCol));
            if (bad != null) return $"'{bad.DbCol}' is not a valid column name (letters, digits, underscore).";
            if (MessageJobRunner.QuoteTable(d.TargetTable) == null) return "Enter a valid target table, for example dbo.Patients.";
            if (!string.IsNullOrWhiteSpace(d.KeyColumn) && !MessageJobRunner.ValidIdent(d.KeyColumn)) return "The key column name is not valid.";
            if (d.DbPort.HasValue && (d.DbPort < 1 || d.DbPort > 65535)) return "The database port must be 1 to 65535.";
            if (d.DbServer.Length > 200 || d.DbName.Length > 128 || (d.DbUser ?? "").Length > 128) return "The database server, name or user is too long.";
            if (new[] { d.DbServer, d.DbName, d.DbUser ?? "" }.Any(v => v.Any(char.IsControl) || v.Contains(';')))
                return "The database server, name and user cannot contain semicolons or control characters.";
            if (d.SourceLocation.Length > 500) return "The folder path or URL is too long.";
            if (!string.IsNullOrWhiteSpace(d.FilePattern) && (d.FilePattern.IndexOfAny(new[] { '/', '\\' }) >= 0 || d.FilePattern.Length > 100)) return "The file pattern must be a name pattern such as *.json, without a path.";
            if (d.FileFormat == "Delimited" && string.IsNullOrEmpty(d.Delimiter)) return "Enter the delimiter for delimited text.";
            if (!string.IsNullOrWhiteSpace(d.SourcePostBody))
            { try { JsonDocument.Parse(d.SourcePostBody); } catch { return "The POST body is not valid JSON."; } }
            if (!string.IsNullOrWhiteSpace(d.SourceAuthHeader) && !d.SourceAuthHeader.Contains(':')) return "The auth header must look like Name: value.";
            if (!string.IsNullOrWhiteSpace(d.KeyColumn) && !mapped.Any(f => string.Equals(f.DbCol, d.KeyColumn, StringComparison.OrdinalIgnoreCase)))
                return "The key column must be one of the mapped database columns.";
            if (d.DbIntegrated && !IntegratedAllowed)
                return "Windows login is switched off. Set Security:AllowIntegratedDbAuth to true in appsettings to allow it, or use a SQL user.";
            if (string.IsNullOrWhiteSpace(d.DbServer) || string.IsNullOrWhiteSpace(d.DbName) || (!d.DbIntegrated && string.IsNullOrWhiteSpace(d.DbUser)))
                return "Enter the database server, database name and user.";
            if (!new[] { "Folder", "HttpGet", "HttpPost" }.Contains(d.SourceType)) return "Choose where the data comes from.";
            if (!new[] { "Json", "Csv", "Delimited" }.Contains(d.FileFormat)) return "Choose the data format.";
            if (string.IsNullOrWhiteSpace(d.SourceLocation)) return "Enter the folder path or the API URL.";
            if (d.SourceType == "Folder")
            {
                var e = ConnectorSecurity.CheckFolder(HttpContext.RequestServices.GetRequiredService<IConfiguration>(), d.SourceLocation, out _);
                if (e != null) return e;
            }
            else if (!Uri.TryCreate(d.SourceLocation.Trim(), UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
                return "Enter a full http(s) URL.";
            if (!new[] { "Daily", "Weekly", "Interval" }.Contains(d.ScheduleType)) return "Choose how often the job runs.";
            if (!TimeSpan.TryParseExact(d.ScheduleTime ?? "", @"hh\:mm", null, out _)) return "Enter the run time as HH:mm, for example 02:00.";
            if (d.ScheduleType == "Interval" && d.IntervalMinutes < 5) return "The interval must be at least 5 minutes.";
            return null;
        }

        private void Apply(MessageJob j, MessageJobDto d, List<MbField> fields)
        {
            j.Name = d.Name.Trim(); j.Description = (d.Description ?? "").Trim();
            j.SchemaJson = JsonSerializer.Serialize(fields.Select(f => new { name = f.Name, type = f.Type, dbCol = f.DbCol?.Trim() ?? "", required = f.Required }));
            j.SourceType = d.SourceType; j.SourceLocation = d.SourceLocation.Trim();
            j.FilePattern = string.IsNullOrWhiteSpace(d.FilePattern) ? "*" : d.FilePattern.Trim();
            j.FileFormat = d.FileFormat; j.Delimiter = string.IsNullOrEmpty(d.Delimiter) ? "|" : d.Delimiter[..1]; j.HasHeader = d.HasHeader;
            if (!string.IsNullOrWhiteSpace(d.SourceAuthHeader)) j.SourceAuthHeader = _secrets.Protect(d.SourceAuthHeader.Trim());
            j.SourcePostBody = d.SourcePostBody;
            j.DbServer = d.DbServer.Trim(); j.DbPort = d.DbPort; j.DbName = d.DbName.Trim(); j.DbUser = (d.DbUser ?? "").Trim(); j.DbTrustCert = d.DbTrustCert; j.DbIntegrated = d.DbIntegrated;
            if (!string.IsNullOrEmpty(d.DbPassword)) j.DbPasswordEnc = _secrets.Protect(d.DbPassword);
            j.TargetTable = d.TargetTable.Trim(); j.KeyColumn = string.IsNullOrWhiteSpace(d.KeyColumn) ? null : d.KeyColumn.Trim();
            j.AutoCreateTable = d.AutoCreateTable;
            j.ScheduleType = d.ScheduleType; j.ScheduleTime = d.ScheduleTime ?? "02:00"; j.ScheduleDay = Math.Clamp(d.ScheduleDay, 0, 6);
            j.IntervalMinutes = Math.Max(5, d.IntervalMinutes); j.IsEnabled = d.IsEnabled;
            j.UpdatedAt = DateTime.UtcNow;
            j.NextRunAt = j.IsEnabled ? MessageJobRunner.ComputeNext(j, DateTime.Now) : null;
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Save([FromBody] MessageJobDto d)
        {
            var err = Validate(d, out var fields);
            if (err != null) return Json(new { ok = false, error = err });
            var u = await _users.GetUserAsync(User);
            MessageJob? j = d.Id > 0 ? await (await ScopedAsync()).FirstOrDefaultAsync(x => x.Id == d.Id) : null;
            if (d.Id > 0 && j == null) return Json(new { ok = false, error = "That job no longer exists." });
            bool isNew = j == null;
            var nm = d.Name.Trim();
            if (await (await ScopedAsync()).AnyAsync(x => x.Name == nm && x.Id != d.Id))
                return Json(new { ok = false, error = "A job with this name already exists. Choose another name." });
            if (isNew)
            {
                if (string.IsNullOrEmpty(d.DbPassword) && !d.DbIntegrated) return Json(new { ok = false, error = "Enter the database password." });
                j = new MessageJob { ClientId = u?.ClientId };
                _db.MessageJobs.Add(j);
            }
            Apply(j!, d, fields);
            await _db.SaveChangesAsync();
            await _audit.LogAsync(u?.ClientId, u?.Id, u?.FullName ?? User.Identity?.Name ?? "Unknown",
                isNew ? "MsgJob_Created" : "MsgJob_Updated", "MessageJob", $"Job:{j!.Name} Source:{j.SourceType} Table:{j.TargetTable} Schedule:{j.ScheduleType}");
            return Json(new { ok = true, id = j!.Id, nextRun = j.NextRunAt?.ToString("yyyy-MM-dd HH:mm") });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> TestDb([FromBody] MessageJobDto d)
        {
            var pw = d.DbPassword;
            if (string.IsNullOrEmpty(pw) && d.Id > 0)
            {
                var j = await (await ScopedAsync()).FirstOrDefaultAsync(x => x.Id == d.Id);
                if (j != null) pw = _runner.Password(j);
            }
            if (d.DbIntegrated && !IntegratedAllowed)
                return Json(new { ok = false, message = "Windows login is switched off (Security:AllowIntegratedDbAuth)." });
            if (string.IsNullOrWhiteSpace(d.DbServer) || string.IsNullOrWhiteSpace(d.DbName) || (!d.DbIntegrated && string.IsNullOrWhiteSpace(d.DbUser)))
                return Json(new { ok = false, message = "Enter the server, database and user first." });
            var (ok, msg) = await _runner.TestDbAsync(d.DbServer, d.DbPort, d.DbName, d.DbUser ?? "", pw, d.DbTrustCert, d.TargetTable, HttpContext.RequestAborted, d.DbIntegrated);
            return Json(new { ok, message = msg });
        }

        // Reads the source and shows how the first records would be saved. Nothing is written or moved.
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Preview([FromBody] MessageJobDto d)
        {
            var err = Validate(d, out var fields);
            // Preview only reads the source, so ignore problems that concern the database or the schedule.
            var dbOnly = new[] { "Enter the database", "Enter a valid target", "Windows login", "The key column", "The database", "Required field", "Choose how often", "Enter the run time", "The interval", "Map at least one", "Column '" };
            if (err != null && !dbOnly.Any(x => err.StartsWith(x)))
                return Json(new { ok = false, error = err });
            var tmp = new MessageJob { SourceType = d.SourceType, SourceLocation = d.SourceLocation, FilePattern = d.FilePattern ?? "*", FileFormat = d.FileFormat,
                Delimiter = d.Delimiter ?? "|", HasHeader = d.HasHeader, SourcePostBody = d.SourcePostBody };
            if (!string.IsNullOrWhiteSpace(d.SourceAuthHeader)) tmp.SourceAuthHeader = _secrets.Protect(d.SourceAuthHeader.Trim());
            else if (d.Id > 0) tmp.SourceAuthHeader = (await (await ScopedAsync()).FirstOrDefaultAsync(x => x.Id == d.Id))?.SourceAuthHeader;
            var mapped = fields.Where(f => MessageJobRunner.ValidIdent(f.DbCol)).ToList();
            var (items, rerr) = await _runner.ReadSourceAsync(tmp, 5, HttpContext.RequestAborted);
            if (rerr != null) return Json(new { ok = false, error = rerr });
            if (items.Count == 0) return Json(new { ok = true, message = "The source is reachable but has no data right now.", rows = Array.Empty<object>() });
            var rows = new List<object>(); int bad = 0, total = 0;
            foreach (var it in items)
            {
                var recs = MessageJobRunner.ParseRecords(it.Content, tmp, mapped, out var perr);
                if (perr != null) return Json(new { ok = false, error = it.Name + ": " + perr });
                foreach (var r in recs)
                {
                    total++;
                    var e = MessageJobRunner.ToRow(r, mapped, out var vals);
                    if (e != null) { bad++; if (rows.Count < 5) rows.Add(new { problem = e }); }
                    else if (rows.Count < 5) rows.Add(mapped.Select((f, i) => new { col = f.DbCol, value = vals[i] is DBNull ? null : vals[i]?.ToString() }).ToList());
                }
            }
            return Json(new { ok = true, message = $"Found {items.Count} source item(s) and {total} record(s); {bad} would be rejected.", rows });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> RunNow(int id)
        {
            var j = await (await ScopedAsync()).FirstOrDefaultAsync(x => x.Id == id);
            if (j == null) return NotFound();
            var u = await _users.GetUserAsync(User);
            var run = await _runner.RunAsync(_db, j, "Manual", HttpContext.RequestAborted);
            await _audit.LogAsync(u?.ClientId, u?.Id, u?.FullName ?? User.Identity?.Name ?? "Unknown", "MsgJob_RunNow", "MessageJob", $"Job:{j.Name} Status:{run.Status} Saved:{run.RowsSaved}");
            return Json(new { ok = run.Status != "Failed", status = run.Status, message = run.Message, read = run.RowsRead, saved = run.RowsSaved, rejected = run.RowsRejected });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Toggle(int id)
        {
            var j = await (await ScopedAsync()).FirstOrDefaultAsync(x => x.Id == id);
            if (j == null) return NotFound();
            j.IsEnabled = !j.IsEnabled;
            j.NextRunAt = j.IsEnabled ? MessageJobRunner.ComputeNext(j, DateTime.Now) : null;
            await _db.SaveChangesAsync();
            return Json(new { ok = true, enabled = j.IsEnabled });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var j = await (await ScopedAsync()).FirstOrDefaultAsync(x => x.Id == id);
            if (j == null) return NotFound();
            var u = await _users.GetUserAsync(User);
            _db.MessageJobRuns.RemoveRange(_db.MessageJobRuns.Where(r => r.JobId == id));
            _db.MessageJobs.Remove(j);
            await _db.SaveChangesAsync();
            await _audit.LogAsync(u?.ClientId, u?.Id, u?.FullName ?? User.Identity?.Name ?? "Unknown", "MsgJob_Deleted", "MessageJob", $"Job:{j.Name}");
            return Json(new { ok = true });
        }

        [HttpGet]
        public async Task<IActionResult> Runs(int id)
        {
            var j = await (await ScopedAsync()).FirstOrDefaultAsync(x => x.Id == id);
            if (j == null) return NotFound();
            var runs = await _db.MessageJobRuns.Where(r => r.JobId == id).OrderByDescending(r => r.Id).Take(20)
                .Select(r => new { r.Id, started = r.StartedAt.ToString("yyyy-MM-dd HH:mm:ss"), r.TriggeredBy, r.Status, r.RowsRead, r.RowsSaved, r.RowsRejected, r.Message }).ToListAsync();
            return Json(runs);
        }
    }
}
