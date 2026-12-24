# waste-case-intake-processor

This deployable is the **CSoC Case Intake Processor (CIP)**. It listens for Waste Obligations compliance declaration
analytics events and keeps the cases in Case Management in step with the declarations. Other case types will use separate processors.

> **Status:** queue consumer for `submission.created` events reads the declaration from Waste Obligations and calls Case
> Management `POST /cases` with a `completionEvent` (no `callbackUrl`). See [AMCR-699](https://eaflood.atlassian.net/browse/AMCR-699).
> It also handles `submission.amended` and `submission.removed` events (see [Amended and removed declarations](#amended-and-removed-declarations)).
> Admin access and the CSoC import's extract run (reads Waste Obligations into staging) and load run (creates the staged
> cases in Case Management) are also implemented.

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
    participant WO as Waste Obligations
    participant SNS as Analytics topic (SNS)
    participant SQS as Case intake queue (SQS)
    participant CIP as Case Intake Processor
    participant CM as Case Management

    WO->>SNS: submission.created analytics event
    SNS->>SQS: Fan-out to subscriber
    SQS->>CIP: Event delivered
    CIP->>WO: GET organisations/{orgId}/compliance-declarations/{id}
    WO-->>CIP: Compliance declaration
    CIP->>CM: POST /cases completionEvent, displayData, nation, orgId
    CM->>CM: Initial state SUBMITTED (idempotent on sourceSystemId)
    CM-->>CIP: 201 caseId or 200 replay
```

1. Waste Obligations publishes `submission.created` analytics events when a compliance declaration is created.
2. CIP consumes matching events from its queue, reads the declaration from Waste Obligations, and for a created event only
   processes declarations in `Submitted` status.
3. CIP maps the declaration to a Case Management intake request and calls `POST /cases` with `x-cdp-client-id`
   and `x-cdp-auth-key` (see [Case Management caller API keys](https://github.com/DEFRA/waste-regulator-case-management/blob/main/docs/cdp-deployment.md#caller-api-keys)).
   Case Management deduplicates on `sourceSystemId`.
4. Domain systems never call Case Management directly.

Because the queue sits in between, a domain system doesn't need Case Management to be available when it publishes an
event.

### Amended and removed declarations

For an amended event the declaration is read again, so the case follows what it is now, not what the event says.

| Event | Declaration now | What CIP does |
| --- | --- | --- |
| `submission.amended` | `Submitted` | Calls `POST /cases`, which creates the case if it is missing and otherwise changes nothing. |
| `submission.amended` | `Accepted` or `Cancelled` | Calls `POST /cases/source-changes` with the new state, and who changed it, when and why. If there is no case, creates it already decided (in `CANCELLED_AFTER_REOPEN` if it was accepted before it was cancelled); a cancelled one gets a note with the reason. |
| `submission.amended` | No longer exists | Nothing; the `submission.removed` event removes the case. |
| `submission.removed` | Not read | Calls `POST /cases/source-changes` with `REMOVED`, which hides the case. If there is no case, there is nothing to do. |

Case Management decides whether the change moves the case (see [its cases documentation](https://github.com/DEFRA/waste-regulator-case-management/blob/main/docs/cases.md)).
Deploy a version with `POST /cases/source-changes` there first: until then these calls fail, and their messages are retried until they reach the queue's receive limit.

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
- WireMock as a stand-in for Waste Obligations and Case Management, with default stubs in [`compose/wiremock/mappings`](compose/wiremock/mappings). It serves HTTPS on `8443` (used by the intake container so credentials are never sent in clear to a non-loopback host) and HTTP on `8087` (for host-based runs and the integration test over loopback). The intake container trusts the self-signed `wiremock` certificate ([`compose/wiremock/certs`](compose/wiremock/certs)) via `TRUSTSTORE_WIREMOCK` and `LoadCustomTrustStoreFromEnvironment`.
- MongoDB
- This service (intake consumer enabled)

Copy [`.env.example`](.env.example) to `.env` and set `WASTE_OBLIGATIONS_CLIENT_SECRET` (any non-empty value is fine for local WireMock).

```bash
docker compose up --build -d
```

### Intake queue configuration

| Setting | Purpose |
| --- | --- |
| `IntakeEventConsumer__QueueUrl` | SQS queue URL for CSoC intake (local example: `http://localhost:4566/000000000000/waste_case_intake_csoc_analytics_events_queue`) |
| `IntakeEventConsumer__ProcessingEnabled` | `true` to poll the queue; `false` in production templates until CDP wiring is complete |
| `CaseManagement__BaseUrl` | Case Management API base URL. HTTPS, or HTTP only to the local machine; plain HTTP to any other host is refused so `x-cdp-auth-key` is never sent in clear. |
| `CaseManagement__ClientId` | `x-cdp-client-id` for intake (default `case-intake-processor`, must match CM `Auth__CaseIntakeClientId`) |
| `CaseManagement__AuthKey` or `AUTH_SHARED_SECRET__CASE_INTAKE` | API key for `x-cdp-auth-key` (same value as on Case Management). Required in CDP; optional locally when WireMock does not check the header. |
| `CaseManagement__Retry__*`, `CaseManagement__AttemptTimeout__Timeout`, `CaseManagement__TotalRequestTimeout__Timeout` | Optional. Same defaults as Waste Obligations (3 retries on transient failures; POST is not retried). |
| `AWS_ENDPOINT_URL` / `AWS:ServiceURL` | Local only (`compose` env or `appsettings.Development.json`). **Do not** set in production — the SQS client uses IAM/task role when no custom endpoint is configured. |

CDP app-config and secrets for deployed environments: [docs/cdp-app-config.md](docs/cdp-app-config.md).

Waste Obligations publishes declaration analytics to SNS topic `waste_obligations_analytics_events`; this service uses its
own queue subscribed to that topic (same pattern as `waste-obligations-notifications`).

### Waste Obligations configuration

The Waste Obligations client reads compliance declarations with organisation-scoped
`GET organisations/{organisationId}/compliance-declarations/{declarationId}`, using Basic credentials for a client with
the `read` scope. Search (`GET /compliance-declarations`) is also available for other use cases.

| Setting | Purpose |
| --- | --- |
| `WasteObligations__BaseAddress` | Waste Obligations API base address. HTTPS, or HTTP only to the local machine; plain HTTP to any other host is refused so Basic credentials are never sent in clear. In compose, WireMock is reached over HTTPS (`https://wiremock:8443/`). |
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

The `/admin` routes exist only when `AdminEndpoints__Enabled` is `true`. It is `false` by default and `true` locally
(`appsettings.Development.json`). While it is off, every `/admin` route answers `404`.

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
| `POST /admin/import/extract` | `admin:run` | Starts an extract run and returns `202` with its `runId`. The run reads every compliance declaration from Waste Obligations in the background (pages of 100, no sort, no filter), works out the case each one becomes (Case Management's request and the decision notes, or why it can't be created; for an accepted or cancelled declaration the request also says who closed the case and when, from the user id, name and timestamp of the last audit entry for its status) and stages it in `stagingCases`, dated by the declaration's `created` (a declaration accepted and then cancelled becomes one `CSoC` case that starts in `CANCELLED_AFTER_REOPEN`, closed by its last cancellation, with two notes in order: the acceptance note, then the cancellation note), reads Waste Obligations' total again at the end, and records its counts in the run. After a complete read, staged cases not yet loaded whose declaration Waste Obligations no longer has are marked invalid, `deleted-in-source`, and the run checks itself: it asks Waste Obligations for its totals (page size 1) with each filter it supports, one at a time (each status, registration type and country, and each obligation year read), and compares them with what it read, with an `other` row per dimension for what no filter covers; it compares the declarations read with the cases staged, in total (the `staged` row: one case per declaration read, invalid ones included) and per state (the declarations read with each status, less those that can't become a case, against the cases staged in its state that aren't invalid, loaded or not; a declaration accepted then cancelled counts in the `CANCELLED_AFTER_REOPEN` row, not in `CANCELLED`); and it records the staged cases by status, state, invalid reason and nation, in total and per case type, and the ids of the invalid cases by reason (at most 1,000 per reason, with the exact count). A difference is logged as a warning and leaves the run `Succeeded`, with `allMatch: false`; Waste Obligations can't filter by regulator, so regulators are only counted. The run ends `Incomplete` rather than `Succeeded` if the total changed during the run, the total at the end couldn't be read, the number of declarations read differs from that total, or Waste Obligations kept returning full pages more than 10 pages past its total; an incomplete run must be repeated. `409` if a CSoC run is already in progress on any instance; `503` if the Waste Obligations settings aren't set or the staging database can't be reached. |
| `POST /admin/import/load` | `admin:run` | Starts a load run and returns `202` with its `runId`. Only from the latest extract run, when it `Succeeded` and its check has `allMatch: true`; otherwise `409` with the reason (no extract yet, still running, ended another way, or its check found differences). The run sends each `Pending` or `Failed` staged case that extract run saw to Case Management `POST /cases`, with the request exactly as staged, in the background, and records the outcome on the staged case: `Created`, `AlreadyExists` (Case Management already had it), `StateMismatch` (Case Management has it in another state; left as it is, no note) or `Failed` (with the reason), with the Case Management case id and state. For a case with decision notes, it adds them in order (`POST /cases/{id}/notes`, as user `csoc-import`, actor name `CSoC import`, in the case's nation) only if the import created the case in its state (its `case-created` entry has source `csoc-import` and that state), skipping any note the case already has with the same text; if a note fails, the case is `Failed`, so the next load adds only the notes still missing. A later load sends only `Pending` and `Failed` cases, so nothing is created or noted twice. The counts (sent, created, already existing, in another state, failed, and notes added, which counts notes, not cases) are on the run. After every complete load the run checks itself over all the extract run's cases (`loadCheck`): `allMatch` is true only when every case that isn't invalid is `Created` or `AlreadyExists` in its state and no invalid case has a Case Management case; rows compare staged with loaded in total, per state and per nation; the cases behind each difference are listed (not loaded, in another state with both states, invalid with a Case Management case), at most 1,000 of each with the exact count; and Case Management's own total per nation (`GET /cases` as user `csoc-import` in that nation) is shown for information only, since it also counts cases from live intake, with the error type when it can't be read. A difference is logged as a warning and leaves the run `Succeeded`. `409` if a CSoC run is already in progress on any instance; `503` if the Case Management settings aren't set or the staging database can't be reached. |
| `GET /admin/import/runs/{runId}` | `admin:read` | The run (an extract, a load or a delete): its status (`Running`, `Succeeded`, `Incomplete`, `Failed` or `Interrupted`), who started it, when it started and finished, its counts (so far while it is running: Waste Obligations' total at start and at end, fetched, pages, cases inserted, updated and unchanged, pending and invalid, deleted in Waste Obligations, whether it stopped at the page limit, and the declarations read per status, obligation year, registration type, country and regulator, with values Waste Obligations doesn't know counted as `unknown` and missing ones as `missing`; for a load, the extract run it loaded, its counts and its check; for a delete, the cases deleted), the check after a complete read, and, if it failed, the step that failed (`extract`, `load` or `check`), the error type and status code. `404` for an unknown id; `503` if the staging database can't be reached. |
| `DELETE /admin/import/staging` | `admin:run` | Deletes every case of the CSoC import (`CSoC`) in `stagingCases`, whatever its status, once the import is signed off, and returns `200` with the delete's `runId` and the number of cases deleted. It runs under the same lock as an extract and is recorded as a `delete` run; run records are kept. A later extract stages every declaration again. `409` if a CSoC run is already in progress on any instance; `503` if the staging database can't be reached (the run, if started, is recorded `Failed`). |

Runs are recorded in the `stagingRuns` collection, which is also the lock: only one run per case type can be running, on
any instance. A running run renews its 5-minute lease every minute, and each time it reads a page; if a renewal finds
that another start has taken over, the run stops. A load run renews its lease after each case instead. If the service stops normally mid-run, it records the run as
`Interrupted` itself; if its instance crashes, the next start marks the run `Interrupted` once the lease has lapsed. Run
records hold no personal data.

### Metrics

After each complete, checked extract, and each complete load of it, the service records `StagingCases`: the cases the
extract staged, by `CaseType` (`CSoC`), `State` (the Case Management state a case starts in: `SUBMITTED`, `ACCEPTED`,
`CANCELLED` or `CANCELLED_AFTER_REOPEN`, or `none` for invalid cases) and `Result` (`Pending`, a load's outcome
`Created`, `AlreadyExists`, `StateMismatch` or `Failed`, or `Invalid`; each of these for a known state with no such
cases gets `0`). It is a gauge, so a panel should show the latest value, not a sum. Metrics are exported as CloudWatch embedded metric format logs when
`AWS_EMF_ENABLED` is `true` with a valid `AWS_EMF_NAMESPACE`: on when deployed, where CDP supplies the namespace, and
off in Development. With metrics on but no valid namespace, the service logs an error and runs without them. Only listed
dimensions with plain code values are exported. Export is best effort: metrics pending when the process exits may be
lost. To see the documents locally, set `AWS_EMF_ENABLED=true` and `AWS_EMF_ENVIRONMENT=Local`, which writes them to
standard output.

### Logging of calls to other services

Requests to Waste Obligations and Case Management are logged by .NET's built-in HttpClient logging, at Information:
the method, the URL, the status and the duration, once per call and once per attempt, so retries show. Bodies and
headers aren't logged. Its categories start with `System.Net.Http.HttpClient`, so their level can be changed in
configuration. When a call fails, the client also logs a warning with the method, the path and query, the status and,
if the response has a text or JSON body, that body.

### Calling the API with Bruno

The [Bruno](https://www.usebruno.com/) collection in [bruno/](bruno/) calls the health check and the admin endpoints,
with `local` and `dev` environments. Open Bruno, click "Open collection" and select the [`bruno/`](bruno/) folder. See
the [collection documentation](bruno/opencollection.yml) for the admin client and the secrets each environment needs.

### Running

For local runs against WireMock, set Waste Obligations Basic credentials via user secrets (values must match your stubs):

```bash
dotnet user-secrets set "WasteObligations:ClientId" "wiremock-reader" --project WasteCaseIntakeProcessor
dotnet user-secrets set "WasteObligations:ClientSecret" "<your-local-value>" --project WasteCaseIntakeProcessor
dotnet run --project WasteCaseIntakeProcessor --launch-profile WasteCaseIntakeProcessor
```

### MongoDB

The template includes MongoDB. Locally it is started by Docker Compose (`docker compose up -d mongodb`). In CDP
environments the credentials are provided as environment variables, and you can use the CDP Terminal to inspect the
database.

The `stagingCases` collection holds the cases an import expects to create (for CSoC, one `CSoC` case per Waste
Obligations declaration), one per case type and source id: Case Management's request and the decision notes in order
(`decisionNotes`: none for a submitted declaration, one for an accepted or cancelled one, and two, the acceptance then
the cancellation, for a declaration accepted then cancelled, which starts in `CANCELLED_AFTER_REOPEN`), or why the case
can't be created; once loaded, the outcome, the Case Management case id and state, and whether all the notes were
added. A later extract that replaces a loaded case keeps its case id and note flag.
It holds personal data: delete a case type's cases once
its import is signed off (`DELETE /admin/import/staging`).

## Testing

```bash
dotnet test
```

Unit tests in `WasteCaseIntakeProcessor.Test` exercise the intake pipeline with mocks and run `WebApplicationFactory`
for the health endpoint. CI runs this command only; integration tests skip automatically when Docker services are not
available (no floci/WireMock/Mongo on the agent). Broader scenario coverage lives in unit tests; run integration tests
locally when changing the end-to-end path.

### Integration tests (local)

`WasteCaseIntakeProcessor.IntegrationTests` runs two end-to-end scenarios. Each enqueues a message on floci SQS,
processes it in a test `WebApplicationFactory` against WireMock, and confirms the queue is drained (message deleted):

- `submission.created`: Case Management receives a `completionEvent` payload.
- `submission.amended` for a cancelled declaration: Case Management receives the cancellation, and no case is created.

Prerequisites: same as [Docker Compose](#docker-compose) (floci, WireMock, MongoDB). The test host must be the **only**
SQS consumer — stop the compose intake service if it is running on port `8085`.

```bash
docker compose up -d floci wiremock mongodb
docker compose run --rm floci-init
docker compose stop waste-case-intake-processor

dotnet test WasteCaseIntakeProcessor.IntegrationTests
```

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