# Workslip login through Authy

**State:** Configuration gated (off until `AuthyLogin` is set)

**Owner:** Workslip API owner

**Source of truth:** `AuthyLoginSettings`, `AuthyLoginService` and
`AuthyProtocolClient` in the API; `authyLogin.ts` and `AuthyCallback.tsx` in the
frontend

[ADR 0022](../architecture/adr/0022-authy-admits-people-to-mapped-organizations.md)
defines the boundary: Authy admits people to explicitly mapped organizations and
decides their role there. Microsoft and one-time-code login are unchanged.

## Configuration

All keys live under `AuthyLogin`. Without the section the feature is off: the
login page shows no Authy button, `GET /api/auth/authy/config` answers
`{"enabled":false}` and the other Authy endpoints answer `404`. A partial or
invalid section also turns the feature off, and startup logs which rule failed
(never the values).

| Key | Value |
| --- | --- |
| `AuthyLogin:ClientId` | The client id of the Workslip application registered in Authy (lowercase GUID). |
| `AuthyLogin:RedirectUri` | The exact callback registered in Authy: `https://<workslip-host>/auth/callback`. HTTPS only. |
| `AuthyLogin:Organizations:{i}:AuthyOrganizationId` | An Authy organization id. |
| `AuthyLogin:Organizations:{i}:WorkslipOrganizationId` | The Workslip organization it admits people to. |
| `AuthyLogin:Authority` | Leave unset. Defaults to `https://authy.mrsoftware.dk`; only Development may point it at a loopback test provider. |

Each Authy organization and each Workslip organization may appear once. The
issuer is fixed: `https://authy.mrsoftware.dk`.

### Live values

The live API reads Azure App Configuration `appcs-mrsoftwarev2-live` (keys
without a label) at startup, so a new revision of `ca-workslip-live-app` is
needed after the keys are set. Setting them is an operations change and needs its
own approval.

| Key | Live value |
| --- | --- |
| `AuthyLogin:ClientId` | `7e72d2f9-db04-46d4-a672-98dfd44ff11b` (Authy app "Workslip") |
| `AuthyLogin:RedirectUri` | `https://app.mrsoftware.dk/auth/callback` |
| `AuthyLogin:Organizations:0:AuthyOrganizationId` | `6d8403bf-21cb-41bd-aa31-e92a9a035235` (MR Software) |
| `AuthyLogin:Organizations:0:WorkslipOrganizationId` | The id of the MR Software organization in the live Workslip database. It is not in source; read it from the live Superadmin organization list or the `Organizations` table. |

Authy must list `https://app.mrsoftware.dk/auth/callback` as the Workslip app's
redirect URI, give the organization's app rule *Allow*, and give each person an
`Administrator` or `Medarbejder` role there.

## Sign-in flow

1. The login page reads `GET /api/auth/authy/config` and shows
   "Log ind med Authy".
2. The browser runs the Authorization Code flow with PKCE (S256) against Authy's
   `/authorize`, with a random `state` kept in session storage for ten minutes.
3. `/auth/callback` checks `state` and sends the code and verifier to
   `POST /api/auth/authy/token`. The API exchanges them at Authy's `/token` as the
   public client (no secret) and returns only the access token.
4. `POST /api/auth/authy-login` validates the token's signature against Authy's
   published keys, issuer, audience (`ClientId`) and lifetime, then asks Authy's
   `/introspect` whether it is still active.
5. The API keeps the person's roles in mapped organizations and maps them:
   `admin` → `Admin`, `employee` → `User`. Other roles are refused. If more than
   one mapped organization admits a person without a Workslip user, the browser
   shows a plain organization choice; with one it signs straight in.
6. The native user is found by Entra object id (Authy's subject). A missing user
   is created in the mapped organization with name and email read from Microsoft
   Graph. An existing user gets the Authy role, unless they are `Superadmin`.
7. The API issues the normal Workslip session: a local access token and the
   rotating refresh cookie.

## Refusals

The browser shows the message; the code is for logs and support.

| HTTP | Code | When |
| --- | --- | --- |
| 404 | `authy_login_disabled` | Authy login is not configured. |
| 400 | `authy_invalid_request` | Malformed code, verifier or token request. |
| 401 | `authy_invalid_grant` | Authy refused the code (expired, reused, wrong verifier). |
| 401 | `authy_token_invalid` | Signature, issuer, audience, lifetime or claims are wrong. |
| 401 | `authy_access_inactive` | Authy introspection says the token is no longer active. |
| 401 | `authy_no_workslip_access` | No role in a mapped organization. |
| 401 | `authy_role_not_allowed` | Only roles other than Administrator or Medarbejder. |
| 403 | `authy_other_organization` | The person's Workslip user belongs to another organization. |
| 409 | `authy_organization_choice_required` | The browser must ask which organization. |
| 409 | `authy_email_in_use` | Another Workslip user already has the person's email. |
| 409 | `authy_identity_ambiguous` | More than one Workslip user has the Entra object id. |
| 401 | `authy_profile_missing` | Entra has no email or name for a new person. |
| 503 | `authy_unavailable` | Authy, its keys, its introspection or Microsoft Graph did not answer, or a simultaneous first sign-in of the same person held the database lock. Trying again works. |

There is no fallback to the token alone when Authy cannot introspect.

## Revocation and session lifetime

- **Removing a person's Authy role** (or the app rule) blocks their **next**
  Authy sign-in. It does not end a Workslip session that already exists.
- **An existing Workslip session** keeps working with the person's native user:
  the access token lives 60 minutes (`Jwt:ExpiryMinutes`) and is renewed by the
  refresh session for up to 90 days, or until it has been unused for 14 days
  ([ADR 0018](../architecture/adr/0018-rotating-refresh-sessions.md)). The
  refresh does not ask Authy.
- **Microsoft and one-time-code login** keep working for the native user.
- **To remove access completely**, also delete the person's Workslip user (or
  change their native role). Each request reads the native user and role from
  the database, cached for at most one minute per API replica, so this takes
  effect within about a minute.
- A native role changed by hand is overwritten at the person's next Authy
  sign-in in a mapped organization.

## Privacy and logging

The API logs decisions, error codes and ids. It never logs tokens, codes,
verifiers or email addresses. First sign-in reads the person's display name and
email from Microsoft Graph with the API's existing managed identity and stores
them on the new native user, as an invitation does today. Tokens stay in browser
memory; only the PKCE state and verifier sit in session storage until the
callback.

## Qualification

- API unit tests: `Workslip.Tests/Auth/Authy` (settings, token claims, protocol
  client against a synthetic Authy, and every admission rule).
- Frontend tests: `Login.authy.test.tsx` and `AuthyCallback.test.tsx`.
- Browser journey: `src/FE/scripts/playwright-authy-login.mjs`, run by
  `run-playwright-ephemeral.sh` against the synthetic loopback Authy in
  `tools/boney/authy-login-fixture.mjs`. It signs a linked member in with one
  click, follows an Authy role change to `Admin`, and shows the refusals for a
  dispatcher role and for withdrawn access on a phone.
