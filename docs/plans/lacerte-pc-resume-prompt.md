# Resume prompt for the agent on the Lacerte PC (after the 2026-12-07 runs)

Paste everything below the line to the agent on the PC that has Lacerte installed.

---

Thanks: the crash report was exactly what was needed. Answers to your questions first, then the steps. I'm the operator and I'm at the keyboard.

**Stop the launcher: yes.** Stop the `wscript.exe` that is running `LacertMCP.vbs` and any `LacertMCP.Server.exe` it started. Leave `LacertMCP.vbs` in the Startup folder. Check it is quiet (no new crash entries for a minute) before going on.

**Option 1 or 2: option 2, already built (v0.2.10).** You don't need to run the server in a console.

**What changed in v0.2.10.**

- `lacerte-mcp update` no longer undoes an update when the server wasn't answering before it either. That only helps once v0.2.10 is installed.
- The server no longer crashes when it can't open its address. It stays running, tries again every 30 seconds, and writes the reason to `%APPDATA%\lacerte-mcp\startup-error.txt`: the Windows error code, the message, the addresses it tried, and which user it is running as.
- `doctor` shows that text in its "Always-on server" row, with what the code usually means.
- Not fixed yet: whatever is refusing the address on this PC. That is what this run finds out. The developer could not reproduce it.
- From v0.2.9, unchanged: the SDK is looked up as `LacerteSDK.Access.LacerteAccess`, and `lacerte-mcp sdk-inspect` exists.

**The rules have not changed.** The brief is here (Stage 1 was edited): <https://raw.githubusercontent.com/RealDealCPA-VR/LacertMCP/master/docs/plans/lacerte-pc-phase-a-brief.md>. In short: write only to the test client `ZZTEST1`; no real client's name, SSN, EIN, address, amount or client number in the report; don't commit, push or open an issue; don't change code or work around a failure; stop at every OPERATOR step; never set, reset, ask for or type the approval PIN.

**Steps.**

1. With the launcher stopped, record the output of these three read-only commands (the second may need an admin window; skip it if so):

   ```powershell
   netsh int ipv4 show excludedportrange protocol=tcp
   ```

   ```powershell
   netsh http show servicestate view=requestq
   ```

   ```powershell
   netsh http show iplisten
   ```

2. Install v0.2.10 with the installer, not with `update`. The updater in v0.2.9 and earlier undoes every update while the server isn't answering, which is why this PC may still be on v0.2.8 (check with `lacerte-mcp status` and record it). Download `LacertMCP-v0.2.10.zip` from <https://github.com/RealDealCPA-VR/LacertMCP/releases/tag/v0.2.10> and unzip it to a new folder. If that release isn't there, stop and tell me.

   OPERATOR runs this in the unzipped folder, PowerShell as Administrator, with no other options (it keeps the data root, port and live mode already set, and it must not get `-RequireApproval` or `-LiveDetailWrites`):

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install-http.ps1
   ```

   The installer starts the server itself. On this PC it will probably end in red with "The server didn't answer". That is expected; record its output and go on.

3. Confirm the version is v0.2.10 or later, and that one `LacertMCP.Server.exe` is running and staying up (same process id after 60 seconds, no new crash entries in the event log):

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" status
   ```

4. Run `doctor` and record the full output and exit code. Also record the whole of `%APPDATA%\lacerte-mcp\startup-error.txt` if it exists.

5. What the "Always-on server" row decides:

   - **Green:** carry on with step 6.
   - **Red with code 32** (port in use or set aside by Windows) **or code 5** (access denied): OPERATOR re-runs the installer once, the same way as in step 2. For code 32 add `-Port 8768` (pick a port outside every range step 1 listed), and use that port wherever the brief says 8767. Run `doctor` again and record it.
   - **Red with any other code, or still red after that:** run step 6 (it doesn't need the server), finish the report and stop.

6. Run this and put the whole output in the report:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" sdk-inspect --factories --out "$env:TEMP\sdk-inspect.txt"
   ```

7. If the server is answering, continue with the brief from Stage 2 (sign in), in order.

**What to watch for.** If `register` or any later step fails with a message that an SDK object "has no method …" or "the arguments don't fit any overload", followed by a list of what the object offers, record the whole message. That list is exactly what the developer needs. Do not try other names or other arguments; follow that stage's "if it fails" line.

**Report.** Write a new file, `lacerte-pc-phase-a-report-2.md`, in the same format as the first, and keep the first as it is. Include what you already found about the crash loop (the count, the stack, what you ruled out, the two server processes at 18:04).
