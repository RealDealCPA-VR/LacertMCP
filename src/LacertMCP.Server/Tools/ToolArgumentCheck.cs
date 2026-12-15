using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LacertMCP.Server.Errors;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace LacertMCP.Server.Tools
{
    /// <summary>
    /// Round 11 — a write tool refuses an argument it doesn't take. On the PC a
    /// <c>lacerte_detail_write</c> sent with a misspelled <c>"trueRun": true</c> and
    /// no <c>dryRun</c> was bound without it, so it ran as a real write (and the
    /// idempotency fingerprint never saw the unknown name). The MCP SDK binds
    /// arguments by name and drops the rest; this call-tool filter compares the
    /// names against the tool's published input schema first. Read tools are
    /// unchanged.
    /// </summary>
    public static class ToolArgumentCheck
    {
        /// <summary>
        /// Tools that change something: Lacerte data, the session's read-only
        /// switch, or a proposal. Any tool whose schema has <c>dryRun</c> or
        /// <c>idempotencyKey</c> counts too, so a new write tool is covered.
        /// </summary>
        public static readonly IReadOnlyCollection<string> WriteTools = new HashSet<string>(StringComparer.Ordinal)
        {
            "lacerte_client_create",
            "lacerte_client_create_bulk",
            "lacerte_detail_write",
            "lacerte_detail_write_bulk",
            "lacerte_field_write",
            "lacerte_field_write_bulk",
            "lacerte_update_return",
            "lacerte_set_context",
            "lacerte_proposal_create",
            "lacerte_proposal_add_lines",
            "lacerte_proposal_update_line",
            "lacerte_proposal_remove_line",
            "lacerte_proposal_add_manual_items",
            "lacerte_proposal_add_questions",
            "lacerte_proposal_submit",
            "lacerte_proposal_commit",
        };

        /// <summary>Registers the filter (stdio and HTTP: Program.cs, and the tests' in-process server).</summary>
        public static IMcpServerBuilder AddTo(IMcpServerBuilder mcp)
            => mcp.WithRequestFilters(f => f.AddCallToolFilter(Filter));

        /// <summary>The call-tool filter: refuses before the tool runs, otherwise passes the call on.</summary>
        public static McpRequestHandler<CallToolRequestParams, CallToolResult> Filter(McpRequestHandler<CallToolRequestParams, CallToolResult> next)
            => async (ctx, ct) =>
            {
                var name = ctx.Params?.Name;
                if (!string.IsNullOrEmpty(name))
                {
                    var tool = ctx.MatchedPrimitive as McpServerTool;
                    if (tool == null && ctx.Server?.ServerOptions?.ToolCollection is { } tools)
                    {
                        tools.TryGetPrimitive(name!, out tool);
                    }
                    if (tool != null)
                    {
                        var refusal = await RefusalFor(name!, tool.ProtocolTool.InputSchema, ctx.Params!.Arguments?.Keys).ConfigureAwait(false);
                        if (refusal == null && ctx.Params.Arguments is { Count: > 0 } args)
                        {
                            // Round 17 — argument types, for every tool (the SDK's own binding
                            // error names nothing).
                            var check = CheckTypes(tool.ProtocolTool.InputSchema, args);
                            if (check.Wrong.Count > 0)
                            {
                                refusal = await TypeRefusal(name!, check.Wrong).ConfigureAwait(false);
                            }
                            else if (check.Coerced != null)
                            {
                                foreach (var kv in check.Coerced) args[kv.Key] = kv.Value;
                            }
                        }
                        if (refusal != null)
                        {
                            return new CallToolResult { Content = new List<ContentBlock> { new TextContentBlock { Text = refusal } } };
                        }
                    }
                }
                return await next(ctx, ct).ConfigureAwait(false);
            };

        /// <summary>True for a tool in <see cref="WriteTools"/> or whose schema takes dryRun / idempotencyKey.</summary>
        public static bool IsWriteTool(string name, JsonElement inputSchema)
            => WriteTools.Contains(name) || AllowedArguments(inputSchema).Any(a => a == "dryRun" || a == "idempotencyKey");

        /// <summary>The argument names the tool's input schema lists.</summary>
        public static IReadOnlyList<string> AllowedArguments(JsonElement inputSchema)
        {
            if (inputSchema.ValueKind != JsonValueKind.Object || !inputSchema.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object)
            {
                return Array.Empty<string>();
            }
            return props.EnumerateObject().Select(p => p.Name).ToList();
        }

        /// <summary>
        /// The tool's error envelope (9017 InvalidArgument, nothing run or written)
        /// when <paramref name="name"/> is a write tool and an argument isn't in its
        /// schema; null otherwise.
        /// </summary>
        public static async Task<string?> RefusalFor(string name, JsonElement inputSchema, IEnumerable<string>? argumentNames)
        {
            if (argumentNames == null || !IsWriteTool(name, inputSchema)) return null;
            var allowed = AllowedArguments(inputSchema);
            if (allowed.Count == 0) return null; // no schema to check against
            var unknown = argumentNames.Where(a => !allowed.Contains(a, StringComparer.Ordinal)).ToList();
            if (unknown.Count == 0) return null;

            var hints = unknown.Select(u => (u, Closest(u, allowed))).Where(h => h.Item2 != null)
                .Select(h => "'" + h.u + "' (did you mean '" + h.Item2 + "'?)").ToList();
            var reason = name + " does not take " + (unknown.Count == 1 ? "the argument " : "the arguments ")
                + string.Join(", ", unknown.Select(u => "'" + u + "'")) + ". Nothing was run or written: a write tool refuses a name it doesn't know, "
                + "because a misspelled switch such as dryRun would otherwise be dropped and the call run as a real write."
                + (hints.Count > 0 ? " " + string.Join("; ", hints) + "." : string.Empty)
                + " Send the call again with only the arguments listed in allowedArguments.";
            var context = new Dictionary<string, object?>
            {
                ["tool"] = name,
                ["unknownArguments"] = unknown,
                ["allowedArguments"] = allowed,
                ["reason"] = reason,
            };
            return await WrapToolHandler.Run(
                () => Task.FromException<object>(new LacerteSDKError(SyntheticStatusCodes.InvalidArgument, context)),
                name).ConfigureAwait(false);
        }

        // ---- round 17: argument types ---------------------------------------------------------
        //
        // Run 21: lacerte_detail_write with series / code / prefix / suffix as JSON numbers
        // answered only "An error occurred invoking 'lacerte_detail_write'" (isError, no
        // status code): the SDK could not bind a number to a string parameter. A whole number
        // sent for a string argument is taken as its digits (11 -> "11"), and a numeric string
        // for a number or integer argument as that number. Any other type that doesn't match
        // the tool's schema is refused with 9017, naming the argument and both types.

        /// <summary>An argument whose JSON type doesn't match the tool's schema.</summary>
        public sealed class WrongType
        {
            public WrongType(string argument, string expected, string got)
            {
                Argument = argument;
                Expected = expected;
                Got = got;
            }

            public string Argument { get; }
            public string Expected { get; }
            public string Got { get; }
        }

        /// <summary>The schema's <c>type</c> for an argument ("string", ["integer","null"] …); empty when it has none.</summary>
        internal static IReadOnlyList<string> SchemaTypes(JsonElement propertySchema)
        {
            if (propertySchema.ValueKind != JsonValueKind.Object || !propertySchema.TryGetProperty("type", out var t)) return Array.Empty<string>();
            if (t.ValueKind == JsonValueKind.String) return new[] { t.GetString()! };
            if (t.ValueKind == JsonValueKind.Array) return t.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
            return Array.Empty<string>();
        }

        private static readonly System.Text.RegularExpressions.Regex WholeNumber = new System.Text.RegularExpressions.Regex(@"^-?\d+$");
        private static readonly System.Text.RegularExpressions.Regex DecimalNumber = new System.Text.RegularExpressions.Regex(@"^-?\d+(\.\d+)?$");

        /// <summary>The JSON type of a value as a schema names it ("integer" for a whole number).</summary>
        internal static string TypeOf(JsonElement value)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.String: return "string";
                case JsonValueKind.Number: return WholeNumber.IsMatch(value.GetRawText()) ? "integer" : "number";
                case JsonValueKind.True:
                case JsonValueKind.False: return "boolean";
                case JsonValueKind.Null: return "null";
                case JsonValueKind.Array: return "array";
                case JsonValueKind.Object: return "object";
                default: return "undefined";
            }
        }

        private static bool Fits(string got, IReadOnlyList<string> types)
            => types.Contains(got) || (got == "integer" && types.Contains("number"));

        /// <summary>
        /// Compares each argument with the tool's schema: the values to put in its place
        /// (null when none), and the arguments refused.
        /// </summary>
        public static (IReadOnlyDictionary<string, JsonElement>? Coerced, IReadOnlyList<WrongType> Wrong) CheckTypes(
            JsonElement inputSchema, IEnumerable<KeyValuePair<string, JsonElement>> arguments)
        {
            var wrong = new List<WrongType>();
            Dictionary<string, JsonElement>? coerced = null;
            if (arguments == null
                || inputSchema.ValueKind != JsonValueKind.Object
                || !inputSchema.TryGetProperty("properties", out var props)
                || props.ValueKind != JsonValueKind.Object)
            {
                return (null, wrong);
            }
            foreach (var kv in arguments)
            {
                if (!props.TryGetProperty(kv.Key, out var prop)) continue; // unknown names: the name check's business
                var types = SchemaTypes(prop);
                if (types.Count == 0) continue;
                var got = TypeOf(kv.Value);
                if (Fits(got, types)) continue;
                JsonElement? replacement = null;
                if (got == "integer" && types.Contains("string"))
                {
                    replacement = JsonSerializer.SerializeToElement(kv.Value.GetRawText());
                }
                else if (got == "string" && types.Contains("integer") && WholeNumber.IsMatch(kv.Value.GetString()!))
                {
                    replacement = JsonDocument.Parse(kv.Value.GetString()!).RootElement.Clone();
                }
                else if (got == "string" && types.Contains("number") && DecimalNumber.IsMatch(kv.Value.GetString()!))
                {
                    replacement = JsonDocument.Parse(kv.Value.GetString()!).RootElement.Clone();
                }
                if (replacement != null)
                {
                    (coerced ??= new Dictionary<string, JsonElement>(StringComparer.Ordinal))[kv.Key] = replacement.Value;
                    continue;
                }
                wrong.Add(new WrongType(kv.Key, string.Join(" or ", types), got));
            }
            return (coerced, wrong);
        }

        /// <summary>The tool's error envelope (9017 InvalidArgument, nothing run or written) naming each argument of the wrong type.</summary>
        public static Task<string> TypeRefusal(string name, IReadOnlyList<WrongType> wrong)
        {
            var parts = wrong.Select(w => "'" + w.Argument + "' must be " + Article(w.Expected) + " (got " + Article(w.Got) + ")").ToList();
            var reason = name + ": " + string.Join("; ", parts) + ". Nothing was run or written. "
                + "Send the call again with each argument as the type the tool's schema lists (a whole number is also accepted where text is expected, as its digits).";
            var context = new Dictionary<string, object?>
            {
                ["tool"] = name,
                ["wrongTypes"] = wrong.Select(w => new Dictionary<string, object?>
                {
                    ["argument"] = w.Argument,
                    ["expected"] = w.Expected,
                    ["got"] = w.Got,
                }).ToList(),
                ["reason"] = reason,
            };
            return WrapToolHandler.Run(
                () => Task.FromException<object>(new LacerteSDKError(SyntheticStatusCodes.InvalidArgument, context)),
                name);
        }

        private static string Article(string type)
        {
            var first = type.Split(' ')[0];
            var a = first.Length > 0 && "aeiou".IndexOf(first[0]) >= 0 ? "an " : "a ";
            return type == "null" ? "null" : a + type;
        }

        /// <summary>The allowed name closest to <paramref name="unknown"/> (same letters ignoring case, or within 3 edits), or null.</summary>
        internal static string? Closest(string unknown, IReadOnlyList<string> allowed)
        {
            string? best = null;
            int bestDistance = int.MaxValue;
            foreach (var a in allowed)
            {
                int d = string.Equals(a, unknown, StringComparison.OrdinalIgnoreCase) ? 0 : Distance(unknown.ToLowerInvariant(), a.ToLowerInvariant());
                if (d < bestDistance)
                {
                    best = a;
                    bestDistance = d;
                }
            }
            return bestDistance <= Math.Min(3, Math.Max(1, unknown.Length / 2)) ? best : null;
        }

        private static int Distance(string s, string t)
        {
            var prev = new int[t.Length + 1];
            var cur = new int[t.Length + 1];
            for (int j = 0; j <= t.Length; j++) prev[j] = j;
            for (int i = 1; i <= s.Length; i++)
            {
                cur[0] = i;
                for (int j = 1; j <= t.Length; j++)
                {
                    int cost = s[i - 1] == t[j - 1] ? 0 : 1;
                    cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
                }
                var tmp = prev;
                prev = cur;
                cur = tmp;
            }
            return prev[t.Length];
        }
    }
}
