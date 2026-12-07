# Test stand-in for the official Qwen4 start script (cold-start scenario).
# 1) writes received arguments to received-args.txt (argument pass-through check);
# 2) stays unreachable for the first second (initialization simulation);
# 3) then serves /health with loading=true and percent=40 for two seconds;
# 4) afterwards loaded=true.
# Uses a raw TcpListener because HttpListener/HTTP.sys is unavailable in isolated environments.
param(
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$Rest
)

$ErrorActionPreference = 'Stop'
Set-Content -LiteralPath (Join-Path $PSScriptRoot 'received-args.txt') -Value ($Rest -join '|') -Encoding utf8

$port = 0
for ($i = 0; $i -lt $Rest.Count; $i++) {
    if ($Rest[$i] -eq '-Port' -and ($i + 1) -lt $Rest.Count) { $port = [int]$Rest[$i + 1] }
}

Start-Sleep -Seconds 1

$loaded = $false
$loading = $true
$percent = 40.0
$deadline = (Get-Date).AddSeconds(2)

function Get-HealthJson {
    if ((Get-Date) -ge $script:deadline) { $script:loaded = $true; $script:loading = $false; $script:percent = $null }
    if ($null -eq $script:percent) { $p = 'null' }
    else { $p = $script:percent.ToString([System.Globalization.CultureInfo]::InvariantCulture) }
    $l = $script:loaded.ToString().ToLowerInvariant()
    $g = $script:loading.ToString().ToLowerInvariant()
    $mc = 0
    if ($script:loaded) { $mc = 500000 }
    return "{""status"":""ok"",""service"":""basalt"",""model"":""qwen4-35b-a3b-nvfp4-win-500000-peer"",""loaded"":$l,""loading"":$g,""percent"":$p,""max_context"":$mc,""images"":true}"
}

function Send-JsonResponse($stream, [string]$json) {
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($json)
    $header = "HTTP/1.1 200 OK`r`nContent-Type: application/json; charset=utf-8`r`nContent-Length: $($bytes.Length)`r`nConnection: close`r`n`r`n"
    $headerBytes = [System.Text.Encoding]::ASCII.GetBytes($header)
    $stream.Write($headerBytes, 0, $headerBytes.Length)
    $stream.Write($bytes, 0, $bytes.Length)
    $stream.Flush()
}

function Send-Status($stream, [int]$code, [string]$text) {
    $bytes = [System.Text.Encoding]::ASCII.GetBytes($text)
    $header = "HTTP/1.1 $code`r`nContent-Length: $($bytes.Length)`r`nConnection: close`r`n`r`n"
    $headerBytes = [System.Text.Encoding]::ASCII.GetBytes($header)
    $stream.Write($headerBytes, 0, $headerBytes.Length)
    $stream.Write($bytes, 0, $bytes.Length)
    $stream.Flush()
}

$tcp = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $port)
$tcp.Start()

while ($true) {
    $client = $null
    try {
        $client = $tcp.AcceptTcpClient()
        $client.ReceiveTimeout = 5000
        $client.SendTimeout = 5000
        $stream = $client.GetStream()

        # Read request headers up to the blank line.
        $buf = New-Object byte[] 4096
        $ms = New-Object System.IO.MemoryStream
        $headerEnd = -1
        while ($headerEnd -lt 0 -and $ms.Length -le 65536) {
            $read = $stream.Read($buf, 0, $buf.Length)
            if ($read -le 0) { break }
            $ms.Write($buf, 0, $read)
            $all = $ms.ToArray()
            for ($i = 0; $i -le $all.Length - 4; $i++) {
                if ($all[$i] -eq 13 -and $all[$i + 1] -eq 10 -and $all[$i + 2] -eq 13 -and $all[$i + 3] -eq 10) {
                    $headerEnd = $i + 4
                    break
                }
            }
        }
        if ($headerEnd -lt 0) { continue }

        $headerText = [System.Text.Encoding]::UTF8.GetString($ms.ToArray(), 0, $headerEnd)
        $lines = $headerText.Split("`r`n")
        $parts = $lines[0].Split(' ')
        if ($parts.Length -lt 2) { continue }
        $method = $parts[0]
        $path = $parts[1]

        $contentLength = 0
        if ($lines.Length -gt 1) {
            foreach ($line in $lines[1..($lines.Length - 1)]) {
                if ($line -match '^Content-Length:\s*(\d+)$') { $contentLength = [int]$Matches[1] }
            }
        }
        if ($contentLength -gt 0) {
            $bodyBytes = New-Object byte[] $contentLength
            $received = 0
            while ($received -lt $contentLength) {
                $read = $stream.Read($bodyBytes, $received, $contentLength - $received)
                if ($read -le 0) { break }
                $received += $read
            }
        }

        if ($method -eq 'GET' -and $path -eq '/health') {
            Send-JsonResponse $stream (Get-HealthJson)
        }
        elseif ($method -eq 'POST' -and $path -eq '/v1/unload') {
            $script:loaded = $false
            Send-JsonResponse $stream '{"accepted":true}'
        }
        elseif ($method -eq 'POST' -and $path -eq '/v1/load') {
            Send-JsonResponse $stream '{"accepted":true}'
        }
        else {
            Send-Status $stream 404 'not found'
        }
    }
    catch {
        # test stand-in: ignore connection errors
    }
    finally {
        if ($client -ne $null) { $client.Close() }
    }
}
