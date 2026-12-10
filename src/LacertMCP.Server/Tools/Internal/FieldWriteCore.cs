using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Schema;
using LacertMCP.Server.Session;

namespace LacertMCP.Server.Tools.Internal
{
    /// <summary>
    /// Shared implementation for the two write entrypoints
    /// (<see cref="FieldWriteTools.LacerteFieldWrite"/> and
    /// <see cref="UpdateReturnTools.LacerteUpdateReturn"/>). Both surfaces
    /// funnel through <see cref="LacerteSessionManager.WriteField"/> with the
    /// same parameter list and the same response shape — keeping the body
    /// here prevents silent drift if/when fields are added to the response
    /// envelope (e.g. severity, changedAt, idempotencyReplay).
    ///
    /// <para>
    /// Each public tool keeps its own <c>[McpServerTool]</c> attribute and
    /// per-parameter <c>[Description]</c> wording (model-facing surface
    /// intentionally differs); only the body delegates here. See findings
    /// P14-026 (drop the misleading <c>api</c> field) and P14-051
    /// (collapse the two write tools).
    /// </para>
    /// </summary>
    internal static class FieldWriteCore
    {
        /// <summary>
        /// Reads the written field back and throws 9022 WriteNotVerified when the
        /// stored value differs. Shared by the single and bulk field-write tools.
        /// </summary>
        public static async Task<FieldWriteVerification> VerifyOrThrow(
            LacerteSessionManager session, string op, int table, string clientNumber, string field,
            object? value, int? subClientId, string? stateAbbrev, CancellationToken cancellationToken,
            string? idempotencyKey = null, SessionContext? writeContext = null)
        {
            FieldWriteVerification v;
            try
            {
                v = await session.VerifyFieldWrite(table, clientNumber, field, value,
                    subClientId, stateAbbrev, cancellationToken, writeContext).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                // The SDK already accepted the write; a failed READ-BACK
                // (driver timeout, table not exposed over ODBC, ...) is not
                // evidence the write failed, so don't report it as one.
                var why = ex is LacerteSDKError sdk ? sdk.StatusName : ex.GetType().Name;
                return new FieldWriteVerification(null, null,
                    "Not verified: the write was accepted but reading it back failed (" + why + ").");
            }
            if (v.Verified == false)
            {
                // Don't let the cached Success replay over a write that didn't
                // stick: a retry with the same key must actually re-write.
                session.ForgetIdempotencyKey(idempotencyKey);
                throw new LacerteSDKError(SyntheticStatusCodes.WriteNotVerified,
                    new System.Collections.Generic.Dictionary<string, object?>
                    {
                        ["op"] = op,
                        ["table"] = table,
                        ["clientNumber"] = clientNumber,
                        ["field"] = field,
                        ["written"] = value?.ToString(),
                        ["readBack"] = v.ReadBack?.ToString(),
                        ["reason"] = v.Note,
                        // Round 6 — where to look for it in Lacerte.
                        ["lacerteField"] = (writeContext ?? session.Context) is SessionContext wc ? FieldLabels.Find(wc.Module, table, field, wc.Year)?.ToWire() : null,
                    });
            }
            return v;
        }

        /// <summary>
        /// Runs the canonical write envelope. Response shape is exactly
        /// <c>{statusCode, statusName, table, clientNumber, field, dryRun,
        /// verified, verificationNote, lacerteField}</c>
        /// — locked by <c>UpdateReturnToolsTests</c> /
        /// <c>FieldWriteToolsTests</c>. Add new fields only if both tools
        /// should surface them.
        /// </summary>
        public static Task<string> Run(
            LacerteSessionManager session,
            int table,
            string clientNumber,
            string field,
            object? value,
            // P16-054/P16-080 — canonical C# casing matches the wire form.
            int? subClientId,
            string? stateAbbrev,
            bool dryRun,
            string? idempotencyKey,
            CancellationToken cancellationToken = default,
            // R7-19 — forward the calling TOOL's name to WrapToolHandler so
            // lacerte_request_stats reports LacerteFieldWrite / LacerteUpdateReturn
            // separately instead of merging both under "Run".
            [CallerMemberName] string opName = "")
        {
            return WrapToolHandler.Run(async () =>
            {
                // Pin the write and its read-back to one context so a
                // lacerte_set_context landing in between can't split them.
                var ctx = session.Context;
                var status = await session.WriteField(
                    table, clientNumber, field, value,
                    subClientId, stateAbbrev, dryRun, idempotencyKey, cancellationToken,
                    expectedContext: ctx);

                var verification = dryRun
                    ? null
                    : await VerifyOrThrow(session, "WriteField", table, clientNumber, field, value,
                        subClientId, stateAbbrev, cancellationToken, idempotencyKey, ctx).ConfigureAwait(false);

                var info = StatusCodes.GetStatusInfo(status);
                // Round 6 — the field's Lacerte screen and label (writes reach
                // only fields that have one), so the operator can look at it.
                var label = ctx == null ? null : FieldLabels.Find(ctx.Module, table, field, ctx.Year);
                return (object)new
                {
                    statusCode = status,
                    statusName = info.Name,
                    table,
                    clientNumber,
                    field,
                    dryRun,
                    // true = read back from Lacerte and matched; null = dry run,
                    // or the row couldn't be identified (see verificationNote).
                    verified = verification?.Verified,
                    verificationNote = verification?.Note,
                    lacerteField = label?.ToWire(),
                };
            }, opName);
        }
    }
}
