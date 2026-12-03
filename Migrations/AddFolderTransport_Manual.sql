-- ─────────────────────────────────────────────────────────────────────────────
--  Manual migration: Add Folder Transport columns to HL7Channels
--  Apply this script once against any EXISTING CareConnect database.
--  New installations: EnsureCreated() picks up the columns automatically.
-- ─────────────────────────────────────────────────────────────────────────────

ALTER TABLE [HL7Channels]
    ADD [InboundFolderPath]         NVARCHAR(500)  NULL,
        [OutboundFolderPath]        NVARCHAR(500)  NULL,
        [ProcessedFolderPath]       NVARCHAR(500)  NULL,
        [ErrorFolderPath]           NVARCHAR(500)  NULL,
        [FolderPollIntervalSeconds] INT            NOT NULL DEFAULT 5;

-- SQLite version (used in development / testing):
-- ALTER TABLE "HL7Channels" ADD COLUMN "InboundFolderPath"         TEXT;
-- ALTER TABLE "HL7Channels" ADD COLUMN "OutboundFolderPath"        TEXT;
-- ALTER TABLE "HL7Channels" ADD COLUMN "ProcessedFolderPath"       TEXT;
-- ALTER TABLE "HL7Channels" ADD COLUMN "ErrorFolderPath"           TEXT;
-- ALTER TABLE "HL7Channels" ADD COLUMN "FolderPollIntervalSeconds" INTEGER NOT NULL DEFAULT 5;
