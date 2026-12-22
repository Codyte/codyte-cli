using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;

namespace Start.Cli.Commands
{
    /// <summary>
    /// Generates a self-contained, zero-CDN offline HTML5 report for factory FAT review.
    /// Every dynamic value is HTML-encoded to prevent XSS.
    /// </summary>
    internal static class AuditHtmlReport
    {
        public static string Render(AuditReport report)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            var s = report.Summary ?? new AuditSummary();
            var disciplines = report.Disciplines ?? new List<DisciplineAuditSummary>();
            var findings = report.Findings ?? new List<AuditFinding>();

            var distinctDisciplines = findings
                .Select(f => f.Discipline ?? string.Empty)
                .Where(d => !string.IsNullOrEmpty(d))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var distinctRules = findings
                .Select(f => f.Rule ?? string.Empty)
                .Where(r => !string.IsNullOrEmpty(r))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(r => r, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var statusLabel = report.Passed ? "PASS" : "FAIL";
            var statusClass = report.Passed ? "badge-pass" : "badge-fail";
            var generatedUtc = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);

            var sb = new StringBuilder(16384);
            sb.AppendLine("<!DOCTYPE html>");
            sb.AppendLine("<html lang=\"en\">");
            sb.AppendLine("<head>");
            sb.AppendLine("<meta charset=\"utf-8\">");
            sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
            sb.Append("<title>START Automacao — I/O Audit Report (").Append(Esc(s.BaselineProject ?? "io-manifest/v1")).AppendLine(")</title>");
            sb.AppendLine("<style>");
            sb.AppendLine(":root{--bg:#f4f6f9;--card:#ffffff;--ink:#0f172a;--muted:#475569;--border:#cbd5e1;--brand:#0f2942;--accent:#0284c7;--pass:#059669;--pass-bg:#ecfdf5;--fail:#dc2626;--fail-bg:#fef2f2;--warn:#d97706;--warn-bg:#fffbeb;}");
            sb.AppendLine("*{box-sizing:border-box;}");
            sb.AppendLine("body{margin:0;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,Helvetica,Arial,sans-serif;background:var(--bg);color:var(--ink);line-height:1.45;}");
            sb.AppendLine("header{background:var(--brand);color:#fff;padding:24px 28px;border-bottom:4px solid var(--accent);}");
            sb.AppendLine(".head-row{max-width:1240px;margin:0 auto;display:flex;flex-wrap:wrap;justify-content:space-between;align-items:center;gap:12px;}");
            sb.AppendLine("header h1{margin:0;font-size:1.35rem;font-weight:700;letter-spacing:-0.01em;}");
            sb.AppendLine(".sub{margin:4px 0 0;color:#cbd5e1;font-size:0.86rem;}");
            sb.AppendLine(".badges{display:flex;gap:8px;align-items:center;flex-wrap:wrap;}");
            sb.AppendLine(".badge{display:inline-block;padding:4px 10px;border-radius:999px;font-size:0.78rem;font-weight:700;letter-spacing:0.03em;text-transform:uppercase;}");
            sb.AppendLine(".badge-pass{background:var(--pass);color:#fff;}");
            sb.AppendLine(".badge-fail{background:var(--fail);color:#fff;}");
            sb.AppendLine(".badge-meta{background:rgba(255,255,255,0.14);color:#e2e8f0;}");
            sb.AppendLine("main{max-width:1240px;margin:22px auto 40px;padding:0 20px;}");
            sb.AppendLine(".kpis{display:grid;grid-template-columns:repeat(auto-fit,minmax(180px,1fr));gap:14px;margin-bottom:22px;}");
            sb.AppendLine(".kpi{background:var(--card);border:1px solid var(--border);border-radius:10px;padding:16px 18px;}");
            sb.AppendLine(".kpi-label{font-size:0.78rem;color:var(--muted);text-transform:uppercase;letter-spacing:0.04em;font-weight:600;}");
            sb.AppendLine(".kpi-val{font-size:1.75rem;font-weight:700;margin-top:4px;font-variant-numeric:tabular-nums;}");
            sb.AppendLine(".kpi-err{color:var(--fail);}.kpi-warn{color:var(--warn);}.kpi-ok{color:var(--pass);}");
            sb.AppendLine("section{background:var(--card);border:1px solid var(--border);border-radius:10px;padding:18px 20px;margin-bottom:20px;}");
            sb.AppendLine("section h2{margin:0 0 14px;font-size:1.05rem;color:var(--brand);display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;}");
            sb.AppendLine("table{width:100%;border-collapse:collapse;font-size:0.86rem;}");
            sb.AppendLine("th,td{padding:9px 10px;border-bottom:1px solid #e2e8f0;text-align:left;vertical-align:top;}");
            sb.AppendLine("th{background:#f8fafc;color:var(--muted);font-weight:600;font-size:0.76rem;text-transform:uppercase;letter-spacing:0.03em;}");
            sb.AppendLine("tr:hover td{background:#f8fafc;}");
            sb.AppendLine(".mono{font-family:ui-monospace,SFMono-Regular,Menlo,Consolas,monospace;font-size:0.82rem;}");
            sb.AppendLine(".num{text-align:right;font-variant-numeric:tabular-nums;}");
            sb.AppendLine(".bar-wrap{display:flex;align-items:center;gap:8px;min-width:140px;}");
            sb.AppendLine(".bar-track{flex:1;height:10px;background:#e2e8f0;border-radius:999px;overflow:hidden;}");
            sb.AppendLine(".bar-fill{height:100%;border-radius:999px;}");
            sb.AppendLine(".bar-hi{background:var(--pass);}.bar-mid{background:var(--warn);}.bar-lo{background:var(--fail);}");
            sb.AppendLine(".sev{display:inline-block;padding:2px 8px;border-radius:6px;font-size:0.74rem;font-weight:700;text-transform:uppercase;}");
            sb.AppendLine(".sev-error{background:var(--fail-bg);color:var(--fail);border:1px solid #fecaca;}");
            sb.AppendLine(".sev-warning{background:var(--warn-bg);color:var(--warn);border:1px solid #fde68a;}");
            sb.AppendLine(".rule-pill{display:inline-block;padding:2px 7px;border-radius:5px;background:#f1f5f9;color:#334155;font-family:ui-monospace,Consolas,monospace;font-size:0.76rem;}");
            sb.AppendLine(".filters{display:flex;flex-wrap:wrap;gap:10px;margin-bottom:14px;align-items:center;}");
            sb.AppendLine(".filters select,.filters input{padding:7px 10px;border:1px solid var(--border);border-radius:6px;font-size:0.85rem;background:#fff;color:var(--ink);}");
            sb.AppendLine(".filters input{min-width:220px;flex:1;}");
            sb.AppendLine(".count-note{font-size:0.82rem;color:var(--muted);font-weight:500;}");
            sb.AppendLine(".empty{padding:24px;text-align:center;color:var(--pass);background:var(--pass-bg);border-radius:8px;font-weight:600;}");
            sb.AppendLine("footer{max-width:1240px;margin:0 auto 28px;padding:0 20px;font-size:0.78rem;color:var(--muted);display:flex;justify-content:space-between;flex-wrap:wrap;gap:8px;}");
            sb.AppendLine("@media print{header{background:#0f2942 !important;-webkit-print-color-adjust:exact;print-color-adjust:exact;}.filters{display:none;}body{background:#fff;}section,.kpi{break-inside:avoid;}}");
            sb.AppendLine("</style>");
            sb.AppendLine("</head>");
            sb.AppendLine("<body>");

            // Header
            sb.AppendLine("<header><div class=\"head-row\">");
            sb.AppendLine("<div>");
            sb.AppendLine("<h1>START Automacao — Cross-Discipline I/O Audit Report</h1>");
            sb.Append("<p class=\"sub\">Baseline: <strong>").Append(Esc(s.BaselineDiscipline)).Append("</strong> &middot; Project: <strong>")
              .Append(Esc(s.BaselineProject)).Append("</strong> &middot; File: <span class=\"mono\">")
              .Append(Esc(s.BaselineFile)).AppendLine("</span></p>");
            sb.AppendLine("</div>");
            sb.AppendLine("<div class=\"badges\">");
            sb.Append("<span class=\"badge ").Append(statusClass).Append("\">").Append(statusLabel).AppendLine("</span>");
            sb.Append("<span class=\"badge badge-meta\">").Append(Esc(report.Contract ?? AuditEngine.ContractId)).AppendLine("</span>");
            sb.Append("<span class=\"badge badge-meta\">").Append(Esc(generatedUtc)).AppendLine("</span>");
            sb.AppendLine("</div>");
            sb.AppendLine("</div></header>");

            sb.AppendLine("<main>");

            // KPI Cards
            sb.AppendLine("<div class=\"kpis\">");
            AppendKpi(sb, "Baseline Signals", s.BaselineSignals.ToString(CultureInfo.InvariantCulture), "");
            AppendKpi(sb, "Disciplines Compared", s.DisciplinesCompared.ToString(CultureInfo.InvariantCulture), "");
            var matchCls = s.OverallMatchPct >= 95.0 ? "kpi-ok" : (s.OverallMatchPct >= 75.0 ? "kpi-warn" : "kpi-err");
            AppendKpi(sb, "Overall Match", s.OverallMatchPct.ToString("0.0", CultureInfo.InvariantCulture) + "%", matchCls);
            AppendKpi(sb, "Errors", s.ErrorCount.ToString(CultureInfo.InvariantCulture), s.ErrorCount > 0 ? "kpi-err" : "kpi-ok");
            AppendKpi(sb, "Warnings", s.WarningCount.ToString(CultureInfo.InvariantCulture), s.WarningCount > 0 ? "kpi-warn" : "");
            sb.AppendLine("</div>");

            // Per-Discipline Coverage Table
            sb.AppendLine("<section>");
            sb.AppendLine("<h2>Discipline Coverage</h2>");
            if (disciplines.Count == 0)
            {
                sb.AppendLine("<p class=\"count-note\">Single-manifest self-audit (no target disciplines compared).</p>");
            }
            else
            {
                sb.AppendLine("<div style=\"overflow-x:auto;\"><table>");
                sb.AppendLine("<thead><tr><th>Discipline</th><th>Source File</th><th class=\"num\">Signals</th><th class=\"num\">Matched</th><th class=\"num\">Missing</th><th class=\"num\">Orphans</th><th class=\"num\">Mismatches</th><th class=\"num\">Errors</th><th class=\"num\">Warnings</th><th>Coverage</th></tr></thead>");
                sb.AppendLine("<tbody>");
                foreach (var d in disciplines)
                {
                    var pct = Math.Max(0.0, Math.Min(100.0, d.CoveragePct));
                    var barCls = pct >= 95.0 ? "bar-hi" : (pct >= 75.0 ? "bar-mid" : "bar-lo");
                    sb.Append("<tr>")
                      .Append("<td><strong>").Append(Esc(d.Discipline)).Append("</strong></td>")
                      .Append("<td class=\"mono\">").Append(Esc(d.SourceFile)).Append("</td>")
                      .Append("<td class=\"num\">").Append(d.SignalCount.ToString(CultureInfo.InvariantCulture)).Append("</td>")
                      .Append("<td class=\"num\">").Append(d.MatchedCount.ToString(CultureInfo.InvariantCulture)).Append("</td>")
                      .Append("<td class=\"num\">").Append(d.MissingCount.ToString(CultureInfo.InvariantCulture)).Append("</td>")
                      .Append("<td class=\"num\">").Append(d.OrphanCount.ToString(CultureInfo.InvariantCulture)).Append("</td>")
                      .Append("<td class=\"num\">").Append(d.MismatchCount.ToString(CultureInfo.InvariantCulture)).Append("</td>")
                      .Append("<td class=\"num\">").Append(d.ErrorCount.ToString(CultureInfo.InvariantCulture)).Append("</td>")
                      .Append("<td class=\"num\">").Append(d.WarningCount.ToString(CultureInfo.InvariantCulture)).Append("</td>")
                      .Append("<td><div class=\"bar-wrap\"><div class=\"bar-track\"><div class=\"bar-fill ").Append(barCls)
                      .Append("\" style=\"width:").Append(pct.ToString("0.0", CultureInfo.InvariantCulture)).Append("%\"></div></div><span class=\"mono\">")
                      .Append(pct.ToString("0.0", CultureInfo.InvariantCulture)).Append("%</span></div></td>")
                      .AppendLine("</tr>");
                }
                sb.AppendLine("</tbody></table></div>");
            }
            sb.AppendLine("</section>");

            // Findings Table
            sb.AppendLine("<section>");
            sb.Append("<h2>Findings <span id=\"finding-count\" class=\"count-note\">Showing ")
              .Append(findings.Count.ToString(CultureInfo.InvariantCulture)).Append(" of ")
              .Append(findings.Count.ToString(CultureInfo.InvariantCulture)).AppendLine(" findings</span></h2>");

            if (findings.Count == 0)
            {
                sb.AppendLine("<div class=\"empty\">All disciplines match baseline with zero findings.</div>");
            }
            else
            {
                sb.AppendLine("<div class=\"filters\">");
                sb.AppendLine("<select id=\"f-sev\" aria-label=\"Filter by severity\"><option value=\"\">All severities</option><option value=\"error\">Error</option><option value=\"warning\">Warning</option></select>");
                sb.Append("<select id=\"f-disc\" aria-label=\"Filter by discipline\"><option value=\"\">All disciplines</option>");
                foreach (var d in distinctDisciplines)
                    sb.Append("<option value=\"").Append(Esc(d.ToLowerInvariant())).Append("\">").Append(Esc(d)).Append("</option>");
                sb.AppendLine("</select>");
                sb.Append("<select id=\"f-rule\" aria-label=\"Filter by rule\"><option value=\"\">All rules</option>");
                foreach (var r in distinctRules)
                    sb.Append("<option value=\"").Append(Esc(r.ToLowerInvariant())).Append("\">").Append(Esc(r)).Append("</option>");
                sb.AppendLine("</select>");
                sb.AppendLine("<input id=\"f-search\" type=\"search\" placeholder=\"Search tag, address, or message...\" aria-label=\"Search findings\">");
                sb.AppendLine("</div>");

                sb.AppendLine("<div style=\"overflow-x:auto;\"><table id=\"findings-table\">");
                sb.AppendLine("<thead><tr><th>Severity</th><th>Discipline</th><th>Rule</th><th>Tag</th><th>Baseline</th><th>Actual</th><th>Message</th></tr></thead>");
                sb.AppendLine("<tbody>");
                foreach (var f in findings)
                {
                    var sev = (f.Severity ?? "warning").ToLowerInvariant();
                    var sevCls = sev == "error" ? "sev-error" : "sev-warning";
                    sb.Append("<tr data-sev=\"").Append(Esc(sev))
                      .Append("\" data-disc=\"").Append(Esc((f.Discipline ?? string.Empty).ToLowerInvariant()))
                      .Append("\" data-rule=\"").Append(Esc((f.Rule ?? string.Empty).ToLowerInvariant()))
                      .Append("\">")
                      .Append("<td><span class=\"sev ").Append(sevCls).Append("\">").Append(Esc(sev)).Append("</span></td>")
                      .Append("<td><strong>").Append(Esc(f.Discipline)).Append("</strong></td>")
                      .Append("<td><span class=\"rule-pill\">").Append(Esc(f.Rule)).Append("</span></td>")
                      .Append("<td class=\"mono\">").Append(Esc(f.Tag)).Append("</td>")
                      .Append("<td class=\"mono\">").Append(Esc(f.Baseline ?? "—")).Append("</td>")
                      .Append("<td class=\"mono\">").Append(Esc(f.Actual ?? "—")).Append("</td>")
                      .Append("<td>").Append(Esc(f.Message)).Append("</td>")
                      .AppendLine("</tr>");
                }
                sb.AppendLine("</tbody></table></div>");
            }

            sb.AppendLine("</section>");
            sb.AppendLine("</main>");

            sb.AppendLine("<footer>");
            sb.Append("<span>Generated by Codyte CLI Hub (codyte audit) v").Append(Esc(Catalog.HubVersion)).AppendLine(" &middot; START Automacao</span>");
            sb.AppendLine("<span>Self-contained offline FAT report (zero external CDN)</span>");
            sb.AppendLine("</footer>");

            if (findings.Count > 0)
            {
                sb.AppendLine("<script>");
                sb.AppendLine("(function(){");
                sb.AppendLine("var sev=document.getElementById('f-sev'),disc=document.getElementById('f-disc'),rule=document.getElementById('f-rule'),q=document.getElementById('f-search'),cnt=document.getElementById('finding-count');");
                sb.AppendLine("var rows=Array.prototype.slice.call(document.querySelectorAll('#findings-table tbody tr'));");
                sb.AppendLine("function apply(){var s=sev.value,d=disc.value,r=rule.value,t=(q.value||'').trim().toLowerCase(),shown=0;");
                sb.AppendLine("for(var i=0;i<rows.length;i++){var tr=rows[i];var ok=(!s||tr.getAttribute('data-sev')===s)&&(!d||tr.getAttribute('data-disc')===d)&&(!r||tr.getAttribute('data-rule')===r)&&(!t||tr.textContent.toLowerCase().indexOf(t)!==-1);tr.style.display=ok?'':'none';if(ok)shown++;}");
                sb.AppendLine("cnt.textContent='Showing '+shown+' of '+rows.length+' findings';}");
                sb.AppendLine("sev.addEventListener('change',apply);disc.addEventListener('change',apply);rule.addEventListener('change',apply);q.addEventListener('input',apply);");
                sb.AppendLine("})();");
                sb.AppendLine("</script>");
            }

            sb.AppendLine("</body>");
            sb.AppendLine("</html>");
            return sb.ToString();
        }

        private static void AppendKpi(StringBuilder sb, string label, string value, string valueClass)
        {
            sb.Append("<div class=\"kpi\"><div class=\"kpi-label\">").Append(Esc(label))
              .Append("</div><div class=\"kpi-val");
            if (!string.IsNullOrEmpty(valueClass))
                sb.Append(' ').Append(valueClass);
            sb.Append("\">").Append(Esc(value)).AppendLine("</div></div>");
        }

        private static string Esc(string value)
        {
            return WebUtility.HtmlEncode(value ?? string.Empty);
        }
    }
}
