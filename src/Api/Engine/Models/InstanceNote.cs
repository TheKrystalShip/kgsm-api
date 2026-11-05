namespace TheKrystalShip.KGSM.Api.Engine;

/// <summary>
/// The names an instance's note goes by on the panel's settings surface, and the rules a body is held to. The
/// note itself is the engine's: it stores the plain text and records the author and the time.
/// </summary>
public static class InstanceNote
{
    /// <summary>The longest note body, in characters, after sanitizing.</summary>
    public const int MaxLength = TheKrystalShip.KGSM.Engine.Contracts.Instances.InstanceNote.MaxLength;

    /// <summary>The config key holding the body.</summary>
    public const string BodyKey = "note";

    /// <summary>The config key holding the author.</summary>
    public const string UpdatedByKey = "note_updated_by";

    /// <summary>The config key holding the time of the last write.</summary>
    public const string UpdatedAtKey = "note_updated_at";

    /// <summary>Normalizes a body the way the engine does before it measures it.</summary>
    public static string Sanitize(string? body) => TheKrystalShip.KGSM.Engine.Contracts.Instances.InstanceNote.Sanitize(body);
}
