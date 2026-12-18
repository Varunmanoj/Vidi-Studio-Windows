using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Vidi_Studio_Windows.Services;

using Vidi_Studio_Windows.Views;

namespace Vidi_Studio_Windows;

public sealed partial class MainWindow
{
    private static void OpenProjectInYouTube(Models.StudioProject project) {
        if (YouTubeService.ProjectWatchURL(project.YoutubeURL) is { } url) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
    }
    private readonly HashSet<string> youtubeInspectorLoaded = new();
    private YouTubeService? YouTubeMetadataClient { get; set; }
    private bool youtubeInspectorRefreshing;
    private (string Folder, string Message)? youtubeInspectorRefreshIssue;
    private void PopulateYouTubeInspector(Models.StudioProject project) {
        if (project.YouTubeMetadata is JsonElement { ValueKind: JsonValueKind.Object } value) {
            string Get(string key) => value.TryGetProperty(key, out var found) && found.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) && found.ToString().Length > 0 ? found.ToString() : "Unavailable";
            void Row(string label, string key) => AddInfo(YouTubeInspectorDetails, label, Get(key));
            Row("YouTube title", "title"); Row("Channel", "channelTitle"); Row("Visibility", "visibility");
            Row("Published", "publishedAt"); Row("Views", "viewCount"); Row("Likes", "likeCount"); Row("Comments", "commentCount");
            AddInfo(YouTubeInspectorDetails, "Captions", Get("captionsAvailable") == "True" ? "Available" : "Not reported");
            Row("Language", "language"); Row("Audio language", "audioLanguage"); Row("Category", "categoryID");
            Row("Embedding allowed", "embeddable"); Row("Processing", "uploadStatus"); Row("Live status", "liveStatus");
            Row("Channel ID", "channelID");
            if (value.TryGetProperty("fetchedAt", out var at) && at.TryGetDouble(out var seconds)) AddInfo(YouTubeInspectorDetails, "Fetched", DateTimeOffset.FromUnixTimeSeconds((long)seconds).LocalDateTime.ToString("g"));
            foreach (var field in new[] { ("Description", "description"), ("Tags", "tags") }) {
                if (Get(field.Item2) == "Unavailable") continue;
                var text = value.GetProperty(field.Item2);
                var display = text.ValueKind == JsonValueKind.Array ? string.Join(", ", text.EnumerateArray().Select(item => item.ToString())) : text.ToString();
                YouTubeInspectorDetails.Children.Add(new Expander { Header = field.Item1, Content = new TextBlock { Text = display, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }, HorizontalAlignment = HorizontalAlignment.Stretch });
            }
        }
        if (project.IsYouTube)
        {
            AddVideoSourceInformation(YouTubeInspectorDetails, project, "-youtube-information");
            YouTubeInspectorDetails.Children.Add(BuildYouTubePlaybackControls(project, id => RunDesktopCommandAsync(id)));
            if (!project.AllowsOriginalAudioImport)
            {
                var blockedAudio = new Button { Content = "Choose Audio File…", IsEnabled = false };
                ToolTipService.SetToolTip(blockedAudio, "Remove the local playback video to import original audio.");
                YouTubeInspectorDetails.Children.Add(blockedAudio);
                if (project.OriginalAudio != null)
                {
                    var removeAudio = new Button { Content = "Remove Original Audio…", IsEnabled = CanChangeYouTubePlayback(project) };
                    removeAudio.Click += async (_, _) => await RunDesktopCommandAsync("remove-original-audio");
                    YouTubeInspectorDetails.Children.Add(removeAudio);
                }
            }
        }
        YouTubeInspectorDetails.Children.Add(BuildYouTubeProjectLinks(project));
        const string refreshTitle = "Refresh YouTube Details";
        var refreshLabel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        refreshLabel.Children.Add(MenuIcons.Create(refreshTitle));
        refreshLabel.Children.Add(new TextBlock { Text = refreshTitle });
        var refresh = new Button { Content = refreshLabel, IsEnabled = !youtubeInspectorRefreshing && Model.Idle };
        AutomationProperties.SetName(refresh, refreshTitle);
        ToolTipService.SetToolTip(refresh, refreshTitle);
        refresh.Click += async (_, _) => await RefreshYouTubeInspectorAsync(); YouTubeInspectorDetails.Children.Add(refresh);
        if (youtubeInspectorRefreshing) {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new ProgressRing { IsActive = true, Width = 18, Height = 18 }); row.Children.Add(new TextBlock { Text = "Fetching YouTube details…", TextWrapping = TextWrapping.Wrap }); YouTubeInspectorDetails.Children.Add(row);
        }
        else if (youtubeInspectorRefreshIssue is { } issue && issue.Folder == project.Folder)
        {
            var status = new TextBlock { Text = issue.Message, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetAutomationId(status, "youtube-details-refresh-status");
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            status.Loaded += (_, _) => FrameworkElementAutomationPeer.CreatePeerForElement(status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            YouTubeInspectorDetails.Children.Add(status);
        }
        var missing = project.YouTubeMetadata is not JsonElement { ValueKind: JsonValueKind.Object };
        if (missing && !youtubeInspectorRefreshing && youtubeInspectorLoaded.Add(project.Folder))
            _ = RefreshYouTubeInspectorAsync();
    }
    internal static StackPanel BuildYouTubeProjectLinks(Models.StudioProject project)
    {
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var linkMenu = new MenuFlyout();
        void Link(string label, Action open)
        {
            var button = new Button { Content = label };
            ToolTipService.SetToolTip(button, label);
            button.Click += (_, _) => open();
            links.Children.Add(button);
            var item = new MenuFlyoutItem { Text = label, Icon = MenuIcons.Create(label) };
            item.Click += (_, _) => open();
            linkMenu.Items.Add(item);
        }
        Link("Open in YouTube", () => OpenProjectInYouTube(project));
        links.ContextFlyout = linkMenu;
        links.SizeChanged += (_, args) => links.Orientation = args.NewSize.Width >= 325 ? Orientation.Horizontal : Orientation.Vertical;
        return links;
    }

    internal StackPanel BuildYouTubePlaybackControls(Models.StudioProject project, Func<string, Task> run, bool inProjectSettings = false)
    {
        var attachment = project.YouTubePlaybackVideo;
        var playbackControls = new StackPanel { Spacing = 8 };
        var fileRow = !inProjectSettings || attachment != null || project.OriginalAudio != null
            ? AddInfo(playbackControls, "Local playback video", attachment == null
                ? project.OriginalAudio == null ? "No file selected" : "Remove the original audio file to choose a video."
                : project.LocalYouTubePlaybackPath != null ? attachment.SourceName : "Playback file unavailable")
            : null;
        var menu = new MenuFlyout();
        var choices = attachment == null ? new[] { "choose-playback-video" } : new[] { "choose-playback-video", "remove-playback-video" };
        foreach (var id in choices)
        {
            var choosing = id == "choose-playback-video";
            var title = choosing && inProjectSettings && attachment != null ? "Replace Local Playback Video…" : DesktopCommandTitle(id);
            var enabled = choosing ? CanChooseYouTubePlaybackVideo(project) : CanChangeYouTubePlayback(project);
            var button = new Button { IsEnabled = enabled };
            AutomationProperties.SetName(button, title);
            ToolTipService.SetToolTip(button, title);
            button.Click += async (_, _) => await run(id);
            if (choosing)
            {
                var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                label.Children.Add(MenuIcons.Create(id));
                label.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
                button.Content = label;
                if (inProjectSettings && project.LocalYouTubePlaybackPath != null)
                    ProjectSourcesSettingsControl.MarkImported(button);
                playbackControls.Children.Add(button);
            }
            else if (fileRow != null)
            {
                button.Content = MenuIcons.Create(id);
                fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(button, 2);
                fileRow.Children.Add(button);
            }
            var item = new MenuFlyoutItem { Text = title, Icon = MenuIcons.Create(id), IsEnabled = enabled };
            item.Click += async (_, _) => await run(id);
            menu.Items.Add(item);
        }
        playbackControls.ContextFlyout = menu;
        return playbackControls;
    }

    private bool CanChangeYouTubePlayback(Models.StudioProject project) =>
        Model.Idle && project.IsYouTube && !project.IntegrityPlaceholder &&
        project.Integrity?.ManifestUnreadable != true && project.Integrity?.FolderMissing != true;

    private bool CanChooseYouTubePlaybackVideo(Models.StudioProject project) =>
        CanChangeYouTubePlayback(project) && project.OriginalAudio == null;

    private async Task SelectYouTubePlayerAsync(bool embedded)
    {
        if (Model.Project is not { CanChooseYouTubePlayer: true } project || !CanChangeYouTubePlayback(project) ||
            project.UsesYouTubePlayer == embedded) return;
        if (fullScreenVideo) ExitFullScreenVideo();
        await Model.RunAsync("select-youtube-player", new[] { "--name", embedded ? "youtube" : "local" });
    }

    private async Task ChangeYouTubePlaybackAsync(bool remove)
    {
        if (Model.Project is not { } project || !CanChangeYouTubePlayback(project)) return;
        var asset = project.YouTubePlaybackVideo;
        if (remove)
        {
            if (asset != null && await Confirm("Remove Local Playback Video?", asset.SourceName, "Remove") &&
                ReferenceEquals(Model.Project, project) && CanChangeYouTubePlayback(project))
                await ChangeYouTubePlaybackCopyAsync(() => Model.RunAsync("remove-youtube-playback"));
            return;
        }
        if (!CanChooseYouTubePlaybackVideo(project)) return;
        var file = await NewProjectDialog.PickVideoAsync(this);
        if (file == null) return;
        try { await AttachYouTubePlaybackVideoAsync(project, file.Path); }
        catch (ProcessingException ex) { await ShowError(ex); }
    }

    private async Task<bool> AttachYouTubePlaybackVideoAsync(Models.StudioProject project, string path)
    {
        if (!ReferenceEquals(Model.Project, project) || !CanChooseYouTubePlaybackVideo(project)) return false;
        var asset = project.YouTubePlaybackVideo;
        if (asset != null && await ShowImportDecisionAsync("Replace Local Playback Video?", $"Replace {asset.SourceName} with {Path.GetFileName(path)}?", true) != ContentDialogResult.Primary) return false;
        if (!ReferenceEquals(Model.Project, project) || !CanChooseYouTubePlaybackVideo(project)) return false;
        var args = new List<string> { "--video", path };
        if (asset != null) args.Add("--replace-existing");
        await ChangeYouTubePlaybackCopyAsync(() => RunImportWithWarningsAsync("attach-youtube-playback", args));
        return Model.Project?.YouTubePlaybackVideo is { } attached && attached.Path != asset?.Path;
    }

    private async Task ChangeYouTubePlaybackCopyAsync(Func<Task> change)
    {
        if (Model.Project?.ActiveLocalYouTubePlaybackPath != null)
        {
            youtubePlaybackPosition = Position;
            StopProjectPlayback();
            pendingYouTubePlaybackSeek = null;
            youtubePlaybackDetachedForChange = true;
            video.Source = null;
        }
        try { await change(); }
        finally
        {
            // Restore the prior source and position after a rejected replacement.
            if (youtubePlaybackDetachedForChange) RefreshProject();
        }
    }

    private async Task RefreshYouTubeInspectorAsync() {
        if (youtubeInspectorRefreshing || Model.Project is not { IsYouTube: true } project) return;
        youtubeInspectorLoaded.Add(project.Folder);
        youtubeInspectorRefreshIssue = null;
        youtubeInspectorRefreshing = true; UpdateInspector(project);
        var file = Path.Combine(Path.GetTempPath(), "vidistudio-youtube-" + Guid.NewGuid() + ".json");
        try {
            var id = project.YoutubeURL is { } link ? SharedYouTubeLink.VideoId(link) : null;
            if (id == null) throw new YouTubeLinkIssueException(YouTubeLinkIssueException.UnavailableMessage);
            var video = await (YouTubeMetadataClient ?? YouTubeService.Shared).RefreshedProjectVideoAsync(id, project);
            while (Model.Busy && Model.Project?.Folder == project.Folder) await Task.Delay(100);
            if (Model.Project?.Folder != project.Folder) return;
            File.WriteAllText(file, video.Data.ToJsonString());
            await Model.RunAsync("update-youtube-metadata", new[] { "--youtube-metadata", file }, throwOnProcessingError: true);
        } catch (Exception ex) {
            if (Model.Project?.Folder == project.Folder) youtubeInspectorRefreshIssue = (project.Folder, ex.Message);
        }
        finally {
            File.Delete(file); youtubeInspectorRefreshing = false;
            if (Model.Project is { } currentProject) UpdateInspector(currentProject);
        }
    }
    private async Task ShowYouTubeDetailsAsync()
    {
        if (Model.Project is not { IsYouTube: true } project) return;
        var service = YouTubeService.Shared;
        var panel = new StackPanel { Spacing = 12, MinWidth = 540 };
        var details = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }; panel.Children.Add(details);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap }; panel.Children.Add(status);
        var refresh = new Button { Content = "Refresh Details" }; panel.Children.Add(refresh);
        var dialog = new ContentDialog { Title = "YouTube Details", Content = new ScrollViewer { Content = panel }, CloseButtonText = "Close", SecondaryButtonText = "Delete Stored YouTube Data…" };
        using var cancellation = new CancellationTokenSource();
        var id = new Uri(project.YoutubeURL ?? "").Query.TrimStart('?').Split('&').FirstOrDefault(v => v.StartsWith("v="))?[2..] ?? "";
        async Task Refresh() {
            try {
                var video = await service.RefreshedProjectVideoAsync(id, project, cancellation.Token); details.Text = video.ToString() + "\nCaptions: " + video.CaptionsLabel + "\n" + video.Data["description"] + "\nPublished: " + video.Published + "\nViews: " + (video.Data["viewCount"]?.ToString() ?? "Unavailable") + " · Likes: " + (video.Data["likeCount"]?.ToString() ?? "Unavailable") + " · Comments: " + (video.Data["commentCount"]?.ToString() ?? "Unavailable") + "\nLanguage: " + (video.Data["language"]?.ToString() ?? "Unavailable") + " · Audio language: " + (video.Data["audioLanguage"]?.ToString() ?? "Unavailable") + "\nCategory: " + (video.Data["categoryID"]?.ToString() ?? "Unavailable") + " · Embedding allowed: " + (video.Data["embeddable"]?.ToString() ?? "Unavailable") + "\nProcessing: " + (video.Data["uploadStatus"]?.ToString() ?? "Unavailable") + " · Live status: " + (video.Data["liveStatus"]?.ToString() ?? "Unavailable") + "\nTags: " + string.Join(", ", video.Data["tags"]?.AsArray().Select(t => t?.ToString()) ?? Array.Empty<string>());
                var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
                try { File.WriteAllText(file, video.Data.ToJsonString()); await Model.RunAsync("update-youtube-metadata", new[] { "--youtube-metadata", file }, throwOnProcessingError: true); }
                finally { File.Delete(file); }
            } catch (Exception ex) { status.Text = ex.Message; }
        }
        refresh.Click += async (_, _) => await Refresh();
        dialog.Opened += async (_, _) => await Refresh();
        var outcome = await ShowDialogAsync(dialog, 820, 720);
        if (outcome == ContentDialogResult.Secondary) {
            var confirmDelete = new ContentDialog { Title = "Delete stored YouTube data?", Content = "Removes fetched details, saved YouTube audio, legacy YouTube caption copies and edits, and their transcript history. Completed audio exports and other transcript rows are kept.", PrimaryButtonText = "Delete Stored YouTube Data", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
            if (await ShowDialogAsync(confirmDelete, 650, 400) == ContentDialogResult.Primary) await Model.RunAsync("clear-youtube-data");
            return;
        }
    }
}
