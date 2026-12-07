using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace QwenLauncher;

public partial class App : Application
{
    /// <summary>Точка трассировки smoke-режима; путь берётся из QWEN_SMOKE_TRACE.</summary>
    public static void Trace(string message)
    {
        try
        {
            var path = Environment.GetEnvironmentVariable("QWEN_SMOKE_TRACE");
            if (string.IsNullOrEmpty(path)) return;
            File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch
        {
            // трассировка не должна влиять на приложение
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Trace("app-started");

        DispatcherUnhandledException += (_, args) =>
        {
            Trace($"dispatcher-unhandled: {args.Exception}");
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Trace($"domain-unhandled: {args.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, args) => Trace($"unobserved-task: {args.Exception}");

        // --smoke: проверка создания окна и первичной диагностики без захвата рабочего стола
        // (окно создаётся за пределами экрана, отчёт пишется в файл и консоль).
        var smoke = e.Args.Any(a => a.StartsWith("--smoke", StringComparison.OrdinalIgnoreCase));
        var reportPath = e.Args
            .Select(a => a.StartsWith("--smoke-report=", StringComparison.OrdinalIgnoreCase) ? a["--smoke-report=".Length..] : null)
            .FirstOrDefault(p => !string.IsNullOrEmpty(p));

        Trace($"creating-window smoke={smoke} report={reportPath ?? "-"}");
        var window = new MainWindow(smoke) { SmokeReportPath = reportPath };
        window.Show();
        Trace("window-shown");
    }
}
