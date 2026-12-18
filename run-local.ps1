# Runs PayLink: Postgres in Docker, mock billers + API with dotnet.
# Usage (PowerShell, from this folder):  .\run-local.ps1
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

function Fail($msg) { Write-Host "`nERROR: $msg" -ForegroundColor Red; exit 1 }

Write-Host "1/4 Checking tools..."
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { Fail "Docker not found. Install/start Docker Desktop." }
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { Fail ".NET 9 SDK not found. Install it from https://dotnet.microsoft.com/download" }
docker info *> $null
if ($LASTEXITCODE -ne 0) { Fail "Docker is installed but not running. Start Docker Desktop and wait until it says 'Engine running'." }

Write-Host "2/4 Starting PostgreSQL and applying migrations..."
docker compose up -d --wait postgres
if ($LASTEXITCODE -ne 0) { Fail "PostgreSQL did not become healthy. Is something else using port 5432? Try: docker compose logs postgres" }
docker compose run --rm migrate
if ($LASTEXITCODE -ne 0) { Fail "Migrations failed (output above)." }

Write-Host "3/4 Building the API..."
dotnet build src/PayLink.Api --nologo -v q
if ($LASTEXITCODE -ne 0) { Fail "The API did not build (errors above)." }

Write-Host "4/4 Starting mock billers (new window) and the API on http://localhost:5100 ..."
$env:ASPNETCORE_URLS = "http://localhost:5200"
$env:ElectroCo__SigningSecret = "change-me-local-only"
$env:CallbackUrl = "http://localhost:5100/api/callbacks/topupnet"
$env:CallbackToken = "local-callback-token"
Start-Process powershell -ArgumentList "-NoExit","-Command","dotnet run --project mocks/PayLink.MockBillers"
Remove-Item Env:ASPNETCORE_URLS, Env:ElectroCo__SigningSecret, Env:CallbackUrl, Env:CallbackToken

Write-Host "Leave this window open: it is the API. Look for 'Now listening on: http://localhost:5100'."
dotnet run --project src/PayLink.Api --launch-profile http --no-build
