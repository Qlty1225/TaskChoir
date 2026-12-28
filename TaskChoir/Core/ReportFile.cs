using System.IO;
using System.Net;
using System.Text;
using static TaskChoir.Words;

namespace TaskChoir;

internal enum ReportFormat { Markdown, Text, Word, Html }

internal static class ReportFile
{
    internal static string Suffix(this ReportFormat format) => format switch
    {
        ReportFormat.Markdown => ".md", ReportFormat.Text => ".txt", ReportFormat.Word => ".docx",
        ReportFormat.Html => ".html", _ => throw new ArgumentOutOfRangeException(nameof(format))
    };
    internal static string Label(this ReportFormat format) => format switch
    {
        ReportFormat.Markdown => "Markdown", ReportFormat.Text => T("纯文本", "Plain text"),
        ReportFormat.Word => T("Word 文档", "Word document"), ReportFormat.Html => T("独立网页", "Offline HTML"),
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    internal static void Save(string path, ReportFormat format, string text)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(format.Suffix(), StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).Contains(':') || string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException(T("请核对保存位置、文件扩展名和导出内容。", "Check the save location, extension and content."));
        SaveBinary(path, format.Suffix(), output =>
        {
            if (format == ReportFormat.Word) WordReport.Write(output, text);
            else
            {
                using var writer = new StreamWriter(output, new UTF8Encoding(false, true), leaveOpen: true);
                if (format == ReportFormat.Html) Html(writer, text);
                else writer.Write(text);
            }
        });
    }

    internal static void SaveBinary(string path, string extension, Action<Stream> write)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).Contains(':')) throw new InvalidDataException(T("请检查文件路径。", "Check the destination."));
        path = Path.GetFullPath(path);
        bool exists = File.Exists(path);
        if (exists && (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly)) != 0)
            throw new InvalidDataException(T("不能覆盖链接或只读文件。请选择其他名称。", "Choose a new name. Cannot replace a link or read-only file."));
        var temp = Path.Combine(Path.GetDirectoryName(path)!, ".taskchoir-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool created = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                write(output);
                output.Flush(true);
            }
            if (exists) File.Replace(temp, path, null);
            else File.Move(temp, path);
            created = false;
        }
        finally { if (created) File.Delete(temp); }
    }

    private static void Html(TextWriter output, string text)
    {
        var figure = ReplyFigure.Read(text);
        string images = figure == null ? "" : ";img-src data:";
        output.WriteLine("<!doctype html>");
        output.WriteLine(Zh ? """<html lang="zh-CN">""" : """<html lang="en">""");
        output.WriteLine($"""
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none';style-src 'unsafe-inline';base-uri 'none';form-action 'none'{images}">
            <title>TaskChoir</title>
            """);
        output.WriteLine("""
            <style>
            *{box-sizing:border-box}body{margin:0;background:#f1f3f9;color:#20263e;font:16px/1.75 "Segoe UI","Microsoft YaHei UI",sans-serif}
            main{max-width:900px;margin:3rem auto;background:white;border-radius:14px;border-top:6px solid #6252d9;padding:clamp(18px,6vw,68px);box-shadow:0 5px 26px #2120490a;overflow-wrap:anywhere}
            h1,h2,h3{line-height:1.35;margin:1.2em 0 .5em;break-after:avoid}h1{font-size:1.85em;letter-spacing:-.025em}
            h2{font-size:1.36em;color:#4639ab}h3{font-size:1.12em}main>:first-child{margin-top:0}
            p,blockquote,pre,td,th{white-space:pre-wrap}p{margin:.38em 0}.bullet{padding-left:1.3em;text-indent:-1.3em}
            blockquote{border-left:3px solid #6554d9;padding:.4em 1em;margin:.7em 0;background:#f6f5ff}
            .equation{color:#343265;background:#f5f6fc;padding:.25em .75em;font-variant-numeric:tabular-nums}
            hr{border:0;border-top:1px solid #d9deeb;margin:1.4em 0}
            pre,code{font: .92em/1.55 Consolas,monospace;background:#f2f4f9;border-radius:5px}
            code{padding:.05em .25em}pre{padding:1em;margin:.75em 0;tab-size:4}
            table{width:100%;border-collapse:collapse;margin:1em 0;font-size:.95em;font-variant-numeric:tabular-nums}
            .wide{overflow-x:auto;margin:1em 0}.wide table{display:table;margin:0}
            .wide th,.wide td{min-width:6em}.wide th:first-child,.wide td:first-child{position:sticky;left:0;background:#f2f1ff}
            .right{text-align:right}.center{text-align:center}
            th,td{border:1px solid #dce0ec;text-align:left;padding:.52em .75em;vertical-align:top}
            th{background:#ece9ff;color:#352d80}tbody tr:nth-child(even){background:#f8f9fc}tr{break-inside:avoid}
            @media(max-width:900px){main{margin:0;border-radius:0}table{display:block;overflow-x:auto}}
            @media print{body{background:white;font-size:11pt}main{margin:0;padding:0;box-shadow:none;border:0}table{display:table}}
            @media print{.wide{overflow:visible}.wide table{font-size:9pt}.wide th,.wide td{min-width:0;padding:.3em}.wide th:first-child,.wide td:first-child{position:static}}
            </style>
            </head>
            <body><main>
            """);
        if (figure == null) HtmlContent(output, text);
        else
        {
            HtmlContent(output, figure.Before);
            string alt = T("报告插图", "Report figure");
            output.Write($"""<img style="display:block;max-width:100%;height:auto;max-height:90vh;object-fit:contain;margin:1em auto;break-inside:avoid" alt="{alt}" src="data:image/png;base64,""");
            output.Write(Convert.ToBase64String(NativeImage.Encode(figure.Image)));
            output.WriteLine("\">");
            HtmlContent(output, figure.After);
        }
        output.WriteLine("</main></body></html>");
    }

    private static void HtmlContent(TextWriter output, string text)
    {
        void Inline(string value)
        {
            foreach (var span in PaperLayout.Spans(value))
            {
                string token = WebUtility.HtmlEncode(span.Text);
                output.Write(span.Code ? "<code>" + token + "</code>" : span.Strong ? "<strong>" + token + "</strong>" : token);
            }
        }
        bool code = false;
        foreach (var block in PaperLayout.Read(text))
        {
            if (block.Kind == PaperKind.Code)
            {
                if (code && block.StartsCode) { output.WriteLine("</pre>"); code = false; }
                if (!code) output.Write("<pre>");
                else output.Write('\n');
                // HTML ignores an initial line feed immediately after <pre>.
                if (!code && block.Text.Length == 0) output.Write("<span></span>");
                code = true;
                output.Write(WebUtility.HtmlEncode(block.Text));
                continue;
            }
            if (code) { output.WriteLine("</pre>"); code = false; }
            if (block.Cells is { } rows)
            {
                if (block.Wide) output.WriteLine("<div class=\"wide\" tabindex=\"0\">");
                output.WriteLine("<table><thead>");
                for (int r = 0; r < rows.Length; r++)
                {
                    if (r == 1) output.WriteLine("</thead><tbody>");
                    output.Write("<tr>");
                    for (int c = 0; c < rows[r].Length; c++)
                    {
                        output.Write(r == 0 ? "<th scope=\"col\"" : "<td");
                        if (block.Align?[c] is "right" or "center") output.Write($" class=\"{block.Align[c]}\"");
                        output.Write('>');
                        Inline(rows[r][c]);
                        output.Write(r == 0 ? "</th>" : "</td>");
                    }
                    output.WriteLine("</tr>");
                }
                output.WriteLine(rows.Length == 1 ? "</thead></table>" : "</tbody></table>");
                if (block.Wide) output.WriteLine("</div>");
                continue;
            }
            if (block.Kind == PaperKind.Rule) { output.WriteLine("<hr>"); continue; }
            string tag = block.Kind switch
            {
                PaperKind.Title => "h1", PaperKind.Section => "h2", PaperKind.Subheading => "h3",
                PaperKind.Quote => "blockquote", _ => "p"
            };
            output.Write(block.Kind switch
            {
                PaperKind.Bullet => """<p class="bullet">""",
                PaperKind.Equation => """<p class="equation">""",
                _ => "<" + tag + ">"
            });
            if (block.Text.Length == 0) output.Write("<br>"); else Inline(block.Text);
            output.WriteLine("</" + tag + ">");
        }
        if (code) output.WriteLine("</pre>");
    }
}
