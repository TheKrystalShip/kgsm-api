using System.Globalization;
using TheKrystalShip.KGSM.Core.Models;
using TheKrystalShip.KGSM.Engine;
using TheKrystalShip.KGSM.Engine.Contracts.Backups;
using TheKrystalShip.KGSM.Engine.Contracts.Blueprints;
using TheKrystalShip.KGSM.Engine.Contracts.Instances;
using TheKrystalShip.KGSM.Engine.Contracts.Invocation;
using TheKrystalShip.KGSM.Engine.Contracts.Operations;
using TheKrystalShip.KGSM.Engine.Contracts.Network;
using TheKrystalShip.KGSM.Engine.Instances;
using TheKrystalShip.KGSM.Engine.Reading;
using ContractsBackupReason = TheKrystalShip.KGSM.Engine.Contracts.Backups.BackupReason;
using ContractsBackupRetention = TheKrystalShip.KGSM.Engine.Contracts.Backups.BackupRetention;
using InstanceStatus = TheKrystalShip.KGSM.Engine.Contracts.Instances.InstanceStatus;

namespace TheKrystalShip.KGSM.Api.Engine;

/// <summary>
/// <see cref="IInstanceService"/> and <see cref="ILifecycleService"/> over the engine: every read is
/// answered by <see cref="EngineReader"/> and every change runs the <c>kgsm</c> binary through
/// <see cref="EngineCli"/>, so engine state has one writer. A read that cannot be answered is null or
/// empty, never a guess.
/// </summary>
public sealed class EngineInstanceService(EngineBackend engine) : IInstanceService, ILifecycleService
{
    private EngineReader Reader => engine.Reader;

    private EngineCli Cli => engine.Cli;

    // ── Reads ─────────────────────────────────────────────────────────────────────────────────

    public Dictionary<string, Instance> GetAll() => GetAllOrNull() ?? [];

    public Dictionary<string, Instance>? GetAllOrNull()
    {
        try
        {
            var all = new Dictionary<string, Instance>(StringComparer.Ordinal);
            foreach (InstanceDescription description in Reader.Instances())
            {
                if (EngineInstances.ToInstance(description, Reader.Settings.Cgroup) is { } instance)
                    all[description.Id] = instance;
            }

            return all;
        }
        catch (EngineException)
        {
            return null;
        }
    }

    public Instance? GetInstanceInfo(string instanceName)
    {
        ArgumentNullException.ThrowIfNull(instanceName);
        InstanceDescription? description = Find(instanceName);
        return description is null ? null : EngineInstances.ToInstance(description, Reader.Settings.Cgroup);
    }

    public InstanceRuntimeStatus? GetInstanceStatus(string instanceName)
    {
        ArgumentNullException.ThrowIfNull(instanceName);
        InstanceDescription? description = Find(instanceName);
        return description is null ? null : EngineInstances.ToStatus(Wait(Reader.StatusOfAsync(description)), description);
    }

    public Dictionary<string, Reading<InstanceRuntimeStatus>> GetAllStatuses(bool fast = false)
    {
        var all = new Dictionary<string, Reading<InstanceRuntimeStatus>>(StringComparer.Ordinal);
        try
        {
            IReadOnlyList<InstanceDescription> instances = Reader.Instances();
            InstanceStatus[] statuses = Wait(Task.WhenAll(instances.Select(i => Reader.StatusOfAsync(i, measureDisk: !fast))));
            for (int i = 0; i < instances.Count; i++)
                all[instances[i].Id] = Reading<InstanceRuntimeStatus>.Measured(EngineInstances.ToStatus(statuses[i], instances[i]));
        }
        catch (EngineException ex)
        {
            return new Dictionary<string, Reading<InstanceRuntimeStatus>>
            {
                [string.Empty] = Reading<InstanceRuntimeStatus>.Unavailable(ex.Message, ReadingCode.SourceError),
            };
        }

        return all;
    }

    public ICollection<string> GetLogs(string instanceName, int maxLines = 10) => Wait(GetLogsAsync(instanceName, maxLines));

    public async Task<ICollection<string>> GetLogsAsync(string instanceName, int maxLines = 10, CancellationToken cancellationToken = default)
    {
        LogTail? tail = await Reader.LogsAsync(instanceName, maxLines, cancellationToken).ConfigureAwait(false);
        return tail is null ? [] : [.. tail.Lines];
    }

    public KgsmResult GetStatus(string instanceName)
    {
        InstanceRuntimeStatus? status = GetInstanceStatus(instanceName);
        return status is null
            ? new KgsmResult(TheKrystalShip.KGSM.Engine.Contracts.ExitCodes.NotFound, string.Empty, $"No instance '{instanceName}' is registered.")
            : new KgsmResult(0, status.Status == true ? "active" : "inactive");
    }

    public KgsmResult GetInfo(string instanceName) =>
        Reader.InstanceInfo(instanceName) is null
            ? new KgsmResult(TheKrystalShip.KGSM.Engine.Contracts.ExitCodes.NotFound, string.Empty, $"No instance '{instanceName}' is registered.")
            : new KgsmResult(0, instanceName);

    public bool IsActive(string instanceName) => GetInstanceStatus(instanceName)?.Status == true;

    public KgsmResult GetInstalledVersion(string instanceName) => VersionOf(instanceName, installed: true);

    public KgsmResult GetLatestVersion(string instanceName) => VersionOf(instanceName, installed: false);

    private KgsmResult VersionOf(string instanceName, bool installed)
    {
        InstanceRuntimeStatus? status = GetInstanceStatus(instanceName);
        string? version = installed ? status?.Version.Current : status?.Version.Latest;
        return string.IsNullOrEmpty(version)
            ? new KgsmResult(TheKrystalShip.KGSM.Engine.Contracts.ExitCodes.Failure, string.Empty, "the version is not known")
            : new KgsmResult(0, version);
    }

    public KgsmResult GetBackups(string instanceName)
    {
        BackupListing? listing = Reader.Backups(instanceName);
        return listing is null
            ? new KgsmResult(TheKrystalShip.KGSM.Engine.Contracts.ExitCodes.NotFound, string.Empty, $"No backups can be listed for '{instanceName}'.")
            : new KgsmResult(0, string.Join('\n', listing.Backups.Select(b => b.Id)));
    }

    public List<InstanceBackup> GetBackupsDetailed(string instanceName)
    {
        BackupListing? listing = Reader.Backups(instanceName);
        return listing is null ? [] : [.. listing.Backups.Select(EngineInstances.ToBackup)];
    }

    public KgsmResult FindConfigPath(string instanceName) =>
        Find(instanceName) is { } found
            ? new KgsmResult(0, found.Layout.ConfigFile)
            : new KgsmResult(TheKrystalShip.KGSM.Engine.Contracts.ExitCodes.NotFound, string.Empty, $"No instance '{instanceName}' is registered.");

    public KgsmResult GetInstanceConfigValue(string instanceName, string key)
    {
        List<InstanceConfigEntry>? entries = GetInstanceConfig(instanceName);
        InstanceConfigEntry? entry = entries?.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.Ordinal));
        return entry is null
            ? new KgsmResult(TheKrystalShip.KGSM.Engine.Contracts.ExitCodes.NotFound, string.Empty, $"'{instanceName}' has no config key '{key}'.")
            : new KgsmResult(0, entry.Value);
    }

    public List<InstanceConfigEntry>? GetInstanceConfig(string instanceName, bool settableOnly = false)
    {
        IReadOnlyList<ConfigEntry>? entries = Reader.ConfigEntries(Find(instanceName)?.Id ?? instanceName);
        if (entries is null) return null;

        return
        [
            .. entries
                .Where(e => !settableOnly || e.Settable)
                .Select(e => new InstanceConfigEntry { Key = EngineKeys.ToWire(e.Key), Settable = e.Settable, Value = e.Value ?? string.Empty }),
        ];
    }

    public KgsmResult GenerateId(string blueprintName, string? id = null)
    {
        HashSet<string> taken = [.. Reader.Instances().Select(i => i.Id)];

        if (id is not null)
        {
            if (!InstanceIds.IsValid(id))
                return new KgsmResult(TheKrystalShip.KGSM.Engine.Contracts.ExitCodes.Failure, string.Empty, $"'{id}' is not a usable instance id");
            return taken.Contains(id)
                ? new KgsmResult(TheKrystalShip.KGSM.Engine.Contracts.ExitCodes.Failure, string.Empty, $"An instance '{id}' already exists")
                : new KgsmResult(0, id);
        }

        string? generated = InstanceIds.Generate(blueprintName, Reader.Settings.Instances.IdSuffixLength, taken.Contains);
        return generated is null
            ? new KgsmResult(TheKrystalShip.KGSM.Engine.Contracts.ExitCodes.Failure, string.Empty, $"No free instance id exists for '{blueprintName}'")
            : new KgsmResult(0, generated);
    }

    // ── Changes ───────────────────────────────────────────────────────────────────────────────

    public KgsmResult Install(string blueprintName, string? library = null, string? version = null, string? displayName = null, string? actor = null, string? origin = null, int? port = null, bool? start = null, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(blueprintName);
        return EngineBackend.Outcome(
            Wait(Cli.InstallAsync(blueprintName, id, displayName, library, version, start == true, port: port, caller: EngineBackend.Caller(actor, origin))),
            report => $"{report.Id} installed");
    }

    public KgsmResult Uninstall(string instanceName, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Wait(Cli.UninstallAsync(instanceName, force: true, caller: EngineBackend.Caller(actor, origin))), r => $"{r.Id} uninstalled");

    public KgsmResult Move(string instanceName, string library, bool skipSpaceCheck = false, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Wait(Cli.MoveAsync(instanceName, library, EngineBackend.Caller(actor, origin))), _ => $"{instanceName} moved to {library}");

    public KgsmResult Start(string instanceName, string? actor = null, string? origin = null) =>
        Start(instanceName, actor, origin, force: false);

    public KgsmResult Start(string instanceName, string? actor, string? origin, bool force) =>
        EngineBackend.Outcome(Wait(Cli.StartAsync(instanceName, force, EngineBackend.Caller(actor, origin))), r => r.Message ?? "started");

    public KgsmResult Stop(string instanceName, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Wait(Cli.StopAsync(instanceName, EngineBackend.Caller(actor, origin))), r => r.Message ?? "stopped");

    public KgsmResult Restart(string instanceName, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Wait(Cli.RestartAsync(instanceName, caller: EngineBackend.Caller(actor, origin))), r => r.Message ?? "restarted");

    public KgsmResult CheckUpdate(string instanceName, bool emit = false, string? actor = null, string? origin = null)
    {
        var result = Wait(Cli.CheckUpdateAsync(instanceName, emit, EngineBackend.Caller(actor, origin)));
        // An unknown answer exits 1 and still prints its report; it is the report that says "unknown".
        return result.Value is { } report
            ? new KgsmResult(result.ExitCode, report.Outcome, result.IsSuccess ? string.Empty : result.Message)
            : EngineBackend.Outcome(result);
    }

    public KgsmResult Update(string instanceName, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Wait(Cli.UpdateAsync(instanceName, EngineBackend.Caller(actor, origin))), r => r.Outcome);

    public KgsmResult CreateBackup(string instanceName, string? actor = null, string? origin = null, string? reason = null, string? retention = null)
    {
        ContractsBackupReason why = reason switch
        {
            "scheduled" => ContractsBackupReason.Scheduled,
            "pre-update" => ContractsBackupReason.PreUpdate,
            "pre-restore" => ContractsBackupReason.PreRestore,
            "incident" => ContractsBackupReason.Incident,
            _ => ContractsBackupReason.Manual,
        };

        return EngineBackend.Outcome(
            Wait(Cli.CreateBackupAsync(
                instanceName, why, retention == "pinned" ? ContractsBackupRetention.Pinned : ContractsBackupRetention.Prunable,
                EngineBackend.Caller(actor, origin))),
            r => r.Backup.Id);
    }

    public KgsmResult PinBackup(string instanceName, string backupName, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Wait(Cli.PinBackupAsync(instanceName, backupName, EngineBackend.Caller(actor, origin))), r => r.Message);

    public KgsmResult UnpinBackup(string instanceName, string backupName, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Wait(Cli.UnpinBackupAsync(instanceName, backupName, EngineBackend.Caller(actor, origin))), r => r.Message);

    public KgsmResult PruneBackups(string instanceName, int keepN, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Wait(Cli.PruneBackupsAsync(instanceName, keepN, EngineBackend.Caller(actor, origin))), _ => "pruned");

    public KgsmResult DeleteBackup(string instanceName, string backupName, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Wait(Cli.DeleteBackupAsync(instanceName, backupName, EngineBackend.Caller(actor, origin))), r => r.Message);

    public KgsmResult RestoreBackup(string instanceName, string backupName, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Wait(Cli.RestoreBackupAsync(instanceName, backupName, EngineBackend.Caller(actor, origin))), _ => "restored");

    public KgsmResult Save(string instanceName) =>
        EngineBackend.Outcome(Wait(Cli.SaveAsync(instanceName)), r => r.Message);

    public KgsmResult SendInput(string instanceName, string command, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Wait(Cli.SendInputAsync(instanceName, command, EngineBackend.Caller(actor, origin))), r => r.Message);

    public KgsmResult Announce(string instanceName, string message, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Wait(Cli.AnnounceAsync(instanceName, message, EngineBackend.Caller(actor, origin))), r => r.Message);

    public KgsmResult Kick(string instanceName, string target, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Wait(Cli.KickAsync(instanceName, target, EngineBackend.Caller(actor, origin))), r => r.Message);

    public KgsmResult Ban(string instanceName, string target, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Wait(Cli.BanAsync(instanceName, target, EngineBackend.Caller(actor, origin))), r => r.Message);

    public KgsmResult Unban(string instanceName, string target, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Wait(Cli.UnbanAsync(instanceName, target, EngineBackend.Caller(actor, origin))), r => r.Message);

    public KgsmResult SetInstanceConfigValue(string instanceName, string key, string value, string? actor = null, string? origin = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        return EngineBackend.Outcome(
            Wait(Cli.SetConfigAsync(instanceName, EngineKeys.ToEngine(key), value, caller: EngineBackend.Caller(actor, origin))),
            _ => $"{key} set");
    }

    public KgsmResult SetMaintenanceWindows(string instanceName, string packedWindows, string? author, string? actor = null, string? origin = null, string? authorName = null) =>
        EngineBackend.Outcome(
            Wait(Cli.SetConfigAsync(instanceName, "maintenanceWindows", packedWindows, author, authorName, EngineBackend.Caller(actor, origin))),
            _ => "maintenance windows set");

    public KgsmResult SetDisplayName(string instanceId, string displayName, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(
            Wait(Cli.SetConfigAsync(instanceId, "displayName", displayName, caller: EngineBackend.Caller(actor, origin))),
            _ => "display name set");

    public InstanceNoteResult SetInstanceNote(string instanceName, string body, string? actor = null, string? origin = null)
    {
        EngineResult<NoteReport> result = Wait(Cli.SetNoteAsync(instanceName, body, EngineBackend.Caller(actor, origin)));
        return result.IsSuccess
            ? new InstanceNoteResult(true, [InstanceNote.BodyKey, InstanceNote.UpdatedByKey, InstanceNote.UpdatedAtKey])
            : new InstanceNoteResult(false, [], InstanceNote.BodyKey, result.Message, result.ExitCode);
    }

    private InstanceDescription? Find(string reference)
    {
        try
        {
            return Reader.FindInstance(reference);
        }
        catch (AmbiguousInstanceException)
        {
            return null;
        }
    }

    private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();
}
