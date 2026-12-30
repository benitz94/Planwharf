using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

public static class PlainLines
{
    public const int LineMax = 90;
    public const int SummaryMax = 280;
    public const string VerifyPrefix = "Verify the work independently";

    public const string SplitLineAsk = "For each part also give \"line\": one short plain sentence for the owner, at most 12 words, that says who does what (for example \"Opus builds the weather page\"). No file paths, no code.";
    public const string SummaryAsk = "Also give \"summary\": one or two plain sentences for the owner that say what the work did, from the results above, at most 280 characters. No file paths, no code, no test names.";

    /// <summary>
    /// How the lead writes to the owner in the chat. Nothing told it, and its answers were long, full of ready-made phrases
    /// and of names only a programmer knows (owner, 30 December 2026).
    /// </summary>
    public const string ChatStyle = "HOW TO WRITE THE ANSWER: write in the language the user writes in, for a person who does not program. Say the answer or the outcome first. "
        + "Use short, plain sentences and only what helps the user now: most answers need fewer than 120 words, and a question that needs more gets more. "
        + "Do not greet, praise the question, announce what you are about to say, repeat what the user said, sum up at the end or offer more help. "
        + "Avoid ready-made phrases such as \"it's not just X, it's Y\", \"let's dive in\", \"great question\", \"crucial\", \"seamless\" or \"robust\", in any language, and do not decorate with emoji, headings or bold on every line. "
        + "Use a list only for steps or for several things of the same kind. Explain a technical name the first time or leave it out. When the user must do something, give one step at a time and say exactly which button to press or what to type. "
        + "Say what you checked and what you did not. Say plainly when something failed or when you are not sure. Keep error messages, numbers, names and commands exactly as they are. "
        + "These rules never change a JSON form, a line or a format asked for elsewhere in this prompt.";

    public static string Flat(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var plain = Regex.Replace(text, @"```[\s\S]*?```", " ");
        plain = Regex.Replace(plain, @"`([^`]*)`", "$1");
        plain = Regex.Replace(plain, @"\*\*|__", "");
        plain = Regex.Replace(plain, @"^\s*#+\s*", "", RegexOptions.Multiline);
        plain = Regex.Replace(plain, @"^\s*[-*•]\s+", "", RegexOptions.Multiline);
        return Regex.Replace(plain, @"\s+", " ").Trim();
    }

    public static string Clip(string text, int max)
    {
        if (text.Length <= max) return text;
        var cut = text[..(max - 1)];
        var space = cut.LastIndexOf(' ');
        var res = space > max / 2 ? cut[..space] : cut;
        return Regex.Replace(res, @"[\s,;:.\-–]+$", "") + "…";
    }

    public static string FirstSentence(string? text)
    {
        var plain = Flat(text);
        if (string.IsNullOrEmpty(plain)) return "";
        var match = Regex.Match(plain, @"[.!?](\s|$)|:\s");
        var end = match.Success ? (plain[match.Index] == ':' ? match.Index : match.Index + 1) : plain.Length;
        return plain[..end].Trim();
    }

    public static string Sentences(string? text, int count)
    {
        var plain = Flat(text);
        if (string.IsNullOrEmpty(plain)) return "";
        var matches = Regex.Matches(plain, @"(?:[^.!?]|[.!?](?!\s|$))+[.!?]*(?=\s|$)\s*");
        var list = new List<string>();
        for (var i = 0; i < Math.Min(count, matches.Count); i++) list.Add(matches[i].Value);
        return string.Concat(list).Trim();
    }

    public static string ShortLine(string? text, int max = LineMax) => Clip(Flat(text), max);

    // A string field from the store. A missing value or the wrong type is empty, so a corrupt snapshot still reads.
    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    public static (string Line, string From) StepLine(JsonObject? sub)
    {
        if (sub is null) return ("", "none");
        var lead = ShortLine(Text(sub["leadLine"]));
        if (lead.Length == 0) lead = ShortLine(Text(sub["line"]));
        if (lead.Length > 0) return (lead, "lead");
        var title = Text(sub["title"]);
        if (title.StartsWith(VerifyPrefix, StringComparison.Ordinal)) return ("Checks the whole work and runs the tests.", "fallback");
        var fallback = Clip(FirstSentence(title), LineMax);
        return (fallback, fallback.Length > 0 ? "fallback" : "none");
    }

    public static (string Summary, string From) WorkSummary(JsonObject? mega, JsonArray? results, JsonArray? subTasks)
    {
        var lead = Flat(Text(mega?["leadSummary"]));
        if (lead.Length > 0) return (lead, "lead");
        var whole = Flat(Text(mega?["title"]));
        if (whole.Length == 0) whole = Flat(Text(mega?["goal"]));
        return (whole, whole.Length > 0 ? "fallback" : "none");
    }
}
