#!/usr/bin/env bash
#
# deploy-common.sh — the shared parameter block + helpers for this project's deploy scripts.
#
# Sourced by BOTH deploy/setup.sh (the one-shot privileged host provisioning) and
# deploy/deploy.sh (the headless code delivery). Every path, unit name and user lives here
# exactly once, so the two entry points can never disagree about what this project installs.
#
# This file is vendored per repo — each repo carries its own copy so a standalone clone deploys with
# no umbrella checkout present. The canonical source is tks/scripts/deploy-template/. A repo's own
# lines are its PROJECT BLOCK and, at the end, its PROJECT HELPERS; everything else is the template's,
# written by the template's vendor.sh and checked by `vendor.sh --check`.
#
# Not executable on its own.

# This file only DEFINES things; every variable below is consumed by the two scripts that
# source it, which shellcheck cannot see from here.
# shellcheck disable=SC2034

set -euo pipefail

# ── Identity (needed by the project block below) ──────────────────────────────
REPO_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

# The user that owns the install and runs the service. Everything is provisioned FOR this
# user so that day-to-day deploys need no privilege at all.
DEPLOY_USER="${KGSM_DEPLOY_USER:-$(id -un)}"
DEPLOY_GROUP="${KGSM_DEPLOY_GROUP:-$(id -gn)}"

# ── PROJECT BLOCK — the only part that changes per repo ───────────────────────
PROJECT="kgsm-api"

UNITS=("kgsm-api.service")
ENABLE_UNITS=("kgsm-api.service")

PREFIX="/opt/${PROJECT}"

ENV_DIR="/etc/${PROJECT}"
ENV_FILE="${ENV_DIR}/${PROJECT}.env"
ENV_EXAMPLE="${REPO_DIR}/deploy/${PROJECT}.env.example"

HEALTH_TRIES="${HEALTH_TRIES:-30}"

# This project's leaf config descriptor — the JSON declaring its full configurable surface, which
# kgsm-api reads to render the Control Panel's config page for this leaf. setup.sh creates the
# discovery directory; deploy.sh installs the file there unprivileged on every deploy, so the
# descriptor can never be older than the binary it describes. Format: kgsm-docs/reference/leaf-config-descriptor.md.
# Leave empty for a project that is not a leaf (nothing is installed and nothing is asserted).
LEAF_DESCRIPTOR="${REPO_DIR}/deploy/${PROJECT}.leaf.json"

# The leaf id kgsm-api knows this project by — the descriptor's "id", its filename stem in the
# discovery dir, and the {leaf} segment of the API's config route. Usually the project name minus
# the kgsm- prefix; a project whose leaf id differs from that sets it explicitly.
LEAF_ID="${PROJECT#kgsm-}"

# The API's unit is host-neutral (User=/Group= are already the service user), so it installs
# verbatim. Substitution still runs so a host with a different service user works unchanged.
render_unit() {   # $1 = unit filename
    sed "s/^User=.*/User=${DEPLOY_USER}/; s/^Group=.*/Group=${DEPLOY_GROUP}/" \
        "${REPO_DIR}/deploy/$1"
}

# Where to prove the API actually serves. The bind comes from Api__Urls, which the operator
# env file overrides (this host serves HTTPS on :443 and plain HTTP on loopback:8097, while the
# unit's built-in default is :8080). Resolve it rather than hardcoding a port — a health check
# aimed at the wrong scheme or port fails a deploy that actually succeeded.
resolve_health_url() {
    local urls="" u hostport
    # systemd EnvironmentFile format (KEY=VALUE / # comments); a plain grep is the safe reader —
    # do NOT source it, it can hold values systemd parses but bash would mangle.
    if [[ -r "$ENV_FILE" ]]; then
        urls="$(grep -E '^[[:space:]]*Api__Urls=' "$ENV_FILE" 2>/dev/null \
                  | tail -n1 | cut -d= -f2- | tr -d '"'"'"' ')"
    fi
    [[ -n "$urls" ]] || urls="$(grep -E '^Environment=Api__Urls=' "${REPO_DIR}/deploy/${UNITS[0]}" \
                                  | tail -n1 | cut -d= -f3-)"
    # Prefer a plain-HTTP endpoint: the HTTPS one may carry a cert this host cannot verify locally.
    for u in ${urls//;/ }; do
        if [[ "$u" == http://* ]]; then
            hostport="${u#http://}"
            printf 'http://%s/health' "${hostport/0.0.0.0/127.0.0.1}"
            return 0
        fi
    done
    printf 'http://127.0.0.1:8080/health'
}

HEALTH_URL="${HEALTH_URL:-$(resolve_health_url)}"

health_probe() {
    curl -fsS -o /dev/null --max-time 2 "$HEALTH_URL" 2>/dev/null
}
# Runtime leaf-config wiring: the per-leaf systemd drop-ins + the scoped polkit rule that let the
# API APPLY per-leaf config at runtime (the Services panel). Privileged and one-shot, so it belongs
# in setup rather than in every deploy. setup-leaf-config.sh keeps its own drift guard: it refuses
# to install a drop-in for a unit its polkit template cannot restart, which is what keeps the leaf
# set in lockstep with LeafCatalog.cs.
# Serving this node's cluster names. The API keeps a key and a certificate per name in a directory of its
# own, writes one generated site into the directory every KGSM component's sites live in, and reloads
# the web server through a grant that allows exactly that. The generated site includes this component's
# proxy rules, which are reviewable content installed from the repo and written by nothing at runtime.
TLS_DIR="/var/lib/kgsm/tls/${PROJECT}"
SITES_DIR="/var/lib/kgsm/nginx"
LOCATIONS_SRC="${REPO_DIR}/deploy/nginx/${PROJECT}.locations"
SITES_INCLUDE_SRC="${REPO_DIR}/deploy/nginx/${PROJECT}.sites.conf"
NGINX_RELOAD_TEMPLATE="${REPO_DIR}/deploy/polkit/47-${PROJECT}-nginx-reload.rules.in"
NGINX_RELOAD_DST="/etc/polkit-1/rules.d/47-${PROJECT}-nginx-reload.rules"

setup_serving() {
    if [[ ! -d /etc/nginx ]]; then
        log "nginx is not installed on this host — this node's names are published, and served by nothing here"
        return 0
    fi

    # Keys live here, readable by this component alone; the web server reads them as root.
    $SUDO install -d -m 0700 -o "$DEPLOY_USER" -g "$DEPLOY_GROUP" "$TLS_DIR"

    # Shared by every component on the machine, each writing and including only its own file. Setgid so
    # a file keeps the directory's group whichever component writes it.
    if [[ ! -d "$SITES_DIR" ]]; then
        log "creating ${SITES_DIR} — the sites KGSM components generate"
        $SUDO install -d -m 2775 -o "$DEPLOY_USER" -g "$DEPLOY_GROUP" "$SITES_DIR"
    fi

    $SUDO install -D -m 0644 -o root -g root "$LOCATIONS_SRC" "/etc/nginx/kgsm/${PROJECT}.locations"
    # This component's own include, one per component, so two components on one machine never claim
    # the same file.
    $SUDO install -m 0644 -o root -g root "$SITES_INCLUDE_SRC" "/etc/nginx/conf.d/00-${PROJECT}-sites.conf"

    local rendered
    rendered="$(mktemp)"
    sed -e "s|@PROJECT@|${PROJECT}|g" -e "s|@SVC_USER@|${DEPLOY_USER}|g" "$NGINX_RELOAD_TEMPLATE" > "$rendered"
    if ! $SUDO cmp -s "$rendered" "$NGINX_RELOAD_DST" 2>/dev/null; then
        log "installing the web-server reload grant → ${NGINX_RELOAD_DST}"
        $SUDO install -D -m 0644 "$rendered" "$NGINX_RELOAD_DST"
    fi
    rm -f "$rendered"
}

setup_project_extras() {
    local script="$REPO_DIR/deploy/setup-leaf-config.sh"
    if [[ -x "$script" ]]; then
        log "wiring runtime leaf-config (drop-ins + scoped polkit restart grant) ..."
        SUDO="$SUDO" KGSM_API_USER="$DEPLOY_USER" "$script"
    else
        warn "deploy/setup-leaf-config.sh not found / not executable — skipping the leaf-config wiring."
        warn "runtime leaf configuration (the Services panel) stays inert; see deploy/leaf-config/README.md."
    fi
}
# The cluster secret every member on this host holds. One file rather than one copy per member: a
# machine can run more than one member of a cluster — a node and a DNS anchor — and they must all
# hold the same secret or each concludes separately that it is not clustered. Each unit loads it
# before its own env file; setup.sh seeds one when it finds none.
SHARED_CLUSTER_FILE="${KGSM_SHARED_CLUSTER_FILE:-/etc/kgsm/kgsm-cluster.env}"

# The cluster secret, seeded when this host has none, and this node's web-server site.
# Every install is a cluster, at least a cluster of one: members authenticate to each other with the
# cluster's secret, so a host with no secret file gets a generated one here. A host joining an existing
# cluster is given that cluster's secret instead (kgsm-meta/NODE-PROVISIONING.md §10·a).
#
# Never overwritten: a re-run on a clustered host must not split it apart. Owned by the deploying user
# so it can be edited without privilege; 0600 because it is a secret.
setup_project_config() {
    local secret
    if [[ ! -f "$SHARED_CLUSTER_FILE" ]]; then
        secret="$(openssl rand -hex 32)"
        log "seeding ${SHARED_CLUSTER_FILE} with a generated secret"
        $SUDO install -d -m 0755 "$(dirname "$SHARED_CLUSTER_FILE")"
        $SUDO install -m 0600 -o "$DEPLOY_USER" -g "$DEPLOY_GROUP" /dev/null "$SHARED_CLUSTER_FILE"
        $SUDO tee "$SHARED_CLUSTER_FILE" >/dev/null <<SHARED_CLUSTER
# ── KGSM cluster — read by every member on this host ──────────────────────────
# The secret every member of a cluster carries. It is what proves membership: a member trusts any
# caller bearing a service token signed with it. This one was generated on this machine; a machine
# joining another cluster takes that cluster's secret instead.
#
# Loaded by each member's unit BEFORE its own env file, so one member can override it deliberately —
# but a member holding a different secret is a member the others cannot authenticate, and nothing
# logs that as an error because "no cluster" and "wrong secret" look the same from here.
Cluster__Secret=${secret}

# Rotating: put the NEW secret above and the OLD one here, roll every member, then clear this. Both
# are accepted while it is set, so a roll needs no downtime.
Cluster__SecretPrevious=
SHARED_CLUSTER
        $SUDO chown "${DEPLOY_USER}:${DEPLOY_GROUP}" "$SHARED_CLUSTER_FILE"
        unset secret
    fi

    setup_serving
}
# ── END PROJECT BLOCK ─────────────────────────────────────────────────────────

# ── Derived paths (do not edit) ───────────────────────────────────────────────
# Where the REAL unit files live: a user-owned directory beside the project's config. systemd
# reaches them through a symlink at /etc/systemd/system/<unit> that setup.sh plants once. This
# is what lets deploy.sh update a unit with no sudo — it writes a file it owns, then asks
# systemd (via the polkit grant) to re-read it.
UNIT_DIR="${ENV_DIR}/systemd"
SYSTEMD_DIR="/etc/systemd/system"

# The polkit grant setup.sh installs: lets DEPLOY_USER drive systemctl for THIS project's units
# with no password and no interactive auth agent.
POLKIT_DST="/etc/polkit-1/rules.d/48-${PROJECT}-deploy.rules"

# The polkit rule's CONTENT is a committed file, not a heredoc, so what the host grants can be
# read and reviewed without running anything. Only the deploying user and the unit list cannot be
# known until install time, and those are the template's two placeholders.
POLKIT_TEMPLATE="${REPO_DIR}/deploy/polkit/48-${PROJECT}-deploy.rules.in"

render_polkit_rule() {
    [[ -f "$POLKIT_TEMPLATE" ]] || { err "missing polkit template: ${POLKIT_TEMPLATE}"; return 1; }

    local units_js="" u
    for u in "${UNITS[@]}"; do
        units_js+="        \"${u}\": true,"$'\n'
    done
    units_js="${units_js%$'\n'}"

    local rendered
    rendered="$(< "$POLKIT_TEMPLATE")"
    rendered="${rendered//@PROJECT@/${PROJECT}}"
    rendered="${rendered//@DEPLOY_USER@/${DEPLOY_USER}}"
    rendered="${rendered//@UNITS@/${units_js}}"
    printf '%s\n' "$rendered"
}

SERVICE="${UNITS[0]}"           # the primary unit, e.g. kgsm-api.service
PUBLISH_DIR="${REPO_DIR}/artifacts/publish"

# Where a component's config descriptor lands, and the two are separate directories because leaves and
# anchors are separate things. A LEAF is run by this node: kgsm-api scans the leaves directory, holds
# no list of its own, and a new leaf becomes configurable by landing a file there. An ANCHOR serves one
# capability to the whole cluster and is a peer of every node in it — sharing a machine with one is a
# deployment coincidence — so its descriptor records what runs here and is read by nothing that
# administers this node's services.
#
# Which directory a project uses is decided by the SUFFIX of the descriptor its build produced, and the
# generator refuses a suffix that disagrees with the identity the component declares. So a component
# cannot reach the wrong directory without failing its own build.
LEAF_DESCRIPTOR_DIR="${KGSM_LEAF_DESCRIPTOR_DIR:-/var/lib/kgsm/leaves}"
ANCHOR_DESCRIPTOR_DIR="${KGSM_ANCHOR_DESCRIPTOR_DIR:-/var/lib/kgsm/anchors}"

# Privileged-call indirection, used by setup.sh ONLY. deploy.sh never calls this. An automated
# run can set SUDO='sudo -A' + SUDO_ASKPASS=… to provision without an interactive prompt; no
# password is ever stored in the repo.
SUDO="${SUDO:-sudo}"

# ── Output helpers ────────────────────────────────────────────────────────────
log()  { printf '\033[1;34m>> %s\033[0m\n' "$*"; }
warn() { printf '\033[1;33m** %s\033[0m\n' "$*" >&2; }
err()  { printf '\033[1;31m!! %s\033[0m\n' "$*" >&2; }

# ── Shared preflight ──────────────────────────────────────────────────────────

# Refuse to run as root. Both entry points build/publish as the invoking user so the source
# tree never gains root-owned obj/bin, and setup.sh templates the grants with a real user.
refuse_root() {
    if [[ "${EUID:-$(id -u)}" -eq 0 ]]; then
        err "do NOT run this as root — run it as the service-owning user."
        err "setup.sh sudo's the few steps that need it; deploy.sh needs no privilege at all."
        exit 1
    fi
}

# The contract deploy.sh enforces before it touches anything: this host has been provisioned.
# A missing piece means setup.sh has not run (or has been undone) — say so and stop, rather
# than half-deploying or blocking on a password prompt that will never be answered.
require_setup() {
    local u problem=0

    [[ -d "$PREFIX" && -w "$PREFIX" ]] || {
        err "install prefix ${PREFIX} is missing or not writable by $(id -un)."; problem=1; }
    [[ -d "$UNIT_DIR" && -w "$UNIT_DIR" ]] || {
        err "unit directory ${UNIT_DIR} is missing or not writable by $(id -un)."; problem=1; }

    for u in "${UNITS[@]}"; do
        if [[ ! -L "${SYSTEMD_DIR}/${u}" ]]; then
            err "${SYSTEMD_DIR}/${u} is not a symlink into ${UNIT_DIR}."; problem=1
        elif [[ "$(readlink -f "${SYSTEMD_DIR}/${u}")" != "${UNIT_DIR}/${u}" ]]; then
            err "${SYSTEMD_DIR}/${u} points at $(readlink "${SYSTEMD_DIR}/${u}"), not ${UNIT_DIR}/${u}."
            problem=1
        fi
    done

    if [[ "$problem" -ne 0 ]]; then
        err ""
        err "this host is not provisioned for headless deploys of ${PROJECT}."
        err "run ONCE (it will ask for your sudo password):   ${REPO_DIR}/deploy/setup.sh"
        exit 1
    fi
}

# systemctl, unprivileged, via the polkit grant setup.sh installed. A denial here means the
# grant is missing — surface that as the actionable thing it is instead of a raw polkit error.
sysctl_do() {   # $@ = systemctl arguments
    # --no-ask-password: this path must fail fast rather than block on a prompt nobody will answer.
    if ! systemctl --no-ask-password "$@"; then
        err "systemctl $* was refused."
        err "the polkit grant for ${DEPLOY_USER} is missing or does not cover this unit."
        err "re-run: ${REPO_DIR}/deploy/setup.sh"
        return 1
    fi
}

# Poll health_probe until it passes. Used inside an `if`, so a failing probe never trips ERR.
wait_health() {
    local i
    for ((i = 1; i <= HEALTH_TRIES; i++)); do
        health_probe && return 0
        sleep 1
    done
    return 1
}

# Write the rendered units into UNIT_DIR (which we own — no privilege). Sets UNIT_CHANGED=1
# when any unit's content actually changed, so the caller can daemon-reload only when needed.
UNIT_CHANGED=0
install_units_unprivileged() {
    local u tmp
    UNIT_CHANGED=0
    for u in "${UNITS[@]}"; do
        tmp="$(mktemp)"
        render_unit "$u" > "$tmp"
        if ! cmp -s "$tmp" "${UNIT_DIR}/${u}"; then
            log "unit changed → ${UNIT_DIR}/${u}"
            install -m 0644 "$tmp" "${UNIT_DIR}/${u}"
            UNIT_CHANGED=1
        fi
        rm -f "$tmp"
    done
}

# Where this project's descriptor belongs, from the suffix its build produced. An unrecognised suffix
# is refused rather than guessed at: guessing puts an anchor on some node's service board, which has
# no symptom until somebody reads that board and believes it.
descriptor_dir_for() {
    case "$1" in
        *.anchor.json) printf '%s' "$ANCHOR_DESCRIPTOR_DIR" ;;
        *.leaf.json)   printf '%s' "$LEAF_DESCRIPTOR_DIR" ;;
        *)             return 1 ;;
    esac
}

# Install this project's config descriptor into the discovery directory its kind belongs to.
# Unprivileged: the directory is owned by DEPLOY_USER (setup.sh created it), so this is a plain file
# write.
#
# A project with no descriptor file describes nothing — nothing is installed and nothing fails. When
# the file IS present it is validated before it lands, because a reader skips a malformed one
# silently: catching it here is the difference between "the panel has no page for this" and knowing
# why.
install_leaf_descriptor() {
    [[ -n "${LEAF_DESCRIPTOR:-}" && -f "$LEAF_DESCRIPTOR" ]] || return 0

    local dir
    if ! dir="$(descriptor_dir_for "$LEAF_DESCRIPTOR")"; then
        err "${LEAF_DESCRIPTOR} ends in neither .leaf.json nor .anchor.json, so there is no"
        err "directory it belongs in. The suffix is what says whether this component is one of"
        err "this node's leaves or an anchor serving the whole cluster."
        return 1
    fi

    local dst="${dir}/${LEAF_ID}.json"

    # Validate what we can before it lands: it must parse, and its "id" must be the id this
    # project deploys under — a mismatch would install the file under a name kgsm-api then reads
    # back as a different leaf.
    if command -v python3 >/dev/null 2>&1; then
        if ! python3 - "$LEAF_DESCRIPTOR" "$LEAF_ID" <<'PY'
import json, sys
path, want = sys.argv[1], sys.argv[2]
try:
    d = json.load(open(path))
except Exception as e:
    sys.exit(f"{path} is not valid JSON: {e}")
if d.get("id") != want:
    sys.exit(f"{path} declares id={d.get('id')!r}, but this project deploys leaf id {want!r}.")
PY
        then
            err "refusing to install the leaf descriptor — kgsm-api would skip it and the"
            err "Control Panel would show no configuration for ${PROJECT}."
            return 1
        fi
    fi

    if [[ ! -d "$dir" ]]; then
        err "descriptor directory ${dir} is missing."
        err "run ONCE (it will ask for your sudo password):   ${REPO_DIR}/deploy/setup.sh"
        return 1
    fi

    if ! cmp -s "$LEAF_DESCRIPTOR" "$dst"; then
        log "config descriptor changed → ${dst}"
        install -m 0644 "$LEAF_DESCRIPTOR" "$dst"
    fi

    # The action manifest the build writes beside the descriptor, installed under the same name in
    # the actions/ directory beside it: the actions this component performs, which kgsm-api serves
    # for the node at /.well-known/tks-actions.json.
    local manifest="${LEAF_DESCRIPTOR%.json}.actions.json"
    if [[ -f "$manifest" ]]; then
        install -d -m 0755 "${dir}/actions"
        if ! cmp -s "$manifest" "${dir}/actions/${LEAF_ID}.json"; then
            log "action manifest changed → ${dir}/actions/${LEAF_ID}.json"
            install -m 0644 "$manifest" "${dir}/actions/${LEAF_ID}.json"
        fi
    fi

    # A component that declares another namespace's actions has one more manifest per namespace,
    # <name>.<namespace>.actions.json beside the descriptor, installed as <namespace>.json.
    local stem="${LEAF_DESCRIPTOR%.json}" extra space
    stem="${stem%.*}"
    for extra in "${stem}".*.actions.json; do
        [[ -f "$extra" ]] || continue
        space="${extra#"${stem}".}"
        space="${space%.actions.json}"
        [[ "$space" == leaf || "$space" == anchor ]] && continue
        install -d -m 0755 "${dir}/actions"
        if ! cmp -s "$extra" "${dir}/actions/${space}.json"; then
            log "action manifest changed → ${dir}/actions/${space}.json"
            install -m 0644 "$extra" "${dir}/actions/${space}.json"
        fi
    done

    # A component that has changed kind leaves its old files behind, and a stale descriptor in the
    # leaves directory is read as a leaf however the component now describes itself.
    local other_dir
    [[ "$dir" == "$ANCHOR_DESCRIPTOR_DIR" ]] && other_dir="$LEAF_DESCRIPTOR_DIR" || other_dir="$ANCHOR_DESCRIPTOR_DIR"
    local other
    for other in "${other_dir}/${LEAF_ID}.json" "${other_dir}/actions/${LEAF_ID}.json"; do
        if [[ -f "$other" ]]; then
            log "removing ${other} — this component is described in ${dir}"
            rm -f "$other"
        fi
    done
}

# ── PROJECT HELPERS — this project's own functions, if any, below this line ────

# The member wire.

# Whether this machine is part of a cluster. Read rather than configured: a deploy that had to be
# told would be a second place to say it, and the two would drift from what the service itself reads.
host_is_clustered() {
    [[ -r "$SHARED_CLUSTER_FILE" ]] || return 1
    grep -qE '^[[:space:]]*Cluster__Secret[[:space:]]*=[[:space:]]*[^[:space:]]' "$SHARED_CLUSTER_FILE"
}

# One setting's value out of the env file, blank when unset. Trailing whitespace and surrounding
# quotes go, because systemd strips them and a check that did not would refuse a working config.
env_setting() {
    [[ -r "$ENV_FILE" ]] || return 0
    sed -nE "s/^[[:space:]]*$1[[:space:]]*=[[:space:]]*//p" "$ENV_FILE" \
        | tail -n1 | sed -E 's/[[:space:]]+$//; s/^"(.*)"$/\1/; s/^'\''(.*)'\''$/\1/'
}

# Whether an address points back at whoever reads it. A loopback listener is unreachable from another
# machine, so nothing it carries crosses a network.
url_is_loopback() {
    local host="${1#*://}"; host="${host%%/*}"
    # A bracketed IPv6 literal carries colons of its own, so the brackets come off before the port
    # does — splitting on the first colon turns [::1]:8097 into "[", which is nobody's loopback.
    case "$host" in
        \[*\]*) host="${host#[}"; host="${host%%]*}" ;;
        *)        host="${host%%:*}" ;;
    esac
    case "$host" in
        localhost|127.*|::1|0:0:0:0:0:0:0:1) return 0 ;;
        *) return 1 ;;
    esac
}

# A member of a cluster carries identity assertions between machines: a call names the account it
# acts for, and the node at the far end resolves that account's authority itself. That header is an
# identity assertion, so it does not cross a network in clear — which makes a plain-http listener on
# anything but loopback, and a plain-http address offered to other members, both refusals rather than
# warnings.
#
# The pattern this asks for is TLS terminated in front of a loopback bind: nginx holds the
# certificate, the service binds 127.0.0.1, and one certificate lifecycle serves every member on the
# machine instead of one inside each component.
#
# A machine with no cluster secret is not a member and is not checked. Its API answers whoever is on
# its own network, which is the standalone deployment this must not disturb.
#
# The limit, stated because it decides where this can be relied on: a host provisioned from the
# package manager never runs this script, so the same rule is stated again by the service at startup.
assert_member_wire_is_encrypted() {
    host_is_clustered || return 0

    local problem=0 urls url public gossip
    urls="$(env_setting 'Api__Urls')"

    local IFS=';'
    for url in $urls; do
        url="${url#"${url%%[![:space:]]*}"}"
        [[ -n "$url" ]] || continue
        case "$url" in
            https://*) continue ;;
            http://*) ;;
            *) continue ;;
        esac
        url_is_loopback "$url" && continue
        # :80 answers the certificate challenge and redirects everything else, so it serves no API
        # surface and carries nothing. Every other plain-http listener does.
        [[ "${url##*:}" == "80" ]] && continue
        err "${url} serves this API in clear on an address other machines can reach."
        problem=1
    done
    unset IFS

    local setting
    for setting in Api__PublicBaseUrl Api__ClusterGossipUrl; do
        local value; value="$(env_setting "$setting")"
        [[ -n "$value" ]] || continue
        case "$value" in http://*) ;; *) continue ;; esac
        url_is_loopback "$value" && continue
        err "${setting}=${value} offers other members a plain-http address."
        problem=1
    done

    if (( problem )); then
        err ""
        err "this machine is a member of a cluster, and a member-to-member call names the account it"
        err "acts for. Put TLS in front of a loopback bind: point Api__Urls at 127.0.0.1, terminate"
        err "TLS in nginx, and state the https address the panel and other members reach it at."
        err "config: ${ENV_FILE}"
        return 1
    fi
}
