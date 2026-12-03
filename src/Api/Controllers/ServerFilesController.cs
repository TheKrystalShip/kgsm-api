using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TheKrystalShip.Api.Contracts;
using TheKrystalShip.Api.Services.Aggregation;
using TheKrystalShip.Api.Services.Audit;
using TheKrystalShip.Api.Services.Auth;
using TheKrystalShip.Api.Services.Files;
using TheKrystalShip.KGSM.Core.Interfaces;
using TheKrystalShip.KGSM.Core.Models;

namespace TheKrystalShip.Api.Controllers;

/// <summary>
/// The file browser &amp; editor — <c>GET /servers/{id}/files</c> (list one directory, lazy),
/// <c>GET /servers/{id}/files/content</c> (read a text file) and <c>PUT /servers/{id}/files/content</c>
/// (save an existing text file). Everything is scoped to the instance's working directory; paths ride a
/// <c>?path=</c> query (relative, server-canonicalized — never a route segment, an encoding/injection
/// minefield). Reads take <c>kgsm:server.files.read</c> and the save <c>kgsm:server.files.write</c>, at the
/// server — reading is its own action, apart from reading the server, because file contents routinely hold
/// secrets (rcon passwords, tokens, webhook URLs).
/// <para>
/// The controller does its own engine-provisioned/unknown-id pre-check (<c>IInstanceService.GetInstanceInfo</c>
/// via the chokepoint); the actual jailed list/read/write is the engine layer's <c>IInstanceFiles</c> — the single
/// filesystem authority shared with the assistant — reached
/// through the kgsm-api-owned <see cref="IInstanceFileService"/> wrapper (status mapping + presentation
/// hints only, no I/O of its own). A save is a mutation with no kgsm event, so the API writes the
/// <c>file.write</c> audit row itself (the <c>auth.*</c> direct-write pattern, no double-write) — recording
/// <c>path</c>/<c>sizeBytes</c>/<c>sha256</c> but NEVER the content.
/// </para>
/// </summary>
[ApiController]
[Route("api/v1/servers/{id}/files")]
public sealed class ServerFilesController(
    ServerAggregator aggregator,
    ApiJournal journal,
    ApiOptions options) : ControllerBase
{
    /// <summary>
    /// List one directory (lazy — one directory per request, no recursion). <c>?path=</c> is relative to
    /// the working dir; empty/absent = the root.
    /// <list type="bullet">
    /// <item><c>200</c> — the listing (<c>{ path, truncated, entries[] }</c>).</item>
    /// <item><c>400</c> — the path is not a directory.</item>
    /// <item><c>404</c> — unknown server id, or the path is missing / escapes the jail.</item>
    /// <item><c>503</c> — the kgsm engine is not provisioned (or the working dir is unavailable).</item>
    /// </list>
    /// </summary>
    [HttpGet]
    [RequiresAction(ActionIds.ServerFilesRead)]
    public async Task<IActionResult> List(string id, [FromQuery] string? path, CancellationToken ct)
    {
        Jail jail = await TryResolveJail(id, ct).ConfigureAwait(false);
        if (jail.Error is not null) return jail.Error;

        ListResult result = jail.Files!.ListDirectory(id, path, options.FilesMaxEntries);
        return result.Status switch
        {
            FileOp.Ok => Ok(new DirListingDto(result.Path, result.Truncated, result.Entries.Select(ToDto).ToArray())),
            FileOp.NotADirectory => Error(StatusCodes.Status400BadRequest, "bad_request", "not a directory"),
            FileOp.Unavailable => Error(StatusCodes.Status503ServiceUnavailable, "unavailable",
                "the instance working directory is unavailable"),
            // OutOfJail folds into 404 — never reveal that a path resolved outside the host jail.
            _ => NotFound(),
        };
    }

    /// <summary>
    /// Read a text file's raw content + an sha256 etag (for optimistic concurrency on save).
    /// <list type="bullet">
    /// <item><c>200</c> — the content (<c>{ path, encoding, content, sizeBytes, mtime, etag }</c>).</item>
    /// <item><c>404</c> — unknown server id, or the path is missing / not a regular file / escapes the jail.</item>
    /// <item><c>409</c> — the file is binary (<c>file_binary</c>) or too large (<c>file_too_large</c>) — can't open honestly.</item>
    /// <item><c>503</c> — the kgsm engine is not provisioned (or the working dir is unavailable).</item>
    /// </list>
    /// </summary>
    [HttpGet("content")]
    [RequiresAction(ActionIds.ServerFilesRead)]
    public async Task<IActionResult> Read(string id, [FromQuery] string? path, CancellationToken ct)
    {
        Jail jail = await TryResolveJail(id, ct).ConfigureAwait(false);
        if (jail.Error is not null) return jail.Error;

        ReadResult result = jail.Files!.ReadFile(id, path, options.FilesMaxEditBytes);
        return result.Status switch
        {
            FileOp.Ok => Ok(new FileContentDto(result.Path, "utf-8", result.Content!, result.SizeBytes, result.Mtime, result.Etag!)),
            FileOp.Binary => Error(StatusCodes.Status409Conflict, "file_binary", "this file is binary and can't be opened in the editor"),
            FileOp.TooLarge => Error(StatusCodes.Status409Conflict, "file_too_large", "this file is too large to open in the editor"),
            FileOp.Unavailable => Error(StatusCodes.Status503ServiceUnavailable, "unavailable",
                "the instance working directory is unavailable"),
            _ => NotFound(), // NotFound / NotAFile / OutOfJail
        };
    }

    /// <summary>
    /// Find entries anywhere below <c>?path=</c> whose name matches <c>?pattern=</c> (a glob), or whose
    /// path does when the pattern contains a <c>/</c>. Archived copies under a <c>backups</c> directory
    /// are excluded — an archived config is not the file a question about the live server is about.
    /// <list type="bullet">
    /// <item><c>200</c> — the matches (<c>{ path, truncated, incomplete, matches[] }</c>).</item>
    /// <item><c>400</c> — no pattern, or one that is not usable as a glob.</item>
    /// <item><c>404</c> — unknown server id, or the path is missing / escapes the jail.</item>
    /// <item><c>503</c> — the kgsm engine is not provisioned (or the working dir is unavailable).</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// A game's own config lives at a game-specific depth — Palworld's is five levels down — so
    /// reaching it through <c>GET /files</c> is a request per level, which is why walking cannot be
    /// composed from listing.
    /// </remarks>
    [HttpGet("find")]
    [RequiresAction(ActionIds.ServerFilesRead)]
    public async Task<IActionResult> Find(
        string id, [FromQuery] string? path, [FromQuery] string? pattern, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return Error(StatusCodes.Status400BadRequest, "bad_request", "pattern is required");

        Jail jail = await TryResolveJail(id, ct).ConfigureAwait(false);
        if (jail.Error is not null) return jail.Error;

        FindResults result = jail.Files!.Find(id, path, pattern, options.FilesMaxEntries);
        return result.Status switch
        {
            FileOp.Ok => Ok(new FileFindDto(
                result.Path, result.Truncated, result.Incomplete, [.. result.Matches.Select(ToDto)])),
            FileOp.NotAFile => Error(StatusCodes.Status400BadRequest, "bad_request",
                "that is not a usable search pattern"),
            FileOp.NotADirectory => Error(StatusCodes.Status400BadRequest, "bad_request", "not a directory"),
            FileOp.Unavailable => Error(StatusCodes.Status503ServiceUnavailable, "unavailable",
                "the instance working directory is unavailable"),
            _ => NotFound(),
        };
    }

    /// <summary>
    /// Search a text file, or the text files below a directory, for the regular expression <c>?pattern=</c>, as
    /// grep does, returning the lines it reports. <c>?path=</c> names the file or the directory (the root when
    /// absent). grep's options: <c>?ignoreCase=</c> (default true), <c>?before=</c>, <c>?after=</c> and
    /// <c>?context=</c> (lines around each match, at most 50; a context line carries <c>context:true</c>),
    /// <c>?invert=</c> (the lines that do not match), <c>?include=</c> (a file-name glob for a walk),
    /// <c>?maxPerFile=</c> (matches read from each file), <c>?count=</c> (each file's count in <c>counts</c>, no
    /// lines), <c>?filesOnly=</c> (each matching file once) and <c>?maxHits=</c> (matches in all, at most 1000,
    /// default the listing cap). Every file is read a line at a time whatever its size; binaries are skipped and
    /// archived copies are excluded, exactly as in <c>find</c>.
    /// <list type="bullet">
    /// <item><c>200</c> — the hits (<c>{ path, truncated, incomplete, hits[], counts? }</c>).</item>
    /// <item><c>400</c> — no pattern, or one that is not a valid expression.</item>
    /// <item><c>404</c> — unknown server id, or the path is missing / escapes the jail.</item>
    /// <item><c>503</c> — the kgsm engine is not provisioned (or the working dir is unavailable).</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// The counterpart to finding by name, and equally uncomposable: a caller who knows the setting and
    /// not the file would otherwise read every file in the tree to look for it, and a server's log runs to
    /// megabytes that only a search through it answers.
    /// </remarks>
    [HttpGet("search")]
    [RequiresAction(ActionIds.ServerFilesRead)]
    public async Task<IActionResult> Search(
        string id, [FromQuery] string? path, [FromQuery] string? pattern,
        [FromQuery] bool ignoreCase = true, [FromQuery] int? before = null, [FromQuery] int? after = null,
        [FromQuery] int? context = null, [FromQuery] bool invert = false, [FromQuery] string? include = null,
        [FromQuery] int? maxPerFile = null, [FromQuery] bool count = false, [FromQuery] bool filesOnly = false,
        [FromQuery] int? maxHits = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return Error(StatusCodes.Status400BadRequest, "bad_request", "pattern is required");

        Jail jail = await TryResolveJail(id, ct).ConfigureAwait(false);
        if (jail.Error is not null) return jail.Error;

        var search = new FileSearchOptions(
            MaxHits: Math.Clamp(maxHits ?? options.FilesMaxEntries, 1, MaxSearchHits),
            IgnoreCase: ignoreCase,
            FilesOnly: filesOnly,
            Before: Math.Clamp(before ?? context ?? 0, 0, MaxContextLines),
            After: Math.Clamp(after ?? context ?? 0, 0, MaxContextLines),
            Invert: invert,
            Include: string.IsNullOrWhiteSpace(include) ? null : include,
            MaxPerFile: maxPerFile is > 0 ? maxPerFile : null,
            CountOnly: count);
        SearchResults result = jail.Files!.Search(id, path, pattern, search);
        return result.Status switch
        {
            FileOp.Ok => Ok(new FileSearchDto(
                result.Path, result.Truncated, result.Incomplete,
                [.. result.Hits.Select(h => new FileSearchHitDto(h.Path, h.Line, h.Text, h.Context))],
                count ? [.. (result.Counts ?? []).Select(c => new FileSearchCountDto(c.Path, c.Count))] : null)),
            FileOp.NotAFile => Error(StatusCodes.Status400BadRequest, "bad_request",
                "that is not a valid search expression"),
            FileOp.NotADirectory => Error(StatusCodes.Status400BadRequest, "bad_request", "not a file or a directory"),
            FileOp.Unavailable => Error(StatusCodes.Status503ServiceUnavailable, "unavailable",
                "the instance working directory is unavailable"),
            _ => NotFound(),
        };
    }

    /// <summary>
    /// A window of a text file's lines, read a line at a time whatever the file's size: <c>?count=</c> lines
    /// (default 200, at most 5000) from line <c>?from=</c> (default 1), or the last <c>?count=</c> with
    /// <c>?tail=true</c>. Each line carries its number, and the answer says how many lines the file has.
    /// <list type="bullet">
    /// <item><c>200</c> — the window (<c>{ path, lines[{number, text}], totalLines, sizeBytes, mtime }</c>).</item>
    /// <item><c>400</c> — a <c>from</c> or <c>count</c> under 1.</item>
    /// <item><c>404</c> — unknown server id, or the path is missing / not a regular file / escapes the jail.</item>
    /// <item><c>409</c> — the file is binary (<c>file_binary</c>).</item>
    /// <item><c>503</c> — the kgsm engine is not provisioned (or the working dir is unavailable).</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// The editor's read (<c>GET content</c>) takes the whole file and is capped for the page that renders it; a
    /// reader that wants lines, such as an assistant reading a server's log, takes them here.
    /// </remarks>
    [HttpGet("lines")]
    [RequiresAction(ActionIds.ServerFilesRead)]
    public async Task<IActionResult> Lines(
        string id, [FromQuery] string? path, [FromQuery] int from = 1, [FromQuery] int count = DefaultLines,
        [FromQuery] bool tail = false, CancellationToken ct = default)
    {
        if (from < 1 || count < 1)
            return Error(StatusCodes.Status400BadRequest, "bad_request", "from and count are 1 or more");

        Jail jail = await TryResolveJail(id, ct).ConfigureAwait(false);
        if (jail.Error is not null) return jail.Error;

        LinesResult result = jail.Files!.ReadLines(id, path, from, Math.Min(count, MaxLines), tail);
        return result.Status switch
        {
            FileOp.Ok => Ok(new FileLinesDto(
                result.Path, [.. result.Lines.Select(l => new FileLineDto(l.Number, l.Text))],
                result.TotalLines, result.SizeBytes, result.Mtime)),
            FileOp.Binary => Error(StatusCodes.Status409Conflict, "file_binary", "this file is binary and has no lines"),
            FileOp.Unavailable => Error(StatusCodes.Status503ServiceUnavailable, "unavailable",
                "the instance working directory is unavailable"),
            _ => NotFound(),
        };
    }

    /// <summary>The most matches one search returns.</summary>
    private const int MaxSearchHits = 1000;

    /// <summary>The most lines of context a search reports on either side of a match.</summary>
    private const int MaxContextLines = 50;

    /// <summary>The lines a window holds when the request names no count.</summary>
    private const int DefaultLines = 200;

    /// <summary>The most lines one window holds.</summary>
    private const int MaxLines = 5000;

    /// <summary>
    /// Save (overwrite) an EXISTING text file — atomic write, preserving the file mode. The body is
    /// <c>{ content, etag?, origin? }</c>; an <c>etag</c> mismatch (the file changed on disk since read)
    /// returns <c>412</c>. On success, writes a <c>file.write</c> audit row (path/size/sha256 only — never
    /// the content).
    /// <list type="bullet">
    /// <item><c>200</c> — saved (<c>{ path, sizeBytes, mtime, etag }</c>).</item>
    /// <item><c>400</c> — missing <c>content</c>, or a bad origin.</item>
    /// <item><c>404</c> — unknown server id, or the file does not exist (v1 = save-existing only) / escapes the jail.</item>
    /// <item><c>409</c> — the target is binary/too-large/non-regular (refuse to clobber).</item>
    /// <item><c>412</c> — the <c>etag</c> no longer matches (the file changed on disk).</item>
    /// <item><c>503</c> — the kgsm engine is not provisioned (or the working dir is unavailable).</item>
    /// </list>
    /// </summary>
    [HttpPut("content")]
    [RequiresAction(ActionIds.ServerFilesWrite)]
    public async Task<IActionResult> Save(string id, [FromQuery] string? path, [FromBody] SaveFileRequest? body, CancellationToken ct)
    {
        if (body?.Content is not string content)
            return Error(StatusCodes.Status400BadRequest, "bad_request", "content is required");

        if (!TryResolveOrigin(body.Origin, out string origin))
            return Error(StatusCodes.Status400BadRequest, "bad_request",
                "unknown origin; expected one of: ui, assistant, discord, api");

        Jail jail = await TryResolveJail(id, ct).ConfigureAwait(false);
        if (jail.Error is not null) return jail.Error;

        WriteResult result = jail.Files!.SaveFile(id, path, content, body.Etag, options.FilesMaxEditBytes);

        switch (result.Status)
        {
            case FileOp.Ok:
                await WriteAuditAsync(id, result, origin, ct).ConfigureAwait(false);
                return Ok(new SaveFileResultDto(result.Path, result.SizeBytes, result.Mtime, result.Etag!));
            case FileOp.EtagMismatch:
                return Error(StatusCodes.Status412PreconditionFailed, "precondition_failed",
                    "the file changed on disk since it was loaded — reload and reapply your changes");
            case FileOp.Binary:
                return Error(StatusCodes.Status409Conflict, "file_binary", "this file is binary and can't be edited");
            case FileOp.TooLarge:
                return Error(StatusCodes.Status409Conflict, "file_too_large", "the new content exceeds the edit-size limit");
            case FileOp.NotAFile:
                return Error(StatusCodes.Status409Conflict, "conflict", "the target is not a regular file");
            case FileOp.Unavailable:
                return Error(StatusCodes.Status503ServiceUnavailable, "unavailable",
                    "the instance working directory is unavailable");
            default:
                return NotFound(); // NotFound (no create in v1) / OutOfJail
        }
    }

    // ---- audit (direct write, no double-write — kgsm runs nothing here) --------------------------

    // The path, the size and the hash — never the content. An instance's configuration files hold
    // rcon passwords, tokens and webhook URLs, so the record identifies the write rather than
    // reproducing it.
    private Task WriteAuditAsync(string id, WriteResult result, string origin, CancellationToken ct) =>
        journal.FileWrittenAsync(
            id, result.Path, result.SizeBytes, result.Etag,
            AuditPrincipal.ActorString(User) ?? "", AuditMapping.NormalizeOrigin(origin), ct);

    // ---- shared instance/jail resolution (mirrors ServerConfigController) ------------------------

    private readonly record struct Jail(IInstanceFileService? Files, IActionResult? Error);

    /// <summary>Resolve the instance (and the file service, the engine layer-backed and gated the same way) or
    /// the matching error result: 503 if the engine is unprovisioned, 404 if the id is unknown, 503 if
    /// the engine reports no working dir. The actual jail root lookup + I/O now happens inside the engine layer's
    /// <c>IInstanceFiles</c> (by instance name, not a pre-resolved path) — this pre-check exists purely to
    /// preserve the existing degrade/404 behaviour before making that call.</summary>
    private async Task<Jail> TryResolveJail(string id, CancellationToken ct)
    {
        if (HttpContext.RequestServices.GetService(typeof(IInstanceService)) is not IInstanceService instances)
            return new Jail(null, Error(StatusCodes.Status503ServiceUnavailable, "unavailable",
                "the kgsm engine is not provisioned on this host"));

        if (!await ExistsAsync(id, ct).ConfigureAwait(false))
            return new Jail(null, NotFound());

        Instance? instance = instances.GetInstanceInfo(id);
        if (instance is null)
            return new Jail(null, NotFound());

        if (string.IsNullOrWhiteSpace(instance.WorkingDir))
            return new Jail(null, Error(StatusCodes.Status503ServiceUnavailable, "unavailable",
                "the instance working directory is unavailable"));

        // Registered in lockstep with IInstanceService (both gated on KgsmProvisioned — Startup.cs), so
        // this is guaranteed non-null once the check above passed; resolved lazily (not constructor-
        // injected) for the same reason IInstanceService is: an unprovisioned engine must degrade to the
        // 503 above, not a DI construction failure.
        var files = (IInstanceFileService?)HttpContext.RequestServices.GetService(typeof(IInstanceFileService));
        return new Jail(files, null);
    }

    private async Task<bool> ExistsAsync(string id, CancellationToken ct)
    {
        IReadOnlyList<Server> servers = await aggregator.GetServersAsync(ct).ConfigureAwait(false);
        return servers.Any(s => string.Equals(s.Id, id, StringComparison.Ordinal));
    }

    private static bool TryResolveOrigin(string? raw, out string origin)
    {
        origin = raw?.Trim().ToLowerInvariant() is { Length: > 0 } o ? o : AuditOrigin.Api;
        return AuditOrigin.IsCallerDeclarable(origin);
    }

    private ObjectResult Error(int statusCode, string code, string message) =>
        StatusCode(statusCode, new ErrorEnvelope(new ErrorBody(code, message)));

    // ---- entry → wire DTO (adds the presentation-only `lang` hint for editable files) -----------

    private static FileEntryDto ToDto(FsEntry e) => new(
        e.Name, e.Kind, e.SizeBytes, e.Mtime, e.Editable,
        e.Editable == true && e.Kind == EntryKind.File ? LangHint(e.Name) : null,
        e.Reason);

    /// <summary>A small extension → highlight-language hint (presentation only; the FE may ignore it).
    /// Honest <c>null</c> for an unrecognized extension (the FE falls back to plain text).</summary>
    private static string? LangHint(string name)
    {
        string ext = Path.GetExtension(name).ToLowerInvariant();
        return ext switch
        {
            ".cfg" => "cfg",
            ".conf" or ".ini" or ".properties" => "ini",
            ".json" => "json",
            ".yaml" or ".yml" => "yaml",
            ".xml" => "xml",
            ".toml" => "toml",
            ".sh" or ".bash" => "bash",
            ".lua" => "lua",
            ".txt" or ".log" or ".md" => "text",
            _ => null,
        };
    }
}
