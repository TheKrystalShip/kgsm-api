using TheKrystalShip.Api.Contracts;
using TheKrystalShip.KGSM.Engine.Journal;

namespace TheKrystalShip.KGSM.Api.Engine;

/// <summary>
/// The assistant run a request acts for: the conversation it comes from and whether a person attends it.
/// </summary>
/// <param name="Conversation">The conversation id, or null.</param>
/// <param name="Attended">Whether a person attends the run, or null.</param>
public sealed record AssistantRun(string? Conversation, bool? Attended)
{
    private static readonly AsyncLocal<AssistantRun?> Ambient = new();

    /// <summary>
    /// The run of the request being served, or null. Set by <see cref="AssistantRunMiddleware"/> for the
    /// request and inherited by every job the request starts, so a command that runs after the response
    /// carries it too.
    /// </summary>
    public static AssistantRun? Current
    {
        get => Ambient.Value;
        set => Ambient.Value = value;
    }
}

/// <summary>
/// Reads the <see cref="AssistantRunHeaders"/> a caller declares into <see cref="AssistantRun.Current"/>.
/// A value the journal would not accept is dropped and logged, never refused: the action is still the
/// caller's to take, and only its record loses the part that could not be kept.
/// </summary>
public sealed class AssistantRunMiddleware(RequestDelegate next, ILogger<AssistantRunMiddleware> logger)
{
    public Task InvokeAsync(HttpContext context)
    {
        string? conversationHeader = Single(context.Request.Headers[AssistantRunHeaders.Conversation]);
        string? attendedHeader = Single(context.Request.Headers[AssistantRunHeaders.Attended]);

        if (conversationHeader is null && attendedHeader is null)
            return next(context);

        string? conversation = Provenance.NormalizeConversation(conversationHeader);
        bool? attended = Provenance.ParseAttended(attendedHeader);

        if ((conversationHeader is not null && conversation is null) || (attendedHeader is not null && attended is null))
        {
            logger.LogWarning(
                "Request {Method} {Path} declares an assistant run the journal does not accept (conversation '{Conversation}', attended '{Attended}'); the invalid part is dropped",
                context.Request.Method, context.Request.Path, conversationHeader, attendedHeader);
        }

        if (conversation is not null || attended is not null)
            AssistantRun.Current = new AssistantRun(conversation, attended);

        return next(context);
    }

    /// <summary>The header's one value, or null when it is absent or repeated.</summary>
    private static string? Single(Microsoft.Extensions.Primitives.StringValues values) =>
        values.Count == 1 ? values[0] : null;
}
