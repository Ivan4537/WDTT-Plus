using Tarvis.Protocol;

namespace Tarvis.Core;

public static class HashCheckPresentation
{
    public static bool HasResults(ServiceSnapshot? value) => value?.HashChecks is { Count: > 0 };
    public static bool CanStart(ServiceSnapshot? value) => value?.PendingCaptchas == 0 && value.HashCheckAvailableAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() &&
        value.State is "disconnected" or "hash_check_complete" or "error" or "user_interaction_required";

    public static string Availability(ServiceSnapshot? value) => value switch
    {
        null => "Дождитесь связи со службой подключения.",
        { State: "other_user_active" } => StatusText.Error("other_windows_user"),
        { PendingCaptchas: > 0 } => "Сначала завершите текущую CAPTCHA или остановите текущую операцию верхней кнопкой.",
        { State: "checking_hashes" } => "Проверка уже выполняется. Дождитесь результатов или остановите её верхней кнопкой.",
        _ when value.HashCheckAvailableAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds() => "Перед повторной проверкой нужна пауза до 30 секунд.",
        _ when ConnectionPresentation.CanStopRuntime(value) => HasResults(value)
            ? "Проверка ещё не завершена. Дождитесь её окончания или остановите верхней кнопкой."
            : "Для проверки сохранённых VK-хешей сначала отключите VPN или прокси TARVIS верхней кнопкой.",
        _ => "Проверяется доступность сохранённых VK-хешей. Новые хеши и звонки не создаются."
    };
}
