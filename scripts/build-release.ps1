#Requires -Version 7.0
<#
.SYNOPSIS
    Собирает переносимую сборку 1CDumpLoader, упаковывает zip и считает SHA-256.

.EXAMPLE
    pwsh ./scripts/build-release.ps1 -Version 1.0.0

.NOTES
    Требуется .NET SDK 10 и компоненты Windows Desktop (есть в SDK для Windows).
    Результат появляется в папке artifacts/ (игнорируется git).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?$')]
    [string]$Version,

    [ValidateSet('win-x64')]
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $repoRoot 'src\OneCDumpLoader.App\OneCDumpLoader.App.csproj'
if (-not (Test-Path -LiteralPath $project)) {
    throw "Не найден файл проекта: $project"
}

$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnetCommand) {
    throw 'Не найден dotnet. Установите .NET SDK 10 и повторите сборку.'
}

# Версия в csproj должна совпадать с версией релиза.
$projectText = Get-Content -LiteralPath $project -Raw
if ($projectText -notmatch [regex]::Escape("<Version>$Version</Version>")) {
    throw "Версия в $project не равна $Version. Обновите <Version> и <FileVersion> перед сборкой релиза."
}

$artifactsRoot = Join-Path $repoRoot 'artifacts'
$stageDir = Join-Path $artifactsRoot "1CDumpLoader-v$Version-$Runtime"
$zipPath = Join-Path $artifactsRoot "1CDumpLoader-v$Version-$Runtime.zip"
$sumsPath = Join-Path $artifactsRoot 'SHA256SUMS.txt'

if (Test-Path -LiteralPath $stageDir) {
    Remove-Item -LiteralPath $stageDir -Recurse -Force
}
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

Write-Host "Публикация self-contained сборки $Version ($Runtime)..."
& $dotnetCommand.Source publish $project -c Release -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=false `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $stageDir --nologo
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish завершился с кодом $LASTEXITCODE."
}

$requiredFiles = @(
    '1CDumpLoader.exe',
    'PresentationNative_cor3.dll',
    'wpfgfx_cor3.dll',
    'PenImc_cor3.dll',
    'D3DCompiler_47_cor3.dll',
    'vcruntime140_cor3.dll'
)
foreach ($file in $requiredFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $stageDir $file))) {
        throw "В сборке отсутствует ожидаемый файл: $file"
    }
}

foreach ($file in @('README.md', 'LICENSE', 'CHANGELOG.md')) {
    Copy-Item -LiteralPath (Join-Path $repoRoot $file) -Destination (Join-Path $stageDir $file) -Force
}
New-Item -ItemType Directory -Path (Join-Path $stageDir 'assets') -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $repoRoot 'assets\app-icon-256.png') `
    -Destination (Join-Path $stageDir 'assets\app-icon-256.png') -Force

if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
}
Compress-Archive -Path $stageDir -DestinationPath $zipPath -CompressionLevel Optimal

$hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$sumLine = "$hash  $(Split-Path -Leaf $zipPath)`n"
[System.IO.File]::WriteAllText($sumsPath, $sumLine, [System.Text.UTF8Encoding]::new($false))

Write-Host ''
Write-Host "Папка сборки: $stageDir"
Write-Host "Архив:        $zipPath"
Write-Host "SHA-256:      $hash"
Write-Host "Суммы:        $sumsPath"
