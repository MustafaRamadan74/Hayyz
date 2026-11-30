# Stage 09 · Feature attachment API

Mustafa authorized Stage 09. The API creates a feature document or appends a version in a committed PostgreSQL transaction. It exposes current document metadata, the version history, inline previews and downloads. Files are stored as bytea with their database-computed size and SHA-256. The feature must be visible for reads and the UploadDocument grant is required for writes.

Multipart uploads accept PDF, JPEG and PNG after checking the filename extension and file signature. The default file cap is 25 MiB. HTTP 201 includes immutable version metadata and its Location. An identical retry returns the original result. Reusing the same key with different content or metadata returns HTTP 409. Older versions keep their original bytes. See the README for request fields and paths.

## Acceptance

The disposable database passed the Stage 09 tests through the same-origin Next.js proxy as the restricted API account. An administrative officer uploaded a PDF. A separate authorized session retrieved the original bytes and matching SHA-256 immediately, then downloaded version 1 again after appending version 2. JPEG and PNG appends from concurrent sessions were assigned versions 3 and 4. Concurrent initial uploads using the same key returned a single document and version.

The test rejected a mismatched signature, unsupported extension, missing key, missing CSRF token and oversized upload. It verified 404 for hidden documents and mismatched links and 403 when a viewer lacked UploadDocument. A temporary database trigger rejected a feature link, leaving document, link and version counts unchanged. Retrying after removing the trigger created version 1. All 11 executed metadata projections omitted the content column.

Earlier sample documents can share the initial upload key on one feature. When a requested key identifies more than one earlier upload, the API returns 409 and creates no document.

The locked .NET solution built with zero warnings and zero errors. The eight-account authorization regression (96 checks) and the Playwright same-origin sign-in test passed.

The Stage 05 integration run passed five tests, including document storage and the concurrent version contract. The separate Stage 06 seed test was skipped by that runner. The Stage 05 staging check recovered the source bytes, rows, fields, errors and checkpoint after restarting the test database.

Local Compose ran the Stage 09 migration. The administrative officer downloaded the seeded allocation PDF through Next.js with exact bytes and a matching SHA-256. The three local Playwright regressions for the map, Swagger and PDF passed. Stage 09 is ready for owner review.

Mustafa authorized Stage 10.
