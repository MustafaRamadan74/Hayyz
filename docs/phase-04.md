# Stage 04 · Accounts, permissions, history and review

Mustafa authorized the stage and confirmed that Docker is a local development tool. The browser remains the client for staff and application administrators.

The migrations add ASP.NET Core Identity backed by PostgreSQL with four seeded roles and UUIDs. Access grants identify a user, layer, scope and action. The workflow stores requests, proposed items, base snapshots and lineage independently of the original Esri review lookup. Table details and retention rules are in docs/data/schema-map.md.

The publication service locks the request and the affected registry rows. It checks reviewer eligibility, explicit scoped grants and base versions. The business handler shares the transaction with the version changes, decision and audit events. Stage 10 will supply the production publishing workflow. Demo accounts and sign-in are scheduled for stages 06 and 07 respectively.

## Acceptance

The isolated PostgreSQL test exercised the real Identity stores and verified a generated password against its stored hash. It created a two-item request and confirmed that PostgreSQL rejected a wrong-layer reference and an incomplete decision. The review service rejected self-approval.

An injected failure after the first parcel and version updates rolled back the parcel write, version increment and audit output and retained submitted status. A successful retry advanced two versions, archived one feature, recorded the proposer and reviewer with the before/after statuses, and left the original lookup value intact. Replaying the approval returned the existing outcome without invoking the publication handler again.

In pgAdmin, view auth.roles to review the four roles. The test accounts and request existed only in the disposable database. See the phase verification script and the schema map for repeatable checks.

The final locked build reported zero warnings and errors. All four xUnit tests and three Playwright regression tests passed. The local development database has the three stage 04 migrations and all four roles. Stage 04 is ready for owner review.
