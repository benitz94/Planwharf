// Port of engine/activity-evidence.cjs.
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

// Optional Technical view only. Never infer an operation or validated outcome.
public static class ActivityEvidence
{
    // The command result inside a Grok tool_result row, or null when the row is not one.
    static JsonObject? GrokCommandResult(JsonObject row)
    {
        if (TryString(row["type"]) != "user" || (row["message"] as JsonObject)?["content"] is not JsonArray content) return null;
        foreach (var part in content.OfType<JsonObject>())
        {
            if (TryString(part["type"]) != "tool_result") continue;
            var text = TryString(part["content"])
                ?? (part["content"] as JsonArray)?.OfType<JsonObject>().Select(block => TryString(block["text"])).FirstOrDefault(value => value is not null);
            if (string.IsNullOrEmpty(text)) continue;
            try
            {
                if (JsonNode.Parse(text) is JsonObject result && result.ContainsKey("exit_code") && result.ContainsKey("command")) return result;
            }
            catch (JsonException) { }
        }
        return null;
    }

    static string CompactGrok(string? log)
    {
        var kept = new List<string>();
        foreach (var line in (log ?? "").Split('\n'))
        {
            if (!line.Contains("\"tool_result\"", StringComparison.Ordinal)) continue;
            JsonObject? row;
            try { row = JsonNode.Parse(line) as JsonObject; }
            catch (JsonException) { continue; }
            if (row is null || GrokCommandResult(row) is not { } ran) continue;
            var output = TryString(ran["output_for_prompt"]) ?? "";
            if (output.Length > 4000) output = output[^4000..];
            var compact = new JsonObject
            {
                ["command"] = TryString(ran["command"]),
                ["exit_code"] = ran["exit_code"]?.DeepClone(),
                ["timed_out"] = ran["timed_out"]?.DeepClone(),
                ["output_for_prompt"] = output
            };
            kept.Add(new JsonObject
            {
                ["type"] = "user",
                ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["content"] = compact.ToJsonString() }) }
            }.ToJsonString());
        }
        return string.Join("\n", kept);
    }

    // A Codex worker runs without --json, so its log is Codex's plain output, where each command is a block
    // (owner's log, 20 December 2026):
    //   exec
    //   /bin/bash -lc 'npm test' in /home/me/project
    //    succeeded in 44ms:            (or " exited 1 in 120ms:")
    //   <output>
    // Each block becomes the item event that --json would have written, with the command unwrapped from its shell,
    // so a worker's "npm test" meets the "npm test" it really ran. The rest of the log is kept before the commands,
    // so the bounded tail keeps the commands. A log with no such block is returned unchanged.
    // Codex can start a command before the one before it ended, and an end line does not name its command
    // (owner's attempt-261, 22 December 2026: two right commands read as failed). Its ends came in the order of the
    // starts, so each one closes the oldest command still open. If one day they do not, a failure is still counted,
    // under the name of a command that ran beside it.
    static readonly Regex CodexRan = new(@"^(.*) in ((?:/|[A-Za-z]:\\).*)$", Js);
    static readonly Regex CodexStatus = new(@"^\s*(?:(succeeded)|exited (-?\d+)) in [^:]*:\s*$", Js);
    static readonly Regex CodexSection = new(@"^(?:exec|codex|thinking|user|tokens used|file update|apply_patch|mcp)\s*$", Js);
    static readonly Regex ShellWrapped = new(@"^(?:/usr)?(?:/bin/)?(?:bash|zsh|sh) -l?c '(.*)'$", Js);
    // Codex uses no quotes around one plain word, and double quotes around a command that has single ones
    // (owner's attempt-253, 22 December 2026).
    static readonly Regex ShellWrappedOther = new(@"^(?:/usr)?(?:/bin/)?(?:bash|zsh|sh) -l?c (?:([^\s'""\\$`;&|<>()]+)|""((?:[^""\\]|\\[\s\S])*)"")$", Js);
    static readonly Regex ShellStart = new(@"^(?:/usr)?(?:/bin/)?(?:bash|zsh|sh) -l?c ", Js);
    static readonly Regex DoubleQuoteEscape = new(@"\\([""\\$`])", Js);
    static readonly Regex CodexFolder = new(@"^ in (?:/|[A-Za-z]:\\)[^\r\n]*$", Js);
    const int CommandLines = 500;

    // Reads the one shell word that starts at `at`, whose pieces can each have their own quotes ("a"'$'"b"), and moves
    // past it. Null when it does not end, or when the shell would do more than join the pieces.
    static string? ShellWord(string text, ref int at)
    {
        var word = new System.Text.StringBuilder();
        var start = at;
        while (at < text.Length && !char.IsWhiteSpace(text[at]))
        {
            var c = text[at++];
            if (c == '\'')
            {
                var end = text.IndexOf('\'', at);
                if (end < 0) return null;
                word.Append(text, at, end - at);
                at = end + 1;
            }
            else if (c == '"')
            {
                while (at < text.Length && text[at] != '"')
                {
                    if (text[at] is '`' or '$') return null;
                    if (text[at] == '\\' && at + 1 < text.Length && text[at + 1] is '"' or '\\' or '$' or '`') at++;
                    word.Append(text[at++]);
                }
                if (at++ >= text.Length) return null;
            }
            else if (c == '\\' && at < text.Length) word.Append(text[at++]);
            else if ("$`;&|<>()".Contains(c)) return null;
            else word.Append(c);
        }
        return at == start ? null : word.ToString();
    }

    // False for a shell command whose quotes go on after this line.
    static bool Closed(string line)
    {
        var at = ShellStart.Match(line).Length;
        return at == 0 || ShellWord(line, ref at) is not null;
    }

    // The command that starts at lines[first], when Codex wrote it on more than one line, and the line where it ends.
    static (string Command, int Last)? LongCommand(string[] lines, int first)
    {
        var text = lines[first].TrimEnd('\r');
        var shell = ShellStart.Match(text);
        if (!shell.Success) return null;
        for (var last = first + 1; last < lines.Length && last < first + CommandLines; last++)
        {
            var line = lines[last].TrimEnd('\r');
            text += "\n" + line;
            if (!CodexRan.IsMatch(line)) continue;
            var at = shell.Length;
            if (ShellWord(text, ref at) is { } command && CodexFolder.IsMatch(text[at..])) return (command, last);
        }
        return null;
    }

    public static string UnwrapShell(string command)
    {
        var start = ShellStart.Match(command.Trim());
        var at = start.Length;
        if (start.Success && ShellWord(command.Trim(), ref at) is { } word && at == command.Trim().Length) return word;
        var wrapped = ShellWrapped.Match(command.Trim());
        if (wrapped.Success) return wrapped.Groups[1].Value.Replace("'\\''", "'").Replace("'\"'\"'", "'");
        var other = ShellWrappedOther.Match(command.Trim());
        return !other.Success ? command.Trim() : other.Groups[1].Success ? other.Groups[1].Value
            : DoubleQuoteEscape.Replace(other.Groups[2].Value, "$1");
    }

    static readonly Regex ClaudeExit = new(@"^Exit code (-?\d+)(?:\n|$)", Js);

    /// <summary>
    /// The commands in a Claude worker's log that settle the checks it names, with their exit codes. Claude Code
    /// returns each result in a later "user" row, linked by id: is_error false for exit 0, or is_error true with
    /// "Exit code N" first. A command sent to the background or refused has no exit code. The whole log is read,
    /// because its partial messages push the commands out of the bounded tail (owner's attempt-242, 21 December 2026).
    /// Only the last run of a check counts, and commands the worker did not name (a search that finds nothing exits 1)
    /// are not checks.
    /// </summary>
    public static JsonObject ClaudeCheckEvidence(string? log, IEnumerable<string> checks, Func<string, string?>? when = null)
    {
        var order = new List<JsonObject>();
        var byId = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var line in (log ?? "").Split('\n'))
        {
            var results = line.Contains("\"tool_result\"", StringComparison.Ordinal);
            if (!results && !line.Contains("\"tool_use\"", StringComparison.Ordinal)) continue;
            JsonObject? row;
            try { row = JsonNode.Parse(line) as JsonObject; }
            catch (JsonException) { continue; }
            var type = TryString(row?["type"]);
            if (type is not ("assistant" or "user") || (row!["message"] as JsonObject)?["content"] is not JsonArray content) continue;
            foreach (var part in content.OfType<JsonObject>())
            {
                if (type == "assistant" && TryString(part["type"]) == "tool_use" && TryString(part["name"]) is "Bash" or "PowerShell"
                    && TryString((part["input"] as JsonObject)?["command"]) is { } command)
                {
                    var id = TryString(part["id"]);
                    if (id is not null && byId.ContainsKey(id)) continue;
                    var entry = new JsonObject
                    {
                        ["protocol"] = "message-events",
                        ["provenance"] = "observed",
                        ["tool"] = TryString(part["name"]),
                        ["command"] = command
                    };
                    if ((part["input"] as JsonObject)?["run_in_background"] is JsonValue background && background.TryGetValue<bool>(out var detached) && detached)
                        entry["background"] = true;
                    order.Add(entry);
                    if (id is not null) byId[id] = entry;
                }
                else if (type == "user" && TryString(part["type"]) == "tool_result" &&
                    TryString(part["tool_use_id"]) is { } resultId && byId.TryGetValue(resultId, out var ran))
                {
                    var output = TryString(part["content"])
                        ?? string.Join("\n", (part["content"] as JsonArray ?? []).OfType<JsonObject>().Select(block => TryString(block["text"])).Where(text => text is not null));
                    var exit = ClaudeExit.Match(output);
                    if (part["is_error"] is JsonValue flag && flag.TryGetValue<bool>(out var error) && !ran.ContainsKey("background"))
                    {
                        if (error && exit.Success && int.TryParse(exit.Groups[1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var code)) ran["exitCode"] = code;
                        else if (!error && !output.StartsWith("Command running in background", StringComparison.Ordinal)) ran["exitCode"] = 0;
                    }
                    var safe = Redact(output);
                    ran["output"] = safe.Length > 1000 ? safe[^1000..] : safe;
                    if ((TryString(row["timestamp"]) ?? when?.Invoke(line)) is { } at) ran["at"] = at;
                }
            }
        }

        return Settling(order, checks);
    }

    /// <summary>
    /// The same for an Antigravity worker, whose finished commands start their output with "Command exited with code N.",
    /// after a notice when the output is long and after "Duration: 3s" when it took a while.
    /// What it reads and writes after a check pushes that check out of the bounded tail: checks the verifier had really
    /// run read as "reported only", and finished work stopped (owner's attempt-288, 23 December 2026).
    /// </summary>
    public static JsonObject AntigravityCheckEvidence(string? log, IEnumerable<string> checks, Func<string, string?>? when = null)
    {
        var order = new List<JsonObject>();
        foreach (var line in (log ?? "").Split('\n'))
        {
            if (!line.Contains("Command exited with code ", StringComparison.Ordinal)) continue;
            JsonObject? step;
            try { step = (JsonNode.Parse(line) as JsonObject)?["step_update"] as JsonObject; }
            catch (JsonException) { continue; }
            var info = step?["tool_info"] as JsonObject;
            var parameters = info?["parameters"] as JsonObject;
            if (TryString(step?["state"]) != "DONE" || (TryString(step!["tool_name"]) ?? TryString(info?["name"])) != "run_command"
                || (TryString(parameters?["CommandLine"]) ?? TryString(parameters?["command"])) is not { } command || TryString(info?["output"]) is not { } output) continue;
            var exit = AntigravityExit.Match(output);
            if (!exit.Success || !int.TryParse(exit.Groups[1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var code)) continue;
            var safe = Redact(output);
            order.Add(new JsonObject
            {
                ["protocol"] = "antigravity-step", ["provenance"] = "observed", ["tool"] = "run_command", ["command"] = command,
                ["exitCode"] = code, ["output"] = safe.Length > 1000 ? safe[^1000..] : safe
            });
            if (when?.Invoke(line) is { } at) order[^1]["at"] = at;
        }
        return Settling(order, checks);
    }

    /// <summary>
    /// The same for a Codex worker. Its commits, diffs and notes after the long suites pushed those out of the tail, and
    /// a whole verification read as "reported only" (owner's attempt-296, 23 December 2026).
    /// </summary>
    public static JsonObject CodexCheckEvidence(string? log, IEnumerable<string> checks, Func<string, string?>? when = null)
    {
        var order = new List<JsonObject>();
        foreach (var line in (CompactCodexPlain(log, several: true) ?? "").Split('\n'))
        {
            if (!line.Contains("\"command_execution\"", StringComparison.Ordinal)) continue;
            JsonObject? row;
            try { row = JsonNode.Parse(line) as JsonObject; }
            catch (JsonException) { continue; }
            if (TryString(row?["type"]) != "item.completed" || row!["item"] is not JsonObject item || TryString(item["type"]) != "command_execution"
                || TryString(item["command"]) is not { } command || item["exit_code"] is not JsonValue exit || !exit.TryGetValue<int>(out var code)) continue;
            var safe = Redact(TryString(item["aggregated_output"]) ?? "");
            order.Add(new JsonObject
            {
                ["protocol"] = "item-events", ["provenance"] = "observed", ["tool"] = "command_execution", ["command"] = UnwrapShell(command),
                ["exitCode"] = code, ["output"] = safe.Length > 1000 ? safe[^1000..] : safe
            });
            if (when?.Invoke(line) is { } at) order[^1]["at"] = at;
        }
        return Settling(order, checks);
    }

    /// <summary>
    /// The same for a Grok worker. It writes each output twice, once as a list of numbers, so a few commands after the
    /// test pushed it out of the tail, and a failure of an earlier step stopped finished work (owner's attempt-699,
    /// 31 December 2026).
    /// </summary>
    public static JsonObject GrokCheckEvidence(string? log, IEnumerable<string> checks, Func<string, string?>? when = null)
    {
        var order = new List<JsonObject>();
        foreach (var line in (log ?? "").Split('\n'))
        {
            if (!line.Contains("exit_code", StringComparison.Ordinal)) continue;
            JsonObject? row;
            try { row = JsonNode.Parse(line) as JsonObject; }
            catch (JsonException) { continue; }
            if (row is null || GrokCommandResult(row) is not { } ran || TryString(ran["command"]) is not { } command
                || ran["exit_code"] is not JsonValue exit || !exit.TryGetValue<int>(out var code)) continue;
            var safe = Redact(TryString(ran["output_for_prompt"]) ?? "");
            var entry = new JsonObject
            {
                ["protocol"] = "message-events", ["provenance"] = "observed", ["tool"] = "run_terminal_command", ["command"] = UnwrapShell(command),
                ["exitCode"] = code, ["output"] = safe.Length > 1000 ? safe[^1000..] : safe
            };
            if (ran["timed_out"] is JsonValue timedOut && timedOut.TryGetValue<bool>(out var late) && late) entry["timedOut"] = true;
            if (when?.Invoke(line) is { } at) entry["at"] = at;
            order.Add(entry);
        }
        return Settling(order, checks);
    }

    static bool NotFound(JsonObject entry) => entry["exitCode"] is JsonValue value && value.TryGetValue<int>(out var exit) && exit == 127;

    // For each check the worker names, the last command that really ran it.
    static JsonObject Settling(List<JsonObject> order, IEnumerable<string> checks)
    {
        var entries = new JsonArray();
        var named = checks.Distinct(StringComparer.Ordinal).ToList();
        // Antigravity's log keeps the first 512 characters of a command and ends it with "…": a long check that the
        // verifier had really run read as "reported only" and held the next part (owner's attempt-353, 24 December 2026).
        // The beginning stands for a check only when no other named check begins the same way.
        foreach (var entry in order)
        {
            if (TryString(entry["command"]) is not { Length: > 512 } cut || !cut.EndsWith('…')) continue;
            var whole = named.Where(check => check.Length > cut.Length && check.StartsWith(cut[..^1], StringComparison.Ordinal)).ToList();
            if (whole.Count == 1) entry["command"] = whole[0];
        }
        foreach (var check in named)
        {
            var last = order.Select(entry => (Entry: entry, Relation: CommandProof.Relate(TryString(entry["command"]), check)))
                .LastOrDefault(item => item.Relation != CommandProof.Relation.Unrelated);
            // Where "python" is missing, the same command with "python3" is the check.
            if ((last.Entry is null || NotFound(last.Entry)) && CommandProof.WithPython3(check) is { } python3 &&
                !order.Any(entry => !NotFound(entry) && CommandProof.Relate(TryString(entry["command"]), check) != CommandProof.Relation.Unrelated))
            {
                var other = order.Select(entry => (Entry: entry, Relation: CommandProof.Relate(TryString(entry["command"]), python3)))
                    .LastOrDefault(item => item.Relation != CommandProof.Relation.Unrelated);
                if (other.Entry is not null && !NotFound(other.Entry)) last = other;
            }
            if (last.Entry is null) continue;
            var failed = last.Entry["exitCode"] is JsonValue value && value.GetValue<int>() != 0;
            // A failed chain does not say which of its commands failed: the claim then stays reported.
            if (last.Relation == CommandProof.Relation.Unclear || (failed && last.Relation != CommandProof.Relation.IsCheck)) continue;
            var found = (JsonObject)last.Entry.DeepClone();
            found["ranCommand"] = Redact(TryString(found["command"]));
            found["command"] = check;
            // The card tells every run of the check, not only the last (owner, 30 December 2026).
            var runs = order.Where(entry => entry["exitCode"] is not null && CommandProof.Relate(TryString(entry["command"]), check) == CommandProof.Relation.IsCheck).ToList();
            if (runs.Count > 1)
                found["runs"] = new JsonArray(runs.TakeLast(20).Select(entry => (JsonNode)new JsonObject
                {
                    ["exitCode"] = entry["exitCode"]!.DeepClone(), ["at"] = entry["at"]?.DeepClone(),
                    ["output"] = TryString(entry["output"]) is { Length: > 400 } said ? said[^400..] : TryString(entry["output"])
                }).ToArray());
            entries.Add((JsonNode)found);
        }
        return new JsonObject { ["entries"] = entries };
    }

    static string? CompactCodexPlain(string? log, bool several = false)
    {
        var lines = (log ?? "").Split('\n');
        var rest = new List<string>();
        var commands = new List<string>();
        // The commands that started and have not ended. One written on several lines keeps its place as null, unless asked for:
        // it counts only as a check that the worker names, because first tries that failed and were rewritten are not checks.
        var open = new Queue<string?>();
        var afterProgress = false;

        void AbandonOpenCommands()
        {
            rest.AddRange(open.OfType<string>());
            open.Clear();
            afterProgress = false;
        }

        void StartCommand(string? command)
        {
            // If a new command starts after progress without an intervening completion, the earlier commands have no end line.
            if (afterProgress) AbandonOpenCommands();
            open.Enqueue(command);
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.Trim() == "exec" && i + 1 < lines.Length)
            {
                var ran = CodexRan.Match(lines[i + 1].TrimEnd('\r'));
                // A check written on several lines was not read: the final check had really run two of them and passed, and
                // finished work stopped (owner's attempt-345, 24 December 2026).
                if ((!ran.Success || !Closed(ran.Groups[1].Value)) && LongCommand(lines, i + 1) is { } whole) { StartCommand(several ? whole.Command : null); i = whole.Last; continue; }
                if (ran.Success) { StartCommand(ran.Groups[1].Value); i++; continue; }
                if (ShellStart.IsMatch(lines[i + 1])) StartCommand(null);
            }
            // Codex can send progress while commands are still running. Its token summary ends the stream.
            else if (line.TrimEnd() is "codex" or "thinking") afterProgress = true;
            else if (line.TrimEnd() == "tokens used") AbandonOpenCommands();
            var status = open.Count > 0 ? CodexStatus.Match(line) : Match.Empty;
            if (status.Success) afterProgress = false;
            if (!status.Success || open.Dequeue() is not { } command) { rest.Add(lines[i]); continue; }
            var output = new List<string>();
            var next = i + 1;
            for (; next < lines.Length && !CodexSection.IsMatch(lines[next].TrimEnd('\r')) &&
                (open.Count == 0 || !CodexStatus.IsMatch(lines[next].TrimEnd('\r'))); next++) output.Add(lines[next].TrimEnd('\r'));
            var text = string.Join("\n", output).Trim('\n');
            if (text.Length > 4000) text = text[^4000..];
            var code = status.Groups[1].Success ? 0 : long.Parse(status.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture);
            commands.Add(new JsonObject
            {
                ["type"] = "item.completed",
                ["item"] = new JsonObject
                {
                    ["type"] = "command_execution",
                    ["command"] = UnwrapShell(command),
                    ["aggregated_output"] = text,
                    ["exit_code"] = code
                }
            }.ToJsonString());
            i = next - 1;
        }
        AbandonOpenCommands();
        return commands.Count == 0 ? log : string.Join("\n", rest.Concat(commands));
    }

    public static class LIMITS
    {
        public const int TailBytes = 32768;
        public const int LineBytes = 16384;
        public const int FieldBytes = 4096;
        public const int CommandBytes = 2048;
        public const int TotalBytes = 16384;
        public const int Entries = 20;

        public const int tailBytes = 32768;
        public const int lineBytes = 16384;
        public const int fieldBytes = 4096;
        public const int commandBytes = 2048;
        public const int totalBytes = 16384;
        public const int entries = 20;
    }

    const RegexOptions Js = RegexOptions.ECMAScript | RegexOptions.CultureInvariant;
    const RegexOptions JsM = RegexOptions.ECMAScript | RegexOptions.CultureInvariant | RegexOptions.Multiline;
    // JavaScript `\s` without the `u` flag. ECMAScript mode in .NET only knows the ASCII ones.
    const string JsWs = "\\t\\n\\v\\f\\r \\u00a0\\u1680\\u2000-\\u200a\\u2028\\u2029\\u202f\\u205f\\u3000\\ufeff";

    static readonly Regex CrLf = new(@"\r\n?", Js);
    static readonly Regex PrivateKey = new(@"-----BEGIN [^-]*PRIVATE KEY-----[\s\S]*?(?:-----END [^-]*PRIVATE KEY-----|$)", Js);
    static readonly Regex Osc = new(@"\x1b\][^\x07\x1b]*(?:\x07|\x1b\\|$)", Js);
    static readonly Regex Csi = new(@"\x1b\[[0-?]*[ -/]*[@-~]", Js);
    static readonly Regex Control = new(@"[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f]", Js);
    // Matched against ASCII-lowered text. .NET IgnoreCase would fold the Kelvin sign onto `k`; JavaScript's `i` does not.
    static readonly Regex Bearer = new(@"\b(bearer[" + JsWs + @"]+)[^" + JsWs + @",;""']+", Js);
    static readonly Regex Assignment = new(
        "((?:\\\\?[\"'])?(?:api[_-]?key|access[_-]?(?:key|token)|refresh[_-]?token|token|password|secret|authorization|cookie)(?:\\\\?[\"'])?[" + JsWs + "]*[=:][" + JsWs + "]*)(?:\\\\?\"[^\"\\n]*\\\\?\"|\\\\?'[^'\\n]*\\\\?'|[^" + JsWs + ",;&]+)",
        Js);
    static readonly Regex CliFlags = new(
        "(--(?:api[-_]?key|access[-_]?token|token|password|secret)(?:=|[" + JsWs + "]+))(?:\"[^\"\\n]*\"|'[^'\\n]*'|[^" + JsWs + "]+)",
        Js);
    static readonly Regex KnownTokens = new(@"\b(?:sk-[\w-]{8,}|gh[pousr]_[\w]{8,}|github_pat_[\w]+)\b", Js);
    static readonly Regex UrlCredentials = new("(https?:\\/\\/)[^" + JsWs + "/@]+:[^" + JsWs + "/@]+@", Js);
    static readonly Regex EncodedValue = new(@"^[A-Za-z0-9+/=]{48,}$", JsM);
    static readonly Regex AntigravityExit = new(
        @"^\s*(?:The tool's output was truncated due to being too long\.[^\n]*\n\s*Here is a preview with the middle of the output truncated:\s*)?"
        + @"(?:Duration: [\dhms. ]+\r?\n\s*)?Command exited with code (-?\d+)\.", Js);
    static readonly Regex OutputTitle = new(@"^\s*(?:Command output:[ \t]*(?:\r?\n|$))?", Js);

    /// <summary>What the command itself printed, without the lines that the tool of an Antigravity or a Claude worker writes before it.</summary>
    public static string CommandOutput(string? output)
    {
        var text = output ?? "";
        var exit = AntigravityExit.Match(text);
        if (exit.Success) return OutputTitle.Replace(text[exit.Length..], "", 1);
        // Claude's tool writes "Exit code 1" before what a failed command printed.
        var claude = ClaudeExit.Match(text);
        return claude.Success ? text[claude.Length..] : text;
    }

    static readonly Regex StructuredHint = new(@"^\s*[\[{]|""(?:event|step_update|tool_name|tool_info|item|type)""\s*:", Js);

    public static string Redact(string? value)
    {
        var text = CrLf.Replace(value ?? "", "\n");
        text = PrivateKey.Replace(text, "[REDACTED PRIVATE KEY]");
        text = Osc.Replace(text, "");
        text = Csi.Replace(text, "");
        text = Control.Replace(text, "");
        text = ReplaceInsensitive(text, Bearer, "[REDACTED]");
        text = ReplaceInsensitive(text, Assignment, "[REDACTED]");
        text = ReplaceInsensitive(text, CliFlags, "[REDACTED]");
        text = KnownTokens.Replace(text, "[REDACTED]");
        text = ReplaceInsensitive(text, UrlCredentials, "[REDACTED]@");
        text = EncodedValue.Replace(text, "[REDACTED ENCODED VALUE]");
        return text.Replace("<", "&lt;").Replace(">", "&gt;");
    }

    // The pattern is written in lower case and applied to ASCII-lowered text, then the kept prefix is copied
    // from the original so "Bearer" and "PASSWORD" keep the case the source used.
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
            var group = match.Groups[1];
            builder.Append(text, group.Index, group.Length);
            builder.Append(replacement);
            cursor = match.Index + match.Length;
        }
        builder.Append(text, cursor, text.Length - cursor);
        return builder.ToString();
    }

    static string? TryString(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    static bool TruthyNode(JsonNode? node)
    {
        if (node is null) return false;
        if (node is not JsonValue value) return true;
        return value.GetValueKind() switch
        {
            JsonValueKind.False => false,
            JsonValueKind.String => value.GetValue<string>().Length > 0,
            JsonValueKind.Number => double.Parse(value.ToJsonString(), CultureInfo.InvariantCulture) is var number && number != 0 && !double.IsNaN(number),
            _ => true
        };
    }

    static bool TryJsInteger(JsonNode? node, out double number)
    {
        number = 0;
        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.Number) return false;
        number = double.Parse(value.ToJsonString(), CultureInfo.InvariantCulture);
        return double.IsFinite(number) && number == Math.Truncate(number);
    }

    static JsonNode JsonInteger(double number)
    {
        if (number >= int.MinValue && number <= int.MaxValue) return JsonValue.Create((int)number);
        if (number >= long.MinValue && number <= long.MaxValue && (long)number == number) return JsonValue.Create((long)number);
        return JsonValue.Create(number);
    }

    static string AsciiLower(string text) => string.Create(text.Length, text, (span, source) =>
    {
        for (var i = 0; i < source.Length; i++) span[i] = source[i] is >= 'A' and <= 'Z' ? (char)(source[i] + 32) : source[i];
    });

    // JavaScript's default argument applies only when the caller omits context. An explicit null throws.
    public static JsonObject TechnicalEvidence(string? tail) => TechnicalEvidence(tail, new JsonObject());

    public static JsonObject TechnicalEvidence(string? tail, JsonObject? context)
    {
        if (context is null) throw new InvalidOperationException("Cannot read properties of null (reading 'adapter')");
        var truncated = false;
        var bytes = 0;
        var entries = new List<JsonObject>();
        var warningSet = new List<string>();

        void Warn(string message)
        {
            if (!warningSet.Contains(message)) warningSet.Add(message);
        }

        string Field(string? value, int maximum = LIMITS.FieldBytes)
        {
            var safe = Redact(value);
            var encoded = Encoding.UTF8.GetBytes(safe);
            if (encoded.Length <= maximum) return safe;
            truncated = true;
            const string marker = "\n[excerpt truncated]";
            var markerLen = Encoding.UTF8.GetByteCount(marker);
            var maxBytes = Math.Max(0, maximum - markerLen);
            var decoded = Encoding.UTF8.GetString(encoded, 0, maxBytes);
            if (decoded.EndsWith('\uFFFD')) decoded = decoded[..^1];
            return decoded + marker;
        }

        void Append(JsonObject entry)
        {
            var size = Encoding.UTF8.GetByteCount(entry.ToJsonString());
            entries.Add(entry);
            bytes += size;
            while (entries.Count > LIMITS.Entries || bytes > LIMITS.TotalBytes)
            {
                var removed = entries[0];
                entries.RemoveAt(0);
                bytes -= Encoding.UTF8.GetByteCount(removed.ToJsonString());
                truncated = true;
            }
        }

        var adapterNode = context.TryGetPropertyValue("adapter", out var adapterValue) ? adapterValue : null;
        var providerNode = context.TryGetPropertyValue("provider", out var providerValue) ? providerValue : null;
        var chosen = TruthyNode(adapterNode) ? adapterNode : providerNode;
        var adapter = TruthyNode(chosen) ? TryString(chosen) ?? "\0" : null;
        string[] knownAdapters = ["codex", "api", "antigravity", "grok", "claude"];
        var known = adapter is not null && knownAdapters.Contains(adapter);
        if (!known) Warn(Strings.T("Adapter identity is unknown; protocol excerpts are not verified provider evidence."));

        // A Grok log holds whole files and test output on single lines, so the bounded tail would lose the commands.
        // Only its command results are evidence: keep those, compact, before the tail is cut.
        if (adapter == "grok") tail = CompactGrok(tail);
        else if (adapter == "codex") tail = CompactCodexPlain(tail);

        var rawBytes = Encoding.UTF8.GetBytes(tail ?? "");
        if (rawBytes.Length > LIMITS.TailBytes)
        {
            var sliceStart = rawBytes.Length - LIMITS.TailBytes;
            var sub = new byte[LIMITS.TailBytes];
            Array.Copy(rawBytes, sliceStart, sub, 0, LIMITS.TailBytes);
            truncated = true;
            var newline = Array.IndexOf(sub, (byte)10);
            if (newline < 0) rawBytes = Array.Empty<byte>();
            else
            {
                var remaining = sub.Length - (newline + 1);
                rawBytes = new byte[remaining];
                Array.Copy(sub, newline + 1, rawBytes, 0, remaining);
            }
        }

        var plain = new List<string>();
        void FlushPlain()
        {
            if (plain.Count == 0) return;
            var joined = string.Join("\n", plain);
            plain.Clear();
            var output = Field(joined);
            if (!string.IsNullOrEmpty(output))
            {
                Append(new JsonObject
                {
                    ["protocol"] = "plain",
                    ["provenance"] = "reported",
                    ["output"] = output
                });
            }
        }

        var rawString = Encoding.UTF8.GetString(rawBytes);
        var lines = rawString.Split('\n');
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                if (plain.Count > 0) plain.Add("");
                continue;
            }

            if (Encoding.UTF8.GetByteCount(line) > LIMITS.LineBytes)
            {
                FlushPlain();
                truncated = true;
                Warn(Strings.T("An oversized source record was omitted."));
                continue;
            }

            JsonNode? parsed = null;
            var parsedOk = false;
            try
            {
                parsed = JsonNode.Parse(line);
                parsedOk = true;
            }
            catch
            {
                // parsing failed
            }

            if (!parsedOk || parsed is not JsonObject)
            {
                if (parsedOk)
                {
                    FlushPlain();
                    Warn(Strings.T("Unknown structured evidence was omitted."));
                }
                else if (StructuredHint.IsMatch(line))
                {
                    FlushPlain();
                    Warn(Strings.T("Malformed structured evidence was omitted."));
                }
                else plain.Add(line);
                continue;
            }

            var row = (JsonObject)parsed;

            FlushPlain();

            var item = row["item"] as JsonObject;
            var step = row["step_update"] as JsonObject;
            JsonObject? entry = null;

            var rowType = TryString(row["type"]);
            var itemType = TryString(item?["type"]);
            string[] itemEventTypes = ["item.started", "item.completed", "item.updated"];

            if (item is not null && itemType == "command_execution" && rowType is not null && itemEventTypes.Contains(rowType))
            {
                if (known && adapter != "codex" && adapter != "api")
                {
                    Warn(Strings.T("Evidence protocol does not match the configured adapter; record omitted."));
                    continue;
                }

                entry = new JsonObject
                {
                    ["protocol"] = adapter == "api" ? "planwharf-api-bridge" : "item-events",
                    ["provenance"] = known ? "observed" : "unknown",
                    ["eventType"] = rowType
                };

                if (item.TryGetPropertyValue("command", out var cmdNode) && cmdNode is JsonValue cmdVal && cmdVal.TryGetValue<string>(out var cmdStr))
                {
                    entry["command"] = Field(cmdStr, LIMITS.CommandBytes);
                }

                if (item.TryGetPropertyValue("aggregated_output", out var outNode) && outNode is JsonValue outVal && outVal.TryGetValue<string>(out var outStr))
                {
                    entry["output"] = Field(outStr);
                }

                if (item.TryGetPropertyValue("exit_code", out var codeNode) && TryJsInteger(codeNode, out var codeNumber))
                {
                    entry["exitCode"] = JsonInteger(codeNumber);
                }

                if (adapter == "api")
                {
                    Warn(Strings.T("API bridge command field may contain only a tool name; arguments and output may be unavailable."));
                }
            }
            else if (step is not null && step.TryGetPropertyValue("step_type", out var stNode) &&
                     stNode is JsonValue stVal && stVal.TryGetValue<string>(out var stepType) &&
                     (stepType == "tool" || stepType == "tool_call"))
            {
                if (known && adapter != "antigravity")
                {
                    Warn(Strings.T("Evidence protocol does not match the configured adapter; record omitted."));
                    continue;
                }

                entry = new JsonObject
                {
                    ["protocol"] = "antigravity-step",
                    ["provenance"] = known ? "observed" : "unknown",
                    ["eventType"] = "step_update"
                };

                var toolName = TryString(step["tool_name"]) ?? TryString((step["tool_info"] as JsonObject)?["name"]);
                if (toolName is not null) entry["tool"] = Field(toolName, 120);

                var stateStr = TryString(step["state"]);
                if (stateStr is not null) entry["state"] = Field(stateStr, 80);

                string[] cmdTools = ["run_command", "exec_command", "command_execution", "shell", "terminal", "bash"];
                if (toolName is not null && cmdTools.Contains(toolName))
                {
                    var parameters = (step["tool_info"] as JsonObject)?["parameters"] as JsonObject ?? step["parameters"] as JsonObject;
                    var command = parameters?["CommandLine"].Str() ??
                                  parameters?["command"].Str() ??
                                  parameters?["cmd"].Str();
                    if (command is not null) entry["command"] = Field(command, LIMITS.CommandBytes);
                    // A finished run_command step carries its result as text that starts with
                    // "Command exited with code N." (owner's agy log, 19 December 2026).
                    if (stateStr == "DONE" && TryString((step["tool_info"] as JsonObject)?["output"]) is { } ranOutput)
                    {
                        entry["output"] = Field(ranOutput);
                        var exited = AntigravityExit.Match(ranOutput);
                        if (exited.Success && long.TryParse(exited.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ranCode))
                            entry["exitCode"] = JsonInteger(ranCode);
                    }
                }

                Warn(Strings.T("Antigravity excerpts contain retained tool command/state metadata only; detailed output is not verified."));
            }
            else if (adapter == "claude")
            {
                var block = row["content_block"] as JsonObject ?? (row["event"] as JsonObject)?["content_block"] as JsonObject;
                JsonObject? tool = null;
                if (block is not null && TryString(block["type"]) == "tool_use")
                {
                    tool = block;
                }
                else if (rowType == "assistant" && (row["message"] as JsonObject)?["content"] is JsonArray contentArr)
                {
                    foreach (var part in contentArr)
                    {
                        if (part is JsonObject partObj && TryString(partObj["type"]) == "tool_use")
                        {
                            tool = partObj;
                            break;
                        }
                    }
                }

                var toolName = TryString(tool?["name"]);
                if (tool is null || string.IsNullOrEmpty(toolName))
                {
                    Warn(Strings.T("Unsupported structured payload omitted; raw source content is not displayed."));
                    continue;
                }

                entry = new JsonObject
                {
                    ["protocol"] = "message-events",
                    ["provenance"] = "observed",
                    ["eventType"] = Field(rowType, 80),
                    ["tool"] = Field(toolName, 120)
                };

                if ((toolName == "Bash" || toolName == "PowerShell") &&
                    (tool["input"] as JsonObject)?["command"].Str() is string cmd)
                {
                    entry["command"] = Field(cmd, LIMITS.CommandBytes);
                }

                Warn(Strings.T("Claude Code excerpts contain retained tool metadata only; detailed output is not verified."));
            }
            else if (adapter == "grok" && GrokCommandResult(row) is { } ran)
            {
                // Grok's streaming-messages-json returns each terminal command's result, with its exit code, as a
                // tool_result whose content is a JSON object (owner's sample, 14 December 2026).
                entry = new JsonObject
                {
                    ["protocol"] = "message-events",
                    ["provenance"] = "observed",
                    ["eventType"] = Field(rowType, 80),
                    ["tool"] = "run_terminal_command"
                };
                if (TryString(ran["command"]) is { } ranCommand) entry["command"] = Field(ranCommand, LIMITS.CommandBytes);
                if (TryString(ran["output_for_prompt"]) is { } ranOutput) entry["output"] = Field(ranOutput);
                if (ran.TryGetPropertyValue("exit_code", out var ranCode) && TryJsInteger(ranCode, out var ranNumber))
                    entry["exitCode"] = JsonInteger(ranNumber);
                if (ran["timed_out"] is JsonValue timedOut && timedOut.TryGetValue<bool>(out var late) && late) entry["timedOut"] = true;
            }
            else
            {
                Warn(Strings.T("Unsupported structured payload omitted; raw source content is not displayed."));
                continue;
            }

            if (row.TryGetPropertyValue("timestamp", out var tsNode) &&
                tsNode is JsonValue tsVal && tsVal.TryGetValue<string>(out var tsStr) &&
                DateTimeOffset.TryParse(tsStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                entry["sourceTimestamp"] = Field(tsStr, 80);
            }

            Append(entry);
        }

        FlushPlain();

        if (truncated) Warn(Strings.T("Technical evidence is a bounded truncated excerpt, not the full source log."));
        if (entries.Count == 0) Warn(Strings.T("No supported original technical evidence is retained for this assignment."));
        Warn(Strings.T("Only the supplied retained assignment tail is available; earlier source records may be absent."));
        Warn(Strings.T("Reported output and zero exit codes do not establish validated success."));

        var entriesArr = new JsonArray();
        foreach (var e in entries) entriesArr.Add((JsonNode)e);

        var warningsArr = new JsonArray();
        foreach (var w in warningSet) warningsArr.Add((JsonNode)JsonValue.Create(w));

        return new JsonObject
        {
            ["entries"] = entriesArr,
            ["truncated"] = truncated,
            ["warnings"] = warningsArr
        };
    }
}
