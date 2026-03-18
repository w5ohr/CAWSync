# CAWSync

Create and manage Power BI reports programmatically via the Power BI REST API.

## Setup

```bash
pip install -e ".[dev]"
```

## Configuration

Set environment variables or create a `cawsync.yaml` file:

```yaml
client_id: your-azure-app-client-id
client_secret: your-client-secret
tenant_id: your-azure-tenant-id
workspace_id: your-power-bi-workspace-id  # optional
```

Environment variables (`CAWSYNC_CLIENT_ID`, `CAWSYNC_CLIENT_SECRET`, `CAWSYNC_TENANT_ID`, `CAWSYNC_WORKSPACE_ID`) take precedence over the YAML file.

## Usage

```bash
# List reports in your workspace
cawsync list-reports

# List datasets
cawsync list-datasets

# Export a report to PDF
cawsync export <report-id> --format PDF -o report.pdf
```
