# Stage 03 · Catalog, feature identity and sheets

Mustafa approved stage 02 and confirmed the browser-only client plan. Stage 03 adds database-side catalog and matching facilities. Staff and application administrators access the deployed application through a browser. Database and import tools run on the host. OpenLayers remains the map library.

The verification run built the locked solution with zero warnings and errors. It loaded the original reference into a disposable stage 02 database, applied EF migration 20261130090000_FeatureCatalog and repeated the baseline import. The same upgrade and comparison passed on the local development database.

| Check | Observed result |
| --- | --- |
| Catalog and backfill | One workspace, five layers, 183 spatial field definitions and two baseline features with stable UUIDs and source keys. |
| Original schema and values | All 208 source columns and 96 source rows still matched the reference. The repeat reported zero conflicts or rejections. |
| Identity and links | Equal OBJECTID values in separate layers received different UUIDs. One sheet row linked to two parcels and one parcel linked to two rows. PostgreSQL rejected a missing feature and a feature in the wrong layer. Linking preserved original id and ID_sheets values. |
| Review queue | A repeated legacy code produced two candidates. An unmatched code produced an empty candidate list. Confirmed rows leave the pending view. |
| Interrupted FileGDB import | The populated fixture interrupted after a parcel batch and rolled it back. A retry with the same namespace loaded the parcel and preserved its 2,400 m² area and exact WKB. A repeat kept the same UUID and one source mapping. |
| Revised source | A changed file produced a second fingerprint and one parcel conflict. The stored parcel and its UUID stayed intact. An invalid code and its original geometry were preserved for review. |

See docs/data/schema-map.md for columns, keys and archival behavior and README.md for preview and reconciliation. The matching rule uses exact legacy codes within the sheet's declared layer. The authorizer chooses candidate features manually. Stage 03 uses pgAdmin for review. The application review workflow and account integration are scheduled in the later stages.

All three xUnit and three Playwright regression tests passed. The local review view returned zero pending rows because no structured business sheets have been loaded. Stage 03 is ready for owner review.
