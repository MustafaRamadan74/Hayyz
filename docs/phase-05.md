# Stage 05 · Documents, import staging and chat storage

Mustafa authorized stage 05. The migration adds document storage, contextual attachment links, import staging and conversation membership. Original attachment files and import inputs are stored in PostgreSQL.

## Acceptance

The locked build succeeded. scripts/Verify-Stage05.ps1 migrated a disposable PostgreSQL database and passed five xUnit tests.

| Check | Observed result |
| --- | --- |
| Original attachment bytes | A generated PDF, a second PDF and a JPEG round-tripped. PostgreSQL byte length and SHA-256 matched values computed from the original files. The first PDF remained readable through the storage query after adding both later versions. |
| Concurrent versions | Two appends from separate EF contexts produced version numbers 2 and 3. Replaying the same upload returned its original number. Reusing the upload key with different data was rejected. |
| Context and membership | PostgreSQL rejected a feature document linked to a message, a nonexistent document, and a message from a nonmember. A denied attachment upload rolled back its document and link. A conversation participant could list attachment metadata and the outsider received zero rows. |
| Staging restart | A committed job, source bytes, CRS, field mapping, field definition, accepted geometry, rejected row and checkpoint survived restarting the dedicated test PostgreSQL container. The fixture resumed from row 3. PostgreSQL rejected duplicate staged rows and assigning one publication request to two jobs. |

The migration was applied to the local development database after the isolated tests. In pgAdmin, inspect docs.document_version_metadata, imports.staged_features and chat.members. The fixtures ran in the disposable database. The schema map documents keys, metadata projections and indexes. HTTP upload and download, the production import worker and chat delivery follow the later stages in the playbook.

All three Playwright regressions passed after rebuilding the local API. Stage 05 is ready for owner review.
