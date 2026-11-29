using System.Net;
using System.Text;
using System.Text.Json;
using NetX12.Diagnostics;
using NetX12.Model;

namespace NetX12.Reporting;

public static class X12DiagnosticJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
    };

    public static string Serialize(IEnumerable<X12Diagnostic> diagnostics) =>
        JsonSerializer.Serialize(diagnostics, Options);
}

public static class X12HtmlReport
{
    public static string Create(
        X12Document document,
        IEnumerable<X12Diagnostic>? diagnostics = null,
        string title = "NetX12 report")
    {
        ArgumentNullException.ThrowIfNull(document);
        var bySegment = (diagnostics ?? document.Diagnostics)
            .GroupBy(static diagnostic => diagnostic.Location.SegmentIndex)
            .ToDictionary(static group => group.Key, static group => group.ToArray());
        var html = new StringBuilder(
            "<!doctype html><html><head><meta charset=\"utf-8\"><style>" +
            "body{font-family:system-ui;margin:2rem}table{border-collapse:collapse;width:100%}" +
            "td,th{border:1px solid #ccc;padding:.4rem;text-align:left}.error{background:#fee}" +
            ".warning{background:#fff8dd}code{white-space:pre-wrap}</style></head><body>");
        html.Append("<h1>").Append(WebUtility.HtmlEncode(title)).Append("</h1>");
        html.Append("<table><thead><tr><th>#</th><th>Segment</th><th>Diagnostics</th></tr></thead><tbody>");
        foreach (var segment in document.Segments())
        {
            bySegment.TryGetValue(segment.Location.SegmentIndex, out var segmentDiagnostics);
            var severity = segmentDiagnostics?.Max(static diagnostic => diagnostic.Severity);
            var css = severity switch
            {
                X12DiagnosticSeverity.Error => "error",
                X12DiagnosticSeverity.Warning => "warning",
                _ => string.Empty,
            };
            html.Append("<tr class=\"").Append(css).Append("\"><td>")
                .Append(segment.Location.SegmentIndex)
                .Append("</td><td><code>")
                .Append(WebUtility.HtmlEncode(
                    segment.Tag + "*" + string.Join("*", segment.Elements.Select(static value => value.Value))))
                .Append("</code></td><td>")
                .Append(WebUtility.HtmlEncode(string.Join(
                    "; ",
                    segmentDiagnostics?.Select(static diagnostic =>
                        $"{diagnostic.Code}: {diagnostic.Message}") ?? [])))
                .Append("</td></tr>");
        }

        return html.Append("</tbody></table></body></html>").ToString();
    }
}
