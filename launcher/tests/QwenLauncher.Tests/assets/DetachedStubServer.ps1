# Самоограничивающийся тестовый сервер вместо Basalt: привязывает порт с задержкой
# (имитация медленного холодного старта), показывает loading с percent=50,
# затем loaded=true и завершается сам. Файлы весов и реальные процессы не трогает.
param(
    [int]$Port
)

$ErrorActionPreference = 'Stop'
Start-Sleep -Milliseconds 1200

$tcp = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $Port)
$tcp.Start()
$stopwatch = [System.Diagnostics.Stopwatch]::StartNew()

while ($stopwatch.Elapsed.TotalSeconds -lt 8) {
    $client = $null
    try {
        $acceptTask = $tcp.AcceptTcpClientAsync()
        if (-not $acceptTask.Wait(400)) { continue }
        $client = $acceptTask.Result
        $client.ReceiveTimeout = 3000
        $client.SendTimeout = 3000
        $stream = $client.GetStream()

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
            $loaded = $stopwatch.Elapsed.TotalSeconds -ge 3.2
            $loading = -not $loaded
            if ($loaded) { $percent = 'null'; $mc = 500000 } else { $percent = '50.0'; $mc = 0 }
            $l = $loaded.ToString().ToLowerInvariant()
            $g = $loading.ToString().ToLowerInvariant()
            $json = "{""status"":""ok"",""service"":""basalt"",""model"":""qwen4-35b-a3b-nvfp4-win-500000-peer"",""loaded"":$l,""loading"":$g,""percent"":$percent,""max_context"":$mc,""images"":true}"
            $bytes = [System.Text.Encoding]::UTF8.GetBytes($json)
            $header = "HTTP/1.1 200 OK`r`nContent-Type: application/json; charset=utf-8`r`nContent-Length: $($bytes.Length)`r`nConnection: close`r`n`r`n"
            $headerBytes = [System.Text.Encoding]::ASCII.GetBytes($header)
            $stream.Write($headerBytes, 0, $headerBytes.Length)
            $stream.Write($bytes, 0, $bytes.Length)
            $stream.Flush()
        }
        elseif ($method -eq 'POST' -and ($path -eq '/v1/load' -or $path -eq '/v1/unload')) {
            $bytes = [System.Text.Encoding]::UTF8.GetBytes('{"accepted":true}')
            $header = "HTTP/1.1 200 OK`r`nContent-Length: $($bytes.Length)`r`nConnection: close`r`n`r`n"
            $headerBytes = [System.Text.Encoding]::ASCII.GetBytes($header)
            $stream.Write($headerBytes, 0, $headerBytes.Length)
            $stream.Write($bytes, 0, $bytes.Length)
            $stream.Flush()
        }
        else {
            $bytes = [System.Text.Encoding]::ASCII.GetBytes('not found')
            $header = "HTTP/1.1 404 Not Found`r`nContent-Length: $($bytes.Length)`r`nConnection: close`r`n`r`n"
            $headerBytes = [System.Text.Encoding]::ASCII.GetBytes($header)
            $stream.Write($headerBytes, 0, $headerBytes.Length)
            $stream.Write($bytes, 0, $bytes.Length)
            $stream.Flush()
        }
    }
    catch {
        # тестовый сервер: ошибки соединения игнорируем
    }
    finally {
        if ($client -ne $null) { $client.Close() }
    }
}

$tcp.Stop()
exit 0