# Stage 11 · Spatial editing engine

Mustafa authorized Stage 11. PostGIS previews draw, vertex edits, reshape, replace, move, rotate, split, merge, attributes, multipart and hole edits. It checks the registered geometry family and CRS and returns the proposed geometry with measured area changes, attribute choices and warnings. Point and line draw previews use the same registered-type validation as polygon draw previews.

Snapping reports the input and reference coordinates with distance and tolerance in metres. The operation uses the source's 0.0001 m coordinate resolution as reported metadata. Reshape uses an initial 0.001 m endpoint tolerance, which the caller can adjust. The coverage check uses a supplied boundary to report local gaps. Overlap and coverage findings are warnings. A malformed shape and a line that does not cut the polygon block the operation.

Same-feature operations leave the UUID and its existing links in place. Split and merge produce draft archive and create items and record the measured changes and sheet decisions. The review publisher records parent-to-child feature lineage after the children are assigned UUIDs, inside the approval transaction. The archive retains the original links and documents.

## Acceptance

The isolated database and same-origin API split a 2400 square metre parcel into two 1200 square metre parts and recorded one parent-to-child link per part. Merge published the new feature with both parents and one audit event per link. An update to one neighbor after submission made approval return 409 and left the other participant and the approved map unchanged.

Translation by 5 m preserved area and the existing feature UUID. Rotation, vertex editing, hole preservation and hole changes passed. Replace and reshape retained the original document bytes and confirmed sheet link. The API rejected a self-intersecting polygon, an ineffective split line and out-of-scope sources. It reported a scoped snap target and detected an overlap and a gap inside supplied coverage. Temporary registered point and line layers previewed and published the matching geometry types.

The migrated schema passed the Stage 10 review suite and five database foundation tests. The installed local stack returned the expected 5 m spatial preview through Next.js. The map, Swagger and local PDF browser regressions passed. Stage 11 is ready for owner review.

Mustafa authorized Stage 12.
