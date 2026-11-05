using TheKrystalShip.KGSM.Core.Models;


namespace TheKrystalShip.KGSM.Api.Engine;

/// <summary>
/// Represents a blueprint for creating game server instances.
/// </summary>
public class Blueprint
{
    /// <summary>
    /// Gets or sets the name of the blueprint.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the game server's declared default ports in the canonical, range-preserving
    /// structured form — <c>[ { start, end, protocol }, ... ]</c>, the same shape
    /// <c>instances info --json</c> emits for <see cref="Instance.Ports"/>. KGSM emits this on the
    /// <c>blueprints … --json</c> surface; a single port has <c>Start == End</c>, and a UFW entry
    /// written with no protocol expands to one <c>tcp</c> + one <c>udp</c> mapping. Empty when the
    /// blueprint declares none. No consumer re-parses an opaque port string.
    /// </summary>
    public List<PortMapping> Ports { get; set; } = [];

    /// <summary>
    /// Gets or sets the blueprint type (Native or Container).
    /// </summary>
    public BlueprintType BlueprintType { get; set; } = BlueprintType.Native;

    /// <summary>
    /// Gets or sets the Steam App ID.
    /// </summary>
    public string SteamAppId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the client Steam App ID for launch/connect deeplinks.
    /// </summary>
    public string ClientSteamAppId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether a Steam account is required for the game server.
    /// </summary>
    public bool IsSteamAccountRequired { get; set; } = false;

    /// <summary>
    /// Gets or sets the executable file name.
    /// </summary>
    public string ExecutableFile { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the subdirectory where the executable is located.
    /// </summary>
    public string ExecutableSubdirectory { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the arguments to pass to the executable.
    /// </summary>
    public string ExecutableArguments { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the level name to use.
    /// </summary>
    public string LevelName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the command to stop the server.
    /// </summary>
    public string? StopCommand { get; set; } = null;

    /// <summary>
    /// Gets or sets the command to save the server state.
    /// </summary>
    public string? SaveCommand { get; set; } = null;

    /// <summary>
    /// Gets or sets the template for disconnecting a player, or <see langword="null"/>
    /// when the game declares no kick command. See <see cref="ModerationCommand"/> for
    /// how to read the player identity the template asks for.
    /// </summary>
    public string? KickCommand { get; set; } = null;

    /// <summary>
    /// Gets or sets the template for disconnecting a player and blocking them, or
    /// <see langword="null"/> when the game declares no ban command.
    /// </summary>
    public string? BanCommand { get; set; } = null;

    /// <summary>
    /// Gets or sets the template for lifting a block, or <see langword="null"/> when
    /// the game declares no unban command.
    /// </summary>
    public string? UnbanCommand { get; set; } = null;

    /// <summary>
    /// Gets or sets the advisory presentation metadata for the blueprint's game
    /// (display name, requirements). Null when the blueprint declares no metadata.
    /// </summary>
    public BlueprintMetadata? Metadata { get; set; } = null;

    /// <summary>
    /// Returns a string that represents the current object.
    /// </summary>
    /// <returns>A string that represents the current object.</returns>
    public override string ToString()
    {
        return $"Blueprint: {Name}, " +
               $"Ports: {Ports.ToUfwSpec()}, " +
               $"BlueprintType: {BlueprintType}, " +
               $"SteamAppId: {SteamAppId}, " +
               $"ClientSteamAppId: {ClientSteamAppId}, " +
               $"IsSteamAccountRequired: {IsSteamAccountRequired}, " +
               $"ExecutableFile: {ExecutableFile}, " +
               $"ExecutableSubdirectory: {ExecutableSubdirectory}, " +
               $"ExecutableArguments: {ExecutableArguments}, " +
               $"LevelName: {LevelName}, " +
               $"StopCommand: {StopCommand ?? "None"}, " +
               $"SaveCommand: {SaveCommand ?? "None"}, " +
               $"KickCommand: {KickCommand ?? "None"}, " +
               $"BanCommand: {BanCommand ?? "None"}, " +
               $"UnbanCommand: {UnbanCommand ?? "None"}";
    }
}
