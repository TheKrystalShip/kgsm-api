using TheKrystalShip.KGSM.Watchdog.Model;
using TheKrystalShip.Api.Services.Auth;

namespace TheKrystalShip.Api.Services.Leaves;

/// <summary>
/// The watchdog client every consumer in this API resolves: the real control socket while the watchdog is
/// provisioned on this host, and nothing at all while it is not.
/// </summary>
/// <remarks>
/// <para>
/// <b>Provisioning is enforced here, once, rather than at each call site.</b> The client is registered
/// whether or not the watchdog is provisioned, so a runtime connect arms it without a restart. Leaving
/// every consumer to check the registry first is a rule a new consumer silently breaks — and several did:
/// on hotrod the test suite, which provisions no watchdog, reached the live daemon's socket from every
/// test host's background services and exhausted its file descriptors, and the daemon took two running
/// game servers down with it.
/// </para>
/// <para>
/// <b>Unprovisioned answers come from a real client that cannot connect</b>, pointed at a socket path
/// that does not exist. Every method then returns exactly what it returns for a watchdog that is down —
/// the answer each consumer already handles — with no second copy of those answers to keep in step with
/// the client's.
/// </para>
/// <para>
/// The registry is asked on every call, so connecting or disconnecting the watchdog at runtime takes
/// effect on the next request.
/// </para>
/// <para>
/// <b>It decides nothing.</b> A call reaching the watchdog through it was made by the code above it, which
/// checked the person it acts for or acts as this API's own reads; the actions below are the ones those
/// callers perform through it.
/// </para>
/// </remarks>
[PerformedFor(ActionIds.ServerStart)]
[PerformedFor(ActionIds.ServerStop)]
[PerformedFor(ActionIds.ServerRestart)]
[PerformedFor(ActionIds.ServerUpdate)]
[PerformedFor(ActionIds.ServerUninstall)]
[PerformedFor(ActionIds.ServerConfigWrite)]
public sealed class ProvisionedWatchdogClient : IWatchdogClient
{
    /// <summary>
    /// Where the unprovisioned client points: inside a directory that cannot exist, so a connect fails at
    /// once rather than finding a socket somebody later created at an ordinary path.
    /// </summary>
    public const string UnprovisionedSocketPath = "/dev/null/kgsm-watchdog-unprovisioned.sock";

    private readonly Func<bool> _provisioned;
    private readonly IWatchdogClient _live;
    private readonly IWatchdogClient _absent;

    public ProvisionedWatchdogClient(Func<bool> provisioned, IWatchdogClient live, IWatchdogClient absent)
    {
        _provisioned = provisioned;
        _live = live;
        _absent = absent;
    }

    private IWatchdogClient Target => _provisioned() ? _live : _absent;

    public Task<WatchdogHealth> HealthAsync(CancellationToken cancellationToken = default) =>
        Target.HealthAsync(cancellationToken);

    public Task<bool> IsReadyAsync(CancellationToken cancellationToken = default) =>
        Target.IsReadyAsync(cancellationToken);

    public Task<WatchdogInstanceState?> StatusAsync(string instance, CancellationToken cancellationToken = default) =>
        Target.StatusAsync(instance, cancellationToken);

    public Task<IReadOnlyList<WatchdogInstanceState>> ListAsync(CancellationToken cancellationToken = default) =>
        Target.ListAsync(cancellationToken);

    public Task<IReadOnlyList<WatchdogRunTimes>> RunTimesAsync(CancellationToken cancellationToken = default) =>
        Target.RunTimesAsync(cancellationToken);

    public Task<IReadOnlyList<string>> EnabledAsync(CancellationToken cancellationToken = default) =>
        Target.EnabledAsync(cancellationToken);

    public Task<WatchdogVersionInfo> VersionAsync(CancellationToken cancellationToken = default) =>
        Target.VersionAsync(cancellationToken);

    public Task<WatchdogActionResult> StartAsync(
        string instance, bool force = false, WatchdogCaller? caller = null, CancellationToken cancellationToken = default) =>
        Target.StartAsync(instance, force, caller, cancellationToken);

    public Task<WatchdogActionResult> StopAsync(
        string instance, WatchdogCaller? caller = null, CancellationToken cancellationToken = default) =>
        Target.StopAsync(instance, caller, cancellationToken);

    public Task<WatchdogActionResult> RestartAsync(
        string instance, WatchdogCaller? caller = null, CancellationToken cancellationToken = default) =>
        Target.RestartAsync(instance, caller, cancellationToken);

    public Task<WatchdogActionResult> EnableAsync(string instance, CancellationToken cancellationToken = default) =>
        Target.EnableAsync(instance, cancellationToken);

    public Task<WatchdogActionResult> DisableAsync(string instance, CancellationToken cancellationToken = default) =>
        Target.DisableAsync(instance, cancellationToken);

    public Task<WatchdogActionResult> ForgetAsync(string instance, CancellationToken cancellationToken = default) =>
        Target.ForgetAsync(instance, cancellationToken);

    public Task<WatchdogActionResult> SetCpuPriorityAsync(
        string instance, string priority, CancellationToken cancellationToken = default) =>
        Target.SetCpuPriorityAsync(instance, priority, cancellationToken);

    public Task<WatchdogActionResult> BeginMaintenanceAsync(
        string instance, WatchdogCaller? caller = null, CancellationToken cancellationToken = default) =>
        Target.BeginMaintenanceAsync(instance, caller, cancellationToken);

    public Task<WatchdogActionResult> EndMaintenanceAsync(
        string instance, WatchdogCaller? caller = null, CancellationToken cancellationToken = default) =>
        Target.EndMaintenanceAsync(instance, caller, cancellationToken);

    public Task<IReadOnlyList<WatchdogConsoleRun>> ConsoleRunsAsync(string instance, CancellationToken cancellationToken = default) =>
        Target.ConsoleRunsAsync(instance, cancellationToken);

    public Task<ConsoleWindow> ConsoleWindowAsync(
        string instance, int lines, int run = 0, long endOffset = -1, CancellationToken cancellationToken = default) =>
        Target.ConsoleWindowAsync(instance, lines, run, endOffset, cancellationToken);

    public Task<IReadOnlyList<string>> ConsoleTailAsync(
        string instance, int lines, int run = 0, CancellationToken cancellationToken = default) =>
        Target.ConsoleTailAsync(instance, lines, run, cancellationToken);

    public IAsyncEnumerable<string> FollowConsoleAsync(string instance, CancellationToken cancellationToken = default) =>
        Target.FollowConsoleAsync(instance, cancellationToken);

    public Task<ConsoleDownload?> OpenConsoleDownloadAsync(string instance, int run = 0, CancellationToken cancellationToken = default) =>
        Target.OpenConsoleDownloadAsync(instance, run, cancellationToken);

    public Task<IReadOnlyDictionary<string, WatchdogInstancePresence>?> PlayersAsync(CancellationToken cancellationToken = default) =>
        Target.PlayersAsync(cancellationToken);

    public Task<WatchdogUpnpList?> UpnpAsync(string instance, CancellationToken cancellationToken = default) =>
        Target.UpnpAsync(instance, cancellationToken);

    public Task<MemoryGateState?> MemoryGateAsync(CancellationToken cancellationToken = default) =>
        Target.MemoryGateAsync(cancellationToken);

    public void Dispose()
    {
        _live.Dispose();
        _absent.Dispose();
    }
}
