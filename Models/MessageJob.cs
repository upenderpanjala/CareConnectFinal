using System.ComponentModel.DataAnnotations;

namespace CareConnect.Models
{
    /// <summary>
    /// A saved Message Builder job: where to read the client's data (folder / HTTP GET / HTTP POST),
    /// how to read it (the field schema), which database table to save it to, and when to run.
    /// Several jobs can exist per client.
    /// </summary>
    public class MessageJob
    {
        public int Id { get; set; }
        public int? ClientId { get; set; }

        [MaxLength(100)] public string Name { get; set; } = "";
        [MaxLength(500)] public string Description { get; set; } = "";

        /// <summary>JSON: [{name,type,dbCol,required}] in message order.</summary>
        public string SchemaJson { get; set; } = "[]";

        // ── Source ──
        [MaxLength(20)]  public string SourceType     { get; set; } = "Folder";   // Folder | HttpGet | HttpPost
        [MaxLength(500)] public string SourceLocation { get; set; } = "";         // folder path or URL
        [MaxLength(100)] public string FilePattern    { get; set; } = "*.json";
        [MaxLength(20)]  public string FileFormat     { get; set; } = "Json";     // Json | Csv | Delimited
        [MaxLength(5)]   public string Delimiter      { get; set; } = "|";
        public bool HasHeader { get; set; } = true;
        public string? SourceAuthHeader { get; set; }   // "Name: value", stored encrypted
        public string? SourcePostBody   { get; set; }

        // ── Client database (SQL Server) ──
        [MaxLength(200)] public string DbServer { get; set; } = "";
        public int? DbPort { get; set; }
        [MaxLength(128)] public string DbName { get; set; } = "";
        [MaxLength(128)] public string DbUser { get; set; } = "";
        public string? DbPasswordEnc { get; set; }
        public bool DbTrustCert { get; set; } = true;
        public bool DbIntegrated { get; set; }   // Windows login of the CareConnect service; only when Security:AllowIntegratedDbAuth is true
        [MaxLength(200)] public string TargetTable { get; set; } = "";
        [MaxLength(128)] public string? KeyColumn { get; set; }   // set = update the row when the key exists, else insert
        public bool AutoCreateTable { get; set; }

        // ── Schedule (server local time) ──
        [MaxLength(20)] public string ScheduleType { get; set; } = "Daily";       // Daily | Weekly | Interval
        [MaxLength(5)]  public string ScheduleTime { get; set; } = "02:00";       // HH:mm
        public int ScheduleDay { get; set; }                                       // 0=Sunday .. 6=Saturday
        public int IntervalMinutes { get; set; } = 60;
        public bool IsEnabled { get; set; } = true;
        public DateTime? NextRunAt { get; set; }
        public DateTime? LastRunAt { get; set; }
        [MaxLength(30)]  public string? LastStatus  { get; set; }
        [MaxLength(500)] public string? LastMessage { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    public class MessageJobRun
    {
        public int Id { get; set; }
        public int JobId { get; set; }
        public DateTime StartedAt  { get; set; } = DateTime.Now;
        public DateTime? FinishedAt { get; set; }
        [MaxLength(20)]  public string TriggeredBy { get; set; } = "Schedule";   // Schedule | Manual
        [MaxLength(20)]  public string Status  { get; set; } = "Running";    // Running | Success | Partial | Failed
        public int RowsRead     { get; set; }
        public int RowsSaved    { get; set; }
        public int RowsRejected { get; set; }
        [MaxLength(2000)] public string? Message { get; set; }
    }
}
