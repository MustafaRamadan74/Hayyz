# ACUD

Local Web GIS for scoped land and asset records. ACUD includes parcel files, reviewed GIS edits, sheet reconciliation, Shapefile publication, CAD tracing, staff messages and a local PostGIS map in Egypt 1907 / Red Belt (EPSG:22992).

Start with the [local runbook](docs/local-runbook.md) for setup, accounts and backups. The [operational baseline](docs/operational-baseline.md) tracks the workflow addendum and [HostedDemo](docs/hosted-demo.md) records the HTTPS deployment inputs. The [release acceptance report](docs/phase-20.md) preserves the original release evidence.

## Start on Windows

Use PowerShell 7.3 or later in the ACUD directory with Docker Desktop running Linux containers. The first build needs internet access to retrieve packages and images. The web page serves its own fonts and map assets.

```powershell
./scripts/Initialize-Local.ps1
docker compose up --build -d --wait
docker compose port db 5432
```

| Review | Local address | Expected result |
| --- | --- | --- |
| Spatial workspace | http://127.0.0.1:3000 | A reference rectangle and its calculated area of 2,400 m². |
| Health | http://127.0.0.1:5080/api/v1/health | JSON with status ready when PostGIS responds. |
| Swagger UI | http://127.0.0.1:5080/swagger/index.html | Execute the two system endpoints. |
| OpenAPI | http://127.0.0.1:5080/openapi/v1.json | The paths and response types from the API controllers. |

These endpoints are local development diagnostics. The development startup provisions demo accounts. Open http://127.0.0.1:3000/sign-in to start a session. Stop services with `docker compose --profile verify stop`. Volumes preserve data between starts.

## Connect pgAdmin Desktop

Use Tools → Import/Export Servers → Import and choose `infra/pgadmin/servers.json`. Select **ACUD local development**. The password is the value of `DB_OWNER_PASSWORD` in the private `.env` file in this folder.

For manual registration use host `127.0.0.1`, port `5439`, maintenance database `hayyiz` and PostgreSQL username `hayyiz_owner`. A separate database role `hayyiz_api` serves API queries. Open Query Tool and run `SELECT postgis_full_version();` to confirm the spatial extension.

## Build and verify

The tool installer validates Microsoft and Node distribution checksums and places the Windows SDK and Node in `.local`. The verification script uses the pinned SDK, the package locks and Microsoft Edge for Playwright.

```powershell
./scripts/Install-LocalTools.ps1
./scripts/Verify-Stage01.ps1
```

For individual development commands, activate the tools in the current PowerShell session first.

```powershell
. ./scripts/Use-LocalTools.ps1
dotnet tool restore
dotnet restore ACUD.sln --locked-mode
dotnet build ACUD.sln --no-restore
npm.cmd --prefix web ci
npm.cmd --prefix web run build
npm.cmd --prefix web run test:e2e
```

The verifier supplies `ACUD_TEST_CONNECTION` to xUnit for the isolated `hayyiz_spatial_test` database on loopback port 55439. It writes a fresh rectangle, restarts that database, and checks the same row from a new EF context. The normal workspace uses a different database, volume and credentials. The local settings template is `.env.example`. On the web server, `ACUD_API_ORIGIN` selects the internal API and `ACUD_PUBLIC_API_ORIGIN` controls the browser-facing diagnostic links.

Playwright uses the local Chromium engine in Microsoft Edge to print the reference page. Open the generated `reference.pdf` under `web/test-results` to review the compatibility sample.

## Source schema and FileGDB baseline

Use PowerShell 7 from the project directory with the original reference archive in the parent directory. The command below checks the archive hash, migrates a new disposable PostGIS database, compares the source and destination and tests the reader. The switch also migrates and verifies the local development database after the disposable checks pass.

```powershell
./scripts/Verify-Stage02.ps1 -InstallDevelopment
```

In pgAdmin refresh the hayyiz database and open Schemas → gis → Tables → cp_parcel → Columns. The supplied parcel layer contains zero records. For source data with rows, open ref.au_lut_district_zone or inspect gis.au_cluster. The two domain dictionaries live in ref.primary_use and ref.secondary_use.

To preview a populated geodatabase, choose its extracted .gdb directory. The mount is read-only, and dry-run uses a read-only PostgreSQL transaction.

```powershell
$gdb = (Resolve-Path 'D:/data/example.gdb').Path
docker compose build filegdb
docker compose run --rm -T -v "${gdb}:/source/data.gdb:ro" filegdb dry-run --batch-size 256
```

The output includes a directory fingerprint, per-layer counts, schema differences and reasons. Each read row is ready, unchanged, conflicting or rejected. The review command uses the same arguments and saves exceptions to imports.source_discrepancies. Loading a reviewed source into an empty migrated database requires `load --confirm HASH` with the fingerprint from its dry run. On an initialized database new or changed rows are held for review. The loader does not replace an existing source record. Run `docker compose run --rm -T filegdb verify` for the immutable reference snapshot comparison on the development baseline.

## Catalog and sheet reconciliation

Review `catalog.layers`, `catalog.layer_fields` and `gis.feature_registry` in pgAdmin. To inspect pending sheet row matches, use `SELECT * FROM records.sheet_match_review ORDER BY sheet_id, source_row_key;`. An empty result is expected until structured sheet rows have been added. Confirmed associations use the sheet row and feature UUIDs and carry the confirming operator.

Use `--namespace` with the same permanent dataset name on each preview, review or load of a populated FileGDB. The bundled reference source uses `acud-basemap`. Changing the file changes its fingerprint. A differing existing record or a new record in an initialized database is reported for review. The importer keeps each load in one transaction. Retry an interrupted run with the same namespace and fingerprint.

## Identity and review database

`./scripts/Verify-Stage04.ps1` creates a disposable PostGIS database, runs the EF migrations and verifies Identity and publication against it. Add `-InstallDevelopment` to apply successful migrations to the local development database and run the browser regression suite.

In pgAdmin, open `hayyiz → Schemas → auth → Tables → roles` for the six roles. The `review` schema contains the request, item, base version and lineage tables. The `audit.events` table records attributed changes. Staff sign in through the web workspace and reviewers open scoped requests from the Review role.

## Document, staging and chat storage

`./scripts/Verify-Stage05.ps1 -InstallDevelopment` verifies original attachment bytes, metadata, concurrent versions and conversation membership. It restarts only the dedicated test PostgreSQL service to verify staging recovery. The switch applies verified migrations to the local development database and runs the browser regressions.

Use pgAdmin to inspect `docs.document_version_metadata`, `imports.jobs`, `imports.staged_features` and `chat.members`. Staff can open Messages from each workspace. Document downloads, chat attachments and links to parcel documents check the applicable permission.

## Development accounts and fixtures

Use `./scripts/Initialize-Local.ps1` before the first Compose startup or when upgrading a development checkout. It creates the private credentials directory and the default development share beside the checkout. `docker compose up --build -d --wait` migrates the local database and provisions twelve demo usernames on first startup. The restricted `hayyiz_seed` role provisions accounts and fixtures separately from the API and database migrator. The initial credentials are in `.local/demo-credentials/demo-logins.txt`.

```powershell
docker compose run --rm --no-deps provision-dev accounts provision --if-missing
docker compose run --rm --no-deps provision-dev seed --profile small
docker compose run --rm --no-deps provision-dev accounts reset clerk01
```

Provisioning preserves existing passwords. The explicit reset writes a private `demo-reset-clerk01.txt` for that user. For local .NET commands, set `ACUD_ENVIRONMENT=Development`, configure `ACUD_SEED_CONNECTION` for `hayyiz_seed` and point `ACUD_DEMO_CREDENTIALS_DIR` to the protected directory. Then use `dotnet run --project src/ACUD.Seed -- accounts provision --if-missing` or `dotnet run --project src/ACUD.Seed -- seed --profile small`. The separate Compose preparation service is the only service given the migration credentials.

The small bundle adds ten spatial features, including two parcels called MU 20 in separate scopes, reference PDFs and a JPEG, a sheet, review requests and a conversation. CSV, XLSX, polygon and point Shapefile ZIPs and DXF samples are in `src/ACUD.Seed/Samples`. The medium and stress profiles add 1,000 and 10,000 performance parcels respectively. The optional `city50` profile adds 25 parcels per scope with its own fixture keys. Switching to a smaller profile keeps existing fixtures. In pgAdmin, use `demo.feature_keys`, `auth.scopes` and `gis.cp_parcel` to locate the synthetic data. Run `./scripts/Verify-Operations.ps1` for isolated operational verification.

## Sessions and scoped API access

The browser uses website-relative `/api/v1` requests. The Next.js server forwards them to the internal `ACUD_API_ORIGIN`. For a browser or other HTTP client, get `/api/v1/auth/csrf` first. Retain the CSRF cookie and send its returned token in `X-CSRF-Token` on each unsafe request. Fetch a fresh token after signing in. `GET /api/v1/me` returns the account, roles and effective grants. Sign-out revokes the stored session. A password change requires a new sign-in.

The authorized administration endpoints are under `/api/v1/admin/users` and `/api/v1/admin/grants`. A grant covers one layer, scope and action. An applicable role and a current grant are both required. Full-scope account administrators manage accounts, role membership and resets. Scoped grant administration is limited to managed layer/scope cells. The `/api/v1/access` routes test permissions before the feature operation endpoints are introduced. Hidden features return 404. Visible features return 403 when the requested action is unavailable.

Local Compose uses development loopback HTTP. Outside Development, cookies require HTTPS. When TLS terminates in front of Next.js, configure the web host with `ACUD_PUBLIC_HTTPS=1` and the API with the explicitly trusted reverse-proxy address via `ACUD__TrustedProxyAddress`, or use HTTPS on the API connection itself. Persist the API Data Protection key ring in a protected directory configured with `ACUD__KeyDirectory`. Run database migrations with the migration owner and use the restricted `hayyiz_api` database login for the API.

`./scripts/Verify-Stage07.ps1 -InstallDevelopment` checks the API and browser with a disposable PostgreSQL database and applies verified changes to the development stack.

## Parcel search, cards and exports

Sign in through the local website first. In the same browser, open `/api/v1/features/search?q=MU%2020` and use an accessible result's UUID at `/api/v1/features/{uuid}`. Search is paginated and independent of the current map extent. Use `/api/v1/layers/{layer}/features?bbox=minX,minY,maxX,maxY` for the scoped visible extent in EPSG:22992. Layer dictionaries are available under `/layers/{layer}/dictionary`. Feature cards return precise EWKB and local geometry. GeoJSON exports use WGS84 longitude/latitude.

Use `GET /api/v1/exports?featureId={uuid}&format=pdf|csv|geojson` for downloads. PDF uses a private Chromium worker with a local Arabic font. CSV protects text that spreadsheet software might interpret as a formula. The linked sheet rows endpoint is `/api/v1/features/{uuid}/sheets`.

Stage a UTF-8 CSV or XLSX via multipart `POST /api/v1/sheets/staging` with a CSRF header and the fields `File`, `LayerId`, `ScopeId`, `SourceKey`, `CandidateField` and optional `Worksheet`. The response identifies a paginated review under `/api/v1/sheets/staging/{id}`. The API keeps original row values and shows candidates visible in the chosen scope. These staged matches await review. Development fixtures are in src/ACUD.Seed/Samples. Run `./scripts/Verify-Stage08.ps1 -InstallDevelopment` for the acceptance suite.

## Feature documents

Use `/api/v1/features/{featureId}/documents` to list the latest metadata for each document. Under that base, `GET /{documentId}/versions` lists the version history newest first, and `GET /{documentId}/versions/{version}` returns one version's metadata. Both collections accept `page` and `pageSize`. Add `/preview` or `/download` to the version URL for inline viewing or saving the original bytes.

Send a multipart `POST` to the documents collection with `file`, `title`, and the optional `documentDate` (ISO date) and `reason` fields. Send `file` and the corresponding optional fields to `/{documentId}/versions` to append. Include `expectedVersion` when updating a document from the current version. Send the session's `X-CSRF-Token` and a non-empty UUID in `Idempotency-Key`. An identical retry returns the recorded version. A stale expected version or the same key with different inputs returns 409. The API accepts PDF, JPEG, PNG and bounded XLSX originals. The successful receipt identifies the work ticket and the current mirror status. The file ceiling is 25 MiB by default and `ACUD__AttachmentMaxBytes` configures a lower limit.

Run `./scripts/Verify-Stage09.ps1 -InstallDevelopment` to check the document API with disposable data before updating the local stack.

## Review requests

Use `GET /api/v1/review/requests` for the scoped queue and `GET /api/v1/review/requests/{id}` for the comparison. It includes the base, proposed and current approved attributes, geometry and sheet row IDs. Feature cards return the approved `version` and can be used when preparing a draft.

Send `POST /api/v1/review/requests` with `scopeId` and `items`. Each item names a `layerId` and an operation of `create`, `update` or `archive`. Existing features need `featureId` and `baseVersion`. Attribute changes are keyed by catalog field name. Supply `geometryWkt` and `srid: 22992` for a polygon replacement or new feature. Supply `sheetRowIds` to replace the linked rows, with an empty list clearing them. Omit optional fields you want to preserve.

Replace a draft's items with `PUT /api/v1/review/requests/{id}` using its current `revision`. Send that revision to `POST /{id}/submit` under the review collection. A scoped reviewer can use `POST /{id}/approve` or `POST /{id}/reject`. Rejection requires `reason`. The original proposer can create a successor with `POST /{id}/revise`. Conflicts return HTTP 409 with the current comparison when visible. All writes require the session CSRF header.

Run `./scripts/Verify-Stage10.ps1 -InstallDevelopment` to check the workflow with disposable data before updating the local stack.

## Spatial editing

Use `POST /api/v1/spatial/preview` to compute a spatial operation and `POST /api/v1/spatial/drafts` to put the same validated request into the review queue. Send `layerId`, `scopeId`, `srid`, `operation` and the applicable source UUIDs and approved base versions in `sources`. Supply an optional `supersedesRequestId` when correcting a rejected spatial request. Both calls use the session CSRF header. Preview returns projected geometry, EWKB, measures, overlap and coverage warnings, snapping coordinates and unresolved attribute choices.

Use `geometryWkt` for draw, replace, multipart and hole edits. For vertices, send the zero-based `part`, `ring` and `index` and the add, move or remove action. Ring 0 is the exterior. For move, send X and Y offsets in metres. For rotate, send degrees counter-clockwise and the pivot coordinates. Reshape uses `toolWkt`, the selected polygon part, a `forward` or `reverse` exterior path and optional endpoint tolerance in metres. Split also uses `toolWkt`. Merge takes two or more adjacent source polygons.

Use `attributes` for common changes and `resultAttributes` and `resultSheetRowIds` for decisions on individual proposed geometries. Confirm distinct business IDs for split parts and resolve conflicting values before creating a merge draft. The preview warns about positive-area overlap with visible features in scope. A gap check runs when a known `coverageWkt` is supplied. `POST /api/v1/spatial/snap` reports the input point, scoped reference, selected vertex or edge target, tolerance and distance in metres.

Run `./scripts/Verify-Stage11.ps1 -InstallDevelopment` to exercise the spatial workflow and update the local stack.

## Workspace interface

Sign in at `/sign-in`. ACUD opens the workspace for the account's role. A user with multiple roles can switch between their authorized workspaces from navigation. The first visit uses English and the dark theme. The language and theme buttons save separate browser preferences.

The Editor starts with approximately 70% map width. Office, Review and Admin start with approximately 30%. Drag the vertical separator or focus it and use the arrow, Home and End keys. The browser remembers each workspace's map width. On a narrow screen, open the details or navigation drawer from its labelled button.

The Editor's project-name form saves a review draft for the sample parcel using the existing review API. Arabic letters set the direction of each individual value, including mixed values that begin with English. The map uses the local Red Belt projection in both interface languages.

Run `./scripts/Verify-Stage12.ps1 -InstallDevelopment` to exercise the role routes and browser preferences and update the local stack.

## Office parcel workbench

In the Office workspace, search parcel number, project or district across the accessible scope. Selecting a result opens its approved details and zooms to its geometry, even if the parcel was outside the map view. The map uses scoped MVT for overviews and BBOX for detailed views in EPSG:22992. It provides a local grid, layer visibility, opacity, zoom, fit and measurement controls.

The parcel file has Attributes, Documents, Sheets and History tabs. Clerks with the upload grant can attach PDFs or images and add a version to an existing document. Each version has its own preview and download. The export controls open the parcel PDF and offer CSV and GeoJSON downloads. The History tab lists published versions without exposing draft contents.

Run `./scripts/Verify-Stage13.ps1 -InstallDevelopment` for the same-origin Office browser suite against a disposable database and the local PDF renderer.

## Project directories

| Location | Responsibility |
| --- | --- |
| src/ACUD.Api | MVC controllers, OpenAPI and Swagger UI |
| src/ACUD.Application | API contracts and application types |
| src/ACUD.Data | EF Core, Npgsql and spatial SQL |
| src/ACUD.Seed | Development-only account provisioning and synthetic fixtures |
| tests/ACUD.IntegrationTests | Spatial persistence, SRID enforcement and service readiness |
| web | Next.js App Router, Tailwind, OpenLayers, browser and PDF checks |
| docs/phase-01.md | Local execution record and owner decision |
