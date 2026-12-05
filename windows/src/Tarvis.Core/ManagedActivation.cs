using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed class ManagedImportResult(int slot, string kind, bool wasEmpty, RemoteAccessStatus? status)
{
    public int Slot { get; } = slot;
    public string Kind { get; } = kind;
    public bool WasEmpty { get; } = wasEmpty;
    public RemoteAccessStatus? Status { get; } = status;
    public override string ToString() => "ManagedImportResult [protected]";
}

public sealed partial class ManagedProfiles
{
    // First delivery is fetched once after explicit confirmation. A bound return
    // always goes to its own profile, regardless of the currently selected tab.
    public async Task<ManagedImportResult?> ReceiveActivationAsync(string link,
        Func<ProfileStore, RemoteDelivery, Task<int?>> chooseDestination, CancellationToken token = default)
    {
        _ = RemoteDocuments.DocumentLink(link);
        await gate.WaitAsync(token);
        try
        {
            var before = vault.Load();
            var delivery = await gateway.ReceiveAsync(link, Guid.Parse(before.DeviceId), Bindings(before), token);
            token.ThrowIfCancellationRequested(); VerifyUnchanged(before, vault.Load());
            string binding = delivery.Kind == "base" ? delivery.CapabilityBinding : delivery.Binding;
            int? slot = before.Profiles.FirstOrDefault(p => p.Managed && p.Binding == binding)?.Slot;
            if (slot == null)
            {
                if (delivery.Kind != "base")
                    throw new ProfileEditException("На этом компьютере нет профиля для полученного обновления. Верните исходный профиль или получите новую ссылку через сервис.");
                slot = await chooseDestination(ProfileEdits.Clone(before), delivery);
                token.ThrowIfCancellationRequested(); VerifyUnchanged(before, vault.Load());
                if (slot == null) return null;
            }
            Slot(slot.Value);
            bool empty = !ConnectionPresentation.HasConnection(before.Profiles[slot.Value]) && before.Profiles[slot.Value].Server == null;
            var candidate = Apply(before, slot.Value, delivery); candidate.SelectedSlot = slot.Value;
            vault.Save(candidate); cache.Clear();
            return new(slot.Value, delivery.Kind, empty, delivery.InitialStatus);
        }
        finally { gate.Release(); }
    }

    // Hashes entered by the owner are local connection input. Service credentials,
    // server parameters and access decisions cannot be edited through this path.
    public async Task SetLocalHashesAsync(int slot, string values, CancellationToken token = default, string? browserScope = null)
    {
        Slot(slot);
        if (values.Length > 4096) throw new ProfileEditException("Слишком большой набор VK-хешей.");
        string? normalized = VkHashes.Normalize(values);
        if (string.IsNullOrEmpty(normalized) || normalized.Split(',').Length > 4)
            throw new ProfileEditException("Введите от одного до четырёх VK-хешей или ссылок звонков.");
        await gate.WaitAsync(token);
        try
        {
            var before = vault.Load(); Required(before, slot);
            if (browserScope != null && VkAccountPolicy.Scope(before, slot) != browserScope) throw new ProfileConflictException();
            var candidate = ProfileEdits.Clone(before); candidate.Profiles[slot].Connection.Hashes = normalized;
            ProfileEdits.ValidateDraft(candidate.Profiles[slot]); vault.Save(candidate); cache.Clear();
        }
        finally { gate.Release(); }
    }
}
