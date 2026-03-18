"""Tests for configuration loading."""

import os
from pathlib import Path
from unittest.mock import patch

from cawsync.config import Config


def test_config_from_env_vars(tmp_path: Path):
    env = {
        "CAWSYNC_CLIENT_ID": "test-client",
        "CAWSYNC_CLIENT_SECRET": "test-secret",
        "CAWSYNC_TENANT_ID": "test-tenant",
        "CAWSYNC_WORKSPACE_ID": "test-workspace",
    }
    with patch.dict(os.environ, env, clear=False):
        cfg = Config.from_file(tmp_path / "nonexistent.yaml")

    assert cfg.client_id == "test-client"
    assert cfg.client_secret == "test-secret"
    assert cfg.tenant_id == "test-tenant"
    assert cfg.workspace_id == "test-workspace"


def test_config_from_yaml(tmp_path: Path):
    config_file = tmp_path / "config.yaml"
    config_file.write_text(
        "client_id: yaml-client\nclient_secret: yaml-secret\ntenant_id: yaml-tenant\n"
    )
    # Clear env vars so YAML values are used
    env_clear = {
        "CAWSYNC_CLIENT_ID": "",
        "CAWSYNC_CLIENT_SECRET": "",
        "CAWSYNC_TENANT_ID": "",
    }
    with patch.dict(os.environ, env_clear, clear=False):
        # Remove the keys entirely
        for k in env_clear:
            os.environ.pop(k, None)
        cfg = Config.from_file(config_file)

    assert cfg.client_id == "yaml-client"
    assert cfg.client_secret == "yaml-secret"
    assert cfg.tenant_id == "yaml-tenant"
