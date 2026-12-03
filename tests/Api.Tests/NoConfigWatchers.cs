using System.Runtime.CompilerServices;

namespace TheKrystalShip.Api.Tests;

/// <summary>
/// Keeps every test host in this run from watching its configuration files.
/// </summary>
/// <remarks>
/// A host reloads its settings files on change by default, and each watch is an inotify instance the process holds for
/// the host's life. A run builds hosts by the hundred, and a machine allows a user 128 instances by default: measured, the
/// transfer tests alone held 74 at their peak, and 6 with the watching off. No test changes a settings file under a
/// running host, so nothing is lost.
/// </remarks>
internal static class NoConfigWatchers
{
    [ModuleInitializer]
    internal static void Isolate() =>
        Environment.SetEnvironmentVariable("DOTNET_hostBuilder__reloadConfigOnChange", "false");
}
