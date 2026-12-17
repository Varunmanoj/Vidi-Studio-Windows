using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Vidi_Studio_Windows.Models;
using Vidi_Studio_Windows.Services;
using Vidi_Studio_Windows.ViewModels;

namespace Vidi_Studio_Windows;

public sealed partial class MainWindow
{
    internal async Task<bool?> ConfirmExportReplacementAsync(IReadOnlyList<string> paths) {
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new ScrollViewer { MaxHeight = 240, Content = new TextBlock { Text = string.Join("\n", paths), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true } });
        var result = await ShowDialogAsync(new ContentDialog {
            Title = paths.Count == 1 ? "Replace Existing Export?" : "Replace Existing Exports?", Content = content,
            PrimaryButtonText = "Replace Existing", SecondaryButtonText = "Skip Existing", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        }, 650, 480);
        return result == ContentDialogResult.Primary ? true : result == ContentDialogResult.Secondary ? false : null;
    }

    private ContentControl? activeLanguagePanelHost;
    private readonly List<(Control control, bool requiresEdit)> languageControls = new();
    private bool LanguageEditMode => Section.SelectedIndex == 1 ? summaryEditMode : Section.SelectedIndex is 0 or 2 or 3 && editMode;
    private bool HasUnsavedLanguageSummary => summaryEditMode && (NormalizeSummaryText(SummaryEditorBox.Text) != NormalizeSummaryText(Model.Project?.Summary)
        || (SummaryProvenance.SelectedIndex switch { 0 => "ai", 1 => "imported", 2 => "manual", _ => Model.Project?.SummaryOrigin }) != Model.Project?.SummaryOrigin);
    private string[] CurrentLanguageKinds => Section.SelectedIndex switch {
        0 => new[] { "transcript" }, 1 => new[] { "summary" },
        2 or 4 => new[] { "descriptions", "adAudio" }, 3 => new[] { "transcript", "descriptions" }, _ => Array.Empty<string>() };
    private void RegisterLanguageControl(Control control, bool requiresEdit) {
        languageControls.Add((control, requiresEdit)); UpdateLanguageControlStates();
    }
    private void UpdateLanguageControlStates() {
        foreach (var (control, requiresEdit) in languageControls) {
            if (control is Button edit && edit.Tag as string == "segment-edit-mode") {
                edit.Content = DesktopCommandTitle("segment-edit-mode");
                ToolTipService.SetToolTip(edit, edit.Content);
                edit.IsEnabled = CanRunDesktopCommand("segment-edit-mode");
                continue;
            }
            var noViewingData = control is ComboBox picker && picker.Header as string == "View Project Language" && picker.ItemsSource is IEnumerable<OutputLanguage> choices && choices.All(v => v.Id == "unavailable");
            control.IsEnabled = !noViewingData && !Model.Busy && !HasUnsavedLanguageSummary && (!requiresEdit || LanguageEditMode);
        }
    }
    private void RefreshLanguagePanel() {
        if (Model.Project is not { } project) return;
        LanguageResultsPanel.Children.Clear(); LanguageResultsPanel.Children.Add(BuildLanguageResultsPanel(project));
        if (activeLanguagePanelHost != null) activeLanguagePanelHost.Content = Views.CompactDialogLayout.PrepareContent(BuildLanguageResultsPanel(project));
        RefreshInspectorAIProcessing(project);
    }

    private readonly StackPanel selectedSegmentHistory = new() { Spacing = 4 };

    private static void AddProcessingHeading(StackPanel container, string heading)
    {
        var title = new TextBlock { Text = heading, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level3);
        container.Children.Add(title);
    }

    private static void AddHistory(StackPanel container, LanguageResult result, ProcessingRefs? refs, string? segmentId, string heading, Segment? segment = null)
    {
        AddProcessingHeading(container, heading);
        if (refs?.History is not { Length: > 0 } ids)
        {
            var text = segment == null ? result.VersionFact("text") : result.EarlierFact(segment, "text") ?? result.VersionFact("text");
            if (text != null) AddProviderInfo(container, "Earlier result · Text", text.Title);
            else container.Children.Add(new TextBlock { Text = "Not recorded", TextWrapping = TextWrapping.Wrap });
            if (segment != null && result.EarlierFact(segment, "narration") is { } audio)
                AddProviderInfo(container, "Earlier result · Narration", audio.Title);
            return;
        }
        foreach (var id in ids)
        {
            if (result.ProcessingSteps?.GetValueOrDefault(id) is not { } step) continue;
            AddProviderInfo(container, step.ActionLabel, step.Detail(segmentId));
            if (step.Channel == "text")
                foreach (var kind in new[] { "transcript", "summary" })
                    if (kind != result.Kind && step.SourceProcessing?.GetValueOrDefault(kind) is { } source &&
                        step.SourceResultIDs?.GetValueOrDefault(kind) != result.SourceResultIDs?.GetValueOrDefault(kind))
                        AddProviderInfo(container, ProcessingTask(result.Kind) + " earlier source · " + LanguageResult.KindTitle(kind), source.Title);
        }
    }

    private void RefreshSelectedProcessingHistory(bool announce = false)
    {
        selectedSegmentHistory.Children.Clear();
        if (Model.Project is not { } project || Section.SelectedIndex is not (0 or 2 or 3) ||
            Segments.SelectedItems.Count != 1 || Segments.SelectedItems[0] is not Segment row) return;
        var kind = row.IsDescription ? "descriptions" : "transcript";
        if (!CurrentLanguageKinds.Contains(kind) || project.ProcessingResult(kind, project.SelectedLanguage) is not { } result) return;
        AddHistory(selectedSegmentHistory, result, row.Processing, row.Id, $"{ProcessingTask(kind)} segment {row.SegmentNumber} history", row);
        if (announce)
        {
            Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(Segments)?.RaiseNotificationEvent(
                Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.Other,
                Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.MostRecent, row.ProviderLabel, "selected-segment-provider");
        }
    }

    private static string ProcessingTask(string kind) => kind == "descriptions" ? "Description" : LanguageResult.KindTitle(kind);

    private string[] ProcessingKinds => Section.SelectedIndex == 4 ? new[] { "transcript", "summary", "descriptions" } :
        CurrentLanguageKinds.Where(kind => kind != "adAudio").ToArray();

    private static Grid AddProviderInfo(StackPanel panel, string label, string value, string? spoken = null) =>
        AddInfo(panel, label, ProviderDisplay.Marked(value), spoken ?? value);

    private readonly Dictionary<string, TextBlock> analysisProviderFields = new();

    // Refresh only the effective provider. Keep selection, keyboard focus,
    // version labels and recorded step history intact while Settings is open.
    private void RefreshAnalysisProviderFields()
    {
        if (Model.Project is not { } project) return;
        foreach (var (kind, value) in analysisProviderFields)
        {
            var label = ProviderRouting.AnalysisLabel(Model.Settings.Data, project, kind);
            value.Text = ProviderDisplay.Marked(label);
            ToolTipService.SetToolTip(value, label);
            AutomationProperties.SetName(value, "Analysis provider: " + label);
        }
        UpdateAvailability();
    }

    private void RefreshInspectorAIProcessing(StudioProject project)
    {
        analysisProviderFields.Clear();
        InspectorAIProcessingRows.Children.Clear();
        var overview = Section.SelectedIndex == 4;
        var kinds = ProcessingKinds;
        var language = overview ? project.OverviewLanguageCode : project.SelectedLanguage;
        foreach (var kind in kinds)
        {
            var result = project.ProcessingResult(kind, language);
            var label = kind == "descriptions" ? "Audio Descriptions" : LanguageResult.KindTitle(kind);
            if (kinds.Length > 1) AddProcessingHeading(InspectorAIProcessingRows, label);
            var analysisRow = AddProviderInfo(InspectorAIProcessingRows, "Analysis provider", "");
            var providerField = analysisRow.Children.OfType<TextBlock>().Last();
            AutomationProperties.SetAutomationId(providerField, "analysis-provider-" + kind);
            analysisProviderFields[kind] = providerField;
            AddAIProviderRow(label, result, "text");
            if (result?.ProcessingSteps != null && result.ProviderSummary("timing", project) is string timing)
                AddProviderInfo(InspectorAIProcessingRows, result.TimingLabel, timing, timing);
            if (kind == "descriptions" && result?.ShowsNarrationProvider == true)
                AddAIProviderRow("Narration", result, "narration");
            if (overview || result == null) continue;
            foreach (var source in new[] { "transcript", "summary" })
                if (source != result.Kind && result.SourceProcessing?.GetValueOrDefault(source) is { } input)
                    AddProviderInfo(InspectorAIProcessingRows, ProcessingTask(kind) + " source · " + LanguageResult.KindTitle(source), input.Title);
            if (result.Kind == "summary") AddHistory(InspectorAIProcessingRows, result, result.Processing, null, "Summary history");
        }
        RefreshAnalysisProviderFields();
        InspectorAIProcessingRows.Children.Add(selectedSegmentHistory);
        RefreshSelectedProcessingHistory();
        UpdateInspectorAIProcessing();

        void AddAIProviderRow(string label, LanguageResult? result, string task)
        {
            var processing = result?.VersionFact(task);
            var row = new StackPanel { Spacing = 4 };
            var counts = result?.ProviderSummary(task, project);
            var legacy = result?.PreviousAIProcessing?.GetValueOrDefault(task) ?? (result?.ProcessingSteps == null ? processing : null);
            var value = result == null ? "No saved result" : counts ?? processing?.Title ?? "Not recorded";
            AddProviderInfo(row, "Created with · " + label, value, value);
            if (counts != null && legacy != null)
                AddProviderInfo(row, "Version label · " + label, legacy.Title);
            InspectorAIProcessingRows.Children.Add(row);
            if (result == null || processing?.Source == "recorded") return;

            var title = "Assign " + label + " Provider";
            var assign = new DropDownButton { Content = title };
            AutomationProperties.SetName(assign, title);
            ToolTipService.SetToolTip(assign, title);
            RegisterLanguageControl(assign, false);
            assign.Flyout = ProviderMenu();
            row.ContextFlyout = ProviderMenu();
            row.Children.Add(assign);

            bool CanAssign() => !Model.Busy && !HasUnsavedLanguageSummary && Model.Project is { } current &&
                current.Id == project.Id && current.SavedResults.Any(candidate => candidate.Id == result.Id &&
                    candidate.State == "saved" && candidate.AIProcessing?.GetValueOrDefault(task)?.Source != "recorded");

            bool CanChoose(string id) => CanAssign() &&
                ProviderRouting.CanSelect(Model.Settings.Data, Model.Settings.Get("apiKey"), id);

            MenuFlyout ProviderMenu()
            {
                var menu = Views.MenuAccessKeys.Create();
                menu.Opening += (_, _) =>
                {
                    menu.Items.Clear();
                    foreach (var provider in SavedAIProcessing.ProviderChoices.Where(id => id != "vidi"))
                    {
                        var selected = provider == (processing?.Provider ?? "unknown");
                        var item = new MenuFlyoutItem
                        {
                            Text = SavedAIProcessing.ProviderTitle(provider),
                            Icon = Views.MenuIcons.Create(selected ? "Select" : SavedAIProcessing.ProviderTitle(provider)),
                            IsEnabled = !selected && CanChoose(provider)
                        };
                        item.Click += async (_, _) =>
                        {
                            if (!selected && CanChoose(provider))
                                await RunLanguageActionAsync("assign-result-ai-provider",
                                    new[] { "--result-id", result.Id, "--ai-task", task, "--ai-provider", provider });
                        };
                        menu.Items.Add(item);
                    }
                };
                return menu;
            }
        }
    }

    private void UpdateInspectorAIProcessing()
    {
        var stage = Model.ProcessingSection ?? (Model.IsSynthesizingNarration ? "descriptions" : null);
        var message = Model.Busy && Model.ActiveAIProcessing is { } provider && provider.ProjectId == Model.Project?.Id
            && (stage == null || ProcessingKinds.Contains(stage))
            ? "Processing with " + AIModelDisplay.Active(SavedAIProcessing.ProviderTitle(provider.Provider), provider.Model) : "";
        InspectorCurrentAIProcessing.Text = ProviderDisplay.Marked(message);
        AutomationProperties.SetName(InspectorCurrentAIProcessing, message);
        InspectorCurrentAIProcessing.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task ShowLanguageResultsDialogAsync() {
        if (Model.Project is not { } project) return;
        activeLanguagePanelHost = new ScrollViewer { Content = BuildLanguageResultsPanel(project) };
        try { await ShowDialogAsync(new ContentDialog { Title = "Language and Saved Results", Content = activeLanguagePanelHost, CloseButtonText = "Close" }, 650, 700); }
        finally { activeLanguagePanelHost = null; RefreshLanguagePanel(); }
    }
    private async Task RunLanguageActionAsync(string command, string[]? arguments = null, bool settingsEditing = false) {
        if (Model.Busy || HasUnsavedLanguageSummary) return;
        var changesLanguage = command is "select-section-language" or "sync-section-languages" or "assign-result-language";
        if (changesLanguage && !LanguageEditMode && !settingsEditing) return;
        StopSegmentPreview(); narrationPlayer.Pause(); readback.Stop();
        SummaryEditorBox.IsEnabled = false; SummaryProvenance.IsEnabled = false;
        try {
            await Model.RunAsync(command, arguments ?? Array.Empty<string>());
            if (summaryEditMode) SetSummaryEditMode(true);
        } finally {
            SummaryEditorBox.IsEnabled = true; SummaryProvenance.IsEnabled = true;
            RefreshLanguagePanel();
        }
    }
    private string exportResultFilter = "all";
    private bool updatingLanguageFilters;
    private void InitializeLanguageFilters() => RefreshLanguageFilters();
    private void RefreshLanguageFilters() {
        var options = new[] { new OutputLanguage("all", "All Languages") }.Concat(Model.ProjectFilterLanguages).ToList();
        updatingLanguageFilters = true;
        try {
            if (ProjectLanguageFilter.ItemsSource is not IEnumerable<OutputLanguage> current || !current.SequenceEqual(options))
                ProjectLanguageFilter.ItemsSource = options;
            var selected = (ProjectLanguageFilter.ItemsSource as IEnumerable<OutputLanguage>)?.FirstOrDefault(v => v.Id == Model.LanguageFilter);
            if (!Equals(ProjectLanguageFilter.SelectedItem, selected)) ProjectLanguageFilter.SelectedItem = selected;
        } finally { updatingLanguageFilters = false; }
    }
    private void LanguageFilter_Changed(object sender, SelectionChangedEventArgs e) {
        if (!ready || updatingLanguageFilters || sender is not ComboBox picker || picker.SelectedItem is not OutputLanguage value) return;
        if (value.Id != "all" && !Model.ProjectFilterLanguages.Any(language => language.Id == value.Id)) return;
        if (Model.LanguageFilter == value.Id) return;
        Model.LanguageFilter = value.Id;
        RefreshLanguageFilters();
        Filter();
    }
    private ComboBox LanguagePicker(string title, string selected, bool all = false)
    {
        var options = OutputLanguage.Options.ToList();
        if (all) options.Insert(0, new OutputLanguage("all", "All Languages"));
        var field = new ComboBox { Header = title, ItemsSource = options, DisplayMemberPath = "Title", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = !Model.Busy };
        field.SelectedItem = options.FirstOrDefault(v => v.Id == selected);
        AutomationProperties.SetName(field, title);
        return field;
    }

    private StackPanel BuildLanguageResultsPanel(StudioProject project, bool settingsContext = false, bool editingSettings = false, Action<bool>? setSettingsEditing = null, Action? settingsChanged = null)
    {
        if (!settingsContext) languageControls.Clear();
        var editing = settingsContext ? editingSettings : LanguageEditMode;
        var kinds = settingsContext ? new[] { "transcript", "summary", "descriptions", "adAudio" } : CurrentLanguageKinds;
        void Register(Control control, bool needsEdit) {
            if (control is Button { Content: string label } button) ToolTipService.SetToolTip(button, label);
            if (!settingsContext) RegisterLanguageControl(control, needsEdit);
            else control.IsEnabled = !Model.Busy && !HasUnsavedLanguageSummary && (!needsEdit || editing);
        }
        async Task Run(string command, string[]? arguments = null) {
            await RunLanguageActionAsync(command, arguments, settingsContext && editing);
            settingsChanged?.Invoke();
        }
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = "Language and Saved Results", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var generationChoices = editing && settingsContext
            ? OutputLanguage.GenerationOptions(ProviderRouting.UsesOpenAIForOutputLanguage(Model.Settings.Data, project)).Select(language => language.Id).ToHashSet()
            : null;
        var choices = OutputLanguage.Options
            .Where(v => editing
                ? generationChoices == null || generationChoices.Contains(v.Id) || v.Id == project.SelectedLanguage
                : project.AvailableViewingLanguages.Contains(v.Id))
            .Select(v => new OutputLanguage(v.Id, project.ViewingLanguageTitle(v.Id))).ToList();
        if (!editing && !choices.Any(v => v.Id == project.SelectedLanguage)) choices.Insert(0, new OutputLanguage("unavailable", "No saved content selected"));
        var language = new ComboBox { Header = editing ? "Edit Project Language" : "View Project Language", ItemsSource = choices, DisplayMemberPath = "Title", SelectedItem = choices.FirstOrDefault(v => v.Id == project.SelectedLanguage) ?? choices.FirstOrDefault(), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(language, editing ? "Edit Project Language" : "View Project Language");
        if (settingsContext)
        {
            AutomationProperties.SetAutomationId(language, "settings-project-language");
            Views.SettingsDialog.AttachLanguageChoices(language);
        }
        Register(language, false);
        language.SelectionChanged += async (_, _) => {
            if (language.SelectedItem is OutputLanguage value && value.Id != "unavailable" && value.Id != project.SelectedLanguage) {
                StopSegmentPreview(); narrationPlayer.Pause(); readback.Stop();
                await Run("select-language", new[] { "--language", value.Id });
            }
        };
        if (!editing && project.AvailableViewingLanguages.Count == 0) language.IsEnabled = false;
        panel.Children.Add(language);
        if (!settingsContext) {
            var copyAll = new Button { Content = CurrentSectionCopyTitle, IsEnabled = CanCopyLanguageResults };
            ToolTipService.SetToolTip(copyAll, copyAll.Content);
            copyAll.Click += async (_, _) => await RunDesktopCommandAsync("copy-to", copyCurrentSectionOnly: true); panel.Children.Add(copyAll);
        }
        if (settingsContext) {
            var edit = new Button { Content = editing ? "Finish Editing Languages" : "Edit Languages", IsEnabled = !Model.Busy && !HasUnsavedLanguageSummary };
            ToolTipService.SetToolTip(edit, edit.Content);
            edit.Click += (_, _) => setSettingsEditing?.Invoke(!editing); panel.Children.Add(edit);
        } else if (Section.SelectedIndex is 0 or 1 or 2 or 3) {
            var edit = new Button { Content = DesktopCommandTitle("segment-edit-mode"), Tag = "segment-edit-mode" };
            edit.Click += async (_, _) => await RunDesktopCommandAsync("segment-edit-mode");
            Register(edit, false); panel.Children.Add(edit);
        }
        if (HasUnsavedLanguageSummary) panel.Children.Add(new TextBlock { Text = "Save or cancel summary edits first.", TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        foreach (var kind in kinds) {
            var viewingOverview = !settingsContext && Section.SelectedIndex == 4;
            var code = viewingOverview ? project.OverviewLanguageCode : project.SelectedLanguage;
            var rows = project.SavedResults.Where(r => r.Kind == kind && r.Language == code).OrderByDescending(r => r.CreatedAt).ToList();
            if (rows.Count == 0) {
                panel.Children.Add(new TextBlock { Text = "No saved " + LanguageResult.KindTitle(kind).ToLowerInvariant() + " in " + OutputLanguage.Label(code) + ".", TextWrapping = TextWrapping.Wrap, FontSize = 12 });
                continue;
            }
            var picker = new ComboBox { Header = LanguageResult.SavedResultsTitle(kind), ItemsSource = rows, DisplayMemberPath = "Title", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = !Model.Busy };
            SavedResultOptions.Populate(picker, rows, project, project.ActiveResultID(kind, code));
            AutomationProperties.SetName(picker, LanguageResult.SavedResultsTitle(kind));
            picker.SelectionChanged += async (_, _) => {
                if (SavedResultOptions.Selected(picker) is LanguageResult result && result.Id != project.ActiveResultID(kind, code)) {
                    StopSegmentPreview(); narrationPlayer.Pause(); readback.Stop();
                    await Run("select-result", new[] { "--result-id", result.Id });
                }
            };
            Register(picker, false);
            panel.Children.Add(picker);
            var assign = new Button { Content = "Assign Language…", Visibility = editing ? Visibility.Visible : Visibility.Collapsed };
            Register(assign, true);
            assign.Click += async (_, _) => {
                if (SavedResultOptions.Selected(picker) is not LanguageResult result) return;
                var choice = LanguagePicker("Language", result.Language);
                var dialog = new ContentDialog { Title = "Assign Language", Content = choice, PrimaryButtonText = "Assign Language", CloseButtonText = "Cancel" };
                if (await ShowDialogAsync(dialog, 550, 320) == ContentDialogResult.Primary && choice.SelectedItem is OutputLanguage value)
                    await Run("assign-result-language", new[] { "--result-id", result.Id, "--language", value.Id });
            };
            panel.Children.Add(assign);
        }
        foreach (var draft in project.SavedResults.Where(r => kinds.Contains(r.Kind) && r.State == "draft" && r.Language == project.SelectedLanguage)) {
            var button = new Button { Content = "Review " + OutputLanguage.Label(draft.Language) + " " + LanguageResult.KindTitle(draft.Kind) + "…" };
            Register(button, false);
            button.Click += async (_, _) => { await ReviewLanguageResultAsync(project, draft); settingsChanged?.Invoke(); };
            panel.Children.Add(button);
        }
        return panel;
    }

    private async Task ReviewLanguageResultAsync(StudioProject project, LanguageResult draft)
    {
        var body = new StackPanel { Spacing = 12 };
        var old = project.SavedResults.FirstOrDefault(r => r.Id == draft.ReplacesResultID);
        body.Children.Add(new TextBlock { Text = "Selected saved result", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        body.Children.Add(new TextBox { Text = old?.Preview ?? "No previous result", IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 180 });
        body.Children.Add(new TextBlock { Text = "New result", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        body.Children.Add(new TextBox { Text = draft.Preview, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 180 });
        void AddPreview(string title, LanguageResult item) {
            string? path = null;
            if (item.Payload.TryGetProperty("importedAudioDescription", out var imported) && imported.TryGetProperty("path", out var file)) path = file.GetString();
            if (path == null && item.Payload.TryGetProperty("cues", out var cues))
                foreach (var cue in cues.EnumerateArray()) if (cue.TryGetProperty("audio", out var audio)) { path = audio.GetString(); break; }
            if (path == null || !File.Exists(project.Resolve(path))) return;
            var relative = path;
            var preview = new Button { Content = title };
            ToolTipService.SetToolTip(preview, title);
            preview.Click += (_, _) => { narrationPlayer.Pause(); narrationPlayer.Source = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(project.Resolve(relative))); narrationPlayer.Play(); };
            body.Children.Add(preview);
        }
        if (old != null) AddPreview("Preview Saved Narration", old);
        AddPreview("Preview New Narration", draft);
        var choice = new ComboBox { Header = "Retain results", SelectedIndex = 0 };
        choice.Items.Add("Keep Both");
        if (old != null) choice.Items.Add("Replace Selected");
        choice.Items.Add("Discard New"); body.Children.Add(choice);
        var dialog = new ContentDialog { Title = "Review " + OutputLanguage.Label(draft.Language) + " " + LanguageResult.KindTitle(draft.Kind), Content = body, PrimaryButtonText = "Apply Choice", CloseButtonText = "Review Later", DefaultButton = ContentDialogButton.Primary };
        var reviewChoice = await ShowDialogAsync(dialog, 800, 760);
        narrationPlayer.Pause();
        if (reviewChoice == ContentDialogResult.Primary) {
            var disposition = choice.SelectedItem?.ToString() switch { "Replace Selected" => "replace", "Discard New" => "discard", _ => "keep" };
            await RunLanguageActionAsync("review-result", new[] { "--result-id", draft.Id, "--disposition", disposition });
        }
    }

    private async Task<List<string>?> ChooseLanguageSourcesAsync(string command)
    {
        var args = new List<string>();
        if (Model.Project is not { } project) return args;
        var kinds = command == "generate-ad-cues" ? new[] { "transcript", "summary" } : command == "generate-summary" ? new[] { "transcript" } : Array.Empty<string>();
        foreach (var kind in kinds) {
            if (!string.IsNullOrEmpty(project.ActiveResultID(kind))) continue;
            var rows = project.SavedResults.Where(r => r.Kind == kind && r.State == "saved").ToList();
            if (rows.Count == 0) { await ShowError(new InvalidOperationException("Create or import a source " + kind + " first.")); return null; }
            var picker = new ComboBox { Header = "Source " + kind, ItemsSource = rows, DisplayMemberPath = "Title", SelectedIndex = 0 };
            var dialog = new ContentDialog { Title = "Choose source " + kind, Content = picker, PrimaryButtonText = "Continue", CloseButtonText = "Cancel" };
            if (await ShowDialogAsync(dialog, 650, 350) != ContentDialogResult.Primary || picker.SelectedItem is not LanguageResult result) return null;
            args.AddRange(new[] { "--source-" + kind + "-id", result.Id });
        }
        return args;
    }

    internal async Task RunResultRequestAsync(string command, object request)
    {
        var path = Path.Combine(Path.GetTempPath(), "vidistudio-results-" + Guid.NewGuid() + ".json");
        try { File.WriteAllText(path, JsonSerializer.Serialize(request)); await Model.RunAsync(command, new[] { "--input", path }); }
        finally { File.Delete(path); }
    }

    private bool CanCopyLanguageResults => Model.Idle && !HasUnsavedLanguageSummary && Model.Project is { } p &&
        p.SavedResults.Any(r => r.Language == p.SelectedLanguage && r.State == "saved" && r.HasContent && r.Kind is "transcript" or "summary" or "descriptions");

    private static bool CopyLanguagesDiffer(string? sourceLanguage, string? targetLanguage)
    {
        return !string.IsNullOrEmpty(sourceLanguage) && !string.IsNullOrEmpty(targetLanguage) &&
            !string.Equals(sourceLanguage, targetLanguage, StringComparison.Ordinal);
    }

    private async Task ShowCopyToAsync(string[]? initialKinds = null, Dictionary<string, string[]>? segmentIDs = null)
    {
        if (!CanCopyLanguageResults || Model.Project is not { } project) return;
        var allKinds = new[] { "transcript", "summary", "descriptions" };
        var source = project.SelectedLanguage;
        var target = LanguagePicker("Target Language", project.SelectedLanguage == "auto" ? "en" : project.SelectedLanguage);
        var panel = new StackPanel { Spacing = 12 };
        var translate = new CheckBox { Content = "Translate Text", IsChecked = true };
        panel.Children.Add(translate); panel.Children.Add(target);
        var selectedOnly = new CheckBox { Content = "Selected Segments Only", IsChecked = false,
            Visibility = segmentIDs?.Count > 0 ? Visibility.Visible : Visibility.Collapsed };
        panel.Children.Add(selectedOnly);
        var selectAll = new Button { Content = "Select All" }; panel.Children.Add(selectAll);
        var content = new StackPanel { Spacing = 8 }; panel.Children.Add(content);
        var boxes = new Dictionary<string, CheckBox>();
        var pickers = new Dictionary<string, ComboBox>();
        var chosenKinds = (initialKinds ?? allKinds).ToHashSet();
        var dialog = new ContentDialog { Title = "Copy and Translate", Content = new ScrollViewer { Content = panel },
            PrimaryButtonText = "Copy", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        var translationStatus = new TextBlock { Text = "Gemini is unavailable. Check connection and API key.", TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(translationStatus);
        void UpdatePrimary() {
            dialog.PrimaryButtonText = translate.IsChecked == true ? "Translate and Copy" : "Copy";
            var differentLanguages = CopyLanguagesDiffer(source, (target.SelectedItem as OutputLanguage)?.Id);
            translationStatus.Text = differentLanguages ? "Gemini is unavailable. Check connection and API key." : "Choose a different target language.";
            translationStatus.Visibility = !differentLanguages || translate.IsChecked == true && !Model.CanUseTextAI ? Visibility.Visible : Visibility.Collapsed;
            dialog.IsPrimaryButtonEnabled = CanCopyLanguageResults && differentLanguages && boxes.Any(v => v.Value.IsEnabled && v.Value.IsChecked == true) &&
                (translate.IsChecked != true || Model.CanUseTextAI && (target.SelectedItem as OutputLanguage)?.Id is not null and not "auto");
        }
        void RefreshTargets() {
            var selected = (target.SelectedItem as OutputLanguage)?.Id ?? "en";
            var choices = OutputLanguage.Options.Where(v => translate.IsChecked != true || v.Id != "auto").ToList();
            target.ItemsSource = choices; target.SelectedItem = choices.FirstOrDefault(v => v.Id == selected) ?? choices.First(v => v.Id == "en");
            UpdatePrimary();
        }
        void Refresh() {
            content.Children.Clear(); boxes.Clear(); pickers.Clear();
            var code = source;
            foreach (var kind in allKinds) {
                var rows = project.SavedResults.Where(r => r.Language == code && r.Kind == kind && r.State == "saved" && r.HasContent).OrderByDescending(r => r.CreatedAt).ToList();
                var box = new CheckBox { Content = LanguageResult.KindTitle(kind), IsChecked = chosenKinds.Contains(kind),
                    IsEnabled = rows.Count > 0 && (selectedOnly.IsChecked != true || segmentIDs?.ContainsKey(kind) == true) };
                boxes[kind] = box; content.Children.Add(box);
                box.Checked += (_, _) => { chosenKinds.Add(kind); UpdatePrimary(); };
                box.Unchecked += (_, _) => { chosenKinds.Remove(kind); UpdatePrimary(); };
                if (rows.Count == 0) continue;
                var picker = new ComboBox { Header = LanguageResult.SavedResultsTitle(kind), ItemsSource = rows, DisplayMemberPath = "Title",
                    SelectedItem = rows.FirstOrDefault(r => r.Id == project.ActiveResultID(kind, code)) ?? rows[0],
                    HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = selectedOnly.IsChecked != true };
                AutomationProperties.SetName(picker, LanguageResult.SavedResultsTitle(kind));
                pickers[kind] = picker; content.Children.Add(picker);
                if (selectedOnly.IsChecked == true && segmentIDs?.TryGetValue(kind, out var ids) == true)
                    content.Children.Add(new TextBlock { Text = ids.Length + " selected segments" });
            }
            UpdatePrimary();
        }
        target.SelectionChanged += (_, _) => UpdatePrimary();
        translate.Checked += (_, _) => RefreshTargets(); translate.Unchecked += (_, _) => RefreshTargets();
        selectedOnly.Checked += (_, _) => Refresh(); selectedOnly.Unchecked += (_, _) => Refresh();
        selectAll.Click += (_, _) => { chosenKinds = allKinds.ToHashSet(); selectedOnly.IsChecked = false; Refresh(); };
        Refresh(); RefreshTargets();
        if (await ShowDialogAsync(dialog, 650, 700) != ContentDialogResult.Primary || !CanCopyLanguageResults || Model.Project?.Id != project.Id ||
            !CopyLanguagesDiffer(source, (target.SelectedItem as OutputLanguage)?.Id)) return;
        if (translate.IsChecked == true && (!Model.CanUseTextAI || (target.SelectedItem as OutputLanguage)?.Id is null or "auto")) return;
        var kinds = allKinds.Where(k => boxes[k].IsEnabled && boxes[k].IsChecked == true).ToArray();
        if (kinds.Length == 0) return;
        var results = kinds.ToDictionary(k => k, k => ((LanguageResult)pickers[k].SelectedItem).Id);
        var segments = selectedOnly.IsChecked == true ? segmentIDs!.Where(v => kinds.Contains(v.Key)).ToDictionary(v => v.Key, v => v.Value) : new Dictionary<string, string[]>();
        StopSegmentPreview(); narrationPlayer.Pause(); readback.Stop();
        await RunResultRequestAsync(translate.IsChecked == true ? "translate-results" : "copy-results", new { sourceLanguage = source,
            targetLanguage = ((OutputLanguage)target.SelectedItem).Id, kinds, resultIDs = results, segmentIDs = segments });
    }

    private async Task ShowLanguageDeletionAsync(string? component = null, string? initialExportPath = null)
    {
        if (Model.Project is not { } project || Model.Busy) return;
        var panel = new StackPanel { Spacing = 10 };
        var deletionKind = component is "narration" or "history" ? "descriptions" : component;
        var languages = new[] { new OutputLanguage("all", "All Languages") }
            .Concat(project.DeletionLanguages.Select(code => new OutputLanguage(code, OutputLanguage.Label(code)))).ToList();
        var initialLanguage = deletionKind == null || deletionKind is "thumbnails" or "exports" ? "all" : project.SelectedLanguage;
        var language = new ComboBox { Header = "Language filter", ItemsSource = languages, DisplayMemberPath = "Title",
            SelectedItem = languages.FirstOrDefault(v => v.Id == initialLanguage) ?? languages[0], HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(language, "Language filter");
        panel.Children.Add(language);
        string DeletionTitle(string kind) => kind switch {
            "descriptions" => "Description Segments and Audio", "narration" => "Description Audio Only (Keep Segments)",
            "history" => "Segment Undo History Only", "thumbnails" => "Thumbnails (Entire Project)",
            "originalAudio" => "Original Audio File", "youtubePlaybackVideo" => "Local Playback Video", _ => LanguageResult.KindTitle(kind)
        };
        var options = new List<CheckBox>();
        var contentKinds = new List<string> { "transcript", "summary", "descriptions", "adAudio", "narration", "history", "thumbnails" };
        foreach (var kind in contentKinds) {
            var box = new CheckBox { Content = DeletionTitle(kind), Tag = kind, IsChecked = component == kind };
            options.Add(box); panel.Children.Add(box);
        }
        if (project.IsYouTube)
        {
            panel.Children.Add(ScreenReaderHeading.Mark(new TextBlock { Text = "Project attachments", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }));
            foreach (var (kind, identifier, filename, icon) in new[]
            {
                ("originalAudio", "delete-original-audio", project.OriginalAudio?.SourceName, "remove-original-audio"),
                ("youtubePlaybackVideo", "delete-local-playback-video", project.YouTubePlaybackVideo?.SourceName, "choose-playback-video")
            })
            {
                var box = new CheckBox { Content = DeletionTitle(kind), Tag = kind, IsEnabled = filename != null };
                AutomationProperties.SetAutomationId(box, identifier);
                ToolTipService.SetToolTip(box, filename ?? "No saved attachment");
                var check = new ToggleMenuFlyoutItem { Text = DeletionTitle(kind), Icon = Views.MenuIcons.Create(icon), IsEnabled = box.IsEnabled };
                var menu = new MenuFlyout();
                menu.Items.Add(check);
                menu.Opening += (_, _) => check.IsChecked = box.IsChecked == true;
                check.Click += (_, _) => box.IsChecked = check.IsChecked;
                box.ContextFlyout = menu;
                options.Add(box); panel.Children.Add(box);
            }
        }
        var rows = new StackPanel { Spacing = 5 }; panel.Children.Add(rows);
        var selected = new HashSet<string>(); var exports = new HashSet<string>();
        if (initialExportPath != null && project.Exports.Contains(initialExportPath)) exports.Add(initialExportPath);
        if (component != null) {
            var rid = project.ActiveResultID(component is "narration" or "history" ? "descriptions" : component);
            if (!string.IsNullOrEmpty(rid)) selected.Add(rid);
        }
        bool VisibleResult(LanguageResult r) {
            var code = (language.SelectedItem as OutputLanguage)?.Id ?? "all";
            var kinds = options.Where(v => v.IsChecked == true).Select(v => (string)v.Tag).ToHashSet();
            return (code == "all" || r.Language == code) && (kinds.Contains(r.Kind) || kinds.Contains("narration") && r.Kind == "descriptions" || kinds.Contains("history") && r.Kind is "descriptions" or "transcript");
        }
        void Refresh() {
            selected.IntersectWith(project.SavedResults.Where(VisibleResult).Select(r => r.Id));
            rows.Children.Clear();
            var code = (language.SelectedItem as OutputLanguage)?.Id ?? "all";
            foreach (var result in project.SavedResults.Where(VisibleResult)) {
                var current = result.State == "saved" && project.ActiveResultID(result.Kind, result.Language) == result.Id;
                var prefix = OutputLanguage.Label(result.Language) + " · " + LanguageResult.KindTitle(result.Kind) + " · ";
                var row = SavedResultOptions.Content(result, project, current, titlePrefix: prefix);
                var box = new CheckBox { Content = row, IsChecked = selected.Contains(result.Id) };
                AutomationProperties.SetName(box, prefix + SavedResultOptions.AccessibleName(result, project, current).Replace(", Selected", ", Selected (current saved result)"));
                AutomationProperties.SetAutomationId(box, "delete-saved-result-" + result.Id);
                box.Checked += (_, _) => selected.Add(result.Id); box.Unchecked += (_, _) => selected.Remove(result.Id); rows.Children.Add(box);
            }
            rows.Children.Add(new TextBlock { Text = "Optional exports" });
            var visibleExports = project.Exports.Where(path => code == "all" || (project.ExportResults.TryGetValue(path, out var provenance) ? provenance.Matches(code) : code == "auto")).ToList();
            exports.IntersectWith(visibleExports);
            foreach (var path in visibleExports) {
                var box = new CheckBox { Content = Path.GetFileName(path), IsChecked = exports.Contains(path) };
                box.Checked += (_, _) => exports.Add(path); box.Unchecked += (_, _) => exports.Remove(path); rows.Children.Add(box);
            }
        }
        foreach (var box in options) {
            box.Checked += (_, _) => {
                var kind = (string)box.Tag;
                if (kind is "narration" or "descriptions") foreach (var other in options.Where(v => (string)v.Tag == (kind == "narration" ? "descriptions" : "narration"))) other.IsChecked = false;
                Refresh();
            };
            box.Unchecked += (_, _) => Refresh();
        }
        var selectVisible = new Button { Content = "Select Visible Results" };
        selectVisible.Click += (_, _) => { selected.UnionWith(project.SavedResults.Where(VisibleResult).Select(r => r.Id)); Refresh(); };
        panel.Children.Insert(panel.Children.IndexOf(rows), selectVisible);
        language.SelectionChanged += (_, _) => Refresh(); Refresh();
        var dialog = new ContentDialog { Title = "Delete Content by Language", Content = new ScrollViewer { Content = panel }, PrimaryButtonText = "Review Deletion", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
        if (await ShowDialogAsync(dialog, 800, 760) != ContentDialogResult.Primary || Model.Project?.Id != project.Id) return;
        var components = options.Where(v => v.IsChecked == true).Select(v => (string)v.Tag).ToArray();
        if (components.Length == 0 && exports.Count == 0) return;
        var playbackVideoPath = components.Contains("youtubePlaybackVideo") ? project.YouTubePlaybackVideo?.Path : null;
        var originalAudioPath = components.Contains("originalAudio") ? project.OriginalAudio?.Path : null;
        var request = new { resultIDs = selected.ToArray(), components, exportPaths = exports.ToArray(), originalAudioPath, playbackVideoPath };
        var previewInput = Path.Combine(Path.GetTempPath(), "vidistudio-delete-preview-" + Guid.NewGuid() + ".json");
        string previewText;
        try {
            File.WriteAllText(previewInput, JsonSerializer.Serialize(request));
            var events = await Model.RunAsync("preview-delete-results", new[] { "--input", previewInput });
            var preview = events.FirstOrDefault(v => v.Data.TryGetProperty("deletionPreview", out _));
            if (preview == null) return;
            var data = preview.Data.GetProperty("deletionPreview");
            previewText = $"{data.GetProperty("selectedResultCount")} selected results, {data.GetProperty("exportCount")} exports, and {data.GetProperty("fileCount")} files.\n" +
                string.Join("\n", data.GetProperty("files").EnumerateArray().Select(v => v.GetString()));
        } finally { File.Delete(previewInput); }
        if (!await Confirm("Delete selected content permanently?", previewText + "\nContent types: " + string.Join(", ", components.Select(DeletionTitle)) + ". This cannot be undone.", "Delete Selected")) return;
        if (Model.Project?.Id != project.Id) return;
        StopSegmentPreview(); narrationPlayer.Pause();
        if (originalAudioPath != null) DetachOriginalAudioPlayback();
        if (playbackVideoPath != null)
            await ChangeYouTubePlaybackCopyAsync(() => RunResultRequestAsync("delete-results", request));
        else
            await RunResultRequestAsync("delete-results", request);
    }
}
