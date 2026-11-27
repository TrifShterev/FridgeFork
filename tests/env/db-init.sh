#!/usr/bin/env bash
# Database initialiser of the disposable test stack (service `db-init` of tests/env/compose.e2e.yml). Owner: qa-test.
#
# Steps (each logs one line; no password is ever printed):
#   1. wait until SQL Server accepts the sa login
#   2. create the database (collation Latin1_General_100_CI_AI, like production and the integration fixture)
#   3. apply the real EF Core migrations with the migrations bundle, as sa
#   4. create the runtime login and user ff_runtime (db_datareader + db_datawriter only), as the integration fixture does
#   5. seed the e2e profile through the Importer, as sa
#
# Environment
#   MSSQL_SA_PASSWORD           sa password of the container (required)
#   FF_TEST_RUNTIME_PASSWORD    password of ff_runtime (required)
#   DB_NAME                     default FridgeFork_E2E
#   SQL_SERVER                  default mssql,1433
#   WAIT_SECONDS                how long step 1 may take, default 180
set -euo pipefail

log() { printf '[db-init] %s\n' "$*"; }
fail() { printf '[db-init] ERROR: %s\n' "$*" >&2; exit 1; }
redact() { sed -e "s/${MSSQL_SA_PASSWORD}/***/g" -e "s/${FF_TEST_RUNTIME_PASSWORD}/***/g"; }

: "${MSSQL_SA_PASSWORD:?MSSQL_SA_PASSWORD is required}"
: "${FF_TEST_RUNTIME_PASSWORD:?FF_TEST_RUNTIME_PASSWORD is required}"
DB_NAME="${DB_NAME:-FridgeFork_E2E}"
SQL_SERVER="${SQL_SERVER:-mssql,1433}"
WAIT_SECONDS="${WAIT_SECONDS:-180}"

# Both passwords end up inside a T-SQL string literal and a connection string: only these characters are allowed.
[[ "$MSSQL_SA_PASSWORD" =~ ^[A-Za-z0-9!_-]+$ ]] || fail 'MSSQL_SA_PASSWORD may contain letters, digits, ! _ - only'
[[ "$FF_TEST_RUNTIME_PASSWORD" =~ ^[A-Za-z0-9!_-]+$ ]] || fail 'FF_TEST_RUNTIME_PASSWORD may contain letters, digits, ! _ - only'
[[ "$DB_NAME" =~ ^[A-Za-z0-9_]+$ ]] || fail 'DB_NAME may contain letters, digits and _ only'

# go-sqlcmd reads the credentials from the environment, so they never appear on a command line.
export SQLCMDUSER=sa
export SQLCMDPASSWORD="$MSSQL_SA_PASSWORD"
SQLCMD=(sqlcmd -S "$SQL_SERVER" -C -b)

# --- 1. wait for the server (bounded; the loop ends as soon as the login works)
log "waiting for SQL Server at ${SQL_SERVER} (up to ${WAIT_SECONDS}s)"
started=$SECONDS
until "${SQLCMD[@]}" -Q 'SELECT 1' >/dev/null 2>&1; do
  if (( SECONDS - started >= WAIT_SECONDS )); then fail "SQL Server did not accept the sa login within ${WAIT_SECONDS}s"; fi
  sleep 1
done
log "SQL Server accepts connections after $((SECONDS - started))s"

# --- 2. database
log "creating database ${DB_NAME} (collation Latin1_General_100_CI_AI)"
"${SQLCMD[@]}" -Q "IF DB_ID(N'${DB_NAME}') IS NULL CREATE DATABASE [${DB_NAME}] COLLATE Latin1_General_100_CI_AI;"

# --- 3. migrations
# The connection string is built here and only handed to the bundle and the importer in this process tree.
CONNECTION="Server=${SQL_SERVER};Database=${DB_NAME};User Id=sa;Password=${MSSQL_SA_PASSWORD};TrustServerCertificate=true"
log "applying EF Core migrations (efbundle)"
/opt/db-init/efbundle --connection "$CONNECTION" >/tmp/efbundle.log 2>&1 || { tail -n 40 /tmp/efbundle.log | redact >&2; fail 'the migrations bundle failed'; }
tail -n 3 /tmp/efbundle.log | redact

# --- 4. runtime login and user (same statements as tests/FridgeFork.Api.IntegrationTests/Database/SqlServerFixture.cs)
log 'creating login and user ff_runtime (db_datareader + db_datawriter)'
"${SQLCMD[@]}" -v RTPASSWORD="$FF_TEST_RUNTIME_PASSWORD" -Q "IF SUSER_ID(N'ff_runtime') IS NULL CREATE LOGIN [ff_runtime] WITH PASSWORD = N'\$(RTPASSWORD)', CHECK_POLICY = OFF;"
"${SQLCMD[@]}" -d "$DB_NAME" -Q "IF USER_ID(N'ff_runtime') IS NULL CREATE USER [ff_runtime] FOR LOGIN [ff_runtime]; ALTER ROLE db_datareader ADD MEMBER [ff_runtime]; ALTER ROLE db_datawriter ADD MEMBER [ff_runtime];"

# --- 5. seed
log 'seeding the e2e profile (Importer seed --profile e2e)'
export FRIDGEFORK_Importer__StagingDirectory=/tmp/importer
mkdir -p /tmp/importer
dotnet /opt/db-init/importer/FridgeFork.Importer.dll seed --profile e2e --target "$CONNECTION" >/tmp/seed.log 2>&1 || { tail -n 60 /tmp/seed.log | redact >&2; fail 'the seed failed'; }
tail -n 5 /tmp/seed.log | redact

log "done: ${DB_NAME} is migrated, seeded and has the runtime user ff_runtime"
