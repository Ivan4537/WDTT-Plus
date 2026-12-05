namespace Tarvis.Admin;

internal static class ServerManagementScripts
{
    internal static string Restart(DeployPaths? paths = null)
    {
        paths ??= new();
        string manual = System.IO.Path.GetDirectoryName(paths.Ownership) + "/transaction";
        return "LOCK=" + DeployScripts.Quote(paths.Lock) + "\nAPP_TRANSACTION=" + DeployScripts.Quote(paths.Backup) + "\nMANUAL_TRANSACTION=" + DeployScripts.Quote(manual) + "\n" + """
            set -eu
            umask 077
            wdtt_management_blocked() {
                printf '%s\n' '{"ok":false,"code":"operation_in_progress","message":"Операция сервера ещё выполняется или требует завершения. Завершите обновление или восстановление и обновите состояние. Данные не изменены."}'
                exit 75
            }
            [ ! -L "$LOCK" ] || wdtt_management_blocked
            if [ ! -e "$LOCK" ]; then (set -C; : > "$LOCK") 2>/dev/null || true; fi
            [ -f "$LOCK" ] && [ ! -L "$LOCK" ] && [ "$(stat -c %h "$LOCK")" = 1 ] &&
                [ "$(stat -c %u "$LOCK")" = "$(id -u)" ] || wdtt_management_blocked
            exec 9<"$LOCK"
            flock -n 9 || wdtt_management_blocked
            for wdtt_pending in "$APP_TRANSACTION" "$MANUAL_TRANSACTION"; do
                [ ! -e "$wdtt_pending" ] && [ ! -L "$wdtt_pending" ] || wdtt_management_blocked
            done
            systemctl restart wdtt
            """ + "\n";
    }
}
