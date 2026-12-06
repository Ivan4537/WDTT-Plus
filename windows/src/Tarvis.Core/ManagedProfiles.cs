using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed partial class ManagedProfiles(IProfileVault vault, IRemoteGateway gateway, TimeProvider? time = null)
{
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly Dictionary<string, (DateTimeOffset At, RemoteAccessStatus Status)> cache = [];
    private readonly Dictionary<string, DateTimeOffset> attempts = [];
    private readonly Dictionary<string, RemoteRequestException> unavailable = [];
    private readonly SemaphoreSlim gate = new(1);
    private DateTimeOffset Now => clock.GetUtcNow();
    private static string Identity(ProfileStore store, int slot) => JsonSerializer.Serialize(new { store.DeviceId, slot,
        store.Profiles[slot].Binding, store.Profiles[slot].Revision, store.Profiles[slot].CapabilityKey, store.Profiles[slot].CapabilityUrl, store.Profiles[slot].Connection,
        store.Profiles[slot].Workers, store.Profiles[slot].Mode, store.Profiles[slot].ProxyPort, store.Profiles[slot].StreamOnly,
        store.Profiles[slot].Sni, store.Profiles[slot].Options, store.Profiles[slot].Routing, store.Profiles[slot].TrustedNetworks,
        store.Profiles[slot].VkTeams, store.Profiles[slot].TeamsProfileId, store.Profiles[slot].VkAuthorized, store.Profiles[slot].BrowserId, store.Profiles[slot].VkAccountId });
    public async Task<ProfileStore> ReceiveAsync(int slot, string link, CancellationToken token = default)
    {
        _ = RemoteDocuments.DocumentLink(link); Slot(slot);
        await gate.WaitAsync(token);
        try
        {
            var before = vault.Load();
            var delivery = await gateway.ReceiveAsync(link, Guid.Parse(before.DeviceId), Bindings(before), token);
            token.ThrowIfCancellationRequested();
            var candidate = Apply(before, slot, delivery); vault.Save(candidate);
            cache.Clear(); return candidate;
        }
        finally { gate.Release(); }
    }
    public async Task<RemoteAccessStatus> CheckAsync(int slot, bool force = false, CancellationToken token = default)
    {
        Slot(slot); await gate.WaitAsync(token);
        try { return await CheckCoreAsync(slot, force, token); }
        finally { gate.Release(); }
    }
    private async Task<RemoteAccessStatus> CheckCoreAsync(int slot, bool force, CancellationToken token)
    {
        var before = vault.Load(); var profile = Required(before, slot); string identity = Identity(before, slot);
        if (!force && cache.TryGetValue(identity, out var cached) && Now - cached.At is var age && age >= TimeSpan.Zero && age < TimeSpan.FromSeconds(30)) return cached.Status;
        if (attempts.TryGetValue(identity, out var attempted) && Now - attempted < TimeSpan.FromSeconds(5))
        {
            // A repeated start can reuse the failed check without issuing another request.
            if (unavailable.TryGetValue(identity, out var failure)) throw failure;
            throw new ProfileEditException("Подождите пять секунд после предыдущего запроса и проверьте профиль снова.");
        }
        attempts[identity] = Now; cache.Remove(identity); unavailable.Remove(identity);
        RemoteAccessStatus status;
        try { status = await gateway.StatusAsync(profile, Guid.Parse(before.DeviceId), token); }
        catch (RemoteRequestException error) when (error.Authoritative)
        {
            token.ThrowIfCancellationRequested();
            RevokeAccess(before, slot); throw;
        }
        catch (RemoteRequestException error) when (error.TemporarilyUnavailable)
        {
            token.ThrowIfCancellationRequested();
            unavailable[identity] = error; throw;
        }
        token.ThrowIfCancellationRequested();
        var candidate = ProfileEdits.Clone(before); var changed = candidate.Profiles[slot];
        changed.LastAllowConnect = status.AllowConnect;
        // The initial document can omit its revision. The status revision
        // alone must not invent an update, or preserve a false pending one.
        changed.PendingRevision = status.UpdateDocument.Length > 0 ? Math.Max(changed.Revision, status.Revision) : changed.Revision;
        changed.AccessCheckedAt = Now.ToUnixTimeSeconds();
        if (status.CachedAction != null) changed.CachedAction = status.CachedAction;
        if (status.Exchange != null) changed.Exchange = status.Exchange;
        try { vault.Save(candidate); }
        catch (ProfileConflictException)
        {
            if (!status.AllowConnect || changed.PendingRevision > changed.Revision)
                RememberStartRestriction(before, slot, status.AllowConnect, changed.PendingRevision);
            throw;
        }
        cache[identity] = (Now, status); return status;
    }
    private void RememberStartRestriction(ProfileStore before, int slot, bool allowed, long pendingRevision)
    {
        // An unrelated concurrent edit must not erase an explicit remote restriction.
        for (int attempt = 0; ; attempt++)
        {
            var current = vault.Load(); var old = before.Profiles[slot]; var p = current.Profiles[slot];
            if (current.DeviceId != before.DeviceId || !p.Managed || p.Binding != old.Binding ||
                p.CapabilityKey != old.CapabilityKey || p.CapabilityUrl != old.CapabilityUrl) return;
            if (!allowed) p.LastAllowConnect = false;
            p.PendingRevision = Math.Max(p.PendingRevision, pendingRevision);
            p.AccessCheckedAt = Now.ToUnixTimeSeconds();
            try { vault.Save(current); return; }
            catch (ProfileConflictException) when (attempt < 2) { }
        }
    }
    public async Task<ProfileStore> UpdateAsync(int slot, CancellationToken token = default)
    {
        Slot(slot); await gate.WaitAsync(token);
        try
        {
            var status = await CheckCoreAsync(slot, false, token);
            var before = vault.Load(); var profile = Required(before, slot);
            var update = ManagedUpdatePresentation.Create(profile, status);
            if (!update.Available) throw new ProfileEditException(update.Message, "managed_update");
            var delivery = await gateway.ReceiveAsync(status.UpdateDocument, Guid.Parse(before.DeviceId), Bindings(before), token);
            token.ThrowIfCancellationRequested();
            if (delivery.Kind != "update" || delivery.Revision < status.Revision) throw new ProfileEditException("Документ не соответствует ожидаемой редакции профиля.");
            var candidate = Apply(before, slot, delivery); vault.Save(candidate); cache.Clear();
            return candidate;
        }
        finally { gate.Release(); }
    }
    public async Task<StartRequest> PrepareStartAsync(int slot, CancellationToken token = default, bool forceAccess = false)
    {
        Slot(slot); await gate.WaitAsync(token);
        try
        {
            var before = vault.Load();
            token.ThrowIfCancellationRequested();
            if (!before.Profiles[slot].Managed) return RuntimeSettings.CreateStart(before, slot);
            RemoteAccessStatus status;
            try { status = await CheckCoreAsync(slot, forceAccess, token); }
            catch (RemoteRequestException error) when (error.TemporarilyUnavailable)
            {
                token.ThrowIfCancellationRequested();
                var saved = vault.Load(); var p = Required(saved, slot);
                VerifyStartIdentity(before, saved, slot);
                if (p.AccessCheckedAt <= 0 || !RemoteProfileRules.CanStart(true, p.LastAllowConnect, p.Revision, p.PendingRevision)) throw;
                // This permits only a connection attempt with previously confirmed settings.
                // The VPN server still authenticates the credential and enforces its expiry,
                // revocation and quotas using server time; a cached reply cannot extend access.
                return RuntimeSettings.CreateManagedStart(saved, slot);
            }
            token.ThrowIfCancellationRequested();
            var current = vault.Load(); var profile = Required(current, slot);
            VerifyStartIdentity(before, current, slot);
            if (!RemoteProfileRules.CanStart(true, status.AllowConnect && profile.LastAllowConnect == true, profile.Revision, profile.PendingRevision))
            {
                if (status.AllowConnect && (profile.PendingRevision > profile.Revision || status.UpdateDocument.Length > 0))
                {
                    var update = ManagedUpdatePresentation.Create(profile, status);
                    throw new ProfileEditException(update.Available
                        ? "Получены новые настройки подключения. Откройте «Доступ и хеши» и примените обновление перед подключением."
                        : update.Message, "managed_update");
                }
                string detail = Redaction(profile).Clean(string.Join(" ", new[] { status.Title, status.Message, status.Detail }.Where(x => !string.IsNullOrWhiteSpace(x))));
                throw new ProfileEditException((detail.Length > 0 ? detail + " " : "") + "Сервис пока не разрешает подключение. Откройте «Доступ и хеши», чтобы проверить состояние и доступные действия.", "managed_access");
            }
            return RuntimeSettings.CreateManagedStart(current, slot);
        }
        finally { gate.Release(); }
    }
    private static void VerifyStartIdentity(ProfileStore before, ProfileStore current, int slot)
    {
        if (Identity(before, slot) != Identity(current, slot)) throw new ProfileEditException("Профиль изменился во время проверки. Повторите подключение.", "profile_changed");
    }
    public async Task<RemoteLaunch> BeginAsync(int slot, CancellationToken token = default, bool? useContinuation = null)
    {
        Slot(slot); await gate.WaitAsync(token);
        try
        {
            var status = await CheckCoreAsync(slot, false, token);
            var before = vault.Load(); var profile = Required(before, slot);
            bool available = RemoteProfileRules.CanContinue(profile.ContinuationKey, profile.ContinuationUrl,
                status.ContinuationAvailable, status.ContinuationExpires > 0 ? status.ContinuationExpires : profile.ContinuationExpires, Now.ToUnixTimeSeconds());
            bool continuation = useContinuation ?? available;
            if (continuation ? !available : !status.ActionAvailable) throw new ProfileEditException("Сервис не предлагает выбранное действие для этого профиля. Проверьте доступ и выберите доступный способ.", "managed_access");
            var result = await gateway.BeginAsync(profile, Guid.Parse(before.DeviceId), continuation, token);
            token.ThrowIfCancellationRequested(); VerifyUnchanged(before, vault.Load());
            return result;
        }
        finally { gate.Release(); }
    }
    public async Task<string> CompleteAsync(int slot, RemoteLaunch launch, CancellationToken token = default, string? browserOwner = null)
    {
        Slot(slot); await gate.WaitAsync(token);
        try
        {
            var before = vault.Load(); Required(before, slot);
            if (browserOwner != null && before.Profiles[slot].BrowserId != browserOwner)
                throw new ProfileEditException("Профиль изменён. Результат прежнего окна не применяется.");
            if (launch.CompletionExpires <= Now.ToUnixTimeSeconds()) throw new ProfileEditException("Срок получения результата истёк. Обновите доступ.");
            var result = await gateway.CompleteAsync(launch, Guid.Parse(before.DeviceId), token);
            token.ThrowIfCancellationRequested(); VerifyUnchanged(before, vault.Load());
            if (result.State != "ready") return result.State;
            var delivery = await gateway.ReceiveAsync(result.Document, Guid.Parse(before.DeviceId), Bindings(before), token);
            token.ThrowIfCancellationRequested();
            if (delivery.Kind != "update") throw new ProfileEditException("Результат действия не является привязанным обновлением.");
            var candidate = Apply(before, slot, delivery); vault.Save(candidate); cache.Clear(); return "ready";
        }
        finally { gate.Release(); }
    }
    public void Forget(int slot)
    {
        Slot(slot); var current = vault.Load(); Required(current, slot);
        var candidate = ProfileEdits.Clone(current); candidate.Profiles[slot] = Profile.Empty(slot);
        vault.Save(candidate); cache.Clear();
    }
    private static void VerifyUnchanged(ProfileStore before, ProfileStore after)
    {
        if (before.DeviceId != after.DeviceId || before.StorageRevision != after.StorageRevision) throw new ProfileEditException("Профили изменены во время запроса. Перезагрузите их.");
    }
    private static IReadOnlyCollection<string> Bindings(ProfileStore store) => store.Profiles.Where(x => x.Managed && RemoteDocuments.Opaque(x.Binding)).Select(x => x.Binding).Distinct().ToArray();
    private static void Slot(int slot) { if (slot is < 0 or > 2) throw new ArgumentException(); }
    private static Profile Required(ProfileStore store, int slot)
    {
        var p = store.Profiles[slot];
        if (!p.Managed || !RemoteDocuments.Opaque(p.Binding) || !RemoteDocuments.Opaque(p.CapabilityKey) || !RemoteDocuments.ServiceUrl(p.CapabilityUrl)) throw new ProfileEditException("Выберите управляемый профиль с корректным разрешением доступа.");
        return p;
    }
    public static ProfileStore Apply(ProfileStore store, int slot, RemoteDelivery delivery)
    {
        store.Validate(); Slot(slot); var old = store.Profiles[slot];
        var candidate = ProfileEdits.Clone(store); var current = candidate.Profiles[slot];
        if (delivery.Kind == "update")
        {
            RemoteProfileRules.ValidateUpdate(old, delivery, old.Binding, old.Revision);
            var c = delivery.Connection!;
            if (c.Host.Length > 0) current.Connection.Host = c.Host;
            if (c.Password.Length > 0) current.Connection.Password = c.Password;
            current.Connection.Hashes = c.Hashes; current.Connection.DtlsPort = c.DtlsPort;
            current.Connection.WgPort = c.WgPort; current.Connection.LocalPort = c.LocalPort;
            if (c.Name.Length > 0) current.Name = c.Name;
        }
        else if (delivery.Kind == "base")
        {
            if (delivery.Connection == null || delivery.Connection.Hashes.Length > 0 || !RemoteDocuments.Opaque(delivery.CapabilityBinding) ||
                !RemoteDocuments.Opaque(delivery.CapabilityKey) || !RemoteDocuments.ServiceUrl(delivery.CapabilityUrl)) throw new ProfileEditException("Получен неполный управляемый профиль.");
            if (old.Managed && old.Binding != delivery.CapabilityBinding) throw new ProfileEditException("Сначала явно удалите прежний управляемый профиль.");
            if (old.Managed && delivery.Revision > 0 && delivery.Revision < old.Revision) throw new ProfileEditException("Получен устаревший профиль.");
            current = new Profile { Slot = slot, Name = delivery.Connection.Name,
                Connection = JsonSerializer.Deserialize<ConnectionSettings>(JsonSerializer.Serialize(delivery.Connection))!, Managed = true,
                Revision = old.Managed ? old.Revision : 0,
                BrowserId = old.Managed && old.Binding == delivery.CapabilityBinding ? old.BrowserId : "",
                VkTeams = !old.Managed || old.VkTeams,
                TeamsProfileId = old.Managed && old.Binding == delivery.CapabilityBinding ? old.TeamsProfileId : Guid.NewGuid().ToString("D"),
                VkAccountNoticeShown = old.Managed && old.Binding == delivery.CapabilityBinding && old.VkAccountNoticeShown,
                VkAuthorized = old.Managed && old.Binding == delivery.CapabilityBinding && old.VkAuthorized,
                VkAccountId = old.Managed && old.Binding == delivery.CapabilityBinding ? old.VkAccountId : "",
                VkPowerWarningShown = old.Managed && old.Binding == delivery.CapabilityBinding && old.VkPowerWarningShown };
            candidate.Profiles[slot] = current;
            if (old.Managed && old.Connection.Host == current.Connection.Host && old.Connection.Password == current.Connection.Password)
                current.Connection.Hashes = old.Connection.Hashes;
            current.Binding = delivery.CapabilityBinding;
        }
        else
        {
            if (!old.Managed || delivery.Kind != "attachment" || delivery.Binding != old.Binding) throw new ProfileEditException("Разрешение относится к другому профилю.");
        }
        if (store.Profiles.Any(x => x.Slot != slot && x.Managed && x.Binding == current.Binding)) throw new ProfileEditException("Этот управляемый профиль уже сохранён в другом слоте.");
        if (delivery.CapabilityKey.Length > 0)
        {
            if (delivery.CapabilityBinding != current.Binding) throw new ProfileEditException("Разрешение не совпало с привязкой профиля.");
            current.CapabilityKey = delivery.CapabilityKey; current.CapabilityUrl = delivery.CapabilityUrl;
        }
        if (delivery.Kind != "update")
        { current.ContinuationKey = delivery.ContinuationKey; current.ContinuationUrl = delivery.ContinuationUrl; current.ContinuationExpires = delivery.ContinuationExpires; }
        current.Revision = Math.Max(current.Revision, delivery.Revision);
        current.PendingRevision = Math.Max(current.Revision, current.PendingRevision);
        current.LastAllowConnect = delivery.InitialStatus?.AllowConnect; current.AccessCheckedAt = 0;
        if (delivery.CachedAction != null) current.CachedAction = delivery.CachedAction;
        if (delivery.Exchange != null) current.Exchange = delivery.Exchange;
        int workerLimit = delivery.MaxWorkers > 0 ? delivery.MaxWorkers : current.Connection.MaxWorkers;
        if (delivery.Kind == "base")
        {
            // Only a newly added profile adopts the server's full allowance.
            // Reopening its original link must keep the owner's saved choice.
            if (old.Managed)
            {
                current.Workers = old.Workers;
                if (workerLimit <= 0) workerLimit = old.Connection.MaxWorkers;
            }
            else if (workerLimit > 0) current.Workers = workerLimit;
        }
        if (workerLimit > 0) { current.Connection.MaxWorkers = workerLimit; current.Workers = Math.Min(current.Workers, workerLimit); }
        current.Server = null; ProfileEdits.ValidateDraft(current); return candidate;
    }
    public static string Describe(Profile profile, RemoteAccessStatus status)
    {
        var redactor = Redaction(profile);
        return string.Join('\n', new[] { status.Title, status.Message, status.Detail,
            status.AllowConnect ? "Сервис разрешает подключение." : "Сервис не разрешает подключение.",
            profile.Revision > 0 ? $"Редакция сохранённых настроек: {profile.Revision}." : "",
            ManagedUpdatePresentation.Create(profile, status) is { Required: true } update ? update.Message : "", status.ActionAvailable ? status.ActionLabel : ""
        }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(redactor.Clean));
    }
}
