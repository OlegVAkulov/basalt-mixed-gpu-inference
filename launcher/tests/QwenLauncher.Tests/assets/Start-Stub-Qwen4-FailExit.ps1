# Имитация сбоя штатного скрипта запуска: процесс завершается с ненулевым кодом
# до готовности сервера. Launcher обязан показать полезную ошибку с кодом и выводом.
param(
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$Rest
)

Set-Content -LiteralPath (Join-Path $PSScriptRoot 'received-args.txt') -Value ($Rest -join '|') -Encoding utf8
Write-Output 'имитация сбоя: GPU не найдена'
exit 3