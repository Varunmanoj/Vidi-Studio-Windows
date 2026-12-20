using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Windows.ApplicationModel.DataTransfer;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Vidi_Studio_Windows.Services;
using Windows.System;

namespace Vidi_Studio_Windows.Views;

// Keep disabled rows visible and update recycled containers on each opening.
// SelectionChanged must also guard closed-picker keyboard and automation input.
internal sealed partial class ProviderComboBox : ComboBox
{
    internal Func<object, bool>? CanSelect { get; set; }
    internal Func<object, string?>? UnavailableReason { get; set; }

    internal ProviderComboBox() => DropDownOpened += (_, _) => RefreshChoices();

    internal void RefreshChoices()
    {
        if (CanSelect == null) return;
        for (var i = 0; i < Items.Count; ++i)
            if (ContainerFromIndex(i) is ComboBoxItem row) SetAvailability(row, Items[i]);
    }

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        if (element is ComboBoxItem row) SetAvailability(row, item);
    }

    private void SetAvailability(ComboBoxItem row, object item)
    {
        row.IsEnabled = CanSelect?.Invoke(item) != false;
        if (item is SettingsDialog.AIChoice choice) AutomationProperties.SetName(row, choice.Label);
        var reason = row.IsEnabled ? "" : UnavailableReason?.Invoke(item) ?? "Check the provider key and model access in Settings > AI.";
        AutomationProperties.SetHelpText(row, reason);
        ToolTipService.SetToolTip(row, row.IsEnabled ? null : reason);
    }
}

public sealed partial class SettingsDialog
{
    private Button ApiKeyCopyButton(PasswordBox field, string provider)
    {
        var button = new Button { Content = new SymbolIcon(Symbol.Copy), VerticalAlignment = VerticalAlignment.Bottom,
            MinWidth = 36, Padding = new Thickness(8, 6, 8, 6) };
        var label = $"Copy {provider} API key";
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetAutomationId(button, provider.ToLowerInvariant() + "-key-copy-icon");
        ToolTipService.SetToolTip(button, label);
        void UpdateAvailability() => button.IsEnabled = !string.IsNullOrWhiteSpace(field.Password);
        UpdateAvailability();
        field.PasswordChanged += (_, _) => UpdateAvailability();
        button.Click += (_, _) => CopyApiKey(field, provider, button);
        return button;
    }

    internal static bool TryCopyApiKey(PasswordBox field, Func<DataPackage, ClipboardContentOptions, bool> write)
    {
        var value = field.Password.Trim();
        if (value.Length == 0) return false;
        try
        {
            var package = new DataPackage();
            package.SetText(value);
            return write(package, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
        }
        catch (Exception) { return false; } // Clipboard failures must never expose the key.
    }

    private void CopyApiKey(PasswordBox field, string provider, Button button)
    {
        if (closed || !button.IsEnabled || string.IsNullOrWhiteSpace(field.Password)) return;
        var copied = TryCopyApiKey(field, Clipboard.SetContentWithOptions);
        status.Text = copied ? $"{provider} API key copied." : $"Couldn’t copy the {provider} API key.";
        FrameworkElementAutomationPeer.CreatePeerForElement(button)?.RaiseNotificationEvent(
            AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, status.Text, "settings-api-key-copy");
    }

    private bool CanSelectProvider(string id, string? task = null) =>
        ProviderRouting.CanSelect(draft, SettingsStore.GetString(draft["apiKey"]), id, task);

    internal sealed record AIChoice(string Id, string Label)
    {
        public override string ToString() => Models.ProviderDisplay.Marked(Label);
    }

    internal static ProviderComboBox ProviderChoice(StackPanel group, string label, string id, string selected,
        IEnumerable<AIChoice> options, Action<string> apply, bool enabled = true, Func<string, bool>? canSelect = null)
    {
        var choices = options.ToArray();
        bool Allowed(AIChoice choice) => enabled && canSelect?.Invoke(choice.Id) != false;
        var field = new ProviderComboBox { CanSelect = item => item is AIChoice choice && Allowed(choice),
            ItemsSource = choices, MinWidth = 0, MaxWidth = 360,
            HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = enabled && choices.Length > 0,
            PlaceholderText = choices.Length == 0 ? "Unavailable" : "Replace " + Models.AIModelDisplay.Name(selected),
            SelectedItem = choices.FirstOrDefault(item => item.Id == selected) };
        AutomationProperties.SetAutomationId(field, id);
        AutomationProperties.SetName(field, label);
        var previous = field.SelectedItem;
        field.SelectionChanged += (_, _) => {
            if (ReferenceEquals(field.SelectedItem, previous)) return;
            if (!field.IsEnabled || field.SelectedItem is not AIChoice value || !Allowed(value))
            {
                field.SelectedItem = previous;
                return;
            }
            previous = value;
            apply(value.Id);
        };
        var menu = MenuAccessKeys.Create();
        foreach (var choice in choices)
        {
            var item = new ToggleMenuFlyoutItem { Text = choice.Label, Tag = id + "-" + choice.Id,
                Icon = MenuIcons.Create(choice.Id is "openai" or "gemini" or "gemini-developer" or "default" ? choice.Label : "AI Processing") };
            item.Click += (_, _) => { if (field.IsEnabled && Allowed(choice)) field.SelectedItem = choice; };
            menu.Opening += (_, _) => {
                item.IsEnabled = field.IsEnabled && Allowed(choice);
                item.IsChecked = Equals(field.SelectedItem, choice);
            };
            menu.Items.Add(item);
        }
        if (choices.Length > 0) field.ContextFlyout = menu;
        AddGeminiRow(group, label, field, true);
        return field;
    }

#if DEBUG
    internal async Task VerifyProjectVideoProviderAsync(bool youtube, string folder)
    {
        static IEnumerable<FrameworkElement> Controls(DependencyObject node)
        {
            if (node is FrameworkElement element) yield return element;
            for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node); i++)
                foreach (var child in Controls(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i))) yield return child;
        }
        layout.UpdateLayout();
        var controls = Controls(currentSectionPanel!).ToArray();
        var picker = controls.SingleOrDefault(control => AutomationProperties.GetAutomationId(control) == "project-video-provider");
        var text = controls.SingleOrDefault(control => AutomationProperties.GetAutomationId(control) == "youtube-video-provider");
        var language = controls.OfType<ComboBox>().Single(control => AutomationProperties.GetAutomationId(control) == "settings-project-language");
        var processing = controls.OfType<Expander>().Single(group => Equals(group.Header, "AI Processing"));
        var rows = ((StackPanel)processing.Content).Children.OfType<Grid>().ToArray();
        if ((picker ?? text) is not FrameworkElement provider || rows.Length < 2 ||
            !Controls(rows[0]).Contains(provider) || !Controls(rows[1]).Contains(language) ||
            !processing.IsExpanded || !language.IsEnabled || language.ContextFlyout is not MenuFlyout ||
            AutomationProperties.GetName(language) != "Project Language" ||
            provider.TransformToVisual(layout).TransformPoint(new()).Y >= language.TransformToVisual(layout).TransformPoint(new()).Y)
            throw new InvalidOperationException("Project Language must be enabled directly below the provider in AI Processing.");
        var project = Models.StudioProject.Load(folder);
        var expected = Models.OutputLanguage.GenerationOptions(ProviderRouting.UsesOpenAIForOutputLanguage(model.Settings.Data, project))
            .Select(option => option.Id).Append(project.SelectedLanguage).ToHashSet();
        if (!expected.SetEquals(language.Items.Cast<Models.OutputLanguage>().Select(option => option.Id)))
            throw new InvalidOperationException("The direct language picker must use the provider's choices plus the current language.");
        async Task SelectAsync(string code)
        {
            layout.UpdateLayout();
            var languagePicker = Controls(currentSectionPanel!).OfType<ComboBox>().Single(control =>
                AutomationProperties.GetAutomationId(control) == "settings-project-language");
            languagePicker.SelectedItem = languagePicker.Items.Cast<Models.OutputLanguage>().Single(option => option.Id == code);
            for (var attempt = 0; attempt < 200; attempt++)
            {
                if (!model.Busy && Models.StudioProject.Load(folder).SelectedLanguage == code) return;
                await Task.Delay(25);
            }
            throw new InvalidOperationException("The direct Project Language picker did not save the choice.");
        }
        async Task ExerciseSelectionAsync()
        {
            await SelectAsync(project.SelectedLanguage == "en" ? "auto" : "en");
            await SelectAsync(project.SelectedLanguage);
        }
        if (youtube)
        {
            if (picker != null || text is not TextBlock { Text: "Gemini", ContextFlyout: null } ||
                text.ActualWidth < 1 || text.ActualHeight < 1 || AutomationProperties.GetName(text) != "Video analysis provider, Gemini")
                throw new InvalidOperationException($"YouTube provider error. Picker {picker != null}, text {(text as TextBlock)?.Text}, dimensions {text?.ActualWidth} x {text?.ActualHeight}, menu {text?.ContextFlyout?.GetType().Name}, label {(text == null ? "absent" : AutomationProperties.GetName(text))}.");
            await ExerciseSelectionAsync();
            return;
        }
        if (text != null || picker is not ProviderComboBox field)
            throw new InvalidOperationException("Missing local project provider picker.");
        if (AutomationProperties.GetName(field) != "Video analysis provider" || field.ActualWidth < 1 || field.ActualHeight < 1 ||
            field.SelectedItem is not AIChoice { Id: "default" } ||
            !field.Items.OfType<AIChoice>().Select(choice => choice.Label).SequenceEqual(new[] { ProviderRouting.DefaultName(model.Settings.Data), "Gemini", "OpenAI" }) ||
            field.ContextFlyout is not MenuFlyout menu || menu.Items.Count != 3 ||
            menu.Items.Any(item => item is not ToggleMenuFlyoutItem { Icon: not null }))
            throw new InvalidOperationException("Project provider did not inherit settings or expose its three choices.");
        await ExerciseSelectionAsync();
    }

    // Use the actual settings, native controls, and keyboard paths. Requires no API call.
    internal async Task VerifyProviderControlsAsync(Func<string, Task> snapshot)
    {
        NavigateForSmokeTest(3);
        await Task.Delay(200);
        layout.UpdateLayout();
        var advanced = SpeechItems<Expander>(currentSectionPanel!).Single(item => item.Header as string == "Advanced");
        var expanded = advanced.IsExpanded;
        try
        {
            advanced.IsExpanded = true;
            await Task.Delay(300);
            layout.UpdateLayout();
            var content = (StackPanel)advanced.Content;
            if (content.ActualWidth < advanced.ActualWidth - 96)
                throw new InvalidOperationException("Advanced rows must use the available panel width.");
            foreach (var id in new[] { "gemini-api-version", "gemini-video-processing" })
            {
                var field = SpeechItems<FrameworkElement>(content).Single(e => AutomationProperties.GetAutomationId(e) == id);
                var row = (Grid)field.Parent;
                var label = (TextBlock)row.Children[0];
                if (id == "gemini-api-version" && field is not TextBlock)
                    throw new InvalidOperationException("API version must remain read-only.");
                var origin = field.TransformToVisual(row).TransformPoint(default);
                var caption = label.TransformToVisual(row).TransformPoint(default);
                if (field.ActualWidth < 1 || (row.ActualWidth >= 320 &&
                    (Math.Abs(origin.Y + field.ActualHeight / 2 - caption.Y - label.ActualHeight / 2) > 2 ||
                     Math.Abs(origin.X + field.ActualWidth - row.ActualWidth) > 2 || origin.X <= caption.X)))
                    throw new InvalidOperationException($"Advanced row alignment failed for {id} at {row.ActualWidth}.");
            }
        }
        finally { advanced.IsExpanded = expanded; }
        ComboBox Picker(string id) => SpeechItems<ComboBox>(currentSectionPanel!)
            .Single(field => AutomationProperties.GetAutomationId(field) == id);
        static void VerifyMenu(ComboBox field, int expected)
        {
            if (field.ActualWidth < 1 || field.ActualHeight < 1 || string.IsNullOrEmpty(AutomationProperties.GetName(field)) ||
                field.ContextFlyout is not MenuFlyout menu || menu.Items.Count != expected ||
                menu.Items.Any(item => item is not ToggleMenuFlyoutItem { Icon: not null }))
                throw new InvalidOperationException("Provider control, accessible name or context choices missing for " +
                    AutomationProperties.GetAutomationId(field));
        }
        static void Select(ComboBox field, string id) =>
            field.SelectedItem = field.Items.OfType<AIChoice>().Single(item => item.Id == id);
        if (layout.ActualWidth < 564 && (sectionHost.ViewportWidth < layout.ActualWidth - 50 || Grid.GetRow(sectionList!) != 1))
            throw new InvalidOperationException("Compact Settings must give its content the full width.");
        var boxes = SpeechItems<PasswordBox>(currentSectionPanel!).ToArray();
        foreach (var provider in new[] { "gemini", "openai" })
        {
            var key = boxes.Single(field => AutomationProperties.GetAutomationId(field) == provider + "-api-key");
            if (Environment.GetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_NATIVE_PROVIDERS") == "1" && key.Password.Length != 0)
                throw new InvalidOperationException("Expected isolated Windows credential slots.");
            var row = key.Parent as Grid ?? throw new InvalidOperationException("Key must be inline.");
            var status = row.Children.OfType<FontIcon>().Single();
            var copy = row.Children.OfType<Button>().Single(item => AutomationProperties.GetAutomationId(item) == provider + "-key-copy-icon");
            var trash = row.Children.OfType<Button>().Single(item => AutomationProperties.GetAutomationId(item) == provider + "-key-delete-icon");
            var present = !string.IsNullOrWhiteSpace(key.Password);
            if (Grid.GetColumn(status) != 1 || Grid.GetColumn(copy) != 2 || Grid.GetColumn(trash) != 3 ||
                copy.IsEnabled != present || copy.Visibility != Visibility.Visible || copy.ActualWidth <= 0 ||
                AutomationProperties.GetName(copy) != (provider == "openai" ? "Copy OpenAI API key" : "Copy Gemini API key") ||
                copy.ContextFlyout is not MenuFlyout copyMenu || !copyMenu.Items.OfType<MenuFlyoutItem>()
                    .Any(item => item.Icon != null && item.Text == (provider == "openai" ? "Copy OpenAI API Key" : "Copy Gemini API Key")) ||
                status.TransformToVisual(row).TransformPoint(new()).X + status.ActualWidth > copy.TransformToVisual(row).TransformPoint(new()).X + 1 ||
                (present && (trash.ActualWidth <= 0 ||
                    copy.TransformToVisual(row).TransformPoint(new()).X + copy.ActualWidth > trash.TransformToVisual(row).TransformPoint(new()).X + 1)) ||
                string.IsNullOrWhiteSpace(AutomationProperties.GetName(status)) ||
                AutomationProperties.GetAutomationId(status) != provider + "-key-status" || key.ActualWidth <= 0 ||
                key.TransformToVisual(row).TransformPoint(new()).X + key.ActualWidth >
                status.TransformToVisual(row).TransformPoint(new()).X + 1)
                throw new InvalidOperationException(provider + " key or status clipped.");
            // A PasswordBox only dispatches PasswordChanged reliably in a live XAML tree.
            // Exercise the same button factory without ever changing a stored credential.
            var sample = new PasswordBox { IsTabStop = false, PasswordRevealMode = PasswordRevealMode.Hidden };
            var sampleCopy = ApiKeyCopyButton(sample, provider);
            sampleCopy.IsTabStop = false;
            var fixture = new StackPanel { IsHitTestVisible = false, Opacity = 0, Width = 1, Height = 1 };
            fixture.Children.Add(sample);
            fixture.Children.Add(sampleCopy);
            row.Children.Add(fixture);
            try
            {
                for (var attempt = 0; attempt < 100 && (!sample.IsLoaded || !sampleCopy.IsLoaded); attempt++)
                    await Task.Delay(10);
                if (!sample.IsLoaded || !sampleCopy.IsLoaded)
                    throw new InvalidOperationException(provider + " isolated key controls were not loaded.");
                foreach (var value in new[] { "", "  ", "example", " ", " example ", "" })
                {
                    var enabled = !string.IsNullOrWhiteSpace(value);
                    sample.Password = value;
                    for (var attempt = 0; attempt < 100 && sampleCopy.IsEnabled != enabled; attempt++)
                        await Task.Delay(10);
                    if (sample.Password != value || sampleCopy.Visibility != Visibility.Visible ||
                        sampleCopy.IsEnabled != enabled || copy.IsEnabled != present)
                        throw new InvalidOperationException($"{provider} Copy availability did not follow its own field (expected enabled={enabled}, actual={sampleCopy.IsEnabled}).");
                }
            }
            finally { row.Children.Remove(fixture); }
            var actions = SpeechItems<Panel>(currentSectionPanel!).Single(p => AutomationProperties.GetAutomationId(p) == provider + "-key-actions");
            VerifyKeyActionsForSmokeTest(actions);
            foreach (var button in actions.Children.OfType<Button>())
                foreach (var text in SpeechItems<TextBlock>(button))
                    if (text.IsTextTrimmed || text.TransformToVisual(button).TransformPoint(new()).X + text.ActualWidth > button.ActualWidth + 1)
                        throw new InvalidOperationException(provider + " key action label clipped.");
            if (provider == "openai")
            {
                key.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.18 });
                await Task.Delay(350);
                await snapshot("openai-connection");
            }
        }
        VerifyGeminiGroupsForSmokeTest();
        var providerPicker = Picker("local-ai-provider");
        VerifyMenu(providerPicker, 2);
        var providerOrder = SpeechItems<ComboBox>(currentSectionPanel!).Select(AutomationProperties.GetAutomationId)
            .Where(id => id == "local-ai-provider" || id.StartsWith("local-provider-", StringComparison.Ordinal));
        if (!providerOrder.SequenceEqual(ProviderRouting.Tasks.Select(task => "local-provider-" + task.Id).Prepend("local-ai-provider")))
            throw new InvalidOperationException("Default provider must precede task overrides in keyboard and display order.");
        layout.UpdateLayout();
        if (providerPicker.TransformToVisual(layout).TransformPoint(new()).Y >=
            Picker("local-provider-transcript").TransformToVisual(layout).TransformPoint(new()).Y)
            throw new InvalidOperationException("Provider controls are rendered out of order.");
        var localLanguage = Picker("gemini-output-language");
        var youtubeLanguage = Picker("youtube-output-language");
        if (Picker("local-provider-text_rewrite").TransformToVisual(layout).TransformPoint(new()).Y >=
            localLanguage.TransformToVisual(layout).TransformPoint(new()).Y ||
            localLanguage.TransformToVisual(layout).TransformPoint(new()).Y >= youtubeLanguage.TransformToVisual(layout).TransformPoint(new()).Y)
            throw new InvalidOperationException("The default language rows must follow the provider controls.");
        if (!localLanguage.Items.Cast<Models.OutputLanguage>().SequenceEqual(
                Models.OutputLanguage.GenerationOptions(ProviderRouting.UsesOpenAIForOutputLanguage(draft))) ||
            !youtubeLanguage.Items.Cast<Models.OutputLanguage>().SequenceEqual(Models.OutputLanguage.Options) ||
            localLanguage.ContextFlyout is not MenuFlyout || youtubeLanguage.ContextFlyout is not MenuFlyout)
            throw new InvalidOperationException("The local and YouTube language pickers must use their own catalog and context menu.");
        foreach (var (id, _) in ProviderRouting.Tasks)
        {
            var taskPicker = Picker("local-provider-" + id);
            VerifyMenu(taskPicker, 3);
            var labels = taskPicker.Items.OfType<AIChoice>().Select(choice => choice.Label).ToArray();
            var menu = (MenuFlyout)taskPicker.ContextFlyout;
            if (labels[0] != ProviderRouting.DefaultName(draft) ||
                !menu.Items.OfType<ToggleMenuFlyoutItem>().Select(item => item.Text).SequenceEqual(labels) ||
                menu.Items[1] is not ToggleMenuFlyoutItem { Icon: FontIcon { Glyph: "✦" } } ||
                menu.Items[2] is not ToggleMenuFlyoutItem { Icon: FontIcon { Glyph: "◎" } } ||
                taskPicker.Items[0].ToString() != Models.ProviderDisplay.Marked(labels[0]))
                throw new InvalidOperationException("Stale default or missing provider icons for " + id);
        }
        if (!providerPicker.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Provider picker cannot receive keyboard focus.");
        async Task CheckRows(ComboBox field, Func<object, bool> allowed)
        {
            field.StartBringIntoView();
            await Task.Delay(100);
            field.IsDropDownOpen = true;
            await Task.Delay(180);
            try
            {
                for (var i = 0; i < field.Items.Count; i++)
                {
                    if (field.ContainerFromIndex(i) is not ComboBoxItem row || row.IsEnabled != allowed(field.Items[i]))
                        throw new InvalidOperationException("Wrong provider row availability in " +
                            AutomationProperties.GetAutomationId(field) + " at " + i);
                }
            }
            finally { field.IsDropDownOpen = false; }
            await Task.Delay(100);
            if (field.ContextFlyout is not MenuFlyout menu) throw new InvalidOperationException("Provider menu missing");
            menu.ShowAt(field);
            await Task.Delay(150);
            try
            {
                if (menu.Items.Count != field.Items.Count) throw new InvalidOperationException("Provider menu missing choices");
                for (var i = 0; i < menu.Items.Count; ++i)
                    if (menu.Items[i] is not ToggleMenuFlyoutItem item || item.IsEnabled != allowed(field.Items[i]) ||
                        item.IsChecked != (i == field.SelectedIndex))
                        throw new InvalidOperationException("Provider context menu availability or checkmark mismatch");
            }
            finally { menu.Hide(); }
            await Task.Delay(120);
        }
        var gemini = DeveloperKeyVerification.Accepts(SettingsStore.GetString(draft["apiKey"]));
        var openAI = OpenAIKeyVerification.Ready(draft);
        bool Expected(string provider, string? task)
        {
            if (provider == "default") provider = SettingsStore.GetString(draft["localAIProvider"], "gemini-developer");
            return provider switch {
                "gemini" or "gemini-developer" => gemini,
                "openai" => openAI && (task == null || ProviderRouting.Choices(draft, task).Any() &&
                    (task != "transcript" || ProviderRouting.Choices(draft, "local_video").Any())),
                _ => true
            };
        }
        foreach (var task in ProviderRouting.Tasks.Select(t => t.Id).Prepend((string?)null))
        {
            var field = task == null ? providerPicker : Picker("local-provider-" + task);
            await CheckRows(field, item => Expected(((AIChoice)item).Id, task));
            var previous = field.SelectedItem;
            var prior = task == null ? draft["localAIProvider"] : draft["localProviderOverrides"]?[task];
            foreach (var choice in field.Items.OfType<AIChoice>().Where(choice => !Expected(choice.Id, task)).ToList())
            {
                Select(field, choice.Id);
                if (field.SelectedItem != previous || prior != (task == null ? draft["localAIProvider"] : draft["localProviderOverrides"]?[task]))
                    throw new InvalidOperationException("Unavailable provider changed the selected task.");
            }
        }
        var quality = Picker("openai-quality");
        VerifyMenu(quality, 4);
        if (quality.IsEnabled != openAI) throw new InvalidOperationException("Incorrect Quality availability.");
        var customIds = ProviderRouting.Tasks.Select(t => t.Id).Append("local_video")
            .Select(task => "openai-model-" + task).Append("openai-reasoning").Append("openai-detail").ToArray();
        void VerifyQualityRows(StackPanel panel, bool custom)
        {
            var fields = SpeechItems<ComboBox>(panel).Where(field => customIds.Contains(AutomationProperties.GetAutomationId(field))).ToList();
            if (fields.Count != (custom ? 8 : 0) || fields.Any(field => field.IsEnabled != openAI || field.Items.Count == 0 ||
                field.ContextFlyout is not MenuFlyout menu || menu.Items.Count != field.Items.Count))
                throw new InvalidOperationException("Only Custom should expose the six models, reasoning and output detail.");
        }
        VerifyQualityRows(currentSectionPanel!, SettingsStore.GetString(draft["openAIProfile"]) == "custom");
        var previousQuality = SettingsStore.GetString(draft["openAIProfile"]);
        try
        {
            foreach (var profile in new[] { "lower", "balanced", "higher", "custom" })
            {
                draft["openAIProfile"] = profile;
                var panel = new StackPanel();
                BuildOpenAIModels(panel, openAI);
                VerifyQualityRows(panel, profile == "custom");
            }
        }
        finally { draft["openAIProfile"] = previousQuality; }
        if (!gemini && modelSelectorRows.Any(row => row.Selector.IsEnabled))
            throw new InvalidOperationException("Gemini model still selectable without verification.");
        var local = new Models.StudioProject { SourceType = "upload" };
        var youtube = new Models.StudioProject { SourceType = "youtube" };
        var stored = draft.DeepClone().AsObject();
        stored["localProviderOverrides"]!["transcript"] = "openai";
        if (!ProviderRouting.OpenAI(stored, local, "transcript") ||
            ProviderRouting.Tasks.Any(task => ProviderRouting.OpenAI(stored, youtube, task.Id)))
            throw new InvalidOperationException("Source-specific choice was not enforced.");
        await snapshot("providers");
        NavigateForSmokeTest(2);
        await Task.Delay(240);
        var source = Picker("narration-source");
        VerifyMenu(source, 2);
        var originalSource = ((AIChoice)source.SelectedItem).Id;
        foreach (var id in new[] { "local", "youtube", "local" })
        {
            Select(Picker("narration-source"), id);
            await Task.Delay(300);
            if (editingYouTubeVoice != (id == "youtube")) throw new InvalidOperationException("Wrong narration source");
            bool ExpectedEngine(string engine) => Expected(engine, "tts_audio") &&
                OnlineRequirements.NarrationAvailable(engine, ConnectivityService.Shared.Available);
            await CheckRows(mode, value => ExpectedEngine(((SpeechEngineOption)value).Id));
            var original = mode.SelectedItem;
            var selected = SettingsStore.GetString(SpeechDraft["ttsMode"]);
            foreach (var voice in mode.Items.OfType<SpeechEngineOption>().Where(v => !ExpectedEngine(v.Id)).ToList())
            {
                mode.SelectedItem = voice;
                if (mode.SelectedItem != original || SettingsStore.GetString(SpeechDraft["ttsMode"]) != selected)
                    throw new InvalidOperationException("Unavailable speech engine changed the selected voice.");
            }
        }
        // Restore an existing profile with a disconnected key. Its values must
        // remain readable while a new choice or sample is blocked.
        var priorMode = SettingsStore.GetString(SpeechDraft["ttsMode"], "windows-core");
        var priorVoice = SettingsStore.GetString(SpeechDraft["openAIVoice"], "marin");
        var priorYouTubeVoice = SettingsStore.GetString(draft["youtubeNarration"]?["openAIVoice"], "marin");
        var tuning = new[]
        {
            (Id: "openai-speech-rate", Key: "openAISpeechRate", Choices: 11),
            (Id: "openai-speech-pitch", Key: "openAISpeechPitch", Choices: 9),
            (Id: "openai-speech-volume", Key: "openAISpeechVolume", Choices: 10)
        };
        var priorTuning = tuning.ToDictionary(item => item.Key, item => SpeechDraft[item.Key]?.DeepClone());
        var youtubeTuning = tuning.ToDictionary(item => item.Key,
            item => SettingsStore.GetDouble(draft["youtubeNarration"]?[item.Key], 100));
        try
        {
            if (Expected("openai", "tts_audio"))
                mode.SelectedItem = mode.Items.OfType<SpeechEngineOption>().Single(item => item.Id == "openai");
            else
            {
                SpeechDraft["ttsMode"] = "openai";
                renderSection?.Invoke(2);
            }
            await Task.Delay(280);
            layout.UpdateLayout();
            var voices = Picker("openai-voice");
            VerifyMenu(voices, ProviderRouting.Strings(draft["providerCatalog"]?["voices"]).Count());
            var newVoice = voices.Items.OfType<AIChoice>().First(v => v.Id != priorVoice).Id;
            var available = Expected("openai", "tts_audio");
            if (voices.IsEnabled != available || Picker("openai-speech-model").IsEnabled != available ||
                !available && samplePlayButton?.IsEnabled == true)
                throw new InvalidOperationException("OpenAI voice controls did not follow the key.");
            Select(voices, newVoice);
            string expectedVoice = available ? newVoice : priorVoice;
            if (SettingsStore.GetString(SpeechDraft["openAIVoice"]) != expectedVoice)
                throw new InvalidOperationException("OpenAI voice changed unexpectedly.");
            var expectedTuning = new Dictionary<string, double>();
            var sliders = SpeechItems<Slider>(currentSectionPanel!).Where(field =>
                tuning.Any(item => item.Id == AutomationProperties.GetAutomationId(field))).ToArray();
            if (!sliders.Select(AutomationProperties.GetAutomationId).SequenceEqual(tuning.Select(item => item.Id)))
                throw new InvalidOperationException("The OpenAI tuning sliders must follow the voice in reading order.");
            foreach (var item in tuning)
            {
                var field = sliders.Single(slider => AutomationProperties.GetAutomationId(slider) == item.Id);
                field.StartBringIntoView();
                await Task.Delay(160);
                if (field.ActualWidth < 1 || string.IsNullOrEmpty(AutomationProperties.GetName(field)) ||
                    field.IsEnabled != available || field.ContextFlyout is not MenuFlyout menu ||
                    menu.Items.Count != item.Choices || menu.Items.Any(entry => entry is not ToggleMenuFlyoutItem { Icon: not null }))
                    throw new InvalidOperationException("Missing OpenAI slider, accessible name, availability or percentage menu.");
                var next = Math.Abs(field.Value - field.Minimum) < .001 ? field.Maximum : field.Minimum;
                if (available) field.Value = next;
                var expected = (int)Math.Round(field.Value * 100);
                expectedTuning[item.Key] = expected;
                if (SettingsStore.GetDouble(SpeechDraft[item.Key], 100) != expected)
                    throw new InvalidOperationException("The OpenAI slider did not persist its guarded value.");
            }
            var restore = SpeechItems<Button>(currentSectionPanel!).Single(button =>
                AutomationProperties.GetAutomationId(button) == "restore-speech-defaults");
            if (!ReferenceEquals(restore.Parent, samplePlayButton?.Parent) || restore.ContextFlyout is not MenuFlyout restoreMenu ||
                restoreMenu.Items.OfType<MenuFlyoutItem>().SingleOrDefault() is not { Text: "Restore Defaults", Icon: not null })
                throw new InvalidOperationException("Restore Defaults must be next to Play Sample and have its matching menu.");
            foreach (var item in tuning) SpeechDraft[item.Key] = item.Key == "openAISpeechVolume" ? 50 : 110;
            var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(restore);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer.GetPattern(
                Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            await Task.Delay(120);
            if (sliders.Any(slider => Math.Abs(slider.Value - 1) > .001) ||
                tuning.Any(item => SettingsStore.GetDouble(SpeechDraft[item.Key], 0) != 100) ||
                SettingsStore.GetString(SpeechDraft["openAIVoice"]) != expectedVoice)
                throw new InvalidOperationException("Restore Defaults did not reset all three OpenAI controls while keeping the selected voice.");
            foreach (var item in tuning) expectedTuning[item.Key] = 100;
            var sarvam = new JsonObject { ["voice"] = "preserved", ["pace"] = 1.5, ["codec"] = "mp3" };
            SarvamSpeech.RestoreTuning(sarvam);
            var eleven = new JsonObject { ["voice"] = "preserved", ["speed"] = 1.2, ["speakerBoost"] = false };
            ElevenLabsSpeech.RestoreTuning(eleven);
            if (SettingsStore.GetString(sarvam["voice"]) != "preserved" || SettingsStore.GetDouble(sarvam["pace"]) != 1 ||
                SettingsStore.GetString(sarvam["codec"]) != "wav" || SettingsStore.GetString(eleven["voice"]) != "preserved" ||
                SettingsStore.GetDouble(eleven["speed"]) != 1 || !SettingsStore.GetBool(eleven["speakerBoost"]))
                throw new InvalidOperationException("Online provider tuning defaults must preserve voice selection.");
            await snapshot("openai-voice");
            Select(Picker("narration-source"), "youtube");
            await Task.Delay(300);
            if (!editingYouTubeVoice || SettingsStore.GetString(SpeechDraft["openAIVoice"]) != priorYouTubeVoice ||
                tuning.Any(item => SettingsStore.GetDouble(SpeechDraft[item.Key], 100) != youtubeTuning[item.Key]))
                throw new InvalidOperationException("The local choice overwrote YouTube narration.");
            Select(Picker("narration-source"), "local");
            await Task.Delay(300);
            if (editingYouTubeVoice || SettingsStore.GetString(SpeechDraft["openAIVoice"]) != expectedVoice ||
                tuning.Any(item => SettingsStore.GetDouble(SpeechDraft[item.Key], 100) != expectedTuning[item.Key]))
                throw new InvalidOperationException("The local voice and tuning were not restored.");
        }
        finally
        {
            draft["openAIVoice"] = priorVoice;
            foreach (var (key, saved) in priorTuning)
            {
                if (saved is null) draft.Remove(key);
                else draft[key] = saved;
            }
            draft["ttsMode"] = priorMode;
            editingYouTubeVoice = originalSource == "youtube";
            renderSection?.Invoke(2);
            await Task.Delay(180);
        }
    }
#endif

    private Action? updateOpenAIKeyControls;
    private Action<bool>? showLaunchOpenAI;
    internal void ApplyLaunchOpenAICatalog(JsonObject data, bool invalid)
    {
        if (closed || checkingOpenAI) return;
        foreach (var field in new[] { "openAIKeyValid", "openAIModelIDs", "openAIVideoModels" })
            draft[field] = data[field]?.DeepClone();
        showLaunchOpenAI?.Invoke(invalid);
    }

    private bool checkingOpenAI;
    private void BuildOpenAI(StackPanel panel)
    {
        var providers = AddGeminiGroup(panel, "AI Processing");
        AIChoice[] names = [new("gemini-developer", "Gemini"), new("openai", "OpenAI")];
        var providerFields = new List<ProviderComboBox>();
        void RefreshProviders() { foreach (var picker in providerFields) picker.RefreshChoices(); }
        Action refreshLanguages = () => { };
        draft["localProviderOverrides"] ??= new JsonObject();
        var overrides = draft["localProviderOverrides"]!.AsObject();
        var taskRows = new StackPanel();
        providerFields.Add(ProviderChoice(providers, "Default provider", "local-ai-provider",
            SettingsStore.GetString(draft["localAIProvider"], "gemini-developer"), names,
            id => { draft["localAIProvider"] = id; BuildTaskChoices(); RefreshProviders(); refreshLanguages(); }, canSelect: id => CanSelectProvider(id)));
        providers.Children.Add(GeminiRowDivider());
        providers.Children.Add(taskRows);
        void BuildTaskChoices()
        {
            taskRows.Children.Clear();
            providerFields.RemoveRange(1, providerFields.Count - 1);
            foreach (var (task, label) in ProviderRouting.Tasks)
                providerFields.Add(ProviderChoice(taskRows, label, "local-provider-" + task, SettingsStore.GetString(overrides[task], "default"),
                    names.Prepend(new AIChoice("default", ProviderRouting.DefaultName(draft))), id => {
                        if (id == "default") overrides.Remove(task); else overrides[task] = id;
                        refreshLanguages();
                    }, canSelect: id => CanSelectProvider(id, task)));
        }
        BuildTaskChoices();
        refreshLanguages = BuildOutputLanguages(providers);

        var group = AddGeminiGroup(panel, "Connect to OpenAI");
        var keyRow = new Grid { ColumnSpacing = 8 };
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var field = new PasswordBox { Password = OpenAIKeyVerification.Key, PasswordRevealMode = PasswordRevealMode.Hidden,
            HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(field, "OpenAI API key");
        AutomationProperties.SetAutomationId(field, "openai-api-key");
        var verdict = new TextBlock();
        var icon = ApiKeyStatusIcon(verdict, "openai-key-status");
        var remove = new Button { Content = new FontIcon { Glyph = "\uE74D", FontSize = 14 },
            VerticalAlignment = VerticalAlignment.Bottom, MinWidth = 36, Padding = new Thickness(8, 6, 8, 6) };
        AutomationProperties.SetName(remove, "Delete OpenAI API key");
        AutomationProperties.SetAutomationId(remove, "openai-key-delete-icon");
        ToolTipService.SetToolTip(remove, "Delete OpenAI API key from Windows Credential Manager");
        IconButtonContent.SetDestructive(remove, true);
        keyRow.Children.Add(field);
        Grid.SetColumn(icon, 1); keyRow.Children.Add(icon);
        var copy = ApiKeyCopyButton(field, "OpenAI");
        Grid.SetColumn(copy, 2); keyRow.Children.Add(copy);
        Grid.SetColumn(remove, 3); keyRow.Children.Add(remove);
        AddGeminiRow(group, "API key", keyRow, true);

        const string checkLabel = "Check API Key & Reload Models";
        const string siteLabel = "Open OpenAI API Keys";
        var check = new Button();
        var site = new Button();
        IconButtonContent.Set(check, checkLabel, Symbol.Refresh);
        IconButtonContent.Set(site, siteLabel, Symbol.OpenLocal);
        AutomationProperties.SetName(check, "Check OpenAI API Key & Reload Models");
        AutomationProperties.SetAutomationId(check, "openai-key-check");
        AutomationProperties.SetName(site, siteLabel);
        AutomationProperties.SetAutomationId(site, "openai-keys-site");
        group.Children.Add(GeminiRowDivider());
        SpeechActionsRow(group, "openai-key-actions", check, site);
        var failure = new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
        group.Children.Add(failure);

        var models = new StackPanel { Spacing = 12 };
        panel.Children.Add(models);
        bool Present() => !string.IsNullOrWhiteSpace(field.Password);
        void Update()
        {
            RefreshProviders();
            check.IsEnabled = !checkingOpenAI && !model.Busy && Present() &&
                field.Password.Trim() == OpenAIKeyVerification.Key && ConnectivityService.Shared.Available(OnlineService.OpenAI);
            remove.IsEnabled = Present() && !checkingOpenAI && !model.Busy;
            remove.Visibility = Present() ? Visibility.Visible : Visibility.Collapsed;
            ToolTipService.SetToolTip(check, ConnectivityService.Shared.Reason(OnlineService.OpenAI) ?? "Check the OpenAI key and reload supported models");
        }
        void Show(string? message = null, bool error = false)
        {
            var ready = OpenAIKeyVerification.Ready(draft);
            var count = ProviderRouting.Strings(draft["openAIModelIDs"]).Count();
            verdict.Text = message ?? (ready ? $"API key verified. OpenAI. {count} supported models."
                : Present() ? "OpenAI key not checked." : "No OpenAI API key entered.");
            failure.Text = error ? verdict.Text : ready && count == 0 ? "No supported OpenAI models available." : "";
            failure.Visibility = failure.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            models.Children.Clear();
            BuildOpenAIModels(models, ready);
            Update();
        }
        async Task Check()
        {
            Update();
            if (!check.IsEnabled || !ApplyPreferences()) return;
            var revision = OpenAIKeyVerification.BeginCheck();
            var key = OpenAIKeyVerification.Key;
            checkingOpenAI = true;
            verdict.Text = "Checking OpenAI API key…";
            failure.Visibility = Visibility.Collapsed;
            Update();
            try
            {
                var events = await model.Engine.RunAsync(["check-openai-key"]);
                if (closed || revision != OpenAIKeyVerification.Revision || key != OpenAIKeyVerification.Key) return;
                var result = events.LastOrDefault(e => e.Data.TryGetProperty("keyStatus", out _));
                if (result == null) { Show("Could not verify the OpenAI key.", true); return; }
                var state = result.Data.GetProperty("keyStatus").GetString();
                if (state == "valid" && result.Data.TryGetProperty("openAIModelIDs", out var available)
                    && JsonNode.Parse(available.GetRawText()) is JsonArray ids)
                {
                    draft["openAIVideoModels"] = result.Data.TryGetProperty("openAIVideoModels", out var videoModels)
                        ? JsonNode.Parse(videoModels.GetRawText()) : null;
                    OpenAIKeyVerification.Accept(draft, revision, key, ids);
                    Show();
                }
                else
                {
                    if (state is "invalid" or "missing") OpenAIKeyVerification.Invalidate(draft);
                    Show(result.Message, true);
                }
                ApplyPreferences();
                App.RefreshAIAvailability();
            }
            catch (Exception) {
                if (!closed && revision == OpenAIKeyVerification.Revision)
                    Show(ConnectivityService.Shared.Reason(OnlineService.OpenAI) ?? "Could not verify the OpenAI key. Try again.", true);
            }
            finally { checkingOpenAI = false; if (!closed) updateOpenAIKeyControls?.Invoke(); }
        }
        async Task Delete()
        {
            if (!remove.IsEnabled) return;
            var revision = OpenAIKeyVerification.Revision;
            var confirmation = new ContentDialog { Title = "Delete OpenAI API Key?",
                Content = new TextBlock { Text = "Delete this key from Windows Credential Manager?", TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = "Delete API key", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
            if (await WindowedDialog.ShowAsync(confirmation, this, width: 500, height: 240) == ContentDialogResult.Primary &&
                revision == OpenAIKeyVerification.Revision && remove.IsEnabled) field.Password = "";
        }
        static async Task OpenSite() => await Launcher.LaunchUriAsync(new Uri("https://platform.openai.com/api-keys"));
        MenuFlyout ConnectionMenu()
        {
            var menu = MenuAccessKeys.Create();
            var verify = new MenuFlyoutItem { Text = checkLabel, Icon = new SymbolIcon(Symbol.Refresh) };
            var manage = new MenuFlyoutItem { Text = siteLabel, Icon = new SymbolIcon(Symbol.OpenLocal) };
            var copyItem = new MenuFlyoutItem { Text = "Copy OpenAI API Key", Icon = new SymbolIcon(Symbol.Copy) };
            copyItem.Click += (_, _) => CopyApiKey(field, "OpenAI", copy);
            var delete = new MenuFlyoutItem { Text = "Delete OpenAI API Key…", Icon = new SymbolIcon(Symbol.Delete) };
            menu.Items.Add(verify); menu.Items.Add(manage); menu.Items.Add(copyItem); menu.Items.Add(delete);
            verify.Click += async (_, _) => await Check();
            manage.Click += async (_, _) => await OpenSite();
            delete.Click += async (_, _) => await Delete();
            menu.Opening += (_, _) => { Update(); verify.IsEnabled = check.IsEnabled; copyItem.IsEnabled = copy.IsEnabled; delete.IsEnabled = remove.IsEnabled; };
            return menu;
        }
        check.ContextFlyout = ConnectionMenu(); site.ContextFlyout = ConnectionMenu();
        copy.ContextFlyout = ConnectionMenu(); remove.ContextFlyout = ConnectionMenu();
        check.Click += async (_, _) => await Check();
        site.Click += async (_, _) => await OpenSite();
        remove.Click += async (_, _) => await Delete();
        field.KeyDown += async (_, e) => {
            if (e.Key == VirtualKey.Enter) { e.Handled = true; await Check(); }
        };
        field.PasswordChanged += (_, _) => {
            if (field.Password.Trim() == OpenAIKeyVerification.Key) return;
            if (!CredentialStore.OpenAI.Write(field.Password)) { Show("Could not update Windows Credential Manager.", true); return; }
            OpenAIKeyVerification.Invalidate(draft);
            Show();
            ApplyPreferences();
        };
        showLaunchOpenAI = invalid => Show(invalid ? "The OpenAI API key was rejected." : null, invalid);
        updateOpenAIKeyControls = Update;
        Show();
    }

    private static string Capitalized(string id) => id.Length == 0 ? "" : char.ToUpperInvariant(id[0]) + id[1..];
    private void BuildOpenAIModels(StackPanel panel, bool ready)
    {
        if (draft["providerCatalog"] is not JsonObject catalog || catalog["presets"] is not JsonObject presets) return;
        var group = AddGeminiGroup(panel, "OpenAI · Local video");
        var available = ProviderRouting.Strings(draft["openAIModelIDs"]).ToHashSet();
        AIChoice[] profiles = [new("lower", "Lower cost"), new("balanced", "Balanced"),
            new("higher", "Higher quality"), new("custom", "Custom")];
        var profile = SettingsStore.GetString(draft["openAIProfile"], "balanced");
        ProviderChoice(group, "Quality", "openai-quality", profile, profiles, id => {
            draft["openAIProfile"] = id;
            SettingsStore.ApplyOpenAIPreset(draft, id);
            ShowCustomChoices(id);
        }, ready, id => id == "custom" || available.Contains(SettingsStore.GetString(presets[id]?["models"]?["text_rewrite"])));
        ShowCustomChoices(profile);

        void ShowCustomChoices(string id)
        {
            // Keep Quality in place so keyboard focus survives a profile change.
            while (group.Children.Count > 1) group.Children.RemoveAt(group.Children.Count - 1);
            if (id != "custom" || draft["openAIModels"] is not JsonObject models) return;
            (string Id, string Label)[] stages = [("transcript", "Speech transcription"), ("local_video", "Transcript timing"),
                .. ProviderRouting.Tasks.Skip(1)];
            foreach (var (task, label) in stages)
                ProviderChoice(group, label, "openai-model-" + task, SettingsStore.GetString(models[task]),
                    (ready ? ProviderRouting.Choices(draft, task) : ProviderRouting.Strings(catalog["models"]?[task]))
                        .Select(id => new AIChoice(id, Models.AIModelDisplay.Name(id))), value => models[task] = value, ready);
            var levels = ProviderRouting.Strings(catalog["levels"]).Select(level => new AIChoice(level, Capitalized(level))).ToArray();
            ProviderChoice(group, "Reasoning", "openai-reasoning",
                SettingsStore.GetString(draft["openAIReasoning"]), levels, value => draft["openAIReasoning"] = value, ready);
            ProviderChoice(group, "Output detail", "openai-detail",
                SettingsStore.GetString(draft["openAIDetail"]), levels, value => draft["openAIDetail"] = value, ready);
        }
    }

    // Keep the selected source a property of this Settings window. Changing it
    // never changes the source of an open editor or the other speech profile.
    private bool editingYouTubeVoice;
    private JsonObject SpeechDraft => editingYouTubeVoice && draft["youtubeNarration"] is JsonObject profile ? profile : draft;
    private StackPanel? openAIVoiceRows;
    internal void SelectNarrationSource(bool youtube)
    {
        if (!ChangeNarrationSource(youtube)) return;
        if (SelectedSection == 2) renderSection?.Invoke(2);
    }

    private bool ChangeNarrationSource(bool youtube)
    {
        if (youtube == editingYouTubeVoice || closed) return false;
        StopSample(false);
        ++voiceRequest;
        voiceCancellation?.Cancel();
        editingYouTubeVoice = youtube;
        return true;
    }

    private void BuildSpeechSource(StackPanel panel)
    {
        ProviderChoice(panel, "Video source", "narration-source", editingYouTubeVoice ? "youtube" : "local",
            [new("local", "Local video"), new("youtube", "YouTube video")], source => {
                if (!ChangeNarrationSource(source == "youtube")) return;
                // Let WinUI finish closing the old picker and its focus scope before
                // removing controls. Ignore a queued change after another selection.
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => {
                    if (closed || SelectedSection != 2 || (source == "youtube") != editingYouTubeVoice) return;
                    renderSection?.Invoke(2);
                    var field = SpeechItems<ComboBox>(currentSectionPanel!).FirstOrDefault(control =>
                        AutomationProperties.GetAutomationId(control) == "narration-source");
                    if (field == null) return;
                    void FocusSource(object sender, RoutedEventArgs args)
                    {
                        field.Loaded -= FocusSource;
                        if (!closed && SelectedSection == 2 && field.IsLoaded) field.Focus(FocusState.Keyboard);
                    }
                    if (field.IsLoaded) field.Focus(FocusState.Keyboard);
                    else field.Loaded += FocusSource;
                });
            });
    }

    private void BuildOpenAIVoice(StackPanel panel)
    {
        var rows = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        openAIVoiceRows = rows;
        panel.Children.Add(rows);
        rows.Children.Add(ScreenReaderHeading.Mark(new TextBlock { Text = Models.ProviderDisplay.Marked("OpenAI Voices"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }));
        rows.Children.Add(new TextBlock { Text = "OpenAI voices are AI-generated.", TextWrapping = TextWrapping.Wrap });
        var ready = CanSelectProvider("openai", "tts_audio");
        if (!ready) rows.Children.Add(new TextBlock { Text = "Verify your OpenAI API key in Settings > AI.", TextWrapping = TextWrapping.Wrap });
        var prefs = SpeechDraft;
        void Choose(string key, string value)
        {
            StopSample(false);
            prefs[key] = value;
            UpdateSampleControls();
        }
        ProviderChoice(rows, "Model", "openai-speech-model", SettingsStore.GetString(prefs["openAISpeechModel"]),
            (ready ? ProviderRouting.Choices(draft, "tts_audio") : ProviderRouting.Strings(draft["providerCatalog"]?["models"]?["tts_audio"]))
                .Select(id => new AIChoice(id, Models.AIModelDisplay.Name(id))),
            value => Choose("openAISpeechModel", value), ready);
        ProviderChoice(rows, "Voice", "openai-voice", SettingsStore.GetString(prefs["openAIVoice"]),
            ProviderRouting.Strings(draft["providerCatalog"]?["voices"]).Select(id => new AIChoice(id, Capitalized(id))),
            value => Choose("openAIVoice", value), ready);

        AddOpenAISpeechSlider(rows, "Speech rate", "openai-speech-rate", "openAISpeechRate", 50, 150, 10, ready);
        AddOpenAISpeechSlider(rows, "Pitch", "openai-speech-pitch", "openAISpeechPitch", 80, 120, 5, ready);
        AddOpenAISpeechSlider(rows, "Speech volume", "openai-speech-volume", "openAISpeechVolume", 10, 100, 10, ready);
    }

    private void AddOpenAISpeechSlider(StackPanel rows, string label, string id, string key,
        int minimum, int maximum, int step, bool ready)
    {
        var preferences = SpeechDraft;
        var value = SettingsStore.GetDouble(preferences[key], 100);
        if (value < minimum || value > maximum || (value - minimum) % step != 0) value = 100;
        var slider = BuildSpeechSlider(rows, label, value / 100, minimum / 100.0, maximum / 100.0, step / 100.0,
            selected =>
            {
                if (!ready) return;
                StopSample(false);
                preferences[key] = (int)Math.Round(selected * 100);
                UpdateSampleControls();
            });
        AutomationProperties.SetAutomationId(slider, id);
        slider.IsEnabled = ready;
        var menu = MenuAccessKeys.Create();
        for (var percent = minimum; percent <= maximum; percent += step)
        {
            var target = percent / 100.0;
            var item = new ToggleMenuFlyoutItem { Text = $"{percent}%", Tag = $"{id}-{percent}", Icon = MenuIcons.Create(label) };
            item.Click += (_, _) => { if (slider.IsEnabled) slider.Value = target; };
            menu.Opening += (_, _) =>
            {
                item.IsEnabled = slider.IsEnabled;
                item.IsChecked = Math.Abs(slider.Value - target) < .001;
            };
            menu.Items.Add(item);
        }
        slider.ContextFlyout = menu;
    }
    private bool CanSampleOnline(string? engine) => engine switch {
        "openai" => !model.Busy && ProviderRouting.Available(draft, "tts_audio", SpeechDraft) &&
            !string.IsNullOrWhiteSpace(narrationSampleText?.Text),
        "gemini" => HasDraftApiKey && ConnectivityService.Shared.Available(OnlineService.Gemini),
        _ => true
    };
}
