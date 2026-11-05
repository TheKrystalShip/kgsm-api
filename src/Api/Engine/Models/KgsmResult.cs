namespace TheKrystalShip.KGSM.Api.Engine;

/// <summary>
/// The outcome of one engine command as this API's controllers read it: the engine's exit code, the
/// message of a success and the message of a refusal.
/// </summary>
/// <param name="ExitCode">The engine's exit code; 0 is success.</param>
/// <param name="Stdout">What the command reported on success.</param>
/// <param name="Stderr">Why the command refused, from the engine's error report.</param>
public record KgsmResult(int ExitCode, string Stdout = "", string Stderr = "")
{
    public bool IsSuccess => ExitCode == 0;

    public bool IsFailure => !IsSuccess;
}
