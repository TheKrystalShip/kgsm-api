using Microsoft.Extensions.Logging;
using TheKrystalShip.KGSM.Core.Models;
using TheKrystalShip.KGSM.Engine;
using TheKrystalShip.KGSM.Engine.Blueprints;
using TheKrystalShip.KGSM.Engine.Contracts.Blueprints;
using TheKrystalShip.KGSM.Engine.Contracts.Network;
using TheKrystalShip.KGSM.Engine.Contracts.Reports;
using TheKrystalShip.KGSM.Engine.Network;
using ContractsBlueprint = TheKrystalShip.KGSM.Engine.Contracts.Blueprints.Blueprint;
using ContractsLibrary = TheKrystalShip.KGSM.Engine.Contracts.Libraries.Library;

namespace TheKrystalShip.KGSM.Api.Engine;

/// <summary><see cref="IBlueprintService"/> over the engine core's blueprint catalog.</summary>
public sealed class EngineBlueprintService(EngineBackend engine, ILogger<EngineBlueprintService> logger) : IBlueprintService
{
    public List<string> List() => [.. Listing().Select(b => b.Key)];

    public List<string> ListDefault() =>
        [.. Listing().Where(b => b.Tier == TheKrystalShip.KGSM.Engine.Contracts.Events.BlueprintTier.System).Select(b => b.Key)];

    public List<string> ListCustom() =>
        [.. Listing().Where(b => b.Tier == TheKrystalShip.KGSM.Engine.Contracts.Events.BlueprintTier.User).Select(b => b.Key)];

    public Dictionary<string, Blueprint> ListDetailed()
    {
        var all = new Dictionary<string, Blueprint>(StringComparer.Ordinal);
        foreach (BlueprintListing listing in Listing())
        {
            if (listing.Blueprint is { } blueprint) all[listing.Key] = ToBlueprint(blueprint);
        }

        return all;
    }

    public Blueprint? GetInfo(string blueprintName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blueprintName);
        if (!BlueprintParser.IsValidName(blueprintName)) return null;
        return engine.Reader.ReadBlueprint(blueprintName)?.Blueprint is { } blueprint ? ToBlueprint(blueprint) : null;
    }

    public string? FindPath(string blueprintName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blueprintName);
        return BlueprintParser.IsValidName(blueprintName) ? engine.Reader.FindBlueprint(blueprintName).Resolved : null;
    }

    public BlueprintResolution? FindAll(string blueprintName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blueprintName);
        if (!BlueprintParser.IsValidName(blueprintName)) return null;
        BlueprintResolution resolution = engine.Reader.FindBlueprint(blueprintName);
        return resolution.Resolved is null ? null : resolution;
    }

    public BlueprintValidation? Validate(string blueprintNameOrPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blueprintNameOrPath);
        string? path = blueprintNameOrPath.Contains('/', StringComparison.Ordinal) || blueprintNameOrPath.EndsWith(".yaml", StringComparison.Ordinal)
            ? Path.GetFullPath(blueprintNameOrPath)
            : BlueprintParser.IsValidName(blueprintNameOrPath) ? engine.Reader.FindBlueprint(blueprintNameOrPath).Resolved : null;

        if (path is null || !File.Exists(path))
        {
            logger.LogDebug("Blueprint {NameOrPath} resolves to no file to validate", blueprintNameOrPath);
            return null;
        }

        return engine.Reader.ValidateBlueprintFile(path);
    }

    public string GetScaffold() => engine.Reader.BlueprintTemplate();

    public BlueprintRequirements? BlueprintRequirements(string blueprintName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blueprintName);
        return BlueprintParser.IsValidName(blueprintName) ? engine.Reader.BlueprintRequirements(blueprintName) : null;
    }

    private IReadOnlyList<BlueprintListing> Listing()
    {
        try
        {
            return engine.Reader.Blueprints();
        }
        catch (EngineException ex)
        {
            logger.LogWarning(ex, "The blueprint catalog cannot be read");
            return [];
        }
    }

    public static Blueprint ToBlueprint(ContractsBlueprint blueprint)
    {
        string ports = blueprint.Native?.Ports
            ?? (blueprint.Container is { } container ? ComposePorts.Derive(container.Compose) : string.Empty);

        return new Blueprint
        {
            Name = blueprint.Name,
            Ports = [.. PortSpecs.Parse(ports).Select(EngineInstances.ToMapping)],
            BlueprintType = blueprint.Runtime == BlueprintRuntime.Container ? BlueprintType.Container : BlueprintType.Native,
            SteamAppId = blueprint.Native?.SteamAppId.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            ClientSteamAppId = blueprint.Native?.ClientSteamAppId.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            IsSteamAccountRequired = blueprint.Native?.IsSteamAccountRequired ?? false,
            ExecutableFile = blueprint.Native?.ExecutableFile ?? string.Empty,
            ExecutableSubdirectory = blueprint.Native?.ExecutableSubdirectory ?? string.Empty,
            ExecutableArguments = blueprint.Native?.ExecutableArguments ?? string.Empty,
            LevelName = blueprint.Native?.LevelName ?? string.Empty,
            StopCommand = NullIfEmpty(blueprint.Native?.StopCommand),
            SaveCommand = NullIfEmpty(blueprint.Native?.SaveCommand),
            KickCommand = NullIfEmpty(blueprint.KickCommand),
            BanCommand = NullIfEmpty(blueprint.BanCommand),
            UnbanCommand = NullIfEmpty(blueprint.UnbanCommand),
            Metadata = new Api.Engine.BlueprintMetadata
            {
                DisplayName = blueprint.Metadata.DisplayName,
                Description = blueprint.Metadata.Description,
                RawgSlug = blueprint.Metadata.RawgSlug,
                MaxPlayers = blueprint.Metadata.MaxPlayers,
                MinRamMb = blueprint.Metadata.MinRamMb,
                RecommendedRamMb = blueprint.Metadata.RecommendedRamMb,
                BaseDiskMb = blueprint.Metadata.BaseDiskMb,
            },
        };
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}

/// <summary><see cref="ILibraryService"/>: libraries read by the core, changed by the binary.</summary>
public sealed class EngineLibraryService(EngineBackend engine) : ILibraryService
{
    public List<Library>? List()
    {
        try
        {
            return
            [
                .. engine.Reader.LibraryList().Select(l => new Library
                {
                    Name = l.Name,
                    Path = l.Path,
                    State = l.State,
                    FreeBytes = l.FreeBytes,
                    TotalBytes = l.TotalBytes,
                    InstanceCount = l.InstanceCount,
                }),
            ];
        }
        catch (EngineException)
        {
            return null;
        }
    }

    public KgsmResult Add(string path, string? name = null, string? actor = null, string? origin = null)
    {
        string libraryName = name ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return EngineBackend.Outcome(
            engine.Cli.AddLibraryAsync(libraryName, path, EngineBackend.Caller(actor, origin)).GetAwaiter().GetResult(),
            r => r.Name);
    }

    public KgsmResult Remove(string name, bool force = false, string? drainTo = null, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(
            engine.Cli.RemoveLibraryAsync(name, force, drainTo, EngineBackend.Caller(actor, origin)).GetAwaiter().GetResult(),
            r => r.Name);

    public KgsmResult Rename(string oldName, string newName, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(
            engine.Cli.RenameLibraryAsync(oldName, newName, EngineBackend.Caller(actor, origin)).GetAwaiter().GetResult(),
            r => r.Name);
}

/// <summary><see cref="IConfigService"/> over the engine's settings.</summary>
public sealed class EngineConfigService(EngineBackend engine) : IConfigService
{
    public string? Get(string key) => engine.Reader.SettingValue(key)?.Value;

    public Dictionary<string, string> List() =>
        engine.Reader.SettingValues().ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
}

/// <summary><see cref="INetworkService"/>: declared ports and their overlaps.</summary>
public sealed class EngineNetworkService(EngineBackend engine) : INetworkService
{
    public List<HostPort>? ListUsedPortsDetailed()
    {
        try
        {
            return
            [
                .. engine.Reader.ListeningPorts().Select(p => new HostPort { Port = p.Port, Protocol = p.Protocol, Process = p.Process }),
            ];
        }
        catch (EngineException)
        {
            return null;
        }
    }

    public List<Api.Engine.PortConflict>? FindConflictsDetailed()
    {
        try
        {
            var found = new List<Api.Engine.PortConflict>();
            foreach (TheKrystalShip.KGSM.Engine.Contracts.Network.PortConflict conflict in engine.Reader.PortConflicts())
            {
                string protocol = conflict.Protocol == PortProtocol.Udp ? "udp" : "tcp";
                for (int port = conflict.Start; port <= conflict.End; port++)
                {
                    for (int i = 0; i < conflict.Instances.Count; i++)
                    {
                        for (int j = i + 1; j < conflict.Instances.Count; j++)
                        {
                            found.Add(new Api.Engine.PortConflict
                            {
                                Kind = "instance",
                                Port = port,
                                Protocol = protocol,
                                Instance = conflict.Instances[i],
                                Other = conflict.Instances[j],
                            });
                        }
                    }
                }
            }

            return found;
        }
        catch (EngineException)
        {
            return null;
        }
    }
}
