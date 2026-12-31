<#
.SYNOPSIS
Starts Simple Net Agent on Rancher Desktop.
.PARAMETER Provider
ollama or azure. Saved in .env, so later runs can leave it out.
.PARAMETER Monitoring
on or off. On also starts a dashboard with traces, metrics and logs. Saved in .env too.
#>
param([ValidateSet('ollama', 'azure')][string]$Provider, [ValidateSet('on', 'off')][string]$Monitoring)

$ErrorActionPreference = 'Stop'
$envFile = Join-Path $PSScriptRoot '.env'

function Read-Setting($name) {
    $line = [IO.File]::ReadAllLines($envFile) | Where-Object { $_ -match "^$name=" } | Select-Object -First 1
    if ($line) { $line.Substring($name.Length + 1).Trim() }
}

function Save-Setting($name, $value) {
    $lines = @([IO.File]::ReadAllLines($envFile) | Where-Object { $_ -notmatch "^$name=" }) + "$name=$value"
    [IO.File]::WriteAllLines($envFile, [string[]]$lines) # UTF-8 without BOM, which Docker Compose needs.
}

function Test-Docker {
    # Windows PowerShell turns redirected stderr into errors, so relax the preference for this probe.
    $ErrorActionPreference = 'SilentlyContinue'
    docker info 2>$null | Out-Null
    $LASTEXITCODE -eq 0
}

# 1. Settings
if (-not (Test-Path $envFile)) { Copy-Item (Join-Path $PSScriptRoot '.env.example') $envFile }
if ($Provider) { Save-Setting 'LLM_PROVIDER' $Provider }
if (-not (Read-Setting 'POSTGRES_PASSWORD')) { Save-Setting 'POSTGRES_PASSWORD' ([guid]::NewGuid().ToString('N')) }
$Provider = Read-Setting 'LLM_PROVIDER'
if ($Monitoring -eq 'on') {
    if (-not (Read-Setting 'MONITORING_KEY')) { Save-Setting 'MONITORING_KEY' ([guid]::NewGuid().ToString('N')) }
    Save-Setting 'COMPOSE_PROFILES' 'monitoring' # Docker Compose reads this one itself.
    Save-Setting 'OTLP_ENDPOINT' 'http://dashboard:18889'
    Save-Setting 'OTLP_HEADERS' "x-otlp-api-key=$(Read-Setting 'MONITORING_KEY')"
}
elseif ($Monitoring -eq 'off') {
    foreach ($name in 'COMPOSE_PROFILES', 'OTLP_ENDPOINT', 'OTLP_HEADERS') { Save-Setting $name '' }
}

# 2. Model provider
if ($Provider -eq 'azure') {
    $missing = 'ENDPOINT', 'API_KEY', 'CHAT_DEPLOYMENT', 'EMBEDDING_DEPLOYMENT' |
        ForEach-Object { "AZURE_OPENAI_$_" } | Where-Object { -not (Read-Setting $_) }
    if ($missing) { throw "Fill in these lines in ${envFile}, then run this again: $($missing -join ', ')" }
}
elseif (-not (Read-Setting 'OLLAMA_BASE_URL')) { # With a custom address, Ollama is managed elsewhere.
    if (-not (Get-Command ollama -ErrorAction SilentlyContinue)) {
        throw 'Ollama is not installed. Run "winget install Ollama.Ollama", open a new terminal and try again.'
    }
    $installed = (Invoke-RestMethod 'http://localhost:11434/api/tags').models.name
    foreach ($model in (Read-Setting 'OLLAMA_CHAT_MODEL'), (Read-Setting 'OLLAMA_EMBEDDING_MODEL')) {
        if ($installed -notcontains $model) {
            ollama pull $model
            if ($LASTEXITCODE) { throw "Could not download the model $model." }
        }
    }
}

# 3. Rancher Desktop
if (-not (Test-Docker)) {
    if (-not (Get-Command rdctl -ErrorAction SilentlyContinue)) { throw 'Docker is not running, and Rancher Desktop is not installed.' }
    Write-Host 'Starting Rancher Desktop. The first start takes a few minutes.'
    rdctl start --container-engine.name moby
    $deadline = (Get-Date).AddMinutes(10)
    while (-not (Test-Docker)) {
        if ((Get-Date) -gt $deadline) { throw 'Docker did not become ready. Open Rancher Desktop to see why.' }
        Start-Sleep 5
    }
}

# 4. App
if ($Monitoring -eq 'off') { docker compose --project-directory $PSScriptRoot --profile monitoring rm --stop --force dashboard }
docker compose --project-directory $PSScriptRoot up --build --detach
if ($LASTEXITCODE) { throw 'Docker Compose failed. The reason is above.' }

$port = Read-Setting 'APP_PORT'
if (-not $port) { $port = 5080 }
$url = "http://localhost:$port"
$deadline = (Get-Date).AddMinutes(2)
while ($true) {
    try { Invoke-RestMethod "$url/healthz" -TimeoutSec 5 | Out-Null; break }
    catch {
        if ((Get-Date) -gt $deadline) { throw 'The app did not start. Run "docker compose logs app" to see why.' }
        Start-Sleep 2
    }
}
Write-Host "Ready at $url (provider: $Provider)"
if ((Read-Setting 'COMPOSE_PROFILES') -eq 'monitoring') {
    $port = Read-Setting 'MONITORING_PORT'
    if (-not $port) { $port = 5090 }
    Write-Host "Monitoring at http://localhost:$port/login?t=$(Read-Setting 'MONITORING_KEY')"
}
