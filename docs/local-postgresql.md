# Local PostgreSQL 17

Run these PowerShell commands from the repository root with .NET 10 and Docker Desktop in Linux container mode. The API continues to store runs in memory. This database is for schema development only.

## Prepare the environment

Use a local Docker context. Confirm port 55432 is free and the project name and volume are unused on first setup. Stop if they belong to another installation. Compose pins the official PostgreSQL 17.12 Bookworm image by digest and publishes only on `127.0.0.1:55432`.

```powershell
docker context show
docker compose version
docker ps -a --filter name=aitestlab-pg17
docker volume ls --filter name=aitestlab-pg17
dotnet tool restore
dotnet restore
$env:AITESTLAB_PG_PASSWORD_FILE = Join-Path $env:LOCALAPPDATA 'AI-TestLab\pg17-password.txt'
```

Set the path again in each new shell. On **first setup only**, create a random password in a private user directory outside the checkout. The file must be readable by Docker Desktop. Keep its contents out of logs and source control. Reuse it with the same volume. Changing the file does not reset an initialized database password.

```powershell
[void][IO.Directory]::CreateDirectory((Split-Path $env:AITESTLAB_PG_PASSWORD_FILE))
$bytes = New-Object byte[] 32
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$encoded = [Text.Encoding]::ASCII.GetBytes([Convert]::ToBase64String($bytes))
$file = [IO.File]::Open($env:AITESTLAB_PG_PASSWORD_FILE, [IO.FileMode]::CreateNew)
try { $file.Write($encoded, 0, $encoded.Length) } finally { $file.Dispose() }
```

Start the service. The bootstrap user is a local administrator. Use separate restricted credentials for any future runtime integration.

```powershell
docker compose up -d --no-recreate --wait --wait-timeout 90
docker compose ps
$psql = @('exec', '-T', 'postgres', 'psql', '-X', '-v', 'ON_ERROR_STOP=1', '-U', 'aitestlab_local', '-d', 'aitestlab_dev')
docker compose @psql -c "SELECT current_database(), current_user, version(); SELECT tablename FROM pg_tables WHERE schemaname='public';"
```

## Apply the initial migration once

The repository-local EF tool and the API startup project's private Design package use 10.0.16. The Infrastructure factory supports offline generation. Generate the forward script from the existing migration, without scaffolding a second migration.

```powershell
dotnet ef migrations script 0 InitialCreate --project src/AiTestLab.Infrastructure --startup-project src/AiTestLab.Api --context AiTestLabDbContext --output artifacts/initial.sql
if ($LASTEXITCODE) { throw 'Migration script generation failed' }
Get-Content artifacts/initial.sql
```

Inspect the SQL. Apply only to the **fresh, empty** local `aitestlab_dev` database verified above. Skip this step on an already migrated volume. The generated script is ignored by Git.

```powershell
Get-Content -Raw artifacts/initial.sql | docker compose @psql
if ($LASTEXITCODE) { throw 'Migration failed' }
```

## Verify and restart

The SQL checks run separately from `dotnet test`. They verify EF history and exercise constraints with temporary fixtures inside a rolled-back transaction. A nonzero exit means the checks failed.

```powershell
docker compose @psql -c '\d test_runs' -c '\d measurements'
$history = 'SELECT system_identifier, "MigrationId", "ProductVersion" FROM "__EFMigrationsHistory" CROSS JOIN pg_control_system()'
$history | docker compose @psql
Get-Content -Raw tests/postgresql/initial-schema.sql | docker compose @psql -qAt
if ($LASTEXITCODE) { throw 'Constraint checks failed' }
docker compose restart postgres
docker compose up -d --no-recreate --wait --wait-timeout 90
$history | docker compose @psql
```

Compare the cluster identifier and migration history before and after restarting. Expect `20261231140754_InitialCreate` and EF version `10.0.16`. Use `docker compose stop postgres` when finished. Keep the named volume and password file.
