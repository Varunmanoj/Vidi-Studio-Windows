using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Vidi_Studio_Windows.Services;
using Vidi_Studio_Windows.Models;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace Vidi_Studio_Windows.Views;

/// <summary>Inspects a source without creating a project or copying the video.</summary>
public sealed class NewProjectDialog : ContentDialog
{
    internal const int WindowWidth = 760;
    internal const int WindowHeight = 544;

    internal YouTubeVideo? SelectedYouTubeVideo { get; private set; }
    private readonly Window owner;
    private readonly SettingsStore settings;
    private readonly CompactActionsPanel sourceOptions = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock sourceLabel = new() { Text = "Project type", VerticalAlignment = VerticalAlignment.Center };
    private readonly ScrollViewer form = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly RadioButton local = new() { GroupName = "project-source" };
    private readonly Grid videoFileRow = new() { ColumnSpacing = 12 };
    private readonly Button chooseVideo = new() { HorizontalAlignment = HorizontalAlignment.Right };
    private bool choosingVideo;
    internal Window? CompanionWindow { get; set; }
    private readonly RadioButton youtube = new() { GroupName = "project-source" };
    private readonly StackPanel localFields = new() { Spacing = 12 };
    private readonly StackPanel youtubeFields = new() { Spacing = 12 };
    private readonly TextBlock selectedFile = new() { Text = "No video selected", Opacity = .7, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock details = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly TextBox youtubeUrl = new() { PlaceholderText = "https://youtu.be/…", Header = "YouTube video URL", Width = 470, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button fetchDetails = new() { Content = "Fetch Details", Width = 120, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly RadioButton createDescription = new() { GroupName = "ad-mode", Content = "Create Audio Description in VidiStudio", IsChecked = true };
    private readonly RadioButton importDescription = new() { GroupName = "ad-mode", Content = "I already have Audio Description files" };
    private readonly TextBlock descriptionGuidance = new() { TextWrapping = TextWrapping.Wrap, Opacity = .65, FontSize = 12 };
    private readonly Border localCard;
    private readonly Border youtubeCard;
    public bool ImportAssetsAfterCreation => importDescription.IsChecked == true;
    private readonly ImportAssetsPicker assets;
    private readonly ImportAssetsPicker originalAssets;
    private readonly Border originalAssetsCard;
    private readonly Border assetsCard;
    private readonly TextBlock libraryLocation = new() { TextWrapping = TextWrapping.Wrap, Opacity = .7, FontSize = 12 };
    private const string ChooseProjectLocationTitle = "Choose Project Location…";
    private readonly Button chooseLocation = new() { Content = ChooseProjectLocationTitle };
    private bool choosingProjectLocation;
    public string LibraryPath { get; private set; }
    public ImportAssetSelection AssetSelection => (ImportAssetsAfterCreation ? assets.Selection : new ImportAssetSelection()) with
    {
        OriginalAudioPath = IsYouTube ? originalAssets.Selection.OriginalAudioPath : null,
        OriginalAudioPlayback = IsYouTube && originalAssets.Selection.OriginalAudioPlayback,
        OriginalAudioTranscription = IsYouTube && originalAssets.Selection.OriginalAudioTranscription
    };
    public bool CombineRequested { get; private set; }
    private readonly Border youtubePreview = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(24, 128, 128, 128)) };
    private readonly ProgressRing youtubeLoadingRing = new() { IsActive = false, Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel youtubeLoading = new() { HorizontalAlignment = HorizontalAlignment.Center, Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly Border youtubeError;
    private readonly TextBlock youtubeStatus;
    private readonly TextBlock sourceHeading = new() { Text = "Video File", FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(2, 4, 0, 0) };
    private static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private CancellationTokenSource? inspection;
    private CancellationTokenSource? youtubeInspection;
    private string? fetchedYouTubeId;
    internal enum VideoImportChoice { Local, Reduce, Smaller, OpenAI, Cancel }
    internal VideoImportChoice VideoChoice { get; private set; }
    internal const long MaximumLocalVideoBytes = 2_000_000_000;

    private bool validLocal;
    private bool videoRequiresCloud;
    public bool SmallerAICopy { get; private set; }
    public bool IsYouTube => youtube.IsChecked == true;
    public string? VideoPath { get; private set; }
    public string YouTubeUrl => youtubeUrl.Text.Trim();
#if DEBUG
    internal void VerifyInitialSourceForSmokeTest(string command)
    {
        bool matches = command switch {
            "new-project" => local.IsChecked == true && videoFileRow.Visibility == Visibility.Visible,
            "new-youtube-project" => IsYouTube && youtubeFields.Visibility == Visibility.Visible,
            _ => false
        };
        if (!matches || IsPrimaryButtonEnabled)
            throw new InvalidOperationException("New Project opened with the wrong source or enabled creation prematurely: " + command);
    }

    internal Task InspectVideoForSmokeTestAsync(string path) => InspectVideoAsync(path);
    internal bool HasLocalVideoErrorForSmokeTest => details.Visibility == Visibility.Visible && details.Text.StartsWith("Could not read this video", StringComparison.Ordinal);

    internal void VerifyLocationMenuForSmokeTest()
    {
        if (!chooseLocation.IsEnabled || chooseLocation.Parent is not Grid { ContextFlyout: MenuFlyout menu } ||
            menu.Items.Single() is not MenuFlyoutItem { Text: ChooseProjectLocationTitle, Icon: not null } ||
            chooseLocation.KeyboardAccelerators.SingleOrDefault() is not
                { Key: VirtualKey.F10, Modifiers: VirtualKeyModifiers.Shift } accelerator ||
            accelerator.ScopeOwner != chooseLocation)
            throw new InvalidOperationException("New Project must offer the same location context menu by right-click and focused Shift+F10.");
    }

    internal void VerifyLocalAccessibilityForSmokeTest(bool selected)
    {
        var expectedChooser = selected ? "Choose Different Video…" : "Choose Video…";
        if (XamlRoot is not { } root || !ReferenceEquals(chooseVideo.XamlRoot, root) ||
            !ReferenceEquals(selectedFile.XamlRoot, root) || !chooseVideo.IsLoaded || !selectedFile.IsLoaded ||
            chooseVideo.ActualWidth <= 0 || chooseVideo.ActualHeight <= 0 ||
            selectedFile.ActualWidth <= 0 || selectedFile.ActualHeight <= 0)
            throw new InvalidOperationException("New Project did not render the local video chooser and file status.");

        if (!localFields.Children.SequenceEqual(new UIElement[] { videoFileRow, selectedFile, details }) ||
            (selected && (details.Visibility != Visibility.Collapsed || selectedFile.Text != Path.GetFileName(VideoPath))))
            throw new InvalidOperationException("The Video File section should only show the selected filename after validation.");

        foreach (var (control, name, kind, pattern) in new (Control, string, AutomationControlType, PatternInterface)[] {
            (local, "Video File", AutomationControlType.RadioButton, PatternInterface.SelectionItem),
            (youtube, "YouTube Video", AutomationControlType.RadioButton, PatternInterface.SelectionItem),
            (createDescription, "Create Audio Description in VidiStudio", AutomationControlType.RadioButton, PatternInterface.SelectionItem),
            (importDescription, "I already have Audio Description files", AutomationControlType.RadioButton, PatternInterface.SelectionItem),
            (chooseVideo, expectedChooser, AutomationControlType.Button, PatternInterface.Invoke)
        })
        {
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(control);
            if (peer == null || peer.GetName() != name || peer.GetAutomationControlType() != kind || peer.GetPattern(pattern) == null)
                throw new InvalidOperationException("New Project does not expose the native role, name and action for " + name);
        }
        if (FrameworkElementAutomationPeer.CreatePeerForElement(local)?.GetPattern(PatternInterface.SelectionItem)
                is not Microsoft.UI.Xaml.Automation.Provider.ISelectionItemProvider { IsSelected: true } ||
            videoFileRow.ContextFlyout is not MenuFlyout menu ||
            menu.Items.Single() is not MenuFlyoutItem { Icon: not null })
            throw new InvalidOperationException("New Project must expose the selected source and the chooser context action.");
    }
    internal FrameworkElement YouTubeFieldsForSmokeTest => youtubeFields;
    internal void SetAssetsForSmokeTest(ImportAssetSelection selection) { importDescription.IsChecked = true; assets.SetFilesForSmokeTest(selection); }
    internal void ScrollToAssetsForSmokeTest() => form.ChangeView(null, form.ScrollableHeight, null, true);
    internal FrameworkElement[] SourceLabelsForSmokeTest => new FrameworkElement[] { sourceLabel, local, youtube, sourceHeading };
    internal bool LocalFormFitsForSmokeTest => form.ScrollableHeight <= 1;
    internal async Task VerifySourceSwitchesForSmokeTestAsync(Func<string, Task> verifyBounds)
    {
        foreach (var (name, choice, mode) in new[] { ("youtube", youtube, 0), ("local", local, 0) })
        {
            choice.IsChecked = true;
            await Task.Delay(150);
            if (choice == youtube) originalAssets.VerifyOriginalAudioForSmokeTest(() => AssetSelection);
            if (choice == youtube && form.ScrollableHeight <= 0)
                throw new InvalidOperationException("The YouTube form must scroll in the fixed window.");
            await verifyBounds(name);
        }
    }
    internal void SelectYouTubeForSmokeTest(string url) { youtube.IsChecked = true; youtubeUrl.Text = url; UpdateYouTubeDetails(); }
    internal void SetYouTubeDetailsForSmokeTest(string title)
    {
        fetchedYouTubeId = ValidYouTubeId(YouTubeUrl);
        ShowYouTubePreview(fetchedYouTubeId!, title, "Test channel", $"https://i.ytimg.com/vi/{fetchedYouTubeId}/hqdefault.jpg");
        UpdateSource();
    }
    internal async Task VerifyYouTubeLinkForSmokeTestAsync(Func<string, Task> capture)
    {
        // Wait for WinUI to deliver TextChanged before simulating the next user action.
        async Task EnterLinkAsync(string url)
        {
            var changed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Changed(object sender, TextChangedEventArgs args) => changed.TrySetResult(true);
            youtubeUrl.TextChanged += Changed;
            try
            {
                youtubeUrl.Text = url;
                await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally { youtubeUrl.TextChanged -= Changed; }
        }
        youtube.IsChecked = true;
        await EnterLinkAsync("https://www.youtube.com/watch?v=jNQXAC9IVRw");
        var data = new System.Text.Json.Nodes.JsonObject
        {
            ["videoID"] = "jNQXAC9IVRw",
            ["title"] = "Test video",
            ["visibility"] = "unlisted",
            ["duration"] = 30.0
        };
        await Task.Yield();
        var pending = new TaskCompletionSource<YouTubeVideo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fetch = FetchYouTubeDetailsAsync((_, _) => pending.Task);
        youtubeLoading.UpdateLayout();
        if (!youtubeLoadingRing.IsActive || youtubeLoading.Visibility != Visibility.Visible ||
            youtubeLoadingRing.ActualWidth <= 0 || youtubeLoadingRing.ActualHeight <= 0 ||
            AutomationProperties.GetName(youtubeLoadingRing) != "Fetching video details" ||
            youtubeError.Visibility != Visibility.Collapsed || youtubePreview.Visibility != Visibility.Collapsed ||
            fetchDetails.IsEnabled || IsPrimaryButtonEnabled)
            throw new InvalidOperationException("Fetching must show a named spinner without an error, preview or enabled actions.");
        await Task.Delay(180);
        await capture("loading");
        pending.SetResult(new YouTubeVideo(data));
        await fetch;
        if (youtubeLoadingRing.IsActive || youtubeLoading.Visibility != Visibility.Collapsed || !fetchDetails.IsEnabled)
            throw new InvalidOperationException("The spinner did not stop after a successful fetch.");
        if (!IsPrimaryButtonEnabled || SelectedYouTubeVideo?.Visibility != "unlisted" ||
            youtubeError.Visibility != Visibility.Collapsed ||
            youtubePreview.Child is not Grid previewCard ||
            !previewCard.Children.OfType<StackPanel>().Single().Children.OfType<TextBlock>().Any(text => text.Text == "Visibility: Unlisted"))
            throw new InvalidOperationException($"Fetch Details did not show the unlisted video visibility and enable Create Project. Enabled={IsPrimaryButtonEnabled}, preview={youtubePreview.Visibility}, visibility={SelectedYouTubeVideo?.Visibility}, error={youtubeStatus.Text}, location set={!string.IsNullOrWhiteSpace(LibraryPath)}");

        foreach (var message in new[] { YouTubeVideo.PrivateVideoMessage, YouTubeLinkIssueException.UnavailableMessage })
        {
            await FetchYouTubeDetailsAsync((_, _) => Task.FromException<YouTubeVideo>(new YouTubeLinkIssueException(message)));
            if (IsPrimaryButtonEnabled || SelectedYouTubeVideo != null || youtubePreview.Visibility != Visibility.Collapsed ||
                youtubeError.Visibility != Visibility.Visible || youtubeStatus.Text != message ||
                youtubeLoadingRing.IsActive || youtubeLoading.Visibility != Visibility.Collapsed || !fetchDetails.IsEnabled)
                throw new InvalidOperationException("Fetch Details did not clear the preview and block creation for an inaccessible link.");
            var icon = (FontIcon)((Grid)youtubeError.Child).Children[0];
            youtubeError.UpdateLayout();
            if (icon.Glyph != "\uE711" || icon.ActualWidth <= 0 || youtubeStatus.ActualWidth <= 0 ||
                youtubeStatus.FontSize < 16 || youtubeStatus.TextWrapping != TextWrapping.Wrap ||
                youtubeStatus.Foreground is not SolidColorBrush textBrush || icon.Foreground is not SolidColorBrush iconBrush ||
                !textBrush.Color.Equals(iconBrush.Color) || textBrush.Color.R <= textBrush.Color.G || textBrush.Color.R <= textBrush.Color.B)
                throw new InvalidOperationException("The YouTube error must show larger wrapping red text beside a matching cross.");
        }
        await capture("error");
        var stale = new TaskCompletionSource<YouTubeVideo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var retry = FetchYouTubeDetailsAsync((_, _) => stale.Task);
        if (!youtubeLoadingRing.IsActive || youtubeError.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Retry must clear the previous error.");
        await EnterLinkAsync("https://youtu.be/M7lc1UVf-VE");
        if (youtubeLoadingRing.IsActive || youtubeLoading.Visibility != Visibility.Collapsed || !fetchDetails.IsEnabled)
            throw new InvalidOperationException("Editing the link must stop the pending spinner.");
        var next = new TaskCompletionSource<YouTubeVideo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var replacement = FetchYouTubeDetailsAsync((_, _) => next.Task);
        stale.SetException(new YouTubeLinkIssueException(YouTubeLinkIssueException.UnavailableMessage));
        await retry;
        if (!youtubeLoadingRing.IsActive || youtubeError.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("An outdated response interrupted the new fetch.");
        local.IsChecked = true;
        next.SetCanceled();
        await replacement;
        if (youtubeLoadingRing.IsActive || youtubeLoading.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Switching sources must stop the pending spinner.");
    }
#endif

    public NewProjectDialog(Window owner, ElementTheme theme, SettingsStore settings, bool openYouTube = false)
    {
        this.owner = owner; this.settings = settings;
        Loaded += (_, _) => ConnectivityService.Shared.Changed += ConnectivityChanged;
        Unloaded += (_, _) => ConnectivityService.Shared.Changed -= ConnectivityChanged;
        LibraryPath = settings.Get("libraryPath");
        RequestedTheme = theme;
        Width = 760; MaxWidth = 760;
        Resources["ContentDialogMaxWidth"] = 760d;
        Resources["ContentDialogMaxHeight"] = 1000d;
        Title = "New Project"; PrimaryButtonText = "Create Project"; CloseButtonText = "Cancel";
        FullSizeDesired = true;
        DefaultButton = ContentDialogButton.Primary;
        local.VerticalContentAlignment = VerticalAlignment.Center;
        youtube.VerticalContentAlignment = VerticalAlignment.Center;
        SetIconLabel(local, "\uE8B2", "Video File");
        SetIconLabel(youtube, "\uE768", "YouTube Video");
        SetIconLabel(chooseVideo, "\uE8B7", "Choose Video…");
        chooseVideo.Click += async (_, _) => await ChooseVideoAsync();
        var videoMenu = MenuAccessKeys.Create();
        var chooseVideoItem = new MenuFlyoutItem { Text = ChooseVideoTitle, Icon = MenuIcons.Create("choose-playback-video") };
        chooseVideoItem.Click += async (_, _) => await ChooseVideoAsync();
        videoMenu.Opening += (_, _) =>
        {
            chooseVideoItem.Text = ChooseVideoTitle;
            chooseVideoItem.IsEnabled = CanChooseVideo;
        };
        videoMenu.Items.Add(chooseVideoItem);
        var fileRow = videoFileRow;
        fileRow.ContextFlyout = videoMenu;
        fileRow.ColumnDefinitions.Add(new ColumnDefinition());
        fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        fileRow.Children.Add(new TextBlock { Text = "Video file", VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(chooseVideo, 1); fileRow.Children.Add(chooseVideo);
        localFields.Children.Add(fileRow);
        localFields.Children.Add(selectedFile);
        localFields.Children.Add(details);

        var youtubeRow = new Grid { ColumnSpacing = 8 };
        youtubeRow.ColumnDefinitions.Add(new ColumnDefinition());
        youtubeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        youtubeUrl.Header = null; youtubeUrl.Width = double.NaN; youtubeUrl.HorizontalAlignment = HorizontalAlignment.Stretch;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(youtubeUrl,"YouTube video URL");
        youtubeRow.Children.Add(youtubeUrl);
        Grid.SetColumn(fetchDetails,1); youtubeRow.Children.Add(fetchDetails);
        SettingsDialog.CompactRow(youtubeFields,"YouTube video URL",youtubeRow,true);
        youtubeFields.Children.Add(youtubePreview);
        youtubeLoading.Children.Add(youtubeLoadingRing);
        youtubeLoading.Children.Add(new TextBlock { Text = "Fetching video details…", TextAlignment = TextAlignment.Center });
        AutomationProperties.SetName(youtubeLoadingRing, "Fetching video details");
        AutomationProperties.SetLiveSetting(youtubeLoadingRing, AutomationLiveSetting.Polite);
        youtubeFields.Children.Add(youtubeLoading);
        youtubeError = (Border)XamlReader.Load("""
            <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    Background="{ThemeResource SystemFillColorCriticalBackgroundBrush}"
                    Visibility="Collapsed" Padding="10" CornerRadius="8">
                <Grid ColumnSpacing="10">
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="Auto"/>
                        <ColumnDefinition Width="*"/>
                    </Grid.ColumnDefinitions>
                    <FontIcon Glyph="&#xE711;" FontFamily="Segoe Fluent Icons" FontSize="17"
                              VerticalAlignment="Top" Margin="0,2,0,0" AutomationProperties.AccessibilityView="Raw"
                              Foreground="{ThemeResource SystemFillColorCriticalBrush}"/>
                    <TextBlock Grid.Column="1" TextWrapping="Wrap" FontSize="16" FontWeight="SemiBold"
                               Foreground="{ThemeResource SystemFillColorCriticalBrush}"/>
                </Grid>
            </Border>
            """);
        youtubeStatus = (TextBlock)((Grid)youtubeError.Child).Children[1];
        youtubeFields.Children.Add(youtubeError);
        fetchDetails.Click += async (_, _) => await FetchYouTubeDetailsAsync(YouTubeService.Shared.VideoAsync);
        sourceOptions.Children.Add(local); sourceOptions.Children.Add(youtube);
        var sourceChoices = new Grid { ColumnSpacing=16, Tag="dialog-form-row", MinHeight=36 };
        sourceChoices.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
        sourceChoices.ColumnDefinitions.Add(new ColumnDefinition());
        sourceChoices.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        sourceChoices.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(sourceOptions,"Project type");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLabeledBy(sourceOptions,sourceLabel);
        sourceChoices.Children.Add(sourceLabel);Grid.SetColumn(sourceOptions,1);sourceChoices.Children.Add(sourceOptions);
        sourceChoices.SizeChanged += (_,args) => {
            var narrow=args.NewSize.Width<520;
            Grid.SetColumnSpan(sourceLabel,narrow?2:1);Grid.SetRow(sourceOptions,narrow?1:0);
            Grid.SetColumn(sourceOptions,narrow?0:1);Grid.SetColumnSpan(sourceOptions,narrow?2:1);
            sourceChoices.RowSpacing=narrow?8:0;
        };
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.Children.Add(new ConnectivityNotice());
        var sourceCard = CompactDialogLayout.Card(sourceChoices, "Project source");
        sourceCard.Margin = new Thickness(0, 0, 0, 14);
        Grid.SetRow(sourceCard, 1); layout.Children.Add(sourceCard);

        var contents = new StackPanel { Spacing = 14 };
        contents.Children.Add(sourceHeading);
        localCard = CompactDialogLayout.Card(localFields,"Video file");
        youtubeCard = CompactDialogLayout.Card(youtubeFields,"YouTube video");
        contents.Children.Add(localCard);
        contents.Children.Add(youtubeCard);
        contents.Children.Add(new TextBlock { Text = "Audio Description", FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(2, 4, 0, 0) });
        var audioPanel = new StackPanel { Spacing = 6 };
        audioPanel.Children.Add(createDescription);
        audioPanel.Children.Add(importDescription);

        contents.Children.Add(CompactDialogLayout.Card(audioPanel,"Audio Description"));
        assets = new ImportAssetsPicker(owner, () => CompanionWindow, width: 630, showOriginal: false);
        assetsCard = new Border { Padding = new Thickness(14), CornerRadius = new CornerRadius(8), Child = assets };
        contents.Children.Add(assetsCard);
        originalAssets = new ImportAssetsPicker(owner, () => CompanionWindow, ImportScope.OriginalAudio, width: 630, iconOnlyRemoval: true);
        originalAssets.SetContext(true, false);
        originalAssetsCard = new Border { Padding = new Thickness(14), CornerRadius = new CornerRadius(8), Child = originalAssets };
        contents.Children.Add(originalAssetsCard);
        originalAssets.SelectionChanged += (_, _) => UpdateCreationState();
        assets.SelectionChanged += (_, _) => UpdateCreationState();
        createDescription.Checked += (_, _) => UpdateCreationState();
        importDescription.Checked += (_, _) => UpdateCreationState();
        ToolTipService.SetToolTip(importDescription, "Choose existing transcript, summary, AD transcript, or AD audio files before creating the project");
        var location = new StackPanel { Spacing = 6 };
        ToolTipService.SetToolTip(chooseLocation, "Choose the parent folder; a new project folder is created inside it");
        chooseLocation.Click += async (_, _) => await ChooseProjectLocationAsync();
        var locationMenu = MenuAccessKeys.Create();
        var chooseLocationItem = new MenuFlyoutItem
        {
            Text = ChooseProjectLocationTitle,
            Icon = MenuIcons.Create("choose-project-location")
        };
        chooseLocationItem.Click += async (_, _) => await ChooseProjectLocationAsync();
        locationMenu.Opening += (_, _) => chooseLocationItem.IsEnabled = CanChooseProjectLocation;
        locationMenu.Items.Add(chooseLocationItem);
        var locationMenuShortcut = new KeyboardAccelerator
        {
            Key = VirtualKey.F10,
            Modifiers = VirtualKeyModifiers.Shift,
            ScopeOwner = chooseLocation
        };
        locationMenuShortcut.Invoked += (_, args) =>
        {
            if (!CanChooseProjectLocation) return;
            args.Handled = true;
            locationMenu.ShowAt(chooseLocation, new FlyoutShowOptions { ShowMode = FlyoutShowMode.Standard });
        };
        chooseLocation.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        chooseLocation.KeyboardAccelerators.Add(locationMenuShortcut);
        var locationRow = new Grid { ColumnSpacing = 8 };
        locationRow.ContextFlyout = locationMenu;
        locationRow.ColumnDefinitions.Add(new ColumnDefinition());
        locationRow.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
        libraryLocation.VerticalAlignment = VerticalAlignment.Center;
        locationRow.Children.Add(libraryLocation); Grid.SetColumn(chooseLocation,1); locationRow.Children.Add(chooseLocation);
        location.Children.Add(locationRow);
        contents.Children.Add(CompactDialogLayout.Card(location,"Project location"));
        form.Content = contents;
        Grid.SetRow(form, 2); layout.Children.Add(form);
        Content = layout;
        details.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => UpdateLocalDetailsVisibility());
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(youtubeStatus, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        youtubeStatus.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
        {
            youtubeError.Visibility = string.IsNullOrEmpty(youtubeStatus.Text) ? Visibility.Collapsed : Visibility.Visible;
            if (youtubeError.Visibility == Visibility.Visible)
                Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(youtubeStatus)?
                    .RaiseAutomationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationEvents.LiveRegionChanged);
        });
        local.Checked += (_, _) => { CancelYouTubeFetch(); UpdateSource(); };
        youtube.Checked += (_, _) => UpdateSource();
        youtubeUrl.TextChanged += (_, _) => UpdateYouTubeDetails();
        PrimaryButtonClick += (_, args) => { if (!IsPrimaryButtonEnabled) args.Cancel = true; };
        SecondaryButtonClick += (_, args) => { args.Cancel = !IsSecondaryButtonEnabled; CombineRequested = !args.Cancel; };
        Closing += (_, _) => { inspection?.Cancel(); CancelYouTubeFetch(); };
        Opened += (_, _) =>
        {
            UpdateSource();
            (IsYouTube ? youtube : local).Focus(FocusState.Programmatic);
        };
        if (openYouTube) youtube.IsChecked = true; else local.IsChecked = true;
        UpdateSource();
    }

    private static void SetIconLabel(ContentControl control, string glyph, string label)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var icon = new FontIcon { Glyph = glyph, FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        row.Children.Add(icon);
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        AutomationProperties.SetAccessibilityView(row, AccessibilityView.Raw);
        control.Content = row;
        AutomationProperties.SetName(control, label);
    }
    private void UpdateSource()
    {
        selectedFile.Visibility = Visibility.Visible;
        videoFileRow.Visibility = Visibility.Visible;
        UpdateLocalDetailsVisibility();
        localCard.Visibility = IsYouTube ? Visibility.Collapsed : Visibility.Visible;
        youtubeCard.Visibility = IsYouTube ? Visibility.Visible : Visibility.Collapsed;
        sourceHeading.Text = IsYouTube ? "YouTube Video" : "Video File";
        fetchDetails.IsEnabled = ValidYouTubeId(YouTubeUrl) != null && youtubeInspection == null && ConnectivityService.Shared.Available(OnlineService.YouTube);
        ToolTipService.SetToolTip(fetchDetails, ConnectivityService.Shared.Reason(OnlineService.YouTube) ?? "Check the video's availability and visibility.");
        assets.SetContext(IsYouTube, false);
        UpdateCreationState();
    }

    private void UpdateLocalDetailsVisibility()
    {
        details.Visibility = videoFileRow.Visibility == Visibility.Visible && !string.IsNullOrEmpty(details.Text)
            ? Visibility.Visible : Visibility.Collapsed;
    }
    internal static string CloudFileSize(string? value) =>
        long.TryParse(value, out var bytes) ? $"{bytes:N0} bytes" : "—";

    internal static void AddCloudMetadata(Action<string, string> add, string? size, string? type,
        string? storageClass, string? created, string? updated)
    {
        if (size != null) add("File size", CloudFileSize(size));
        if (type != null) add("Content type", type);
        if (storageClass != null) add("Storage class", storageClass);
        if (created != null) add("Created", FormatDate(created));
        if (updated != null) add("Updated", FormatDate(updated));
        static string FormatDate(string value) => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date.LocalDateTime.ToString("g") : value;
    }

    private void UpdateCreationState()
    {
        if (assets == null) return;
        assetsCard.Visibility = ImportAssetsAfterCreation ? Visibility.Visible : Visibility.Collapsed;
        originalAssetsCard.Visibility = IsYouTube ? Visibility.Visible : Visibility.Collapsed;
        descriptionGuidance.Text = ImportAssetsAfterCreation ? "Choose existing files below. Text timing is reviewed before import. Combining audio is optional." : "Generate a transcript, summary, and descriptions after creating the project.";
        var sourceReady = IsYouTube ? fetchedYouTubeId != null && fetchedYouTubeId == ValidYouTubeId(YouTubeUrl) && ConnectivityService.Shared.Available(OnlineService.YouTube) : validLocal && !videoRequiresCloud;
        var assetsReady = !ImportAssetsAfterCreation || !assets.Selection.HasAny || assets.CanImport;
        IsPrimaryButtonEnabled = !choosingVideo && !choosingProjectLocation && sourceReady && assetsReady && !string.IsNullOrWhiteSpace(LibraryPath);
        chooseLocation.IsEnabled = CanChooseProjectLocation;
        PrimaryButtonText = ImportAssetsAfterCreation ? "Create Project & Open Editor" : "Create Project";
        SecondaryButtonText = !IsYouTube && ImportAssetsAfterCreation && assets.Selection.ADAudioPath != null ? "Create Project & Combine" : "";
        IsSecondaryButtonEnabled = IsPrimaryButtonEnabled;
        libraryLocation.Text = "Project location\n" + LibraryPath;
    }
    private void ConnectivityChanged(object? sender, EventArgs e) => UpdateSource();
    private static string? ValidYouTubeId(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != "https") return null;
        var host = uri.Host.ToLowerInvariant();
        if (host is "youtu.be" or "www.youtu.be")
        {
            var id = uri.AbsolutePath.Trim('/'); return Regex.IsMatch(id, "^[A-Za-z0-9_-]{11}$") ? id : null;
        }
        if (host is not ("youtube.com" or "www.youtube.com" or "m.youtube.com" or "youtube-nocookie.com" or "www.youtube-nocookie.com")) return null;
        if (uri.AbsolutePath is "/watch")
        {
            var match = Regex.Match(uri.Query, @"(?:\?|&)v=([A-Za-z0-9_-]{11})(?:&|$)");
            return match.Success ? match.Groups[1].Value : null;
        }
        var path = uri.AbsolutePath.Trim('/').Split('/');
        return path.Length == 2 && (path[0] is "shorts" or "embed" or "live") && Regex.IsMatch(path[1], "^[A-Za-z0-9_-]{11}$") ? path[1] : null;
    }
    private void ApplyYouTubePreview(YouTubeVideo video)
    {
        SelectedYouTubeVideo = video;
        fetchedYouTubeId = video.Id;
        ShowYouTubePreview(video.Id, video.Title, video.Channel, video.Thumbnail, video.Visibility);
        youtubeStatus.Text = "";
    }

    private void CancelYouTubeFetch()
    {
        var pending = youtubeInspection;
        youtubeInspection = null;
        pending?.Cancel();
        youtubeLoadingRing.IsActive = false;
        youtubeLoading.Visibility = Visibility.Collapsed;
    }
    private void UpdateYouTubeDetails()
    {
        // The picker sets the URL and its fetched preview together.
        if (SelectedYouTubeVideo?.Url == YouTubeUrl) return;
        CancelYouTubeFetch();
        SelectedYouTubeVideo = null;
        fetchedYouTubeId = null; youtubePreview.Visibility = Visibility.Collapsed;
        youtubeStatus.Text = "";
        UpdateSource();
    }
    private async Task FetchYouTubeDetailsAsync(Func<string, CancellationToken, Task<YouTubeVideo>> fetchVideo)
    {
        if (!ConnectivityService.Shared.Available(OnlineService.YouTube)) { youtubeStatus.Text = ConnectivityService.Shared.Reason(OnlineService.YouTube); return; }
        var id = ValidYouTubeId(YouTubeUrl);
        if (id == null) return;
        if (!IsYouTube || youtubeInspection != null) return;
        var request = new CancellationTokenSource(); youtubeInspection = request;
        SelectedYouTubeVideo = null;
        fetchedYouTubeId = null; youtubePreview.Visibility = Visibility.Collapsed;
        youtubeStatus.Text = "";
        youtubeLoading.Visibility = Visibility.Visible;
        youtubeLoadingRing.IsActive = true;
        UpdateSource();
        FrameworkElementAutomationPeer.FromElement(youtubeLoadingRing)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        try
        {
            var video = await fetchVideo(id, request.Token);
            if (youtubeInspection != request || request.IsCancellationRequested || id != ValidYouTubeId(YouTubeUrl)) return;
            if (video.Visibility == "private") throw new YouTubeLinkIssueException(YouTubeVideo.PrivateVideoMessage);
            video.RequireAvailable();
            ApplyYouTubePreview(video);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is YouTubeLinkIssueException or YouTubeConfigurationException)
        {
            if (youtubeInspection == request) youtubeStatus.Text = ex.Message;
        }
        catch (Exception ex)
        {
            if (youtubeInspection == request)
                youtubeStatus.Text = "Video details could not be fetched. Check the URL and network connection, then retry. " + ex.Message;
        }
        finally
        {
            if (youtubeInspection == request)
            {
                youtubeInspection = null;
                youtubeLoadingRing.IsActive = false;
                youtubeLoading.Visibility = Visibility.Collapsed;
                UpdateSource();
            }
            request.Dispose();
        }
    }
    private void ShowYouTubePreview(string id, string title, string author, string thumbnail, string visibility = "")
    {
        var card = new Grid { ColumnSpacing = 10 };
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(148) }); card.ColumnDefinitions.Add(new ColumnDefinition());
        var image = new Image { Width = 148, Height = 84, Stretch = Stretch.UniformToFill };
        if (YouTubeVideo.SafeThumbnailUri(thumbnail) is { } imageUrl) image.Source = new BitmapImage(imageUrl);
        card.Children.Add(image);
        var information = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        information.Children.Add(new TextBlock { Text = "Project name", Opacity = .65, FontSize = 12 });
        information.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        information.Children.Add(new TextBlock { Text = "YouTube channel: " + (author.Length > 0 ? author : "Unavailable"), TextWrapping = TextWrapping.Wrap });
        if (visibility.Length > 0) information.Children.Add(new TextBlock { Text = "Visibility: " + CultureInfo.InvariantCulture.TextInfo.ToTitleCase(visibility), TextWrapping = TextWrapping.Wrap });
        information.Children.Add(new TextBlock { Text = "https://www.youtube.com/watch?v=" + id, Opacity = .7, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(information, 1); card.Children.Add(information);
        youtubePreview.Child = card; youtubePreview.Visibility = Visibility.Visible;
    }
    private string ChooseVideoTitle => VideoPath == null ? "Choose Video…" : "Choose Different Video…";
    private bool CanChooseVideo => !choosingVideo && !choosingProjectLocation && !IsYouTube &&
        CompanionWindow != null;

    private bool CanChooseProjectLocation => !choosingVideo && !choosingProjectLocation && CompanionWindow != null;

    private async Task ChooseProjectLocationAsync()
    {
        if (!CanChooseProjectLocation || CompanionWindow is not { } pickerOwner) return;
        choosingProjectLocation = true;
        UpdateCreationState();
        string? announcement = null;
        string? error = null;
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(pickerOwner));
            if (await picker.PickSingleFolderAsync() is { } folder && CompanionWindow == pickerOwner)
            {
                LibraryPath = folder.Path;
                announcement = "Project location: " + LibraryPath;
            }
        }
        catch (Exception ex)
        {
            error = "The folder chooser could not open.";
            new EngineClient(settings).Log(ex.ToString());
        }
        finally
        {
            choosingProjectLocation = false;
        }
        if (CompanionWindow != pickerOwner) return;
        UpdateCreationState();
        chooseLocation.Focus(FocusState.Programmatic);
        if (error != null) libraryLocation.Text += "\n" + error;
        if ((error ?? announcement) is { } message)
            FrameworkElementAutomationPeer.CreatePeerForElement(libraryLocation)?.RaiseNotificationEvent(
                error == null ? AutomationNotificationKind.ActionCompleted : AutomationNotificationKind.ActionAborted,
                AutomationNotificationProcessing.MostRecent, message, "new-project-location");
    }

    private static readonly string[] videoExtensions = { ".mp4", ".mov", ".m4v", ".mkv", ".avi", ".webm" };

    private async Task ChooseVideoAsync()
    {
        if (!CanChooseVideo || CompanionWindow is not { } pickerOwner) return;
        choosingVideo = true;
        UpdateCreationState();
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(pickerOwner.AppWindow.Id);
            foreach (var extension in videoExtensions) picker.FileTypeFilter.Add(extension);
            while (await picker.PickSingleFileAsync() is { Path: { Length: > 0 } path } && CompanionWindow == pickerOwner)
            {
                var choice = await CheckVideoSizeAsync(pickerOwner, settings, path);
                if (CompanionWindow != pickerOwner || choice == VideoImportChoice.Cancel) return;
                if (choice == VideoImportChoice.Smaller) continue;
                await InspectVideoAsync(path, choice);
                return;
            }
        }
        catch (Exception ex)
        {
            if (CompanionWindow == pickerOwner)
            {
                details.Text = "The video chooser could not open this file.";
                FrameworkElementAutomationPeer.CreatePeerForElement(details)?.RaiseNotificationEvent(
                    AutomationNotificationKind.ActionAborted, AutomationNotificationProcessing.MostRecent, details.Text, "new-project-video");
                new EngineClient(settings).Log(ex.ToString());
            }
        }
        finally
        {
            choosingVideo = false;
            if (CompanionWindow == pickerOwner)
            {
                UpdateCreationState();
                chooseVideo.Focus(FocusState.Programmatic);
            }
        }
    }

    internal static async Task<StorageFile?> PickVideoAsync(Window owner)
    {
        var picker = new FileOpenPicker();
        foreach (var ext in videoExtensions) picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(owner));
        return await picker.PickSingleFileAsync();
    }


    internal static string AnalysisSizeWarning(long size) =>
        $"This video ({size / 1_000_000_000d:0.00} GB) exceeds Gemini’s 2 GB limit. A smaller AI copy keeps the original for playback.";

    internal static async Task<VideoImportChoice> CheckVideoSizeAsync(Window owner, SettingsStore settings, string path, bool asCloud = false)
    {
        long size;
        try { size = new FileInfo(path).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await WindowedDialog.ShowAsync(new ContentDialog
            {
                Title = "Video File Unavailable",
                Content = new TextBlock { Text = "VidiStudio couldn’t open this video. Choose an available video and try again.", TextWrapping = TextWrapping.Wrap },
                CloseButtonText = "OK"
            }, owner, 620, 300);
            return VideoImportChoice.Cancel;
        }

        if (size <= MaximumLocalVideoBytes) return VideoImportChoice.Local;
        var available = !asCloud && OpenAIKeyVerification.Ready(settings.Data);
        if (available && ProviderRouting.UsesOpenAIForLocalAnalysis(settings.Data)) return VideoImportChoice.OpenAI;
        var message = AnalysisSizeWarning(size);
        if (!asCloud)
            message += available
                ? "\n\nUse OpenAI for this project only. Generate results later."
                : "\n\nVerify the OpenAI API key in Settings > AI.";
        var alert = new ContentDialog
        {
            Title = "Video Is Too Large",
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Choose a Smaller Video",
            SecondaryButtonText = "Create Smaller AI Copy",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        var useOpenAI = false;
        if (!asCloud)
        {
            const string title = "Use OpenAI";
            var button = new Button { Content = Models.ProviderDisplay.OpenAI + " " + title, IsEnabled = available };
            AutomationProperties.SetName(button, title);
            var menu = new MenuFlyout();
            var item = new MenuFlyoutItem { Text = title, Icon = MenuIcons.Create(title), IsEnabled = available };
            menu.Items.Add(item);
            button.ContextFlyout = menu;
            void ChooseOpenAI(object sender, RoutedEventArgs e)
            {
                if (!button.IsEnabled || !OpenAIKeyVerification.Ready(settings.Data)) return;
                useOpenAI = true;
                alert.Hide();
            }
            button.Click += ChooseOpenAI;
            item.Click += ChooseOpenAI;
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add((TextBlock)alert.Content);
            content.Children.Add(button);
            alert.Content = content;
        }
        var result = await WindowedDialog.ShowAsync(alert, owner, 720, 410);
        if (useOpenAI) return VideoImportChoice.OpenAI;
        return result switch
        {
            ContentDialogResult.Primary => VideoImportChoice.Smaller,
            ContentDialogResult.Secondary => VideoImportChoice.Reduce,
            _ => VideoImportChoice.Cancel
        };
    }

    private async Task InspectVideoAsync(string path, VideoImportChoice choice = VideoImportChoice.Local)
    {
        inspection?.Cancel();
        var request = new CancellationTokenSource(); inspection = request;
        validLocal = false; VideoPath = null; UpdateSource();
        selectedFile.Text = Path.GetFileName(path);
        details.Text = "Checking video…";
        try
        {
            await ProbeAsync(path, request.Token);
            if (inspection != request || request.IsCancellationRequested) return;
            VideoChoice = choice;
            SmallerAICopy = choice == VideoImportChoice.Reduce;
            videoRequiresCloud = choice == VideoImportChoice.Local && new FileInfo(path).Length > MaximumLocalVideoBytes;
            VideoPath = path;
            validLocal = true;
            details.Text = "";
            SetIconLabel(chooseVideo, "\uE8B7", ChooseVideoTitle);
            UpdateSource();
            FrameworkElementAutomationPeer.CreatePeerForElement(selectedFile)?.RaiseNotificationEvent(
                AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent,
                "Selected video: " + selectedFile.Text, "new-project-video");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (inspection != request || request.IsCancellationRequested) return;
            SetIconLabel(chooseVideo, "\uE8B7", ChooseVideoTitle);
            details.Text = "Could not read this video. Choose another file or check FFprobe in Settings → Storage.";
            FrameworkElementAutomationPeer.CreatePeerForElement(details)?.RaiseNotificationEvent(
                AutomationNotificationKind.ActionAborted, AutomationNotificationProcessing.MostRecent, details.Text, "new-project-video");
            new EngineClient(settings).Log(ex.ToString());
        }
        finally { if (inspection == request) inspection = null; request.Dispose(); }
    }
    private async Task ProbeAsync(string path, CancellationToken token)
    {
        var executable = settings.Get("ffprobePath");
        var bundled = Path.Combine(AppContext.BaseDirectory, "engine-bin", "media", "ffprobe.exe");
        if (string.IsNullOrWhiteSpace(executable)) executable = File.Exists(bundled) ? bundled : "ffprobe.exe";
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-v", "error", "-show_entries", "stream=codec_type", "-of", "json", path }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("FFprobe could not start.");
        using var registration = token.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        if (process.ExitCode != 0) throw new IOException((await error).Trim());
        using var document = JsonDocument.Parse(await output);
        if (!document.RootElement.GetProperty("streams").EnumerateArray()
            .Any(stream => stream.TryGetProperty("codec_type", out var kind) && kind.GetString() == "video"))
            throw new InvalidDataException("No video stream was found.");
    }
}
