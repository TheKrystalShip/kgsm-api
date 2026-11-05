using TheKrystalShip.KGSM.Engine.Placeholders;

namespace TheKrystalShip.KGSM.Api.Engine;

/// <summary>
/// The names of instance config keys. The Control Panel's wire spells them snake_case; the engine's
/// instance config spells them camelCase and names one of them differently
/// (<c>auto_update</c> is <c>autoUpdateBeforeStart</c>).
/// </summary>
public static class EngineKeys
{
    private const string AutoUpdateWire = "auto_update";
    private const string AutoUpdateEngine = "autoUpdateBeforeStart";

    public static string ToEngine(string wireKey) =>
        wireKey == AutoUpdateWire ? AutoUpdateEngine : LaunchArguments.SnakeToCamel(wireKey);

    public static string ToWire(string engineKey) =>
        engineKey == AutoUpdateEngine ? AutoUpdateWire : TheKrystalShip.KGSM.Engine.Instances.InstancePlaceholders.CamelToSnake(engineKey);
}
