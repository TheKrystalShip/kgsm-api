using TheKrystalShip.Api.Contracts;

namespace TheKrystalShip.Api.Services.Engine;

/// <summary>
/// The engine's identity probe — asks the engine its version and directory layout and
/// caches the answer. Two surfaces read it: the Services board (the engine's pseudo-leaf row derives its
/// availability from whether the probe answered) and <c>GET /hosts/{id}/engine</c> (the pseudo-leaf's
/// Overview).
/// </summary>
/// <remarks>
/// <para>
/// The probe IS the availability measurement: a <c>--version</c> that answers proves the engine is
/// invocable, and one that doesn't is the honest "unreachable" — nothing here infers engine state from
/// any other signal. Success is cached for <see cref="SuccessTtl"/> (the version changes only on an
/// engine deploy), failure for <see cref="FailureTtl"/> so a broken engine is re-checked promptly without
/// spawning a process per request.
/// </para>
/// <para>
/// The engine calls are synchronous, so they run off the request thread —
/// same as every other engine call site.
/// </para>
/// </remarks>
public sealed class EngineInfoService(
    IServiceScopeFactory scopeFactory,
    ApiOptions options,
    ILogger<EngineInfoService> logger)
{
    private static readonly TimeSpan SuccessTtl = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan FailureTtl = TimeSpan.FromSeconds(15);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private EngineInfo? _cached;
    private DateTimeOffset _cachedAt = DateTimeOffset.MinValue;
    private bool _cachedOk;

    /// <summary>
    /// The engine's identity, or null when the engine is not configured on this host or would not
    /// answer. Served from cache within the TTL; one caller probes at a time and the rest wait for
    /// its answer rather than each spawning their own <c>kgsm</c>.
    /// </summary>
    public async Task<EngineInfo?> GetAsync(CancellationToken ct)
    {
        if (!options.KgsmProvisioned)
            return null;

        if (IsFresh())
            return _cached;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsFresh())
                return _cached;

            EngineInfo? info = await Task.Run(Probe, ct).ConfigureAwait(false);
            _cached = info;
            _cachedOk = info is not null;
            _cachedAt = DateTimeOffset.UtcNow;
            return info;
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool IsFresh()
    {
        TimeSpan age = DateTimeOffset.UtcNow - _cachedAt;
        return age < (_cachedOk ? SuccessTtl : FailureTtl);
    }

    private EngineInfo? Probe()
    {
        try
        {
            using IServiceScope scope = scopeFactory.CreateScope();
            if (scope.ServiceProvider.GetService<EngineBackend>() is not { } engine)
                return null;

            // The deployed binary's own version, which is what every change runs through.
            var version = engine.Cli.VersionAsync().GetAwaiter().GetResult();
            if (version.Value is not { } report || !version.IsSuccess)
            {
                logger.LogWarning("engine probe: kgsm engine version failed (exit={ExitCode})", version.ExitCode);
                return null;
            }

            return new EngineInfo(report.Version, options.KgsmPath, PathsOf(engine.Reader.ResolvedPaths()));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "engine probe: kgsm did not answer");
            return null;
        }
    }

    /// <summary>The layout keys the panel shows, out of what the engine resolves.</summary>
    internal static EnginePaths PathsOf(TheKrystalShip.KGSM.Engine.Contracts.Paths.PathsReport paths) => new(
        Root: paths.InstallRoot,
        ConfigFile: paths.UserSettingsFile,
        InstancesDir: Path.GetDirectoryName(paths.InstanceRegistryFile),
        BlueprintsDir: paths.SystemBlueprintsDirectory);
}
