using System.Text.Json.Serialization;

namespace TheKrystalShip.Api.Contracts;

/// <summary>
/// The wire form of this contract, reflection-free.
/// </summary>
/// <remarks>
/// <para>
/// <b>The names are the contract and they are not on the records.</b> A property's wire name comes
/// from a naming policy rather than an attribute, so a consumer holding only the records would be
/// holding types whose correctness depends on it configuring the same policy — which nothing checks
/// and nothing fails on. Shipping the serialization beside the shapes is what makes the package a
/// contract rather than a set of class definitions.
/// </para>
/// <para>
/// <b>Every root a caller reads is registered here.</b> A source-generated context has no reflection
/// fallback: a type that is not registered throws at the first attempt to serialize it, which is loud
/// and immediate rather than silent. Nested types come along on their own, so only the roots are
/// listed. Adding a route a member calls means adding its root here.
/// </para>
/// <para>
/// <see cref="ApiJson"/> configures the same policy for a reflection-based pipeline, which is what
/// kgsm-api's own controllers use. The two are held to each other by test rather than by convention.
/// </para>
/// </remarks>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    Converters = [typeof(Iso8601UtcDateTimeOffsetConverter)])]
// Servers, their lifecycle and what a command did.
[JsonSerializable(typeof(List<Server>))]
[JsonSerializable(typeof(Server))]
[JsonSerializable(typeof(CommandRequest))]
[JsonSerializable(typeof(CommandAccepted))]
[JsonSerializable(typeof(Job))]
[JsonSerializable(typeof(InstallRequest))]
// An instance's files.
[JsonSerializable(typeof(DirListingDto))]
[JsonSerializable(typeof(FileContentDto))]
[JsonSerializable(typeof(FileFindDto))]
[JsonSerializable(typeof(FileSearchDto))]
[JsonSerializable(typeof(FileLinesDto))]
[JsonSerializable(typeof(SaveFileRequest))]
[JsonSerializable(typeof(SaveFileResultDto))]
// What the server printed.
[JsonSerializable(typeof(ConsoleScrollback))]
// Its configuration and its settings.
[JsonSerializable(typeof(ServerConfig))]
[JsonSerializable(typeof(ServerConfigPatch))]
[JsonSerializable(typeof(ServerConfigApplied))]
[JsonSerializable(typeof(ServerSettings))]
[JsonSerializable(typeof(ServerSettingsPatch))]
// Its backups.
[JsonSerializable(typeof(ServerBackupList))]
[JsonSerializable(typeof(CreateBackupRequest))]
[JsonSerializable(typeof(RestoreBackupRequest))]
[JsonSerializable(typeof(PruneBackupsRequest))]
// Who is on it, and what may be done to them.
[JsonSerializable(typeof(PlayersResponse))]
[JsonSerializable(typeof(ModerationResult))]
// Readings over time.
[JsonSerializable(typeof(MetricsHistoryResponse))]
// The host itself.
[JsonSerializable(typeof(List<Host>))]
[JsonSerializable(typeof(Host))]
[JsonSerializable(typeof(HostPortsDto))]
// What can be installed.
[JsonSerializable(typeof(List<LibraryEntry>))]
// What happened.
[JsonSerializable(typeof(AuditPage))]
// What a component IS, how it is configured, and what it has logged. Registered because these are
// the shapes a component serves ABOUT ITSELF: an anchor is a peer of every node rather than something
// one of them hosts, so nothing next door can answer for it and it renders its own surface through
// this contract. A Native-AOT component reaches for a source-generated context and has no reflection
// to fall back on, so a shape that is not here is a shape it cannot write.
[JsonSerializable(typeof(ServicesSnapshot))]
[JsonSerializable(typeof(ComponentService))]
[JsonSerializable(typeof(ComponentConfigView))]
[JsonSerializable(typeof(ComponentConfigUpdate))]
[JsonSerializable(typeof(ComponentConfigApplyResult))]
[JsonSerializable(typeof(LogPage))]
// Moving a server between nodes: the person-facing routes, and what the two nodes say to each other.
[JsonSerializable(typeof(TransferCreateRequest))]
[JsonSerializable(typeof(TransferTicket))]
[JsonSerializable(typeof(TransferStartRequest))]
[JsonSerializable(typeof(TransferPreflight))]
[JsonSerializable(typeof(TransferAccepted))]
[JsonSerializable(typeof(TransferOutcome))]
[JsonSerializable(typeof(TransferAbortRequest))]
[JsonSerializable(typeof(TransferPartHash))]
[JsonSerializable(typeof(TransferCommit))]
// Creating a blueprint, and checking its text without saving it.
[JsonSerializable(typeof(CreateBlueprintRequest))]
[JsonSerializable(typeof(SaveBlueprintResultDto))]
[JsonSerializable(typeof(ValidateBlueprintRequest))]
[JsonSerializable(typeof(BlueprintValidationDto))]
// The roster a person's token reads from the entry node.
[JsonSerializable(typeof(ClusterMembersResponse))]
// And the one shape every refusal arrives in.
[JsonSerializable(typeof(ErrorEnvelope))]
public sealed partial class ApiContractsJson : JsonSerializerContext;
