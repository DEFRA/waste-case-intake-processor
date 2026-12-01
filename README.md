# waste-case-intake-processor

This deployable is the **CSoC Case Intake Processor (CIP)**. It listens for Waste Obligations compliance declaration
analytics events and (in later work) creates cases in Case Management. Other case types will use separate processors.

> **Status:** queue plumbing, an SQS consumer for `submission.created` events, a Waste Obligations read client, admin
> access and the CSoC import's extract run (read and count only) are implemented. Case Management `POST /cases` is
> not implemented yet ([AMCR-667](https://eaflood.atlassian.net/browse/AMCR-667)).

- [How it works](#how-it-works)
- [Local development](#local-development)
- [Testing](#testing)
- [Formatting](#formatting)
- [Health check](#health-check)
- [Dependabot](#dependabot)
- [SonarCloud](#sonarcloud)
- [Licence](#licence)

## How it works

The example below shows a submission that creates a new case.

```mermaid
sequenceDiagram
    participant DS as Domain System API
    participant SNS as Domain Events Topic (SNS)
    participant SQS as Case Intake Queue (SQS)
    participant CIP as Case Intake Processor
    participant CM as CM Backend

    DS->>SNS: Domain event published
    SNS->>SQS: Fan-out to subscriber
    SQS->>CIP: Event delivered
    CIP->>CM: GET /cases?sourceSystemId={id}
    CM-->>CIP: 404 No existing case
    CIP->>DS: GET /submissions/{id}
    DS-->>CIP: Full submission payload
    CIP->>CM: POST /cases { sourceSystemId, caseType,<br/>nation, callbackUrl, displayData, createdAt }
    CM->>CM: Load CaseModuleConfig · set stateId=SUBMITTED<br/>set isTerminal=false · write audit entry
    CM-->>CIP: 201 { caseId }
```

1. A domain system publishes an event when a submission is made or changes. The event reaches CIP through the case
   intake queue.
2. CIP asks Case Management whether there is already an open case for the submission.
3. CIP fetches the submission data from the domain system.
4. If there is no open case, CIP creates one in Case Management; otherwise it updates the existing case. Domain systems
   never call Case Management directly.

Because the queue sits in between, a domain system doesn't need Case Management to be available when it publishes an
event.

## Local development

### Prerequisites

- .NET SDK 10
- Docker

### Docker Compose

[compose.yml](compose.yml) starts a local environment with:

- [floci](https://floci.io) for AWS services (S3, SQS, SNS)
- `floci-init` — creates SNS topic `waste_obligations_analytics_events` and SQS queue
  `waste_case_intake_csoc_analytics_events_queue` with a fan-out subscription (`RawMessageDelivery=true`)
- Redis
- MongoDB
- This service (intake consumer enabled)

```bash
docker compose up --build -d
```

### Intake queue configuration

| Setting | Purpose |
| --- | --- |
| `IntakeEventConsumer__QueueUrl` | SQS queue URL for CSoC intake (local example: `http://localhost:4566/000000000000/waste_case_intake_csoc_analytics_events_queue`) |
| `IntakeEventConsumer__ProcessingEnabled` | `true` to poll the queue; `false` in production templates until CDP wiring is complete |
| `IntakeEventConsumer__HandledEventTypes__0` | Defaults to `submission.created`; additional types can be added |
| `AWS_ENDPOINT_URL` / `AWS:ServiceURL` | Local only (`compose` env or `appsettings.Development.json`). **Do not** set in production — the SQS client uses IAM/task role when no custom endpoint is configured. |

Waste Obligations publishes declaration analytics to SNS topic `waste_obligations_analytics_events`; this service uses its
own queue subscribed to that topic (same pattern as `waste-obligations-notifications`).

### Waste Obligations configuration

The Waste Obligations client reads compliance declarations with `GET /compliance-declarations`, using Basic
credentials for a client with the `read` scope.

| Setting | Purpose |
| --- | --- |
| `WasteObligations__BaseAddress` | Waste Obligations API base address. HTTPS, or HTTP to the local machine. |
| `WasteObligations__ClientId` | This service's client id on the Waste Obligations access list. It must match the id there exactly, including case. |
| `WasteObligations__ClientSecret` | That client's secret. Provide it as a CDP secret. |
| `WasteObligations__XApiKey` | Optional, local only. A CDP developer API key, sent as `x-api-key`, for running this service locally against Waste Obligations on a CDP environment through its ephemeral-protected gateway (for dev, `https://ephemeral-protected.api.dev.cdp-int.defra.cloud/waste-obligations/`), as the regulators frontend's `WASTE_OBLIGATIONS_X_API_KEY` does. Leave it unset in deployed environments. |
| `WasteObligations__Retry__*`, `WasteObligations__AttemptTimeout__Timeout`, `WasteObligations__TotalRequestTimeout__Timeout` | Optional. Default: 3 retries with exponential backoff on server errors and timeouts, 15 seconds per attempt, 60 seconds in total. Each attempt includes reading the response body, so a response that fails or stalls part way is retried. |

Waste Obligations must list the client: `Acl__Clients__<clientId>__Type=ApiKey`, `Acl__Clients__<clientId>__Secret`
and `Acl__Clients__<clientId>__Scopes__0=read` in its own secrets. The service starts without these settings; the
client refuses to send until they are set. Locally, a Waste Obligations instance started with its development settings
accepts `Developer` / `developer-pwd`.

### Admin access

Routes under `/admin` need Basic credentials for a client on this service's own access list. A call without valid
credentials gets `401`, and a client without the route's role gets `403`; an authorised call gets `503` until the
service has finished starting. `/health` stays anonymous.

| Setting | Purpose |
| --- | --- |
| `Acl__Clients__<clientId>__Type` | `ApiKey`. |
| `Acl__Clients__<clientId>__Secret` | The client's secret. Provide it as a CDP secret. Generate it with `openssl rand -hex 32`. |
| `Acl__Clients__<clientId>__Scopes__0` (`__1`, …) | `admin:run` to start runs, `admin:read` to read them. A client that needs both lists both. |

The client id must match exactly, including case. With no clients, every admin call is refused: that is how admin
access is switched off. The list isn't checked at start-up, so a malformed entry doesn't stop the service; that client
just can't authenticate.

### CSoC import

| Route | Role | What it does |
| --- | --- | --- |
| `POST /admin/csoc-import/extract` | `admin:run` | Starts an extract run and returns `202` with its `runId`. The run reads every compliance declaration from Waste Obligations in the background (pages of 100, no sort, no filter) and logs a summary: Waste Obligations' total, declarations fetched, pages and duration. If Waste Obligations keeps returning full pages more than 10 pages past its total, the run stops and logs a warning. Nothing is stored yet. `409` if a run is already in progress on this instance; `503` if the Waste Obligations settings aren't set. |
| `GET /admin/csoc-import/runs/{runId}` | `admin:read` | Not implemented yet (`501`). |

A run is kept in memory: a restart loses it, and the one-run-at-a-time check covers only the instance that received
the call.

### Calling the API with Bruno

The [Bruno](https://www.usebruno.com/) collection in [bruno/](bruno/) calls the health check and the admin endpoints,
with `local` and `dev` environments. Open Bruno, click "Open collection" and select the [`bruno/`](bruno/) folder. See
the [collection documentation](bruno/opencollection.yml) for the admin client and the secrets each environment needs.

### Running

```bash
dotnet run --project WasteCaseIntakeProcessor --launch-profile WasteCaseIntakeProcessor
```

### MongoDB

The template includes MongoDB. Locally it is started by Docker Compose (`docker compose up -d mongodb`). In CDP
environments the credentials are provided as environment variables, and you can use the CDP Terminal to inspect the
database.

## Testing

```bash
dotnet test
```

Tests run the full `WebApplication` in memory using `WebApplicationFactory`.

The build treats warnings as errors and runs the [SonarAnalyzer](https://www.nuget.org/packages/SonarAnalyzer.CSharp)
rules (see [Directory.Build.props](Directory.Build.props)), so analyzer findings fail the build.

## Formatting

Code is formatted with [CSharpier](https://csharpier.com/), installed as a local .NET tool. The pull request
workflow fails if any file is not formatted.

```bash
dotnet tool restore
dotnet csharpier format .   # format all files
dotnet csharpier check .    # check formatting, as CI does
```

## Health check

`GET /health` returns `200 OK` with the body `Healthy`. CDP uses this endpoint to check that the service is running.

## Dependabot

Dependabot is enabled in [.github/dependabot.yml](.github/dependabot.yml). Every Monday it checks the direct NuGet
dependencies and the GitHub Actions versions, with test dependencies grouped into a single pull request.

## SonarCloud

The SonarCloud scan runs on every pull request and on every publish from `main`, using
[.github/workflows/sonarcloud.yml](.github/workflows/sonarcloud.yml). It analyses the code and uploads test coverage.
Results are on the [SonarCloud dashboard](https://sonarcloud.io/dashboard?id=DEFRA_waste-case-intake-processor).

## Licence

The Open Government Licence (OGL) was developed by the Controller of Her Majesty's Stationery Office (HMSO) to enable
information providers in the public sector to license the use and re-use of their information under a common open
licence.

It is designed to encourage use and re-use of information freely and flexibly, with only a few conditions.
