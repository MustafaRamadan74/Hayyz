# Stage 19 · Map performance and release review

Mustafa authorized Stage 19. Office selects MVT overviews at resolutions of 2 m per pixel or coarser. It also switches a visible layer to MVT when a detailed request reaches its 500-feature limit. OpenLayers loads the MVT source in a separate chunk when first needed. The detailed view uses BBOX GeoJSON, and the Editor retains its detailed BBOX queries and full geometry and EWKB feature reads.

PostGIS clips and quantizes overview vectors on a bounded EPSG:22992 tile grid using the existing GiST indexes. The tile payload contains geometry and feature ID. Feature labels, document names, sheet values and message data stay out of the encoder. The API checks effective View scopes and reads the revision in one repeatable-read transaction. Its bounded memory cache keys include the authenticated actor, effective scope set, database revision, layer and tile coordinates. Responses use `no-store`. Registry version, archive and membership changes advance the revision in the same transaction. Office checks the revision every four seconds when its page is visible and reloads the map and selected feature after a revision change. [PostGIS vector tile encoding](https://postgis.net/docs/ST_AsMVT.html) · [OpenLayers vector tile sources](https://openlayers.org/en/latest/apidoc/module-ol_source_VectorTile-VectorTile.html)

The parcel search keeps normalized substring matching. PostgreSQL can use GIN trigram indexes on the baseline searchable text when the pattern and table size favor them. Search and BBOX resolve authorized scopes once and check feature membership with set predicates. The existing document version, feature-to-sheet, conversation position and message attachment keys are listed in the index inspection. Published imported layers retain their own spatial GiST indexes.

## Local verification

Run `./scripts/Verify-Stage19.ps1` with Docker Desktop running. It uses a disposable PostGIS database, seeds the medium and stress profiles in sequence, captures HTTP p95 and SQL plans, and checks the map and role boundary in Chromium. Reports are stored under `.local/stage19-review`.

The Windows test host had an Intel Core i7-8550U with 4 cores, 8 logical processors and 15.9 GiB RAM. The medium and stress profiles added 1,000 and 10,000 synthetic parcels respectively. Measurements used serial loopback HTTP requests to the local ASP.NET test process with PostGIS in Docker. Search, BBOX and warm tiles used 30 samples per profile. Cold tiles used 23 distinct coordinates for medium and 36 for stress. The measurements include response transfer.

| Request | Medium p95 | Stress p95 |
| --- | ---: | ---: |
| Search | 163.04 ms | 1,592.41 ms |
| Detailed BBOX | 117.72 ms | 322.99 ms |
| Warm MVT | 29.30 ms | 32.59 ms |
| Cold MVT | 157.18 ms | 1,167.20 ms |

In the SQL plan comparison under stress, PostgreSQL switched from a sequential search scan to a trigram bitmap index scan. The isolated search query fell from 52.904 ms to 0.315 ms, and the BBOX comparison fell from 253.035 ms to 241.576 ms. The captured MVT plan took 70.772 ms. These SQL timings measure the statements in `tests/map-plans.sql`, and the HTTP table includes the complete request path. End-to-end stress search and cold tile latency remain release review findings.

The npm and NuGet audits reported zero known vulnerable packages from the configured registries at the time of the local run.

The stress browser checks passed for two scope-isolated tile payloads and a denied cross-scope request. Test decoding found the feature identifier and geometry with no document or parcel attributes. The same authorized request hit the cache before approval. After approval, the affected tile missed the cache and changed, the other scope's tile bytes remained identical, and the Office card fetched the new version within the test's 12-second bound. The new detailed BBOX geometry agreed exactly with the geometry from the feature endpoint. A separate test observed MVT over HTTP from Office, verified the Editor's detailed BBOX request, and exercised zoom and switching to Arabic from the keyboard. The map itself retained left-to-right coordinates in the RTL workspace.

The optimized Compose build applied the migration to the local development database. Health and sign-in returned HTTP 200. Seven built-site checks passed, covering Office MVT, detailed Editor reads, bundle loading, chat, Office layer controls, Shapefile access, the PostGIS reference and PDF output. Chromium Resource Timing recorded 244,749 transferred JavaScript bytes over 11 requests on sign-in, 65,095 additional bytes over six requests during navigation to the detailed Office map, and another 20,331 bytes in one JavaScript request at the first MVT zoom. These numbers describe a single local browser run. Raw measurements are in `.local/stage19-review/bundles.json`.

Mustafa authorized Stage 20.
