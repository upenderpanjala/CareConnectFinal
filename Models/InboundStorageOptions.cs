namespace CareConnect.Models
{
    // ─────────────────────────────────────────────────────────────────────────
    //  InboundStorageOptions
    //
    //  Bound from the "InboundStorage" section of appsettings.json.
    //  Controls the file-drop fallback for HttpPost channels whose TCP port
    //  cannot be bound at startup (port in use, firewall, etc.).
    //
    //  When Enabled = true and a port fails, InboundHttpWorker creates a
    //  subfolder  <BasePath>\<ChannelName>\  and starts polling it for
    //  files matching FileExtension.  Each file found is processed through
    //  the same RealTimeTransformationEngine pipeline as an HTTP POST would
    //  be, then moved to an "Processed" or "Failed" subfolder.
    // ─────────────────────────────────────────────────────────────────────────
    public class InboundStorageOptions
    {
        /// <summary>
        /// Master switch.  Set false to disable file-drop fallback entirely;
        /// port failures will mark the channel Error as before.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Root folder under which each channel gets its own sub-folder.
        /// E.g. C:\CareConnect\Inbound\ADT_Inbound\
        /// The path may use any drive letter; it will be created if absent.
        /// </summary>
        public string BasePath { get; set; } = @"C:\CareConnect\Inbound";

        /// <summary>
        /// Only files with this extension (case-insensitive) are picked up.
        /// Default: .hl7
        /// </summary>
        public string FileExtension { get; set; } = ".hl7";

        /// <summary>
        /// How often (in seconds) each channel's drop-box folder is scanned.
        /// Default: 5 seconds.
        /// </summary>
        public int PollIntervalSeconds { get; set; } = 5;

        /// <summary>
        /// Fallback port used when a channel's SourcePort is 0 or not configured.
        /// CareConnect will use this port for that channel's HttpListener.
        /// In production (IIS / cloud), the server manages routing — this only
        /// applies to local / dev environments where HttpListener runs directly.
        /// Default: 6600.
        /// </summary>
        public int DefaultPort { get; set; } = 6600;
    }
}
