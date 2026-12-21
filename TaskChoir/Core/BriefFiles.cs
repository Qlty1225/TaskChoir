using System.IO;
using System.Text;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed record BriefFiles(string Addition, string[] Names, int Total, bool Sensitive)
{
    internal const string TextExtensions = "*.txt;*.md;*.csv;*.json;*.tsv;*.log;*.cs;*.js;*.py;*.r;*.yml;*.yaml;*.xml;*.html;*.ts;*.css;*.sql;*.jsonl;*.mdx";
    internal const string OfficeExtensions = "*.docx;*.xlsx;*.pptx";
    internal const string Extensions = TextExtensions + ";" + OfficeExtensions;
    internal const int PreviewLimit = 512000;
    private static readonly HashSet<string> Types = Extensions.Split(';').Select(s => s[1..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Office = OfficeExtensions.Split(';').Select(s => s[1..]).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal bool WithOffice => Names.Any(file => Office.Contains(Path.GetExtension(file)));
    internal bool WithSheets => Names.Any(file => Path.GetExtension(file).Equals(".xlsx", StringComparison.OrdinalIgnoreCase));
    internal string[] GuessedEncoding { get; init; } = [];

    internal static BriefFiles Read(string brief, IReadOnlyList<string> files)
    {
        var batch = Preview(brief, files, CancellationToken.None);
        if (batch.Total > TextLimits.Brief)
            throw new InvalidDataException(T("任务与附件合计不能超过 64,000 字符。", "Text and files must fit 64,000 characters."));
        return batch;
    }

    internal static BriefFiles Preview(string brief, IReadOnlyList<string> files, CancellationToken cancel)
    {
        if (files.Count is < 1 or > 24)
            throw new InvalidDataException(T("请一次选择 1 到 24 个文件。", "Choose 1–24 files at a time."));
        var text = new StringBuilder();
        var names = new List<string>();
        var guessed = new List<string>();
        foreach (var file in files)
        {
            cancel.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(file) || !Types.Contains(Path.GetExtension(file)) ||
                (File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidDataException(T("请选择文本、DOCX、XLSX 或 PPTX 文件。不能添加目录或链接。", "Choose text, DOCX, XLSX or PPTX files. Folders and links are unsupported."));
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            var extension = Path.GetExtension(file);
            var name = Path.GetFileName(file);
            string content;
            try
            {
                if (Office.Contains(extension)) content = OfficeText.Extract(stream, extension, cancel);
                else
                {
                    content = PlainText(stream, out bool legacy);
                    if (legacy) guessed.Add(name);
                }
            }
            catch (InvalidDataException e)
            {
                throw new InvalidDataException(name + " · " + e.Message, e);
            }
            if (brief.Length + text.Length > 0) text.Append("\r\n\r\n");
            text.Append('[').Append(name).Append("]\r\n").Append(content);
            names.Add(name);
            if (text.Length > PreviewLimit)
                throw new InvalidDataException(T("预览内容超过 512,000 字符。请减少文件或先选取片段。",
                    "Preview exceeds 512,000 characters. Choose fewer files or shorter excerpts."));
        }
        cancel.ThrowIfCancellationRequested();
        var body = text.ToString();
        return new(body, names.ToArray(), brief.Length + body.Length, SensitiveText.Detected(body)) { GuessedEncoding = [.. guessed] };
    }

    private static string PlainText(Stream stream, out bool legacy)
    {
        if (stream.Length > 240000) throw new InvalidDataException(T("单个文本文件过大，请选择片段。", "Text file too large. Attach an excerpt instead."));
        legacy = false;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        Encoding encoding = new UTF8Encoding(false, true);
        foreach (var candidate in new Encoding[] { new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
            new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true), new UTF8Encoding(true, true) })
        {
            if (!bytes.AsSpan().StartsWith(candidate.Preamble)) continue;
            encoding = candidate;
            break;
        }
        string content;
        static InvalidDataException BadEncoding() =>
            new(T("无法确认文件编码，请先另存为 UTF-8。", "Unrecognized encoding. Save as UTF-8 first."));
        try
        {
            content = encoding.GetString(bytes.AsSpan(encoding.Preamble.Length));
        }
        catch (DecoderFallbackException)
        {
            if (!encoding.Preamble.IsEmpty) throw BadEncoding();
            // Chinese spreadsheets are often exported without a UTF-8 BOM. Only
            // offer round-trippable Chinese text and flag the guess in preview.
            var gb = CodePagesEncodingProvider.Instance.GetEncoding(54936, EncoderFallback.ExceptionFallback,
                DecoderFallback.ExceptionFallback) ?? throw BadEncoding();
            try
            {
                content = gb.GetString(bytes);
                if (!content.Any(ch => ch is >= '\u3400' and <= '\u9fff') || !gb.GetBytes(content).AsSpan().SequenceEqual(bytes))
                    throw BadEncoding();
                legacy = true;
            }
            catch (ArgumentException) { throw BadEncoding(); }
        }
        if (content.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t' or '\f')))
            throw new InvalidDataException(T("仅支持纯文本。", "Use plain text files."));
        return content;
    }
}
