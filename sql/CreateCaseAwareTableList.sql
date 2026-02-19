-- ============================================
-- CaseAwareTableList Table (Reference)
-- Database: [Admin] on CAPP-967
-- Purpose: Holds the list of MySQL table names that should be synced.
--          The sync application reads from this table to determine
--          which tables to process.
-- NOTE: This table should already exist. This script is provided
--       for reference only.
-- ============================================

USE [Admin];
GO

IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[CaseAwareTableList]') AND type in (N'U'))
BEGIN
    CREATE TABLE [dbo].[CaseAwareTableList] (
        [CaseAwareTableName] NVARCHAR(255) NOT NULL,
        CONSTRAINT [PK_CaseAwareTableList] PRIMARY KEY CLUSTERED ([CaseAwareTableName] ASC)
    );
END
GO
