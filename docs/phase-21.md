# Stage 21 · Assistant and portfolio optimization acceptance

Mustafa requested implementation and local acceptance of the ACUD PDF master plan, including live OpenRouter verification. Acceptance uses disposable synthetic data. The live provider check sends invented identifiers and counts and takes its credential from the process environment.

## Acceptance evidence

| Area | Local evidence |
| --- | --- |
| PostGIS | Applied migrations from an empty database. A normalized Arabic search on 100,000 synthetic rows used the trigram index and took 0.127 ms of PostgreSQL execution time. |
| Assistant | Verified 52 Arabic and English routing cases. The live OpenRouter probe selected the parcel search tool and streamed the fixture counts 17 and 9. Separate tests cover invalid tool arguments, interrupted streams, and unsupported or split numerical facts. |
| Browser | Verified sign-in, scoped map highlights, district comparison, a pronoun follow-up, restored conversations, pinning and archiving, downloads, saved template edits, two HiGHS scenarios, and Board adoption with follow-up creation. |
| Exports | Inspected workbook XML, row totals, parcel codes, right-to-left layout, and formula-like string handling. The Chromium stress fixture rendered 10,000 ordered parcel identifiers over 480 PDF pages in 45.30 s. |
| Layouts | Verified seeded portrait and landscape templates, uploaded a synthetic colored template, detected a slot border and background color, and checked the saved geometry and mask. |

## Reproducing the checks

Run `./scripts/Verify-Stage07.ps1 -AssistantMasterPlan` with Docker Desktop and loopback PDF and OR workers configured through `ACUD__PdfOrigin` and `ACUD__OrEngine__Origin`. The script seeds a disposable City50 PostGIS database, launches the API and web app, and runs the Playwright acceptance flow. The assistant integration suite uses `ACUD_LIVE_TEST_CONNECTION` for an isolated synthetic database. Set `ACUD_RUN_SYNTHETIC_OPENROUTER=1` and provide `OPENROUTER_API_KEY` through the environment to enable `OpenRouterSyntheticTests`.

If Windows reserves port `55439`, set `ACUD_TEST_DB_PORT` to an available loopback port before running the verification script.

Release and risk values are prioritization scores calculated from recorded attributes. District release limits use modeled area caps. Validation with company-approved source data, financial values, infrastructure capacity, and official template artwork requires those inputs. Hosted deployment is a separate release decision.

The .NET Release and Next.js production builds compiled. Docker Desktop reported a storage I/O error during the combined image export as the host system drive filled. The subsequent browser run lost its database connection during sign-in. Combined-image startup and constrained-resource verification remain pending.

A subsequent check passed TypeScript, the .NET solution build, 46 Docker-independent assistant and export tests, and four HiGHS tests. After PostGIS restarted, a fresh database accepted the migrations and demo accounts. The Docker engine then disconnected during City50 seeding. The verification script now continues to remove generated credentials and logs when Docker is unavailable during teardown.

After disk space was restored, the complete Render image built locally. Windows had reserved the default test port, so the test database ran on an available loopback port. A new forward migration gave exact parcel codes and feature IDs priority over fuzzy matches while preserving scope checks. The SQL probe returned exactly one `NAC-A-01` row. Playwright passed on the updated build, and all 101 selected .NET tests passed on City50.

The final Render image, `acud-render:master-plan-qa`, passed the complete Playwright flow against a disposable PostGIS database under a 512 MiB memory cap. The same image exported a 10,050-row Arabic portfolio through the authenticated API in 42 seconds. The 369-page result contained all 10,000 numbered stress records in order. Peak memory touched the 512 MiB ceiling during the single-export stress check, and the kernel recorded zero out-of-memory events and kills. Separate read tests verified GeoJSON coordinates and typed attributes and decoded a DXF line in the same image.

The export API compresses one HTML batch at a time and streams the response. The PDF worker completes Chromium rendering before merging the temporary PDFs. The hosted runtime releases each optimization process after a solve and loads GDAL when a spatial file is decoded. Hosted resource verification used one export at a time on local Docker. Production workload and concurrent export capacity remain release considerations.

## Assistant document and layout follow-up · 2026-12-12

Local browser acceptance used a disposable City50 database and synthetic PDFs. The checks covered Arabic questions with English terms, English follow-ups, history restoration after a reload, a new database value returned in an existing session, document discovery by description, strict parcel and document scope, Arabic filenames, and byte-for-byte original PDF downloads. Multiple matching CVs required clarification before returning contact details. The tested R7 sheet used UTM Zone 36N and geometry-based area shares totaling 100%. A two-parcel layout reported 50% per category by count. Chromium produced a single landscape PDF. The .NET regression run passed 49 tests and skipped 8 environment-gated cases. The Next.js production build passed.

Document content is extracted on demand and cached by original document version and content digest. Extraction currently requires readable text, excludes image-only scans, and has file-size, candidate and extraction limits. The layout only includes roads from authorized source layers. The local check used synthetic data and the browser flow did not call OpenRouter. Owner acceptance and a release decision are pending.

## Round 8 local acceptance · 2026-12-13

The disposable City50 verification covered Arabic and mixed-language answers, exact parcel content, an authenticated PDF blob preview, restored conversation state, updated database facts, a distinct district summary, district and portfolio layouts, an A4 EPSG:22992 PDF, and planning review. A planning upload appeared in the scoped reviewer's queue. The administrator could neither find it in the approval queue nor decide it, and the submitter could read the reviewer's rejection reason. A separate database probe reshaped a polygon using crossing sketches with endpoints inside and outside the boundary. Both results were valid.

The Python service extracted PDF text for durable indexing and passed isolated DOCX, XLSX, CSV, TXT and GeoJSON probes. The background queue is populated by committed document versions and backfilled by migration. The index and original content remain subject to the current feature, planning or conversation permission checks. Image-only documents require OCR. The stronger OpenRouter default has not been exercised against the live provider.

The supplied GeoJSON contains 259 distinct, valid, non-overlapping polygons after transformation to EPSG:22992. Its NAC-L identifiers do not match the legacy parcel codes referenced by current documents. The GeoJSON is staged locally. Importing it and replacing the hosted parcels is pending the owner's source-to-legacy map or their decision to retain the legacy links in a separate archive. No hosted data was modified in this round.

### Additive NAC seed and model verification · 2026-12-13

The owner asked to keep existing parcel attributes and files. The `nac259` seed profile adds the 259 source parcels in the existing demo scope and retains the old fixture and its original document links. The seed calculates projected area and perimeter, maps recorded land uses into the catalog, and labels district and project fields from the source. Allocation, license, ownership, and developer facts absent from this source are left unknown. Two local seed runs retained identical legacy row and file fingerprints. The Neon transaction added all 259 geometries in EPSG:22992 and verified that 97 existing parcel rows and 19 attached document versions had identical contents and links before committing.

Gemini Hydrogen Latest passed the three paid-provider checks using only synthetic evidence. The checks cover routing, correctly associating two figures with their clauses in Arabic, and reporting that a missing field was not stated. An older-model comparison has not been run. On the hosted service, the initial backfill indexed 19 files. The remaining workbook contained sparse rows whose trailing empty cells exceeded the text budget. The reader fix extracted four sheets from that exact workbook locally without storing a copy and the forward migration requeues previously unindexed XLSX versions.

### Prompt and evidence validation · 2026-12-13

Router and narrator requests now separate application instructions from typed question, session context, and current evidence. The strict tool schema distinguishes document content from inventory, district summaries from tables, and map layouts from other operations. Out-of-scope or ambiguous requests have a localized clarification route. The router restricts provider selection to endpoints that support the requested parameters.

Narration is displayed after verification. Numeric facts, recognized parcel or district codes, reference systems, and ISO dates are checked against current evidence. Document analysis requires a recognized citation, and quoted numeric values must be present in the cited excerpts. A rejected narrative falls back to a deterministic tool answer. The same three synthetic Gemini tests passed against these prompts, including citation checks for the Arabic document analysis and the missing-field response.

## Round 9 local acceptance · 2026-12-13

The archive queue shows pending requests, archived parcels, and restored records. The verification archived a sample parcel as administrator, confirmed the original record was excluded from reads, restored it through the confirmation dialog, and verified its identity and history. The chat flow preserves the selected version and links to the parcel when current permissions allow access.

Before enabling the construction lock, Playwright exercised empty-map deselection, parallel and perpendicular drawing, saving a newly drawn parcel, immediate reshape geometry preview, submitting a draft, and the scoped pending layer. The reviewer rejected one proposal and the approved geometry remained identical. The reviewer approved a second proposal and the published geometry matched the preview. The import check selected companion files, rejected an incomplete bundle, and retried decoding after a simulated revision conflict on the real staging endpoint. A separate check verified the enabled lock, pointer and keyboard interception, and working header and sidebar navigation. The construction commands use OpenLayers and follow the documented segment constraint behavior. [Parallel reference](https://pro.arcgis.com/en/pro-app/3.6/help/editing/constrain-a-segment-parallel.htm) · [Perpendicular reference](https://pro.arcgis.com/en/pro-app/3.6/help/editing/constrain-a-segment-perpendicular.htm)

The assistant returned an exact Arabic filename and read its contents, verified the untouched download bytes, and returned no document for an unmatched name. A separate run used the in-process PDF reader with the Python service unconfigured and verified that the background worker wrote the text into the persistent index. In the NAC fixture, an audit with 75 flagged parcels produced an Arabic follow-up layout with identical feature IDs. The SVG and PDF exports used the same saved selection. The paginated table, parcel search and comparison tests also preserved the full result sets through a layout request. All three Gemini Hydrogen synthetic provider tests passed.

Run `./scripts/Verify-Round9.ps1` against Docker Desktop. The `Workspace`, `Fallback`, `Scale` and `Lock` cases each create a disposable database. `-ReaderOrigin` and `-PdfOrigin` point to the local workers. `NEXT_PUBLIC_LOCK_EDIT_IMPORT` defaults to enabled and is read by the running Next.js server. Set it to `false` and restart the web service to open both pages with the same build. [Next.js runtime environment variables](https://nextjs.org/docs/app/guides/self-hosting#environment-variables)

The index covers supported formats with machine-readable text within the processing limits. Image-only scans require OCR, and encrypted documents require access to the text before indexing. Mustafa approved publication to the existing GitHub repository, the Render deployment with the construction lock enabled, and the Neon migration and reindexing on 2026-12-13.

## Round 10 · Assistant routing and document reading · 2026-12-13

Gemini Hydrogen selects the tool for free-text questions. Recognized UI actions execute directly, and deterministic routing handles provider failures. The router receives the active parcel, district, document IDs, last tool and scoped parcel results. Layouts resolve previous results using the exact saved parcel IDs, including an empty set.

Document reads recheck current feature grants, planning access or chat membership for the selected version. PDF and image bytes use OpenRouter's multimodal input, with a text-only retry when binary narration cannot be used and extracted text is available. Office and spreadsheet content is supplied as ordered text rather than keyword-filtered passages. A request covers up to three distinct files, with a 5 MiB limit per file, an 8 MiB aggregate binary budget and a 24,000-character extracted text budget. File links remain available according to the original access rules. Numbers from image-only evidence require corroborating extracted text before the assistant reports them. [OpenRouter PDF inputs](https://openrouter.ai/docs/features/images-and-pdfs)

Disposable Playwright fixtures preserved the exact 75 audit parcels through an Arabic layout follow-up and verified SVG and PDF output. The paginated table, parcel search and comparison retained complete result sets. Separate checks exercised the construction lock, district layouts, Excel and PDF table exports, dashboard PDF, and persistent PDF indexing without the Python reader.

The assistant suite passed 57 tests, including five live Gemini Hydrogen tests that use synthetic content. The native media test identified a day from a PDF and the ordered colors from a PNG whose evidence had no extracted text. Browser acceptance used a synthetic allocation workbook and a private chat attachment. A conversation member read and opened the PDF, and a follow-up kept the same file as its only source. An outside account received no matching file and could not download it. Round 10 requires no data migration or reindexing. Mustafa approved publication to the existing GitHub repository and Render with the construction lock enabled.

## Round 11 · Preview, assistant context and navigation · 2026-12-14

One PDF.js canvas viewer serves assistant results, Office documents and exports, chat attachments, planning sources, and review evidence. The viewer uses authenticated fetches, renders nearby pages as needed, and supports high-DPI canvases, zoom and retry. Review and ticket document endpoints use the same record-access checks for preview, inspection and download.

Filename queries match independent normalized terms against the original filename and title. Explicit version questions use the active parcel or saved document IDs and report each accessible version, date, approval state and latest version. The audit stores both clean and flagged selections so each SVG can reuse the exact result. The forward migration replaces the audit function and leaves parcel, seed and document rows intact.

Review queue summaries are calculated from existing request items, base versions and linked sources at read time. This covers existing requests without updating their rows. Notification links carry the associated request, parcel, ticket or chat identifier.

The disposable browser checks opened PDF canvases on desktop and with a mobile touch viewport, verified the original preview and download headers, and exercised the assistant, Office, chat and planning. Filename checks covered a partial prefix, two names, an extension-less filename, exact Arabic filename retrieval and a scoped version follow-up. Mobile verification opened the queue from the header, compared an attribute before and after, checked both decision buttons, and followed review, parcel, chat and planning notifications to their exact destinations. The construction lock check passed for both pages. Mustafa approved publication to the existing GitHub repository and Render, including the Round 11 Neon function migration. [PDF.js API](https://mozilla.github.io/pdf.js/api/draft/module-pdfjsLib.html) · [Next.js navigation](https://nextjs.org/docs/app/api-reference/functions/use-search-params)

The large disposable fixture preserved 75 flagged parcel IDs in the district audit layout and rendered a separate SVG containing all 216 clean parcels from the portfolio audit. The clean layout contained none of the parcels flagged in that portfolio audit.

The assistant suite passed 41 checks, including live Gemini requests with synthetic data. An image-only PDF used the filename `334892_2.pdf`. Gemini identified the visible colors and cited the file. The verifier accepted the cited filename and rejected the same digits when presented separately as a factual value.
