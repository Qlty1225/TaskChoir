using System.Text.RegularExpressions;

namespace TaskChoir;

// A local warning for familiar credential formats, not a guarantee that text is safe.
// Only the yes/no result is needed. Do not retain matches or echo them in errors.
internal static class SensitiveText
{
    private static readonly Regex KnownPattern = new(
        @"\b(?:sk-|xai-|gh[pousr]_|github_pat_|hf_|xox[baprs]-|AIza)[\w-]{18,}" +
        @"|\b(?:AKIA|ASIA)[A-Z0-9]{16}\b" +
        @"|\beyJ[\w-]{12,}\.eyJ[\w-]{10,}\.[\w-]{8,}" +
        @"|-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----" +
        @"|(?:api[_-]?key|access[_-]?token|auth[_-]?token|client[_-]?secret|password|passwd|密码|密钥)[ \t]*\t[ \t]*[A-Z]{1,3}\d{1,7}=[^\s""',;{}]{8,}" +
        @"|\bBearer[ \t]+[A-Z0-9._~+/=-]{12,}" +
        @"|(?:api[_-]?key|access[_-]?token|auth[_-]?token|client[_-]?secret|password|passwd|密码|密钥)[""']?\s*[:=]\s*[""']?[^\s""',;{}]{8,}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static bool Detected(string text) => KnownPattern.IsMatch(text);
}
