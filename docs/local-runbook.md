# ACUD local runbook

## Install

On Windows, use PowerShell 7.3 or later and Docker Desktop in Linux-container mode. The first build downloads public images and locked packages. Clone this repository, enter its root, and run:

```powershell
./scripts/Initialize-Local.ps1
docker compose up --build -d --wait
docker compose run --rm --no-deps provision-dev seed --profile small
```

Run the last command only for a development database where synthetic sample records are wanted. Open [ACUD](http://127.0.0.1:3000/sign-in) in an ordinary browser. The owner configures the server-side services. Staff use the browser and the local map assets. PDF rendering, Shapefile and CAD decoding, and PostgreSQL run inside the local stack.

`.env.example` lists names with blank values. The initializer creates local secrets in `.env` and provisions the protected credentials directory. Loopback ports are 3000 for the web UI, 5080 for the API, 5439 for local PostgreSQL and 55439 for disposable validation. The API uses the restricted `hayyiz_api` user. The migrator uses `hayyiz_owner`, and fixture tools use `hayyiz_seed`.

## Accounts and upgrades

The development provisioner creates missing demo accounts and records their initial credentials in `.local/demo-credentials/demo-logins.txt`. Access to real working records comes from grants managed in the Administration workspace. Use the explicit reset command only for a requested development account reset.

```powershell
docker compose run --rm --no-deps provision-dev accounts provision --if-missing
docker compose run --rm --no-deps provision-dev accounts reset clerk01
```

Before an upgrade, take and validate a backup. Build the three changed images, then bring the web service and its dependencies up. The preparation service applies forward migrations before the API starts. Check the health and sign-in endpoints and sign in with an account allowed to open the intended workspace.

```powershell
foreach ($service in 'prepare-dev','api','web') { docker compose build $service }
docker compose up --no-build -d --wait web
Invoke-RestMethod http://127.0.0.1:5080/api/v1/health
```

Use `docker compose stop` to stop ACUD while retaining the database volume.

## Back up and validate a restore

Run these PowerShell commands from the project directory. Keep the dump in protected local storage. It contains the database, including uploaded file bytes and password hashes.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$folder = New-Item -ItemType Directory -Force '.local/backups'
$name = "acud-$(Get-Date -Format 'yyyyMMdd-HHmmss').dump"
$containerPath = "/tmp/$name"
$archive = Join-Path $folder.FullName $name
try {
    docker compose exec -T db pg_dump -U hayyiz_owner -Fc -f $containerPath hayyiz
    docker compose cp ("db:" + $containerPath) $archive
    Get-FileHash -LiteralPath $archive -Algorithm SHA256
} finally {
    docker compose exec -T db rm -f -- $containerPath
}
```

Restore into a new database for validation while the application remains attached to its original database. Use the same database server for this check so the role names referenced by the archive already exist.

```powershell
$checkDb = 'acud_restore_check_' + [Guid]::NewGuid().ToString('N')
$staged = '/tmp/' + $checkDb + '.dump'
try {
    docker compose cp $archive ("db:" + $staged)
    docker compose exec -T db createdb -U hayyiz_owner $checkDb
    docker compose exec -T db pg_restore -U hayyiz_owner --no-owner --exit-on-error -d $checkDb $staged
    docker compose exec -T db psql -U hayyiz_owner -d $checkDb -v ON_ERROR_STOP=1 -c 'SELECT postgis_full_version();'
    docker compose exec -T db psql -U hayyiz_owner -d $checkDb -v ON_ERROR_STOP=1 -c 'SELECT count(*) FROM gis.feature_registry; SELECT count(*) FROM docs.document_versions; SELECT count(*) FROM chat.messages;'
} finally {
    docker compose exec -T db rm -f -- $staged
}
```

Compare counts with the backup-time records. Check representative feature EWKB, an older document version and hash, and a chat message with its attachment. After review, remove the validation database by its explicit generated name using `docker compose exec -T db dropdb -U hayyiz_owner $checkDb`. For a verified synthetic round trip with a browser on the restored database, install local verification tools with `./scripts/Install-LocalTools.ps1` and run `./scripts/Verify-Stage20.ps1 -RestoreOnly`.

## Preview a source FileGDB

Use the optional import service with the extracted source folder mounted read-only. It previews against the initialized database.

```powershell
$gdb = (Resolve-Path 'D:/data/example.gdb').Path
docker compose build filegdb
docker compose run --rm -T -v "${gdb}:/source/data.gdb:ro" filegdb dry-run --batch-size 256
```

Review the source fingerprint, schema mapping, rejected rows and conflicts before an initial load. The source archive is a separate input. The demo workspace and basic application operations run without it.

See [release acceptance](phase-20.md) for the roles and test coverage. The production deployment and external hosting are separate from this local runbook.

## Managed storage

Local development initializes `../ACUD-Share` beside the checkout. The marker `.acud-root` identifies the approved root to the worker. Keep the original marker and mount available when verifying existing locations. An upgrade uses the existing local database and Compose volumes. Keep the previous `COMPOSE_PROJECT_NAME` value in the protected local `.env` where those volumes already exist.

Each new share or partition has its own root ID. Register it in `docs.mirror_roots`, grant approved scopes or users through `docs.mirror_destinations`, then configure the worker with that root's path and marker. Use the same root ID in the worker and grant configuration. For a Windows UNC path, the Linux container binds the actual share through the Docker host. Map it for the server's service account and keep application users' direct access consistent with pending-document visibility.

The `ACUD_SHARE_ROOT_ID`, `ACUD_SHARE_ROOT` and `ACUD_SHARE_IDENTITY` settings select the primary development mount. Use a Compose override with a second bind and matching `ACUD__Storage__FileRoots__<root-id>__Path` and `Identity` values when old and new roots must remain connected. Copy status is independent of workflow approval. The **Archive and storage** workspace exposes scoped copy issues, retries on the same path, and deliberate batches of up to 25 legacy versions after a count and size estimate.
