-- ─────────────────────────────────────────────────────────────────────────────
--  Manual migration: Add AuditRetentionDays + HL7Version + FHIRVersion columns
--  Apply this script ONCE against any existing CareConnect database.
--  New installations: EnsureCreated() picks up the columns automatically.
-- ─────────────────────────────────────────────────────────────────────────────

-- SQL Server
IF NOT EXISTS (
    SELECT 1 FROM sys.columns
    WHERE object_id = OBJECT_ID(N'[HL7Channels]') AND name = N'AuditRetentionDays'
)
    ALTER TABLE [HL7Channels]
        ADD [AuditRetentionDays] INT NOT NULL DEFAULT 2192;

IF NOT EXISTS (
    SELECT 1 FROM sys.columns
    WHERE object_id = OBJECT_ID(N'[HL7Channels]') AND name = N'HL7Version'
)
    ALTER TABLE [HL7Channels]
        ADD [HL7Version] INT NOT NULL DEFAULT 3;   -- 3 = v251

IF NOT EXISTS (
    SELECT 1 FROM sys.columns
    WHERE object_id = OBJECT_ID(N'[HL7Channels]') AND name = N'FHIRVersion'
)
    ALTER TABLE [HL7Channels]
        ADD [FHIRVersion] INT NOT NULL DEFAULT 0;  -- 0 = R4

-- ─────────────────────────────────────────────────────────────────────────────
-- SQLite version (development / testing):
-- ALTER TABLE "HL7Channels" ADD COLUMN "AuditRetentionDays" INTEGER NOT NULL DEFAULT 2192;
-- ALTER TABLE "HL7Channels" ADD COLUMN "HL7Version"         INTEGER NOT NULL DEFAULT 3;
-- ALTER TABLE "HL7Channels" ADD COLUMN "FHIRVersion"        INTEGER NOT NULL DEFAULT 0;
-- ─────────────────────────────────────────────────────────────────────────────
