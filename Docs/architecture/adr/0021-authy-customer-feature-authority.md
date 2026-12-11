# ADR 0021 — Authy owns customer feature choices

**Status:** Accepted

**Owner:** Workslip architecture owner

**Decision:** Owner's cross-product Authy standard, 2026-12-06

## Context

New MR Software applications inherit Authy integration and customer feature
configuration through Boney. Workslip already owns its native users, Entra
identities, organization sessions, roles and resources. A customer feature choice
must intersect those controls, rather than replace them.

[ADR 0015](0015-workslip-module-access-consumer-contract.md) introduced six broad
module families with an interim all-enabled implementation. It described a
future Saassy projection and last-known-good policy. That projection is not the
implemented customer-feature authority.

## Decision

1. **Authy is the customer-choice writer.** The installed
   `power-bi-reporting` capability is read through the original Boney
   FeatureFlags 0.4.0 and Integration 0.3.0 SDKs. Workslip supplies its catalogue,
   explicit native-organization-to-Authy-organization mappings and a registered
   machine metadata connection. Neither Entra tenant IDs, email, GitHub merger
   IDs nor request parameters infer an Authy customer or owner.
2. **Keep native admission authoritative.** (Amended by
   [ADR 0022](0022-authy-admits-people-to-mapped-organizations.md): for
   explicitly mapped organizations, Authy admits people and decides their role
   at Authy sign-in.) HTTP requests require the existing
   native Admin policy and a current native actor/organization check around the
   SDK wait. Signed Superadmin organization sessions retain their existing
   home/target semantics. Report reads check again before returning data. The
   background exporter resolves its current native Entra/Admin scope and checks
   the customer choice before collection, between months and before storage.
   A machine metadata credential never signs a person into Workslip.
3. **Start with an explicit installed capability.** Power BI analytics, report
   links, the scheduled Power BI worksheet projection, their UI panels and MCP
   projections use this choice. Existing job/time workflows and monthly
   CSV/PDF documentation exports keep their native authorization. This does not
   claim that all six broad module families have been migrated.
4. **Close only the optional capability on uncertainty.** Missing/partial
   configuration, an unknown native mapping, a foreign payload or an Authy
   outage cannot invent an enabled choice or reuse a previously enabled result.
   They make the optional report unavailable. Foundation, native login,
   operational repair and the ordinary job/time workflows remain native.
5. **Read-only product controls.** Admins see current availability and an exact
   Authy management link. Workslip exposes no second customer-feature writer.
   Metadata, report queries and embedded views are scoped to the current native
   session; a pause removes report UI and stops new scheduled exports. Existing
   exported files are retained with their existing native/Entra access rules.
   Reactivating availability never changes those storage permissions.
6. **Retain original producers.** The runtime SDKs, their original producer
   manifests and archive hashes are committed together. Build/cache guards and
   CI verify the native references. The older isolated feature-smoke consumer
   remains separate. No same-version rebuild or edited shared implementation
   substitutes for a published original.

For this installed capability, this decision supersedes ADR 0015's proposed
Saassy transport and last-known-good behavior. Its effective-access intersection,
Workslip-owned boundary and always-on Foundation remain applicable. Its six
family seams remain interim until separately integrated and qualified. Saassy
retains control-plane operations, not a parallel customer-choice authority.

## Consequences and qualification

There is no domain database migration for this integration. Production requires
an explicit registered application/customer/machine connection and the normal
product release path; merging source does not activate a customer or change IAM.
The service's existing `PowerBiExport:Enabled` switch and storage requirements
also remain necessary. A feature choice cannot override an operational switch.

Qualification covers the original signed SDK protocol, native role revocation
around the remote wait, direct HTTP permission/tenant/disabled/unavailable cases
against disposable SQL Server, background export admission, MCP behavior and
desktop/phone pause/recovery journeys. Source, executed tests, merge, deployment
and customer activation are reported separately.

See the [operational contract](../../operations/authy-customer-features.md) and
the [installed catalogue](../../../authy.features.json).
