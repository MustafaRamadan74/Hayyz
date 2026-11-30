# Stage 10 · Review and publication

Mustafa authorized Stage 10. The API provides the scoped review queue, draft creation and revision, submission, comparison, approval, reasoned rejection and a linked correction draft. Approved feature cards keep their own version and source-CRS geometry. The comparison includes each item's original, proposed and current approved values as well as sheet links. A rejected request retains its decision and reason.

Single and multi-feature requests use the existing transactional publisher. A new feature or other review item uses the same publication entry point. Submission records each existing feature's base attributes, geometry and links. Approval takes locks in feature UUID order and checks every base version and sheet link before publication. An approval commits the actual feature edits, links, registry versions, decision and audit together.

The Stage 10 API accepts basic polygon geometry in EPSG:22992. The geometry editing operations are scheduled for Stage 11 and the import workflow is scheduled for Stage 16.

## Acceptance

The locked build completed with zero errors and warnings. The same-origin test passed with an isolated database under the restricted runtime role. The proposer and a scoped reviewer read the draft and comparison. The clerk read only the previously approved card and sheet links until the decision committed. The API rejected an out-of-scope feature, a stale draft revision, invalid attributes and invalid geometry.

A reviewer rejected the draft with a required reason. The proposer started a linked correction draft while the rejected request and its audit event were retained. The proposer was denied self-approval even after receiving a reviewer role and grant. In a simultaneous approval attempt, one reviewer committed and the other received HTTP 409. A retry by the successful reviewer reused the completed decision.

An approval on the same base version made one item in a submitted group stale. The group stayed submitted and neither item was overwritten by it. A fresh group advanced both feature versions and linked the selected sheet row. The geometry edit recalculated the stored area and perimeter to 2200 m² and 190 m. A new feature entered the chosen scope through the common publisher, and archiving hid it from the approved feature API. The database audit contained exactly one approval for the concurrent decision.

Eight accounts passed 96 scope/action checks and Playwright passed the same-origin sign-in regression.

The database foundation regression passed five tests, and the Stage 09 attachment acceptance passed against the migrated schema. The local Docker stack applied the migration. The reviewer opened the seeded submitted comparison through Next.js, and the clerk received HTTP 404 for that request. The map, Swagger and local PDF browser regressions passed. Stage 10 is ready for owner review.

Mustafa authorized Stage 11.
