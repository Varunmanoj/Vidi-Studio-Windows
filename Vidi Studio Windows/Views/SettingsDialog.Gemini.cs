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

internal sealed record GeminiModelOption(string Id, string Label)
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
    internal async Task VerifyVertexConnectionForSmokeTestAsync(Func<Task> capture, Action<bool> assertEditor)
    {
        var previousProvider = draft["aiProvider"]?.DeepClone();
        var previousAuth = draft["vertexAuth"]?.DeepClone();
        var readGoogleSignIn = model.Settings.ReadGoogleSignIn;
        var previousProject = draft["vertexProject"]?.DeepClone();
        var previousBucket = draft["vertexBucket"]?.DeepClone();
        var previousCatalog = draft["vertexCatalog"]?.DeepClone();
        var previousModels = draft["vertexModels"]?.DeepClone();
        try {
            draft["aiProvider"] = "vertex";
            const string disabledMessage = "The Vertex AI API is not enabled for Google Cloud project 123456789. Enable aiplatform.googleapis.com in that project in Google Cloud Console, wait a few minutes, then use Test Connection in Settings > AI.";
            var failure = new ProcessingException(disabledMessage, command: "vertex-check", connection: AiConnection.GoogleSignIn);
            var catalog = new[] { "gemini-3.5-transcribe", "gemini-3.5-transcribe-preview", "gemini-3.5-transcribe-live",
                "gemini-3.8-flash", "gemini-3.8-flash-tts", "gemini-3.1-flash-image", "gemini-4-neon" };
            var slowProject = new TaskCompletionSource<string[]>();
            model.Settings.ReadGoogleSignIn = () => true;
            draft["vertexProject"] = "project-enabled";
            projectApiCheckForSmokeTest = id => id switch {
                "project-a" => slowProject.Task,
                "project-b" => Task.FromException<string[]>(failure),
                _ => Task.FromResult(catalog)
            };
            cloudChoicesForSmokeTest = project => Task.FromResult(project switch {
                null => new[] { "project-a", "project-b", "project-enabled" }, "project-a" => new[] { "bucket-a" },
                "project-b" => new[] { "bucket-b" }, _ => Array.Empty<string>()
            });
            draft["vertexAuth"] = "signin";
            draft["vertexCatalog"] = new JsonArray("gemini-3.5-transcribe", "gemini-3.5-transcribe-preview", "gemini-3.5-transcribe-live",
                "gemini-3.8-flash", "gemini-3.8-flash-tts", "gemini-3.1-flash-image", "gemini-4-neon");
            draft["vertexModels"] = new JsonObject { ["transcript"] = "gemini-3.8-flash" };
            NavigateForSmokeTest(3);
            RebuildAiPage(currentSectionPanel!);
            await Task.Delay(150);
            layout.UpdateLayout();
            var panel = currentSectionPanel!;
            ComboBox Stage(string stage) => SpeechItems<ComboBox>(panel).Single(c =>
                Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(c) == "vertex-model-" + stage);
            void CheckModelControls(bool allow) {
                var selectors = SpeechItems<ComboBox>(panel).Where(c =>
                    Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(c).StartsWith("vertex-model-")).ToList();
                if (selectors.Count == 0) throw new InvalidOperationException("Missing Vertex model selectors.");
                foreach (var selector in selectors) {
                    var entries = ((MenuFlyout)selector.ContextFlyout).Items.OfType<ToggleMenuFlyoutItem>().ToList();
                    var expected = allow && entries.Count > 0;
                    if (selector.IsEnabled != expected || entries.Any(item => item.IsEnabled != expected))
                        throw new InvalidOperationException("Incorrect Vertex model picker or menu availability.");
                }
            }
            CheckModelControls(true);
            var transcript = Stage("transcript");
            var speechIds = new[] { "gemini-3.5-transcribe", "gemini-3.5-transcribe-preview" };
            if (!transcript.Items.OfType<ComboBoxItem>().Where(c => c.IsEnabled).Select(c => c.Tag as string).SequenceEqual(speechIds)
                || transcript.SelectedItem is not ComboBoxItem { Tag: "gemini-3.5-transcribe" }
                || transcript.ContextFlyout is not MenuFlyout choices || !choices.Items.OfType<ToggleMenuFlyoutItem>().Select(m => m.Text).SequenceEqual(speechIds))
                throw new InvalidOperationException("File transcription choices, menu or migrated selection differ.");
            transcript.SelectedIndex = 2;
            if (SettingsStore.GetString(draft["vertexModels"]?["transcript"]) != speechIds[1])
                throw new InvalidOperationException("Transcription preview selection was lost.");
            if (Stage("summary").Items.OfType<ComboBoxItem>().Count(c => c.IsEnabled) != 2
                || Stage("tts_audio").Items.OfType<ComboBoxItem>().Count(c => c.IsEnabled) != 1)
                throw new InvalidOperationException("Video or narration picker admitted a different capability.");
            var cloudVideo = Stage("cloud_video");
            var cloudModels = new[] { "gemini-3.8-flash", "gemini-4-neon" };
            if (!cloudVideo.Items.OfType<ComboBoxItem>().Where(c => c.IsEnabled).Select(c => c.Tag as string).SequenceEqual(cloudModels)
                || cloudVideo.ContextFlyout is not MenuFlyout cloudMenu
                || !cloudMenu.Items.OfType<ToggleMenuFlyoutItem>().Select(item => item.Text).SequenceEqual(cloudModels)
                || cloudMenu.Items.OfType<ToggleMenuFlyoutItem>().Any(item => item.Icon == null))
                throw new InvalidOperationException("Cloud Storage needs video-capable choices and an icon-bearing context menu.");
            cloudVideo.SelectedItem = cloudVideo.Items.OfType<ComboBoxItem>().Single(c => c.Tag as string == cloudModels[1]);
            if (SettingsStore.GetString(draft["vertexModels"]?["cloud_video"]) != cloudModels[1] ||
                draft["vertexModels"]?["youtube_transcript"] != null)
                throw new InvalidOperationException("Cloud Storage and YouTube must save independent selections.");
            foreach (var stage in new[] { "summary", "audio_descriptions", "screen_text", "text_rewrite", "tts_audio" })
            {
                var localStage = Stage(stage);
                foreach (var source in new[] { "youtube", "cloud" })
                {
                    var sourceStage = Stage(source + "_" + stage);
                    if (sourceStage.Items.OfType<ComboBoxItem>().Count(c => c.IsEnabled) !=
                        localStage.Items.OfType<ComboBoxItem>().Count(c => c.IsEnabled) ||
                        sourceStage.ContextFlyout is not MenuFlyout)
                        throw new InvalidOperationException("Each source needs capability-filtered task pickers and menus.");
                }
            }
            var account = SpeechItems<TextBlock>(panel).Single(t => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(t) == "vertex-signin-status");
            bool connected = model.Settings.ReadGoogleSignIn();
            if (account.Text != (connected ? "Google account connected" : "Signed out"))
                throw new InvalidOperationException("OAuth badge does not match the saved Windows connection.");
            if (connected && account.Parent is StackPanel badge && !badge.Children.OfType<FontIcon>().Any(f => f.Glyph == "\uE73E"))
                throw new InvalidOperationException("Connected OAuth account must show a check.");
            ComboBox Picker(string label) => SpeechItems<ComboBox>(panel).Single(f =>
                Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(f) == label);
            void CheckTest(bool expected) {
                var button = SpeechItems<Button>(panel).Single(b => b.Content as string == "Test Connection");
                if (button.IsEnabled != expected || button.ContextFlyout is not MenuFlyout menu ||
                    menu.Items.Single() is not MenuFlyoutItem entry || entry.IsEnabled != expected)
                    throw new InvalidOperationException("Test Connection must require sign-in, a project and a bucket.");
            }
            FontIcon TestBadge() => SpeechItems<FontIcon>(panel).Single(icon =>
                Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(icon) == "vertex-test-status");
            if (TestBadge().Visibility != Visibility.Collapsed) throw new InvalidOperationException("Untested Vertex connection shows a success icon");
            model.Settings.ReadGoogleSignIn = () => true;
            draft["vertexProject"] = "";
            draft["vertexBucket"] = "";
            RebuildAiPage(panel);
            await Task.Delay(150);
            var projectPicker = Picker("Google Cloud project ID");
            var bucketPicker = Picker("Cloud Storage bucket");
            foreach (var field in new[] { projectPicker, bucketPicker }) {
                var label = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(field);
                var parent = (Grid)field.Parent;
                var buttons = parent.Children.OfType<Button>().ToArray();
                if (field.IsEditable || field.ContextFlyout is not MenuFlyout || parent.ContextFlyout is not MenuFlyout actions ||
                    actions.Items.Count != 3 || !buttons.Select(b => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b))
                        .SequenceEqual(new[] { "Copy " + label, "Clear " + label, "Refresh " + label }) ||
                    buttons[0].IsEnabled || buttons[1].IsEnabled || Grid.GetColumn(buttons[0]) != 1 || Grid.GetColumn(buttons[1]) != 2)
                    throw new InvalidOperationException("Cloud picker actions, menus or layout differ: " + label);
            }
            CheckTest(false);
            CheckModelControls(false);
            if (bucketPicker.IsEnabled) throw new InvalidOperationException("Bucket selection needs a project.");
            projectPicker.SelectedItem = "project-a";
            CheckModelControls(false);
            CheckTest(false);
            bucketPicker.SelectedItem = "bucket-a";
            CheckTest(true);
            var clearProject = ((Grid)projectPicker.Parent).Children.OfType<Button>().Single(b =>
                Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b) == "Clear Google Cloud project ID");
            var clearPeer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(clearProject);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)clearPeer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            await Task.Delay(100);
            if (bucketPicker.IsEnabled || bucketPicker.SelectedItem != null || bucketPicker.Items.Count != 0 ||
                SettingsStore.GetString(draft["vertexBucket"]) != "" || !ApplyPreferences() || model.Settings.Get("vertexBucket") != "")
                throw new InvalidOperationException("Clearing the project must remove its selected bucket from Settings and saved preferences.");
            CheckModelControls(false);
            projectPicker.SelectedItem = "project-b";
            CheckTest(false);
            if (bucketPicker.Items.Contains("bucket-a") || bucketPicker.SelectedItem != null)
                throw new InvalidOperationException("Changing project retained the old bucket.");
            var apiStatus = SpeechItems<InfoBar>(panel).Single(bar =>
                Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(bar) == "vertex-project-api-status");
            slowProject.SetResult(catalog);
            await Task.Delay(100);
            if (!apiStatus.IsOpen || apiStatus.Severity != InfoBarSeverity.Warning || apiStatus.Message != disabledMessage ||
                !bucketPicker.IsEnabled || !bucketPicker.Items.Contains("bucket-b"))
                throw new InvalidOperationException("Project API failure must be visible before bucket selection and survive a stale response.");
            CheckModelControls(false);
            bucketPicker.SelectedItem = "bucket-b";
            CheckTest(true);
            if (!ApplyPreferences() || !VertexProjectAvailability.Blocks("project-b") ||
                model.CanUseTextAI || model.CanUseAI || !model.AiProcessingBlocked)
                throw new InvalidOperationException("A disabled selected Vertex project must block editor AI commands.");
            assertEditor(false);
            foreach (bool signedIn in new[] { false, true }) {
                model.Settings.ReadGoogleSignIn = () => signedIn;
                RebuildAiPage(panel);
                CheckTest(signedIn);
                CheckModelControls(false);
            }
            vertexCheckForSmokeTest = () => Task.FromException<List<EngineEvent>>(failure);
            var test = SpeechItems<Button>(panel).Single(b => b.Content as string == "Test Connection");
            var testPeer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(test);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)testPeer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            await Task.Delay(150);
            if (closed || sectionList?.SelectedIndex != 3 || !ReferenceEquals(panel, currentSectionPanel) ||
                !test.IsEnabled || !test.IsLoaded || TestBadge().Visibility != Visibility.Collapsed ||
                !SpeechItems<InfoBar>(panel).Any(bar => bar.IsOpen && bar.Title == "Vertex AI API Not Enabled" && bar.Message == disabledMessage) ||
                Picker("Google Cloud project ID").SelectedItem as string != "project-b" ||
                Picker("Cloud Storage bucket").SelectedItem as string != "bucket-b")
                throw new InvalidOperationException("The disabled API warning must stay in AI Settings with both selections and Retry available.");
            vertexCheckForSmokeTest = () => Task.FromResult(new List<EngineEvent> {
                new EngineEvent("Verified", null, JsonSerializer.SerializeToElement(new { vertexModels = new[] { new { name = "gemini-3.8-flash" } } }))
            });
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)testPeer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            await Task.Delay(250);
            if (VertexProjectAvailability.Blocks("project-b") || model.AiProcessingBlocked)
                throw new InvalidOperationException("A successful Vertex retry must release the editor block.");
            CheckModelControls(true);
            assertEditor(model.CanUseAI);
            var verified = TestBadge();
            if (verified.Visibility != Visibility.Visible || verified.Glyph != "\uE73E" ||
                Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(verified) != "Vertex AI connection verified" ||
                verified.Parent is not StackPanel testRow || !testRow.Children.OfType<Button>().Any(button => button.Content as string == "Test Connection"))
                throw new InvalidOperationException("Vertex success needs a named checkmark next to Test Connection");
            var successBar = SpeechItems<InfoBar>(panel).Single(bar =>
                Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(bar) == "vertex-project-api-status");
            if (successBar.Severity != InfoBarSeverity.Success || successBar.IconSource is not FontIconSource successIcon ||
                successIcon.Glyph != verified.Glyph || successIcon.Foreground is not SolidColorBrush iconBrush ||
                verified.Foreground is not SolidColorBrush verifiedBrush || !iconBrush.Color.Equals(verifiedBrush.Color))
                throw new InvalidOperationException("The enabled-project icon must match the verified connection checkmark and success brush.");
            await capture();
            draft["vertexAuth"] = "express";
            RebuildAiPage(panel);
            await Task.Delay(100);
            if (SpeechItems<ComboBox>(panel).Any(c => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(c) == "vertex-model-cloud_video"))
                throw new InvalidOperationException("Private Cloud Storage model choices belong to Google sign-in.");
            var expressIds = SpeechItems<ComboBox>(panel).Select(c => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(c)).ToArray();
            if (expressIds.Contains("vertex-model-transcript") || expressIds.Contains("vertex-model-tts_audio") ||
                !Stage("local_video").IsEnabled || !Stage("youtube_imported_audio").IsEnabled || !Stage("summary").IsEnabled)
                throw new InvalidOperationException("Express pickers must reflect its model capabilities.");
            if (TestBadge().Visibility != Visibility.Collapsed) throw new InvalidOperationException("Switching authentication retained the test result");
            if (SpeechItems<PasswordBox>(panel).Count() != 1 || !SpeechItems<Button>(panel).Any(b => b.Content as string == "Use Google sign-in"))
                throw new InvalidOperationException("Express key and explicit Google sign-in backup must be available.");
        }
        finally {
            cloudChoicesForSmokeTest = null;
            vertexCheckForSmokeTest = null;
            projectApiCheckForSmokeTest = null;
            draft["vertexProject"] = previousProject;
            draft["vertexBucket"] = previousBucket;
            model.Settings.ReadGoogleSignIn = readGoogleSignIn;
            draft["vertexCatalog"] = previousCatalog;
            draft["vertexModels"] = previousModels;
            draft["aiProvider"] = previousProvider;
            draft["vertexAuth"] = previousAuth;
            RebuildAiPage(currentSectionPanel!);
        }
    }

    internal void VerifyGeminiGroupsForSmokeTest()
    {
        layout.UpdateLayout();
        var cards = SpeechItems<Border>(currentSectionPanel!).Where(b => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(b).StartsWith("gemini-section-",StringComparison.Ordinal)).ToArray();
        if (cards.Length != 7) throw new InvalidOperationException("Gemini sections must use seven compact grouped cards.");
        foreach (var card in cards) {
            if (card.Background is not SolidColorBrush brush) throw new InvalidOperationException("Gemini cards must use their theme fill.");
            var c = brush.Color;
            if (((FrameworkElement)Content).ActualTheme == ElementTheme.Dark && (c.R+c.G+c.B)/3.0*c.A/255.0 + 32*(1-c.A/255.0) > 120)
                throw new InvalidOperationException("Gemini cards must follow dark mode.");
        }
        var language = SpeechItems<ComboBox>(currentSectionPanel!).Single(c => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(c) == "gemini-output-language");
        foreach (var field in modelSelectorRows.Select(r => r.Selector).Append(language)) {
            if (field.Header != null || field.Parent is not Grid row) throw new InvalidOperationException("Gemini labels must share aligned rows with their fields.");
            var label = row.Children.OfType<TextBlock>().First();
            var l = label.TransformToVisual(row).TransformPoint(new Windows.Foundation.Point());
            var f = field.TransformToVisual(row).TransformPoint(new Windows.Foundation.Point());
            if (row.ActualWidth >= 480 && (f.X <= l.X || System.Math.Abs((l.Y+label.ActualHeight/2)-(f.Y+field.ActualHeight/2)) > 2))
                throw new InvalidOperationException("Gemini labels and selectors must appear beside one another.");
        }
        var actions = SpeechItems<CompactActionsPanel>(currentSectionPanel!).Single();
        if (actions.Children.OfType<Button>().Count() != 2) throw new InvalidOperationException("Gemini key actions must use matching native buttons.");
        var sizes = actions.Children.Cast<FrameworkElement>().Select(b => b.ActualHeight).ToArray();
        if (System.Math.Abs(sizes[0]-sizes[1]) > 2) throw new InvalidOperationException("Gemini key buttons must have matching heights.");
    }
    internal async Task VerifyGeminiKeyLayoutForSmokeTestAsync(Func<Task> capture)
    {
        NavigateForSmokeTest(3); await Task.Delay(150); layout.UpdateLayout();
        var key = SpeechItems<PasswordBox>(currentSectionPanel!).Single();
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

    private static string CleanModelName(string id, string rawName)
    {
        if (id == "gemini-3.5-transcribe") return "Gemini 3.5 Transcribe";
        if (id == "gemini-3.8-flash") return "Gemini Flash — Latest";
        if (id == "gemini-3.8-flash-lite") return "Gemini Flash-Lite — Latest";
        if (id == "gemini-3.8-flash-lite-tts") return "Gemini 3.8 Flash-Lite TTS";
        if (id == "gemini-3.8-pro") return "Gemini Pro — Latest";
        if (id == "gemini-2.5-flash") return "Gemini 2.5 Flash";
        if (id == "gemini-2.5-pro") return "Gemini 2.5 Pro";
        if (id == "gemini-2.5-flash-lite") return "Gemini 2.5 Flash-Lite";
        if (!string.IsNullOrWhiteSpace(rawName) && rawName != id) return rawName;
        return id;
    }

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

    private void BuildOutputLanguages(StackPanel panel)
    {
        var group = AddGeminiGroup(panel, "Language");
        var legacy = draft["outputLanguages"] as JsonObject;
        var existing = new[] { "transcript", "summary", "audio_descriptions" }.Select(k => SettingsStore.GetString(legacy?[k], "auto")).Distinct().ToList();
        var selected = SettingsStore.GetString(draft["defaultOutputLanguage"], existing.Count == 1 ? existing[0] : "auto");
        var field = new ComboBox { Header = "Default Language for New Projects", DisplayMemberPath = "Title", ItemsSource = Vidi_Studio_Windows.Models.OutputLanguage.Options };
        field.SelectedItem = Vidi_Studio_Windows.Models.OutputLanguage.Options.FirstOrDefault(v => v.Id == selected);
        field.SelectionChanged += (_, _) => {
            if (field.SelectedItem is Vidi_Studio_Windows.Models.OutputLanguage choice) {
                draft["defaultOutputLanguage"] = choice.Id;
            }
        };
        field.Header = null; field.Width = 280;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(field,"gemini-output-language");
        AddGeminiRow(group,"Default Language for New Projects",field);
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

        var connection = AddGeminiGroup(panel, "AI provider");
        var providers = new (string Id, string Label)[] {
            ("vidi", "Vidi Account"), ("developer", "Gemini Developer API"), ("vertex", "Vertex AI")
        };
        var savedProvider = SettingsStore.GetString(draft["aiProvider"]);
        var provider = new ComboBox { ItemsSource = providers.Select(option => option.Label).ToArray(),
            SelectedIndex = Math.Max(0, Array.FindIndex(providers, option => option.Id == savedProvider)) };
        AutomationProperties.SetAutomationId(provider, "ai-provider");
        AddChoiceMenu(provider);
        AddGeminiRow(connection, "Provider", provider, true);
        provider.SelectionChanged += (_, _) => {
            if (provider.SelectedIndex < 0) return;
            draft["aiProvider"] = providers[provider.SelectedIndex].Id;
            UpdateGeminiVoiceControls(SettingsStore.GetString(draft["ttsMode"]));
            RebuildAiPage(panel);
        };
        BuildOutputLanguages(panel);
        var selectedProvider = providers[provider.SelectedIndex].Id;
        if (selectedProvider == "vertex") { BuildVertex(panel, vertexVerified, vertexMessage); return; }
        if (selectedProvider == "vidi")
        {
            foreach (var group in VertexPolicy.Value.ProjectModelGroups.Where(group => group.Title is "Local video" or "YouTube video"))
            {
                var modelRows = AddGeminiGroup(panel, group.Title);
                foreach (var row in group.Rows)
                    AddCreditChoice(modelRows, row.Label, CreditModelKey(row), () => CreditModelOptions(row));
            }
            BuildVertex(panel, vertexVerified, vertexMessage, cloudOnly: true);
            return;
        }

        var topStack = AddGeminiGroup(panel,"Connect to Gemini");

        var keyRow = new Grid { ColumnSpacing = 8 };
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var key = new PasswordBox
        {
            Header = "Personal Gemini API key",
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
        var deleteKeyMenu = new MenuFlyout();
        var deleteKeyItem = new MenuFlyoutItem { Text = "Delete Gemini API Key…", Icon = new SymbolIcon(Symbol.Delete) };
        deleteKeyItem.Click += async (_, _) => await RequestGeminiKeyDeletion();
        deleteKeyMenu.Items.Add(deleteKeyItem);
        deleteKeyButton.ContextFlyout = deleteKeyMenu;
        apiKeyStatusText = new TextBlock();
        apiStatusIcon = ApiKeyStatusIcon(apiKeyStatusText,"gemini-key-status");
        Grid.SetColumn(apiStatusIcon,1); keyRow.Children.Add(apiStatusIcon);
        Grid.SetColumn(deleteKeyButton, 2);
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
            var projectRows = AddGeminiGroup(panel, group.Title);
            foreach (var row in group.Rows)
                AddModelSelector(projectRows, row);
        }

        // Advanced group
        var advanced = new StackPanel { Spacing = 0 };
        var version = new TextBox { Text = SettingsStore.GetString(draft["apiVersion"],"v1beta"), Width = 280 };
        version.TextChanged += (_,_) => draft["apiVersion"] = version.Text;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(version,"gemini-api-version");
        AddGeminiRow(advanced,"API version",version,true);
        var processing = new ComboBox
        {
            Header = "Video processing",
            ItemsSource = new[] { "Agentic", "Static" },
            SelectedIndex = SettingsStore.GetString(draft["videoProcessing"], "agentic") == "static" ? 1 : 0
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(processing, "Video processing");
        processing.SelectionChanged += (_, _) =>
        {
            if (processing.SelectedIndex >= 0) draft["videoProcessing"] = processing.SelectedIndex == 0 ? "agentic" : "static";
        };
        processing.Header = null; processing.Width = 280;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(processing,"gemini-video-processing");
        AddGeminiRow(advanced,"Video processing",processing);
        var latest = new Button { Content = "Use latest available models" };
        latestModelsButton = latest;
        latest.IsEnabled = false;
        latest.Click += (_, _) => SelectLatestModels();
        latest.Padding = new Thickness(12,6,12,6);
        advanced.Children.Add(GeminiRowDivider()); advanced.Children.Add(latest);
        var advancedRows = new StackPanel();
        advancedRows.Children.Add(new Expander { Header = "Advanced", Content = advanced, HorizontalAlignment = HorizontalAlignment.Stretch });
        var advancedCard = GeminiSettingsCard(advancedRows);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(advancedCard,"gemini-section-advanced");
        panel.Children.Add(advancedCard);

        // Initialize status card based on initial key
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
            _ = CheckApiKeyAndPlanAsync();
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
    private Func<Task<List<EngineEvent>>>? vertexCheckForSmokeTest;

    private Func<string, Task<string[]>>? projectApiCheckForSmokeTest;

    private async Task<string[]> LoadCloudChoicesAsync(string? project)
    {
        if (cloudChoicesForSmokeTest != null) return await cloudChoicesForSmokeTest(project);
        var arguments = project == null ? new[] { "cloud-projects" } : new[] { "cloud-browse", "--source-project", project };
        var events = await model.Engine.RunCloudSettingsQueryAsync(arguments, project);
        foreach (var entry in events) {
            if (entry.Data.TryGetProperty(project == null ? "cloudProjects" : "cloudBuckets", out var list))
                return list.EnumerateArray().Select(item => (project == null ? item.GetProperty("id") : item).GetString()!).ToArray();
        }
        throw new InvalidOperationException(project == null ? "Could not load Cloud projects." : "Could not load buckets.");
    }

    private Action AddCloudPicker(StackPanel rows, string label, string setting, Action changed)
    {
        bool projects = setting == "vertexProject";
        string Selected() => SettingsStore.GetString(draft[setting]);
        var field = new ComboBox { PlaceholderText = projects ? "Choose a project" : "Choose a bucket",
            HorizontalAlignment = HorizontalAlignment.Stretch };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(field, label);
        AddChoiceMenu(field);
        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(field);
        var menu = MenuAccessKeys.Create();
        Button AddAction(string name, Symbol symbol, System.Action execute) {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var button = new Button { Content = new SymbolIcon(symbol) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
            var item = new MenuFlyoutItem { Text = name, Icon = new SymbolIcon(symbol) };
            item.SetBinding(MenuFlyoutItem.IsEnabledProperty, new Microsoft.UI.Xaml.Data.Binding {
                Source = button, Path = new PropertyPath(nameof(button.IsEnabled)), Mode = Microsoft.UI.Xaml.Data.BindingMode.OneWay
            });
            button.Click += (_, _) => execute();
            item.Click += (_, _) => { if (button.IsEnabled) execute(); };
            Grid.SetColumn(button, row.ColumnDefinitions.Count - 1);
            row.Children.Add(button);
            menu.Items.Add(item);
            return button;
        }
        var copy = AddAction("Copy " + label, Symbol.Copy, () => {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(Selected());
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
        });
        Action? reload = null;
        var clear = AddAction("Clear " + label, Symbol.Delete, () => {
            draft[setting] = "";
            field.SelectedItem = null;
            reload?.Invoke();
            changed();
        });
        var refresh = AddAction("Refresh " + label, Symbol.Refresh, () => reload?.Invoke());
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(message, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        void Status(string text) {
            message.Text = text;
            message.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        bool populating = false;
        int revision = 0;
        void Populate(string[] values) {
            populating = true;
            var saved = Selected();
            field.ItemsSource = saved.Length > 0 && !values.Contains(saved) ? values.Prepend(saved).ToArray() : values;
            field.SelectedItem = saved.Length == 0 ? null : saved;
            copy.IsEnabled = clear.IsEnabled = saved.Length > 0;
            populating = false;
        }
        async Task LoadAsync() {
            var request = ++revision;
            string? project = projects ? null : SettingsStore.GetString(draft["vertexProject"]);
            field.IsEnabled = refresh.IsEnabled = model.Settings.ReadGoogleSignIn() && project != "";
            Populate(Array.Empty<string>());
            Status("");
            if (!field.IsEnabled || !row.IsLoaded) return;
            Status(projects ? "Loading projects…" : "Loading buckets…");
            try {
                var values = await LoadCloudChoicesAsync(project);
                if (closed || request != revision || !row.IsLoaded) return;
                Populate(values);
                Status(values.Length > 0 ? "" : projects ? "No accessible Cloud projects." : "No buckets in this project.");
            } catch (Exception ex) {
                if (!closed && request == revision && row.IsLoaded) Status(ex.Message);
            }
        }
        field.SelectionChanged += (_, _) => {
            if (populating) return;
            var value = field.SelectedItem as string ?? "";
            if (value == Selected()) return;
            draft[setting] = value;
            copy.IsEnabled = clear.IsEnabled = value.Length > 0;
            changed();
        };
        row.ContextFlyout = menu;
        AddGeminiRow(rows, label, row, true);
        rows.Children.Add(message);
        reload = () => _ = LoadAsync();
        row.Loaded += (_, _) => reload();
        row.Unloaded += (_, _) => revision++;
        reload();
        return reload;
    }

    private void BuildVertex(StackPanel panel, bool verified, string vertexMessage, bool cloudOnly = false)
    {
        var rows = AddGeminiGroup(panel, cloudOnly ? "Google Cloud connection" : "Vertex AI");
        bool express = !cloudOnly && SettingsStore.GetString(draft["vertexAuth"]) == "express";
        bool CanTestConnection() => express ? CredentialStore.Vertex.ContainsValue() : model.Settings.ReadGoogleSignIn() &&
            !string.IsNullOrWhiteSpace(SettingsStore.GetString(draft["vertexProject"])) &&
            !string.IsNullOrWhiteSpace(SettingsStore.GetString(draft["vertexBucket"]));
        var test = new Button { Content = "Test Connection", IsEnabled = CanTestConnection() };
        var auth = new ComboBox { ItemsSource = new[] { "Google sign-in", "Express API key" }, SelectedIndex = express ? 1 : 0 };
        if (!cloudOnly) { AddChoiceMenu(auth); AddGeminiRow(rows, "Authentication", auth, true); }
        auth.SelectionChanged += (_, _) => { draft["vertexAuth"] = auth.SelectedIndex == 1 ? "express" : "signin"; RebuildAiPage(panel); };
        const string verifiedLabel = "Vertex AI connection verified";
        var check = (FontIcon)Microsoft.UI.Xaml.Markup.XamlReader.Load("<FontIcon xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Glyph='&#xE73E;' FontSize='18' Foreground='{ThemeResource SystemFillColorSuccessBrush}'/>");
        check.Visibility = verified && test.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(check, "vertex-test-status");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(check, verifiedLabel);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(check, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Control);
        ToolTipService.SetToolTip(check, verifiedLabel);
        var projectSuccessIcon = (FontIconSource)Microsoft.UI.Xaml.Markup.XamlReader.Load("<FontIconSource xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Glyph='&#xE73E;' Foreground='{ThemeResource SystemFillColorSuccessBrush}'/>");
        var projectStatus = new InfoBar { IsClosable = false, HorizontalAlignment = HorizontalAlignment.Stretch };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(projectStatus, "vertex-project-api-status");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(projectStatus, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var policy = VertexPolicy.Value;

        string modelKey = express ? "vertexExpressModels" : "vertexModels";
        draft[modelKey] ??= new JsonObject();
        string? verifiedProject = null;
        bool HasPersonalVertexCredential() => express ? CredentialStore.Vertex.ContainsValue() : model.Settings.ReadGoogleSignIn();
        bool CanSelectVertexModels() => HasPersonalVertexCredential() && (express || (verifiedProject != null &&
            verifiedProject == SettingsStore.GetString(draft["vertexProject"])));
        var modelGroups = new StackPanel { Spacing = panel.Spacing };
        string[]? renderedCatalog = null;
        var modelControls = new List<(ComboBox Control, bool HasOptions)>();
        CancellationTokenSource? projectCheck = null;
        void ShowProjectStatus(string title, string message, InfoBarSeverity severity) {
            projectStatus.IconSource = severity == InfoBarSeverity.Success ? projectSuccessIcon : null;
            projectStatus.Severity = severity;
            projectStatus.Title = title;
            projectStatus.Message = message;
            projectStatus.IsOpen = true;
        }
        void ShowProjectFailure(Exception ex) => ShowProjectStatus(
            (ex as ProcessingException)?.IssueTitle ?? "Couldn’t check the Vertex AI API", ex.Message, InfoBarSeverity.Warning);
        async Task CheckProjectApiAsync() {
            projectCheck?.Cancel();
            string id = SettingsStore.GetString(draft["vertexProject"]);
            verifiedProject = null;
            RefreshModelGroups();
            if (id.Length == 0 || !model.Settings.ReadGoogleSignIn()) { projectStatus.IsOpen = false; return; }
            using var request = new CancellationTokenSource();
            projectCheck = request;
            ShowProjectStatus("Checking Vertex AI API…", "", InfoBarSeverity.Informational);
            try {
                var names = await VertexProjectAvailability.CheckAsync(model.Settings, id, projectApiCheckForSmokeTest);
                if (!request.IsCancellationRequested && !closed && id == SettingsStore.GetString(draft["vertexProject"])) {
                    draft["vertexCatalog"] = JsonSerializer.SerializeToNode(names);
                    verifiedProject = id;
                    RefreshModelGroups();
                    ShowProjectStatus("Vertex AI API enabled", "", InfoBarSeverity.Success);
                }
            } catch (Exception ex) {
                if (!request.IsCancellationRequested && !closed) ShowProjectFailure(ex);
            } finally { if (ReferenceEquals(request, projectCheck)) projectCheck = null; }
        }
        var actions = new CompactActionsPanel();
        var result = new TextBlock { Text = vertexMessage, TextWrapping = TextWrapping.Wrap };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(result, "vertex-connection-result");
        if (vertexMessage.Length > 0) result.Loaded += (_, _) => result.StartBringIntoView();
        void ClearCheck() { check.Visibility = Visibility.Collapsed; result.Text = ""; }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(result, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        Button Action(string label, Action run) {
            var button = new Button { Content = label };
            button.Click += (_, _) => run();
            var menu = MenuAccessKeys.Create();
            var item = new MenuFlyoutItem { Text = label, Icon = MenuIcons.Create(label) };
            item.Click += (_, _) => { if (button.IsEnabled) run(); };
            menu.Items.Add(item);
            button.ContextFlyout = menu;
            actions.Children.Add(button);
            return button;
        }
        async Task Run(string command) {
            if (command == "vertex-check" && (!test.IsEnabled || !CanTestConnection())) return;
            ClearCheck();
            result.Text = "";
            if (!ApplyPreferences()) return;
            var enabled = SpeechItems<Control>(panel).Where(control => control.IsEnabled).ToArray();
            foreach (var control in enabled) control.IsEnabled = false;
            projectCheck?.Cancel();
            string project = SettingsStore.GetString(draft["vertexProject"]);
            Guid? projectCheckID = !express && command == "vertex-check" ? VertexProjectAvailability.Begin(project) : null;
            bool? apiEnabled = null;
            verifiedProject = null;
            if (!express) RefreshModelAvailability();
            try {
                if (command is "vertex-connect" or "vertex-disconnect")
                {
                    if (command == "vertex-connect") await YouTubeService.Shared.SignInToCloudAsync(CancellationToken.None);
                    else await YouTubeService.Shared.DisconnectCloudAccountAsync();
                    draft["vertexConnected"] = model.Settings.ReadGoogleSignIn();
                    RebuildAiPage(panel);
                    return;
                }
                var events = command == "vertex-check" && vertexCheckForSmokeTest != null
                    ? await vertexCheckForSmokeTest() : await model.Engine.RunAsync(new[] { command });
                bool passed = command == "vertex-check" && events.Any(e => e.Data.TryGetProperty("vertexModels", out _));
                if (passed) apiEnabled = true;
                foreach (var entry in events) {
                    result.Text = passed ? "" : entry.Message;
                    if (entry.Data.TryGetProperty("vertexConnected", out var connected)) draft["vertexConnected"] = connected.GetBoolean();
                    if (!express && entry.Data.TryGetProperty("vertexModels", out var catalog))
                        draft["vertexCatalog"] = JsonNode.Parse(catalog.GetRawText());
                }
                var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(result);
                peer?.RaiseNotificationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.ActionCompleted,
                    Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.MostRecent, passed ? verifiedLabel : result.Text, "vertex-connection");
                if (ApplyPreferences() && events.Any(e => e.Data.TryGetProperty("vertexModels", out _) || e.Data.TryGetProperty("vertexConnected", out _))) {
                    RebuildAiPage(panel, passed);
                    status.Text = result.Text;
                }
            } catch (Exception ex) {
                if (ex is ProcessingException error && ProcessingException.IsVertexApiDisabled(error.Diagnostic)) apiEnabled = false;
                if (closed) return;
                var warning = ex is ProcessingException { IssueTitle: { } title } ? title + "\n" + ex.Message : ex.Message;
                if (!express && command == "vertex-check") ShowProjectFailure(ex);
                else {
                    result.Text = warning;
                    result.StartBringIntoView();
                    Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(result)
                        ?.RaiseNotificationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.Other,
                            Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.MostRecent, warning, "vertex-connection");
                }
            }
            finally {
                if (projectCheckID is Guid id) VertexProjectAvailability.Finish(project, id, apiEnabled);
                foreach (var control in enabled) control.IsEnabled = true;
                RefreshModelAvailability();
            }
        }
        if (express) {
            var key = new PasswordBox();
            AddGeminiRow(rows, "Vertex AI express API key", key, true);
            var remove = new Button();
            var save = Action("Save Key", () => {
                if (string.IsNullOrWhiteSpace(key.Password)) return;
                if (CredentialStore.Vertex.Write(key.Password)) { ClearCheck(); key.Password = ""; result.Text = "Express key saved"; test.IsEnabled = remove.IsEnabled = true; UpdateDeveloperPromptsVisibility(); model.RefreshConnectivity(); }
                else result.Text = "Could not save the key";
            });
            save.IsEnabled = false;
            key.PasswordChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(key.Password);
            remove = Action("Remove Key", () => {
                if (CredentialStore.Vertex.Write("")) { ClearCheck(); result.Text = "Key removed"; test.IsEnabled = remove.IsEnabled = false; UpdateDeveloperPromptsVisibility(); ApplyPreferences(); model.RefreshConnectivity(); }
                else result.Text = "Could not remove the key";
            });
            remove.IsEnabled = CredentialStore.Vertex.ContainsValue();
            if (remove.IsEnabled) result.Text = "Express key saved";
            Action("Use Google sign-in", () => auth.SelectedIndex = 0);
        } else {
            void SelectionChanged() { ClearCheck(); test.IsEnabled = CanTestConnection(); }
            bool connected = model.Settings.ReadGoogleSignIn();
            if (!cloudOnly || connected)
            {
                Action? reloadBuckets = null;
                AddCloudPicker(rows, "Google Cloud project ID", "vertexProject", () => {
                    draft["vertexBucket"] = "";
                    SelectionChanged();
                    reloadBuckets?.Invoke();
                    _ = CheckProjectApiAsync();
                });
                rows.Children.Add(projectStatus);
                projectStatus.Loaded += (_, _) => {
                    if (verified && model.Settings.ReadGoogleSignIn() && SettingsStore.GetString(draft["vertexProject"]).Length > 0) {
                        verifiedProject = SettingsStore.GetString(draft["vertexProject"]);
                        RefreshModelGroups();
                        ShowProjectStatus("Vertex AI API enabled", "", InfoBarSeverity.Success);
                    }
                    else _ = CheckProjectApiAsync();
                };
                projectStatus.Unloaded += (_, _) => projectCheck?.Cancel();
                reloadBuckets = AddCloudPicker(rows, "Cloud Storage bucket", "vertexBucket", SelectionChanged);
            }
            draft["vertexConnected"] = connected;
            var account = new TextBlock { Text = connected ? "Google account connected" : "Signed out" };
            var badge = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            if (connected) badge.Children.Add(new FontIcon { Glyph = "\uE73E", Foreground = check.Foreground });
            badge.Children.Add(account);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(account, "vertex-signin-status");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(account, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
            rows.Children.Add(badge);
            Action(connected ? "Reconnect Google Account" : cloudOnly ? "Sign in to Google Cloud" : "Sign in with Google", async () => await Run("vertex-connect"));
            Action("Remove Google sign-in", async () => {
                var confirm = new ContentDialog { Title = "Remove Google sign-in from this PC?", Content = "This removes Google Cloud access from this PC. Your YouTube accounts and projects stay available.", PrimaryButtonText = "Remove Google sign-in", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
                if (await WindowedDialog.ShowAsync(confirm, this, 460, 250) == ContentDialogResult.Primary) await Run("vertex-disconnect");
            }).IsEnabled = connected;
        }
        rows.Children.Add(actions);
        if (cloudOnly && !model.Settings.ReadGoogleSignIn()) { rows.Children.Add(result); return; }
        test.Click += async (_, _) => await Run("vertex-check");
        var testMenu = MenuAccessKeys.Create();
        var testItem = new MenuFlyoutItem { Text = "Test Connection", Icon = new FontIcon { Glyph = "\uE73E" } };
        testItem.SetBinding(MenuFlyoutItem.IsEnabledProperty, new Microsoft.UI.Xaml.Data.Binding {
            Source = test, Path = new PropertyPath(nameof(test.IsEnabled)), Mode = Microsoft.UI.Xaml.Data.BindingMode.OneWay
        });
        testItem.Click += async (_, _) => await Run("vertex-check");
        testMenu.Items.Add(testItem);
        test.ContextFlyout = testMenu;
        var testRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        testRow.Children.Add(test);
        testRow.Children.Add(check);
        rows.Children.Add(testRow);
        rows.Children.Add(result);

        void AddVertexModelRow(StackPanel groupRows, VertexModelRow row, string[] catalog)
        {
            var capability = policy.Stages[row.Stage];
            var selector = new ComboBox { PlaceholderText = express ? "Unavailable in express mode" : "No compatible models" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(selector, "vertex-model-" + row.Id);
            var items = new SortedDictionary<string, ComboBoxItem>(StringComparer.Ordinal);
            var menu = MenuAccessKeys.Create();
            foreach (var group in policy.Groups.Where(g => g.Capability == capability)) {
                var names = catalog.Where(id => Regex.IsMatch(id, group.Pattern)).Distinct().OrderBy(id => id, StringComparer.Ordinal).ToArray();
                if (names.Length == 0) continue;
                AddModelGroupHeading(selector, menu, group.Title);
                foreach (var id in names) {
                    var choice = new ComboBoxItem { Content = id, Tag = id };
                    selector.Items.Add(choice);
                    items.Add(id, choice);
                    var entry = new ToggleMenuFlyoutItem { Text = id, Icon = new FontIcon { Glyph = "\uE945" } };
                    entry.SetBinding(MenuFlyoutItemBase.IsEnabledProperty, new Microsoft.UI.Xaml.Data.Binding {
                        Source = selector, Path = new PropertyPath(nameof(selector.IsEnabled))
                    });
                    entry.Click += (_, _) => { if (selector.IsEnabled && CanSelectVertexModels()) selector.SelectedItem = choice; };
                    menu.Opening += (_, _) => entry.IsChecked = Equals(selector.SelectedItem, choice);
                    menu.Items.Add(entry);
                }
            }
            var saved = new[] { SettingsStore.GetString(draft[modelKey]?[row.Id]),
                                SettingsStore.GetString(draft[modelKey]?[row.Fallback ?? row.Stage]) };
            var selected = saved.Concat(policy.Preferred[capability]).FirstOrDefault(items.ContainsKey) ?? items.Keys.FirstOrDefault();
            if (selected != null) selector.SelectedItem = items[selected];
            selector.IsEnabled = CanSelectVertexModels() && items.Count > 0;
            modelControls.Add((selector, items.Count > 0));
            selector.SelectionChanged += (_, change) => {
                if (!selector.IsEnabled || !CanSelectVertexModels() || selector.SelectedItem is not ComboBoxItem { Tag: string id }) return;
                var preferences = draft[modelKey]!;
                // Keep inherited choices stable when their previous default is edited.
                if (change.RemovedItems.FirstOrDefault() is ComboBoxItem { Tag: string previous })
                    foreach (var dependent in policy.ProjectModelGroups.SelectMany(group => group.Rows)
                        .Where(dependent => dependent.Id != row.Id && (dependent.Fallback ?? dependent.Stage) == row.Id && preferences[dependent.Id] == null))
                        preferences[dependent.Id] = previous;
                preferences[row.Id] = id;
            };
            selector.ContextFlyout = menu;
            AddGeminiRow(groupRows, row.Label, selector, true);
        }
        void RefreshModelAvailability() {
            foreach (var (control, hasOptions) in modelControls) control.IsEnabled = CanSelectVertexModels() && hasOptions;
        }
        void RefreshModelGroups() {
            var catalog = express ? policy.ExpressModels : (draft["vertexCatalog"] as JsonArray)?
                .Select(row => SettingsStore.GetString(row is JsonObject ? row["name"] : row)).ToArray() ?? Array.Empty<string>();
            if (renderedCatalog != null && renderedCatalog.SequenceEqual(catalog)) { RefreshModelAvailability(); return; }
            renderedCatalog = catalog;
            modelControls.Clear();
            modelGroups.Children.Clear();
            foreach (var group in policy.ProjectModelGroups.Where(group => cloudOnly ? group.SignInOnly : !express || !group.SignInOnly)) {
                var modelRows = AddGeminiGroup(modelGroups, group.Title);
                foreach (var row in group.Rows.Where(row => (!express || !row.SignInOnly) && (!cloudOnly || row.Stage != "tts_audio")))
                    AddVertexModelRow(modelRows, row, catalog);
            }
        }
        panel.Children.Add(modelGroups);
        RefreshModelGroups();
    }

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

    private async Task CheckApiKeyAndPlanAsync()
    {
        if (closed) return;
        checkDebounceTimer?.Stop();
        var keyRevision = DeveloperKeyVerification.Invalidate();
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
            availableModels.Clear();
            var hasPro = false;
            if (found.Data.TryGetProperty("models", out var modelsElem) && modelsElem.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in modelsElem.EnumerateArray())
                {
                    var id = item.GetProperty("name").GetString();
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        var rawName = item.GetProperty("displayName").GetString() ?? id;
                        availableModels.Add(new GeminiModelOption(id, CleanModelName(id, rawName)));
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

            verifiedDeveloperCatalogRevision = revision;
            draft["apiKeyValid"] = true;
            draft["apiPlan"] = detectedPlan;
            DeveloperKeyVerification.Accept(enteredKey, keyRevision);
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
    private static StackPanel AddGeminiGroup(StackPanel panel, string title)
    {
        panel.Children.Add(ScreenReaderHeading.Mark(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0,12,0,4) }));
        var rows = new StackPanel { Spacing = 0 };
        var card = GeminiSettingsCard(rows);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(card,"gemini-section-"+title.Replace(" ","-").ToLowerInvariant());
        panel.Children.Add(card);
        return rows;
    }

    private bool SupportsModelStage(string stage, string id)
    {
        bool Contains(string term) => id.Contains(term, StringComparison.OrdinalIgnoreCase);
        if (stage == "tts_audio") return Contains("tts");
        if (stage == "transcript") return Contains("transcribe") && !Contains("live");
        return !new[] { "tts", "transcribe", "image", "embedding", "live", "computer-use", "robotics", "research" }.Any(Contains);
    }

    private static readonly string[] DeveloperGroupTitles =
        { "Latest", "Flash", "Flash-Lite", "Pro", "Gemini 4", "Omni", "Speech and transcription", "Other models" };

    private static string DeveloperModelGroup(string id)
    {
        if (Regex.IsMatch(id, @"^(?:models/)?gemini-4(?:[.-]|$)")) return "Gemini 4";
        if (id.Contains("latest")) return "Latest";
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
        if (latestModelsButton != null) latestModelsButton.IsEnabled = CanChooseDeveloperModels && availableModels.Count > 0;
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
            var preferred = row.Stage switch
            {
                "transcript" => new[] { "gemini-3.5-transcribe" },
                "tts_audio" => new[] { "gemini-3.8-flash-lite-tts", "gemini-3.8-flash-tts", "gemini-3.1-flash-tts-preview", "gemini-2.5-flash-preview-tts" },
                _ => Array.Empty<string>()
            };
            selector.SelectedItem = choices.FirstOrDefault(option => option.Id == current)
                ?? choices.FirstOrDefault(option => option.Id == inherited)
                ?? preferred.Concat(new[] { "gemini-3.8-flash", "gemini-3.5-flash", "gemini-2.5-flash" })
                    .Select(id => choices.FirstOrDefault(option => option.Id == id)).FirstOrDefault(option => option != null)
                ?? choices.FirstOrDefault();
            selector.PlaceholderText = choices.Count == 0 ? "No suitable models available" : "Choose a model";

        }
    }

    private static string CreditModelKey(VertexModelRow row) => row.Stage != "tts_audio"
        ? "analysis.gemini." + row.Id
        : row.Id == "tts_audio" ? "narration.gemini.model" : "narration.gemini.model.youtube";

    private (string Id, string Label)[] CreditModelOptions(VertexModelRow row)
    {
        var models = row.Stage switch
        {
            "tts_audio" => model.CreditNarrationOptions("gemini")?.Models ?? [],
            "transcript" => model.CreditTranscriptionOptions,
            _ => model.CreditAnalysisOptions("gemini")
        };
        return models.Select(id => (id,id)).ToArray();
    }

    private void TrackCreditChoices(FrameworkElement control, Action refresh)
    {
        System.ComponentModel.PropertyChangedEventHandler changed = (_, args) =>
        {
            if (args.PropertyName == nameof(model.BillingSummary) || args.PropertyName == nameof(model.Busy))
                refresh();
        };
        control.Loaded += (_, _) => { model.PropertyChanged += changed; refresh(); };
        control.Unloaded += (_, _) => model.PropertyChanged -= changed;
    }

    private void PopulateCreditChoice(ComboBox selector, string key, (string Id, string Label)[] options)
    {
        selector.IsEnabled = false;
        selector.Items.Clear();
        var menu = MenuAccessKeys.Create();
        foreach (var (id, label) in options)
        {
            var choice = new ComboBoxItem { Content = label, Tag = id };
            selector.Items.Add(choice);
            var action = new ToggleMenuFlyoutItem { Text = label, Icon = MenuIcons.Create(key.EndsWith(".voice", StringComparison.Ordinal) ? "Voices" : "AI") };
            action.Click += (_, _) => { if (selector.IsEnabled) selector.SelectedItem = choice; };
            menu.Opening += (_, _) => { action.IsChecked = Equals(selector.SelectedItem, choice); action.IsEnabled = selector.IsEnabled; };
            menu.Items.Add(action);
        }
        selector.ContextFlyout = menu;
        bool selectingProvider = key == "narration.provider";
        var saved = selectingProvider ? SettingsStore.ManagedNarrationProvider(draft) : SettingsStore.GetString(draft["managedSelections"]?[key]);
        selector.SelectedItem = selector.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == saved)
            ?? (selectingProvider ? null : selector.Items.FirstOrDefault());
        selector.PlaceholderText = selectingProvider && options.Length > 0 ? "Choose a voice provider" : "Unavailable";
        selector.IsEnabled = options.Length > 0 && !model.Busy;
    }

    private void StoreCreditChoice(ComboBox selector, string key)
    {
        if (!selector.IsEnabled || model.Busy || !model.BillingSignedIn || model.BillingBalanceIsStale ||
            model.BillingCredits is not { Available: > 0 } || selector.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        if (draft["managedSelections"] is not JsonObject) draft["managedSelections"] = new JsonObject();
        draft["managedSelections"]![key] = id;
    }

    private Action AddCreditChoice(StackPanel panel, string label, string key, Func<(string Id, string Label)[]> options, Action? onSelection = null)
    {
        var selector = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(selector, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(selector, "credit-" + key);
        selector.SelectionChanged += (_, _) =>
        {
            if (!selector.IsEnabled) return;
            StoreCreditChoice(selector, key);
            onSelection?.Invoke();
        };
        void Refresh() => PopulateCreditChoice(selector, key, options());
        TrackCreditChoices(selector, Refresh);
        Refresh();
        AddGeminiRow(panel, label, selector, true);
        return Refresh;
    }

    private void BuildCreditNarrationChoices(StackPanel panel, string engine)
    {
        var prefix = "narration." + engine + ".";
        Action? refreshVoice = null;
        AddCreditChoice(panel, "Model", prefix + "model", () => model.CreditNarrationOptions(engine)?.Models.Select(id => (id,id)).ToArray() ?? [], () => refreshVoice?.Invoke());
        refreshVoice = AddCreditChoice(panel, "Voice", prefix + "voice", () =>
        {
            if (model.CreditNarrationOptions(engine) is not { Models.Length: > 0 } choices) return [];
            var saved = SettingsStore.GetString(draft["managedSelections"]?[prefix + "model"]);
            var active = choices.Models.Contains(saved) ? saved : choices.Models[0];
            return choices.ForModel(active).OrderBy(voice => voice.Key, StringComparer.Ordinal).Select(voice => (voice.Key,voice.Value)).ToArray();
        });
    }

    private void AddModelSelector(StackPanel panel, VertexModelRow row)
    {
        var selector = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0, IsEnabled = false };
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
        static (int Major, int Minor, int Patch, int Alias) Rank(string id)
        {
            var version = Regex.Match(id, @"gemini-(\d+)(?:\.(\d+))?(?:\.(\d+))?");
            int Parse(Group group) => int.TryParse(group.Value, out var number) ? number : 0;
            return (Parse(version.Groups[1]), Parse(version.Groups[2]), Parse(version.Groups[3]), id.Contains("latest", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
        }
        foreach (var (row, selector) in modelSelectorRows)
        {
            var options = selector.Items.OfType<GeminiModelOption>().Where(item => availableModels.Any(available => available.Id == item.Id)).ToList();
            if (options is not { Count: > 0 }) continue;
            var latest = options.OrderByDescending(option => Rank(option.Id)).First();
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
            NavigateForSmokeTest(3);
            var key = SpeechItems<PasswordBox>(currentSectionPanel!).Single();
            model.Settings.ReadDeveloperKey = () => SettingsStore.GetString(draft["apiKey"]);
            async Task EnterKeyAsync(string value) {
                key.Password = value;
                for (var attempt = 0; attempt < 100 && SettingsStore.GetString(draft["apiKey"]) != value; attempt++)
                    await Task.Delay(10);
                if (SettingsStore.GetString(draft["apiKey"]) != value)
                    throw new InvalidOperationException("The Settings key field did not update the draft.");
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
            var ids = new[] { "gemini-3.8-flash", "gemini-3.5-transcribe", "gemini-3.8-flash-lite-tts", "gemini-image", "gemini-embedding", "gemini-live", "gemini-computer-use", "gemini-robotics", "gemini-research" };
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
                var expected = capabilityStage == "transcript" ? "gemini-3.5-transcribe" :
                    capabilityStage == "tts_audio" ? "gemini-3.8-flash-lite-tts" : "gemini-3.8-flash";
                var choices = selector.Items.OfType<GeminiModelOption>().ToList();
                if (choices.Count != 1 || choices[0].Id != expected || (selector.SelectedItem as GeminiModelOption)?.Id != expected)
                    throw new InvalidOperationException("Unsuitable Gemini model offered for " + stage);
            }
            SelectLatestModels();
            if (SettingsStore.GetString(draft["models"]?["transcript"]) != "gemini-3.5-transcribe")
                throw new InvalidOperationException("Latest model selection bypassed transcription filtering.");
            foreach (var id in new[] { "gemini-4-neon", "gemini-4-argon" })
                availableModels.Add(new GeminiModelOption(id, CleanModelName(id, id)));
            ApplyGeminiModelChoices();
            var summary = modelSelectors["summary"];
            var groupItems = summary.Items.Cast<object>().SkipWhile(item =>
                item is not ComboBoxItem { Content: TextBlock { Text: "Gemini 4" } }).Skip(1).TakeWhile(item => item is GeminiModelOption)
                .Cast<GeminiModelOption>().Select(option => option.Id);
            if (!groupItems.SequenceEqual(new[] { "gemini-4-argon", "gemini-4-neon" }) ||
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
