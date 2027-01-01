param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "..\ReportStudio.BiAgent\ReportStudio.BiAgent.csproj"
$output = Join-Path $root "src-tauri\binaries\biagent-server"

if (Test-Path $output) {
    Remove-Item $output -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $output | Out-Null

# Self-contained folder publish: DuckDB / SQLite native libraries stay next to the executable,
# which Tauri bundles as the `binaries/biagent-server/*` resource.
dotnet publish $project -c $Configuration -r $Runtime --self-contained true -o $output
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$exe = Join-Path $output "reportstudio-biagent.exe"
if (-not (Test-Path $exe)) {
    Write-Error "发布完成但未找到 $exe"
    exit 1
}
Write-Host "后端已发布到 $output"
