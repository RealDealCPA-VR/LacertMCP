# Question for Intuit: `IClientList.CreateClient` on TY2025

**ON HOLD (round 5, 2026-12-09): do not send.** The office PC's Lacerte keeps its data on a file server, and the MCP was pointed at `C:\Lacerte`, an old local copy. `ZZTEST1` and `ZZTEST2` were most likely created in that copy, which Lacerte does not use, so their not showing in Lacerte may say nothing about the SDK. The round-5 PC run retests the create once against Lacerte's real data folder (`docs/plans/lacerte-pc-resume-prompt.md`, step 9, if the operator runs it). Send this only if that create also fails to show, and rewrite the Setup and ZZTEST paragraphs from that run first.

Status: drafted 2026-12-09, updated 2026-12-09 with the ZZTEST2 result, not sent. Send through the Lacerte SDK developer support channel. It contains no client data.

Before sending: check the ZZTEST2 paragraph against the office-PC run report for ZZTEST2. It was written from the round-4 plan's summary ("all three ODBC checks pass"), not from the report itself. Fix it if the report says otherwise, for example whether Lacerte 2025 was open during that create.

---

**Subject:** Lacerte SDK 1.0.505.0 (x64): a client created with `IClientList.CreateClient` on TY2025 does not appear in Lacerte

**Setup**

- Lacerte 2025 (Individual module), data folder `C:\Lacerte\25tax\IDATA`. Lacerte 2024 is installed on the same PC.
- Lacerte SDK x64, version 1.0.505.0. COM class `LacerteSDK.Access.LacerteAccess`.
- Our application is registered and signed in (`Register` returns AccessGranted for tax year 2025).
- Windows 11 Pro.

**What we do**

We build an `IClient` (ClientID, FirstName, LastName, EmailID, TaxType Individual) and call `IClientList.CreateClient` for TY2025, as described in the SDK Developer Instructions. The call returns Success. We do not set SocialSecurity, DisplayName, MultiYearGUID or the phone numbers.

**What we see**

First client (`ZZTEST1`):

- Over ODBC (`LacerteDSII`), `DATA1-Client Info` has a new row with client number `ZZTEST1`. The client count goes up by one.
- Lacerte 2025 does not list the client, and opening it by number does not find it.
- The driver lists four tables for every other client (`<ClientNumber>-Detail`, `-Detail-ClientStateInfo`, `-Detail-SubClientInfo`, `-Detail-SubClientStateInfo`). There were none for `ZZTEST1`.
- In the TY2025 Individual data file, the new client's return record has almost every column empty. Records for clients that Lacerte created have, for example, a preparer, an e-file setting, a resident state, a full-year-resident flag, a due date, a proforma flag, a return status and a status date, and flags that are 0 rather than empty. The new client also has no return-status history row. (We only read the file to compare; we do not write to it.)

Second client (`ZZTEST2`), created the same way:

- Over ODBC it has everything we know how to check: a row in `DATA1-Client Info`, a row in the status table, and the per-client detail tables.
- Lacerte 2025 still does not list it, and opening it by number does not find it.

So we cannot tell from ODBC whether a create worked. We have stopped creating clients through the SDK until we hear from you; the two test clients are still there.

**Questions**

1. Is `IClientList.CreateClient` supported for TY2025, where the Individual data is no longer in DBF files? If it is, what else must the caller do so that the client appears in Lacerte and can be opened?
2. `IClient` exposes ClientID, the names, SocialSecurity, the phone numbers, EmailID, TaxType, MultiYearGUID and DisplayName. Must any of SocialSecurity, DisplayName or MultiYearGUID be set for a usable client on TY2025? If MultiYearGUID must be set, should the caller generate it, and in what format?
3. Must Lacerte be closed on that PC (or on every PC that uses the data folder) while `CreateClient` runs?
4. Is a different call needed instead of, or after, `CreateClient` on TY2025 (for example one that sets the preparer, the return status or the resident state)?
5. How can a caller confirm that a created client is usable, other than opening it in Lacerte? Is there a call or a column that is set only when Lacerte can show the client?
6. Is there a supported way to remove a client that was created through the SDK and is in this state? We have found no delete call, and we will not edit Lacerte's data files by hand. If there is none, what do you recommend for `ZZTEST1` and `ZZTEST2`: leave them, or is there a repair step in Lacerte that removes or completes them?
7. Does the same apply to TY2024 and to the other modules (S corporation, partnership, corporation, fiduciary)?
8. For field updates with `UpdateTaxReturn` on TY2025: which `DbName` values are valid for the subclient and state tables, now that the driver exposes them per client (`<ClientNumber>-Detail-SubClientInfo` and so on) and no longer as `DATA2`, `DATA3`, `DATA4`?

**What we can send**

The exact call sequence, the SDK's status codes, and the driver's table list for the data folder (with client numbers removed).
