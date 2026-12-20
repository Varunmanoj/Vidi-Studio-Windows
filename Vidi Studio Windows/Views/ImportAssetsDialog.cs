using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Vidi_Studio_Windows.Services;
using Windows.Storage;
using Microsoft.Windows.Storage.Pickers;
using Vidi_Studio_Windows.Models;

namespace Vidi_Studio_Windows.Views;

/// <summary>Shared file selection for New Project and existing-project imports.</summary>
public sealed class ImportAssetsPicker : UserControl
{
    private readonly Window owner;
    // The main window supplies project metadata. Only the live dialog owns native pickers.
    private readonly Func<Window?> dialogWindow;
    private bool choosingFile;
    private readonly StackPanel panel = new() { Spacing = 10 };
    private readonly StackPanel textPanel = new() { Spacing = 0 };
    private FrameworkElement? originalSection;
    private readonly StackPanel audioPanel = new() { Spacing = 10 };
    private readonly StackPanel originalPanel = new() { Spacing = 10 };
    private readonly RadioButtons originalPlayback = new() { Margin = new Thickness(12, 0, 12, 12), Header = "Use original audio", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly RadioButtons originalTranscription = new() { Margin = new Thickness(12, 0, 12, 12), Header = "Transcription source", HorizontalAlignment = HorizontalAlignment.Stretch };
    private string? originalAudio, localPlaybackVideo;
    private readonly RadioButtons adTranscriptMode = new() { Header = "AD transcript type", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(12) };
    private readonly RadioButtons adAudioMode = new() { Header = "Audio type", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(12) };
    private readonly TextBlock validation = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock combineGuidance = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = .75, Margin = new Thickness(12, 0, 12, 12) };
    private string? transcript, summary, adTranscript, adAudio;
    private readonly List<Action> refreshRows = new();
    private readonly List<Action> refreshAvailability = new();
    private bool youtube;
    private bool hasSavedPlaybackVideo, hasSavedOriginalAudio;
    private bool CanChooseOriginalAudio => !hasSavedPlaybackVideo && localPlaybackVideo == null;
    private bool HasSelectedOriginalAudio => youtube && CanChooseOriginalAudio && originalAudio != null;
    private bool CanChoosePlaybackVideo => !hasSavedOriginalAudio && originalAudio == null;
    private readonly ImportScope scope;

    public event EventHandler? SelectionChanged;
    public ImportAssetSelection Selection => new(transcript, summary, adTranscript, adAudio,
        adTranscriptMode.SelectedIndex == 0 ? "narration" : "combined",
        adAudioMode.SelectedIndex == 0 ? "narration" : "fullMix",
        OriginalAudioPath: youtube && CanChooseOriginalAudio ? originalAudio : null,
        OriginalAudioPlayback: HasSelectedOriginalAudio && originalPlayback.SelectedIndex == 1,
        OriginalAudioTranscription: HasSelectedOriginalAudio && originalTranscription.SelectedIndex == 1,
        Language: (owner as MainWindow)?.SettingsProject?.SelectedLanguage, LocalPlaybackVideoPath: localPlaybackVideo);
    public bool CanCombine => adAudio != null && (!youtube || hasUsablePlaybackVideo || localPlaybackVideo != null);
    private bool hasUsablePlaybackVideo;
    public bool CanImport => Selection.HasAny && (localPlaybackVideo == null || CanChoosePlaybackVideo);

    public ImportAssetsPicker(Window owner, Func<Window?> dialogWindow, ImportScope scope = ImportScope.All, double width = 640, bool showOriginal = true, bool iconOnlyRemoval = false)
    {
        this.owner = owner;
        this.dialogWindow = dialogWindow;
        this.scope = scope;
        Width = width;
        Content = panel;
        if (showOriginal && (scope is ImportScope.All or ImportScope.OriginalAudio))
        {
            originalPanel.Children.Add(Row("", new[] { ".wav", ".mp3", ".m4a", ".aac", ".flac" }, () => originalAudio, value => originalAudio = value,
                chooseTitle: "Choose Audio File…", clearTitle: "Remove Selection", emptyName: "No original audio file selected", iconOnlyRemoval: iconOnlyRemoval,
                canChoose: () => CanChooseOriginalAudio, blockedMessage: () => hasSavedPlaybackVideo
                    ? "Remove the local playback video to import original audio." : "Clear the local playback video selection to choose audio."));
            AddSourceChoices(originalPlayback, "original-audio-playback", "Keep YouTube playback audio", "Play the imported audio");
            AddSourceChoices(originalTranscription, "original-audio-transcription", "YouTube video", "Chosen original audio file");
            originalPanel.Children.Add(originalPlayback);
            originalPanel.Children.Add(originalTranscription);
            originalSection = Section("Original audio (optional)", originalPanel);
            panel.Children.Add(originalSection);
            originalPlayback.SelectionChanged += (_, _) => UpdateState();
            originalTranscription.SelectionChanged += (_, _) => UpdateState();
        }
        if (scope is ImportScope.All or ImportScope.Transcript)
            textPanel.Children.Add(Row("Transcript", new[] { ".srt", ".vtt", ".txt" }, () => transcript, value => transcript = value));
        if (scope is ImportScope.All or ImportScope.Summary)
            textPanel.Children.Add(Row("Summary", new[] { ".md", ".markdown", ".txt" }, () => summary, value => summary = value));
        if (scope is ImportScope.All or ImportScope.Descriptions)
        {
            textPanel.Children.Add(Row("AD transcript", new[] { ".srt", ".vtt", ".txt" }, () => adTranscript, value => adTranscript = value));
            AddMode(adTranscriptMode, "AD narration only", "Dialogue + AD combined");
            ToolTipService.SetToolTip(adTranscriptMode, "Choose editable descriptions or one combined caption track");
            AutomationProperties.SetName(adTranscriptMode, "AD transcript type");
            textPanel.Children.Add(adTranscriptMode);
        }
        if (textPanel.Children.Count > 0) panel.Children.Add(Section("Text assets", textPanel));
        if (scope is ImportScope.All or ImportScope.ADAudio)
        {
            audioPanel.Children.Add(Row("AD audio", new[] { ".wav", ".mp3", ".m4a", ".aac", ".flac" }, () => adAudio, value => adAudio = value));
            AddMode(adAudioMode, "AD narration audio only", "Full AD mix");
            ToolTipService.SetToolTip(adAudioMode, "Choose narration-only audio or a full AD mix");
            AutomationProperties.SetName(adAudioMode, "Audio type");
            audioPanel.Children.Add(adAudioMode);
            audioPanel.Children.Add(combineGuidance);
            panel.Children.Add(Section("AD audio", audioPanel));
        }
        panel.Children.Add(validation);
        adTranscriptMode.SelectionChanged += (_, _) => UpdateState();
        adAudioMode.SelectionChanged += (_, _) => UpdateState();
        UpdateState();
    }

    private static FrameworkElement Section(string title, UIElement content, bool showHeading = true)
    {
        var heading = new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(2, 8, 0, 2) };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        var section = new StackPanel { Spacing = 6 };
        if (showHeading) section.Children.Add(heading);
        var card = (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' CornerRadius='8' BorderThickness='1' Background='{ThemeResource CardBackgroundFillColorDefaultBrush}' BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}'/>");
        card.Padding = content is ComboBox ? new Thickness(12) : new Thickness(0);
        card.Child = content;
        section.Children.Add(card);
        return section;
    }

    private void AddSourceChoices(RadioButtons box, string id, string youtubeTitle, string fileTitle)
    {
        AddMode(box, youtubeTitle, fileTitle);
        AutomationProperties.SetAutomationId(box, id);
        AutomationProperties.SetName(box, (string)box.Header);
        var menu = MenuAccessKeys.Create();
        foreach (var (label, index) in new[] { (youtubeTitle, 0), (fileTitle, 1) })
        {
            var item = new ToggleMenuFlyoutItem { Text = label, Icon = new SymbolIcon(index == 0 ? Symbol.Video : Symbol.Audio) };
            menu.Opening += (_, _) => { item.IsEnabled = HasSelectedOriginalAudio; item.IsChecked = box.SelectedIndex == index; };
            item.Click += (_, _) => {
                if (HasSelectedOriginalAudio) box.SelectedIndex = index;
                item.IsChecked = box.SelectedIndex == index;
            };
            menu.Items.Add(item);
        }
        box.ContextFlyout = menu;
    }

    private static void AddMode(RadioButtons box, params string[] options)
    {
        var group = Guid.NewGuid().ToString("N");
        foreach (var option in options) {
            var index = box.Items.Count;
            var choice = new RadioButton { GroupName = group, Content = new TextBlock { Text = option, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 } };
            AutomationProperties.SetName(choice, option);
            choice.Checked += (_, _) => { if (box.SelectedIndex != index) box.SelectedIndex = index; };
            box.Items.Add(choice);
        }
        box.SelectedIndex = 0;
    }

    public void SetContext(bool isYouTube, bool transcriptExists)
    {
        youtube = isYouTube;
        audioPanel.Visibility = Visibility.Visible;
        UpdateState();
    }

    public void EnableLocalPlaybackVideo(StudioProject project)
    {
        hasUsablePlaybackVideo = project.HasVideoExportSource;
        hasSavedPlaybackVideo = project.YouTubePlaybackVideo != null;
        hasSavedOriginalAudio = project.OriginalAudio != null;
        UpdateState();
        if (!project.IsYouTube || scope != ImportScope.All) return;
        var row = Row("", Array.Empty<string>(), () => localPlaybackVideo, value => localPlaybackVideo = value,
            chooseTitle: "Choose Local Playback Video…", clearTitle: "Clear Local Playback Video Selection",
            savedName: project.YouTubePlaybackVideo?.SourceName, pickFile: NewProjectDialog.PickVideoAsync,
            canChoose: () => CanChoosePlaybackVideo, blockedMessage: () => hasSavedOriginalAudio
                ? "Remove the original audio file to choose a video." : "Clear the original audio selection to choose a video.");
        panel.Children.Insert(0, Section("Local playback video", row));
        UpdateState();
    }


    private void UpdateState()
    {
        if (originalSection != null)
            originalSection.Visibility = youtube ? Visibility.Visible : Visibility.Collapsed;
        foreach (var refresh in refreshAvailability) refresh();
        combineGuidance.Text = "Combine: selectable Original Audio and Audio Description tracks.";
        adTranscriptMode.Visibility = adTranscript != null ? Visibility.Visible : Visibility.Collapsed;
        combineGuidance.Visibility = CanCombine ? Visibility.Visible : Visibility.Collapsed;
        adAudioMode.Visibility = adAudio != null ? Visibility.Visible : Visibility.Collapsed;
        originalPlayback.Visibility = originalTranscription.Visibility = HasSelectedOriginalAudio ? Visibility.Visible : Visibility.Collapsed;
        if (originalAudio == null && originalPlayback.Items.Count > 0)
        {
            if (originalPlayback.SelectedIndex != 0) originalPlayback.SelectedIndex = 0;
            if (originalTranscription.SelectedIndex != 0) originalTranscription.SelectedIndex = 0;
        }
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private Border Row(string label, string[] extensions, Func<string?> get, Action<string?> set,
        string? chooseTitle = null, string? clearTitle = null, string? savedName = null, Func<Window, Task<StorageFile?>>? pickFile = null,
        Func<bool>? canChoose = null, Func<string>? blockedMessage = null, string? emptyName = null, bool iconOnlyRemoval = false)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = new TextBlock { MaxWidth = 220, Text = savedName ?? (chooseTitle == null ? "None" : "No file selected"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var choose = new Button { Content = chooseTitle ?? "Choose…", Padding = new Thickness(8, 4, 8, 4) };
        var remove = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Visibility = Visibility.Collapsed, Padding = new Thickness(7) };
        if (emptyName != null)
        {
            AutomationProperties.SetAutomationId(choose, "choose-original-audio");
            AutomationProperties.SetAutomationId(remove, "clear-original-audio");
            if (!iconOnlyRemoval) remove.Content = clearTitle;
        }
        ToolTipService.SetToolTip(choose, chooseTitle ?? "Choose a " + label.ToLowerInvariant() + " file");
        AutomationProperties.SetName(choose, chooseTitle ?? "Choose " + label);
        ToolTipService.SetToolTip(remove, clearTitle ?? "Remove selected " + label.ToLowerInvariant());
        AutomationProperties.SetName(remove, clearTitle ?? "Remove selected " + label.ToLowerInvariant());
        MenuFlyoutItem? chooseItem = null, clearItem = null;
        void RefreshAvailability()
        {
            var allowed = canChoose?.Invoke() != false;
            choose.IsEnabled = allowed;
            if (chooseItem != null) chooseItem.IsEnabled = allowed;
            var message = allowed ? null : blockedMessage?.Invoke();
            var path = get();
            name.Text = path == null ? message ?? savedName ?? emptyName ?? (chooseTitle == null ? "None" : "No file selected") : Path.GetFileName(path);
            ToolTipService.SetToolTip(name, path ?? message ?? savedName ?? "No file selected");
        }
        void Refresh()
        {
            var path = get();
            RefreshAvailability();
            remove.Visibility = path == null ? Visibility.Collapsed : Visibility.Visible;
            if (clearItem != null) clearItem.Visibility = remove.Visibility;
            UpdateState();
        }
        async Task ChooseFileAsync()
        {
            if (choosingFile || canChoose?.Invoke() == false || dialogWindow() is not { } pickerOwner) return;
            bool StillOpen() => choose.IsLoaded && dialogWindow() == pickerOwner;
            choosingFile = true;
            try
            {
                string? path;
                if (pickFile != null) path = (await pickFile(pickerOwner))?.Path;
                else
                {
                    var picker = new FileOpenPicker(pickerOwner.AppWindow.Id);
                    foreach (var extension in extensions) picker.FileTypeFilter.Add(extension);
                    path = (await picker.PickSingleFileAsync())?.Path;
                }
                if (!StillOpen() || string.IsNullOrWhiteSpace(path) || canChoose?.Invoke() == false) return;
                set(path);
                Refresh();
            }
            catch (Exception ex)
            {
                if (!StillOpen()) return;
                validation.Text = "The file chooser could not open: " + ex.Message;
                validation.Visibility = Visibility.Visible;
            }
            finally
            {
                choosingFile = false;
                if (StillOpen()) choose.Focus(FocusState.Programmatic);
            }
        }
        choose.Click += async (_, _) => await ChooseFileAsync();
        void ClearSelection()
        {
            if (get() == null) return;
            set(null);
            Refresh();
        }
        remove.Click += (_, _) => ClearSelection();
        refreshRows.Add(Refresh);
        if (canChoose != null) refreshAvailability.Add(RefreshAvailability);
        if (label.Length > 0) grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(name, label.Length == 0 ? 0 : 1); grid.Children.Add(name);
        Grid.SetColumn(choose, 2); grid.Children.Add(choose);
        Grid.SetColumn(remove, 3); grid.Children.Add(remove);
        var row = (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Padding='12,10' BorderThickness='0,0,0,1' BorderBrush='{ThemeResource DividerStrokeColorDefaultBrush}'/>");
        row.Child = grid;
        if (chooseTitle != null && clearTitle != null)
        {
            chooseItem = new MenuFlyoutItem { Text = chooseTitle, Icon = MenuIcons.Create(emptyName == null ? "choose-playback-video" : "Import original audio") };
            chooseItem.Click += async (_, _) => await ChooseFileAsync();
            clearItem = new MenuFlyoutItem { Text = clearTitle, Icon = MenuIcons.Create(clearTitle), Visibility = Visibility.Collapsed };
            clearItem.Click += (_, _) => ClearSelection();
            row.ContextFlyout = new MenuFlyout { Items = { chooseItem, clearItem } };
        }
        return row;
    }

#if DEBUG
    internal void VerifyOriginalAudioForSmokeTest(Func<ImportAssetSelection> read)
    {
        if (dialogWindow() is not { } host || host == owner || host.Content.XamlRoot != XamlRoot)
            throw new InvalidOperationException("The original audio picker must belong to the visible New Project window.");
        bool Visible(bool selected) => new[] { originalPlayback, originalTranscription }.All(box =>
            box.Visibility == (selected ? Visibility.Visible : Visibility.Collapsed) &&
            box.ContextFlyout is MenuFlyout menu && menu.Items.Count == 2 &&
            menu.Items.OfType<ToggleMenuFlyoutItem>().Count(item => item.Icon != null) == 2);
        if (!Visible(false) || read().OriginalAudioPath != null)
            throw new InvalidOperationException("Source choices appeared before original audio was selected.");
        try
        {
            SetFilesForSmokeTest(new ImportAssetSelection(OriginalAudioPath: "original.wav"));
            var row = originalPanel.Children.OfType<Border>().Single();
            var remove = ((Grid)row.Child).Children.OfType<Button>().Single(button =>
                AutomationProperties.GetAutomationId(button) == "clear-original-audio");
            if (remove.Content is not FontIcon { Glyph: "\uE711" } || remove.Visibility != Visibility.Visible ||
                AutomationProperties.GetName(remove) != "Remove Selection" ||
                ToolTipService.GetToolTip(remove) as string != "Remove Selection" ||
                row.ContextFlyout is not MenuFlyout audioMenu || !audioMenu.Items.OfType<MenuFlyoutItem>().Any(item =>
                    item.Icon != null && item.Text == "Remove Selection" && item.Visibility == Visibility.Visible))
                throw new InvalidOperationException("Original audio needs a named X button and a labeled menu action.");
            if (!Visible(true) || originalPlayback.SelectedIndex != 0 || originalTranscription.SelectedIndex != 0)
                throw new InvalidOperationException("Original audio must default to YouTube for playback and transcription.");
            foreach (var playback in new[] { 0, 1 })
                foreach (var transcription in new[] { 0, 1 })
                {
                    originalPlayback.SelectedIndex = playback;
                    originalTranscription.SelectedIndex = transcription;
                    var result = read();
                    if (result.OriginalAudioPath != "original.wav" || result.OriginalAudioPlayback != (playback == 1) ||
                        result.OriginalAudioTranscription != (transcription == 1))
                        throw new InvalidOperationException("Original audio playback and transcription must be independent.");
                }
            originalAudio = null;
            UpdateState();
            if (!Visible(false) || originalPlayback.SelectedIndex != 0 || originalTranscription.SelectedIndex != 0 ||
                read().OriginalAudioPlayback || read().OriginalAudioTranscription)
                throw new InvalidOperationException("Removing original audio must hide and reset both routes.");
        }
        finally { SetFilesForSmokeTest(new ImportAssetSelection()); }
    }

    internal void VerifyPlaybackSelectionForSmokeTest()
    {
        var section = panel.Children.OfType<StackPanel>().Single(item => item.Children.OfType<TextBlock>()
            .Any(heading => heading.Text == "Local playback video"));
        var row = (Border)section.Children.OfType<Border>().Single().Child;
        var actions = (MenuFlyout)row.ContextFlyout;
        var videoChooser = ((Grid)row.Child).Children.OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == "Choose Local Playback Video…");
        var audioChooser = originalPanel.Children.OfType<Border>().Select(item => item.Child).OfType<Grid>()
            .SelectMany(item => item.Children.OfType<Button>()).Single(button => AutomationProperties.GetName(button) == "Choose Audio File…");
        if (!ReferenceEquals(panel.Children[0], section) || CanImport ||
            !videoChooser.IsEnabled || !audioChooser.IsEnabled ||
            actions.Items.Count != 2 || actions.Items[1].Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Import Existing Assets is missing the scoped playback picker and actions.");
        try
        {
            SetFilesForSmokeTest(new ImportAssetSelection(LocalPlaybackVideoPath: "matching.mp4"));
            if (!CanImport || Selection.LocalPlaybackVideoPath != "matching.mp4" ||
                audioChooser.IsEnabled || actions.Items[1].Visibility != Visibility.Visible)
                throw new InvalidOperationException("The staged local video did not enable Import and disable original audio selection.");
            SetFilesForSmokeTest(new ImportAssetSelection(OriginalAudioPath: "original.wav"));
            if (!CanImport || !audioChooser.IsEnabled || videoChooser.IsEnabled || ((MenuFlyoutItem)actions.Items[0]).IsEnabled)
                throw new InvalidOperationException("Staging original audio left a playback file chooser enabled.");
        }
        finally { SetFilesForSmokeTest(new ImportAssetSelection()); }
        if (CanImport || !audioChooser.IsEnabled || !videoChooser.IsEnabled)
            throw new InvalidOperationException("Clearing the staged files did not restore both choosers.");
    }

    internal async Task VerifyGroupedLayoutForSmokeTestAsync()
    {
        var before = Selection;
        var sections = panel.Children.OfType<StackPanel>().Where(child => child.Visibility == Visibility.Visible).ToArray();
        var titles = sections.Select(section => section.Children.OfType<TextBlock>().SingleOrDefault() ??
            ((Grid)section.Children.OfType<Border>().Single().Child).Children.OfType<TextBlock>().Single()).ToArray();
        if (!titles.Select(title => title.Text).SequenceEqual(new[] { "Text assets", "AD audio" }) ||
            titles.Any(title => AutomationProperties.GetHeadingLevel(title) != Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2) ||
            adTranscriptMode.Visibility != Visibility.Collapsed || adAudioMode.Visibility != Visibility.Collapsed || combineGuidance.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Empty import should expose grouped headings and no inactive type choices or combine text.");
        if (panel.Children.OfType<ComboBox>().Any(c => AutomationProperties.GetName(c) == "Language"))
            throw new InvalidOperationException("Imports must inherit the project language without another language picker.");
        try
        {
            SetFilesForSmokeTest(new ImportAssetSelection(TranscriptPath: "dialogue.srt", ADTranscriptPath: "description.srt", ADAudioPath: "narration.wav"));
            await Task.Delay(100); UpdateLayout();
            if (adTranscriptMode.Visibility != Visibility.Visible || adAudioMode.Visibility != Visibility.Visible || combineGuidance.Visibility != Visibility.Visible ||
                combineGuidance.Text != "Combine: selectable Original Audio and Audio Description tracks.")
                throw new InvalidOperationException("Type choices and concise language-neutral combine outcome must follow file selection.");
            foreach (var group in new[] { adTranscriptMode, adAudioMode })
            {
                if (group.ContainerFromIndex(1) is not RadioButton choice ||
                    Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(choice)?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.SelectionItem)
                    is not Microsoft.UI.Xaml.Automation.Provider.ISelectionItemProvider provider)
                    throw new InvalidOperationException("Import type choice must expose native radio selection semantics.");
                provider.Select();
            }
            if (Selection.ADTranscriptMode != "combined" || Selection.ADAudioMode != "fullMix")
                throw new InvalidOperationException("Native radio choices did not preserve import modes.");
        }
        finally { SetFilesForSmokeTest(before); }
    }

    internal void SetFilesForSmokeTest(ImportAssetSelection selection)
    {
        transcript = selection.TranscriptPath; summary = selection.SummaryPath;
        adTranscript = selection.ADTranscriptPath; adAudio = selection.ADAudioPath;
        originalAudio = selection.OriginalAudioPath;
        if (originalPlayback.Items.Count > 0)
        {
            originalPlayback.SelectedIndex = selection.OriginalAudioPlayback ? 1 : 0;
            originalTranscription.SelectedIndex = selection.OriginalAudioTranscription ? 1 : 0;
        }
        localPlaybackVideo = selection.LocalPlaybackVideoPath;
        adTranscriptMode.SelectedIndex = selection.ADTranscriptMode == "narration" ? 0 : 1;
        adAudioMode.SelectedIndex = selection.ADAudioMode == "narration" ? 0 : 1;
        foreach (var refresh in refreshRows) refresh();
        UpdateState();
    }
#endif
}

public sealed class ImportAssetsDialog : ContentDialog
{
    private readonly ImportAssetsPicker picker;
    internal Window? CompanionWindow { get; set; }
    public ImportAssetSelection Selection => picker.Selection;
    public bool CombineRequested { get; private set; }

    public ImportAssetsDialog(Window owner, StudioProject project, ImportScope scope = ImportScope.All)
    {
        Title = scope switch { ImportScope.Transcript => "Import Transcript", ImportScope.Summary => "Import Summary", ImportScope.Descriptions => "Import Descriptions", ImportScope.OriginalAudio => "Import Original Audio", ImportScope.ADAudio => "Import AD Audio", _ => "Import Existing Assets" };
        PrimaryButtonText = "Import"; CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        Width = MaxWidth = 740;
        Resources["ContentDialogMaxWidth"] = 740d;
        picker = new ImportAssetsPicker(owner, () => CompanionWindow, scope);
        picker.SetContext(project.IsYouTube, project.Transcript.Count > 0);
        picker.EnableLocalPlaybackVideo(project);
        picker.SelectionChanged += (_, _) => UpdateState();
        var panel = new StackPanel { Spacing = 14, Width = 640 };
        panel.Children.Add(new TextBlock { Text = project.Name, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = .75 });
        panel.Children.Add(picker);
        Content = new ScrollViewer { Content = panel, MaxHeight = 600, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        PrimaryButtonClick += (_, args) => args.Cancel = !picker.CanImport;
        SecondaryButtonClick += (_, args) => { args.Cancel = !picker.CanCombine || !picker.CanImport; CombineRequested = !args.Cancel; };
        UpdateState();
    }

#if DEBUG
    internal Task VerifyGroupedLayoutForSmokeTestAsync() => picker.VerifyGroupedLayoutForSmokeTestAsync();
    internal void VerifyPlaybackSelectionForSmokeTest() => picker.VerifyPlaybackSelectionForSmokeTest();
#endif


    private void UpdateState()
    {
        IsPrimaryButtonEnabled = picker.CanImport;
        SecondaryButtonText = picker.CanCombine ? "Import & Combine" : "";
        IsSecondaryButtonEnabled = picker.CanImport;
    }
}
