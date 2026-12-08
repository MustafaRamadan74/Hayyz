# HostedDemo

HostedDemo is an independent training deployment with one HTTPS origin. A Linux Docker host runs Caddy, Next.js, ASP.NET Core, the file worker, the CAD/Shapefile reader and Chromium PDF rendering. The public traffic enters on ports 80 and 443. The database and private object storage are external services. The participant uses a browser.

## Provisioning inputs

- An isolated PostgreSQL 17 database supporting PostGIS, a direct owner connection for EF migrations, and separate restricted runtime and seed identities. Use TLS certificate verification for every database connection. Create `hayyiz_api` before applying the migrations so table grants are installed where the migrations expect them.
- A private S3-compatible bucket with a service identity scoped to its prefix. Test a conditional create with `If-None-Match: *`, a repeated create, reads of existing and absent keys, and recovery after an interrupted write. The worker verifies the stored bytes with SHA-256.
- A DNS name pointing to the host and permission to request a trusted certificate for it. The provided Compose file fixes the web service's address on the application network for the API's forwarded-protocol trust. Keep that configuration aligned if the subnet changes.
- Capacity for the selected host architecture and the installed images. Check the current account quota in the provider console. The build must verify the Chromium renderer and installed GDAL readers on the chosen architecture before public use.

References: [OCI Always Free](https://docs.oracle.com/en-us/iaas/Content/FreeTier/freetier_topic-Always_Free_Resources.htm), [Neon PostGIS](https://neon.com/docs/extensions/postgis), [Neon Object Storage](https://neon.com/blog/building-neon-object-storage), [S3 conditional writes](https://docs.aws.amazon.com/AmazonS3/latest/userguide/conditional-writes.html).

## Start from a reviewed commit

Copy `.env.hosted-demo.example` to the ignored `.env.hosted-demo` file and limit access to the host operator. Use training accounts and documents. Keep cloud credentials and database passwords outside Git. Create `.local/hosted-demo-credentials` as a private host directory accessible to the one-off seed tool.

On the isolated database, prepare PostGIS and the restricted API login using its SQL service role or the provider's console. Confirm extension version and verify that EPSG:22992 exists. The runtime login must have no ownership of the application schemas. An authorized SQL role administrator creates `hayyiz_api` with LOGIN and no schema-creation privileges, then sets its unique password through the provider's approved secret flow. Use the direct connection for the provisioning commands and resolve any managed-service-specific grants there.

```sh
docker compose --env-file .env.hosted-demo -f compose.hosted-demo.yaml config --services
docker compose --env-file .env.hosted-demo -f compose.hosted-demo.yaml build
docker compose --env-file .env.hosted-demo -f compose.hosted-demo.yaml --profile setup run --rm demo-tools prepare
docker compose --env-file .env.hosted-demo -f compose.hosted-demo.yaml --profile setup run --rm demo-tools accounts provision --if-missing
docker compose --env-file .env.hosted-demo -f compose.hosted-demo.yaml --profile setup run --rm demo-tools seed --profile city50
docker compose --env-file .env.hosted-demo -f compose.hosted-demo.yaml up -d
```

Set `ACUD_ALLOW_HOSTED_PROVISION=1` and the dedicated migration and seed settings while running the setup jobs. Disable that flag and remove the owner and seed connections from the runtime environment after provisioning. The application container uses the restricted runtime connection. Persistent Caddy and API key volumes preserve TLS state and ASP.NET Data Protection keys across container restarts.

## Render Web Service

Use a Docker Web Service with the repository root as the build context, `./infra/render.Dockerfile` as the Dockerfile, and `/api/v1/health` as the health check. Render terminates public HTTPS. Next.js serves the UI and proxies the API on the same origin. ASP.NET Core, Chromium, and the GDAL decoder listen only on loopback and run under separate system identities.

Apply migrations and seed the isolated PostgreSQL database from a trusted operator machine using the setup commands above. For a non-superuser owner, it may be necessary to create `hayyiz_import_publisher` before migrating and grant the owner permission to `SET ROLE` to it so the import migration can transfer ownership. Create that publisher as a dedicated `NOLOGIN` role in the isolated demo only.

Save `ConnectionStrings__ACUD` as a Render environment secret with the restricted runtime login and `SSL Mode=VerifyFull`. Set `ACUD__Storage__DefaultRootId=hosted-demo` and `ACUD__Storage__MaxStoredSourceBytes=134217728`. Set `Endpoint`, `Region`, `Bucket`, `AccessKey` and `SecretKey` under the `ACUD__Storage__ObjectRoots__hosted-demo__` environment prefix using the private bucket settings. Set `ACUD__AttachmentMaxBytes` only if the demo needs a different per-file limit from 2 MiB.

Use Render's Manual Deploy menu to restart or deploy a reviewed revision. The free Web Service sleeps when idle and its container filesystem is ephemeral. Database records and mirrored objects persist externally. A restart can invalidate antiforgery tokens issued before the restart; refresh the page to obtain a fresh token.

## Verify from a second network

Turn off the development workstation and open the hosted DNS name. Sign in with a single test role per session first. Upload a small training DXF and approved workbook, reopen the ticket in an editor session, compare the exact version with the object digest, export an Arabic PDF, and test a denied download. Check the uploaded originals and ZIP files in a device folder granted by the browser. A download is distinct from a confirmed write to a selected folder.

Disable the bucket credentials and repeat with a training source. The original remains available from PostgreSQL during copy retries. Restore the credentials and verify asynchronous recovery. Run a configured-limit test and a quota-limit test, and record actual PostgreSQL and object-storage usage. The seeded demo defaults are 2 MiB per source and 128 MiB for accumulated official originals. The provider's physical quota also includes PostgreSQL indexes, unrelated attachments and metadata.

Back up the isolated DB and the API key ring before rebuilding the host. Restore the dump to another isolated database and repeat the sign-in, original download, and object verification. Rotate setup credentials and distribute training accounts only through the agreed channel.
