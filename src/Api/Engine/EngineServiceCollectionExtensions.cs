using Microsoft.Extensions.DependencyInjection;
using TheKrystalShip.KGSM.Engine.Contracts.Invocation;
using TheKrystalShip.KGSM.Engine.Reading;

namespace TheKrystalShip.KGSM.Api.Engine;

public static class EngineServiceCollectionExtensions
{
    /// <summary>
    /// Registers the engine for this API: one reader for every read, one typed invocation of the
    /// <paramref name="binaryPath"/> binary for every change, and the seams the controllers and workers
    /// resolve over them. The child processes the invocation starts inherit this process's environment,
    /// which is also what the reader resolves its homes and settings from, so reads and writes see one engine.
    /// </summary>
    public static IServiceCollection AddKgsmEngine(this IServiceCollection services, string binaryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(binaryPath);

        services.AddSingleton(sp => new EngineBackend(
            new EngineReader(new EngineReaderOptions { BinaryPath = binaryPath }, sp.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()),
            new EngineCli(new EngineCliOptions { BinaryPath = binaryPath })));

        services.AddSingleton<EngineInstanceService>();
        services.AddSingleton<IInstanceService>(sp => sp.GetRequiredService<EngineInstanceService>());
        services.AddSingleton<ILifecycleService>(sp => sp.GetRequiredService<EngineInstanceService>());
        services.AddSingleton<IBlueprintService, EngineBlueprintService>();
        services.AddSingleton<ILibraryService, EngineLibraryService>();
        services.AddSingleton<IConfigService, EngineConfigService>();
        services.AddSingleton<INetworkService, EngineNetworkService>();
        services.AddSingleton<ITransferEngine, EngineTransferService>();
        services.AddTransient<IInstanceFiles, InstanceFiles>();
        services.AddTransient<IInstanceBackups, InstanceBackups>();
        services.AddTransient<IBlueprintFiles, BlueprintFiles>();
        return services;
    }
}
