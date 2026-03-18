"""Configuration loading for CAWSync."""

import os
from dataclasses import dataclass
from pathlib import Path

import yaml


@dataclass
class Config:
    """CAWSync configuration."""

    client_id: str
    client_secret: str
    tenant_id: str
    workspace_id: str | None = None

    @classmethod
    def from_file(cls, path: str | Path = "cawsync.yaml") -> "Config":
        """Load config from a YAML file, with env var overrides."""
        data = {}
        config_path = Path(path)
        if config_path.exists():
            with open(config_path) as f:
                data = yaml.safe_load(f) or {}

        return cls(
            client_id=os.environ.get("CAWSYNC_CLIENT_ID", data.get("client_id", "")),
            client_secret=os.environ.get("CAWSYNC_CLIENT_SECRET", data.get("client_secret", "")),
            tenant_id=os.environ.get("CAWSYNC_TENANT_ID", data.get("tenant_id", "")),
            workspace_id=os.environ.get("CAWSYNC_WORKSPACE_ID", data.get("workspace_id")),
        )
