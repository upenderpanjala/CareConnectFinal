-- M-19: Add MSH-3/MSH-4 sender validation columns to HL7Channels
-- Run once against your database to enable per-channel sender whitelisting.
-- Both columns default to NULL (meaning: accept messages from any sender).

IF NOT EXISTS (
    SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS
    WHERE TABLE_NAME = 'HL7Channels' AND COLUMN_NAME = 'AllowedSendingApplication'
)
BEGIN
    ALTER TABLE HL7Channels
        ADD AllowedSendingApplication NVARCHAR(200) NULL;
END;

IF NOT EXISTS (
    SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS
    WHERE TABLE_NAME = 'HL7Channels' AND COLUMN_NAME = 'AllowedSendingFacility'
)
BEGIN
    ALTER TABLE HL7Channels
        ADD AllowedSendingFacility NVARCHAR(200) NULL;
END;
