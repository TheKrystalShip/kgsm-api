using TheKrystalShip.Api.Contracts;
using TheKrystalShip.KGSM.Api.Engine;
using TheKrystalShip.Api.Services.Audit;
using TheKrystalShip.Api.Services.Auth;
using TheKrystalShip.KGSM.ComponentSurface;
using TheKrystalShip.KGSM.Engine.Contracts.Invocation;
using TheKrystalShip.KGSM.Engine.Contracts.Reports;

namespace TheKrystalShip.Api.Services.Leaves;

/// <summary>
/// The engine's settings on the panel's leaf-config contract: <c>GET</c> and <c>PUT</c> at
/// <c>/hosts/{id}/services/kgsm/config</c> answer with the same <see cref="ComponentConfigView"/> and
/// <see cref="ComponentConfigUpdate"/> every leaf uses.
/// </summary>
/// <remarks>
/// The engine is no unit, so there is no override file, no restart and no health canary: a change is the engine
/// writing its own settings file (<c>engine config set</c>, run through <see cref="EngineBackend.Cli"/> as the
/// caller) and applies the next time the engine runs. The fields are the engine's generated descriptor, and a
/// field's engine key is its <c>env</c> name with <c>__</c> read as <c>:</c>. Reads come from the engine core.
/// The engine has no unset, so resetting a key stores its declared default.
/// </remarks>
public sealed class EngineSettingsEditor(
    LeafConfigCatalog catalog, EngineBackend engine, ApiJournal journal, ApiOptions options)
{
    /// <summary>The id the engine's config descriptor declares.</summary>
    public const string DescriptorId = "engine";

    /// <summary>The settings as a config view, or null when this host has no engine or no descriptor for it.</summary>
    public ComponentConfigView? View()
    {
        if (!options.KgsmProvisioned || catalog.Identity(DescriptorId) is not { } identity
            || catalog.For(DescriptorId) is not { } fields)
            return null;

        Dictionary<string, EngineSetting> current = engine.Reader.SettingValues()
            .ToDictionary(s => s.Key, StringComparer.OrdinalIgnoreCase);

        var dtos = new List<ComponentConfigField>(fields.Count);
        foreach (LeafConfigFieldDef f in fields)
        {
            current.TryGetValue(SettingKey(f), out EngineSetting? setting);
            bool overridden = setting?.Source == SettingSource.User;
            bool floor = setting?.Source == SettingSource.Environment;

            dtos.Add(new ComponentConfigField(
                f.Key, f.EnvName, f.Label, f.Description, f.Type, f.Enum,
                IsSecret: false, Overridden: overridden,
                Value: overridden ? setting!.Value : null, Default: f.Default,
                Set: null, Fingerprint: null,
                Floor: floor ? setting!.Value : null, Effective: setting?.Value,
                Source: setting is null ? ComponentConfigSource.Unknown
                    : overridden ? ComponentConfigSource.Override
                    : floor ? ComponentConfigSource.Floor
                    : ComponentConfigSource.Default,
                Group: f.Group, Risk: f.Risk, Unit: f.Unit, Min: f.Min, Max: f.Max,
                PairedApiKey: f.PairedApiKey, DependsOn: f.DependsOn));
        }

        return new ComponentConfigView(
            ActionIds.EngineLeaf, identity.DisplayName, identity.Unit, dtos,
            [.. identity.Groups.OrderBy(g => g.Order).Select(g => new ComponentConfigGroup(g.Id, g.Label, g.Order))],
            Editable: true, EditableReason: null, ApplyMode: identity.ApplyMode, FromDescriptor: true);
    }

    /// <summary>Applies an update by running <c>engine config set</c> per key, naming the caller.</summary>
    public async Task<LeafConfigApplyResponse> ApplyAsync(
        ComponentConfigUpdate update, string? actor, string? origin, CancellationToken ct)
    {
        if (View() is null)
            return LeafConfigApplyResponse.BadRequest("the engine has no settings surface on this host");

        var changes = new List<(LeafConfigFieldDef Field, string Value)>();
        var resetKeys = new HashSet<string>(update.Reset ?? [], StringComparer.Ordinal);

        foreach ((string key, string value) in update.Values ?? new Dictionary<string, string>())
        {
            if (catalog.Field(DescriptorId, key) is not { } field)
                return LeafConfigApplyResponse.BadRequest($"unknown config key '{key}'");
            if (resetKeys.Contains(key))
                return LeafConfigApplyResponse.BadRequest($"key '{key}' is in both values and reset");

            changes.Add((field, value));
        }

        foreach (string key in resetKeys)
        {
            if (catalog.Field(DescriptorId, key) is not { } field)
                return LeafConfigApplyResponse.BadRequest($"unknown config key '{key}'");

            changes.Add((field, field.Default ?? string.Empty));
        }

        EngineCaller caller = EngineBackend.Caller(actor, origin);
        var applied = new List<string>();
        bool changed = false;

        foreach ((LeafConfigFieldDef field, string value) in changes)
        {
            EngineResult<SettingSetReport> result =
                await engine.Cli.SetSettingAsync(SettingKey(field), value, caller, ct).ConfigureAwait(false);

            if (!result.IsSuccess)
            {
                if (applied.Count > 0)
                    await AuditAsync(applied, ComponentConfigOutcome.Applied, actor, origin, ct).ConfigureAwait(false);

                string done = applied.Count == 0 ? string.Empty : $" Already applied: {string.Join(", ", applied)}.";
                return LeafConfigApplyResponse.BadRequest($"'{field.Key}': {result.Message}.{done}");
            }

            applied.Add(field.Key);
            changed |= result.Value!.Changed;
        }

        await AuditAsync(applied, changed ? ComponentConfigOutcome.Applied : ComponentConfigOutcome.Unchanged, actor, origin, ct)
            .ConfigureAwait(false);

        return LeafConfigApplyResponse.Ok(new ComponentConfigApplyResult(
            changed ? ComponentConfigOutcome.Applied : ComponentConfigOutcome.Unchanged,
            new ComponentConfigHealth(CapabilityStatus.Operational, null),
            changed ? $"Applied {applied.Count} change(s); the engine reads them the next time it runs." : "No changes to apply.",
            View()!));
    }

    // Key names only, never a value, as every other config line is audited.
    private Task AuditAsync(
        IReadOnlyList<string> keys, string outcome, string? actor, string? origin, CancellationToken ct) =>
        journal.ServiceConfigAsync(
            ActionIds.EngineLeaf, "KGSM", keys, outcome, actor ?? "", AuditMapping.NormalizeOrigin(origin), ct);

    private static string SettingKey(LeafConfigFieldDef field) => field.EnvName.Replace("__", ":", StringComparison.Ordinal);
}
