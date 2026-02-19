-- ============================================
-- CaseAwareSyncLog Table
-- Database: [Admin] on CAPP-967
-- Purpose: Execution log for CAWSync MySQL-to-SQL Server sync process.
--          Tracks record counts, table names, timestamps, errors,
--          and success/failure status for each table sync attempt.
-- ============================================

USE [Admin];
GO

IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[CaseAwareSyncLog]') AND type in (N'U'))
BEGIN
    CREATE TABLE [dbo].[CaseAwareSyncLog] (
        [SyncLogId]          INT              IDENTITY(1,1) NOT NULL,
        [TableName]          NVARCHAR(255)    NOT NULL,
        [ExecutionStartTime] DATETIME2(3)     NOT NULL,
        [ExecutionEndTime]   DATETIME2(3)     NULL,
        [RecordsSynced]      INT              NOT NULL DEFAULT 0,
        [Status]             NVARCHAR(50)     NOT NULL,  -- 'Success' or 'Failed'
        [ErrorMessage]       NVARCHAR(MAX)    NULL,
        CONSTRAINT [PK_CaseAwareSyncLog] PRIMARY KEY CLUSTERED ([SyncLogId] ASC)
    );
END
GO

-- Index to quickly find the last successful sync per table
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = N'IX_CaseAwareSyncLog_TableName_Status' AND object_id = OBJECT_ID(N'[dbo].[CaseAwareSyncLog]'))
    CREATE NONCLUSTERED INDEX [IX_CaseAwareSyncLog_TableName_Status]
        ON [dbo].[CaseAwareSyncLog] ([TableName], [Status], [ExecutionStartTime] DESC);
GO

-- Index for querying recent execution history
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = N'IX_CaseAwareSyncLog_ExecutionStartTime' AND object_id = OBJECT_ID(N'[dbo].[CaseAwareSyncLog]'))
    CREATE NONCLUSTERED INDEX [IX_CaseAwareSyncLog_ExecutionStartTime]
        ON [dbo].[CaseAwareSyncLog] ([ExecutionStartTime] DESC)
        INCLUDE ([TableName], [Status], [RecordsSynced]);
GO
