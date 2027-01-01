using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Planwharf.Engine;
using Planwharf.Native.Core;

namespace Planwharf.Native;

public sealed partial class MainWindow
{
    const string TalkViewMode = "talk";
    const string FactoryViewMode = "factory";
    string viewMode = TalkViewMode;
    internal bool IsFactoryView => viewMode == FactoryViewMode;

    readonly ToggleButton factoryNavTalk = Look.Tab(Strings.T("Factory navigation: Talk"));
    readonly ToggleButton factoryNavFactory = Look.Tab(Strings.T("Factory navigation: Factory"));
    readonly StackPanel factoryNavSwitch = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    readonly StackPanel factoryContent = new() { Spacing = 12, Margin = new Thickness(20) };
    readonly ScrollViewer factoryScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = true,
        IsScrollChainingEnabled = false
    };
    readonly Border factoryView = new() { IsVisible = false, Background = Palette.Background };

    int factoryGeneration;
    FactoryChatTarget? factoryChatTarget;
    int factoryChatTargetSeq;
    bool pendingFactoryChatFocus;
    CancellationTokenSource? factoryCts;
    string? factoryLoadedProjectId;
    FactoryProjectState? factoryState;
    string? factoryRenderSig;
    bool factoryShowExplainer;
    FactoryLoader? factoryLoader;
    PlanwharfApi? factoryLoaderApi;

    void InitFactoryView()
    {
        AutomationProperties.SetAutomationId(factoryNavTalk, "FactoryNavTalk");
        AutomationProperties.SetName(factoryNavTalk, Strings.T("Factory navigation: Talk"));
        factoryNavTalk.Focusable = true;
        AutomationProperties.SetAutomationId(factoryNavFactory, "FactoryNavFactory");
        AutomationProperties.SetName(factoryNavFactory, Strings.T("Factory navigation: Factory"));
        factoryNavFactory.Focusable = true;
        AutomationProperties.SetAutomationId(factoryNavSwitch, "FactoryNavSwitch");
        AutomationProperties.SetName(factoryNavSwitch, Strings.T("Factory"));
        // Compact tabs: no taller than the title line, so the header keeps its height and the thread its room.
        foreach (var tab in new[] { factoryNavTalk, factoryNavFactory }) { tab.Padding = new Thickness(10, 2); tab.FontSize = 13; }
        factoryNavSwitch.Children.Add(factoryNavTalk);
        factoryNavSwitch.Children.Add(factoryNavFactory);
        factoryNavTalk.Click += (_, _) => OpenTalk();
        factoryNavFactory.Click += (_, _) => OpenFactory();
        factoryNavTalk.IsChecked = true;
        factoryNavFactory.IsChecked = false;
        AutomationProperties.SetAutomationId(factoryScroll, "FactoryScroll");
        AutomationProperties.SetName(factoryScroll, Strings.T("Factory"));
        factoryScroll.Content = factoryContent;
        factoryView.Child = factoryScroll;
        AutomationProperties.SetAutomationId(factoryView, "FactoryView");
    }

    public void OpenTalk()
    {
        viewMode = TalkViewMode;
        middle.IsVisible = true;
        factoryView.IsVisible = false;
        factoryNavTalk.IsChecked = true;
        factoryNavFactory.IsChecked = false;
    }

    public void OpenFactory()
    {
        if (closed) return;
        viewMode = FactoryViewMode;
        middle.IsVisible = false;
        factoryView.IsVisible = true;
        factoryNavTalk.IsChecked = false;
        factoryNavFactory.IsChecked = true;
        if (!string.Equals(factoryLoadedProjectId, projectId, StringComparison.Ordinal)
            || (factoryLoaderApi != null && !ReferenceEquals(factoryLoaderApi, api)))
            OnFactoryProjectChanged();
        if (factoryState == null && factoryCts == null && api != null && !string.IsNullOrWhiteSpace(projectId))
            _ = LoadFactoryAsync();
        RenderFactory();
    }

    public void ShowFactory(FactoryProjectState state)
    {
        if (closed) return;
        factoryGeneration++;
        CancelFactoryLoad();
        factoryState = state;
        factoryLoadedProjectId = state.ProjectId;
        factoryRenderSig = null;
        if (IsFactoryView) RenderFactory();
    }

    FactoryLoader EnsureFactoryLoader()
    {
        if (factoryLoader == null || !ReferenceEquals(factoryLoaderApi, api))
        {
            factoryLoaderApi = api;
            factoryLoader = new FactoryLoader(api!);
        }
        return factoryLoader;
    }

    void CancelFactoryLoad()
    {
        var previous = factoryCts;
        factoryCts = null;
        if (previous == null) return;
        try { previous.Cancel(); } catch (ObjectDisposedException) { }
        previous.Dispose();
    }

    internal FactoryChatTarget? ActiveFactoryChatTarget => factoryChatTarget;
    internal int CurrentFactoryGeneration => factoryGeneration;
    internal bool PendingFactoryChatFocus => pendingFactoryChatFocus;

    internal bool IsCurrentFactoryChip(int capturedGeneration, string capturedProjectId, string owningProjectId) =>
        !closed
        && capturedGeneration == factoryGeneration
        && string.Equals(projectId, capturedProjectId, StringComparison.Ordinal)
        && SnapshotHasProject(owningProjectId);

    // Opens Talk for a factory job. Reads only: no chat mode, ask, start, approve, or resume call,
    // and the composer text and decision drafts stay as they are.
    internal bool OpenFactoryJob(
        string targetProjectId,
        string jobId,
        string title,
        int? expectedGeneration = null,
        string? expectedProjectId = null)
    {
        if (closed) return false;
        if (string.IsNullOrWhiteSpace(targetProjectId) || string.IsNullOrWhiteSpace(jobId)) return false;
        if (expectedGeneration is int generation && generation != factoryGeneration) return false;
        if (expectedProjectId != null && !string.Equals(expectedProjectId, projectId, StringComparison.Ordinal)) return false;
        if (!SnapshotHasProject(targetProjectId)) return false;

        if (!string.Equals(targetProjectId, projectId, StringComparison.Ordinal))
            SelectProject(targetProjectId);

        factoryChatTarget = new FactoryChatTarget(targetProjectId, jobId, title ?? "");
        factoryChatTargetSeq++;
        pendingFactoryChatFocus = true;
        threadSig = null;
        OpenTalk();
        Render();
        return true;
    }

    internal void DismissFactoryChatTarget()
    {
        factoryChatTarget = null;
        pendingFactoryChatFocus = false;
        factoryChatTargetSeq++;
        threadSig = null;
        Render();
    }

    bool SnapshotHasProject(string id)
    {
        if (string.IsNullOrEmpty(id) || snapshot?["projects"] is not JsonArray projects) return false;
        foreach (var item in projects)
            if (item is JsonObject row && string.Equals(Str(row["id"]), id, StringComparison.Ordinal))
                return true;
        return false;
    }

    void OnFactoryProjectChanged()
    {
        factoryGeneration++;
        factoryChatTarget = null;
        pendingFactoryChatFocus = false;
        factoryChatTargetSeq++;
        CancelFactoryLoad();
        factoryLoadedProjectId = null;
        factoryState = null;
        factoryRenderSig = null;
        if (IsFactoryView && api != null && !string.IsNullOrWhiteSpace(projectId))
            _ = LoadFactoryAsync();
        else if (IsFactoryView) RenderFactory();
    }

    async Task LoadFactoryAsync()
    {
        if (closed || api == null || string.IsNullOrWhiteSpace(projectId)) return;
        var generation = ++factoryGeneration;
        CancelFactoryLoad();
        var cts = factoryCts = new CancellationTokenSource();
        var requestedProject = projectId;
        factoryLoadedProjectId = requestedProject;
        factoryState = FactoryViews.Loading(requestedProject);
        RenderFactory();
        bool IsCurrent() => !closed && generation == factoryGeneration
            && string.Equals(projectId, requestedProject, StringComparison.Ordinal);
        try
        {
            var loaded = await EnsureFactoryLoader().LoadAsync(requestedProject, cts.Token);
            if (!IsCurrent() || !string.Equals(loaded.ProjectId, requestedProject, StringComparison.Ordinal)
                || loaded.ErrorDetail == "Superseded by a newer factory load.") return;
            factoryState = loaded;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested || !IsCurrent()) { }
        catch (Exception ex)
        {
            if (IsCurrent())
                factoryState = FactoryViews.Unavailable(requestedProject, Strings.T("Factory is unavailable."), ex.Message);
        }
        finally
        {
            if (ReferenceEquals(factoryCts, cts))
            {
                factoryCts = null;
                cts.Dispose();
            }
            if (IsCurrent()) RenderFactory();
        }
    }

    void RenderFactory()
    {
        var state = factoryState;
        if (state != null && (!string.Equals(state.ProjectId, projectId ?? "", StringComparison.Ordinal)
            || (state.PipelineView is { } view && !string.Equals(view.ProjectId, state.ProjectId, StringComparison.Ordinal))))
            state = null;
        state ??= FactoryViews.Unavailable(projectId,
            string.IsNullOrWhiteSpace(projectId) ? Strings.T("Select an existing project.") : Strings.T("Factory is unavailable."));
        var pipeline = state.Status switch
        {
            FactoryLoadStatus.Empty => (state.PipelineView ?? new PipelineProjectView(state.ProjectId, [], state.Explainer)) with { Jobs = [] },
            FactoryLoadStatus.Ready => state.PipelineView,
            _ => null
        };
        var language = Strings.CurrentLanguage;
        var assemblyLine = pipeline == null ? null : FactoryViews.AssemblyLine(pipeline, snapshot, language);
        var signature = JsonSerializer.Serialize(new
        {
            viewMode, language, projectId, state, assemblyLine, factoryShowExplainer, Connected = api != null
        });
        if (factoryRenderSig == signature) return;
        factoryRenderSig = signature;
        factoryContent.Children.Clear();
        var heading = Line(Strings.T("Factory"), Palette.Text, 22);
        AutomationProperties.SetAutomationId(heading, "FactoryHeading");
        AutomationProperties.SetHeadingLevel(heading, 2);
        var refresh = Look.Button(Strings.T("Check again"), "refresh", Look.Kind.Small);
        AutomationProperties.SetAutomationId(refresh, "FactoryRefresh");
        AutomationProperties.SetName(refresh, Strings.T("Check again"));
        refresh.IsEnabled = api != null && !string.IsNullOrWhiteSpace(projectId);
        refresh.Click += (_, _) => _ = LoadFactoryAsync();
        factoryContent.Children.Add(new WrapPanel { ItemSpacing = 12, LineSpacing = 6, Children = { heading, refresh } });
        Control status;
        string stateId;
        switch (state.Status)
        {
            case FactoryLoadStatus.Loading:
                stateId = "FactoryStateLoading";
                status = Look.Card(Line(Strings.T("Loading factory\u2026"), Palette.Muted), padding: 14);
                break;
            case FactoryLoadStatus.Empty:
                stateId = "FactoryStateEmpty";
                status = RenderFactoryPipeline(pipeline!, assemblyLine!, empty: true);
                break;
            case FactoryLoadStatus.Ready:
                stateId = "FactoryStateReady";
                status = pipeline != null ? RenderFactoryPipeline(pipeline, assemblyLine!, empty: false) : FactoryJobCards(state);
                break;
            default:
                stateId = "FactoryStateUnavailable";
                // ErrorDetail is retained as diagnostic evidence, never presented to the owner.
                var message = string.IsNullOrWhiteSpace(projectId) || state.Message == Strings.T("Select an existing project.")
                    ? Strings.T("Select an existing project.") : Strings.T("Factory is unavailable.");
                status = Look.Card(Line(message, Palette.Muted), padding: 14);
                break;
        }
        AutomationProperties.SetAutomationId(status, stateId);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        factoryContent.Children.Add(status);
    }

    Control RenderFactoryPipeline(PipelineProjectView view, FactoryAssemblyLineView assemblyLine, bool empty)
    {
        var panel = new StackPanel { Spacing = 12 };
        var explainer = view.Explainer ?? PipelineViews.GetWorkflowExplainer(view.ProjectId);
        if (empty)
        {
            panel.Children.Add(Line(explainer.EmptyQueueMessage, Palette.Muted));
        }
        else
        {
            var toolbar = new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Children = { FactoryExplainerButton() } };
            foreach (var job in view.Jobs)
            {
                if (job.Strip is { NeedsYou: true } strip)
                    toolbar.Children.Add(FactoryDecisionButton(strip.DecisionPrompt));
            }
            panel.Children.Add(FitFactoryContent(toolbar));
        }

        // The graph manages its own horizontal viewport inside the vertically scrolling page.
        panel.Children.Add(RenderFactoryAssemblyLine(assemblyLine));
        if (empty || factoryShowExplainer)
            panel.Children.Add(FitFactoryContent(PipelineViews.RenderWorkflowExplainer(explainer)));
        return panel;
    }

    Button FactoryExplainerButton()
    {
        var button = Look.Button(factoryShowExplainer ? Strings.T("Hide how it works") : Strings.T("How it works"), "box", Look.Kind.Small);
        button.Click += (_, _) => { factoryShowExplainer = !factoryShowExplainer; RenderFactory(); };
        return button;
    }

    Button FactoryDecisionButton(string? label)
    {
        var button = Look.Button(label ?? Strings.T("Open decision"), "alert", Look.Kind.Small);
        button.Click += (_, _) => OpenSide("decisions");
        return button;
    }

    Control FactoryJobCards(FactoryProjectState state)
    {
        var cards = new StackPanel { Spacing = 12 };
        cards.Children.Add(new WrapPanel { Children = { FactoryExplainerButton() } });
        if (factoryShowExplainer)
            cards.Children.Add(PipelineViews.RenderWorkflowExplainer(state.Explainer ?? PipelineViews.GetWorkflowExplainer(state.ProjectId)));
        foreach (var job in state.Jobs)
        {
            var card = new StackPanel { Spacing = 8 };
            card.Children.Add(Line(job.Title, Palette.Text, 15, FontWeight.SemiBold));
            card.Children.Add(Line(job.ActiveStageLabel, Palette.Accent));
            if (!string.IsNullOrWhiteSpace(job.ActivePlainWords)) card.Children.Add(Line(job.ActivePlainWords));
            card.Children.Add(Line(string.Join(", ", job.ElapsedTimeDisplay, job.TokensDisplay, job.QuotaDisplay), Palette.Muted, 12));
            if (!string.IsNullOrWhiteSpace(job.ScheduleReason)) card.Children.Add(Line(job.ScheduleReason, Palette.Muted));
            if (job.NeedsYourDecision)
                card.Children.Add(new WrapPanel { Children = { FactoryDecisionButton(job.DecisionLabel) } });
            cards.Children.Add(Look.Card(card, padding: 14));
        }
        return FitFactoryContent(cards);
    }

    // Fit the workflow explanation and legacy cards to the conversation column.
    static Control FitFactoryContent(Control control)
    {
        if (control is TextBlock text) text.TextWrapping = TextWrapping.Wrap;
        if (control is ScrollViewer scroll) scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        if (control is StackPanel { Orientation: Orientation.Horizontal } row)
        {
            var children = row.Children.ToArray();
            row.Children.Clear();
            var wrapped = new WrapPanel
            {
                ItemSpacing = row.Spacing,
                LineSpacing = 4,
                Margin = row.Margin,
                VerticalAlignment = row.VerticalAlignment
            };
            foreach (var child in children) wrapped.Children.Add(FitFactoryContent(child));
            return wrapped;
        }
        if (control is Panel panel)
        {
            for (var i = 0; i < panel.Children.Count; i++)
            {
                var child = panel.Children[i];
                var fitted = FitFactoryContent(child);
                if (!ReferenceEquals(child, fitted)) panel.Children[i] = fitted;
            }
        }
        else if (control is Decorator { Child: { } child } decorator)
        {
            var fitted = FitFactoryContent(child);
            if (!ReferenceEquals(child, fitted)) decorator.Child = fitted;
        }
        else if (control is ContentControl { Content: Control content } owner)
        {
            var fitted = FitFactoryContent(content);
            if (!ReferenceEquals(content, fitted)) owner.Content = fitted;
        }
        return control;
    }
}
