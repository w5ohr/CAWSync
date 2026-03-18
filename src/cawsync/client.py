"""Power BI REST API client."""

import requests

from cawsync.auth import PowerBIAuth


BASE_URL = "https://api.powerbi.com/v1.0/myorg"


class PowerBIClient:
    """Client for interacting with the Power BI REST API."""

    def __init__(self, auth: PowerBIAuth):
        self.auth = auth
        self._session = requests.Session()

    def _headers(self) -> dict:
        token = self.auth.get_access_token()
        return {"Authorization": f"Bearer {token}", "Content-Type": "application/json"}

    def list_datasets(self, group_id: str | None = None) -> list[dict]:
        """List datasets in a workspace."""
        url = f"{BASE_URL}/groups/{group_id}/datasets" if group_id else f"{BASE_URL}/datasets"
        resp = self._session.get(url, headers=self._headers())
        resp.raise_for_status()
        return resp.json().get("value", [])

    def list_reports(self, group_id: str | None = None) -> list[dict]:
        """List reports in a workspace."""
        url = f"{BASE_URL}/groups/{group_id}/reports" if group_id else f"{BASE_URL}/reports"
        resp = self._session.get(url, headers=self._headers())
        resp.raise_for_status()
        return resp.json().get("value", [])

    def create_report(self, group_id: str, name: str, dataset_id: str) -> dict:
        """Clone/create a report in a workspace."""
        url = f"{BASE_URL}/groups/{group_id}/reports"
        payload = {"name": name, "datasetId": dataset_id}
        resp = self._session.post(url, headers=self._headers(), json=payload)
        resp.raise_for_status()
        return resp.json()

    def export_report(self, group_id: str, report_id: str, file_format: str = "PDF") -> bytes:
        """Export a report to a file format (PDF, PPTX, PNG, etc.)."""
        url = f"{BASE_URL}/groups/{group_id}/reports/{report_id}/ExportTo"
        payload = {"format": file_format}
        resp = self._session.post(url, headers=self._headers(), json=payload)
        resp.raise_for_status()
        return resp.content
