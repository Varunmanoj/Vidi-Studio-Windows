using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.ShareTarget;
using Windows.Storage;
using Vidi_Studio_Windows.Services;

namespace Vidi_Studio_Windows;

public partial class App : Application
{
    private static readonly List<MainWindow> Windows = new();
#if VIDISTUDIO_STORE_RELEASE
    internal static bool UsesLocalIntegrations => false;
#else
    internal static bool UsesLocalIntegrations => true;
#endif
    internal static bool HasMainWindows => Windows.Count > 0;
    private static Views.HelpWindow? helpWindow;
    private static AppInstance? mainInstance;
    internal static event Action<string>? ThemeChanged;
    internal static event Action? AIAvailabilityChanged;
    internal static event Action? GeminiFilesChanged;
    internal static void NotifyGeminiFilesChanged() => GeminiFilesChanged?.Invoke();
    internal static string? ActiveTheme { get; private set; }
    internal static void PreviewTheme(string theme)
    {
        ActiveTheme = theme is "light" or "dark" ? theme : "system";
        ThemeChanged?.Invoke(ActiveTheme);
    }
    internal static void VideoProviderChanged(Models.StudioProject saved)
    {
        foreach (var window in Windows.ToArray())
        {
            if (window.Model.Project is { } active && active.Folder == saved.Folder)
                active.VideoAnalysisProvider = saved.VideoAnalysisProvider;
            foreach (var listed in window.Model.Projects.Where(p => p.Folder == saved.Folder))
                listed.VideoAnalysisProvider = saved.VideoAnalysisProvider;
            window.RefreshAIAvailability();
        }
    }

    internal sealed class KeyWarningPreference(ApplicationDataContainer settings)
    {
        internal bool Dismissed => settings.Values["dismissedAIKeyWarning"] is true;
        internal void Dismiss() => settings.Values["dismissedAIKeyWarning"] = true;
    }

    private static readonly KeyWarningPreference KeyWarning = new(ApplicationData.Current.LocalSettings);
    internal static bool KeyWarningDismissed => KeyWarning.Dismissed;

    internal static void DismissKeyWarning()
    {
        KeyWarning.Dismiss();
        foreach (var window in Windows.ToArray()) window.HideKeyWarning();
    }

    internal static void RefreshAIAvailability()
    {
        foreach (var window in Windows.ToArray()) window.RefreshAIAvailability();
        AIAvailabilityChanged?.Invoke();
    }

    internal static void ApplySettingsChanges(IReadOnlyCollection<string> changed)
    {
        foreach (var window in Windows.ToArray()) window.ApplySettingsChanges(changed);
        AIAvailabilityChanged?.Invoke();
    }
    internal static void CommitTheme(string theme)
    {
        foreach (var window in Windows) window.Model.Settings.Set("theme", theme);
        PreviewTheme(theme);
    }
    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            try { new Services.EngineClient(new Services.SettingsStore()).Log(e.Exception.ToString()); } catch { }
#if DEBUG
            var report = Environment.GetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_REPORT");
            if (!string.IsNullOrEmpty(report)) System.IO.File.WriteAllText(report, e.Exception.ToString());
#endif
        };
    }
    private static void LogStartup(string message)
    {
        try { new Services.EngineClient(new Services.SettingsStore()).Log(message); } catch { }
    }
    public static void OpenHelpWindow(ElementTheme theme = ElementTheme.Default)
    {
        if (helpWindow is null)
        {
            helpWindow = new Views.HelpWindow(theme);
            helpWindow.Closed += (_, _) => helpWindow = null;
        }
        else
        {
            helpWindow.SetTheme(theme);
            helpWindow.OpenGuide();
        }
        helpWindow.Activate();
    }
#if DEBUG
    /// <summary>Lets the native smoke test observe the Help book window lifecycle.</summary>
    internal static Views.HelpWindow? HelpWindowForSmokeTest => helpWindow;
    internal static int WindowCountForSmokeTest => Windows.Count;
#endif

    internal static Views.SettingsDialog? SharedSettingsWindow { get; set; }
    internal static event Action? OpenProjectsChanged;
    internal static void NotifyOpenProjectsChanged() => OpenProjectsChanged?.Invoke();
    internal static System.Collections.Generic.IReadOnlyList<Models.StudioProject> OpenEditorProjects => Windows.OfType<MainWindow>()
        .Select(w => w.SettingsProject).Where(p => p != null).Cast<Models.StudioProject>()
        .GroupBy(p => p.Folder, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
    internal static MainWindow EditorForProject(Models.StudioProject project) => Windows.OfType<MainWindow>()
        .FirstOrDefault(w => w.IsEditingFolder(project.Folder)) ?? OpenWindow(project.Folder);

    internal static void CloseEditorsForDeletedProject(Models.StudioProject project)
    {
        var editors = Windows.Where(window => window.IsEditingFolder(project.Folder)).ToArray();
        if (editors.Length > 0 && editors.Length == Windows.Count) OpenWindow();
        foreach (var editor in editors) editor.CloseDeletedProjectEditor();
        foreach (var window in Windows.ToArray()) window.RefreshAfterProjectDeletion(project);
    }

    internal static MainWindow ProjectLibrary() =>
        Windows.FirstOrDefault(window => window.IsProjectLibrary) ?? OpenWindow();

    internal static void ShowProjectLibrary()
    {
        var library = ProjectLibrary();
        library.BringToForeground(restoreMinimized: false);
    }

    internal static MainWindow OpenOrActivateEditor(string folder, bool privateYouTubeApproved = false)
    {
        RequireEditorAccess(folder, privateYouTubeApproved);
        var editor = Windows.FirstOrDefault(window => window.IsEditingFolder(folder));
        if (editor == null) return OpenWindow(folder, privateYouTubeApproved);
        RefreshListedProjectIntegrity(folder);
        editor.RefreshProjectIntegrity();
        editor.BringToForeground();
        return editor;
    }

    private static void RequireEditorAccess(string? folder, bool approved)
    {
        if (!approved && folder != null && Models.StudioProject.TryLoad(folder)?.RequiresLocalYouTubePlayback == true)
            throw new PrivateYouTubeAccessException();
    }

    public static MainWindow OpenWindow(string? folder = null, bool privateYouTubeApproved = false)
    {
        RequireEditorAccess(folder, privateYouTubeApproved);
        if (folder != null) ProjectLibrary().Model.RefreshListedProjectIntegrity(folder);
        var window = new MainWindow(folder);
        Windows.Add(window);
        if (Windows.Count == 1)
        {
            ProviderCatalogRefresh.Start(window.Model.Settings);
            _ = VertexProjectAvailability.CheckOnLaunchAsync(window.Model.Settings);
        }
        System.ComponentModel.PropertyChangedEventHandler changed = (_, args) => { if (args.PropertyName == "Project") OpenProjectsChanged?.Invoke(); };
        window.Model.PropertyChanged += changed;
        window.Closed += (_, _) => { window.Model.PropertyChanged -= changed; Windows.Remove(window); OpenProjectsChanged?.Invoke(); };
        OpenProjectsChanged?.Invoke();
        if (folder == null) window.Activate();
        return window;
    }

    internal static void RefreshListedProjectIntegrity(string folder)
    {
        foreach (var library in Windows.Where(window => window.IsProjectLibrary))
            library.Model.RefreshListedProjectIntegrity(folder);
    }
    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        var launchArguments = activation.Data is Windows.ApplicationModel.Activation.LaunchActivatedEventArgs launch ? launch.Arguments : args.Arguments;

#if DEBUG
        const string smokePrefix = "--vidi-smoke ";
        if (launchArguments.StartsWith(smokePrefix, StringComparison.Ordinal))
        {
            var json = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(launchArguments[smokePrefix.Length..]));
            var environment = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json)!;
            foreach (var key in new[] { "VIDISTUDIO_UI_SMOKE_REPORT", "VIDISTUDIO_UI_SMOKE_PROJECT", "VIDISTUDIO_CONFIG" })
                Environment.SetEnvironmentVariable(key, environment[key]);
            Environment.SetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_PROVIDER_HISTORY", environment.GetValueOrDefault("VIDISTUDIO_UI_SMOKE_PROVIDER_HISTORY"));
            Environment.SetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_NATIVE_PROVIDERS", environment.GetValueOrDefault("VIDISTUDIO_UI_SMOKE_NATIVE_PROVIDERS"));
            Environment.SetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_GALLERY_SETTINGS_ONLY", environment.GetValueOrDefault("VIDISTUDIO_UI_SMOKE_GALLERY_SETTINGS_ONLY"));
            Environment.SetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_GEMINI_VOICES_ONLY", environment.GetValueOrDefault("VIDISTUDIO_UI_SMOKE_GEMINI_VOICES_ONLY"));
            Environment.SetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_JUMP_ONLY", environment.GetValueOrDefault("VIDISTUDIO_UI_SMOKE_JUMP_ONLY"));
            Environment.SetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_CAPTION_OVERLAY_ONLY", environment.GetValueOrDefault("VIDISTUDIO_UI_SMOKE_CAPTION_OVERLAY_ONLY"));
            Environment.SetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_EXPORT_SOUND_ONLY", environment.GetValueOrDefault("VIDISTUDIO_UI_SMOKE_EXPORT_SOUND_ONLY"));
            Environment.SetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_GENERATION_ANNOUNCEMENTS_ONLY", environment.GetValueOrDefault("VIDISTUDIO_UI_SMOKE_GENERATION_ANNOUNCEMENTS_ONLY"));
            Environment.SetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_GOOGLE_RETURN_ONLY", environment.GetValueOrDefault("VIDISTUDIO_UI_SMOKE_GOOGLE_RETURN_ONLY"));
            Environment.SetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_YOUTUBE_LAYOUT_ONLY", environment.GetValueOrDefault("VIDISTUDIO_UI_SMOKE_YOUTUBE_LAYOUT_ONLY"));
            Environment.SetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_SHELL_OPEN_ONLY", environment.GetValueOrDefault("VIDISTUDIO_UI_SMOKE_SHELL_OPEN_ONLY"));
            Environment.SetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_PROJECT_SEARCH_ONLY", environment.GetValueOrDefault("VIDISTUDIO_UI_SMOKE_PROJECT_SEARCH_ONLY"));
            Environment.SetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_PROJECT_INTEGRITY_ONLY", environment.GetValueOrDefault("VIDISTUDIO_UI_SMOKE_PROJECT_INTEGRITY_ONLY"));
            Environment.SetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_DIALOGS_ONLY", environment.GetValueOrDefault("VIDISTUDIO_UI_SMOKE_DIALOGS_ONLY"));
            Environment.SetEnvironmentVariable("VIDISTUDIO_UI_SMOKE_CONTEXT_MENUS_ONLY", environment.GetValueOrDefault("VIDISTUDIO_UI_SMOKE_CONTEXT_MENUS_ONLY"));
            _ = OpenWindow();
            return;
        }
#endif

        // Defer normal settings and Credential Manager access until packaged test
        // activation has selected its isolated config and credential namespace.
        LogStartup($"OnLaunched · version {typeof(App).Assembly.GetName().Version} · kind {activation.Kind}");
        if (UsesLocalIntegrations)
        {
            _ = Task.Run(() =>
            {
                try { LocalBrowserExtension.Refresh(); }
                catch (Exception ex) { LogStartup("Local browser extension update failed: " + ex.Message); }
            });
        }
        if (UsesLocalIntegrations && launchArguments.Contains("--register-context-menu", StringComparison.OrdinalIgnoreCase))
        {
            Services.ShellIntegration.RegisterContextMenu();
            return;
        }
        if (UsesLocalIntegrations && launchArguments.Contains("--unregister-context-menu", StringComparison.OrdinalIgnoreCase))
        {
            Services.ShellIntegration.UnregisterContextMenu();
            return;
        }

        try
        {
            mainInstance = AppInstance.FindOrRegisterForKey("VidiStudioMainInstance");
            if (!mainInstance.IsCurrent)
            {
                LogStartup("Another Vidi Studio instance owns the single-instance key; redirecting activation and exiting this process.");
                await mainInstance.RedirectActivationToAsync(activation);
                Exit();
                return;
            }
        }
        catch { }

        try
        {
            var window = OpenWindow();
            LogStartup("Main window created.");
            try { Services.ShellIntegration.RegisterContextMenu(); } catch { }

            if (mainInstance != null)
            {
                var dispatcher = window.DispatcherQueue;
                mainInstance.Activated += (sender, redirectedArgs) =>
                {
                    // The forwarding process can exit as soon as this callback returns.
                    // Read its activation data before dispatching to the UI thread.
                    var request = ReadActivation(redirectedArgs, null);
                    dispatcher.TryEnqueue(async () =>
                    {
                        var target = ProjectLibrary();
                        if (request is { VideoPath: null, YouTubeUrl: null, Share: null })
                            target.BringToForeground();
                        await HandleIncomingActivationAsync(target, request);
                    });
                };
            }

            await HandleIncomingActivationAsync(window, ReadActivation(activation, launchArguments));
            LogStartup("Launch completed.");
        }
        catch (Exception ex)
        {
            LogStartup("Startup failed: " + ex);
            throw;
        }
    }

    private static string Truncate(string? value, int length) =>
        string.IsNullOrEmpty(value) ? "" : value.Length <= length ? value : value[..length] + "…";

    private sealed record ActivationRequest(string? VideoPath, string? YouTubeUrl, ShareOperation? Share);

    private static ActivationRequest ReadActivation(AppActivationArguments activation, string? rawLaunchArgs)
    {
        if (activation.Kind == ExtendedActivationKind.ShareTarget && activation.Data is ShareTargetActivatedEventArgs share)
            return new(null, null, share.ShareOperation);

        var (videoPath, youtubeUrl) = ParseActivationTarget(activation, rawLaunchArgs);
        return new(videoPath, youtubeUrl, null);
    }

    private static async Task HandleIncomingActivationAsync(MainWindow window, ActivationRequest request)
    {
        if (request.Share is { } operation)
        {
            void Receive(object sender, RoutedEventArgs e)
            {
                ((FrameworkElement)window.Content).Loaded -= Receive;
                _ = ReceiveShare(window, operation);
            }
            if (((FrameworkElement)window.Content).IsLoaded)
                _ = ReceiveShare(window, operation);
            else
                ((FrameworkElement)window.Content).Loaded += Receive;
            return;
        }

        if (!string.IsNullOrEmpty(request.VideoPath))
        {
            await window.OpenVideoFileAsync(request.VideoPath);
        }
        else if (!string.IsNullOrEmpty(request.YouTubeUrl))
        {
            await window.OpenYouTubeUrlAsync(request.YouTubeUrl);
        }
    }

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".m4v", ".mkv", ".avi", ".webm", ".wmv"
    };

    public static (string? VideoPath, string? YouTubeUrl) ParseActivationTarget(AppActivationArguments activation, string? rawLaunchArgs)
    {
        if (activation.Kind == ExtendedActivationKind.File && activation.Data is IFileActivatedEventArgs fileArgs)
        {
            var file = fileArgs.Files?.FirstOrDefault() as IStorageFile;
            if (file != null && !string.IsNullOrWhiteSpace(file.Path))
                return (file.Path, null);
        }

        if (activation.Kind == ExtendedActivationKind.Protocol && activation.Data is IProtocolActivatedEventArgs protoArgs)
        {
            return ParseProtocolUri(protoArgs.Uri);
        }

        if (activation.Kind == ExtendedActivationKind.CommandLineLaunch && activation.Data is ICommandLineActivatedEventArgs cmdArgs)
        {
            var cmdLine = cmdArgs.Operation?.Arguments;
            if (!string.IsNullOrWhiteSpace(cmdLine))
            {
                var result = ParseTokens(SplitCommandLine(cmdLine));
                if (result.VideoPath != null || result.YouTubeUrl != null)
                    return result;
            }
        }

        if (activation.Kind == ExtendedActivationKind.Launch && activation.Data is ILaunchActivatedEventArgs launchArgs)
        {
            var cmdLine = launchArgs.Arguments;
            if (!string.IsNullOrWhiteSpace(cmdLine))
            {
                var result = ParseTokens(SplitCommandLine(cmdLine));
                if (result.VideoPath != null || result.YouTubeUrl != null)
                    return result;
            }
        }

        if (!string.IsNullOrWhiteSpace(rawLaunchArgs))
        {
            var result = ParseTokens(SplitCommandLine(rawLaunchArgs));
            if (result.VideoPath != null || result.YouTubeUrl != null)
                return result;
        }

        var envArgs = Environment.GetCommandLineArgs();
        if (envArgs.Length > 1)
        {
            var result = ParseTokens(envArgs.Skip(1));
            if (result.VideoPath != null || result.YouTubeUrl != null)
                return result;
        }

        return (null, null);
    }

    public static (string? VideoPath, string? YouTubeUrl) ParseProtocolUri(Uri uri)
    {
        if (uri == null) return (null, null);
        try
        {
            if (!uri.Scheme.Equals("vidistudio", StringComparison.OrdinalIgnoreCase)) return (null, null);
            if (!uri.Host.Equals("share", StringComparison.OrdinalIgnoreCase)) return (null, null);

            string? kind = null;
            string? source = null;
            var query = uri.Query.TrimStart('?');
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var idx = part.IndexOf('=');
                if (idx < 0) continue;
                var key = Uri.UnescapeDataString(part.Substring(0, idx));
                var val = Uri.UnescapeDataString(part.Substring(idx + 1));
                if (key.Equals("kind", StringComparison.OrdinalIgnoreCase)) kind = val;
                else if (key.Equals("source", StringComparison.OrdinalIgnoreCase)) source = val;
            }

            if (kind == "video" && !string.IsNullOrWhiteSpace(source))
            {
                if (source.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(source, UriKind.Absolute, out var fileUri))
                    return (fileUri.LocalPath, null);
                return (source, null);
            }
            if (kind == "youtube" && SharedYouTubeLink.VideoId(source) != null)
            {
                return (null, source);
            }
        }
        catch { }
        return (null, null);
    }

    public static List<string> SplitCommandLine(string commandLine)
    {
        var args = new List<string>();
        if (string.IsNullOrWhiteSpace(commandLine)) return args;

        var sb = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < commandLine.Length; i++)
        {
            char c = commandLine[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (sb.Length > 0)
                {
                    args.Add(sb.ToString());
                    sb.Clear();
                }
            }
            else
            {
                sb.Append(c);
            }
        }
        if (sb.Length > 0)
        {
            args.Add(sb.ToString());
        }
        return args;
    }

    public static (string? VideoPath, string? YouTubeUrl) ParseTokens(IEnumerable<string> tokens)
    {
        var list = tokens.ToList();
        for (int i = 0; i < list.Count; i++)
        {
            var token = list[i].Trim();
            if (string.IsNullOrEmpty(token)) continue;

            if ((token.Equals("--video", StringComparison.OrdinalIgnoreCase) || token.Equals("-v", StringComparison.OrdinalIgnoreCase)) && i + 1 < list.Count)
            {
                return (CleanPath(list[i + 1]), null);
            }
            if ((token.Equals("--url", StringComparison.OrdinalIgnoreCase) || token.Equals("-u", StringComparison.OrdinalIgnoreCase)) && i + 1 < list.Count)
            {
                return (null, list[i + 1].Trim());
            }
            if (token.StartsWith("--video=", StringComparison.OrdinalIgnoreCase))
            {
                return (CleanPath(token.Substring(8)), null);
            }
            if (token.StartsWith("--url=", StringComparison.OrdinalIgnoreCase))
            {
                return (null, token.Substring(6).Trim());
            }
            if (token.StartsWith("vidistudio://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(token, UriKind.Absolute, out var uri))
            {
                var parsed = ParseProtocolUri(uri);
                if (parsed.VideoPath != null || parsed.YouTubeUrl != null) return parsed;
            }
            if (IsSupportedVideoFile(token))
            {
                return (CleanPath(token), null);
            }
            if (IsYouTubeUrl(token))
            {
                return (null, token);
            }
        }
        return (null, null);
    }

    private static string CleanPath(string raw)
    {
        var path = raw.Trim().Trim('"', '\'');
        try { return Path.GetFullPath(path); } catch { return path; }
    }

    private static bool IsSupportedVideoFile(string token)
    {
        var clean = token.Trim().Trim('"', '\'');
        try
        {
            var ext = Path.GetExtension(clean);
            return !string.IsNullOrEmpty(ext) && VideoExtensions.Contains(ext);
        }
        catch { return false; }
    }

    private static bool IsYouTubeUrl(string token)
    {
        var clean = token.Trim().Trim('"', '\'');
        return SharedYouTubeLink.VideoId(clean) != null;
    }

    private static async Task ReceiveShare(MainWindow window, ShareOperation share)
    {
        share.ReportStarted();
        try
        {
            if (share.Data.Contains(StandardDataFormats.StorageItems))
            {
                var items = await share.Data.GetStorageItemsAsync();
                if (items.Count != 1 || items[0] is not StorageFile file) { share.ReportError("Share one video file at a time."); return; }
                await window.OpenVideoFileAsync(file.Path);
                share.ReportDataRetrieved(); share.ReportCompleted();
            }
            else if (share.Data.Contains(StandardDataFormats.WebLink))
            {
                var uri = await share.Data.GetWebLinkAsync();
                if (SharedYouTubeLink.VideoId(uri.AbsoluteUri) == null) { share.ReportError(SharedYouTubeLink.InvalidMessage); return; }
                await window.OpenYouTubeUrlAsync(uri.AbsoluteUri);
                share.ReportDataRetrieved(); share.ReportCompleted();
            }
            else { share.ReportError("Share one video file or public YouTube link."); return; }
        }
        catch (Exception ex)
        {
            window.Model.Engine.Log(ex.ToString());
            share.ReportError("Import could not finish. Open Vidi Studio and check your settings.");
        }
    }
}
