<#
.SYNOPSIS
    从 GitHub Releases 下载并就地更新 CoconutReminder 到固定目录（默认 publish\current），避免版本号路径变化影响开机自启动和快捷方式。
.EXAMPLE
    .\scripts\update-release.ps1
    .\scripts\update-release.ps1 -CheckOnly
    .\scripts\update-release.ps1 -Tag v1.1.1
    .\scripts\update-release.ps1 -StartInTray
    .\scripts\update-release.ps1 -InstallDir "$env:LOCALAPPDATA\Programs\CoconutReminder"
#>
[CmdletBinding()]
param(
    [string]$Tag,
    [string]$Repo,
    [string]$InstallDir,
    [switch]$CheckOnly,
    [switch]$Force,
    [switch]$NoStart,
    [switch]$StartInTray,
    [switch]$Restart
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$publishDir = Join-Path $root 'publish'
if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = Join-Path $publishDir 'current'
} else {
    $InstallDir = [System.IO.Path]::GetFullPath($InstallDir)
}
$installExe = Join-Path $InstallDir 'CoconutReminder.exe'

function Resolve-GitHubRepo {
    param([string]$ExplicitRepo)

    if (-not [string]::IsNullOrWhiteSpace($ExplicitRepo)) {
        return $ExplicitRepo.Trim().Trim('/')
    }

    try {
        $remote = (& git -C $root remote get-url origin 2>$null)
        if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($remote)) {
            $remote = $remote.Trim()
            if ($remote -match 'github\.com[:/](?<owner>[^/]+)/(?<name>[^/]+?)(?:\.git)?$') {
                return "$($Matches.owner)/$($Matches.name)"
            }
        }
    } catch {
        # Fallback below
    }

    return 'TableBreaker/CoconutReminder'
}

function Get-LatestReleaseTag {
    param([string]$RepoSlug)

    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.AllowAutoRedirect = $false
    $client = New-Object System.Net.Http.HttpClient($handler)
    $client.Timeout = [TimeSpan]::FromSeconds(20)
    $client.DefaultRequestHeaders.UserAgent.ParseAdd('CoconutReminder-Updater/1.0')

    try {
        $uri = "https://github.com/$RepoSlug/releases/latest"
        $resp = $client.GetAsync($uri).GetAwaiter().GetResult()
        $statusCode = [int]$resp.StatusCode
        $location = $null
        if ($resp.Headers.Location) {
            $location = $resp.Headers.Location.ToString()
        }
        $resp.Dispose()

        if (-not [string]::IsNullOrWhiteSpace($location) -and $location -match '/releases/tag/(?<tag>[^/?#]+)') {
            return $Matches.tag
        }

        throw "无法从 $uri 解析最新 Release 标签（HTTP $statusCode）。"
    } finally {
        $client.Dispose()
        $handler.Dispose()
    }
}

function Get-ReleaseAssetUrl {
    param(
        [string]$RepoSlug,
        [string]$ReleaseTag
    )

    $fallbackName = "CoconutReminder-$ReleaseTag-win-x64.zip"
    $fallbackUrl = "https://github.com/$RepoSlug/releases/download/$ReleaseTag/$fallbackName"

    try {
        $pageUrl = "https://github.com/$RepoSlug/releases/expanded_assets/$ReleaseTag"
        $resp = Invoke-WebRequest -Uri $pageUrl -Headers @{ 'User-Agent' = 'Mozilla/5.0' } -TimeoutSec 20 -UseBasicParsing
        $escapedRepo = [regex]::Escape($RepoSlug)
        $pattern = "href=""(/$escapedRepo/releases/download/[^""]+-win-x64\.zip)"""
        $match = [regex]::Match($resp.Content, $pattern, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
        if ($match.Success) {
            $relPath = $match.Groups[1].Value
            $fileName = Split-Path -Leaf $relPath
            return [PSCustomObject]@{
                FileName = $fileName
                Url      = "https://github.com$relPath"
            }
        }
    } catch {
        # Fallback to standard asset name
    }

    return [PSCustomObject]@{
        FileName = $fallbackName
        Url      = $fallbackUrl
    }
}

function Test-ReleaseZip {
    param([string]$ZipFile)

    if (-not (Test-Path -LiteralPath $ZipFile -PathType Leaf)) {
        return $false
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    try {
        $zip = [System.IO.Compression.ZipFile]::OpenRead($ZipFile)
        try {
            $hasExe = $zip.Entries | Where-Object { $_.FullName -match '(^|/)CoconutReminder\.exe$' } | Select-Object -First 1
            return ($null -ne $hasExe)
        } finally {
            $zip.Dispose()
        }
    } catch {
        return $false
    }
}

function Get-InstalledVersion {
    param([string]$ExePath)

    if (-not (Test-Path -LiteralPath $ExePath -PathType Leaf)) {
        return $null
    }

    $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($ExePath)
    if ([string]::IsNullOrWhiteSpace($info.ProductVersion)) {
        return $null
    }
    return ($info.ProductVersion -replace '\+.*$', '').Trim()
}

function Sync-AutoStartRegistry {
    param([string]$ExePath)

    $runKeyPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    $valueName = 'CoconutReminder'

    $props = Get-ItemProperty -Path $runKeyPath -Name $valueName -ErrorAction SilentlyContinue
    if ($null -eq $props) {
        return [PSCustomObject]@{ Status = 'NotEnabled'; Value = $null }
    }

    $currentValue = [string]$props.$valueName
    if ([string]::IsNullOrWhiteSpace($currentValue)) {
        return [PSCustomObject]@{ Status = 'NotEnabled'; Value = $null }
    }

    $pattern = '^(?:"(?<exe>[^"]+)"|(?<exe>[^\s"]+))\s+--autostart(?<port>\s+--port(?:=|\s+)[0-9]{1,5})?$'
    $match = [regex]::Match($currentValue.Trim(), $pattern, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    if (-not $match.Success -or ([System.IO.Path]::GetFileName($match.Groups['exe'].Value) -ine 'CoconutReminder.exe')) {
        return [PSCustomObject]@{ Status = 'SkippedUnmanaged'; Value = $currentValue }
    }

    $portSuffix = $match.Groups['port'].Value
    $desired = "`"$([System.IO.Path]::GetFullPath($ExePath))`" --autostart$portSuffix"
    if ($currentValue -ieq $desired) {
        return [PSCustomObject]@{ Status = 'Unchanged'; Value = $desired }
    }

    Set-ItemProperty -Path $runKeyPath -Name $valueName -Value $desired
    return [PSCustomObject]@{ Status = 'Updated'; Value = $desired }
}

function Stop-RunningInstances {
    $procs = @(Get-Process -Name 'CoconutReminder' -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) {
        return 0
    }

    foreach ($proc in $procs) {
        Write-Host "正在停止运行中的实例 (PID $($proc.Id))..."
        Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
        try {
            $proc.WaitForExit(5000) | Out-Null
        } catch {
            # Process may have already exited
        }
    }

    Start-Sleep -Milliseconds 400
    return $procs.Count
}

$repoSlug = Resolve-GitHubRepo -ExplicitRepo $Repo
if ([string]::IsNullOrWhiteSpace($Tag)) {
    $targetTag = Get-LatestReleaseTag -RepoSlug $repoSlug
} else {
    $targetTag = $Tag.Trim()
    if (-not $targetTag.StartsWith('v', [System.StringComparison]::OrdinalIgnoreCase)) {
        $targetTag = "v$targetTag"
    }
}
$targetVersion = $targetTag -replace '^[vV]', ''

$installedVersion = Get-InstalledVersion -ExePath $installExe
$isReparsePoint = $false
if (Test-Path -LiteralPath $InstallDir) {
    $dirItem = Get-Item -LiteralPath $InstallDir -Force
    $isReparsePoint = [bool]($dirItem.Attributes -band [System.IO.FileAttributes]::ReparsePoint)
}

Write-Host "仓库：$repoSlug"
Write-Host "安装目录：$InstallDir"
Write-Host "当前版本：$(if ($installedVersion) { "v$installedVersion" } else { '（未安装）' })"
Write-Host "目标 Release：$targetTag"

$isSameVersion = ($installedVersion -and ($installedVersion -ieq $targetVersion) -and (-not $isReparsePoint))
if ($CheckOnly) {
    Write-Host "状态：$(if ($isSameVersion) { '已是目标版本' } else { '可更新' })"
    return
}

$parentDir = Split-Path -Parent $InstallDir
[System.IO.Directory]::CreateDirectory($parentDir) | Out-Null
[System.IO.Directory]::CreateDirectory($publishDir) | Out-Null

$needInstall = $Force -or (-not $isSameVersion)

if ($needInstall) {
    $asset = Get-ReleaseAssetUrl -RepoSlug $repoSlug -ReleaseTag $targetTag
    $zipPath = Join-Path $publishDir $asset.FileName
    $tmpZip = Join-Path $publishDir ("$($asset.FileName)." + [guid]::NewGuid().ToString('N') + '.tmp')
    $tmpExtract = Join-Path $parentDir (".extract-" + [guid]::NewGuid().ToString('N'))
    $backupDir = Join-Path $parentDir (".backup-" + [guid]::NewGuid().ToString('N'))

    try {
        if ($Force -or (-not (Test-ReleaseZip -ZipFile $zipPath))) {
            Write-Host "正在下载 $($asset.Url) ..."
            if (Get-Command curl.exe -ErrorAction SilentlyContinue) {
                & curl.exe -fL --retry 3 -o $tmpZip $asset.Url
                if ($LASTEXITCODE -ne 0) {
                    throw "curl 下载失败（退出码 $LASTEXITCODE）。"
                }
            } else {
                Invoke-WebRequest -Uri $asset.Url -OutFile $tmpZip -TimeoutSec 120 -UseBasicParsing
            }

            if (-not (Test-ReleaseZip -ZipFile $tmpZip)) {
                throw "下载的压缩包无效或未包含 CoconutReminder.exe。"
            }

            Move-Item -LiteralPath $tmpZip -Destination $zipPath -Force
        } else {
            Write-Host "复用本地压缩包：$zipPath"
        }

        [System.IO.Directory]::CreateDirectory($tmpExtract) | Out-Null
        Expand-Archive -LiteralPath $zipPath -DestinationPath $tmpExtract -Force

        $expectedSubDir = Join-Path $tmpExtract "CoconutReminder-$targetTag-win-x64"
        if (Test-Path -LiteralPath (Join-Path $expectedSubDir 'CoconutReminder.exe') -PathType Leaf) {
            $sourceDir = $expectedSubDir
        } elseif (Test-Path -LiteralPath (Join-Path $tmpExtract 'CoconutReminder.exe') -PathType Leaf) {
            $sourceDir = $tmpExtract
        } else {
            $foundExe = Get-ChildItem -LiteralPath $tmpExtract -Filter 'CoconutReminder.exe' -Recurse -File | Select-Object -First 1
            if (-not $foundExe) {
                throw "解压后未找到 CoconutReminder.exe。"
            }
            $sourceDir = $foundExe.DirectoryName
        }

        Stop-RunningInstances | Out-Null

        $movedOldToBackup = $false
        if (Test-Path -LiteralPath $InstallDir) {
            $existingItem = Get-Item -LiteralPath $InstallDir -Force
            if ($existingItem.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
                [System.IO.Directory]::Delete($InstallDir, $false)
            } else {
                Move-Item -LiteralPath $InstallDir -Destination $backupDir
                $movedOldToBackup = $true
            }
        }

        try {
            Move-Item -LiteralPath $sourceDir -Destination $InstallDir
        } catch {
            if ($movedOldToBackup -and (Test-Path -LiteralPath $backupDir) -and (-not (Test-Path -LiteralPath $InstallDir))) {
                Move-Item -LiteralPath $backupDir -Destination $InstallDir -ErrorAction SilentlyContinue
            }
            throw
        }

        if ($movedOldToBackup -and (Test-Path -LiteralPath $backupDir)) {
            Remove-Item -LiteralPath $backupDir -Recurse -Force -ErrorAction SilentlyContinue
        }

        Write-Host "已更新到：$InstallDir"
    } finally {
        if (Test-Path -LiteralPath $tmpZip) { Remove-Item -LiteralPath $tmpZip -Force -ErrorAction SilentlyContinue }
        if (Test-Path -LiteralPath $tmpExtract) { Remove-Item -LiteralPath $tmpExtract -Recurse -Force -ErrorAction SilentlyContinue }
    }
} else {
    Write-Host "已是目标版本 v$installedVersion，跳过更新（如需重装请加 -Force）。"
    if ($Restart) {
        Stop-RunningInstances | Out-Null
    }
}

$regResult = Sync-AutoStartRegistry -ExePath $installExe
switch ($regResult.Status) {
    'Updated'          { Write-Host "已更新开机自启动注册表：$($regResult.Value)" }
    'Unchanged'        { Write-Host "开机自启动注册表已是固定路径：$($regResult.Value)" }
    'NotEnabled'       { Write-Host "开机自启动未开启，保持关闭。" }
    'SkippedUnmanaged' { Write-Warning "检测到非标准 CoconutReminder 自启动项，已跳过修改：$($regResult.Value)" }
}

$stillRunning = @(Get-Process -Name 'CoconutReminder' -ErrorAction SilentlyContinue)
if (-not $NoStart) {
    if ($stillRunning.Count -eq 0) {
        if ($StartInTray) {
            Start-Process -FilePath $installExe -ArgumentList '--autostart' | Out-Null
        } else {
            Start-Process -FilePath $installExe | Out-Null
        }
        Write-Host "已启动：$installExe$(if ($StartInTray) { ' --autostart' } else { '' })"
    } else {
        $runningPath = ($stillRunning | Select-Object -First 1).Path
        Write-Host "当前实例已在运行中：$runningPath"
    }
}

$finalVersion = Get-InstalledVersion -ExePath $installExe
Write-Host "完成：CoconutReminder v$finalVersion ($installExe)"
