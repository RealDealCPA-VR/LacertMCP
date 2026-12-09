# Question for Intuit: `IClientList.CreateClient` on TY2025

Status: drafted 2026-12-09, not sent. Send through the Lacerte SDK developer support channel. It contains no client data.

---

**Subject:** Lacerte SDK 1.0.505.0 (x64): a client created with `IClientList.CreateClient` on TY2025 does not appear in Lacerte

**Setup**

- Lacerte 2025 (Individual module), data folder `C:\Lacerte\25tax\IDATA`. Lacerte 2024 is installed on the same PC.
- Lacerte SDK x64, version 1.0.505.0. COM class `LacerteSDK.Access.LacerteAccess`.
- Our application is registered and signed in (`Register` returns AccessGranted for tax year 2025).
- Windows 11 Pro.

**What we do**

We build an `IClient` (ClientID `ZZTEST1`, FirstName, LastName, EmailID, TaxType Individual) and call `IClientList.CreateClient` for TY2025, as described in the SDK Developer Instructions. The call returns Success. We do not set MultiYearGUID, SSN or phone numbers.

**What we see**

- Over ODBC (`LacerteDSII`), `DATA1-Client Info` has a new row with client number `ZZTEST1`. The client count goes up by one.
- Lacerte 2025 does not list the client, and opening it by number does not find it.
- The driver lists four tables for every other client (`<ClientNumber>-Detail`, `-Detail-ClientStateInfo`, `-Detail-SubClientInfo`, `-Detail-SubClientStateInfo`). There are none for `ZZTEST1`.
- In the TY2025 Individual data file, the new client's return record has almost every column empty. Records for clients that Lacerte created have, for example, a preparer, an e-file setting, a resident state, a full-year-resident flag, a due date, a proforma flag, a return status and a status date, and flags that are 0 rather than empty. The new client also has no return-status history row. (We only read the file to compare; we do not write to it.)

**Questions**

1. Is `IClientList.CreateClient` supported for TY2025, where the Individual data is no longer in DBF files? If it is, what else must the caller do so that the client appears in Lacerte and can be opened?
2. `IClient` exposes ClientID, the names, SSN, phone numbers, email, TaxType, MultiYearGUID and DisplayName. Is one of them required for a usable client on TY2025 (MultiYearGUID, for example)? Is there another call that must follow `CreateClient` (one that sets the preparer, the status or the resident state)?
3. Is there a supported way to remove a client that was created through the SDK and is in this state? We have found no delete call. If there is none, what do you recommend for the record that is there now (`ZZTEST1`): leave it, or is there a repair step in Lacerte that removes or completes it?
4. Does the same apply to TY2024 and to the other modules (S corporation, partnership, corporation, fiduciary)?
5. For field updates with `UpdateTaxReturn` on TY2025: which `DbName` values are valid for the subclient and state tables, now that the driver exposes them per client (`<ClientNumber>-Detail-SubClientInfo` and so on) and no longer as `DATA2`, `DATA3`, `DATA4`?

**What we can send**

The exact call sequence, the SDK's status codes, and the driver's table list for the data folder (with client numbers removed).
