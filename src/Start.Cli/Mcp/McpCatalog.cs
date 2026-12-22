using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Start.Cli.Kit;

namespace Start.Cli.Mcp
{
    internal sealed class BatchCallSpec
    {
        public int Index { get; set; }
        public string CliRaw { get; set; }
        public string CanonicalCli { get; set; }
        public ProductSpec Product { get; set; }
        public string[] Args { get; set; }
        public string Cwd { get; set; }
    }

    internal sealed class RawCallResult
    {
        public int Index { get; set; }
        public string Cli { get; set; }
        public bool Ok { get; set; }
        public int ExitCode { get; set; }
        public string Transport { get; set; }
        public long DurationMs { get; set; }
        public int? DaemonPid { get; set; }
        public string RequestId { get; set; }
        public string OpStatus { get; set; }
        public bool TimedOut { get; set; }
        public long? ConnectMs { get; set; }
        public long? QueueMs { get; set; }
        public long? ExecMs { get; set; }
        public int? WorkerMajor { get; set; }
        public int? PortalPid { get; set; }
        public bool? RuntimeCompatible { get; set; }
        public string FallbackReason { get; set; }
        public string ErrorCode { get; set; }
        public string ProfilePath { get; set; }
        public object AppliedProfile { get; set; }
        public object EffectiveTarget { get; set; }
        public string StdOut { get; set; } = string.Empty;
        public string StdErr { get; set; } = string.Empty;
    }

    internal sealed class HubRequestRecord
    {
        public string RequestId { get; set; }
        public string Cli { get; set; }
        public string PipeName { get; set; }
        public string OpStatus { get; set; }
        public long DispatchedStamp { get; set; }
        public long FinishedStamp { get; set; }
        public int? DaemonPid { get; set; }
        public long QueueMs { get; set; } = -1;
        public long ExecMs { get; set; } = -1;
        public bool? Ok { get; set; }
        public int? ExitCode { get; set; }
        public int? WorkerMajor { get; set; }
        public int? PortalPid { get; set; }
        public string Stdout { get; set; } = string.Empty;
        public string Stderr { get; set; } = string.Empty;
    }

    internal sealed class TruncatedItemView
    {
        public string Text { get; set; }
        public int ShownBytes { get; set; }
        public int TotalBytes { get; set; }
        public bool Truncated { get; set; }
        public string FullOutputPath { get; set; }
        public string BudgetNote { get; set; }
    }

    internal static class McpCatalog
    {
        public const int DefaultAntigravityBatchMaxBytes = 9000;

        public static string ClassifyClientName(string clientName)
        {
            if (string.IsNullOrWhiteSpace(clientName)) return null;
            var n = clientName.Trim().ToLowerInvariant();
            if (n.Contains("antigravity")) return "antigravity";
            if (n.Contains("claude")) return "claude";
            if (n.Contains("codex") || n.Contains("cursor") || n.Contains("windsurf") ||
                n.Contains("opencode") || n.Contains("aider"))
                return "agent";
            return null;
        }

        public static int ResolveMcpHostMaxBytes(HubEnvironment env, int antigravityBudget = DefaultAntigravityBatchMaxBytes)
        {
            var get = env?.GetEnv ?? Environment.GetEnvironmentVariable;
            int parsed;

            var prodRaw = get("START_CLI_OUTPUT_LIMIT");
            if (!string.IsNullOrWhiteSpace(prodRaw) &&
                int.TryParse(prodRaw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) &&
                parsed > 0)
                return parsed;

            var ocRaw = get("OC_BUDGET");
            if (!string.IsNullOrWhiteSpace(ocRaw) &&
                int.TryParse(ocRaw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) &&
                parsed > 0)
                return parsed;

            var envHost = CliOutputGuard.DetectHostKind(get);
            if (envHost == "antigravity") return antigravityBudget;
            if (envHost == "claude" || envHost == "agent") return CliOutputGuard.ClaudeAgentMaxBytes;

            // Antigravity spawns MCP servers without ANTIGRAVITY_* env vars, but often sets CHROME_DEVTOOLS_MCP_JS under ...\Antigravity\...
            var devtoolsJs = get("CHROME_DEVTOOLS_MCP_JS");
            if (!string.IsNullOrWhiteSpace(devtoolsJs) &&
                devtoolsJs.IndexOf("antigravity", StringComparison.OrdinalIgnoreCase) >= 0)
                return antigravityBudget;

            var clientHost = McpServer.ClientHostKind;
            if (clientHost == "antigravity") return antigravityBudget;
            if (clientHost == "claude" || clientHost == "agent") return CliOutputGuard.ClaudeAgentMaxBytes;

            // MCP servers are always invoked by AI hosts, never human terminals; fail safe to Antigravity cap instead of 100 KB.
            return antigravityBudget;
        }

        public static string EnforceMcpOutputGuard(HubEnvironment env, string jsonOrText, string verbName)
        {
            var budget = ResolveMcpHostMaxBytes(env, CliOutputGuard.AntigravityMaxBytes);
            return CliOutputGuard.Enforce(jsonOrText, env.ScratchDir, verbName, budget);
        }

        public static string SupportedDaemonCliIds()
        {
            return string.Join(", ", Catalog.Products.Select(p => p.Id));
        }

        public static string SupportedRunCliIds()
        {
            return string.Join(", ", Catalog.Products.Select(p => p.Id).Concat(new[] { "codyte" }));
        }

        public static object BuildToolsList()
        {
            var daemonIds = SupportedDaemonCliIds();
            var runIds = SupportedRunCliIds();

            var tools = new object[]
            {
                new
                {
                    name = "cli_run",
                    description = "Run a START engineering CLI (" + runIds + "). Uses warm Named Pipe daemon (~1-10ms) when available, else spawns native binary directly with host-aware stdout guard.",
                    inputSchema = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["cli"] = new { type = "string", description = "CLI id or command: " + runIds + "." },
                            ["args"] = new { type = "array", items = new { type = "string" }, description = "Arguments passed to the CLI." },
                            ["cwd"] = new { type = "string", description = "Optional working directory." },
                            ["autoDaemon"] = new { type = "boolean", description = "Start daemon automatically if not running before executing (default false)." },
                            ["timeoutMs"] = new { type = "integer", description = "Overall execution timeout in milliseconds (default 30000)." },
                            ["connectTimeoutMs"] = new { type = "integer", description = "Optional daemon pipe connect timeout in milliseconds (default min(timeoutMs, 1500))." },
                            ["queueTimeoutMs"] = new { type = "integer", description = "Optional daemon queue wait timeout in milliseconds." },
                            ["execTimeoutMs"] = new { type = "integer", description = "Optional daemon execution deadline in milliseconds (defaults to timeoutMs)." }
                        },
                        required = new[] { "cli" }
                    }
                },
                new
                {
                    name = "cli_batch",
                    description = "Execute multiple START CLI calls (" + runIds + ") in 1 MCP round-trip (parallel across distinct CLIs, serialized per-CLI for Ring-1 COM/Openness safety) with proportional byte budget and scratch spill.",
                    inputSchema = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["calls"] = new
                            {
                                type = "array",
                                description = "Ordered list of CLI calls to execute.",
                                items = new
                                {
                                    type = "object",
                                    properties = new Dictionary<string, object>
                                    {
                                        ["cli"] = new { type = "string", description = "CLI id or command: " + runIds + "." },
                                        ["args"] = new { type = "array", items = new { type = "string" } },
                                        ["cwd"] = new { type = "string" }
                                    },
                                    required = new[] { "cli" }
                                }
                            },
                            ["parallel"] = new { type = "boolean", description = "Run distinct CLIs concurrently while serializing calls to the same CLI (default true)." },
                            ["autoDaemon"] = new { type = "boolean", description = "Auto-start daemon before executing a CLI in the batch (default true when a CLI appears 2+ times in the batch; set false to disable)." },
                            ["maxBytes"] = new { type = "integer", description = "Total UTF-8 byte budget for the batch response (defaults to host cap: 9000 in Antigravity/unknown MCP hosts, 25000 in Claude/Codex/Cursor)." }
                        },
                        required = new[] { "calls" }
                    }
                },
                new
                {
                    name = "cli_daemon",
                    description = "Check status, start, or stop a persistent START CLI Named Pipe daemon (" + daemonIds + ").",
                    inputSchema = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["cli"] = new { type = "string", description = "CLI id or command: " + daemonIds + "." },
                            ["action"] = new { type = "string", @enum = new[] { "status", "start", "stop" }, description = "Daemon lifecycle action." },
                            ["requestId"] = new { type = "string", description = "Optional requestId for action='status' to query an in-flight or completed daemon operation." }
                        },
                        required = new[] { "cli", "action" }
                    }
                },
                new
                {
                    name = "cli_detect",
                    description = "Detect installed engineering suites, START CLIs, licenses, companion skills, and AI agent hosts in-process (< 5 ms).",
                    inputSchema = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>(),
                        required = Array.Empty<string>()
                    }
                }
            };

            return new { tools };
        }

        public static bool TryResolveCliTarget(string cliRaw, out string canonical, out ProductSpec product)
        {
            canonical = null;
            product = null;
            if (string.IsNullOrWhiteSpace(cliRaw)) return false;

            var trimmed = cliRaw.Trim().ToLowerInvariant();
            if (trimmed == "codyte" || trimmed == "hub")
            {
                canonical = "codyte";
                return true;
            }

            product = Catalog.FindProduct(trimmed);
            if (product == null) return false;

            canonical = product.Command;
            return true;
        }

        public static bool TryParseJsonElement(string raw, out JsonElement parsed)
        {
            parsed = default;
            var trimmed = (raw ?? string.Empty).Trim();
            if ((trimmed.StartsWith("{") && trimmed.EndsWith("}")) || (trimmed.StartsWith("[") && trimmed.EndsWith("]")))
            {
                try
                {
                    using (var d = JsonDocument.Parse(trimmed))
                    {
                        parsed = d.RootElement.Clone();
                        return true;
                    }
                }
                catch { }
            }
            return false;
        }

        public static string GetJsonString(JsonElement obj, string prop)
        {
            if (obj.ValueKind != JsonValueKind.Object) return null;
            if (!obj.TryGetProperty(prop, out var val)) return null;
            return val.ValueKind == JsonValueKind.String ? val.GetString() : null;
        }

        public static bool GetJsonBool(JsonElement obj, string prop, bool defaultVal)
        {
            return GetJsonNullableBool(obj, prop) ?? defaultVal;
        }

        public static bool? GetJsonNullableBool(JsonElement obj, string prop)
        {
            if (obj.ValueKind != JsonValueKind.Object) return null;
            if (!obj.TryGetProperty(prop, out var val)) return null;
            if (val.ValueKind == JsonValueKind.True) return true;
            if (val.ValueKind == JsonValueKind.False) return false;
            return null;
        }

        public static int GetJsonInt(JsonElement obj, string prop, int defaultVal)
        {
            if (obj.ValueKind != JsonValueKind.Object) return defaultVal;
            if (!obj.TryGetProperty(prop, out var val)) return defaultVal;
            if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var num)) return num;
            return defaultVal;
        }

        public static string[] GetJsonStringArray(JsonElement obj, string prop)
        {
            if (obj.ValueKind != JsonValueKind.Object) return Array.Empty<string>();
            if (!obj.TryGetProperty(prop, out var val) || val.ValueKind != JsonValueKind.Array)
                return Array.Empty<string>();

            var list = new List<string>();
            foreach (var item in val.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                    list.Add(item.GetString() ?? string.Empty);
                else if (item.ValueKind != JsonValueKind.Null && item.ValueKind != JsonValueKind.Undefined)
                    list.Add(item.ToString());
            }
            return list.ToArray();
        }

        public static string SerializeRpcResult(JsonElement? id, object result)
        {
            return HubCommands.Serialize(new
            {
                jsonrpc = "2.0",
                id,
                result
            });
        }

        public static string SerializeToolResult(JsonElement? id, string text, bool isError)
        {
            return SerializeRpcResult(id, new
            {
                content = new object[]
                {
                    new { type = "text", text = text ?? string.Empty }
                },
                isError
            });
        }

        public static string SerializeRpcError(JsonElement? id, int code, string message)
        {
            return HubCommands.Serialize(new
            {
                jsonrpc = "2.0",
                id,
                error = new { code, message }
            });
        }
    }
}
