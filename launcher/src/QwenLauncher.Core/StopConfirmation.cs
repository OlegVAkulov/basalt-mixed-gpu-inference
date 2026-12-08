namespace QwenLauncher.Core;

/// <summary>
/// Политика подтверждения команды «Остановить»: подтверждение требуется только
/// когда останавливать есть что — модель загружена или идёт загрузка/выгрузка.
/// В свободных состояниях контроллер лишь сообщает «останавливать нечего»,
/// лишний диалог там не нужен. Решение принимается по фазе и снимку /health.
/// </summary>
public static class StopConfirmationPolicy
{
    public static bool RequiresConfirmation(LauncherPhase phase, HealthSnapshot? snapshot)
    {
        if (snapshot?.Loaded == true) return true;
        return phase is LauncherPhase.Ready
            or LauncherPhase.LoadingModel
            or LauncherPhase.UnloadingModel;
    }
}