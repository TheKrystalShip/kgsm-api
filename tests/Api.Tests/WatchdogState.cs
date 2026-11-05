namespace TheKrystalShip.Api.Tests;

/// <summary>Builds the supervisor's per-instance state the way a test names it: by what matters to the test.</summary>
internal static class WatchdogState
{
    public static WatchdogInstanceState Of(
        string name, string desired, string phase, int restarts = 0, string reason = "", bool populated = false) =>
        new(name, desired, Enabled: false, populated, Pid: null, CgroupPath: "", phase, restarts, reason);
}
