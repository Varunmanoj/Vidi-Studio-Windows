using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using Vidi_Studio_Windows.Models;
using Vidi_Studio_Windows.Services;
using Vidi_Studio_Windows.ViewModels;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Pickers;
using Windows.System;

namespace Vidi_Studio_Windows;

public sealed partial class MainWindow : Window
{
    public StudioViewModel Model { get; } = new();
    private readonly MediaPlayer video = new();
    private readonly MediaPlayer speech = new();
    private readonly MediaPlayer narrationPlayer = new();
    private readonly SummaryReadback readback;
    private readonly OnDeviceNarrator onDeviceNarrator;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer integrityTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private bool updatingPosition;
    private string? loadedProject;
    private string? loadedPlaybackSource;
    private double youtubePlaybackPosition;
    private double? pendingYouTubePlaybackSeek;
    private bool youtubePlaybackDetachedForChange;
    private double? analysisCopyReplacementPosition;
    private bool videoPlaybackFailed;
    private bool VideoTransportAvailable => Model.Project is { CanPlayVideo: true } && !youtubePlaybackDetachedForChange && analysisCopyReplacementPosition == null && !videoPlaybackFailed;
    private string? activeCue;
    private bool applyingProjectPlaybackPreferences;
    private double youtubePosition;
    private bool youtubePlaying;
    private bool wasPlaying;
    private bool youtubePolling;
    private bool youtubeMetadataUpdating;
    private bool ready;
    private bool windowClosed;
    private readonly bool openedAsEditor;
    private readonly string? initialProjectFolder;
    private readonly TaskCompletionSource<bool> windowReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Segment? highlightedSegment;
    private Segment? previewingSegment;
    private readonly HashSet<Segment> activeSegmentRows = new();
    private bool timelineVisible = true;
    private bool timelineScrubbing;
    private bool playheadDragging;
    private bool fullScreenVideo;
    private Microsoft.UI.Windowing.OverlappedPresenter? windowedPresenter;
    private bool windowedPresenterMaximized;
    private Grid? previewFullScreenParent;
    private int previewFullScreenIndex;
    private int previewFullScreenRow;
    private int previewFullScreenRowSpan;
    private int previewFullScreenColumn;
    private int previewFullScreenColumnSpan;
    private double previewFullScreenHeight;
    private HorizontalAlignment previewFullScreenHorizontalAlignment;
    private VerticalAlignment previewFullScreenVerticalAlignment;
    private Visibility previewFullScreenVisibility;
    private readonly Dictionary<UIElement, Visibility> fullScreenHidden = new();
    private Button? fullScreenExitButton;
    private Views.SettingsDialog? openSettings { get => App.SharedSettingsWindow; set => App.SharedSettingsWindow = value; }
    internal bool IsProjectLibrary => !openedAsEditor && !desktopEditorVisible && !windowClosed;
    internal StudioProject? SettingsProject => desktopEditorVisible ? Model.Project : null;
    private double Position => Model.Project switch
    {
        { UsesYouTubePlayer: true } => youtubePosition,
        { IsYouTube: true } project => pendingYouTubePlaybackSeek ??
            (loadedPlaybackSource == null || youtubePlaybackDetachedForChange ? youtubePlaybackPosition :
                Math.Min(video.PlaybackSession.Position.TotalSeconds, project.Duration)),
        _ => video.PlaybackSession.Position.TotalSeconds
    };
    public MainWindow(string? folder = null)
    {
        openedAsEditor = folder != null;
        initialProjectFolder = folder == null ? null : ProjectFolderIdentity.Normalize(folder);
        readback = new SummaryReadback(Model.Engine, Model.Settings);
        onDeviceNarrator = new OnDeviceNarrator(Model.Settings, Model.Engine);
        onDeviceNarrator.Failed += message => Model.ReportStatus(message);
        InitializeComponent();
        InitializeEditorShortcutTooltips();
        Model.ConfirmCloudAction = Confirm;
        Model.ConfirmRegeneration = ConfirmRegenerationAsync;
        Model.ChooseLargeVideoAction = ChooseLargeVideoActionAsync;
        Root.SizeChanged += (_, _) => UpdateNoticeViewport();
        EditorWorkspace.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => UpdateNoticeViewport());
        EditorSearch.TextChanging += (_, _) => UpdateEditorSearch();
        ProjectSplitView.RegisterPropertyChangedCallback(SplitView.IsPaneOpenProperty, (_, _) => SyncPanelVisibilityToggles());
        InspectorSplitView.RegisterPropertyChangedCallback(SplitView.IsPaneOpenProperty, (_, _) => SyncPanelVisibilityToggles());
        InitializeLanguageFilters();
        InitializeInspectorSections();
        InitializeADAudioReadiness();
        var projectSettingsContext = Vidi_Studio_Windows.Views.MenuAccessKeys.Create();
        var projectSettingsItem = new MenuFlyoutItem { Text = "Open Project Settings…", Tag = "project-settings", Icon = DesktopCommandIcon("project-settings") };
        projectSettingsItem.Click += async (_, _) => await RunDesktopCommandAsync("project-settings");
        var copyToItem = new MenuFlyoutItem { Text = "Copy and Translate…", Tag = "copy-to", Icon = Views.MenuIcons.Create("Copy") };
        copyToItem.Click += async (_, _) => await RunDesktopCommandAsync("copy-to");
        projectSettingsContext.Items.Add(copyToItem);
        projectSettingsContext.Opening += (_, _) => {
            copyToItem.Visibility = desktopEditorVisible && EditorCommandVisible("copy-to") ? Visibility.Visible : Visibility.Collapsed;
            copyToItem.IsEnabled = CanRunDesktopCommand("copy-to");
        };
        projectSettingsContext.Items.Add(projectSettingsItem);
        projectSettingsContext.Opening += (_, _) => projectSettingsItem.IsEnabled = CanRunDesktopCommand("project-settings");
        AssignMenuAccessKeys(projectSettingsContext.Items);
        EditorWorkspace.ContextFlyout = projectSettingsContext;
        SummaryPlayButton.ContextFlyout = SummaryReadingMenu();

        InitializeSummaryOriginOptions();
        SummaryProvenance.SelectionChanged += (_, _) => UpdateLanguageControlStates();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        Views.WindowAppearance.ApplyMaterial(this);
        ActiveExports.Observe(Model, this, () => !SharedVideoRing.IsActive);
        Model.PropertyChanged += UpdateStatusFooter;
        DeletionActivity.Changed += DeletionActivityChanged;
        CloudImportActivity.Changed += DeletionActivityChanged;
        Model.ConnectivityNotification += ShowConnectivityNoticeAsync;
        Views.WindowAppearance.ApplyIcon(this);
        App.ThemeChanged += ApplyThemeFromApp;
        BuildMenus();
        ProjectPlaybackPreferences.Changed += ReceiveProjectPlaybackPreference;
        UpdateEditorProjectButtons();
        var fullScreenEscape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        fullScreenEscape.Invoked += (_, args) =>
        {
            if (!fullScreenVideo) return;
            ExitFullScreenVideo();
            args.Handled = true;
        };
        Root.KeyboardAccelerators.Add(fullScreenEscape);
        video.PlaybackSession.PlaybackStateChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!windowClosed) UpdatePlaybackControls();
        });
        ChoosePrivatePlaybackVideo.Click += async (_, _) => await RunDesktopCommandAsync("choose-playback-video");
        video.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (windowClosed || pendingYouTubePlaybackSeek is not { } target ||
                (Model.Project is not { IsYouTube: true, LocalYouTubePlaybackPath: not null } && Model.Project?.AnalysisCopy == null)) return;
            pendingYouTubePlaybackSeek = null;
            if (target > 0) video.PlaybackSession.Position = TimeSpan.FromSeconds(target);
        });
        video.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!windowClosed && Model.Project?.UsesYouTubePlayer != true)
            {
                videoPlaybackFailed = true;
                UpdatePlaybackControls();
                UpdateDesktopMenuStates();
            }
        });
        video.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (windowClosed) return;
            videoPlaybackStarted = false;
            UpdatePlaybackControls();
        });
        speech.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(ClearSegmentPreview);
        InitializePresentation();
        UpdateApiKeyUi();
        Root.ActualThemeChanged += (_, _) => UpdateTitleBarTheme(Root.ActualTheme);
        readback.SentenceChanged += sentence => DispatcherQueue.TryEnqueue(() => { ReadbackSentence.Text = sentence; HighlightReadbackSentence(sentence); });
        readback.WordChanged += (start, length) => DispatcherQueue.TryEnqueue(() => HighlightReadbackWord(start, length));
        readback.StateChanged += _ => DispatcherQueue.TryEnqueue(UpdateSummaryControls);
        if (!openedAsEditor && AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter) presenter.Maximize();
        Player.SetMediaPlayer(video);
        InitializeOriginalAudio();
        // Any saved project change or a newly started video ends summary playback.
        Model.ProjectReloaded += (_, _) => { readback.Stop(); RefreshProject(); };
        timer.Tick += Timer_Tick;
        timer.Start();
        integrityTimer.Tick += (_, _) => RefreshProjectIntegrity();
        integrityTimer.Start();
        ConnectivityService.Shared.Changed += ConnectivityChanged;
        Activated += (_, args) => {
            searchAnnouncementWindowActive = args.WindowActivationState != WindowActivationState.Deactivated;
            ConnectivityService.Shared.Active = args.WindowActivationState != WindowActivationState.Deactivated;
            if (ConnectivityService.Shared.Active) {
                ConnectivityService.Shared.Check();
                QueueGenerationAnnouncement();
            }
            if (ready) RefreshProjectIntegrity();
        };
        Closed += (_, _) =>
        {
            DeletionActivity.Changed -= DeletionActivityChanged;
            CloudImportActivity.Changed -= DeletionActivityChanged;
            windowClosed = true;
            windowReady.TrySetResult(false);
            ready = false;
            ConnectivityService.Shared.Changed -= ConnectivityChanged;
            if (fullScreenVideo) { try { ExitFullScreenVideo(); } catch (Exception ex) { Model.Engine.Log(ex.ToString()); } }
            App.ThemeChanged -= ApplyThemeFromApp;
            ProjectPlaybackPreferences.Changed -= ReceiveProjectPlaybackPreference;
            ActiveExports.Detach();
            Model.PropertyChanged -= UpdateStatusFooter;
            Model.ConnectivityNotification -= ShowConnectivityNoticeAsync;
            Model.Cancel(); timer.Stop(); integrityTimer.Stop();
            foreach (var cleanup in new Action[] { () => Player.SetMediaPlayer(null), video.Dispose, speech.Dispose, narrationPlayer.Dispose, originalAudioPlayer.Dispose, indicationPlayer.Dispose, onDeviceNarrator.Dispose, readback.Dispose,
                () => { if (YouTubePlayer.CoreWebView2 != null) YouTubePlayer.Close(); } })
            {
                try { cleanup(); } catch (Exception ex) { Model.Engine.Log(ex.ToString()); }
            }
        };
        Root.Loaded += async (_, _) =>
        {
            ready = true;
            Model.Reload();
            ApplyTheme();
            ApplyPreviewVisibility(Model.Settings.Get("showPreview", "true") != "false");
            ThumbnailImagesRow.Visibility = Model.Settings.Get("thumbnailImagesVisible", "false") == "true" ? Visibility.Visible : Visibility.Collapsed;
            YouTubeService.ExpireCaches(Model.Settings.Get("libraryPath"));
            if (folder != null)
            {
                try
                {
                    Model.Open(folder);
                    if (!await ShowEditorAsync())
                    {
                        windowReady.TrySetResult(false);
                        if (!windowClosed) Close();
                        return;
                    }
                }
                catch (Exception ex)
                {
                    windowReady.TrySetResult(false);
                    if (!windowClosed)
                    {
                        try { await ShowError(ex); }
                        finally { if (!windowClosed) Close(); }
                    }
                    return;
                }
            }
            if (Model.Settings.Get("projectPresentation") == "grid") ToggleGrid_Click(this, new RoutedEventArgs());
            UpdateApiKeyUi();
            UpdateSectionOverlay(Model.IsAnalyzing);
            if (openedAsEditor && !windowClosed) ShowPreparedEditorWindow();
            windowReady.TrySetResult(true);
        };
#if DEBUG
        Root.Loaded += async (_, _) => { if (Environment.GetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_REPORT") is { } report && System.Threading.Interlocked.CompareExchange(ref smokeTestClaimed, 1, 0) == 0) await RunSmokeTestAsync(report); };
#endif
    }

    private void ShowPreparedEditorWindow()
    {
        // Arrange the editor at its maximized size before either native window call can show it.
        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).WorkArea;
        var scale = Root.XamlRoot.RasterizationScale;
        var size = new Windows.Foundation.Size(area.Width / scale, area.Height / scale);
        Root.Measure(size);
        Root.Arrange(new Windows.Foundation.Rect(0, 0, size.Width, size.Height));
        Root.UpdateLayout();
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter) presenter.Maximize();
        Activate();
    }
    private void AddShortcut(VirtualKey key, VirtualKeyModifiers modifiers, RoutedEventHandler handler, Func<bool>? canExecute = null)
    {
        var shortcut = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        shortcut.Invoked += (_, e) =>
        {
            if ((!Model.Idle && !(key == VirtualKey.F && modifiers == VirtualKeyModifiers.Control)) || canExecute?.Invoke() == false) { e.Handled = false; return; }
            handler(this, new RoutedEventArgs()); e.Handled = true;
        };
        Root.KeyboardAccelerators.Add(shortcut);
    }
    private void UpdateStatusFooter(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Model.HasApiKey) or nameof(Model.ActiveAIProcessing) or nameof(Model.ProcessingSection) or nameof(Model.Project) or nameof(Model.Busy))
            UpdateInspectorAIProcessing();
        if (e.PropertyName == nameof(Model.ProjectFilterAIProviders)) UpdateDesktopMenuStates();
        if (e.PropertyName == nameof(Model.ProjectFilterLanguages)) { RefreshLanguageFilters(); UpdateDesktopMenuStates(); }
        if (e.PropertyName is nameof(Model.Busy) or nameof(Model.Idle) or nameof(Model.IsAnalyzing)
            or nameof(Model.IsSynthesizingNarration) or nameof(Model.NarratingSegmentId)
            or nameof(Model.NarratingSegmentIndex) or nameof(Model.ActiveNarrationStatusText)
            or nameof(Model.ProcessingSection) or nameof(Model.VideoPreparation) or nameof(Model.ContentTransferProgress) or nameof(Model.Status))
            UpdateProcessingChrome();
        if (e.PropertyName is nameof(Model.Busy) or nameof(Model.HasApiKey) or nameof(Model.Idle) or nameof(Model.IsSynthesizingNarration)
            or nameof(Model.AiIssueMessage) or nameof(Model.AiProcessingBlocked) or nameof(Model.CanUseAI))
            UpdateApiKeyUi();
        if (e.PropertyName is nameof(Model.Busy) or nameof(Model.Idle) or nameof(Model.Project))
            UpdateProjectIntegrityUi();
    }
    private void DeletionActivityChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() => { if (!windowClosed) UpdateProcessingChrome(); });
    }

    private void UpdateProcessingChrome()
    {
        var deletionMessage = DeletionActivity.Message;
        var analyzing = Model.IsAnalyzing;
        var synthesizing = Model.IsSynthesizingNarration;
        var deleting = deletionMessage != null;
        var copyingPlayback = Model.Busy && Model.ContentTransferCommand == "attach-youtube-playback";
        var editorBusy = analyzing || synthesizing || deleting || copyingPlayback;
        var cloudImport = desktopEditorVisible && !editorBusy ? CloudImportActivity.Current : default;
        var importing = cloudImport.Message != null;
        StatusText.Visibility = deleting || importing ? Visibility.Collapsed : Visibility.Visible;
        var liveSetting = Model.GenerationAnnouncementStage != null
            ? AutomationLiveSetting.Off : AutomationLiveSetting.Polite;
        AutomationProperties.SetLiveSetting(StatusText, ActiveExports.IsShowingProcessing
            ? AutomationLiveSetting.Off : liveSetting);
        AutomationProperties.SetLiveSetting(SectionProcessingTitle, liveSetting);
        if (StatusRing != null)
        {
            StatusRing.IsActive = editorBusy || (importing && cloudImport.Fraction == null);
            StatusRing.Visibility = StatusRing.IsActive ? Visibility.Visible : Visibility.Collapsed;
        }
        if (StatusStageTitle != null)
        {
            StatusStageTitle.Text = deletionMessage ?? cloudImport.Message ?? (editorBusy ? Model.ProcessingStageTitle : "");
            StatusStageTitle.Visibility = editorBusy || importing ? Visibility.Visible : Visibility.Collapsed;
        }
        if (CancelProcessingButton != null)
        {
            CancelProcessingButton.Visibility = editorBusy && !deleting ? Visibility.Visible : Visibility.Collapsed;
        }
        if (InspectorNarrationProgressPanel != null)
        {
            InspectorNarrationProgressPanel.Visibility = synthesizing ? Visibility.Visible : Visibility.Collapsed;
            InspectorNarrationRing.IsActive = synthesizing;
            InspectorNarrationStatusText.Text = synthesizing ? Model.ActiveNarrationStatusText : "";
        }
        if (InspectorSynthesizeNarrationLabel != null)
        {
            InspectorSynthesizeNarrationLabel.Text = synthesizing
                ? (Model.NarratingSegmentIndex is { } idx ? $"Synthesizing AD {idx}…" : "Synthesizing…")
                : Model.Project?.AllADAudioTitle ?? "Generate All AD Audio";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(InspectorSynthesizeNarrationButton, InspectorSynthesizeNarrationLabel.Text);
        }
        if (OverviewNarrationProgressPanel != null)
        {
            OverviewNarrationProgressPanel.Visibility = synthesizing ? Visibility.Visible : Visibility.Collapsed;
            OverviewNarrationRing.IsActive = synthesizing;
            OverviewNarrationStatusText.Text = synthesizing ? Model.ActiveNarrationStatusText : "";
        }
        // Keep the editor navigable while an analysis or narration stage runs;
        // other long operations keep the previous workspace lock.
        if (EditorWorkspace != null)
        {
            EditorWorkspace.IsEnabled = Model.Idle || analyzing || synthesizing;
        }
        if (ContentTransferProgressBar != null) {
            var cloudDownload = cloudImport.Fraction;
            var copying = Model.Busy && Model.ContentTransferCommand != null;
            ContentTransferProgressBar.Visibility = cloudDownload.HasValue || copying ? Visibility.Visible : Visibility.Collapsed;
            ContentTransferProgressBar.IsIndeterminate = !cloudDownload.HasValue && Model.ContentTransferProgress == null;
            ContentTransferProgressBar.Value = cloudDownload ?? Model.ContentTransferProgress ?? 0;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ContentTransferProgressBar,
                cloudDownload.HasValue ? "Cloud video download progress" :
                copyingPlayback ? "Local playback video copy progress" : "Copy or translation progress");
        }
        UpdateSectionOverlay(analyzing);
        UpdateDesktopMenuStates();
        QueueGenerationAnnouncement();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    private bool generationAnnouncementQueued;

    private void QueueGenerationAnnouncement()
    {
        if (generationAnnouncementQueued || !ready || windowClosed || !desktopEditorVisible ||
            Model.GenerationAnnouncementStage == null || !StatusRing.IsActive) return;
        // Let WinUI lay out the spinner first and only announce from the visible foreground editor.
        generationAnnouncementQueued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            generationAnnouncementQueued = false;
            if (!ready || windowClosed || !desktopEditorVisible || !StatusStageTitle.IsLoaded ||
                !StatusRing.IsActive || StatusRing.Visibility != Visibility.Visible ||
                StatusStageTitle.Visibility != Visibility.Visible ||
                GetForegroundWindow() != WinRT.Interop.WindowNative.GetWindowHandle(this) ||
                FrameworkElementAutomationPeer.CreatePeerForElement(StatusStageTitle) is not { } peer ||
                Model.TakeGenerationAnnouncement() is not { } message) return;
            peer.RaiseNotificationEvent(AutomationNotificationKind.Other,
                AutomationNotificationProcessing.ImportantAll, message, "generation-processing");
#if DEBUG
            observedGenerationAnnouncements?.Add(message);
#endif
        });
    }

    private void UpdateSectionOverlay(bool analyzing)
    {
        if (!ready || SectionProcessingRing == null || SectionProcessingOverlay == null) return;
        if (IsProjectSearching) { SectionProcessingOverlay.Visibility = Visibility.Collapsed; SectionProcessingRing.IsActive = false; return; }
        var state = analyzing ? CurrentSectionState() : SectionProcessingState.Idle;
        if (SectionSelectorRing != null) {
            SectionSelectorRing.IsActive = state != SectionProcessingState.Idle;
            SectionSelectorRing.Visibility = state != SectionProcessingState.Idle ? Visibility.Visible : Visibility.Collapsed;
        }
        if (state == SectionProcessingState.Idle)
        {
            SectionProcessingRing.IsActive = false;
            SectionProcessingOverlay.Visibility = Visibility.Collapsed;
            return;
        }
        SectionProcessingRing.IsActive = true;
        SectionProcessingTitle.Text = state == SectionProcessingState.Queued ? "Waiting to process…" : Model.ProcessingStageTitle;
        SectionProcessingStatus.Text = state == SectionProcessingState.Queued
            ? "This section updates automatically when its turn arrives. You can keep working in other sections."
            : Model.Status;
        SectionProcessingOverlay.Visibility = Visibility.Visible;
    }
    private SectionProcessingState CurrentSectionState()
    {
        IReadOnlyList<string> keys = Section.SelectedIndex switch
        {
            0 => new[] { "transcript" },
            1 => new[] { "summary" },
            2 => new[] { "descriptions" },
            4 => new[] { "descriptions" },
            3 => new[] { "transcript", "descriptions" },
            _ => Array.Empty<string>()
        };
        return Model.StateFor(keys);
    }
    private void ApplyTheme()
    {
        if (App.ActiveTheme is { } active) ApplyThemeFromApp(active);
        else PreviewTheme(Model.Settings.Get("theme", "system"));
    }

    internal void PreviewTheme(string theme) => App.PreviewTheme(theme);

    private void ApplyThemeFromApp(string theme)
    {
        var requested = theme switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };
        Root.RequestedTheme = requested;
        UpdateTitleBarTheme(requested == ElementTheme.Default ? Root.ActualTheme : requested);
    }

    private void UpdateTitleBarTheme(ElementTheme theme)
    {
        Views.WindowAppearance.ApplyWindowSurface(this, Root, AppSurface, theme);
        Views.WindowAppearance.UpdateTitleBar(this, theme);
    }
    private ContentDialog Dialog(string title, object content, string action = "Save") => new()
    { Title = title, Content = content, PrimaryButtonText = action, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
    private static StackPanel DialogMessage(string text)
    {
        var panel = new StackPanel { Width = 400 };
        foreach (var line in WrapDialogLines(text))
            panel.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.NoWrap });
        return panel;
    }

    private static List<string> WrapDialogLines(string text, int lineLength = 52)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var current = new System.Text.StringBuilder();
        foreach (var word in words)
        {
            if (current.Length > 0 && current.Length + 1 + word.Length > lineLength)
            {
                lines.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0) current.Append(' ');
            current.Append(word);
        }
        if (current.Length > 0) lines.Add(current.ToString());
        return lines;
    }
    private Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog, int width = 680, int height = 460)
        => Views.WindowedDialog.ShowAsync(dialog, this, width, height);
    private async Task<bool> Confirm(string title, string text, string action = "Continue") => await ShowDialogAsync(Dialog(title, DialogMessage(text), action)) == ContentDialogResult.Primary;
    private async Task<bool> ConfirmRegenerationAsync(string title, string message, string action)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 400 },
            PrimaryButtonText = action,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        return await Views.WindowedDialog.ShowAsync(dialog, this, announcement: title + " " + message)
            == ContentDialogResult.Primary;
    }

    private async Task<LargeVideoAction> ChooseLargeVideoActionAsync(bool available)
    {
        const string copy = "Create Smaller AI Copy", openAI = "Use OpenAI Instead";
        var message = "Create a smaller AI copy for Gemini or switch this project to OpenAI and continue." +
            (available ? "" : "\n\nCheck the OpenAI key, models and connection in Settings > AI.");
        var dialog = new ContentDialog {
            Title = "Video Is Too Large for Gemini", Content = DialogMessage(message),
            PrimaryButtonText = copy, SecondaryButtonText = Models.ProviderDisplay.OpenAI + " " + openAI, IsSecondaryButtonEnabled = available,
            CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        var menu = new MenuFlyout();
        var choice = ContentDialogResult.None;
        void Add(string label, string icon, ContentDialogResult result, bool enabled)
        {
            var item = new MenuFlyoutItem { Text = label, Icon = Views.MenuIcons.Create(icon), IsEnabled = enabled };
            item.Click += (_, _) => { if (item.IsEnabled) { choice = result; dialog.Hide(); } };
            menu.Items.Add(item);
        }
        Add(copy, "regenerate-ai-copy", ContentDialogResult.Primary, true);
        Add(openAI, openAI, ContentDialogResult.Secondary, available);
        dialog.ContextFlyout = menu;
        var result = await Views.WindowedDialog.ShowAsync(dialog, this, 720, 350);
        return (result == ContentDialogResult.None ? choice : result) switch {
            ContentDialogResult.Primary => LargeVideoAction.CreateCopy,
            ContentDialogResult.Secondary when available => LargeVideoAction.UseOpenAI,
            _ => LargeVideoAction.Cancel
        };
    }

    private async Task CreateOrRegenerateAnalysisCopyAsync()
    {
        if (Model.Project is not { } project) return;
        var saved = StudioProject.TryLoad(project.Folder) ?? project;
        if ((project.AnalysisCopy != null || saved.AnalysisCopy != null) && !await ConfirmRegenerationAsync("Regenerate Smaller AI Copy?",
                "The new copy will replace the current AI copy after it is saved.", "Regenerate Smaller AI Copy")) return;
        if (Model.Project is not { } current || current.Folder != project.Folder || !CanRunDesktopCommand("regenerate-ai-copy")) return;
        if (loadedProject == current.Folder && current.AnalysisCopy is { } copy && loadedPlaybackSource == current.Resolve(copy.Path))
        {
            // Release the MediaPlayer file handle before the engine replaces the copy.
            analysisCopyReplacementPosition = video.PlaybackSession.Position.TotalSeconds;
            video.Pause();
            video.Source = null;
        }
        try { await Model.RunAsync("regenerate-ai-copy", throwOnProcessingError: true); }
        finally { if (analysisCopyReplacementPosition.HasValue) RefreshProject(); }
    }

    internal static async Task<bool> ConfirmPrivateYouTubeOpenAsync(Window owner) =>
        await Views.WindowedDialog.ShowAsync(new ContentDialog
        {
            Title = YouTubeVideo.PrivateOpenTitle,
            Content = DialogMessage(YouTubeVideo.PrivateAnalysisMessage),
            PrimaryButtonText = "Open Anyway",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        }, owner) == ContentDialogResult.Primary;
    private Task ShowConnectivityNoticeAsync(string reason) => ShowError(new ConnectivityException(reason));
    private async Task ShowError(Exception ex)
    {
        if (Model.ConnectionFailure && ex is not ConnectivityException && ex.Message == Model.Status) return;
        Model.Engine.Log(ex.ToString());
        // Processing and speech messages are already written for people; other failures stay generic.
        var message = ex is ProcessingException or SpeechFailedException or ConnectivityException or PrivateYouTubeAccessException
            ? ex.Message
            : "Check your settings and the diagnostic log, then retry. Your saved project remains available.";
        if (ex is ProcessingException processing)
            message = processing.DisplayMessage(Model.Settings.GetBool("developerMode"), Model.Settings.Get("apiKey"));
        var title = ex switch
        {
            ConnectivityException => "Internet Connection Required",
            ProcessingException { IsDuplicateProject: true } => "Project Already Exists",
            ProcessingException { IssueTitle: { } issueTitle } => issueTitle,
            PrivateYouTubeAccessException => "Video Unavailable",
            _ => "Action could not finish"
        };
        await ShowDialogAsync(new ContentDialog { Title = title, Content = DialogMessage(message), CloseButtonText = "Close" });
    }
    private async Task ShowErrorMessage(string title, string message)
    {
        await ShowDialogAsync(new ContentDialog
        {
            Title = title,
            Content = DialogMessage(message),
            CloseButtonText = "OK"
        });
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);
    public void BringToForeground(bool restoreMinimized = true)
    {
        if (openedAsEditor && (!windowReady.Task.IsCompletedSuccessfully || !windowReady.Task.Result)) return;
        try
        {
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (hWnd != IntPtr.Zero)
            {
                if (IsIconic(hWnd))
                {
                    if (!restoreMinimized) return;
                    const int SW_RESTORE = 9;
                    ShowWindow(hWnd, SW_RESTORE);
                }
                SetForegroundWindow(hWnd);
            }
        }
        catch { }
    }
    public async Task OpenVideoFileAsync(string videoPath)
    {
        if (string.IsNullOrWhiteSpace(videoPath) || !await windowReady.Task || windowClosed) return;
        if (!File.Exists(videoPath))
        {
            await ShowErrorMessage("Video Not Found", $"The selected video file could not be found:\n{videoPath}");
            return;
        }

        await OpenSharedVideoAsync("Importing video…", "shared-file-opening", async () =>
        {
            Model.Reload();
            var existing = Model.ExistingProjectForVideo(videoPath);
            if (existing != null) return existing.Folder;

            var candidate = videoPath;
            var choice = await Views.NewProjectDialog.CheckVideoSizeAsync(this, Model.Settings, candidate);
            while (choice == Views.NewProjectDialog.VideoImportChoice.Smaller)
            {
                var smaller = await Views.NewProjectDialog.PickVideoAsync(this);
                if (smaller == null) return null;
                candidate = smaller.Path;
                choice = await Views.NewProjectDialog.CheckVideoSizeAsync(this, Model.Settings, candidate);
            }
            if (choice == Views.NewProjectDialog.VideoImportChoice.Cancel) return null;
            if (Model.ExistingProjectForVideo(candidate) is { } replacementProject) return replacementProject.Folder;
            return await ImportLocalVideoAsync(candidate, Model.Settings.Get("libraryPath"), choice);
        });
    }

    private async Task<string?> ImportLocalVideoAsync(string path, string library, Views.NewProjectDialog.VideoImportChoice choice)
    {
        var args = new List<string> { "--video", path, "--library", library };
        if (choice == Views.NewProjectDialog.VideoImportChoice.OpenAI)
        {
            if (!OpenAIKeyVerification.Ready(Model.Settings.Data))
            {
                await ShowErrorMessage("OpenAI Unavailable", "Verify the OpenAI API key in Settings > AI.");
                return null;
            }
            args.Add("--openai-original");
        }
        else if (choice == Views.NewProjectDialog.VideoImportChoice.Reduce) args.Add("--smaller-ai-copy");
        var imported = await RunImportWithWarningsAsync("import-video", args, needsProject: false);
        var folder = imported.LastOrDefault(item => item.Data.TryGetProperty("project", out _))?.Data.GetProperty("project").GetString();
        if (folder == null || Model.Project?.Folder != ProjectFolderIdentity.Normalize(folder)) return null;
        return folder;
    }

    public async Task OpenYouTubeUrlAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !await windowReady.Task || windowClosed) return;
        var videoId = SharedYouTubeLink.VideoId(url);
        if (videoId == null)
        {
            await ShowErrorMessage("Unsupported Link", SharedYouTubeLink.InvalidMessage);
            return;
        }

        await OpenSharedVideoAsync("Opening YouTube project…", "shared-youtube-opening", async () =>
        {
            Model.Reload();
            var existing = Model.ExistingProjectForYouTube(url);
            if (existing != null) return existing.Folder;

            var imported = await RunImportWithWarningsAsync("import-youtube", new[] { "--url", url, "--library", Model.Settings.Get("libraryPath") }, false);
            if (imported.Count == 0) return null;
            return Model.Project is { } project && SharedYouTubeLink.VideoId(project.YoutubeURL) == videoId ? project.Folder : null;
        });
    }

    private async Task OpenSharedVideoAsync(string message, string automationId, Func<Task<string?>> resolveProject,
        Func<MainWindow, Task>? editorOpened = null, bool privateYouTubeApproved = false)
    {
        if (Model.Busy || SharedVideoRing.IsActive)
        {
            await ShowErrorMessage("Vidi Studio Is Busy", "Wait for the current operation to finish, then open the video again.");
            return;
        }

        var progressClock = System.Diagnostics.Stopwatch.StartNew();
        SharedVideoProgressText.Text = message;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SharedVideoRing, message);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(SharedVideoRing, automationId);
        SharedVideoRing.IsActive = true;
        SharedVideoProgress.Visibility = Visibility.Visible;
        try
        {
            var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(SharedVideoProgressText);
            peer?.RaiseNotificationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.Other,
                Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.MostRecent, message, automationId);
            // Give layout and accessibility a turn before the library lookup.
            var rendered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => rendered.TrySetResult(true)))
                await rendered.Task;
            if (windowClosed) return;

            var folder = await resolveProject();
            if (windowClosed || folder == null) return;
            var remaining = TimeSpan.FromMilliseconds(450) - progressClock.Elapsed;
            if (remaining > TimeSpan.Zero) await Task.Delay(remaining);
            if (!windowClosed)
            {
                var editor = App.OpenOrActivateEditor(folder, privateYouTubeApproved);
                if (editorOpened != null && await editor.windowReady.Task && !editor.windowClosed)
                    await editorOpened(editor);
            }
        }
        catch (Exception ex)
        {
            SharedVideoProgress.Visibility = Visibility.Collapsed;
            if (!windowClosed) await ShowError(ex);
        }
        finally
        {
            SharedVideoRing.IsActive = false;
            SharedVideoProgress.Visibility = Visibility.Collapsed;
        }
    }
    // The timeline, inspector and notices can shrink the list independently of
    // the window. Only rearrange realized rows when the available height changes.
    private readonly HashSet<Grid> visibleSegmentPanels = new();
    private const double ShortSegmentViewport = 175;

    private void SegmentContent_Loaded(object sender, RoutedEventArgs args)
    {
        var panel = (Grid)sender;
        visibleSegmentPanels.Add(panel);
        ArrangeSegmentContent(panel, Segments.ActualHeight < ShortSegmentViewport);
    }

    private void SegmentContent_Unloaded(object sender, RoutedEventArgs args) => visibleSegmentPanels.Remove((Grid)sender);

    private void Segments_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        var compact = args.NewSize.Height < ShortSegmentViewport;
        if (compact == (args.PreviousSize.Height < ShortSegmentViewport)) return;
        foreach (var panel in visibleSegmentPanels) ArrangeSegmentContent(panel, compact);
    }

    private static void ArrangeSegmentContent(Grid panel, bool compact)
    {
        foreach (var child in panel.Children)
        {
            if (child is TextBlock body) Grid.SetRow(body, compact ? 0 : 1);
            if (child is StackPanel details) Grid.SetRow(details, compact ? 1 : 0);
        }
    }

    private void SegmentContainer_Changing(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(args.ItemContainer,
            !args.InRecycleQueue && args.Item is Segment segment ? segment.SegmentAnnouncement : "");
    }

    private void ProjectContainer_Changing(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(args.ItemContainer,
            !args.InRecycleQueue && args.Item is StudioProject project ? project.ProjectAnnouncement : "");
    }

    private async Task<string?> PickFolder()
    {
        var picker = new FolderPicker(); picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        return (await picker.PickSingleFolderAsync())?.Path;
    }
    private async void ImportVideo_Click(object sender, RoutedEventArgs e) => await ShowNewProjectDialogAsync(false);
    private async void OpenProject_Click(object sender, RoutedEventArgs e)
    { if (Model.Busy) return; try { if (await PickFolder() is { } folder) { Model.Open(folder); App.OpenOrActivateEditor(folder); } } catch (Exception ex) { await ShowError(ex); } }
    private async void YouTube_Click(object sender, RoutedEventArgs e) => await ShowNewProjectDialogAsync(true);
    private async Task ShowNewProjectDialogAsync(bool youtube)
    {
        if (Model.Busy) return;
        if (summaryEditMode)
        {
            if (!await SaveSummaryChangesAsync()) return;
            SetSummaryEditMode(false);
        }
        try
        {
            var dialog = new Views.NewProjectDialog(this, Root.ActualTheme, Model.Settings, youtube);
            var result = await ShowDialogAsync(dialog, Views.NewProjectDialog.WindowWidth, Views.NewProjectDialog.WindowHeight);
            var imports = dialog.AssetSelection;
            if (result is not (ContentDialogResult.Primary or ContentDialogResult.Secondary)) return;
            List<EngineEvent>? created = null;
            StudioProject? projectToOpen = null;
            if (dialog.IsYouTube)
            {
                    var arguments = new List<string> { "--url", dialog.YouTubeUrl, "--library", dialog.LibraryPath };
                    string? metadata = null;
                    try
                    {
                        if (dialog.SelectedYouTubeVideo is { } chosen && chosen.Id == SharedYouTubeLink.VideoId(dialog.YouTubeUrl))
                        {
                            metadata = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
                            File.WriteAllText(metadata, chosen.Data.ToJsonString());
                            arguments.AddRange(new[] { "--youtube-metadata", metadata });
                        }
                        created = await RunImportWithWarningsAsync("import-youtube", arguments, needsProject: false);
                    }
                    finally { if (metadata != null) File.Delete(metadata); }
            }
            else if (dialog.VideoPath is { } path)
            {
                if (await ImportLocalVideoAsync(path, dialog.LibraryPath, dialog.VideoChoice) == null) return;
                projectToOpen = Model.Project;
            }
            else return;
            // Cancelled processing returns no events and leaves the previous project selected.
            // Never apply the new files to that previous project.
            if (projectToOpen == null && created?.Any(item => item.Data.TryGetProperty("project", out _)) == true)
                projectToOpen = Model.Project;
            if (projectToOpen == null) return;
            var editor = App.OpenWindow(projectToOpen.Folder);
            if (imports.HasAny && await editor.windowReady.Task && !editor.windowClosed)
                await editor.ImportSelectedAssetsAsync(imports, dialog.CombineRequested);
        }
        catch (Exception ex) { await ShowError(ex); }
    }
    private void Search_Changed(object sender, TextChangedEventArgs e) { if (ready) Filter(); }
    private void Filter_Changed(object sender, SelectionChangedEventArgs e) { if (ready) Filter(); }
    private void Filter() => Model.Reload(Search.Text, SourceFilter.SelectedIndex switch { 1 => "local", 2 => "youtube", 3 => "cloud", _ => "all" });
    private bool changingProject;
    private async void Project_Changed(object sender, SelectionChangedEventArgs e)
    {
        try
        {
            if ((sender as ListViewBase)?.SelectedItem is StudioProject selected) await SwitchProjectAsync(selected);
        }
        catch (Exception ex) { await ShowError(ex); }
    }
    private async Task SwitchProjectAsync(StudioProject selected)
    {
        if (changingProject || Model.Busy) return;
        if (Model.Project?.Folder == selected.Folder) return;
        if (selected.RequiresLocalYouTubePlayback)
        {
            changingProject = true;
            try
            {
                var current = Model.Projects.FirstOrDefault(project => project.Folder == Model.Project?.Folder);
                ProjectList.SelectedItem = ProjectGrid.SelectedItem = current;
                await ShowError(new PrivateYouTubeAccessException());
            }
            finally { changingProject = false; }
            return;
        }
        changingProject = true;
        var previous = Model.Projects.FirstOrDefault(project => project.Folder == Model.Project?.Folder);
        try
        {
            if (summaryEditMode)
            {
                if (!await SaveSummaryChangesAsync())
                {
                    ProjectList.SelectedItem = previous;
                    ProjectGrid.SelectedItem = previous;
                    return;
                }
                SetSummaryEditMode(false);
            }
            StopProjectPlayback();
            Model.Open(selected.Folder);
            if (!await ShowEditorAsync() && !windowClosed && previous != null)
                Model.Open(previous.Folder);
            if (windowClosed) return;
            var current = Model.Projects.FirstOrDefault(project => project.Folder == Model.Project?.Folder);
            ProjectList.SelectedItem = current;
            ProjectGrid.SelectedItem = current;
            UpdateEditorProjectButtons();
        }
        finally { changingProject = false; }
    }
    private async void RefreshProject()
    {
        if (Model.Project is not { } p) return;
        ApplyProjectPlaybackPreferences(p);
        p.Integrity = ProjectIntegrityAuditor.Audit(p.ToIntegrityManifest());
        UpdateInspector(p);
        UpdateApiKeyUi();
        UpdateProjectIntegrityUi();
        if (EditorWorkspace.Visibility == Visibility.Visible)
        {
            UpdateEditorWindowTitle();
        }
        ProjectInformation.Text = $"{(p.IsYouTube ? "YouTube" : "Local video")}\n{p.Width} × {p.Height}\n{NarrationTimeFormat.ProjectDuration(p.Duration)}\n{p.Folder}";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ProjectInformation,
            $"{(p.IsYouTube ? "YouTube" : "Local video")}, {p.Width} by {p.Height}, {p.DurationAnnouncement}, {p.Folder}");
        Playhead.Maximum = Math.Max(1, p.Duration);
        UpdateTimelineCursor();
        UpdatePlaybackControls();
        RenderSection();
        RenderTimelineThumbnails(p);
        if (p.IntegrityPlaceholder || p.Integrity?.ManifestUnreadable == true || p.Integrity?.FolderMissing == true)
        {
            loadedProject = null;
            loadedPlaybackSource = null;
            pendingYouTubePlaybackSeek = null;
            youtubePlaybackDetachedForChange = false;
            analysisCopyReplacementPosition = null;
            youtubePlaybackPosition = 0;
            StopProjectPlayback();
            Player.Visibility = Visibility.Collapsed;
            YouTubePlayer.Visibility = Visibility.Collapsed;
            PrivateYouTubePlaybackPanel.Visibility = Visibility.Collapsed;
            video.Source = null;
            return;
        }
        var nativePath = p.IsYouTube ? p.ActiveLocalYouTubePlaybackPath : p.Resolve(p.UsesAnalysisCopyForPlayback ? p.AnalysisCopy!.Path : p.Source);
        var sourceKey = p.UsesYouTubePlayer ? p.YoutubeURL : nativePath;
        var sameProject = loadedProject == p.Folder;
        if (sameProject && loadedPlaybackSource == sourceKey && !youtubePlaybackDetachedForChange && analysisCopyReplacementPosition == null) return;
        var position = 0.0;
        if (sameProject && p.IsYouTube)
        {
            position = loadedPlaybackSource != null && loadedPlaybackSource == p.YoutubeURL
                ? youtubePosition
                : pendingYouTubePlaybackSeek ?? (loadedPlaybackSource == null || youtubePlaybackDetachedForChange
                    ? youtubePlaybackPosition : video.PlaybackSession.Position.TotalSeconds);
            position = Math.Clamp(position, 0, p.Duration);
        }
        if (sameProject && p.AnalysisCopy != null)
            position = Math.Clamp(analysisCopyReplacementPosition ?? video.PlaybackSession.Position.TotalSeconds, 0, p.Duration);
        youtubePlaybackPosition = youtubePosition = position;
        youtubePlaying = false;
        pendingYouTubePlaybackSeek = (p.IsYouTube || p.AnalysisCopy != null) && nativePath != null ? position : null;
        loadedPlaybackSource = sourceKey;
        youtubePlaybackDetachedForChange = false;
        analysisCopyReplacementPosition = null;
        videoPlaybackFailed = false;
        videoPlaybackStarted = false; segmentPreviewPaused = false;
        StopIndicationSound(true);
        loadedProject = p.Folder; activeCue = null; previewingSegment = null; speech.Pause(); narrationPlayer.Pause(); originalAudioPlayer.Pause(); originalAudioPlayer.Source = null; originalAudioPath = null; originalAudioMode = false; video.Pause(); onDeviceNarrator.Stop(); readback.Stop();
        Player.Visibility = nativePath != null ? Visibility.Visible : Visibility.Collapsed;
        YouTubePlayer.Visibility = p.UsesYouTubePlayer ? Visibility.Visible : Visibility.Collapsed;
        PrivateYouTubePlaybackPanel.Visibility = p.RequiresLocalYouTubePlayback && nativePath == null ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            if (p.UsesYouTubePlayer)
            {
                video.Source = null;
                var url = new Uri(p.YoutubeURL!);
                var id = System.Text.RegularExpressions.Regex.Match(url.Query, @"(?:\?|&)v=([A-Za-z0-9_-]{11})(?:&|$)").Groups[1].Value;
                if (id.Length != 11) throw new InvalidDataException("Invalid YouTube URL.");
                await YouTubePlayer.EnsureCoreWebView2Async();
                if (loadedProject != p.Folder || loadedPlaybackSource != sourceKey) return;
                YouTubePlayer.CoreWebView2.Settings.AreDevToolsEnabled = false;
                YouTubePlayer.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                YouTubePlayer.CoreWebView2.SetVirtualHostNameToFolderMapping("vidistudio.local", AppContext.BaseDirectory, Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.DenyCors);
                YouTubePlayer.Source = new Uri("https://vidistudio.local/Assets/youtube.html?id=" + id + "&originalAudio=" + (p.UsesStandaloneYouTubeAudio && p.AudioSources?.Playback == "imported" ? "1" : "0") + "&startAt=" + position.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                if (YouTubePlayer.CoreWebView2 != null) YouTubePlayer.Source = new Uri("about:blank");
                video.Source = nativePath == null ? null : MediaSource.CreateFromUri(new Uri(nativePath));
            }
            UpdatePlaybackControls();
        }
        catch (Exception ex) { await ShowError(ex); }
    }
    private async void Section_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        searchRevealedKey = null;
        if (summaryEditMode && Section.SelectedIndex != 1 && Model.Project != null)
        {
            if (!await SaveSummaryChangesAsync()) { Section.SelectedIndex = 1; return; }
            SetSummaryEditMode(false);
        }
        RenderSection();
        RefreshLanguagePanel();
        UpdateSectionOverlay(Model.IsAnalyzing);
        QueueSearchResultAnnouncement();
    }
    private void RenderTimelineThumbnails(StudioProject project)
    {
        Thumbnails.Children.Clear(); Thumbnails.ColumnDefinitions.Clear();
        ThumbnailEmpty.Visibility = Visibility.Visible;
        if (ThumbnailImagesRow.Visibility != Visibility.Visible) return;
        foreach (var thumbnail in project.Thumbnails)
        {
            try
            {
                var path = project.Resolve(thumbnail);
                if (!File.Exists(path)) continue;
                var tile = new Grid { Height = 42, Background = new Microsoft.UI.Xaml.Media.ImageBrush
                {
                    ImageSource = new BitmapImage(new Uri(path)), Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill,
                    AlignmentX = Microsoft.UI.Xaml.Media.AlignmentX.Center, AlignmentY = Microsoft.UI.Xaml.Media.AlignmentY.Center
                } };
                Grid.SetColumn(tile, Thumbnails.Children.Count);
                Thumbnails.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Thumbnails.Children.Add(tile);
            }
            catch (Exception ex) { Model.Engine.Log(ex.ToString()); }
        }
        ThumbnailEmpty.Visibility = Thumbnails.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateTimelineCursor();
    }
    private void RenderSection()
    {
        if (Model.Project is not { } p) return;
        UpdateSectionPresentation();
        RefreshSearchIndex(p);
        ProjectSearchResults.Visibility = Visibility.Collapsed;
        searchHighlightBlocks.Clear();
        EditorSectionActions.Visibility = Visibility.Visible;
        if (IsProjectSearching) { RenderProjectSearch(); return; }
        if (IsImportedCombinedTranscript) { RenderImportedCombinedTranscript(); return; }
        Segments.Visibility = Section.SelectedIndex is 0 or 2 or 3 ? Visibility.Visible : Visibility.Collapsed;
        SummaryView.Visibility = Section.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        ExportList.Visibility = Visibility.Collapsed;
        IEnumerable<Segment> rows = Section.SelectedIndex switch
        {
            0 => p.Transcript,
            2 => p.Cues,
            _ => p.Transcript.Concat(p.Cues).OrderBy(c => c.Start)
        };
        rows = ApplySegmentSort(rows);
        Segments.ItemsSource = segmentFilter.IsActive && Section.SelectedIndex is 0 or 2 or 3
            ? rows.Where(segment => segmentFilter.Matches(segment, HasSegmentAudio(p, segment)) || ValidationKey(segment) == validationHighlightKey || ValidationKey(segment) == searchRevealedKey).ToList()
            : rows;
        RefreshEditingRows();
        UpdateEmptySectionActions();
        RefreshSummarySourceBadge();
        SummaryText.Text = p.Summary;
        RenderMarkdown(p.Summary);
        if (!summaryEditMode || summaryDraftProjectId != p.Id)
        {
            if (summaryEditMode) SetSummaryEditMode(false);
            SummaryEditorBox.Text = p.Summary ?? "";
            UpdateSummaryWordCount();
        }
        if (Section.SelectedIndex == 1 && readback.State is SummaryReadbackState.Playing or SummaryReadbackState.Paused)
            HighlightReadbackSentence(ReadbackSentence.Text);
        RenderTracks();
        PopulateExportGroups(ExportGroups, p);
        foreach (var active in activeSegmentRows) active.IsActive = false;
        activeSegmentRows.Clear();
        highlightedSegment = null;
        UpdateActiveSegment(true);
    }
    private async void Timer_Tick(object? sender, object e)
    {
        if (windowClosed) return;
        var polledProject = Model.Project;
        if (polledProject == null) return;
        double? youtubeDuration = null;
        string? youtubeTitle = null;
        if (polledProject.UsesYouTubePlayer && YouTubePlayer.CoreWebView2 != null && !youtubePolling)
        {
            youtubePolling = true;
            try
            {
                var state = await YouTubePlayer.ExecuteScriptAsync("window.vidiState ? window.vidiState() : null");
                using var doc = JsonDocument.Parse(state);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (!ReferenceEquals(Model.Project, polledProject)) return;
                    var failed = doc.RootElement.TryGetProperty("failed", out var failure) && failure.ValueKind == JsonValueKind.True;
                    if (failed != videoPlaybackFailed)
                    {
                        videoPlaybackFailed = failed;
                        UpdateDesktopMenuStates();
                    }
                    youtubePosition = doc.RootElement.GetProperty("time").GetDouble(); youtubePlaying = doc.RootElement.GetProperty("playing").GetBoolean();
                    if (!youtubePlaying && youtubePosition >= polledProject.Duration - .05) videoPlaybackStarted = false;
                    await SyncOriginalAudioAsync(polledProject, doc.RootElement);
                    UpdatePlaybackControls();
                    if (doc.RootElement.TryGetProperty("duration", out var duration) && duration.TryGetDouble(out var seconds) && double.IsFinite(seconds) && seconds > 0) youtubeDuration = seconds;
                    if (doc.RootElement.TryGetProperty("title", out var title)) youtubeTitle = title.GetString();
                }
            }
            catch { /* Player may be navigating. */ }
            finally { youtubePolling = false; }
        }
        if (windowClosed || !ReferenceEquals(Model.Project, polledProject)) return;
        if (!playheadDragging) { updatingPosition = true; Playhead.Value = Position; updatingPosition = false; }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(Playhead,
            $"{NarrationTimeFormat.SpokenTime(Position)} of {NarrationTimeFormat.SpokenProjectDuration(Model.Project.Duration)}");
        UpdateTimelineCursor();
        readback.TickWordProgress();
        TimeLabel.Text = $"{NarrationTimeFormat.Timestamp(Position)} / {NarrationTimeFormat.Timestamp(Model.Project.Duration)}";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(TimeLabel, $"Current time {NarrationTimeFormat.SpokenTime(Position)}, duration {NarrationTimeFormat.SpokenProjectDuration(Model.Project.Duration)}");
        var playing = IsVideoPlaying();
        if (playing && !wasPlaying) readback.Stop();
        wasPlaying = playing;
        var targetInterval = playing ? TimeSpan.FromMilliseconds(40) : TimeSpan.FromMilliseconds(150);
        if (timer.Interval != targetInterval) timer.Interval = targetInterval;
        UpdatePlaybackControls();
        var cue = Model.Project.Cues.FirstOrDefault(c => c.Start <= Position && Position < c.End);
        UpdateCaptions();
        UpdateAvailability();
        UpdateIndicationSound(cue, playing);
        if (!playing || !Narration.IsOn || cue == null)
        {
            // A saved-result preview can use the same player without an active video cue.
            if (activeCue != null) StopLiveNarration();
        }
        else if (activeCue != cue.Id)
        {
            narrationPlayer.Pause(); narrationPlayer.Source = null; onDeviceNarrator.Stop();
            activeCue = cue.Id;
            if (Model.Settings.SpeechValue("narrationPlayback") == "ondevice") await onDeviceNarrator.SpeakAsync(cue.Text);
            else if (cue.AudioReady && cue.Audio is { } audio)
            { narrationPlayer.Source = MediaSource.CreateFromUri(new Uri(Model.Project.Resolve(audio))); narrationPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Max(0, Position - cue.Start)); narrationPlayer.Play(); }
        }
        if (playing && Model.Settings.SpeechValue("narrationPlayback") == "ondevice" && Model.Settings.SpeechValue("ttsMode") == "piper")
        {
            // Render the next cue while the current one plays so Piper starts on time.
            var nextCue = Model.Project.Cues.FirstOrDefault(c => c.Start > Position && c.Start < Position + 20);
            if (nextCue != null) onDeviceNarrator.Prepare(nextCue.Text);
        }        UpdateActiveSegment();
        if (!youtubeMetadataUpdating && Model.Idle && ReferenceEquals(Model.Project, polledProject) && youtubeDuration is { } durationSeconds && Math.Abs(durationSeconds - polledProject.Duration) > .001)
        {
            youtubeMetadataUpdating = true;
            try
            {
                var arguments = new List<string> { "--duration", durationSeconds.ToString(CultureInfo.InvariantCulture) };
                if (!string.IsNullOrWhiteSpace(youtubeTitle)) arguments.AddRange(new[] { "--name", youtubeTitle });
                await Model.RunAsync("update-metadata", arguments);
            }
            finally { youtubeMetadataUpdating = false; }
        }
    }
    private async void Seek(double value) => await SeekAsync(value);
    private async Task SeekAsync(double value)
    {
        if (windowClosed || Model.Project == null) return;
        value = Math.Clamp(value, 0, Model.Project.Duration);
        StopLiveNarration();
        if (Model.Project.UsesYouTubePlayer && YouTubePlayer.CoreWebView2 != null)
        { youtubePosition = value; await YouTubePlayer.ExecuteScriptAsync($"window.vidiSeek?.({value.ToString(CultureInfo.InvariantCulture)})"); }
        else if (Model.Project.RequiresLocalYouTubePlayback && loadedPlaybackSource == null) youtubePlaybackPosition = value;
        else if (pendingYouTubePlaybackSeek.HasValue) pendingYouTubePlaybackSeek = value;
        else video.PlaybackSession.Position = TimeSpan.FromSeconds(value);
        updatingPosition = true; Playhead.Value = value; updatingPosition = false;
        UpdateTimelineCursor(); UpdateCaptions(value); UpdateActiveSegment(true);
    }
    private void Playhead_Changed(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e) { if (ready && !updatingPosition) Seek(e.NewValue); }
    private void Playhead_PointerPressed(object sender, PointerRoutedEventArgs e) => playheadDragging = true;
    private void Playhead_PointerReleased(object sender, PointerRoutedEventArgs e) { playheadDragging = false; StartVideoPlayback(); }
    private void Playhead_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => playheadDragging = false;
    private void TimelineScrubSurface_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateTimelineCursor();
    private void UpdateTimelineCursor()
    {
        var duration = Model.Project?.Duration ?? 0;
        var hasDuration = double.IsFinite(duration) && duration > 0;
        ThumbnailCursor.Visibility = hasDuration ? Visibility.Visible : Visibility.Collapsed;
        TimelineCursor.Visibility = hasDuration ? Visibility.Visible : Visibility.Collapsed;
        if (hasDuration && ThumbnailScrubSurface.ActualWidth > 0)
            Canvas.SetLeft(ThumbnailCursor, Math.Clamp(Position / duration * ThumbnailScrubSurface.ActualWidth - ThumbnailCursor.Width / 2,
                0, Math.Max(0, ThumbnailScrubSurface.ActualWidth - ThumbnailCursor.Width)));
        var width = TimelineScrubSurface.ActualWidth;
        if (!hasDuration || width <= 0) return;
        Microsoft.UI.Xaml.Controls.Canvas.SetLeft(TimelineCursor, Math.Clamp(Math.Clamp(Position / duration, 0, 1) * width - TimelineCursor.Width / 2, 0, Math.Max(0, width - TimelineCursor.Width)));
    }
    private void ScrubTimeline(FrameworkElement surface, PointerRoutedEventArgs e)
    {
        if (Model.Project is not { Duration: > 0 } project || surface.ActualWidth <= 0) return;
        var fraction = Math.Clamp(e.GetCurrentPoint(surface).Position.X / surface.ActualWidth, 0, 1);
        Seek(fraction * project.Duration);
    }
    private void TimelineScrubSurface_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (Model.Project == null) return;
        var surface = (FrameworkElement)sender;
        timelineScrubbing = surface.CapturePointer(e.Pointer);
        ScrubTimeline(surface, e);
        StartVideoPlayback();
        e.Handled = true;
    }
    private void TimelineScrubSurface_PointerMoved(object sender, PointerRoutedEventArgs e)
    { if (timelineScrubbing) { ScrubTimeline((FrameworkElement)sender, e); e.Handled = true; } }
    private void TimelineScrubSurface_PointerReleased(object sender, PointerRoutedEventArgs e)
    { if (timelineScrubbing) ScrubTimeline((FrameworkElement)sender, e); timelineScrubbing = false; ((FrameworkElement)sender).ReleasePointerCapture(e.Pointer); e.Handled = true; }
    private void TimelineScrubSurface_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => timelineScrubbing = false;
    private async void StartVideoPlayback()
    {
        if (!VideoTransportAvailable || Model.Project is not { } project) return;
        if (project.UsesYouTubePlayer && !ConnectivityService.Shared.Available(OnlineService.YouTube)) return;
        if (project.UsesYouTubePlayer)
        {
            if (YouTubePlayer.CoreWebView2 != null)
            {
                await YouTubePlayer.ExecuteScriptAsync($"window.vidiSeek?.({youtubePosition.ToString(CultureInfo.InvariantCulture)}); window.vidiPlay?.()");
                youtubePlaying = true;
                UpdatePlaybackControls();
            }
        }
        else { video.Play(); UpdatePlaybackControls(); }
    }
    /// <summary>
    /// Restores the project's saved playback toggles whenever the editor loads or refreshes
    /// that project, so the choice survives closing and reopening the app.
    /// </summary>
    private void ApplyProjectPlaybackPreferences(StudioProject project)
    {
        if (string.IsNullOrWhiteSpace(project.Id)) return;
        var narration = ProjectPlaybackPreferences.NarrationEnabled(Model.Settings, project);
        var follow = ProjectPlaybackPreferences.FollowEnabled(Model.Settings, project);
        applyingProjectPlaybackPreferences = true;
        try { Narration.IsOn = narration; Follow.IsOn = follow; }
        finally { applyingProjectPlaybackPreferences = false; }
        if (!follow) ClearFollowedSegments();
        UpdateDesktopMenuStates();
    }
    private void ReceiveProjectPlaybackPreference(ProjectPlaybackPreferenceChange change)
    {
        if (Model.Project is not { } project || project.Id != change.ProjectId) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (Model.Project is not { } current || current.Id != change.ProjectId) return;
            applyingProjectPlaybackPreferences = true;
            try
            {
                if (change.Preference == ProjectPlaybackPreference.Narration) Narration.IsOn = change.Enabled;
                else Follow.IsOn = change.Enabled;
            }
            finally { applyingProjectPlaybackPreferences = false; }
            if (change.Preference == ProjectPlaybackPreference.Narration && !change.Enabled) StopLiveNarration();
            else if (change.Preference == ProjectPlaybackPreference.Follow)
            {
                if (change.Enabled) UpdateActiveSegment(true);
                else ClearFollowedSegments();
            }
            UpdateDesktopMenuStates();
        });
    }
    private void Narration_Toggled(object sender, RoutedEventArgs e)
    {
        if (!ready || applyingProjectPlaybackPreferences) return;
        if (Model.Project is not { } project || string.IsNullOrWhiteSpace(project.Id)) return;
        ProjectPlaybackPreferences.SetNarrationEnabled(Model.Settings, project, Narration.IsOn);
        if (!Narration.IsOn) StopLiveNarration();
        UpdateDesktopMenuStates();
    }
    private void StopLiveNarration()
    {
        narrationPlayer.Pause();
        narrationPlayer.Source = null;
        if (activeCue != null) onDeviceNarrator.Stop();
        activeCue = null;
    }
    private void ClearFollowedSegments()
    {
        foreach (var active in activeSegmentRows) active.IsActive = false;
        activeSegmentRows.Clear();
    }
    private void Follow_Toggled(object sender, RoutedEventArgs e)
    {
        if (!ready || applyingProjectPlaybackPreferences) return;
        if (Model.Project is { } project && !string.IsNullOrWhiteSpace(project.Id))
            ProjectPlaybackPreferences.SetFollowEnabled(Model.Settings, project, Follow.IsOn);
        if (!Follow.IsOn)
        {
            ClearFollowedSegments();
        }
        else UpdateActiveSegment(true);
        UpdateDesktopMenuStates();
    }
    private void UpdateActiveSegment(bool forceScroll = false)
    {
        if (Section.SelectedIndex is not (0 or 2 or 3) || Segments.ItemsSource is not IEnumerable<Segment> rows) return;
        var currentRows = rows.Where(c => c.Start <= Position && Position < c.End).ToArray();
        var current = currentRows.FirstOrDefault();
        var nextActive = Follow.IsOn ? currentRows.ToHashSet() : new HashSet<Segment>();
        foreach (var previous in activeSegmentRows)
            if (!nextActive.Contains(previous)) previous.IsActive = false;
        foreach (var active in nextActive) active.IsActive = true;
        activeSegmentRows.Clear();
        activeSegmentRows.UnionWith(nextActive);
        if (!ReferenceEquals(current, highlightedSegment))
        {
            highlightedSegment = current;
            forceScroll = true;
        }
        if (current == null) return;
        if (Follow.IsOn && forceScroll) Segments.ScrollIntoView(current);
    }
    private async void PlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (!VideoTransportAvailable || Model.Project is not { } project) return;
        if (project.UsesYouTubePlayer)
        {
            if (!youtubePlaying && !ConnectivityService.Shared.Available(OnlineService.YouTube)) { await ShowError(new ConnectivityException(ConnectivityService.Shared.Reason(OnlineService.YouTube)!)); return; }
            if (YouTubePlayer.CoreWebView2 == null) return;
            await YouTubePlayer.ExecuteScriptAsync("window.vidiToggle?.()");
            youtubePlaying = !youtubePlaying;
        }
        else if (video.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) video.Pause(); else video.Play();
        UpdatePlaybackControls();
    }
    private bool IsVideoPlaying()
    {
        if (windowClosed || Model.Project == null) return false;
        if (Model.Project.UsesYouTubePlayer) return youtubePlaying;
        if (Model.Project.RequiresLocalYouTubePlayback && loadedPlaybackSource == null) return false;
        try { return video.PlaybackSession.PlaybackState == MediaPlaybackState.Playing; }
        // Windows can abort a media-state query while focus and media sources change.
        // A later playback event or timer tick refreshes the transport state.
        catch (System.Runtime.InteropServices.COMException ex) when (ex.HResult == unchecked((int)0x80004004)) { return false; }
    }
    private void UpdatePlaybackControls()
    {
        if (windowClosed) return;
        var playing = IsVideoPlaying();
        if (playing) videoPlaybackStarted = true;
        // Native controls can pause or buffer between timeline ticks. Detach the
        // current clip and cancel in-flight speech before showing Play again.
        else if (activeCue != null) StopLiveNarration();
        VideoStopButton.Visibility = videoPlaybackStarted ? Visibility.Visible : Visibility.Collapsed;
        VideoStopButton.IsEnabled = CanRunDesktopCommand("stop");
        VideoPlayPauseButton.IsEnabled = VideoTransportAvailable && Model.Project is { } project &&
            (playing || !project.UsesYouTubePlayer || ConnectivityService.Shared.Available(OnlineService.YouTube));
        ChoosePrivatePlaybackVideo.IsEnabled = Model.Project is { } current && CanChooseYouTubePlaybackVideo(current);
        VideoPlayPauseButton.Content = playing ? "\uE769" : "\uE768";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(VideoPlayPauseButton, playing ? "Pause video" : "Play video");
        SetShortcutTooltip(VideoPlayPauseButton, "play", !playing && Model.Project?.UsesYouTubePlayer == true
            ? ConnectivityService.Shared.Reason(OnlineService.YouTube) ?? "Play video" : playing ? "Pause video" : "Play video");
        UpdateDesktopPlaybackState();
    }
    private async void VideoStop_Click(object sender, RoutedEventArgs e) => await RunDesktopCommandAsync("stop");
    private void Rewind_Click(object sender, RoutedEventArgs e) { if (CanRunDesktopCommand("back")) Seek(Position - 5); }
    private void Forward_Click(object sender, RoutedEventArgs e) { if (CanRunDesktopCommand("forward")) Seek(Position + 5); }
    private async void Segment_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (Segments.SelectedItem is Segment segment)
        {
            if (editMode)
                await EditSegment(segment);
            else
                Seek(segment.Start);
        }
    }
    private async void Command_Click(object sender, RoutedEventArgs e)
    {
        var command = (string)((FrameworkElement)sender).Tag;
        if (Model.Project is not { } activeProject
            || activeProject.IntegrityPlaceholder
            || activeProject.Integrity?.ManifestUnreadable == true
            || activeProject.Integrity?.FolderMissing == true) return;
        if (activeProject.RequiresLocalYouTubePlayback && OnlineRequirements.PrivateYouTubeAnalysisCommand(command)) return;
        if (command == "synthesize-tts")
        {
            await SynthesizeNarrationWithConfirmationAsync();
            return;
        }
        if (Model.OnlineReason(command) is { } reason) { await ShowError(new ConnectivityException(reason)); return; }
        if (!Model.CanUse(command) && command != "prepare-video")
        {
            await ShowSettingsSectionAsync(3);
            return;
        }
        var sources = await ChooseLanguageSourcesAsync(command);
        if (sources == null) return;
        await Model.RunAsync(command, sources);
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) => Model.Cancel();
    private async void RenameProjectTitle_Click(object sender, RoutedEventArgs e)
    {
        try { await RunDesktopCommandAsync("rename-project"); }
        catch (Exception ex) { await ShowError(ex); }
    }
    private async void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (Model.Project is { } project) await RenameProjectAsync(project);
    }

    private async Task RenameProjectAsync(StudioProject project)
    {
        if (project.IntegrityPlaceholder || project.Integrity?.ManifestUnreadable == true) return;
        var name = new TextBox { Header = "Project name", Text = project.Name };
        if (await ShowDialogAsync(Dialog("Rename project", name)) != ContentDialogResult.Primary) return;
        if (Model.Project is not { } current || !string.Equals(current.Folder, project.Folder, StringComparison.OrdinalIgnoreCase))
            Model.Open(project.Folder);
        await Model.RunAsync("rename-project", new[] { "--name", name.Text });
        if (!desktopEditorVisible)
        {
            var renamed = Model.Projects.FirstOrDefault(item => string.Equals(item.Folder, project.Folder, StringComparison.OrdinalIgnoreCase));
            if (GalleryGrid.Visibility == Visibility.Visible) GalleryGrid.SelectedItem = renamed;
            else GalleryList.SelectedItem = renamed;
        }
        UpdateDesktopMenuStates();
    }
    private async void DeleteProject_Click(object sender, RoutedEventArgs e)
    {
        if (Model.Project is { } p) await DeleteProjectAsync(p);
    }

    private async Task DeleteProjectAsync(StudioProject p)
    {
        var folderExists = Directory.Exists(p.Folder);
        var damaged = p.Integrity?.IsDamaged == true || p.IntegrityPlaceholder;
        var title = folderExists
            ? (damaged ? "Delete damaged project" : "Move project to Recycle Bin")
            : "Remove missing project";
        var message = folderExists
            ? (damaged
                ? $"This project is marked as damaged. Move {p.Name} and all remaining files to the Recycle Bin?"
                : $"Move {p.Name} and all its media to the Recycle Bin?")
            : $"The project folder for {p.Name} no longer exists. Remove its entry from VidiStudio?";
        var action = folderExists ? "Move to Recycle Bin" : "Remove project";
        if (p.CloudVideo != null) message += " Only the local project is removed. The remote video is unchanged.";
        if (!await Confirm(title, message, action)) return;
        try
        {
            if (StudioProject.TryLoad(p.Folder) is { } currentProject &&
                currentProject.Id != p.Id)
            {
                await ShowErrorMessage("Project Changed", "Refresh the local project before trying again.");
                return;
            }
            var deletingLoadedProject = Model.Project is { } current
                && string.Equals(current.Folder, p.Folder, StringComparison.OrdinalIgnoreCase);
            if (deletingLoadedProject)
            {
                StopProjectPlayback(); video.Source = null; speech.Source = null; narrationPlayer.Source = null;
            }
            if (!await Model.DeleteProjectFolderAsync(p)) return;
            App.CloseEditorsForDeletedProject(p);
            if (!windowClosed) { RefreshGalleryCount(); UpdateProjectIntegrityUi(); }
        }
        catch (Exception ex) { await ShowError(ex); }
    }

    internal bool IsEditingFolder(string folder)
    {
        if (windowClosed) return false;
        var activeFolder = desktopEditorVisible ? Model.Project?.Folder ?? loadedProject
            : !windowReady.Task.IsCompleted ? initialProjectFolder : null;
        return string.Equals(activeFolder, ProjectFolderIdentity.Normalize(folder), StringComparison.OrdinalIgnoreCase);
    }

    internal void CloseDeletedProjectEditor()
    {
        StopProjectPlayback();
        SetSummaryEditMode(false);
        video.Source = speech.Source = narrationPlayer.Source = null;
        Model.Project = null;
        loadedProject = null;
        Close();
    }

    internal void RefreshAfterProjectDeletion(StudioProject project)
    {
        if (windowClosed) return;
        Model.ForgetProject(project);
        if (Model.Idle) { Model.Reload(); RefreshGalleryCount(); UpdateProjectIntegrityUi(); }
    }

    internal void RefreshProjectIntegrity()
    {
        if (!ready) return;
        if (Model.Project is { IntegrityPlaceholder: true } placeholder && StudioProject.IsManifestReadable(placeholder.Folder))
        {
            var wasEditorVisible = EditorWorkspace.Visibility == Visibility.Visible;
            Model.Open(placeholder.Folder);
            if (wasEditorVisible) ShowEditor();
            return;
        }
        if (EditorWorkspace.Visibility == Visibility.Visible)
            Model.RefreshProjectIntegrity();
        if (GalleryPanel.Visibility == Visibility.Visible &&
            Model.ReloadIfProjectsChanged(GallerySearch.Text, gallerySourceFilter))
            RefreshGalleryCount();
        UpdateProjectIntegrityUi();
    }

    private string? dismissedFileWarningFolder;

    private void UpdateProjectIntegrityUi()
    {
        if (ProjectIntegrityBar == null) return;
        if (EditorWorkspace.Visibility != Visibility.Visible || Model.Project is not { } p)
        {
            dismissedFileWarningFolder = null;
            ProjectIntegrityBar.IsOpen = false;
            UpdateInspectorIntegrityButton(null);
            return;
        }
        var report = p.Integrity ?? ProjectIntegrityAuditor.Audit(p.ToIntegrityManifest());
        p.Integrity = report;
        if (report.IsHealthy)
        {
            dismissedFileWarningFolder = null;
            ProjectIntegrityBar.IsOpen = false;
            UpdateInspectorIntegrityButton(null);
            return;
        }
        UpdateInspectorIntegrityButton(report);
        if (!string.Equals(dismissedFileWarningFolder, p.Folder, StringComparison.OrdinalIgnoreCase))
            dismissedFileWarningFolder = null;
        ProjectIntegrityBar.Severity = report.IsDamaged ? InfoBarSeverity.Error : InfoBarSeverity.Warning;
        ProjectIntegrityBar.Title = report.IsDamaged
            ? $"“{p.Name}” needs attention"
            : $"“{p.Name}” has missing files";
        ProjectIntegrityBar.Message = ProjectIntegrityBannerMessage(report);

        var folderExists = Directory.Exists(p.Folder);
        ProjectIntegrityPrimaryAction.Content = report.IsDamaged
            ? (folderExists ? "Delete project…" : "Remove project…")
            : "Review issues…";
        if (report.IsDamaged)
        {
            ProjectIntegrityPrimaryAction.ClearValue(FrameworkElement.StyleProperty);
            ProjectIntegrityPrimaryAction.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 229, 43, 50));
        }
        else
        {
            ProjectIntegrityPrimaryAction.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            ProjectIntegrityPrimaryAction.ClearValue(Control.ForegroundProperty);
        }
        ProjectIntegrityPrimaryAction.IsEnabled = Model.Idle;
        ProjectIntegrityDetailsButton.Content = $"Review {report.Problems.Count} issue{(report.Problems.Count == 1 ? "" : "s")}…";
        ProjectIntegrityDetailsButton.Visibility = report.IsDamaged ? Visibility.Visible : Visibility.Collapsed;
        ProjectIntegrityDetailsButton.IsEnabled = Model.Idle;
        ProjectIntegrityFinderButton.Visibility = report.CanShowInFinder ? Visibility.Visible : Visibility.Collapsed;

        var videoArtifacts = report.CanRegenerateVideoArtifacts;
        var narration = report.CanRegenerateNarration && (Model.CanNarrate || !videoArtifacts);
        ProjectIntegrityRegenerateButton.Visibility = narration || videoArtifacts ? Visibility.Visible : Visibility.Collapsed;
        ProjectIntegrityRegenerateButton.Content = narration ? "Regenerate missing narration" : "Regenerate video details & pictures";
        ProjectIntegrityRegenerateButton.Tag = narration ? "narration" : "video";
        ProjectIntegrityRegenerateButton.IsEnabled = Model.Idle && (!narration || Model.CanNarrate);
        ProjectIntegrityBar.IsOpen = dismissedFileWarningFolder == null;
    }

    private void ProjectIntegrityBar_Closing(InfoBar sender, InfoBarClosingEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton) DismissFileWarning();
    }

    private void DismissFileWarning()
    {
        if (Model.Project is not { } project || EditorWorkspace.Visibility != Visibility.Visible) return;
        dismissedFileWarningFolder = project.Folder;
        ProjectIntegrityBar.IsOpen = false;
        UpdateDesktopMenuStates();
        DispatcherQueue.TryEnqueue(() => TopInspectorToggle.Focus(FocusState.Programmatic));
    }

    private static string ProjectIntegrityBannerMessage(ProjectIntegrityReport report)
    {
        if (report.FolderMissing)
            return "The project folder is missing. Restore it, or remove this project entry.";
        if (report.ManifestUnreadable)
            return "project.json is missing or damaged. Restore it from a backup, or delete the project.";
        if (report.Problems.Any(problem => problem.Category == ProjectFileCategory.Source))
            return "The original video is missing. Playback, analysis, and video exports are unavailable.";
        if (report.IsDamaged)
            return "Most project files are missing. Review the remaining files or delete the project.";
        if (report.Problems.Count == 1)
        {
            var problem = report.Problems[0];
            return problem.Category switch
            {
                ProjectFileCategory.Narration => $"Narration audio is missing for {problem.MissingCount} AD segment{(problem.MissingCount == 1 ? "" : "s")}. It can be regenerated.",
                ProjectFileCategory.Thumbnails => "Timeline pictures are missing. They can be regenerated from the original video.",
                ProjectFileCategory.Metadata => "Video details are missing. They can be regenerated from the original video.",
                ProjectFileCategory.Exports => $"{problem.MissingCount} exported file{(problem.MissingCount == 1 ? "" : "s")} missing. Export again to recreate {(problem.MissingCount == 1 ? "it" : "them")}.",
                _ => "Some project files are missing."
            };
        }
        return $"{report.MissingTrackedFiles} of {report.TotalTrackedFiles} tracked files are missing. Generated files can usually be regenerated.";
    }

    private void UpdateInspectorIntegrityButton(ProjectIntegrityReport? report)
    {
        if (InspectorIntegrityButton != null)
            InspectorIntegrityButton.Visibility = report is { IsHealthy: false } ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OpenInspectorIntegrity_Click(object sender, RoutedEventArgs e)
    {
        if (RecheckProjectIntegrity() is { IsHealthy: false } report)
            await ShowProjectIntegrityDetailsAsync(report);
    }

    private async void ProjectIntegrityPrimaryAction_Click(object sender, RoutedEventArgs e)
    {
        if (RecheckProjectIntegrity() is not { IsHealthy: false } report || Model.Project is not { } p) return;
        if (report.IsDamaged) await DeleteProjectAsync(p);
        else await ShowProjectIntegrityDetailsAsync(report);
    }

    private async void ProjectIntegrityDetails_Click(object sender, RoutedEventArgs e)
    {
        if (RecheckProjectIntegrity() is { IsHealthy: false } report)
            await ShowProjectIntegrityDetailsAsync(report);
    }

    private ProjectIntegrityReport? RecheckProjectIntegrity()
    {
        RefreshProjectIntegrity();
        if (Model.Project is not { } project) return null;
        App.RefreshListedProjectIntegrity(project.Folder);
        return project.Integrity;
    }

    private async void ProjectIntegrityRegenerate_Click(object sender, RoutedEventArgs e)
    {
        if (Model.Busy || Model.Project == null) return;
        if (((FrameworkElement)sender).Tag as string == "narration")
            await SynthesizeNarrationWithConfirmationAsync(new[] { "--changed" });
        else
            await Model.RunAsync("prepare-video");
        RefreshProject();
    }

    private async Task ShowProjectIntegrityDetailsAsync(ProjectIntegrityReport report)
    {
        var tint = report.IsDamaged
            ? Windows.UI.Color.FromArgb(255, 229, 43, 50)
            : Windows.UI.Color.FromArgb(255, 199, 122, 0);
        var content = new StackPanel { Spacing = 14, MaxWidth = 700 };

        var heading = new StackPanel { Spacing = 5 };
        heading.Children.Add(new TextBlock
        {
            Text = report.ProjectName,
            FontSize = 22,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        statusRow.Children.Add(new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(32, tint.R, tint.G, tint.B)),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = report.IsDamaged ? "Damaged" : "Needs Attention",
                Foreground = new SolidColorBrush(tint),
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            }
        });
        statusRow.Children.Add(new TextBlock
        {
            Text = $"{report.Problems.Count} issue{(report.Problems.Count == 1 ? "" : "s")} · {report.MissingTrackedFiles} of {report.TotalTrackedFiles} tracked files missing or unreadable",
            FontSize = 12,
            Opacity = .6,
            VerticalAlignment = VerticalAlignment.Center
        });
        heading.Children.Add(statusRow);
        heading.Children.Add(new TextBlock
        {
            Text = report.Message,
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            Opacity = .78
        });
        content.Children.Add(heading);

        var issues = new StackPanel { Spacing = 10 };
        foreach (var problem in report.Problems)
            issues.Children.Add(ProjectIntegrityProblemCard(problem, tint));
        content.Children.Add(new ScrollViewer
        {
            Content = issues,
            MaxHeight = 430,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });

        var dialog = new ContentDialog
        {
            Title = "Project File Issues",
            Content = content,
            CloseButtonText = "Done"
        };
        await ShowDialogAsync(dialog, 780, 660);
    }

    private static UIElement ProjectIntegrityProblemCard(ProjectFileProblem problem, Windows.UI.Color tint)
    {
        var problemTint = problem.IsCritical
            ? Windows.UI.Color.FromArgb(255, 229, 43, 50)
            : tint;
        var stack = new StackPanel { Spacing = 8 };

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        titleRow.Children.Add(new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(32, problemTint.R, problemTint.G, problemTint.B)),
            Child = new FontIcon
            {
                Glyph = problem.IconGlyph,
                FontSize = 13,
                Foreground = new SolidColorBrush(problemTint),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });
        var titleText = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        titleText.Children.Add(new TextBlock
        {
            Text = problem.Title,
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        titleText.Children.Add(new TextBlock
        {
            Text = problem.Detail,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Opacity = .7
        });
        titleRow.Children.Add(titleText);
        stack.Children.Add(titleRow);

        stack.Children.Add(new TextBlock
        {
            Text = problem.Impact,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Opacity = .72
        });

        if (!string.IsNullOrWhiteSpace(problem.Recovery))
        {
            var recovery = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            recovery.Children.Add(new FontIcon
            {
                Glyph = "\uE82F",
                FontSize = 12,
                Foreground = new SolidColorBrush(problemTint),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 0, 0)
            });
            recovery.Children.Add(new TextBlock
            {
                Text = problem.Recovery,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Opacity = .72
            });
            stack.Children.Add(recovery);
        }

        if (problem.MissingFiles.Count > 0)
        {
            var files = new StackPanel { Spacing = 3 };
            files.Children.Add(new TextBlock
            {
                Text = "Missing files",
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Opacity = .65
            });
            var fileList = new StackPanel { Spacing = 3 };
            foreach (var file in problem.MissingFiles)
            {
                fileList.Children.Add(new TextBlock
                {
                    Text = file.DisplayName,
                    FontFamily = new FontFamily("Cascadia Mono"),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true
                });
            }
            var fileScroll = new ScrollViewer
            {
                Content = fileList,
                MaxHeight = 132,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            files.Children.Add(fileScroll);
            stack.Children.Add(new Border
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(18, 128, 128, 128)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10),
                Child = files
            });
        }

        return new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(18, tint.R, tint.G, tint.B)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(45, tint.R, tint.G, tint.B)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            Child = stack
        };
    }
    private async void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (Model.Project is { } project) await RevealProjectAsync(project);
    }
    private async Task RevealProjectAsync(StudioProject project)
    {
        try { await Launcher.LaunchFolderPathAsync(project.Folder); }
        catch (Exception ex) { await ShowError(ex); }
    }
    /// <summary>Opens the project's project.json in the default app for JSON files.</summary>
    private async void OpenConfiguration_Click(object sender, RoutedEventArgs e)
    {
        if (Model.Project is { } project) await OpenProjectConfigurationAsync(project);
    }
    private async Task OpenProjectConfigurationAsync(StudioProject project)
    {
        if (!Model.Settings.GetBool("developerMode") || !Model.Idle || string.IsNullOrWhiteSpace(project.Folder)) return;
        var manifest = Path.Combine(project.Folder, "project.json");
        if (!File.Exists(manifest)) return;
        try { await Launcher.LaunchFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(manifest)); }
        catch (Exception ex) { await ShowError(ex); }
    }
    private void SelectAll_Click(object sender, RoutedEventArgs e) { if (!editMode) EditMode_Click(sender, e); Segments.SelectAll(); }
    private void Deselect_Click(object sender, RoutedEventArgs e) => Segments.SelectedItems.Clear();
    private async void Add_Click(object sender, RoutedEventArgs e) => await EditSegment(null);
    private async void SegmentEditRow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is Segment segment)
            await EditSegment(segment);
    }
    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (!editMode || Model.Busy) return;
        if ((sender as FrameworkElement)?.Tag is Segment tagged)
        {
            await EditSegment(tagged);
            return;
        }
        if (Segments.SelectedItems.Count > 0)
        {
            foreach (var segment in Segments.SelectedItems.Cast<Segment>().ToList())
                await EditSegment(segment);
            return;
        }
        if (Segments.SelectedItem is Segment single)
        {
            await EditSegment(single);
        }
    }
    private static string ValidationKey(Segment segment) => (segment.IsDescription ? "ad:" : "transcript:") + segment.Id;
    private bool validationShowcaseActive;
    private string? validationHighlightKey;

    private async Task EditSegment(Segment? existing, string? initialText = null)
    {
        if (Model.Busy || Section.SelectedIndex is not (0 or 2 or 3) || Model.Project is not { } p) return;
        var isDescription = existing?.IsDescription ?? (Section.SelectedIndex != 0);
        var maxDuration = p.Duration;
        var initialStart = existing?.Start ?? Position;
        var initialEnd = existing?.End ?? Math.Min(maxDuration, initialStart + (isDescription ? 3.0 : 4.0));
        if (initialEnd <= initialStart) initialEnd = Math.Min(maxDuration, initialStart + 1.0);

        var title = existing == null
            ? (isDescription ? "Add Audio Description Segment" : "Add Transcript Segment")
            : $"Edit {(isDescription ? "Audio Description" : "Transcript")} Segment";

        var timingEditor = new Views.SegmentTimingEditor(initialStart, initialEnd, maxDuration, () => Position);
        var startPicker = timingEditor.StartPicker;
        var endPicker = timingEditor.EndPicker;

        var timingTitle = new TextBlock
        {
            Text = "Timing",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontSize = 15
        };

        var errorIcon = new FontIcon
        {
            Glyph = "\uE783",
            FontSize = 14,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 239, 68, 68))
        };
        var errorTitle = new TextBlock
        {
            Text = "Timing error",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontSize = 13,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 239, 68, 68))
        };
        var errorHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { errorIcon, errorTitle }
        };
        var errorList = new StackPanel { Spacing = 4 };
        var errorFooter = new TextBlock
        {
            Text = isDescription
                ? "Adjust the start or end time so the audio description plays only in a clear gap."
                : "Adjust the start or end time so transcript and Audio Description segments do not overlap.",
            FontSize = 12,
            Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush,
            TextWrapping = TextWrapping.Wrap
        };
        var errorStack = new StackPanel { Spacing = 6, Children = { errorHeader, errorList, errorFooter } };
        var validationBorder = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(30, 239, 68, 68)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(160, 239, 68, 68)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10, 12, 10),
            Visibility = Visibility.Collapsed,
            Child = errorStack
        };

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(validationBorder,"segment-timing-validation");
        var textBox = new TextBox
        {
            Header = isDescription ? "Audio description text" : "Transcript text",
            Text = initialText ?? existing?.Text ?? "",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = isDescription ? 130 : 95,
            PlaceholderText = isDescription ? "Describe visual events or details in this scene..." : "Spoken words or dialogue..."
        };

        var originPicker = new ComboBox
        {
            Header = "Provenance",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "AI-generated", "AI-generated · modified", "Imported", "Imported · modified", "Manually added", "Origin unknown" }
        };
        var originIds = new[] { "ai", "ai_modified", "imported", "imported_modified", "manual", "unknown" };
        originPicker.SelectedIndex = Math.Max(0, Array.IndexOf(originIds, existing?.Origin ?? "manual"));
        ToolTipService.SetToolTip(originPicker, "Choose a provenance label. The manual choice persists and is not overwritten by automatic inference.");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(originPicker, "Provenance");

        var ocrPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 10 };
        var ocrStatus = new TextBlock { FontSize = 12, Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        var ocrButton = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new FontIcon { Glyph = "\uE7BA", FontSize = 13 }, new TextBlock { Text = "Read Frame Text at Start" } } },
            IsEnabled = Model.CanUse("capture-frame")
        };
        ToolTipService.SetToolTip(ocrButton, Model.CanUse("capture-frame") ? "Read text from the video frame at the segment start time and use it as the description" : "Check the selected provider in Settings > AI to read frame text");
        ocrPanel.Children.Add(ocrStatus);
        ocrPanel.Children.Add(ocrButton);
        var readingFrame = false;
        ocrButton.Click += async (_, _) =>
        {
            if (!Model.CanUse("capture-frame"))
            {
                await ShowSettingsSectionAsync(3);
                return;
            }
            readingFrame = true;
            ocrButton.IsEnabled = false;
            ocrStatus.Visibility = Visibility.Visible;
            ocrStatus.Text = "Reading frame text…";
            try
            {
                var targetTime = double.IsFinite(startPicker.Value) ? startPicker.Value : Position;
                var captureResult = await Model.RunAsync("capture-frame", new[] { "--timestamp", targetTime.ToString(CultureInfo.InvariantCulture) });
                var evt = captureResult.FirstOrDefault(x => x.Data.TryGetProperty("screenText", out _));
                var screenText = evt?.Data.GetProperty("screenText").GetString();
                if (!string.IsNullOrWhiteSpace(screenText))
                {
                    textBox.Text = screenText;
                    ocrStatus.Text = "Screen text added to the description.";
                }
                else
                {
                    ocrStatus.Text = "No readable text was found at the segment start time.";
                }
            }
            catch (Exception ex)
            {
                ocrStatus.Text = "Could not read frame text: " + ex.Message;
            }
            finally
            {
                readingFrame = false;
                ocrButton.IsEnabled = true;
            }
        };

        var hintBox = new TextBox
        {
            Header = "Re-analysis hint",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 65,
            PlaceholderText = isDescription
                ? "e.g. Focus on the character's facial expression and the sign in the background..."
                : "e.g. Dialogue is in French with English subtitles..."
        };

        var contentStack = new StackPanel { MaxWidth = 580, HorizontalAlignment = HorizontalAlignment.Stretch, Spacing = 14 };
        contentStack.Children.Add(timingTitle);
        contentStack.Children.Add(timingEditor);
        contentStack.Children.Add(validationBorder);

        contentStack.Children.Add(new TextBlock { Text = isDescription ? "Audio Description" : "Transcript", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 15 });
        contentStack.Children.Add(textBox);
        contentStack.Children.Add(originPicker);
        if (isDescription) contentStack.Children.Add(ocrPanel);

        contentStack.Children.Add(new TextBlock { Text = "Re-analysis hint (Optional)", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 15 });
        contentStack.Children.Add(hintBox);

        var scrollViewer = new ScrollViewer
        {
            Content = contentStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 520
        };
        scrollViewer.Loaded += (_, _) => scrollViewer.ChangeView(null, 0, null, true);

        var showIssue = new Button { Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Right };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(showIssue, "show-validation-issue");
        var dialogLayout = new Grid { RowSpacing = 12 };
        dialogLayout.RowDefinitions.Add(new RowDefinition());
        dialogLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        dialogLayout.Children.Add(scrollViewer);
        var editActions = new Grid { ColumnSpacing = 8 };
        editActions.ColumnDefinitions.Add(new ColumnDefinition());
        editActions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(showIssue, 1);
        editActions.Children.Add(showIssue);
        Grid.SetRow(editActions, 1);
        dialogLayout.Children.Add(editActions);
        var dialog = Dialog(title, dialogLayout, "Save Segment");
        const string synthesisCommand = "segment-one-synthesize";
        Button? synthesize = null;
        MenuFlyoutItem? synthesizeMenuItem = null;
        var synthesisRequested = false;
        if (existing?.IsDescription == true)
        {
            var label = existing.HasAudioFile ? "Resynthesize Audio" : "Synthesize Audio";
            synthesize = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
                    Children = { DesktopCommandIcon(synthesisCommand, existing), new TextBlock { Text = label } } }
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(synthesize, label);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(synthesize, "segment-editor-synthesize-audio");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(synthesize, "Saves your edits and generates narration for this segment.");
            var menu = Views.MenuAccessKeys.Create();
            synthesizeMenuItem = new MenuFlyoutItem { Text = label, Icon = DesktopCommandIcon(synthesisCommand, existing) };
            menu.Items.Add(synthesizeMenuItem);
            AssignMenuAccessKeys(menu.Items);
            synthesize.ContextFlyout = menu;
            synthesize.Click += (_, _) => RequestSynthesis();
            synthesizeMenuItem.Click += (_, _) => RequestSynthesis();
            editActions.Children.Insert(0, synthesize);
        }
        dialog.SecondaryButtonText = "Re-Analyze This Segment";

        string PreciseTimecode(double sec) => TimeSpan.FromSeconds(Math.Max(0, sec)).ToString(@"hh\:mm\:ss\.fff");
        string SegmentExcerpt(string s)
        {
            var collapsed = System.Text.RegularExpressions.Regex.Replace(s?.Trim() ?? "", @"\s+", " ");
            return collapsed.Length > 80 ? collapsed[..77] + "…" : collapsed;
        }

        List<string> ValidateTiming(double s, double e)
        {
            var errors = new List<string>();
            if (!double.IsFinite(s) || !double.IsFinite(e))
            {
                errors.Add("Start and end times must be valid numbers.");
                return errors;
            }
            if (s < 0 || e < 0 || s > maxDuration || e > maxDuration)
            {
                errors.Add($"Start and end times must be within {NarrationTimeFormat.Timestamp(maxDuration)} (video duration).");
            }
            if (e <= s)
            {
                errors.Add("End time must be after start time.");
            }
            if (s >= 0 && e > s && e <= maxDuration)
            {
                var allRows = p.Transcript.Concat(p.Cues);
                var currentId = existing?.Id ?? "";
                var overlaps = allRows
                    .Where(other => (other.Id != currentId || other.IsDescription != isDescription) && s < other.End && e > other.Start)
                    .OrderBy(other => other.Start)
                    .ToList();
                foreach (var other in overlaps)
                {
                    var kind = other.IsDescription ? "audio description" : "transcript";
                    errors.Add($"Overlaps {kind} segment #{other.SegmentNumber} {PreciseTimecode(other.Start)} to {PreciseTimecode(other.End)}: {SegmentExcerpt(other.Text)}");
                }
            }
            return errors;
        }

        List<Segment> ValidationTargets() => p.Transcript.Concat(p.Cues)
            .Where(other => (other.Id != existing?.Id || other.IsDescription != isDescription)
                && double.IsFinite(startPicker.Value) && double.IsFinite(endPicker.Value)
                && startPicker.Value >= 0 && endPicker.Value > startPicker.Value && endPicker.Value <= maxDuration
                && startPicker.Value < other.End && endPicker.Value > other.Start)
            .OrderBy(other => other.Start).ThenBy(ValidationKey).ToList();
        string ValidationTitle()
        {
            var targets = ValidationTargets();
            if (targets.Count > 0 && targets.All(s => s.IsDescription)) return "Show Description";
            if (targets.Count > 0 && targets.All(s => !s.IsDescription)) return "Show Transcript";
            return targets.Count > 1 ? "Show Validation Issues" : "Show Validation Issue";
        }
        bool showcaseRequested = false;
        void ShowValidationIssue()
        {
            if (ValidateTiming(startPicker.Value, endPicker.Value).Count == 0 || showcaseRequested) return;
            if (ValidationTargets().Count == 0)
            {
                validationBorder.StartBringIntoView();
                validationBorder.BorderThickness = new Thickness(3);
                var reset = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                reset.Tick += (_, _) => { reset.Stop(); validationBorder.BorderThickness = new Thickness(1); };
                reset.Start();
            }
            else { showcaseRequested = true; dialog.Hide(); }
        }
        showIssue.Click += (_, _) => ShowValidationIssue();
        var issueMenu = Vidi_Studio_Windows.Views.MenuAccessKeys.Create();
        var issueMenuItem = new MenuFlyoutItem { Tag = "show-validation-issue-menu", Icon = new FontIcon { Glyph = "\uE946" } };
        issueMenuItem.Click += (_, _) => ShowValidationIssue();
        issueMenu.Items.Add(issueMenuItem);
        issueMenu.Opening += (_, _) => { issueMenuItem.Text = ValidationTitle(); issueMenuItem.IsEnabled = showIssue.Visibility == Visibility.Visible; };
        showIssue.ContextFlyout = issueMenu;
        var showIssueShortcut = new KeyboardAccelerator { Key = VirtualKey.V, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu };
        showIssueShortcut.Invoked += (_, args) => { args.Handled = true; ShowValidationIssue(); };
        dialog.KeyboardAccelerators.Add(showIssueShortcut);
        var validationSound = new MediaPlayer { AudioCategory = MediaPlayerAudioCategory.SoundEffects };
        var previousErrors = new HashSet<string>();
        var lastValidationSound = DateTime.MinValue;
        bool CanSynthesizeDraft() =>
            existing?.IsDescription == true && Model.Project?.Id == p.Id && !readingFrame
            && CanRunRowCommand(synthesisCommand, existing)
            && !string.IsNullOrWhiteSpace(textBox.Text)
            && ValidateTiming(startPicker.Value, endPicker.Value).Count == 0
            && (!existing.AudioReady || existing.Text.Trim() != textBox.Text.Trim()
                || Math.Abs(existing.Start - startPicker.Value) > 0.001
                || Math.Abs(existing.End - endPicker.Value) > 0.001);

        void RequestSynthesis()
        {
            if (!CanSynthesizeDraft()) return;
            synthesisRequested = true;
            dialog.Hide();
        }

        void UpdateSynthesisState()
        {
            if (synthesize != null)
                synthesizeMenuItem!.IsEnabled = synthesize.IsEnabled = CanSynthesizeDraft();
        }

        void OnSynthesisAvailabilityChanged(object? sender, EventArgs e)
        {
            dialog.DispatcherQueue.TryEnqueue(UpdateSynthesisState);
        }

        void UpdateDialogState()
        {
            var s = startPicker.Value;
            var e = endPicker.Value;
            var errors = ValidateTiming(s, e);
            var introduced = errors.Any(error => !previousErrors.Contains(error));
            previousErrors = errors.ToHashSet();
            if (introduced && Model.Settings.GetBool("soundWhenTimingInvalid", true) && (DateTime.UtcNow - lastValidationSound).TotalMilliseconds > 350)
            {
                var soundPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds", "Buzzer1.wav");
                if (File.Exists(soundPath))
                {
                    validationSound.Source = MediaSource.CreateFromUri(new Uri(soundPath));
                    validationSound.Play();
                    lastValidationSound = DateTime.UtcNow;
                }
            }
            showIssue.Content = ValidationTitle();
            showIssue.Visibility = errors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (errors.Count > 0)
            {
                errorTitle.Text = errors.Count == 1 ? "Timing error" : $"{errors.Count} timing errors";
                errorList.Children.Clear();
                foreach (var err in errors)
                    errorList.Children.Add(new TextBlock { Text = err, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                validationBorder.Visibility = Visibility.Visible;
                dialog.IsPrimaryButtonEnabled = false;
            }
            else
            {
                validationBorder.Visibility = Visibility.Collapsed;
                dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(textBox.Text);
            }

            dialog.IsSecondaryButtonEnabled = Model.Idle && double.IsFinite(s) && double.IsFinite(e) && s >= 0 && e > s && e <= maxDuration;
            UpdateSynthesisState();
        }

        startPicker.ValueChanged += (_, _) => UpdateDialogState();
        endPicker.ValueChanged += (_, _) => UpdateDialogState();
        textBox.TextChanged += (_, _) => UpdateDialogState();
        UpdateDialogState();

        var ocrEnabledToken = ocrButton.RegisterPropertyChangedCallback(Control.IsEnabledProperty, (_, _) => UpdateSynthesisState());
        if (synthesize != null)
        {
            ConnectivityService.Shared.Changed += OnSynthesisAvailabilityChanged;
            Model.PropertyChanged += OnSynthesisAvailabilityChanged;
        }
        ContentDialogResult result;
        try
        {
            do
            {
                showcaseRequested = false;
                result = await ShowDialogAsync(dialog, 680, 720);
                if (!showcaseRequested) break;
                var originalSection = Section.SelectedIndex;
                var originalEditMode = editMode;
                var originalSelection = Segments.SelectedItems.Cast<Segment>().ToList();
                validationShowcaseActive = true;
                var returnRequested = new TaskCompletionSource<bool>();
                var returnToEdit = new Button { Content = "Return to Edit", HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16) };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(returnToEdit, "validation-return-to-edit");
                returnToEdit.Click += (_, _) => returnRequested.TrySetResult(true);
                var returnMenu = Vidi_Studio_Windows.Views.MenuAccessKeys.Create();
                var returnItem = new MenuFlyoutItem { Text = "Return to Edit", Icon = new FontIcon { Glyph = "\uE70F" } };
                returnItem.Click += (_, _) => returnRequested.TrySetResult(true);
                returnMenu.Items.Add(returnItem);
                returnToEdit.ContextFlyout = returnMenu;
                var showcaseOverlay = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Child = returnToEdit };
                var returnKey = new KeyboardAccelerator { Key = VirtualKey.Escape };
                returnKey.Invoked += (_, args) => { args.Handled = true; returnRequested.TrySetResult(true); };
                showcaseOverlay.KeyboardAccelerators.Add(returnKey);
                Root.Children.Add(showcaseOverlay);
                returnToEdit.Focus(FocusState.Programmatic);
                try
                {
                    video.Pause();
                    foreach (var issueTarget in ValidationTargets())
                    {
                        if (Model.Project?.Id != p.Id || returnRequested.Task.IsCompleted) break;
                        validationHighlightKey = ValidationKey(issueTarget);
                        Section.SelectedIndex = issueTarget.IsDescription ? 2 : 0;
                        RenderSection();
                        Segments.ScrollIntoView(issueTarget);
                        Segments.UpdateLayout();
                        if (Segments.ContainerFromItem(issueTarget) is ListViewItem item)
                        {
                            item.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(90, 255, 160, 0));
                            item.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Orange);
                            item.BorderThickness = new Thickness(3);
                            var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(item)
                                ?? Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(item);
                            peer?.RaiseNotificationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.Other,
                                Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantMostRecent,
                                $"Timing validation issue: {issueTarget.SegmentNumberLabel}, {PreciseTimecode(issueTarget.Start)} to {PreciseTimecode(issueTarget.End)}: {issueTarget.Text}", "timing-validation");
                            await Task.WhenAny(Task.Delay(2000), returnRequested.Task);
                            item.ClearValue(Control.BackgroundProperty);
                            item.ClearValue(Control.BorderBrushProperty);
                            item.ClearValue(Control.BorderThicknessProperty);
                        }
                        else await Task.WhenAny(Task.Delay(2000), returnRequested.Task);
                    }
                }
                finally
                {
                    validationHighlightKey = null;
                    Section.SelectedIndex = originalSection;
                    if (editMode != originalEditMode) EditMode_Click(this, new RoutedEventArgs());
                    RenderSection();
                    foreach (var item in originalSelection) if (Segments.Items.Contains(item) && !Segments.SelectedItems.Contains(item)) Segments.SelectedItems.Add(item);
                    Root.Children.Remove(showcaseOverlay);
                    validationShowcaseActive = false;
                }
            } while (Model.Project?.Id == p.Id);
        }
        finally
        {
            if (synthesize != null)
            {
                ConnectivityService.Shared.Changed -= OnSynthesisAvailabilityChanged;
                Model.PropertyChanged -= OnSynthesisAvailabilityChanged;
            }
            ocrButton.UnregisterPropertyChangedCallback(Control.IsEnabledProperty, ocrEnabledToken);
            validationSound.Dispose();
        }

        if (result == ContentDialogResult.None && !synthesisRequested) return;
        if (ValidateTiming(startPicker.Value, endPicker.Value).Count > 0 || Model.Project?.Id != p.Id || !Model.Idle) return;
        if (synthesisRequested && !CanSynthesizeDraft()) return;

        if (result == ContentDialogResult.Secondary)
        {
            Directory.CreateDirectory(SettingsStore.DirectoryPath);
            var path = Path.Combine(SettingsStore.DirectoryPath, Guid.NewGuid() + ".json");
            try
            {
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new
                {
                    id = existing?.Id ?? Guid.NewGuid().ToString(),
                    start = startPicker.Value,
                    end = endPicker.Value,
                    text = textBox.Text.Trim(),
                    hint = hintBox.Text.Trim()
                }));
                await Model.RunAsync(isDescription ? "reanalyze-segment" : "reanalyze-transcript-segment", new[] { "--input", path });
            }
            finally { if (File.Exists(path)) File.Delete(path); }
            return;
        }

        var draft = existing == null
            ? new Segment { Origin = "manual" }
            : JsonSerializer.Deserialize<Segment>(JsonSerializer.Serialize(existing, Json.Options), Json.Options)!;
        draft.Start = startPicker.Value;
        draft.End = endPicker.Value;
        draft.Text = textBox.Text.Trim();
        draft.IsDescription = isDescription;
        var selectedOrigin = originIds[Math.Clamp(originPicker.SelectedIndex, 0, originIds.Length - 1)];
        draft.Origin = selectedOrigin;
        draft.OriginOverride = true;

        if (synthesisRequested && existing != null &&
            draft.Start == existing.Start && draft.End == existing.End && draft.Text == existing.Text && draft.Origin == existing.Origin)
        {
            await RunSegmentRowCommandAsync(synthesisCommand, existing);
            return;
        }

        var transcript = p.Transcript.ToList();
        var cues = p.Cues.ToList();
        var target = isDescription ? cues : transcript;
        var index = target.FindIndex(c => c.Id == draft.Id);
        if (index >= 0) target[index] = draft; else target.Add(draft);
        var saved = await Model.SaveSegmentsAsync(transcript.OrderBy(c => c.Start), cues.OrderBy(c => c.Start));
        // The edit can move the cue outside the active filter. Only synthesize
        // the saved draft in the original project, irrespective of row visibility.
        if (synthesisRequested && saved && Model.Project is { } current &&
            current.Id == p.Id && current.Folder == p.Folder &&
            current.Cues.FirstOrDefault(item => item.Id == draft.Id) is { } savedCue &&
            savedCue.Text == draft.Text && Math.Abs(savedCue.Start - draft.Start) <= 0.001 &&
            Math.Abs(savedCue.End - draft.End) <= 0.001)
            await SynthesizeSegmentNarrationAsync(savedCue);
    }
    private async void DeleteSegments_Click(object sender, RoutedEventArgs e)
    {
        if (Model.Project is not { } p || Segments.SelectedItems.Count == 0) return;
        if (!await Confirm("Delete selected segments", "Selected text and associated narration are permanently removed. Existing exports are invalidated.", "Delete")) return;
        var selected = Segments.SelectedItems.Cast<Segment>().Select(c => c.Id).ToHashSet();
        StopSegmentPreview();
        await Model.SaveSegmentsAsync(p.Transcript.Where(c => !selected.Contains(c.Id)), p.Cues.Where(c => !selected.Contains(c.Id)));
    }
    private async void Undo_Click(object sender, RoutedEventArgs e) => await Model.RunAsync(Section.SelectedIndex == 0 ? "undo-transcript" : "undo-cues");
    private async void Redo_Click(object sender, RoutedEventArgs e) => await Model.RunAsync(Section.SelectedIndex == 0 ? "redo-transcript" : "redo-cues");
    private async Task<bool> ConfirmNarrationVoiceChangeAsync()
    {
        if (Model.Project is not { } p) return false;
        var narratedCues = p.Cues.Where(c => c.HasAudioFile || !string.IsNullOrEmpty(c.Audio) || !string.IsNullOrEmpty(c.ResolvedAudioVoice)).ToList();
        if (narratedCues.Count == 0) return true;
        var selectedEngine = Model.CurrentNarrationEngine();
        var selectedVoice = Model.CurrentNarrationVoice();
        var existingLabels = new List<string>();
        var hasDifferentVoice = false;
        foreach (var cue in narratedCues)
        {
            var cueEngine = cue.ResolvedAudioEngine ?? p.NarrationEngine ?? "windows-core";
            var cueVoice = cue.ResolvedAudioVoice ?? p.NarrationVoice ?? "System default";
            var label = NarrationVoiceFormatting.CombinedLabel(cueVoice, cueEngine);
            if (!existingLabels.Contains(label)) existingLabels.Add(label);
            if (!NarrationVoiceFormatting.VoicesMatch(cueEngine, cueVoice, selectedEngine, selectedVoice))
                hasDifferentVoice = true;
        }
        if (!string.IsNullOrWhiteSpace(p.NarrationEngine) && !string.IsNullOrWhiteSpace(p.NarrationVoice) &&
            !NarrationVoiceFormatting.VoicesMatch(p.NarrationEngine, p.NarrationVoice, selectedEngine, selectedVoice))
        {
            hasDifferentVoice = true;
            var label = NarrationVoiceFormatting.CombinedLabel(p.NarrationVoice, p.NarrationEngine);
            if (!existingLabels.Contains(label)) existingLabels.Insert(0, label);
        }
        if (!hasDifferentVoice) return true;
        return await Confirm(
            "Generate narration with a different voice?",
            $"This project already contains narration generated using {string.Join(", ", existingLabels)}. You have selected {Model.CurrentNarrationSummary()}. Proceeding will result in different narration voices across the project, which will be detailed in Overview. Do you want to proceed with generating narration?",
            "Proceed");
    }

    private async Task SynthesizeNarrationWithConfirmationAsync(IEnumerable<string>? extra = null)
    {
        if (Model.Project is not { } narrationProject
            || narrationProject.IntegrityPlaceholder
            || narrationProject.Integrity?.ManifestUnreadable == true
            || narrationProject.Integrity?.FolderMissing == true) return;
        if (Model.OnlineReason("synthesize-tts", extra) is { } offline) { await ShowError(new ConnectivityException(offline)); return; }
        var flags = extra?.ToList() ?? new List<string>();
        if (!flags.Contains("--segment") && !flags.Contains("--changed") && !flags.Contains("--regenerate-all")) flags.Add("--regenerate-all");
        if (!Model.CanNarrate)
        {
            await ShowSettingsSectionAsync(Model.CurrentNarrationEngine() == "sarvam" ? 2 : 3);
            return;
        }
        if (Model.CurrentNarrationEngine() == "piper" && !PiperService.IsVoiceDownloaded(Model.CurrentNarrationVoice()))
        {
            await ShowSettingsSectionAsync(2);
            return;
        }
        var hadPriorNarration = Model.Project.Cues.Any(c => c.HasAudioFile);
        if (flags.Contains("--regenerate-all"))
        {
            if (Model.Project.HasNarrationAudio && !await Confirm("Regenerate all AD audio?",
                $"A new narration alternative will be created using {Model.CurrentNarrationSummary()}. Existing narration remains available. Review the result afterward to keep both, replace the selected result, or discard the new result.",
                "Regenerate All AD Audio")) return;
        }
        else if (!await ConfirmNarrationVoiceChangeAsync()) return;
        if (windowClosed || !Model.Idle || !ReferenceEquals(Model.Project, narrationProject)) return;
        await Model.RunAsync("synthesize-tts", flags);
        if (!flags.Contains("--regenerate-all") && hadPriorNarration && Model.NarrationVoiceUsageReport() is { HasDifferentVoices: true } voiceReport)
        {
            try { await ShowNarrationVoicesAsync(voiceReport); }
            catch (Exception ex) { Model.Engine.Log(ex.ToString()); }
        }
    }

    private async void ChangedNarration_Click(object sender, RoutedEventArgs e)
    {
        await SynthesizeNarrationWithConfirmationAsync(new[] { "--changed" });
    }
    private async void NarrateSelected_Click(object sender, RoutedEventArgs e)
    {
        if (((sender as FrameworkElement)?.Tag as Segment ?? Segments.SelectedItem as Segment) is { IsDescription: true } c)
            await SynthesizeNarrationWithConfirmationAsync(new[] { "--segment", c.Id });
    }
    private async void Rewrite_Click(object sender, RoutedEventArgs e)
    {
        if (!Model.CanUseTextAI) { await ShowSettingsSectionAsync(3); return; }
        if (((sender as FrameworkElement)?.Tag as Segment ?? Segments.SelectedItem as Segment) is { IsDescription: true } c) await Model.RunAsync("rewrite-cue", new[] { "--segment", c.Id });
    }
    private void PreviewNarration_Click(object sender, RoutedEventArgs e) => SegmentPreview_Click(sender, e);
    private async void DeleteNarration_Click(object sender, RoutedEventArgs e)
    { if (((sender as FrameworkElement)?.Tag as Segment ?? Segments.SelectedItem as Segment) is { IsDescription: true } c && await Confirm("Delete narration", "Remove this segment's saved audio?", "Delete")) { StopSegmentPreview(); await Model.RunAsync("delete-segment-audio", new[] { "--segment", c.Id }); } }
    private async void Ocr_Click(object sender, RoutedEventArgs e)
    {
        if (!Model.CanUse("capture-frame")) { await ShowSettingsSectionAsync(3); return; }
        video.Pause();
        var result = await Model.RunAsync("capture-frame", new[] { "--timestamp", Position.ToString(CultureInfo.InvariantCulture) });
        var evt = result.FirstOrDefault(x => x.Data.TryGetProperty("screenText", out _));
        if (evt != null) {
            var text = evt.Data.GetProperty("screenText").GetString() ?? "";
            if (Section.SelectedIndex is 0 or 2 or 3) { Section.SelectedIndex = 2; await EditSegment(null, text); }
            else await ShowDialogAsync(new ContentDialog { Title = "Screen Text", Content = new TextBox { Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap }, CloseButtonText = "Close" }, 600, 450);
        }
    }
    private async void DeleteGenerated_Click(object sender, RoutedEventArgs e)
    {
        if (Model.Project is not { IntegrityPlaceholder: false } || Model.Project.Integrity?.ManifestUnreadable == true) return;
        await ShowLanguageDeletionAsync();
    }

    private static (ContentDialog Dialog, List<CheckBox> Boxes) CreateDeleteGeneratedDialog()
    {
        var content = new StackPanel { MinWidth = 360 };
        var options = new StackPanel { Spacing = 4 };
        var boxes = new[] { "transcript", "summary", "descriptions", "narration", "thumbnails", "exports", "history" }
            .Select(component => new CheckBox { Content = component, Tag = component }).ToList();
        foreach (var box in boxes) options.Children.Add(box);
        content.Children.Add(Views.CompactDialogLayout.Card(options,"Content to delete"));
        boxes[2].Checked += (_, _) => { boxes[3].IsChecked = true; boxes[3].IsEnabled = false; };
        boxes[2].Unchecked += (_, _) => boxes[3].IsEnabled = true;
        var dialog = new ContentDialog
        {
            Title = "Permanently delete generated content",
            Content = content,
            PrimaryButtonText = "Delete selected",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        void SyncPrimaryButton() => dialog.IsPrimaryButtonEnabled = boxes.Any(box => box.IsChecked == true);
        foreach (var box in boxes)
        {
            box.Checked += (_, _) => SyncPrimaryButton();
            box.Unchecked += (_, _) => SyncPrimaryButton();
        }
        SyncPrimaryButton();
        return (dialog, boxes);
    }
    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (Model.Project is { IntegrityPlaceholder: false } project
            && project.Integrity?.ManifestUnreadable != true
            && project.Integrity?.FolderMissing != true
            && Model.Idle)
            await ShowDialogAsync(new Views.ExportDialog(Model, this), 1040, 760);
    }
    private async void ExportOpen_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string path || Model.Project is not { } p || !p.Exports.Contains(path)) return;
        try
        {
            var full = p.Resolve(path);
            if (Directory.Exists(full)) await Launcher.LaunchFolderPathAsync(full);
            else if (File.Exists(full)) await Launcher.LaunchFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(full));
        }
        catch (Exception ex) { await ShowError(ex); }
    }
    private async void ExportInfo_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string relative) return;
        try { await ShowExportInfoAsync(relative); }
        catch (Exception ex) { await ShowError(ex); }
    }
    private async Task ShowExportInfoAsync(string relative)
    {
        if (Model.Project is not { } project || !project.Exports.Contains(relative)) return;
        var full = project.Resolve(relative);
        var isFile = File.Exists(full);
        var isFolder = Directory.Exists(full);
        var actions = new StackPanel { Spacing = 12, Width = 380 };
        actions.Children.Add(new TextBlock { Text = Path.GetFileName(relative), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        actions.Children.Add(new TextBlock { Text = full, Opacity = .7, TextWrapping = TextWrapping.Wrap });
        if (project.ExportAudioSources?.TryGetValue(relative, out var audioSource) == true)
        {
            actions.Children.Add(new TextBlock { Text = audioSource.Label, TextWrapping = TextWrapping.Wrap });
            if (audioSource.AdSourceName is { } adName) actions.Children.Add(new TextBlock { Text = "AD audio: " + adName, TextWrapping = TextWrapping.Wrap });
        }
        var dialog = new ContentDialog { Title = "Export information", Content = actions, CloseButtonText = "Cancel" };
        string? selected = null;
        void AddAction(string label, string choice, bool enabled = true)
        {
            var button = new Button { Content = label, IsEnabled = enabled, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Click += (_, _) => { selected = choice; dialog.Hide(); };
            actions.Children.Add(button);
        }
        AddAction("Open file", "file", isFile);
        AddAction("Open folder", "folder", isFile || isFolder);
        AddAction("Choose What to Delete…", "delete", isFile || isFolder);
        await ShowDialogAsync(dialog, 580, 480);
        if (!ReferenceEquals(Model.Project, project) || !project.Exports.Contains(relative)) return;
        if (selected == "file")
            await Launcher.LaunchFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(full));
        else if (selected == "folder")
            await Launcher.LaunchFolderPathAsync(isFolder ? full : Path.GetDirectoryName(full)!);
        else if (selected == "delete")
            await ShowLanguageDeletionAsync(initialExportPath: relative);
    }
    private void TogglePreview_Click(object sender, RoutedEventArgs e)
    {
        ExitFullScreenVideo();
        var showPreview = PreviewPanel.Visibility != Visibility.Visible;
        ApplyPreviewVisibility(showPreview);
        Model.Settings.Set("showPreview", showPreview ? "true" : "false");
        Model.Settings.Save();
    }

    private void ApplyPreviewVisibility(bool showPreview)
    {
        PreviewPanel.Visibility = showPreview ? Visibility.Visible : Visibility.Collapsed;
        UpdateTimelineVisibility();
        var action = showPreview ? "Hide" : "Show";
        AutomationProperties.SetName(PreviewToggleButton, $"{action} Preview");
        SetShortcutTooltip(PreviewToggleButton, "preview", $"{action} video preview");
        UpdateSummaryZoomControls();
    }

    private void ToggleTimeline_Click(object sender, RoutedEventArgs e)
    {
        timelineVisible = !timelineVisible;
        UpdateTimelineVisibility();
    }

    private void UpdateTimelineVisibility()
    {
        TimelinePanel.Visibility = timelineVisible && PreviewPanel.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        UpdateEditorPaneLayout();
    }

    private void UpdateNoticeViewport()
    {
        // Keep long or multiple notices keyboard-scrollable above a usable editor.
        NoticeViewport.MaxHeight = EditorWorkspace.Visibility == Visibility.Visible
            ? Math.Max(72, Root.ActualHeight - 530) : double.PositiveInfinity;
    }

    private void EditorPanes_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateEditorPaneLayout();

    private void UpdateEditorPaneLayout()
    {
        if (EditorPanes == null || EditToolbar == null || !ReferenceEquals(PreviewPanel.Parent, EditorPanes)) return;
        var showPreview = PreviewPanel.Visibility == Visibility.Visible;
        var editHeight = EditToolbar.Visibility == Visibility.Visible ? EditToolbar.ActualHeight : 0;
        var remaining = EditorPanes.ActualHeight - TimelinePanel.ActualHeight - EditorControlsGroup.ActualHeight - editHeight;
        // A short viewport can fit a wider video beside the tracks while keeping the text below both.
        var besideTimeline = showPreview && TimelinePanel.Visibility == Visibility.Visible &&
            EditorPanes.ActualWidth >= 500 && remaining < 175;
        var previewHeight = besideTimeline ? TimelinePanel.ActualHeight : double.NaN;
        var videoWidth = besideTimeline ? Math.Min(220, EditorPanes.ActualWidth * .27) : 0;
        PreviewRow.Height = showPreview && !besideTimeline ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        CompactVideoColumn.Width = new GridLength(videoWidth);
        Grid.SetRow(PreviewPanel, besideTimeline ? 1 : 0);
        Grid.SetColumnSpan(PreviewPanel, besideTimeline ? 1 : 2);
        if (!PreviewPanel.Height.Equals(previewHeight)) PreviewPanel.Height = previewHeight;
    }
    private void ToggleThumbnailImages_Click(object sender, RoutedEventArgs e)
    {
        ThumbnailImagesRow.Visibility = ThumbnailImagesRow.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        Model.Settings.Set("thumbnailImagesVisible", ThumbnailImagesRow.Visibility == Visibility.Visible ? "true" : "false");
        Model.Settings.Save();
        App.ApplySettingsChanges(new[] { "thumbnailImagesVisible" });
    }
    internal void ApplySettingsChanges(System.Collections.Generic.IReadOnlyCollection<string> changed)
    {
        Model.Settings.Reload();
        Model.NotifySettingsChanged();
        if (changed.Contains("theme")) App.PreviewTheme(Model.Settings.Get("theme", "system"));
        if (!ready) return;
        if (changed.Contains("thumbnailImagesVisible"))
        {
            ThumbnailImagesRow.Visibility = Model.Settings.Get("thumbnailImagesVisible", "false") == "true" ? Visibility.Visible : Visibility.Collapsed;
            if (Model.Project is { } project) RenderTimelineThumbnails(project);
        }
        if (changed.Contains("libraryPath") || changed.Contains("projectLocations")) Filter();
        if (changed.Contains("localAIProvider") || changed.Contains("localProviderOverrides"))
            RefreshAnalysisProviderFields();
        UpdateApiKeyUi();
        UpdateCaptions();
        UpdateSectionPresentation();
        if (changed.Contains("searchHighlightEnabled") || changed.Contains("searchHighlightColor")) RefreshSearchHighlights();
    }

    private async Task ShowSettingsSectionAsync(int section, StudioProject? project = null)
    {
        if (openSettings != null)
        {
            openSettings.SetProjectTarget(project ?? SettingsProject);
            if (section == 2 && (project ?? SettingsProject) is { } target)
                openSettings.SelectNarrationSource(target.IsYouTube);
            openSettings.SelectSection(section);
            openSettings.PresentFrom(this);
            return;
        }
        var settings = new Views.SettingsDialog(Model, this, section, project ?? SettingsProject);
        openSettings = settings;
        try { await settings.ShowAsync(); }
        finally { if (openSettings == settings) openSettings = null; }
    }
    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        var section = ((sender as FrameworkElement)?.Tag as string) switch
        {
            "Projects" => 1, "Narration" => 2, "AI" or "Gemini" or "Gemini API" => 3, "Developer prompts" => 4,
            "Storage" => 5, "Help" => 6, "About" => 7, _ => 0
        };
        await ShowSettingsSectionAsync(section);
    }
    private void HelpSettings_Click(object sender, RoutedEventArgs e) => App.OpenHelpWindow(Root.ActualTheme);
    private async void AboutSettings_Click(object sender, RoutedEventArgs e)
    {
        try { await ShowSettingsSectionAsync(7); }
        catch (Exception ex) { await ShowError(ex); }
    }
    private async void SpeakSummary_Click(object sender, RoutedEventArgs e)
    {
        if (readback.State == SummaryReadbackState.Playing) { readback.Pause(); return; }
        if (readback.State == SummaryReadbackState.Paused) { readback.Resume(); return; }
        if (readback.State == SummaryReadbackState.Preparing) return;
        if (Model.Project is not { } p || string.IsNullOrWhiteSpace(p.Summary)) return;
        try
        {
            await readback.PlayFromStartAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { await ShowError(ex); }
    }
    private async void PreviousSummarySentence_Click(object sender, RoutedEventArgs e) => await NavigateSummaryAsync(readback.PreviousSentenceAsync);
    private async void NextSummarySentence_Click(object sender, RoutedEventArgs e) => await NavigateSummaryAsync(readback.NextSentenceAsync);
    private async void PreviousSummaryParagraph_Click(object sender, RoutedEventArgs e) => await NavigateSummaryAsync(readback.PreviousParagraphAsync);
    private async void NextSummaryParagraph_Click(object sender, RoutedEventArgs e) => await NavigateSummaryAsync(readback.NextParagraphAsync);
    private async Task NavigateSummaryAsync(Func<Task> navigation)
    {
        try
        {
            ClearSummaryHighlight();
            await navigation();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { await ShowError(ex); }
    }
    private void StopSpeech_Click(object sender, RoutedEventArgs e) { readback.Stop(); StopSegmentPreview(); }

    private bool summaryEditMode;
    private string? summaryDraftProjectId;

    private void SetSummaryEditMode(bool edit)
    {
        // Initializing the heading picker must never apply Paragraph to a saved heading.
        summaryEditMode = false;
        SummaryEditorPanel.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        SummaryPanel.Visibility = edit ? Visibility.Collapsed : Visibility.Visible;
        if (Section.SelectedIndex == 1)
        {
            SetEditModeButton(edit);
        }
        if (edit)
        {
            readback.Stop();
            SummaryEditorBox.Text = NormalizeSummaryText(Model.Project?.Summary);
            summaryDraftProjectId = Model.Project?.Id;
            SummaryHeadingPicker.SelectedIndex = 0;
            SummaryProvenance.SelectedIndex = Model.Project?.SummaryOrigin switch
            {
                "ai" => 0, "imported" => 1, "manual" => 2, _ => -1
            };
            UpdateSummaryWordCount();
            SummaryEditNotice.Text = "";
            SummaryEditorBox.Focus(FocusState.Programmatic);
        }
        summaryEditMode = edit;
        RefreshLanguagePanel();
        UpdateEmptySectionActions();
        UpdateEditorActionVisibility();
        UpdateDesktopMenuStates();
    }

    private void SummaryCancel_Click(object sender, RoutedEventArgs e)
    {
        SummaryEditorBox.Text = Model.Project?.Summary ?? "";
        UpdateSummaryWordCount();
        SetSummaryEditMode(false);
    }

    private void SummaryPanel_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (summaryEditMode) SummaryEditorBox.Focus(FocusState.Programmatic);
    }

    private void SummaryEditorBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateSummaryWordCount();
        var original = NormalizeSummaryText(Model.Project?.Summary);
        var hasChanges = NormalizeSummaryText(SummaryEditorBox.Text) != original;
        SummaryEditNotice.Text = hasChanges ? "• Unsaved changes" : "";
        UpdateLanguageControlStates();
    }

    private void UpdateSummaryWordCount()
    {
        var text = SummaryEditorBox.Text ?? "";
        var chars = text.Length;
        var words = string.IsNullOrWhiteSpace(text) ? 0 : text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        SummaryWordCount.Text = $"{words} {(words == 1 ? "word" : "words")} · {chars} {(chars == 1 ? "character" : "characters")}";
    }

    private async Task<bool> SaveSummaryChangesAsync()
    {
        if (Model.Project is not { } p || Model.Busy) return false;
        try
        {
            var text = NormalizeSummaryText(SummaryEditorBox.Text);
            var origin = SummaryProvenance.SelectedIndex switch
            {
                0 => "ai", 1 => "imported", 2 => "manual", _ => null
            };
            var originChanged = origin != null && origin != p.SummaryOrigin;
            if (text != p.Summary || originChanged)
            {
                await Model.SaveSummaryAsync(text, originChanged ? origin : null);
                SummaryEditNotice.Text = "";
            }
            // Refresh from the confirmed save, independently of model reload notifications.
            SummaryText.Text = text;
            RenderMarkdown(text);
            return true;
        }
        catch (Exception ex)
        {
            SummaryEditNotice.Text = "Summary could not be saved. Your edits are still here.";
            await ShowError(ex);
            return false;
        }
    }

    /// <summary>WinUI TextBoxes expose line breaks as '\r'; store and render one newline form.</summary>
    private static string NormalizeSummaryText(string? text) =>
        (text ?? "").TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');

    private void SetAiAccessAction(Button button, string title, string icon, Action invoke)
    {
        button.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { Views.MenuIcons.Create(icon), new TextBlock { Text = title } } };
        AutomationProperties.SetName(button, title);
        var menu = Views.MenuAccessKeys.Create();
        var item = new MenuFlyoutItem { Text = title, Icon = Views.MenuIcons.Create(icon) };
        item.Click += (_, _) => { if (button.IsEnabled && button.Visibility == Visibility.Visible) invoke(); };
        menu.Items.Add(item);
        var dismiss = new MenuFlyoutItem { Text = "Dismiss API Key Warning", Icon = new SymbolIcon(Symbol.Cancel) };
        dismiss.Click += (_, _) => {
            if (!ApiKeyWarningBar.IsOpen) return;
            App.DismissKeyWarning();
        };
        menu.Items.Add(dismiss);
        button.ContextFlyout = menu;
        ApiKeyWarningBar.ContextFlyout = menu;
    }

    internal void HideKeyWarning()
    {
        if (ApiKeyWarningBar != null) ApiKeyWarningBar.IsOpen = false;
    }

    private void ApiKeyWarningBar_Closing(InfoBar sender, InfoBarClosingEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton) App.DismissKeyWarning();
    }

    private async void OpenGeminiSettings_Click(object sender, RoutedEventArgs e) => await ShowSettingsSectionAsync(3);

    private async void AiRetry_Click(object sender, RoutedEventArgs e)
    {
        if (Model.Busy) return;
        try
        {
            var connection = Model.ActiveAIConnection;
            var developer = connection == AiConnection.Developer;
            var key = developer ? Model.Settings.Get("apiKey") : "";
            var revision = developer ? DeveloperKeyVerification.Invalidate() : Guid.Empty;
            var events = await Model.RunAsync(developer ? "check-api-key" : "vertex-check", null, false);
            if (connection == Model.ActiveAIConnection)
            {
                if (developer && revision == DeveloperKeyVerification.Revision && key == Model.Settings.Get("apiKey") &&
                    events.Any(DeveloperKeyVerification.HasVerifiedCatalog))
                {
                    DeveloperKeyVerification.Accept(key, revision, events.Last(DeveloperKeyVerification.HasVerifiedCatalog));
                    Model.ClearAiIssue();
                }
                else if (!developer && events.Any(item => item.Data.TryGetProperty("vertexModels", out _)))
                    Model.ClearAiIssue();
            }
            UpdateApiKeyUi();
        }
        catch (Exception ex) { await ShowError(ex); }
    }

    private void ConnectivityChanged(object? sender, EventArgs e) => RefreshAIAvailability();

    internal void RefreshAIAvailability()
    {
        Model.RefreshConnectivity();
        if (!ready) return;
        RefreshAnalysisProviderFields();
        UpdateApiKeyUi();
        UpdateBulkActionState();
        UpdateProjectIntegrityUi();
        UpdateDesktopMenuStates();
        UpdatePlaybackControls();
        UpdateSummaryControls();
    }

    private void UpdateEditorGenerationTooltip()
    {
        var command = CurrentGenerationCommand;
        var action = AutomationProperties.GetName(GenerateCurrent);
        string? reason = null;
        if (!GenerateCurrent.IsEnabled)
        {
            reason = Model.Project?.RequiresLocalYouTubePlayback == true ? YouTubeVideo.PrivateAnalysisMessage
                : command is { } id && !Model.CanUse(id)
                    ? Model.OnlineReason(id) ?? "Check the selected provider, API key and model in Settings > AI."
                    : Model.Busy ? "Available when processing finishes." : "Check the required source results.";
        }
        var label = command == null ? action : ShortcutTooltip(command, action);
        if (reason != null) label += " " + reason;
        foreach (var control in new[] { GenerateCurrent, InspectorGenerate, EmptySectionGenerate })
            AutomationProperties.SetAcceleratorKey(control, command == null ? "" : DesktopShortcuts[command].Text);
        GenerateCurrentToolTip.Content = label;
        GenerateUnavailableToolTip.Content = label;
        GenerateUnavailableHoverTarget.Visibility = GenerateCurrent.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(InspectorGenerate, label);
        AutomationProperties.SetHelpText(GenerateCurrent, reason ?? "");
    }

    private void UpdateApiKeyUi()
    {
        UpdateEditorProjectButtons();
        var hasKey = Model.HasApiKey;
        var editorProject = desktopEditorVisible ? Model.Project : null;
        // The gallery offers both providers. In the editor use the actual task routing.
        var needsGemini = editorProject == null ||
            ProviderRouting.Tasks.Any(task => !ProviderRouting.OpenAI(Model.Settings.Data, editorProject, task.Id));
        var needsOpenAI = editorProject == null ||
            ProviderRouting.Tasks.Any(task => ProviderRouting.OpenAI(Model.Settings.Data, editorProject, task.Id));
        var privateYouTube = desktopEditorVisible && Model.Project?.RequiresLocalYouTubePlayback == true;
        try { Services.ShellIntegration.UpdateContextMenuState(); } catch { }

        if (PrivateYouTubeAnalysisBar != null)
        {
            PrivateYouTubeAnalysisBar.Message = YouTubeVideo.PrivateAnalysisMessage;
            PrivateYouTubeAnalysisBar.IsOpen = privateYouTube;
        }

        if (ApiKeyWarningBar != null)
        {
            var notice = privateYouTube || App.KeyWarningDismissed ? default : new AIKeyNotice(
                AIKeyNotice.Status(needsGemini, Model.Settings.HasPersonalGeminiKey,
                    DeveloperKeyVerification.Accepts(Model.Settings.Get("apiKey")), Model.Settings.DeveloperKeyInvalid),
                AIKeyNotice.Status(needsOpenAI, !string.IsNullOrWhiteSpace(OpenAIKeyVerification.Key),
                    OpenAIKeyVerification.Ready(Model.Settings.Data)));
            ApiKeyWarningBar.Severity = notice.Invalid ? InfoBarSeverity.Error : InfoBarSeverity.Warning;
            ApiKeyWarningBar.Message = notice.Message;
            ApiKeyWarningBar.IsOpen = notice.Message.Length > 0;
            SetAiAccessAction(AiAccessSettingsAction, "AI Settings…", "settings", () => _ = ShowSettingsSectionAsync(3));
        }

        if (AiWarningBar != null)
        {
            AiWarningBar.IsOpen = needsGemini && Model.AiIssueMessage != null && Model.AiProcessingBlocked && !privateYouTube;
            AiWarningBar.Title = Model.AiIssueTitle ?? "Gemini AI Processing Paused";
            AiWarningBar.Message = (Model.AiIssueMessage ?? "Gemini AI processing is paused.") +
                " Existing transcripts, descriptions, narration, and exports are unchanged.";
        }

        if (GalleryImport != null)
        {
            GalleryImport.IsEnabled = Model.Idle;
            ToolTipService.SetToolTip(GalleryImport, "Create a new local video or YouTube project");
        }

        if (GalleryEmptySubtitle != null)
        {
            GalleryEmptySubtitle.Text = "Import a video or add a public YouTube link to begin.";
        }

        var missingKeyTooltip = "Check your selected provider and model in Settings > AI.";

        var project = Model.Project;
        var analysisWarning = "";
        if (project is { RequiresLocalYouTubePlayback: false } && CurrentGenerationCommand is { } command &&
            ProviderRouting.ForCommand(command).FirstOrDefault() is { } task && !Model.CanUse(command))
            analysisWarning = ProviderRouting.OpenAI(Model.Settings.Data, project, task)
                ? "Check OpenAI in Settings > AI." : "Check Gemini in Settings > AI.";
        InspectorProviderWarning.Text = analysisWarning;
        InspectorProviderWarning.Visibility = analysisWarning.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var voiceWarning = project != null && !Model.CanNarrate ? Model.CurrentNarrationEngine() switch
        {
            "openai" => "Check OpenAI in Settings > AI.",
            "gemini" => "Check Gemini in Settings > AI.",
            _ => ""
        } : "";
        InspectorVoiceWarning.Text = voiceWarning;
        InspectorVoiceWarning.Visibility = voiceWarning.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (OverviewReviewNarrationButton != null)
        {
            OverviewReviewNarrationButton.IsEnabled = Model.Idle && project != null && project.OverviewMatchesEditingResult;
            ToolTipService.SetToolTip(OverviewReviewNarrationButton, "Review missing audio, generation failures, and text or timing changes without generating narration");
        }
        if (OverviewReviewNarrationVoicesButton != null)
        {
            OverviewReviewNarrationVoicesButton.IsEnabled = Model.Idle && project != null && project.OverviewMatchesEditingResult;
            ToolTipService.SetToolTip(OverviewReviewNarrationVoicesButton, "Review how many segments use each voice, which segments use a different voice, and segment timing details");
        }

        void SetAiButton(Button? button, string normalTooltip, bool available)
        {
            if (button == null) return;
            button.IsEnabled = Model.Idle && available;
            ToolTipService.SetToolTip(button, available ? normalTooltip : missingKeyTooltip);
        }

        GenerateCurrent.IsEnabled = InspectorGenerate.IsEnabled = CurrentGenerationCommand is { } generation && CanRunDesktopCommand(generation);
        UpdateEditorGenerationTooltip();
        UpdateEmptySectionActions();
        OverviewGenerateAllAudioButton.Content = project?.AllADAudioTitle ?? "Generate All AD Audio";
        OverviewGenerateChangedAudioButton.Content = "Generate Missing or Changed AD Audio";
        InspectorSynthesizeNarrationLabel.Text = Model.IsSynthesizingNarration ? Model.ActiveNarrationStatusText : project?.AllADAudioTitle ?? "Generate All AD Audio";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(InspectorSynthesizeNarrationButton, InspectorSynthesizeNarrationLabel.Text);
        foreach (var button in new[] { OverviewGenerateAllAudioButton, InspectorSynthesizeNarrationButton })
        {
            button.IsEnabled = CanRunDesktopCommand("synthesize-tts");
            SetShortcutTooltip(button, "synthesize-tts", project?.AllADAudioTitle ?? "Generate All AD Audio");
        }
        foreach (var button in new[] { OverviewGenerateChangedAudioButton, InspectorSynthesizeChangedButton })
        {
            button.IsEnabled = CanRunDesktopCommand("synthesize-changed");
            ToolTipService.SetToolTip(button, "After audio has been generated, repair missing or changed audio while keeping current audio");
        }
        SetAiButton(InspectorRewriteButton, "Rewrite description text to fit available gap duration", Model.CanUseTextAI);
        SetAiButton(PrepareAnalysisButton, "Upload and prepare video on Gemini File API for full multimodal analysis", Model.CanUseGeminiFiles);
        SetAiButton(RefreshAnalysisButton, "Refresh Gemini video analysis availability status", Model.CanUseGeminiFiles);
        SetAiButton(OcrFrameButton, "Read on-screen text from the current video frame", Model.CanUse("capture-frame"));
        InspectorExportButton.IsEnabled = Model.Idle && Model.Project != null;
        SetShortcutTooltip(InspectorExportButton, "export", "Open export dialog to produce video, audio, or caption outputs");

        UpdateMenuKeyStates(hasKey);
    }
}
