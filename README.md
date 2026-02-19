# CAWSync

MySQL to SQL Server data synchronization tool for the CaseAware system.

## Overview

CAWSync is a C# console application that synchronizes data from a MySQL source database (`cware-cms` on `capp-822`) to a SQL Server destination database (`CaseAware` on `CAPP-967`). It supports incremental sync using `create_dt` and `upd_dt` timestamp columns and picks up from where the last successful execution left off.

## Architecture

```
src/CAWSync/
├── Program.cs                          # Entry point and DI setup
├── appsettings.json                    # Connection strings and settings
├── Configuration/
│   └── SyncSettings.cs                 # Typed settings (batch size, timeouts)
├── Models/
│   ├── ColumnDefinition.cs             # MySQL column metadata
│   ├── TableDefinition.cs              # Full table schema
│   ├── IndexDefinition.cs              # Index metadata
│   ├── ForeignKeyDefinition.cs         # FK metadata
│   └── SyncLogEntry.cs                 # Execution log record
└── Services/
    ├── MySqlSchemaService.cs           # MySQL INFORMATION_SCHEMA discovery
    ├── TsqlScriptGenerator.cs          # MySQL-to-TSQL DDL generation
    ├── SyncLogService.cs               # Execution logging to Admin DB
    ├── TableSyncService.cs             # Core data sync engine
    └── SyncOrchestrator.cs             # Top-level workflow orchestrator
sql/
├── CreateCaseAwareSyncLog.sql          # DDL for the execution log table
└── CreateCaseAwareTableList.sql        # DDL for the table list (reference)
```

## How It Works

1. **Reads the table list** from `Admin.dbo.CaseAwareTableList` on CAPP-967.
2. **For each table**, determines the last successful sync time from the `CaseAwareSyncLog`.
3. **Queries MySQL** for records where `create_dt >= @lastSync OR upd_dt >= @lastSync`.
   - If no prior successful sync exists, performs a full initial load.
4. **Writes to SQL Server** within a transaction:
   - Full load: `TRUNCATE` + `SqlBulkCopy`.
   - Incremental: stages data into a temp table, then executes a `MERGE` (upsert) matched on primary keys.
5. **On failure**: rolls back the transaction (removing all records for this attempt for this table), logs the error to `CaseAwareSyncLog`, and **continues** with the next table.
6. **Logs** the table name, record count, start/end time, and status (Success/Failed) with any error message.

## Prerequisites

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) or later
- Network access to `capp-822:3306` (MySQL) and `CAPP-967:1433` (SQL Server)

## Setup

1. Run the SQL script to create the execution log table:
   ```sql
   -- Execute against CAPP-967, Admin database
   sqlcmd -S CAPP-967 -d Admin -U SSIS_Process -P "24carit2026!" -i sql/CreateCaseAwareSyncLog.sql
   ```

2. Ensure `Admin.dbo.CaseAwareTableList` is populated with the table names to sync.

3. Build the application:
   ```bash
   dotnet build src/CAWSync/CAWSync.csproj -c Release
   ```

## Usage

```bash
# Run sync (normal mode - incremental sync)
dotnet run --project src/CAWSync/CAWSync.csproj

# Run sync and generate TSQL scripts from MySQL schema
dotnet run --project src/CAWSync/CAWSync.csproj -- --generate-scripts

# Generate TSQL scripts only (no sync)
dotnet run --project src/CAWSync/CAWSync.csproj -- --scripts-only

# Specify a custom output directory for scripts
dotnet run --project src/CAWSync/CAWSync.csproj -- --generate-scripts --script-dir ./my-scripts
```

## Configuration

All settings are in `src/CAWSync/appsettings.json`. Connection strings and sync parameters can also be overridden via environment variables prefixed with `CAWSYNC_`.

| Setting | Default | Description |
|---------|---------|-------------|
| `SyncSettings:BatchSize` | 10000 | Rows per batch for SqlBulkCopy |
| `SyncSettings:CommandTimeoutSeconds` | 300 | SQL command timeout |
| `SyncSettings:MaxRetryCount` | 3 | Max retry attempts |
| `SyncSettings:RetryDelaySeconds` | 5 | Delay between retries |

## Exit Codes

| Code | Meaning |
|------|---------|
| 0 | All tables synced successfully |
| 1 | One or more tables failed (errors logged to CaseAwareSyncLog) |
| 2 | Fatal error — sync could not start |