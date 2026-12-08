# Resume prompt for the agent on the Lacerte PC (after Run 3, 2026-12-08)

Paste everything below the line to the agent on the PC that has Lacerte installed.

---

Your Run 3 report and fix brief found the cause, and the plain-HttpListener cross-check is what settled it. v0.2.11 is built from them. I'm the operator and I'm at the keyboard.

**What changed in v0.2.11.**

- The server now listens on `http://+:8767/`, the exact address the installer's URL reservation names. It only tries `localhost` when that is refused (a run without the installer). It still answers only on this computer and on this PC's Tailscale address: a request that arrives on any other network address gets a 403.
- A server error that stops the process is recorded in `%APPDATA%\lacerte-mcp\startup-error.txt` and the process waits 10 minutes before exiting, so it can no longer crash every 20 seconds. The installer's launcher also backs off after 5 quick exits.
- The code 5 hint now says what you found: with `http://+:8767/` reserved, `localhost:8767` is refused even for the same user.
- Not verified on real hardware: everything after the listener. `doctor`, the SDK lookup (`LacerteSDK.Access.LacerteAccess`), `sdk-inspect` and `register` have never run on a build newer than v0.2.8 on this PC.

**The rules have not changed.** The brief (Stage 1 was edited): <https://raw.githubusercontent.com/RealDealCPA-VR/LacertMCP/master/docs/plans/lacerte-pc-phase-a-brief.md>. In short: write only to the test client `ZZTEST1`; no real client's name, SSN, EIN, address, amount or client number in the report; don't commit, push or open an issue; don't change code or work around a failure; stop at every OPERATOR step; never set, reset, ask for or type the approval PIN.

**Steps.**

1. Update with the installed (v0.2.8) CLI. Its rollback rule is unchanged, but the new server should now answer `/healthz`, so it should not roll back:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update
   ```

   Record the whole output, the exit code and the new `update.log` line. Expected: "Server is back up", exit 0. If it says there is nothing newer than v0.2.10, stop and tell me: the release isn't out yet.

2. Only if step 1 rolled back again: record `%APPDATA%\lacerte-mcp\startup-error.txt` in full first (the new server wrote it during its 45 seconds). Then use the recovery route, which does not go through the old updater. Download `LacertMCP-v0.2.11.zip` from <https://github.com/RealDealCPA-VR/LacertMCP/releases/tag/v0.2.11>, unzip it to a new folder, and OPERATOR runs this in that folder, PowerShell as Administrator, with no other options (it keeps the data root, port and live mode, and the AppID is not touched):

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install-http.ps1
   ```

   Record its output. If the server still doesn't answer after that, record `startup-error.txt` again, run step 6, finish the report and stop.

3. Turn nightly auto-update off for the rest of this test, so the version can't change under you (I'll turn it back on afterwards):

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update --schedule off
   ```

4. Check the server. Record each result:

   - `status` shows v0.2.11 or later.
   - `Invoke-WebRequest -UseBasicParsing http://localhost:8767/healthz` answers (200 or 503 both mean it is listening; record the JSON with any names removed).
   - `Invoke-WebRequest -UseBasicParsing http://<this PC's Tailscale IP>:8767/healthz` returns **403 with a JSON error from the server** ("healthz is only answered on this computer"). That is the expected result: it proves the Tailscale address reaches the server. Record the status and body. A 400, a timeout or a connection error is a failure; record it.
   - One `LacertMCP.Server.exe` is running, with the same process id after 60 seconds, and there are no new crash entries in the event log.
   - `netsh http show urlacl url=http://+:8767/` is unchanged.

5. Run `doctor` and record the full output and exit code. Expected: everything green except "AppID GUID" (red) and "FieldAccessMap shards" (warning). "Lacerte COM ProgID" names `LacerteSDK.Access.LacerteAccess`. "Always-on server" is green and says Live. If "Always-on server" is red, record the row and `startup-error.txt` in full, run step 6, finish the report and stop.

6. Run this and put the whole output in the report:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" sdk-inspect --factories --out "$env:TEMP\sdk-inspect.txt"
   ```

7. If steps 4 and 5 passed, continue with the brief from Stage 2 (sign in), in order.

**What to watch for.** If `register` or any later step fails with a message that an SDK object "has no method …" or "the arguments don't fit any overload", followed by a list of what the object offers, record the whole message. That list is exactly what the developer needs. Do not try other names or other arguments; follow that stage's "if it fails" line.

**Report.** Add a "Run 4" section at the top of `lacerte-pc-phase-a-report.md`, in the same shape as Run 3, and keep Runs 1 to 3 as they are.
