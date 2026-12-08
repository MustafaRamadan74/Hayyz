# ACUD operational baseline

This plan supplements the original twenty-stage execution playbook. The implementation started at `adde19c6d400318db945073532b8449631ca5abf` in the existing repository. The original release evidence remains in [phase 20](phase-20.md).

## Work packages

| Package | Original stages | Operational changes |
| --- | --- | --- |
| B1 | 01–07, 12 | Product rename, forward-only upgrade, new Planning and Board roles, scoped permissions, and ticket, file destination and event records |
| B2 | 01, 03, 05, 07, 09, 12–14, 17–18 | Official parcel and planning intake, exact source versions, durable tasks and notifications, validated file mirror, ZIP and device copy |
| B3 | 04, 08, 10–11, 14–17 | Ticket-linked GIS proposals and scoped decisions, current-source version gates, document-only decisions, and persisted draft history |
| B4 | 04, 06, 10–11, 15–16 | Technical and administrative removal decisions, archive snapshots, restoration, and the City 50 training dataset |
| B5 | 07–08, 12, 18 | Scoped parcel evidence, authorized model integration, and independently versioned map layouts |
| B6 | 01–02, 07, 17, 19–20 | Regression and restore checks, company share verification, plus a one-origin HTTPS HostedDemo on a separate PostgreSQL instance and private object storage |

## Compatibility

ACUD is the application name in English and Arabic. The GitHub repository keeps its existing URL. The spatial reference, physical source fields, existing ASP.NET Identity account IDs and EF migration identifiers are retained. PostgreSQL's existing database and role names and the transaction-local audit keys remain compatibility identifiers. Keep the existing Compose project name in the untracked local environment when reusing its volumes. A fresh install uses the ACUD Compose project name.

Use the same development credentials file for an upgrade. New demo usernames are `planning01`, `planning02`, `board01` and `board02`. Reopen the browser session after upgrading to refresh its cookie names.

## Local checks

Run `./scripts/Verify-Operations.ps1` against a disposable PostGIS database. Add `-WithCadDecoder` to exercise the running local GDAL image using a dedicated loopback-only container. The verifier compares uploaded binaries, database downloads, mirror files and ZIP contents. It exercises scoped ticket access, a repeat upload, mirror interruption and recovery, contention over a task, document-only acceptance, saved Undo/Redo, a separate removal decision and restore, and publication of a versioned layout. Run `./scripts/Verify-Stage09.ps1` for the maintained attachment regression.

The legacy runtime baseline was captured before upgrading the checkout. Local account `clerk01` opened scoped demo parcel `3fffb140-8e63-4acf-92c9-3b32a6c0a213` and downloaded three stored originals. Their SHA-256 digests began with `0e11453b`, `a6f8eb93` and `e256d060`.

The local operational suite passed 216 grant checks across twelve accounts. It also verified the exact CAD source on a linked draft, legacy backfill, and two runs of City 50 with the same feature IDs and 25 valid EPSG:22992 parcels in each scope. The attachment regression checked byte equality, concurrent versions and transaction rollback. The spatial regression verified split and merge lineage, shared geometry workflows, topology checks and scope restrictions. The upgrade and restore run compared the older geometry, document versions and a private message attachment against the migrated and restored copies. The relocated local checkout served the API health and browser sign-in routes, and re-reading the three baseline files returned the same SHA-256 fingerprints.

On the development website, sign in as `planning01`, choose **Work tickets**, and upload the training DXF in scope A. Enter a visible parcel ID. Open the result as `editor01` and claim the task. Check the same version on the ticket and in the configured share. As `clerk01`, open **Office**, find MU 20 in A, and attach the training workbook. As `reviewer01`, review the document-only proposal after the editor submits it. The Board workspace displays scoped approved source versions.

## Acceptance matrix

| Case | Local evidence | Remaining evidence |
| --- | --- | --- |
| T01 | CAD upload, durable ticket, exact DB download, verified mirror, ZIP, and persisted work notification in a new editor session | Browser SignalR reconnect replay |
| T02 | Version 2 retains its ticket, a proposal against version 1 is rejected, and GDAL decodes the exact stored version | Distinct same-name documents across uploaders and restarting the UI |
| T03 | Original available while the root marker was unavailable, then automatic mirror recovery | Service-account denial on SMB |
| T04 | Rolled-back official document creation and preservation of a conflicting file at the expected mirror path | Worker crash and competing worker processes |
| T05 | Identical retry, conflict on changed inputs and simultaneous updates from the same base version reject one of the requests | Replay through the hosted endpoint |
| T06 | XLSX and invalid XLSX, plus PDF/JPEG/PNG regression and scoped byte downloads | Full upload-limit and workbook-staging isolation replay |
| T07 | Claim conflict, administrator transfer, requeue on grant revocation, scoped discussion and empty-team visibility | Browser replay of notifications and assignment changes |
| T08 | Split into two 1,200 m² parts, merge and spatial regression, separate sessions for saved Undo/Redo, and a reopened draft retains its CAD alignment | Replay of shared-edge and split Undo/Redo after browser restart |
| T09 | Document-only decision, stale-source rejection and self-review denial in the existing review foundation | End-to-end correction on a linked GIS ticket across combined roles |
| T10 | Two gates on feature removal, standalone restoration, independently approved document and CAD removal, and byte-preserving document restore | Additional entity kinds and external archive restriction |
| T11 | Restored private conversation and attached bytes | Cross-scope Board-to-Office chat scenario on the new build |
| T12 | Twelve accounts, 216 grant checks and two identical City 50 runs | The full preconfigured training ticket and archive matrix |
| T13 | Ambiguous and single-scope parcel evidence, layout versioning and publication | Approved model connector and provider failure test |
| T14 | Upgrade and restore preserve geometry, document digests and a private attachment | Restore to a fresh share with a new operational ticket and its stored undo history |
| T15 | Local attachment and spatial regressions and restored browser flows | Company SMB and model checks; complete updated import, CAD and PDF suite |
| T16 | Default sibling folder, validated marker and repeatable local mirror | Browser replay after relocating the checkout and cross-uploader versions |
| T17 | Destination-grant filtering, recorded root IDs and documented mount settings | Real alternate partition, UNC service identity and explicit historical relocation |
| T18 | Hosted Compose configuration contains the five application services | Live HTTPS, remote PostGIS and private bucket on the approved host |
| T19 | Separate device copy implementation with byte verification | Browser permission, repeat write and local conflict on the company devices |
| T20 | Real ZIP content and SHA-256 in the local verifier | Browser permission-denial and mobile fallback rehearsal |
| T21 | Local interruption and retry without a second upload | Hosted worker and object-store outage with a second device |
| T22 | Scoped ZIP download and local limits checked independently | Hosted physical quota, revocation and outage under the provider's configured budgets |

## Acceptance still to close

- The live HostedDemo requires a separate hosted PostgreSQL database, private storage, and a public HTTPS host approved by the owner. Follow the [HostedDemo runbook](hosted-demo.md) and verify the exact provider's conditional-write behavior.
- The company SMB share requires the owner's service identity, approved roots, and groups. Exercise interruption, access denial, recovery, archive access, and restore under that identity.
- The assistant serves local scoped evidence. Connecting a model and sending document content require an approved endpoint, eligible fields and file types, and a test on that service. The local assistant reports that configuration is required.
- The archive supports GIS feature removal, split/merge consumption, sheet unlinking, and individual or complete document and CAD archive requests. Independent sheet, layer, ticket and chat removal remain open. External archive moves and verification of revoked share access remain pending. A consumed parent requires a reviewed correction before restoration.
- The file worker verifies expected copies and identifies missing or changed known files. An inventory of unrelated extra files, a second-device browser replay of CAD alignment, and full staging-to-ticket coverage remain open.
- The operational test report must record the remaining T01–T22 cases individually, including the company share and true two-device HTTPS tests, before release acceptance.
