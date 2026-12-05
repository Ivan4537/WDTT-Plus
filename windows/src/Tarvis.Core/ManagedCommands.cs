using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed class ManagedCommands(IProfileVault vault, ManagedProfiles managed, TextReader input, TextWriter output, TextWriter errors,
    Func<RemoteLaunch, CancellationToken, Task<bool>>? open = null, Func<string, CancellationToken, Task<bool>>? copy = null)
{
    public const string Help = """
        Управляемые профили:
          managed receive N --stdin --replace      получить HTTPS-ссылку из stdin
          managed status N                        проверить доступ
          managed update N                        применить выданное обновление
          managed continue N --open-browser        продолжить действие в браузере
          managed continue N --open-browser --wait дождаться результата (до 3 минут)
          managed forget N --confirm              удалить только локальный профиль
          managed recovery N --copy --open-browser --confirm
                                                  скопировать сохранённое действие и открыть его
          managed exchange-send N --stdin --confirm передать полный набор 0..4 хешей
          managed exchange-apply N --confirm       выполнить выданное действие обмена
        N — 1..3. Ссылки и разрешения не выводятся в терминал.
        Сеть проверяется перед connect; при ожидаемом обновлении запуск блокируется.
        Неизвестный результат действия не вызывает автоматического повтора.
        """;
    public async Task<int> RunAsync(string[] args, CancellationToken token = default)
    {
        try
        {
            if (args is ["managed", "--help"]) { await output.WriteLineAsync(Help); return 0; }
            if (args.Length < 3 || args[0] != "managed" || args[2] is not ("1" or "2" or "3")) throw new ArgumentException();
            int slot = args[2][0] - '1';
            switch (args[1])
            {
                case "receive":
                    if (args is not [_, _, _, "--stdin", "--replace"]) throw new ArgumentException();
                    string link = await LocalDocuments.ReadTextAsync(input, 2048, true, token);
                    await managed.ReceiveAsync(slot, link, token); await output.WriteLineAsync("Управляемый профиль сохранён. Действующий туннель не изменён."); break;
                case "status":
                    if (args.Length != 3) throw new ArgumentException();
                    var status = await managed.CheckAsync(slot, force: true, token);
                    await output.WriteLineAsync(ManagedProfiles.Describe(vault.Load().Profiles[slot], status)); break;
                case "update":
                    if (args.Length != 3) throw new ArgumentException();
                    await managed.UpdateAsync(slot, token); await output.WriteLineAsync("Привязанное обновление сохранено. Для подключения выполните connect заново."); break;
                case "forget":
                    if (args is not [_, _, _, "--confirm"]) throw new ArgumentException();
                    managed.Forget(slot); await output.WriteLineAsync("Локальный профиль удалён. Привязка на сервисе не менялась."); break;
                case "exchange-send":
                    if (args is not [_, _, _, "--stdin", "--confirm"]) throw new ArgumentException();
                    string values = await LocalDocuments.ReadTextAsync(input, 4096, false, token);
                    await managed.SubmitAsync(slot, values, token);
                    await output.WriteLineAsync("Полный набор передан сервису. Локальное подключение не изменено; получите выданное обновление."); break;
                case "exchange-apply":
                    if (args is not [_, _, _, "--confirm"]) throw new ArgumentException();
                    await managed.InvokeAsync(slot, token);
                    await output.WriteLineAsync("Привязанное обновление обмена сохранено. Переподключитесь для его использования."); break;
                case "recovery":
                    if (args is not [_, _, _, "--copy", "--open-browser", "--confirm"] || copy == null || open == null) throw new ArgumentException();
                    var selection = managed.CachedAction(slot); managed.ValidateCachedAction(slot, selection);
                    token.ThrowIfCancellationRequested();
                    if (!await copy(selection.Action.Payload, token)) throw new ProfileEditException("Буфер обмена недоступен. Действие не открыто.");
                    managed.ValidateCachedAction(slot, selection); token.ThrowIfCancellationRequested();
                    if (!await open(new() { Url = selection.Action.Url, Fallback = selection.Action.Fallback }, token))
                        throw new ProfileEditException("Данные скопированы, но браузер не открылся. Новое действие не запрашивалось.");
                    await output.WriteLineAsync("Сохранённое действие скопировано и открыто. Продолжите на открытой странице; автоматических сетевых запросов не было."); break;
                case "continue":
                    if ((args is not [_, _, _, "--open-browser"] && args is not [_, _, _, "--open-browser", "--wait"]) || open == null) throw new ArgumentException();
                    var launch = await managed.BeginAsync(slot, token);
                    if (!await open(launch, token)) throw new ProfileEditException("Не удалось открыть браузер. Новое действие автоматически не запрашивалось.");
                    await output.WriteLineAsync("Действие открыто в браузере. После его завершения обновите профиль.");
                    if (args.Length == 5)
                    {
                        if (launch.CompletionKey.Length == 0) throw new ProfileEditException("Сервис не выдал способ получения результата. Используйте выданную после действия ссылку.");
                        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromMinutes(3));
                        try
                        {
                            while (true)
                            {
                                await Task.Delay(TimeSpan.FromSeconds(5), deadline.Token);
                                string result = await managed.CompleteAsync(slot, launch, deadline.Token);
                                if (result == "ready") { await output.WriteLineAsync("Результат получен и привязанное обновление сохранено."); return 0; }
                                if (result == "unavailable") throw new ProfileEditException("Результат больше недоступен. Обновите профиль.");
                            }
                        }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested)
                        { await output.WriteLineAsync("Результат пока не готов. Обновите доступ или откройте выданную ссылку."); return 3; }
                    }
                    break;
                default: throw new ArgumentException();
            }
            return 0;
        }
        catch (RemoteRequestException e) { await errors.WriteLineAsync(e.Message); return e.Authoritative ? 2 : 1; }
        catch (OperationCanceledException) { await errors.WriteLineAsync("Запрос отменён. Новое действие автоматически не выполнялось."); return 130; }
        catch (ProfileEditException e) { await errors.WriteLineAsync(e.Message); return 2; }
        catch (Exception e) when (e is ArgumentException or FormatException or System.Text.Json.JsonException)
        { await errors.WriteLineAsync("Проверьте ссылку и параметры. Справка: tarvisctl managed --help"); return 2; }
        catch { await errors.WriteLineAsync("Не удалось сохранить профиль или получить корректный ответ. Перезагрузите профили."); return 1; }
    }
}
