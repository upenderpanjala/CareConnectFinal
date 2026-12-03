-- =============================================================================
-- Issue-5 Fix: Make ClientId nullable on MessageLogs and TransformationAuditLogs
-- =============================================================================
-- Root cause: ClientId was INT NOT NULL with a FK to Clients.
-- Channels owned by SuperAdmin (no client) have ClientId = 0, which violates the FK.
-- Every audit write for such channels failed silently inside catch{}, producing 0 entries.
-- Fix: Allow NULL so SuperAdmin-channel messages are logged without a client FK.
-- =============================================================================
-- Run against: CareConnect database
-- Safe to re-run: YES (ALTER COLUMN is idempotent if already nullable)
-- =============================================================================

PRINT 'Issue-5: Making MessageLogs.ClientId nullable...';
-- Drop FK first (name may vary — check sys.foreign_keys if this fails)
IF EXISTS (
    SELECT 1 FROM sys.foreign_keys fk
    JOIN sys.tables t ON fk.parent_object_id = t.object_id
    WHERE t.name = 'MessageLogs' AND fk.name LIKE '%ClientId%'
)
BEGIN
    DECLARE @fkName1 NVARCHAR(200);
    SELECT TOP 1 @fkName1 = fk.name
    FROM sys.foreign_keys fk
    JOIN sys.tables t ON fk.parent_object_id = t.object_id
    WHERE t.name = 'MessageLogs' AND fk.name LIKE '%ClientId%';
    EXEC('ALTER TABLE MessageLogs DROP CONSTRAINT [' + @fkName1 + ']');
    PRINT '  Dropped FK: ' + @fkName1;
END

ALTER TABLE MessageLogs ALTER COLUMN ClientId INT NULL;
PRINT '  MessageLogs.ClientId is now nullable.';

-- Re-add FK as nullable (references dbo.Clients, ON DELETE SET NULL)
IF NOT EXISTS (
    SELECT 1 FROM sys.foreign_keys fk
    JOIN sys.tables t ON fk.parent_object_id = t.object_id
    WHERE t.name = 'MessageLogs' AND fk.name = 'FK_MessageLogs_Clients_ClientId'
)
BEGIN
    ALTER TABLE MessageLogs
        ADD CONSTRAINT FK_MessageLogs_Clients_ClientId
        FOREIGN KEY (ClientId) REFERENCES Clients(Id) ON DELETE SET NULL;
    PRINT '  Re-added FK_MessageLogs_Clients_ClientId (nullable).';
END

PRINT '';
PRINT 'Issue-5: Making TransformationAuditLogs.ClientId nullable...';
IF EXISTS (
    SELECT 1 FROM sys.foreign_keys fk
    JOIN sys.tables t ON fk.parent_object_id = t.object_id
    WHERE t.name = 'TransformationAuditLogs' AND fk.name LIKE '%ClientId%'
)
BEGIN
    DECLARE @fkName2 NVARCHAR(200);
    SELECT TOP 1 @fkName2 = fk.name
    FROM sys.foreign_keys fk
    JOIN sys.tables t ON fk.parent_object_id = t.object_id
    WHERE t.name = 'TransformationAuditLogs' AND fk.name LIKE '%ClientId%';
    EXEC('ALTER TABLE TransformationAuditLogs DROP CONSTRAINT [' + @fkName2 + ']');
    PRINT '  Dropped FK: ' + @fkName2;
END

ALTER TABLE TransformationAuditLogs ALTER COLUMN ClientId INT NULL;
PRINT '  TransformationAuditLogs.ClientId is now nullable.';

-- Note: TransformationAuditLogs does not have a direct FK to Clients in EF model — no need to re-add.

PRINT '';
PRINT 'Issue-5 migration complete. Audit writes will now succeed for SuperAdmin-owned channels.';
