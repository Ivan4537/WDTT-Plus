using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed class CachedActionSelection
{
    internal string Identity { get; }
    public CachedRemoteAction Action { get; }
    internal CachedActionSelection(string identity, CachedRemoteAction action) { Identity = identity; Action = action; }
    public override string ToString() => "CachedActionSelection [protected]";
}

public sealed class ExchangeSelection
{
    internal string Identity { get; }
    public RemoteProfileExchange Exchange { get; }
    internal ExchangeSelection(string identity, RemoteProfileExchange exchange) { Identity = identity; Exchange = exchange; }
    public override string ToString() => "ExchangeSelection [protected]";
}

public sealed partial class ManagedProfiles
{
    public static Redactor Redaction(Profile profile) => new(new[] { profile.CapabilityKey, profile.ContinuationKey,
        profile.CachedAction.Payload, profile.Exchange.SubmitToken, profile.Exchange.ActionToken, profile.Connection.Password,
        profile.Connection.Hashes }.Concat(profile.Connection.Hashes.Split(',')));
    public CachedActionSelection CachedAction(int slot)
    {
        Slot(slot); var store = vault.Load(); var p = Required(store, slot);
        if (!RemoteDocuments.Usable(p.CachedAction)) throw new ProfileEditException("Для этого профиля нет сохранённого действия при потере связи. Получите свежий профиль, когда связь восстановится.");
        return new(Identity(store, slot), p.CachedAction);
    }
    public void ValidateCachedAction(int slot, CachedActionSelection selection)
    {
        var current = CachedAction(slot);
        if (current.Identity != selection.Identity || JsonSerializer.Serialize(current.Action) != JsonSerializer.Serialize(selection.Action))
            throw new ProfileEditException("Профиль или сохранённое действие изменились. Повторите выбор действия.");
    }
    public ExchangeSelection SelectExchange(int slot)
    { Slot(slot); var store = vault.Load(); return new(Identity(store, slot), Required(store, slot).Exchange); }
    private static void VerifySelection(ProfileStore store, int slot, ExchangeSelection? selection)
    {
        if (selection != null && (Identity(store, slot) != selection.Identity || JsonSerializer.Serialize(store.Profiles[slot].Exchange) != JsonSerializer.Serialize(selection.Exchange)))
            throw new ProfileEditException("Профиль или разрешение обмена изменились. Повторите выбор действия.");
    }
    public async Task<RemoteProfileExchange> SubmitAsync(int slot, string completeValues, CancellationToken token = default, ExchangeSelection? selection = null)
    {
        Slot(slot);
        if (completeValues.Length > 4096) throw new ProfileEditException("Слишком большой набор значений.");
        string? normalized = VkHashes.Normalize(completeValues);
        if (normalized == null || normalized.Split(',', StringSplitOptions.RemoveEmptyEntries).Length > 4)
            throw new ProfileEditException("Введите полный набор от нуля до четырёх корректных хешей.");
        string[] values = normalized.Split(',', StringSplitOptions.RemoveEmptyEntries);
        await gate.WaitAsync(token);
        try
        {
            var before = vault.Load(); var p = Required(before, slot);
            VerifySelection(before, slot, selection); cache.Clear();
            if (!p.Exchange.SubmitAvailable || !RemoteDocuments.Opaque(p.Exchange.SubmitToken)) throw new ProfileEditException("Сервис не разрешил передачу значений этого профиля.");
            // A single explicit submission, including []; never merged with the previous set or retried.
            var exchange = await ActionRequestAsync(before, slot, () => gateway.SubmitAsync(p, Guid.Parse(before.DeviceId), values, token), token);
            token.ThrowIfCancellationRequested(); VerifyUnchanged(before, vault.Load());
            var candidate = ProfileEdits.Clone(before); candidate.Profiles[slot].Exchange = exchange;
            vault.Save(candidate); cache.Clear(); return exchange;
        }
        finally { gate.Release(); }
    }
    public async Task<ProfileStore> InvokeAsync(int slot, CancellationToken token = default, ExchangeSelection? selection = null)
    {
        Slot(slot); await gate.WaitAsync(token);
        try
        {
            var before = vault.Load(); var p = Required(before, slot);
            VerifySelection(before, slot, selection); cache.Clear();
            if (!p.Exchange.ActionAvailable || !RemoteDocuments.Opaque(p.Exchange.ActionToken)) throw new ProfileEditException("Сервис не предлагает действие обмена для этого профиля.");
            var link = await ActionRequestAsync(before, slot, () => gateway.InvokeAsync(p, Guid.Parse(before.DeviceId), token), token);
            token.ThrowIfCancellationRequested(); VerifyUnchanged(before, vault.Load());
            var delivery = await gateway.ReceiveAsync(link, Guid.Parse(before.DeviceId), Bindings(before), token);
            token.ThrowIfCancellationRequested();
            if (delivery.Kind != "update") throw new ProfileEditException("Действие не вернуло привязанное обновление профиля.");
            var candidate = Apply(before, slot, delivery); vault.Save(candidate); cache.Clear(); return candidate;
        }
        finally { gate.Release(); }
    }
    private async Task<T> ActionRequestAsync<T>(ProfileStore before, int slot, Func<Task<T>> call, CancellationToken token)
    {
        try { return await call(); }
        catch (RemoteRequestException error) when (error.Authoritative)
        {
            token.ThrowIfCancellationRequested();
            RevokeAccess(before, slot); throw;
        }
    }
    private void RevokeAccess(ProfileStore before, int slot)
    {
        cache.Clear();
        // Retry only a local CAS merge, never the HTTP action. Unrelated edits must not retain a denied capability.
        for (int attempt = 0; ; attempt++)
        {
            var current = vault.Load(); var old = before.Profiles[slot]; var p = current.Profiles[slot];
            if (current.DeviceId != before.DeviceId || !p.Managed || p.Binding != old.Binding ||
                p.CapabilityKey != old.CapabilityKey || p.CapabilityUrl != old.CapabilityUrl) return;
            p.LastAllowConnect = false; p.CachedAction = new(); p.Exchange = new(); p.AccessCheckedAt = Now.ToUnixTimeSeconds();
            try { vault.Save(current); return; }
            catch (ProfileEditException) when (attempt < 2) { }
        }
    }
}
