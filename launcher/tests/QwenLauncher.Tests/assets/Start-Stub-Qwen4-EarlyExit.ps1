# Имитация штатного Start-Qwen4.ps1: Basalt запускается отдельным процессом,
# а сам скрипт завершается с кодом 0 до первого HTTP-ответа сервера.
# Launcher в этом случае обязан продолжить ожидание /health до таймаута.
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

$serverScript = Join-Path $PSScriptRoot 'DetachedStubServer.ps1'
Start-Process -FilePath 'pwsh.exe' -ArgumentList @('-NoLogo', '-NoProfile', '-File', ('"' + $serverScript + '"'), '-Port', "$port") -WindowStyle Hidden

# Скрипт завершается успешно, сервер ещё не отвечает — ключевой сценарий доработки.
Set-Content -LiteralPath (Join-Path $PSScriptRoot 'script-exited.txt') -Value 'exit-0' -Encoding utf8
exit 0