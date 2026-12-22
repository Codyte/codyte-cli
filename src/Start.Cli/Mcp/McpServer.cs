using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Start.Cli.Kit;
using Start.Cli.Mcp;

namespace Start.Cli
{
    internal static class McpServer
    {
        private const string DefaultProtocolVersion = "2024-11-05";
        internal static string ClientHostKind { get; set; }

        internal sealed class CliLaunchSpec
        {
            public string FileName { get; set; }
            public string[] PrefixArgs { get; set; } = Array.Empty<string>();
            public bool IsDirectExe { get; set; }
            public string InstallDir { get; set; }
        }

        public static async Task<int> RunStdioAsync(HubEnvironment env, TextReader input, TextWriter output, CancellationToken cancellationToken = default)
        {
            if (env == null) env = HubEnvironment.CreateDefault();
            var writeLock = new object();

            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await input.ReadLineAsync().ConfigureAwait(false);
                if (line == null)
                    break;

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                var responseJson = await HandleLineAsync(env, line).ConfigureAwait(false);
                if (responseJson != null)
                {
                    lock (writeLock)
                    {
                        output.WriteLine(responseJson);
                        output.Flush();
                    }
                }
            }

            return 0;
        }

        internal static async Task<string> HandleLineAsync(HubEnvironment env, string line)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(line);
            }
            catch (JsonException ex)
            {
                return McpCatalog.SerializeRpcError(null, -32700, "Parse error: " + ex.Message);
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return McpCatalog.SerializeRpcError(null, -32600, "Invalid Request: expected JSON object.");

                var hasId = root.TryGetProperty("id", out var idProp) && idProp.ValueKind != JsonValueKind.Undefined;
                JsonElement? idClone = hasId ? idProp.Clone() : (JsonElement?)null;

                if (!root.TryGetProperty("method", out var methodProp) || methodProp.ValueKind != JsonValueKind.String)
                {
                    return hasId ? McpCatalog.SerializeRpcError(idClone, -32600, "Invalid Request: missing string method.") : null;
                }

                var method = methodProp.GetString() ?? string.Empty;
                if (!hasId) return null;

                root.TryGetProperty("params", out var paramsProp);

                try
                {
                    switch (method)
                    {
                        case "initialize":
                            return McpCatalog.SerializeRpcResult(idClone, HandleInitialize(paramsProp));

                        case "notifications/initialized":
                            return null;

                        case "ping":
                            return McpCatalog.SerializeRpcResult(idClone, new { });

                        case "tools/list":
                            return McpCatalog.SerializeRpcResult(idClone, McpCatalog.BuildToolsList());

                        case "tools/call":
                            return await HandleToolsCallAsync(env, idClone, paramsProp).ConfigureAwait(false);

                        case "resources/list":
                            return McpCatalog.SerializeRpcResult(idClone, McpResources.BuildResourcesList(env));

                        case "resources/templates/list":
                            return McpCatalog.SerializeRpcResult(idClone, McpResources.BuildResourceTemplatesList());

                        case "resources/read":
                            return await McpResources.HandleReadAsync(env, idClone, paramsProp).ConfigureAwait(false);

                        default:
                            return McpCatalog.SerializeRpcError(idClone, -32601, "Method not found: " + method);
                    }
                }
                catch (Exception ex)
                {
                    return McpCatalog.SerializeRpcError(idClone, -32603, "Internal error: " + ex.Message);
                }
            }
        }

        private static object HandleInitialize(JsonElement paramsProp)
        {
            var protocol = DefaultProtocolVersion;
            string clientName = null;
            if (paramsProp.ValueKind == JsonValueKind.Object)
            {
                if (paramsProp.TryGetProperty("protocolVersion", out var pv) &&
                    pv.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(pv.GetString()))
                {
                    protocol = pv.GetString().Trim();
                }

                if (paramsProp.TryGetProperty("clientInfo", out var ci) &&
                    ci.ValueKind == JsonValueKind.Object &&
                    ci.TryGetProperty("name", out var cn) &&
                    cn.ValueKind == JsonValueKind.String)
                {
                    clientName = cn.GetString();
                }
            }

            ClientHostKind = McpCatalog.ClassifyClientName(clientName);

            return new
            {
                protocolVersion = protocol,
                capabilities = new
                {
                    tools = new { listChanged = false },
                    resources = new { subscribe = false, listChanged = false }
                },
                serverInfo = new
                {
                    name = "codyte",
                    version = Catalog.HubVersion
                }
            };
        }

        private static async Task<string> HandleToolsCallAsync(HubEnvironment env, JsonElement? idClone, JsonElement paramsProp)
        {
            if (paramsProp.ValueKind != JsonValueKind.Object)
                return McpCatalog.SerializeRpcError(idClone, -32602, "Invalid params: expected object.");

            if (!paramsProp.TryGetProperty("name", out var nameProp) || nameProp.ValueKind != JsonValueKind.String)
                return McpCatalog.SerializeRpcError(idClone, -32602, "Invalid params: missing tool name.");

            var toolName = nameProp.GetString();
            JsonElement argsProp = default;
            var hasArgs = paramsProp.TryGetProperty("arguments", out argsProp) && argsProp.ValueKind == JsonValueKind.Object;
            if (!hasArgs) argsProp = default;

            switch (toolName)
            {
                case "cli_detect":
                {
                    var res = HubCommands.Detect(env);
                    var json = res.RawOutput ?? HubCommands.Serialize(res.Payload);
                    var bounded = McpCatalog.EnforceMcpOutputGuard(env, json, "mcp-detect");
                    return McpCatalog.SerializeToolResult(idClone, bounded, res.ExitCode != 0);
                }

                case "cli_run":
                {
                    var (text, isError) = await McpTransport.CallCliRunAsync(env, argsProp).ConfigureAwait(false);
                    return McpCatalog.SerializeToolResult(idClone, text, isError);
                }

                case "cli_batch":
                {
                    var (text, isError) = await McpBatchRouter.CallCliBatchAsync(env, argsProp).ConfigureAwait(false);
                    return McpCatalog.SerializeToolResult(idClone, text, isError);
                }

                case "cli_daemon":
                {
                    var (text, isError) = await McpDaemonPool.CallCliDaemonAsync(env, argsProp).ConfigureAwait(false);
                    return McpCatalog.SerializeToolResult(idClone, text, isError);
                }

                default:
                    return McpCatalog.SerializeRpcError(idClone, -32602, "Unknown tool: " + toolName);
            }
        }

        internal static int? ResolveWorkerMajor(HubEnvironment env, string canonicalCli)
            => McpTransport.ResolveWorkerMajor(env, canonicalCli);

        internal static CliLaunchSpec ResolveDirectExeLaunch(HubEnvironment env, ProductSpec p)
            => McpTransport.ResolveDirectExeLaunch(env, p);

        internal static CliLaunchSpec ResolvePs1ShimLaunch(HubEnvironment env, ProductSpec p)
            => McpTransport.ResolvePs1ShimLaunch(env, p);

        internal static CliLaunchSpec ResolveCliLaunch(HubEnvironment env, ProductSpec p)
            => McpTransport.ResolveCliLaunch(env, p);

        internal static int[] Waterfill(int[] needs, int budget)
            => McpBatchRouter.Waterfill(needs, budget);
    }
}
