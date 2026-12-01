# Stage 20 · Local acceptance and handoff

Mustafa authorized the final stage and publishing the project source to the requested GitHub repository after local validation. [Local runbook](local-runbook.md) covers first start, accounts, updates, backup, restore verification and read-only FileGDB preview. The repository contains database definitions, code, documentation and synthetic fixtures. The machine-specific environment, credentials, working database, backups and reference input archives stay in local storage.

## Access matrix

The development fixture provides eight accounts over two scopes. Passwords are generated during local setup.

| Account | Role and scope | Expected access |
| --- | --- | --- |
| clerk01 | Office, A | Read, export and upload in A |
| clerk02 | Office, B | Read, export and upload in B |
| editor01 | Editor, A | Read, export, edit proposals and import staging in A |
| editor02 | Editor, A and B | Read, export and propose edits in both assigned scopes |
| reviewer01 | Review, A | Read and decide allowed requests in A |
| reviewer02 | Review, A and B | Review both assigned scopes and publish new layers in A with its explicit grant |
| sysadmin01 | Administration, A and B | Read and manage accounts and applicable grants |
| sysadmin02 | Administration, A and B | Read and manage accounts and applicable grants |

## Schema additions

| Area | Tables, views and guards |
| --- | --- |
| GIS and catalog | Five physical source layers in `gis`, stable feature identities and versions, typed layer fields and `catalog.feature_read` |
| Identity and access | `auth.users`, Identity roles, revocable sessions, feature scopes and effective action grants |
| Review and audit | Requests, change items, base snapshots, spatial operations, published creations, lineage and attributed audit events |
| Documents and sheets | Versioned bytes and checksums in `docs`, feature and message links, `records.sheets`, rows, staging and approved feature links |
| Shapefile publishing | `imports.jobs`, staged rows and validation, publication ledger and constrained layer creation |
| Messages | Direct pairs, member read positions, reply anchors, attached versions and protected links back to parcel documents |
| Maps | Spatial GiST and normalized baseline search indexes, scoped MVT encoding and `catalog.map_revision` |

[Source-to-schema map](data/schema-map.md)

## Formats and operating limits

| Input or output | Validation coverage and limits |
| --- | --- |
| FileGDB | Reference schema and the separate read-only dry run. The operator supplies the extracted local source folder. |
| Sheets | CSV and XLSX fixtures used for structured imports, candidate matching and approved row links. |
| Shapefile | Polygon CP1256 and UTF-8 point ZIPs, absent CRS and encoding, malformed and duplicate rows, rejected jobs and scoped publication. Up to 1,000 rows and 16 MiB compressed. |
| CAD | ASCII DXF overlay and precision trace; real AutoCAD R2000 DWG. Newer DWG and binary DXF need conversion to ASCII DXF. A complete trace follows one continuous path. |
| Attachments | PDF, JPEG and PNG. A chat message carries up to four files within the configured combined limit. Document versions retain original bytes. |
| Export | Parcel PDF in English and Arabic through local Chromium, CSV and GeoJSON. |

Release performance results are in [Stage 19](phase-19.md). In the local stress run, p95 was 32.59 ms for warm MVT, 1,167.20 ms for cold MVT and 1,592.41 ms for search over HTTP. The last two figures remain performance findings for release review.

## Verification

For the full verifier, start the local stack, install the verification tools and place the pinned public DWG fixtures as documented in [Stage 17](phase-17.md). Run `./scripts/Verify-Stage20.ps1`. The restore and upgrade checks alone use `./scripts/Verify-Stage20.ps1 -RestoreOnly`.

The locked .NET restore and Next.js build succeeded. The database integration suite passed its five applicable tests, and the demo provisioning checks passed separately. A new disposable database migrated from scratch. The upgrade verification first migrated a separate fixture through DirectMessages, seeded it, and then migrated it to the current version. The snapshot was unchanged across the upgrade.

A custom-format PostgreSQL dump was restored into a third database. The EWKB and feature version, both document versions and their stored and recomputed SHA-256 hashes, and the message and attachment fingerprints matched. Ten browser checks on the restored database passed, including opening the old document version and downloading the attached chat file. The HTTP authorization suite verified all eight demo accounts and 96 scope/action checks.

Four further browser scenarios passed against the restored database. They covered Office search, document versions and PDF export in both languages, a rejected and corrected proposal, scoped approval of a sheet link, and account creation with a grant change and session revocation. The PDF request uses the selected locale for document labels and reading direction.

The four Shapefile checks passed, including resumed staging after an API restart, scoped publication into a new physical table and idempotent approval. Eight Editor regressions passed for sketching, reshape, replacement, split, merge, draft revisions and shared boundaries.

Both CAD scenarios passed. The tests traced a calibrated DXF boundary, approved an independent perimeter replacement, compared the neighbor impact in both themes, and verified the existing parcel identity and document after approval. The R2000 DWG sample decoded successfully, an unsupported DWG version produced the expected message, and a non-editor was denied.

All three chat scenarios passed, including Arabic text and replies, identical attachment bytes, reconnect recovery, an idempotent resend, third-account isolation and rechecking original parcel permissions for a shared document. The final Docker-built API and web stack returned HTTP 200 on health and sign-in. The release run passed 31 browser scenarios across the restored site and disposable feature suites, in addition to the repeated sign-in smoke checks.

Owner review pending.
