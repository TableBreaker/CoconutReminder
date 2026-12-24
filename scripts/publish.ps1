<#
.SYNOPSIS
    Publish the self-contained Windows x64 build and release ZIP with READMEs, screenshots, examples, and task utilities.
.PARAMETER PackageOnly
    Reuse the existing EXE of the same version and refresh bundled docs/scripts and the ZIP without rebuilding or stopping the app.
.PARAMETER StopRunning
    Stop running instances at the target EXE path before rebuilding. Cannot be combined with -PackageOnly.
.PARAMETER OutputDirectory
    Parent folder for the versioned package and ZIP. Defaults to publish in the repository root.
    Relative paths are resolved from the current working directory.
#>
[CmdletBinding()]
param(
    [switch]$StopRunning,
    [switch]$PackageOnly,
    [ValidateNotNullOrEmpty()]
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
if ($PackageOnly -and $StopRunning) {
    throw '-PackageOnly and -StopRunning cannot be used together.'
}

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\CoconutReminder\CoconutReminder.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw -Encoding UTF8)).Project.PropertyGroup.Version
$name = "CoconutReminder-v$version-win-x64"
$publishDir = if ($PSBoundParameters.ContainsKey('OutputDirectory')) {
    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
} else {
    Join-Path $root 'publish'
}
$package = Join-Path $publishDir $name
$exe = Join-Path $package 'CoconutReminder.exe'
$zipPath = Join-Path $publishDir "$name.zip"

# Package only these files, even when rebuilding in a directory containing other files.
$files = [ordered]@{
    'CoconutReminder.exe' = $exe
    'README.md' = (Join-Path $root 'README.md')
    'README.zh-CN.md' = (Join-Path $root 'README.zh-CN.md')
    'THIRD-PARTY-NOTICES.md' = (Join-Path $root 'THIRD-PARTY-NOTICES.md')
    'docs/screenshots/board.png' = (Join-Path $root 'docs\screenshots\board.png')
    'docs/screenshots/new-task.png' = (Join-Path $root 'docs\screenshots\new-task.png')
    'docs/screenshots/archive.png' = (Join-Path $root 'docs\screenshots\archive.png')
    'docs/screenshots/en/board.png' = (Join-Path $root 'docs\screenshots\en\board.png')
    'docs/screenshots/en/new-task.png' = (Join-Path $root 'docs\screenshots\en\new-task.png')
    'docs/screenshots/en/archive.png' = (Join-Path $root 'docs\screenshots\en\archive.png')
    'examples/repos.example.json' = (Join-Path $root 'examples\repos.example.json')
    'examples/tags.example.json' = (Join-Path $root 'examples\tags.example.json')
    'integrations/orca/orca-plugin.json' = (Join-Path $root 'integrations\orca\orca-plugin.json')
    'integrations/orca/main.mjs' = (Join-Path $root 'integrations\orca\main.mjs')
    'integrations/taskhub.ps1' = (Join-Path $PSScriptRoot 'taskhub.ps1')
    'integrations/taskhub.cmd' = (Join-Path $PSScriptRoot 'taskhub.cmd')
}

if ($PackageOnly) {
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) {
        throw "Published executable not found; run a full publish first: $exe"
    }
    $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
    $exeVersion = $info.ProductVersion -replace '\+.*$', ''
    if ($info.ProductName -ne 'CoconutReminder' -or $exeVersion -ne $version) {
        throw "Target EXE does not match CoconutReminder $version; run a full publish first."
    }
}

foreach ($source in $files.Values) {
    if ($source -ne $exe -and !(Test-Path -LiteralPath $source -PathType Leaf)) {
        throw "Missing package file: $source"
    }
}

if (!$PackageOnly) {
    # Only this exact build can lock the destination. Other installations must keep running.
    foreach ($process in (Get-Process -Name CoconutReminder -ErrorAction SilentlyContinue)) {
        if ($process.Path -ne $exe) { continue }
        if (!$StopRunning) { throw "Exit $exe from the system tray before republishing." }
        Stop-Process -InputObject $process -Force
        $process.WaitForExit(5000) | Out-Null
    }

    $arguments = @(
        'publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:DebugType=none', '-p:DebugSymbols=false', '-o', $package
    )
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $exe -PathType Leaf)) {
        throw "dotnet publish failed ($LASTEXITCODE)"
    }
}

foreach ($entry in $files.GetEnumerator()) {
    if ($entry.Value -ne $exe) {
        $destination = Join-Path $package $entry.Key
        [System.IO.Directory]::CreateDirectory((Split-Path -Parent $destination)) | Out-Null
        Copy-Item -LiteralPath $entry.Value -Destination $destination -Force
    }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$tempZip = Join-Path $publishDir ("$name-" + [guid]::NewGuid().ToString('N') + '.tmp')
try {
    $zip = [System.IO.Compression.ZipFile]::Open($tempZip, 'Create')
    try {
        foreach ($file in $files.Keys) {
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, (Join-Path $package $file), "$name/$file", 'Optimal') | Out-Null
        }
    } finally {
        $zip.Dispose()
    }
    Move-Item -LiteralPath $tempZip -Destination $zipPath -Force
} finally {
    if (Test-Path -LiteralPath $tempZip) { Remove-Item -LiteralPath $tempZip }
}
Get-Item -LiteralPath $exe, $zipPath | Select-Object FullName, @{Name='MiB';Expression={[math]::Round($_.Length / 1MB, 2)}}
