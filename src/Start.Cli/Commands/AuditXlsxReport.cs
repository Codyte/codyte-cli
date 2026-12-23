using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Start.Cli.Commands
{
    /// <summary>
    /// Pure C# OpenXML (.xlsx) workbook generator using System.IO.Compression.ZipArchive + System.Xml.Linq.
    /// Zero external NuGet dependencies. Emits 4 client-ready FAT tabs:
    ///   1. Resumo FAT
    ///   2. Divergências
    ///   3. Matriz IO (Excel forbids '/' in tab names)
    ///   4. Checklist Loop Test
    /// </summary>
    internal static class AuditXlsxReport
    {
        public static readonly string[] SheetNames = new[]
        {
            "Resumo FAT",
            "Divergências",
            "Matriz IO",
            "Checklist Loop Test"
        };

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly XNamespace MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace PkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
        private static readonly XNamespace CtNs = "http://schemas.openxmlformats.org/package/2006/content-types";
        private static readonly XNamespace XmlNs = XNamespace.Xml;

        // Style indices matching BuildStylesXml()
        private const int StyleDefault = 0;
        private const int StyleBanner = 1;
        private const int StyleHeader = 2;
        private const int StyleBody = 3;
        private const int StyleZebra = 4;
        private const int StylePass = 5;
        private const int StyleFail = 6;
        private const int StyleWarn = 7;
        private const int StyleNum = 8;
        private const int StyleKpiLabel = 9;
        private const int StyleKpiValue = 10;

        private sealed class CellSpec
        {
            public string Text { get; set; }
            public double? Number { get; set; }
            public int Style { get; set; }

            public static CellSpec Str(string text, int style = StyleBody) =>
                new CellSpec { Text = text ?? string.Empty, Style = style };

            public static CellSpec Num(double val, int style = StyleNum) =>
                new CellSpec { Number = val, Style = style };
        }

        private sealed class RowSpec
        {
            public List<CellSpec> Cells { get; } = new List<CellSpec>();
            public double? Height { get; set; }
        }

        public static void WriteFile(string path, AuditReport report, LoadedManifest baseline, IList<LoadedManifest> targets)
        {
            var bytes = BuildBytes(report, baseline, targets);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(path, bytes);
        }

        public static byte[] BuildBytes(AuditReport report, LoadedManifest baseline, IList<LoadedManifest> targets)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            var safeTargets = targets ?? new List<LoadedManifest>();

            var sheet1 = BuildSummarySheet(report);
            var sheet2 = BuildFindingsSheet(report);
            var sheet3 = BuildMatrixSheet(report, baseline, safeTargets);
            var sheet4 = BuildLoopTestSheet(baseline);

            using (var ms = new MemoryStream())
            {
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                {
                    AddXmlEntry(zip, "[Content_Types].xml", BuildContentTypesXml());
                    AddXmlEntry(zip, "_rels/.rels", BuildRootRelsXml());
                    AddXmlEntry(zip, "xl/workbook.xml", BuildWorkbookXml());
                    AddXmlEntry(zip, "xl/_rels/workbook.xml.rels", BuildWorkbookRelsXml());
                    AddXmlEntry(zip, "xl/styles.xml", BuildStylesXml());
                    AddXmlEntry(zip, "xl/worksheets/sheet1.xml", sheet1);
                    AddXmlEntry(zip, "xl/worksheets/sheet2.xml", sheet2);
                    AddXmlEntry(zip, "xl/worksheets/sheet3.xml", sheet3);
                    AddXmlEntry(zip, "xl/worksheets/sheet4.xml", sheet4);
                }
                return ms.ToArray();
            }
        }

        // ------------------------------------------------------------------
        // Sheet 1: Resumo FAT
        // ------------------------------------------------------------------
        private static XDocument BuildSummarySheet(AuditReport report)
        {
            var s = report.Summary ?? new AuditSummary();
            var disciplines = report.Disciplines ?? new List<DisciplineAuditSummary>();
            var rows = new List<RowSpec>();
            var generatedUtc = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);

            // Banner
            var banner = new RowSpec { Height = 28 };
            banner.Cells.Add(CellSpec.Str("START Automacao — Relatório Executivo de Auditoria I/O (FAT)", StyleBanner));
            for (var c = 1; c < 12; c++) banner.Cells.Add(CellSpec.Str(string.Empty, StyleBanner));
            rows.Add(banner);

            rows.Add(new RowSpec());

            // KPI pairs
            AddKvRow(rows, "Status FAT", report.Passed ? "APROVADO (PASS)" : "REPROVADO (FAIL)", report.Passed ? StylePass : StyleFail,
                "Contrato", report.Contract ?? AuditEngine.ContractId, StyleKpiValue);
            AddKvRow(rows, "Disciplina Baseline", s.BaselineDiscipline ?? "-", StyleKpiValue,
                "Projeto Baseline", s.BaselineProject ?? "-", StyleKpiValue);
            AddKvRow(rows, "Arquivo Baseline", s.BaselineFile ?? "-", StyleKpiValue,
                "Gerado em (UTC)", generatedUtc, StyleKpiValue);
            AddKvRow(rows, "Sinais Baseline", s.BaselineSignals, StyleKpiValue,
                "Tags Únicos Baseline", s.BaselineUniqueTags, StyleKpiValue);
            AddKvRow(rows, "Disciplinas Comparadas", s.DisciplinesCompared, StyleKpiValue,
                "Match Geral (%)", s.OverallMatchPct, s.OverallMatchPct >= 95.0 ? StylePass : (s.OverallMatchPct >= 75.0 ? StyleWarn : StyleFail));
            AddKvRow(rows, "Erros (Bloqueantes)", s.ErrorCount, s.ErrorCount > 0 ? StyleFail : StylePass,
                "Avisos (Warnings)", s.WarningCount, s.WarningCount > 0 ? StyleWarn : StyleKpiValue);
            AddKvRow(rows, "Total de Divergências", s.TotalFindings, StyleKpiValue,
                "Codyte CLI Hub", "v" + Catalog.HubVersion, StyleKpiValue);

            rows.Add(new RowSpec());

            // Sources compared table
            var srcHeader = new RowSpec { Height = 22 };
            foreach (var h in new[] { "Disciplina", "Projeto", "Arquivo Fonte", "Sinais", "Tags Únicos", "Match", "Ausentes", "Órfãos", "Divergentes", "Erros", "Avisos", "Cobertura (%)" })
                srcHeader.Cells.Add(CellSpec.Str(h, StyleHeader));
            rows.Add(srcHeader);

            for (var i = 0; i < disciplines.Count; i++)
            {
                var d = disciplines[i];
                var baseStyle = (i % 2 == 1) ? StyleZebra : StyleBody;
                var covStyle = d.CoveragePct >= 95.0 ? StylePass : (d.CoveragePct >= 75.0 ? StyleWarn : StyleFail);
                var errStyle = d.ErrorCount > 0 ? StyleFail : baseStyle;

                var r = new RowSpec();
                r.Cells.Add(CellSpec.Str(d.Discipline, baseStyle));
                r.Cells.Add(CellSpec.Str(d.Project, baseStyle));
                r.Cells.Add(CellSpec.Str(d.SourceFile, baseStyle));
                r.Cells.Add(CellSpec.Num(d.SignalCount, StyleNum));
                r.Cells.Add(CellSpec.Num(d.UniqueTagCount, StyleNum));
                r.Cells.Add(CellSpec.Num(d.MatchedCount, StyleNum));
                r.Cells.Add(CellSpec.Num(d.MissingCount, d.MissingCount > 0 ? StyleFail : StyleNum));
                r.Cells.Add(CellSpec.Num(d.OrphanCount, d.OrphanCount > 0 ? StyleWarn : StyleNum));
                r.Cells.Add(CellSpec.Num(d.MismatchCount, d.MismatchCount > 0 ? StyleWarn : StyleNum));
                r.Cells.Add(CellSpec.Num(d.ErrorCount, errStyle));
                r.Cells.Add(CellSpec.Num(d.WarningCount, d.WarningCount > 0 ? StyleWarn : StyleNum));
                r.Cells.Add(CellSpec.Num(d.CoveragePct, covStyle));
                rows.Add(r);
            }

            if (s.RuleCounts != null && s.RuleCounts.Count > 0)
            {
                rows.Add(new RowSpec());
                var ruleHeader = new RowSpec { Height = 22 };
                ruleHeader.Cells.Add(CellSpec.Str("Regra de Auditoria", StyleHeader));
                ruleHeader.Cells.Add(CellSpec.Str("Ocorrências", StyleHeader));
                ruleHeader.Cells.Add(CellSpec.Str("Ação Recomendada", StyleHeader));
                rows.Add(ruleHeader);

                foreach (var kv in s.RuleCounts.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var rr = new RowSpec();
                    rr.Cells.Add(CellSpec.Str(kv.Key, StyleBody));
                    rr.Cells.Add(CellSpec.Num(kv.Value, StyleNum));
                    rr.Cells.Add(CellSpec.Str(RecommendAction(kv.Key), StyleBody));
                    rows.Add(rr);
                }
            }

            return BuildWorksheetXml(rows, freezeHeader: false, autoFilterColCount: 0, mergeBannerCols: 12);
        }

        private static void AddKvRow(List<RowSpec> rows, string k1, object v1, int s1, string k2, object v2, int s2)
        {
            var r = new RowSpec();
            r.Cells.Add(CellSpec.Str(k1, StyleKpiLabel));
            r.Cells.Add(v1 is int i1 ? CellSpec.Num(i1, s1) : (v1 is double d1 ? CellSpec.Num(d1, s1) : CellSpec.Str(Convert.ToString(v1, CultureInfo.InvariantCulture), s1)));
            r.Cells.Add(CellSpec.Str(string.Empty, StyleDefault));
            r.Cells.Add(CellSpec.Str(k2, StyleKpiLabel));
            r.Cells.Add(v2 is int i2 ? CellSpec.Num(i2, s2) : (v2 is double d2 ? CellSpec.Num(d2, s2) : CellSpec.Str(Convert.ToString(v2, CultureInfo.InvariantCulture), s2)));
            rows.Add(r);
        }

        // ------------------------------------------------------------------
        // Sheet 2: Divergências
        // ------------------------------------------------------------------
        private static XDocument BuildFindingsSheet(AuditReport report)
        {
            var findings = report.Findings ?? new List<AuditFinding>();
            var rows = new List<RowSpec>();

            var header = new RowSpec { Height = 22 };
            foreach (var h in new[] { "Severidade", "Disciplina", "Tag", "Regra", "Baseline", "Atual", "Detalhes", "Ação Recomendada" })
                header.Cells.Add(CellSpec.Str(h, StyleHeader));
            rows.Add(header);

            if (findings.Count == 0)
            {
                var okRow = new RowSpec();
                okRow.Cells.Add(CellSpec.Str("OK", StylePass));
                okRow.Cells.Add(CellSpec.Str("-", StylePass));
                okRow.Cells.Add(CellSpec.Str("-", StylePass));
                okRow.Cells.Add(CellSpec.Str("none", StylePass));
                okRow.Cells.Add(CellSpec.Str("-", StylePass));
                okRow.Cells.Add(CellSpec.Str("-", StylePass));
                okRow.Cells.Add(CellSpec.Str("Nenhuma divergência encontrada — pronto para FAT.", StylePass));
                okRow.Cells.Add(CellSpec.Str("Prosseguir com Checklist Loop Test.", StylePass));
                rows.Add(okRow);
            }
            else
            {
                for (var i = 0; i < findings.Count; i++)
                {
                    var f = findings[i];
                    var isErr = string.Equals(f.Severity, "error", StringComparison.OrdinalIgnoreCase);
                    var rowStyle = (i % 2 == 1) ? StyleZebra : StyleBody;
                    var sevStyle = isErr ? StyleFail : StyleWarn;

                    var r = new RowSpec();
                    r.Cells.Add(CellSpec.Str((f.Severity ?? "warning").ToUpperInvariant(), sevStyle));
                    r.Cells.Add(CellSpec.Str(f.Discipline, rowStyle));
                    r.Cells.Add(CellSpec.Str(f.Tag, rowStyle));
                    r.Cells.Add(CellSpec.Str(f.Rule, rowStyle));
                    r.Cells.Add(CellSpec.Str(string.IsNullOrEmpty(f.Baseline) ? "-" : f.Baseline, rowStyle));
                    r.Cells.Add(CellSpec.Str(string.IsNullOrEmpty(f.Actual) ? "-" : f.Actual, rowStyle));
                    r.Cells.Add(CellSpec.Str(f.Message, rowStyle));
                    r.Cells.Add(CellSpec.Str(RecommendAction(f.Rule), rowStyle));
                    rows.Add(r);
                }
            }

            return BuildWorksheetXml(rows, freezeHeader: true, autoFilterColCount: 8, mergeBannerCols: 0);
        }

        // ------------------------------------------------------------------
        // Sheet 3: Matriz IO
        // ------------------------------------------------------------------
        private static XDocument BuildMatrixSheet(AuditReport report, LoadedManifest baseline, IList<LoadedManifest> targets)
        {
            var rows = new List<RowSpec>();
            var discLabels = BuildDisciplineLabels(report, targets);
            var baseLabel = baseline != null ? baseline.Discipline : (report.Summary?.BaselineDiscipline ?? "baseline");

            var header = new RowSpec { Height = 22 };
            header.Cells.Add(CellSpec.Str("Tag", StyleHeader));
            header.Cells.Add(CellSpec.Str("Endereço", StyleHeader));
            header.Cells.Add(CellSpec.Str("Direção", StyleHeader));
            header.Cells.Add(CellSpec.Str("Tipo", StyleHeader));
            header.Cells.Add(CellSpec.Str("Descrição", StyleHeader));
            header.Cells.Add(CellSpec.Str("Baseline (" + baseLabel + ")", StyleHeader));
            foreach (var lbl in discLabels)
                header.Cells.Add(CellSpec.Str("Status: " + lbl, StyleHeader));
            rows.Add(header);

            // Index findings by (discipline, normalizedTag)
            var findingMap = new Dictionary<string, List<AuditFinding>>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in report.Findings ?? new List<AuditFinding>())
            {
                var key = (f.Discipline ?? string.Empty) + "|" + AuditEngine.NormalizeTag(f.Tag);
                if (!findingMap.TryGetValue(key, out var list))
                {
                    list = new List<AuditFinding>();
                    findingMap[key] = list;
                }
                list.Add(f);
            }

            var seenBaselineTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rowIdx = 0;

            if (baseline != null)
            {
                var uniqueBaseline = DeduplicateSignals(baseline.Signals)
                    .OrderBy(s => s.Tag, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (var sig in uniqueBaseline)
                {
                    seenBaselineTags.Add(sig.NormalizedTag);
                    var rowStyle = (rowIdx % 2 == 1) ? StyleZebra : StyleBody;
                    rowIdx++;

                    var r = new RowSpec();
                    r.Cells.Add(CellSpec.Str(sig.Tag, rowStyle));
                    r.Cells.Add(CellSpec.Str(sig.Address, rowStyle));
                    r.Cells.Add(CellSpec.Str(string.IsNullOrEmpty(sig.NormalizedDirection) ? sig.Direction : sig.NormalizedDirection, rowStyle));
                    r.Cells.Add(CellSpec.Str(string.IsNullOrEmpty(sig.NormalizedDataType) ? sig.DataType : sig.NormalizedDataType, rowStyle));
                    r.Cells.Add(CellSpec.Str(sig.Description, rowStyle));
                    r.Cells.Add(CellSpec.Str("BASELINE", StylePass));

                    for (var t = 0; t < discLabels.Count; t++)
                    {
                        var key = discLabels[t] + "|" + sig.NormalizedTag;
                        if (findingMap.TryGetValue(key, out var tagFindings) && tagFindings.Count > 0)
                        {
                            if (tagFindings.Any(f => string.Equals(f.Rule, "missing-in-discipline", StringComparison.OrdinalIgnoreCase)))
                            {
                                r.Cells.Add(CellSpec.Str("AUSENTE", StyleFail));
                            }
                            else
                            {
                                var rules = string.Join(", ", tagFindings.Select(f => ShortRuleLabel(f.Rule)).Distinct(StringComparer.OrdinalIgnoreCase));
                                var hasErr = tagFindings.Any(f => string.Equals(f.Severity, "error", StringComparison.OrdinalIgnoreCase));
                                r.Cells.Add(CellSpec.Str("DIVERGENTE (" + rules + ")", hasErr ? StyleFail : StyleWarn));
                            }
                        }
                        else
                        {
                            r.Cells.Add(CellSpec.Str("OK", StylePass));
                        }
                    }

                    rows.Add(r);
                }
            }

            // Append orphan signals from compared targets
            for (var t = 0; t < targets.Count; t++)
            {
                var lbl = discLabels[t];
                var target = targets[t];
                foreach (var sig in DeduplicateSignals(target.Signals).OrderBy(s => s.Tag, StringComparer.OrdinalIgnoreCase))
                {
                    var key = lbl + "|" + sig.NormalizedTag;
                    if (!findingMap.TryGetValue(key, out var tagFindings) ||
                        !tagFindings.Any(f => string.Equals(f.Rule, "orphan-in-discipline", StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var rowStyle = (rowIdx % 2 == 1) ? StyleZebra : StyleBody;
                    rowIdx++;

                    var r = new RowSpec();
                    r.Cells.Add(CellSpec.Str(sig.Tag, rowStyle));
                    r.Cells.Add(CellSpec.Str(sig.Address, rowStyle));
                    r.Cells.Add(CellSpec.Str(string.IsNullOrEmpty(sig.NormalizedDirection) ? sig.Direction : sig.NormalizedDirection, rowStyle));
                    r.Cells.Add(CellSpec.Str(string.IsNullOrEmpty(sig.NormalizedDataType) ? sig.DataType : sig.NormalizedDataType, rowStyle));
                    r.Cells.Add(CellSpec.Str(sig.Description, rowStyle));
                    r.Cells.Add(CellSpec.Str("AUSENTE NA BASE", StyleWarn));

                    for (var c = 0; c < discLabels.Count; c++)
                    {
                        if (c == t)
                            r.Cells.Add(CellSpec.Str("ÓRFÃO", StyleWarn));
                        else
                            r.Cells.Add(CellSpec.Str("-", rowStyle));
                    }
                    rows.Add(r);
                }
            }

            return BuildWorksheetXml(rows, freezeHeader: true, autoFilterColCount: 6 + discLabels.Count, mergeBannerCols: 0);
        }

        // ------------------------------------------------------------------
        // Sheet 4: Checklist Loop Test
        // ------------------------------------------------------------------
        private static XDocument BuildLoopTestSheet(LoadedManifest baseline)
        {
            var rows = new List<RowSpec>();
            var header = new RowSpec { Height = 22 };
            foreach (var h in new[] { "#", "Tag", "Endereço", "Direção", "Tipo", "Descrição", "Status", "Inspetor", "Data/Hora", "Observações" })
                header.Cells.Add(CellSpec.Str(h, StyleHeader));
            rows.Add(header);

            var signals = baseline != null
                ? DeduplicateSignals(baseline.Signals)
                    .OrderBy(s => DirectionSortKey(s.NormalizedDirection))
                    .ThenBy(s => s.Tag, StringComparer.OrdinalIgnoreCase)
                    .ToList()
                : new List<AuditSignal>();

            for (var i = 0; i < signals.Count; i++)
            {
                var sig = signals[i];
                var rowStyle = (i % 2 == 1) ? StyleZebra : StyleBody;

                var r = new RowSpec();
                r.Cells.Add(CellSpec.Num(i + 1, StyleNum));
                r.Cells.Add(CellSpec.Str(sig.Tag, rowStyle));
                r.Cells.Add(CellSpec.Str(sig.Address, rowStyle));
                r.Cells.Add(CellSpec.Str(string.IsNullOrEmpty(sig.NormalizedDirection) ? sig.Direction : sig.NormalizedDirection, rowStyle));
                r.Cells.Add(CellSpec.Str(string.IsNullOrEmpty(sig.NormalizedDataType) ? sig.DataType : sig.NormalizedDataType, rowStyle));
                r.Cells.Add(CellSpec.Str(sig.Description, rowStyle));
                r.Cells.Add(CellSpec.Str("[PENDENTE]", StyleWarn));
                r.Cells.Add(CellSpec.Str(string.Empty, rowStyle));
                r.Cells.Add(CellSpec.Str(string.Empty, rowStyle));
                r.Cells.Add(CellSpec.Str(string.Empty, rowStyle));
                rows.Add(r);
            }

            return BuildWorksheetXml(rows, freezeHeader: true, autoFilterColCount: 10, mergeBannerCols: 0);
        }

        // ------------------------------------------------------------------
        // OpenXML Builders
        // ------------------------------------------------------------------
        private static XDocument BuildWorksheetXml(List<RowSpec> rows, bool freezeHeader, int autoFilterColCount, int mergeBannerCols)
        {
            var maxCols = Math.Max(1, rows.Max(r => r.Cells.Count));
            var colWidths = new double[maxCols];
            for (var c = 0; c < maxCols; c++) colWidths[c] = 12;

            foreach (var row in rows)
            {
                for (var c = 0; c < row.Cells.Count; c++)
                {
                    var cell = row.Cells[c];
                    var len = cell.Number.HasValue
                        ? cell.Number.Value.ToString("0.##", CultureInfo.InvariantCulture).Length + 3
                        : (cell.Text ?? string.Empty).Length + 4;
                    if (mergeBannerCols > 0 && rows[0] == row) continue;
                    if (len > colWidths[c]) colWidths[c] = Math.Min(54, len);
                }
            }

            var ws = new XElement(MainNs + "worksheet");

            // Freeze pane
            if (freezeHeader)
            {
                ws.Add(new XElement(MainNs + "sheetViews",
                    new XElement(MainNs + "sheetView",
                        new XAttribute("workbookViewId", "0"),
                        new XElement(MainNs + "pane",
                            new XAttribute("ySplit", "1"),
                            new XAttribute("topLeftCell", "A2"),
                            new XAttribute("activePane", "bottomLeft"),
                            new XAttribute("state", "frozen")))));
            }

            // Column widths
            var colsEl = new XElement(MainNs + "cols");
            for (var c = 0; c < maxCols; c++)
            {
                var idx = (c + 1).ToString(CultureInfo.InvariantCulture);
                colsEl.Add(new XElement(MainNs + "col",
                    new XAttribute("min", idx),
                    new XAttribute("max", idx),
                    new XAttribute("width", colWidths[c].ToString("0.0", CultureInfo.InvariantCulture)),
                    new XAttribute("customWidth", "1")));
            }
            ws.Add(colsEl);

            // Rows & cells
            var sheetData = new XElement(MainNs + "sheetData");
            for (var rIdx = 0; rIdx < rows.Count; rIdx++)
            {
                var row = rows[rIdx];
                var rowNum = rIdx + 1;
                var rowEl = new XElement(MainNs + "row", new XAttribute("r", rowNum.ToString(CultureInfo.InvariantCulture)));
                if (row.Height.HasValue)
                {
                    rowEl.Add(new XAttribute("ht", row.Height.Value.ToString("0.0", CultureInfo.InvariantCulture)));
                    rowEl.Add(new XAttribute("customHeight", "1"));
                }

                for (var cIdx = 0; cIdx < row.Cells.Count; cIdx++)
                {
                    var cell = row.Cells[cIdx];
                    var cellRef = ColumnLetter(cIdx + 1) + rowNum.ToString(CultureInfo.InvariantCulture);
                    var cEl = new XElement(MainNs + "c",
                        new XAttribute("r", cellRef),
                        new XAttribute("s", cell.Style.ToString(CultureInfo.InvariantCulture)));

                    if (cell.Number.HasValue)
                    {
                        cEl.Add(new XAttribute("t", "n"));
                        cEl.Add(new XElement(MainNs + "v", cell.Number.Value.ToString(CultureInfo.InvariantCulture)));
                    }
                    else
                    {
                        var safeText = SanitizeXmlText(cell.Text);
                        cEl.Add(new XAttribute("t", "inlineStr"));
                        var tEl = new XElement(MainNs + "t", safeText);
                        if (safeText.Length > 0 && (char.IsWhiteSpace(safeText[0]) || char.IsWhiteSpace(safeText[safeText.Length - 1])))
                            tEl.Add(new XAttribute(XmlNs + "space", "preserve"));
                        cEl.Add(new XElement(MainNs + "is", tEl));
                    }

                    rowEl.Add(cEl);
                }

                sheetData.Add(rowEl);
            }
            ws.Add(sheetData);

            if (mergeBannerCols > 1)
            {
                ws.Add(new XElement(MainNs + "mergeCells",
                    new XAttribute("count", "1"),
                    new XElement(MainNs + "mergeCell",
                        new XAttribute("ref", "A1:" + ColumnLetter(mergeBannerCols) + "1"))));
            }

            if (autoFilterColCount > 0 && rows.Count > 0)
            {
                ws.Add(new XElement(MainNs + "autoFilter",
                    new XAttribute("ref", "A1:" + ColumnLetter(autoFilterColCount) + rows.Count.ToString(CultureInfo.InvariantCulture))));
            }

            return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), ws);
        }

        private static XDocument BuildContentTypesXml()
        {
            var root = new XElement(CtNs + "Types",
                new XElement(CtNs + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(CtNs + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                new XElement(CtNs + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
                new XElement(CtNs + "Override", new XAttribute("PartName", "/xl/styles.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml")));

            for (var i = 1; i <= SheetNames.Length; i++)
            {
                root.Add(new XElement(CtNs + "Override",
                    new XAttribute("PartName", "/xl/worksheets/sheet" + i.ToString(CultureInfo.InvariantCulture) + ".xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")));
            }

            return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), root);
        }

        private static XDocument BuildRootRelsXml()
        {
            return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(PkgRelNs + "Relationships",
                    new XElement(PkgRelNs + "Relationship",
                        new XAttribute("Id", "rId1"),
                        new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                        new XAttribute("Target", "xl/workbook.xml"))));
        }

        private static XDocument BuildWorkbookXml()
        {
            var sheets = new XElement(MainNs + "sheets");
            for (var i = 0; i < SheetNames.Length; i++)
            {
                var idx = (i + 1).ToString(CultureInfo.InvariantCulture);
                sheets.Add(new XElement(MainNs + "sheet",
                    new XAttribute("name", SheetNames[i]),
                    new XAttribute("sheetId", idx),
                    new XAttribute(RelNs + "id", "rId" + idx)));
            }

            return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(MainNs + "workbook",
                    new XAttribute(XNamespace.Xmlns + "r", RelNs.NamespaceName),
                    sheets));
        }

        private static XDocument BuildWorkbookRelsXml()
        {
            var rels = new XElement(PkgRelNs + "Relationships");
            for (var i = 1; i <= SheetNames.Length; i++)
            {
                rels.Add(new XElement(PkgRelNs + "Relationship",
                    new XAttribute("Id", "rId" + i.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                    new XAttribute("Target", "worksheets/sheet" + i.ToString(CultureInfo.InvariantCulture) + ".xml")));
            }
            rels.Add(new XElement(PkgRelNs + "Relationship",
                new XAttribute("Id", "rId" + (SheetNames.Length + 1).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles"),
                new XAttribute("Target", "styles.xml")));

            return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), rels);
        }

        private static XDocument BuildStylesXml()
        {
            // Fonts: 0=default, 1=banner(14pt bold white), 2=header(11pt bold white), 3=pass(bold green), 4=fail(bold red), 5=warn(bold amber), 6=kpiLabel(bold slate), 7=kpiVal(11pt bold ink)
            var fonts = new XElement(MainNs + "fonts", new XAttribute("count", "8"),
                MakeFont(11, false, "FF0F172A"),
                MakeFont(14, true, "FFFFFFFF"),
                MakeFont(11, true, "FFFFFFFF"),
                MakeFont(11, true, "FF065F46"),
                MakeFont(11, true, "FF991B1B"),
                MakeFont(11, true, "FF92400E"),
                MakeFont(11, true, "FF475569"),
                MakeFont(11, true, "FF0F172A"));

            // Fills: 0=none, 1=gray125 (MANDATORY Excel reserved slots), 2=navy banner, 3=slate header, 4=zebra, 5=pass green, 6=fail red, 7=warn amber, 8=kpi label bg
            var fills = new XElement(MainNs + "fills", new XAttribute("count", "9"),
                new XElement(MainNs + "fill", new XElement(MainNs + "patternFill", new XAttribute("patternType", "none"))),
                new XElement(MainNs + "fill", new XElement(MainNs + "patternFill", new XAttribute("patternType", "gray125"))),
                MakeSolidFill("FF0F2942"),
                MakeSolidFill("FF1E3A5F"),
                MakeSolidFill("FFF8FAFC"),
                MakeSolidFill("FFD1FAE5"),
                MakeSolidFill("FFFEE2E2"),
                MakeSolidFill("FFFEF3C7"),
                MakeSolidFill("FFF1F5F9"));

            var borders = new XElement(MainNs + "borders", new XAttribute("count", "2"),
                new XElement(MainNs + "border",
                    new XElement(MainNs + "left"), new XElement(MainNs + "right"),
                    new XElement(MainNs + "top"), new XElement(MainNs + "bottom"), new XElement(MainNs + "diagonal")),
                new XElement(MainNs + "border",
                    MakeBorderSide("left", "FFCBD5E1"),
                    MakeBorderSide("right", "FFCBD5E1"),
                    MakeBorderSide("top", "FFCBD5E1"),
                    MakeBorderSide("bottom", "FFCBD5E1"),
                    new XElement(MainNs + "diagonal")));

            var cellStyleXfs = new XElement(MainNs + "cellStyleXfs", new XAttribute("count", "1"),
                new XElement(MainNs + "xf", new XAttribute("numFmtId", "0"), new XAttribute("fontId", "0"), new XAttribute("fillId", "0"), new XAttribute("borderId", "0")));

            var cellXfs = new XElement(MainNs + "cellXfs", new XAttribute("count", "11"),
                MakeXf(0, 0, 0, null),         // 0 Default
                MakeXf(1, 2, 0, "left"),       // 1 Banner
                MakeXf(2, 3, 1, "left"),       // 2 Header
                MakeXf(0, 0, 1, "left"),       // 3 Body
                MakeXf(0, 4, 1, "left"),       // 4 Zebra
                MakeXf(3, 5, 1, "center"),     // 5 Pass
                MakeXf(4, 6, 1, "center"),     // 6 Fail
                MakeXf(5, 7, 1, "center"),     // 7 Warn
                MakeXf(0, 0, 1, "right"),      // 8 Num
                MakeXf(6, 8, 1, "left"),       // 9 KpiLabel
                MakeXf(7, 0, 1, "left"));      // 10 KpiValue

            return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(MainNs + "styleSheet", fonts, fills, borders, cellStyleXfs, cellXfs));
        }

        private static XElement MakeFont(int size, bool bold, string argb)
        {
            var el = new XElement(MainNs + "font");
            if (bold) el.Add(new XElement(MainNs + "b"));
            el.Add(new XElement(MainNs + "sz", new XAttribute("val", size.ToString(CultureInfo.InvariantCulture))));
            el.Add(new XElement(MainNs + "color", new XAttribute("rgb", argb)));
            el.Add(new XElement(MainNs + "name", new XAttribute("val", "Calibri")));
            return el;
        }

        private static XElement MakeSolidFill(string argb)
        {
            return new XElement(MainNs + "fill",
                new XElement(MainNs + "patternFill",
                    new XAttribute("patternType", "solid"),
                    new XElement(MainNs + "fgColor", new XAttribute("rgb", argb)),
                    new XElement(MainNs + "bgColor", new XAttribute("indexed", "64"))));
        }

        private static XElement MakeBorderSide(string side, string argb)
        {
            return new XElement(MainNs + side,
                new XAttribute("style", "thin"),
                new XElement(MainNs + "color", new XAttribute("rgb", argb)));
        }

        private static XElement MakeXf(int fontId, int fillId, int borderId, string hAlign)
        {
            var xf = new XElement(MainNs + "xf",
                new XAttribute("numFmtId", "0"),
                new XAttribute("fontId", fontId.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("fillId", fillId.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("borderId", borderId.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("xfId", "0"),
                new XAttribute("applyFont", "1"),
                new XAttribute("applyFill", fillId > 0 ? "1" : "0"),
                new XAttribute("applyBorder", borderId > 0 ? "1" : "0"));

            if (!string.IsNullOrEmpty(hAlign))
            {
                xf.Add(new XAttribute("applyAlignment", "1"));
                xf.Add(new XElement(MainNs + "alignment",
                    new XAttribute("horizontal", hAlign),
                    new XAttribute("vertical", "center")));
            }
            return xf;
        }

        private static void AddXmlEntry(ZipArchive zip, string entryName, XDocument doc)
        {
            var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using (var stream = entry.Open())
            using (var writer = XmlWriter.Create(stream, new XmlWriterSettings
            {
                Encoding = Utf8NoBom,
                Indent = false,
                OmitXmlDeclaration = false
            }))
            {
                doc.Save(writer);
            }
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------
        private static string ColumnLetter(int col1Based)
        {
            var sb = new StringBuilder(4);
            var n = col1Based;
            while (n > 0)
            {
                n--;
                sb.Insert(0, (char)('A' + (n % 26)));
                n /= 26;
            }
            return sb.ToString();
        }

        private static string SanitizeXmlText(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            StringBuilder sb = null;
            for (var i = 0; i < raw.Length; i++)
            {
                var ch = raw[i];
                var valid = ch == 0x09 || ch == 0x0A || ch == 0x0D || (ch >= 0x20 && ch <= 0xD7FF) || (ch >= 0xE000 && ch <= 0xFFFD);
                if (!valid)
                {
                    if (sb == null)
                    {
                        sb = new StringBuilder(raw.Length);
                        sb.Append(raw, 0, i);
                    }
                    continue;
                }
                if (sb != null) sb.Append(ch);
            }
            return sb != null ? sb.ToString() : raw;
        }

        private static List<AuditSignal> DeduplicateSignals(List<AuditSignal> signals)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<AuditSignal>();
            if (signals == null) return list;
            foreach (var s in signals)
            {
                if (string.IsNullOrEmpty(s.NormalizedTag)) continue;
                if (seen.Add(s.NormalizedTag)) list.Add(s);
            }
            return list;
        }

        private static List<string> BuildDisciplineLabels(AuditReport report, IList<LoadedManifest> targets)
        {
            if (report.Disciplines != null && report.Disciplines.Count == targets.Count)
                return report.Disciplines.Select(d => d.Discipline ?? "target").ToList();

            var list = new List<string>(targets.Count);
            foreach (var t in targets)
                list.Add(string.IsNullOrWhiteSpace(t.Discipline) ? "target" : t.Discipline);
            return list;
        }

        private static int DirectionSortKey(string dir)
        {
            switch (dir)
            {
                case "DI": return 1;
                case "DO": return 2;
                case "AI": return 3;
                case "AO": return 4;
                case "IN": return 5;
                case "OUT": return 6;
                case "MEM": return 7;
                default: return 8;
            }
        }

        private static string ShortRuleLabel(string rule)
        {
            switch ((rule ?? string.Empty).ToLowerInvariant())
            {
                case "address-mismatch": return "endereço";
                case "direction-mismatch": return "direção";
                case "datatype-mismatch": return "tipo";
                case "duplicate-tag": return "tag duplicado";
                case "duplicate-address": return "endereço duplicado";
                default: return rule ?? "divergência";
            }
        }

        private static string RecommendAction(string rule)
        {
            switch ((rule ?? string.Empty).ToLowerInvariant())
            {
                case "missing-in-discipline":
                    return "Adicionar tag ausente na disciplina alvo (ou usar 'codyte convert' para gerar scaffolding) e reauditar.";
                case "address-mismatch":
                    return "Alinhar endereço de hardware/PLC (%I/%Q) entre o projeto elétrico/PLC e a especificação baseline.";
                case "direction-mismatch":
                    return "Corrigir direção do sinal (DI/DO/AI/AO) — verificar borneira, cartão I/O e sentido de leitura/escrita.";
                case "datatype-mismatch":
                    return "Padronizar tipo de dado (BOOL/INT/DINT/REAL) entre PLC e SCADA/esquemático para evitar falha de escala.";
                case "duplicate-tag":
                    return "Remover ou renomear declaração duplicada do tag na disciplina indicada.";
                case "duplicate-address":
                    return "Verificar conflito de endereçamento físico compartilhado por múltiplos tags no mesmo cartão/PLC.";
                case "orphan-in-discipline":
                    return "Confirmar se o tag extra é reserva/interno ou adicioná-lo à especificação baseline (as-built).";
                default:
                    return "Revisar divergência com a equipe de engenharia antes do FAT.";
            }
        }
    }
}
