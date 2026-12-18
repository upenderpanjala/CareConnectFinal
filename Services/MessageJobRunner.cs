using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CareConnect.Data;
using CareConnect.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CareConnect.Services
{
    public class MbField
    {
        public string Name { get; set; } = "";
        public string Type { get; set; } = "string";
        public string DbCol { get; set; } = "";
        public bool Required { get; set; }
    }

    /// <summary>Reads the client's data (folder / HTTP), turns each record into a row using the saved schema,
    /// and saves the rows into the client's SQL Server table.</summary>
    public class MessageJobRunner
    {
        private static readonly Regex Ident = new(@"^[A-Za-z_][A-Za-z0-9_ ]{0,127}$", RegexOptions.Compiled);
        public static readonly ConcurrentDictionary<int, byte> Running = new();

        private readonly IConfiguration _cfg;
        private readonly IHttpClientFactory _http;
        private readonly SecretProtector _secrets;
        private readonly ILogger<MessageJobRunner> _log;

        public MessageJobRunner(IConfiguration cfg, IHttpClientFactory http, SecretProtector secrets, ILogger<MessageJobRunner> log)
        { _cfg = cfg; _http = http; _secrets = secrets; _log = log; }

        public static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

        public static List<MbField> ParseSchema(string json)
        {
            try { return JsonSerializer.Deserialize<List<MbField>>(json, JsonOpts) ?? new(); }
            catch { return new(); }
        }

        public static bool ValidIdent(string? s) => !string.IsNullOrWhiteSpace(s) && Ident.IsMatch(s.Trim());

        /// <summary>"dbo.Patients" or "Patients" -> "[dbo].[Patients]"; null when invalid.</summary>
        public static string? QuoteTable(string? table)
        {
            if (string.IsNullOrWhiteSpace(table)) return null;
            var parts = table.Trim().Split('.');
            if (parts.Length > 2 || parts.Any(p => !ValidIdent(p))) return null;
            return string.Join(".", parts.Select(p => "[" + p.Trim() + "]"));
        }
        private static string QCol(string c) => "[" + c.Trim() + "]";

        // ── Schedule ─────────────────────────────────────────────────────────
        public static DateTime? ComputeNext(MessageJob j, DateTime from)
        {
            if (j.ScheduleType == "Interval")
                return from.AddMinutes(Math.Max(5, j.IntervalMinutes));
            if (!TimeSpan.TryParseExact(j.ScheduleTime, @"hh\:mm", CultureInfo.InvariantCulture, out var t)) t = TimeSpan.FromHours(2);
            var cand = from.Date + t;
            if (j.ScheduleType == "Weekly")
            {
                int add = ((j.ScheduleDay - (int)cand.DayOfWeek) + 7) % 7;
                cand = cand.AddDays(add);
            }
            if (cand <= from) cand = cand.AddDays(j.ScheduleType == "Weekly" ? 7 : 1);
            return cand;
        }

        // ── Connection ───────────────────────────────────────────────────────
        public string? Password(MessageJob j) => _secrets.Unprotect(j.DbPasswordEnc);

        public static string BuildConnectionString(string server, int? port, string db, string user, string? pw, bool trust, bool integrated = false)
        {
            var b = new SqlConnectionStringBuilder
            {
                DataSource = port.HasValue && port > 0 ? server.Trim() + "," + port : server.Trim(),
                InitialCatalog = db.Trim(),
                TrustServerCertificate = trust,
                Encrypt = true,
                ConnectTimeout = 15,
                ApplicationName = "CareConnect MessageJob"
            };
            if (integrated) b.IntegratedSecurity = true;
            else { b.UserID = user.Trim(); b.Password = pw ?? ""; }
            return b.ConnectionString;
        }

        public async Task<(bool ok, string message)> TestDbAsync(string server, int? port, string db, string user, string? pw, bool trust, string? table, CancellationToken ct, bool integrated = false)
        {
            var hostErr = ConnectorSecurity.CheckHost(server.Split('\\')[0]);
            if (hostErr != null) return (false, hostErr);
            try
            {
                await using var cn = new SqlConnection(BuildConnectionString(server, port, db, user, pw, trust, integrated));
                await cn.OpenAsync(ct);
                var msg = "Connected to " + db + ".";
                var qt = QuoteTable(table);
                if (qt != null)
                {
                    await using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID(@t,'U') IS NULL THEN 0 ELSE 1 END", cn);
                    cmd.Parameters.AddWithValue("@t", qt);
                    var exists = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
                    msg += exists ? " Table " + table + " exists." : " Table " + table + " does not exist yet.";
                    // Tell the client's DBA now, not at 2 AM, if this login lacks the rights the job needs.
                    string perm(string sql, string? p0 = null)
                    {
                        using var c = new SqlCommand(sql, cn);
                        if (p0 != null) c.Parameters.AddWithValue("@t", p0);
                        return Convert.ToString(c.ExecuteScalar()) ?? "0";
                    }
                    if (exists)
                    {
                        var missing = new List<string>();
                        if (perm("SELECT ISNULL(HAS_PERMS_BY_NAME(@t,'OBJECT','INSERT'),0)", qt) != "1") missing.Add("INSERT");
                        if (perm("SELECT ISNULL(HAS_PERMS_BY_NAME(@t,'OBJECT','UPDATE'),0)", qt) != "1") missing.Add("UPDATE");
                        if (missing.Count > 0) return (false, msg + " But this login cannot " + string.Join(" or ", missing) + " on it. Ask the database administrator to grant it.");
                        msg += " The login can insert and update.";
                    }
                    else if (perm("SELECT ISNULL(HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CREATE TABLE'),0)") != "1")
                        msg += " Note: this login cannot create tables, so ask the administrator to create it, or grant CREATE TABLE.";
                }
                return (true, msg);
            }
            catch (Exception ex) { return (false, "Could not connect: " + ex.Message); }
        }

        // ── Reading the source ───────────────────────────────────────────────
        public record SourceItem(string Name, string Content, string? FilePath);

        public async Task<(List<SourceItem> items, string? error)> ReadSourceAsync(MessageJob j, int maxFiles, CancellationToken ct)
        {
            var items = new List<SourceItem>();
            if (j.SourceType == "Folder")
            {
                var err = ConnectorSecurity.CheckFolder(_cfg, j.SourceLocation, out var folder);
                if (err != null) return (items, err);
                if (!Directory.Exists(folder)) return (items, "Folder does not exist: " + folder);
                var pat = string.IsNullOrWhiteSpace(j.FilePattern) ? "*" : j.FilePattern.Trim();
                if (pat.IndexOfAny(new[] { '/', '\\' }) >= 0) return (items, "File pattern must not contain a path.");
                var max = ConnectorSecurity.MaxFileBytes(_cfg);
                foreach (var f in Directory.EnumerateFiles(folder, pat, SearchOption.TopDirectoryOnly).OrderBy(x => x).Take(maxFiles))
                {
                    var fi = new FileInfo(f);
                    if (fi.Length > max) { items.Add(new SourceItem(fi.Name, "", f)); continue; }
                    items.Add(new SourceItem(fi.Name, await File.ReadAllTextAsync(f, ct), f));
                }
                return (items, null);
            }
            if (!Uri.TryCreate(j.SourceLocation?.Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return (items, "Source URL is not a valid http(s) address.");
            var pol = ConnectorSecurity.CheckHttpDestination(_cfg, uri);
            if (pol != null) return (items, pol);
            try
            {
                var client = _http.CreateClient("CareConnectOutbound");
                var post = j.SourceType == "HttpPost";
                using var req = new HttpRequestMessage(post ? HttpMethod.Post : HttpMethod.Get, uri);
                var hdr = _secrets.Unprotect(j.SourceAuthHeader);
                if (!string.IsNullOrWhiteSpace(hdr))
                {
                    var i = hdr.IndexOf(':');
                    if (i > 0) req.Headers.TryAddWithoutValidation(hdr[..i].Trim(), hdr[(i + 1)..].Trim());
                }
                if (post) req.Content = new StringContent(string.IsNullOrWhiteSpace(j.SourcePostBody) ? "{}" : j.SourcePostBody, Encoding.UTF8, "application/json");
                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!resp.IsSuccessStatusCode) return (items, $"The API answered HTTP {(int)resp.StatusCode}.");
                if (resp.Content.Headers.ContentLength > ConnectorSecurity.MaxFileBytes(_cfg)) return (items, "The API response is larger than the size limit.");
                items.Add(new SourceItem(uri.Host, await resp.Content.ReadAsStringAsync(ct), null));
                return (items, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { return (items, "Could not read the API: " + ex.Message); }
        }

        // ── Parsing ──────────────────────────────────────────────────────────
        public static List<Dictionary<string, string?>> ParseRecords(string content, MessageJob j, List<MbField> fields, out string? error)
        {
            error = null;
            var rows = new List<Dictionary<string, string?>>();
            try
            {
                if (j.FileFormat == "Json")
                {
                    using var doc = JsonDocument.Parse(content);
                    var root = doc.RootElement;
                    var recs = new List<JsonElement>();
                    if (root.ValueKind == JsonValueKind.Array) recs.AddRange(root.EnumerateArray());
                    else if (root.ValueKind == JsonValueKind.Object)
                    {
                        var props = root.EnumerateObject().ToList();
                        if (props.Count == 1 && props[0].Value.ValueKind == JsonValueKind.Array &&
                            props[0].Value.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.Object))
                            recs.AddRange(props[0].Value.EnumerateArray());
                        else recs.Add(root);
                    }
                    foreach (var r in recs)
                    {
                        var d = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                        if (r.ValueKind == JsonValueKind.Object) Flatten(r, "", d);
                        rows.Add(d);
                    }
                    return rows;
                }
                // Any separator the client uses, one or more characters (| ~ ; ] ^ -, or tab typed as \t).
                string delim = j.FileFormat == "Csv" ? "," : (string.IsNullOrEmpty(j.Delimiter) ? "|" : j.Delimiter.Replace("\\t", "\t"));
                var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n', StringSplitOptions.RemoveEmptyEntries);
                string[]? header = null;
                int start = 0;
                if (j.HasHeader && lines.Length > 0) { header = SplitLine(lines[0], delim, j.FileFormat == "Csv"); start = 1; }
                for (int i = start; i < lines.Length; i++)
                {
                    var cells = SplitLine(lines[i], delim, j.FileFormat == "Csv");
                    var d = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                    for (int c = 0; c < fields.Count; c++)
                    {
                        int idx = c;
                        if (header != null) idx = Array.FindIndex(header, h => string.Equals(h.Trim(), fields[c].Name, StringComparison.OrdinalIgnoreCase));
                        d[fields[c].Name] = idx >= 0 && idx < cells.Length ? cells[idx] : null;
                    }
                    rows.Add(d);
                }
                return rows;
            }
            catch (Exception ex) { error = "Could not read the data as " + j.FileFormat + ": " + ex.Message; return rows; }
        }

        private static void Flatten(JsonElement e, string prefix, Dictionary<string, string?> d)
        {
            foreach (var p in e.EnumerateObject())
            {
                var name = prefix.Length == 0 ? p.Name : prefix + "." + p.Name;
                switch (p.Value.ValueKind)
                {
                    case JsonValueKind.Object: Flatten(p.Value, name, d); break;
                    case JsonValueKind.Array:
                        var arr = p.Value.EnumerateArray().ToList();
                        if (arr.Count > 0 && arr[0].ValueKind == JsonValueKind.Object) Flatten(arr[0], name + "[0]", d);
                        else d[name] = string.Join(",", arr.Select(x => x.ToString()));
                        break;
                    case JsonValueKind.Null: d[name] = null; break;
                    case JsonValueKind.True: d[name] = "true"; break;
                    case JsonValueKind.False: d[name] = "false"; break;
                    default: d[name] = p.Value.ToString(); break;
                }
            }
        }

        private static string[] SplitLine(string line, string delimText, bool quotes)
        {
            if (!quotes || delimText.Length != 1) return line.Split(delimText, StringSplitOptions.None);
            char delim = delimText[0];
            var res = new List<string>(); var sb = new StringBuilder(); bool inq = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (inq) { if (ch == '"') { if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else inq = false; } else sb.Append(ch); }
                else if (ch == '"') inq = true;
                else if (ch == delim) { res.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(ch);
            }
            res.Add(sb.ToString());
            return res.ToArray();
        }

        /// <summary>Converts one parsed record into typed column values. Returns an error text for rejected rows.</summary>
        public static string? ToRow(Dictionary<string, string?> rec, List<MbField> fields, out object?[] values)
        {
            values = new object?[fields.Count];
            for (int i = 0; i < fields.Count; i++)
            {
                var f = fields[i];
                rec.TryGetValue(f.Name, out var raw);
                if (string.IsNullOrWhiteSpace(raw))
                {
                    if (f.Required) return $"'{f.Name}' is required but empty";
                    values[i] = DBNull.Value; continue;
                }
                raw = raw.Trim();
                try
                {
                    switch ((f.Type ?? "string").ToLowerInvariant())
                    {
                        case "integer": case "int": case "number" when long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out _):
                            values[i] = long.Parse(raw, CultureInfo.InvariantCulture); break;
                        case "number": case "decimal":
                            values[i] = decimal.Parse(raw, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture); break;
                        case "boolean": case "bool":
                            values[i] = raw.ToLowerInvariant() switch { "true" or "1" or "y" or "yes" => true, "false" or "0" or "n" or "no" => false, _ => throw new FormatException("not a yes/no value") }; break;
                        case "date": case "datetime":
                            values[i] = DateTime.Parse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces); break;
                        default: values[i] = raw; break;
                    }
                }
                catch { return $"'{f.Name}' value '{(raw.Length > 30 ? raw[..30] + "…" : raw)}' is not a valid {f.Type}"; }
            }
            return null;
        }

        private static string SqlType(string? t) => (t ?? "string").ToLowerInvariant() switch
        {
            "integer" or "int" => "BIGINT", "number" or "decimal" => "DECIMAL(18,4)", "boolean" or "bool" => "BIT",
            "date" => "DATE", "datetime" => "DATETIME2", _ => "NVARCHAR(500)"
        };

        // ── Run ──────────────────────────────────────────────────────────────
        public async Task<MessageJobRun> RunAsync(AppDbContext db, MessageJob job, string triggeredBy, CancellationToken ct)
        {
            var run = new MessageJobRun { JobId = job.Id, TriggeredBy = triggeredBy, StartedAt = DateTime.Now };
            if (!Running.TryAdd(job.Id, 0)) { run.Status = "Failed"; run.Message = "This job is already running."; run.FinishedAt = DateTime.Now; return run; }
            db.MessageJobRuns.Add(run);
            await db.SaveChangesAsync(ct);
            var moves = new List<string>();
            try
            {
                var fields = ParseSchema(job.SchemaJson).Where(f => ValidIdent(f.DbCol)).ToList();
                var qt = QuoteTable(job.TargetTable);
                if (fields.Count == 0) throw new InvalidOperationException("No field has a valid database column name.");
                if (qt == null) throw new InvalidOperationException("The target table name is not valid.");
                if (!string.IsNullOrWhiteSpace(job.KeyColumn) && !fields.Any(f => string.Equals(f.DbCol, job.KeyColumn, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("The key column is not one of the mapped columns.");

                var (items, err) = await ReadSourceAsync(job, 200, ct);
                if (err != null) throw new InvalidOperationException(err);
                if (items.Count == 0) { run.Status = "Success"; run.Message = "Nothing to load: no new data found."; return run; }

                var good = new List<object?[]>(); var rejects = new List<string>();
                foreach (var it in items)
                {
                    if (it.Content.Length == 0) { rejects.Add($"{it.Name}: file is empty or over the size limit"); run.RowsRejected++; continue; }
                    var recs = ParseRecords(it.Content, job, fields, out var perr);
                    if (perr != null) { rejects.Add($"{it.Name}: {perr}"); run.RowsRejected++; continue; }
                    int n = 0;
                    foreach (var r in recs)
                    {
                        n++; run.RowsRead++;
                        var e = ToRow(r, fields, out var vals);
                        if (e != null) { run.RowsRejected++; if (rejects.Count < 10) rejects.Add($"{it.Name} row {n}: {e}"); }
                        else good.Add(vals);
                    }
                    if (it.FilePath != null) moves.Add(it.FilePath);
                }

                if (good.Count > 0)
                {
                    var hostErr = ConnectorSecurity.CheckHost(job.DbServer.Split('\\')[0]);
                    if (hostErr != null) throw new InvalidOperationException(hostErr);
                    await using var cn = new SqlConnection(BuildConnectionString(job.DbServer, job.DbPort, job.DbName, job.DbUser, Password(job), job.DbTrustCert, job.DbIntegrated && _cfg.GetValue<bool>("Security:AllowIntegratedDbAuth")));
                    await cn.OpenAsync(ct);
                    await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(ct);
                    if (job.AutoCreateTable)
                    {
                        var cols = string.Join(", ", fields.Select(f => QCol(f.DbCol) + " " + SqlType(f.Type) + " NULL"));
                        await using var c0 = new SqlCommand($"IF OBJECT_ID(@t,'U') IS NULL CREATE TABLE {qt} ({cols})", cn, tx);
                        c0.Parameters.AddWithValue("@t", qt);
                        await c0.ExecuteNonQueryAsync(ct);
                    }
                    var colList = string.Join(", ", fields.Select(f => QCol(f.DbCol)));
                    var parList = string.Join(", ", fields.Select((f, i) => "@p" + i));
                    var insert = $"INSERT INTO {qt} ({colList}) VALUES ({parList})";
                    string sql = insert;
                    int keyIdx = string.IsNullOrWhiteSpace(job.KeyColumn) ? -1 : fields.FindIndex(f => string.Equals(f.DbCol, job.KeyColumn, StringComparison.OrdinalIgnoreCase));
                    if (keyIdx >= 0)
                    {
                        var sets = string.Join(", ", fields.Select((f, i) => i == keyIdx ? null : QCol(f.DbCol) + " = @p" + i).Where(x => x != null));
                        sql = sets.Length > 0
                            ? $"UPDATE {qt} SET {sets} WHERE {QCol(fields[keyIdx].DbCol)} = @p{keyIdx}; IF @@ROWCOUNT = 0 {insert};"
                            : $"IF NOT EXISTS (SELECT 1 FROM {qt} WHERE {QCol(fields[keyIdx].DbCol)} = @p{keyIdx}) {insert};";
                    }
                    // One record the database refuses (text too long, constraint, wrong type) must not
                    // throw away the whole batch: each record gets a savepoint and is rejected on its own.
                    int rowNo = 0;
                    foreach (var row in good)
                    {
                        rowNo++;
                        var sp = "r" + rowNo;
                        tx.Save(sp);
                        try
                        {
                            await using var cmd = new SqlCommand(sql, cn, tx);
                            for (int i = 0; i < fields.Count; i++) cmd.Parameters.AddWithValue("@p" + i, row[i] ?? DBNull.Value);
                            await cmd.ExecuteNonQueryAsync(ct);
                            run.RowsSaved++;
                        }
                        catch (SqlException ex) when (cn.State == System.Data.ConnectionState.Open && ex.Class < 20)
                        {
                            tx.Rollback(sp);
                            run.RowsRejected++;
                            if (rejects.Count < 10) rejects.Add($"record {rowNo} of the valid records was refused by the database ({ex.Message})");
                        }
                    }
                    await tx.CommitAsync(ct);
                }

                foreach (var f in moves) MoveProcessed(f, run.RowsRejected == 0 || good.Count > 0);
                if (run.RowsRead == 0 && run.RowsRejected == 0) { run.Status = "Success"; run.Message = "Nothing to load: the source had no records."; return run; }
                run.Status = run.RowsRejected == 0 ? "Success" : (run.RowsSaved > 0 ? "Partial" : "Failed");
                run.Message = $"Read {run.RowsRead}, saved {run.RowsSaved}, rejected {run.RowsRejected}." + (rejects.Count > 0 ? " " + string.Join("; ", rejects) : "");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                run.Status = "Failed"; run.RowsSaved = 0;
                run.Message = ex.Message;
                _log.LogWarning("MessageJob {Id} failed: {M}", job.Id, ex.Message);
            }
            finally
            {
                if (run.Message != null && run.Message.Length > 1900) run.Message = run.Message[..1900];
                run.FinishedAt = DateTime.Now;
                Running.TryRemove(job.Id, out _);
                job.LastRunAt = run.FinishedAt; job.LastStatus = run.Status;
                job.LastMessage = run.Message != null && run.Message.Length > 480 ? run.Message[..480] : run.Message;
                job.NextRunAt = job.IsEnabled ? ComputeNext(job, DateTime.Now) : null;
                await db.SaveChangesAsync(CancellationToken.None);
                await NotifyFailureAsync(db, job, run);
            }
            return run;
        }

        /// <summary>
        /// Tells the client's alert webhook (Monitoring, Alert thresholds) when a job fails or only partly loads.
        /// The text holds counts only, never record values, so no patient data leaves the system.
        /// </summary>
        private async Task NotifyFailureAsync(AppDbContext db, MessageJob job, MessageJobRun run)
        {
            try
            {
                if (run.Status != "Failed" && run.Status != "Partial") return;
                var alert = await db.AlertSettings.AsNoTracking().FirstOrDefaultAsync(a => a.ClientId == job.ClientId);
                var url = alert?.AlertWebhook?.Trim();
                if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
                if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return;
                if (ConnectorSecurity.CheckHttpDestination(_cfg, uri) != null) return;

                // A failure before any record was read is a system problem (connection, folder, login):
                // its message holds no record data. Otherwise send counts only.
                var detail = run.RowsRead == 0 && run.RowsRejected == 0 && !string.IsNullOrWhiteSpace(run.Message)
                    ? run.Message!
                    : $"read {run.RowsRead}, saved {run.RowsSaved}, rejected {run.RowsRejected}. Open Message Jobs for details.";
                var text = $"CareConnect job \"{job.Name}\" {run.Status.ToLowerInvariant()}: {detail}";
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using var content = new StringContent(JsonSerializer.Serialize(new { text }), Encoding.UTF8, "application/json");
                using var resp = await _http.CreateClient("CareConnectOutbound").PostAsync(uri, content, cts.Token);
            }
            catch (Exception ex) { _log.LogWarning("MessageJob {Id}: alert webhook failed: {M}", job.Id, ex.Message); }
        }

        private void MoveProcessed(string path, bool ok)
        {
            try
            {
                var dir = Path.Combine(Path.GetDirectoryName(path)!, ok ? "processed" : "failed");
                Directory.CreateDirectory(dir);
                var dest = Path.Combine(dir, DateTime.Now.ToString("yyyyMMddHHmmss_") + Path.GetFileName(path));
                File.Move(path, dest);
            }
            catch (Exception ex) { _log.LogWarning("MessageJob: could not move {F}: {M}", path, ex.Message); }
        }
    }

    /// <summary>Wakes every 30 seconds and runs the enabled jobs whose next run time has passed.</summary>
    public class MessageJobWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<MessageJobWorker> _log;
        public MessageJobWorker(IServiceScopeFactory scopes, ILogger<MessageJobWorker> log) { _scopes = scopes; _log = log; }

        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var runner = scope.ServiceProvider.GetRequiredService<MessageJobRunner>();
                    var now = DateTime.Now;
                    var due = await db.MessageJobs.Where(j => j.IsEnabled && j.NextRunAt != null && j.NextRunAt <= now).ToListAsync(ct);
                    foreach (var j in due)
                    {
                        if (ct.IsCancellationRequested) break;
                        // With two servers on one database, both see the same due job. Whoever moves NextRunAt
                        // forward first owns this run; the other gets 0 rows updated and skips it.
                        var expected = j.NextRunAt;
                        var next = MessageJobRunner.ComputeNext(j, DateTime.Now);
                        var claimed = await db.MessageJobs
                            .Where(x => x.Id == j.Id && x.NextRunAt == expected)
                            .ExecuteUpdateAsync(set => set.SetProperty(x => x.NextRunAt, (DateTime?)next), ct);
                        if (claimed == 0) continue;
                        await runner.RunAsync(db, j, "Schedule", ct);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "MessageJobWorker sweep failed."); }
                try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { }
            }
        }
    }
}
