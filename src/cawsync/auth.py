"""Authentication for Power BI REST API using MSAL."""

from msal import ConfidentialClientApplication


POWER_BI_SCOPE = ["https://analysis.windows.net/powerbi/api/.default"]


class PowerBIAuth:
    """Handles authentication to the Power BI REST API."""

    def __init__(self, client_id: str, client_secret: str, tenant_id: str):
        self.client_id = client_id
        self.tenant_id = tenant_id
        self._app = ConfidentialClientApplication(
            client_id=client_id,
            client_credential=client_secret,
            authority=f"https://login.microsoftonline.com/{tenant_id}",
        )
        self._token_cache: dict | None = None

    def get_access_token(self) -> str:
        """Acquire an access token for the Power BI API."""
        result = self._app.acquire_token_for_client(scopes=POWER_BI_SCOPE)
        if "access_token" in result:
            return result["access_token"]
        raise RuntimeError(
            f"Failed to acquire token: {result.get('error_description', 'Unknown error')}"
        )
