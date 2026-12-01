using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using TheKrystalShip.Api.Contracts;
using TheKrystalShip.Api.Services.Audit;
using TheKrystalShip.KGSM.Api.Engine;
using TheKrystalShip.KGSM.Core.Interfaces;
using TheKrystalShip.KGSM.Core.Models;
using TheKrystalShip.KGSM.Engine.Contracts.Invocation;
using TheKrystalShip.KGSM.Events;
using TheKrystalShip.KGSM;

namespace TheKrystalShip.Api.Tests;

/// <summary>
/// The assistant run a caller declares in <see cref="AssistantRunHeaders"/>: read once per request, stamped on
/// every engine call and every line this API journals for an assistant's action, and carried back out on
/// the audit row.
/// </summary>
public sealed class AssistantRunTests
{
    private static async Task<AssistantRun?> RunSeenBy(params (string Name, string Value)[] headers)
    {
        AssistantRun? seen = null;
        var middleware = new AssistantRunMiddleware(
            _ =>
            {
                seen = AssistantRun.Current;
                return Task.CompletedTask;
            },
            NullLogger<AssistantRunMiddleware>.Instance);

        var context = new DefaultHttpContext();
        foreach ((string name, string value) in headers) context.Request.Headers.Append(name, value);

        await middleware.InvokeAsync(context);
        return seen;
    }

    [Fact]
    public async Task TheHeaders_BecomeTheRequestsRun()
    {
        AssistantRun? run = await RunSeenBy(
            (AssistantRunHeaders.Conversation, "conv-1"), (AssistantRunHeaders.Attended, "false"));

        Assert.Equal(new AssistantRun("conv-1", false), run);
    }

    [Fact]
    public async Task ARequestThatDeclaresNoRun_HasNone()
    {
        Assert.Null(await RunSeenBy());
    }

    [Theory]
    [InlineData("two words", "maybe")]
    [InlineData("", "yes")]
    public async Task AnInvalidValue_IsDropped_NeverRefused(string conversation, string attended)
    {
        AssistantRun? run = await RunSeenBy(
            (AssistantRunHeaders.Conversation, conversation), (AssistantRunHeaders.Attended, attended));

        Assert.Null(run);
    }

    [Fact]
    public async Task AConversationPastItsLimit_IsDropped_AndTheAttendanceKept()
    {
        AssistantRun? run = await RunSeenBy(
            (AssistantRunHeaders.Conversation, new string('c', 201)), (AssistantRunHeaders.Attended, "true"));

        Assert.Equal(new AssistantRun(null, true), run);
    }

    [Fact]
    public async Task TheCaller_CarriesTheRun_OnlyForAnAssistantsAction()
    {
        await Task.Run(() =>
        {
            AssistantRun.Current = new AssistantRun("conv-1", false);

            Assert.Equal(new EngineCaller("api:me", "assistant", "conv-1", false), EngineBackend.Caller("api:me", "assistant"));
            Assert.Equal(new EngineCaller("api:me", "ui"), EngineBackend.Caller("api:me", "ui"));
        });

        Assert.Equal(new EngineCaller("api:me", "assistant"), EngineBackend.Caller("api:me", "assistant"));
    }

    [Fact]
    public async Task TheApisOwnLine_CarriesTheRun()
    {
        var writer = new CapturingWriter();
        var journal = new ApiJournal(writer, NullLogger<ApiJournal>.Instance);

        await Task.Run(async () =>
        {
            AssistantRun.Current = new AssistantRun("conv-1", false);
            await journal.ServiceProvisioningAsync(true, "kgsm-monitor", null, "local:claude", "assistant");
        });

        Assert.Equal(("conv-1", (bool?)false), (writer.Conversation, writer.Attended));
    }

    [Fact]
    public void TheAuditRow_CarriesTheRun_OnlyBesideTheAssistantOrigin()
    {
        AuditRecord assistant = Shape("assistant", "conv-1", false);
        AuditRecord ui = Shape("ui", "conv-1", false);

        Assert.Equal(("conv-1", (bool?)false), (assistant.Conversation, assistant.Attended));
        Assert.Equal((null, (bool?)null), (ui.Conversation, ui.Attended));
    }

    private static AuditRecord Shape(string origin, string? conversation, bool? attended) =>
        EngineEventShaping.Shape(
            new EventHistoryEntry(
                Id: "evt_1", Ts: new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), Type: "server.started",
                Instance: "factorio-a", Blueprint: null, Actor: "local:claude", Origin: origin, Hostname: null,
                Data: JsonSerializer.Deserialize(
                    """{"EventType":"server.started","Data":{"InstanceName":"factorio-a"}}""",
                    JournalJsonContext.Default.EventWrapper)!.Data,
                Conversation: conversation, Attended: attended),
            "h1")!;

    private sealed class CapturingWriter : IEventJournalWriter
    {
        public string Producer => "kgsm-api";

        public string? Conversation { get; private set; }

        public bool? Attended { get; private set; }

        public ValueTask<bool> AppendAsync(
            EventName eventType, JsonElement data, string? actor = null, string? origin = null,
            EventSeverity? severity = null, EventOutcome? outcome = null, string? summary = null,
            CancellationToken token = default, string? conversation = null, bool? attended = null)
        {
            Conversation = conversation;
            Attended = attended;
            return ValueTask.FromResult(true);
        }
    }
}
