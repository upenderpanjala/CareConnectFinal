-- =============================================================================
-- CareConnect Demo Seed Data
-- Abhi Ram Software Solutions Private Limited
-- Run against: CareConnectDB (SQL Server)
-- Purpose: Creates one demo client + 8 channels (one per HL7 message type)
--          all pointing at the local echo server for demo / testing
-- =============================================================================

USE CareConnectDB;
GO

-- ── 1. Demo Client ────────────────────────────────────────────────────────────
IF NOT EXISTS (SELECT 1 FROM Clients WHERE Code = 'RCH')
BEGIN
    INSERT INTO Clients (Name, Code, IsActive, CreatedAt)
    VALUES ('Riverside Community Hospital', 'RCH', 1, GETUTCDATE());
    PRINT 'Client RCH created.';
END
ELSE
BEGIN
    UPDATE Clients SET IsActive = 1 WHERE Code = 'RCH';
    PRINT 'Client RCH already exists — ensured active.';
END
GO

DECLARE @ClientId INT = (SELECT Id FROM Clients WHERE Code = 'RCH');
PRINT 'Using ClientId = ' + CAST(@ClientId AS VARCHAR);

-- ── 2. Helper: upsert a channel ───────────────────────────────────────────────
-- Drop temp table if it exists from a prior run in the same session
IF OBJECT_ID('tempdb..#Chan') IS NOT NULL DROP TABLE #Chan;

CREATE TABLE #Chan (
    Name            NVARCHAR(100),
    MessageType     NVARCHAR(50),
    TriggerEvent    NVARCHAR(50),
    SourcePort      INT,
    DestinationUrl  NVARCHAR(500),
    OutputFormat    NVARCHAR(50),
    Description     NVARCHAR(500)
);

INSERT INTO #Chan VALUES
('RCH ADT Admit/Discharge',     'ADT', 'A01', 6661, 'http://localhost:5999/echo', 'FHIRR4',  'Patient admit, discharge, transfer → FHIR R4 Bundle'),
('RCH DFT Charge Posting',      'DFT', 'P03', 6662, 'http://localhost:5999/echo', 'FHIRR4',  'Financial charge transactions → FHIR R4'),
('RCH SIU Scheduling',          'SIU', 'S12', 6663, 'http://localhost:5999/echo', 'FHIRR4',  'Appointment booking/modification → FHIR R4'),
('RCH MFN Staff Master',        'MFN', 'M02', 6664, 'http://localhost:5999/echo', 'FHIRR4',  'Clinician staff master file → FHIR R4'),
('RCH ORM Lab Orders',          'ORM', 'O01', 6665, 'http://localhost:5999/echo', 'FHIRR4',  'Lab/radiology orders → FHIR R4 ServiceRequest'),
('RCH ORU Lab Results',         'ORU', 'R01', 6666, 'http://localhost:5999/echo', 'FHIRR4',  'Lab results / observations → FHIR R4 Observation'),
('RCH BAR Billing Account',     'BAR', 'P01', 6667, 'http://localhost:5999/echo', 'FHIRR4',  'Billing account open/close → FHIR R4'),
('RCH OML Lab Specimen Orders', 'OML', 'O21', 6668, 'http://localhost:5999/echo', 'FHIRR4',  'Lab specimen orders with SPM → FHIR R4');

DECLARE @ClientId2 INT = (SELECT Id FROM Clients WHERE Code = 'RCH');

-- Upsert each channel
DECLARE @Name NVARCHAR(100), @MsgType NVARCHAR(50), @TrigEvent NVARCHAR(50),
        @SrcPort INT, @DestUrl NVARCHAR(500), @OutFmt NVARCHAR(50), @Desc NVARCHAR(500);

DECLARE cur CURSOR FOR
    SELECT Name, MessageType, TriggerEvent, SourcePort, DestinationUrl, OutputFormat, Description FROM #Chan;

OPEN cur;
FETCH NEXT FROM cur INTO @Name, @MsgType, @TrigEvent, @SrcPort, @DestUrl, @OutFmt, @Desc;

WHILE @@FETCH_STATUS = 0
BEGIN
    IF EXISTS (SELECT 1 FROM HL7Channels WHERE ClientId = @ClientId2 AND Name = @Name)
    BEGIN
        UPDATE HL7Channels
        SET  MessageType    = @MsgType,
             TriggerEvent   = @TrigEvent,
             SourcePort     = @SrcPort,
             DestinationUrl = @DestUrl,
             OutputFormat   = @OutFmt,
             Description    = @Desc,
             IsActive       = 1
        WHERE ClientId = @ClientId2 AND Name = @Name;
        PRINT 'Updated channel: ' + @Name;
    END
    ELSE
    BEGIN
        INSERT INTO HL7Channels
            (ClientId, Name, MessageType, TriggerEvent, SourcePort, DestinationUrl,
             OutputFormat, Description, IsActive, MaxRetries, RetryDelaySeconds,
             BackoffStrategy, HL7Version, FHIRVersion, AuditRetentionDays, CreatedAt)
        VALUES
            (@ClientId2, @Name, @MsgType, @TrigEvent, @SrcPort, @DestUrl,
             @OutFmt, @Desc, 1, 3, 5,
             0 /*Exponential*/, 3 /*v251*/, 0 /*R4*/, 2192 /*6yrs*/, GETUTCDATE());
        PRINT 'Created channel: ' + @Name;
    END

    FETCH NEXT FROM cur INTO @Name, @MsgType, @TrigEvent, @SrcPort, @DestUrl, @OutFmt, @Desc;
END

CLOSE cur;
DEALLOCATE cur;
DROP TABLE #Chan;
GO

-- ── 3. Alert Settings for demo client ─────────────────────────────────────────
DECLARE @ClientId3 INT = (SELECT Id FROM Clients WHERE Code = 'RCH');
IF NOT EXISTS (SELECT 1 FROM AlertSettings WHERE ClientId = @ClientId3)
BEGIN
    INSERT INTO AlertSettings (ClientId, ErrorThresholdPct, LatencyAlertMs, QueueDepthAlert, AlertEmail, UpdatedAt)
    VALUES (@ClientId3, 5, 2000, 500, 'info@abhiramsoft.com', GETUTCDATE());
    PRINT 'AlertSettings created for RCH.';
END
GO

-- ── 4. Summary ────────────────────────────────────────────────────────────────
SELECT
    c.Name  AS Client,
    ch.Name AS Channel,
    ch.MessageType,
    ch.TriggerEvent,
    ch.SourcePort,
    ch.DestinationUrl,
    ch.OutputFormat,
    ch.IsActive
FROM HL7Channels ch
JOIN Clients c ON c.Id = ch.ClientId
WHERE c.Code = 'RCH'
ORDER BY ch.SourcePort;
GO

PRINT '=== Demo seed complete. 8 channels ready. LocalEchoServer target: http://localhost:5999/echo ===';
GO
