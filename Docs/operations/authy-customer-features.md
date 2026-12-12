# Workslip customer features through Authy

**State:** Active

**Owner:** Workslip API owner

**Source of truth:** native API/worker admission, the original SDKs and
[`authy.features.json`](../../authy.features.json)

[ADR 0021](../architecture/adr/0021-authy-customer-feature-authority.md) defines
the boundary. Power BI reporting is the first installed customer capability.
The six existing broad module families are not represented as fully integrated
customer switches. Native sign-in, roles, organization/delegation and resource
authorization remain Workslip-owned, except that "Log ind med Authy" admits
people to explicitly mapped organizations and sets their role there
([ADR 0022](../architecture/adr/0022-authy-admits-people-to-mapped-organizations.md),
[Authy login](authy-login.md)).

## Explicit registration

Configure the product's own Authy application and an explicit mapping for each
native Workslip organization. The following values are **synthetic examples**,
not registered production identities:

```json
{
  "CustomerFeatures": {
    "ClientId": "a5400000-0000-4000-8000-000000000001",
    "Organizations": [{
      "Organization": "a5400000-0000-4000-8000-000000000010",
      "AuthyOrganization": "a5400000-0000-4000-8000-000000000004",
      "MachineClientId": "mc_replace_with_registered_metadata_reader",
      "Audience": "a5400000-0000-4000-8000-000000000002",
      "ConnectionId": "a5400000-0000-4000-8000-000000000003",
      "PrivateKeyFile": "/run/secrets/workslip-customer-reader.pem"
    }]
  }
}
```

Use the real registered tuple and a protected P256 private-key file in the
hosting secret system. Never commit or print key/token material. The SDK owns
the machine assertion/exchange; the fixed issuer is `https://authy.mrsoftware.dk`.
The product reader is read-only metadata access, never a human session or an
authorization fallback. GitHub/Entra identities are separate namespaces.

Authy owns catalogue registration and customer changes. The product's exact
management link is `/apps/{registered-client}/organizations/{authy-organization}/features`
on that issuer. A native Workslip Admin role does not grant Authy owner rights.
These registration/activation actions require their own authorized operation.

## Live hosting

The live Container App mounts the reader key as a file. `aca/app.bicep` takes
`customerFeaturesKeySecretUrl`, a versionless Key Vault secret URL. Container
Apps resolves it with the runtime identity `id-workslip-live-app` and mounts it
read-only into the API container at `/run/secrets/workslip-customer-reader.pem`.
An empty URL mounts nothing. The live deploy passes the secret
`workslip-customer-features-key` in Key Vault `motorlivekvks33kz`; the runtime
identity holds Key Vault Secrets User on that one secret only. The URL is not
key material, and the key never reaches the template, an env var or logs.

The mapping itself is in App Configuration `appcs-mrsoftwarev2-live` under
`CustomerFeatures:*` with no label. It holds identifiers only, and
`PrivateKeyFile` is the mounted path above. App Configuration loads at startup,
so a changed key takes effect on the next revision or restart.

To rotate the key, generate a new P-256 key pair locally, set it as a new
version of the secret, replace the public key with **Skift nøgle** on the
Authy connection, then restart the revision. Reads answer
`customer_features_unavailable` between the two changes.

## Runtime behavior

`GET /api/customer-features` is Admin-only and accepts no tenant selector.
It exposes the current native organization, revision (including zero), the
Power BI choice and the exact management link. The original SDK validates the
registered application/customer payload before Workslip maps it to native scope.

- Native authentication/role/organization refusals happen before a customer
  read. A changed role is checked again after the remote wait.
- A verified disabled capability remains visible as disabled metadata; its
  report endpoints return `403 customer_feature_disabled`.
- Missing, partial, unknown or unavailable metadata returns
  `503 customer_features_unavailable` for the optional capability. Provider
  response bodies and credential diagnostics are not exposed.
- Private metadata/report responses use `no-store`, including auth refusals.
- React queries include native user/organization context and cancellation.
  Leader analytics and the Timer report iframe require current availability.
  Ordinary timesheet CSV/PDF actions retain their existing permissions.
- MCP report data passes through the same protected API. Its dashboard builder
  omits unavailable Power BI sections and retains native core sections.
- The scheduled exporter still requires its native Entra/Admin scope, server
  enable switch and configured storage. It checks availability around collection
  and before upload. Pausing retains the previous export and its existing access
  controls; it neither deletes data nor grants a viewer access.

## Original package inputs

`vendor/boney-authy/selection.json` records the three runtime selections and
their unchanged producer manifests. FeatureFlags 0.4.0 comes from `bba6007…`,
Integration 0.3.0 from `a1e1810…`, and ModuleAccess 0.2.0 from `72092b5…`.
Same-version packages from another build are not interchangeable. Use an
isolated NuGet cache if another checkout has different original bytes.
`Directory.Build.targets` checks original archive/cache hashes before build;
`tools/boney/verify-authy-runtime.py` also verifies provenance, exact references
and the installed catalogue. Docker restore inputs include those same files.

The old `.github/boney-feature-flags` 0.3 smoke remains a separate historical
consumer; it is not evidence that the native runtime uses that version.
New apps use the published Boney ProductStarter Authy host and its generated
`docs/authy-standard.md`; do not regenerate Workslip to adopt a starter.

## Privacy and access-control assessment

This change restricts the existing employee/work/report processing; it adds no
report fields, employee scoring, AI system or new use of report data. Existing
customer-controller/Workslip-processor arrangements, lawful-basis ownership,
retention and rights handling for those reports are not redefined by a module
choice. The accountable product owner must continue to verify the existing
processing records; this document makes no legal-compliance claim.

Only the explicitly registered Authy application/customer/machine tuple and
feature metadata cross the identity boundary. Workslip's native organization ID,
employee names, email addresses, worksheet rows and report URLs are not sent to
Authy. Customer/application identifiers still require classification in the
existing identity-service data-flow and processor records before production
registration; a source merge does not authorize that operation. Metadata is read
per request, not written to a new database, analytics stream or audit payload.
Private API responses use `no-store`; browser queries use native scope and no
inactive cache retention. Reports are hidden after a failed refresh.

The DPIA screening for this access-control change identifies no expanded
employee monitoring, new sensitive-data category or automated individual
decision. Authorization, role revocation during the external wait, wrong-customer
payload, disabled/unavailable metadata and preserved ordinary exports are the
specific regression risks. Use synthetic data only in the maintained SQL/API
and browser tests. Production registration, existing contractual evidence and
runtime verification remain separate release gates.

## Qualification and release

```bash
python3 tools/boney/verify-authy-runtime.py
python3 tools/boney/test_authy_runtime.py
dotnet build src/BE/WorkslipApi/Workslip.Api.csproj --configuration Release
dotnet test src/BE/WorkslipApi/Workslip.Tests --configuration Release
WORKSLIP_POSTMAN_FOCUSED_CUSTOMER_FEATURES_ONLY=true bash src/BE/WorkslipApi/Postman/run-hosted-integration.sh
```

The focused Postman mode starts disposable SQL Server and the real native API.
Its synthetic-only loopback protocol exercises the original SDK, not an
all-enabled product adapter. The regular Postman and authenticated Playwright
runners use the same isolated connection; it is never selected in Production.
The browser runner covers Leader analytics and Timer on desktop/phone, including
customer pause, unavailable metadata and recovery while retaining core work.
Use stable IDs for those controls and retain the normal CI/review gates.

Keep executed pass/fail results in the delivery evidence/PR. A source merge or
a synthetic test is not production registration, deployment or activation.
Observe the actual serving revision through the existing release path before
claiming production behavior. No new vault, human data role or restoration is
part of this integration.

## Read-only membership snapshots

The membership reader is a separate, optional integration. Workslip owns native
users, roles, filials and invitations. Register an entry under
`Authy:ProductMemberships:Installations` with `InstallationId`, `OrganizationId`
(the Authy ID), and `NativeOrganizationId` (the Workslip ID). Set
`Authy:ProductMemberships:Issuer` to the approved Authy HTTPS origin and
`Authy:ProductMemberships:ClientId` to the registered app ID. The Workslip
Entra tenant is read from `Azure:AdOAuth:TenantId`. Authy must independently
allow the same tuple and the Workslip origin. Configure an existing native
organization only after verifying its data boundary. Separate test and
production installations must use different native organization IDs in v1.

The private GET at `/api/integrations/authy/memberships/v1` accepts a short-lived
Authy-signed membership proof. Its dedicated audience and purpose are valid for
this read only. The receiver matches that proof's organization and installation
claims against its configuration and requires a current native Admin in the
selected organization, matched by tenant issuer and Entra object ID. A native
Admin sees the same user kind as their own account and never receives platform
Superadmin records. Branch rows must belong to the same native organization.
Foreign, missing, ambiguous or oversized sources fail closed. Existing login
and membership operations use their own authentication schemes.

The snapshot is generated on request and marked private and non-cacheable.
It contains native record IDs, display names, tenant-bound identity pairs, native
roles, branch names/IDs and membership or invitation status for the authorized
organization. The new response carries no email, phone number, invitation
secret or credentials. Workslip and Authy keep no copy of the snapshot. An
effective status describes the current native role and linked identity;
invitation-only records stay pending or denied when expired or revoked.
Ordinary profile, membership and invitation retention remain governed by the
native Workslip records.

This is a display flow for authorized identity administrators. The product
owner must verify the controller's purpose and permission for the selected
installation and record the identity-service processing and retention assessment
before hosted activation. This contract makes no external Graph calls,
automated decisions or entitlement changes. To roll back, remove the mapping
on both sides. Removing the Workslip configuration unregisters the route.
