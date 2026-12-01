# Stage 13 · Office parcel workbench

Mustafa authorized Stage 13. The Office workspace keeps the adjustable data and map split. Search uses the server's scoped catalog independently of the map extent. Choosing a row or map feature opens the same approved parcel file. The map uses bbox reads, the local Red Belt grid, layer visibility and opacity, fit controls, scale, coordinates and temporary distance and area measurements.

The parcel file shows attributes, documents, linked sheet rows and published history. Document actions include upload, append, preview and download of a specific version. The approved file can be exported as PDF, CSV or GeoJSON. Uploads use the session CSRF token and a stable idempotency key for a retry. The Office route uses the read and attachment capabilities of its account.

The extent and history endpoints reuse the catalog, published review records and scoped feature read checks. History exposes the approved version, operation and approval date.

## Acceptance

The two Office browser tests passed against disposable PostgreSQL data and the local PDF renderer. The clerk panned past MU 20, searched for `MU-20`, received the one scoped result and opened the matched parcel. Selecting it moved the map back to its geometry. The test checked layer visibility and opacity, the local grid toggle and a distance measurement.

The test opened the seeded PDF, appended versions 2 and 3 from the English and Arabic workspaces and downloaded the original version with identical bytes. It attached a new JPEG to a parcel that initially had an empty document list. It opened and downloaded the parcel PDF in both languages. The sheet tab loaded the linked sample row and the history tab loaded the approved version. An unmatched search showed the empty state. The Office view had no boundary editing action and the spatial edit endpoint returned 403 for the clerk.

The API authorization regression passed for all eight demo accounts across 96 scope and action checks. Browser captures from the disposable data are available under .local/stage13-review. [OpenLayers map API](https://openlayers.org/en/latest/apidoc/module-ol_Map-Map.html) · [W3C tabs pattern](https://www.w3.org/WAI/ARIA/apg/patterns/tabs/)

The nine Stage 12 role and locale browser regressions passed. The production build serves the Office workbench through the local Docker stack. The read-only Office layer, measurement and document check passed on the installed version together with the three reference browser regressions. Stage 13 is ready for owner review.

Mustafa authorized Stage 14.
