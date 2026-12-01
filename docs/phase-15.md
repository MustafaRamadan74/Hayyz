# Stage 15 · Review and account administration

Mustafa authorized Stage 15. The Review workspace starts with an adjustable 30% map and a paged request queue. A selected request shows the recorded base, proposed values and area, sheet differences, and source files. Dashed and solid boundary styles distinguish the base and proposal. The current approved comparison uses a dotted reference in the conflict view. The reviewer can focus one change on the map, show the set, or expand the map for comparison.

Both review decisions accept a reason. The workspace requires a reason for each decision and records it with the request. The existing publication transaction saves the approval reason with the published changes. On conflict the reviewer can inspect the current approved comparison and give the engineer a reason to correct the request. The editor sees status, creation, submission and decision dates, the saved reason and the link to a predecessor. A spatial correction can reuse the draft when its approved inputs are still current. If a base changed, the engineer starts the correction from the current approved feature and previews it again.

A Split comparison shows the original and proposed features and records the published lineage once child identities exist. Documents remain attached to the original feature. The request provides scoped access to the original document versions after archival. Normal Office features and document routes continue to use their existing approved-read checks.

The Administration workspace can create, disable and re-enable accounts, change role membership, reset a password, and change the actions granted to a user on a selected layer and scope. The scope-grant form saves one scope atomically and checks the previously displayed grants to detect concurrent changes. Role ceilings and session authorization remain enforced by the server. The map can show a selected layer within the selected scope.

The engineer can load a CSV or XLSX staging job, review the proposed matches for a row and explicitly choose a feature. The API validates the candidate and its approved version in the same transaction as draft creation. Approval adds the sheet link while retaining the existing links. The staged source row identity stays scoped to the import.

The map reads the stored PostGIS geometry through OpenLayers. The native decision dialog opens with focus on Close. [OpenLayers EWKB reader](https://openlayers.org/en/latest/apidoc/module-ol_format_WKB-WKB.html) · [ARIA modal dialog pattern](https://www.w3.org/WAI/ARIA/apg/patterns/dialog-modal/)

## Local verification

Run `./scripts/Verify-Stage15.ps1` against disposable fixture data. The optional `-Regressions` switch runs the existing Editor, role workspace and review API checks in a fresh fixture database.

Six Stage 15 browser scenarios passed. The clerk uploaded an original file, the reviewer rejected the engineer's proposed text with a reason, and the engineer submitted a linked correction. The reviewer approved it with a recorded reason and the clerk then received the corrected text. The browser also checked mixed Arabic and English text direction, the original rejection history and the decision dialog's initial focus.

In the sheet scenario two candidates matched the uploaded row. The engineer explicitly selected MU 21. The new link stayed out of the approved feature reads until publication, and MU 20's links stayed the same. The conflict scenario exposed a concurrent approved value and let the engineer prepare a linked correction against the newer feature version.

The system administrator created a disposable clerk, granted access in A, then moved access to B. Search, feature details and document downloads followed the grant changes from the same session. Disabling the account invalidated its session. The Split scenario compared two 1,200 m² children, recorded both published lineage links and downloaded the original PDF after the parent was archived. The browser captured the comparison under `.local/stage15-review`.

The 17 editor and role workspace browser regressions passed on a fresh database. The review API regression passed its visibility, revision, history, concurrent review, rollback and audit checks. The sign-in browser scenario and the 96 scope and action checks passed in both disposable environments.

The optimized web and API builds started on the local stack. Five browser checks passed there for reviewer and account access, Office map measurement, the PostGIS reference, controller documentation and Chromium PDF output. Stage 15 is ready for owner review.

Mustafa authorized Stage 16.
