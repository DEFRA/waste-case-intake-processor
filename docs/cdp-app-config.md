# CDP deployment notes (waste-case-intake-processor)

Application code aligns with [waste-regulator-case-management](https://github.com/DEFRA/waste-regulator-case-management)
caller API keys ([`docs/cdp-deployment.md`](https://github.com/DEFRA/waste-regulator-case-management/blob/main/docs/cdp-deployment.md)).
Config for deployed environments is normally maintained in **DEFRA/cdp-app-config** and CDP secrets — not in this repo.

## Required before enabling intake in a CDP environment

| Item | Where | Notes |
| --- | --- | --- |
| `CaseManagement__BaseUrl` | cdp-app-config (this service) | CM API base URL for that environment. Required before intake can create cases; until then the host still starts and `/health` works with the template placeholder. |
| `CaseManagement__ClientId` | cdp-app-config (optional) | Default in code is `case-intake-processor` (must match CM `Auth__CaseIntakeClientId`). |
| `AUTH_SHARED_SECRET__CASE_INTAKE` | CDP secrets (this service) | Same value as on Case Management. Sent as `x-cdp-auth-key` on `POST /cases`. |
| `IntakeEventConsumer__ProcessingEnabled` | cdp-app-config | Keep `false` until URL and intake API key are set. |
| Intake queue URL / fan-out subscription | Platform ops | SQS queue subscribed to WO analytics topic (per AMCR-699). |

Waste Obligations read credentials (`WasteObligations__*`) remain as documented in the [README](../README.md).

## Switching on the admin endpoints

| Item | Where | Notes |
| --- | --- | --- |
| `AdminEndpoints__Enabled` | cdp-app-config | `true` maps the `/admin` routes (today the CSoC import's). Defaults to `false`; while it is off, every `/admin` route answers `404`. `true` in dev and test, `false` elsewhere for now. |

## Case Management side (usually no code change)

Case Management should already expose `AUTH_SHARED_SECRET__CASE_INTAKE` and `Auth__CaseIntakeClientId` (default
`case-intake-processor`) for the environment. CIP must use the **paired** client id and key documented there.