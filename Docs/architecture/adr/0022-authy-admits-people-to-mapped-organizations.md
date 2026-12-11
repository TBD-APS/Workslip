# ADR 0022 — Authy admits people to mapped organizations

**Status:** Accepted

**Owner:** Workslip architecture owner

**Decision:** Product owner, 2026-12-11 (1a: add "Log ind med Authy" next to the
unchanged Microsoft and one-time-code login; 2a: Authy decides the Workslip role
on every Authy sign-in)

**Amends:** [ADR 0021](0021-authy-customer-feature-authority.md) point 2, for
explicitly mapped organizations only

## Context

Authy is MR Software's access authority. People get a role per Authy
organization (`admin`, `employee`, `dispatcher`, `agent`) and Authy decides
whether a person may use an application. Workslip still signs people in through
Microsoft (passkey) and a one-time code, and only admits people who already have
a native Workslip user. A person with Administrator rights in Authy therefore
gets `401` from Workslip until someone also creates the native user by hand.

ADR 0021 point 2 keeps native admission authoritative: Authy decides customer
feature choices, never who may sign in.

## Decision

1. **Add an Authy sign-in, keep the others.** The login page offers
   "Log ind med Authy" next to Microsoft and the one-time code when Authy login
   is configured. Microsoft and one-time-code login keep their native admission
   rules unchanged.
2. **Authorization Code with PKCE, checked twice.** The browser runs the Authy
   Authorization Code flow with PKCE (S256) as the registered public client.
   The API relays the code exchange and accepts the Authy access token only if
   its signature (published keys), issuer `https://authy.mrsoftware.dk`,
   audience (the configured client id) and lifetime are valid **and** Authy's
   introspection says it is active. An inactive token is refused; an
   unreachable Authy refuses with "try again" and never falls back to the
   token alone. Machine and public-account tokens never sign a person in.
3. **Only explicit mappings admit.** `AuthyLogin:Organizations` maps an Authy
   organization id to a Workslip organization id. Nothing is inferred from
   email, Entra tenant, domain or name. A person with no role in a mapped
   organization is refused.
4. **Authy decides the role in mapped organizations.** On every Authy sign-in
   the native role is set from Authy: `admin` becomes `Admin`, `employee`
   becomes `User`. Any other Authy role is refused with a plain message.
   `authy_superadmin` never grants Workslip `Superadmin`, and a native
   `Superadmin` is never changed by Authy.
5. **The Entra object id is the link.** Authy's subject is the person's Entra
   object id. Workslip finds the native user by that id. If there is none, it
   creates a member in the mapped organization with the mapped role, reading
   name and email from Microsoft Graph with the API's existing identity. A
   native user is never moved to another organization; a person whose user
   belongs to another organization is refused and told to contact support.
6. **A normal Workslip session.** A successful Authy sign-in issues the same
   local access token and rotating refresh session as the other sign-ins
   ([ADR 0018](0018-rotating-refresh-sessions.md)).
7. **Off by default.** Without a complete `AuthyLogin` section the button is
   hidden and the endpoints answer `404`. A partial section turns the feature
   off and logs which rule failed, never the values.

For explicitly mapped organizations, point 4 replaces ADR 0021 point 2's
"keep native admission authoritative" for sign-in and role. Native resource
authorization, organization sessions and the customer-feature boundary of
ADR 0021 are unchanged, and unmapped organizations keep native admission.

## Consequences

- Removing a person's Authy role blocks their next Authy sign-in. It does not
  end a Workslip session that already exists, and it does not block Microsoft
  or one-time-code login for the native user. The operations note says how
  long a session lives and how to remove access completely.
- Authy can now promote and demote native users in mapped organizations. A
  native role changed by hand is overwritten at that person's next Authy
  sign-in.
- First sign-in needs Microsoft Graph `User.Read`-level access to the person;
  the API already holds broader Graph permissions (ADR 0001). If Graph is
  unreachable the sign-in is refused with "try again"; a person without email
  or name in Entra is refused.
- Logs carry decisions, error codes and ids, never tokens or email addresses.

See the [operations note](../../operations/authy-login.md) for configuration,
revocation and qualification.
