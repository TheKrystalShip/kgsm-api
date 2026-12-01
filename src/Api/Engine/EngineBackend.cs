using TheKrystalShip.KGSM.Engine.Contracts.Invocation;
using TheKrystalShip.KGSM.Engine.Contracts.Reports;
using TheKrystalShip.KGSM.Engine.Reading;

namespace TheKrystalShip.KGSM.Api.Engine;

/// <summary>
/// The two ways this API reaches the engine, held once per process: the in-process reader for every read
/// and the typed invocation of the <c>kgsm</c> binary for every change. Neither holds state of its own.
/// </summary>
public sealed class EngineBackend(EngineReader reader, EngineCli cli) : IDisposable
{
    public EngineReader Reader { get; } = reader;

    public EngineCli Cli { get; } = cli;

    /// <summary>A command's result as the outcome controllers read; <paramref name="describe"/> words a success.</summary>
    public static KgsmResult Outcome<T>(EngineResult<T> result, Func<T, string>? describe = null)
    {
        if (result.IsSuccess)
            return new KgsmResult(0, result.Value is { } value && describe is not null ? describe(value) : string.Empty);

        return new KgsmResult(result.ExitCode == 0 ? 1 : result.ExitCode, string.Empty, result.Message);
    }

    /// <summary>The engine's refusal for something this API could not even ask.</summary>
    public static KgsmResult Refused(string message) => new(ExitCodesFailure, string.Empty, message);

    private const int ExitCodesFailure = TheKrystalShip.KGSM.Engine.Contracts.ExitCodes.Failure;

    /// <summary>
    /// Who a command runs for. An action whose origin is <c>assistant</c> also carries the assistant run the
    /// request declared (<see cref="AssistantRun.Current"/>); any other origin carries none, since the engine
    /// keeps a conversation and an attendance only beside that origin.
    /// </summary>
    public static EngineCaller Caller(string? actor, string? origin) =>
        string.Equals(origin, AssistantOrigin, StringComparison.Ordinal) && AssistantRun.Current is { } run
            ? new(actor, origin, run.Conversation, run.Attended)
            : new(actor, origin);

    private const string AssistantOrigin = TheKrystalShip.KGSM.Engine.Journal.Provenance.AssistantOrigin;

    public void Dispose() => Reader.Dispose();
}
