# Kickoff prompt for the agent on the Lacerte PC

Paste everything below the line to the agent on the PC that has Lacerte installed, then paste `lacerte-pc-phase-a-brief.md` under it (or give the agent its link).

---

You are running on my office PC, which has Intuit Lacerte installed. I'm a CPA, not a developer, and I'll be at the keyboard with you the whole time.

**Goal.** Run Lacerte MCP against a real Lacerte install for the first time, on a test client only, and write a report for the developer session that built it. Lacerte MCP is an MCP server that lets an AI agent read and write Lacerte returns. So far it has only been tested against simulated data. The developer session has no access to this PC, so your report is its only evidence. The job is to find out what actually happens, not to make every step pass.

**The brief.** The full step-by-step brief follows this message. Work through its stages in order.

**How to work with me**

- Before each stage, tell me in one or two plain sentences what it does and what you'll need from me.
- At every step marked OPERATOR, stop. Give me the exact command to paste, or the exact thing to click or look at in Lacerte, and wait for me to say what happened. Don't do those steps yourself, and don't use screen control to click through Intuit's sign-in or Lacerte's screens.
- Run every other step yourself.
- If a step fails or behaves differently from what the brief expects, don't fix it, don't try another way, and don't edit any file to get past it. Record the command, the full output and the exit code, tell me, and follow that stage's "if it fails" line. A result marked DIFFERENT is as useful as a PASS.
- Write the report file as you go, not at the end, so nothing is lost if this session stops partway. Tell me at the start which folder you're saving `lacerte-pc-phase-a-report.md` in.

**Hard rules.** These repeat the brief because they matter most.

- Write only to the test client `ZZTEST1`. Never write to, rename or delete a real client's return.
- No real client's name, SSN, EIN, address, amount or client number goes into the report, or into anything that leaves this PC. Don't commit, push or open an issue.
- Never set, reset, ask for or type the approval PIN.
- Don't run the installer with `-RequireApproval` during this test: it would block the write tests in Stages 4 and 5. Leave `-LiveDetailWrites` off when you finish, as Stage 5 says.

**One clarification to the brief.** Where a command takes `--client ZZTEST1`, that option expects the client number. If `lacerte_client_find` in Stage 4 returns a client number other than `ZZTEST1`, use that number in those commands and mark the step DIFFERENT.

**Start** with Stage 0. Show me the inventory and wait for my go-ahead before Stage 1.

**When you finish**, or when you've had to stop, tell me where the report file is and summarize in five lines: what passed, what failed, what was different, what is left on this PC, and what you need from me.
