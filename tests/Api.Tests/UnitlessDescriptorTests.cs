using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TheKrystalShip.Api.Services.Leaves;

namespace TheKrystalShip.Api.Tests;

/// <summary>
/// A component with no unit (a command-line engine) describes itself with <c>applyMode</c>
/// <c>next-invocation</c> and no <c>unit</c>. This API reads that descriptor as valid, and neither lists it
/// as a service nor offers to restart it.
/// </summary>
public sealed class UnitlessDescriptorTests : IDisposable
{
    private const string Unitless = """
        { "schemaVersion": 1, "id": "engine", "displayName": "Engine", "role": "The engine.",
          "onDemand": false, "applyMode": "next-invocation",
          "floorSources": [ { "kind": "appsettings", "path": "/usr/bin/kgsm.settings.json" } ],
          "fields": [ { "key": "margin", "env": "Libraries__InstallFreeSpaceMarginMb", "label": "Margin",
                       "description": "Free space kept.", "type": "int", "default": "1024", "risk": "safe" } ] }
        """;

    private readonly string _dir = Directory.CreateTempSubdirectory("unitless").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void A_descriptor_with_no_unit_and_next_invocation_parses()
    {
        LeafConfigDescriptor? descriptor = LeafConfigDescriptorParser.TryParse(Unitless, out string? error);

        Assert.Null(error);
        Assert.NotNull(descriptor);
        Assert.False(descriptor!.HasUnit);
        Assert.Equal("", descriptor.Unit);
    }

    [Fact]
    public void A_restarted_component_still_needs_its_unit()
    {
        string json = Unitless.Replace("next-invocation", "restart");

        Assert.Null(LeafConfigDescriptorParser.TryParse(json, out string? error));
        Assert.Equal("missing unit", error);
    }

    [Fact]
    public void A_unitless_component_naming_a_unit_is_refused()
    {
        string json = Unitless.Replace("\"onDemand\"", "\"unit\": \"kgsm-x.service\", \"onDemand\"");

        Assert.Null(LeafConfigDescriptorParser.TryParse(json, out string? error));
        Assert.Contains("has no unit", error);
    }

    [Fact]
    public void A_unitless_component_is_never_editable_here()
    {
        string descriptors = Path.Combine(_dir, "leaves");
        Directory.CreateDirectory(descriptors);
        File.WriteAllText(Path.Combine(descriptors, "engine.json"), Unitless);
        ApiOptions options = ApiOptions.FromConfiguration(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Api:LeafDescriptorDir"] = descriptors,
                ["Api:AnchorDescriptorDir"] = Path.Combine(_dir, "no-anchors"),
                ["Api:LeafOverridesDir"] = Path.Combine(_dir, "overrides"),
            })
            .Build());
        var catalog = new LeafConfigCatalog(
            new LeafDescriptorStore(options, NullLogger<LeafDescriptorStore>.Instance),
            new AnchorDescriptorStore(options, NullLogger<AnchorDescriptorStore>.Instance), options);

        Assert.False(catalog.IsEditable("engine", out string? reason));
        Assert.Contains("has no service to restart", reason);
    }
}
