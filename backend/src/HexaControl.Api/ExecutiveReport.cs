using System.Net;
using System.Text;
using HexaControl.Core;

namespace HexaControl.Api;

/// <summary>Print-ready, branded executive report as plain HTML (server PDF can come later).</summary>
public static class ExecutiveReport
{
    public static string Render(Tenant tenant, Posture posture, Plan plan)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        var sb = new StringBuilder();
        sb.Append("""
<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>HexaControl 360 – Executive report</title>
<style>
body{font-family:"Segoe UI",Aptos,Arial,sans-serif;color:#10243a;margin:24px;-webkit-print-color-adjust:exact;print-color-adjust:exact}
h1 span{color:#1267b3}.banner{background:#fff4e0;border:1px solid #f0d9ab;padding:8px 12px;border-radius:8px;font-size:13px}
table{width:100%;border-collapse:collapse;margin:8px 0 20px}th,td{text-align:left;padding:8px;border-bottom:1px solid #d9e4ef;font-size:13px}
.score{font-size:40px;font-weight:800;color:#1267b3}.muted{color:#5f7187;font-size:12px}
section{break-inside:avoid}@page{size:A4;margin:16mm}
</style></head><body>
<h1>Hexa<span>Control 360</span> – Executive report</h1>
""");
        sb.Append($"<p class=\"banner\">Synthetic demo data ({E(tenant.TenantName)}). Recommendations only; administrator review required. No production change is made.</p>");
        sb.Append($"<section><div class=\"score\">{posture.OverallScore}<span class=\"muted\"> Overall posture / 100 · {posture.PrioritizedGaps} prioritized gaps</span></div>");
        sb.Append("<table><tr><th>Workload</th><th>Score</th><th>Improvements</th></tr>");
        foreach (var w in posture.Workloads) sb.Append($"<tr><td>{E(w.Label)}</td><td>{w.Score}%</td><td>{w.Improvements}</td></tr>");
        sb.Append("</table></section><section><h2>Priority improvements</h2><table><tr><th>Improvement</th><th>Detail</th><th>Severity</th></tr>");
        foreach (var p in posture.Priorities) sb.Append($"<tr><td>{E(p.Title)}</td><td>{E(p.Detail)}</td><td>{E(p.Severity)}</td></tr>");
        sb.Append("</table></section><section><h2>Roadmap</h2><table><tr><th>#</th><th>Improvement</th><th>Risk</th><th>Effort</th><th>Status</th><th>When</th></tr>");
        foreach (var i in plan.Items)
            sb.Append($"<tr><td>{i.Priority}</td><td>{E(i.Title)}</td><td>{E(i.Risk)}</td><td>{E(i.Effort)}</td><td>{E(i.Status)}</td><td>{E(i.Bucket)}</td></tr>");
        sb.Append("</table></section></body></html>");
        return sb.ToString();
    }
}
