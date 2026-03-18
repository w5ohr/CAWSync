"""CLI entry point for CAWSync."""

import argparse
import json
import sys

from cawsync.auth import PowerBIAuth
from cawsync.client import PowerBIClient
from cawsync.config import Config


def main(argv: list[str] | None = None) -> None:
    parser = argparse.ArgumentParser(description="CAWSync - Power BI report management")
    parser.add_argument("--config", default="cawsync.yaml", help="Path to config file")
    sub = parser.add_subparsers(dest="command")

    # list-reports
    sub.add_parser("list-reports", help="List reports in workspace")

    # list-datasets
    sub.add_parser("list-datasets", help="List datasets in workspace")

    # export
    export_p = sub.add_parser("export", help="Export a report")
    export_p.add_argument("report_id", help="Report ID to export")
    export_p.add_argument("--format", default="PDF", help="Export format (PDF, PPTX, PNG)")
    export_p.add_argument("-o", "--output", required=True, help="Output file path")

    args = parser.parse_args(argv)
    if not args.command:
        parser.print_help()
        sys.exit(1)

    cfg = Config.from_file(args.config)
    auth = PowerBIAuth(cfg.client_id, cfg.client_secret, cfg.tenant_id)
    client = PowerBIClient(auth)

    if args.command == "list-reports":
        reports = client.list_reports(cfg.workspace_id)
        print(json.dumps(reports, indent=2))

    elif args.command == "list-datasets":
        datasets = client.list_datasets(cfg.workspace_id)
        print(json.dumps(datasets, indent=2))

    elif args.command == "export":
        if not cfg.workspace_id:
            print("Error: workspace_id is required for export", file=sys.stderr)
            sys.exit(1)
        data = client.export_report(cfg.workspace_id, args.report_id, args.format)
        with open(args.output, "wb") as f:
            f.write(data)
        print(f"Exported report to {args.output}")


if __name__ == "__main__":
    main()
