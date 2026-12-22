# HexaControl 360: Azure Deployment Guide (Portal, beginner)

This guide deploys the backend (.NET 10 API) and frontend (React/Vite) using only the Azure portal (https://portal.azure.com). No Azure CLI is needed. Two build commands run locally on your PC (`dotnet publish`, `npm run build`).

**Plan**
- **Backend:** Azure App Service (Linux, .NET 10). Zip uploaded by drag and drop through the Kudu page.
- **Frontend:** Storage Account static website. Built files uploaded in the portal. (Azure Static Web Apps is nicer but needs a GitHub repo.)

---

## Part A: Prepare the backend on your PC

1. Build the backend in PowerShell:
   ```powershell
   cd D:\Hexacontrol-360\MVP\Hexacontrol-360\backend
   dotnet publish src\HexaControl.Api -c Release -o C:\hexa-publish
   ```
2. Open `C:\hexa-publish` and confirm a `data\seed` folder with `.json` files is inside. If it is missing, the API will not start (add the seed files to the publish output in `HexaControl.Api.csproj`).
3. Select everything **inside** `C:\hexa-publish` (not the folder itself), right-click, **Send to > Compressed (zipped) folder**. Name it `hexa-api.zip`.

---

## Part B: Create the backend in the portal

### B1. Resource group
1. Search **Resource groups** > **Create**.
2. Name: `rg-hexacontrol`. Pick a region (for example West Europe) and use the same region for everything.
3. **Review + create** > **Create**.

### B2. App Service
1. Search **App Services** > **Create > Web App**.
2. Resource group: `rg-hexacontrol`.
3. Name: `hexacontrol-api-<yourtag>` (globally unique; becomes your URL).
4. Publish: **Code**. Runtime stack: **.NET 10 (LTS)**. Operating system: **Linux**. Region: same as above.
5. Pricing plan: **Basic B1** (Free F1 sleeps and has quotas).
6. Leave other tabs at defaults. **Review + create** > **Create** > **Go to resource**.
7. Copy the **Default domain** (`hexacontrol-api-xxx.azurewebsites.net`).

### B3. Upload the zip
1. In your browser open `https://hexacontrol-api-<yourtag>.scm.azurewebsites.net/ZipDeploy` (Kudu). Sign in if asked.
2. Drag `hexa-api.zip` onto the page and wait until the file listing appears.

### B4. App settings
App Service > **Settings > Environment variables > App settings > Add**. Add each, then **Apply** and **Confirm** (the app restarts).

| Name | Value |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `Auth__Mode` | `Entra` |
| `Connectors__Mode` | `Mock` |
| `Audit__Path` | `/home/data/audit.jsonl` |
| `Cors__Origins__0` | frontend URL from Part C (add later, no trailing slash) |

Notes:
- Keep `Connectors__Mode=Mock` until the Product Owner and Security approve Live mode in writing (Live also needs `Mvp__AllowLiveConnectors=true`).
- Keep the AI chat off (`AdvisorLlm__Mode` default `Deterministic`) for now.
- Never set an auth mode other than `Entra` in Azure.

### B5. Test
Open `https://<your-api>.azurewebsites.net`. A 404 or JSON response means it is running. A 500 means a startup problem: check **Monitoring > Log stream**.

---

## Part C: Create the frontend host

### C1. Storage account
1. Search **Storage accounts** > **Create**.
2. Resource group: `rg-hexacontrol`. Name: lowercase letters and numbers only, for example `hexacontrolweb<yourtag>`.
3. Region: same. Performance: **Standard**. Redundancy: **LRS**.
4. **Review + create** > **Create**.

### C2. Enable the static website
1. Open the storage account > **Data management > Static website** > **Enabled**.
2. Index document name: `index.html`.
3. Error document path: `index.html` (makes refresh on routes like `/posture` work).
4. **Save**. Copy the **Primary endpoint** (for example `https://hexacontrolwebxxx.z6.web.core.windows.net/`). This is your frontend URL.

### C3. Allow the frontend in backend CORS
App Service > **Environment variables** > add `Cors__Origins__0` = the frontend URL **without** a trailing slash > **Apply**.

---

## Part D: Build and upload the frontend

1. Make sure `frontend\hexacontrol-web\.env.production` contains:
   ```
   VITE_AZURE_CLIENT_ID=04cea324-11f8-4a0d-8687-426657ac7c96
   VITE_AZURE_TENANT_ID=24f213d4-aa1c-4f84-ad54-7f26dbd4545a
   VITE_API_SCOPE=api://04cea324-11f8-4a0d-8687-426657ac7c96/access_as_user
   VITE_API_BASE=https://hexacontrol-api-<yourtag>.azurewebsites.net
   VITE_USE_MOCK=false
   ```
   No trailing slash on `VITE_API_BASE`. These values are baked in at build time: rebuild and re-upload after any change.
2. Build:
   ```powershell
   cd D:\Hexacontrol-360\MVP\Hexacontrol-360\frontend\hexacontrol-web
   npm ci
   npm run build
   ```
   This creates a `dist` folder.
3. Upload: storage account > **Data storage > Containers** > open **`$web`** > **Upload**. Drag in the **contents** of `dist` (`index.html` and the `assets` folder), not the `dist` folder itself. Tick **Overwrite if files already exist**, then upload.

---

## Part E: Allow Entra sign-in

1. Search **Microsoft Entra ID > App registrations** and open your app (client ID `04cea324...`).
2. **Authentication > Add a platform > Single-page application**.
3. Paste the frontend URL (with a trailing `/`) > **Configure**. Keep `http://localhost:5173` for local work.
4. **Expose an API**: confirm the scope `access_as_user` exists.

See also `AZURE_APP_REGISTRATION_GUIDE.md`.

---

## Part F: Test and troubleshoot

Open the frontend URL, sign in, press **F12 > Network** and check API calls return 200.

| Symptom | Likely cause |
|---|---|
| CORS error in console | `Cors__Origins__0` does not exactly match the frontend URL (check `https://`, no trailing slash) or was not applied |
| 401 | `VITE_API_SCOPE` does not match the API audience. Rebuild and re-upload |
| Sign-in error about redirect URI (AADSTS50011) | SPA redirect URI missing (Part E) |
| Blank page | Check the console; usually `VITE_API_BASE` is wrong |
| API 500 | **App Service > Log stream**; usually seed data missing from the zip |

---

## Optional: later improvements

- **AI chat with Azure OpenAI (no key):** App Service > **Identity > System assigned > On**. On the OpenAI resource: **Access control (IAM) > Add role assignment > Cognitive Services OpenAI User** > select the App Service identity. Then set `AdvisorLlm__Mode=LlmWithFallback` and `AdvisorLlm__UseManagedIdentity=true`.
- **Secrets:** store them in **Key Vault**, give the app identity the **Key Vault Secrets User** role, and reference with `@Microsoft.KeyVault(SecretUri=...)` in App settings. Rotate any secret that was shared in chat (OpenAI key, Graph client secret) first.
- **Live Graph data:** needs approval, admin-consented read-only permissions and the Azure RBAC steps in `HANDOFF.md`.
- **Monitoring:** App Service > **Application Insights > Turn on**.
- **CI/CD:** put the code in GitHub and use App Service Deployment Center and Static Web Apps.
- **Not production-ready yet:** audit log is a file, the daily token cap is in memory, and AI latency is 15-18 s (see `HANDOFF.md`).

## Cost and cleanup

B1 App Service is about $13/month; Storage is a few cents. To remove everything: open `rg-hexacontrol` > **Delete resource group**.
