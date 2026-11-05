using TheKrystalShip.KGSM.Engine.Contracts.Invocation;

namespace TheKrystalShip.KGSM.Api.Engine;

/// <summary>A transfer verb's outcome: the engine's exit code and message, and the report it printed.</summary>
public sealed record TransferOutcome<T>(KgsmResult Result, T? Value) where T : class
{
    public bool IsSuccess => Value is not null;
}

/// <summary>A streamed part's outcome. The bytes moved are data only when <see cref="IsSuccess"/>.</summary>
public sealed record StreamResult(int ExitCode, string Stderr)
{
    public bool IsSuccess => ExitCode == 0;
}

/// <summary>Staging an import: the staged import's id, or the verdict that refused it.</summary>
public sealed record ImportBeginResult(string? ImportId, ImportVerdict? Verdict)
{
    public bool Began => ImportId is not null;
}

/// <summary>
/// The engine's transfer verbs as the transfer driver uses them. The source holds a lock token for the
/// whole transfer: <see cref="ExportManifest"/> with a token takes the lock, every part and the commit name
/// it, <see cref="Unlock"/> releases it. The target stages: <see cref="ImportBegin"/>, one
/// <see cref="ImportPartAsync"/> per part, <see cref="ImportFinish"/>; <see cref="ImportAbort"/> undoes a
/// staged import. Refusals are the engine's, in its exit codes (<see cref="TheKrystalShip.KGSM.Engine.Contracts.ExitCodes"/>)
/// and, for an import, in the verdict's codes (<see cref="ImportRefusalCodes"/>).
/// </summary>
public interface ITransferEngine
{
    TransferOutcome<TransferManifest> ExportManifest(string instanceName, string? lockToken = null, string? actor = null, string? origin = null);

    Task<StreamResult> ExportPartAsync(string instanceName, string partId, string lockToken, Stream destination, string? actor = null, string? origin = null, CancellationToken cancellationToken = default);

    KgsmResult CommitExport(string instanceName, string lockToken, string? actor = null, string? origin = null);

    /// <summary>Releases the lock when <paramref name="lockToken"/> holds it, or whoever holds it when <paramref name="force"/>.</summary>
    KgsmResult Unlock(string instanceName, string? lockToken = null, bool force = false, string? actor = null, string? origin = null);

    ImportVerdict ImportCheck(TransferManifest manifest, string? library = null, string? blueprintSuffix = null, string? actor = null, string? origin = null);

    ImportBeginResult ImportBegin(TransferManifest manifest, string? library = null, string? blueprintSuffix = null, string? actor = null, string? origin = null);

    Task<StreamResult> ImportPartAsync(string importId, string partId, Stream source, string? actor = null, string? origin = null, CancellationToken cancellationToken = default);

    TransferOutcome<ImportedInstance> ImportFinish(string importId, string? actor = null, string? origin = null);

    KgsmResult ImportAbort(string importId, string? actor = null, string? origin = null);

    TransferOutcome<List<StagedImport>> ImportList();
}

/// <summary><see cref="ITransferEngine"/> over the <c>kgsm transfer</c> commands.</summary>
public sealed class EngineTransferService(EngineBackend engine) : ITransferEngine
{
    private EngineCli Cli => engine.Cli;

    public TransferOutcome<TransferManifest> ExportManifest(string instanceName, string? lockToken = null, string? actor = null, string? origin = null)
    {
        EngineResult<TransferManifest> result = Cli.ExportManifestAsync(instanceName, lockToken, EngineBackend.Caller(actor, origin)).GetAwaiter().GetResult();
        return new TransferOutcome<TransferManifest>(EngineBackend.Outcome(result), result.IsSuccess ? result.Value : null);
    }

    public async Task<StreamResult> ExportPartAsync(string instanceName, string partId, string lockToken, Stream destination, string? actor = null, string? origin = null, CancellationToken cancellationToken = default)
    {
        var result = await Cli
            .ExportPartAsync(instanceName, partId, lockToken, destination, EngineBackend.Caller(actor, origin), cancellationToken).ConfigureAwait(false);
        return new StreamResult(result.ExitCode, result.IsSuccess ? string.Empty : result.Message);
    }

    public KgsmResult CommitExport(string instanceName, string lockToken, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Cli.CommitExportAsync(instanceName, lockToken, EngineBackend.Caller(actor, origin)).GetAwaiter().GetResult(), r => r.Instance);

    public KgsmResult Unlock(string instanceName, string? lockToken = null, bool force = false, string? actor = null, string? origin = null)
    {
        if (lockToken is null && !force)
            throw new ArgumentException("Unlock needs the lock token, or force.", nameof(lockToken));

        return EngineBackend.Outcome(
            Cli.UnlockAsync(instanceName, force ? null : lockToken, EngineBackend.Caller(actor, origin)).GetAwaiter().GetResult(),
            r => r.Message);
    }

    public ImportVerdict ImportCheck(TransferManifest manifest, string? library = null, string? blueprintSuffix = null, string? actor = null, string? origin = null)
    {
        EngineResult<ImportVerdict> result = Cli.ImportCheckAsync(manifest, library, blueprintSuffix, EngineBackend.Caller(actor, origin)).GetAwaiter().GetResult();
        return result.Value ?? throw new EngineCommandException(result.ExitCode, result.Error, result.Diagnostics);
    }

    public ImportBeginResult ImportBegin(TransferManifest manifest, string? library = null, string? blueprintSuffix = null, string? actor = null, string? origin = null)
    {
        EngineResult<TheKrystalShip.KGSM.Engine.Contracts.Invocation.ImportBeginResult> result =
            Cli.ImportBeginAsync(manifest, library, blueprintSuffix, EngineBackend.Caller(actor, origin)).GetAwaiter().GetResult();

        if (result.Value is { } begun)
            return new ImportBeginResult(begun.ImportId, begun.Verdict);

        throw new EngineCommandException(result.ExitCode, result.Error, result.Diagnostics);
    }

    public async Task<StreamResult> ImportPartAsync(string importId, string partId, Stream source, string? actor = null, string? origin = null, CancellationToken cancellationToken = default)
    {
        var result = await Cli
            .ImportPartAsync(importId, partId, source, EngineBackend.Caller(actor, origin), cancellationToken).ConfigureAwait(false);
        return new StreamResult(result.ExitCode, result.IsSuccess ? string.Empty : result.Message);
    }

    public TransferOutcome<ImportedInstance> ImportFinish(string importId, string? actor = null, string? origin = null)
    {
        EngineResult<ImportedInstance> result = Cli.ImportFinishAsync(importId, EngineBackend.Caller(actor, origin)).GetAwaiter().GetResult();
        return new TransferOutcome<ImportedInstance>(EngineBackend.Outcome(result), result.IsSuccess ? result.Value : null);
    }

    public KgsmResult ImportAbort(string importId, string? actor = null, string? origin = null) =>
        EngineBackend.Outcome(Cli.ImportAbortAsync(importId, EngineBackend.Caller(actor, origin)).GetAwaiter().GetResult(), r => r.ImportId);

    public TransferOutcome<List<StagedImport>> ImportList()
    {
        EngineResult<IReadOnlyList<StagedImport>> result = Cli.ListImportsAsync().GetAwaiter().GetResult();
        return new TransferOutcome<List<StagedImport>>(
            EngineBackend.Outcome(result), result.IsSuccess && result.Value is { } listed ? [.. listed] : null);
    }
}
