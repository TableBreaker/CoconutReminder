<#
.SYNOPSIS
    构建并发布单文件版 CoconutReminder.exe 到 publish\CoconutReminder.exe。
#>
[CmdletBinding()]
param(
    [switch]$StopRunning
)

$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot
$ProjectPath = Join-Path $RepoRoot 'src\CoconutReminder\CoconutReminder.csproj'
$PublishDir = Join-Path $RepoRoot 'publish'

if ($StopRunning) {
    foreach ($procName in @('CoconutReminder', 'Coconut', 'RepoBubbles')) {
        Get-Process -Name $procName -ErrorAction SilentlyContinue | ForEach-Object {
            Write-Host "Stopping running $procName (PID $($_.Id))..."
            Stop-Process -Id $_.Id -Force
        }
    }
    Start-Sleep -Milliseconds 300
}

Write-Host "Publishing CoconutReminder -> $PublishDir"
& dotnet publish $ProjectPath `
    -c Release `
    -r win-x64 `
    --no-self-contained `
    -p:PublishSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $PublishDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

# Remove legacy executables if present to avoid confusion
foreach ($legacyName in @('Coconut.exe', 'RepoBubbles.exe')) {
    $legacyExePath = Join-Path $PublishDir $legacyName
    if (Test-Path $legacyExePath) {
        Remove-Item -Path $legacyExePath -Force
        Write-Host "Removed legacy artifact: $legacyExePath"
    }
}

$ExePath = Join-Path $PublishDir 'CoconutReminder.exe'
if (-not (Test-Path $ExePath)) {
    throw "Expected output not found: $ExePath"
}

$SizeMB = [Math]::Round((Get-Item $ExePath).Length / 1MB, 2)
Write-Host "Published successfully: $ExePath ($SizeMB MB)"
