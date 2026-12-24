using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Start.Cli.Commands
{
    internal sealed class MenuOption
    {
        public string Id { get; set; }
        public string Label { get; set; }
        public string Detail { get; set; }
    }

    internal static class MenuCommand
    {
        private static readonly string[] InstallDisplayOrder = new[]
        {
            "tia", "solid", "cad", "revit", "codesys", "elipse", "eplan", "ignition", "twincat", "proj"
        };

        internal static IReadOnlyList<MenuOption> BuildRootMenu()
        {
            return new[]
            {
                new MenuOption { Id = "detect",    Label = "Detectar suítes e CLIs instalados", Detail = "codyte detect" },
                new MenuOption { Id = "install",   Label = "Instalar CLIs", Detail = "submenu (10 CLIs + Instalar todos)" },
                new MenuOption { Id = "update",    Label = "Atualizar todos os CLIs", Detail = "codyte update --all --apply" },
                new MenuOption { Id = "uninstall", Label = "Desinstalar CLI", Detail = "submenu (CLIs instalados)" },
                new MenuOption { Id = "skills",    Label = "Skills de IA (onecall / navindex / handoff)", Detail = "submenu (instalar / sincronizar / status)" },
                new MenuOption { Id = "doctor",     Label = "Diagnóstico & Licenças", Detail = "codyte doctor" },
                new MenuOption { Id = "doctor-fix", Label = "Reparar ambiente (doctor --fix: PATH + shims)", Detail = "codyte doctor --fix" },
                new MenuOption { Id = "exit",       Label = "Sair", Detail = "Esc" }
            };
        }

        internal static IReadOnlyList<MenuOption> BuildInstallMenu(HubEnvironment env)
        {
            var items = new List<MenuOption>();
            foreach (var id in InstallDisplayOrder)
            {
                var p = Catalog.FindProduct(id);
                if (p == null) continue;
                var installed = IsProductInstalled(env, p);
                var badge = installed ? "[instalado]" : "[disponível]";
                items.Add(new MenuOption
                {
                    Id = p.Id,
                    Label = string.Format("{0,-15} {1}", p.Name, badge),
                    Detail = p.Id
                });
            }
            items.Add(new MenuOption { Id = "all", Label = "Instalar todos", Detail = "codyte install all --apply" });
            items.Add(new MenuOption { Id = "back", Label = "Voltar", Detail = "0 / Esc" });
            return items;
        }

        internal static IReadOnlyList<MenuOption> BuildUninstallMenu(HubEnvironment env)
        {
            var items = new List<MenuOption>();
            foreach (var id in InstallDisplayOrder)
            {
                var p = Catalog.FindProduct(id);
                if (p == null) continue;
                if (!IsProductInstalled(env, p)) continue;
                items.Add(new MenuOption
                {
                    Id = p.Id,
                    Label = string.Format("{0} ({1})", p.Name, p.Id),
                    Detail = env.ResolveProductInstallDir(p)
                });
            }
            items.Add(new MenuOption { Id = "back", Label = "Voltar", Detail = "0 / Esc" });
            return items;
        }

        internal static IReadOnlyList<MenuOption> BuildSkillsMenu()
        {
            return new[]
            {
                new MenuOption { Id = "install", Label = "Instalar skills", Detail = "codyte skills install --apply" },
                new MenuOption { Id = "sync",    Label = "Sincronizar skills", Detail = "codyte skills sync --apply" },
                new MenuOption { Id = "info",    Label = "Ver status", Detail = "codyte skills info" },
                new MenuOption { Id = "back",    Label = "Voltar", Detail = "0 / Esc" }
            };
        }

        internal static bool IsProductInstalled(HubEnvironment env, ProductSpec p)
        {
            var installDir = env.ResolveProductInstallDir(p);
            var binCmd = HubCommands.FindInstalledCommand(env, p, installDir);
            return Directory.Exists(installDir) && !string.IsNullOrEmpty(binCmd);
        }

        public static async Task<CommandOutput> MenuAsync(
            HubEnvironment env,
            string[] args,
            Func<bool> isInteractive = null)
        {
            var interactiveCheck = isInteractive ?? (() => !Console.IsInputRedirected && !Console.IsOutputRedirected);
            if (HubCommands.HasFlag(args, "--json") || !interactiveCheck())
            {
                return new CommandOutput
                {
                    ExitCode = 2,
                    Payload = new
                    {
                        ok = false,
                        verb = "menu",
                        error = "interactive_tty_required",
                        next = new[] { "codyte help", "codyte detect", "codyte doctor" }
                    }
                };
            }

            await RunInteractiveLoopAsync(env).ConfigureAwait(false);
            return new CommandOutput
            {
                ExitCode = 0,
                SuppressOutput = true,
                Payload = new { ok = true, verb = "menu", action = "exited" }
            };
        }

        private static async Task RunInteractiveLoopAsync(HubEnvironment env)
        {
            var rootItems = BuildRootMenu();
            var selected = 0;

            while (true)
            {
                var choice = PromptMenu("Início", rootItems, ref selected, allowEscAsBack: true);
                if (choice == null || choice.Id == "exit")
                    return;

                switch (choice.Id)
                {
                    case "detect":
                        PrintActionHeader("Detectar suítes e CLIs instalados");
                        var detectRes = HubCommands.Detect(env);
                        RenderDetectSummary(detectRes);
                        WaitAnyKey();
                        break;

                    case "install":
                        await RunInstallSubmenuAsync(env).ConfigureAwait(false);
                        break;

                    case "update":
                        PrintActionHeader("Atualizar todos os CLIs");
                        Console.WriteLine("Executando: codyte update --all --apply ...");
                        var updateRes = await HubCommands.UpdateAsync(env, new[] { "--all", "--apply" }).ConfigureAwait(false);
                        RenderGenericSummary("update", updateRes);
                        WaitAnyKey();
                        break;

                    case "uninstall":
                        RunUninstallSubmenu(env);
                        break;

                    case "skills":
                        await RunSkillsSubmenuAsync(env).ConfigureAwait(false);
                        break;

                    case "doctor":
                        PrintActionHeader("Diagnóstico & Licenças");
                        var docRes = HubCommands.Doctor(env, Array.Empty<string>());
                        RenderDoctorSummary(docRes);
                        WaitAnyKey();
                        break;

                    case "doctor-fix":
                        PrintActionHeader("Reparar ambiente (doctor --fix --apply)");
                        Console.WriteLine("Executando: codyte doctor --fix --apply ...");
                        var fixRes = HubCommands.Doctor(env, new[] { "--fix", "--apply" });
                        RenderDoctorFixSummary(fixRes);
                        WaitAnyKey();
                        break;
                }
            }
        }

        private static async Task RunInstallSubmenuAsync(HubEnvironment env)
        {
            var selected = 0;
            while (true)
            {
                var items = BuildInstallMenu(env);
                if (selected >= items.Count) selected = items.Count - 1;
                var choice = PromptMenu("Início > Instalar CLIs", items, ref selected, allowEscAsBack: true);
                if (choice == null || choice.Id == "back")
                    return;

                PrintActionHeader("Instalar: " + choice.Id);
                Console.WriteLine("Executando: codyte install " + choice.Id + " --apply ...");
                var res = await HubCommands.InstallAsync(env, new[] { choice.Id, "--apply" }).ConfigureAwait(false);
                RenderGenericSummary("install", res);
                WaitAnyKey();
            }
        }

        private static void RunUninstallSubmenu(HubEnvironment env)
        {
            var selected = 0;
            while (true)
            {
                var items = BuildUninstallMenu(env);
                if (items.Count <= 1)
                {
                    PrintActionHeader("Desinstalar CLI");
                    Console.WriteLine("Nenhum CLI instalado encontrado.");
                    WaitAnyKey();
                    return;
                }

                if (selected >= items.Count) selected = items.Count - 1;
                var choice = PromptMenu("Início > Desinstalar CLI", items, ref selected, allowEscAsBack: true);
                if (choice == null || choice.Id == "back")
                    return;

                var product = Catalog.FindProduct(choice.Id);
                if (product == null) return;

                PrintActionHeader("Desinstalar: " + product.Name);
                Console.Write(string.Format("Confirmar desinstalação de {0} ({1})? [S/N]: ", product.Name, product.Id));
                var key = Console.ReadKey(intercept: true);
                Console.WriteLine(key.KeyChar);
                if (key.KeyChar == 's' || key.KeyChar == 'S' || key.KeyChar == 'y' || key.KeyChar == 'Y')
                {
                    var outcome = UninstallProduct(env, product);
                    Console.WriteLine(outcome.Ok ? "[OK] " + outcome.Message : "[ERRO] " + outcome.Message);
                }
                else
                {
                    Console.WriteLine("Desinstalação cancelada.");
                }
                WaitAnyKey();
            }
        }

        private static async Task RunSkillsSubmenuAsync(HubEnvironment env)
        {
            var items = BuildSkillsMenu();
            var selected = 0;
            while (true)
            {
                var choice = PromptMenu("Início > Skills de IA", items, ref selected, allowEscAsBack: true);
                if (choice == null || choice.Id == "back")
                    return;

                CommandOutput res;
                if (choice.Id == "install")
                {
                    PrintActionHeader("Instalar skills de IA");
                    Console.WriteLine("Executando: codyte skills install --apply ...");
                    res = await HubCommands.SkillsAsync(env, new[] { "install", "--apply" }).ConfigureAwait(false);
                }
                else if (choice.Id == "sync")
                {
                    PrintActionHeader("Sincronizar skills de IA");
                    Console.WriteLine("Executando: codyte skills sync --apply ...");
                    res = await HubCommands.SkillsAsync(env, new[] { "sync", "--apply" }).ConfigureAwait(false);
                }
                else
                {
                    PrintActionHeader("Status das skills de IA");
                    res = await HubCommands.SkillsAsync(env, new[] { "info" }).ConfigureAwait(false);
                }

                RenderGenericSummary("skills " + choice.Id, res);
                WaitAnyKey();
            }
        }

        internal sealed class UninstallResult
        {
            public bool Ok { get; set; }
            public string Message { get; set; }
            public bool RanScript { get; set; }
            public bool RemovedShim { get; set; }
            public bool RemovedInstallDir { get; set; }
        }

        internal static UninstallResult UninstallProduct(HubEnvironment env, ProductSpec product)
        {
            var installDir = env.ResolveProductInstallDir(product);
            var ranScript = false;
            var removedShim = false;
            var removedDir = false;

            try
            {
                var uninstallPs1 = Path.Combine(installDir, "scripts", "uninstall.ps1");
                if (File.Exists(uninstallPs1) && env.RunProcess != null)
                {
                    var procRes = env.RunProcess("pwsh", new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", uninstallPs1 }, installDir);
                    ranScript = true;
                    if (procRes != null && procRes.ExitCode != 0)
                    {
                        return new UninstallResult
                        {
                            Ok = false,
                            RanScript = true,
                            Message = string.Format("uninstall.ps1 retornou código {0}: {1}", procRes.ExitCode, (procRes.StdErr ?? procRes.StdOut ?? "").Trim())
                        };
                    }
                }

                var shimCmd = Path.Combine(env.LocalBinDir, product.Command + ".cmd");
                if (File.Exists(shimCmd))
                {
                    File.Delete(shimCmd);
                    removedShim = true;
                }

                if (Directory.Exists(installDir) && IsPathUnderRoot(installDir, env.InstallRoot))
                {
                    Directory.Delete(installDir, recursive: true);
                    removedDir = true;
                }

                var parts = new List<string>();
                if (ranScript) parts.Add("uninstall.ps1 executado");
                if (removedShim) parts.Add("shim removido");
                if (removedDir) parts.Add("pasta removida");
                if (parts.Count == 0) parts.Add("nenhum artefato gerenciado para remover");

                return new UninstallResult
                {
                    Ok = true,
                    RanScript = ranScript,
                    RemovedShim = removedShim,
                    RemovedInstallDir = removedDir,
                    Message = string.Format("{0} desinstalado ({1}).", product.Name, string.Join(", ", parts))
                };
            }
            catch (Exception ex)
            {
                return new UninstallResult
                {
                    Ok = false,
                    RanScript = ranScript,
                    RemovedShim = removedShim,
                    RemovedInstallDir = removedDir,
                    Message = ex.Message
                };
            }
        }

        private static bool IsPathUnderRoot(string path, string root)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root))
                return false;
            var fullPath = Path.GetFullPath(path).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            var fullRoot = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) &&
                   !string.Equals(fullPath, fullRoot, StringComparison.OrdinalIgnoreCase);
        }

        private static MenuOption PromptMenu(string breadcrumb, IReadOnlyList<MenuOption> items, ref int selected, bool allowEscAsBack)
        {
            while (true)
            {
                SafeClear();
                Console.WriteLine("============================================================");
                Console.WriteLine("  Codyte CLI Hub v" + Catalog.HubVersion + " — Menu Interativo");
                Console.WriteLine("  " + breadcrumb);
                Console.WriteLine("============================================================");
                Console.WriteLine();

                for (var i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    var prefix = (i == selected) ? " > " : "   ";
                    var numLabel = (item.Id == "back") ? "0" : (i < 9 ? (i + 1).ToString() : " ");
                    var keyTag = numLabel == " " ? "   " : string.Format("[{0}]", numLabel);
                    Console.WriteLine(string.Format("{0}{1} {2}", prefix, keyTag, item.Label));
                }

                Console.WriteLine();
                Console.WriteLine("Navegação: ↑/↓ + Enter | Teclas 1-9 | 0 ou Esc para voltar/sair");

                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.UpArrow)
                {
                    selected = (selected - 1 + items.Count) % items.Count;
                    continue;
                }
                if (key.Key == ConsoleKey.DownArrow)
                {
                    selected = (selected + 1) % items.Count;
                    continue;
                }
                if (key.Key == ConsoleKey.Enter)
                {
                    return items[selected];
                }
                if (key.Key == ConsoleKey.Escape && allowEscAsBack)
                {
                    return null;
                }
                if (key.KeyChar == '0' && allowEscAsBack)
                {
                    var backItem = items.FirstOrDefault(x => x.Id == "back" || x.Id == "exit");
                    return backItem;
                }
                if (key.KeyChar >= '1' && key.KeyChar <= '9')
                {
                    var idx = key.KeyChar - '1';
                    if (idx >= 0 && idx < items.Count && items[idx].Id != "back")
                    {
                        selected = idx;
                        return items[idx];
                    }
                }
            }
        }

        private static void PrintActionHeader(string title)
        {
            SafeClear();
            Console.WriteLine("============================================================");
            Console.WriteLine("  " + title);
            Console.WriteLine("============================================================");
            Console.WriteLine();
        }

        private static void WaitAnyKey()
        {
            Console.WriteLine();
            Console.WriteLine("Pressione qualquer tecla para voltar ao menu...");
            Console.ReadKey(intercept: true);
        }

        private static void SafeClear()
        {
            try { Console.Clear(); } catch { }
        }

        private static void RenderDetectSummary(CommandOutput output)
        {
            try
            {
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(output.Payload)))
                {
                    var root = doc.RootElement;
                    Console.WriteLine("Suítes de engenharia:");
                    if (root.TryGetProperty("suites", out var suites))
                    {
                        foreach (var s in suites.EnumerateArray())
                        {
                            var name = s.GetProperty("suite").GetString();
                            var det = s.GetProperty("detected").GetBoolean();
                            Console.WriteLine(string.Format("  {0} {1}", det ? "[OK]" : "[--]", name));
                        }
                    }

                    Console.WriteLine();
                    Console.WriteLine("CLIs START:");
                    if (root.TryGetProperty("clis", out var clis))
                    {
                        foreach (var c in clis.EnumerateArray())
                        {
                            var name = c.GetProperty("name").GetString();
                            var inst = c.GetProperty("installed").GetBoolean();
                            var lic = c.TryGetProperty("licensed", out var lEl) && lEl.ValueKind == JsonValueKind.True;
                            var status = inst ? (lic ? "[instalado | licenciado]" : "[instalado]") : "[disponível]";
                            Console.WriteLine(string.Format("  {0,-16} {1}", name, status));
                        }
                    }
                }
            }
            catch
            {
                RenderGenericSummary("detect", output);
            }
        }

        private static void RenderDoctorSummary(CommandOutput output)
        {
            try
            {
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(output.Payload)))
                {
                    var root = doc.RootElement;
                    Console.WriteLine("Hub: v" + Catalog.HubVersion + " | Status: " + (output.ExitCode == 0 ? "OK" : "ATENÇÃO"));
                    if (root.TryGetProperty("clis", out var clis))
                    {
                        Console.WriteLine();
                        foreach (var c in clis.EnumerateArray())
                        {
                            var id = c.GetProperty("id").GetString();
                            var inst = c.GetProperty("installed").GetBoolean();
                            var licState = c.TryGetProperty("licenseState", out var ls) && ls.ValueKind == JsonValueKind.String
                                ? ls.GetString()
                                : (c.TryGetProperty("licenseStatus", out var lsOld) && lsOld.ValueKind == JsonValueKind.String
                                    ? lsOld.GetString()
                                    : (inst ? "n/a" : "-"));
                            Console.WriteLine(string.Format("  {0,-10} instalado={1,-5} licença={2}", id, inst ? "sim" : "não", licState));
                        }
                    }
                }
            }
            catch
            {
                RenderGenericSummary("doctor", output);
            }
        }

        private static void RenderDoctorFixSummary(CommandOutput output)
        {
            try
            {
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(output.Payload)))
                {
                    var root = doc.RootElement;
                    var pathOk = root.TryGetProperty("localBinOnPath", out var pEl) && pEl.ValueKind == JsonValueKind.True;
                    var pathFixed = root.TryGetProperty("pathFixed", out var pfEl) && pfEl.ValueKind == JsonValueKind.True;
                    var restartReq = root.TryGetProperty("restartTerminalRequired", out var rtEl) && rtEl.ValueKind == JsonValueKind.True;

                    Console.WriteLine("Hub: v" + Catalog.HubVersion + " | PATH: " + (pathOk ? "OK" : "PENDENTE") + (pathFixed ? " (reparado)" : ""));
                    if (restartReq)
                        Console.WriteLine("  [AVISO] Abra um novo terminal para carregar o User PATH atualizado.");

                    Console.WriteLine();
                    if (root.TryGetProperty("fixed", out var fixedArr) && fixedArr.GetArrayLength() > 0)
                    {
                        Console.WriteLine("Reparos aplicados (" + fixedArr.GetArrayLength() + "):");
                        foreach (var item in fixedArr.EnumerateArray())
                        {
                            var kind = item.TryGetProperty("kind", out var kEl) ? kEl.GetString() : "?";
                            var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                            var target = item.TryGetProperty("target", out var tEl) ? tEl.GetString() : "";
                            var status = item.TryGetProperty("status", out var sEl) ? sEl.GetString() : "fixed";
                            Console.WriteLine(string.Format("  [{0}] {1}{2} -> {3}",
                                status,
                                kind,
                                string.IsNullOrEmpty(id) ? "" : " (" + id + ")",
                                target));
                        }
                    }
                    else
                    {
                        Console.WriteLine("Nenhum reparo de PATH/shim necessário — ambiente limpo.");
                    }

                    if (root.TryGetProperty("issues", out var issuesArr) && issuesArr.GetArrayLength() > 0)
                    {
                        Console.WriteLine();
                        Console.WriteLine("Pendências (" + issuesArr.GetArrayLength() + "):");
                        foreach (var iss in issuesArr.EnumerateArray())
                        {
                            var kind = iss.TryGetProperty("kind", out var kEl) ? kEl.GetString() : "?";
                            var detail = iss.TryGetProperty("detail", out var dEl) ? dEl.GetString() : "";
                            Console.WriteLine(string.Format("  - [{0}] {1}", kind, detail));
                        }
                    }

                    if (root.TryGetProperty("next", out var nextArr) && nextArr.GetArrayLength() > 0)
                    {
                        Console.WriteLine();
                        Console.WriteLine("Próximos passos:");
                        foreach (var n in nextArr.EnumerateArray())
                            Console.WriteLine("  > " + n.GetString());
                    }
                }
            }
            catch
            {
                RenderGenericSummary("doctor --fix", output);
            }
        }

        private static void RenderGenericSummary(string label, CommandOutput output)
        {
            if (output == null)
            {
                Console.WriteLine("[" + label + "] sem resposta.");
                return;
            }
            Console.WriteLine(string.Format("[{0}] exit={1}", label, output.ExitCode));
            var json = output.RawOutput ?? HubCommands.Serialize(output.Payload);
            try
            {
                using (var doc = JsonDocument.Parse(json))
                {
                    var pretty = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true });
                    var lines = pretty.Split('\n');
                    var maxLines = Math.Min(lines.Length, 35);
                    for (var i = 0; i < maxLines; i++)
                        Console.WriteLine(lines[i].TrimEnd('\r'));
                    if (lines.Length > maxLines)
                        Console.WriteLine(string.Format("... ({0} linhas omitidas)", lines.Length - maxLines));
                }
            }
            catch
            {
                Console.WriteLine(json);
            }
        }
    }
}
