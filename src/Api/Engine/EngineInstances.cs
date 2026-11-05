using System.Globalization;
using TheKrystalShip.KGSM.Core.Models;
using TheKrystalShip.KGSM.Engine.Contracts.Backups;
using TheKrystalShip.KGSM.Engine.Contracts.Blueprints;
using TheKrystalShip.KGSM.Engine.Contracts.Instances;
using TheKrystalShip.KGSM.Engine.Contracts.Network;
using TheKrystalShip.KGSM.Engine.Instances;
using TheKrystalShip.KGSM.Engine.Network;
using InstanceStatus = TheKrystalShip.KGSM.Engine.Contracts.Instances.InstanceStatus;
using TheKrystalShip.KGSM.Engine.Settings;

namespace TheKrystalShip.KGSM.Api.Engine;

/// <summary>Maps what the engine reports onto the shapes this API reads.</summary>
public static class EngineInstances
{
    /// <summary>The instance as the API reads it, or null when its config cannot be read.</summary>
    public static Instance? ToInstance(InstanceDescription description, CgroupSettings cgroup)
    {
        if (description.Config is not { } config) return null;

        InstanceLayout layout = description.Layout;
        return new Instance
        {
            Name = description.Id,
            DisplayName = config.DisplayName,
            Blueprint = config.Blueprint,
            BlueprintFile = config.Blueprint + ".bp.yaml",
            InstallDateTime = config.InstallDatetime?.UtcDateTime ?? DateTime.MinValue,
            InstallNonce = config.InstallNonce,
            WorkingDir = layout.WorkingDirectory,
            BackupsDir = config.BackupsDirectory,
            InstallDir = layout.InstallDirectory,
            LibraryDir = description.Library?.Path ?? string.Empty,
            Library = description.Library?.Name ?? string.Empty,
            LibraryState = description.LibraryState,
            SavesDir = layout.SavesDirectory,
            TempDir = layout.TempDirectory,
            LogsDir = layout.LogsDirectory,
            LaunchDir = layout.LaunchDirectory,
            ExecutableSubdirectory = config.ExecutableSubdirectory,
            ExecutableFile = config.ExecutableFile,
            ManagementFile = layout.ManagementScript,
            ComposeFile = layout.ComposeFile,
            VersionFile = layout.VersionFile,
            PidFile = layout.PidFile,
            SocketFile = layout.InputFifo,
            Runtime = config.Runtime == BlueprintRuntime.Container ? InstanceRuntime.Container : InstanceRuntime.Native,
            CgroupPath = layout.CgroupPath(cgroup.MountPoint, cgroup.BaseName),
            Platform = config.Platform,
            AutoUpdate = config.AutoUpdateBeforeStart,
            CpuPriority = config.CpuPriority,
            MemoryCapMb = config.MemoryCapMb,
            MaintenanceWindows = config.MaintenanceWindows,
            MaintenanceWindowsAuthor = config.MaintenanceWindowsAuthor,
            MaintenanceWindowsAuthorName = config.MaintenanceWindowsAuthorName,
            AnnounceLeadMinutes = config.AnnounceLeadMinutes,
            AnnounceMaintenanceMessage = config.AnnounceMaintenanceMessage,
            AnnounceMaintenanceCancelledMessage = config.AnnounceMaintenanceCancelledMessage,
            Timezone = config.Timezone,
            BackupRetention = config.BackupRetention,
            CrashRestart = config.CrashRestart,
            CrashMaxRestarts = config.CrashMaxRestarts,
            LogFile = layout.LogFile,
            StartupSuccessRegex = config.StartupSuccessRegex,
            PlayerJoinedRegex = config.PlayerJoinedRegex,
            PlayerLeftRegex = config.PlayerLeftRegex,
            RconPort = config.RconPort,
            RconPassword = config.RconPassword,
            RconPollIntervalSeconds = config.RconPollIntervalSeconds,
            RconPlayersCommand = config.RconPlayersCommand,
            RconPlayersRegex = config.RconPlayersRegex,
            EnablePortForwarding = config.EnablePortForwarding,
            Note = config.Note ?? string.Empty,
            NoteUpdatedBy = config.NoteUpdatedBy ?? string.Empty,
            NoteUpdatedAt = config.NoteUpdatedAt?.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            LevelName = config.LevelName,
            ExecutableArguments = config.ExecutableArguments,
            SteamAppId = config.SteamAppId.ToString(CultureInfo.InvariantCulture),
            ClientSteamAppId = config.ClientSteamAppId.ToString(CultureInfo.InvariantCulture),
            IsSteamAccountRequired = config.IsSteamAccountRequired,
            Ports = [.. PortSpecs.Parse(config.Ports).Select(ToMapping)],
            EnableFirewallManagement = config.EnableFirewallManagement,
            StopCommand = config.StopCommand,
            SaveCommand = config.SaveCommand,
            KickCommand = config.KickCommand,
            BanCommand = config.BanCommand,
            UnbanCommand = config.UnbanCommand,
            BroadcastCommand = config.BroadcastCommand,
            SaveCommandTimeoutSeconds = config.SaveCommandTimeoutSeconds,
            StopCommandTimeoutSeconds = config.StopCommandTimeoutSeconds,
            CompressBackups = config.CompressBackups,
        };
    }

    public static PortMapping ToMapping(PortRange range) => new()
    {
        Start = range.Start,
        End = range.End,
        Protocol = range.Protocol == PortProtocol.Udp ? "udp" : "tcp",
    };

    public static InstanceRuntimeStatus ToStatus(InstanceStatus status, InstanceDescription description) => new()
    {
        InstanceName = status.Id,
        Status = status.Process.State == RunState.Unknown ? null : status.Process.State == RunState.Running,
        LibraryState = status.LibraryState,
        Process = new ProcessInfo
        {
            Pid = status.Process.Pid,
            Status = status.Process.State.ToString().ToLowerInvariant(),
            StartTime = status.Process.StartTime?.UtcDateTime,
        },
        Version = new VersionInfo
        {
            Current = status.Version.Current,
            Latest = status.Version.Latest,
            Checked = status.Version.Checked,
            CheckedAt = status.Version.CheckedAt,
            UpdatesAvailable = status.Version.UpdatesAvailable,
        },
        Configuration = new ConfigurationInfo
        {
            Blueprint = status.Configuration.Blueprint,
            Runtime = status.Configuration.Runtime?.ToString().ToLowerInvariant(),
            Directory = status.Configuration.Directory,
            Library = description.Library?.Name ?? string.Empty,
            LibraryDir = description.Library?.Path ?? string.Empty,
        },
        Resources = new ResourceInfo
        {
            DiskUsage = status.DiskUsageBytes?.ToString(CultureInfo.InvariantCulture),
        },
        Backups = status.Backups,
        RecentLogs = string.Join('\n', status.RecentLogs),
    };

    public static InstanceBackup ToBackup(Backup backup) => new()
    {
        Id = backup.Id,
        Instance = backup.Instance,
        Blueprint = backup.Blueprint,
        Version = backup.Version,
        CreatedAt = backup.CreatedAt,
        Reason = backup.Reason is { } reason ? ReasonWire(reason) : null,
        Retention = backup.Retention == TheKrystalShip.KGSM.Engine.Contracts.Backups.BackupRetention.Pinned ? Api.Engine.BackupRetention.Pinned : Api.Engine.BackupRetention.Prunable,
        Compressed = backup.Compressed,
        Consistency = backup.Consistency?.ToString().ToLowerInvariant(),
        Sources = [.. backup.Sources],
        SizeBytes = backup.SizeBytes,
        FileCount = backup.FileCount,
        Sha256 = backup.Sha256,
    };

    private static string ReasonWire(TheKrystalShip.KGSM.Engine.Contracts.Backups.BackupReason reason) => reason switch
    {
        TheKrystalShip.KGSM.Engine.Contracts.Backups.BackupReason.Scheduled => "scheduled",
        TheKrystalShip.KGSM.Engine.Contracts.Backups.BackupReason.PreUpdate => "pre-update",
        TheKrystalShip.KGSM.Engine.Contracts.Backups.BackupReason.PreRestore => "pre-restore",
        TheKrystalShip.KGSM.Engine.Contracts.Backups.BackupReason.Incident => "incident",
        _ => "manual",
    };
}

/// <summary>Reading the engine's blueprint resolution the way the catalog and editor ask about it.</summary>
public static class BlueprintResolutionExtensions
{
    extension(TheKrystalShip.KGSM.Engine.Contracts.Blueprints.BlueprintResolution resolution)
    {
        /// <summary>The user directory's candidate for the name.</summary>
        public TheKrystalShip.KGSM.Engine.Contracts.Blueprints.BlueprintCandidate? User =>
            resolution.Candidates.FirstOrDefault(c => c.Tier == TheKrystalShip.KGSM.Engine.Contracts.Events.BlueprintTier.User);

        /// <summary>Whether a shipped blueprint of the name exists, beneath any user file.</summary>
        public bool HasSystemOriginal =>
            resolution.Candidates.Any(c => c.Tier == TheKrystalShip.KGSM.Engine.Contracts.Events.BlueprintTier.System && c.Exists);
    }
}

/// <summary>Port ranges as the firewall authority states them.</summary>
public static class PortDtoExtensions
{
    public static IEnumerable<(int Port, string Protocol)> Expand(this IEnumerable<PortDto> ports)
    {
        foreach (PortDto p in ports)
        {
            if (p.End < p.Start) continue;
            for (int port = p.Start; port <= p.End; port++)
                yield return (port, p.Protocol);
        }
    }
}
