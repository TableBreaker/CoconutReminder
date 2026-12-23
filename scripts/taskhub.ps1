<#
.SYNOPSIS
    CoconutReminder local task hub CLI (one-line wrapper for the local HTTP API).
.EXAMPLE
    .\scripts\taskhub.ps1 health
    .\scripts\taskhub.ps1 start web-app "Build frontend bundle" -Id build-1 -Progress 15 -Detail "Installing dependencies"
    .\scripts\taskhub.ps1 update build-1 -Progress 80 -Detail "Minifying assets"
    .\scripts\taskhub.ps1 suspend build-1
    .\scripts\taskhub.ps1 resume build-1
    .\scripts\taskhub.ps1 done build-1 -Detail "Build complete"
    .\scripts\taskhub.ps1 fail build-1 -Detail "Build failed"
    .\scripts\taskhub.ps1 list -State active
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [ValidateSet('start', 'update', 'suspend', 'resume', 'done', 'fail', 'cancel', 'list', 'health', 'clear-archive')]
    [string]$Command,

    [Parameter(Position = 1)]
    [string]$Arg1,

    [Parameter(Position = 2)]
    [string]$Arg2,

    [string]$Id,
    [string]$Repo,
    [string]$Name,
    [string]$Kind,
    [string]$Url,
    [string]$Status,
    [Nullable[int]]$Progress,
    [string]$Detail,
    [string]$Source = 'taskhub-cli',
    [Alias('TaskPid')]
    [Nullable[int]]$ProcessId,
    [Nullable[int]]$TtlSeconds,
    [ValidateSet('active', 'archived', 'all')]
    [string]$State = 'all',
    [int]$Port = 0,
    [switch]$Json
)

$ErrorActionPreference = 'Stop'

if ($Port -le 0) {
    if (-not [string]::IsNullOrWhiteSpace($env:COCONUT_REMINDER_PORT)) {
        $Port = [int]$env:COCONUT_REMINDER_PORT
    } elseif (-not [string]::IsNullOrWhiteSpace($env:COCONUT_PORT)) {
        $Port = [int]$env:COCONUT_PORT
    } elseif (-not [string]::IsNullOrWhiteSpace($env:REPO_BUBBLES_PORT)) {
        $Port = [int]$env:REPO_BUBBLES_PORT
    } else {
        $Port = 17890
    }
}

$BaseUrl = "http://127.0.0.1:$Port"

function Invoke-Api {
    param(
        [string]$Method,
        [string]$Path,
        [hashtable]$Body = $null
    )

    $uri = "$BaseUrl$Path"
    $headers = @{ 'Accept' = 'application/json' }

    if ($null -ne $Body) {
        $jsonBody = $Body | ConvertTo-Json -Depth 6 -Compress
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($jsonBody)
        return Invoke-RestMethod -Uri $uri -Method $Method -Headers $headers -ContentType 'application/json; charset=utf-8' -Body $bytes
    }

    return Invoke-RestMethod -Uri $uri -Method $Method -Headers $headers
}

switch ($Command) {
    'health' {
        $res = Invoke-Api -Method 'GET' -Path '/api/health'
        if ($Json) { $res | ConvertTo-Json -Depth 6 } else { $res }
    }

    'start' {
        $resolvedRepo = if (-not [string]::IsNullOrWhiteSpace($Repo)) { $Repo } else { $Arg1 }
        $resolvedName = if (-not [string]::IsNullOrWhiteSpace($Name)) { $Name } else { $Arg2 }

        if ([string]::IsNullOrWhiteSpace($resolvedRepo) -or [string]::IsNullOrWhiteSpace($resolvedName)) {
            throw "Usage: taskhub start <repo> <name> [-Id <id>] [-Status running|queued|blocked] [-Progress 0..100] [-Detail <text>]"
        }

        $payload = @{
            repo   = $resolvedRepo
            name   = $resolvedName
            source = $Source
        }
        if (-not [string]::IsNullOrWhiteSpace($Id)) { $payload.id = $Id }
        if (-not [string]::IsNullOrWhiteSpace($Kind)) { $payload.kind = $Kind }
        if ($PSBoundParameters.ContainsKey('Url')) { $payload.url = $Url }
        if (-not [string]::IsNullOrWhiteSpace($Status)) { $payload.status = $Status }
        if ($null -ne $Progress) { $payload.progress = [int]$Progress }
        if ($PSBoundParameters.ContainsKey('Detail')) { $payload.detail = $Detail }
        if ($null -ne $ProcessId) { $payload.pid = [int]$ProcessId }
        if ($null -ne $TtlSeconds) { $payload.ttlSeconds = [int]$TtlSeconds }

        $res = Invoke-Api -Method 'POST' -Path '/api/tasks' -Body $payload
        if ($Json) { $res | ConvertTo-Json -Depth 6 } else { $res }
    }

    { $_ -in 'update', 'suspend', 'resume' } {
        $resolvedId = if (-not [string]::IsNullOrWhiteSpace($Id)) { $Id } else { $Arg1 }
        if ([string]::IsNullOrWhiteSpace($resolvedId)) {
            if ($Command -ne 'update') { throw "Usage: taskhub $Command <id>" }
            throw "Usage: taskhub update <id> [-Status ...] [-Progress 0..100] [-Detail <text>] [-Name <name>]"
        }

        $payload = @{}
        if ($Command -ne 'update') { $payload.isSuspended = $Command -eq 'suspend' }
        if (-not [string]::IsNullOrWhiteSpace($Repo)) { $payload.repo = $Repo }
        if (-not [string]::IsNullOrWhiteSpace($Name)) { $payload.name = $Name }
        if (-not [string]::IsNullOrWhiteSpace($Kind)) { $payload.kind = $Kind }
        if ($PSBoundParameters.ContainsKey('Url')) { $payload.url = $Url }
        if (-not [string]::IsNullOrWhiteSpace($Status)) { $payload.status = $Status }
        if ($null -ne $Progress) { $payload.progress = [int]$Progress }
        if ($PSBoundParameters.ContainsKey('Detail')) { $payload.detail = $Detail }
        if ($PSBoundParameters.ContainsKey('Source')) { $payload.source = $Source }
        if ($null -ne $ProcessId) { $payload.pid = [int]$ProcessId }
        if ($null -ne $TtlSeconds) { $payload.ttlSeconds = [int]$TtlSeconds }

        $res = Invoke-Api -Method 'PATCH' -Path "/api/tasks/$([Uri]::EscapeDataString($resolvedId))" -Body $payload
        if ($Json) { $res | ConvertTo-Json -Depth 6 } else { $res }
    }

    'done' {
        $resolvedId = if (-not [string]::IsNullOrWhiteSpace($Id)) { $Id } else { $Arg1 }
        if ([string]::IsNullOrWhiteSpace($resolvedId)) {
            throw "Usage: taskhub done <id> [-Detail <text>]"
        }

        $payload = @{ status = 'done' }
        if ($PSBoundParameters.ContainsKey('Detail')) { $payload.detail = $Detail }
        elseif (-not [string]::IsNullOrWhiteSpace($Arg2)) { $payload.detail = $Arg2 }

        $res = Invoke-Api -Method 'POST' -Path "/api/tasks/$([Uri]::EscapeDataString($resolvedId))/complete" -Body $payload
        if ($Json) { $res | ConvertTo-Json -Depth 6 } else { $res }
    }

    'fail' {
        $resolvedId = if (-not [string]::IsNullOrWhiteSpace($Id)) { $Id } else { $Arg1 }
        if ([string]::IsNullOrWhiteSpace($resolvedId)) {
            throw "Usage: taskhub fail <id> [-Detail <text>]"
        }

        $payload = @{ status = 'failed' }
        if ($PSBoundParameters.ContainsKey('Detail')) { $payload.detail = $Detail }
        elseif (-not [string]::IsNullOrWhiteSpace($Arg2)) { $payload.detail = $Arg2 }

        $res = Invoke-Api -Method 'POST' -Path "/api/tasks/$([Uri]::EscapeDataString($resolvedId))/complete" -Body $payload
        if ($Json) { $res | ConvertTo-Json -Depth 6 } else { $res }
    }

    'cancel' {
        $resolvedId = if (-not [string]::IsNullOrWhiteSpace($Id)) { $Id } else { $Arg1 }
        if ([string]::IsNullOrWhiteSpace($resolvedId)) {
            throw "Usage: taskhub cancel <id> [-Detail <text>]"
        }

        $payload = @{ status = 'cancelled' }
        if ($PSBoundParameters.ContainsKey('Detail')) { $payload.detail = $Detail }
        elseif (-not [string]::IsNullOrWhiteSpace($Arg2)) { $payload.detail = $Arg2 }

        $res = Invoke-Api -Method 'POST' -Path "/api/tasks/$([Uri]::EscapeDataString($resolvedId))/complete" -Body $payload
        if ($Json) { $res | ConvertTo-Json -Depth 6 } else { $res }
    }

    'list' {
        $query = "state=$([Uri]::EscapeDataString($State))"
        $resolvedRepo = if (-not [string]::IsNullOrWhiteSpace($Repo)) { $Repo } else { $Arg1 }
        if (-not [string]::IsNullOrWhiteSpace($resolvedRepo)) {
            $query += "&repo=$([Uri]::EscapeDataString($resolvedRepo))"
        }
        if (-not [string]::IsNullOrWhiteSpace($Kind)) {
            $query += "&kind=$([Uri]::EscapeDataString($Kind))"
        }

        $res = Invoke-Api -Method 'GET' -Path "/api/tasks?$query"
        if ($Json) {
            $res | ConvertTo-Json -Depth 6
        } else {
            $res.tasks | Format-Table id, repo, kind, status, isSuspended, progress, name, detail -AutoSize
        }
    }

    'clear-archive' {
        $res = Invoke-Api -Method 'POST' -Path '/api/archive/clear'
        if ($Json) { $res | ConvertTo-Json -Depth 6 } else { $res }
    }
}
