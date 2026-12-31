using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Planwharf.Native.Tests;

[CollectionDefinition("Localization", DisableParallelization = true)]
public sealed class LocalizationCollection;

[Collection("Localization")]
public sealed class LocalizationTests : IDisposable
{
    readonly string previousLanguage = Strings.CurrentLanguage;
    readonly string previousFile = Prefs.File;
    readonly AlertOptions previousAlerts = Prefs.Alerts;
    readonly string previousTheme = Prefs.Theme, previousInk = Prefs.Ink, previousAccent = Prefs.Accent;
    readonly string directory = Path.Combine(AppContext.BaseDirectory, "localization-" + Guid.NewGuid().ToString("N"));

    public LocalizationTests()
    {
        Directory.CreateDirectory(directory);
        Prefs.File = Path.Combine(directory, "native-window.json");
    }

    public void Dispose()
    {
        Prefs.Save(theme: previousTheme, ink: previousInk, accent: previousAccent, alerts: previousAlerts);
        Prefs.File = previousFile;
        Directory.Delete(directory, true);
    }

    [Fact]
    public void Split_card_labels_have_explicit_Italian_text_without_translating_part_titles()
    {
        Assert.Equal("Troppo grande per una sola pull request: diviso in {0} parti",
            Strings.T("Too big for one pull request: split into {0} parts", "it"));
        Assert.Equal("Fai tutto in una volta", Strings.T("Do it all at once", "it"));
        Assert.Equal("Parte {0}: {1}, {2}, branch {3}", Strings.T("Part {0}: {1}, {2}, branch {3}", "it"));
        Assert.Equal("Owner's original goal", Strings.T("Owner's original goal", "it"));
        Assert.Equal("Do it all at once", Strings.T("Do it all at once", "en"));
    }

    [Fact]
    public void Split_chain_stop_reasons_have_localized_labels_and_sentences()
    {
        string[] codes = ["GOAL_PART_BUILT", "GOAL_PART_PR_CLOSED", "GOAL_SPLIT_PAUSED", "GOAL_PART_FAILED"];
        foreach (var code in codes)
        {
            var label = ProjectViews.StopLabel(code);
            var sentence = ProjectViews.StopSentence(code);
            Assert.False(string.IsNullOrWhiteSpace(label));
            Assert.NotEqual("The crew stopped.", sentence);
            Assert.DoesNotContain(code.Replace('_', ' '), label, StringComparison.OrdinalIgnoreCase);
            Assert.NotEqual(label, Strings.T(label, "it"));
            Assert.NotEqual(sentence, Strings.T(sentence, "it"));
        }
        Assert.Contains("Waiting", ProjectViews.StopLabel("GOAL_PART_BUILT"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Merge", ProjectViews.StopSentence("GOAL_PART_BUILT"), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ProjectViews.StopLabel("GOAL_PART_FAILED"), ProjectViews.StopLabel("GOAL_PART_FAILED: worker crashed"));
        Assert.EndsWith(": worker crashed", ProjectViews.StopSentence("GOAL_PART_FAILED: worker crashed"), StringComparison.Ordinal);
        Assert.Equal("en", Strings.CurrentLanguage);
    }

    [Fact]
    public void Split_view_maps_multi_part_statuses_across_stages_and_restricts_whole_goal_override()
    {
        const string goal = "Deliver split feature across three PRs";
        var goalId = GoalSplitting.GoalId(goal);
        var row = new JsonObject
        {
            ["id"] = "alpha",
            ["goal"] = goal,
            ["megaTask"] = new JsonObject { ["id"] = "mt-1", ["taskId"] = "task-p1", ["status"] = "COMPLETE" },
            ["subTasks"] = new JsonArray(new JsonObject { ["status"] = "PENDING" }),
            ["goalSize"] = new JsonObject
            {
                ["verdict"] = "too-big",
                ["goalId"] = goalId,
                ["taskId"] = "task-parent",
                ["parts"] = new JsonArray(
                    new JsonObject { ["id"] = goalId + "-p1", ["title"] = "Part 1", ["branch"] = "feat/p1", ["status"] = "merged" },
                    new JsonObject { ["id"] = goalId + "-p2", ["title"] = "Part 2", ["branch"] = "feat/p2", ["status"] = "suggested" },
                    new JsonObject { ["id"] = goalId + "-p3", ["title"] = "Part 3", ["branch"] = "feat/p3", ["status"] = "suggested" })
            },
            ["goalSplit"] = new JsonObject
            {
                ["goalId"] = goalId,
                ["partId"] = goalId + "-p2",
                ["partNumber"] = 2,
                ["previousTaskId"] = "task-p1",
                ["stage"] = "preparing"
            }
        };

        // During preparing/prepared before part 2's task exists, previousTaskId keeps the split card visible.
        var preparing = ProjectViews.Split(row);
        Assert.NotNull(preparing);
        Assert.Equal(["merged", "building", "suggested"], preparing!.Parts.Select(p => p.Status));
        Assert.False(preparing.CanDoWhole);

        // Once part 3 finishes in complete stage, all parts appear merged.
        row["megaTask"]!["taskId"] = "task-p3";
        row["goalSize"]!["parts"]![1]!["status"] = "merged";
        row["goalSplit"]!["partId"] = goalId + "-p3";
        row["goalSplit"]!["partNumber"] = 3;
        row["goalSplit"]!["partTaskId"] = "task-p3";
        row["goalSplit"]!["stage"] = "complete";
        var complete = ProjectViews.Split(row)!;
        Assert.Equal(["merged", "merged", "merged"], complete.Parts.Select(p => p.Status));
        Assert.False(complete.CanDoWhole);

        // Even if partNumber is omitted on a READY_FOR_APPROVAL proposal, merged/built parts disallow Do it all at once.
        row["megaTask"]!["status"] = "READY_FOR_APPROVAL";
        row["goalSplit"]!.AsObject().Remove("partNumber");
        row["goalSplit"]!["stage"] = "proposed";
        Assert.False(ProjectViews.Split(row)!.CanDoWhole);

        // Only an unstarted part 1 proposal allows Do it all at once.
        row["goalSize"]!["parts"]![0]!["status"] = "building";
        row["goalSize"]!["parts"]![1]!["status"] = "suggested";
        row["goalSize"]!["parts"]![2]!["status"] = "suggested";
        row["goalSplit"]!["partId"] = goalId + "-p1";
        row["goalSplit"]!["partNumber"] = 1;
        row["goalSplit"]!["partTaskId"] = "task-p1";
        row["megaTask"]!["taskId"] = "task-p1";
        Assert.True(ProjectViews.Split(row)!.CanDoWhole);

        // Dropped override keeps all parts dropped and disables Do it all at once.
        row["goalSize"]!["override"] = "whole";
        var dropped = ProjectViews.Split(row)!;
        Assert.Equal(["dropped", "dropped", "dropped"], dropped.Parts.Select(p => p.Status));
        Assert.False(dropped.CanDoWhole);
    }

    [Fact]
    public void Truthful_check_outcome_labels_and_lines_have_Italian_translations()
    {
        var translations = new (string English, string ExpectedItalian)[]
        {
            ("Tests did not run", "I test non sono stati eseguiti"),
            ("Tests did not run: {0}", "I test non sono stati eseguiti: {0}"),
            ("Tests failed: {0}", "I test non sono riusciti: {0}"),
            ("Tests or checks failed.", "I test o i controlli non sono riusciti."),
            ("Tests timed out: {0}", "Tempo scaduto per i test: {0}"),
            ("Tests timed out.", "Tempo scaduto per i test."),
            ("Tests were reported, but execution was not observed.", "I test sono stati segnalati, ma l’esecuzione non è stata osservata."),
            ("Check results could not be confirmed.", "Non è stato possibile confermare i risultati dei controlli."),
            ("No runtime tests were required or run.", "Nessun test di esecuzione è stato richiesto o eseguito."),
            ("No observed test results recorded.", "Nessun risultato osservato dei test registrato."),
            ("Tests passed, but the lead did not confirm the goal: check the result.", "I test sono stati superati, ma il lead non ha confermato l’obiettivo: controlla il risultato."),
            ("Work finished, but the lead did not confirm the goal: check the result.", "Lavoro terminato, ma il lead non ha confermato l’obiettivo: controlla il risultato."),
            ("Checks failed", "Controlli non riusciti"),
            ("Checks timed out", "Tempo scaduto per i controlli"),
            ("Finished: check the result", "Terminato: controlla il risultato"),
            ("All {0} finished, but tests did not run: check the result before you rely on it.", "Tutti i {0} sono terminati, ma i test non sono stati eseguiti: controlla il risultato prima di farvi affidamento."),
            ("All {0} finished, but checks failed: check the result before you rely on it.", "Tutti i {0} sono terminati, ma i controlli non sono riusciti: controlla il risultato prima di farvi affidamento."),
            ("All {0} finished, but checks timed out: check the result before you rely on it.", "Tutti i {0} sono terminati, ma è scaduto il tempo dei controlli: controlla il risultato prima di farvi affidamento."),
            ("All {0} finished, but no observed checks were recorded: check the result before you rely on it.", "Tutti i {0} sono terminati, ma non sono stati registrati controlli osservati: controlla il risultato prima di farvi affidamento."),
            ("Tests passed and verification confirmed the goal.", "I test sono stati superati e la verifica ha confermato l’obiettivo."),
        };

        foreach (var (english, expectedItalian) in translations)
        {
            Assert.Equal(english, Strings.T(english));
            Assert.Equal(english, Strings.T(english, "en"));
            Assert.Equal(english, Strings.T(english, "fr"));
            var actualItalian = Strings.T(english, "it");
            Assert.Equal(expectedItalian, actualItalian);
            Assert.NotEqual(english, actualItalian);
            if (english.Contains("{0}", StringComparison.Ordinal))
            {
                var formattedEnglish = Strings.Format(english, "npm test");
                Assert.Contains("npm test", formattedEnglish, StringComparison.Ordinal);
                Assert.DoesNotContain("{0}", formattedEnglish, StringComparison.Ordinal);

                var formattedItalian = string.Format(Strings.Culture, actualItalian, "npm test");
                Assert.Contains("npm test", formattedItalian, StringComparison.Ordinal);
                Assert.DoesNotContain("{0}", formattedItalian, StringComparison.Ordinal);
            }
        }
        Assert.Equal(translations.Length, translations.Select(t => t.English).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(translations.Length, translations.Select(t => t.ExpectedItalian).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("en", Strings.CurrentLanguage);
    }

    [Fact]
    public void Inline_decision_labels_have_explicit_English_and_Italian_text()
    {
        var translations = new (string English, string ExpectedItalian)[]
        {
            ("Yes", "Sì"),
            ("No", "No"),
            ("Needs your decision", "Serve una tua decisione"),
            ("Let the lead decide", "Lascia decidere al lead"),
            ("Or write your answer", "Oppure scrivi la tua risposta"),
            ("Send", "Invia"),
            ("Suggestion: {0}", "Suggerimento: {0}"),
            ("Could break something", "Potrebbe rompere qualcosa"),
            ("Accept: {0}", "Accetta: {0}"),
            ("Accept suggestion", "Accetta suggerimento"),
            ("Lead asks for your decision", "Il lead chiede una tua decisione"),
            ("Could not save your answer. Try again.", "Non è stato possibile salvare la risposta. Riprova."),
        };

        foreach (var (english, expectedItalian) in translations)
        {
            Assert.Equal(english, Strings.T(english));
            Assert.Equal(english, Strings.T(english, "en"));
            Assert.Equal(english, Strings.T(english, "fr"));
            Assert.Equal(expectedItalian, Strings.T(english, "it"));
            if (expectedItalian != english)
                Assert.NotEqual(english, Strings.T(english, "it"));

            if (english.Contains("{0}", StringComparison.Ordinal))
            {
                Assert.Contains("npm test", Strings.Format(english, "npm test"), StringComparison.Ordinal);
                Assert.DoesNotContain("{0}", Strings.Format(english, "npm test"), StringComparison.Ordinal);

                var formattedItalian = string.Format(Strings.Culture, expectedItalian, "npm test");
                Assert.Contains("npm test", formattedItalian, StringComparison.Ordinal);
                Assert.DoesNotContain("{0}", formattedItalian, StringComparison.Ordinal);
            }
        }

        // Shared decision controls keep working in both languages.
        Assert.Equal("Yes", Strings.T("Yes"));
        Assert.Equal("Sì", Strings.T("Yes", "it"));
        Assert.Equal("No", Strings.T("No"));
        Assert.Equal("No", Strings.T("No", "it"));

        // Both cultures format the placeholder without leaking it.
        foreach (var culture in new[] { "en-US", "it-IT" })
        {
            var formatted = string.Format(CultureInfo.GetCultureInfo(culture), Strings.T("Suggestion: {0}", "it"), "npm test");
            Assert.Contains("npm test", formatted, StringComparison.Ordinal);
            Assert.DoesNotContain("{0}", formatted, StringComparison.Ordinal);
        }

        Assert.Equal(translations.Length, translations.Select(t => t.English).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(translations.Length, translations.Select(t => t.ExpectedItalian).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("en", Strings.CurrentLanguage);
    }

    [Fact]
    public void Factory_and_pipeline_labels_localize_with_English_fallback_and_keep_Talk_Plan_distinct()
    {
        var saved = Strings.CurrentLanguage;
        try
        {
            var entries = new (string Key, string ExpectedEnglish, string ExpectedItalian)[]
            {
                ("Factory navigation: Talk", "Talk", "Parla"),
                ("Factory navigation: Factory", "Factory", "Fabbrica"),
                ("Factory", "Factory", "Fabbrica"),
                ("Put it in the factory", "Put it in the factory", "Mettilo in fabbrica"),
                ("Loading factory\u2026", "Loading factory\u2026", "Caricamento della fabbrica\u2026"),
                ("Factory is unavailable.", "Factory is unavailable.", "La fabbrica non è disponibile."),
                ("Loading pipeline jobs\u2026", "Loading pipeline jobs\u2026", "Caricamento delle attività in pipeline\u2026"),
                ("Pipeline jobs are unavailable.", "Pipeline jobs are unavailable.", "Le attività in pipeline non sono disponibili."),
                ("Select an existing project.", "Select an existing project.", "Seleziona un progetto esistente."),
                ("No pipeline jobs yet.", "No pipeline jobs yet.", "Nessuna attività in pipeline per ora."),
                ("No pipeline jobs yet for {0}.", "No pipeline jobs yet for {0}.", "Nessuna attività in pipeline per {0}."),
                ("Request", "Request", "Richiesta"),
                ("Questions", "Questions", "Domande"),
                ("Spec and tests", "Spec and tests", "Specifica e test"),
                ("Build ⇄ Review", "Build ⇄ Review", "Costruzione ⇄ Revisione"),
                ("Checks", "Checks", "Controlli"),
                ("Pull request", "Pull request", "Pull request"),
                ("Merged", "Merged", "Integrata"),
                ("round {0} of {1}", "round {0} of {1}", "giro {0} di {1}"),
                ("{0} is reviewing task {1} of {2}", "{0} is reviewing task {1} of {2}", "{0} sta revisionando l’attività {1} di {2}"),
                ("{0} is building task {1} of {2}", "{0} is building task {1} of {2}", "{0} sta costruendo l’attività {1} di {2}"),
                ("Needs you: merge failed ({0})", "Needs you: merge failed ({0})", "Serve il tuo intervento: merge non riuscito ({0})"),
                ("Pull request #{0} open", "Pull request #{0} open", "Pull request #{0} aperta"),
                ("Requests", "Requests", "Richieste"),
                ("Specification", "Specification", "Specifica"),
                ("Builds", "Builds", "Costruisce"),
                ("Tests", "Tests", "Test"),
                ("Reviews chosen by risk", "Reviews chosen by risk", "Revisioni in base al rischio"),
                ("Approve", "Approve", "Approva"),
                ("You decide", "You decide", "Decidi tu"),
                ("Code", "Code", "Codice"),
                ("Interface", "Interface", "Interfaccia"),
                ("Security", "Security", "Sicurezza"),
                ("not needed", "not needed", "non serve"),
                ("Low risk", "Low risk", "Rischio basso"),
                ("Medium risk", "Medium risk", "Rischio medio"),
                ("High risk", "High risk", "Rischio alto"),
                ("unclear? asks you", "unclear? asks you", "non chiaro? ti chiede"),
                ("tests failed: back to the builder", "tests failed: back to the builder", "test falliti: torna al costruttore"),
                ("changes: the same builder corrects", "changes: the same builder corrects", "modifiche: lo stesso costruttore corregge"),
                ("ok", "ok", "ok"),
                ("doubt", "doubt", "dubbio"),
                ("Requests, questions, specification, builds and tests, reviews chosen by risk, approve, pull request or you decide.", "Requests, questions, specification, builds and tests, reviews chosen by risk, approve, pull request or you decide.", "Richieste, domande, specifica, costruzione e test, revisioni in base al rischio, approvazione, pull request oppure decidi tu."),
                ("Routing not recorded", "Routing not recorded", "Assegnazioni non registrate"),
                ("Routing unavailable", "Routing unavailable", "Assegnazioni non disponibili"),
                ("Building job", "Building job", "Costruzione dell’attività"),
                ("Testing job", "Testing job", "Test dell’attività"),
                ("Reviewing job", "Reviewing job", "Revisione dell’attività"),
                ("Grill questions", "Grill questions", "Domande di chiarimento"),
                ("No open grill questions.", "No open grill questions.", "Nessuna domanda di chiarimento in attesa."),
                ("Grill questions are unavailable.", "Grill questions are unavailable.", "Le domande di chiarimento non sono disponibili."),
                ("{0} question", "{0} question", "{0} domanda"),
                ("{0} questions", "{0} questions", "{0} domande"),
                ("{0} job", "{0} job", "{0} attività"),
                ("{0} jobs", "{0} jobs", "{0} attività"),
                ("Maximum {0} jobs at once", "Maximum {0} jobs at once", "Massimo {0} attività insieme"),
                ("Concurrency limit not recorded", "Concurrency limit not recorded", "Limite di attività contemporanee non registrato"),
                ("Click a job chip to open it in Talk.", "Click a job chip to open it in Talk.", "Clicca un riquadro per aprire l’attività in Parla."),
                ("Viewing factory job: {0}", "Viewing factory job: {0}", "Attività della fabbrica aperta: {0}"),
                ("Job {0}, {1}, {2}", "Job {0}, {1}, {2}", "Attività {0}, {1}, {2}"),
                ("Request rejected", "Request rejected", "Richiesta rifiutata"),
                ("Request withdrawn", "Request withdrawn", "Richiesta ritirata"),
                ("Invalid risk or part flags", "Invalid risk or part flags", "Rischio o indicatori delle parti non validi"),
                ("No routing row for {0}", "No routing row for {0}", "Nessuna assegnazione configurata per {0}"),
                ("No eligible model for {0}", "No eligible model for {0}", "Nessun modello idoneo per {0}"),
                ("Invalid job branch name", "Invalid job branch name", "Nome del ramo dell’attività non valido"),
                ("Acceptance gate unavailable", "Acceptance gate unavailable", "Controllo di accettazione non disponibile"),
                ("Conflict with main", "Conflict with main", "Conflitto con main"),
                ("Checks failed after syncing with main", "Checks failed after syncing with main", "Controlli non superati dopo la sincronizzazione con main"),
                ("An unexpected pull request already exists", "An unexpected pull request already exists", "Esiste già una pull request inattesa"),
                ("Could not open pull request", "Could not open pull request", "Non è stato possibile aprire la pull request"),
                ("Work folder has unsaved changes", "Work folder has unsaved changes", "La cartella di lavoro contiene modifiche non salvate"),
                ("Needs you", "Needs you", "Serve il tuo intervento"),
                ("Needs you: {0}", "Needs you: {0}", "Serve il tuo intervento: {0}"),
                ("Needs you: merge locally or push", "Needs you: merge locally or push", "Serve il tuo intervento: esegui il merge in locale o fai push"),
                ("Needs you: answer author questions", "Needs you: answer author questions", "Serve il tuo intervento: rispondi alle domande dell’autore"),
                ("Needs you: approve spec and tests", "Needs you: approve spec and tests", "Serve il tuo intervento: approva specifica e test"),
                ("Needs you: merge pull request", "Needs you: merge pull request", "Serve il tuo intervento: esegui il merge della pull request"),
                ("Needs you: review rounds limit reached", "Needs you: review rounds limit reached", "Serve il tuo intervento: raggiunto il limite di giri di revisione"),
                ("Needs you: reviewer quota exhausted", "Needs you: reviewer quota exhausted", "Serve il tuo intervento: quota del revisore esaurita"),
                ("Needs you: builder quota exhausted", "Needs you: builder quota exhausted", "Serve il tuo intervento: quota del costruttore esaurita"),
                ("Needs you: acceptance gate failed repeatedly", "Needs you: acceptance gate failed repeatedly", "Serve il tuo intervento: il controllo di accettazione è fallito ripetutamente"),
            };

            foreach (var (key, expectedEnglish, expectedItalian) in entries)
            {
                Strings.CurrentLanguage = "en";
                Assert.Equal(expectedEnglish, Strings.T(key));
                Assert.Equal(expectedEnglish, Strings.T(key, "en"));
                Assert.Equal(expectedEnglish, Strings.T(key, "fr"));
                Assert.Equal(expectedItalian, Strings.T(key, "it"));

                if (key.Contains("{2}", StringComparison.Ordinal))
                {
                    Strings.CurrentLanguage = "en";
                    var enFmt = Strings.Format(key, "Gemini", 2, 4);
                    Assert.Contains("Gemini", enFmt, StringComparison.Ordinal);
                    Assert.Contains("2", enFmt, StringComparison.Ordinal);
                    Assert.Contains("4", enFmt, StringComparison.Ordinal);
                    Assert.DoesNotContain("{", enFmt, StringComparison.Ordinal);

                    Strings.CurrentLanguage = "it";
                    var itFmt = Strings.Format(key, "Gemini", 2, 4);
                    Assert.Contains("Gemini", itFmt, StringComparison.Ordinal);
                    Assert.Contains("2", itFmt, StringComparison.Ordinal);
                    Assert.Contains("4", itFmt, StringComparison.Ordinal);
                    Assert.DoesNotContain("{", itFmt, StringComparison.Ordinal);
                }
                else if (key.Contains("{1}", StringComparison.Ordinal))
                {
                    Strings.CurrentLanguage = "en";
                    var enFmt = Strings.Format(key, 1, 3);
                    Assert.DoesNotContain("{", enFmt, StringComparison.Ordinal);

                    Strings.CurrentLanguage = "it";
                    var itFmt = Strings.Format(key, 1, 3);
                    Assert.DoesNotContain("{", itFmt, StringComparison.Ordinal);
                }
                else if (key.Contains("{0}", StringComparison.Ordinal))
                {
                    Strings.CurrentLanguage = "en";
                    var enFmt = Strings.Format(key, "alpha");
                    Assert.Contains("alpha", enFmt, StringComparison.Ordinal);
                    Assert.DoesNotContain("{", enFmt, StringComparison.Ordinal);

                    Strings.CurrentLanguage = "it";
                    var itFmt = Strings.Format(key, "alpha");
                    Assert.Contains("alpha", itFmt, StringComparison.Ordinal);
                    Assert.DoesNotContain("{", itFmt, StringComparison.Ordinal);
                }
            }

            // Execution-policy keys stay distinct from Factory navigation keys.
            Assert.Equal("Talk", Strings.T("Talk", "en"));
            Assert.Equal("Talk", Strings.T("Talk", "it"));
            Assert.Equal("Talk", Strings.T("Talk", "fr"));
            Assert.Equal("Plan", Strings.T("Plan", "en"));
            Assert.Equal("Plan", Strings.T("Plan", "it"));
            Assert.Equal("Plan", Strings.T("Plan", "fr"));
            Assert.Equal("Parla", Strings.T("Factory navigation: Talk", "it"));
            Assert.Equal("Fabbrica", Strings.T("Factory navigation: Factory", "it"));
            Assert.NotEqual(Strings.T("Talk", "it"), Strings.T("Factory navigation: Talk", "it"));
        }
        finally
        {
            Strings.CurrentLanguage = saved;
        }
        Assert.Equal("en", Strings.CurrentLanguage);
    }
}
