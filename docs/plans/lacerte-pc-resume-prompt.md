# Resume prompt for the agent on the Lacerte PC (after the 2026-12-07 run)

Paste everything below the line to the agent on the PC that has Lacerte installed.

---

This picks up the Lacerte MCP test run that stopped at Stage 1 on this PC. Your report did its job: the developer found the cause and fixed it. I'm the operator and I'm at the keyboard.

**What changed (v0.2.9).**

- The server now looks the SDK up as `LacerteSDK.Access.LacerteAccess`, the name the SDK installer really registers. The documented name (`LacerteSDK_Access.LacerteAccess`) is only a fallback.
- The server calls the SDK in a way that works whether the SDK hands back COM objects or .NET objects. Which of the two it is, and the SDK's exact method names, are still unconfirmed. This run confirms them.
- New command `lacerte-mcp sdk-inspect`: prints the SDK's registered names, types, methods and enum values. It reads type information only, no client data.
- `doctor` has a new "Always-on server" row, and its "Operating mode" row now says it describes the console, not the server.

**The rules have not changed.** Re-read the brief before you start (Stage 1 was edited): <https://raw.githubusercontent.com/RealDealCPA-VR/LacertMCP/master/docs/plans/lacerte-pc-phase-a-brief.md>. In short: write only to the test client `ZZTEST1`; no real client's name, SSN, EIN, address, amount or client number in the report; don't commit, push or open an issue; don't change code or work around a failure; stop at every OPERATOR step; never set, reset, ask for or type the approval PIN.

**Steps.**

1. Update, then confirm the version is v0.2.9 or later:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update
   ```

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" status
   ```

   If the update says there is nothing newer than v0.2.8, stop and tell me: the release isn't out yet.

2. Run `doctor` and record the full output and exit code. Expected: "Lacerte COM ProgID" green and naming `LacerteSDK.Access.LacerteAccess`; "AppID GUID" still red (that is Stage 2); a warning on "FieldAccessMap shards".

3. If the "Always-on server" row is a warning, do what its remediation line says once, from a normal (not admin) PowerShell. Record exactly what happened, including any Windows message about VBScript or Windows Script Host, then run `doctor` again. If it still isn't answering, record that and carry on with the steps that don't need the server (4, and `register` in Stage 2), then stop.

4. Run this and put the whole output in the report:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" sdk-inspect --factories --out "$env:TEMP\sdk-inspect.txt"
   ```

5. Continue with the brief from Stage 2 (sign in), in order.

**What to watch for.** If `register` or any later step fails with a message that an SDK object "has no method …" or "the arguments don't fit any overload", followed by a list of what the object offers, record the whole message. That list is exactly what the developer needs. Do not try other names or other arguments; follow that stage's "if it fails" line.

**Report.** Write a new file, `lacerte-pc-phase-a-report-2.md`, in the same format as the first. Keep the first report as it is. Add the `sdk-inspect` output under "Verbatim output".
