using System.Text;
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

/// <summary>
/// Whether the exit code of a command that ran also settles a check the worker names in other words:
/// "cd packages/brain &amp;&amp; npm test" ran, "npm test (cwd packages/brain)" is reported (owner's attempt-243,
/// 21 December 2026). Only text is compared; no command is ever run here.
/// </summary>
public static class CommandProof
{
    public enum Relation
    {
        /// <summary>The check is not in the command.</summary>
        Unrelated,
        /// <summary>The check ran, but the exit code can belong to something else ("npm test | tail", "npm test; echo done").</summary>
        Unclear,
        /// <summary>Exit 0 means that the check passed.</summary>
        ProvesPass,
        /// <summary>The check is all that ran, so any exit code is its own.</summary>
        IsCheck
    }

    // A worker's note about the folder, after the command. Unquoted parentheses there are not shell syntax.
    static readonly Regex FolderNote = new(@"\s+\((?:(?:cwd|in|from|at)\b[:=]?\s*(?<dir>[^()]*)|(?:repository|repo|project)\s+root)\)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex PathPrefix = new(@"^PATH=(?:""[^""]*""|'[^']*'|[^\s""'])+\s+", RegexOptions.CultureInvariant);
    // Only redirections that leave the exit code alone.
    static readonly Regex Redirect = new(@"\s+(?:2>&1|(?:[12]|&)?>>?\s*[^\s&|;<>]+)\s*$", RegexOptions.CultureInvariant);

    static readonly Regex Shows = new(
        @"^(?:git (?:log|status|show|diff|merge-base|rev-parse|branch(?= --show-current$| --list\b| -a$|$)|stash list|remote -v)(?:\s.*)?|(?:cat|ls|pwd|head|tail|wc)(?:\s.*)?|\S+ (?:--version|-v|-V))$",
        RegexOptions.CultureInvariant);
    // With one of these, git answers a question through its exit code, so the command is a check.
    static readonly Regex Asks = new(@"\s(?:--exit-code|--check|--quiet|-q|--is-ancestor|--verify)(?=\s|=|$)", RegexOptions.CultureInvariant);

    /// <summary>
    /// A command that only shows something, such as "git log -5" or "node --version", and tests nothing.
    /// Text that cannot be read with certainty is not one.
    /// </summary>
    public static bool OnlyShows(string? command)
    {
        var text = (command ?? "").Trim();
        var note = FolderNote.Match(text);
        var parts = Split(note.Success ? text[..note.Index] : text);
        return parts is not null && parts.Any(part => Folder(part.Text) is null) &&
            parts.All(part => part.Before is "" or "&&" && (Folder(part.Text) is not null || (Shows.IsMatch(part.Text) && !Asks.IsMatch(part.Text))));
    }

    static readonly Regex Looks = new(@"^(?:find|rg|grep|sed|tree|echo|stat|file|python3? -m json\.tool(?=\s+[^\s-]\S*$)|test(?=\s+(?:!\s+)?-[a-z]\s))(?:\s.*)?$", RegexOptions.CultureInvariant | RegexOptions.Singleline);

    /// <summary>A command that only reads files or looks for them, which a check of the work cannot rest on.</summary>
    public static bool OnlyLooks(string? command) =>
        Split((command ?? "").Trim()) is { } parts && parts.All(part => Folder(part.Text) is not null || Looks.IsMatch(part.Text) || Shows.IsMatch(part.Text));

    // "git diff --no-index" answers through its exit code even without --exit-code.
    static readonly Regex ReadsGit = new(@"^git (?:(?:--no-pager|-[cC] \S+) )*(?:log|status|show|diff|merge-base|rev-parse|blame|ls-files|ls-tree|branch(?= --show-current$| --list\b| -a$|$)|stash list|remote -v)(?!.*\s(?:--no-index|--error-unmatch)(?:\s|$))(?:\s.*)?$",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);
    // Not a "find" that runs a program or deletes, nor a "sed" that writes.
    static readonly Regex ReadsFiles = new(@"^(?:(?:cat|ls|pwd|head|tail|wc|tree|stat|file|echo|printf|sort|uniq|cut|nl|true)|find(?!.*\s-(?:exec|execdir|ok|okdir|delete|fprint0?|fprintf|fls)(?:\s|$))|sed(?!.*\s(?:-[a-zA-Z]*i|--in-place)))(?:\s.*)?$",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);
    static readonly Regex Quoted = new(@"'[^']*'|""(?:[^""\\]|\\.)*""", RegexOptions.CultureInvariant);
    static readonly Regex HarmlessRedirect = new(@"\d?>&\d|(?:\d|&)?>>?\s*/dev/null", RegexOptions.CultureInvariant);
    static readonly Regex InnerCommand = new(@"\$\(|`", RegexOptions.CultureInvariant);

    /// <summary>
    /// A command that only has a look around, however it ends: "ls -la .github/workflows" in a project without that folder
    /// read as "Tests failed" on finished work (owner's Nakama, attempt 658, 31 December 2026, after the "git diff" of
    /// attempt 611). A test, a build or a check in the same command makes it a check, and so does a question that is
    /// answered by the exit code: "grep -q", "test -f", "git diff --check" or "--exit-code".
    /// </summary>
    public static bool OnlyExplores(string? command)
    {
        var text = ActivityEvidence.UnwrapShell(command ?? "");
        var note = FolderNote.Match(text);
        if (note.Success) text = text[..note.Index];
        // A command inside another one is not read here, and one that writes a file does more than look.
        if (InnerCommand.IsMatch(text) || HarmlessRedirect.Replace(Quoted.Replace(text, "x"), "").Contains('>')) return false;
        return Split(text) is { } parts && parts.Any(part => Folder(part.Text) is null) && parts.All(part => Folder(part.Text) is not null
            || Searches.IsMatch(part.Text) || ReadsFiles.IsMatch(part.Text) || (ReadsGit.IsMatch(part.Text) && !Asks.IsMatch(part.Text)));
    }

    static readonly Regex PlanwharfFolder = new(@"[/\\](?:Planwharf[/\\]data[/\\]|\.attempts-)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// A command that only looks for something in Planwharf's own data folder. It says nothing of the project: a worker
    /// mistyped that folder ("test -d …/.attempts-planwharf/results") and finished work read as "Tests failed" (owner,
    /// 27 December 2026).
    /// </summary>
    public static bool OnlyLooksInPlanwharf(string? command)
    {
        var text = ActivityEvidence.UnwrapShell(command ?? "");
        return PlanwharfFolder.IsMatch(text) && OnlyLooks(text);
    }

    static readonly Regex Searches = new(@"^(?:rg|grep|git grep)\s(?!(?:.*\s)?(?:-[a-zA-Z]*q[a-zA-Z]*|--quiet|--silent)(?:\s|$))", RegexOptions.CultureInvariant | RegexOptions.Singleline);

    /// <summary>
    /// A search that found nothing: grep and rg then end with 1 and print nothing. That is an answer, not a failed test
    /// (owner's attempt-392, 27 December 2026). With -q the exit code is what was asked for, so it stays a check.
    /// </summary>
    public static bool FoundNothing(string? command, int? exit, string? output) =>
        exit == 1 && string.IsNullOrWhiteSpace(ActivityEvidence.CommandOutput(output)) && OneSearch(command);

    static bool OneSearch(string? command) => Split(ActivityEvidence.UnwrapShell(command ?? "")) is { } parts &&
        parts.All(part => part.Before is "" or "&&") && parts.Where(part => Folder(part.Text) is null).ToList() is [var only] && Searches.IsMatch(only.Text);

    static readonly Regex NoSearchProgram = new(@"^(?:\S+: )(?:.*: )?(?:rg|grep)(?:: |\b.*)not found\s*$|^'?(?:rg|grep)'? is not recognized", RegexOptions.CultureInvariant | RegexOptions.Multiline);

    /// <summary>
    /// A search with a program that this computer does not have: the worker then searches another way. It is no test that
    /// did not run (owner, 30 December 2026: "Tests did not run" for a search with rg).
    /// </summary>
    public static bool NoSearchHere(string? command, int? exit, string? output) =>
        exit is 127 or 1 && NoSearchProgram.IsMatch(ActivityEvidence.CommandOutput(output)) && OneSearch(command);

    static readonly Regex NoSuchCommit = new(@"^fatal: (?:bad object |bad revision |invalid object name |ambiguous argument .*unknown revision|invalid revision range |unrecognized argument: |path '.*' does not exist in |.*: no such path in the working tree|option '.*' must come before non-option arguments)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline);

    /// <summary>
    /// A command that only shows something, given a commit that git does not know: it showed nothing and tested nothing.
    /// The final check swapped two digits of a commit in a "git diff", and finished work whose tests had all passed read
    /// as "Tests failed" (owner's attempt-498, 29 December 2026).
    /// </summary>
    public static bool NamedNoCommit(string? command, int? exit, string? output) =>
        exit == 128 && NoSuchCommit.IsMatch(ActivityEvidence.CommandOutput(output)) && OnlyShows(ActivityEvidence.UnwrapShell(command ?? ""));

    static readonly Regex Commits = new(@"^git\s+(?:-[cC]\s+\S+\s+)*commit(?:\s|$)", RegexOptions.CultureInvariant);
    // What git prints once a commit is made: "[main 2af8dbc] Title".
    static readonly Regex CommitMade = new(@"^\[[^\]\n]+ [0-9a-f]{7,40}\] ", RegexOptions.CultureInvariant | RegexOptions.Multiline);
    // The usual way to pass a message of several lines. Its text can hold quotes, and it is no command.
    static readonly Regex LongMessage = new(@"""\$\(cat <<-?\s*(['""]?)(\w+)\1\n[\s\S]*?\n\s*\2\s*\)""", RegexOptions.CultureInvariant);

    /// <summary>
    /// A commit that git says it made, followed only by commands that show something: what failed is one of those, and it
    /// tested nothing (owner's Nakama, attempt 611, 31 December 2026: a "git diff" with its words in the wrong order).
    /// A commit that was not made stays a problem, and so does anything else that ran after it.
    /// </summary>
    public static bool OnlyReadAfterCommit(string? command, string? output)
    {
        if (Split(LongMessage.Replace(ActivityEvidence.UnwrapShell(command ?? "").Replace("\r\n", "\n"), "\"message\"")) is not { } parts) return false;
        var commit = parts.FindLastIndex(part => Commits.IsMatch(part.Text));
        if (commit < 0 || commit == parts.Count - 1) return false;
        // With "&&" all the way, whatever ran before the commit passed.
        return parts.Take(commit + 1).All(part => part.Before is "" or "&&")
            && parts.Skip(commit + 1).All(part => Folder(part.Text) is not null || part.Text.StartsWith("echo ", StringComparison.Ordinal) || (Shows.IsMatch(part.Text) && !Asks.IsMatch(part.Text)))
            && CommitMade.Count(ActivityEvidence.CommandOutput(output)) >= parts.Count(part => Commits.IsMatch(part.Text));
    }

    static readonly Regex Expected = new(@"^\s*expected exit(?: code)?\s*[:=]?\s*(\d{1,3})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public static bool SaysExpected(string? evidence) => Expected.IsMatch(evidence ?? "");
    // A word of the command that names a check ("unittest", "--test", "test:unit"), or a script file named after one.
    static readonly Regex NamesCheck = new(
        @"(?:^|\s)[""']?(?:-*(?:[a-z]*tests?|lint|eslint|build|check|verify|tsc|mypy|ruff|clippy|tox|nox|jest|vitest|mocha|make|gradlew?|mvn|git)(?::\S*)?|(?:\S*/)?[^\s/]*(?:test|spec|check|verify|lint|build)[^\s/]*\.(?:py|[cm]?[jt]sx?|sh|ps1|rb|php))[""']?(?=\s|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The exit code that a worker says a command must end with, when it is a failure on purpose: a program that
    /// refuses month 13 ends with 1 (owner's attempt-261, 22 December 2026). Null for tests, builds and checks: those
    /// are right only with exit 0, whatever the worker writes.
    /// </summary>
    public static int? ExpectedFailure(string? command, string? evidence)
    {
        var said = Expected.Match(evidence ?? "");
        if (!said.Success || NamesCheck.IsMatch(command ?? "") || Split((command ?? "").Trim()) is not { } parts || parts.Any(part => part.Before is not ("" or "&&"))) return null;
        var code = int.Parse(said.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        return code is 0 or 127 ? null : code;
    }

    static readonly Regex Settings = new(@"^(?:env\s+)?(?:(?!PATH=)[A-Za-z_]\w*=(?:""[^""]*""|'[^']*'|[^\s""'`$])*\s+)+(?=\S)", RegexOptions.CultureInvariant);

    /// <summary>
    /// The same check without the variables set before it ("GUARD=1 python3 test.py"), when the worker says that with them
    /// it must end with this code. It proves nothing alone: the check without them must have really passed. 1 is what every
    /// failed test gives, and from 126 on the shell itself speaks, so those are never expected.
    /// </summary>
    public static (int Code, string Normal)? RefusedOnPurpose(string? command, string? evidence)
    {
        var said = Expected.Match(evidence ?? "");
        var text = ActivityEvidence.UnwrapShell(command ?? "").Trim();
        var settings = Settings.Match(text);
        if (!said.Success || !settings.Success || Split(text) is not { Count: 1 }) return null;
        var code = int.Parse(said.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        return code is < 2 or > 125 ? null : (code, text[settings.Length..]);
    }

    static readonly Regex ComparesNoIndex = new(@"^git (?:-\S+ )*diff(?=.*\s--no-index\s)(?=.*\s--check\s)(?!.*\s(?:--exit-code|--quiet)\s)", RegexOptions.CultureInvariant);
    static readonly Regex SaysProblem = new(@"^(?:(?:error|fatal|usage|warning): |.+:\d+: )", RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.IgnoreCase);

    /// <summary>
    /// "git diff --no-index --check -- /dev/null new.ts" looks for bad spaces in a file that git does not know yet. It ends
    /// with 1 only because the two files differ, which a new file always does, and with 3 when it finds bad spaces.
    /// That 1 read as "Tests failed" on finished work (owner, 24 December 2026). A file it cannot read also gives 1, but says so.
    /// </summary>
    public static bool OnlyDiffers(string? command, int? exit, string? output) =>
        exit == 1 && !SaysProblem.IsMatch(output ?? "") && Split(ActivityEvidence.UnwrapShell(command ?? "")) is { } parts &&
        parts.All(part => part.Before is "" or "&&") && parts.Where(part => Folder(part.Text) is null).ToList() is [var only] && ComparesNoIndex.IsMatch(only.Text + " ");

    static readonly Regex ForOthers = new(
        @"\b(?:left|leave|reserved|deferred|lasciat[oaie]|riservat[oaie]|rimandat[oaie])\s+(?:for|to|until|al|alla|alle|ai|a|per)\s+(?:the\s+|il\s+|la\s+|le\s+)?(?:owner|user|ci|github|later|next|following|job|parts?|proprietario|utente|parti|parte)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Something the worker lists as not run because it is not its job: "Windows CI and parts 2/3: left for the owner"
    /// stopped finished work whose tests had all passed (owner's attempt-362, 25 December 2026). Text that names a test,
    /// a build or another check still counts as one that did not run, whoever it is left to.
    /// </summary>
    public static bool LeftForOthers(string? command, string? evidence) =>
        ForOthers.IsMatch(evidence ?? "") && !NamesCheck.IsMatch(command ?? "");

    static readonly Regex Script = new(@"^(?:python3?|node) -(?:c|e) ", RegexOptions.CultureInvariant);
    // The same script given on the lines below: "python3 - <<'PY'" up to the closing word, with nothing after it. A long
    // command is saved with its end cut off.
    static readonly Regex ScriptBelow = new(@"^(?:python3?|node)(?: -)? <<-?[ ]?(?:'(?<end>\w+)'|""(?<end>\w+)""|(?<end>\w+))[ \t]*\r?\n(?:.*?\n)??(?:[ \t]*\k<end>\s*$|.*\[excerpt truncated\]\s*$)",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);
    static readonly Regex StartsOthers = new(@"subprocess|os\.system|os\.popen|child_process|exec(?:File)?Sync", RegexOptions.CultureInvariant);
    static readonly Regex ShellCouldNotRead = new(@"^\S*(?:bash|zsh|sh): .*(?:unexpected EOF while looking for matching|syntax error)", RegexOptions.CultureInvariant);

    /// <summary>
    /// One script that the worker typed into the command itself ("python3 -c …" or "python3 - &lt;&lt;'PY'"), which starts no
    /// other program. The project does not hold it, so nobody can run it again.
    /// </summary>
    public static bool OnlyTyped(string? command)
    {
        var text = ActivityEvidence.UnwrapShell(command ?? "");
        return (Script.IsMatch(text) || ScriptBelow.Match(text) is { Success: true } below && EndsOnce(text, below.Groups["end"].Value)) && !StartsOthers.IsMatch(text);
    }

    // The first line that is only the closing word ends the script: anything after it is another command.
    static bool EndsOnce(string text, string end)
    {
        var lines = text.TrimEnd().Split('\n').Skip(1).Select(line => line.Trim()).ToList();
        var at = lines.IndexOf(end);
        return at < 0 || at == lines.Count - 1;
    }

    /// <summary>
    /// Whether one typed script is another one written again: most of its lines are the same. The worker corrected its
    /// own check, so the last run of it counts.
    /// </summary>
    public static bool TypedAgain(string? later, string? earlier)
    {
        if (!OnlyTyped(later) || !OnlyTyped(earlier)) return false;
        static HashSet<string> Lines(string? text) => ActivityEvidence.UnwrapShell(text ?? "").Split('\n').Skip(1).Select(line => line.Trim()).Where(line => line.Length > 3).ToHashSet(StringComparer.Ordinal);
        var (now, before) = (Lines(later), Lines(earlier));
        return before.Count >= 3 && before.Count(now.Contains) * 2 > before.Count;
    }

    /// <summary>
    /// A failed command that only tried to write this attempt's own report. The report was then written another way, or
    /// the step has no result and fails for that, so the slip is not a failed test (owner's attempt-253, 22 December 2026:
    /// 29 tests passed and the lead sent the work back). Either the shell could not read the line, so nothing of it ran,
    /// or it is one script that starts no other program.
    /// </summary>
    public static bool OnlyWritesReport(string? command, string? output, string? attemptId)
    {
        var text = ActivityEvidence.UnwrapShell(command ?? "");
        if (string.IsNullOrWhiteSpace(attemptId) || !text.Replace('\\', '/').Contains("/results/" + attemptId + ".json", StringComparison.Ordinal)) return false;
        // A long command is saved with its end cut off, on a line of its own.
        var oneLine = !text.Replace("\n[excerpt truncated]", "").Contains('\n');
        return (oneLine && ShellCouldNotRead.IsMatch((output ?? "").Trim())) ||
            (Script.IsMatch(text) && !StartsOthers.IsMatch(text) && Split(text) is { Count: 1 });
    }

    public static Relation Relate(string? ran, string? check)
    {
        // Records saved before a wrapper was understood still hold it.
        ran = ActivityEvidence.UnwrapShell(ran ?? "");
        check = (check ?? "").Trim();
        if (ran.Length == 0 || check.Length == 0) return Relation.Unrelated;
        if (string.Equals(ran, check, StringComparison.Ordinal)) return Relation.IsCheck;

        var note = FolderNote.Match(check);
        var claim = Split(note.Success ? check[..note.Index] : check);
        // A named check that itself hides an exit code can only be met by the same text.
        if (claim is null || claim.Any(part => part.Before is not ("" or "&&"))) return Relation.Unrelated;
        var wanted = claim.Where(part => Folder(part.Text) is null).Select(part => part.Text).ToList();
        var parts = Split(ran);
        if (parts is null || wanted.Count == 0 || !wanted.All(text => parts.Any(part => part.Text == text))) return Relation.Unrelated;

        var checkFolder = note.Success && note.Groups["dir"].Success ? note.Groups["dir"].Value.Trim() : claim.Select(part => Folder(part.Text)).LastOrDefault(dir => dir is not null);
        var ranFolder = parts.Select(part => Folder(part.Text)).LastOrDefault(dir => dir is not null);
        if (checkFolder is not null && ranFolder is not null && !SameFolder(checkFolder, ranFolder)) return Relation.Unrelated;

        // The exit code covers the && chain at the end; anything before a ";" or a new line is not in it.
        var chain = parts.FindLastIndex(part => part.Before is ";");
        var last = parts.Skip(Math.Max(0, chain)).ToList();
        if (last.Skip(1).Any(part => part.Before != "&&") || !wanted.All(text => last.Any(part => part.Text == text))) return Relation.Unclear;
        return last.All(part => Folder(part.Text) is not null || wanted.Contains(part.Text)) ? Relation.IsCheck : Relation.ProvesPass;
    }

    static readonly Regex PythonWord = new(@"(?<=^\s*|(?:&&|\|\||[;|\n])\s*)python(?=\s)", RegexOptions.CultureInvariant);

    /// <summary>
    /// The same command with "python3" for each "python", or null when it runs no "python". Ubuntu has no "python", so a
    /// finished job whose check was written that way was sent back twice (owner, 29 December 2026).
    /// </summary>
    public static string? WithPython3(string? command)
    {
        var text = ActivityEvidence.UnwrapShell(command ?? "");
        return PythonWord.IsMatch(text) ? PythonWord.Replace(text, "python3") : null;
    }

    static readonly Regex RunsTests = new(@"^(?:--test|unittest|pytest|test|test:\S+|jest|vitest|mocha)$", RegexOptions.CultureInvariant);
    // How much dotnet prints, with the level as a word of its own.
    static readonly Regex Wordy = new(@"(?<=^dotnet test\s.*)\s(?:-v|--verbosity)\s+(?:q|quiet|m|minimal|n|normal|d|detailed|diag|diagnostic)(?=\s|$)", RegexOptions.CultureInvariant);
    static readonly Regex ChangesNoTest = new(@"^(?:--no-restore|--nologo|-v+|-q+|-B|--verbose|--quiet|PYTHONDONTWRITEBYTECODE=1)$", RegexOptions.CultureInvariant);
    static readonly Regex PicksTests = new(@"^(?:--filter|-k|-t|--testNamePattern|--test-name-pattern|-g|--grep)(?<value>=\S+)?$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Whether one run of tests holds all the tests of another: "unittest test_a" holds "unittest test_a.One", and
    /// "dotnet test X" holds "dotnet test X --filter Y". Only the text is compared, and any other difference is a no.
    /// The wider run may be one of several joined with "&amp;&amp;": when they passed, it did.
    /// </summary>
    public static bool Covers(string? whole, string? part)
    {
        static List<(string? Folder, string Text)> Runs(string? command)
        {
            var runs = new List<(string? Folder, string Text)>();
            if (Split(ActivityEvidence.UnwrapShell(command ?? "")) is not { } parts || parts.Any(item => item.Before is not ("" or "&&"))) return runs;
            string? folder = null;
            foreach (var item in parts)
                if (Folder(item.Text) is { } dir) folder = dir;
                else runs.Add((folder, item.Text));
            return runs;
        }
        return Runs(part) is [var some] && Runs(whole).Any(all => Holds(all, some));
    }

    static readonly Regex FullPath = new(@"^(?:/|[A-Za-z]:[/\\])(?:[^\s""']*[/\\])?((?:node|npm|npx|python3?|dotnet|go|cargo)(?:\.exe|\.cmd)?)$", RegexOptions.CultureInvariant);

    // "native/App.Tests/App.Tests.csproj" is the project of the folder "native/App.Tests".
    static readonly Regex ProjectFile = new(@"^((?:.*/)?([^/]+))/\2\.(?:cs|fs|vb)proj$", RegexOptions.CultureInvariant);
    static string ProjectFolder(string word) => ProjectFile.Replace(word, "$1").TrimEnd('/');

    static bool Holds((string? Folder, string Text) all, (string? Folder, string Text) some)
    {
        static List<string> Words(string text) => Wordy.Replace(text, "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(word => !ChangesNoTest.IsMatch(word)).ToList();

        if (all.Folder is not null && some.Folder is not null && !SameFolder(all.Folder, some.Folder)) return false;
        var (wide, narrow) = (Words(all.Text), Words(some.Text));
        // The same program by its full path: the system's Node.js could not run the tests, the right one did (owner's
        // attempt-389, 27 December 2026).
        if (wide.Count > 0 && narrow.Count > 0 && FullPath.Match(wide[0]) is { Success: true } program && !FullPath.IsMatch(narrow[0])) wide[0] = program.Groups[1].Value;
        // Planwharf's own run names the project file, a worker often only its folder.
        if (wide is ["dotnet", "test", ..]) (wide, narrow) = (wide.Select(ProjectFolder).ToList(), narrow.Select(ProjectFolder).ToList());
        var runner = wide.FindIndex(RunsTests.IsMatch);
        if (runner < 0 || narrow.Count < wide.Count) return false;
        for (var i = 0; i < wide.Count; i++)
        {
            if (wide[i] == narrow[i]) continue;
            if (i <= runner || wide[i].StartsWith('-') || !new[] { ".", "::", "/" }.Any(sign => narrow[i].StartsWith(wide[i].TrimEnd('/') + sign, StringComparison.Ordinal))) return false;
        }
        for (var i = wide.Count; i < narrow.Count; i++)
        {
            var picks = PicksTests.Match(narrow[i]);
            if (!picks.Success || (!picks.Groups["value"].Success && ++i >= narrow.Count)) return false;
        }
        return true;
    }

    static string? Folder(string part) => part.StartsWith("cd ", StringComparison.Ordinal) ? part[3..].Trim() : null;

    static bool SameFolder(string left, string right)
    {
        static string Clean(string dir) => dir.Trim().Trim('"', '\'', '`').Replace('\\', '/').TrimEnd('/');
        var (a, b) = (Clean(left), Clean(right));
        if (a.StartsWith("./", StringComparison.Ordinal)) a = a[2..];
        if (b.StartsWith("./", StringComparison.Ordinal)) b = b[2..];
        return a == b || a.EndsWith("/" + b, StringComparison.Ordinal) || b.EndsWith("/" + a, StringComparison.Ordinal);
    }

    // Splits at the top-level operators, or returns null for text that this simple reading cannot follow.
    static List<(string Before, string Text)>? Split(string command)
    {
        var parts = new List<(string, string)>();
        var text = new StringBuilder();
        var before = "";
        var quote = '\0';
        void Close(string next)
        {
            var part = PathPrefix.Replace(text.ToString().Trim(), "");
            for (var match = Redirect.Match(part); match.Success; match = Redirect.Match(part)) part = part[..match.Index];
            text.Clear();
            // A blank line, or the line break after "&&", adds nothing: the operator before it stays.
            if (part.Length > 0) { parts.Add((before, part)); before = next; }
        }
        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            if (quote != '\0')
            {
                text.Append(c);
                if (c == '\\' && quote == '"' && i + 1 < command.Length) text.Append(command[++i]);
                else if (c == quote) quote = '\0';
                continue;
            }
            if (c == '\\' && i + 1 < command.Length) { text.Append(c).Append(command[++i]); continue; }
            if (c is '"' or '\'') { quote = c; text.Append(c); continue; }
            // Groups, substitutions and here-documents need a real shell parser.
            if (c is '(' or ')' or '`' or '#' || (c == '<' && i + 1 < command.Length && command[i + 1] == '<')) return null;
            var next = i + 1 < command.Length ? command[i + 1] : '\0';
            if (c == '&' && next == '&') { Close("&&"); i++; }
            else if (c == '|') { Close("|"); if (next is '|' or '&') i++; }
            else if (c is ';' or '\n') Close(";");
            else if (c == '&' && next != '>' && !(i > 0 && command[i - 1] == '>')) return null;
            else text.Append(c);
        }
        if (quote != '\0') return null;
        // An operator with nothing after it is not a command that ran.
        if (before is ("&&" or "|") && string.IsNullOrWhiteSpace(text.ToString())) return null;
        Close("");
        return parts.Count == 0 ? null : parts;
    }
}
