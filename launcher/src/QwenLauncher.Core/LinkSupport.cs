using System.Diagnostics;

namespace QwenLauncher.Core;

/// <summary>Результат операции со ссылкой: успех либо конкретная причина отказа.</summary>
public sealed record LinkOperationResult(bool Succeeded, string? Error)
{
    public static LinkOperationResult Ok() => new(true, null);
    public static LinkOperationResult Fail(string error) => new(false, error);
}

/// <summary>Итог проверки того, что запуск браузера действительно привёл к работе обработчика.</summary>
public enum LaunchVerification
{
    /// <summary>Проверка невозможна (нет доступа к процессам) — доверяем результату оболочки.</summary>
    NotVerified,
    /// <summary>Оболочка не запустила ни одного процесса обработчика.</summary>
    NoHandlerProcess,
    /// <summary>Процесс обработчика завершился с ненулевым кодом (аварийный сбой при приёме адреса).</summary>
    HandlerExitedWithError,
    /// <summary>Процесс обработчика завершился с кодом 0 (передача адреса работающему экземпляру).</summary>
    HandlerExitedZero,
    /// <summary>Процесс обработчика продолжает работать (запущен новый экземпляр браузера).</summary>
    HandlerStillRunning,
}

/// <summary>
/// Ссылки окна обновлений: открытие в браузере Windows по умолчанию
/// (UseShellExecute) с проверкой, что обработчик действительно запустился и не
/// аварийно завершился. ShellExecute возвращает успех даже когда обработчик
/// браузера падает при приёме адреса, поэтому одного результата оболочки
/// недостаточно: если проверка не подтвердила запуск, возвращается конкретная
/// причина, и интерфейсу показывается кнопка «Скопировать ссылку». Системные
/// ассоциации браузера не изменяются. Зависимости (открыватель, буфер обмена,
/// источник реестра, проверщик процессов) внедряются для тестов.
/// </summary>
public sealed class UpdateLinkHandler
{
    const string UserChoiceKey = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice";

    readonly Func<Uri, LinkOperationResult>? _opener;
    readonly Action<string>? _clipboardSetter;
    readonly Func<string, string?>? _regQuery;
    readonly Func<string, Task<LaunchVerification>>? _verifier;

    public UpdateLinkHandler(
        Func<Uri, LinkOperationResult>? opener = null,
        Action<string>? clipboardSetter = null,
        Func<string, string?>? regQuery = null,
        Func<string, Task<LaunchVerification>>? verifier = null)
    {
        _opener = opener;
        _clipboardSetter = clipboardSetter;
        _regQuery = regQuery;
        _verifier = verifier;
    }

    /// <summary>Открывает ссылку в браузере Windows по умолчанию (UseShellExecute).</summary>
    public LinkOperationResult Open(string? url)
    {
        if (!TryValidate(url, out var uri, out var error)) return LinkOperationResult.Fail(error!);

        var opener = _opener ?? OpenWithShell;
        try
        {
            return opener(uri);
        }
        catch (Exception ex)
        {
            return LinkOperationResult.Fail($"Windows не открыла ссылку: {ex.Message}");
        }
    }

    /// <summary>
    /// Открывает ссылку в браузере по умолчанию и проверяет запуск обработчика:
    /// новый процесс обработчика должен появиться и не должен аварийно завершиться.
    /// При неуспехе возвращается конкретная причина с именем обработчика.
    /// </summary>
    public async Task<LinkOperationResult> OpenWithVerificationAsync(string? url)
    {
        var opened = Open(url);
        if (!opened.Succeeded) return opened;

        var handlerExe = TryResolveDefaultHandlerExe(out _);
        if (handlerExe is null)
        {
            // Обработчик по умолчанию определить не удалось — доверяем оболочке.
            return LinkOperationResult.Ok();
        }

        var verify = _verifier ?? VerifyHandlerProcessAsync;
        var outcome = await verify(handlerExe).ConfigureAwait(false);
        return outcome switch
        {
            LaunchVerification.HandlerExitedZero or LaunchVerification.HandlerStillRunning
                or LaunchVerification.NotVerified => LinkOperationResult.Ok(),
            LaunchVerification.NoHandlerProcess => LinkOperationResult.Fail(
                $"Windows не открыла ссылку: оболочка не запустила обработчик браузера по умолчанию " +
                $"({Path.GetFileName(handlerExe)}). Скопируйте ссылку или проверьте браузер по умолчанию."),
            LaunchVerification.HandlerExitedWithError => LinkOperationResult.Fail(
                $"Windows не открыла ссылку: обработчик браузера по умолчанию ({Path.GetFileName(handlerExe)}) " +
                "запустился, но аварийно завершился при приёме адреса. Скопируйте ссылку или проверьте браузер по умолчанию."),
            _ => LinkOperationResult.Ok(),
        };
    }

    /// <summary>Копирует фактический адрес ссылки в буфер обмена.</summary>
    public LinkOperationResult Copy(string? url)
    {
        if (!TryValidate(url, out var uri, out var error)) return LinkOperationResult.Fail(error!);

        if (_clipboardSetter is null)
            return LinkOperationResult.Fail("Буфер обмена недоступен в этом окружении — адрес не скопирован.");

        try
        {
            _clipboardSetter(uri.ToString());
            return LinkOperationResult.Ok();
        }
        catch (Exception ex)
        {
            return LinkOperationResult.Fail($"Не удалось скопировать ссылку: {ex.Message}");
        }
    }

    /// <summary>
    /// Определяет исполняемый файл браузера по умолчанию: UserChoice для https →
    /// ProgId → команда открытия; при отсутствии — команда протокола HKCR\https.
    /// Возвращает путь к exe или null, если определить не удалось либо путь не существует.
    /// </summary>
    public string? TryResolveDefaultHandlerExe(out string? error)
    {
        error = null;
        try
        {
            var query = _regQuery ?? RunRegQuery;
            var progIdText = query($@"query ""HKCU\{UserChoiceKey}"" /v ProgId");
            var command = progIdText is null
                ? null
                : ExtractRegValue(progIdText, "ProgId");
            command = command is null
                ? null
                : ExtractRegValue(query($@"query ""HKCR\{command}\shell\open\command"" /ve"), null);
            command ??= ExtractRegValue(query(@"query ""HKCR\https\shell\open\command"" /ve"), null);
            if (command is null) return null;

            var exe = ExtractExecutable(command);
            if (exe is null || !File.Exists(exe))
            {
                error = exe is null ? null : $"путь обработчика по умолчанию не существует: {exe}";
                return null;
            }
            return exe;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>Достаёт значение из вывода reg query (строка с данным именем или первое значение).</summary>
    static string? ExtractRegValue(string? regOutput, string? valueName)
    {
        if (string.IsNullOrWhiteSpace(regOutput)) return null;
        foreach (var raw in regOutput.Split('\n'))
        {
            var tokens = raw.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 3) continue;
            var typeIndex = -1;
            for (var i = 0; i < tokens.Length; i++)
            {
                if (tokens[i] is "REG_SZ" or "REG_EXPAND_SZ") { typeIndex = i; break; }
            }
            if (typeIndex < 1 || typeIndex + 1 >= tokens.Length) continue;
            if (valueName is not null &&
                !string.Equals(tokens[0], valueName, StringComparison.OrdinalIgnoreCase)) continue;

            // Значение может содержать пробелы — берём остаток строки после имени типа.
            var typeStart = raw.IndexOf(tokens[typeIndex], StringComparison.Ordinal) + tokens[typeIndex].Length;
            var value = raw[typeStart..].Trim();
            return value.Length > 0 ? value : null;
        }
        return null;
    }

    static string? ExtractExecutable(string commandLine)
    {
        var text = commandLine.Trim();
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            if (end > 1) return text[1..end];
        }
        var space = text.IndexOf(' ');
        return space > 0 ? text[..space] : text.Length > 0 ? text : null;
    }

    static string? RunRegQuery(string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo("reg.exe", arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var process = Process.Start(psi);
            if (process is null) return null;
            var stdout = process.StandardOutput.ReadToEnd();
            process.WaitForExit(5000);
            return process.ExitCode == 0 ? stdout : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Проверка по процессам: новый процесс обработчика должен появиться и не упасть.</summary>
    async Task<LaunchVerification> VerifyHandlerProcessAsync(string handlerExe)
    {
        string handlerName;
        try { handlerName = Path.GetFileNameWithoutExtension(handlerExe); }
        catch { return LaunchVerification.NotVerified; }
        if (handlerName.Length == 0) return LaunchVerification.NotVerified;

        HashSet<int> before;
        try
        {
            before = Process.GetProcesses()
                .Where(p => SafeName(p) == handlerName)
                .Select(p => p.Id)
                .ToHashSet();
        }
        catch { return LaunchVerification.NotVerified; }

        // Оболочка запускает обработчик асинхронно: ждём появления нового процесса (до 3 с).
        var newPid = -1;
        for (var waited = 0; waited < 3000 && newPid < 0; waited += 100)
        {
            await Task.Delay(100).ConfigureAwait(false);
            try
            {
                newPid = Process.GetProcesses()
                    .Where(p => SafeName(p) == handlerName && !before.Contains(p.Id))
                    .Select(p => p.Id)
                    .DefaultIfEmpty(-1)
                    .First();
            }
            catch { return LaunchVerification.NotVerified; }
        }
        if (newPid < 0) return LaunchVerification.NoHandlerProcess;

        // Ждём завершения процесса-обработчика (до 6 с): передача адреса или старт экземпляра.
        for (var waited = 0; waited < 6000; waited += 150)
        {
            await Task.Delay(150).ConfigureAwait(false);
            try
            {
                using var process = Process.GetProcessById(newPid);
                if (process.HasExited)
                {
                    return process.ExitCode == 0
                        ? LaunchVerification.HandlerExitedZero
                        : LaunchVerification.HandlerExitedWithError;
                }
            }
            catch (ArgumentException)
            {
                // Процесс исчез между проверками — считаем штатным завершением передачи.
                return LaunchVerification.HandlerExitedZero;
            }
            catch { return LaunchVerification.NotVerified; }
        }
        return LaunchVerification.HandlerStillRunning;
    }

    static string SafeName(Process process)
    {
        try { return process.ProcessName; }
        catch { return ""; }
    }

    static bool TryValidate(string? url, out Uri? uri, out string? error)
    {
        uri = null;
        error = null;
        if (string.IsNullOrWhiteSpace(url))
        {
            error = "Адрес ссылки не задан.";
            return false;
        }
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            error = $"Ссылка не является HTTP(S)-адресом: {url}";
            return false;
        }
        uri = parsed;
        return true;
    }

    /// <summary>Открытие по умолчанию: оболочка Windows выбирает браузер по системным ассоциациям.</summary>
    static LinkOperationResult OpenWithShell(Uri uri)
    {
        Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
        return LinkOperationResult.Ok();
    }
}