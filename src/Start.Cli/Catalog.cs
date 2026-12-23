using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Start.Cli
{
    internal sealed class ProductSpec
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Command { get; set; }
        public string Slug { get; set; }
        public string InstallFolder { get; set; }
        public string LicFileName { get; set; }
        public bool Commercial { get; set; }
        public string LatestPath { get; set; }
        public string PackagePath { get; set; }
        public string EnvHomeVar { get; set; }
        public string BootVerb { get; set; }
        public string[] ProjectExtensions { get; set; }
        public string[] SkillAliases { get; set; }
        public string[] SuiteProgramHints { get; set; }
        public string[] SuitePathHints { get; set; }
        public string[] SuiteEnvDirHints { get; set; }
        public string[] SuiteRegistryHints { get; set; }
        public string SuiteDisplayName { get; set; }
    }

    internal sealed class SkillPackSpec
    {
        public string Id { get; set; }
        public string Repo { get; set; }
        public string ZipUrl { get; set; }
        public string Summary { get; set; }
        public string MeasuredImpact { get; set; }
    }

    internal static class Catalog
    {
        public static readonly string HubVersion = ResolveHubVersion();
        public const string DefaultSiteBase = "https://startautomation.com.br";

        internal static string ResolveHubVersion()
        {
            var asm = typeof(Catalog).Assembly;
            var infoAttr = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            if (infoAttr != null && !string.IsNullOrWhiteSpace(infoAttr.InformationalVersion))
            {
                var raw = infoAttr.InformationalVersion.Trim();
                var plusIdx = raw.IndexOf('+');
                if (plusIdx > 0)
                    raw = raw.Substring(0, plusIdx).Trim();
                if (!string.IsNullOrWhiteSpace(raw))
                    return raw;
            }

            var ver = asm.GetName().Version;
            if (ver != null)
            {
                var patch = ver.Build >= 0 ? ver.Build : 0;
                return string.Format("{0}.{1}.{2}", ver.Major, ver.Minor, patch);
            }

            return "0.0.0";
        }

        public static readonly ProductSpec HubProduct = new ProductSpec
        {
            Id = "codyte", Name = "Codyte-CLI", Command = "codyte", Slug = "codyte-cli",
            InstallFolder = "codyte-cli", LicFileName = null, Commercial = false,
            LatestPath = "/codyte/latest.json", PackagePath = "/codyte/pacote.zip",
            EnvHomeVar = "CODYTE_CLI_HOME", BootVerb = "detect",
            ProjectExtensions = Array.Empty<string>(),
            SkillAliases = new[] { "codyte-cli", "codyte" },
            SuiteDisplayName = "START Engineering CLI Hub",
            SuiteProgramHints = Array.Empty<string>()
        };

        public static readonly ProductSpec[] Products = new[]
        {
            new ProductSpec
            {
                Id = "cad", Name = "AutoCAD-CLI", Command = "cad", Slug = "autocad-cli",
                InstallFolder = "autocad-cli", LicFileName = "cad.lic", Commercial = true,
                LatestPath = "/autocad-cli/latest.json", PackagePath = "/autocad-cli/pacote.zip",
                EnvHomeVar = "CAD_CLI_HOME", BootVerb = "env",
                ProjectExtensions = new[] { "dwg", "dxf" },
                SkillAliases = new[] { "cad", "autocad-cli" },
                SuiteDisplayName = "Autodesk AutoCAD",
                SuiteProgramHints = new[] { @"Autodesk\AutoCAD" }
            },
            new ProductSpec
            {
                Id = "tia", Name = "Tia-Portal-CLI", Command = "tia", Slug = "tia-portal-cli",
                InstallFolder = "tia-portal-cli", LicFileName = "tia.lic", Commercial = true,
                LatestPath = "/tia-portal-cli/latest.json", PackagePath = "/tia-portal-cli/pacote.zip",
                EnvHomeVar = "TIA_CLI_HOME", BootVerb = "env",
                ProjectExtensions = new[] { "ap19", "ap20", "ap21", "al21", "scl" },
                SkillAliases = new[] { "tia", "tia-portal-cli" },
                SuiteDisplayName = "Siemens TIA Portal",
                SuiteProgramHints = new[] { @"Siemens\Automation\Portal" }
            },
            new ProductSpec
            {
                Id = "revit", Name = "Revit-CLI", Command = "revit", Slug = "revit-cli",
                InstallFolder = "revit-cli", LicFileName = "revit.lic", Commercial = true,
                LatestPath = "/revit-cli/latest.json", PackagePath = "/revit-cli/pacote.zip",
                EnvHomeVar = "REVIT_CLI_HOME", BootVerb = "env",
                ProjectExtensions = new[] { "rvt", "rfa", "rte", "ifc" },
                SkillAliases = new[] { "revit", "revit-cli" },
                SuiteDisplayName = "Autodesk Revit",
                SuiteProgramHints = new[] { @"Autodesk\Revit" }
            },
            new ProductSpec
            {
                Id = "solid", Name = "SolidWorks-CLI", Command = "solid", Slug = "solidworks-cli",
                InstallFolder = "solidworks-cli", LicFileName = "solid.lic", Commercial = true,
                LatestPath = "/solidworks-cli/latest.json", PackagePath = "/solidworks-cli/pacote.zip",
                EnvHomeVar = "SOLID_CLI_HOME", BootVerb = "env",
                ProjectExtensions = new[] { "sldprt", "sldasm", "slddrw" },
                SkillAliases = new[] { "solid", "solidworks-cli" },
                SuiteDisplayName = "SOLIDWORKS",
                SuiteProgramHints = new[] { @"SOLIDWORKS Corp\SOLIDWORKS" }
            },
            new ProductSpec
            {
                Id = "codesys", Name = "CODESYS-CLI", Command = "codesys", Slug = "codesys-cli",
                InstallFolder = "codesys-cli", LicFileName = "codesys.lic", Commercial = true,
                LatestPath = "/codesys-cli/latest.json", PackagePath = "/codesys-cli/pacote.zip",
                EnvHomeVar = "CODESYS_CLI_HOME", BootVerb = "env",
                ProjectExtensions = new[] { "project", "xml", "st" },
                SkillAliases = new[] { "codesys", "codesys-cli" },
                SuiteDisplayName = "CODESYS V3.5",
                SuiteProgramHints = new[] { @"CODESYS", @"3S CODESYS" }
            },
            new ProductSpec
            {
                Id = "elipse", Name = "Elipse-CLI", Command = "elipse", Slug = "elipse-cli",
                InstallFolder = "elipse-cli", LicFileName = "elipse.lic", Commercial = true,
                LatestPath = "/elipse-cli/latest.json", PackagePath = "/elipse-cli/pacote.zip",
                EnvHomeVar = "ELIPSE_CLI_HOME", BootVerb = "env",
                ProjectExtensions = new[] { "dom", "prj", "lib" },
                SkillAliases = new[] { "elipse", "elipse-cli" },
                SuiteDisplayName = "Elipse E3",
                SuiteProgramHints = new[] { @"Elipse Software\Elipse E3" }
            },
            new ProductSpec
            {
                Id = "eplan", Name = "Eplan-CLI", Command = "eplan", Slug = "eplan-cli",
                InstallFolder = "eplan-cli", LicFileName = "eplan.lic", Commercial = true,
                LatestPath = "/eplan-cli/latest.json", PackagePath = "/eplan-cli/pacote.zip",
                EnvHomeVar = "EPLAN_CLI_HOME", BootVerb = "env",
                ProjectExtensions = new[] { "elk", "edb", "zw1", "zw9", "ema", "ems", "emp", "edz" },
                SkillAliases = new[] { "eplan", "eplan-cli" },
                SuiteDisplayName = "EPLAN Electric P8 / Pro Panel",
                SuiteProgramHints = new[] { @"EPLAN\Platform", @"EPLAN\Electric P8", @"EPLAN\Pro Panel" },
                SuiteRegistryHints = new[] { @"SOFTWARE\EPLAN\Eplan W3" }
            },
            new ProductSpec
            {
                Id = "ignition", Name = "Ignition-CLI", Command = "ignition", Slug = "ignition-cli",
                InstallFolder = "ignition-cli", LicFileName = "ignition.lic", Commercial = true,
                LatestPath = "/ignition-cli/latest.json", PackagePath = "/ignition-cli/pacote.zip",
                EnvHomeVar = "IGNITION_CLI_HOME", BootVerb = "env",
                ProjectExtensions = new[] { "gwbk", "proj" },
                SkillAliases = new[] { "ignition", "ignition-cli" },
                SuiteDisplayName = "Inductive Automation Ignition",
                SuiteProgramHints = new[] { @"Inductive Automation\Ignition" },
                SuiteRegistryHints = new[]
                {
                    @"SOFTWARE\Inductive Automation\Ignition",
                    @"SYSTEM\CurrentControlSet\Services\Ignition"
                }
            },
            new ProductSpec
            {
                Id = "twincat", Name = "TwinCAT-CLI", Command = "twincat", Slug = "twincat-cli",
                InstallFolder = "twincat-cli", LicFileName = "twincat.lic", Commercial = true,
                LatestPath = "/twincat-cli/latest.json", PackagePath = "/twincat-cli/pacote.zip",
                EnvHomeVar = "TWINCAT_CLI_HOME", BootVerb = "env",
                ProjectExtensions = new[] { "tsproj", "plcproj", "tcpou", "tcgvl", "tcdut", "xti" },
                SkillAliases = new[] { "twincat", "twincat-cli" },
                SuiteDisplayName = "Beckhoff TwinCAT 3",
                SuiteProgramHints = new[] { @"Beckhoff\TwinCAT", @"Beckhoff\TcXaeShell" },
                SuitePathHints = new[] { @"C:\TwinCAT\3.1" },
                SuiteEnvDirHints = new[] { "TWINCAT3DIR" },
                SuiteRegistryHints = new[]
                {
                    @"SOFTWARE\Beckhoff\TwinCAT3",
                    @"SOFTWARE\WOW6432Node\Beckhoff\TwinCAT3",
                    @"SOFTWARE\Beckhoff\TcXaeShell",
                    @"SOFTWARE\WOW6432Node\Beckhoff\TcXaeShell"
                }
            },
            new ProductSpec
            {
                Id = "proj", Name = "Proj-CLI", Command = "proj", Slug = "proj-cli",
                InstallFolder = "proj-cli", LicFileName = null, Commercial = false,
                LatestPath = "/proj-cli/latest.json", PackagePath = "/proj-cli/pacote.zip",
                EnvHomeVar = "PROJ_CLI_HOME", BootVerb = "help --json",
                ProjectExtensions = new[] { "pdf", "xlsx", "xlsm", "docx", "dwg", "zip" },
                SkillAliases = new[] { "proj", "proj-cli" },
                SuiteDisplayName = "Engineering Documents (PDF/Excel/DOCX/DWG/.zip)",
                SuiteProgramHints = Array.Empty<string>()
            }
        };

        public static readonly SkillPackSpec[] CompanionSkills = new[]
        {
            new SkillPackSpec
            {
                Id = "onecall",
                Repo = "Codyte/onecall",
                ZipUrl = "https://github.com/Codyte/onecall/archive/refs/heads/main.zip",
                Summary = "Batches shell discovery into bounded layers (<= 9.5 KB), preventing truncation and wasted turns.",
                MeasuredImpact = "-9x shell overflows (0.85% vs 7.8% raw); batched calls +39 p.p. (41% -> 81.7% avg); 2.57B-5.03B tokens saved."
            },
            new SkillPackSpec
            {
                Id = "navindex",
                Repo = "Codyte/navindex",
                ZipUrl = "https://github.com/Codyte/navindex/archive/refs/heads/main.zip",
                Summary = "Generates symbol outlines and __navi__.md folder maps for surgical line-range reads.",
                MeasuredImpact = "-31% to -37% context / -46% to -49% large-file re-reads; 0% file:line hallucination; 2,422 surgical jumps."
            },
            new SkillPackSpec
            {
                Id = "handoff",
                Repo = "Codyte/handoff",
                ZipUrl = "https://github.com/Codyte/handoff/archive/refs/heads/main.zip",
                Summary = "Preserves session state, standing constraints, and verifiable plans across context resets.",
                MeasuredImpact = "Capping sessions at 120k-150k tokens cuts 51.7% of session token burn (64.8% at 100k) and avoids cache busts."
            }
        };

        public static object EmpiricalRoiProof()
        {
            return new
            {
                corpus = new
                {
                    sessions = 837,
                    mainSessions = 274,
                    subagentSessions = 563,
                    requests = 36679,
                    tokensAuditedBillions = 5.874
                },
                conservativeFloor = new
                {
                    tokenReductionPct = 31.8,
                    tokensSavedBillions = 2.733,
                    roundTripsAvoided = 19577,
                    waitHoursSaved = 56.5
                },
                realisticScenario = new
                {
                    tokenReductionPct = 46.9,
                    tokensSavedBillions = 5.188,
                    roundTripsAvoided = 36540,
                    waitHoursSaved = 115.3
                },
                highlights = new
                {
                    overflowReductionFactor = "9x (0.85% bounded vs 7.8% raw)",
                    batchingLiftPercentagePoints = 39,
                    navindexContextReductionPct = "31-37%",
                    fileLineHallucinationPct = 0,
                    handoffCapSavingsAt150kPct = 51.7,
                    handoffCapSavingsAt100kPct = 64.8
                }
            };
        }

        public static ProductSpec FindProduct(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            var k = key.Trim().ToLowerInvariant();
            return Products.FirstOrDefault(p =>
                p.Id == k || p.Command == k || p.Slug == k ||
                (p.SkillAliases != null && p.SkillAliases.Contains(k)));
        }

        public static IEnumerable<ProductSpec> CommercialProducts()
        {
            return Products.Where(p => p.Commercial);
        }
    }
}
