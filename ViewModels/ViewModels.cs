using System.ComponentModel.DataAnnotations;
using CareConnect.Models;

namespace CareConnect.ViewModels
{
    // ── Auth ──────────────────────────────────────────────────────────────────
    public class LoginViewModel
    {
        // VAL-01: friendly error messages on all annotations
        [Required(ErrorMessage="Email address is required."), EmailAddress(ErrorMessage="Please enter a valid email address."), Display(Name="Email Address")]
        public string Email { get; set; } = "";

        [Required(ErrorMessage="Password is required."), DataType(DataType.Password)]
        public string Password { get; set; } = "";

        [Display(Name="Remember me")]
        public bool RememberMe { get; set; }
    }

    public class RegisterViewModel
    {
        // VAL-01: friendly error messages on all annotations
        [Required(ErrorMessage="Full name is required."), MaxLength(100, ErrorMessage="Name must be 100 characters or fewer."), Display(Name="Full Name")]
        public string FullName { get; set; } = "";

        [Required(ErrorMessage="Email address is required."), EmailAddress(ErrorMessage="Please enter a valid email address."), Display(Name="Email Address")]
        public string Email { get; set; } = "";

        // USR-02: 12-char minimum to match Identity password policy
        [Required(ErrorMessage="Password is required."), MinLength(12, ErrorMessage="Password must be at least 12 characters."), DataType(DataType.Password)]
        public string Password { get; set; } = "";

        [Required(ErrorMessage="Please confirm your password."), DataType(DataType.Password), Compare("Password", ErrorMessage="Passwords do not match."), Display(Name="Confirm Password")]
        public string ConfirmPassword { get; set; } = "";

        [Display(Name="Client")]
        public int? ClientId { get; set; }

        [Required(ErrorMessage="Please select a role."), Display(Name="Role")]
        public string Role { get; set; } = "ReadOnly";
    }

    // ── Dashboard ─────────────────────────────────────────────────────────────
    public class DashboardViewModel
    {
        public string ClientName        { get; set; } = "";
        public int    TotalMessages     { get; set; }
        public int    DeliveredMessages { get; set; }
        public int    FailedMessages    { get; set; }
        public int    RetryMessages     { get; set; }
        public double AvgLatencyMs      { get; set; }
        public double ErrorRate         { get; set; }
        public int    ActiveChannels    { get; set; }

        public List<ChannelSummaryVm>    Channels         { get; set; } = new();
        public List<MessageLogVm>        RecentMessages   { get; set; } = new();
        public Dictionary<string, int>   ThroughputByType { get; set; } = new();
        // #21: surface load time so the dashboard header can show "Data as of HH:mm UTC"
        public DateTime AsOf { get; set; } = DateTime.UtcNow;
    }

    public class ChannelSummaryVm
    {
        public int           Id           { get; set; }
        public string        Name         { get; set; } = "";
        public string        Protocol     { get; set; } = "";
        public ChannelStatus Status       { get; set; }
        public int           MessageCount { get; set; }
        public int           TotalCount   { get; set; }
    }

    public class MessageLogVm
    {
        public long          Id              { get; set; }
        public string        MessageType     { get; set; } = "";
        public string        TriggerEvent    { get; set; } = "";
        public string        SendingFacility { get; set; } = "";
        public string?       PatientMRN      { get; set; }
        public MessageStatus Status          { get; set; }
        public int           LatencyMs       { get; set; }
        public int           RetryCount      { get; set; }
        public string?       ErrorMessage    { get; set; }
        public DateTime      ReceivedAt      { get; set; }
        public string        ChannelName     { get; set; } = "";
        public string        ClientName      { get; set; } = "";
    }

    // ── Client ────────────────────────────────────────────────────────────────
    public class ClientVm
    {
        public int    Id           { get; set; }

        // VAL-01: friendly error messages
        [Required(ErrorMessage="Client name is required."), MaxLength(200, ErrorMessage="Name must be 200 characters or fewer."), Display(Name="Client Name")]
        public string Name         { get; set; } = "";

        [Required(ErrorMessage="Short code is required."), MaxLength(20, ErrorMessage="Code must be 20 characters or fewer."), Display(Name="Short Code")]
        public string Code         { get; set; } = "";

        [MaxLength(500, ErrorMessage="Description must be 500 characters or fewer.")]
        public string? Description { get; set; }

        [EmailAddress(ErrorMessage="Please enter a valid email address."), MaxLength(200, ErrorMessage="Email must be 200 characters or fewer."), Display(Name="Contact Email")]
        public string? ContactEmail{ get; set; }

        [MaxLength(50, ErrorMessage="Phone must be 50 characters or fewer."),
         RegularExpression(@"^[0-9+\-\(\) ]*$", ErrorMessage="Phone number may only contain digits, spaces, +, -, ( ) and ).")]
        public string? Phone       { get; set; }

        public bool IsActive       { get; set; } = true;

        // Read-only display
        public int UserCount    { get; set; }
        public int ChannelCount { get; set; }
        public int MsgToday     { get; set; }
    }

    // ── Channel ───────────────────────────────────────────────────────────────
    public class ChannelVm
    {
        public int Id { get; set; }

        [Required, Display(Name="Client")]
        public int ClientId { get; set; }

        [Required, MaxLength(200)]
        public string Name { get; set; } = "";

        [MaxLength(500)]
        public string? Description { get; set; }

        // TC-034: New channels must default to Draft, not Active
        public ChannelStatus Status { get; set; } = ChannelStatus.Draft;

        // Source
        [Display(Name="Source Protocol")]
        public TransportProtocol SourceProtocol { get; set; } = TransportProtocol.MLLP;

        [Display(Name="Listen Host")]
        public string SourceHost { get; set; } = "0.0.0.0";

        [Display(Name="Listen Port")]
        public int SourcePort { get; set; } = 6661;

        // Destination
        [Display(Name="Destination Protocol")]
        public TransportProtocol DestProtocol { get; set; } = TransportProtocol.HttpPost;

        [MaxLength(500), Display(Name="Destination URL / Connection")]
        public string? DestinationUrl { get; set; }

        // Transformation
        [Display(Name="Input Format")]
        public InputFormat InputFormat { get; set; } = InputFormat.HL7v2;

        [Display(Name="Output Format")]
        public OutputFormat OutputFormat { get; set; } = OutputFormat.HL7v2;

        [Display(Name="Filter Script (JavaScript)")]
        public string? FilterScript { get; set; }

        [Display(Name="Transformer Script (JavaScript)")]
        public string? TransformerScript { get; set; }
        public bool ContinueToTransform { get; set; }   // Create wizard: save as Draft then open the Transformation workbench

        // Retry
        [Range(1, 20), Display(Name="Max Retries")]
        public int MaxRetries { get; set; } = 3;

        [Range(1, 3600), Display(Name="Initial Delay (seconds)")]
        public int RetryDelaySeconds { get; set; } = 5;

        [Display(Name="Backoff Strategy")]
        public BackoffStrategy BackoffStrategy { get; set; } = BackoffStrategy.Exponential;

        [Range(1, 86400), Display(Name="Max Delay (seconds)")]
        public int MaxRetryDelaySeconds { get; set; } = 300;

        // Compliance
        [Display(Name="Encrypt at Rest")]
        public bool EncryptAtRest { get; set; } = true;

        [Display(Name="Audit All Messages")]
        public bool AuditAllMessages { get; set; } = true;

        [Display(Name="Validate FHIR Profile")]
        public bool ValidateFhirProfile { get; set; } = true;

        // TC-036: PHI masking must default ON for HIPAA safety
        [Display(Name="Mask PHI in Logs")]
        public bool MaskPhiInLogs { get; set; } = true;

        [Display(Name="HL7 Version")]
        public HL7Version HL7Version { get; set; } = HL7Version.v251;

        [Display(Name="FHIR Version")]
        public FHIRVersion FHIRVersion { get; set; } = FHIRVersion.R4;

        // DEF-18: Audit log retention period in days
        [Display(Name="Audit Retention (days)")]
        public int AuditRetentionDays { get; set; } = 2192;

        // #12: Log level — persisted so it doesn't revert on page reload
        [MaxLength(50), Display(Name="Log Level")]
        public string? LogLevel { get; set; } = "All messages";

        // ── Folder Transport (local / QA testing) ─────────────────────────────
        // Used when SourceProtocol == FolderWatch.  Switch to MLLP + SourcePort
        // to go live; no code change required.

        [MaxLength(500), Display(Name="Inbound Folder Path")]
        public string? InboundFolderPath { get; set; }

        [MaxLength(500), Display(Name="Outbound Folder Path")]
        public string? OutboundFolderPath { get; set; }

        [MaxLength(500), Display(Name="Processed Folder Path")]
        public string? ProcessedFolderPath { get; set; }

        [MaxLength(500), Display(Name="Error Folder Path")]
        public string? ErrorFolderPath { get; set; }

        [Range(1,86400), Display(Name="Poll Interval (seconds)")]
        public int FolderPollIntervalSeconds { get; set; } = 5;

        // ── SFTP transport (used when SourceProtocol == Sftp) ─────────────────
        [MaxLength(200), Display(Name="SFTP Host")]
        public string? SftpHost { get; set; }

        [Range(1,65535), Display(Name="SFTP Port")]
        public int SftpPort { get; set; } = 22;

        [MaxLength(100), Display(Name="SFTP Username")]
        public string? SftpUser { get; set; }

        // Never sent back to the browser; blank on save = keep the stored value.
        [MaxLength(500), DataType(DataType.Password), Display(Name="SFTP Password")]
        public string? SftpPassword { get; set; }

        [MaxLength(4000), Display(Name="SFTP Private Key (PEM)")]
        public string? SftpPrivateKey { get; set; }

        [MaxLength(500), Display(Name="Remote Inbound Path")]
        public string? SftpInboundPath { get; set; }

        [MaxLength(500), Display(Name="Remote Processed Path")]
        public string? SftpProcessedPath { get; set; }

        // ── MLLP listener hardening ──
        [MaxLength(1000), Display(Name="Allowed sender IPs")]
        public string? MllpAllowedIps { get; set; }
        [Display(Name="Require TLS")]
        public bool MllpUseTls { get; set; }
        [MaxLength(500), Display(Name="TLS certificate (.pfx) path")]
        public string? MllpCertPath { get; set; }
        [MaxLength(500), Display(Name="Certificate password")]
        public string? MllpCertPassword { get; set; }
        [Range(0,100000), Display(Name="Max connections")]
        public int MllpMaxConnections { get; set; }
        [Range(0,86400), Display(Name="Idle timeout (seconds)")]
        public int MllpIdleTimeoutSeconds { get; set; }
        [Display(Name="Send over TLS")]
        public bool MllpDestUseTls { get; set; }
        [Display(Name="Skip server certificate check (test only)")]
        public bool MllpDestSkipCertCheck { get; set; }
        [MaxLength(100), Display(Name="SFTP username")]
        public string? DestSftpUser { get; set; }
        [MaxLength(500), Display(Name="SFTP password")]
        public string? DestSftpPassword { get; set; }
        [MaxLength(200), Display(Name="SFTP host key fingerprint")]
        public string? DestSftpHostKey { get; set; }
        [MaxLength(4000), Display(Name="SFTP private key (PEM)")]
        public string? DestSftpPrivateKey { get; set; }
        [MaxLength(500), Display(Name="HTTP source URL")]
        public string? HttpSourceUrl { get; set; }
        [MaxLength(2000), Display(Name="Access token")]
        public string? SourceHttpAuthToken { get; set; }
        [MaxLength(60), Display(Name="Field / parameter name")]
        public string? SourceHttpParamName { get; set; }
        [MaxLength(60), Display(Name="Auth header name")]
        public string? DestHttpAuthHeader { get; set; }
        [MaxLength(2000), Display(Name="Access token")]
        public string? DestHttpAuthToken { get; set; }
        [MaxLength(20), Display(Name="Send the message as")]
        public string? DestHttpBodyMode { get; set; }
        [MaxLength(60), Display(Name="Parameter / file field name")]
        public string? DestHttpParamName { get; set; }
        [MaxLength(200), Display(Name="SFTP host key fingerprint")]
        public string? SftpHostKey { get; set; }

        [MaxLength(500), Display(Name="Remote Error Path")]
        public string? SftpErrorPath { get; set; }

        [MaxLength(500), Display(Name="Remote Outbound Path")]
        public string? SftpOutboundPath { get; set; }

        // ── M-19: Sender Validation (optional per-channel MSH-3 / MSH-4 whitelist) ──
        [MaxLength(200), Display(Name="Allowed MSH-3 (Sending Application)")]
        public string? AllowedSendingApplication { get; set; }  // null = accept any

        [MaxLength(200), Display(Name="Allowed MSH-4 (Sending Facility)")]
        public string? AllowedSendingFacility { get; set; }     // null = accept any

        // TRF-09: SSN suppression flag — default false (omit SSN from PID-19/IN2-2/GT1-12)
        [Display(Name="Include SSN in output (PID-19 / IN2-2 / GT1-12)")]
        public bool SendSsn { get; set; } = false;

        // #12: Compliance alert contact — bound so values survive save+reload
        [MaxLength(200), EmailAddress, Display(Name="Compliance Alert Email")]
        public string? ComplianceAlertEmail { get; set; }

        [MaxLength(500), Url, Display(Name="Compliance Alert Webhook")]
        public string? ComplianceAlertWebhook { get; set; }

        // Related collections
        public List<RoutingRuleVm>  RoutingRules  { get; set; } = new();
        public List<FieldMappingVm> FieldMappings { get; set; } = new();
    }

    public class RoutingRuleVm
    {
        public int    Id          { get; set; }
        public int    ChannelId   { get; set; }
        public int    Priority    { get; set; }
        public string Field       { get; set; } = "MSH.9.1";
        public string Operator    { get; set; } = "equals";
        public string Value       { get; set; } = "";
        public string Destination { get; set; } = "";
        public bool   IsDefault   { get; set; }
        public bool   IsActive    { get; set; } = true;
    }

    public class FieldMappingVm
    {
        public int     Id            { get; set; }
        public int     ChannelId     { get; set; }
        public string  SourceField   { get; set; } = "";
        public string  TargetField   { get; set; } = "";
        public string? TransformRule { get; set; }
        public int     SortOrder     { get; set; }
    }

    // ── Monitoring ────────────────────────────────────────────────────────────
    public class MonitoringVm
    {
        public int    TotalToday     { get; set; }
        public int    RejectedToday  { get; set; }
        public int    DeliveredToday { get; set; }
        public int    FailedToday    { get; set; }
        public int    RetryToday     { get; set; }
        public double AvgLatency     { get; set; }
        public double ErrorRate      { get; set; }
        public int    QueueDepth     { get; set; }

        // Alert thresholds (user-editable)
        public int    ErrorThresholdPct { get; set; } = 5;
        public int    LatencyAlertMs    { get; set; } = 2000;
        public int    QueueDepthAlert   { get; set; } = 500;
        public string? AlertWebhook     { get; set; }
        public string? AlertEmail       { get; set; }

        public List<MessageLogVm>       RecentLogs       { get; set; } = new();
        public Dictionary<string, int>  ThroughputByType { get; set; } = new();

        // Filters (applied in SQL) and paging
        public string  Q          { get; set; } = "";
        public string  Status     { get; set; } = "";
        public string  Type       { get; set; } = "";
        public int?    ChannelId  { get; set; }
        public string  Range      { get; set; } = "today";
        public string  RangeLabel { get; set; } = "Today";
        public int     Page       { get; set; } = 1;
        public int     PageSize   { get; set; } = 25;
        public int     TotalRows  { get; set; }
        public int     TotalPages { get; set; } = 1;
        public List<ChannelOptionVm> ChannelOptions { get; set; } = new();
        public List<string>          TypeOptions    { get; set; } = new();
    }

    public class ChannelOptionVm
    {
        public int    Id   { get; set; }
        public string Name { get; set; } = "";
    }

    // ── Transformation preview ────────────────────────────────────────────────
    public class TransformPreviewVm
    {
        public string RawHl7      { get; set; } = "";
        public string OutputFormat{ get; set; } = "FHIRR4";
        public string? Output     { get; set; }
    }

    // ── Save transformation mappings for a channel ────────────────────────────
    public class SaveTransformationVm
    {
        public int    ChannelId        { get; set; }
        public string MessageType      { get; set; } = "ADT";
        public string Direction        { get; set; } = "xml2hl7";
        public string OutputFormat     { get; set; } = "HL7v2";
        public string TransformerScript{ get; set; } = "";
        public List<FieldMappingRowVm> Mappings { get; set; } = new();
    }

    /// <summary>Transformation workbench → server auto-map request (sample + the visible rows).</summary>
    public class AutoMapRequestVm
    {
        public string Sample { get; set; } = "";
        public string MessageType { get; set; } = "";
        public List<CareConnect.Services.ClientPathAutoMapper.Row> Rows { get; set; } = new();
    }

    public class FieldMappingRowVm
    {
        public string SourceField   { get; set; } = "";
        public string TargetField   { get; set; } = "";
        public string TransformRule { get; set; } = "";
        public int    SortOrder     { get; set; }
    }

    // ── Run transformation on a channel ──────────────────────────────────────
    public class RunTransformationVm
    {
        public int    ChannelId    { get; set; }
        public string RawInput     { get; set; } = "";   // XML or HL7 v2
        public string InputType    { get; set; } = "XML"; // XML | HL7v2
        public string MessageType  { get; set; } = "ADT";
        public string Direction    { get; set; } = "xml2hl7";
        public string OutputFormat { get; set; } = "HL7v2";

        /// <summary>
        /// Client-to-ProPM path mappings from the mapping table.
        /// Key = ProPM XML node path (e.g. "DemographicEntity/Patient/Person/MedicalRecordNumber")
        /// Value = client's own XML node path (e.g. "Patient/MRN")
        /// When provided and InputType=XML, the engine rewrites the client XML into ProPM format
        /// before transformation. ProPM is always the certified intermediate model.
        /// </summary>
        public Dictionary<string, string> ClientMappings { get; set; } = new();
    }

    // ── Run result returned to client ─────────────────────────────────────────
    public class RunTransformationResult
    {
        public bool   Success          { get; set; }
        public string Output           { get; set; } = "";
        public string ErrorMessage     { get; set; } = "";
        public string DetectedType     { get; set; } = "";
        public string TemplateUsed     { get; set; } = "";
        public int    TransformMs      { get; set; }
        public int    SegmentCount     { get; set; }
        public string ChannelStatus    { get; set; } = "";
        public string AuditLogId       { get; set; } = "";
        public string Ack              { get; set; } = "";
        public string DeliveryStatus   { get; set; } = "";
    }

    // ── Proxy fetch / post ViewModels (used by Transformation/ProxyFetch & ProxyPost) ──
    public class ProxyFetchVm
    {
        public string  Url         { get; set; } = "";
        public string  Method      { get; set; } = "GET";
        public string? HeaderName  { get; set; }
        public string? HeaderValue { get; set; }
    }

    public class ProxyPostVm
    {
        public string  Url         { get; set; } = "";
        public string  Method      { get; set; } = "POST";
        public string  ContentType { get; set; } = "text/plain";
        public string  Body        { get; set; } = "";
        public string? HeaderName  { get; set; }
        public string? HeaderValue { get; set; }
    }

    // ── Custom Message Builder ─────────────────────────────────────────────────
    public class CustomMessageVm
    {
        public string  MessageType  { get; set; } = "ADT";   // ADT, SIU, MFN, DFT, ORU, Custom
        public string  SubType      { get; set; } = "A08";
        public string  Delimiter    { get; set; } = "|";      // | or ~ or custom
        public string  Description  { get; set; } = "";
        public List<CustomSegmentVm> Segments { get; set; } = new();
    }

    public class CustomSegmentVm
    {
        public string  SegmentName  { get; set; } = "";       // e.g. MAH, MSH, PID
        public int     SortOrder    { get; set; }
        public bool    Required     { get; set; } = true;
        public List<CustomFieldVm>  Fields { get; set; } = new();
    }

    public class CustomFieldVm
    {
        public int     Position     { get; set; }             // 1-based field index
        public string  Name         { get; set; } = "";       // Human label
        public string  Value        { get; set; } = "";       // Static value or formula token
        public string  DataType     { get; set; } = "ST";     // HL7 data type: ST, NM, DT, DTM, ID, CWE
        public string  Condition    { get; set; } = "";       // e.g. "required", "if Gender=M"
        public string  Mapping      { get; set; } = "";       // Source XML path or input field
        public bool    Required     { get; set; }
    }

    public class BuildCustomMessageVm
    {
        public string MessageType { get; set; } = "";
        public string SubType     { get; set; } = "";
        public string Delimiter   { get; set; } = "|";
        public List<BuiltSegmentVm> Segments { get; set; } = new();
    }

    public class BuiltSegmentVm
    {
        public string SegmentName { get; set; } = "";
        public List<string> Fields { get; set; } = new();
    }

    public class SaveMessageTemplateVm
    {
        public string  Name        { get; set; } = "";
        public string? MessageType { get; set; }
        public string? Delimiter   { get; set; }
        public string? Description { get; set; }
        public string? Definition  { get; set; }  // JSON-serialised template including per-field mapping
    }

    // MAP-API: ViewModel for the mapping-aware build endpoint (/MessageBuilder/BuildMapped).
    // Each entry in FieldMappings is keyed by the source field name and carries the
    // value, the resolved DB column, the target table, and whether the field is required.
    // Required fields with an empty DbCol are rejected before the message is assembled.
    public class BuildMappedVm
    {
        public string SchemaName   { get; set; } = "";
        public string Delimiter    { get; set; } = "|";
        public string DefaultTable { get; set; } = "JobMessages";

        /// <summary>
        /// Key = source field name (e.g. "AccountNumber").
        /// Value = resolved mapping entry from the JS _mapping envelope.
        /// </summary>
        public Dictionary<string, FieldMappingEntry> FieldMappings { get; set; } = new();
    }

    public class FieldMappingEntry
    {
        /// <summary>The field's current sample/runtime value.</summary>
        public string? Value    { get; set; }

        /// <summary>Target DB column name. Required fields must have this set.</summary>
        public string? DbCol    { get; set; }

        /// <summary>Target table override; empty means use BuildMappedVm.DefaultTable.</summary>
        public string? DbTable  { get; set; }

        /// <summary>Whether the field is marked required. Required fields with no DbCol are rejected.</summary>
        public bool    Required { get; set; }
    }

}