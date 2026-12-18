# Runs PayLink: Postgres and RabbitMQ in Docker, mock billers + API + GUI with dotnet.
# Usage (PowerShell, from this folder):  .\run-local.ps1
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

function Fail($msg) { Write-Host "`nERROR: $msg" -ForegroundColor Red; exit 1 }

Write-Host "1/5 Checking tools..."
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { Fail "Docker not found. Install/start Docker Desktop." }
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { Fail ".NET 9 SDK not found. Install it from https://dotnet.microsoft.com/download" }
docker info *> $null
if ($LASTEXITCODE -ne 0) { Fail "Docker is installed but not running. Start Docker Desktop and wait until it says 'Engine running'." }

# docker-compose.yml requires PAYLINK_JWT_SECRET on every compose invocation; provide a local-only value if .env/env does not set one.
$hasEnvJwt = (Test-Path ".env") -and ((Get-Content ".env" -ErrorAction SilentlyContinue) -match '^\s*PAYLINK_JWT_SECRET\s*=\s*\S+')
if ([string]::IsNullOrWhiteSpace($env:PAYLINK_JWT_SECRET) -and -not $hasEnvJwt) {
    $env:PAYLINK_JWT_SECRET = "local-dev-jwt-secret-change-in-production-0123456789"
}

Write-Host "2/5 Stopping containerized API/mock-billers (if running) and starting PostgreSQL + RabbitMQ..."
docker compose stop api mock-billers *> $null
docker compose up -d --wait postgres rabbitmq
if ($LASTEXITCODE -ne 0) { Fail "PostgreSQL or RabbitMQ did not become healthy. Try: docker compose logs postgres rabbitmq" }
docker compose run --rm migrate
if ($LASTEXITCODE -ne 0) { Fail "Migrations failed (output above)." }

Write-Host "3/5 Building the API and GUI..."
dotnet build src/PayLink.Api --nologo -v q
if ($LASTEXITCODE -ne 0) { Fail "The API did not build (errors above)." }
dotnet build gui/PayLink.Gui --nologo -v q
if ($LASTEXITCODE -ne 0) { Fail "The GUI did not build (errors above)." }

Write-Host "4/5 Starting mock billers (http://localhost:5200) and GUI (http://localhost:5300)..."
$env:ASPNETCORE_URLS = "http://localhost:5200"
$env:ElectroCo__SigningSecret = "change-me-local-only"
$env:CallbackUrl = "http://localhost:5100/api/callbacks/topupnet"
$env:CallbackToken = "local-callback-token"
Start-Process powershell -ArgumentList "-NoExit","-Command","dotnet run --project mocks/PayLink.MockBillers"
Remove-Item Env:ASPNETCORE_URLS, Env:ElectroCo__SigningSecret, Env:CallbackUrl, Env:CallbackToken

Start-Process powershell -ArgumentList "-NoExit","-Command","dotnet run --project gui/PayLink.Gui --no-build"

Write-Host "5/5 Starting the API on http://localhost:5100 (leave this window open)..."
$env:RabbitMq__Host = "localhost"
$env:RabbitMq__Username = "paylink"
$env:RabbitMq__Password = "change-me-local-only"
dotnet run --project src/PayLink.Api --launch-profile http --no-build
