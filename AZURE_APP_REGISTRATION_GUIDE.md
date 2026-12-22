# Azure App Registration Guide

Where to find `CLIENT_ID`, `TENANT_ID`, `API_SCOPE`, `API_BASE` and `Audience`.

Portal path: **Azure Portal → Microsoft Entra ID → App registrations**

You need **two** app registrations:

- **API app** – represents the backend (`HexaControl.Api`)
- **SPA app** – represents the React frontend

---

## Where to find each value

| Value | Where to find it | Notes |
|---|---|---|
| **TENANT_ID** | App registration → **Overview** → *Directory (tenant) ID* | Same for both apps. Also at Entra ID → Overview → *Tenant ID*. |
| **CLIENT_ID** | App registration → **Overview** → *Application (client) ID* | Frontend uses the **SPA app's** ID. Backend uses the **API app's** ID. |
| **Audience** | **API app** → **Expose an API** → *Application ID URI* | Usually `api://<api-client-id>`. Must match the `aud` claim in the token. |
| **API_SCOPE** | **API app** → **Expose an API** → *Scopes defined by this API* | Format: `api://<api-client-id>/<scope-name>`, e.g. `api://xxxx/access_as_user`. |
| **API_BASE** | Not from Azure | URL where the backend runs, e.g. `https://localhost:5001` locally, or the App Service URL in production. |

---

## Setup steps

### 1. API app registration

1. App registrations → **New registration** (e.g. `HexaControl-API`).
2. Open **Expose an API**.
3. Set the **Application ID URI** (accept the default `api://<client-id>`).
4. **Add a scope**, e.g. `access_as_user` (admins and users can consent).

### 2. SPA app registration

1. App registrations → **New registration** (e.g. `HexaControl-SPA`).
2. **Authentication** → *Add a platform* → **Single-page application**.
3. Add the redirect URI, e.g. `http://localhost:5173`.
4. **API permissions** → *Add a permission* → *My APIs* → select the API app → tick the scope.
5. Click **Grant admin consent**.

### 3. Backend – `appsettings.json`

| Key | Value |
|---|---|
| `TenantId` | Directory (tenant) ID |
| `ClientId` | **API app's** Application (client) ID |
| `Audience` | **API app's** Application ID URI |

### 4. Frontend – `.env`

| Key | Value |
|---|---|
| `VITE_TENANT_ID` | Directory (tenant) ID |
| `VITE_CLIENT_ID` | **SPA app's** Application (client) ID |
| `VITE_API_SCOPE` | `api://<api-client-id>/access_as_user` |
| `VITE_API_BASE` | Backend URL |

---

## Common mistakes

- Putting the SPA's client ID in the backend config, or the API's client ID in the frontend.
- Forgetting to add a scope under **Expose an API**.
- Forgetting **Grant admin consent** on the SPA's API permission.
- Redirect URI missing or registered as *Web* instead of *Single-page application*.

## Note on Graph connectors

If the Entra / Defender / Intune connectors call Microsoft Graph with their own app credentials, they need a separate client secret or certificate (**Certificates & secrets**) and Graph application permissions (**API permissions**), with admin consent granted.
