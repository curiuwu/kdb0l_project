param(
    [ValidateRange(1024, 65535)] [int] $Port = 5080,
    [switch] $SkipBuild
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = $PSScriptRoot
$frontend = Join-Path $root 'frontend'
$project = Join-Path $root 'backend/src/FridgeChef.Api/FridgeChef.Api.csproj'
$local = Join-Path $root '.local'
$publish = Join-Path $local 'app'
$data = Join-Path $root 'data'
$keys = Join-Path $data 'keys'
$credentialsFile = Join-Path $local 'credentials.json'
$privateDotnet = Join-Path $local 'dotnet/dotnet.exe'
$dotnet = if (Test-Path -LiteralPath $privateDotnet) {
    $env:DOTNET_ROOT = Split-Path -Parent $privateDotnet
    $privateDotnet
} else {
    (Get-Command dotnet -ErrorAction Stop).Source
}

New-Item -ItemType Directory -Force -Path $local, $data, $keys | Out-Null
$env:DOTNET_CLI_HOME = $local
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:NUGET_PACKAGES = Join-Path $local 'nuget'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $local 'nuget-http'
$env:npm_config_cache = Join-Path $local 'npm-cache'

if (-not $SkipBuild) {
    $npm = (Get-Command npm.cmd -ErrorAction Stop).Source
    Push-Location -LiteralPath $frontend
    try {
        & $npm ci --prefer-offline --no-audit --no-fund
        if ($LASTEXITCODE -ne 0) { throw 'Не удалось установить зависимости frontend.' }
        & $npm run build
        if ($LASTEXITCODE -ne 0) { throw 'Сборка frontend завершилась ошибкой.' }
    } finally { Pop-Location }

    & $dotnet publish $project -c Release -o $publish -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw 'Публикация backend завершилась ошибкой.' }
    $assets = Join-Path $publish 'wwwroot'
    New-Item -ItemType Directory -Force -Path $assets | Out-Null
    foreach ($asset in Get-ChildItem -LiteralPath (Join-Path $frontend 'dist')) {
        Copy-Item -LiteralPath $asset.FullName -Destination $assets -Recurse -Force
    }
}

$assembly = Join-Path $publish 'FridgeChef.Api.dll'
if (-not (Test-Path -LiteralPath $assembly -PathType Leaf)) {
    throw 'Готовая сборка отсутствует. Запустите start.ps1 без параметра -SkipBuild.'
}

function New-LocalPassword {
    $bytes = New-Object byte[] 18
    $generator = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $generator.GetBytes($bytes) } finally { $generator.Dispose() }
    return 'Fc!' + [Convert]::ToBase64String($bytes) + '8a'
}

if (-not (Test-Path -LiteralPath $credentialsFile -PathType Leaf)) {
    [ordered]@{
        adminEmail = 'admin@fridgechef.local'
        adminPassword = New-LocalPassword
        demoEmail = 'demo@fridgechef.local'
        demoPassword = New-LocalPassword
    } | ConvertTo-Json | Set-Content -LiteralPath $credentialsFile -Encoding UTF8
}
$localAccounts = Get-Content -LiteralPath $credentialsFile -Raw | ConvertFrom-Json

$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = "http://127.0.0.1:$Port"
$env:ConnectionStrings__Sqlite = "Data Source=$(Join-Path $data 'fridgechef.db');Foreign Keys=True;Default Timeout=30"
$env:Database__Migrate = 'true'
$env:Database__Seed = 'true'
$env:DataProtection__KeyPath = $keys
$env:Seed__AdminEmail = $localAccounts.adminEmail
$env:Seed__AdminPassword = $localAccounts.adminPassword
$env:Seed__DemoEmail = $localAccounts.demoEmail
$env:Seed__DemoPassword = $localAccounts.demoPassword

Write-Host "FridgeChef: http://127.0.0.1:$Port"
Write-Host "Данные для входа в локальные учётные записи: $credentialsFile"
Push-Location -LiteralPath $publish
try {
    & $dotnet $assembly
    if ($LASTEXITCODE -ne 0) { throw 'Сервер FridgeChef завершился ошибкой.' }
} finally { Pop-Location }
