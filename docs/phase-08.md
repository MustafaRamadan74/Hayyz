# Stage 08 · Parcel search, cards, sheets and downloads

Mustafa authorized stage 08. The API exposes paginated search, the layer catalog, field and coded-value dictionaries, extent queries and feature cards across the five original layers. Search normalizes spacing, punctuation and case independently of the map extent. Extent queries use the source CRS EPSG:22992. Feature cards include precise EWKB alongside source values and geometry. The current View grant gates results before counting, as well as cards and linked sheets.

CSV, PDF and GeoJSON exports require View and Export on the selected feature. Exports share a selected set of business fields. CSV neutralizes formula-like values and includes a UTF-8 marker. GeoJSON uses WGS84 longitude/latitude. A private Chromium worker renders the PDF using a local Arabic font and directional markup per value.

The staged sheet endpoint reads UTF-8 CSV and XLSX and records the chosen source key and target field. It preserves original cell values, lists zero, one or multiple candidates and restricts candidates to the permitted layer and selected scope. Each request is limited to 2 MiB and 1,000 data rows. Business links are confirmed in a later workflow. See the schema map for the added staging tables and indexes.

## Acceptance

On the disposable database, the one-scope clerk saw one MU 20 result for each of MU20, MU-20 and MU 20. The two-scope editor saw both matches even when the map request covered only the first parcel. Pagination retained the scoped total. Out-of-scope cards and linked sheets returned 404. Export returned 404 for a hidden feature and 403 for a visible feature without the Export action.

The same parcel exported as CSV, GeoJSON and a one-page A4 PDF. CSV fields matched the GeoJSON properties. The GeoJSON coordinates were in WGS84 longitude/latitude and omitted an extra CRS member. A synthetic formula-like text value was quoted and neutralized for spreadsheet import. The rendered PDF was checked visually. The mixed Arabic/English value uses RTL direction and each English field remains LTR. Text extraction preserved the field sequence and included the Arabic text after compatibility normalization.

Both CSV and XLSX staged three fixture rows with the original Arabic cell text preserved. The selected A scope produced candidate counts 2, 2 and 0. The B scope produced no candidates from A. The API rejected staging by the clerk and hid a job from an account other than its owner.

For review, sign in and open http://127.0.0.1:3000/api/v1/features/search?q=MU%2020. The response includes each visible result's featureId for the card and exports. The PDF worker runs only on the private render network in local Compose.

The locked solution built without warnings or errors. The Stage 08 HTTP suite, Stage 07 permission regressions and the same-origin browser sign-in test passed before the local migration. The rebuilt local stack passed three Playwright regressions covering the map, Swagger and PDF. Stage 08 is ready for owner review.

Mustafa authorized Stage 09.
