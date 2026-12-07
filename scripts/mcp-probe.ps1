#Requires -Version 5.1
<#
.SYNOPSIS
    Minimal MCP (streamable HTTP) client for verifying Declarative.Avalonia.AgentTools.

.DESCRIPTION
    Connects to the in-process inspector endpoint, performs the initialize handshake,
    lists tools, and invokes tools. Image content returned by tools is decoded into
    -OutDir so it can be inspected visually.

    No external modules are required. Works with Windows PowerShell 5.1.

    If script execution is disabled on this machine, load it with:
        Invoke-Expression ([IO.File]::ReadAllText("scripts/mcp-probe.ps1"))

.EXAMPLE
    Invoke-Expression ([IO.File]::ReadAllText("scripts/mcp-probe.ps1"))
    New-McpSession
    Get-McpTools | Select-Object -ExpandProperty name

.EXAMPLE
    Invoke-McpTool -Name get_visual_tree -Arguments @{ maxDepth = 3 }
#>

$script:McpEndpoint = "http://127.0.0.1:5599"
$script:McpSessionId = $null
$script:McpNextId = 0
$script:McpProtocolVersion = "2025-06-18"

function Get-McpResponsePayload {
    param([string]$Content, [string]$ContentType)

    if ([string]::IsNullOrWhiteSpace($Content)) {
        return $null
    }

    if ($ContentType -and $ContentType -match "text/event-stream") {
        $payload = $null
        foreach ($line in ($Content -split "`r?`n")) {
            if ($line.StartsWith("data:")) {
                $payload = $line.Substring(5).Trim()
            }
        }

        if ([string]::IsNullOrWhiteSpace($payload)) {
            return $null
        }

        return $payload | ConvertFrom-Json
    }

    return $Content | ConvertFrom-Json
}

function Invoke-Mcp {
    param(
        [Parameter(Mandatory = $true)][string]$Method,
        $Params,
        [switch]$Notification
    )

    $body = [ordered]@{ jsonrpc = "2.0"; method = $Method }

    if ($Notification) {
        if ($null -ne $Params) { $body.params = $Params }
    }
    else {
        $script:McpNextId++
        $body.id = $script:McpNextId
        if ($null -ne $Params) { $body.params = $Params }
    }

    $json = $body | ConvertTo-Json -Depth 24 -Compress
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($json)
    $headers = @{ "Accept" = "application/json, text/event-stream" }

    if ($script:McpSessionId) {
        $headers["Mcp-Session-Id"] = $script:McpSessionId
        $headers["MCP-Protocol-Version"] = $script:McpProtocolVersion
    }

    $response = Invoke-WebRequest -Uri $script:McpEndpoint -Method Post `
        -ContentType "application/json; charset=utf-8" -Body $bytes -Headers $headers -UseBasicParsing

    $sessionHeader = $null
    try {
        $sessionHeader = $response.Headers["Mcp-Session-Id"]
    }
    catch {
        $sessionHeader = $null
    }

    if ($sessionHeader -is [System.Array]) {
        $sessionHeader = $sessionHeader[0]
    }

    if ($sessionHeader) {
        $script:McpSessionId = $sessionHeader
    }

    $contentType = $null
    try {
        $contentType = $response.Headers["Content-Type"]
    }
    catch {
        $contentType = $null
    }

    if ($contentType -is [System.Array]) {
        $contentType = $contentType[0]
    }

    $payload = Get-McpResponsePayload -Content $response.Content -ContentType $contentType

    if ($null -ne $payload -and $payload.PSObject.Properties.Name -contains "error") {
        throw ("MCP error: " + ($payload.error | ConvertTo-Json -Depth 10 -Compress))
    }

    return $payload
}

function New-McpSession {
    param([string]$Endpoint = "http://127.0.0.1:5599")

    $script:McpEndpoint = $Endpoint
    $script:McpSessionId = $null
    $script:McpNextId = 0

    $init = Invoke-Mcp -Method "initialize" -Params @{
        protocolVersion = $script:McpProtocolVersion
        capabilities    = @{}
        clientInfo      = @{ name = "anilithic-mcp-probe"; version = "1.0.0" }
    }

    Invoke-Mcp -Method "notifications/initialized" -Notification

    return $init
}

function Get-McpTools {
    $result = Invoke-Mcp -Method "tools/list"
    return $result.result.tools
}

function Invoke-McpTool {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [hashtable]$Arguments = @{},
        [string]$OutDir = "artifacts/agent-probe"
    )

    $result = Invoke-Mcp -Method "tools/call" -Params @{ name = $Name; arguments = $Arguments }

    if ($null -ne $result.result.isError -and $result.result.isError) {
        $text = ($result.result.content | Where-Object { $_.type -eq "text" } | ForEach-Object { $_.text }) -join "`n"
        throw ("Tool '$Name' returned an error:`n" + $text)
    }

    $texts = @()
    $images = @()
    $index = 0

    foreach ($item in $result.result.content) {
        if ($item.type -eq "text") {
            $texts += $item.text
        }
        elseif ($item.type -eq "image") {
            if (-not (Test-Path $OutDir)) {
                New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
            }

            $index++
            $file = Join-Path $OutDir ("{0}-{1:yyyyMMdd-HHmmss}-{2}.png" -f $Name, (Get-Date), $index)
            [System.IO.File]::WriteAllBytes($file, [Convert]::FromBase64String($item.data))
            $images += $file
        }
    }

    return [pscustomobject]@{
        Text       = ($texts -join "`n")
        ImagePaths = $images
        Raw        = $result.result
    }
}
