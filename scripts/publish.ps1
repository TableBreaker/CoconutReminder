<#
.SYNOPSIS
    发布 Windows x64 自包含版及包含 README、截图、示例和接入工具的 ZIP。
.PARAMETER PackageOnly
    复用已发布的同版本 EXE，仅更新配套文件和 ZIP，不编译或停止程序。
.PARAMETER StopRunning
    重新编译前停止目标目录中的旧实例，不能与 -PackageOnly 同时使用。
#>
[CmdletBinding()]
param(
    [switch]$StopRunning,
    [switch]$PackageOnly
)

$ErrorActionPreference = 'Stop'
if ($PackageOnly -and $StopRunning) {
    throw '-PackageOnly 和 -StopRunning 不能同时使用。'
}

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\CoconutReminder\CoconutReminder.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw -Encoding UTF8)).Project.PropertyGroup.Version
$name = "CoconutReminder-v$version-win-x64"
$publishDir = Join-Path $root 'publish'
$package = Join-Path $publishDir $name
$exe = Join-Path $package 'CoconutReminder.exe'
$zipPath = Join-Path $publishDir "$name.zip"

# Package only these files, even when rebuilding in a directory containing other files.
$files = [ordered]@{
    'CoconutReminder.exe' = $exe
    'README.md' = (Join-Path $root 'README.md')
    'docs/screenshots/board.png' = (Join-Path $root 'docs/screenshots/board.png')
    'docs/screenshots/new-task.png' = (Join-Path $root 'docs/screenshots/new-task.png')
    'docs/screenshots/archive.png' = (Join-Path $root 'docs/screenshots/archive.png')
    'examples/repos.example.json' = (Join-Path $root 'examples/repos.example.json')
    'examples/tags.example.json' = (Join-Path $root 'examples/tags.example.json')
    'integrations/taskhub.ps1' = (Join-Path $PSScriptRoot 'taskhub.ps1')
    'integrations/taskhub.cmd' = (Join-Path $PSScriptRoot 'taskhub.cmd')
    'integrations/SKILL.md' = (Join-Path $root 'integrations\coconut-reminder\SKILL.md')
}

if ($PackageOnly) {
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) {
        throw "找不到已发布的程序，请先执行完整发布。$exe"
    }
    $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
    $exeVersion = $info.ProductVersion -replace '\+.*$', ''
    if ($info.ProductName -ne 'CoconutReminder' -or $exeVersion -ne $version) {
        throw "目标 EXE 与 CoconutReminder $version 不匹配，请先执行完整发布。"
    }
}

foreach ($source in $files.Values) {
    if ($source -ne $exe -and !(Test-Path -LiteralPath $source -PathType Leaf)) {
        throw "缺少发布文件 $source"
    }
}

if (!$PackageOnly) {
    # Only this exact build can lock the destination. Other installations must keep running.
    foreach ($process in (Get-Process -Name CoconutReminder -ErrorAction SilentlyContinue)) {
        if ($process.Path -ne $exe) { continue }
        if (!$StopRunning) { throw "请先从托盘退出 $exe，再重新发布。" }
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
