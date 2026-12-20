using Vidi_Studio_Windows.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Vidi_Studio_Windows.Services;
using Windows.UI;

namespace Vidi_Studio_Windows.Views;

internal sealed record GeminiModelOption(string Id, string Label, string? Capability = null)
{
    public override string ToString() => Label;
}

internal static class GeminiVoices
{
    public static IReadOnlyList<Voice> Prebuilt { get; } = LoadPrebuilt();

    private static IReadOnlyList<Voice> LoadPrebuilt()
    {
        using var defaults = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "engine", "ai-defaults.json")));
        return defaults.RootElement.GetProperty("geminiPrebuiltVoices").EnumerateObject()
            .Select(value => new Voice(value.Name, value.Name, "", "", Note: value.Value.GetString()!)).ToArray();
    }

    public static bool IsPrebuilt(string id) => Prebuilt.Any(voice => voice.Id == id);

    public static Voice Selected(JsonObject settings)
    {
        var legacy = SettingsStore.GetString(settings["geminiVoice"], "Kore").Trim();
        if (legacy.Length == 0) legacy = "Kore";
        var vertex = SettingsStore.GetString(settings["aiProvider"]) == "vertex";
        var key = vertex ? "vertexGeminiVoice" : "geminiVoice";
        var id = vertex ? SettingsStore.GetString(settings[key], IsPrebuilt(legacy) ? legacy : "Kore").Trim() : legacy;
        if (id.Length == 0) id = "Kore";
        return new Voice(id, SettingsStore.GetString(settings[key + "Name"], id), "", "");
    }

    public static void Select(JsonObject settings, Voice voice)
    {
        var key = SettingsStore.GetString(settings["aiProvider"]) == "vertex" ? "vertexGeminiVoice" : "geminiVoice";
        if (key == "geminiVoice" && settings["vertexGeminiVoice"] == null)
        {
            var previous = Selected(settings).Id;
            settings["vertexGeminiVoice"] = IsPrebuilt(previous) ? previous : "Kore";
        }
        settings[key] = voice.Id;
        if (IsPrebuilt(voice.Id)) settings.Remove(key + "Name");
        else settings[key + "Name"] = voice.Name;
    }
}

public sealed partial class SettingsDialog
{
    private readonly List<GeminiModelOption> availableModels = new();
    private readonly Dictionary<string, ComboBox> modelSelectors = new();
    private readonly List<(VertexModelRow Row, ComboBox Selector)> modelSelectorRows = new();

    private TextBlock apiKeyStatusText = new();
    private FontIcon? apiStatusIcon;

    private Border planPillBadge = new();
    private FontIcon planDot = new();
    private TextBlock planPillText = new();
    private TextBlock planDetailsSubtitle = new();

    private Button? checkPlanButton;
    private string detectedPlan = "free";
    private DispatcherTimer? checkDebounceTimer;
    private long apiKeyCheckRevision;
    private long? verifiedDeveloperCatalogRevision;
    private Button? latestModelsButton;
    private bool CanChooseDeveloperModels => verifiedDeveloperCatalogRevision == apiKeyCheckRevision &&
        SettingsStore.GetBool(draft["apiKeyValid"], false) && !string.IsNullOrWhiteSpace(SettingsStore.GetString(draft["apiKey"]));
    private bool checkingApiKey;
    private Func<Task<List<EngineEvent>>>? developerCheckForSmokeTest;

#if DEBUG
    internal void BringGeminiIntoViewForSmokeTest(bool models)
    {
        if (models) modelSelectorRows.First().Selector.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
        else sectionHost.ChangeView(null,0,null,true);
    }
    internal void VerifyGeminiGroupsForSmokeTest()
    {
        layout.UpdateLayout();
        var cards = SpeechItems<Border>(currentSectionPanel!).Where(b => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(b).StartsWith("gemini-section-",StringComparison.Ordinal)).ToArray();
        var expected = new[] { "ai-processing", "connect-to-openai" }
            .Concat(new[] { "openai-·-local-video" })
            .Concat(new[] { "connect-to-gemini", "gemini-files",
            "account-plan", "local-video", "youtube-video", "advanced" }).Select(id => "gemini-section-" + id);
        if (!cards.Select(AutomationProperties.GetAutomationId).SequenceEqual(expected))
            throw new InvalidOperationException("Gemini Developer API must show its labeled groups without Cloud controls.");
        foreach (var card in cards) {
            if (card.Background is not SolidColorBrush brush) throw new InvalidOperationException("Gemini cards must use their theme fill.");
            var c = brush.Color;
            if (((FrameworkElement)Content).ActualTheme == ElementTheme.Dark && (c.R+c.G+c.B)/3.0*c.A/255.0 + 32*(1-c.A/255.0) > 120)
                throw new InvalidOperationException("Gemini cards must follow dark mode.");
        }
        foreach (var (row, picker) in modelSelectorRows)
        {
            if (AutomationProperties.GetAutomationId(picker) != "gemini-model-" + row.Id ||
                AutomationProperties.GetName(picker) != row.Label || picker.ContextFlyout is not MenuFlyout choices)
                throw new InvalidOperationException($"Gemini task {row.Id} missing identity, label or choices menu. Found {AutomationProperties.GetAutomationId(picker)}, {AutomationProperties.GetName(picker)}, {picker.ContextFlyout?.GetType().Name ?? "no menu"}.");
            var visible = picker.Items.OfType<GeminiModelOption>().ToArray();
            if (!visible.Select(o => Models.AIModelDisplay.Name(o.Id)).SequenceEqual(visible.Select(o => o.Label)) ||
                !visible.Select(o => o.Label).SequenceEqual(choices.Items.OfType<ToggleMenuFlyoutItem>().Select(o => o.Text)) ||
                visible.Any(o => IsRollingAlias(o.Id) || o.Label.Contains("Latest")))
                throw new InvalidOperationException("Gemini task and menu names must keep the actual model version.");
        }
        var language = SpeechItems<ComboBox>(currentSectionPanel!).Single(c => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(c) == "gemini-output-language");
        var youtubeLanguage = SpeechItems<ComboBox>(currentSectionPanel!).Single(c => AutomationProperties.GetAutomationId(c) == "youtube-output-language");
        foreach (var field in modelSelectorRows.Select(r => r.Selector).Append(language).Append(youtubeLanguage)) {
            if (field.Header != null || field.Parent is not Grid row) throw new InvalidOperationException("Gemini labels must share aligned rows with their fields.");
            var label = row.Children.OfType<TextBlock>().First();
            var l = label.TransformToVisual(row).TransformPoint(new Windows.Foundation.Point());
            var f = field.TransformToVisual(row).TransformPoint(new Windows.Foundation.Point());
            if (row.ActualWidth >= 480 && (f.X <= l.X || System.Math.Abs((l.Y+label.ActualHeight/2)-(f.Y+field.ActualHeight/2)) > 2))
                throw new InvalidOperationException("Gemini labels and selectors must appear beside one another.");
        }
        var actions = SpeechItems<CompactActionsPanel>(currentSectionPanel!).Single(item => AutomationProperties.GetAutomationId(item) == "gemini-key-actions");
        if (actions.Children.OfType<Button>().Count() != 2) throw new InvalidOperationException("Gemini key actions must use matching native buttons.");
        var sizes = actions.Children.Cast<FrameworkElement>().Select(b => b.ActualHeight).ToArray();
        if (System.Math.Abs(sizes[0]-sizes[1]) > 2) throw new InvalidOperationException("Gemini key buttons must have matching heights.");
    }
    private async Task<PasswordBox> LoadedGeminiKeyForSmokeTestAsync()
    {
        NavigateForSmokeTest(3);
        // Navigating here directly creates a new PasswordBox. Wait for the
        // live control before testing PasswordChanged or measuring its row.
        for (var attempt = 0; attempt < 50; attempt++)
        {
            layout.UpdateLayout();
            var field = SpeechItems<PasswordBox>(currentSectionPanel!).Single(item => AutomationProperties.GetAutomationId(item) == "gemini-api-key");
            if (field.IsLoaded && field.ActualWidth > 0) return field;
            await Task.Delay(50);
        }
        throw new InvalidOperationException("The Gemini key field was not loaded in AI Settings.");
    }
    internal async Task VerifyGeminiKeyLayoutForSmokeTestAsync(Func<Task> capture)
    {
        var key = await LoadedGeminiKeyForSmokeTestAsync();
        var row = key.Parent as Grid ?? throw new InvalidOperationException("Gemini key must use an inline grid.");
        var icon = row.Children.OfType<FontIcon>().Single();
        var trash = row.Children.OfType<Button>().Single();
        if (Grid.GetColumn(icon) != 1 || Grid.GetColumn(trash) != 2 ||
            Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(icon) != "gemini-key-status" ||
            string.IsNullOrWhiteSpace(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(icon)))
            throw new InvalidOperationException("Gemini key status must be accessible between the key and trash.");
        var actions = SpeechItems<Panel>(currentSectionPanel!).Single(p => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(p) == "gemini-key-actions");
        VerifyKeyActionsForSmokeTest(actions);
        var probe = new TextBlock(); var probeIcon = ApiKeyStatusIcon(probe,"gemini-key-status");
        foreach (var (text,glyph) in new[] { ("API key verified. Paid Plan. 37 models available.","\uE73E"), ("API key rejected. Google rejected this key.","\uE711"), ("Checking API key…","\uE823"), ("API key check incomplete. Connection unavailable.","\uE7BA"), ("No API key entered","\uE7BA") }) {
            probe.Text = text;
            if (probeIcon.Glyph != glyph || Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(probeIcon) != text || ToolTipService.GetToolTip(probeIcon) as string != text)
                throw new InvalidOperationException("Gemini status must retain its full accessible state.");
            if (glyph == "\uE73E" && (probeIcon.Foreground is not SolidColorBrush green || green.Color.G <= green.Color.R))
                throw new InvalidOperationException("Verified Gemini keys must show a green checkmark.");
        }
        sectionHost.ChangeView(null,0,null,true); await Task.Delay(150); await capture();
    }
#endif

    private async Task<List<Services.EngineEvent>> QueryGeminiCatalogAsync(string command, CancellationToken cancellation, string? search = null)
    {
        ConnectivityService.Shared.Require(OnlineService.Gemini);
        Directory.CreateDirectory(SettingsStore.DirectoryPath);
        var config = Path.Combine(SettingsStore.DirectoryPath, Guid.NewGuid() + ".json");
        try
        {
            var configData = draft.DeepClone().AsObject();
            var enteredKey = SettingsStore.GetString(draft["apiKey"]).Trim();
            foreach (var secret in new[] { "apiKey", "sarvamApiKey", "elevenlabsApiKey" }) configData.Remove(secret);
            await File.WriteAllTextAsync(config, configData.ToJsonString(Models.Json.Options), cancellation);
            var arguments = search == null ? new[] { command } : new[] { command, "--voice-search=" + search };
            return await model.Engine.RunAsync(arguments, configPath: config, cancellation: cancellation,
                apiKey: enteredKey);
        }
        finally { if (File.Exists(config)) File.Delete(config); }
    }

    private async Task<(List<Voice> Voices, bool HasMore)> SearchGeminiVoicesAsync(string query, CancellationToken cancellation)
    {
        var events = await QueryGeminiCatalogAsync("list-voices", cancellation, query);
        var found = events.LastOrDefault(item => item.Data.TryGetProperty("voices", out _));
        if (found == null) throw new InvalidOperationException("No voice library response.");
        return (found.Data.GetProperty("voices").EnumerateArray()
            .Select(item => new Voice(item.GetProperty("id").GetString()!, item.GetProperty("name").GetString()!,
                item.GetProperty("language").GetString()!, "", Note: item.GetProperty("description").GetString()!))
            .ToList(), found.Data.GetProperty("hasMore").GetBoolean());
    }

    private static void DetachFromVisualParent(FrameworkElement? element)
    {
        if (element == null) return;
        if (element.Parent is Panel panel)
        {
            panel.Children.Remove(element);
        }
        else if (element.Parent is ContentControl cc)
        {
            cc.Content = null;
        }
        else if (element.Parent is Border b)
        {
            b.Child = null;
        }
    }

    internal static void AttachLanguageChoices(ComboBox field)
    {
        var menu = MenuAccessKeys.Create();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            foreach (var language in field.Items.OfType<OutputLanguage>())
            {
                var item = new ToggleMenuFlyoutItem
                {
                    Text = language.Title, Icon = MenuIcons.Create("Project Language"),
                    IsChecked = Equals(field.SelectedItem, language), IsEnabled = field.IsEnabled
                };
                item.Click += (_, _) =>
                {
                    if (field.IsEnabled && field.Items.Contains(language)) field.SelectedItem = language;
                };
                menu.Items.Add(item);
            }
        };
        field.ContextFlyout = menu;
    }

    private Action BuildOutputLanguages(StackPanel group)
    {
        string StoredLocalLanguage()
        {
            var legacy = draft["outputLanguages"] as JsonObject;
            var existing = ProviderRouting.ForCommand("analyze").Select(task => SettingsStore.GetString(legacy?[task], "auto"))
                .Distinct().ToArray();
            return SettingsStore.GetString(draft["defaultOutputLanguage"], existing.Length == 1 ? existing[0] : "auto");
        }
        bool updating = false;
        ComboBox BuildPicker(string title, string id, Action<string> apply)
        {
            var field = new ComboBox { DisplayMemberPath = "Title", Width = 280 };
            AutomationProperties.SetAutomationId(field, id);
            AutomationProperties.SetName(field, title);
            field.SelectionChanged += (_, _) =>
            {
                if (!updating && field.SelectedItem is OutputLanguage choice) apply(choice.Id);
            };
            AttachLanguageChoices(field);
            AddGeminiRow(group, title, field);
            return field;
        }
        var local = BuildPicker("Default Language for New Local Projects", "gemini-output-language", id =>
        {
            draft["defaultYouTubeOutputLanguage"] ??= JsonValue.Create(StoredLocalLanguage());
            draft["defaultOutputLanguage"] = id;
        });
        var youtube = BuildPicker("Default Language for New YouTube Projects", "youtube-output-language",
            id => draft["defaultYouTubeOutputLanguage"] = id);
        void Refresh()
        {
            updating = true;
            try
            {
                var localChoices = OutputLanguage.GenerationOptions(ProviderRouting.UsesOpenAIForOutputLanguage(draft));
                local.ItemsSource = localChoices;
                local.SelectedItem = localChoices.FirstOrDefault(language => language.Id == StoredLocalLanguage()) ?? localChoices[0];
                youtube.ItemsSource = OutputLanguage.Options;
                var youtubeLanguage = SettingsStore.GetString(draft["defaultYouTubeOutputLanguage"], StoredLocalLanguage());
                youtube.SelectedItem = OutputLanguage.Options.FirstOrDefault(language => language.Id == youtubeLanguage) ?? OutputLanguage.Options[0];
            }
            finally { updating = false; }
        }
        Refresh();
        return Refresh;
    }

    private void BuildGemini(StackPanel panel, bool vertexVerified = false, string vertexMessage = "")
    {
        updateGeminiFilesSettings = null;
        // These display-only controls belong to the newly constructed page.
        // Unloaded WinUI controls can no longer expose Parent for detachment.
        planPillBadge = new Border(); planDot = new FontIcon();
        planPillText = new TextBlock(); planDetailsSubtitle = new TextBlock();

        var titleRows = new StackPanel();
        titleRows.Children.Add(ScreenReaderHeading.Mark(new TextBlock { Text = "AI", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }));
        var titleCard = GeminiSettingsCard(titleRows);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(titleCard,"gemini-title-card");
        panel.Children.Add(titleCard);

        BuildOpenAI(panel);
        var topStack = AddGeminiGroup(panel,"Connect to Gemini");

        var keyRow = new Grid { ColumnSpacing = 8 };
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var key = new PasswordBox
        {
            Header = "Personal Gemini API key", PasswordRevealMode = PasswordRevealMode.Hidden,
            Password = SettingsStore.GetString(draft["apiKey"]),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(key,"gemini-api-key");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(key,"Personal Gemini API key");
        key.Header = null;
        Grid.SetColumn(key, 0);
        keyRow.Children.Add(key);

        var deleteKeyButton = new Button
        {
            Content = new FontIcon { Glyph = "\uE74D", FontSize = 14 },
            VerticalAlignment = VerticalAlignment.Bottom,
            MinWidth = 36,
            Padding = new Thickness(8, 6, 8, 6),
            IsEnabled = !string.IsNullOrWhiteSpace(key.Password),
            Visibility = !string.IsNullOrWhiteSpace(key.Password) ? Visibility.Visible : Visibility.Collapsed
        };
        ToolTipService.SetToolTip(deleteKeyButton, "Clear and delete API key from Windows Credential Manager");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(deleteKeyButton, "Delete Gemini API key");
        async Task RequestGeminiKeyDeletion()
        {
            if (string.IsNullOrWhiteSpace(key.Password)) return;
            var confirmDialog = new ContentDialog
            {
                Title = "Delete Gemini API Key?",
                Content = new TextBlock
                {
                    Text = "Are you sure you want to delete your Gemini API key from Windows Credential Manager? You will need to enter a new key to use AI features.",
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 480
                },
                PrimaryButtonText = "Delete API key",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };

            var confirmResult = await WindowedDialog.ShowAsync(confirmDialog, this, width: 500, height: 240);
            if (confirmResult != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(key.Password)) return;

            checkDebounceTimer?.Stop();
            key.Password = "";
            draft["apiKey"] = "";
            draft.Remove("apiKeyValid");
            draft["apiPlan"] = "none";
            if (!ApplyPreferences()) return;
            model.ClearAiIssue();
            availableModels.Clear();
            ApplyGeminiModelChoices();
            UpdatePlanDisplay(null, "", 0);
            deleteKeyButton.IsEnabled = false;
            deleteKeyButton.Visibility = Visibility.Collapsed;
            checkingApiKey = false;
            ConnectivityChanged(null, EventArgs.Empty);
            status.Text = "Gemini API key deleted from Windows Credential Manager.";
        }
        deleteKeyButton.Click += async (_, _) => await RequestGeminiKeyDeletion();
        var copy = ApiKeyCopyButton(key, "Gemini");
        MenuFlyout KeyMenu()
        {
            var menu = MenuAccessKeys.Create();
            var copyItem = new MenuFlyoutItem { Text = "Copy Gemini API Key", Icon = new SymbolIcon(Symbol.Copy) };
            copyItem.Click += (_, _) => CopyApiKey(key, "Gemini", copy);
            var deleteKeyItem = new MenuFlyoutItem { Text = "Delete Gemini API Key…", Icon = new SymbolIcon(Symbol.Delete) };
            deleteKeyItem.Click += async (_, _) => await RequestGeminiKeyDeletion();
            menu.Items.Add(copyItem);
            menu.Items.Add(deleteKeyItem);
            menu.Opening += (_, _) => { copyItem.IsEnabled = copy.IsEnabled; deleteKeyItem.IsEnabled = deleteKeyButton.IsEnabled; };
            return menu;
        }
        copy.ContextFlyout = KeyMenu();
        deleteKeyButton.ContextFlyout = KeyMenu();
        apiKeyStatusText = new TextBlock();
        apiStatusIcon = ApiKeyStatusIcon(apiKeyStatusText,"gemini-key-status");
        Grid.SetColumn(apiStatusIcon,1); keyRow.Children.Add(apiStatusIcon);
        Grid.SetColumn(copy, 2); keyRow.Children.Add(copy);
        Grid.SetColumn(deleteKeyButton, 3);
        keyRow.Children.Add(deleteKeyButton);

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(deleteKeyButton,"gemini-key-delete-icon");
        AddGeminiRow(topStack,"API key",keyRow,true);
        var openKeysLink = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new FontIcon { Glyph = "\uE8A7", FontSize = 12 },
                    new TextBlock { Text = "Open API Keys in Google AI Studio" }
                }
            },
            Padding = new Thickness(12, 6, 12, 6)
        };
        openKeysLink.Click += async (_,_) => await Windows.System.Launcher.LaunchUriAsync(new Uri("https://aistudio.google.com/api-keys"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(openKeysLink,"Open API Keys in Google AI Studio");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(openKeysLink,"gemini-key-dashboard");
        topStack.Children.Add(openKeysLink);

        checkPlanButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new FontIcon { Glyph = "\uE72C", FontSize = 13 },
                    new TextBlock { Text = "Check API Key & Reload Models" }
                }
            },
            Padding = new Thickness(12, 6, 12, 6),
            IsEnabled = true
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(checkPlanButton,"Check API Key & Reload Models");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(checkPlanButton,"gemini-key-check");
        checkPlanButton.Click += async (_, _) => await CheckApiKeyAndPlanAsync();
        topStack.Children.Add(checkPlanButton);

        SpeechActionsRow(topStack,"gemini-key-actions",checkPlanButton,openKeysLink);
        topStack.Children.Insert(1,GeminiRowDivider());
        IconButtonContent.SetDestructive(deleteKeyButton,true);

        AddGeminiFilesSettings(panel);

        var accountPlanGroup = new StackPanel();
        var planCardStack = AddGeminiGroup(accountPlanGroup,"Account Plan");
        accountPlanGroup.Visibility = string.IsNullOrWhiteSpace(key.Password) ? Visibility.Collapsed : Visibility.Visible;
        panel.Children.Add(accountPlanGroup);

        planPillBadge.CornerRadius = new CornerRadius(14);
        planPillBadge.Padding = new Thickness(12, 4, 12, 4);
        var pillStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        planDot.FontSize = 9;
        planDot.VerticalAlignment = VerticalAlignment.Center;
        planPillText.FontSize = 12;
        planPillText.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        planPillText.VerticalAlignment = VerticalAlignment.Center;
        pillStack.Children.Add(planDot);
        pillStack.Children.Add(planPillText);
        planPillBadge.Child = pillStack;
        AddGeminiRow(planCardStack,"Plan Tier",planPillBadge);
        planDetailsSubtitle.FontSize = 12;
        planDetailsSubtitle.Opacity = 0.75;
        planDetailsSubtitle.TextWrapping = TextWrapping.Wrap;
        planCardStack.Children.Add(GeminiRowDivider());
        planCardStack.Children.Add(planDetailsSubtitle);

        // Debounce timer for automatic checking when key is entered / pasted
        checkDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        checkDebounceTimer.Tick += async (_, _) =>
        {
            checkDebounceTimer.Stop();
            await CheckApiKeyAndPlanAsync();
        };

        key.PasswordChanged += (_, _) =>
        {
            draft["apiKey"] = key.Password;
            UpdateDeveloperPromptsVisibility();
            var hasKey = !string.IsNullOrWhiteSpace(key.Password);
            accountPlanGroup.Visibility = hasKey ? Visibility.Visible : Visibility.Collapsed;
            DeveloperKeyVerification.Invalidate();
            updateGeminiFilesSettings?.Invoke();
            apiKeyCheckRevision++; // Ignore results for the previously entered key.
            checkingApiKey = false;
            draft.Remove("apiKeyValid");
            draft["apiPlan"] = "auto";
            availableModels.Clear();
            ApplyGeminiModelChoices();
            UpdatePlanDisplay(null, "", 0);
            ConnectivityChanged(null, EventArgs.Empty);
            deleteKeyButton.IsEnabled = hasKey;
            deleteKeyButton.Visibility = hasKey ? Visibility.Visible : Visibility.Collapsed;

            if (!hasKey)
            {
                status.Text = "No API key entered. Enter a Gemini API key, then choose Check API Key & Plan.";
                checkDebounceTimer.Stop();
                draft.Remove("apiKeyValid");
                draft["apiPlan"] = "none";
                availableModels.Clear();
                ApplyGeminiModelChoices();
                UpdatePlanDisplay(null, "", 0);
            }
            else
            {
                status.Text = "API key not checked. Choose Check API Key & Plan to verify the entered key.";
                checkDebounceTimer.Stop();
                checkDebounceTimer.Start();
            }
        };

        modelSelectors.Clear();
        modelSelectorRows.Clear();
        foreach (var group in VertexPolicy.Value.ProjectModelGroups.Where(group => !group.SignInOnly))
        {
            var projectRows = AddGeminiGroup(panel, "Gemini · " + group.Title, group.Title);
            foreach (var row in group.Rows)
                AddModelSelector(projectRows, row);
        }

        // Advanced group
        var advanced = new StackPanel { Spacing = 0 };
        var version = new TextBlock
        {
            Text = SettingsStore.GetString(draft["apiVersion"], "v1beta"),
            TextWrapping = TextWrapping.Wrap
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(version,"gemini-api-version");
        AddSettingsRow(advanced, "API version", version, stackBelow: 320);
        var processing = new ComboBox
        {
            MinWidth = 0,
            ItemsSource = new[] { "Agentic", "Static" },
            SelectedIndex = SettingsStore.GetString(draft["videoProcessing"], "agentic") == "static" ? 1 : 0
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(processing, "Video processing");
        processing.SelectionChanged += (_, _) =>
        {
            if (processing.SelectedIndex >= 0) draft["videoProcessing"] = processing.SelectedIndex == 0 ? "agentic" : "static";
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(processing,"gemini-video-processing");
        advanced.Children.Add(GeminiRowDivider());
        AddSettingsRow(advanced, "Video processing", processing, stackBelow: 320);
        void RefreshGeminiControls() => processing.IsEnabled = CanSelectProvider("gemini-developer");
        updateOpenAIKeyControls += RefreshGeminiControls;
        RefreshGeminiControls();
        var processingMenu = MenuAccessKeys.Create();
        foreach (var option in new[] { "Agentic", "Static" })
        {
            var item = new ToggleMenuFlyoutItem { Text = option, Icon = MenuIcons.Create("AI Processing") };
            item.Click += (_, _) => { if (processing.IsEnabled && CanSelectProvider("gemini-developer")) processing.SelectedItem = option; };
            processingMenu.Opening += (_, _) => {
                item.IsEnabled = processing.IsEnabled;
                item.IsChecked = Equals(processing.SelectedItem, option);
            };
            processingMenu.Items.Add(item);
        }
        processing.ContextFlyout = processingMenu;
        const string latestTitle = "Use latest available models";
        var latest = new Button { HorizontalAlignment = HorizontalAlignment.Center };
        IconButtonContent.Set(latest, latestTitle, Symbol.Refresh);
        AutomationProperties.SetName(latest, latestTitle);
        AutomationProperties.SetAutomationId(latest, "gemini-use-latest");
        var latestMenu = MenuAccessKeys.Create();
        var latestItem = new MenuFlyoutItem { Text = latestTitle, Icon = new SymbolIcon(Symbol.Refresh) };
        latestMenu.Opening += (_, _) => latestItem.IsEnabled = latest.IsEnabled;
        latestItem.Click += (_, _) => { if (latest.IsEnabled) SelectLatestModels(); };
        latestMenu.Items.Add(latestItem);
        latest.ContextFlyout = latestMenu;
        latestModelsButton = latest;
        latest.IsEnabled = false;
        latest.Click += (_, _) => SelectLatestModels();
        latest.Padding = new Thickness(12,6,12,6);
        advanced.Children.Add(GeminiRowDivider()); advanced.Children.Add(latest);
        var advancedRows = new StackPanel();
        advancedRows.Children.Add(new Expander
        {
            Header = "Advanced",
            Content = advanced,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        });
        var advancedCard = GeminiSettingsCard(advancedRows);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(advancedCard,"gemini-section-advanced");
        panel.Children.Add(advancedCard);

        // Initialize the disabled model rows and paired menus even when a saved
        // key has not finished its launch check or there is no key.
        ApplyGeminiModelChoices();
        var initialHasKey = !string.IsNullOrWhiteSpace(key.Password);
        if (initialHasKey)
        {
            var isInvalid = !SettingsStore.GetBool(draft["apiKeyValid"], true) || SettingsStore.GetString(draft["apiPlan"]) == "invalid";
            if (isInvalid)
            {
                UpdatePlanDisplay(false, "invalid", 0, "The API key is invalid or was rejected by Google.");
            }
            else
            {
                var savedPlan = SettingsStore.GetString(draft["apiPlan"], "free").ToLowerInvariant();
                UpdatePlanDisplay(draft["apiKeyValid"] == null ? null : true, savedPlan, availableModels.Count);
            }
            ApplyLaunchGeminiCatalog(false);
        }
        else
        {
            UpdatePlanDisplay(null, "", 0);
        }
    }

    private void RebuildAiPage(StackPanel panel, bool vertexVerified = false, string vertexMessage = "")
    {
        if (!ApplyPreferences()) return;
        checkDebounceTimer?.Stop();
        apiKeyCheckRevision++;
        status.Text = "";
        modelSelectors.Clear();
        modelSelectorRows.Clear();
        panel.Children.Clear();
        panel.Children.Add(new ConnectivityNotice());
        BuildGemini(panel, vertexVerified, vertexMessage);
        panel.DispatcherQueue.TryEnqueue(() => sectionHost.ChangeView(null, 0, null, true));
    }

    private static void AddChoiceMenu(ComboBox selector)
    {
        var menu = MenuAccessKeys.Create();
        menu.Opening += (_, _) => {
            menu.Items.Clear();
            foreach (var choice in selector.Items.OfType<string>()) {
                var item = new ToggleMenuFlyoutItem { Text = choice, IsChecked = Equals(selector.SelectedItem, choice), Icon = new FontIcon { Glyph = "\uE713" } };
                item.Click += (_, _) => selector.SelectedItem = choice;
                menu.Items.Add(item);
            }
            MenuAccessKeys.Assign(menu.Items);
        };
        selector.ContextFlyout = menu;
    }

    private Func<string?, Task<string[]>>? cloudChoicesForSmokeTest;

    private Func<string, Task<string[]>>? projectApiCheckForSmokeTest;

    private sealed record VertexModelGroup(string Title, string Capability, string Pattern);
    private sealed record VertexModelRow(string Id, string Stage, string Label, string? Fallback, bool SignInOnly);
    private sealed record VertexProjectGroup(string Title, bool SignInOnly, VertexModelRow[] Rows);
    private sealed record VertexModelPolicy(string[] ExpressModels, Dictionary<string, string> Stages,
        VertexModelGroup[] Groups, Dictionary<string, string[]> Preferred, VertexProjectGroup[] ProjectModelGroups);
    private static readonly Lazy<VertexModelPolicy> VertexPolicy = new(() => {
        using var defaults = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "engine", "ai-defaults.json")));
        return defaults.RootElement.GetProperty("vertexModelPolicy").Deserialize<VertexModelPolicy>(
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    });

    private void UpdatePlanDisplay(bool? valid, string plan, int modelCount, string errorMsg = "", bool checking = false)
    {
        var isPaid = plan.Equals("paid", StringComparison.OrdinalIgnoreCase);

        if (valid == true)
        {
            var planName = isPaid ? "Paid Plan" : "Free Plan";
            apiKeyStatusText.Text = $"API key verified. {planName}. " + (modelCount > 0 ? $"{modelCount} models available." : "Models loaded.");

            // Account Plan pill:
            var pillColor = isPaid ? Color.FromArgb(255, 0, 120, 212) : Color.FromArgb(255, 16, 124, 65);
            planPillBadge.Background = new SolidColorBrush(Color.FromArgb(35, pillColor.R, pillColor.G, pillColor.B));
            planPillBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(120, pillColor.R, pillColor.G, pillColor.B));
            planPillBadge.BorderThickness = new Thickness(1);
            planDot.Glyph = "\uE915"; // small solid circle
            planDot.Foreground = new SolidColorBrush(pillColor);
            planPillText.Text = planName;
            planPillText.Foreground = new SolidColorBrush(pillColor);

            planDetailsSubtitle.Text = isPaid
                ? "Paid plan: higher limits and enterprise data privacy."
                : "Free plan: standard limits and quota.";
        }
        else if (valid == false)
        {
            apiKeyStatusText.Text = "API key rejected. " + (errorMsg.Length > 0 ? errorMsg : "Google rejected this key.");

            // Account Plan pill:
            planPillBadge.Background = new SolidColorBrush(Color.FromArgb(30, 230, 80, 40));
            planPillBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(80, 230, 80, 40));
            planPillBadge.BorderThickness = new Thickness(1);
            planDot.Glyph = "\uE915";
            planDot.Foreground = new SolidColorBrush(Color.FromArgb(255, 230, 80, 40));
            planPillText.Text = "Invalid key";
            planPillText.Foreground = new SolidColorBrush(Color.FromArgb(255, 230, 80, 40));
            planDetailsSubtitle.Text = "Enter a valid API key to enable AI features.";
        }
        else
        {
            // Empty / checking
            var hasKey = !string.IsNullOrWhiteSpace(SettingsStore.GetString(draft["apiKey"]));
            apiKeyStatusText.Text = !hasKey ? "No API key entered" : checking ? "Checking API key…" : errorMsg.Length > 0 ? "API key check incomplete. " + errorMsg : "API key saved — unverified";

            planPillBadge.Background = new SolidColorBrush(Color.FromArgb(30, 128, 128, 128));
            planPillBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(80, 128, 128, 128));
            planPillBadge.BorderThickness = new Thickness(1);
            planDot.Glyph = "\uE915";
            planDot.Foreground = new SolidColorBrush(Color.FromArgb(255, 160, 160, 160));
            planPillText.Text = !hasKey ? "No API key" : checking ? "Checking…" : errorMsg.Length > 0 ? "Check incomplete" : "Not Checked";
            planPillText.Foreground = new SolidColorBrush(Color.FromArgb(255, 180, 180, 180));
            planDetailsSubtitle.Text = !hasKey ? "Enter a Gemini API key to detect your plan." : "Check the entered API key before showing account information.";
        }
    }

    internal void ApplyLaunchGeminiCatalog(bool invalid)
    {
        if (closed || checkingApiKey || checkPlanButton == null) return;
        var key = SettingsStore.GetString(draft["apiKey"]).Trim();
        if (key != model.Settings.Get("apiKey").Trim()) return;
        if (invalid)
        {
            verifiedDeveloperCatalogRevision = null;
            availableModels.Clear();
            draft["apiKeyValid"] = false;
            draft["apiPlan"] = "invalid";
            UpdatePlanDisplay(false, "invalid", 0, "The Gemini API key was rejected.");
        }
        else if (DeveloperKeyVerification.Accepts(key) && DeveloperKeyVerification.Catalog is { } catalog)
        {
            ReadGeminiCatalog(catalog);
            UpdatePlanDisplay(true, detectedPlan, availableModels.Count);
        }
        else return;
        ApplyGeminiModelChoices();
        updateOpenAIKeyControls?.Invoke();
        updateGeminiFilesSettings?.Invoke();
    }

    private void ReadGeminiCatalog(EngineEvent found)
    {
        availableModels.Clear();
        var hasPro = false;
        if (found.Data.TryGetProperty("models", out var modelsElem) && modelsElem.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in modelsElem.EnumerateArray())
            {
                var id = item.GetProperty("name").GetString();
                if (!string.IsNullOrWhiteSpace(id))
                {
                    var capability = item.TryGetProperty("capability", out var kind) ? kind.GetString() : null;
                    availableModels.Add(new GeminiModelOption(id, Models.AIModelDisplay.Name(id), capability));
                    if (id.Contains("pro", StringComparison.OrdinalIgnoreCase)) hasPro = true;
                }
            }
        }

        if (found.Data.TryGetProperty("detectedPlan", out var dpElem))
            detectedPlan = dpElem.GetString() ?? (hasPro ? "paid" : "free");
        else if (found.Data.TryGetProperty("plan", out var pElem))
            detectedPlan = pElem.GetString() ?? (hasPro ? "paid" : "free");
        else
            detectedPlan = hasPro ? "paid" : "free";

        verifiedDeveloperCatalogRevision = apiKeyCheckRevision;
        draft["apiKeyValid"] = true;
        draft["apiPlan"] = detectedPlan;
    }

    private async Task CheckApiKeyAndPlanAsync()
    {
        if (closed) return;
        checkDebounceTimer?.Stop();
        var keyRevision = DeveloperKeyVerification.Invalidate();
        updateOpenAIKeyControls?.Invoke();
        var revision = ++apiKeyCheckRevision;
        ApplyGeminiModelChoices();
        var enteredKey = SettingsStore.GetString(draft["apiKey"]).Trim();
        if (string.IsNullOrWhiteSpace(enteredKey))
        {
            status.Text = "No API key entered. Enter a Gemini API key, then choose Check API Key & Plan.";
            draft.Remove("apiKeyValid");
            draft["apiPlan"] = "none";
            UpdatePlanDisplay(null, "", 0);
            ConnectivityChanged(null, EventArgs.Empty);
            return;
        }
        if (developerCheckForSmokeTest == null && !ConnectivityService.Shared.Available(OnlineService.Gemini))
        {
            var reason = "The key could not be checked because Gemini is unavailable. Reconnect and try again. Previous verification and models have been kept.";
            status.Text = reason;
            UpdatePlanDisplay(null, "", 0, reason);
            return;
        }

        try
        {
            checkingApiKey = true;
            if (checkPlanButton != null) checkPlanButton.IsEnabled = false;
            UpdatePlanDisplay(null, "", 0, checking: true);
            status.Text = "Checking Gemini API key and verifying plan with Google…";

            var events = developerCheckForSmokeTest != null ? await developerCheckForSmokeTest() : await QueryGeminiCatalogAsync("check-api-key", lifetime.Token);
            if (closed || keyRevision != DeveloperKeyVerification.Revision || revision != apiKeyCheckRevision || enteredKey != SettingsStore.GetString(draft["apiKey"]).Trim()) return;
            var found = events.LastOrDefault(item => item.Data.TryGetProperty("models", out _) || item.Data.TryGetProperty("keyValid", out _));
            if (found == null) throw new InvalidDataException("Gemini returned no response for this key.");

            if (found.Data.TryGetProperty("keyValid", out var kvElem) && kvElem.GetBoolean() == false)
            {
                var errMsg = found.Data.TryGetProperty("error", out var eElem) ? eElem.GetString() ?? "" : "";
                if (string.IsNullOrEmpty(errMsg)) errMsg = "The API key is invalid or was rejected by Google.";
                draft["apiKeyValid"] = false;
                draft["apiPlan"] = "invalid";
                availableModels.Clear();
                ApplyGeminiModelChoices();
                UpdatePlanDisplay(false, "invalid", 0, errMsg);
                status.Text = "The entered Gemini API key is invalid. Google rejected it. Replace it with a valid key from Google AI Studio.";
                return;
            }

            if (!DeveloperKeyVerification.HasVerifiedCatalog(found))
                throw new InvalidDataException("Google did not return a verified model catalog.");
            ReadGeminiCatalog(found);
            DeveloperKeyVerification.Accept(enteredKey, keyRevision, found);
            model.ClearAiIssue();

            // Automatically select values based on the detected plan without requiring user to choose them
            if (found.Data.TryGetProperty("selectedModels", out var smElem) && smElem.ValueKind == JsonValueKind.Object)
            {
                var draftModels = draft["models"] as JsonObject ?? new JsonObject();
                foreach (var prop in smElem.EnumerateObject())
                {
                    draftModels[prop.Name] = prop.Value.GetString();
                }
                draft["models"] = draftModels;
            }
            if (found.Data.TryGetProperty("selectedVideoProcessing", out var vpElem))
            {
                draft["videoProcessing"] = vpElem.GetString();
            }

            ApplyGeminiModelChoices();

            var isPaid = detectedPlan.Equals("paid", StringComparison.OrdinalIgnoreCase);
            var planLabel = isPaid ? "Paid Plan" : "Free Plan";

            UpdatePlanDisplay(true, detectedPlan, availableModels.Count);
            status.Text = $"Gemini API key verified. Plan: {planLabel}. {availableModels.Count} models available.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (closed || keyRevision != DeveloperKeyVerification.Revision || revision != apiKeyCheckRevision || enteredKey != SettingsStore.GetString(draft["apiKey"]).Trim()) return;
            model.Engine.Log(ex.ToString());
            var detail = ex.ToString();
            var invalid = detail.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase)
                || detail.Contains("API key not valid", StringComparison.OrdinalIgnoreCase)
                || detail.Contains("invalid API key", StringComparison.OrdinalIgnoreCase);
            if (invalid)
            {
                draft["apiKeyValid"] = false; draft["apiPlan"] = "invalid";
                availableModels.Clear(); ApplyGeminiModelChoices();
                UpdatePlanDisplay(false, "invalid", 0, "The API key is invalid or was rejected by Google.");
            }
            if (invalid)
                status.Text = "The entered Gemini API key is invalid. Google rejected it. Replace it with a valid key from Google AI Studio.";
            else
            {
                var reason = detail.Contains("429") || detail.Contains("quota", StringComparison.OrdinalIgnoreCase)
                    ? "Gemini could not complete the key check because of a usage limit. Try again after the limit resets."
                    : detail.Contains("403") || detail.Contains("permission", StringComparison.OrdinalIgnoreCase)
                    ? "Gemini refused access. Check the key's project permissions and restrictions in Google AI Studio."
                    : "The API key check could not finish. Check your connection or try again when Gemini is available.";
                status.Text = reason + " This check did not determine whether the key is valid. Previous verification and models have been kept.";
                UpdatePlanDisplay(null, "", 0, status.Text);
            }
        }
        finally
        {
            if (revision == apiKeyCheckRevision)
            {
                checkingApiKey = false;
                updateGeminiFilesSettings?.Invoke();
                ConnectivityChanged(null, EventArgs.Empty);
            }
        }
    }

    private static Border GeminiRowDivider() => (Border)Microsoft.UI.Xaml.Markup.XamlReader.Load("<Border xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Height=\"1\" Background=\"{ThemeResource DividerStrokeColorDefaultBrush}\" Margin=\"0,6,0,6\"/>");

    private static Border GeminiSettingsCard(StackPanel rows)
    {
        var card = SpeechSettingsCard(rows);
        card.Padding = new Thickness(12,10,12,10); card.Margin = new Thickness(0);
        return card;
    }
    private static Grid AddGeminiRow(StackPanel rows, string label, FrameworkElement control, bool stretch = false)
    {
        if (rows.Children.Count > 0) rows.Children.Add(GeminiRowDivider());
        return AddSettingsRow(rows,label,control,stretch);
    }
    private static StackPanel AddGeminiGroup(StackPanel panel, string title, string? stableID = null)
    {
        var heading = ScreenReaderHeading.Mark(new TextBlock { Text = Models.ProviderDisplay.Marked(title), TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0,12,0,4) });
        AutomationProperties.SetName(heading, title);
        panel.Children.Add(heading);
        var rows = new StackPanel { Spacing = 0 };
        var card = GeminiSettingsCard(rows);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(card,"gemini-section-"+(stableID ?? title).Replace(" ","-").ToLowerInvariant());
        panel.Children.Add(card);
        return rows;
    }

    // Do not offer a rolling alias as a model. Historical IDs are still displayed by AIModelDisplay.
    private static bool IsRollingAlias(string id) =>
        id.Split('/').Last().Split('-').Contains("latest", StringComparer.OrdinalIgnoreCase);

    private bool SupportsModelStage(string stage, string id)
    {
        if (IsRollingAlias(id)) return false;
        var policy = VertexPolicy.Value;
        var capability = policy.Stages.GetValueOrDefault(stage, "multimodal");
        return policy.Preferred[capability].Contains(id)
            || availableModels.Any(option => option.Id == id && option.Capability == capability);
    }

    private static readonly string[] DeveloperGroupTitles =
        { "Flash", "Flash-Lite", "Pro", "Gemini 4", "Omni", "Speech and transcription", "Other models" };

    private static string DeveloperModelGroup(string id)
    {
        if (Regex.IsMatch(id, @"^(?:models/)?gemini-4(?:[.-]|$)")) return "Gemini 4";
        if (id.Contains("tts") || id.Contains("transcribe")) return "Speech and transcription";
        if (id.Contains("flash-lite")) return "Flash-Lite";
        if (id.Contains("pro")) return "Pro";
        if (id.Contains("omni")) return "Omni";
        return id.Contains("flash") ? "Flash" : "Other models";
    }

    private static void AddModelGroupHeading(ComboBox selector, MenuFlyout menu, string title)
    {
        selector.Items.Add(new ComboBoxItem { Content = ScreenReaderHeading.Mark(new TextBlock { Text = title }), IsEnabled = false });
        // Menu heading: a category label has no action.
        menu.Items.Add(new MenuFlyoutItem { Text = title, IsEnabled = false });
    }

    private void ApplyGeminiModelChoices()
    {
        if (latestModelsButton != null) latestModelsButton.IsEnabled = CanChooseDeveloperModels && availableModels.Any(option => !IsRollingAlias(option.Id));
        foreach (var (row, selector) in modelSelectorRows)
        {
            var current = SettingsStore.GetString(draft["models"]?[row.Id]);
            var inherited = SettingsStore.GetString(draft["models"]?[row.Fallback ?? row.Stage]);
            var choices = availableModels.Where(option => SupportsModelStage(row.Stage, option.Id)).ToList();
            selector.IsEnabled = CanChooseDeveloperModels && choices.Count > 0;
            selector.Items.Clear();
            var groups = choices.ToLookup(option => DeveloperModelGroup(option.Id));
            var menu = MenuAccessKeys.Create();
            foreach (var title in DeveloperGroupTitles.Where(groups.Contains)) {
                AddModelGroupHeading(selector, menu, title);
                foreach (var option in groups[title].OrderBy(m => m.Label, StringComparer.CurrentCultureIgnoreCase)) {
                    selector.Items.Add(option);
                    var entry = new ToggleMenuFlyoutItem { Text = option.Label, Icon = new FontIcon { Glyph = "\uE945" } };
                    entry.IsEnabled = selector.IsEnabled;
                    entry.Click += (_, _) => { if (selector.IsEnabled && CanChooseDeveloperModels) selector.SelectedItem = option; };
                    menu.Opening += (_, _) => entry.IsChecked = Equals(selector.SelectedItem, option);
                    menu.Items.Add(entry);
                }
            }
            selector.ContextFlyout = menu;
            var expected = current.Length > 0 ? current : inherited;
            selector.SelectedItem = choices.FirstOrDefault(option => option.Id == expected);
            selector.PlaceholderText = IsRollingAlias(expected) ? "Choose a model"
                : !CanChooseDeveloperModels && expected.Length > 0 ? Models.AIModelDisplay.Name(expected)
                : choices.Count == 0 ? "No suitable models available"
                : expected.Length == 0 ? "Choose a model" : "Replace " + Models.AIModelDisplay.Name(expected);
        }
    }

    private void AddModelSelector(StackPanel panel, VertexModelRow row)
    {
        var selector = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0, IsEnabled = false };
        AutomationProperties.SetAutomationId(selector, "gemini-model-" + row.Id);
        AutomationProperties.SetName(selector, row.Label);
        modelSelectors.Add(row.Id, selector);
        modelSelectorRows.Add((row, selector));
        selector.SelectionChanged += (_, _) =>
        {
            if (selector.IsEnabled && CanChooseDeveloperModels && selector.SelectedItem is GeminiModelOption chosen && chosen.Id.Length > 0 && SupportsModelStage(row.Stage, chosen.Id))
                draft["models"]!.AsObject()[row.Id] = chosen.Id;
        };
        AddGeminiRow(panel, row.Label, selector, true);
    }

    private Task RefreshGeminiModelsAsync() => CheckApiKeyAndPlanAsync();

    private void SelectLatestModels()
    {
        if (!CanChooseDeveloperModels || availableModels.Count == 0) return;
        static (int Major, int Minor, int Patch) Rank(string id)
        {
            var version = Regex.Match(id, @"gemini-(\d+)(?:\.(\d+))?(?:\.(\d+))?");
            int Parse(Group group) => int.TryParse(group.Value, out var number) ? number : 0;
            return (Parse(version.Groups[1]), Parse(version.Groups[2]), Parse(version.Groups[3]));
        }
        foreach (var (row, selector) in modelSelectorRows)
        {
            var options = selector.Items.OfType<GeminiModelOption>().Where(item => availableModels.Any(available => available.Id == item.Id)).ToList();
            if (options is not { Count: > 0 }) continue;
            var latest = options.OrderByDescending(option => Rank(option.Id)).ThenBy(option => option.Id, StringComparer.Ordinal).First();
            selector.SelectedItem = latest;
            draft["models"]!.AsObject()[row.Id] = latest.Id;
        }
        status.Text = "Selected the newest available version in each model category. Review choices before saving.";
    }

#if DEBUG
    internal async Task VerifyGeminiModelFilteringAsync(Action<bool>? assertEditor = null)
    {
        var originalModels = draft["models"]!.DeepClone();
        var originalCatalog = availableModels.ToList();
        var originalStatus = status.Text;
        var originalDraft = draft.DeepClone().AsObject();
        var originalVerified = verifiedDeveloperCatalogRevision;
        var readKey = model.Settings.ReadDeveloperKey;
        var originalKey = readKey() ?? "";
        var originalKeyVerified = DeveloperKeyVerification.Accepts(originalKey);
        try
        {
            var key = await LoadedGeminiKeyForSmokeTestAsync();
            model.Settings.ReadDeveloperKey = () => SettingsStore.GetString(draft["apiKey"]);
            async Task EnterKeyAsync(string value) {
                key.Password = value;
                for (var attempt = 0; attempt < 100 && SettingsStore.GetString(draft["apiKey"]) != value; attempt++)
                    await Task.Delay(10);
                if (SettingsStore.GetString(draft["apiKey"]) != value)
                    throw new InvalidOperationException($"The Gemini key field did not update the draft (loaded={key.IsLoaded}, clearing={value.Length == 0}, control updated={key.Password == value}).");
                checkDebounceTimer?.Stop();
            }
            void CheckControls(bool allow) {
                if (model.CanUseTextAI != allow || model.CanUseAI != allow || model.AiProcessingBlocked == allow)
                    throw new InvalidOperationException("Developer editor readiness differs from expected verification: " + allow);
                assertEditor?.Invoke(allow);
                if (modelSelectorRows.Count == 0 || CanChooseDeveloperModels != allow)
                    throw new InvalidOperationException($"Developer picker policy: expected {allow}, verified revision {verifiedDeveloperCatalogRevision}, current {apiKeyCheckRevision}, models {availableModels.Count}, status {status.Text}");
                foreach (var (row, selector) in modelSelectorRows) {
                    var entries = (selector.ContextFlyout as MenuFlyout)?.Items.OfType<ToggleMenuFlyoutItem>().ToList();
                    bool expected = allow && entries?.Count > 0;
                    if (selector.IsEnabled != expected || entries?.Any(item => item.IsEnabled != expected) == true)
                        throw new InvalidOperationException("Developer model availability differs for " + row.Id);
                }
                if (latestModelsButton?.IsEnabled != allow) throw new InvalidOperationException("Latest models ignored key verification.");
            }
            await EnterKeyAsync("");
            await CheckApiKeyAndPlanAsync();
            CheckControls(false);
            await EnterKeyAsync("settings-test-first");
            var pending = new TaskCompletionSource<List<EngineEvent>>();
            developerCheckForSmokeTest = () => pending.Task;
            var oldCheck = CheckApiKeyAndPlanAsync();
            CheckControls(false);
            await EnterKeyAsync("settings-test-second");
            var ids = new[] { "gemini-3.8-flash", "gemini-transcribe-1", "gemini-3.8-flash-lite-tts", "gemini-image", "gemini-embedding", "gemini-live", "gemini-computer-use", "gemini-robotics", "gemini-research" };
            var success = new List<EngineEvent> { new("Verified", null, JsonSerializer.SerializeToElement(new {
                keyValid = true, models = ids.Select(id => new { name = id, displayName = id }) })) };
            pending.SetResult(success);
            await oldCheck;
            CheckControls(false);
            developerCheckForSmokeTest = () => Task.FromResult(new List<EngineEvent> {
                new("Rejected", null, JsonSerializer.SerializeToElement(new { keyValid = false, error = "Invalid key" })) });
            await CheckApiKeyAndPlanAsync();
            CheckControls(false);
            developerCheckForSmokeTest = () => Task.FromResult(new List<EngineEvent> {
                new("Incomplete", null, JsonSerializer.SerializeToElement(new { models = ids.Select(id => new { name = id }) })) });
            await CheckApiKeyAndPlanAsync();
            CheckControls(false);
            developerCheckForSmokeTest = () => Task.FromResult(success);
            await CheckApiKeyAndPlanAsync();
            CheckControls(true);
            draft["models"]!["transcript"] = "gemini-3.8-flash";
            draft["models"]!["summary"] = "gemini-image";
            ApplyGeminiModelChoices();
            ApplyGeminiModelChoices(); // Repeated refresh must preserve filtering and valid selections.
            foreach (var (stage, selector) in modelSelectors)
            {
                var capabilityStage = modelSelectorRows.Single(row => row.Selector == selector).Row.Stage;
                var expected = capabilityStage == "transcript" ? "gemini-transcribe-1" :
                    capabilityStage == "tts_audio" ? "gemini-3.8-flash-lite-tts" : "gemini-3.8-flash";
                var choices = selector.Items.OfType<GeminiModelOption>().ToList();
                if (choices.Count != 1 || choices[0].Id != expected)
                    throw new InvalidOperationException("Unsuitable Gemini model offered for " + stage);
                if (stage is "transcript" or "summary" &&
                    (selector.SelectedItem != null || !selector.PlaceholderText.StartsWith("Replace ")))
                    throw new InvalidOperationException("Reload must preserve an unavailable saved choice for " + stage);
            }
            SelectLatestModels();
            if (SettingsStore.GetString(draft["models"]?["transcript"]) != "gemini-transcribe-1")
                throw new InvalidOperationException("Latest model selection bypassed transcription filtering.");
            foreach (var id in new[] { "gemini-4-neon", "gemini-4-carbon" })
                availableModels.Add(new GeminiModelOption(id, Models.AIModelDisplay.Name(id)));
            ApplyGeminiModelChoices();
            var summary = modelSelectors["summary"];
            var groupItems = summary.Items.Cast<object>().SkipWhile(item =>
                item is not ComboBoxItem { Content: TextBlock { Text: "Gemini 4" } }).Skip(1).TakeWhile(item => item is GeminiModelOption)
                .Cast<GeminiModelOption>().Select(option => option.Id);
            if (!groupItems.SequenceEqual(new[] { "gemini-4-carbon", "gemini-4-neon" }) ||
                modelSelectors["transcript"].Items.OfType<GeminiModelOption>().Any(option => option.Id.StartsWith("gemini-4-")) ||
                summary.ContextFlyout is not MenuFlyout groupedMenu || !groupedMenu.Items.OfType<MenuFlyoutItem>().Any(item => item.Text == "Gemini 4"))
                throw new InvalidOperationException("Developer Gemini 4 grouping or task filtering differs.");
            var youtubeSummary = modelSelectors["youtube_summary"];
            youtubeSummary.SelectedItem = youtubeSummary.Items.OfType<GeminiModelOption>().Single(option => option.Id == "gemini-4-neon");
            if (SettingsStore.GetString(draft["models"]?["youtube_summary"]) != "gemini-4-neon" ||
                SettingsStore.GetString(draft["models"]?["summary"]) == "gemini-4-neon" ||
                modelSelectors.Keys.Any(key => key.StartsWith("cloud_", StringComparison.Ordinal)))
                throw new InvalidOperationException("Developer API needs independent Local and YouTube models.");
            SelectLatestModels();
            if (summary.SelectedItem is not GeminiModelOption newest || !newest.Id.StartsWith("gemini-4-"))
                throw new InvalidOperationException("Latest model selection ignored the major-only version.");
            availableModels.RemoveAll(option => option.Id.Contains("transcribe"));
            ApplyGeminiModelChoices();
            if (modelSelectors["transcript"].IsEnabled || modelSelectors["transcript"].Items.Count != 0)
                throw new InvalidOperationException("Speech transcription must offer only dedicated models for recorded audio.");
            await EnterKeyAsync("");
            CheckControls(false);
        }
        finally
        {
            availableModels.Clear();
            availableModels.AddRange(originalCatalog);
            developerCheckForSmokeTest = null;
            checkDebounceTimer?.Stop();
            draft.Clear();
            foreach (var item in originalDraft) draft[item.Key] = item.Value?.DeepClone();
            model.Settings.ReadDeveloperKey = readKey;
            var restoreRevision = DeveloperKeyVerification.Invalidate();
            if (originalKeyVerified) DeveloperKeyVerification.Accept(originalKey, restoreRevision);
            verifiedDeveloperCatalogRevision = originalVerified;
            draft["models"] = originalModels;
            ApplyGeminiModelChoices();
            status.Text = originalStatus;
        }
    }
#endif
}
