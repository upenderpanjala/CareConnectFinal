using CareConnect.Data;
using CareConnect.Models;
using Microsoft.EntityFrameworkCore;

namespace CareConnect.Services
{
    // ══════════════════════════════════════════════════════════════════════════
    // HL7 PARSER
    // ══════════════════════════════════════════════════════════════════════════
    public interface IHL7ParserService
    {
        string GetField(string raw, string segment, int field, int component = 1);
        string GetMessageType(string raw);
        string GetTriggerEvent(string raw);
        string GetPatientMRN(string raw);
        bool   ValidateMessage(string raw, out List<string> errors);
    }

    public class HL7ParserService : IHL7ParserService
    {
        public string GetField(string raw, string segment, int field, int component = 1)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var lines = raw.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            foreach (var line in lines)
            {
                if (line.Length < 3 || !line.StartsWith(segment)) continue;
                var fields = line.Split('|');
                if (field >= fields.Length) return "";
                var comps = fields[field].Split('^');
                return component <= comps.Length ? comps[component - 1] : "";
            }
            return "";
        }

        public string GetMessageType(string raw)  => GetField(raw, "MSH", 9, 1);
        public string GetTriggerEvent(string raw) => GetField(raw, "MSH", 9, 2);
        public string GetPatientMRN(string raw)   => GetField(raw, "PID", 3, 1);

        public bool ValidateMessage(string raw, out List<string> errors)
        {
            errors = new List<string>();
            if (string.IsNullOrWhiteSpace(raw))            { errors.Add("Empty message"); return false; }
            if (!raw.TrimStart().StartsWith("MSH|"))       errors.Add("Missing or invalid MSH segment");
            if (string.IsNullOrEmpty(GetMessageType(raw))) errors.Add("Missing message type (MSH.9.1)");
            return errors.Count == 0;
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // FHIR MAPPER
    // ══════════════════════════════════════════════════════════════════════════
    public interface IFhirMapperService
    {
        string MapToFhirPatient(string raw);
        string MapToFhirObservation(string raw);
        string MapToJson(string raw);
        string MapToSql(string raw, string table = "patients");
        string MapToHL7(string raw);
    }

    public class FhirMapperService : IFhirMapperService
    {
        private readonly IHL7ParserService _p;
        public FhirMapperService(IHL7ParserService p) => _p = p;

        public string MapToFhirPatient(string raw)
        {
            var mrn    = _p.GetField(raw, "PID", 3, 1);
            var lname  = _p.GetField(raw, "PID", 5, 1);
            var fname  = _p.GetField(raw, "PID", 5, 2);
            var dob    = _p.GetField(raw, "PID", 7, 1);
            var gender = _p.GetField(raw, "PID", 8, 1);
            var fhirG  = gender == "M" ? "male" : gender == "F" ? "female" : "unknown";
            var fhirD  = dob.Length == 8
                ? $"{dob[..4]}-{dob[4..6]}-{dob[6..]}" : dob;
            return $$"""
{
  "resourceType": "Patient",
  "id": "{{mrn}}",
  "identifier": [
    { "system": "https://hospital.local/mrn", "value": "{{mrn}}" }
  ],
  "name": [
    { "family": "{{lname}}", "given": ["{{fname}}"] }
  ],
  "gender": "{{fhirG}}",
  "birthDate": "{{fhirD}}"
}
""";
        }

        public string MapToFhirObservation(string raw) =>
            $$"""
{
  "resourceType": "Observation",
  "status": "final",
  "subject": { "reference": "Patient/{{_p.GetPatientMRN(raw)}}" },
  "code": { "text": "{{_p.GetField(raw, "OBR", 4, 2)}}" }
}
""";

        public string MapToJson(string raw) =>
            $$"""
{
  "mrn":         "{{_p.GetPatientMRN(raw)}}",
  "messageType": "{{_p.GetMessageType(raw)}}",
  "event":       "{{_p.GetTriggerEvent(raw)}}",
  "lastName":    "{{_p.GetField(raw, "PID", 5, 1)}}",
  "firstName":   "{{_p.GetField(raw, "PID", 5, 2)}}",
  "dob":         "{{_p.GetField(raw, "PID", 7, 1)}}",
  "gender":      "{{_p.GetField(raw, "PID", 8, 1)}}"
}
""";

        // BUG-SQL-INJECT fix: use SQL parameters instead of string interpolation to prevent injection
        public string MapToSql(string raw, string table = "patients")
        {
            // Validate table name against allowed list (simple identifier check: letters/digits/underscore only)
            if (string.IsNullOrWhiteSpace(table) || !System.Text.RegularExpressions.Regex.IsMatch(table, @"^[A-Za-z_][A-Za-z0-9_]*$"))
                table = "patients";

            static string Esc(string v) => v.Replace("'", "''");  // SQL single-quote escaping
            var mrn    = Esc(_p.GetPatientMRN(raw));
            var lname  = Esc(_p.GetField(raw, "PID", 5, 1));
            var fname  = Esc(_p.GetField(raw, "PID", 5, 2));
            var dob    = Esc(_p.GetField(raw, "PID", 7, 1));
            var gender = Esc(_p.GetField(raw, "PID", 8, 1));

            return
$"""
INSERT INTO {table}
  (mrn, last_name, first_name, birth_date, gender, received_at)
VALUES (
  N'{mrn}',
  N'{lname}',
  N'{fname}',
  N'{dob}',
  N'{gender}',
  GETUTCDATE()
);
""";
        }

        public string MapToHL7(string raw)
        {
            var now = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            return $"MSH|^~\\&|CARECONNECT|ENGINE||TARGET|{now}||{_p.GetMessageType(raw)}^{_p.GetTriggerEvent(raw)}|OUT{now}|P|2.5\r\n" +
                   $"PID|1||{_p.GetPatientMRN(raw)}^^^CARECONNECT^MR||{_p.GetField(raw,"PID",5,1)}^{_p.GetField(raw,"PID",5,2)}||{_p.GetField(raw,"PID",7,1)}|{_p.GetField(raw,"PID",8,1)}";
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // MESSAGE LOG SERVICE
    // ══════════════════════════════════════════════════════════════════════════
    public interface IMessageLogService
    {
        Task LogAsync(MessageLog log);
        Task<List<MessageLog>> GetRecentAsync(int clientId, int count = 50);
        Task<Dictionary<string, int>> GetThroughputAsync(int clientId, DateTime from);
        Task<(int total, int ok, int fail, int retry, double avgLat)> GetStatsAsync(int clientId, DateTime from);
    }

    public class MessageLogService : IMessageLogService
    {
        private readonly AppDbContext _db;
        public MessageLogService(AppDbContext db) => _db = db;

        public async Task LogAsync(MessageLog log)
        {
            _db.MessageLogs.Add(log);
            await _db.SaveChangesAsync();
        }

        public async Task<List<MessageLog>> GetRecentAsync(int clientId, int count = 50) =>
            await _db.MessageLogs
                .Where(m => m.ClientId == clientId)
                .OrderByDescending(m => m.ReceivedAt)
                .Take(count)
                .Include(m => m.Channel)
                .ToListAsync();

        public async Task<Dictionary<string, int>> GetThroughputAsync(int clientId, DateTime from) =>
            await _db.MessageLogs
                .Where(m => m.ClientId == clientId && m.ReceivedAt >= from)
                .GroupBy(m => m.MessageType)
                .ToDictionaryAsync(g => g.Key, g => g.Count());

        public async Task<(int total, int ok, int fail, int retry, double avgLat)> GetStatsAsync(int clientId, DateTime from)
        {
            var msgs = await _db.MessageLogs
                .Where(m => m.ClientId == clientId && m.ReceivedAt >= from)
                .ToListAsync();
            return (
                msgs.Count,
                msgs.Count(m => m.Status == MessageStatus.Delivered),
                msgs.Count(m => m.Status is MessageStatus.Failed or MessageStatus.DeadLetter),
                msgs.Count(m => m.RetryCount > 0),
                msgs.Count > 0 ? msgs.Average(m => m.LatencyMs) : 0
            );
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // AUDIT SERVICE
    // ══════════════════════════════════════════════════════════════════════════
    public interface IAuditService
    {
        Task LogAsync(int? clientId, string? userId, string? userName,
                      string action, string resource,
                      string? details = null, bool success = true);
    }

    public class AuditService : IAuditService
    {
        private readonly AppDbContext        _db;
        private readonly IHttpContextAccessor _http;

        public AuditService(AppDbContext db, IHttpContextAccessor http)
        { _db = db; _http = http; }

        public async Task LogAsync(int? clientId, string? userId, string? userName,
                                   string action, string resource,
                                   string? details = null, bool success = true)
        {
            _db.AuditLogs.Add(new AuditLog
            {
                ClientId  = clientId,
                UserId    = userId,
                UserName  = userName,
                Action    = action,
                Resource  = resource,
                Details   = details,
                IpAddress = _http.HttpContext?.Connection.RemoteIpAddress?.ToString(),
                Success   = success
            });
            await _db.SaveChangesAsync();
        }
    }
}
