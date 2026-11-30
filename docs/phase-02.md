# Stage 02 · Source schema and reference data

Mustafa approved stage 01 and authorized stage 02. This implementation uses the local Docker OpenFileGDB driver to read mounted sources without modifying them. Application fixtures and the layer registry belong to later stages.

## Acceptance on November 30, 2026

The command `./scripts/Verify-Stage02.ps1 -InstallDevelopment` verified the archive checksum and applied the SourceBaseline EF migration to a fresh test database before checking the local hayyiz database. The locked solution build returned zero warnings and errors.

| Check | Observed result |
| --- | --- |
| PostgreSQL catalog comparison with the playbook snapshot | 208 matched, 0 missing, 0 changed, 0 additional columns in the ten source tables. Checked names, database types including lengths and geometry typmods, nullability, identity mode and coded-domain FK targets. |
| Spatial layers | Five physical gis tables with nullable 2D MultiPolygon in EPSG:22992. |
| Reference values | All 94 rows in five source lookup tables matched field-for-field. Both coded dictionaries matched every code and label, with 43 primary and 406 secondary values. |
| Source geometry quality | au_setback_area OBJECTID 155 retained NULL; au_cluster OBJECTID 1 retained MULTIPOLYGON EMPTY and its zero-valued source attributes. cp_parcel has 59 columns and zero baseline rows. |
| Reload | The first comparison uses batches of seven; a second load uses batches of three. All 96 records were unchanged on retry, with zero conflicts or rejections. |
| Existing conflicting row | Changing one lookup value only in the disposable database and running review twice retained one discrepancy with the original source payload. |
| Populated FileGDB | A writable copy of the source contained two parcel fixtures. In batches of one the reader loaded a 2,400 m² polygon and preserved an invalid domain code and its original WKB in quarantine. Dry-run wrote no parcels. Repeating the load did not duplicate either row. |

The first retry check exposed two representations of the same empty MultiPolygon. Comparison now recognizes the equivalent empty shape while retaining original WKB in discrepancy payloads. The verified repeat explicitly asserts all 96 unchanged records.

The archive fingerprint is recorded in src/Hayyiz.Data/Schema/baseline-v1.json. The extracted directory read by the verifier had SHA-256 51442d518fbe3d0bad118ec60fa62b411a39b765aaa84d44a46a349844ad145b. The disposable verification database was removed after its checks.

In pgAdmin open hayyiz → Schemas → gis → Tables → cp_parcel → Columns. To inspect populated reference data, view ref.au_lut_district_zone (51 rows). See docs/data/schema-map.md for the two coded dictionaries, the discrepancy table and the scope of source foreign keys. README.md includes the read-only preview command for another local FileGDB.

Mustafa approved stage 02 and authorized stage 03 under the original browser-only client deployment plan.

Regression checks passed after rebuilding the API image. All three xUnit tests and three Playwright tests passed, the readiness endpoint returned ready, and the live development discrepancy table contained zero rows.
