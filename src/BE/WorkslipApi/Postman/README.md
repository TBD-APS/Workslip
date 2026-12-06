# Workslip Postman integration tests

**Status:** Active  
**Owner:** API owner  
**Source of truth:** endpoint code and runtime OpenAPI; `postman_collection.json` is executable integration coverage  
**Review cadence:** on public API-contract or authentication changes

Purpose: execute the active `Workslip.Api` contract assertions against an isolated non-production API. Parsing the collection is source validation only; runtime evidence requires Newman to execute the requests and `pm.test` assertions.

## Contract ownership

Use these together:

1. endpoint and contract source under `src/BE/WorkslipApi`;
2. runtime `/openapi/v1.json` for the exact running build when API reference endpoints are enabled;
3. `postman_collection.json` for executable examples, pre-request scripts and assertions;
4. focused synthetic-role collections such as `auditor_scope.postman_collection.json` for authorization flows that require multiple seeded identities;
5. `Docs/api` for shared semantics, compatibility policy and integration guidance.

Do not maintain or depend on a separate hand-written endpoint catalog. Endpoint registrations and runtime OpenAPI own the route inventory.

Development/release-test exposure is fail-closed in `ConfigureDevEnvironment`: `/api/dev/*` is mapped only in ASP.NET Development, while OpenAPI/Scalar are additionally controlled by the resolved release-testing policy. The hosted CI flow relies on that Development-only boundary for synthetic local bearer tokens; it never enables the endpoint in staging or production.

## GitHub-hosted CI

For every non-documentation CI run, the `Postman integration (ephemeral)` job creates an isolated runtime on a GitHub-hosted Ubuntu runner:

1. generate a random SQL Server password and JWT signing key for the run;
2. start SQL Server 2022 Developer in Docker;
3. start `Workslip.Api` in ASP.NET Development against the ephemeral database;
4. apply local migrations and seed synthetic development data;
5. obtain bearer tokens for the seeded synthetic Superadmin, Admin, User and Auditor identities through `/api/dev/token`;
6. execute `auditor_scope.postman_collection.json` with the Admin/User/Auditor tokens to prove the job audit-scope authorization boundary, including role denial, validation, list count, direct job/history/PDF/image denial and restoration;
7. execute `refresh_session.postman_collection.json` to prove HttpOnly cookie issuance, rotation, absence of refresh material in JSON, server-side logout, post-logout rejection, and recovery of a refresh whose response was lost (it waits 31 seconds to pass the concurrent-refresh window, then proves that the superseded replacement revokes the session);
8. initialize the main collection with the synthetic Superadmin bootstrap token, then allow its Development-only `/api/dev/token` flow to switch to the tenant identity used by the remaining workflow;
9. fail `CI Gate` on request/assertion/runtime failure;
10. stop the API and force-remove the SQL container through an `EXIT` trap, including failure/cancellation paths that allow shell cleanup to run.

Before Newman executes the main collection, `run-integration-tests.sh` creates a temporary execution copy through `prepare-integration-collection.mjs`. The preparation seeds the bootstrap bearer token into **collection scope** rather than Newman environment scope, so the collection's Development-only token request can intentionally replace it later. When that identity changes, the preparation also keeps `actorUserId` and `actorRole` synchronized with the new token. It then completes the canonical job smoke fixture with the minimum synthetic worksheet and a checked control point required by the server-side submit-ready invariants. The preparation fails closed if the expected auth variable, token script, job pre-request script or `POST /api/jobs` fixture cannot be found, never edits the checked-in collection, and does not relax the status assertion. This keeps the end-to-end `Draft → InReview` success smoke valid while the backend remains authoritative about worksheet, control-point and closure-state requirements.

No persistent integration API, database or GitHub bearer-token secret is required. The random database/JWT credentials and bearer tokens exist only inside the runner and are masked in GitHub Actions output.

The focused Auditor-scope collection is intentionally hosted-runner-only because it depends on the deterministic Development seed identities. It is not a substitute for the normal contract collection and must never require production identities or production data.

The root `docker-compose.yml` remains the local Seq development service. CI does not extend that compose contract merely to host one isolated test dependency; it uses the same ephemeral SQL-container pattern as Workslip's existing local Playwright workflow.

The canonical hosted runner entrypoint is:

```bash
bash src/BE/WorkslipApi/Postman/run-hosted-integration.sh
```

It requires Docker, .NET, Node.js, `curl` and `openssl`, all supplied by the GitHub-hosted job after its setup steps.

### Authy customer reporting boundary

The regular hosted runner also executes `customer_features.postman_collection.json`
against its disposable SQL Server and native API. An explicit Development-only
loopback fixture performs the original SDK's signed exchange. It verifies native
authentication/roles before any metadata read, exact customer scope, revision zero,
the live SQL reporting endpoint, customer pause, provider outage and recovery.
The fixture never selects a production connection or sends employee/report data
to Authy. Run this boundary alone with:

```bash
WORKSLIP_POSTMAN_FOCUSED_CUSTOMER_FEATURES_ONLY=true bash src/BE/WorkslipApi/Postman/run-hosted-integration.sh
```

JSON parsing alone does not establish that these HTTP assertions passed.

### Approved-case correction regression

The hosted runner also executes `job_correction.postman_collection.json` with synthetic Admin/User identities. It creates a Diverse case to isolate lifecycle routing from KLS form validation, submits it as the employee, reassigns it to the reviewer, approves and reopens it, then reads back the employee assignment and correction notification. It also checks that a repeated reopen does not duplicate the notification and that resubmission followed by rejection still notifies the employee.

Run only this flow against a fresh, automatically cleaned-up local SQL/API environment:

```bash
WORKSLIP_POSTMAN_FOCUSED_CORRECTION_ONLY=true bash src/BE/WorkslipApi/Postman/run-hosted-integration.sh
```

This proves persisted in-app notification history, not delivery to a physical push device.

## Controlled external/local run

`run-integration-tests.sh` can still execute the general collection against an explicitly supplied localhost or isolated staging target:

```bash
cd src/BE/WorkslipApi/Postman
WORKSLIP_AUTH_TOKEN=<synthetic-test-token> \
  ./run-integration-tests.sh https://<isolated-staging-api-base-url>
```

Equivalent with environment variables:

```bash
WORKSLIP_INTEGRATION_BASE_URL=https://<isolated-staging-api-base-url> \
WORKSLIP_AUTH_TOKEN=<synthetic-test-token> \
  ./run-integration-tests.sh
```

The runner refuses URLs that do not look like localhost/test/staging unless `ALLOW_PRODUCTION_INTEGRATION_TESTS=true` is explicitly set. That override is not approved for normal CI. Production data and production bearer tokens must never be used.

The focused `auditor_scope.postman_collection.json` is not part of this generic external runner because its assertions require three known synthetic roles in the same tenant. Use the hosted ephemeral runner for that evidence, or provide an independently isolated equivalent environment and tokens without weakening the assertions.

## Test data strategy

The hosted CI runtime starts with a fresh SQL Server database and synthetic development seed for each job. Collection variables generate unique values where supported. This removes cross-PR mutation races and means full-suite runs do not need serialization against a shared environment.

A request that invokes a real external integration is still a real integration boundary. Do not introduce mocks merely to make the full collection green. If a boundary cannot safely run in the ephemeral job, classify it explicitly and give it its own appropriate isolated evidence rather than silently skipping it.

## Coverage expectation

For every public contract change, update the matching Postman request/assertions when executable integration behaviour changes. Cover success plus material validation, permission, not-found, conflict, retry/idempotency and tenant-isolation behaviour where Postman is the appropriate boundary.

A collection description, JSON parse or syntax check is not runtime API evidence. Source, runtime OpenAPI, focused backend tests and the executed Newman result are distinct evidence layers.
