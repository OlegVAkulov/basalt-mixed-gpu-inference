using System.Net;
using System.Net.Sockets;
using System.Text;
using QwenLauncher.Core;

namespace QwenLauncher.Tests;

static class Program
{
    const string ModelAlias = "qwen4-35b-a3b-nvfp4-win-500000-peer";

    static readonly QwenControllerOptions Fast = new()
    {
        RefreshInterval = TimeSpan.FromMilliseconds(200),
        PollInterval = TimeSpan.FromMilliseconds(120),
        HealthTimeout = TimeSpan.FromSeconds(1),
        ColdStartTimeout = TimeSpan.FromSeconds(30),
        LoadTimeout = TimeSpan.FromSeconds(20),
        UnloadTimeout = TimeSpan.FromSeconds(6),
    };

    static async Task<int> Main(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }

        if (args.Contains("--live", StringComparer.OrdinalIgnoreCase))
            return await LiveCheckAsync();

        // Реальная проверка запуска ссылки по умолчанию (диагностика машины):
        // разбор обработчика из реестра + запуск с проверкой процесса обработчика.
        var verifyIndex = Array.FindIndex(args, a => a.Equals("--verify-link", StringComparison.OrdinalIgnoreCase));
        if (verifyIndex >= 0)
        {
            var url = verifyIndex + 1 < args.Length ? args[verifyIndex + 1]
                : "https://github.com/jesdga95/basalt/releases/tag/v0.7.1";
            var handler = new UpdateLinkHandler();
            var exe = handler.TryResolveDefaultHandlerExe(out var resolveError);
            Console.WriteLine($"обработчик по умолчанию: {exe ?? "не определён"}{ (resolveError is null ? "" : $" ({resolveError})") }");
            var result = await handler.OpenWithVerificationAsync(url);
            Console.WriteLine(result.Succeeded
                ? $"РЕЗУЛЬТАТ: ссылка открыта (проверка подтвердила запуск обработчика): {url}"
                : $"РЕЗУЛЬТАТ: отказ — {result.Error}");
            return result.Succeeded ? 0 : 1;
        }

        return await RunScenariosAsync(args.Contains("--local-installation", StringComparer.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------ сценарии

    static async Task<int> RunScenariosAsync(bool localInstallation)
    {
        var scenarios = new (string Name, Func<Task> Run)[]
        {
            ("Модель уже загружена — готовность сразу", ScenarioAlreadyReady),
            ("Загрузка с работающего сервера, точный JSON и прогресс", ScenarioLoadFlow),
            ("Штатная выгрузка с подтверждением loaded=false", ScenarioUnloadFlow),
            ("Отказ остановки HTTP 409 — модель остаётся загруженной", ScenarioUnload409),
            ("Несовпадение сервиса на порту", ScenarioWrongService),
            ("Несовпадение модели на порту", ScenarioWrongModel),
            ("Невалидный ответ /health — несовместимый сервис", ScenarioInvalidPayload),
            ("HTTP 503 на /health — несовместимый сервис", ScenarioHttpError),
            ("Порт занят не-HTTP сервисом — скрипт не запускается", ScenarioPortBusyNoServer),
            ("Холодный запуск скрипта (пробелы и кириллица в пути)", ScenarioColdStart),
            ("Повторные клики — выполняется одна операция", ScenarioRepeatedClicks),
            ("Загрузка без percent и с max_context=0", ScenarioLoadingNoPercent),
            ("Внешняя загрузка/выгрузка модели отражается в состоянии", ScenarioExternalChange),
            ("Остановка при недоступном сервере", ScenarioStopWhenServerDown),
            ("Повреждённый файл настроек — понятная ошибка", ScenarioBrokenConfig),
            ("Реальный профиль из рабочей папки соответствует контракту", ScenarioRealProfileContract),
            ("Прогресс и готовность до окончания POST /v1/load (параллельно)", ScenarioParallelProgressBeforeLoadResponse),
            ("Холодный запуск: скрипт завершился с кодом 0 до готовности", ScenarioColdStartScriptExitZero),
            ("Холодный запуск: ненулевой код скрипта — полезная ошибка", ScenarioColdStartScriptFailExit),
            ("Таймаут загрузки — понятная ошибка", ScenarioLoadTimeout),
            ("Обновления: новый стабильный релиз Basalt и локальная сборка", ScenarioUpdatesBasaltRelease),
            ("Обновления: новый SHA-256 NVFP4-пака", ScenarioUpdatesPackNewSha),
            ("Обновления: изменение только карточки пака — без повторного скачивания", ScenarioUpdatesPackCardOnly),
            ("Обновления: исходная модель — изменилась карточка, веса те же", ScenarioUpdatesSourceModelCardOnly),
            ("Обновления: исходная модель — изменились веса", ScenarioUpdatesSourceModelWeights),
            ("Обновления: сеть недоступна и лимит API — понятный отказ", ScenarioUpdatesNetworkFailure),
            ("Автообновление: успешное применение без роста скорости", AutoUpdateScenarios.ScenarioAutoUpdateSuccessNoSpeedGain),
            ("Автообновление: занятая модель — ожидание и повтор в простое", AutoUpdateScenarios.ScenarioAutoUpdateBusyProfileWaitAndResume),
            ("Автообновление: занят тестовый порт — ожидание освобождения", AutoUpdateScenarios.ScenarioAutoUpdateTestPortBusy),
            ("Автообновление: один релиз обрабатывается один раз и по явному повтору", AutoUpdateScenarios.ScenarioAutoUpdateSameReleaseOnce),
            ("Автообновление: известный дефект — не регрессия", AutoUpdateScenarios.ScenarioAutoUpdateKnownDefect),
            ("Автообновление: новая регрессия — ручная активация", AutoUpdateScenarios.ScenarioAutoUpdateNewRegression),
            ("Автообновление: конфликт патчей — блокирующий этап", AutoUpdateScenarios.ScenarioAutoUpdatePatchConflict),
            ("Автообновление: ошибка SHA-256 — блокировка", AutoUpdateScenarios.ScenarioAutoUpdateChecksumMismatch),
            ("Автообновление: отмена операции", AutoUpdateScenarios.ScenarioAutoUpdateCancel),
            ("Автообновление: отмена во время применения", AutoUpdateScenarios.ScenarioAutoUpdateCancelDuringApply),
            ("Перезапуск: восстановление прерванной операции", AutoUpdateScenarios.ScenarioAutoUpdateRestartRecovery),
            ("Применение: ошибка запуска кандидата — откат", AutoUpdateScenarios.ScenarioAutoUpdateStartFailureRollback),
            ("Применение: несовпадение контракта — откат", AutoUpdateScenarios.ScenarioAutoUpdateContractMismatchRollback),
            ("Откат: ручная команда «Откатить»", AutoUpdateScenarios.ScenarioManualRollback),
            ("Холодный старт через обновлённый профиль", AutoUpdateScenarios.ScenarioColdStartUpdatedProfile),
            ("Переключение между двумя тестовыми версиями", AutoUpdateScenarios.ScenarioSwitchBetweenTwoVersions),
            ("Обновления: версия из манифеста запущенного бинарника", AutoUpdateScenarios.ScenarioVersionFromManifest),
            ("Автообновление: сценарий не настроен — понятная блокировка", AutoUpdateScenarios.ScenarioAutoUpdateScenarioUnavailable),
            ("Автообновление: состояние и журнал хранятся локально", AutoUpdateScenarios.ScenarioStateAndJournalPersisted),
            ("Кнопка «Обновить Basalt»: активная база совпадает с релизом — «Basalt актуален»", AutoUpdateScenarios.ScenarioUpdateButtonUpToDate),
            ("Кнопка «Обновить Basalt»: обновление недоступно — конкретная причина", AutoUpdateScenarios.ScenarioUpdateButtonUnavailableReason),
            ("Кнопка «Обновить Basalt»: кандидат без обязательных флагов заблокирован", AutoUpdateScenarios.ScenarioUpdateButtonMissingPeerFlags),
            ("Флаги --resident-experts/--peer-exclusive в манифесте и аргументах переключения", AutoUpdateScenarios.ScenarioPeerExclusiveFlags),
            ("Автообновление: сценарий сравнения недоступен — применение блокируется", AutoUpdateScenarios.ScenarioComparisonScenarioUnavailableBlocks),
            ("Ссылки: открытие в браузере по умолчанию и причина отказа", ScenarioLinkOpenDefaultBrowser),
            ("Ссылки: копирование фактического адреса в буфер обмена", ScenarioLinkCopy),
            ("Ссылки: проверка запуска обработчика и разбор ассоциации по умолчанию", ScenarioLinkVerification),
            ("Остановка: подтверждение только когда есть что останавливать", ScenarioStopConfirmationPolicy),
            ("Локальные сценарии Build/Compare/Switch подключены в updates-scenarios.local.json", ScenarioScenarioConfigWired),
            ("ScriptScenarioRunner: аргументы конфигурации и контракта переданы скрипту", ScenarioRunnerWiring),
            ("Ярлык «Qwen Launcher» валиден и указывает на установленную сборку", ScenarioShortcutValid),
        };

        var passed = 0;
        var failed = 0;
        var report = new StringBuilder();

        foreach (var (name, run) in scenarios)
        {
            if (!localInstallation && (run == ScenarioScenarioConfigWired || run == ScenarioShortcutValid))
            {
                Console.WriteLine($"[SKIP] {name} (--local-installation)");
                continue;
            }

            try
            {
                await run();
                passed++;
                Console.WriteLine($"[PASS] {name}");
                report.AppendLine($"PASS  {name}");
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine($"[FAIL] {name}");
                Console.WriteLine(ex);
                report.AppendLine($"FAIL  {name}: {ex.Message}");
            }
        }

        report.AppendLine();
        report.AppendLine($"Всего: {passed + failed}, прошло: {passed}, провалилось: {failed}");
        var resultsPath = Path.Combine(AppContext.BaseDirectory, "test-results.txt");
        File.WriteAllText(resultsPath, report.ToString(), Encoding.UTF8);
        Console.WriteLine();
        Console.WriteLine(report.ToString());
        Console.WriteLine($"Отчёт: {resultsPath}");
        return failed == 0 ? 0 : 1;
    }

    static async Task ScenarioAlreadyReady()
    {
        using var stub = new StubServer { Loaded = true };
        stub.Start(FreePort());
        using var controller = CreateController(TestProfile(stub.Port));

        var ran = await controller.StartAsync();
        Check(ran, "операция должна была выполниться");
        Check(controller.Current.Phase == LauncherPhase.Ready,
            $"ожидалась Ready, получено {controller.Current.Phase}: {controller.Current.ErrorReason}");
        Check(stub.LoadCalls == 0, "загруженной модели не нужен POST /v1/load");
        Check(controller.Current.Headline.Contains("готова", StringComparison.OrdinalIgnoreCase),
            "заголовок должен сообщать о готовности");
    }

    static async Task ScenarioLoadFlow()
    {
        using var stub = new StubServer();
        stub.Start(FreePort());
        stub.Loaded = false;
        stub.Loading = false;
        stub.LoadDurationMs = 800;

        var collector = new StateCollector();
        using var controller = CreateController(TestProfile(stub.Port));
        collector.Attach(controller);

        var ran = await controller.StartAsync();
        Check(ran, "операция должна была выполниться");
        Check(controller.Current.Phase == LauncherPhase.Ready,
            $"ожидалась Ready, получено {controller.Current.Phase}: {controller.Current.ErrorReason}");
        Check(stub.LoadCalls == 1, $"ожидался один POST /v1/load, получено {stub.LoadCalls}");
        Check(stub.LastLoadBody == $"{{\"model\":\"{ModelAlias}\"}}",
            $"тело запроса должно быть точно {{\"model\":\"{ModelAlias}\"}}, получено: {stub.LastLoadBody}");

        var loadingStates = collector.All.Where(s => s.Phase == LauncherPhase.LoadingModel).ToList();
        Check(loadingStates.Count > 0, "состояние загрузки должно было показаться");
        Check(loadingStates.Any(s => s.HasPercent), "прогресс должен отображаться, если сервер его отдаёт");
    }

    static async Task ScenarioUnloadFlow()
    {
        using var stub = new StubServer { Loaded = true };
        stub.Start(FreePort());
        using var controller = CreateController(TestProfile(stub.Port));

        var ran = await controller.StopAsync();
        Check(ran, "операция должна была выполниться");
        Check(controller.Current.Phase == LauncherPhase.Unloaded,
            $"ожидался Unloaded, получено {controller.Current.Phase}: {controller.Current.ErrorReason}");
        Check(stub.UnloadCalls == 1, $"ожидался один POST /v1/unload, получено {stub.UnloadCalls}");
        Check(stub.LastUnloadBody == $"{{\"model\":\"{ModelAlias}\"}}",
            $"тело запроса выгрузки должно быть точным, получено: {stub.LastUnloadBody}");
        Check(!stub.Loaded, "заглушка должна подтвердить выгрузку");
    }

    static async Task ScenarioUnload409()
    {
        using var stub = new StubServer { Loaded = true, UnloadStatus = 409 };
        stub.Start(FreePort());
        using var controller = CreateController(TestProfile(stub.Port));

        await controller.StopAsync();
        Check(controller.Current.Phase == LauncherPhase.OperationFailed,
            $"ожидался статус ошибки, получено {controller.Current.Phase}");
        Check(controller.Current.ErrorReason?.Contains("409") == true,
            $"в причине должна быть отметка HTTP 409: {controller.Current.ErrorReason}");
        Check(stub.Loaded, "модель не должна выгружаться при 409");
    }

    static async Task ScenarioWrongService()
    {
        using var stub = new StubServer { Loaded = true, Service = "ollama" };
        stub.Start(FreePort());
        using var controller = CreateController(TestProfile(stub.Port));

        await controller.StartAsync();
        Check(controller.Current.Phase == LauncherPhase.OperationFailed,
            $"ожидался статус ошибки, получено {controller.Current.Phase}");
        Check(controller.Current.ErrorReason?.Contains("Несовпадение профиля") == true,
            $"ожидалась причина про несовпадение профиля: {controller.Current.ErrorReason}");
        Check(stub.LoadCalls == 0, "на чужом сервисе запросы загрузки не отправляются");
    }

    static async Task ScenarioWrongModel()
    {
        using var stub = new StubServer { Loaded = true, Model = "llama-70b-instruct" };
        stub.Start(FreePort());
        using var controller = CreateController(TestProfile(stub.Port));

        await controller.StartAsync();
        Check(controller.Current.Phase == LauncherPhase.OperationFailed,
            $"ожидался статус ошибки, получено {controller.Current.Phase}");
        Check(controller.Current.ErrorReason?.Contains("Несовпадение профиля") == true,
            $"ожидалась причина про несовпадение профиля: {controller.Current.ErrorReason}");
    }

    static async Task ScenarioInvalidPayload()
    {
        using var stub = new StubServer { HealthRawText = "<html>это не Basalt</html>" };
        stub.Start(FreePort());
        using var controller = CreateController(TestProfile(stub.Port));

        await controller.StartAsync();
        Check(controller.Current.Phase == LauncherPhase.OperationFailed,
            $"ожидался статус ошибки, получено {controller.Current.Phase}");
        Check(controller.Current.ErrorReason?.Contains("несовместим") == true,
            $"ожидался текст про несовместимый сервис: {controller.Current.ErrorReason}");
    }

    static async Task ScenarioHttpError()
    {
        using var stub = new StubServer { HealthStatus = 503 };
        stub.Start(FreePort());
        using var controller = CreateController(TestProfile(stub.Port));

        await controller.StartAsync();
        Check(controller.Current.Phase == LauncherPhase.OperationFailed,
            $"ожидался статус ошибки, получено {controller.Current.Phase}");
        Check(controller.Current.ErrorReason?.Contains("503") == true,
            $"ожидалось упоминание HTTP 503: {controller.Current.ErrorReason}");
    }

    static async Task ScenarioPortBusyNoServer()
    {
        var port = FreePort();
        var tcp = new TcpListener(IPAddress.Loopback, port);
        tcp.Start(); // порт занят, но HTTP-сервера нет
        try
        {
            var sentinelDir = Path.Combine(Path.GetTempPath(), "qwen-launcher-sentinel-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sentinelDir);
            var sentinelScript = Path.Combine(sentinelDir, "sentinel-start.ps1");
            File.WriteAllText(sentinelScript,
                "Set-Content -LiteralPath (Join-Path $PSScriptRoot 'sentinel-args.txt') -Value ($args -join '|')");

            using var controller = CreateController(TestProfile(port, sentinelScript));
            await controller.StartAsync();
            Check(controller.Current.Phase == LauncherPhase.OperationFailed,
                $"ожидался статус ошибки, получено {controller.Current.Phase}");
            Check(controller.Current.ErrorReason?.Contains("занят") == true,
                $"ожидался текст про занятый порт: {controller.Current.ErrorReason}");
            Check(controller.LauncherProcess is null, "скрипт запуска не должен стартовать при занятом порту");
            Check(!File.Exists(Path.Combine(sentinelDir, "sentinel-args.txt")),
                "скрипт запуска не должен выполняться");
        }
        finally
        {
            tcp.Stop();
        }
    }

    static async Task ScenarioColdStart()
    {
        var port = FreePort();
        // Путь с пробелами и кириллицей — проверка передачи аргументов списком.
        var scriptDir = Path.Combine(Path.GetTempPath(), "qwen-launcher-tests", "тест запуск", "папка с пробелами");
        Directory.CreateDirectory(scriptDir);
        var asset = Path.Combine(AppContext.BaseDirectory, "assets", "Start-Stub-Qwen4.ps1");
        Check(File.Exists(asset), $"ассет заглушки не найден: {asset}");
        var scriptPath = Path.Combine(scriptDir, "Start-Stub-Qwen4.ps1");
        File.Copy(asset, scriptPath, overwrite: true);
        var argsFile = Path.Combine(scriptDir, "received-args.txt");
        if (File.Exists(argsFile)) File.Delete(argsFile);

        var expectedArgs = new[]
        {
            "-Peer", "-PeerCompactCandidate", "-Context", "500000",
            "-Port", port.ToString(), "-PeerExpertCache", "4600", "-Drafter", "mtp",
        };

        var collector = new StateCollector();
        using var controller = CreateController(TestProfile(port, scriptPath, expectedArgs));
        collector.Attach(controller);

        try
        {
            var ran = await controller.StartAsync();
            Check(ran, "операция должна была выполниться");
            Check(controller.Current.Phase == LauncherPhase.Ready,
                $"ожидалась Ready после холодного запуска, получено {controller.Current.Phase}: {controller.Current.ErrorReason}");
            Check(File.Exists(argsFile), "скрипт запуска должен был выполниться и записать аргументы");
            var received = File.ReadAllText(argsFile).Trim();
            Check(received == string.Join("|", expectedArgs),
                $"аргументы должны передаться как есть, получено: {received}");

            var phases = collector.All.Select(s => s.Phase).Distinct().ToList();
            Check(phases.Contains(LauncherPhase.StartingServer) || phases.Contains(LauncherPhase.WaitingForServer),
                "должны быть показаны состояния запуска сервера");
            Check(phases.Contains(LauncherPhase.LoadingModel),
                "должно быть показано состояние загрузки модели");
        }
        finally
        {
            // Уборка тестовой заглушки (это не рабочий процесс Basalt).
            try { controller.LauncherProcess?.Kill(entireProcessTree: true); } catch { }
        }
    }

    static async Task ScenarioRepeatedClicks()
    {
        using var stub = new StubServer();
        stub.Start(FreePort());
        stub.Loaded = false;
        stub.LoadDurationMs = 2500;

        using var controller = CreateController(TestProfile(stub.Port));
        var tasks = Enumerable.Range(0, 3).Select(_ => controller.StartAsync()).ToList();
        var results = await Task.WhenAll(tasks);

        Check(results.Count(r => r) == 1,
            $"операция должна стартовать один раз, получено {results.Count(r => r)} правдивых ответов");
        Check(controller.Current.Phase == LauncherPhase.Ready,
            $"ожидалась Ready, получено {controller.Current.Phase}: {controller.Current.ErrorReason}");
        Check(stub.LoadCalls == 1, $"ожидался один POST /v1/load, получено {stub.LoadCalls}");
    }

    static async Task ScenarioLoadingNoPercent()
    {
        using var stub = new StubServer();
        stub.Start(FreePort());
        stub.Loaded = false;
        stub.LoadDurationMs = 1200;
        stub.LoadPercentEnabled = false; // сервер не отдаёт percent, max_context=0 при загрузке

        var collector = new StateCollector();
        using var controller = CreateController(TestProfile(stub.Port));
        collector.Attach(controller);

        await controller.StartAsync();
        Check(controller.Current.Phase == LauncherPhase.Ready,
            $"ожидалась Ready, получено {controller.Current.Phase}: {controller.Current.ErrorReason}");
        var loadingStates = collector.All.Where(s => s.Phase == LauncherPhase.LoadingModel).ToList();
        Check(loadingStates.Count > 0, "состояние загрузки должно было показаться");
        Check(loadingStates.All(s => !s.HasPercent),
            "без percent от сервера прогресс не должен выдумываться");
    }

    static async Task ScenarioExternalChange()
    {
        using var stub = new StubServer();
        stub.Start(FreePort());
        stub.Loaded = false;

        using var controller = CreateController(TestProfile(stub.Port));
        controller.StartAutoRefresh();

        await WaitForPhaseAsync(controller, LauncherPhase.Unloaded);
        stub.Loaded = true; // загрузили извне
        await WaitForPhaseAsync(controller, LauncherPhase.Ready);
        stub.Loaded = false; // выгрузили извне
        await WaitForPhaseAsync(controller, LauncherPhase.Unloaded);
    }

    static async Task ScenarioStopWhenServerDown()
    {
        var port = FreePort();
        using var controller = CreateController(TestProfile(port));

        await controller.StopAsync();
        Check(controller.Current.Phase == LauncherPhase.OperationFailed,
            $"ожидался статус ошибки, получено {controller.Current.Phase}");
        Check(controller.Current.ErrorReason?.Contains("не отвечает") == true,
            $"ожидался понятный текст про недоступный сервер: {controller.Current.ErrorReason}");
    }

    static async Task ScenarioBrokenConfig()
    {
        var path = Path.Combine(Path.GetTempPath(), "broken-profile-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{ это не json");
            BasaltProfile.Load(path);
            Check(false, "ожидалось исключение для повреждённого файла");
        }
        catch (InvalidOperationException)
        {
            // ожидаемое поведение
        }
        finally
        {
            File.Delete(path);
        }
    }

    static async Task ScenarioRealProfileContract()
    {
        var configPath = FindProjectConfig() ?? FindProjectConfig("basalt-profile.example.json");
        Check(configPath is not null, "basalt-profile.local.json не найден рядом с проектом");
        var profile = BasaltProfile.Load(configPath);

        Check(profile.BaseUrl == "http://127.0.0.1:18131", $"baseUrl: {profile.BaseUrl}");
        Check(profile.Port == 18131, $"порт: {profile.Port}");
        Check(profile.Model == ModelAlias, $"модель: {profile.Model}");
        Check(profile.MaxContext == 500000, $"контекст: {profile.MaxContext}");
        Check(profile.HarnessAddress == "http://127.0.0.1:18131/v1", $"адрес Harness: {profile.HarnessAddress}");
        Check(profile.LauncherExecutable == "pwsh.exe", $"исполняемый файл: {profile.LauncherExecutable}");

        // Активная рабочая конфигурация — пропатченный Basalt 0.7.1 (исполняемый скрипт
        // Start-Qwen4-Peer-071.ps1). Список аргументов принадлежит владельцу и может
        // меняться — проверяются только устойчивые поля контракта.
        Check(profile.LauncherPath.Contains("Start-Qwen4-Peer-071.ps1", StringComparison.OrdinalIgnoreCase),
            $"скрипт запуска: {profile.LauncherPath}");

        await Task.CompletedTask;
    }

    // ------------------------------------------------------------------ новые сценарии доработки

    static async Task ScenarioParallelProgressBeforeLoadResponse()
    {
        using var stub = new StubServer();
        stub.Start(FreePort());
        stub.Loaded = false;
        stub.Loading = false;
        stub.HoldLoadResponse = true;
        stub.HealthPercentSequence = [null, 0, 35, 78];
        stub.LoadDurationMs = 20000;

        var collector = new StateCollector();
        using var controller = CreateController(TestProfile(stub.Port));
        collector.Attach(controller);

        var startTask = controller.StartAsync();

        await WaitForConditionAsync(
            () => controller.Current.Phase == LauncherPhase.Ready, 10000,
            "готовность должна прийти до окончания удержанного POST /v1/load");

        Check(stub.LoadResponsePending,
            "ответ POST /v1/load должен оставаться в ожидании в момент готовности");
        Check(stub.LoadCalls == 1, $"ожидался ровно один POST /v1/load, получено {stub.LoadCalls}");

        var loadingStates = collector.All.Where(s => s.Phase == LauncherPhase.LoadingModel).ToList();
        Check(loadingStates.Count > 0, "состояние загрузки должно было показаться");
        Check(loadingStates.Any(s => !s.HasPercent),
            "при percent=null должен быть индикатор неопределённого прогресса");
        var percents = loadingStates.Where(s => s.HasPercent).Select(s => s.ProgressPercent!.Value).ToList();
        Check(percents.SequenceEqual([0d, 35d, 78d]),
            $"проценты должны обновляться в порядке сервера 0, 35, 78 до окончания POST, получено: {string.Join(", ", percents)}");

        stub.ReleaseLoadResponse();
        Check(await startTask, "операция должна была выполниться");
        Check(controller.Current.Phase == LauncherPhase.Ready,
            $"ожидалась Ready после отпускания POST, получено {controller.Current.Phase}: {controller.Current.ErrorReason}");

        await WaitForConditionAsync(() => stub.LoadResponseStatusCode == 200, 5000,
            "POST должен завершиться кодом 200 после отпускания");
        Check(stub.LoadCalls == 1, $"POST /v1/load должен остаться единственным, получено {stub.LoadCalls}");
    }

    static async Task ScenarioColdStartScriptExitZero()
    {
        var port = FreePort();
        var scriptDir = Path.Combine(Path.GetTempPath(), "qwen-launcher-tests", "exit0-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scriptDir);
        CopyAsset("Start-Stub-Qwen4-EarlyExit.ps1", scriptDir);
        CopyAsset("DetachedStubServer.ps1", scriptDir);
        var scriptPath = Path.Combine(scriptDir, "Start-Stub-Qwen4-EarlyExit.ps1");
        var argsFile = Path.Combine(scriptDir, "received-args.txt");
        var exitFile = Path.Combine(scriptDir, "script-exited.txt");
        foreach (var f in new[] { argsFile, exitFile }) if (File.Exists(f)) File.Delete(f);

        var expectedArgs = new[]
        {
            "-Peer", "-PeerCompactCandidate", "-Context", "500000",
            "-Port", port.ToString(), "-PeerExpertCache", "4600", "-Drafter", "mtp",
        };

        var collector = new StateCollector();
        using var controller = CreateController(TestProfile(port, scriptPath, expectedArgs));
        collector.Attach(controller);

        var ran = await controller.StartAsync();
        Check(ran, "операция должна была выполниться");
        Check(controller.Current.Phase == LauncherPhase.Ready,
            $"ожидалась Ready после скрипта с кодом 0 до готовности, получено {controller.Current.Phase}: {controller.Current.ErrorReason}");
        Check(File.Exists(argsFile), "скрипт запуска должен был выполниться");
        Check(File.ReadAllText(argsFile).Trim() == string.Join("|", expectedArgs),
            "аргументы должны передаться как есть");
        Check(File.Exists(exitFile),
            "скрипт должен завершиться с кодом 0 до первого ответа сервера");
        var phases = collector.All.Select(s => s.Phase).Distinct().ToList();
        Check(phases.Contains(LauncherPhase.WaitingForServer),
            "должно быть показано ожидание сервера после завершения скрипта");
        Check(phases.Contains(LauncherPhase.LoadingModel),
            "должно быть показано состояние загрузки модели");
    }

    static async Task ScenarioColdStartScriptFailExit()
    {
        var port = FreePort();
        var scriptDir = Path.Combine(Path.GetTempPath(), "qwen-launcher-tests", "failexit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scriptDir);
        CopyAsset("Start-Stub-Qwen4-FailExit.ps1", scriptDir);
        var scriptPath = Path.Combine(scriptDir, "Start-Stub-Qwen4-FailExit.ps1");

        using var controller = CreateController(TestProfile(port, scriptPath));
        await controller.StartAsync();
        Check(controller.Current.Phase == LauncherPhase.OperationFailed,
            $"ожидался статус ошибки, получено {controller.Current.Phase}");
        Check(controller.Current.ErrorReason?.Contains("кодом 3") == true,
            $"ожидался код завершения скрипта в ошибке: {controller.Current.ErrorReason}");
        Check(controller.Current.ErrorReason?.Contains("имитация сбоя") == true,
            $"ожидался вывод скрипта в ошибке: {controller.Current.ErrorReason}");
    }

    static async Task ScenarioLoadTimeout()
    {
        using var stub = new StubServer();
        stub.Start(FreePort());
        stub.Loaded = false;
        stub.Loading = true; // загрузка не завершается в пределах теста
        stub.LoadDurationMs = 60000;

        var options = new QwenControllerOptions
        {
            RefreshInterval = TimeSpan.FromMilliseconds(200),
            PollInterval = TimeSpan.FromMilliseconds(100),
            HealthTimeout = TimeSpan.FromSeconds(1),
            ColdStartTimeout = TimeSpan.FromSeconds(10),
            LoadTimeout = TimeSpan.FromSeconds(1.5),
            UnloadTimeout = TimeSpan.FromSeconds(6),
        };
        using var controller = CreateController(TestProfile(stub.Port), options);
        await controller.StartAsync();
        Check(controller.Current.Phase == LauncherPhase.OperationFailed,
            $"ожидался статус ошибки по таймауту, получено {controller.Current.Phase}");
        Check(controller.Current.ErrorReason?.Contains("не загрузилась") == true,
            $"ожидался текст про таймаут загрузки: {controller.Current.ErrorReason}");
        Check(stub.LoadCalls == 0, "при уже идущей загрузке POST /v1/load не отправляется");
    }

    // ------------------------------------------------------------------ проверка обновлений (фикстуры)

    sealed class FakeBasaltRoot : IDisposable
    {
        public string Dir { get; }
        public string LauncherPath { get; }

        public FakeBasaltRoot()
        {
            Dir = Path.Combine(Path.GetTempPath(), "qwen-updates-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);

            // Worktree рабочего движка: .git-ссылка на основной репозиторий.
            var worktree = Path.Combine(Dir, "source-qwen4-peer-sm86");
            Directory.CreateDirectory(worktree);
            var mainGit = Path.Combine(Dir, "source-v0.7.0", ".git");
            Directory.CreateDirectory(mainGit);
            var wtGit = Path.Combine(mainGit, "worktrees", "wt");
            Directory.CreateDirectory(wtGit);
            File.WriteAllText(Path.Combine(wtGit, "HEAD"), "ref: refs/heads/lab/qwen4-sm86-decode-compact-20261206\n");
            File.WriteAllText(Path.Combine(wtGit, "commondir"), "../..\n");
            var refDir = Path.Combine(mainGit, "refs", "heads", "lab");
            Directory.CreateDirectory(refDir);
            File.WriteAllText(Path.Combine(refDir, "qwen4-sm86-decode-compact-20261206"),
                "e6d152d688ab174bcdfddb3206083a59579eeec2\n");
            File.WriteAllText(Path.Combine(worktree, ".git"), $"gitdir: {wtGit.Replace('\\', '/')}\n");
            File.WriteAllText(Path.Combine(worktree, "CMakeLists.txt"),
                "cmake_minimum_required(VERSION 3.24)\nproject(basalt VERSION 0.7.0 LANGUAGES C CXX CUDA)\n");

            var downloads = Path.Combine(Dir, "downloads");
            Directory.CreateDirectory(downloads);
            File.WriteAllText(Path.Combine(downloads, "model-verified.json"),
                "{\"revision\":\"6c7102b35b5ab96076652f771ad25fb6df8d5062\"," +
                "\"bytes\":34384266479," +
                "\"sha256\":\"bf3508be2b110236fe6142182821ef774a7dce3fa18f0c5dc94cd7c49d2531fb\"," +
                "\"verified\":\"2026-12-06T10:34:22+03:00\"}");

            LauncherPath = Path.Combine(Dir, "Start-Qwen4.ps1");
            File.WriteAllText(LauncherPath,
                $"[CmdletBinding()]\nparam(\n    [string]$Root = '{Dir.Replace('\\', '/')}',\n    [int]$Context = 32768\n)\n");
        }

        public BasaltProfile Profile(int port) => new()
        {
            BaseUrl = $"http://127.0.0.1:{port}",
            Model = ModelAlias,
            MaxContext = 500000,
            HarnessProfile = "тестовый",
            LauncherPath = LauncherPath,
            LauncherArgs = ["-Peer", "-PeerCompactCandidate", "-Context", "500000",
                            "-Port", port.ToString(), "-PeerExpertCache", "4600", "-Drafter", "mtp"],
            LauncherExecutable = "pwsh.exe",
        };

        public void Dispose()
        {
            try { Directory.Delete(Dir, true); } catch { /* уборка не критична */ }
        }
    }

    static UpdateFetch FixtureFetch(Dictionary<string, (int Status, string Body)> responses) =>
        (uri, _) =>
        {
            var key = uri.ToString();
            if (responses.TryGetValue(key, out var entry))
                return Task.FromResult(new UpdateFetchResult(entry.Status, entry.Status is >= 200 and < 300 ? entry.Body : null, null,
                    entry.Status is >= 200 and < 300 ? null : $"HTTP {entry.Status}"));
            return Task.FromResult(new UpdateFetchResult(404, null, null, "HTTP 404 — ресурс не найден"));
        };

    static UpdateFetch ErrorFetch(string error) =>
        (_, _) => Task.FromResult(new UpdateFetchResult(0, null, null, error));

    const string GithubLatestUrl = "https://api.github.com/repos/jesdga95/basalt/releases/latest";
    const string PackInfoUrl = "https://huggingface.co/api/models/jesdga/Qwen4-35B-A3B-Basalt?blobs=true";
    const string SourceInfoUrl = "https://huggingface.co/api/models/Qwen/Qwen4-35B-A3B";
    const string SourceCommitsUrl = "https://huggingface.co/api/models/Qwen/Qwen4-35B-A3B/commits/main";

    static string GithubReleaseJson(string tag) =>
        $"{{\"tag_name\":\"{tag}\",\"name\":\"Basalt {tag.TrimStart('v')}\"," +
        "\"html_url\":\"https://github.com/jesdga95/basalt/releases/tag/" + tag + "\"," +
        "\"published_at\":\"2026-12-06T23:45:26Z\",\"prerelease\":false,\"draft\":false}";

    static string PackInfoJson(string revision, string packSha256) =>
        "{\"id\":\"jesdga/Qwen4-35B-A3B-Basalt\",\"sha\":\"" + revision + "\"," +
        "\"siblings\":[" +
        "{\"rfilename\":\"README.md\",\"blobId\":\"46381be4\",\"size\":7772}," +
        "{\"rfilename\":\"Qwen4-35B-A3B-NVFP4.basalt\",\"blobId\":\"49ce14a6\",\"size\":34384266513," +
        "\"lfs\":{\"sha256\":\"" + packSha256 + "\",\"size\":34384266513}}" +
        "]}";

    static string TreeJson(params (string Path, string Oid, string? LfsSha)[] entries) =>
        "[" + string.Join(",", entries.Select(e =>
            $"{{\"type\":\"file\",\"oid\":\"{e.Oid}\",\"size\":100,\"path\":\"{e.Path}\"" +
            (e.LfsSha is null ? "" : $",\"lfs\":{{\"oid\":\"{e.LfsSha}\",\"size\":100}}") + "}")) + "]";

    const string SourceLatestRev = "849378c8db0d4537b7c6731738147378729d8920";
    const string SourcePrevRev = "c06f0c19d9411aba77f8d5948f69ae825c7161cb";

    static Dictionary<string, (int Status, string Body)> SourceModelFixtures(
        string latestReadmeOid, string latestShard2Sha) => new()
    {
        [SourceInfoUrl] = (200,
            $"{{\"id\":\"Qwen/Qwen4-35B-A3B\",\"sha\":\"{SourceLatestRev}\"," +
            "\"lastModified\":\"2026-12-04T04:11:15.000Z\"}"),
        [SourceCommitsUrl] = (200,
            $"[{{\"id\":\"{SourceLatestRev}\",\"title\":\"update README.md\",\"date\":\"2026-12-04T04:11:15.000Z\"}}," +
            $"{{\"id\":\"{SourcePrevRev}\",\"title\":\"add LICENSE\",\"date\":\"2026-12-04T01:54:41.000Z\"}}]"),
        [$"https://huggingface.co/api/models/Qwen/Qwen4-35B-A3B/tree/{SourceLatestRev}?recursive=true"] = (200,
            TreeJson(
                ("README.md", latestReadmeOid, null),
                ("model-00001-of-00002.safetensors", "67232ffa", "8c92922a"),
                ("model-00002-of-00002.safetensors", "60f060d1", latestShard2Sha))),
        [$"https://huggingface.co/api/models/Qwen/Qwen4-35B-A3B/tree/{SourcePrevRev}?recursive=true"] = (200,
            TreeJson(
                ("README.md", "19d92144", null),
                ("model-00001-of-00002.safetensors", "67232ffa", "8c92922a"),
                ("model-00002-of-00002.safetensors", "60f060d1", "d2a8ff40"))),
    };

    static async Task ScenarioUpdatesBasaltRelease()
    {
        // Фактическая версия берётся из манифеста активной версии (локальный указатель),
        // а не из догадки по имени папки исходников.
        var profile = new BasaltProfile
        {
            BaseUrl = "http://127.0.0.1:1",
            Model = ModelAlias,
            MaxContext = 500000,
            HarnessProfile = "тестовый",
            LauncherPath = "",
            LauncherExecutable = "pwsh.exe",
        };
        var active = new ActiveVersionRecord
        {
            Version = "0.7.0",
            UpstreamRevision = "7f065b409ba365db6a44ad12d9b7e2fac203439d",
            BuildRevision = "e6d152d688ab174bcdfddb3206083a59579eeec2",
            BinaryPath = "fixture/basalt.exe",
            BinarySha256 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            WeightsSha256 = "bf3508be2b110236fe6142182821ef774a7dce3fa18f0c5dc94cd7c49d2531fb",
            PatchIds = PinnedPatchSeries.PatchIds,
            VerificationId = null, // подтверждение приложением не выполнялось
            Activation = "initial_discovery",
        };

        using var checker = new UpdateChecker(profile, FixtureFetch(new Dictionary<string, (int, string)>
        {
            [GithubLatestUrl] = (200, GithubReleaseJson("v0.7.1")),
        }), activeVersion: active);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var item = await checker.CheckBasaltAsync(cts.Token);
        Check(item.State == UpdateItemState.Attention,
            $"ожидался статус внимания при новом релизе, получено {item.State}: {item.Headline}");
        Check(item.Headline.Contains("v0.7.1"), $"в заголовке должен быть тег релиза: {item.Headline}");
        Check(item.Detail?.Contains("Basalt 0.7.0") == true,
            $"в подробностях должна быть фактическая версия из манифеста: {item.Detail}");
        Check(item.Detail?.Contains("e6d152d688ab") == true,
            $"в подробностях должна быть ревизия сборки: {item.Detail}");
        Check(item.Detail?.Contains("не выполнялось") == true,
            $"без подтверждения сообщается прямо: {item.Detail}");
        Check(item.Detail?.Contains("SM86 Peer") == true,
            $"должно быть предупреждение о совместимости сборки SM86 Peer: {item.Detail}");
        Check(item.LinkUrl?.Contains("github.com/jesdga95/basalt/releases/tag/v0.7.1") == true,
            $"ссылка на релиз: {item.LinkUrl}");

        // Тот же тег, что версия манифеста, — «актуально».
        using var checker2 = new UpdateChecker(profile, FixtureFetch(new Dictionary<string, (int, string)>
        {
            [GithubLatestUrl] = (200, GithubReleaseJson("v0.7.0")),
        }), activeVersion: active);
        var item2 = await checker2.CheckBasaltAsync(cts.Token);
        Check(item2.State == UpdateItemState.Ok,
            $"ожидался статус ok при совпадении версии, получено {item2.State}: {item2.Headline}");
    }

    static async Task ScenarioUpdatesPackNewSha()
    {
        using var root = new FakeBasaltRoot();
        using var checker = new UpdateChecker(root.Profile(1), FixtureFetch(new Dictionary<string, (int, string)>
        {
            [PackInfoUrl] = (200, PackInfoJson("8d5b27684bcfd9c4950f443ac727a8802716aa4d",
                "82d6bdee6ec49ecf56ba38c55265d698d0954070ca8089c368820c14bfdd9371")),
        }));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var item = await checker.CheckPackAsync(cts.Token);
        Check(item.State == UpdateItemState.Attention,
            $"ожидался статус внимания при новом SHA, получено {item.State}: {item.Headline}");
        Check(item.Headline.Contains("новая версия", StringComparison.OrdinalIgnoreCase),
            $"в заголовке должна быть отметка о новой версии: {item.Headline}");
        Check(item.Detail?.Contains("bf3508be2b11") == true,
            $"в подробностях должен быть локальный SHA-256: {item.Detail}");
        Check(item.Detail?.Contains("82d6bdee6ec4") == true,
            $"в подробностях должен быть текущий SHA-256 репозитория: {item.Detail}");
        Check(item.LinkUrl?.Contains("huggingface.co/jesdga/Qwen4-35B-A3B-Basalt/tree/8d5b27684bcf") == true,
            $"ссылка на найденную версию: {item.LinkUrl}");
    }

    static async Task ScenarioUpdatesPackCardOnly()
    {
        using var root = new FakeBasaltRoot();
        using var checker = new UpdateChecker(root.Profile(1), FixtureFetch(new Dictionary<string, (int, string)>
        {
            // Ревизия репозитория новая, но содержимое файла то же, что у локального эталона.
            [PackInfoUrl] = (200, PackInfoJson("8d5b27684bcfd9c4950f443ac727a8802716aa4d",
                "bf3508be2b110236fe6142182821ef774a7dce3fa18f0c5dc94cd7c49d2531fb")),
        }));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var item = await checker.CheckPackAsync(cts.Token);
        Check(item.State == UpdateItemState.Ok,
            $"ожидался статус ok при идентичном файле, получено {item.State}: {item.Headline}");
        Check(item.Detail?.Contains("повторное скачивание не требуется") == true,
            $"при изменении только карточки повторное скачивание не предлагается: {item.Detail}");
    }

    static async Task ScenarioUpdatesSourceModelCardOnly()
    {
        using var root = new FakeBasaltRoot();
        using var checker = new UpdateChecker(root.Profile(1), FixtureFetch(SourceModelFixtures(
            latestReadmeOid: "d0993682", latestShard2Sha: "d2a8ff40")));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var item = await checker.CheckSourceModelAsync(cts.Token);
        Check(item.State == UpdateItemState.Ok,
            $"ожидался статус ok при изменении только карточки, получено {item.State}: {item.Headline}");
        Check(item.Headline.Contains("карточка"), $"в заголовке должна быть карточка: {item.Headline}");
        Check(item.Detail?.Contains("Веса не изменились") == true,
            $"должно быть прямое сообщение, что веса не изменились: {item.Detail}");
        Check(item.Detail?.Contains("не скачивались") == true,
            $"должно быть сообщение, что веса не скачивались: {item.Detail}");
        Check(item.LinkUrl?.Contains("huggingface.co/Qwen/Qwen4-35B-A3B/commits/main") == true,
            $"ссылка на историю ревизий: {item.LinkUrl}");
    }

    static async Task ScenarioUpdatesSourceModelWeights()
    {
        using var root = new FakeBasaltRoot();
        using var checker = new UpdateChecker(root.Profile(1), FixtureFetch(SourceModelFixtures(
            latestReadmeOid: "d0993682", latestShard2Sha: "ffffffff")));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var item = await checker.CheckSourceModelAsync(cts.Token);
        Check(item.State == UpdateItemState.Attention,
            $"ожидался статус внимания при изменении весов, получено {item.State}: {item.Headline}");
        Check(item.Headline.Contains("вес"), $"в заголовке должны быть веса: {item.Headline}");
        Check(item.Detail?.Contains("Веса изменились") == true,
            $"должно быть прямое сообщение об изменении весов: {item.Detail}");
    }

    static async Task ScenarioUpdatesNetworkFailure()
    {
        using var root = new FakeBasaltRoot();
        using var checker = new UpdateChecker(root.Profile(1), ErrorFetch("соединение с хостом не установлено"));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var basalt = await checker.CheckBasaltAsync(cts.Token);
        var pack = await checker.CheckPackAsync(cts.Token);
        var source = await checker.CheckSourceModelAsync(cts.Token);

        Check(basalt.State == UpdateItemState.Failed && pack.State == UpdateItemState.Failed && source.State == UpdateItemState.Failed,
            "при недоступной сети все три источника должны сообщать об отказе");
        Check(basalt.Detail?.Contains("GitHub API") == true, $"отказ должен называть источник GitHub: {basalt.Detail}");
        Check(pack.Detail?.Contains("Hugging Face API") == true, $"отказ должен называть источник Hugging Face: {pack.Detail}");
        Check(source.Detail?.Contains("Hugging Face API") == true, $"отказ должен называть источник Hugging Face: {source.Detail}");
        Check(basalt.Detail?.Contains("соединение") == true, $"причина должна быть понятной: {basalt.Detail}");

        // Лимит API GitHub (429) — отдельная понятная формулировка.
        using var checker429 = new UpdateChecker(root.Profile(1), FixtureFetch(new Dictionary<string, (int, string)>
        {
            [GithubLatestUrl] = (429, ""),
        }));
        var limited = await checker429.CheckBasaltAsync(cts.Token);
        Check(limited.State == UpdateItemState.Failed, $"при 429 ожидался отказ, получено {limited.State}");
        Check(limited.Detail?.Contains("429") == true, $"причина должна содержать код 429: {limited.Detail}");
    }

    // ------------------------------------------------------------------ ссылки: открытие и копирование

    static async Task ScenarioLinkOpenDefaultBrowser()
    {
        // Кнопка ссылки получает фактический HTTPS-адрес из карточки результата;
        // открытие идёт в браузере Windows по умолчанию (UseShellExecute).
        Uri? openedUri = null;
        var handler = new UpdateLinkHandler(opener: uri => { openedUri = uri; return LinkOperationResult.Ok(); });

        const string releaseUrl = "https://github.com/jesdga95/basalt/releases/tag/v0.7.1";
        var ok = handler.Open(releaseUrl);
        Check(ok.Succeeded, $"открытие должно завершиться успехом: {ok.Error}");
        Check(openedUri is not null && openedUri.ToString() == releaseUrl,
            $"обработчику должен передаваться фактический HTTPS-адрес, получено: {openedUri}");
        Check(openedUri!.Scheme == Uri.UriSchemeHttps, "адрес должен быть HTTPS");

        // Windows не открыла ссылку — конкретная причина возвращается интерфейсу.
        var failing = new UpdateLinkHandler(opener: _ =>
            throw new InvalidOperationException("нет ассоциации браузера по умолчанию"));
        var failed = failing.Open(releaseUrl);
        Check(!failed.Succeeded, "ожидался отказ открытия");
        Check(failed.Error?.Contains("Windows не открыла ссылку") == true,
            $"причина должна объяснять отказ: {failed.Error}");
        Check(failed.Error?.Contains("нет ассоциации браузера") == true,
            $"в причине должна быть деталь системы: {failed.Error}");

        // Некорректные адреса не отправляются в оболочку.
        foreach (var bad in new[] { (string?)null, "", "ftp://example.com", "basalt:latest" })
        {
            var invalid = handler.Open(bad);
            Check(!invalid.Succeeded, $"некорректный адрес «{bad ?? "null"}» не должен открываться");
            Check(invalid.Error?.Contains("HTTP(S)") == true || invalid.Error?.Contains("не задан") == true,
                $"причина должна быть понятной: {invalid.Error}");
        }
        await Task.CompletedTask;
    }

    static async Task ScenarioLinkCopy()
    {
        // Кнопка «Скопировать ссылку» копирует фактический адрес в буфер обмена.
        string? copied = null;
        var handler = new UpdateLinkHandler(clipboardSetter: text => copied = text);

        const string packUrl = "https://huggingface.co/jesdga/Qwen4-35B-A3B-Basalt/tree/8d5b27684bcf";
        var ok = handler.Copy(packUrl);
        Check(ok.Succeeded, $"копирование должно завершиться успехом: {ok.Error}");
        Check(copied == packUrl, $"в буфер обмена должен попадать фактический адрес, получено: {copied}");

        // Буфер обмена занят/недоступен — конкретная причина.
        var blocked = new UpdateLinkHandler(clipboardSetter: _ =>
            throw new InvalidOperationException("буфер обмена занят другим приложением"));
        var failed = blocked.Copy(packUrl);
        Check(!failed.Succeeded, "ожидался отказ копирования");
        Check(failed.Error?.Contains("Не удалось скопировать ссылку") == true &&
              failed.Error?.Contains("буфер обмена занят") == true,
            $"причина должна быть конкретной: {failed.Error}");

        // Без доступного буфера обмена сообщается прямо.
        var noClipboard = new UpdateLinkHandler();
        var missing = noClipboard.Copy(packUrl);
        Check(!missing.Succeeded && missing.Error?.Contains("Буфер обмена недоступен") == true,
            $"отсутствие буфера обмена должно сообщаться: {missing.Error}");
    }

    // ------------------------------------------------------------------ локальные сценарии обновлений

    static async Task ScenarioLinkVerification()
    {
        // ShellExecute возвращает успех даже когда обработчик браузера падает при
        // приёме адреса: проверка исходов процесса обработчика должна переводить
        // открытие в отказ с конкретной причиной, пока интерфейс не показывает
        // «открыто».
        const string url = "https://github.com/jesdga95/basalt/releases/tag/v0.7.1";
        var fakeExe = Path.Combine(Path.GetTempPath(), "qwen-link-handler-" + Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllText(fakeExe, "stub");
        // Разбор ассоциации по умолчанию: UserChoice → ProgId → команда открытия.
        Func<string, string?> resolvableReg = arguments =>
        {
            if (arguments.Contains("UserChoice")) return "    ProgId    REG_SZ    TestBrowser.ProgId123";
            if (arguments.Contains("TestBrowser.ProgId123")) return $"    (Default)    REG_SZ    \"{fakeExe}\" --single-argument %1";
            return null;
        };

        try
        {
            // Обработчик аварийно завершился — отказ с именем обработчика.
            var broken = new UpdateLinkHandler(
                opener: _ => LinkOperationResult.Ok(),
                regQuery: resolvableReg,
                verifier: _ => Task.FromResult(LaunchVerification.HandlerExitedWithError));
            var brokenResult = await broken.OpenWithVerificationAsync(url);
            Check(!brokenResult.Succeeded, "аварийное завершение обработчика не должно считаться открытием");
            Check(brokenResult.Error?.Contains("аварийно завершился") == true,
                $"причина должна называть сбой обработчика: {brokenResult.Error}");
            Check(brokenResult.Error?.Contains("qwen-link-handler") == true,
                $"причина должна называть обработчик: {brokenResult.Error}");

            // Оболочка вообще не запустила обработчик.
            var silent = new UpdateLinkHandler(
                opener: _ => LinkOperationResult.Ok(),
                regQuery: resolvableReg,
                verifier: _ => Task.FromResult(LaunchVerification.NoHandlerProcess));
            var silentResult = await silent.OpenWithVerificationAsync(url);
            Check(!silentResult.Succeeded && silentResult.Error?.Contains("оболочка не запустила") == true,
                $"причина должна называть отсутствие запуска: {silentResult.Error}");

            // Штатные исходы: передача адреса работающему экземпляру (код 0) и старт экземпляра.
            foreach (var outcome in new[] { LaunchVerification.HandlerExitedZero, LaunchVerification.HandlerStillRunning })
            {
                var healthy = new UpdateLinkHandler(
                    opener: _ => LinkOperationResult.Ok(),
                    regQuery: resolvableReg,
                    verifier: _ => Task.FromResult(outcome));
                var healthyResult = await healthy.OpenWithVerificationAsync(url);
                Check(healthyResult.Succeeded, $"исход {outcome} должен считаться открытием: {healthyResult.Error}");
            }

            Check(resolvableReg("query HKCU\\UserChoice /v ProgId") is not null, "фикстура реестра должна возвращать ProgId");
            var reg = new UpdateLinkHandler(regQuery: resolvableReg);
            Check(reg.TryResolveDefaultHandlerExe(out var resolveError) == fakeExe,
                $"обработчик должен разбираться из UserChoice/ProgId/команды: {resolveError}");

            // Без UserChoice — запасная команда протокола HKCR\https (путь без кавычек).
            var regFallback = new UpdateLinkHandler(regQuery: arguments =>
            {
                if (arguments.Contains("UserChoice")) return null;
                if (arguments.Contains("HKCR\\https")) return $"    (Default)    REG_SZ    {fakeExe} --url %1";
                return null;
            });
            Check(regFallback.TryResolveDefaultHandlerExe(out _) == fakeExe,
                "запасная команда HKCR\\https должна разбираться");

            // Путь обработчика не существует — проверка невозможна, открывание не блокируется.
            var missing = new UpdateLinkHandler(
                opener: _ => LinkOperationResult.Ok(),
                regQuery: _ => "    (Default)    REG_SZ    \"C:\\nope\\missing-browser.exe\" %1",
                verifier: _ => Task.FromResult(LaunchVerification.HandlerExitedWithError));
            var missingResult = await missing.OpenWithVerificationAsync(url);
            Check(missingResult.Succeeded,
                "неопределимый обработчик не должен блокировать открытие: " + missingResult.Error);
        }
        finally
        {
            try { File.Delete(fakeExe); } catch { }
        }
    }

    static async Task ScenarioScenarioConfigWired()
    {
        // Проверенные локальные сценарии Build, Compare и Switch подключены в
        // updates-scenarios.local.json (каталог данных); контракты — ScriptScenarios.cs.
        var configPath = FindProjectConfig();
        Check(configPath is not null, "basalt-profile.local.json не найден рядом с проектом");
        var profile = BasaltProfile.Load(configPath);
        var dataDir = LauncherDataStore.ResolveDefaultDirectory(profile);
        var config = ScenarioConfiguration.Load(dataDir);

        Check(config.Build is not null, "сценарий Build не настроен в updates-scenarios.local.json");
        Check(config.Compare is not null, "сценарий Compare не настроен в updates-scenarios.local.json");
        Check(config.Switch is not null, "сценарий Switch не настроен в updates-scenarios.local.json");

        foreach (var (name, cfg) in new[] { ("Build", config.Build!), ("Compare", config.Compare!), ("Switch", config.Switch!) })
        {
            Check(!string.IsNullOrWhiteSpace(cfg.Script) && File.Exists(cfg.Script),
                $"{name}: файл сценария не найден: {cfg.Script}");
            Check(!string.IsNullOrWhiteSpace(cfg.Executable), $"{name}: не задан исполняемый файл");
            Check(cfg.Args.Length > 0, $"{name}: не заданы аргументы запуска");
            // Скрипт сценария обязан присутствовать в командной строке запуска.
            Check(cfg.Args.Any(a => string.Equals(Path.GetFullPath(a), Path.GetFullPath(cfg.Script),
                      StringComparison.OrdinalIgnoreCase)),
                $"{name}: путь скрипта не передан аргументами запуска");
        }

        // Исполняемые файлы сценариев существуют.
        foreach (var (name, cfg) in new[] { ("Build", config.Build!), ("Compare", config.Compare!), ("Switch", config.Switch!) })
        {
            var exists = File.Exists(cfg.Executable) ||
                         (Path.GetFileName(cfg.Executable).IndexOf("pwsh", StringComparison.OrdinalIgnoreCase) >= 0 &&
                          (GetCommandSource("pwsh.exe") is not null || GetCommandSource("powershell.exe") is not null));
            Check(exists, $"{name}: исполняемый файл не найден: {cfg.Executable}");
        }
        await Task.CompletedTask;
    }

    static string? GetCommandSource(string fileName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            try
            {
                var candidate = Path.Combine(dir, fileName);
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }

    static async Task ScenarioRunnerWiring()
    {
        // ScriptScenarioRunner: команда сценария запускается с аргументами конфигурации
        // и фиксированными аргументами контракта; рабочий каталог — каталог скрипта;
        // JSON-результат читается из stdout с журнальными строками до него.
        var scriptDir = Path.Combine(Path.GetTempPath(), "qwen-launcher-tests", "runner-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scriptDir);
        var scriptPath = Path.Combine(scriptDir, "record-runner-args.ps1");
        File.WriteAllText(scriptPath,
            "Set-Content -LiteralPath (Join-Path $PSScriptRoot 'received-args.txt') -Value ($args -join '|')\n" +
            "Set-Content -LiteralPath (Join-Path $PSScriptRoot 'cwd.txt') -Value $PWD.Path\n" +
            "Write-Output '[runner] журнал до JSON'\n" +
            "Write-Output '{\"success\":true,\"binary_path\":\"C:\\\\tmp\\\\basalt.exe\",\"binary_sha256\":\"aaa\",\"build_revision\":\"bbb\",\"version\":\"0.7.2\",\"blocking_stage\":null,\"error\":null,\"weights_sha256\":null,\"profile\":{\"--alias\":\"a\"}}'\n");
        var argsFile = Path.Combine(scriptDir, "received-args.txt");
        var cwdFile = Path.Combine(scriptDir, "cwd.txt");
        try
        {
            var config = new ScenarioCommandConfig
            {
                Executable = "pwsh.exe",
                Script = scriptPath,
                Args = ["-NoLogo", "-NoProfile", "-File", scriptPath],
            };

            // Общий запуск: фиксированные аргументы контракта идут после аргументов конфигурации.
            var run = await ScriptScenarioRunner.RunAsync(config, ["--release-tag", "v0.7.2", "--patch-ids", "x,y"],
                CancellationToken.None, timeoutSeconds: 120);
            Check(run.StartError is null, $"сценарий должен запуститься: {run.StartError}");
            Check(run.ExitCode == 0, $"код завершения сценария должен быть 0, получено {run.ExitCode}");
            Check(File.Exists(argsFile), "скрипт сценария должен был выполниться");
            var received = File.ReadAllText(argsFile).Trim();
            Check(received == "--release-tag|v0.7.2|--patch-ids|x,y",
                $"фиксированные аргументы контракта переданы как есть, получено: {received}");
            Check(Directory.Exists(scriptDir) &&
                  string.Equals(Path.GetFullPath(File.ReadAllText(cwdFile).Trim()), Path.GetFullPath(scriptDir),
                      StringComparison.OrdinalIgnoreCase),
                "рабочий каталог запуска — каталог скрипта сценария");

            // Разбор JSON-результата: журнал до JSON не мешает (контракт Build-сценария).
            var scenario = new ScriptEngineBuildScenario(config);
            var outcome = await scenario.BuildAsync(
                new BuildScenarioRequest("v0.7.2", "commit", scriptDir, PinnedPatchSeries.Patches, null, null, null),
                CancellationToken.None);
            Check(outcome.Success, $"сценарий сборки должен разобрать ответ: {outcome.Error}");
            Check(outcome.BinaryPath == "C:\\tmp\\basalt.exe", $"путь бинарника: {outcome.BinaryPath}");
            Check(outcome.Version == "0.7.2", $"версия: {outcome.Version}");
            Check(outcome.Profile is not null && outcome.Profile.ContainsKey("--alias"),
                "профиль из ответа разобран");
        }
        finally
        {
            try { Directory.Delete(scriptDir, true); } catch { }
        }
    }

    // ------------------------------------------------------------------ ярлык «Qwen Launcher»

    static async Task ScenarioShortcutValid()
    {
        // Ярлык в корневой папке проекта: цель существует, рабочая директория задана,
        // иконка берётся из exe. После переключения на проверенную сборку ярлык обязан
        // указывать на новую сборку (ожидание можно задать переменной окружения
        // QWEN_EXPECTED_BUILD_DIR — тогда цель должна лежать именно в этом каталоге).
        var configPath = FindProjectConfig();
        Check(configPath is not null, "basalt-profile.local.json не найден рядом с проектом");
        var projectDir = Path.GetDirectoryName(Path.GetFullPath(configPath))!;
        var lnkPath = Path.Combine(projectDir, "Qwen Launcher.lnk");
        Check(File.Exists(lnkPath), $"ярлык не найден: {lnkPath}");

        var shortcut = ReadShortcut(lnkPath);
        Check(!string.IsNullOrWhiteSpace(shortcut.TargetPath) && File.Exists(shortcut.TargetPath),
            $"цель ярлыка должна существовать: {shortcut.TargetPath}");
        Check(shortcut.TargetPath.EndsWith("QwenLauncher.exe", StringComparison.OrdinalIgnoreCase),
            $"цель ярлыка — установленный QwenLauncher.exe: {shortcut.TargetPath}");
        Check(!string.IsNullOrWhiteSpace(shortcut.WorkingDirectory) && Directory.Exists(shortcut.WorkingDirectory),
            $"рабочая директория ярлыка должна существовать: {shortcut.WorkingDirectory}");
        Check(!string.IsNullOrWhiteSpace(shortcut.IconLocation),
            "иконка ярлыка должна быть задана");

        var targetDir = Path.GetDirectoryName(shortcut.TargetPath)!;
        var expectedDir = Environment.GetEnvironmentVariable("QWEN_EXPECTED_BUILD_DIR");
        if (!string.IsNullOrWhiteSpace(expectedDir))
        {
            Check(string.Equals(Path.GetFullPath(targetDir), Path.GetFullPath(expectedDir),
                      StringComparison.OrdinalIgnoreCase),
                $"ярлык должен указывать на проверенную сборку {expectedDir}, фактически: {targetDir}");
        }
        else
        {
            Check(string.Equals(Path.GetFullPath(targetDir), Path.GetFullPath(Path.Combine(projectDir, "publish", "QwenLauncher")), StringComparison.OrdinalIgnoreCase) ||
                  targetDir.Contains("publish", StringComparison.OrdinalIgnoreCase),
                $"ярлык указывает на установленную сборку в каталоге publish*: {targetDir}");
        }

        //exe цели существует и является приложением .NET (framework-dependent): рядом runtimeconfig.json.
        Check(File.Exists(Path.Combine(targetDir, "QwenLauncher.runtimeconfig.json")),
            "в каталоге цели должен быть runtimeconfig.json установленного приложения");
        await Task.CompletedTask;
    }

    sealed record ShortcutInfo(string TargetPath, string WorkingDirectory, string IconLocation);

    static ShortcutInfo ReadShortcut(string lnkPath)
    {
        // Чтение .lnk через COM WScript.Shell (late binding; системные ассоциации не изменяются).
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new Exception("WScript.Shell недоступен в этом окружении");
        object? shell = null;
        object? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(shellType)
                ?? throw new Exception("не удалось создать объект WScript.Shell");
            shortcut = shellType.InvokeMember("CreateShortcut",
                System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath })
                ?? throw new Exception("не удалось открыть ярлык");
            // Свойства IDispatch обращаются по имени диспетча (без префикса get_).
            var target = (string)shellType.InvokeMember("TargetPath",
                System.Reflection.BindingFlags.GetProperty, null, shortcut, null)!;
            var workingDir = (string)shellType.InvokeMember("WorkingDirectory",
                System.Reflection.BindingFlags.GetProperty, null, shortcut, null)!;
            var icon = (string)shellType.InvokeMember("IconLocation",
                System.Reflection.BindingFlags.GetProperty, null, shortcut, null)!;
            return new ShortcutInfo(target ?? "", workingDir ?? "", icon ?? "");
        }
        finally
        {
            try { if (shortcut is not null) System.Runtime.InteropServices.Marshal.ReleaseComObject(shortcut); } catch { }
            try { if (shell is not null) System.Runtime.InteropServices.Marshal.ReleaseComObject(shell); } catch { }
        }
    }

    // ------------------------------------------------------------------ подтверждение остановки

    static async Task ScenarioStopConfirmationPolicy()
    {
        // Подтверждение «Остановить» требуется только когда есть что останавливать:
        // загруженная модель или идущие загрузка/выгрузка. В свободных состояниях
        // контроллер лишь сообщает «останавливать нечего» — диалог не нужен.
        var loaded = new HealthSnapshot { Service = "basalt", Model = ModelAlias, Loaded = true };
        var unloaded = new HealthSnapshot { Service = "basalt", Model = ModelAlias, Loaded = false };

        Check(StopConfirmationPolicy.RequiresConfirmation(LauncherPhase.Ready, loaded),
            "загруженная модель — подтверждение обязательно");
        Check(StopConfirmationPolicy.RequiresConfirmation(LauncherPhase.Ready, null),
            "фаза Ready без снимка — подтверждение обязательно");
        Check(StopConfirmationPolicy.RequiresConfirmation(LauncherPhase.LoadingModel, null),
            "идущая загрузка — подтверждение обязательно");
        Check(StopConfirmationPolicy.RequiresConfirmation(LauncherPhase.UnloadingModel, null),
            "идущая выгрузка — подтверждение обязательно");
        Check(StopConfirmationPolicy.RequiresConfirmation(LauncherPhase.Unloaded, loaded),
            "снимок loaded=true важнее фазы");

        Check(!StopConfirmationPolicy.RequiresConfirmation(LauncherPhase.Unloaded, unloaded),
            "модель выгружена — подтверждение не требуется");
        Check(!StopConfirmationPolicy.RequiresConfirmation(LauncherPhase.ServerDown, null),
            "сервер не отвечает — останавливать нечего");
        Check(!StopConfirmationPolicy.RequiresConfirmation(LauncherPhase.Initializing, null),
            "первичная проверка — подтверждение не требуется");
        Check(!StopConfirmationPolicy.RequiresConfirmation(LauncherPhase.OperationFailed, null),
            "ошибка операции — подтверждение не требуется");
        await Task.CompletedTask;
    }

    // ------------------------------------------------------------------ живая проверка (только чтение)

    static async Task<int> LiveCheckAsync()
    {
        var configPath = FindProjectConfig();
        if (configPath is null)
        {
            Console.WriteLine("Файл basalt-profile.local.json не найден.");
            return 2;
        }

        var profile = BasaltProfile.Load(configPath);
        Console.WriteLine($"Профиль: {configPath}");
        Console.WriteLine($"Адрес Harness: {profile.HarnessAddress}");

        using var client = new BasaltClient(profile);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var probe = await client.ProbeHealthAsync(cts.Token);

        Console.WriteLine($"Тип ответа: {probe.Kind}");
        if (probe.Snapshot is null)
        {
            Console.WriteLine($"Ошибка: {probe.Error}");
            return 2;
        }

        var s = probe.Snapshot;
        Console.WriteLine($"service={s.Service}");
        Console.WriteLine($"model={s.Model}");
        Console.WriteLine($"loaded={s.Loaded}");
        Console.WriteLine($"loading={s.Loading}");
        Console.WriteLine($"percent={(s.Percent?.ToString() ?? "null")}");
        Console.WriteLine($"max_context={(s.MaxContext?.ToString() ?? "null")}");
        Console.WriteLine($"images={(s.Images?.ToString() ?? "null")}");

        var verdict = s.Verify(profile);
        Console.WriteLine($"Сверка с контрактом: {verdict}");
        return verdict == HealthVerdict.Ok ? 0 : 2;
    }

    // ------------------------------------------------------------------ вспомогательное

    static QwenController CreateController(BasaltProfile profile) =>
        new(profile, new BasaltClient(profile), Fast);

    static QwenController CreateController(BasaltProfile profile, QwenControllerOptions options) =>
        new(profile, new BasaltClient(profile), options);

    static void CopyAsset(string name, string destDir)
    {
        var asset = Path.Combine(AppContext.BaseDirectory, "assets", name);
        Check(File.Exists(asset), $"ассет заглушки не найден: {asset}");
        File.Copy(asset, Path.Combine(destDir, name), overwrite: true);
    }

    static async Task WaitForConditionAsync(Func<bool> condition, int timeoutMs, string failMessage)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(40);
        }
        throw new Exception(failMessage);
    }

    static BasaltProfile TestProfile(int port, string launcherPath = "", string[]? launcherArgs = null) => new()
    {
        BaseUrl = $"http://127.0.0.1:{port}",
        Model = ModelAlias,
        MaxContext = 500000,
        HarnessProfile = "тестовый",
        LauncherPath = launcherPath,
        LauncherArgs = launcherArgs ?? [],
        LauncherExecutable = "pwsh.exe",
    };

    static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    static string? FindProjectConfig(string name = BasaltProfile.FileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    static async Task WaitForPhaseAsync(QwenController controller, LauncherPhase phase, int timeoutMs = 8000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (controller.Current.Phase == phase) return;
            await Task.Delay(50);
        }

        var current = controller.Current;
        throw new Exception(
            $"фаза {phase} не достигнута; текущая: {current.Phase} ({current.Headline}; {current.ErrorReason})");
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    sealed class StateCollector
    {
        readonly List<UiState> _states = new();
        readonly object _lock = new();

        public void Attach(QwenController controller) => controller.StateChanged += OnState;

        void OnState(UiState state)
        {
            lock (_lock) _states.Add(state);
        }

        public List<UiState> All { get { lock (_lock) return [.. _states]; } }
    }
}
