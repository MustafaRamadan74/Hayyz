# Stage 01 · Local foundation

Status: ready for owner review on November 29, 2026. Mustafa approved the local Chromium PDF approach. Stage 02 is awaiting his separate approval.
Specification: Hayyiz_Execution_Playbook.md in the parent workspace. Inputs remain in that folder.

- [x] Pin the SDK, Node, PostGIS and package graphs. Verify tool and archive checksums.
- [x] Start the development database and the controller API. Exercise readiness, dependency failure, OpenAPI, Swagger UI and PDF compatibility.
- [x] Build the Next.js workspace and draw the diagnostic feature from the local API with OpenLayers.
- [x] Use a separate PostGIS volume to test EF writes, spatial queries in metres, rejection of a different CRS and persistence after restart.
- [x] Record the observed versions, local review links and owner decision here.

## Evidence from the local workstation

The GDB archive's SHA-256 matches the embedded reference snapshot. The workspace began with the playbook and its two source archives. The new Git repository is local to Hayyiz.

| Component | Observed |
| --- | --- |
| Toolchains | .NET SDK 11.0.100, ASP.NET Core 11.0.0, Node 26.13.1, npm 11.20.0 |
| Data packages | EF Core 11.0.0, Npgsql and its EF spatial provider 11.0.0, NetTopologySuite 2.6.0 |
| Web | Next 16.4.6, React 19.3.1, OpenLayers 10.11.0, Tailwind 4.3.5, TypeScript 6.0.3 |
| OpenAPI | Microsoft.AspNetCore.OpenApi 11.0.0, Swagger UI 11.0.1 |
| Local services | Docker Engine 29.8.2, Compose 5.6.0. Development database bound to 127.0.0.1:5439. |
| PostGIS image pulled | postgis/postgis:17-3.7, sha256:29619efaa36ece13e4e5abf69fe03f49b4f27f64ef01fc4c3f20b4f2228f7418 |
| Database runtime | PostgreSQL 17.12, PostGIS 3.7.0, GEOS 3.15.0, PROJ 9.9.0 |
| CAD inventory | ArcGIS Pro's GDAL reported 3.4.0e. Its registered vector drivers include DXF, CAD and OpenFileGDB. The driver named DWG was absent. AutoCAD 2021 Core Console is installed. DWG version support still requires authorized fixtures in stage 17. |

The locked .NET solution compiled. Both spatial xUnit tests passed against PostGIS. EF returned the original coordinates and the server-calculated area of 2,400 m². PostGIS rejected SRID 4326 and the attempted insert left no row.

The verifier wrote a fresh UUID in a separate xUnit process, restarted the test database container, waited for readiness and read the same row from its named volume. Both legs passed. On Windows, npm ci installed 76 packages from the lock and next build completed its production compilation, strict type check and page generation.

The initial PDFsharp 6.5.0 compatibility test stopped at its license check. Its transitive System.Security.Cryptography.Pkcs 8.0.1 dependency raised NU1902 and NU1903. Mustafa approved verifying patch 8.0.2 and switching the PDF renderer to local Chromium. With the patch applied, the test project built with zero warnings and NuGet reported zero known vulnerable dependencies, including transitives. The final test project removes both packages.

Playwright printed the reference page through local Microsoft Edge. Independent PDF inspection found one A4 landscape page with searchable area, CRS and page title. The rendered page shows the rectangle and its four corners.

## Final acceptance run

`pwsh -File ./scripts/Verify-Stage01.ps1` completed the locked restore, clean .NET build (zero warnings and errors), Windows production web build and Docker Compose startup. All three xUnit tests and all three Playwright tests passed. The two separate write/read test invocations across the test database restart also passed.

The API returned HTTP 200 for the healthy database. Its readiness controller returned 503 for a rejected PostgreSQL login. The restricted runtime login cannot create tables in public. The browser drew the API polygon, zoomed, opened both operations in Swagger UI and printed the local sheet. See docs/data/schema-map.md for the test-only table.

For owner review open http://127.0.0.1:3000 or http://127.0.0.1:5080/swagger/index.html. The pgAdmin import and manual connection instructions are in README.md. The API, web and database were running at handoff.
