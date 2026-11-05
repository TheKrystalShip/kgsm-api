using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using TheKrystalShip.KGSM.Engine.Blueprints;
using TheKrystalShip.KGSM.Engine.Contracts.Blueprints;
using TheKrystalShip.KGSM.Engine.Contracts.Invocation;
using TheKrystalShip.KGSM.Engine.Contracts.Operations;
using ContractsTier = TheKrystalShip.KGSM.Engine.Contracts.Events.BlueprintTier;

namespace TheKrystalShip.KGSM.Api.Engine;

/// <summary>
/// The write side of the blueprint catalog. A write runs the <c>kgsm blueprint create|update|delete</c>
/// command, which validates before it writes, replaces the user file whole and journals the change; this
/// class renders and parses the structured native-blueprint draft and reads a blueprint's raw text. The
/// location of a blueprint file is the engine core's answer, never derived here.
/// </summary>
public sealed class BlueprintFiles(EngineBackend engine, ILogger<BlueprintFiles> logger) : IBlueprintFiles
{
    private const int BinaryScanBytes = 8192;

    public FileOpResult<FileStat> Create(
        NativeBlueprintDraft draft, bool overwrite = false, string? actor = null, string? origin = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (string.IsNullOrWhiteSpace(draft.Native.ExecutableFile))
            return FileOpResult<FileStat>.Fail(FileOpOutcome.InvalidDraft, "native.executable_file is required");
        if (!IsSafeName(draft.Name))
            return FileOpResult<FileStat>.Fail(FileOpOutcome.OutOfJail, "blueprint name must be a safe lowercase slug");

        bool exists = UserFile(draft.Name) is not null;
        if (exists && !overwrite)
            return FileOpResult<FileStat>.Fail(FileOpOutcome.AlreadyExists);

        return Write(draft.Name, BlueprintScaffold.Render(draft), exists, actor, origin);
    }

    public FileOpResult<BlueprintFileContent> ReadRaw(string name, long maxBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!IsSafeName(name))
            return FileOpResult<BlueprintFileContent>.Fail(FileOpOutcome.OutOfJail, "blueprint name must be a safe lowercase slug");

        // FindBlueprint rather than a parse, so a malformed blueprint stays readable.
        BlueprintResolution resolution = engine.Reader.FindBlueprint(name);
        if (string.IsNullOrWhiteSpace(resolution.Resolved))
            return FileOpResult<BlueprintFileContent>.Fail(FileOpOutcome.NotFound);

        string real = resolution.Resolved;
        ContractsTier tier = resolution.Tier ?? ContractsTier.User;

        FileInfo info = new(real);
        if (!info.Exists) return FileOpResult<BlueprintFileContent>.Fail(FileOpOutcome.NotFound);
        if (info.Length > maxBytes) return FileOpResult<BlueprintFileContent>.Fail(FileOpOutcome.TooLarge);

        byte[] bytes;
        try { bytes = File.ReadAllBytes(real); }
        catch (IOException) { return FileOpResult<BlueprintFileContent>.Fail(FileOpOutcome.NotFound); }
        catch (UnauthorizedAccessException ex) { return FileOpResult<BlueprintFileContent>.Fail(FileOpOutcome.IoError, ex.Message); }

        if (LooksBinary(bytes))
            return FileOpResult<BlueprintFileContent>.Fail(FileOpOutcome.Binary);

        return FileOpResult<BlueprintFileContent>.Ok(new BlueprintFileContent
        {
            Name = name,
            Content = Encoding.UTF8.GetString(bytes),
            Path = real,
            Tier = tier == ContractsTier.User ? TheKrystalShip.KGSM.Core.Models.BlueprintTier.User : TheKrystalShip.KGSM.Core.Models.BlueprintTier.System,
            HasSystemOriginal = resolution.Candidates.Any(c => c.Tier == ContractsTier.System && c.Exists),
            SizeBytes = bytes.LongLength,
            Mtime = info.LastWriteTimeUtc,
            Etag = Etag(bytes),
        });
    }

    public FileOpResult<FileStat> WriteRaw(string name, string content, BlueprintWriteOptions opts)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(opts);
        if (!IsSafeName(name))
            return FileOpResult<FileStat>.Fail(FileOpOutcome.OutOfJail, "blueprint name must be a safe lowercase slug");

        byte[] bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
        if (bytes.LongLength > opts.MaxBytes)
            return FileOpResult<FileStat>.Fail(FileOpOutcome.TooLarge);

        if (opts.ExpectedEtag is not null)
        {
            // The guard is against the file the caller READ, which for a first override is the system file.
            string? resolved = engine.Reader.FindBlueprint(name).Resolved;
            if (!EtagMatches(resolved, opts.ExpectedEtag))
                return FileOpResult<FileStat>.Fail(FileOpOutcome.EtagMismatch);
        }

        return Write(name, content, UserFile(name) is not null, opts.Actor, opts.Origin);
    }

    public FileOpResult Remove(string name, string? actor = null, string? origin = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!IsSafeName(name))
            return FileOpResult.Fail(FileOpOutcome.OutOfJail);
        if (UserFile(name) is null)
            return FileOpResult.Fail(FileOpOutcome.NotFound);

        EngineResult<BlueprintWriteReport> result = engine.Cli
            .DeleteBlueprintAsync(name, EngineBackend.Caller(actor, origin)).GetAwaiter().GetResult();
        return result.IsSuccess ? FileOpResult.Ok() : FileOpResult.Fail(FileOpOutcome.IoError, result.Message);
    }

    public FileOpResult<bool> Exists(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return IsSafeName(name)
            ? FileOpResult<bool>.Ok(UserFile(name) is not null)
            : FileOpResult<bool>.Fail(FileOpOutcome.OutOfJail);
    }

    public string Render(NativeBlueprintDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return BlueprintScaffold.Render(draft);
    }

    public FileOpResult<NativeBlueprintDraft> TryParse(string yaml)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        (NativeBlueprintDraft? draft, string? problem) = BlueprintScaffold.TryParse(yaml);
        return draft is null
            ? FileOpResult<NativeBlueprintDraft>.Fail(FileOpOutcome.InvalidDraft, problem ?? "the file is not a native blueprint")
            : FileOpResult<NativeBlueprintDraft>.Ok(draft);
    }

    /// <summary>The user's file for a name, or null when the user has none.</summary>
    private string? UserFile(string name)
    {
        BlueprintResolution resolution = engine.Reader.FindBlueprint(name);
        BlueprintCandidate? user = resolution.Candidates.FirstOrDefault(c => c.Tier == ContractsTier.User);
        return user is { Exists: true } ? user.Path : null;
    }

    private FileOpResult<FileStat> Write(string name, string yaml, bool update, string? actor, string? origin)
    {
        EngineCaller caller = EngineBackend.Caller(actor, origin);
        EngineResult<BlueprintWriteReport> result = update
            ? engine.Cli.UpdateBlueprintAsync(name, yaml, caller).GetAwaiter().GetResult()
            : engine.Cli.CreateBlueprintAsync(name, yaml, caller).GetAwaiter().GetResult();

        if (!result.IsSuccess)
        {
            logger.LogDebug("The engine refused blueprint {Name}: {Message}", name, result.Message);
            string[] errors = result.Error is { Details.Count: > 0 } error ? [.. error.Details] : [result.Message];
            return FileOpResult<FileStat>.Fail(FileOpOutcome.InvalidDraft, errors);
        }

        byte[] bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(yaml);
        string path = result.Value!.Path;
        DateTimeOffset mtime;
        try { mtime = new FileInfo(path).LastWriteTimeUtc; }
        catch (IOException) { mtime = default; }

        return FileOpResult<FileStat>.Ok(new FileStat { SizeBytes = bytes.LongLength, Mtime = mtime, Etag = Etag(bytes) });
    }

    private static bool IsSafeName(string? name) => BlueprintScaffold.IsSafeName(name);

    private static string Etag(byte[] bytes) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static bool EtagMatches(string? path, string expected)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try { return string.Equals(Etag(File.ReadAllBytes(path)), expected, StringComparison.Ordinal); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool LooksBinary(byte[] bytes)
    {
        int scan = Math.Min(bytes.Length, BinaryScanBytes);
        for (int i = 0; i < scan; i++)
            if (bytes[i] == 0) return true;
        try
        {
            _ = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
            return false;
        }
        catch (DecoderFallbackException) { return true; }
    }
}
