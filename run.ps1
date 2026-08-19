#Requires -Version 5.1
<#
    Compile VSCode Tabs en Release et le lance.
    Usage: .\run.ps1 [-Publish]
#>
param(
    [switch]$Publish
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'src\VSCodeTabs\VSCodeTabs.csproj'

if ($Publish) {
    $out = Join-Path $root 'dist'
    dotnet publish $project -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o $out
    if ($LASTEXITCODE -ne 0) { throw "Publish echoue." }
    Write-Host "Executable autonome: $(Join-Path $out 'VSCodeTabs.exe')"
    return
}

dotnet build $project -c Release -v minimal
if ($LASTEXITCODE -ne 0) { throw "Build echoue." }

$exe = Join-Path $root 'src\VSCodeTabs\bin\Release\net9.0-windows\VSCodeTabs.exe'
if (-not (Test-Path $exe)) { throw "Introuvable: $exe" }

Write-Host "Lancement de VSCode Tabs..."
Start-Process $exe
