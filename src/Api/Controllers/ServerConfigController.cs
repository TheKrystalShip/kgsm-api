using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TheKrystalShip.Api.Contracts;
using TheKrystalShip.Api.Services.Aggregation;
using TheKrystalShip.Api.Services.Auth;
using TheKrystalShip.KGSM.Core.Interfaces;
using TheKrystalShip.KGSM.Core.Models;

namespace TheKrystalShip.Api.Controllers;

/// <summary>
/// Per-server editable runtime configuration — <c>GET /servers/{id}/config</c> (read) and
/// <c>PATCH /servers/{id}/config</c> (write one-or-more <c>key=value</c>). The SPA's settings panel renders
/// the form from the GET and saves through the PATCH. Reads take <c>kgsm:server.config.read</c>, the write
/// <c>kgsm:server.config.write</c>, at the server.
/// <para>
/// The engine is the single authority on what is settable: kgsm refuses identity/path/integration keys
/// (<see cref="ServerConfigMapping.IsEditableKey"/> mirrors that protected set). The PATCH validates every
/// key against the editable set BEFORE applying any (a stricter pre-check, never a bypass), then applies them
/// via the engine layer's per-key <c>SetInstanceConfigValue</c>; a key the engine still refuses surfaces its real
/// <c>4xx</c> detail. The controller still writes <strong>no audit row directly</strong> (no double-write) —
/// but the row is no longer absent: kgsm now emits <c>config.changed</c> per key (the engine layer 1.22.0),
/// and because the PATCH stamps actor+origin onto each <c>SetInstanceConfigValue</c>, the engine echo carries
/// provenance → <see cref="Services.Audit.KgsmAuditConsumer"/> writes one <c>config.set</c> row per event
/// (a multi-key PATCH ⇒ N events ⇒ N rows). The changed <em>value</em> is never carried (secret hygiene) —
/// only the key lands in the audit <c>meta</c>.
/// </para>
/// </summary>
[ApiController]
[Route("api/v1/servers/{id}/config")]
public sealed class ServerConfigController(ServerAggregator aggregator) : ControllerBase
{
    /// <summary>
    /// The instance's editable config (<c>{ serverId, values: { key: value } }</c>). The values map is keyed
    /// by kgsm's snake_case config keys (verbatim, so a PATCH can echo them back) and carries only the
    /// engine-editable keys. Projected from the single-instance info spawn (the <see cref="Instance"/> model
    /// already carries every config field).
    /// <list type="bullet">
    /// <item><c>404</c> — unknown server id.</item>
    /// <item><c>503</c> — the kgsm engine is not provisioned on this host.</item>
    /// <item><c>200</c> — the editable config.</item>
    /// </list>
    /// </summary>
    [HttpGet]
    [RequiresAction(ActionIds.ServerConfigRead)]
    public async Task<IActionResult> Get(string id, CancellationToken ct)
    {
        if (HttpContext.RequestServices.GetService(typeof(IInstanceService)) is not IInstanceService instances)
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable",
                "the kgsm engine is not provisioned on this host");

        // Honest 404 on an unknown id — the roster is the authority (the command-path discipline).
        if (!await ExistsAsync(id, ct).ConfigureAwait(false))
            return NotFound();

        // `instances info <name>` — the single-instance spawn the Instance model is built from; it carries
        // every config field, so the editable projection needs no second engine call. A null here is the
        // instance vanishing between the roster check and the read — treat as 404, never fabricate a blank.
        Instance? instance = instances.GetInstanceInfo(id);
        if (instance is null)
            return NotFound();

        return Ok(ServerConfigMapping.ToConfig(instance));
    }

    /// <summary>
    /// Apply one-or-more <c>key=value</c> config assignments. Every key is validated against the editable set
    /// first (any protected/unknown key ⇒ <c>400</c>, nothing applied); then each is written via
    /// <c>SetInstanceConfigValue</c>. kgsm <c>config-set</c> is per-key (not transactional), so a mid-apply
    /// engine refusal returns <c>400</c> naming the offending key and reports which keys were already applied
    /// (no feigned atomicity). On full success returns <c>200</c> with the fresh config.
    /// <list type="bullet">
    /// <item><c>400</c> — empty body, a protected/unknown key (pre-check), a bad origin, or an engine refusal.</item>
    /// <item><c>404</c> — unknown server id.</item>
    /// <item><c>503</c> — the kgsm engine is not provisioned on this host.</item>
    /// <item><c>200</c> — applied: <c>{ applied: [keys], config: { ... } }</c>.</item>
    /// </list>
    /// </summary>
    [HttpPatch]
    [RequiresAction(ActionIds.ServerConfigWrite)]
    public async Task<IActionResult> Patch(string id, [FromBody] ServerConfigPatch? body, CancellationToken ct)
    {
        if (body?.Values is not { Count: > 0 } values)
            return Error(StatusCodes.Status400BadRequest, "bad_request",
                "at least one key=value is required");

        if (!TryResolveOrigin(body?.Origin, out string origin))
            return Error(StatusCodes.Status400BadRequest, "bad_request",
                "unknown origin; expected one of: ui, assistant, discord, api");

        if (HttpContext.RequestServices.GetService(typeof(IInstanceService)) is not IInstanceService instances)
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable",
                "the kgsm engine is not provisioned on this host");

        if (!await ExistsAsync(id, ct).ConfigureAwait(false))
            return NotFound();

        // Pre-check: reject any non-editable key BEFORE applying anything (a stricter-than-engine gate, so a
        // partial write can never start on an obviously-protected key). The engine refusal stays the backstop.
        string[] rejected = values.Keys.Where(k => !ServerConfigMapping.IsEditableKey(k)).ToArray();
        if (rejected.Length > 0)
            return Error(StatusCodes.Status400BadRequest, "bad_request",
                $"protected or invalid config key(s): {string.Join(", ", rejected)}");

        // The server note's keys are engine-editable, but writing them here would bypass the encoding
        // and the attribution stamp the note endpoint applies — a raw body would land in a file that is
        // sourced as key="value". Point the caller at the surface that owns the note.
        string[] noteKeys = values.Keys.Where(ServerConfigMapping.IsNoteKey).ToArray();
        if (noteKeys.Length > 0)
            return Error(StatusCodes.Status400BadRequest, "bad_request",
                $"the server note is not editable here: use PUT/DELETE /servers/{{id}}/note "
                + $"(rejected: {string.Join(", ", noteKeys)})");

        // Written here, the window list would carry no author, and the scheduler runs no window nobody
        // set up. The settings surface writes it with the caller named as its author.
        if (values.Keys.Any(ServerConfigMapping.IsMaintenanceWindowsKey))
            return Error(StatusCodes.Status400BadRequest, "bad_request",
                "maintenance windows are not editable here: use PATCH /servers/{id}/settings");

        // actor = the bearer identity (discord:<username>), or null → kgsm's own OS-user fallback.
        string? actor = AuditPrincipal.ActorString(User);

        var applied = new List<string>(values.Count);
        foreach ((string key, string value) in values)
        {
            // A null JSON value is treated as a clear (config-set takes the empty string to clear the key);
            // SetInstanceConfigValue throws on a literal null, so coalesce to "".
            KgsmResult result = instances.SetInstanceConfigValue(id, key, value ?? "", actor, origin);
            if (!result.IsSuccess)
                return Error(StatusCodes.Status400BadRequest, "bad_request",
                    string.IsNullOrWhiteSpace(result.Stderr)
                        ? $"the engine refused '{key}' (exit {result.ExitCode}){AppliedTail(applied)}"
                        : $"{result.Stderr.Trim()}{AppliedTail(applied)}");
            applied.Add(key);
        }

        // Re-read so the client gets the authoritative post-write config without a second round-trip.
        Instance? fresh = instances.GetInstanceInfo(id);
        ServerConfig config = fresh is null
            ? new ServerConfig(id, values) // engine vanished mid-write — echo what we set rather than 500
            : ServerConfigMapping.ToConfig(fresh);

        return Ok(new ServerConfigApplied(applied, config));
    }

    // Whether the instance is in this host's roster (the honest 404 source, like ServersController).
    private async Task<bool> ExistsAsync(string id, CancellationToken ct)
    {
        IReadOnlyList<Server> servers = await aggregator.GetServersAsync(ct).ConfigureAwait(false);
        return servers.Any(s => string.Equals(s.Id, id, StringComparison.Ordinal));
    }

    // Append "(applied: a, b)" when a per-key write fails after others succeeded — honest about the
    // non-atomic partial state rather than implying nothing changed.
    private static string AppliedTail(IReadOnlyList<string> applied) =>
        applied.Count == 0 ? "" : $" (already applied: {string.Join(", ", applied)})";

    // Resolve the caller-declared driving surface (ui|assistant|discord|api, default api), the
    // ServersController convention; "system" (autonomous-only) and unknown values are rejected.
    private static bool TryResolveOrigin(string? raw, out string origin)
    {
        origin = raw?.Trim().ToLowerInvariant() is { Length: > 0 } o ? o : AuditOrigin.Api;
        return AuditOrigin.IsCallerDeclarable(origin);
    }

    private ObjectResult Error(int statusCode, string code, string message) =>
        StatusCode(statusCode, new ErrorEnvelope(new ErrorBody(code, message)));
}
