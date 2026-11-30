# Stage 06 · Development accounts and repeatable fixtures

Mustafa authorized stage 06. Docker Compose runs the development migration service and then provisions the eight names before the API starts. The provisioning service uses a restricted hayyiz_seed login. The existing API login and the migration owner have separate credentials. Fixture insertion is an explicit command independent of the account bootstrap.

The initial credential file is .local/demo-credentials/demo-logins.txt. Windows restricts the directory to the current user. Provisioning creates missing accounts and leaves existing passwords and role assignments in place. An explicit reset writes credentials for the selected demo user to a separate protected file. Both provisioning and fixture commands require Development mode.

## Fixture coverage

The small profile adds ten verified spatial features across the five original layers. It includes the two MU 20 parcels in different scopes, the 60 × 40 metre rectangle, adjacent parcels, a multipart parcel and a courtyard parcel. Demo material also includes a linked sheet with unresolved sample rows, six stored document versions, three review states, two conversation messages and five import sample files.

The sample files include CSV and XLSX tables, polygon and point Shapefile ZIPs and a four-line DXF. A company-approved DWG sample is still an input for the later CAD stage. The sample PDFs were reopened and GDAL verified the two Shapefiles and the DXF. No company data was used.

Small, medium and stress use stable fixture keys. The first small bundle and its completion marker share one database transaction. Medium and stress add deterministic sets of 1,000 and 10,000 performance parcels. The stored baseline identities and document fingerprints are retained.

## Isolated acceptance

The locked build passed without warnings. On a disposable PostgreSQL database all eight username/password pairs passed Identity checks. After restarting the test database and repeating account provisioning and the small seed, the credentials file digest, fixture identities, counts and document fingerprints matched. A user-changed password remained valid. Explicitly resetting a different account invalidated only that account's old password. The tool rejected provisioning in Production mode. The medium and stress profiles were rerun and stabilized at 1,010 and 10,010 spatial fixtures across the original layers.

The first Compose startup on the local development database created all eight accounts before starting the API. All eight credential pairs passed Identity checks against that database, and the Windows ACL on the credential file was verified. The installed small profile contains ten fixtures and six document versions. Both MU 20 rows measured 2,400 m². Three Playwright regressions passed on the local stack.

## Review in pgAdmin

Open auth.users and auth.user_roles to review the eight accounts and their roles. In gis.cp_parcel, filter parcel_number to MU 20 to see two districts. The demo.feature_keys mapping identifies parcel-a-20 as the 2,400 m² rectangle. See the schema map for the two demo tables. Browser sign-in is scheduled for stage 07.

Stage 06 is ready for owner review.
