using System.Text;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

/// <summary>
/// Redacts secrets and control escapes from log text for plain-text display and clipboard Copy
/// without HTML-escaping angle brackets or mutating historical raw files.
/// </summary>
public static class LogRedaction
{
    public const string TruncatedMarker = " [truncated]";

    const RegexOptions Js = RegexOptions.ECMAScript | RegexOptions.CultureInvariant;
    const RegexOptions JsMultiline = RegexOptions.ECMAScript | RegexOptions.CultureInvariant | RegexOptions.Multiline;

    // Horizontal whitespace matched inside single-line patterns so secrets never bleed across newlines.
    const string HWs = " \\t\\u00a0\\u1680\\u2000-\\u200a\\u202f\\u205f\\u3000\\ufeff";

    static readonly Regex CrLf = new(@"\r\n?", Js);
    static readonly Regex PrivateKey = new(
        @"-----BEGIN [^-]*PRIVATE KEY[^-]*-----[\s\S]*?(?:-----END [^-]*PRIVATE KEY[^-]*-----|\z)",
        Js);
    static readonly Regex Osc = new(@"\x1b\][^\x07\x1b]*(?:\x07|\x1b\\|\z)", Js);
    static readonly Regex Csi = new(@"\x1b\[[0-?]*[ -/]*[@-~]", Js);
    static readonly Regex ControlChars = new(@"[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f]", Js);

    // Written in ASCII lowercase and matched via ReplaceInsensitive so Kelvin (U+212A) never folds to 'k'
    // and original prefix casing ("Bearer", "AUTHORIZATION") is preserved.
    static readonly Regex BearerAuth = new(
        @"\b(bearer[" + HWs + @"]+)(?:\[redacted(?: private key| encoded value)?\]|\\""(?:[^""\n\\]|\\[^""\n])*\\""|""(?:[^""\n\\]|\\.)*""|\\'(?:[^'\n\\]|\\[^'\n])*\\'|'(?:[^'\n\\]|\\.)*'|[^\s,;""']+)",
        Js);

    static readonly Regex BasicAuth = new(
        @"\b(basic[" + HWs + @"]+)(?=[a-z0-9+/=]{8,}(?:[\s,;""']|$))([a-z0-9+/=]+)",
        Js);

    static readonly Regex Assignment = new(
        @"((?:\\?[""'])?(?:[a-z0-9_-]*[_-])?(?:api[_-]?key|apikey|access[_-]?(?:key|token)|refresh[_-]?token|client[_-]?secret|x[-_]?api[-_]?key|auth[_-]?token|bearer[_-]?token|secret[_-]?key|private[_-]?key|signing[_-]?key|encryption[_-]?key|token|password|passwd|secret|authorization|cookie)(?:\\?[""'])?[" + HWs + @"]*[=:][" + HWs + @"]*(?:(?:bearer|basic)[" + HWs + @"]+)?)(?:\[redacted(?: private key| encoded value)?\]|\\""(?:[^""\n\\]|\\[^""\n])*\\""|""(?:[^""\n\\]|\\.)*""|\\'(?:[^'\n\\]|\\[^'\n])*\\'|'(?:[^'\n\\]|\\.)*'|[^\s,;&""'}\]]+)",
        Js);

    static readonly Regex CliFlags = new(
        @"(--(?:api[-_]?key|access[-_]?(?:key|token)|refresh[-_]?token|client[-_]?secret|auth[-_]?token|bearer[-_]?token|x[-_]?api[-_]?key|token|password|passwd|secret)(?:=|[" + HWs + @"]+))(\[redacted(?: private key| encoded value)?\]|""(?:[^""\n\\]|\\.)*""|'(?:[^'\n\\]|\\.)*'|[^\s]+)",
        Js);

    // Matches http(s)://user:pass@host and http(s)://token@host while rejecting paths/queries before '@'.
    static readonly Regex UrlCredentials = new(
        @"(https?://)[^\s/?#@]+@",
        Js);

    static readonly Regex KnownTokens = new(
        @"(?:\b(?:sk-[A-Za-z0-9_-]{8,}|gh[pousr]_[A-Za-z0-9_]{8,}|github_pat_[A-Za-z0-9_]+|xai-[A-Za-z0-9_-]{8,}|AIza[A-Za-z0-9_-]{16,}|(?:AKIA|ASIA)[A-Z0-9]{12,}|eyJ[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]{4,}(?:\.[A-Za-z0-9_-]{4,})?|\d{6,12}:[A-Za-z0-9_-]{30,})\b)",
        Js);

    static readonly Regex StandaloneEncodedBlob = new(
        @"^[" + HWs + @"]*([A-Za-z0-9+/=_-]{48,})[" + HWs + @"]*$",
        JsMultiline);

    /// <summary>
    /// Redacts all supported secret classes and normalizes line endings and terminal escapes
    /// without truncating or HTML-escaping '&lt;' and '&gt;'.
    /// </summary>
    public static string Redact(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";

        var text = CrLf.Replace(value, "\n");
        text = PrivateKey.Replace(text, "[REDACTED PRIVATE KEY]");
        text = Osc.Replace(text, "");
        text = Csi.Replace(text, "");
        text = ControlChars.Replace(text, "");
        text = ReplaceInsensitive(text, BearerAuth, "[REDACTED]");
        text = ReplaceBasicCredentials(text);
        text = ReplaceInsensitive(text, UrlCredentials, "[REDACTED]@");
        text = ReplaceInsensitive(text, Assignment, "[REDACTED]");
        text = ReplaceInsensitive(text, CliFlags, "[REDACTED]");
        text = KnownTokens.Replace(text, "[REDACTED]");
        text = ReplaceStandaloneEncodedBlobs(text);
        return text;
    }

    /// <summary>
    /// Redacts first, then bounds to <paramref name="maxChars"/> UTF-16 code units without splitting
    /// a surrogate pair, appending <see cref="TruncatedMarker"/> when shortened.
    /// </summary>
    public static string RedactAndBound(string? value, int maxChars, out bool truncated)
    {
        var redacted = Redact(value);
        if (maxChars <= 0)
        {
            truncated = redacted.Length > 0;
            return "";
        }

        if (redacted.Length <= maxChars)
        {
            truncated = false;
            return redacted;
        }

        truncated = true;
        if (maxChars <= TruncatedMarker.Length)
            return SafePrefix(redacted, maxChars);

        var prefixLength = maxChars - TruncatedMarker.Length;
        return SafePrefix(redacted, prefixLength) + TruncatedMarker;
    }

    static string SafePrefix(string text, int maxChars)
    {
        if (maxChars <= 0) return "";
        var cut = Math.Min(maxChars, text.Length);
        if (cut > 0 && cut < text.Length && char.IsHighSurrogate(text[cut - 1]))
            cut--;
        return text[..cut];
    }

    static string ReplaceBasicCredentials(string text)
    {
        var lowered = AsciiLower(text);
        var matches = BasicAuth.Matches(lowered);
        if (matches.Count == 0) return text;

        var builder = new StringBuilder(text.Length);
        var cursor = 0;
        foreach (Match match in matches)
        {
            var tokenGroup = match.Groups[2];
            var token = text.AsSpan(tokenGroup.Index, tokenGroup.Length);
            // Avoid redacting ordinary lowercase words like "basic authentication" when not in an auth header.
            if (!LooksLikeEncodedCredential(token)) continue;

            builder.Append(text, cursor, match.Index - cursor);
            var prefix = match.Groups[1];
            builder.Append(text, prefix.Index, prefix.Length);
            builder.Append("[REDACTED]");
            cursor = match.Index + match.Length;
        }

        if (cursor == 0) return text;
        builder.Append(text, cursor, text.Length - cursor);
        return builder.ToString();
    }

    static bool LooksLikeEncodedCredential(ReadOnlySpan<char> token)
    {
        var hasUpper = false;
        var hasLower = false;
        var hasDigitOrSymbol = false;
        foreach (var ch in token)
        {
            if (ch is >= 'A' and <= 'Z') hasUpper = true;
            else if (ch is >= 'a' and <= 'z') hasLower = true;
            else if (ch is (>= '0' and <= '9') or '+' or '/' or '=') hasDigitOrSymbol = true;
        }
        return hasDigitOrSymbol || (hasUpper && hasLower);
    }

    static string ReplaceStandaloneEncodedBlobs(string text) =>
        StandaloneEncodedBlob.Replace(text, match =>
        {
            var token = match.Groups[1].ValueSpan;
            var offset = match.Groups[1].Index - match.Index;
            return LooksLikeHighEntropyBlob(token)
                ? match.Value[..offset] + "[REDACTED ENCODED VALUE]" +
                  match.Value[(offset + token.Length)..]
                : match.Value;
        });

    static bool LooksLikeHighEntropyBlob(ReadOnlySpan<char> token)
    {
        var hasUpper = false;
        var hasLower = false;
        var hasDigit = false;
        var hasBase64Symbol = false;
        foreach (var ch in token)
        {
            if (ch is >= 'A' and <= 'Z') hasUpper = true;
            else if (ch is >= 'a' and <= 'z') hasLower = true;
            else if (ch is >= '0' and <= '9') hasDigit = true;
            else if (ch is '+' or '/' or '=') hasBase64Symbol = true;
        }

        // Reject separator lines ("----..."), pure lowercase/snake_case identifiers, and single-case letter runs.
        var classes = (hasUpper ? 1 : 0) + (hasLower ? 1 : 0) + (hasDigit ? 1 : 0) + (hasBase64Symbol ? 1 : 0);
        return classes >= 2 && (hasDigit || hasBase64Symbol || (hasUpper && hasLower));
    }

    static string ReplaceInsensitive(string text, Regex pattern, string replacement)
    {
        var lowered = AsciiLower(text);
        var matches = pattern.Matches(lowered);
        if (matches.Count == 0) return text;

        var builder = new StringBuilder(text.Length);
        var cursor = 0;
        foreach (Match match in matches)
        {
            builder.Append(text, cursor, match.Index - cursor);
            var prefix = match.Groups[1];
            builder.Append(text, prefix.Index, prefix.Length);
            builder.Append(replacement);
            cursor = match.Index + match.Length;
        }
        builder.Append(text, cursor, text.Length - cursor);
        return builder.ToString();
    }

    static string AsciiLower(string text) => string.Create(text.Length, text, (span, source) =>
    {
        for (var i = 0; i < source.Length; i++)
            span[i] = source[i] is >= 'A' and <= 'Z' ? (char)(source[i] + 32) : source[i];
    });
}
