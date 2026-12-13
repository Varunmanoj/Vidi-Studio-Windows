using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Vidi_Studio_Windows.Services;
using Windows.System;

namespace Vidi_Studio_Windows.Views;

public sealed partial class SettingsDialog
{
    internal sealed record AIChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    internal static ComboBox ProviderChoice(StackPanel group, string label, string id, string selected,
        IEnumerable<AIChoice> options, Action<string> apply, bool enabled = true)
    {
        var choices = options.ToArray();
        var field = new ComboBox { ItemsSource = choices, MinWidth = 0, MaxWidth = 360,
            HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = enabled && choices.Length > 0,
            PlaceholderText = choices.Length == 0 ? "Unavailable" : "Replace " + selected,
            SelectedItem = choices.FirstOrDefault(item => item.Id == selected) };
        AutomationProperties.SetAutomationId(field, id);
        AutomationProperties.SetName(field, label);
        field.SelectionChanged += (_, _) => {
            if (field.IsEnabled && field.SelectedItem is AIChoice value) apply(value.Id);
        };
        var menu = MenuAccessKeys.Create();
        foreach (var choice in choices)
        {
            var item = new ToggleMenuFlyoutItem { Text = choice.Label, Tag = id + "-" + choice.Id,
                Icon = new FontIcon { Glyph = "\uE945" } };
            item.Click += (_, _) => { if (field.IsEnabled) field.SelectedItem = choice; };
            menu.Opening += (_, _) => {
                item.IsEnabled = field.IsEnabled;
                item.IsChecked = Equals(field.SelectedItem, choice);
            };
            menu.Items.Add(item);
        }
        if (choices.Length > 0) field.ContextFlyout = menu;
        AddGeminiRow(group, label, field, true);
        return field;
    }

#if DEBUG
    // Use the actual settings, native controls, and keyboard paths. Requires no API call.
    internal async Task VerifyProviderControlsAsync(Func<string, Task> snapshot)
    {
        NavigateForSmokeTest(3);
        await Task.Delay(200);
        layout.UpdateLayout();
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
            var trash = row.Children.OfType<Button>().Single();
            if (Grid.GetColumn(status) != 1 || Grid.GetColumn(trash) != 2 ||
                string.IsNullOrWhiteSpace(AutomationProperties.GetName(status)) ||
                AutomationProperties.GetAutomationId(status) != provider + "-key-status" || key.ActualWidth <= 0 ||
                key.TransformToVisual(row).TransformPoint(new()).X + key.ActualWidth >
                status.TransformToVisual(row).TransformPoint(new()).X + 1)
                throw new InvalidOperationException(provider + " key or status clipped.");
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
        foreach (var (id, _) in ProviderRouting.Tasks) VerifyMenu(Picker("local-provider-" + id), 3);
        if (!providerPicker.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Provider picker cannot receive keyboard focus.");
        var current = ((AIChoice)providerPicker.SelectedItem).Id;
        var transcribe = Picker("local-provider-transcript");
        var previous = ((AIChoice)transcribe.SelectedItem).Id;
        Select(providerPicker, "gemini-developer");
        Select(transcribe, "openai");
        var local = new Models.StudioProject { SourceType = "upload" };
        var youtube = new Models.StudioProject { SourceType = "youtube" };
        if (!ProviderRouting.OpenAI(draft, local, "transcript") ||
            ProviderRouting.Tasks.Any(task => ProviderRouting.OpenAI(draft, youtube, task.Id)))
            throw new InvalidOperationException("Source-specific choice was not enforced.");
        await snapshot("providers");
        Select(transcribe, previous);
        Select(providerPicker, current);
        NavigateForSmokeTest(2);
        await Task.Delay(200);
        var source = Picker("narration-source");
        VerifyMenu(source, 2);
        Select(source, "local");
        await Task.Delay(180);
        var priorMode = SettingsStore.GetString(SpeechDraft["ttsMode"], "windows-core");
        var priorVoice = SettingsStore.GetString(SpeechDraft["openAIVoice"], "marin");
        var priorYouTubeVoice = SettingsStore.GetString(draft["youtubeNarration"]?["openAIVoice"], "marin");
        mode.SelectedItem = mode.Items.OfType<SpeechEngineOption>().Single(item => item.Id == "openai");
        await Task.Delay(220);
        layout.UpdateLayout();
        var voices = Picker("openai-voice");
        VerifyMenu(voices, ProviderRouting.Strings(draft["providerCatalog"]?["voices"]).Count());
        var newVoice = voices.Items.OfType<AIChoice>().First(v => v.Id != priorVoice).Id;
        Select(voices, newVoice);
        if (SettingsStore.GetString(SpeechDraft["openAIVoice"]) != newVoice)
            throw new InvalidOperationException("OpenAI voice change was lost.");
        voices.StartBringIntoView();
        await Task.Delay(250);
        await snapshot("openai-voice");
        Select(Picker("narration-source"), "youtube");
        await Task.Delay(280);
        if (!editingYouTubeVoice || SettingsStore.GetString(SpeechDraft["openAIVoice"]) != priorYouTubeVoice)
            throw new InvalidOperationException("The local choice overwrote YouTube narration.");
        Select(Picker("narration-source"), "local");
        await Task.Delay(280);
        if (editingYouTubeVoice || SettingsStore.GetString(SpeechDraft["openAIVoice"]) != newVoice)
            throw new InvalidOperationException("The local voice was not restored.");
        Select(Picker("openai-voice"), priorVoice);
        mode.SelectedItem = mode.Items.OfType<SpeechEngineOption>().Single(item => item.Id == priorMode);
    }
#endif

    private Action? updateOpenAIKeyControls;
    private bool checkingOpenAI;
    private void BuildOpenAI(StackPanel panel)
    {
        var group = AddGeminiGroup(panel, "Connect to OpenAI");
        var keyRow = new Grid { ColumnSpacing = 8 };
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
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
        Grid.SetColumn(remove, 2); keyRow.Children.Add(remove);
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

        var providers = AddGeminiGroup(panel, "Local video providers");
        AIChoice[] names = [new("gemini-developer", "Gemini"), new("openai", "OpenAI")];
        ProviderChoice(providers, "Default provider", "local-ai-provider",
            SettingsStore.GetString(draft["localAIProvider"], "gemini-developer"), names, id => draft["localAIProvider"] = id);
        draft["localProviderOverrides"] ??= new JsonObject();
        var overrides = draft["localProviderOverrides"]!.AsObject();
        foreach (var (task, label) in ProviderRouting.Tasks)
            ProviderChoice(providers, label, "local-provider-" + task, SettingsStore.GetString(overrides[task], "default"),
                names.Prepend(new AIChoice("default", "Use default")), id => {
                    if (id == "default") overrides.Remove(task); else overrides[task] = id;
                });

        var models = new StackPanel { Spacing = 12 };
        panel.Children.Add(models);
        bool Present() => !string.IsNullOrWhiteSpace(field.Password);
        void Update()
        {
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
            if (ready) BuildOpenAIModels(models);
            Update();
        }
        async Task Check()
        {
            Update();
            if (!check.IsEnabled || !ApplyPreferences()) return;
            var revision = OpenAIKeyVerification.Revision;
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
            var delete = new MenuFlyoutItem { Text = "Delete OpenAI API Key…", Icon = new SymbolIcon(Symbol.Delete) };
            menu.Items.Add(verify); menu.Items.Add(manage); menu.Items.Add(delete);
            verify.Click += async (_, _) => await Check();
            manage.Click += async (_, _) => await OpenSite();
            delete.Click += async (_, _) => await Delete();
            menu.Opening += (_, _) => { Update(); verify.IsEnabled = check.IsEnabled; delete.IsEnabled = remove.IsEnabled; };
            return menu;
        }
        check.ContextFlyout = ConnectionMenu(); site.ContextFlyout = ConnectionMenu(); remove.ContextFlyout = ConnectionMenu();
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
        updateOpenAIKeyControls = Update;
        Show();
    }

    private static string Capitalized(string id) => id.Length == 0 ? "" : char.ToUpperInvariant(id[0]) + id[1..];
    private void BuildOpenAIModels(StackPanel panel)
    {
        var group = AddGeminiGroup(panel, "OpenAI · Local video");
        var catalog = draft["providerCatalog"]!;
        var presets = catalog["presets"]!;
        var models = draft["openAIModels"]!.AsObject();
        var available = ProviderRouting.Strings(draft["openAIModelIDs"]).ToHashSet();
        AIChoice[] profiles = [new("lower", "Lower cost"), new("balanced", "Balanced"),
            new("higher", "Higher quality"), new("custom", "Custom")];
        var changing = false;
        var selectors = new Dictionary<string, ComboBox>();
        var preset = ProviderChoice(group, "Quality", "openai-quality", SettingsStore.GetString(draft["openAIProfile"]),
            profiles.Where(p => p.Id == "custom" || available.Contains(SettingsStore.GetString(presets[p.Id]?["textModel"]))), id => {
                if (changing) return;
                draft["openAIProfile"] = id;
                if (id == "custom") return;
                changing = true;
                try {
                    foreach (var key in new[] { "screen_text", "text_rewrite", "openAIReasoning", "openAIDetail" })
                    {
                        var attribute = key == "openAIReasoning" ? "reasoning" : key == "openAIDetail" ? "detail" : "textModel";
                        var value = SettingsStore.GetString(presets[id]?[attribute]);
                        var field = selectors[key];
                        field.SelectedItem = field.Items.OfType<AIChoice>().FirstOrDefault(item => item.Id == value);
                        (key.StartsWith("openAI") ? draft : models)[key] = value;
                    }
                } finally { changing = false; }
            });
        void Custom(JsonObject data, string key, string id)
        {
            if (changing) return;
            data[key] = id;
            draft["openAIProfile"] = "custom";
            preset.SelectedItem = preset.Items.OfType<AIChoice>().First(item => item.Id == "custom");
        }
        (string Id, string Label)[] stages = [("transcript", "Speech transcription"), ("local_video", "Transcript timing"),
            .. ProviderRouting.Tasks.Skip(1)];
        foreach (var (task, label) in stages)
            selectors[task] = ProviderChoice(group, label, "openai-model-" + task, SettingsStore.GetString(models[task]),
                ProviderRouting.Choices(draft, task).Select(id => new AIChoice(id, Models.AIModelDisplay.Name(id))), id => Custom(models, task, id));
        var levels = ProviderRouting.Strings(catalog["levels"]).Select(id => new AIChoice(id, Capitalized(id))).ToArray();
        selectors["openAIReasoning"] = ProviderChoice(group, "Reasoning", "openai-reasoning",
            SettingsStore.GetString(draft["openAIReasoning"]), levels, id => Custom(draft, "openAIReasoning", id));
        selectors["openAIDetail"] = ProviderChoice(group, "Output detail", "openai-detail",
            SettingsStore.GetString(draft["openAIDetail"]), levels, id => Custom(draft, "openAIDetail", id));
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
        rows.Children.Add(ScreenReaderHeading.Mark(new TextBlock { Text = "OpenAI Voices", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }));
        rows.Children.Add(new TextBlock { Text = "OpenAI voices are AI-generated.", TextWrapping = TextWrapping.Wrap });
        var ready = OpenAIKeyVerification.Ready(draft);
        if (!ready) rows.Children.Add(new TextBlock { Text = "Verify your OpenAI API key in Settings > AI.", TextWrapping = TextWrapping.Wrap });
        var prefs = SpeechDraft;
        void Choose(string key, string value)
        {
            StopSample(false);
            prefs[key] = value;
            UpdateSampleControls();
        }
        ProviderChoice(rows, "Model", "openai-speech-model", SettingsStore.GetString(prefs["openAISpeechModel"]),
            ProviderRouting.Choices(draft, "tts_audio").Select(id => new AIChoice(id, Models.AIModelDisplay.Name(id))),
            value => Choose("openAISpeechModel", value), ready);
        ProviderChoice(rows, "Voice", "openai-voice", SettingsStore.GetString(prefs["openAIVoice"]),
            ProviderRouting.Strings(draft["providerCatalog"]?["voices"]).Select(id => new AIChoice(id, Capitalized(id))),
            value => Choose("openAIVoice", value));
    }
    private bool CanSampleOnline(string? engine) => engine switch {
        "openai" => !model.Busy && ProviderRouting.Available(draft, "tts_audio", SpeechDraft) &&
            !string.IsNullOrWhiteSpace(narrationSampleText?.Text),
        "gemini" => HasDraftApiKey && ConnectivityService.Shared.Available(OnlineService.Gemini),
        _ => true
    };
}
