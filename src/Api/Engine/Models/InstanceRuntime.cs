
namespace TheKrystalShip.KGSM.Api.Engine;

/// <summary>
/// Represents the runtime environment for an instance.
/// </summary>
public enum InstanceRuntime
{
    /// <summary>
    /// The instance runs natively.
    /// </summary>
    Native,

    /// <summary>
    /// The instance runs in a container.
    /// </summary>
    Container
}