using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace QwenLauncher.Core;

/// <summary>
/// Запуск штатного скрипта локального сервера отдельным процессом:
/// pwsh.exe -NoLogo -NoProfile -File &lt;launcherPath&gt; &lt;launcherArgs...&gt;.
/// Аргументы передаются списком ProcessStartInfo.ArgumentList, без сборки
/// shell-команды из строк, поэтому пути с пробелами и кириллицей обрабатываются корректно.
/// Процессы не останавливаются и не убиваются приложением.
/// </summary>
public sealed class ServerLauncher : IDisposable
{
    const int TailLines = 200;
    readonly ConcurrentQueue<string> _outputTail = new();

    [DllImport("kernel32.dll")]
    static extern uint GetOEMCP();

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern int MultiByteToWideChar(uint codePage, uint flags, byte[] multiByte, int cbMultiByte,
        char[] wideChar, int cchWideChar);

    public Process? Process { get; private set; }
    public bool Started => Process is not null;
    public bool HasExited => Process?.HasExited == true;

    public int? ExitCode
    {
        get
        {
            var p = Process;
            if (p is null || !p.HasExited) return null;
            try { return p.ExitCode; } catch { return null; }
        }
    }

    /// <summary>Последние строки вывода скрипта — для понятной ошибки при сбое запуска.</summary>
    public string OutputTail => string.Join(Environment.NewLine, _outputTail.ToArray());

    public bool TryStart(BasaltProfile profile, out string? error)
    {
        error = null;
        try
        {
            var scriptPath = Path.GetFullPath(profile.LauncherPath);
            if (!File.Exists(scriptPath))
            {
                error = $"Скрипт запуска не найден: {scriptPath}";
                return false;
            }

            var scriptDir = Path.GetDirectoryName(scriptPath);
            var psi = new ProcessStartInfo
            {
                FileName = profile.LauncherExecutable,
                WorkingDirectory = Directory.Exists(scriptDir) ? scriptDir : AppContext.BaseDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };

            psi.ArgumentList.Add("-NoLogo");
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(scriptPath);
            foreach (var arg in profile.LauncherArgs)
                psi.ArgumentList.Add(arg);

            var process = Process.Start(psi);
            if (process is null)
            {
                error = "Процесс запуска не создан.";
                return false;
            }

            // Вывод дочернего PowerShell при перенаправленных потоках пишется в OEM-кодировку
            // системы (не в UTF-8), а .NET без CodePagesEncodingProvider не умеет такие
            // кодировки: читаем сырые байты и декодируем сами (Win32 MultiByteToWideChar).
            _ = Task.Run(() => PumpStreamAsync(process.StandardOutput.BaseStream));
            _ = Task.Run(() => PumpStreamAsync(process.StandardError.BaseStream));
            Process = process;
            return true;
        }
        catch (Exception ex)
        {
            error = $"Не удалось запустить «{profile.LauncherExecutable}»: {ex.Message}";
            return false;
        }
    }

    void PushTail(string? line)
    {
        if (line is null) return;
        _outputTail.Enqueue(line);
        while (_outputTail.Count > TailLines) _outputTail.TryDequeue(out _);
    }

    /// <summary>Читает сырые байты потока до завершения процесса и складывает строки в хвост вывода.</summary>
    async Task PumpStreamAsync(Stream stream)
    {
        var buffer = new byte[8192];
        var pending = new List<byte>();
        try
        {
            while (true)
            {
                int read;
                try { read = await stream.ReadAsync(buffer.AsMemory(), CancellationToken.None).ConfigureAwait(false); }
                catch { break; }
                if (read <= 0) break;
                pending.AddRange(buffer.AsSpan(0, read).ToArray());

                int newline;
                while ((newline = pending.IndexOf((byte)'\n')) >= 0)
                {
                    var line = pending.GetRange(0, newline);
                    pending.RemoveRange(0, newline + 1);
                    PushTail(DecodeLine(line.ToArray()));
                }

                if (pending.Count > 1_048_576) pending.Clear(); // защита от потока без переводов строк
            }
        }
        finally
        {
            if (pending.Count > 0) PushTail(DecodeLine(pending.ToArray()));
        }
    }

    /// <summary>
    /// Декодирует одну строку: сначала строгий UTF-8 (современные потомки пишут UTF-8),
    /// иначе OEM-кодировка системы через Win32 — её использует PowerShell при
    /// перенаправленном выводе, и .NET без code-pages provider её не декодирует.
    /// </summary>
    static string DecodeLine(byte[] bytes)
    {
        var length = bytes.Length;
        while (length > 0 && bytes[length - 1] == (byte)'\r') length--;
        if (length == 0) return "";
        var trimmed = length == bytes.Length ? bytes : bytes.AsSpan(0, length).ToArray();

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(trimmed);
        }
        catch (DecoderFallbackException)
        {
            // байты не UTF-8 — декодируем OEM-кодировкой системы
        }

        uint codePage = GetOEMCP();
        int needed = MultiByteToWideChar(codePage, 0, trimmed, trimmed.Length, null, 0);
        if (needed <= 0) return new UTF8Encoding(false).GetString(trimmed);
        var chars = new char[needed];
        if (MultiByteToWideChar(codePage, 0, trimmed, trimmed.Length, chars, needed) <= 0)
            return new UTF8Encoding(false).GetString(trimmed);
        return new string(chars);
    }

    public void Dispose()
    {
        // Намеренно пусто: приложение не убивает процессы сервера.
    }
}
