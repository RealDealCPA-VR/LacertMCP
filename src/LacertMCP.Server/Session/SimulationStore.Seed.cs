using System.Collections.Generic;
using LacertMCP.Server.Schema;
using LacertMCP.Server.Session.Fixtures;

namespace LacertMCP.Server.Session
{
    // Partial of SimulationStore that owns the seed wiring. Kept separate so
    // SimulationStore.cs stays readable and the fixture data lives in
    // Session/Fixtures/SeedData.cs where it can grow without polluting the
    // store implementation.
    public sealed partial class SimulationStore
    {
        /// <summary>
        /// Populates the in-memory store with the 12-client fixture from
        /// <c>docs/research/agents/06-simulation-mode.md</c> §2 — SMIT, JONE,
        /// REJE on TY20 IData; BROW, PEND on TY24 IData; ACME, WIDG on TY24
        /// CData; PART on TY24 PData — plus the FP-5 additions ORCH, HOLW on
        /// TY24 SData and MAPL, BIRC on TY24 FData. Zero file I/O.
        /// </summary>
        private void Seed()
        {
            SeedIndividuals2020();
            SeedIndividuals2024();
            SeedCorporates2024();
            SeedPartnership2024();
            SeedSCorporations2024();
            SeedFiduciaries2024();
        }

        // ----- TY20 individual -----------------------------------------
        private void SeedIndividuals2020()
        {
            var store = GetOrAddModule(SeedData.DataPathIData2020, 2020, 'I');
            store.NextClientNumber = 1004; // next after the seeded 1001-1003

            SeedIndividualClient(store, SeedData.SMIT, SeedData.SmithDetails());
            SeedIndividualClient(store, SeedData.JONE, SeedData.JonesDetails());
            SeedIndividualClient(store, SeedData.REJE, SeedData.RejectedDetails());
        }

        // ----- TY24 individual -----------------------------------------
        private void SeedIndividuals2024()
        {
            var store = GetOrAddModule(SeedData.DataPathIData2024, 2024, 'I');
            store.NextClientNumber = 1003; // next after the seeded 1001-1002

            SeedIndividualClient(store, SeedData.BROW, SeedData.BrownDetails());
            SeedIndividualClient(store, SeedData.PEND, SeedData.PendDetails());
        }

        // ----- TY24 corporate ------------------------------------------
        private void SeedCorporates2024()
        {
            var store = GetOrAddModule(SeedData.DataPathCData2024, 2024, 'C');
            store.NextClientNumber = 1003; // next after the seeded 1001-1002

            SeedCorpClient(store, SeedData.ACME, SeedData.AcmeDetails());
            SeedCorpClient(store, SeedData.WIDG, SeedData.WidgDetails());
        }

        // ----- TY24 partnership ----------------------------------------
        private void SeedPartnership2024()
        {
            var store = GetOrAddModule(SeedData.DataPathPData2024, 2024, 'P');
            store.NextClientNumber = 1002; // next after the seeded 1001

            SeedPartnershipClient(store, SeedData.PART, SeedData.PartDetails());
        }

        // ----- TY24 S-Corporation (FP-5) -------------------------------
        private void SeedSCorporations2024()
        {
            var store = GetOrAddModule(SeedData.DataPathSData2024, 2024, 'S');
            store.NextClientNumber = 1003; // next after the seeded 1001-1002

            SeedEntityClient(store, SeedData.ORCH, SeedData.OrchDetails());
            SeedEntityClient(store, SeedData.HOLW, SeedData.HolwDetails());
        }

        // ----- TY24 Fiduciary (FP-5) -----------------------------------
        private void SeedFiduciaries2024()
        {
            var store = GetOrAddModule(SeedData.DataPathFData2024, 2024, 'F');
            store.NextClientNumber = 1003; // next after the seeded 1001-1002

            SeedEntityClient(store, SeedData.MAPL, SeedData.MaplDetails());
            SeedEntityClient(store, SeedData.BIRC, SeedData.BircDetails());
        }

        // ---------------------------------------------------------------
        // Per-shape helpers — populate DATA1, DATA5, DATA7, EF tables, and
        // the detail file in the shape the live ODBC driver would surface.
        // Field positions follow the spec's C{table}_{n} convention.
        // ---------------------------------------------------------------

        private void SeedIndividualClient(ModuleStore store, IndividualClient c, List<DetailRow> details)
        {
            // DATA1 — Client Info.
            var data1 = new DbfRow(c.ClientNumber)
            {
                Fields =
                {
                    ["C1_0"] = c.ClientNumber,
                    // The real Individual layout (Schema/ClientColumns): C1_2 first,
                    // C1_4 last, C1_22 "First Last", C1_37 "Last, First", C1_57 email.
                    [ClientColumns.Individual.FirstName!] = c.FirstName,
                    [ClientColumns.Individual.LastName!] = c.LastName,
                    [ClientColumns.Individual.FullName!] = (c.FirstName + " " + c.LastName).Trim(),
                    [ClientColumns.Individual.SortName!] = c.LastName + ", " + c.FirstName,
                    [ClientColumns.Individual.Email] = c.Email,
                    [ClientColumns.SimFilingStatusKey] = c.FilingStatus,
                    ["C1_5"] = c.Dependents,
                    ["ClientID"] = c.ClientID,
                },
            };
            store.Clients[c.ClientNumber] = data1;

            // DATA5 — F4 Status (1 row per client).
            store.Statuses[c.ClientNumber] = new DbfRow(c.ClientNumber)
            {
                Fields =
                {
                    ["C5_0"] = c.ClientNumber,
                    ["C5_1"] = c.EFStatus == "Rejected" ? "Rejected" : "InProgress",
                },
            };

            // DATA7 — Forms (one stub form row per client).
            store.Forms[c.ClientNumber] = new List<DbfRow>
            {
                new DbfRow(c.ClientNumber)
                {
                    Fields =
                    {
                        ["C7_0"] = c.ClientNumber,
                        ["C7_1"] = "1040",
                    },
                },
            };

            store.Details[c.ClientNumber] = details;

            // EF tables — TY19+ only; both seeded years (2020, 2024) qualify.
            //
            // P15-056 — three fixture shapes are required so the LEFT-OUTER-JOIN
            // parity contract (sim ↔ live ReadEFStatus) can be enforced:
            //   (a) EFStatus == "<non-null status string>" → EFiling + EFStatus rows
            //   (b) EFStatus == "<EFiling-no-status>" sentinel → EFiling only,
            //       no EFStatus row (mimics the live edge case where a return
            //       was transmitted but the status hasn't ticked back yet)
            //   (c) EFStatus == null → neither EFiling nor EFStatus row (client
            //       hasn't been transmitted; the sim's old INNER JOIN dropped
            //       these silently)
            if (c.EFStatus != null)
            {
                var efilingId = store.NextEFilingId++;
                store.EFilings.Add(new EFiling(
                    Id: efilingId,
                    ClientId: c.ClientNumber,
                    EFId: $"EF-{c.ClientID}-{efilingId:D4}",
                    InstanceId: $"INST-{efilingId:D6}"));
                if (c.EFStatus != "<EFiling-no-status>")
                {
                    store.EFStatuses.Add(new EFStatus(
                        EFilingId: efilingId,
                        Status: c.EFStatus,
                        StatusDate: "2024-04-15"));
                }
            }
        }

        private void SeedCorpClient(ModuleStore store, CorpClient c, List<DetailRow> details)
        {
            store.Clients[c.ClientNumber] = new DbfRow(c.ClientNumber)
            {
                Fields =
                {
                    ["C1_0"] = c.ClientNumber,
                    ["C1_1"] = c.CorpName,
                    ["C1_3"] = c.Email,
                    ["ClientID"] = c.ClientID,
                },
            };

            store.Statuses[c.ClientNumber] = new DbfRow(c.ClientNumber)
            {
                Fields = { ["C5_0"] = c.ClientNumber, ["C5_1"] = "InProgress" },
            };

            store.Forms[c.ClientNumber] = new List<DbfRow>
            {
                new DbfRow(c.ClientNumber)
                {
                    Fields = { ["C7_0"] = c.ClientNumber, ["C7_1"] = "1120" },
                },
            };

            // DATA3 — one State Info row per state the corp files in.
            foreach (var state in c.States)
            {
                store.States[(c.ClientNumber, state)] = new DbfRow(
                    ClientNumber: c.ClientNumber, StateAbbrev: state)
                {
                    Fields =
                    {
                        ["C3_0"] = c.ClientNumber,
                        // R7-L1 — the state abbreviation lives in the global
                        // group column C3_G1, the column the live SQL filters
                        // on (SqlTemplates.Data3OldFormByState) per
                        // docs/research/agents/03-odbc-dbf-access.md §3. The
                        // seed used C3_1, so sim rows lacked the column live
                        // rows carry.
                        ["C3_G1"] = state,
                    },
                };
            }

            store.Details[c.ClientNumber] = details;
        }

        private void SeedPartnershipClient(ModuleStore store, PartnershipClient c, List<DetailRow> details)
        {
            store.Clients[c.ClientNumber] = new DbfRow(c.ClientNumber)
            {
                Fields =
                {
                    ["C1_0"] = c.ClientNumber,
                    ["C1_1"] = c.PartnershipName,
                    ["C1_3"] = c.Email,
                    ["ClientID"] = c.ClientID,
                },
            };

            store.Statuses[c.ClientNumber] = new DbfRow(c.ClientNumber)
            {
                Fields = { ["C5_0"] = c.ClientNumber, ["C5_1"] = "InProgress" },
            };

            store.Forms[c.ClientNumber] = new List<DbfRow>
            {
                new DbfRow(c.ClientNumber)
                {
                    Fields = { ["C7_0"] = c.ClientNumber, ["C7_1"] = "1065" },
                },
            };

            // DATA2 — one SubClient (partner) row per partner.
            foreach (var p in c.Partners)
            {
                store.SubClients[(c.ClientNumber, p.SubId)] = new DbfRow(
                    ClientNumber: c.ClientNumber, SubClientID: p.SubId)
                {
                    Fields =
                    {
                        ["C2_0"] = c.ClientNumber,
                        ["C2_1"] = p.SubId,
                        ["C2_2"] = p.Name,
                        ["C2_3"] = p.SharePct,
                    },
                };
            }

            store.Details[c.ClientNumber] = details;
        }

        /// <summary>
        /// FP-5 — shared shape for the S-Corporation and Fiduciary seeds.
        /// Same table layout as <see cref="SeedPartnershipClient"/> (DATA1
        /// entity name in C1_1 / email in C1_3, one DATA5 status row, one
        /// DATA7 main-form row in C7_1 — the column the pre-filing
        /// main-form rule reads, DATA2 owner rows keyed by SubId) plus the
        /// DATA3 state rows from <see cref="SeedCorpClient"/>. Zero owners
        /// is a legitimate shape (the deliberately incomplete fixtures).
        /// </summary>
        private void SeedEntityClient(ModuleStore store, EntityClient c, List<DetailRow> details)
        {
            store.Clients[c.ClientNumber] = new DbfRow(c.ClientNumber)
            {
                Fields =
                {
                    ["C1_0"] = c.ClientNumber,
                    ["C1_1"] = c.EntityName,
                    ["C1_3"] = c.Email,
                    ["ClientID"] = c.ClientID,
                },
            };

            store.Statuses[c.ClientNumber] = new DbfRow(c.ClientNumber)
            {
                Fields = { ["C5_0"] = c.ClientNumber, ["C5_1"] = "InProgress" },
            };

            store.Forms[c.ClientNumber] = new List<DbfRow>
            {
                new DbfRow(c.ClientNumber)
                {
                    Fields = { ["C7_0"] = c.ClientNumber, ["C7_1"] = c.MainForm },
                },
            };

            // DATA3 — state abbreviation in the global group column C3_G1
            // (R7-L1; see SeedCorpClient).
            foreach (var state in c.States)
            {
                store.States[(c.ClientNumber, state)] = new DbfRow(
                    ClientNumber: c.ClientNumber, StateAbbrev: state)
                {
                    Fields =
                    {
                        ["C3_0"] = c.ClientNumber,
                        ["C3_G1"] = state,
                    },
                };
            }

            // DATA2 — one SubClient row per shareholder (S) / beneficiary (F).
            foreach (var o in c.Owners)
            {
                store.SubClients[(c.ClientNumber, o.SubId)] = new DbfRow(
                    ClientNumber: c.ClientNumber, SubClientID: o.SubId)
                {
                    Fields =
                    {
                        ["C2_0"] = c.ClientNumber,
                        ["C2_1"] = o.SubId,
                        ["C2_2"] = o.Name,
                        ["C2_3"] = o.SharePct,
                    },
                };
            }

            store.Details[c.ClientNumber] = details;
        }
    }
}
