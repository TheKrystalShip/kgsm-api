namespace TheKrystalShip.KGSM.Api.Engine;

/// <summary>
/// The engine's instance surface as this API uses it: reads answered in-process by the engine core and
/// every change run through the one <c>kgsm</c> binary. A command's outcome is a <see cref="KgsmResult"/>:
/// the engine's exit code, with its message as <see cref="KgsmResult.Stdout"/> on success and
/// <see cref="KgsmResult.Stderr"/> on a refusal.
/// </summary>
public interface IInstanceService
{
    /// <summary>Every registered instance by id; empty when the roster cannot be read.</summary>
    Dictionary<string, Instance> GetAll();

    /// <summary>Every registered instance by id, or null when the read FAILED (never "zero instances").</summary>
    Dictionary<string, Instance>? GetAllOrNull();

    /// <summary>One instance by id or exact display name; null when none matches or its config cannot be read.</summary>
    Instance? GetInstanceInfo(string instanceName);

    InstanceRuntimeStatus? GetInstanceStatus(string instanceName);

    /// <summary>Every instance's status. <paramref name="fast"/> skips the walks that cost time in proportion to files.</summary>
    Dictionary<string, Reading<InstanceRuntimeStatus>> GetAllStatuses(bool fast = false);

    KgsmResult Install(string blueprintName, string? library = null, string? version = null, string? displayName = null, string? actor = null, string? origin = null, int? port = null, bool? start = null, string? id = null);

    KgsmResult Uninstall(string instanceName, string? actor = null, string? origin = null);

    KgsmResult Move(string instanceName, string library, bool skipSpaceCheck = false, string? actor = null, string? origin = null);

    ICollection<string> GetLogs(string instanceName, int maxLines = 10);

    Task<ICollection<string>> GetLogsAsync(string instanceName, int maxLines = 10, CancellationToken cancellationToken = default);

    KgsmResult GetStatus(string instanceName);

    KgsmResult GetInfo(string instanceName);

    bool IsActive(string instanceName);

    KgsmResult Start(string instanceName, string? actor = null, string? origin = null);

    KgsmResult Stop(string instanceName, string? actor = null, string? origin = null);

    KgsmResult Restart(string instanceName, string? actor = null, string? origin = null);

    KgsmResult GetInstalledVersion(string instanceName);

    KgsmResult GetLatestVersion(string instanceName);

    KgsmResult CheckUpdate(string instanceName, bool emit = false, string? actor = null, string? origin = null);

    KgsmResult Update(string instanceName, string? actor = null, string? origin = null);

    KgsmResult GetBackups(string instanceName);

    List<InstanceBackup> GetBackupsDetailed(string instanceName);

    KgsmResult CreateBackup(string instanceName, string? actor = null, string? origin = null,
        string? reason = null, string? retention = null);

    KgsmResult PinBackup(string instanceName, string backupName, string? actor = null, string? origin = null);

    KgsmResult UnpinBackup(string instanceName, string backupName, string? actor = null, string? origin = null);

    KgsmResult PruneBackups(string instanceName, int keepN, string? actor = null, string? origin = null);

    KgsmResult DeleteBackup(string instanceName, string backupName, string? actor = null, string? origin = null);

    KgsmResult RestoreBackup(string instanceName, string backupName, string? actor = null, string? origin = null);

    /// <summary>What id an install would use: the requested one when it is usable and free, else a generated one.</summary>
    KgsmResult GenerateId(string blueprintName, string? id = null);

    KgsmResult Save(string instanceName);

    KgsmResult SendInput(string instanceName, string command, string? actor = null, string? origin = null);

    KgsmResult Announce(string instanceName, string message, string? actor = null, string? origin = null);

    KgsmResult Kick(string instanceName, string target, string? actor = null, string? origin = null);

    KgsmResult Ban(string instanceName, string target, string? actor = null, string? origin = null);

    KgsmResult Unban(string instanceName, string target, string? actor = null, string? origin = null);

    KgsmResult FindConfigPath(string instanceName);

    KgsmResult GetInstanceConfigValue(string instanceName, string key);

    List<InstanceConfigEntry>? GetInstanceConfig(string instanceName, bool settableOnly = false);

    KgsmResult SetInstanceConfigValue(string instanceName, string key, string value, string? actor = null, string? origin = null);

    KgsmResult SetMaintenanceWindows(string instanceName, string packedWindows, string? author, string? actor = null, string? origin = null, string? authorName = null);

    KgsmResult SetDisplayName(string instanceId, string displayName, string? actor = null, string? origin = null);

    InstanceNoteResult SetInstanceNote(string instanceName, string body, string? actor = null, string? origin = null);
}

public interface ILifecycleService
{
    KgsmResult Start(string instanceName, string? actor = null, string? origin = null, bool force = false);

    KgsmResult Stop(string instanceName, string? actor = null, string? origin = null);

    KgsmResult Restart(string instanceName, string? actor = null, string? origin = null);

    KgsmResult GetStatus(string instanceName);

    bool IsActive(string instanceName);

    ICollection<string> GetLogs(string instanceName, int lines = 10);

    Task<ICollection<string>> GetLogsAsync(string instanceName, int lines = 10, CancellationToken cancellationToken = default);
}

public interface IBlueprintService
{
    /// <summary>Every blueprint name, a user file shadowing a system file of the same name.</summary>
    List<string> List();

    List<string> ListDefault();

    List<string> ListCustom();

    Dictionary<string, Blueprint> ListDetailed();

    Blueprint? GetInfo(string blueprintName);

    string? FindPath(string blueprintName);

    TheKrystalShip.KGSM.Engine.Contracts.Blueprints.BlueprintResolution? FindAll(string blueprintName);

    TheKrystalShip.KGSM.Engine.Contracts.Blueprints.BlueprintValidation? Validate(string blueprintNameOrPath);

    TheKrystalShip.KGSM.Engine.Contracts.Blueprints.BlueprintRequirements? BlueprintRequirements(string blueprintName);

    /// <summary>The engine's commented blueprint template, the starting point for a new blueprint.</summary>
    string? GetScaffold();
}

public interface ILibraryService
{
    List<Library>? List();

    KgsmResult Add(string path, string? name = null, string? actor = null, string? origin = null);

    KgsmResult Remove(string name, bool force = false, string? drainTo = null, string? actor = null, string? origin = null);

    KgsmResult Rename(string oldName, string newName, string? actor = null, string? origin = null);
}

/// <summary>The engine's settings, read in-process as <c>Section:Key</c>.</summary>
public interface IConfigService
{
    string? Get(string key);

    Dictionary<string, string> List();
}

/// <summary>The ports the engine knows about.</summary>
public interface INetworkService
{
    /// <summary>Ports the host's sockets hold; null because the engine does not scan sockets.</summary>
    List<HostPort>? ListUsedPortsDetailed();

    List<PortConflict>? FindConflictsDetailed();
}
