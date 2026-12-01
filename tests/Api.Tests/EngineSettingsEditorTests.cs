using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TheKrystalShip.Api.Contracts;
using TheKrystalShip.Api.Services.Audit;
using TheKrystalShip.Api.Services.Leaves;
using TheKrystalShip.KGSM.Api.Engine;
using TheKrystalShip.KGSM.ComponentSurface;
using TheKrystalShip.KGSM.Core.Interfaces;
using TheKrystalShip.KGSM.Engine.Reading;
using TheKrystalShip.KGSM.Engine.Contracts.Invocation;
using TheKrystalShip.KGSM.Events;

namespace TheKrystalShip.Api.Tests;

/// <summary>
/// The engine's settings on the leaf-config contract: the view is the engine's own reading, and a change is
/// <c>engine config set</c> run as the caller.
/// </summary>
public sealed class EngineSettingsEditorTests : IDisposable
{
    private const string Descriptor = """
        { "schemaVersion": 1, "id": "engine", "displayName": "Engine", "role": "The engine.",
          "onDemand": false, "applyMode": "next-invocation",
          "floorSources": [ { "kind": "appsettings", "path": "/opt/kgsm/kgsm.settings.json" } ],
          "fields": [
            { "key": "margin", "env": "Libraries__InstallFreeSpaceMarginMb", "label": "Margin",
              "description": "Free space kept.", "type": "int", "default": "1024", "risk": "safe" },
            { "key": "compress", "env": "Backups__Compress", "label": "Compress",
              "description": "Compress backups.", "type": "bool", "default": "true", "risk": "safe" } ] }
        """;

    private readonly string _dir = Directory.CreateTempSubdirectory("enginesettings").FullName;
    private readonly RecordingProcess _process = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private EngineSettingsEditor Editor(string? userSettings = null)
    {
        string leaves = Path.Combine(_dir, "leaves");
        string install = Path.Combine(_dir, "install");
        string config = Path.Combine(_dir, "config");
        Directory.CreateDirectory(leaves);
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(leaves, "engine.json"), Descriptor);
        File.WriteAllText(
            Path.Combine(install, "kgsm.settings.json"),
            """{ "Libraries": { "InstallFreeSpaceMarginMb": 1024 }, "Backups": { "Compress": true } }""");

        if (userSettings is not null)
        {
            Directory.CreateDirectory(Path.Combine(config, "kgsm"));
            File.WriteAllText(Path.Combine(config, "kgsm", "kgsm.settings.json"), userSettings);
        }

        ApiOptions options = ApiOptions.FromConfiguration(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Api:LeafDescriptorDir"] = leaves,
                ["Api:AnchorDescriptorDir"] = Path.Combine(_dir, "no-anchors"),
                ["Api:LeafOverridesDir"] = Path.Combine(_dir, "overrides"),
                ["Api:KgsmPath"] = Path.Combine(install, "kgsm"),
            })
            .Build());

        var catalog = new LeafConfigCatalog(
            new LeafDescriptorStore(options, NullLogger<LeafDescriptorStore>.Instance),
            new AnchorDescriptorStore(options, NullLogger<AnchorDescriptorStore>.Instance), options);

        var reader = new EngineReader(new EngineReaderOptions
        {
            InstallRoot = install,
            BinaryPath = Path.Combine(install, "kgsm"),
            HomeFallback = _dir,
            Environment = new Dictionary<string, string?>
            {
                ["XDG_CONFIG_HOME"] = config,
                ["XDG_DATA_HOME"] = Path.Combine(_dir, "data"),
                ["XDG_STATE_HOME"] = Path.Combine(_dir, "state"),
            },
        });

        var backend = new EngineBackend(reader, new EngineCli(new EngineCliOptions { BinaryPath = "kgsm" }, _process));
        return new EngineSettingsEditor(
            catalog, backend, new ApiJournal(new NullJournalWriter(), NullLogger<ApiJournal>.Instance), options);
    }

    [Fact]
    public void The_view_is_the_engines_own_reading_of_each_field()
    {
        ComponentConfigView? view = Editor("""{ "Backups": { "Compress": false } }""").View();

        Assert.NotNull(view);
        Assert.Equal("kgsm", view!.Id);
        Assert.Equal("next-invocation", view.ApplyMode);
        Assert.True(view.Editable);

        ComponentConfigField margin = view.Fields.Single(f => f.Key == "margin");
        Assert.Equal(ComponentConfigSource.Default, margin.Source);
        Assert.Equal("1024", margin.Effective);
        Assert.False(margin.Overridden);

        ComponentConfigField compress = view.Fields.Single(f => f.Key == "compress");
        Assert.Equal(ComponentConfigSource.Override, compress.Source);
        Assert.Equal("false", compress.Value);
        Assert.True(compress.Overridden);
    }

    [Fact]
    public async Task A_change_runs_engine_config_set_as_the_caller()
    {
        _process.Answer = """{"key":"Libraries:InstallFreeSpaceMarginMb","stored":"2048","changed":true,"effective":{"key":"Libraries:InstallFreeSpaceMarginMb","value":"2048","source":"user"}}""";

        LeafConfigApplyResponse response = await Editor().ApplyAsync(
            new ComponentConfigUpdate(new Dictionary<string, string> { ["margin"] = "2048" }, null),
            "discord:haru", "api", CancellationToken.None);

        Assert.Null(response.ErrorMessage);
        Assert.Equal(ComponentConfigOutcome.Applied, response.Result!.Outcome);
        string call = Assert.Single(_process.Calls);
        Assert.Contains("engine config set Libraries:InstallFreeSpaceMarginMb 2048", call);
        Assert.Contains("--actor discord:haru", call);
        Assert.Contains("--origin api", call);
    }

    [Fact]
    public async Task A_reset_stores_the_declared_default()
    {
        _process.Answer = """{"key":"Backups:Compress","stored":"true","changed":false,"effective":{"key":"Backups:Compress","value":"true","source":"default"}}""";

        LeafConfigApplyResponse response = await Editor().ApplyAsync(
            new ComponentConfigUpdate(null, ["compress"]), null, "api", CancellationToken.None);

        Assert.Equal(ComponentConfigOutcome.Unchanged, response.Result!.Outcome);
        Assert.Contains("engine config set Backups:Compress true", Assert.Single(_process.Calls));
    }

    [Fact]
    public async Task An_unknown_key_is_refused_before_the_engine_runs()
    {
        LeafConfigApplyResponse response = await Editor().ApplyAsync(
            new ComponentConfigUpdate(new Dictionary<string, string> { ["nope"] = "1" }, null),
            null, "api", CancellationToken.None);

        Assert.Equal("unknown config key 'nope'", response.ErrorMessage);
        Assert.Empty(_process.Calls);
    }

    [Fact]
    public async Task An_engine_refusal_is_the_answer_and_names_what_was_applied()
    {
        _process.Answer = """{"key":"Libraries:InstallFreeSpaceMarginMb","stored":"1","changed":true,"effective":{"key":"Libraries:InstallFreeSpaceMarginMb","value":"1","source":"user"}}""";
        _process.FailOn = "Backups:Compress";

        LeafConfigApplyResponse response = await Editor().ApplyAsync(
            new ComponentConfigUpdate(
                new Dictionary<string, string> { ["margin"] = "1", ["compress"] = "maybe" }, null),
            null, "api", CancellationToken.None);

        Assert.NotNull(response.ErrorMessage);
        Assert.Contains("'compress'", response.ErrorMessage);
        Assert.Contains("Already applied: margin", response.ErrorMessage);
    }

    private sealed class RecordingProcess : IEngineProcess
    {
        public string Answer { get; set; } = "{}";

        public string? FailOn { get; set; }

        public List<string> Calls { get; } = [];

        public Task<EngineProcessResult> RunAsync(
            string binary, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment,
            string? standardInput, CancellationToken cancellationToken)
        {
            string call = string.Join(' ', arguments);
            if (FailOn is not null && call.Contains(FailOn, StringComparison.Ordinal))
            {
                return Task.FromResult(new EngineProcessResult(
                    1, string.Empty, """{"code":"invalid","message":"'maybe' does not suit Backups:Compress"}"""));
            }

            Calls.Add(call);
            return Task.FromResult(new EngineProcessResult(0, Answer, string.Empty));
        }

        public Task<EngineStreamResult> RunStreamingAsync(
            string binary, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment,
            Stream? source, Stream? destination, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class NullJournalWriter : IEventJournalWriter
    {
        public string Producer => "kgsm-api";

        public ValueTask<bool> AppendAsync(
            EventName eventType, JsonElement data, string? actor = null, string? origin = null,
            EventSeverity? severity = null, EventOutcome? outcome = null, string? summary = null,
            CancellationToken token = default, string? conversation = null, bool? attended = null) => ValueTask.FromResult(true);
    }
}
