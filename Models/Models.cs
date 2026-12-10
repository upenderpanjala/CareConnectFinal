using Microsoft.AspNetCore.Identity;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CareConnect.Models
{
    // ── Enums ─────────────────────────────────────────────────────────────────
    public enum TransportProtocol { MLLP, HttpPost, HttpGet, Sftp, FilePolling, Database, FolderWatch }
    public enum InputFormat { HL7v2, FHIRR4, XML, CSV }
    public enum OutputFormat { FHIRR4, HL7v2, JSON, SQL }
    public enum BackoffStrategy { Exponential, Linear, Fixed }
    public enum ChannelStatus { Draft, Active, Running, Processing, Inactive, Error, Disabled, Retry, Paused }
    public enum MessageStatus { Received, Processing, Delivered, Retrying, Failed, DeadLetter }
    public enum HL7Version { v23, v24, v251, v26, v3 }
    public enum FHIRVersion { DSTU2, STU3, R4, R5 }

    // ── Application User ──────────────────────────────────────────────────────
    public class ApplicationUser : IdentityUser
    {
        [Required, MaxLength(100)]
        public string FullName { get; set; } = string.Empty;

        public int? ClientId { get; set; }

        [ForeignKey(nameof(ClientId))]
        public Client? Client { get; set; }

        [MaxLength(50)]
        public string Role { get; set; } = "ReadOnly";

        public bool IsActive { get; set; } = true;
        public DateTime? CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? LastLogin { get; set; }
    }

    // ── Client (Tenant) ───────────────────────────────────────────────────────
    public class Client
    {
        public int Id { get; set; }

        [Required, MaxLength(200)]
        public string Name { get; set; } = string.Empty;

        [Required, MaxLength(20)]
        public string Code { get; set; } = string.Empty;

        [MaxLength(500)]
        public string? Description { get; set; }

        [MaxLength(200), EmailAddress]
        public string? ContactEmail { get; set; }

        [MaxLength(50)]
        public string? Phone { get; set; }

        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Note: no Users navigation here — EF joins int ClientId to Identity's
        // string-keyed AspNetUsers which causes an InvalidCastException.
        // User counts are queried directly by ClientId where needed.
        public ICollection<HL7Channel> Channels { get; set; } = new List<HL7Channel>();
        public ICollection<MessageLog> MessageLogs { get; set; } = new List<MessageLog>();
    }

    // ── HL7 Channel ───────────────────────────────────────────────────────────
    public class HL7Channel
    {
        public int Id { get; set; }

        [Required]
        public int ClientId { get; set; }

        [ForeignKey(nameof(ClientId))]
        public Client Client { get; set; } = null!;

        [Required, MaxLength(200)]
        public string Name { get; set; } = string.Empty;

        [MaxLength(500)]
        public string? Description { get; set; }

        public ChannelStatus Status { get; set; } = ChannelStatus.Draft;

        // Source
        public TransportProtocol SourceProtocol { get; set; } = TransportProtocol.MLLP;

        [MaxLength(100)]
        public string SourceHost { get; set; } = "0.0.0.0";
        public int SourcePort { get; set; } = 6661;

        // Destination
        public TransportProtocol DestProtocol { get; set; } = TransportProtocol.HttpPost;

        [MaxLength(500)]
        public string? DestinationUrl { get; set; }

        // Transformation
        public InputFormat InputFormat { get; set; } = InputFormat.HL7v2;
        public OutputFormat OutputFormat { get; set; } = OutputFormat.FHIRR4;

        [MaxLength(4000)]
        public string? TransformerScript { get; set; }

        [MaxLength(4000)]
        public string? FilterScript { get; set; }

        // Retry
        public int MaxRetries { get; set; } = 3;
        public int RetryDelaySeconds { get; set; } = 5;
        public BackoffStrategy BackoffStrategy { get; set; } = BackoffStrategy.Exponential;
        public int MaxRetryDelaySeconds { get; set; } = 300;

        // Compliance
        public bool EncryptAtRest { get; set; } = true;
        public bool AuditAllMessages { get; set; } = true;
        public bool ValidateFhirProfile { get; set; } = true;
        public bool MaskPhiInLogs { get; set; } = false;
        public HL7Version HL7Version { get; set; } = HL7Version.v251;
        public FHIRVersion FHIRVersion { get; set; } = FHIRVersion.R4;
        // DEF-18: Audit log retention period in days (HIPAA §164.530(j)(2) = 6 years = 2,192 days)
        public int AuditRetentionDays { get; set; } = 2192;
        // #12: Persist log level (Errors only / Warnings and above / All messages)
        [MaxLength(50)]
        public string? LogLevel { get; set; } = "All messages";

        // ── Folder Transport (for local testing) ──────────────────────────────
        // When SourceProtocol = FolderWatch the engine polls InboundFolderPath
        // instead of listening on a TCP port.  Switch to MLLP and set
        // SourcePort / DestinationUrl to go live — no other code change needed.
        [MaxLength(500)]
        public string? InboundFolderPath { get; set; }   // drop .hl7/.xml here to inject

        [MaxLength(500)]
        public string? OutboundFolderPath { get; set; }  // transformed output written here

        [MaxLength(500)]
        public string? ProcessedFolderPath { get; set; } // successfully processed inputs archived here

        [MaxLength(500)]
        public string? ErrorFolderPath { get; set; }     // failed inputs moved here

        public int FolderPollIntervalSeconds { get; set; } = 5;  // how often to check inbound

        // M-19: Optional MSH-3/MSH-4 sender validation — if set, only messages from these senders are accepted
        [MaxLength(200)]
        public string? AllowedSendingApplication { get; set; }  // MSH-3; null = any
        [MaxLength(200)]
        public string? AllowedSendingFacility { get; set; }     // MSH-4; null = any

        // TRF-09: SSN suppression — when false (default) SSN is omitted from PID-19, IN2-2, GT1-12
        // to prevent accidental PHI disclosure; must be explicitly enabled per-channel per client policy
        public bool SendSsn { get; set; } = false;

        // ── SFTP Transport ────────────────────────────────────────────────────
        // Used when SourceProtocol == Sftp.  SftpTransportWorker polls this server.
        [MaxLength(200)]
        public string? SftpHost { get; set; }
        public int SftpPort { get; set; } = 22;
        [MaxLength(100)]
        public string? SftpUser { get; set; }
        [MaxLength(500)]
        public string? SftpPassword { get; set; }       // stored encrypted at rest via EncryptAtRest flag
        public string? SftpPrivateKey { get; set; }     // PEM-format private key; encrypted at rest (column is NVARCHAR(MAX))
        [MaxLength(200)]
        public string? SftpHostKey { get; set; }        // expected server fingerprint (SHA256:...); empty = not pinned
        [MaxLength(500)]
        public string? SftpInboundPath { get; set; }    // remote path to poll for inbound files
        [MaxLength(500)]
        public string? SftpProcessedPath { get; set; }  // remote path to move successfully processed files
        [MaxLength(500)]
        public string? SftpErrorPath { get; set; }      // remote path to move failed files
        [MaxLength(500)]
        public string? SftpOutboundPath { get; set; }   // remote path to upload transformed output (optional)

        // ── MLLP listener hardening (all optional; defaults keep the old behaviour) ──
        [MaxLength(1000)]
        public string? MllpAllowedIps { get; set; }     // comma/space/newline separated IPs or CIDR ranges; empty = allow all
        public bool MllpUseTls { get; set; } = false;   // require TLS on the listener
        [MaxLength(500)]
        public string? MllpCertPath { get; set; }       // .pfx certificate file used when MllpUseTls
        [MaxLength(500)]
        public string? MllpCertPassword { get; set; }
        public int MllpMaxConnections { get; set; } = 0;        // 0 = unlimited
        public int MllpIdleTimeoutSeconds { get; set; } = 0;    // 0 = never drop idle connections

        // ── Outbound MLLP (DestProtocol == MLLP, DestinationUrl = host:port) ──
        public bool MllpDestUseTls { get; set; } = false;          // send over TLS
        public bool MllpDestSkipCertCheck { get; set; } = false;   // TEST ONLY: accept any server certificate

        // ── Outbound SFTP (DestProtocol == Sftp, DestinationUrl = sftp://host[:port]/folder) ──
        [MaxLength(100)] public string? DestSftpUser { get; set; }
        [MaxLength(500)] public string? DestSftpPassword { get; set; }   // encrypted at rest
        [MaxLength(200)] public string? DestSftpHostKey { get; set; }    // expected server fingerprint (SHA256:...)
        public string? DestSftpPrivateKey { get; set; }                  // PEM private key; encrypted at rest
        // ── HTTP connectors ──────────────────────────────────────────────────
        // Source HttpGet: CareConnect polls this URL.  Source HttpPost: CareConnect listens on SourceHost:SourcePort.
        [MaxLength(500)] public string? HttpSourceUrl { get; set; }
        public string? SourceHttpAuthToken { get; set; }                 // encrypted: required from senders (POST) / sent when polling (GET)
        [MaxLength(60)]  public string? SourceHttpParamName { get; set; }
        // Destination: how the message is sent
        [MaxLength(60)]  public string? DestHttpAuthHeader { get; set; }
        public string? DestHttpAuthToken { get; set; }                   // encrypted
        [MaxLength(20)]  public string? DestHttpBodyMode { get; set; }   // Body | Parameter | File
        [MaxLength(60)]  public string? DestHttpParamName { get; set; }

        // #12: Compliance alert contact — persisted so the Compliance page doesn't revert on reload
        [MaxLength(200)]
        public string? ComplianceAlertEmail { get; set; }
        [MaxLength(500)]
        public string? ComplianceAlertWebhook { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public ICollection<MessageLog> MessageLogs { get; set; } = new List<MessageLog>();
        public ICollection<RoutingRule> RoutingRules { get; set; } = new List<RoutingRule>();
        public ICollection<FieldMapping> FieldMappings { get; set; } = new List<FieldMapping>();
    }

    // ── Routing Rule ──────────────────────────────────────────────────────────
    public class RoutingRule
    {
        public int Id { get; set; }
        public int ChannelId { get; set; }

        [ForeignKey(nameof(ChannelId))]
        public HL7Channel Channel { get; set; } = null!;

        public int Priority { get; set; } = 0;

        [MaxLength(100)] public string Field { get; set; } = "MSH.9.1";
        [MaxLength(50)] public string Operator { get; set; } = "equals";
        [MaxLength(200)] public string Value { get; set; } = string.Empty;
        [MaxLength(200)] public string Destination { get; set; } = string.Empty;

        public bool IsDefault { get; set; } = false;
        public bool IsActive { get; set; } = true;
    }

    // ── Field Mapping ─────────────────────────────────────────────────────────
    public class FieldMapping
    {
        public int Id { get; set; }
        public int ChannelId { get; set; }

        [ForeignKey(nameof(ChannelId))]
        public HL7Channel Channel { get; set; } = null!;

        [MaxLength(200)] public string SourceField { get; set; } = string.Empty;
        [MaxLength(500)] public string TargetField { get; set; } = string.Empty;
        [MaxLength(200)] public string? TransformRule { get; set; }
        public int SortOrder { get; set; }
    }

    // ── Message Log ───────────────────────────────────────────────────────────
    public class MessageLog
    {
        public long Id { get; set; }

        // Issue-5: Nullable so logs can be written even when channel has no assigned ClientId
        public int? ClientId { get; set; }

        [ForeignKey(nameof(ClientId))]
        public Client? Client { get; set; }

        public int ChannelId { get; set; }

        [ForeignKey(nameof(ChannelId))]
        public HL7Channel Channel { get; set; } = null!;

        [MaxLength(100)] public string MessageId { get; set; } = string.Empty;
        [MaxLength(50)] public string MessageType { get; set; } = string.Empty;
        [MaxLength(50)] public string TriggerEvent { get; set; } = string.Empty;
        [MaxLength(100)] public string SendingFacility { get; set; } = string.Empty;
        [MaxLength(50)] public string? PatientMRN { get; set; }

        public MessageStatus Status { get; set; } = MessageStatus.Received;
        public int RetryCount { get; set; } = 0;
        public int LatencyMs { get; set; }

        [MaxLength(2000)] public string? ErrorMessage { get; set; }
        [MaxLength(8000)] public string? RawMessage { get; set; }
        /// <summary>Encrypted output kept ONLY while an HTTP delivery is failing, so a retry sends the real message. Cleared on success / dead-letter.</summary>
        public string? OutputPayload { get; set; }

        public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
        public DateTime? DeliveredAt { get; set; }
    }

    // ── Audit Log ─────────────────────────────────────────────────────────────
    public class AuditLog
    {
        public long Id { get; set; }
        public int? ClientId { get; set; }

        [MaxLength(450)] public string? UserId { get; set; }
        [MaxLength(200)] public string? UserName { get; set; }
        [MaxLength(200)] public string Action { get; set; } = string.Empty;
        [MaxLength(200)] public string Resource { get; set; } = string.Empty;
        [MaxLength(1000)] public string? Details { get; set; }
        [MaxLength(50)] public string? IpAddress { get; set; }

        public bool Success { get; set; } = true;
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    }

    // ── Transformation Template ───────────────────────────────────────────────
    public enum InboundTemplateType { ADT, SIU, MFN, ORU, BAR, DFT, VXU, Generic }
    public enum OutboundScriptType { ADT_Outbound, DFT_Outbound, ORU_Outbound, VXU_Outbound, SIU_Outbound, MFN_Outbound, Generic }
    public enum RuntimeStatus { Idle, Processing, Running, Error, Disabled, Retry, Completed }

    public class TransformationTemplate
    {
        public int Id { get; set; }
        public int? ClientId { get; set; }   // null = shared/standard template

        [ForeignKey(nameof(ClientId))]
        public Client? Client { get; set; }

        [Required, MaxLength(200)]
        public string Name { get; set; } = string.Empty;

        public InboundTemplateType TemplateType { get; set; } = InboundTemplateType.ADT;
        public OutboundScriptType ScriptType { get; set; } = OutboundScriptType.ADT_Outbound;

        [Required]
        public string InboundXmlTemplate { get; set; } = string.Empty;  // Full XML structure

        [Required]
        public string OutboundScript { get; set; } = string.Empty;  // Full transform script steps JSON

        public string? ClientOverrideJson { get; set; }   // JSON overrides per client
        public bool IsShared { get; set; } = true;
        public bool IsActive { get; set; } = true;
        public string Version { get; set; } = "1.0";

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    // ── Channel Runtime State ─────────────────────────────────────────────────
    public class ChannelRuntime
    {
        public int Id { get; set; }
        public int ChannelId { get; set; }

        [ForeignKey(nameof(ChannelId))]
        public HL7Channel Channel { get; set; } = null!;

        public int? TemplateId { get; set; }

        [ForeignKey(nameof(TemplateId))]
        public TransformationTemplate? Template { get; set; }

        public RuntimeStatus RuntimeStatus { get; set; } = RuntimeStatus.Idle;
        public string? RuntimeError { get; set; }
        public DateTime? LastProcessedAt { get; set; }
        public int MessagesProcessed { get; set; } = 0;
        public int MessagesErrored { get; set; } = 0;
        public double AvgLatencyMs { get; set; } = 0;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    // ── Alert Settings (BUG-006 fix) ──────────────────────────────────────────
    public class AlertSetting
    {
        public int Id { get; set; }
        public int? ClientId { get; set; }

        [ForeignKey(nameof(ClientId))]
        public Client? Client { get; set; }

        public int ErrorThresholdPct { get; set; } = 5;
        public int LatencyAlertMs { get; set; } = 2000;
        public int QueueDepthAlert { get; set; } = 500;

        [MaxLength(500)] public string? AlertWebhook { get; set; }
        [MaxLength(200)] public string? AlertEmail { get; set; }

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    // ── Transformation Audit Log ──────────────────────────────────────────────
    public class TransformationAuditLog
    {
        public long Id { get; set; }
        public int ChannelId { get; set; }
        // Issue-5: ClientId must be nullable — channels belonging to SuperAdmin have no ClientId,
        // and the non-nullable constraint caused all audit writes to fail silently via catch{}.
        public int? ClientId { get; set; }
        public int? TemplateId { get; set; }

        [MaxLength(50)] public string MessageType { get; set; } = string.Empty;
        [MaxLength(50)] public string SubMessageType { get; set; } = string.Empty;
        [MaxLength(100)] public string MessageControlId { get; set; } = string.Empty;
        [MaxLength(100)] public string? PatientMRN { get; set; }
        [MaxLength(100)] public string SendingFacility { get; set; } = string.Empty;
        [MaxLength(50)] public string TemplateUsed { get; set; } = string.Empty;
        [MaxLength(50)] public string ScriptUsed { get; set; } = string.Empty;
        [MaxLength(50)] public string OutputFormat { get; set; } = string.Empty;

        public bool Success { get; set; } = true;
        public int TransformMs { get; set; } = 0;
        public string? ErrorDetail { get; set; }
        public string? InputSnippet { get; set; }   // first 500 chars of input
        public string? OutputSnippet { get; set; }   // first 500 chars of output

        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    }

    // ── Custom Message Template ───────────────────────────────────────────────
    public class MessageTemplate
    {
        public int     Id          { get; set; }
        public int?    ClientId    { get; set; }

        [MaxLength(100)] public string Name        { get; set; } = "";
        [MaxLength(50)]  public string MessageType { get; set; } = "Custom";
        [MaxLength(10)]  public string Delimiter   { get; set; } = "|";
        [MaxLength(500)] public string Description { get; set; } = "";
        public string Definition   { get; set; } = "[]";

        public DateTime CreatedAt  { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt  { get; set; } = DateTime.UtcNow;

        public Client? Client { get; set; }
    }
}