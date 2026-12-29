# Lacerte MCP

A local Windows MCP server that exposes Intuit Lacerte tax software (TY18+) as tools an LLM can call. Wraps the Lacerte SDK (`LacerteSDK.Access` COM/.NET + `LacerteDSII` ODBC) over JSON-RPC/stdio.

**Status:** v0.2.31 (Phase B mapping: many rows recorded in one call; System.Text.Json security update) — simulation fully tested; **live mode is wired end-to-end, and most of it is not yet verified on a real Lacerte install**: the office-PC runs have started (see HANDOFF.md). Live SDK client creates are off by default (`LACERTE_ALLOW_SDK_CREATE`). Live reads go through the Lacerte ODBC driver; every field write is read back and reported `verified` only when the stored value matches (else 9022 WriteNotVerified). A field is written only when its Lacerte screen and label are recorded (9026), a value must fit the field (9027), and nothing is written while the client is open in Lacerte (9028).

## What this is

* **Local bridge** — runs on the same Windows machine as Lacerte. There is no hosted variant possible (Lacerte SDK is local-only).
* **Read/Write/Create** — read DBF tables 1–7 + detail files + EF status; write per-field with TY21+ branching; create new clients.
* **Two modes** — `live` (real SDK) and `simulation` (in-memory DBF fixtures, default off-Windows) so most development can happen anywhere.

## What this MCP does NOT do

Bounding expectations up front saves a triage loop with the LLM:

* **Return preparation only as far as it's mapped and enabled** — every module (1040, 1120, 1120-S, 1065, 1041, …) can be read in full. New clients are created in Lacerte by hand: live SDK creates are off by default (9025), because on TY2025 the clients they made did not show in Lacerte. Income/deduction/K-1 amounts (detail rows) are written only when live detail writes are switched on (`install-http.ps1 -LiveDetailWrites`, i.e. `LACERTE_LIVE_DETAIL_WRITES=1`, after REGRESSION_CHECKLIST "FP-2 live items") AND their Series/Code is in the verified field dictionary — the server refuses anything else (9012). Client-level fields are writable only when their Lacerte screen and label are recorded: `lacerte-mcp map-diff record ... --screen --label` on the Lacerte PC (the operator enters one value on one screen; the entry keeps the screen, the label and the field's width). The three fields the SDK manual lists as writable (`C1_G4`, `C1_G12`, `C1_G13`) have no known screen and are refused (9026). The release ships the Individual taxpayer first name (`C1_2`, TY2025) and, since v0.2.24, the W-2's wages, Social Security wages and Medicare wages (detail Series 11 Codes 3, 5 and 7, TY2025); the other dictionaries ship empty. Until a field is recorded, return data is entered in Lacerte. See `docs/plans/filing-preparation.md`.
* **The AI never approves its own work** — for return preparation Claude builds a *proposal* (every intended entry with its source document and reasoning, plus hand-entry items and questions). Only a person approves it, on the control page's Proposals tab or with `lacerte-mcp proposal approve`; no MCP tool can. `install-http.ps1 -RequireApproval` (`LACERTE_REQUIRE_APPROVAL=1`) makes that the only way agents can write to a return. See `docs/plans/ai-preparation-roadmap.md`.
* **No e-filing actions** — read-only EF status via `lacerte_ef_status` (TY19+). Submitting, retransmitting, or correcting an e-file still happens in Lacerte's own UI.
* **No printing, PDF rendering, or third-party export** — DBF read/write + COM field-write only. Use Lacerte's File → Print or Print to PDF for any rendered output.
* **No organizer, client portal, letter template, or diagnostics-detail access** — those live in non-DBF Lacerte surfaces this MCP doesn't wire up.
* **Single-operator only** — no concurrency control across multiple Lacerte users sharing one datapath. Don't point two MCP servers at the same `LACERTE_DATA_PATH` simultaneously.
* **No archived / closed-copy / prior-firm-transfer file access** — the MCP sees the live working set under `{YY}Tax\{Module}Data`, not Lacerte's archive folders.
* **No live UI refresh** — writes land on disk, but the Lacerte editor only rereads on client close/reopen. Verify a write actually landed via `lacerte_client_read` / `lacerte_table_read` (see Troubleshooting); the Lacerte UI staleness is structural, not an MCP defect.

If you need any of the above, drive Lacerte directly — this MCP is designed to complement, not replace, the desktop UI.

## Architecture (one-line)

`MCP client ⇄ stdio ⇄ Tool layer ⇄ Session manager ⇄ {COM bridge | ODBC reader | Simulation store}`

Full architecture in [ARCHITECTURE.md](ARCHITECTURE.md). Per-decision rationale in [DECISIONS.md](DECISIONS.md). Product truth in [REQUIREMENTS.md](REQUIREMENTS.md).

## Try it (simulation mode)

You don't need Windows or a Lacerte install to kick the tires — the MCP ships with an in-memory 12-client seed fixture (`src/LacertMCP.Server/Session/Fixtures/SeedData.cs`) so you can wire the server into Claude Desktop (or any stdio MCP host) on macOS / Linux / Windows-without-Lacerte and ask the LLM to read the seeded clients.

**1. Build + point Claude Desktop at the sim-mode server.** Use the JSON snippet under "Install paths → Claude Desktop → Sim mode" below (the `LACERTE_SIMULATION=1` env var is the only thing that matters).

**2. Type these prompts verbatim in Claude Desktop to drive each seeded datapath:**

| Prompt to paste | What the LLM calls under the hood | Seeded ClientIDs you should see back |
| --- | --- | --- |
| "Set my Lacerte context to 2020 Individual at `C:\Lacerte\20Tax\IData`, then list every client." | `lacerte_set_context` + `lacerte_client_list` | `SMIT` (single), `JONE` (joint, 1 dep), `REJE` (EF rejected) |
| "Switch to 2024 Individual at `C:\Lacerte\24Tax\IData`, then list every client." | `lacerte_set_context` + `lacerte_client_list` | `BROW` (joint, 2 deps), `PEND` (EF Transmitted) |
| "Switch to 2024 Corporate at `C:\Lacerte\24Tax\CData`, then list every client and show me the state rows for ACME." | `lacerte_set_context` + `lacerte_client_list` + `lacerte_state_read` | `ACME` (CA + NY), `WIDG` (TX) |
| "Switch to 2024 Partnership at `C:\Lacerte\24Tax\PData`, then list every client and read PART's subclients." | `lacerte_set_context` + `lacerte_client_list` + `lacerte_subclient_read` | `PART` (3 partners: Alice / Bob / Carol) |

All 12 seeded ClientIDs (`SMIT`, `JONE`, `REJE`, `BROW`, `PEND`, `ACME`, `WIDG`, `PART`, `ORCH`, `HOLW`, `MAPL`, `BIRC`) live across the six sim datapaths. The simulation store is observationally identical to live mode for the happy path (CLAUDE.md two-mode discipline) so anything that works here works against a real Lacerte install once you flip `LACERTE_LIVE=1`.

## Quick start (dev / simulation mode)

The repo ships PowerShell wrappers under `scripts/` that resolve the user-local SDK automatically (the system-wide `dotnet` is runtime-only on most operator boxes):

```powershell
./scripts/build.ps1   # dotnet build LacertMCP.sln -c Debug -p:Platform=x64
./scripts/test.ps1    # dotnet test ... --no-build
./scripts/smoke.ps1   # status + doctor + dumper + server-startup probe (HANDOFF.md "Verify Before Continuing")
```

Or invoke the SDK directly:

```powershell
# Use the user-local .NET 8 SDK (system-wide dotnet is runtime-only on this box)
& "$env:USERPROFILE\.dotnet\dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64
& "$env:USERPROFILE\.dotnet\dotnet.exe" test  src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64

# On-demand coverage spot-check (P14-041 — no CI gate, just measurement)
& "$env:USERPROFILE\.dotnet\dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --collect:"XPlat Code Coverage" --settings src/LacertMCP.Tests/coverlet.runsettings

# Smoke-test the CLI
& src/LacertMCP.Cli/bin/x64/Debug/lacerte-mcp.exe status
& src/LacertMCP.Cli/bin/x64/Debug/lacerte-mcp.exe doctor   # exit 2 = PARTIAL (warnings, or Windows-only probes skipped off-Windows); exit 1 = a probe failed (e.g. fresh checkout with no AppID — run `lacerte-mcp register` or let a sim test fixture seed it); exit 0 = all green, no warns (Windows + Lacerte install)
```

The MCP server binary is `src/LacertMCP.Server/bin/x64/Debug/LacertMCP.Server.exe`. It runs in simulation mode by default off-Windows or when `LACERTE_SIMULATION=1`.

## Network mode + control page (recommended for the office)

The Lacerte SDK only works on the PC that has Lacerte, so in the office the MCP runs **on that PC** as an always-on tailnet service and every agent connects to it over Tailscale:

```powershell
# On the Lacerte PC, in the unzipped release folder, PowerShell as Administrator:
powershell -ExecutionPolicy Bypass -File .\install-http.ps1            # live mode
powershell -ExecutionPolicy Bypass -File .\install-http.ps1 -DataRoot \\fileserver\Lacerte   # data on a share (normally read from Lacerte's settings)
powershell -ExecutionPolicy Bypass -File .\install-http.ps1 -DefaultTaxYear 2025         # sign in for this tax year (default: newest installed)
powershell -ExecutionPolicy Bypass -File .\install-http.ps1 -Uninstall          # saves the recorded field map and dictionary to %APPDATA%\lacerte-mcp first
```

* Runs `LacertMCP.Server.exe --http` (live) at logon, restarts it if it stops, answers on `http://<Tailscale IP>:8767` and `http://localhost:8767` only (it listens on `http://+:8767/`, the address the installer reserves, and refuses any request that arrives on another network address), firewall open to `100.64.0.0/10` only. The server only opens client data under the data root. Without `-DataRoot` a re-run keeps the saved data root without asking (since v0.2.23; it prints a note when Lacerte's own settings name another folder), and a first install uses the folder Lacerte's own settings keep its data in (it asks when that can't be told); see [Lacerte data on a file server](#lacerte-data-on-a-file-server). `-DataRoot`, `-Port` and `-Simulation` are remembered in `%LOCALAPPDATA%\LacertMCP\install.json`, so a re-run without them keeps them. Run the installer from the unzipped release folder, not from the install. To change a setting later, run the installer of the version that is installed (unzip that version's `LacertMCP-v<version>.zip` to a new folder and call `& "<folder>\install-http.ps1" <options>` by its full path). Since v0.2.22 the installer refuses to put an older release over a newer install (`-AllowDowngrade` to do it on purpose).
* **Control page** at `http://<Tailscale IP>:8767/`: health (live/sim, 24h sign-in countdown, the CLI's own sign-in ("CLI sign-in (lacerte-mcp)"), ODBC driver, SDK, writable-field map, data folders, Tailscale), *Sign in to Lacerte* / *Reconnect*, **Access** (per tailnet device: No access / Read only / Read & write), connected agents with the client file each is working in, data-folder test reads, activity timeline, storage.
* **Connections:** each agent connection is a session. One idle for 24 hours (`LACERTE_HTTP_SESSION_IDLE_HOURS`), or open across a server restart or update, is closed; the next call gets HTTP 404 "Session not found" with the reason, and the client must start a new session (most MCP clients reconnect by themselves; otherwise reconnect the Lacerte connector or restart the client).
* **Workstations (easy way):** on the workstation, in PowerShell: `irm http://<Tailscale IP>:8767/setup.ps1 | iex`. It registers the Lacerte MCP with Claude Desktop (classic + Store installs), Claude Code and Codex on that PC: no admin, no Node. Claude Code connects over HTTP directly; Claude Desktop and Codex go through a small stdio-to-HTTP bridge (`%LOCALAPPDATA%\LacerteMcpClient\bridge.ps1`, Windows PowerShell only) that reconnects by itself if the Lacerte PC restarts. The workstation then shows as **Ran setup** on the Access tab: grant it Read only or Read & write there. Re-run to update; `$env:LACERTE_MCP_UNINSTALL='1'; irm ... | iex` removes it. The control page's **Agents** tab shows the exact line with a Copy button.
* Agents (manual): `claude mcp add --transport http lacerte http://<Tailscale IP>:8767/mcp` (give the device access on the Access tab first).
* **Who can call it:** there is no API key or token. A tailnet device is identified by Tailscale and gets nothing (403) until it is granted Read only or Read & write on the Access tab; callers on the Lacerte PC itself have write access. `lacerte-mcp doctor` shows the grants (**Endpoint access** row). Also limit the port in the Tailscale ACL (next section).
* Each connection has its own active context, so two agents can't redirect each other's writes. Read-only devices can never write.
* `GET /healthz` (loopback only) returns 200/503 with the same checks, for watchdogs.
* **Updating:** `& "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update` pulls the latest GitHub release, verifies its SHA-256, backs up the install, stops the server, swaps the files, restarts it and checks `/healthz`. If the new version doesn't come up, it rolls back. No admin needed, and the writable-field map and field-dictionary entries built on this PC are kept. To make it automatic, run `... update --schedule daily` once (a per-user scheduled task, 03:00 by default; `--schedule off` removes it). A new version reaches the PC when a `v*` tag is pushed (`.github/workflows/release.yml` publishes the release). See [`lacerte-mcp update`](#lacerte-mcp-update).

### Tailscale ACL

Tailnet membership alone should not reach the MCP. In the Tailscale admin console (Access controls), allow port 8767 on the Lacerte PC only from the AI server's device, for example (tag names are yours to choose):

```json
{
  "tagOwners": { "tag:lacerte-pc": ["autogroup:admin"], "tag:ai-server": ["autogroup:admin"] },
  "acls": [
    { "action": "accept", "src": ["tag:ai-server"], "dst": ["tag:lacerte-pc:8767"] }
  ]
}
```

Check the result with Tailscale's policy preview before saving. If the policy file also has a broad rule (such as the default allow-all), the port stays open to everyone it covers: narrow that rule too. A workstation that runs `setup.ps1` needs its own entry. The per-device grants on the Access tab still apply on top of the ACL.

### Lacerte data on a file server

Many offices keep Lacerte's data on a file server, often through a mapped drive (Lacerte's data path `B:\Lacerte\25TAX\IDATA`, where `B:` is `\\server\share`). Then `C:\Lacerte` may still hold an old local copy, which the MCP must not read. The first real-data PC had exactly that.

* **Data root** = the folder that holds Lacerte's `{YY}TAX` folders (in the example, `B:\Lacerte`). The installer reads it from Lacerte's own settings (`lacerte-mcp data-root --lacerte-root`). It stores the network path (`\\server\share\Lacerte`), because a drive letter belongs to one Windows sign-in and may not be connected when the server starts at logon, and sets `LACERTE_ALLOW_UNC=1`, which allows network paths **only under the data root**. Both go into `install.json` and the Startup launcher, and `lacerte-mcp update` keeps them.
* `lacerte-mcp data-root` shows, for each return type, the folder Lacerte uses (a user's option file `OPT*.w{Y}` beats the machine-wide `OPMaster.w{Y}`; history lists never decide) next to the data root, and says whether they agree and which copy is older. Lacerte can keep return types in different places (e.g. Individual on the file server, everything else on `C:\Lacerte`): then the data root names each place, separated by `;`. `lacerte-mcp data-root --from-lacerte` (or `--set "<folder>[;<folder>]"`) sets it and restarts the server, without Administrator.
* `lacerte-mcp doctor` (**Lacerte data path** row) and `/healthz` (**Data root**, **Data folders**, **Lacerte data path**) are red when no return type's folder is under the data root or the share can't be opened, yellow when some types are outside it, green when every type's folder is. `/healthz` also says how long after start the share first answered. `lacerte_list_datapaths` marks each folder `lacerteUses` (true only for the folder Lacerte uses for that type and year) and lists Lacerte's folders under `configured` (`inUse`, `underRoot`). `lacerte_set_context` refuses a folder Lacerte does not use for that type and year (an old copy), with 9013.
* Reading Lacerte's settings: Intuit does not document where Lacerte stores its data path. The MCP reads (never writes) the option files in `C:\Lacerte\{YY}tax\OPTION{YY}` (`OPT*.w{Y}`, `OPMaster.w{Y}`: INI sections `[IND]`, `[PAR]`, … key `1`), the option folder named in `NetDir.w{Y}`, and `%APPDATA%\Lacerte\w{YY}tax.ini`. This layout comes from third-party sources and is **not yet confirmed on a real install**; `lacerte-mcp data-root --verbose` lists every file it read.
* A live read that does not finish in 120 s (`LACERTE_READ_TIMEOUT_SECONDS`) fails with `9206 DataReadTimeout` instead of hanging, for example when the share stops answering.
* **Lacerte open on the same PC can hold the data file.** On the office PC, with Lacerte 2025 open, every read of the data folder on the file server waited until Lacerte closed (earlier the same day reads worked with Lacerte open; what makes the difference is not known yet). While a Lacerte program (`W{YY}TAX.EXE`) runs on the PC, the server first tries a one-row read (15 s at most, `LACERTE_HELD_CHECK_SECONDS`, once a minute per folder) and answers `9207 DataHeldByLacerte` ("Lacerte is holding the data file") instead of waiting 120 s; a folder with a read still waiting fails at once. Doctor's **Lacerte open on this PC** row tries the same read. `lacerte-mcp lock-check` records what holds the file (Lacerte programs, the data file and its SQLite side files, whether it opens alongside Lacerte, how long a one-row read takes): run it with Lacerte closed, at the client list, with a client open and right after a save. Until the cause is found, reads of a network data folder may only work while Lacerte is closed on that PC. Lacerte open on another workstation can't be seen.

## Install paths (per MCP client)

### Claude Desktop (`claude_desktop_config.json`)

For an operator install, run `./scripts/release.ps1` to produce `dist/LacertMCP-v0.1.0/LacertMCP-v0.1.0.zip` (the zip is staged inside a per-version subdirectory so prior release artifacts aren't wiped — the script also prints the exact path on success). Unzip it on the operator box (e.g. to `C:\LacertMCP\`), then point Claude Desktop at the staged server binary:

```json
{
  "mcpServers": {
    "lacerte": {
      "command": "C:\\LacertMCP\\server\\LacertMCP.Server.exe",
      "env": {
        "LACERTE_LIVE": "1",
        "LACERTE_DATA_PATH": "C:\\Lacerte\\24data",
        "LACERTE_DEFAULT_TAX_YEAR": "2024",
        "LACERTE_APP_NAME": "Operator Lacerte MCP",
        "LACERTE_DEBUG_WIRE": "0"
      }
    }
  }
}
```

> Tip: Windows accepts forward slashes in JSON paths — `"command": "C:/LacertMCP/server/LacertMCP.Server.exe"` works and avoids the double-backslash gotcha when hand-editing the config.

**Sim mode** — no Lacerte install required; uses the in-memory 12-client seed fixture (`src/LacertMCP.Server/Session/Fixtures/SeedData.cs`). Use this to confirm the wiring before pointing the MCP at real return data:

```json
{
  "mcpServers": {
    "lacerte": {
      "command": "C:\\LacertMCP\\server\\LacertMCP.Server.exe",
      "env": {
        "LACERTE_SIMULATION": "1"
      }
    }
  }
}
```

First call to verify wiring: `lacerte_set_context dataPath="C:\\Lacerte\\24Tax\\IData" taxYear=2024 module="I"` then `lacerte_client_list` returns the seeded BROW + PEND clients. The other seeded datapaths are `C:\Lacerte\20Tax\IData` (SMIT, JONE, REJE), `C:\Lacerte\24Tax\CData` (ACME, WIDG), `C:\Lacerte\24Tax\PData` (PART with 3 partner subclients), `C:\Lacerte\24Tax\SData` (S-corps ORCH with 2 shareholders, HOLW with none) and `C:\Lacerte\24Tax\FData` (trusts MAPL with 2 beneficiaries, BIRC with none).

For dev / sim against the source tree, swap `C:\\LacertMCP\\server\\LacertMCP.Server.exe` for `C:\\path\\to\\LacertMCP\\src\\LacertMCP.Server\\bin\\x64\\Release\\LacertMCP.Server.exe`. To switch from live to sim mode, drop `LACERTE_LIVE` + `LACERTE_DATA_PATH` from the env block and add `LACERTE_SIMULATION=1` (the in-memory seed provides the datapaths above).

### Cursor / Windsurf / opencode (same JSON shape)

Drop the same block into the host's MCP-servers config file (Cursor: `~/.cursor/mcp.json`; Windsurf: settings → MCP servers).

### Generic stdio MCP host

```yaml
command: C:\path\to\LacertMCP.Server.exe
transport: stdio
env:
  LACERTE_LIVE: "1"
  LACERTE_DATA_PATH: C:\Lacerte\24data
```

Sim variant (no Lacerte required):

```yaml
command: C:\path\to\LacertMCP.Server.exe
transport: stdio
env:
  LACERTE_SIMULATION: "1"
```

### Environment variables (full reference)

| Var | Required? | Default | Purpose |
|---|---|---|---|
| `LACERTE_LIVE` | one of LIVE / SIMULATION required | unset | `1` enables live SDK on Windows. |
| `LACERTE_SIMULATION` | one of LIVE / SIMULATION required | `1` off-Windows | `1` forces simulation regardless of platform. |
| `LACERTE_DATA_PATH` | advisory only | unset | Quoted in ODBC-error remediations and probed by `lacerte-mcp doctor`. NOT auto-applied to session context — every session must still call `lacerte_set_context`. |
| `LACERTE_DEFAULT_TAX_YEAR` | recommended | unset | Tax year the server signs in to Lacerte for, and the year `lacerte_set_context` uses when it omits one. Unset: sign-in uses the newest Lacerte year installed under `LACERTE_DATA_ROOT` (a `{YY}Tax` folder holding `OPTION{YY}` or `Setup{YY}`), and moves to the next one if Lacerte answers that the year is not set up. `install-http.ps1` writes it into the Startup launcher (`-DefaultTaxYear`). `lacerte-mcp default-year` shows the year in use. |
| `LACERTE_APP_NAME` | recommended | `Operator Lacerte MCP` | Friendly name in the SDK consent dialog. Also the default for `lacerte-mcp register/login --app-name`, so the CLI registers under the same name the server uses. |
| `LACERTE_APP_ID` | runtime read-only | from Credential Manager | Source of truth is Windows Credential Manager (set via `lacerte-mcp register`). |
| `LACERTE_DEBUG_WIRE` | optional | `0` | `1` logs COM + SQL to `logs/lacerte-YYYYMMDD.log`. Secrets redacted. |
| `LACERTE_DEBUG_LOG_PATH` | optional | `./logs` | Override the log directory. |
| `LACERTE_LOG_LEVEL` | optional | `Information` | Minimum host log level (`Trace`..`Critical`/`None`). |
| `LACERTE_ALLOW_UNC` | optional | unset | `1` permits network (`\\server\share`) paths, **only under `LACERTE_DATA_ROOT`** (unset root: refused). A path on a mapped drive is checked as its network path. `install-http.ps1` and `lacerte-mcp data-root --set` write it for a network data root. |
| `LACERTE_DEBUG_LOG_MAX_BYTES` / `_MAX_DIR_BYTES` / `_RETENTION_DAYS` / `_RESULT_SAMPLE` / `_FULL_RESULTS` | optional | unset | Debug-log rotation caps, retention, result sampling. See `.env.example`. |
| `LACERTE_HEARTBEAT_SECONDS` | optional | `30` | Heartbeat JSON write cadence to `%TEMP%/lacerte-mcp-heartbeat-{pid}.json` (per-process so multiple MCP hosts don't clobber each other; pid, mode, auth countdown, build version). `0`, negative, or an unparseable value disables; values above 86400 (24h) are clamped down to 86400. External watchers enumerate `lacerte-mcp-heartbeat-*.json` and read file mtime + JSON to check liveness + 24h-auth state without speaking MCP. |
| `LACERTE_BULK_WRITE_MAX` | optional | `500` | Per-call entry cap shared by `lacerte_field_write_bulk` + `lacerte_detail_write_bulk`; exceeding throws 9020. |
| `LACERTE_BULK_CREATE_MAX` | optional | `100` | Per-call entry cap for `lacerte_client_create_bulk`; exceeding throws 9020. |
| `LACERTE_HTTP_SESSION_IDLE_HOURS` | optional | `24` | Always-on server only. Hours an idle agent connection is kept (1–720). A call on a closed connection gets HTTP 404 "Session not found" with the reason; the client must start a new session (most reconnect by themselves). The 32-connection limit still closes the oldest idle one first. |
| `LACERTE_HELD_CHECK_SECONDS` | optional | `15` | While Lacerte runs on this PC, seconds the one-row check read may take before a read fails with 9207 DataHeldByLacerte ("Lacerte is holding the data file"); `0` turns the check off (reads then wait up to `LACERTE_READ_TIMEOUT_SECONDS`). |
| `LACERTE_READ_TIMEOUT_SECONDS` | optional | `120` | Seconds one live ODBC read may take before it fails with 9206 DataReadTimeout (a network share that stops answering, or a file Lacerte holds). |
| `LACERTE_RECENT_LOG_CAPACITY` | optional | `256` | In-process `lacerte_recent_log` ring capacity (clamped 16..4096). |
| `LACERTE_IDEMPOTENCY_PERSIST` | optional | on | Idempotency-cache disk persistence (replay protection across restarts) is **default ON**; only the exact string `0` disables it. |
| `LACERTE_IDEMPOTENCY_PERSIST_PATH` | optional | `%APPDATA%/lacerte-mcp/idempotency-cache.json` | Override the persisted idempotency-cache path. |
| `LACERTE_SIM_EXPIRED` | testing only | unset | `1` simulates an expired 24h auth session. |
| `LACERTE_DATA_ROOT` | optional | `C:\Lacerte` | The folder that holds Lacerte's `{YY}TAX` folders, or several separated by `;` when Lacerte keeps return types in different places: the server only opens client data under them, and `lacerte_list_datapaths` scans them. On a file-server setup this is the network path (see [Lacerte data on a file server](#lacerte-data-on-a-file-server)); `lacerte-mcp data-root` compares it with Lacerte's own settings. |
| `LACERTE_CLI_READ_SECONDS` | optional | `120` | CLI only (`map-diff snapshot`, `detail-restore plan / apply`): seconds one read of Lacerte's data may take before the command stops (10..3600; `0` = no limit). A read during which a sign-in window opens (Intuit's `AccountServer`, or the command's own) stops at once with "not signed in", whatever this says, and that window is closed. |
| `LACERTE_SIGNIN_TIMEOUT_SECONDS` | optional | `60` | How long the server waits for one Lacerte sign-in call (10..600). With no live Intuit sign-in the call never answered on the hidden always-on server; after this long it gives up and says to run `lacerte-mcp login`. |
| `LACERTE_AUTO_SIGNIN` | optional | on | Always-on server only. With no live Intuit sign-in, or under 4 hours left of the 24, the server starts `lacerte-mcp login` on the desktop itself (the Intuit window appears there) and reconnects when it finishes. `0` turns that off. |
| `LACERTE_DICTIONARY_DIR` | optional | unset | The folder that holds the field dictionary, for a server an MCP host starts itself (set it for the console too, so `lacerte-mcp` finds the same folder). An always-on install uses `lacerte-mcp dictionary location --set <folder>` instead (`dictionaryDir` in `install.json`); this variable comes first when both are set. A folder that can't be reached means nothing is mapped, never another copy. |
| `LACERTE_LIVE_DETAIL_WRITES` | optional | unset (off) | `1` enables live detail-row writes (income, deduction, K-1 amounts) through the Lacerte ODBC driver, run in a separate worker process with a per-client snapshot before the first write and a read-back after each. Off until verified on the Lacerte PC (REGRESSION_CHECKLIST "FP-2 live items"); while off, live detail writes return 9202. |
| `LACERTE_ALLOW_SDK_CREATE` | optional | unset (off) | `1` allows real live client creates (`lacerte_client_create`, `lacerte_client_create_bulk`). Off: they are refused with 9025 ClientCreateDisabled, because on TY2025 a client created through the SDK did not show in Lacerte and cannot be removed (Troubleshooting, "A created client does not appear in Lacerte"). Dry runs and simulation are not affected. Only the exact string `1` turns it on. Leave it off until Intuit says how to create a usable client. |
| `LACERTE_REQUIRE_APPROVAL` | optional | unset (off) | `1` refuses the direct write tools (`lacerte_field_write`, `lacerte_update_return`, `lacerte_detail_write` and their bulk forms; dry runs still work) with 9023: data reaches a return only through a proposal a person approved, committed with `lacerte_proposal_commit`. Set by `install-http.ps1 -RequireApproval`. |
| `LACERTE_DETAIL_SNAPSHOT_DIR` | optional | `%APPDATA%\lacerte-mcp\detail-snapshots` | Absolute folder for the pre-write detail-row snapshots (they contain taxpayer data and are not cleaned up automatically). |
| `LACERTE_MCP_FORCE_FILE_STORE` | testing / dev | unset | `1` bypasses Windows Credential Manager and uses the file-based AppID store at `%APPDATA%\lacerte-mcp\config.json` (auto-on off-Windows). |
| `LACERTE_PARITY_RECORDING` | testing only | unset | Path to recorded parity JSON consumed by the `BothModesData` test harness (live ↔ sim contract recorder). |

> ODBC connections are DSN-less — `ConnectionStringBuilder` composes them from driver + datapath + module + year, so no `LACERTE_DSN` env var is honored or needed. The `LacerteDSII` DSN name is only probed by `lacerte-mcp doctor` as an install-sanity check; it is not used at runtime.

## Lacerte SDK install (Windows operator)

1. **Install Intuit Lacerte** (TY18+) and complete its first-run setup. The MCP cannot bootstrap an uninitialized Lacerte.
2. **Install the 64-bit Lacerte SDK MSI** from [Intuit's developer portal](https://developer.intuit.com/app/developer/lacerte-sdk/docs/lacerte-get-started). The 32-bit driver has a known INSERT crash and is not supported by this MCP. (See `DECISIONS.md` 2026-05-30 "64-bit host process and 64-bit Lacerte SDK MSI required".)
3. **Verify the install** with the doctor command:
   ```powershell
   & src/LacertMCP.Cli/bin/x64/Debug/lacerte-mcp.exe doctor
   ```
   Exit 0 means every probe is green with no warnings. The doctor surface covers OS/runtime (Windows, x64, .NET 4.8, App.config shim), install (ODBC DSN, Lacerte SDK install dir, Lacerte COM ProgID), config (operating mode, LACERTE_DATA_PATH, LACERTE_DATA_ROOT, FieldAccessMap shards), and identity (AppID GUID) — see `src/LacertMCP.Cli/Commands/DoctorCommand.cs` XML doc for the canonical, always-current list. Exit 2 (PARTIAL) means at least one probe warned or was skipped, with no failures (skips are typical off-Windows; warns print their remediation line). Exit 1 means at least one probe genuinely failed.
4. **Run the one-time registration** ceremony:
   ```powershell
   & src/LacertMCP.Cli/bin/x64/Debug/lacerte-mcp.exe register --app-name "Operator Lacerte MCP" --tax-year 2024
   ```
   This mints (or reuses) the AppID GUID, persists it to Windows Credential Manager, then runs the **real Intuit consent ceremony** via `ITPRegistration.Register()` (`Bridge/Registration.cs`, wired in R6-05) — watch the desktop for the consent + Intuit sign-in dialogs. Exit **0** = `AccessGranted` (ceremony complete); exit **1** = the ceremony ran but did not grant access (ConsentDenied, NotSignedIn, etc.) or threw; exit **2** = PARTIAL — the Lacerte SDK COM surface is unavailable on this Windows box (AppID is persisted; install the 64-bit SDK MSI, confirm `lacerte-mcp doctor` shows the COM ProgID probe green, then re-run). The end-to-end ceremony against a real Intuit dialog remains Windows + Lacerte-box verification (see `REGRESSION_CHECKLIST.md` "Manual Live-Mode Verification"). **Simulation mode (the default off-Windows and on-Windows when `LACERTE_LIVE` is unset) needs none of this.**
   **Restart Windows after installing the SDK.** Its installer adds the SDK folder to PATH, and programs that were already running don't see it until a restart. Until then every read fails (`DataDriverNotLoaded (9204)`); `lacerte-mcp doctor` shows a red "Lacerte data access" row.
5. **Within 24 hours, set `LACERTE_LIVE=1` in your MCP client config** and the server will silently re-attach to the cached session. After 24h, run `lacerte-mcp login` to refresh (same exit-code contract as `register`).

The `App.config` next to `LacertMCP.Server.exe` carries `useLegacyV2RuntimeActivationPolicy="true"` + `supportedRuntime v4.0 / .NETFramework v4.6` — load-bearing for the Lacerte mixed-mode CLR shim. Don't delete it.

## First call from your LLM host

Once Claude Desktop / Cursor / Windsurf can see the `lacerte` server, type `/` in Claude Desktop to surface MCP prompts — you should see `lacerte_client_intake`, `lacerte_review_ef_status`, `lacerte_field_write_bulk`, and `lacerte_csv_intake` from the `lacerte` server. (Cursor: `@lacerte`. Windsurf: see the host's prompt picker.)

> If `/` does not surface any `lacerte_` prompts (or the tool picker shows nothing from the `lacerte` server), jump to the "Claude Desktop / Cursor MCP config saved, but no `lacerte_` tools appear" entry in the Troubleshooting section below for the 3-step diagnostic ladder.

For a hands-on three-step verify the wiring works, type these prompts verbatim:

1. **"Show me the Lacerte data folders on this machine."** → LLM calls `lacerte_list_datapaths`.
2. **"Set my active context to 2024 Individual at C:\\Lacerte\\24Tax\\IData."** → LLM calls `lacerte_set_context`.
3. **"List my first 10 clients."** → LLM calls `lacerte_client_list(limit=10)`.

A successful response in Claude Desktop's tool-call expander looks like:

```json
{
  "success": true,
  "result": { "rows": [{ "ClientNumber": "1001", "ClientName": "..." }], "total": 2, "limit": 10, "offset": 0, "hasMore": false, "nextOffset": null },
  "cid": "a1b2c3d4"
}
```

If the first call returns `success: false` with `statusCode: 9007 LoginExpired` (proactive expiry probe) or raw SDK `statusCode: 203 NotSignedIn` (reactive path), your 24h ticket expired — run `lacerte-mcp login` from PowerShell and retry. See the Troubleshooting section below for the full failure-mode catalog.

## Tools

The server registers **54 MCP tools**, grouped below by the same categories `lacerte_help(topic: "tools")` reports (`HelpTools.ToolsByCategory()` is the authoritative categorization; a bidirectional parity test keeps it in lock-step with the registered surface). Paginated read envelopes return `rows`, `total`, `limit`, `offset`, `returnedCount`, `hasMore`, `nextOffset` (legacy `count` + per-domain aliases retained until v0.2).

### Session (6)

| Tool | Params | What it does |
| --- | --- | --- |
| `lacerte_session_status` | none | Snapshot of mode, registration, 24h expiry, active context, `nextSteps[]` hints. Zero wire I/O — call first. |
| `lacerte_set_context` | `dataPath`, `module`, `taxYear?`, `readOnly?` | Set the active (dataPath, taxYear, module) triple; `readOnly: true` blocks all writes with 9001. |
| `lacerte_list_modules` | none | The 9-module catalog (I/C/P/S/F/R/T/N/B) with names + ODBC ReturnType strings. |
| `lacerte_list_datapaths` | none | Discover `{YY}Tax\{Module}Data` folders under `LACERTE_DATA_ROOT` (fallback `C:\Lacerte`; `;` separates several roots): `rows` with `lacerteUses` (live: true for the folder Lacerte uses for that type and year, false for an old copy, which `lacerte_set_context` refuses). Live: `configured` lists the folders Lacerte's own settings name, with `inUse`, `setting` and `underRoot` (then `hint` says what to ask the operator). |
| `lacerte_can_use_new_apis` | `taxYear`, `module` | Whether (taxYear, module) supports TY21+ `UpdateTaxReturn`; cached per pair. |
| `lacerte_health` | none | Health probe: `{ mode, status }` plus `{ heartbeatPath, heartbeatSeconds }` when the heartbeat writer is enabled. |

### Clients (8)

| Tool | Params | What it does |
| --- | --- | --- |
| `lacerte_client_list` | `nameFilter?`, `limit?`, `offset?` | List clients in the active context with optional case-insensitive name-substring filter. |
| `lacerte_client_read` | `clientNumber` | Read one client by ClientNumber from DATA1. Returns `{ found, client, hint? }` — never a null envelope. |
| `lacerte_client_find` | `name`, `limit?` | Resolve a plain-English name, or a client number (exact, or the start of one), to ClientNumber(s); number matches first; `didYouMean` Levenshtein fallback on 0 matches. |
| `lacerte_client_check` | `clientNumber`, `sampleSize?` (1..50, default 20) | Read-only. Compares one client's client-list row and status rows with those of other clients and lists the columns filled for (nearly) all of them (at least 90%) but empty for this one, and whether it has no status rows. Column names and counts only. Each gap has a `kind`: `setup` (status, preparer, due date…) or `not entered yet` (name and address data, empty on a new client). `finding`: `gaps` (a set-up column is empty or there are no status rows: probably a record Lacerte has not set up, don't write to it), `not entered yet` (a client made in Lacerte with nothing entered: normal), `nothing found` (does not prove Lacerte shows the client) or `not compared` (fewer than 3 other clients). |
| `lacerte_client_query` | `fieldName`, `op`, `value?`, `table?`, `limit?`, `offset?` | Server-side filtered search over one DATA1..DATA7 table ("all clients missing an email"). Ops: `eq`/`ne`/`contains`/`startsWith`/`empty`/`notEmpty`. Only matching rows are returned; pagination applies to the filtered set. |
| `lacerte_client_create` | `clientId`, `taxType`, `firstName`, `lastName`, `emailId`, `dryRun?`, `idempotencyKey?` | Create a new client (`clientId` ≤ 8 alphanumeric chars). Live: a real create is refused with 9025 ClientCreateDisabled unless `LACERTE_ALLOW_SDK_CREATE=1`. A real create is never reported as verified: `confirmedInLacerte: false`, a `warning` that the operator must check Lacerte before any write, and `checks` (see Troubleshooting, "A created client does not appear in Lacerte"). |
| `lacerte_client_create_bulk` | `entries[]`, `dryRun?`, `continueOnError?`, `idempotencyKey?` | Bulk-create N clients in one call (CSV-roster bootstrap). Capped at 100 entries by default (`LACERTE_BULK_CREATE_MAX`); per-row idempotency key is positional `{prefix}-{index}-{clientId}`. Live: refused with 9025 before any row unless `LACERTE_ALLOW_SDK_CREATE=1`; created rows carry `confirmedInLacerte: false` and a `warning`, like the single create. |
| `lacerte_client_summary` | `clientNumber`, `includeDetail?` | One-call client snapshot (identity + counts + states + flags + EF status) replacing 5-7 round-trips. |
| `lacerte_export_client` | `clientNumber` | Portable resource-style envelope keyed by `lacerte://client/{clientNumber}` with a context echo. |

### Tables (7)

| Tool | Params | What it does |
| --- | --- | --- |
| `lacerte_table_read` | `table`, `clientNumber?`, `stateAbbrev?`, `limit?`, `offset?` | Generic DBF table reader for DATA1..DATA7 (DATA8 rejected; 6/7 read-only). |
| `lacerte_subclient_read` | `clientNumber`, `limit?`, `offset?` | DATA2 subclient rows (dependents, partners, shareholders, beneficiaries). |
| `lacerte_state_read` | `clientNumber`, `stateAbbrev?`, `limit?`, `offset?` | DATA3 state rows for one client. Optional state filter. |
| `lacerte_state_subclient_read` | `clientNumber`, `stateAbbrev?`, `limit?`, `offset?` | DATA4 state-subclient rows for one client. Optional state filter. |
| `lacerte_status_read` | `clientNumber`, `limit?`, `offset?` | DATA5 F4-status rows for one client (read-only). |
| `lacerte_forms_read` | `clientNumber`, `limit?`, `offset?` | DATA7 form rows for one client (read-only). |
| `lacerte_detail_read` | `clientNumber`, `limit?`, `offset?`, `series?` | Per-client detail file rows (Series/Code/Amount/Description) with optional series push-down. Each row's `Entry` gives its ImportSrc state (see [ImportSrc: three states](#importsrc-three-states)). |

### Writes (5)

| Tool | Params | What it does |
| --- | --- | --- |
| `lacerte_field_write` | `table`, `clientNumber`, `field`, `value`, `subClientId?`, `stateAbbrev?`, `dryRun?`, `idempotencyKey?` | Write one DBF field (the session manager year-routes pre-TY21 vs TY21+). Honors readOnly/dryRun/idempotencyKey. Only fields with a recorded Lacerte screen and label (else 9026 FieldNotIdentified); the value is checked against the field's width and type first (9027 ValueTooLong, dry run too); refused while the client is open in Lacerte (9028 ClientOpenInLacerte). The result's `lacerteField` says where to look in Lacerte (`screen`, `label`, `maxLength`). |
| `lacerte_update_return` | same as `lacerte_field_write` | TY21+ `UpdateTaxReturn`-named alias; behavior identical. Prefer `lacerte_field_write`. |
| `lacerte_field_write_bulk` | `table`, `entries[]`, `taxYear?`, `readOnly?`, `dryRun?`, `continueOnError?`, `idempotencyKey?`, `expectedCount?` | N field writes through one MCP call. Capped at 500 (`LACERTE_BULK_WRITE_MAX`). Per-row idempotency key is positional `{prefix}-{index}-{clientNumber}-{field}`. |
| `lacerte_detail_write` | `clientNumber`, `series`, `code`, `amount`, `description`, 7 optional row-key segments, `replaceIndex?`, `dryRun?`, `idempotencyKey?` | Append (or sim-only replace) a detail-file row with mandatory client-side validation. Checks the place the row would go (same Series, Prefix, Code, Suffix), dry run included: refused where Lacerte calculates the amount (`9029 FieldCalculatedByLacerte`, e.g. a hand-entered W-2's Social Security and Medicare wages) or where someone deleted it on Lacerte's screen (`9030 FieldDeletedInLacerte`). A typed row already there is listed in `alreadyAtPlace`, with a `warning`. |
| `lacerte_detail_write_bulk` | `entries[]`, `dryRun?`, `continueOnError?`, `idempotencyKey?`, `previewToken?` | Bulk-append detail rows across one or many clients (intake W-2/1099/dependent seeding). **A real call needs the `previewToken` from a passing `dryRun: true` call over the same entries and context** (30-minute window, reusable for a resubmission; in HTTP mode only on the issuing connection), else 9017 and nothing is written. Shares the 500 cap with `lacerte_field_write_bulk` (`LACERTE_BULK_WRITE_MAX`); per-row idempotency key is positional `{prefix}-{index}-{clientNumber}-{series}-{code}`. |

#### ImportSrc: three states

A detail row's ImportSrc says where its amount came from. Three states were seen on the office PC (TY2025, W-2 rows; Runs 17 to 19). `lacerte_detail_read` shows each as the row's `Entry`:

| ImportSrc | `Entry` | Meaning |
|---|---|---|
| `isCalculated,,,` | `calculated` | Lacerte works the amount out from another entry: a W-2's Social Security and Medicare wages (codes 5 and 7) from its wages (box 1), and the taxes on them (codes 6 and 8) always. |
| blank | `typed` | The amount was typed, or written by the MCP. |
| `isDeleted,,,` | `deleted` | Someone deleted a typed amount on Lacerte's screen. The row stays, with amount 0, and Lacerte does not calculate it again; reopening the client still shows 0. |

Any other value shows as `other`. **Typing over a calculated amount is permanent:** deleting the typed value gives `isDeleted` and 0, and neither reopening the client nor retyping the source amount brings `isCalculated` back. If box 1 changes later, the typed boxes don't follow it. The MCP never writes ImportSrc (a non-empty value is refused with `9008`), so `detail-restore` can't put it back either; `detail-restore plan` says so where it applies.

Because a detail write only adds rows, `lacerte_detail_write` (and the bulk tool) checks the place first, dry run included: `calculated` → `9029`, `deleted` (or `other`) → `9030`, nothing written. A `typed` row there is reported in `alreadyAtPlace` and `warning`, not refused: the new row would go next to it.

### E-file (1)

| Tool | Params | What it does |
| --- | --- | --- |
| `lacerte_ef_status` | `sinceUtc?`, `limit?`, `offset?` | TY19+ EFilings JOIN EFStatuses for the active context; `sinceUtc` for incremental delta polls. |

### Dashboards (1)

| Tool | Params | What it does |
| --- | --- | --- |
| `lacerte_firm_dashboard` | `yearFilter?`, `modulesFilter?`, `sinceUtc?` | Firm-wide snapshot fanning across every (taxYear, module) under `LACERTE_DATA_ROOT`. Pure read via explicit per-call contexts — never touches the active `set_context` (R6-D2). |

### Accelerators (4)

| Tool | Params | What it does |
| --- | --- | --- |
| `lacerte_diff_clients` | `client1Number`, `client2Number`, `includeSubclients?`, `includeStates?`, `includeDetail?`, `ignoreFields?` | Field-by-field diff of two clients; detail rows compared across all 11 `DetailRow` fields; keyless rows reported via `rowsWithoutKey`. |
| `lacerte_pre_filing_check` | `clientNumber`, `severity?` | Pre-filing readiness rules for modules I/P/C/S/F (1040/1065/1120/1120S/1041), incl. partners-present (1065), shareholders-present (1120-S, blocker) and beneficiaries-present (1041, warning); not-applicable rules surface in `skippedRules`, never silently pass. R/T/N/B return `readiness="unsupported-module"`. |
| `lacerte_year_over_year` | `clientNumber`, `fromYear`, `toYear`, `scope?`, `seriesIds?` | Diff one client across two tax years. Envelope carries `foundInFromYear`/`foundInToYear` so a typo'd clientNumber can't read as "no changes". |
| `lacerte_field_history` | `clientNumber`, `field`, `sinceUtc?`, `limit?` | Audit history for one (client, field) pair from the WireLog JSONL (requires `LACERTE_DEBUG_WIRE=1`). Rows carry `succeeded`; newest rows kept on truncation; `limit` clamped to 1000. |

### Observability (5)

| Tool | Params | What it does |
| --- | --- | --- |
| `lacerte_recent_log` | `cid?`, `limit?` | In-process WireLog ring tail (always-on, independent of `LACERTE_DEBUG_WIRE`). |
| `lacerte_request_stats` | none | Process-lifetime aggregate counters (per-op latency percentiles, idempotency hits/misses/conflicts). |
| `lacerte_cache_state` | none | Snapshot of the idempotency / new-APIs / edition-probe caches. |
| `lacerte_resource_usage` | none | Process telemetry (memory, handles, threads, GC). |
| `lacerte_active_locks` | `limit?` | Currently-held idempotency write semaphores. |

### Meta (6)

| Tool | Params | What it does |
| --- | --- | --- |
| `lacerte_field_access_map` | `module`, `table`, `taxYear`, `labelsFor?` | Per-field ReadOnly/ReadWrite/Hidden/NotExposed access map, plus `writable` (the fields `lacerte_field_write` accepts: ReadWrite with a recorded Lacerte screen and label), `lacerteFields` (`field`, `screen`, `label`, `maxLength`, `dataType`) and `readWriteWithoutLabel` (refused with 9026 until recorded with map-diff). Since v0.2.32 a screen and label from the field dictionary are shown only for the fields named in `labelsFor` (up to 25); `labelsNotShown` counts the rest. |
| `lacerte_field_dictionary` | `module`, `search?`, `taxYear?`, `limit?`, `offset?` | Verified map from tax concepts (e.g. 1120 gross receipts, K-1 boxes) to DATA1-4 columns or detail Series/Code, recorded on the Lacerte PC with `lacerte-mcp map-diff`. Empty modules return a `note`: don't guess field or detail codes. A listed field with no literal access-map entry is classified by the SDK range rules. `search` matches every word against the id, concept, form, line, Lacerte screen, label and notes. Since v0.2.32 only a search returns entries (50 per call, up to 100; `hasMore` / `nextOffset`); without one, or when one matches more than 200, the answer is counts (`byForm`, `byScreen`) and a `note`. |
| `lacerte_return_codes` | none | All 28 TAPIStatus + 5 TPSDKStatus + synthetic 9xxx codes with `origin`/`originGroup` discriminators. |
| `lacerte_reload_schema` | none | Drop in-process FieldAccessMap caches so fresh shards take effect without a restart (a restart invalidates the 24h auth ticket). |
| `lacerte_help` | `topic?` | Distilled README inline — overview, modes, all 54 tools by category, env vars, limits, first-call, prompts. |
| `lacerte_prompts` | `name?` | List or fetch the 6 canonical workflow prompt bodies inline. |

### Proposals (10)

Proposal-then-approve: the agent prepares a return as a proposal, a person reviews and approves it, then the agent commits it. Every line is dry-run validated when added; nothing touches the return before approval. No tool can approve: approval happens on the control page (Proposals tab, from this computer or the owner's device) or with `lacerte-mcp proposal approve` on the Lacerte PC, and needs the **approval PIN** (set once on the Lacerte PC with `lacerte-mcp approval-pin set`) plus the client number typed to confirm. A proposal records the target return when it is created (client number and name, module, year, data folder); the approval covers that target, and the commit re-reads the client from Lacerte and writes nothing if it is gone or its name changed. The approval is bound to the proposal's version and content hash, so any later change revokes it. Proposals are stored as JSON under `LACERTE_HTTP_DATA_DIR\proposals` (else `%APPDATA%\lacerte-mcp\proposals`).

| Tool | Params | What it does |
| --- | --- | --- |
| `lacerte_proposal_create` | `clientNumber`, `title?` | Start a proposal for one client in the active context (status Draft). |
| `lacerte_proposal_add_lines` | `proposalId`, `lines[]` | Add field or detail-row lines, each with `dictionaryId`, `source` (document, page, location, excerpt), `confidence` and optional `reasoning`. Each line is dry-run validated on the spot; a failing line can't be approved. |
| `lacerte_proposal_update_line` | `proposalId`, `lineId`, `line` | Replace a line; it is validated again and its review decision resets. |
| `lacerte_proposal_remove_line` | `proposalId`, `lineId` | Remove a line. |
| `lacerte_proposal_add_manual_items` | `proposalId`, `items[]` | Source lines the preparer must enter by hand (unmapped or not writable). |
| `lacerte_proposal_add_questions` | `proposalId`, `questions[]` | Open questions for the preparer. |
| `lacerte_proposal_submit` | `proposalId` | Submit for review; locks it against agent edits. |
| `lacerte_proposal_get` | `proposalId` | The full proposal plus state (`contentHash`, `approvalCurrent`, `readyToCommit`, `blockers`). |
| `lacerte_proposal_list` | `clientNumber?`, `status?` | Proposals, newest first. |
| `lacerte_proposal_commit` | `proposalId` | Write an approved, unchanged proposal: only approved lines, through the guarded write paths (read-back, dictionary gate, backup, duplicate protection; idempotency keys `proposal-{id}-v{version}-{lineId}`). Re-running after a partial commit runs only unfinished lines; an Uncertain detail line stops it until a person resolves it. |

## Prompts

Six first-class MCP prompts (registered via `WithPromptsFromAssembly()` in `Program.cs`, discoverable through the standard MCP `prompts/list` handshake):

| Prompt | What it walks the agent through | Args |
| --- | --- | --- |
| `lacerte_client_intake` | Onboard a new client end-to-end: verify session → pick datapath/module/year → `lacerte_client_create` → seed DATA1 fields → seed detail rows → verify roster. | `clientName?: string` |
| `lacerte_review_ef_status` | Triage e-file status: pull EFiling+EFStatus join, group by Status, surface Rejected first, flag stale Pending/Transmitted (>72h). TY19+ only. | `taxYear?: int` |
| `lacerte_field_write_bulk` | Bulk field write across many clients with mandatory dry-run preview (first N), idempotency keys, stop-on-first-error. Name matches the `lacerte_field_write_bulk` tool (P16-052 — was `lacerte_bulk_field_update` pre-P16). | `table: int = 1`, `field: string` (required), `previewCount: int = 3` |
| `lacerte_csv_intake` | Bulk-onboard clients from a CSV / Tax-Organizer export with one-shot column→field mapping declaration, per-row idempotency keys, stop-on-first-error. | `sourceLabel?: string`, `rowCount?: int` |
| `lacerte_entity_return_entry` | Enter an 1120 / 1120-S / 1065 / 1041 return's data from source documents using ONLY verified `lacerte_field_dictionary` mappings (stops when the module has none): map source lines for operator approval, dry-run, commit with idempotency keys, handle `verified` / 9022, check owners, finish with `lacerte_pre_filing_check`. | `returnType: string = "1120"` (1120 / 1120S / 1065 / 1041), `sourceLabel?: string` |
| `lacerte_individual_return_entry` | Enter a 1040 return's data from the client's documents (W-2s, 1099s, 1098s, K-1s, organizer) as a proposal, using ONLY verified `lacerte_field_dictionary` mappings (stops when module I has none): document inventory confirmed by the operator, one cited line per box per document, taxpayer / spouse ownership, judgement calls (filing status, dependents, Schedule C/E classification) as questions, a coverage check so no document goes unentered, operator approval, commit with read-back, then `lacerte_pre_filing_check` and `lacerte_year_over_year`. Never states a refund or tax due (the SDK doesn't expose calculated results). | `taxYear?: int`, `sourceLabel?: string` |

Canonical step lists live in `src/LacertMCP.Server/Prompts/WorkflowPrompts.cs`.

## Response envelope

Every tool returns a JSON string with one of two shapes — success or error. Both are produced by `src/LacertMCP.Server/Errors/WrapToolHandler.cs` (the canonical implementation; any tool that bypasses it is a bug — see `ACCEPTANCE_CRITERIA.md` lines 33/100 for the spec). The shape is stable across all tools, in both simulation and live mode.

**Success:**

```json
{
  "success": true,
  "result": { "rows": [/* ... */], "total": 42, "limit": 100, "offset": 0, "hasMore": false, "nextOffset": null },
  "cid": "a1b2c3d4"
}
```

`result` is the tool-specific payload (the example above is a trimmed `lacerte_client_list` response). `cid` is an 8-hex per-request correlation ID stamped by `WrapToolHandler`; the same `cid` appears on nested `WireLog.Record` entries in the disk log so an operator can grep the whole causal chain for one tool call.

**Error:** see the `## Errors` section below for the full field list, semantics, and `origin` discriminator. The error envelope carries the same top-level `success: false`, the structured `statusCode` / `statusName` / `severity` / `userMessage` / `remediation` / `context` fields documented there, and the same `cid` correlation ID.

**Redaction split (P15-006):** both envelopes are run through `WireLog.Redact(..., RedactionScope.Wire)` before they leave the process — a *narrow* keyset that scrubs only true secrets (SSN / EIN / TIN, bank / routing, DOB, email, phone). Operator-actionable strings like `context.reason`, `context.rawError`, detail-row `Description`, and address columns (`City` / `Zip`) survive on the wire so the LLM consumer has a real diagnostic to act on. The on-disk debug log (`logs/lacerte-YYYYMMDD.log`, when `LACERTE_DEBUG_WIRE=1`) uses a separate, broader keyset (`RedactionScope.Disk`) that does scrub those operator-facing columns — the asymmetry is intentional.

## Errors

Every tool returns one of two JSON envelope shapes — success or error. The error shape is consistent across all tools and includes a discriminator (`origin`) so consumers know where the fix lives:

```json
{
  "success": false,
  "statusCode": 9012,
  "statusName": "UnknownFieldAccess",
  "origin": "synthetic",
  "severity": "error",
  "userMessage": "...",
  "remediation": "...",
  "context": { /* structured retry hints, redacted of true secrets */ }
}
```

The `origin` field is either:

- `"sdk"` — codes **0–204**, real Lacerte SDK TAPIStatus (0–28) or TPSDKStatus (200–204) state. Look up the code in Intuit's SDK documentation; remediation is **operator-side** (the operator typically needs to fix something in Lacerte itself, re-auth, or correct a tax-data input).
- `"synthetic"` — codes **9001–9299**, minted by this MCP **before** any SDK call. Pre-flight validation (9001–9099), auth lifecycle (9100–9199), or COM bridge / runtime (9200–9299). Remediation is usually **MCP-side** (fix the tool call args, flip a server config flag, or run a CLI command like `lacerte-mcp register`).

**9206 DataReadTimeout**: a live read did not finish within `LACERTE_READ_TIMEOUT_SECONDS` (default 120); try again, and if it repeats ask the operator to run `lacerte-mcp doctor` (the data share may be slow or down).

**9207 DataHeldByLacerte**: Lacerte is open on the Lacerte PC and its data file did not answer a read (15 s check, or an earlier read still waiting). Nothing was read and nothing is wrong with the data; ask the operator whether Lacerte can be closed there, then try again. `lacerte-mcp lock-check` records what holds the file.

**9208 DataSignInRequired** (since v0.2.27): Lacerte's data driver asked Intuit for a sign-in: an Intuit "Sign In" window (`AccountServer`) opened during the read, or was open when it ran out of time. Nothing was read, and this is not Lacerte holding the file. The window is left open and brought to the front (`context.broughtToFront`); ask the operator to finish it on the Lacerte PC (or run `lacerte-mcp login` there, which brings it forward and waits), then try again. Don't retry in a loop.

Two codes belong to the approval workflow: **9023 ApprovalRequired** (a direct write tool was called while `LACERTE_REQUIRE_APPROVAL=1`; put the entry in a proposal) and **9024 ProposalConflict** (the proposal's status or version doesn't allow that step, e.g. editing a submitted proposal or committing one that changed after approval; also a missing / wrong / locked approval PIN, with `context.pinCheck`, and a commit refused because the client in the return no longer matches the approved one).

Call the `lacerte_return_codes` tool for the full code catalog with names, severities, user messages, remediation strings, and the same `origin` discriminator per code. See `DECISIONS.md` 2026-05-30 "Synthetic statusCode range" + 2026-05-30 "Error envelope carries `origin` discriminator" for the design rationale.

All `userMessage` and `remediation` strings are **en-US only** (see `DECISIONS.md` 2026-05-30 "Status messages are en-US only"). SDK-echoed text in `context.reason` / `context.rawError` is passed through unmodified.

## CLI

TL;DR:

| Command | Purpose |
| --- | --- |
| `lacerte-mcp register` | One-time AppID mint + Intuit consent + sign-in dialogs. |
| `lacerte-mcp login` | Re-call `Register()` to refresh the 24h auth ticket, then check with a one-row read that CLI reads work; a "Sign In" window the driver asks for is brought to the front and waited on (`--wait`, `--no-read-check`). |
| `lacerte-mcp setup` | One command from "installed" to "ready": sign in for the right tax year, start the always-on server, tell it to connect, wait for `/healthz` 200, print `Ready`. |
| `lacerte-mcp status` | Human-readable summary (pass `--json` for machine-parseable) — no wire I/O. |
| `lacerte-mcp unregister` | Wipe the persisted AppID (typed `--confirm` required). |
| `lacerte-mcp tools` | List every MCP tool the server registers (reflection — no stdio boot). Supports `--filter <regex>` / `--name <exact>` / `--names-only` / `--json`. |
| `lacerte-mcp field-access {set,list,discover}` | Manage the per-field access map. `list` shows what the server would do for each field (base map, year overlay and the fields recorded with `map-diff`) and which can be written. `discover` exits 3 with a pointer to the standalone `LacertMCP.FieldAccessDumper.exe`. |
| `lacerte-mcp doctor` | Pre-flight probes for the install; exit 0/1/2 contract (3 reserved for "not implemented here", see `field-access discover`). |
| `lacerte-mcp default-year [--data-root <path>] [--installed]` | Show the tax year `register`, `login` and the server sign in for when none is named, and where it comes from. `--installed` prints only the newest Lacerte year installed under the data root (exit 1 when none is found). |
| `lacerte-mcp data-root [--from-lacerte \| --set <folder>] [--no-restart] [--tax-year Y] [--verbose]` | Show the always-on server's data root and the data folders Lacerte's own settings name, whether they agree, and which copy is older (exit 1 when the data root is not Lacerte's folder). `--from-lacerte` / `--set` change it (a mapped drive is stored as `\\server\share`, with `LACERTE_ALLOW_UNC=1` for a network root) in `install.json` and the Startup launcher, then restart the server; no Administrator needed. `--lacerte-root` and `--to-unc <path>` print one line for the installer. |
| `lacerte-mcp sdk-inspect [--factories] [--out <file>]` | Print what the installed Lacerte SDK really exposes: the COM names it registered, its assemblies, and every public type with its methods, properties and enum values. Type information only (no client data is read, nothing is written). The server calls the SDK by name, so this is the check of those names against a real install; send the output to the developer when `doctor` or `register` fails on the SDK. |
| `lacerte-mcp detail-restore {list,plan,apply}` | Undo the MCP's own live detail-row writes for a client from its write journal (`<backup>.journal.jsonl` next to the pre-write backup): `plan` shows which journaled rows are still present; `apply --confirm` removes exactly one copy per journaled row and verifies. Rows entered in Lacerte are never touched. Since v0.2.22 the DELETE matches a blank text column as blank or NULL and the amount within half a cent, and `apply` first runs `SELECT COUNT(*)` with the same conditions: it deletes only when the driver's count is the number of copies expected. Close the client in Lacerte first (closing Lacerte itself can end the Intuit sign-in the reads need). The reads need `lacerte-mcp`'s own sign-in, not the server's: check the "CLI sign-in (lacerte-mcp)" row, or run `lacerte-mcp login` first. A journal whose row was already removed by hand ends with "already gone" and exit 0. Each DELETE / re-insert runs in a worker process stopped after `--timeout` seconds (default 60, 10–600); the output shows the SQL, the time taken and, on a timeout, the worker's last step. When the driver doesn't complete a DELETE, `apply` says so and how to remove the row by hand in Lacerte. ODBC DELETE on the Lacerte driver is unverified: try it on a TEST client first (REGRESSION_CHECKLIST "FP-2 restore live items"). |
| `lacerte-mcp lock-check [--data-path <folder>] [--module I] [--tax-year Y] [--wait 30]` | Read-only: is Lacerte holding its data file? Lists the Lacerte programs on this PC, the data file (`PTDATA*`) and SQLite side files (`-journal`, `-wal`, `-shm`) in the folder Lacerte uses, whether the file opens for reading alongside Lacerte (and its SQLite header: journal mode, change counter), and how long a one-row read takes. Exit 0 when the read answered, 1 when not. Run it in each Lacerte state and keep the outputs. |
| `lacerte-mcp line-usage [--tax-year Y] [--module I] [--data-path <folder>] [--limit N] [--top 60] [--out <file.json>]` | Read-only: which input lines the returns in one data folder use (clients per Series:Code, typed or calculated by ImportSrc, and DATA1 columns with a value), most used first; whether each is mapped in the field dictionary (yes or no, not by which entry); and the coverage (the Phase B exit is 90% of last season's typed lines). Counts only: never an amount, a name or a client number; `ZZTEST` clients left out unless `--include-test`. Runs under the CLI read guard (exit 4 when Lacerte asks for a sign-in). |
| `lacerte-mcp map-diff {snapshot,compare,record,record-batch}` | Build the field dictionary on the Lacerte PC: snapshot a test client, enter ONE known value in Lacerte, snapshot again, `compare` shows what changed, `record` saves the mapping with `--screen` and `--label` (where it shows in Lacerte; required) and the field's width. Lacerte's own bookkeeping (a save counter, a checksum, series 95 code 799), its detail-row copy of the field and the columns it sets itself (`C1_22`, `C1_37`, `C1_42`) are left out by themselves; `--ignore 7:12` or `--ignore C1_9` leaves out others. When one entry changes several detail rows (a W-2's wages land in codes 3, 5 and 7), `--code 11:3` records the row you typed in (Lacerte's Help, F1, on the field shows "Code 3"); the rest are listed, not recorded. A detail row's Prefix is the form's instance number (W-2 #1, #2), so it is not recorded: the entry applies to every instance (since v0.2.19; since v0.2.20 the server also reads a Prefix that earlier records kept as unset). A dictionary file held for a moment is retried for about 3 seconds before `record` says so and exits 1. Since v0.2.29: `snapshot` refuses while the client is open in Lacerte (its lock file; `--allow-open` for a lock file left behind) and adds `.json` to an `--out` without an extension; `record --data-type decimal` for numbers that aren't money (rates, fractions); `record --expect-file` for a value with a line break; and a dictionary of 13,000 entries parses in well under a second (it took 44 s). Since v0.2.30: a detail row counts as Lacerte's copy of a changed cell only in Series 1 or 2 with a Code of 1000000000 or more (before, any row holding the cell's text did, so a typed state field was refused when a table cell held the same state), and `--expect --` is read as the value; `record-batch --rows <file.json> --before … --after …` records many rows with the same checks and writes the dictionary once (500 rows into 13,000 entries took about 0.6 s here; exit 0 all recorded, 2 some refused, 1 nothing written); and comparing two large snapshots is about 30 times faster. Fields become writable only this way. See `src/LacertMCP.Server/Schema/FieldDictionary/README.md`. |
| `lacerte-mcp dictionary {status,show,remove,protect,location,fingerprint,export,import}` | The field dictionary's files, which are encrypted on an install (see [Field dictionary files](#field-dictionary-files)). Never prints the whole dictionary: `show` gives one entry (`--id`) or a search's. |
| `lacerte-mcp proposal {list,show,approve,reject,return,resolve}` | Review proposals on the Lacerte PC: `show <id>` prints every line with its source, preview, manual items and questions; `approve <id> [--reject L3] [--version N] --confirm` shows the target return, asks you to type the client number and the approval PIN, then approves every line except the rejected ones; `reject` / `return` need `--note`; `resolve <id> --line L --in-return\|--missing --confirm` (PIN too) settles an Uncertain detail line after checking Lacerte. Without `--confirm` nothing changes. PIN prompts work only when typed in a console. |
| `lacerte-mcp approval-pin {set,status,reset}` | The approval PIN (6-64 characters; not one repeated character or a straight digit run). `set` and `reset --confirm` run only when typed in a console on the Lacerte PC (input from a script or agent is refused); `set` asks for the current PIN. Stored as a PBKDF2-SHA256 hash in `approval-pin.json` next to the `proposals` folder. 5 wrong PINs lock approvals for 15 minutes. `status` and the Proposals tab show when it last changed. |
| `lacerte-mcp update` | Update the install from the latest GitHub release (or fast-forward a git checkout); `--check` to only look, `--schedule daily` to automate. |

### `lacerte-mcp register [--app-name X] [--tax-year Y] [--reset]`

One-time AppID mint + Intuit consent + sign-in ceremony. Mints a per-install AppID GUID, persists it via the AppID store (Credential Manager on Windows, file fallback off-Windows), then on Windows + live SDK calls `ITPRegistration.Register(...)` which surfaces the consent + Intuit dialogs to the interactive shell.

- `--app-name` (default `Operator Lacerte MCP`) — friendly name shown in the Intuit consent dialog.
- `--tax-year` — tax year to sign in for. Default: the same year the server uses: `LACERTE_DEFAULT_TAX_YEAR` (this console's, else the always-on server's from `install.json`), else the newest Lacerte year installed under the data root. `lacerte-mcp default-year` shows it. A failed sign-in says which year it tried.
- `--reset` (default `false`) — **operator recovery path**: mints a fresh GUID even if one exists, forcing a new Intuit consent ceremony. Use this when the AppID is lost or corrupted.

Must be run from an **interactive PowerShell** (not a service / scheduled task) so the consent dialog can surface.

**Exit codes** (aligned with doctor's 0 green / 1 red / 2 partial convention; exit 3 is **retired** for register/login — wrapping scripts written against the old `[partial]` exit-3 contract must be updated):
- `0` — `AccessGranted (201)`: the SDK accepted the sign-in (its 24h session). Lacerte's data driver can still want an Intuit sign-in of its own: `lacerte-mcp login` checks that with a read. Also exit 0 off-Windows, where the ceremony is impossible by definition — the command prints `[skipped]`, persists the AppID, and stays green for cross-platform dev smoke loops.
- `1` — the ceremony ran but did not grant access (`ConsentDenied`, `NotSignedIn`, `RegVersionBlocked`, `LacerteTaxSetupRequired`, or an unknown status), or it threw a real error. The catalog name + remediation print on stderr.
- `2` — **PARTIAL:** on Windows but the Lacerte SDK COM surface is unavailable (`BridgeUnavailable` — ProgID missing / COM activation failed). The AppID is persisted and intact; install the 64-bit SDK MSI, confirm `lacerte-mcp doctor` shows the "Lacerte COM ProgID" probe green, then re-run.

### `lacerte-mcp login [--app-name X] [--tax-year Y] [--wait S] [--no-read-check]`

Re-call `Register()` to refresh the 24h Intuit auth ticket, then check with a read that `lacerte-mcp` commands can read Lacerte. Use this when `lacerte_session_status` reports `ticketExpired: true`, when a tool starts returning `LoginExpired (9007)` errors, or when a CLI command stops with "STOPPED: not signed in" (exit 4). Reuses the persisted AppID; no fresh consent dialog unless the ticket is fully gone.

**The read check (since v0.2.26).** On the office PC the SDK's refresh answered `AccessGranted` with no window while Lacerte's data driver still wanted an Intuit sign-in of its own, so every CLI read stopped with exit 4. After the refresh, `login` makes a one-row read of the Individual data folder Lacerte uses:
- when the driver asks for a sign-in, its "Sign In" window (Intuit's `AccountServer`) is **not** closed: `login` brings it to the front and waits up to 180 s (`--wait`) while you finish it;
- a "Sign In" window already open (often the always-on server's, behind other windows) is brought to the front first, and the read waits for it to be finished;
- the outcome is what the "CLI sign-in (lacerte-mcp)" row shows. Only a read records "signed in"; the SDK's refresh never does.

- `--app-name` (default `Operator Lacerte MCP`)
- `--tax-year` (default: as for `register`)
- `--wait` (default 180, 10..1800): seconds the read check waits for you to finish the Sign In window
- `--no-read-check`: only refresh the SDK's session (the always-on server's own `login` runs this way: it reconnects only on exit 0)

**Exit codes:** `0` AccessGranted and the read answered (or off-Windows no-op, or no data folder to read), `1` failed refresh (including "no AppID minted yet — run `lacerte-mcp register` first") or a failed read, `2` PARTIAL (SDK COM surface unavailable), `4` Lacerte still asks for a sign-in (run `login` again and finish the window while it waits), `5` the read got no answer and no sign-in window opened. A failed refresh exits loudly so a cron wrapper can alarm instead of silently letting the ticket lapse.

After a successful sign-in `login` tells the always-on server on this PC to connect (the same as the control page's Reconnect), unless `--no-server-reconnect` is given. The always-on server also starts `login` itself when it has no live sign-in or under 4 hours are left (`LACERTE_AUTO_SIGNIN`).

### `lacerte-mcp setup [--app-name X] [--tax-year Y]`

One command for the Lacerte PC, in a normal (not Administrator) PowerShell as the Windows user who uses Lacerte:

```powershell
& "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" setup
```

1. Signs in to Lacerte for the server's tax year: `register` the first time, `login` after that. The Intuit window appears on this desktop when one is needed.
2. Starts the always-on server if it is not answering.
3. Tells the server to connect and waits until `http://localhost:<port>/healthz` answers 200, then prints `Ready`.

It also adds the sign-in tax year and a working directory to a Startup launcher written by an older installer. **Exit codes:** `0` ready (or signed in, with no always-on server installed), `1` sign-in failed or the server is not ready (the failing health check and its fix are printed), `2` the Lacerte SDK is unavailable.

### `lacerte-mcp status [--show-app-id] [--json]`

Snapshot of registration state, mode, storage backend, and platform. Zero wire I/O — safe to run on a cron. Default output is a human-readable summary (P15-026); pass `--json` for the machine-parseable shape (the JSON payload is preserved verbatim for backward compatibility — any script already consuming it just needs to add `--json`). By default the AppID is masked (first 8 chars + `****`); `--show-app-id` prints the full GUID, useful for **backup before a Lacerte reinstall**.

### `lacerte-mcp unregister --confirm`

Wipe the persisted AppID GUID from the active storage backend (Windows Credential Manager on Windows, the file fallback off-Windows). This is the discoverable counterpart to `register --reset` — use it for a clean uninstall or when you need to fully decommission an install (today the only alternative is `cmdkey /delete` or hand-editing the JSON file).

- `--confirm` (default `false`) — **required**. Without it the command refuses (exit 1) and prints a preview of what would be deleted. After `unregister`, the next `lacerte-mcp register` will mint a fresh GUID and force a new Intuit consent ceremony (Windows + live SDK).
- No-op when nothing is persisted: exits 0 with a "nothing to unregister" message so it's safe to run in cleanup scripts.

### `lacerte-mcp tools [--json] [--filter <regex>] [--name <exact>] [--names-only]`

List every MCP tool the server registers, by reflecting over the `LacertMCP.Server` assembly. Mirrors the SDK's own `WithToolsFromAssembly()` discovery — no stdio transport boot required, runs anywhere (including off-Windows). Parameter listings mirror the MCP wire schema (`CancellationToken` parameters are excluded). Useful for sanity-checking the tool surface before pasting into a Claude Desktop / Cursor MCP config, or for quick before/after diffs between Phase milestones.

- Default human-readable table: tool name, description, parameter names + types.
- `--json` emits a machine-parseable array of `{ name, description, declaringType, parameters[] }` triples.
- `--filter <regex>` — case-insensitive regex matched against tool name (e.g. `--filter '^lacerte_ef_'` for e-file tools). Exit 2 on invalid regex.
- `--name <exact>` — deep-print one tool's full parameter surface (incl. per-parameter descriptions, declaring type, optionality). Exit 1 if no match. Recommended when composing MCP client configs — the live assembly is always authoritative even when the static table above drifts.
- `--names-only` — one tool name per line, no descriptions; pairs cleanly with shell pipelines and CI.

Sample `--name` output:

```
$ lacerte-mcp tools --name lacerte_field_write
lacerte_field_write
  Write one DBF field (pre-TY21 entrypoint) ...
  declaringType: LacertMCP.Server.Tools.FieldWriteTools
  parameters:
    - table: int
        DBF table number (1..7).
    - clientNumber: string
        Lacerte ClientNumber, e.g. "1001".
    ...
```

### `lacerte-mcp field-access {set | list | discover}`

Operator surface for the per-field access map (`Schema/FieldAccessMap/base/<module>.json`).

- `list --module <I|C|P|S|F|R|T|N|B> --table <1..7> [--year YYYY] [--schema-dir <dir>]` — print every field the server knows for a module/table and year: base-map entries, the year's overlay, and fields recorded with `map-diff` (from the field dictionary next to the access map). Each line shows the access the server resolves, and `writable` when a field write may reach it (`--field C1_2` also shows the Lacerte screen, label and width the dictionary has for that field): ReadWrite with a recorded screen and label, the rule `lacerte_field_write`, `lacerte_field_access_map` and `/healthz` use. Since v0.2.18 (before, it listed the base map only, so a field recorded with `map-diff` was writable on the server but missing here).
- `set --module <X> --table <N> --field <F> --access <ReadWrite|ReadOnly|Hidden|NotExposed|NotSupported|Unknown> [--data-type ...] [--max-length ...] [--source manual|spec|introspect] [--note ...] [--schema-dir <dir>]` — upsert one field entry into the base map (re-serialized sorted so PR diffs stay stable). Both commands target, in order: `--schema-dir`, the sibling `..\server\Schema\FieldAccessMap` (release-zip layout — the tree the server actually reads), else the CLI's own folder; the resolved path is printed.
- `discover` — **redirect stub; always exits 3** (distinct from doctor's exit 2 = env-skip). Prints a pointer to the standalone introspector: `LacertMCP.FieldAccessDumper.exe [--overwrite] [--live] [--year <yyyy>] [--out <dir>]` (it would probe all known modules/tables itself; its `--live` probe is **not implemented yet** — add fields with `field-access set` meanwhile).

### `lacerte-mcp doctor`

Setup verification across OS/runtime, install, config, and identity probes (canonical list in `src/LacertMCP.Cli/Commands/DoctorCommand.cs` XML doc — currently 13 probes spanning Build version, Windows version, x64 process, App.config runtime shim, .NET 4.8, ODBC DSN `LacerteDSII`, Lacerte SDK install, Lacerte COM ProgID, Operating mode (sim/live with conflict warnings), `LACERTE_DATA_PATH` (env + dir-exists), `LACERTE_DATA_ROOT` (env + dir-exists), FieldAccessMap base shards, persisted AppID). Exit-code contract:

On an `install-http.ps1` install doctor adds an **Always-on server** row: whether the server is answering at `http://localhost:<port>/healthz` and which mode `install.json` sets for it. The "Operating mode" row is this console's own mode (from this console's environment), not the server's. If the server is running but Windows refuses its address, the row is red and shows what the server recorded in `%APPDATA%\lacerte-mcp\startup-error.txt` (Windows error code, message, addresses tried); the server keeps running and retries every 30 seconds instead of exiting.

A server that answers `/healthz` with 503 is **running, not ready**: the row says which of the server's own checks fails and prints that check's fix (for example "Lacerte sign-in: No live Intuit sign-in" → run `lacerte-mcp login`). A **Lacerte data access** row tries to load Lacerte's client-data component (`ClientDataAccess.ClientDataAccess.<year>`); red means "Restart Windows after installing the Lacerte SDK". The server runs the same check on itself and reports it in `/healthz`, for the year it signs in to (before the first sign-in, the year the sign-in rule picks: `LACERTE_DEFAULT_TAX_YEAR`, else the newest installed); a failed check is tried again after 30 seconds, and a new year is always checked again.

A **Startup launcher** row (install-http.ps1 installs) says whether the Startup-folder `LacertMCP.vbs` has the sign-in tax year and a working folder. Launchers written before v0.2.12 lack both, and updates run by older CLIs did not add them; since v0.2.14 the always-on server adds them itself when it starts (they are used from the next Windows sign-in). When it cannot write the file it records why in `%APPDATA%\lacerte-mcp\launcher-patch.txt`, and the row shows that text with what is missing. Fix: `lacerte-mcp setup`, or re-run `install-http.ps1` as Administrator.

A **Lacerte data path** row (Windows) compares the always-on server's data root(s) with the folder Lacerte uses for each return type: green when every type's folder is under a data root; yellow when some are outside (the MCP can't open those types), for a mapped-drive data root (store the network path), or when Lacerte's settings were not found; red when none is under it (with which copy is older), when a data root can't be opened from this console, or when a network data root lacks `LACERTE_ALLOW_UNC=1` in the launcher. The **LACERTE_DATA_ROOT** rows read the value the always-on server uses (the Startup launcher, else install.json) when this console doesn't set it. An **Endpoint access** row (install-http.ps1 installs) reports how the HTTP endpoint is protected: no key or token, per-device grants (listed), and the Tailscale ACL to add; yellow when more than two devices have a grant.

A **Lacerte open on this PC** row (Windows, live) says whether Lacerte (`W{YY}TAX.EXE`) is running here; when it is, it tries a one-row read of the Individual folder Lacerte uses (15 s at most). Green when the read answers, yellow "Lacerte is holding the data file" when it does not (reads wait until Lacerte lets go of the file; run `lacerte-mcp lock-check`).

- `0` — every probe green, no warnings.
- `1` — at least one probe failed (e.g. fresh checkout with no AppID; ODBC DSN missing).
- `2` — **PARTIAL**: at least one probe warned (advisory — its remediation line is printed) or was skipped (no fails). Skips are the typical off-Windows result since the Windows-only probes can't run; warn-only runs land here too (R6-29 — a warn-only box no longer claims "all probes green" with exit 0).
- `3` is **not used by doctor** — it is reserved across the CLI for "not implemented here" verbs (see `field-access discover`).

### `lacerte-mcp update`

`lacerte-mcp update [--check] [--tag <x.y.z>] [--force] [--reset-field-map] [--allow-running] [--install-dir <dir>] [--repo <owner/name>] [--schedule daily|off [--at HH:mm]]`

Brings the install it runs from up to date with GitHub. No admin needed.

- **Release install** (`%LOCALAPPDATA%\LacertMCP` from `install-http.ps1`, or any unzipped release with `server\` + `cli\`): fetches the latest release (or `--tag`; prerelease tags such as `v0.3.0-rc.1` are installed only with `--tag`), downloads exactly `LacertMCP-v<version>.zip` and verifies its size and SHA-256. Only then does it touch the install: it backs up `server\`, `cli\` and `dumper\` to `backups\v<old>-<time>\` (the last 3 are kept) and swaps the files. Files Windows has locked, including this CLI's own exe, are renamed aside and cleaned up on the next run. A swap that fails part-way is rolled back, and so is one whose server doesn't report the release's version. During the swap, `.update-pending` in the install names the backup; if the swap is interrupted (console closed, reboot, power loss), the next run restores that backup first and then updates normally.
  - **Always-on server:** if the `install-http.ps1` Startup launcher runs this install, the update stops it (the launcher loop and the server it started, nothing else), swaps the files, restarts it the way Windows does at logon (through Explorer, so it doesn't inherit this console's environment, rights or priority) and waits for `/healthz`. If the new version doesn't answer, the previous version is restored and restarted, and `update.log` says `rolled back to v<old>`. One exception: if the server was not answering before the update either, the new version is kept (exit 2) and the output points at `lacerte-mcp doctor`, so a server that can't start can still be fixed by updating. If the launcher can't be stopped (it was started elevated), the update changes nothing and asks you to sign out and back in, then retry.
  - **Stdio server under Claude Desktop:** the update refuses while a server it didn't start runs from this install (with or without the launcher). Quit the host first, or pass `--allow-running`.
  - **Writable-field map:** this PC's `server\Schema\FieldAccessMap\base\*.json` entries are merged into the release's per entry, the same rule as the installer. Entries built on this PC (dumper `live-probe` / `sim-probe`, `field-access set` `manual` / `introspect`) and entries the release doesn't have are kept; curated entries (`sdk-pdf`, `spec`) come from the release, so corrected classifications arrive. `--reset-field-map --force` takes the release's map as-is.
  - **Field dictionary:** mappings recorded on this PC with `map-diff record` are merged into the release's by id, however many the release ships; the installer uses the same rule. The output gives the number of entries before and after. When both have an id with different values, the copy recorded last is used (this PC's on the same day; since v0.2.32, before it was always the release's). What isn't used is kept in `server\Schema\FieldDictionary\<module>.this-pc-conflicts.json.txt`, and a local file that doesn't load in `<module>.this-pc-unreadable.json.txt`. The rule is the installed CLI's, so a change to it applies from the update after the one that brings it.
- **Source checkout** (CLI running from `src\LacertMCP.Cli\bin\…` in a git working copy): `git fetch` + fast-forward to the branch's upstream. It refuses on uncommitted changes or a diverged branch, then prints the rebuild command.
- `--schedule daily [--at 03:00]` registers the per-user scheduled task **LacertMCP auto-update** to run `lacerte-mcp update` every day while you're signed in; if the PC was asleep or off at that time, it runs as soon as you're signed in again. `--schedule off` removes it (with no task to remove it says so and exits 0). Every release-install run, including failures and refusals, appends a line to `update.log` in the install folder.
- Exit codes: `0` updated / already current; `1` failed or refused (the install is left as it was); `2` `--check` found an update.

### Field dictionary files

Since v0.2.32. The dictionary (`individual.json`, `corporate.json`, …) says which Lacerte field or detail code holds what. On an install its files are encrypted with Windows DPAPI for your Windows account, so no key is stored anywhere; the server and `lacerte-mcp` decrypt them in memory. The server encrypts plain files it finds when it starts: its own, the files an update set aside, and copies in the install's backups (an update backup waits an hour, so that a failed update can be undone).

- **What it protects against:** someone who copies the files, a stolen disk or backup, another Windows account on the PC. **What it doesn't:** a program running as you can decrypt them, as the server does.
- **Make a copy with a password:** `lacerte-mcp dictionary export --out <file>`. The installed files can't be read on another PC, and are lost if this PC or its Windows profile is, or (for a local account) if someone else resets the account's password. `doctor` and `/healthz` say so until a copy was made. `dictionary import --from <file>` merges it back, here or on another PC. The password can't be recovered.
- **Keep it in another folder:** `lacerte-mcp dictionary location --set D:\LacerteDictionary` moves the files there (`--default` moves them back) and restarts the server; or `install-http.ps1 -DictionaryDir <folder>`. Updates add the release's entries to it. The files stay encrypted for this account on this PC, so a shared folder doesn't let a second PC read them.
- **Another account runs the server:** `dictionary protect --scope machine` lets every account on this PC read them, and nobody elsewhere.
- **Look at or change an entry:** `dictionary show --module I --search "w-2 wages"`, `map-diff record`, `dictionary remove --module I --id <id>`. For more than that, `dictionary export --plain --out <new folder>`, edit, `dictionary import --from <folder>`, then delete the folder: plain files can be read by anyone who gets them.
- **Fingerprint (optional):** `dictionary fingerprint --add` mixes 8 made-up entries into each module's file (`--count` for more, `--remove` to take them out). The server never uses, counts or shows them; exports carry them. `dictionary fingerprint --check <file>` says how many are in a file you found, even with the ids changed. Export again after adding: only the encrypted files and the password-protected copy say which entries they are.
- **Going back to v0.2.31 or older:** those versions can't read encrypted files and map nothing. Run `dictionary export --plain` first and put the files in `server\Schema\FieldDictionary` afterwards (after `dictionary fingerprint --remove`: older versions refuse a file with made-up entries in it).
- A source checkout and the release zip hold plain files, and this repository is public: don't commit a dictionary you want to keep to yourself.

## Troubleshooting

The setup involves an interactive Intuit consent dialog, a 24-hour ticket expiry, a 32-bit-vs-64-bit MSI trap, a mixed-mode CLR shim, and ODBC DSN configuration. The most common symptoms and their fixes:

### The control page says "No live Intuit sign-in"

**Symptom:** `/healthz` answers 503 and the "Lacerte sign-in" check says "No live Intuit sign-in"; tools return `NotSignedIn`.
**Cause:** the Intuit sign-in lasts 24 hours. The always-on server is hidden and cannot show the Intuit window, so with no live sign-in its own sign-in call never answers; it gives up after 60 seconds.
**Fix:** run `lacerte-mcp setup` (or `lacerte-mcp login`) on the Lacerte PC and finish the Intuit window; the server then connects by itself. The control page's "Sign in to Lacerte" does the same. The server also opens the sign-in by itself (at most every 30 minutes) unless `LACERTE_AUTO_SIGNIN=0`.

### Every read fails right after the Lacerte SDK was installed

**Symptom:** reads fail with `DataDriverNotLoaded (9204)`; doctor's "Lacerte data access" row is red. The driver's own text is `[CLIDSI] (90) … COM class factory … 8007007e`.
**Cause:** the SDK installer adds its folder to PATH; programs already running (this server included) keep the old PATH, so Lacerte's data component cannot load its DLLs.
**Fix:** restart Windows. Nothing else helps, and retrying gives the same answer.

### A created client does not appear in Lacerte

**Symptom:** a client created with `lacerte_client_create` (live, `LACERTE_ALLOW_SDK_CREATE=1`) is not in Lacerte's client list and does not open by number. Or a real create returns `ClientCreateDisabled (9025)`.
**Cause (office PC, TY2025):** the SDK's `IClientList.CreateClient` returns Success and adds the client to the client list, but Lacerte does not show it. `ZZTEST1` had an almost empty return record (no preparer, status, due date or state, no status history). `ZZTEST2` passed every check the server can make over ODBC (client-list row, status row, per-client detail tables), and Lacerte did not show it either. So no ODBC check can tell such a record from a real client. Whether the SDK can create a usable client on TY2025, and what it needs, is a question for Intuit: [docs/plans/intuit-question-create-client.md](docs/plans/intuit-question-create-client.md).
**What the server does since v0.2.14:**

- A live real create (single or bulk) is refused with `9025 ClientCreateDisabled` unless the server runs with `LACERTE_ALLOW_SDK_CREATE=1`. Dry runs and simulation still work. Create clients in Lacerte by hand, then find them with `lacerte_client_find`.
- When creates are allowed, a create is never reported as verified: it returns `confirmedInLacerte: false`, a `warning` that the operator must check that Lacerte lists and opens the client before any write, and `checks` (`inRoster`, `hasStatusRow`, `hasDetailTables`, `notChecked`). The checks can find a problem; they cannot confirm the client.
- `lacerte_client_check` compares one client's client-list and status rows with those of other clients and lists the columns that are filled for (nearly) all of them but empty for this one (names only, no values). "gaps" (an empty set-up column, or no status rows) points at a record Lacerte has not set up; "not entered yet" (only name and address columns empty) is a client made in Lacerte with nothing entered, which is normal; "nothing found" does not prove Lacerte shows the client.

**Do not** write to a client Lacerte does not show, and do not re-run a create that returned Success (it fails with `DuplicateClient`).
**Round 5 caveat (2026-12):** the office PC's Lacerte keeps its data on a file server (`B:\…`), while the MCP was set to `C:\Lacerte`, an old local copy. `ZZTEST1` and `ZZTEST2` were most likely created in that copy, which Lacerte does not use, and that alone would explain why Lacerte did not show them. So the conclusion above is unproven: the SDK create is retested against Lacerte's real data folder (operator-run, `install-http.ps1 -AllowSdkCreate`, one client) before anything goes to Intuit, and live creates stay off until then.
**Cleanup:** the office PC has two such records, `ZZTEST1` and `ZZTEST2` (most likely in the old `C:\Lacerte` copy, not in Lacerte's data). The SDK has no delete call, so the MCP cannot remove them; leave them alone and never reuse their IDs. **Never edit Lacerte's data files by hand** to remove or repair them (for TY2025 Individual that is `PTDATAI25.db`): the MCP never writes those files, and a hand edit can corrupt every return in the file. How to remove them is one of the questions for Intuit ([docs/plans/intuit-question-create-client.md](docs/plans/intuit-question-create-client.md)); until Intuit answers, the only other way is restoring the data folder from a backup taken before the create. Test clients are made by hand in Lacerte (`ZZTEST3`).

### `lacerte-mcp register` exits 2 with `PARTIAL` on stderr

- **Symptom:** The command prints the AppID, then `PARTIAL: AppID is persisted, but the consent ceremony could not run — the Lacerte SDK COM surface is unavailable on this machine.` on stderr, and exits 2.
- **Diagnosis:** The SDK's COM class (`LacerteSDK.Access.LacerteAccess`) doesn't resolve / COM activation failed — the 64-bit Lacerte SDK MSI isn't installed (or the 32-bit one is), or this SDK build registers the class under another name (`lacerte-mcp sdk-inspect` lists the registered names). The AppID half succeeded and is persisted.
- **Fix:** Install the 64-bit Lacerte SDK MSI, confirm `lacerte-mcp doctor` shows the "Lacerte COM ProgID" probe green, then re-run `lacerte-mcp register`. (Older docs/scripts referenced an exit-3 `[partial]` Phase-9 stub — that contract is retired; the ceremony is now wired via `Bridge/Registration.cs`.)

### `lacerte-mcp register` opened no dialog (or hangs)

- **Symptom:** The command exits without surfacing an Intuit consent window.
- **Diagnosis:** Run from a **non-interactive** shell (SSH session, Windows service, scheduled task) — the Intuit ITPRegistration COM call needs a desktop session to surface its UI.
- **Fix:** Open a normal interactive PowerShell on the operator's desktop session and re-run `lacerte-mcp register`. Confirm with `lacerte-mcp status` that `registered: true`.

### Tools start returning `LoginExpired (9007)` after a day

- **Symptom:** Reads + writes that worked yesterday now fail with status `LoginExpired (9007)` (proactive expiry probe) or raw SDK `NotSignedIn (203)` (if the reactive path slips past the probe). Both envelopes include the remediation `Run lacerte-mcp register (or lacerte-mcp login) to re-authenticate`.
- **Diagnosis:** Intuit's auth ticket has a 24-hour lifetime. The session manager surfaces a clear remediation, but operators can short-circuit it.
- **Fix:** From an interactive PowerShell, run `lacerte-mcp login --app-name "Operator Lacerte MCP" --tax-year 2024`. This re-calls `Register()` to mint a fresh 24h ticket using the existing AppID. Exit 0 = `AccessGranted`; exit 1 = the refresh failed loudly (status name + remediation on stderr); exit 2 = SDK COM surface unavailable.
  - The earlier draft of this section referred to `NotSignedIn (9101)` / `TicketExpired (9103)` — both incorrect: `9101` is `ReAuthRequired` (a reserved-but-not-thrown code) and `9103` is `InvalidAppId` (the bridge-boundary AppID shape check), not a 24h expiry symptom.

### `lacerte_field_write` or `lacerte_detail_write` crashes the server with an INSERT error

- **Symptom:** Live-mode writes throw an opaque ODBC INSERT crash, often with `DBFNotAccessable (2)` or a generic Win32 fault.
- **Diagnosis:** The 32-bit Lacerte SDK MSI is installed instead of the 64-bit MSI. The 32-bit driver has a known INSERT bug and is unsupported by this MCP (see `DECISIONS.md` 2026-05-30 "64-bit host process and 64-bit Lacerte SDK MSI required").
- **Fix:** Uninstall the 32-bit MSI from Add/Remove Programs, then install the 64-bit Lacerte SDK MSI from [Intuit's developer portal](https://developer.intuit.com/app/developer/lacerte-sdk/docs/lacerte-get-started). Verify via the 64-bit `odbcad32.exe` (under `C:\Windows\System32`) that the `LacerteDSII` DSN appears under "System DSN".

### Server fails to start with `BadImageFormatException` or `MissingMethodException`

- **Symptom:** `LacertMCP.Server.exe` immediately crashes on boot with a CLR loader error.
- **Diagnosis:** The `App.config` next to `LacertMCP.Server.exe` was deleted or modified. The Lacerte SDK is a mixed-mode CLR assembly that needs `useLegacyV2RuntimeActivationPolicy="true"` plus `supportedRuntime v4.0 / .NETFramework v4.6` set in the host's `.config`.
- **Fix:** Restore `App.config` from source control (or re-run `dotnet build` — MSBuild copies it next to the output). Don't delete it.

### Claude Desktop / Cursor MCP config saved, but no `lacerte_` tools appear in the host's tool list

- **Symptom:** The MCP-servers config block is in place, the host was restarted, but typing `/` (Claude Desktop) or `@` (Cursor) surfaces no `lacerte_` prompts and the tool picker shows nothing from the `lacerte` server.
- **Diagnosis:** Three independent failure modes — boot crash, broken assembly registration, or host-config mismatch — present with the same silent symptom because most MCP hosts swallow the spawned process's stderr by default.
- **Fix (3-step diagnostic ladder):**
  1. **Confirm the server binary actually boots.** From PowerShell on the same machine the host is running on, run `& "C:\path\to\LacertMCP.Server.exe"` directly (use the absolute path you put in the host config). If it exits immediately with a CLR loader error, jump to the `BadImageFormatException` entry above (App.config missing or modified). If it hangs waiting for stdio input, that is healthy — Ctrl+C and continue to step 2.
  2. **Confirm the assembly registers tools at all.** Run `& "C:\path\to\lacerte-mcp.exe" tools --names-only` (reflection only, no stdio handshake — see the CLI section above). If this lists 54 tools beginning with `lacerte_`, the server is healthy and the problem is in the host config: typically (a) wrong path in the host JSON `command` field — note that `LacertMCP.Server.exe` and `lacerte-mcp.exe` are **different binaries**, only the former is the MCP server; (b) unescaped backslashes in the JSON path string (use forward slashes — `"command": "C:/LacertMCP/server/LacertMCP.Server.exe"` — or doubled backslashes); (c) `LACERTE_LIVE=1` set in the host's `env` block on a machine with no registered AppID, causing the server to fail at boot before completing the MCP handshake (run `lacerte-mcp doctor` to confirm AppID state). If `tools --names-only` returns nothing or errors, the build is broken — run `dotnet build src/LacertMCP.sln` and retry.
  3. **Inspect the host's stderr capture for the spawned process.** Claude Desktop writes spawned-MCP stderr to `%APPDATA%\Claude\logs\mcp*.log` (one file per server, named after the `mcpServers` key). Cursor writes to its own `~/.cursor/logs/` tree; Windsurf surfaces it in its log pane. The exit code and any uncaught exception will be there. If the log is empty, the host may not be invoking the binary at all — re-check the config path on disk.

### `lacerte_field_write` returned success but my change is not visible in Lacerte

- **Symptom:** A field-write or detail-write tool returns `success: true` with a valid `cid`, but the Lacerte editor window still displays the old value when the operator looks at the return.
- **Diagnosis:** Since v0.2.16 a write is refused while the client is open in Lacerte (`9028 ClientOpenInLacerte`: Lacerte's lock file, e.g. `ZZTEST3.IL5`, is next to the data). If the client was opened after the write, or on another PC whose lock file this one can't see: Lacerte's editor displays a cached view of the currently-open return; DBF / COM writes land on disk, but the editor does not reread them while the client is open in the UI. This is structural to how the Lacerte desktop app works, not an MCP defect — but the same write replayed through the MCP read tools will show the new value immediately.
- **Fix (verify-then-refresh):**
  1. **Verify the write actually landed via the MCP.** Call `lacerte_client_read` or `lacerte_table_read` (whichever covers the field you wrote) against the same client and field. If the MCP read returns the new value, the write succeeded and the Lacerte UI is just stale — proceed to step 2. If the read still shows the old value, the write itself failed silently (escalate — check the wire log when `LACERTE_DEBUG_WIRE=1`).
  2. **Refresh the Lacerte UI.** In Lacerte, **File → Close Client** and reopen the client, or restart Lacerte. The editor will reread from disk and surface the new value.

### The data root is not where Lacerte keeps its data

**Symptom:** a client added in Lacerte is not found; reads show old data; `lacerte_set_context` answers `9013 InvalidDataPath` ("outside LACERTE_DATA_ROOT" or "UNC path rejected") for the folder Lacerte uses; doctor's **Lacerte data path** row is red.
**Cause:** Lacerte's data is on a file server (often a mapped drive), and the MCP's data root points at another folder, typically an old copy in `C:\Lacerte`.
**Fix:** on the Lacerte PC, in a normal PowerShell: `lacerte-mcp data-root` (shows, per return type, the folder Lacerte uses and which copy is older), then `lacerte-mcp data-root --from-lacerte` (or `--set "\\server\share\Lacerte;C:\Lacerte"` when return types are in two places). It stores the network path, sets `LACERTE_ALLOW_UNC=1` (network paths only under that root) and restarts the server. Then `lacerte-mcp setup`. Never copy or edit Lacerte's data files to "sync" the two folders. Since v0.2.18 `lacerte-mcp update` ends with a "Note, data root" line when the data root leaves out folders Lacerte uses; it does not change the root by itself.

### `lacerte_list_datapaths` returns an empty list on a known-good install

- **Symptom:** The discovery tool returns `{ datapaths: [] }` even though `C:\Lacerte\24Data` etc. exist.
- **Diagnosis:** `LACERTE_DATA_ROOT` is not set and the install isn't under the `C:\Lacerte` default. Or worse — code on this box was written assuming `LACERTE_DATAPATH` (no underscore between `DATA` and `PATH`); the **real** env var is `LACERTE_DATA_PATH`. Reading the wrong name silently falls through to discovery.
- **Fix:** Set `LACERTE_DATA_ROOT=C:\path\to\your\Lacerte\root` in the MCP client config and restart. For per-context defaults, set `LACERTE_DATA_PATH=C:\Lacerte\24Data` — **note the underscore**.

### `lacerte-mcp update` keeps rolling back (a PC stuck on v0.2.10 or earlier)

- **Symptom:** `update` installs the new version, prints `The new server did not answer on http://localhost:8767/healthz within 45 s`, and rolls back. `update.log` says `rolled back to v<old>`.
- **Diagnosis:** updates are carried out by the CLI that is already installed. Up to v0.2.10 the always-on server could not listen on a PC set up by the installer (Windows refuses `localhost:8767` once `http://+:8767/` is reserved; fixed in v0.2.11), and up to v0.2.9 the updater undid every update whose server didn't answer.
- **Fix:** run `lacerte-mcp update` once more: from v0.2.11 the new server answers, so the old updater keeps it. If it still rolls back, install over the top without the old updater: download `LacertMCP-v<latest>.zip` from the releases page, unzip it to a new folder, and run `powershell -ExecutionPolicy Bypass -File .\install-http.ps1` there in PowerShell as Administrator, with no other options. It keeps the data root, port, live/simulation mode, approval and detail-write settings (`install.json`), the writable-field map and the field dictionary; the AppID lives in Windows Credential Manager and is not touched. Then run `lacerte-mcp doctor` as the signed-in user.

### `lacerte-mcp doctor` reports ODBC DSN missing on a system with the SDK installed

- **Symptom:** Probe 4 fails: "ODBC DSN `LacerteDSII` not found in registry."
- **Diagnosis:** The Lacerte SDK installer registers the DSN under the 64-bit ODBC hive (`HKLM\SOFTWARE\ODBC\ODBC.INI\LacerteDSII`). 32-bit `odbcad32.exe` (the one in `C:\Windows\SysWOW64`) won't see it.
- **Fix:** Confirm via the 64-bit `odbcad32.exe` at `C:\Windows\System32\odbcad32.exe` → "System DSN" tab. If absent, reinstall the 64-bit Lacerte SDK MSI.

### Writes return `UnknownFieldAccess (9012)`

> **Current limit:** on a fresh install one field is writable, the Individual taxpayer first name (`C1_2`, TY2025, shipped since v0.2.18). Since v0.2.16 a field is written only when its Lacerte screen and label are recorded, and the 3 DATA1 fields the SDK manual lists as writable (Individual and Partnership) have none. Fields are added one at a time with a test client: `lacerte-mcp map-diff snapshot`, enter one value on one Lacerte screen, snapshot again, `map-diff record ... --screen "<screen>" --label "<label>"` (Workflow H step 1 in INSTRUCTION_MANUAL). `field-access set` changes a field's access only. The field-map dumper's `--live` probe is **not implemented yet**. See Todo "Filing preparation".

- **Symptom:** You added a field with `field-access set` (or edited a shard under `Schema/FieldAccessMap/base/`), but writes still fail with `9012 UnknownFieldAccess`.
- **Diagnosis:** The server caches the shards at startup and does NOT re-scan disk on every write. A naive fix would be to restart the server — but that invalidates the Intuit 24h auth ticket and forces the 5-minute consent ceremony.
- **Fix:** Call the `lacerte_reload_schema` MCP tool. It drops the in-process `FieldAccessMap` caches so fresh shards take effect immediately; the cached AppID + auth ticket are preserved. Returns `{ modulesReloaded, overlaysReloaded, schemaRoot }`. Do **not** restart the server for this purpose.

- **Detail rows (income, deduction and W-2 amounts):** a 9012 on `lacerte_detail_write` means the row's Series/Code is not in the verified field dictionary for the module and year; `field-access set` does not apply to it. Since v0.2.19 the error says which entry nearly matched. Record the code with `lacerte-mcp map-diff record` on the Lacerte PC, then `lacerte_reload_schema`. The Prefix is the form's instance number (1 for the first W-2, 2 for a second); entries `record` made before v0.2.19 were limited to the Prefix typed, so a second W-2 was refused until `lacerte-mcp update` to v0.2.19 dropped it.

### A CLI command stops with "STOPPED: not signed in", or waited on an Intuit sign-in window

- **Symptom:** `map-diff snapshot`, `detail-restore plan / apply` or `lock-check` stops with "STOPPED: not signed in" (exit 4). Before v0.2.22 it waited forever while an "Intuit Sign In" window was open. On v0.2.22 it stopped only after 120 s (exit 5), and each run left one more "Sign In" window open.
- **Cause:** the Lacerte ODBC driver in a `lacerte-mcp` command needs a live Intuit sign-in of its own. With none, it asks Intuit's `AccountServer` process to show a "Sign In" window and waits on it. **The server's sign-in does not carry over:** on the office PC the control page said "Signed in (23 h left)" while the CLI's reads needed `lacerte-mcp login`. Neither does signing in inside Lacerte: in Phase B that didn't clear the stop, and `lacerte-mcp login` did. `map-diff record` and `compare` read only snapshot files and need no sign-in. Since v0.2.23 the control page, `/healthz` and `doctor` show the CLI's sign-in on its own row, "CLI sign-in (lacerte-mcp)". `doctor` tries a one-row read; the control page shows the last recorded outcome.
- **Since v0.2.23:**
  - a command doesn't start reading while an `AccountServer` window is already open ("… already open … This command read nothing");
  - a sign-in window that opens during a read stops it at once, and that window is closed;
  - windows that were open before are named and left alone.
- **Fix:** in a normal PowerShell window run `lacerte-mcp login` and finish the Intuit window, then run the command again. Since v0.2.26 `login` ends with a one-row read: when the driver asks for a sign-in, `login` brings its "Sign In" window to the front and waits while you finish it, and exits 0 only once the read answered. When `login` printed "AccessGranted" with no window but reads still stopped with exit 4 (office PC, Run 20, v0.2.25), this is the fix: run `login` until it ends with "lacerte-mcp commands can read Lacerte". The control page's **Sign in to Lacerte** runs the same `lacerte-mcp login` on the PC's desktop; **Reconnect** signs in only the server. A read that gets no answer for 120 s also stops (exit 5, `LACERTE_CLI_READ_SECONDS`). `detail-restore list` reads only its own files and never needs a sign-in.
- **The server's sign-in:** the server marks itself signed out only when a sign-in attempt fails, or 24 hours after its last sign-in. An attempt runs at a server start, on Reconnect or Sign in, and after the `lacerte-mcp login` it opens on the desktop by itself while it has no live sign-in. Since v0.2.22 the activity log also records Lacerte opening and closing on this PC, so a lost sign-in can be lined up with it.

### A tool returns `InvalidArgument (9017)` naming an argument of the wrong type

Up to v0.2.26 `lacerte_detail_write` with `series`, `code`, `prefix` or `suffix` sent as JSON numbers answered only "An error occurred invoking 'lacerte_detail_write'" (Run 21): the MCP SDK could not bind a number to a text argument, and its error named nothing. Since v0.2.27 every tool compares its arguments with its schema before it runs. A whole number sent where text is expected is taken as its digits (`11` → `"11"`), and a numeric text sent where a number is expected is taken as that number (`"54321.50"`). Any other mismatch is refused with 9017: `context.wrongTypes` lists each argument with the type it expects and the type it got. A switch such as `dryRun` sent as the text `"true"` is refused, never guessed.

### A write tool returns `InvalidArgument (9017)` naming an argument it doesn't take

Since v0.2.21 every write tool (the create, write, update-return and proposal tools, and `lacerte_set_context`) refuses an argument its schema doesn't list, before anything runs: a misspelled `dryRun` (`"trueRun": true`) used to be dropped and the call run as a real write. `context.unknownArguments` names the argument, `context.allowedArguments` lists the right names, and the reason suggests the closest one. Send the call again with the right name. Read tools still ignore names they don't take.

### A write after a dry run returns `IdempotencyConflict (9102)`

Up to v0.2.19 a dry run was stored under its `idempotencyKey`, so the real call with the same key and arguments was refused with 9102. Since v0.2.20 a dry run is not stored, and one key serves both calls. A 9102 is refused before anything is written: with a v0.2.19 server, use a new key for the real call. A 9102 between two real calls means the arguments or the context (data path, year, module) differ from the first call under that key.

### Calls fail with "Session not found"

- **Symptom:** after a pause, every tool call fails with HTTP 404 "Session not found", while the server is still running.
- **Cause:** the server closed the agent's connection: idle longer than `LACERTE_HTTP_SESSION_IDLE_HOURS` (24 h; 60 minutes before v0.2.18), the connection limit, a restart or an update. The message says which, and when.
- **Fix:** the client has to start a new session (send `initialize` again without the `Mcp-Session-Id` header). Most MCP clients do this when they reconnect; otherwise reconnect the Lacerte connector or restart the client, then ask Claude to set its context again (`lacerte_set_context`).

### Reads hang or fail with 9207 while Lacerte is open

- **Symptom:** with Lacerte open on the Lacerte PC, tool calls fail with `9207 DataHeldByLacerte` ("Lacerte is holding the data file"), or (before v0.2.17) with `9206 DataReadTimeout` after 120 s. They work again once Lacerte is closed.
- **What is known:** on the office PC (Lacerte 2025, data on a file server), with Lacerte open every read of the share waited until Lacerte closed; a direct ODBC `COUNT(*)` took 530 s. Earlier that day reads worked with Lacerte open. The cause is not known yet: an idle Lacerte versus one at the client list or with a client open, a lock Lacerte keeps on its data file (`PTDATA{M}{YY}.db`) after a save, or file locking over the network.
- **Diagnosis:** `lacerte-mcp lock-check` with Lacerte closed, at the client list, with a client open, and right after a save; keep each output with a note of what Lacerte was doing. Doctor's **Lacerte open on this PC** row shows whether a read answers right now.
- **Not a hold: a sign-in.** On v0.2.26 (Run 21) a read after a server restart made Lacerte's driver open an Intuit "Sign In" window, hidden behind Lacerte, and the server answered 9207 after 15 s. Finishing the window made the same read work. Since v0.2.27 the server watches for that window while it waits: it answers `9208 DataSignInRequired`, naming the window, and brings it to the front.
- **Fix:** none in the MCP yet: it reports the hold in 15 s instead of hanging. Until the cause is known, plan reads for when Lacerte is closed on that PC. Never delete, copy or edit Lacerte's files to "free" the data file.

### The server restarted on its own

The activity log (control page, and `%APPDATA%\lacerte-mcp\activity.jsonl`) records why the server stopped: "Server stopping: …" when it sees it (asked to stop, Windows signing out or shutting down, Ctrl+C, a crash), "The server had been stopped by lacerte-mcp update / data-root / install-http.ps1" when one of those stopped it, and at the next start "The server had stopped without recording why" (with when it was last seen running) when something ended it from outside, such as Task Manager. `%APPDATA%\lacerte-mcp\server-run.json` holds the last run's start, last check-in and end, and (since v0.2.19) its startup settings (`settings`: the banner line with `liveDetailWrites=`, `requireApproval=`, `sdkCreate=`), which the hidden server can't print anywhere else; the "Lacerte MCP started" activity entry carries the same line.

## Reference

**Start here:**

* **[INSTRUCTION_MANUAL.md](INSTRUCTION_MANUAL.md)** — comprehensive end-to-end user manual: install, configure, every tool, every CLI command, every env var, common workflows, error reference, troubleshooting. The single document a new operator should read.
* **[SKILL.md](SKILL.md)** — Claude Code skill file (YAML frontmatter + body). Tells an LLM agent when to drive Lacerte MCP and how to use it correctly: tool catalog, wire conventions, error envelope, common recipes, anti-patterns. Optimized for LLM consumption.

**Deeper references:**

* Source spec: [Lacerte_MCP_Structure_Spec.md](Lacerte_MCP_Structure_Spec.md)
* Operating system for this codebase: [CLAUDE.md](CLAUDE.md)
* Architecture: [ARCHITECTURE.md](ARCHITECTURE.md)
* Decisions log: [DECISIONS.md](DECISIONS.md)
* Acceptance criteria: [ACCEPTANCE_CRITERIA.md](ACCEPTANCE_CRITERIA.md)
* Regression checklist (incl. manual live-mode verification): [REGRESSION_CHECKLIST.md](REGRESSION_CHECKLIST.md)
* Build sequence + remaining work: [Todo.md](Todo.md)
* Research outputs: [docs/research/agents/](docs/research/agents/)
