#!/bin/sh
set -eu
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" \
  --set=runtime_password="$HAYYIZ_API_PASSWORD" <<'SQL'
CREATE ROLE hayyiz_api LOGIN PASSWORD :'runtime_password';
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
REVOKE TEMPORARY ON DATABASE hayyiz FROM PUBLIC;
GRANT CONNECT ON DATABASE hayyiz TO hayyiz_api;
SQL
