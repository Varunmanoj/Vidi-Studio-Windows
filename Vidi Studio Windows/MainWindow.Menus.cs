using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Vidi_Studio_Windows.Services;
using Windows.System;

namespace Vidi_Studio_Windows;

public sealed partial class MainWindow
{
    // Stable IDs mirror StudioCommands / StudioShortcut on Mac. The parity
    // checker compares these menu trees with the actual Swift declarations.
    private readonly Dictionary<string, List<MenuFlyoutItem>> desktopMenuItems = new();
    private readonly List<(string Name, MenuFlyoutSubItem Item)> desktopMenuGroups = new();
    private readonly List<MenuFlyoutSubItem> projectLanguageMenus = new();
    private string projectLanguageMenuState = "";
    private readonly List<MenuFlyoutSubItem> savedResultMenus = new();
    private readonly List<MenuFlyoutSubItem> libraryLanguageMenus = new();
    private readonly List<MenuFlyoutSubItem> libraryAIProviderMenus = new();
    private string libraryLanguageMenuState = "";
    private readonly HashSet<MenuFlyoutItem> libraryOnlyMenuItems = new();
    private bool desktopEditorVisible;
    private bool? desktopPlaybackWasPlaying;
    private bool desktopPlaybackWasStarted;
    private static readonly (string Title, string[] Commands)[] ShortcutReferenceGroups =
    {
        ("Projects and Windows", new[] { "new-project", "open-cloud-videos", "youtube-browser", "open-project", "settings", "project-settings", "close-window", "help" }),
        ("Editor Navigation", new[] { "focus-search", "show-projects", "show-inspector", "project-list", "project-grid", "transcript", "summary", "descriptions", "ad-transcript", "ad-overview" }),
        ("Video Playback", new[] { "preview", "fullscreen", "play", "stop", "back", "forward", "jump-to-time", "narration" }),
        ("Transcript Overlay", new[] { "caption-cycle", "caption-off", "caption-transcript", "caption-ad-transcript" }),
        ("Summary Reading", new[] { "summary-play", "summary-pause", "summary-stop", "summary-previous-sentence", "summary-next-sentence", "summary-previous-paragraph", "summary-next-paragraph", "summary-zoom-in", "summary-zoom-out", "summary-zoom-reset" }),
        ("Segment Editing", new[] { "segment-edit-mode", "reanalyze-selection", "add", "segment-select-all", "segment-deselect-all", "segment-edit-selected", "segment-delete-selected", "follow", "undo", "redo" }),
        ("Generation and Narration", new[] { "analyze", "transcribe", "generate-summary", "generate-ad-cues", "synthesize-tts", "delete-narration" }),
        ("Import and Export", new[] { "import-assets", "import-transcript", "import-summary", "import-descriptions", "export" }),
        ("YouTube Browser", new[] { "youtube-accounts", "youtube-open-editor", "youtube-open-browser", "youtube-refresh-list", "youtube-load-videos", "youtube-load-playlists" })
    };

    internal IEnumerable<(string Title, IEnumerable<(string Label, string Shortcut)> Rows)> DesktopShortcutReference =>
        ShortcutReferenceGroups.Select(group => (group.Title, group.Commands.Select(id => (ShortcutReferenceTitle(id), DesktopShortcuts[id].Text))));

    private static readonly (VirtualKey Key, VirtualKeyModifiers Modifiers, string Command)[] DesktopShortcutAliases =
    {
        ((VirtualKey)187, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "summary-zoom-in"),
        (VirtualKey.Add, VirtualKeyModifiers.Control, "summary-zoom-in"),
        (VirtualKey.Subtract, VirtualKeyModifiers.Control, "summary-zoom-out")
    };

    internal static string? ShortcutReferenceKey(VirtualKey key, VirtualKeyModifiers modifiers)
    {
        foreach (var shortcut in DesktopShortcuts.Values)
            if (shortcut.Key == key && shortcut.Modifiers == modifiers) return shortcut.Text;
        foreach (var alias in DesktopShortcutAliases)
            if (alias.Key == key && alias.Modifiers == modifiers) return DesktopShortcuts[alias.Command].Text;
        return key == VirtualKey.F11 && modifiers == VirtualKeyModifiers.None ? DesktopShortcuts["fullscreen"].Text : null;
    }

    private string ShortcutReferenceTitle(string id) => id switch
    {
        "transcribe" => "Generate or Regenerate Transcript…",
        "generate-summary" => "Generate or Regenerate Summary…",
        "generate-ad-cues" => "Generate or Regenerate Audio Descriptions…",
        "synthesize-tts" => "Generate or Regenerate All AD Audio…",
        _ => DesktopCommandTitle(id)
    };
    /// <summary>Current window appearance, shared with companion windows such as Help.</summary>
    internal ElementTheme CurrentTheme => Root.ActualTheme;

    private void BuildMenus()
    {
        MenuFlyoutItem Command(string id, bool libraryOnly = false)
        {
            MenuFlyoutItem item = id is "use-youtube-player" or "use-local-video-player" or "play-original-video" or "play-smaller-ai-copy"
                ? new ToggleMenuFlyoutItem() : new MenuFlyoutItem();
            item.Tag = id; item.Text = DesktopCommandTitle(id); item.Icon = DesktopCommandIcon(id);
            if (DesktopShortcuts.TryGetValue(id, out var shortcut)) item.KeyboardAcceleratorTextOverride = shortcut.Text;
            item.Click += async (_, _) =>
            {
                if (!CanRunDesktopCommand(id)) return;
                try { await RunDesktopCommandAsync(id); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { await ShowError(ex); }
                finally { if (item is ToggleMenuFlyoutItem) UpdateDesktopMenuStates(); }
            };
            if (!desktopMenuItems.TryGetValue(id, out var items)) desktopMenuItems[id] = items = new();
            items.Add(item);
            if (libraryOnly) libraryOnlyMenuItems.Add(item);
            return item;
        }
        const string manageAICopy = "regenerate-ai-copy";
        var inspectorAICopyMenu = Views.MenuAccessKeys.Create();
        inspectorAICopyMenu.Items.Add(Command(manageAICopy));
        inspectorAICopyMenu.Opening += (_, _) => UpdateDesktopMenuStates();
        AICopySection.ContextFlyout = inspectorAICopyMenu;
        InspectorManageAICopyButton.Click += async (_, _) =>
        {
            try { await RunDesktopCommandAsync(manageAICopy); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { await ShowError(ex); }
        };
        var playerMenu = Views.MenuAccessKeys.Create();
        playerMenu.Items.Add(Command("copy-to"));
        playerMenu.Items.Add(Command("project-settings"));
        playerMenu.Items.Add(Separator());
        playerMenu.Items.Add(Command("play-original-video"));
        playerMenu.Items.Add(Command("play-smaller-ai-copy"));
        playerMenu.Items.Add(Separator());
        playerMenu.Items.Add(Command("regenerate-ai-copy"));
        playerMenu.Items.Add(Separator());
        playerMenu.Items.Add(Command("use-youtube-player"));
        playerMenu.Items.Add(Command("use-local-video-player"));
        PreviewPanel.ContextFlyout = playerMenu;
        playerMenu.Opening += (_, _) => UpdatePreviewContextMenu(playerMenu);
        // WebView2 can handle the pointer event before the preview receives a context request.
        YouTubePlayer.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, args) =>
        {
            var pointer = args.GetCurrentPoint(PreviewPanel);
            if (pointer.Properties.PointerUpdateKind != Microsoft.UI.Input.PointerUpdateKind.RightButtonReleased) return;
            args.Handled = true;
            playerMenu.ShowAt(PreviewPanel, pointer.Position);
        }), handledEventsToo: true);
        static MenuFlyoutSeparator Separator() => new();
        MenuFlyoutSubItem Submenu(string title, params MenuFlyoutItemBase[] entries)
        {
            var group = new MenuFlyoutSubItem { Text = title, Icon = DesktopCommandIcon(title) };
            foreach (var entry in entries) group.Items.Add(entry);
            desktopMenuGroups.Add((title, group));
            return group;
        }
        MenuBarItem Menu(string title, params MenuFlyoutItemBase[] entries)
        {
            var menu = new MenuBarItem { Title = title };
            foreach (var entry in entries) menu.Items.Add(entry);
            menu.PointerEntered += (_, _) => UpdateDesktopMenuStates();
            menu.GettingFocus += (_, _) => UpdateDesktopMenuStates();
            return menu;
        }
        MenuBarItem[] Layout() => new[]
        {
            Menu("File",
                Command("new-project"), Command("new-youtube-project"), Command("new-cloud-project"), Separator(),
                Command("open-cloud-videos"), Command("gemini-files-browser"), Command("youtube-browser"), Separator(),
                Command("open-project"), Command("open-gallery-window", libraryOnly: true), Command("youtube-open-browser"),
                Separator(), Command("export"), Separator(),
                Command("delete-project"), Command("delete-content"), Separator(), Command("remove-from-list"), Separator(), Command("open-editor-window"), Command("settings"), Command("project-settings"), Command("close-window")),
            Menu("Edit", Command("focus-search"), Command("clear-search"), Command("open-search-result"), Separator(), Command("rename-project", libraryOnly: true),
                Command("copy-to"), Command("segment-edit-mode"), Separator(),
                Command("segment-select-all"), Command("segment-deselect-all"), Separator(),
                Command("segment-one-edit"), Command("segment-one-play"), Command("segment-one-skip"), Command("segment-one-synthesize"), Command("segment-one-rewrite"), Command("segment-one-import-audio"), Command("segment-one-delete-audio"), Command("segment-one-reanalyze"), Command("segment-delete-selected")),
            Menu("View",
                Command("projects-filter-dialog", libraryOnly: true),
                Submenu("Filter Projects by Source", Command("projects-source-all"), Command("projects-source-local"), Command("projects-source-youtube"), Command("projects-source-cloud")),
                LibraryLanguageMenu(),
                LibraryAIProviderMenu(),
                Submenu("Sort Projects", Command("projects-sort-opened"), Command("projects-sort-name"), Command("projects-sort-duration"), Command("projects-sort-type")),
                Command("projects-reset-filters"), Separator(),
                Submenu("Editor Sections", Command("transcript"), Command("summary"), Command("descriptions"), Command("ad-transcript"), Command("ad-overview")), Separator(),
                ProjectLanguageMenu(), Separator(), SavedResultsMenu(), Separator(),
                Command("preview"),
                Submenu("Video Player", Command("play-original-video"), Command("play-smaller-ai-copy"), Separator(), Command("regenerate-ai-copy"), Command("use-youtube-player"), Command("use-local-video-player"), Separator(), Command("choose-playback-video"), Command("remove-playback-video")),
                Command("fullscreen"),
                Command("toggle-timeline"), Command("toggle-thumbnail-images"),
                Command("summary-zoom-in"), Command("summary-zoom-out"), Command("summary-zoom-reset"), Command("filter-segments"), Command("clear-segment-filter"),
                Submenu("Sort Segments", Command("clear-segment-sort"), Command("sort-segments"), Separator(), Command("sort-start"), Command("sort-duration-asc"), Command("sort-duration-desc"), Command("sort-origin")), Separator(),
                Command("show-projects"), Command("show-inspector"), Separator(),
                Command("project-list"), Command("project-grid")),
            Menu("Playback", Submenu("Segment Narration", Command("segment-one-preview"), Command("segment-one-preview-stop")), Separator(),
                Command("preview"), Command("fullscreen"), Command("play"), Command("stop"),
                Command("back"), Command("forward"), Command("jump-to-time"), Command("narration"), Separator(),
                Submenu("Transcript Overlay", Command("caption-cycle"), Separator(),
                    Command("caption-off"), Command("caption-transcript"), Command("caption-ad-transcript")), Separator(),
                Submenu("Summary Reading", Command("summary-play"), Command("summary-pause"), Command("summary-stop"), Separator(),
                    Command("summary-previous-sentence"), Command("summary-next-sentence"),
                    Command("summary-previous-paragraph"), Command("summary-next-paragraph"), Separator(),
                    Command("summary-from-start"), Command("summary-from-selection"), Command("summary-read-selection"))),
            Menu("Project",
                Submenu("Cloud Storage", Command("cloud-upload"), Command("cloud-open"), Command("cloud-rename"), Command("cloud-remove")),
                Command("open-selected-project"), Separator(),
                Submenu("Original Video", Command("open-original-video-file"), Command("reveal-original-video-file")),
                Submenu("Smaller AI Copy", Command("open-ai-copy-file"), Command("reveal-ai-copy-file")),
                Command("show-in-finder"), Command("regenerate-ai-copy"), Command("language-results"),
                Submenu("Editor Sections", Command("transcript"), Command("summary"), Command("descriptions"), Command("ad-transcript"), Command("ad-overview")),
                Submenu("Segments", Command("segment-edit-mode"), Command("add"), Separator(), Command("reanalyze-selection"),
                    Command("segment-select-all"), Command("segment-deselect-all"), Command("segment-edit-selected"), Command("segment-delete-selected"), Separator(),
                    Command("follow"), Command("undo"), Command("redo")),
                Submenu("Analysis", Command("analyze"), Separator(), Command("prepare-video"), Command("transcribe"), Command("generate-summary"), Command("generate-ad-cues", libraryOnly: true)),
                Submenu("YouTube", Command("youtube-details"), Command("youtube-refresh"), Command("youtube-captions")),
                Submenu("Narration",
                    Submenu("AD Segment Generation", Command("generate-ad-cues"), Separator(), Command("delete-descriptions")),
                    Submenu("Narration Audio", Command("synthesize-tts"), Command("synthesize-changed"), Command("review-narration-issues"), Command("review-narration-voices"), Separator(), Command("delete-narration"))),
                Command("delete-current"), Separator(),
                Submenu("Import", Command("import-transcript"), Command("import-summary"), Command("import-descriptions"), Command("import-original-audio"), Command("remove-original-audio"), Command("choose-playback-video"), Command("remove-playback-video"), Command("import-ad-audio"), Separator(), Command("import-assets")),
                Command("open-configuration"),
                Separator(), Command("rename-project"), Command("trash-project")),
            Menu("YouTube", Command("youtube-browser"), Command("youtube-accounts"), Separator(), Command("youtube-list"), Command("youtube-table"), Separator(), Command("youtube-open-editor"), Command("youtube-open-direct"), Command("youtube-open-browser"), Command("youtube-open-studio"), Command("youtube-project-open-studio"), Separator(), Command("youtube-refresh-list"), Command("youtube-load-videos"), Command("youtube-load-playlists")),
            Menu("Help", Command("help"), Command("website"), Command("about"))
        };
        galleryMenus.AddRange(Layout());
        editorMenus.AddRange(Layout());
        videoPlayMenuItem = desktopMenuItems["play"].Last();
        foreach (var (id, shortcut) in DesktopShortcuts)
            AddShortcut(shortcut.Key, shortcut.Modifiers, async (_, _) =>
            {
                if (!CanRunDesktopCommand(id)) return;
                try { await RunDesktopCommandAsync(id); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { await ShowError(ex); }
            }, () => CanRunDesktopCommand(id));
        foreach (var (key, modifiers, command) in DesktopShortcutAliases)
            AddShortcut(key, modifiers, async (_, _) => await RunDesktopCommandAsync(command), () => CanRunDesktopCommand(command));
        AddShortcut(VirtualKey.F11, VirtualKeyModifiers.None, (_, _) => FullScreen_Click(this, new RoutedEventArgs()));
        GalleryGrid.SelectionChanged += (_, _) => UpdateDesktopMenuStates();
        GalleryList.SelectionChanged += (_, _) => UpdateDesktopMenuStates();
        ProjectList.SelectionChanged += (_, _) => { UpdateDesktopMenuStates(); UpdateEditorProjectButtons(); };
        ProjectGrid.SelectionChanged += (_, _) => { UpdateDesktopMenuStates(); UpdateEditorProjectButtons(); };
        Segments.SelectionChanged += (_, _) => { UpdateDesktopMenuStates(); UpdateBulkActionState(); };
        Narration.Toggled += (_, _) => UpdateDesktopMenuStates();
        Follow.Toggled += (_, _) => UpdateDesktopMenuStates();
        InitializeMenuAccessKeys();
        UpdateMenuBar(false);
    }

    private Control? menuReturnFocus;
    private bool altOnlyPress;
    private bool menuAccessWasActive;

    private void InitializeMenuAccessKeys()
    {
        var f10 = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = VirtualKey.F10 };
        f10.Invoked += (_, args) => { ToggleMenuAccess(); args.Handled = true; };
        Root.KeyboardAccelerators.Add(f10);
        Root.AddHandler(UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler((_, args) =>
        {
            if (args.Key == VirtualKey.Menu)
            {
                if (!args.KeyStatus.WasKeyDown) { altOnlyPress = true; menuAccessWasActive = Microsoft.UI.Xaml.Input.AccessKeyManager.IsDisplayModeEnabled; }
            }
            else
            {
                altOnlyPress = false;
                if (args.Key == VirtualKey.Escape && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot) is MenuBarItem)
                { LeaveMenuAccess(); args.Handled = true; }
            }
        }), true);
        Root.AddHandler(UIElement.KeyUpEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler((_, args) =>
        {
            if (args.Key != VirtualKey.Menu || !altOnlyPress) return;
            altOnlyPress = false;
            if (menuAccessWasActive) LeaveMenuAccess(); else EnterMenuAccess();
        }), true);
    }

    private void ToggleMenuAccess()
    {
        if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot) is MenuBarItem) LeaveMenuAccess();
        else EnterMenuAccess();
    }

    private void EnterMenuAccess()
    {
        if (MainMenu.Visibility != Visibility.Visible || MainMenu.Items.FirstOrDefault(item => item.IsEnabled && item.Visibility == Visibility.Visible) is not { } first) return;
        var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot) as Control;
        if (focused is not MenuBarItem) menuReturnFocus = focused;
        UpdateDesktopMenuStates();
        first.Focus(FocusState.Keyboard);
        Microsoft.UI.Xaml.Input.AccessKeyManager.EnterDisplayMode(Root.XamlRoot);
    }

    private void LeaveMenuAccess()
    {
        Microsoft.UI.Xaml.Input.AccessKeyManager.ExitDisplayMode();
        if (menuReturnFocus is { IsLoaded: true, IsEnabled: true, Visibility: Visibility.Visible } previous) previous.Focus(FocusState.Keyboard);
        menuReturnFocus = null;
    }

    private static void AssignMenuAccessKeys(IEnumerable<MenuFlyoutItemBase> entries) => Views.MenuAccessKeys.Assign(entries);

    // Command -> Ctrl; Option -> Alt. Mac's extra Control modifier and the
    // Windows-reserved Ctrl+Alt+Delete need the documented native substitutions.
    private static readonly Dictionary<string, (VirtualKey Key, VirtualKeyModifiers Modifiers, string Text)> DesktopShortcuts = new()
    {
        ["new-project"] = (VirtualKey.N, VirtualKeyModifiers.Control, "Ctrl+N"),
        ["open-cloud-videos"] = (VirtualKey.G, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+G"),
        ["youtube-browser"] = (VirtualKey.Y, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+Y"),
        ["open-project"] = (VirtualKey.O, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+O"),
        ["export"] = (VirtualKey.E, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+E"),
        ["settings"] = ((VirtualKey)188, VirtualKeyModifiers.Control, "Ctrl+,"),
        ["project-settings"] = ((VirtualKey)188, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+,"),
        ["close-window"] = (VirtualKey.W, VirtualKeyModifiers.Control, "Ctrl+W"),
        ["help"] = (VirtualKey.F1, VirtualKeyModifiers.None, "F1"),
        ["preview"] = (VirtualKey.V, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+V"),
        ["show-projects"] = (VirtualKey.B, VirtualKeyModifiers.Control, "Ctrl+B"),
        ["show-inspector"] = (VirtualKey.B, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+B"),
        ["project-list"] = (VirtualKey.Number1, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+1"),
        ["project-grid"] = (VirtualKey.Number2, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+2"),
        ["fullscreen"] = (VirtualKey.F, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+F"),
        ["play"] = (VirtualKey.Space, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+Space"),
        ["stop"] = ((VirtualKey)190, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+Period"),
        ["back"] = (VirtualKey.Left, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+Left"),
        ["forward"] = (VirtualKey.Right, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+Right"),
        ["jump-to-time"] = (VirtualKey.J, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+J"),
        ["narration"] = (VirtualKey.D, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+D"),
        ["caption-cycle"] = (VirtualKey.C, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+C"),
        ["caption-off"] = (VirtualKey.Number0, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, "Ctrl+Alt+Shift+0"),
        ["caption-transcript"] = (VirtualKey.Number1, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, "Ctrl+Alt+Shift+1"),
        ["caption-ad-transcript"] = (VirtualKey.Number2, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, "Ctrl+Alt+Shift+2"),
        ["transcript"] = (VirtualKey.Number1, VirtualKeyModifiers.Control, "Ctrl+1"),
        ["summary"] = (VirtualKey.Number2, VirtualKeyModifiers.Control, "Ctrl+2"),
        ["descriptions"] = (VirtualKey.Number3, VirtualKeyModifiers.Control, "Ctrl+3"),
        ["ad-transcript"] = (VirtualKey.Number4, VirtualKeyModifiers.Control, "Ctrl+4"),
        ["ad-overview"] = (VirtualKey.Number5, VirtualKeyModifiers.Control, "Ctrl+5"),
        ["segment-edit-mode"] = (VirtualKey.E, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+E"),
        ["reanalyze-selection"] = (VirtualKey.R, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+R"),
        ["add"] = (VirtualKey.N, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+N"),
        ["segment-select-all"] = (VirtualKey.A, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+A"),
        ["segment-deselect-all"] = (VirtualKey.U, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, "Ctrl+Alt+Shift+U"),
        ["segment-edit-selected"] = (VirtualKey.Enter, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+Enter"),
        ["segment-delete-selected"] = (VirtualKey.Delete, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+Delete"),
        ["focus-search"] = (VirtualKey.F, VirtualKeyModifiers.Control, "Ctrl+F"),
        ["follow"] = (VirtualKey.F, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+F"),
        ["delete-narration"] = (VirtualKey.Back, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+Backspace"),
        ["summary-zoom-in"] = ((VirtualKey)187, VirtualKeyModifiers.Control, "Ctrl+="),
        ["summary-zoom-out"] = ((VirtualKey)189, VirtualKeyModifiers.Control, "Ctrl+-"),
        ["summary-zoom-reset"] = (VirtualKey.Number0, VirtualKeyModifiers.Control, "Ctrl+0"),
        ["summary-play"] = (VirtualKey.P, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+P"),
        ["summary-pause"] = (VirtualKey.P, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+P"),
        ["summary-stop"] = (VirtualKey.S, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+S"),
        ["summary-previous-sentence"] = ((VirtualKey)219, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+["),
        ["summary-next-sentence"] = ((VirtualKey)221, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+]"),
        ["summary-previous-paragraph"] = ((VirtualKey)219, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+["),
        ["summary-next-paragraph"] = ((VirtualKey)221, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+]"),
        ["undo"] = (VirtualKey.Z, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+Z"),
        ["redo"] = (VirtualKey.Z, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, "Ctrl+Alt+Shift+Z"),
        ["analyze"] = (VirtualKey.A, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, "Ctrl+Alt+Shift+A"),
        ["transcribe"] = (VirtualKey.T, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, "Ctrl+Alt+Shift+T"),
        ["generate-summary"] = (VirtualKey.S, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, "Ctrl+Alt+Shift+S"),
        ["generate-ad-cues"] = (VirtualKey.D, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, "Ctrl+Alt+Shift+D"),
        ["synthesize-tts"] = (VirtualKey.N, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, "Ctrl+Alt+Shift+N"),
        ["import-transcript"] = (VirtualKey.I, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+I"),
        ["import-summary"] = (VirtualKey.M, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+M"),
        ["import-descriptions"] = (VirtualKey.D, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+D"),
        ["youtube-accounts"] = (VirtualKey.Y, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, "Ctrl+Alt+Shift+Y"),
        ["youtube-open-editor"] = (VirtualKey.Enter, VirtualKeyModifiers.Control, "Ctrl+Enter"),
        ["youtube-open-browser"] = (VirtualKey.Enter, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "Ctrl+Shift+Enter"),
        ["youtube-refresh-list"] = (VirtualKey.R, VirtualKeyModifiers.Control, "Ctrl+R"),
        ["youtube-load-videos"] = (VirtualKey.L, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, "Ctrl+Alt+L"),
        ["youtube-load-playlists"] = (VirtualKey.L, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, "Ctrl+Alt+Shift+L"),
        ["import-assets"] = (VirtualKey.I, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, "Ctrl+Alt+Shift+I")
    };

    private static string ShortcutTooltip(string command, string label) =>
        DesktopShortcuts.TryGetValue(command, out var binding) ? $"{label} ({binding.Text})" : label;

    private static void SetShortcutTooltip(FrameworkElement control, string? command, string label)
    {
        var shortcut = command == null ? null : DesktopShortcuts[command].Text;
        ToolTipService.SetToolTip(control, shortcut == null ? label : $"{label} ({shortcut})");
        AutomationProperties.SetAcceleratorKey(control, shortcut ?? "");
    }

    private void InitializeEditorShortcutTooltips()
    {
        foreach (var (control, command, label) in new (FrameworkElement, string, string)[] {
            (VideoRewindButton, "back", "Rewind five seconds"),
            (VideoForwardButton, "forward", "Forward five seconds"),
            (VideoStopButton, "stop", "Stop video"),
            (FullScreenVideoButton, "fullscreen", "View video full screen. Press Esc to return."),
            (Follow, "follow", "Follow active segment"),
            (InspectorSettingsButton, "settings", "Settings"),
            (EditorImportAssetsButton, "import-assets", "Import existing assets"),
            (BulkImportAssetsButton, "import-assets", "Import existing assets"),
            (SegmentEditSelectedButton, "segment-edit-selected", "Edit selected segments"),
            (SegmentDeleteSelectedButton, "segment-delete-selected", "Delete selected segments"),
            (SummaryStopButton, "summary-stop", "Stop summary reading"),
            (SummaryPreviousSentenceButton, "summary-previous-sentence", "Previous summary sentence"),
            (SummaryNextSentenceButton, "summary-next-sentence", "Next summary sentence"),
            (SummaryPreviousParagraphButton, "summary-previous-paragraph", "Previous summary paragraph"),
            (SummaryNextParagraphButton, "summary-next-paragraph", "Next summary paragraph"),
            (SummaryZoomInButton, "summary-zoom-in", "Zoom in"),
            (SummaryZoomOutButton, "summary-zoom-out", "Zoom out"),
            (SummaryZoomResetButton, "summary-zoom-reset", "Actual size (100%)")
        })
            SetShortcutTooltip(control, command, label);
    }

    private MenuFlyoutSubItem LibraryLanguageMenu()
    {
        var menu = new MenuFlyoutSubItem { Text = "Filter Projects by Language", Tag = "projects-language-filter", Icon = new FontIcon { Glyph = "\uE8F2" } };
        libraryLanguageMenus.Add(menu);
        return menu;
    }

    private void RefreshLibraryLanguageMenus()
    {
        RefreshLanguageFilters();
        var state = desktopEditorVisible + "|" + Model.LanguageFilter + "|" + string.Join("|", Model.ProjectFilterLanguages.Select(language => language.Id + ":" + language.Title));
        if (state == libraryLanguageMenuState) return;
        libraryLanguageMenuState = state;
        foreach (var menu in libraryLanguageMenus)
        {
            menu.Visibility = desktopEditorVisible ? Visibility.Collapsed : Visibility.Visible;
            menu.Items.Clear();
            foreach (var language in new[] { new Models.OutputLanguage("all", "All Languages") }.Concat(Model.ProjectFilterLanguages))
            {
                var item = new ToggleMenuFlyoutItem { Text = language.Title, IsChecked = Model.LanguageFilter == language.Id, Icon = new FontIcon { Glyph = "\uE8F2" } };
                item.Click += (_, _) => {
                    if (desktopEditorVisible) return;
                    if (language.Id != "all" && !Model.ProjectFilterLanguages.Any(option => option.Id == language.Id)) return;
                    ApplyGalleryFilters(gallerySourceFilter, language.Id, Model.AIProviderFilter);
                };
                menu.Items.Add(item);
            }
        }
    }

    private MenuFlyoutSubItem LibraryAIProviderMenu()
    {
        var menu = new MenuFlyoutSubItem
        {
            Text = "Filter Projects by AI Provider", Tag = "projects-ai-provider-filter",
            Icon = Views.MenuIcons.Create("Filter Projects by AI Provider")
        };
        libraryAIProviderMenus.Add(menu);
        return menu;
    }

    private void RefreshLibraryAIProviderMenus()
    {
        foreach (var menu in libraryAIProviderMenus)
        {
            menu.Visibility = desktopEditorVisible ? Visibility.Collapsed : Visibility.Visible;
            if (!menu.Items.Select(item => item.Tag as string).SequenceEqual(Model.ProjectFilterAIProviders))
            {
                menu.Items.Clear();
                foreach (var option in Model.ProjectFilterAIProviders)
                {
                    var title = Models.SavedAIProcessing.ProviderTitle(option);
                    var item = new ToggleMenuFlyoutItem { Text = title, Tag = option, Icon = Views.MenuIcons.Create(title) };
                    item.Click += (_, _) =>
                    {
                        if (desktopEditorVisible || !Model.ProjectFilterAIProviders.Contains(option)) return;
                        if (Model.AIProviderFilter != option)
                            ApplyGalleryFilters(gallerySourceFilter, Model.LanguageFilter, option);
                        else RefreshLibraryAIProviderMenus();
                    };
                    menu.Items.Add(item);
                }
                AssignMenuAccessKeys(menu.Items);
            }
            foreach (var item in menu.Items.OfType<ToggleMenuFlyoutItem>())
                item.IsChecked = item.Tag as string == Model.AIProviderFilter;
        }
    }

    private MenuFlyoutSubItem ProjectLanguageMenu()
    {
        var menu = new MenuFlyoutSubItem { Text = "Project Language", Tag = "project-language", Icon = new FontIcon { Glyph = "\uE8F2" } };
        projectLanguageMenus.Add(menu);
        return menu;
    }

    private string SavedResultsMenuTitle => Section.SelectedIndex switch {
        0 => "Transcript Saved Results", 1 => "Summary Saved Results", 2 or 4 => "Description Saved Results",
        3 => "AD Transcript Saved Results", _ => "Saved Results"
    };

    private MenuFlyoutSubItem SavedResultsMenu()
    {
        var menu = new MenuFlyoutSubItem { Text = SavedResultsMenuTitle, Tag = "saved-results", Icon = new FontIcon { Glyph = "\uE8A5" } };
        savedResultMenus.Add(menu);
        return menu;
    }

    private void RefreshSavedResultMenus()
    {
        var project = Model.Project;
        var enabled = CanRunDesktopCommand("saved-results");
        foreach (var menu in savedResultMenus) {
            menu.Text = SavedResultsMenuTitle; menu.IsEnabled = enabled; menu.Items.Clear();
            if (project == null) continue;
            foreach (var kind in CurrentLanguageKinds) {
                foreach (var result in project.SavedResults.Where(r => r.Kind == kind && r.Language == project.SelectedLanguage).OrderByDescending(r => r.CreatedAt)) {
                    var item = new ToggleMenuFlyoutItem { Text = (CurrentLanguageKinds.Length > 1 ? Models.LanguageResult.KindTitle(kind) + " · " : "") + SavedResultOptions.AccessibleName(result, project, false), Tag = "saved-result-" + result.Id,
                        Icon = SavedResultOptions.MenuIcon(result, project, project.ActiveResultID(kind) == result.Id),
                        IsChecked = project.ActiveResultID(kind) == result.Id, IsEnabled = enabled };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, (CurrentLanguageKinds.Length > 1 ? Models.LanguageResult.KindTitle(kind) + ", " : "") + SavedResultOptions.AccessibleName(result, project, item.IsChecked));
                    item.Click += async (_, _) => {
                        item.IsChecked = Model.Project?.ActiveResultID(kind) == result.Id;
                        if (!CanRunDesktopCommand("saved-results") || Model.Project?.Id != project.Id || !CurrentLanguageKinds.Contains(kind) || Model.Project.SelectedLanguage != result.Language || !Model.Project.SavedResults.Any(r => r.Id == result.Id) || item.IsChecked) return;
                        await RunLanguageActionAsync("select-result", new[] { "--result-id", result.Id });
                    };
                    menu.Items.Add(item);
                }
            }
        }
    }

    private void RefreshProjectLanguageMenus()
    {
        var project = Model.Project;
        var enabled = CanRunDesktopCommand("project-language");
        var choices = Models.OutputLanguage.Options.Where(v => project?.AvailableViewingLanguages.Contains(v.Id) == true)
            .Select(v => new Models.OutputLanguage(v.Id, project!.ViewingLanguageTitle(v.Id))).ToList();
        var state = (project?.Id ?? "") + "|" + (project?.SelectedLanguage ?? "") + "|" + enabled + "|" + string.Join("|", choices.Select(v => v.Id + ":" + v.Title));
        if (state == projectLanguageMenuState) return;
        projectLanguageMenuState = state;
        foreach (var menu in projectLanguageMenus) {
            menu.IsEnabled = enabled; menu.Items.Clear();
            foreach (var choice in choices) {
                var projectID = project!.Id;
                var item = new ToggleMenuFlyoutItem { Text = choice.Title, Tag = "project-language-" + choice.Id, IsChecked = choice.Id == project.SelectedLanguage, IsEnabled = enabled, Icon = new FontIcon { Glyph = "\uE8F2" } };
                item.Click += async (_, _) => {
                    item.IsChecked = Model.Project?.SelectedLanguage == choice.Id;
                    if (!CanRunDesktopCommand("project-language") || Model.Project?.Id != projectID || !Model.Project.AvailableViewingLanguages.Contains(choice.Id) || Model.Project.SelectedLanguage == choice.Id) return;
                    await RunLanguageActionAsync("select-language", new[] { "--language", choice.Id });
                };
                menu.Items.Add(item);
            }
        }
    }

    private void UpdateMenuBar(bool editor)
    {
        desktopEditorVisible = editor;
        MainMenu.Items.Clear();
        foreach (var menu in editor ? editorMenus : galleryMenus)
        {
            menu.AccessKey = menu.Title switch { "File" => "F", "Edit" => "E", "View" => "V", "Playback" => "L", "Project" => "P", "YouTube" => "Y", "Help" => "H", _ => "" };
            AssignMenuAccessKeys(menu.Items);
            MainMenu.Items.Add(menu);
        }
        UpdateDesktopMenuStates();
    }

    private void UpdateMenuKeyStates(bool hasKey) => UpdateDesktopMenuStates();

    private void UpdateDesktopPlaybackState()
    {
        var playing = IsVideoPlaying();
        if (desktopPlaybackWasPlaying == playing && desktopPlaybackWasStarted == videoPlaybackStarted) return;
        desktopPlaybackWasPlaying = playing;
        desktopPlaybackWasStarted = videoPlaybackStarted;
        UpdateDesktopMenuStates();
    }

    private static bool SameMenuIcon(IconElement? current, IconElement next)
    {
        return current is FontIcon previous && next is FontIcon candidate && previous.Glyph == candidate.Glyph &&
            previous.FontFamily.Source == candidate.FontFamily.Source && previous.FontSize == candidate.FontSize;
    }

    private void UpdateDesktopMenuStates()
    {
        if (windowClosed) return;
        RefreshLibraryLanguageMenus();
        RefreshLibraryAIProviderMenus();
        GalleryFilterProjects.IsEnabled = CanRunDesktopCommand("projects-filter-dialog");
        RefreshProjectLanguageMenus();
        RefreshSavedResultMenus();
        foreach (var (_, group) in desktopMenuGroups.Where(entry => entry.Name == "Video Player"))
        {
            group.Visibility = desktopEditorVisible && (Model.Project?.IsYouTube == true || Model.Project?.AnalysisCopy != null) ? Visibility.Visible : Visibility.Collapsed;
            group.IsEnabled = Model.Project is { } project && (CanChangeYouTubePlayback(project) || (Model.Idle && project.AnalysisCopy != null));
        }
        foreach (var (id, items) in desktopMenuItems)
            foreach (var item in items)
            {
                var title = id == "focus-search" && !desktopEditorVisible ? "Search Projects…" : DesktopCommandTitle(id);
                if (item.Text != title) item.Text = title;
                var nextIcon = DesktopCommandIcon(id);
                if (!SameMenuIcon(item.Icon, nextIcon)) item.Icon = nextIcon;
                var enabled = CanRunDesktopCommand(id);
                if (item.IsEnabled != enabled) item.IsEnabled = enabled;
                if (item is ToggleMenuFlyoutItem choice)
                    choice.IsChecked = id switch
                    {
                        "play-original-video" => Model.Project is { HasLocalSource: true, UsesAnalysisCopyForPlayback: false },
                        "play-smaller-ai-copy" => Model.Project?.UsesAnalysisCopyForPlayback == true,
                        "use-youtube-player" => Model.Project?.UsesYouTubePlayer == true,
                        _ => Model.Project?.ActiveLocalYouTubePlaybackPath != null
                    };
                item.Visibility = (libraryOnlyMenuItems.Contains(item) ? !desktopEditorVisible : LibraryCommandVisible(id)) ? Visibility.Visible : Visibility.Collapsed;
                if (libraryOnlyMenuItems.Contains(item) && !LibraryCommandVisible(id)) item.Visibility = Visibility.Collapsed;
                if (id == "open-configuration" && !Model.Settings.GetBool("developerMode")) item.Visibility = Visibility.Collapsed;
            }
        var copyTitle = DesktopCommandTitle("regenerate-ai-copy");
        InspectorManageAICopyLabel.Text = copyTitle;
        AutomationProperties.SetName(InspectorManageAICopyButton, copyTitle);
        ToolTipService.SetToolTip(InspectorManageAICopyButton, copyTitle);
        InspectorManageAICopyButton.Visibility = Model.Project is { } copyProject && ShowAnalysisCopyAction(copyProject)
            ? Visibility.Visible : Visibility.Collapsed;
        InspectorManageAICopyButton.IsEnabled = CanRunDesktopCommand("regenerate-ai-copy");
        if (originalVideoInformationButton != null) originalVideoInformationButton.IsEnabled = CanRunDesktopCommand("open-original-video-file");
        if (analysisCopyInformationButton != null) analysisCopyInformationButton.IsEnabled = CanRunDesktopCommand("open-ai-copy-file");
        InspectorOpenConfigurationButton.Visibility = Model.Settings.GetBool("developerMode") ? Visibility.Visible : Visibility.Collapsed;
        InspectorOpenConfigurationButton.IsEnabled = CanRunDesktopCommand("open-configuration");
        if (RenameProjectTitleButton != null)
        {
            RenameProjectTitleButton.Visibility = desktopEditorVisible ? Visibility.Visible : Visibility.Collapsed;
            RenameProjectTitleButton.IsEnabled = CanRunDesktopCommand("rename-project");
        }
        if (EditorImportAssetsButton != null) EditorImportAssetsButton.IsEnabled = CanRunDesktopCommand("import-assets");
        if (TopInspectorToggle != null)
        {
            TopInspectorToggle.Visibility = desktopEditorVisible ? Visibility.Visible : Visibility.Collapsed;
            TopInspectorToggle.IsEnabled = CanRunDesktopCommand("show-inspector");
            SyncPanelVisibilityToggles();
        }
        foreach (var id in new[] { "summary-zoom-in", "summary-zoom-out", "summary-zoom-reset" })
            foreach (var item in desktopMenuItems.TryGetValue(id, out var zoomItems) ? zoomItems : new List<MenuFlyoutItem>())
                item.Visibility = desktopEditorVisible && Section.SelectedIndex == 1 && !summaryEditMode ? Visibility.Visible : Visibility.Collapsed;
        UpdateSummaryZoomControls();
        var timedSection = desktopEditorVisible && Section.SelectedIndex is 0 or 2 or 3;
        foreach (var item in new[] { "filter-segments", "sort-segments" }.SelectMany(id => desktopMenuItems.TryGetValue(id, out var filterItems) ? filterItems : new List<MenuFlyoutItem>()))
            item.Visibility = timedSection ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in desktopMenuItems.TryGetValue("clear-segment-filter", out var clearFilterItems) ? clearFilterItems : new List<MenuFlyoutItem>())
            item.Visibility = timedSection && segmentFilter.IsActive ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in desktopMenuItems.TryGetValue("clear-segment-sort", out var clearSortItems) ? clearSortItems : new List<MenuFlyoutItem>())
            item.Visibility = timedSection && segmentSort != "start" ? Visibility.Visible : Visibility.Collapsed;
        ClearSegmentFilterButton.Visibility = timedSection && segmentFilter.IsActive ? Visibility.Visible : Visibility.Collapsed;
        ClearSegmentSortButton.Visibility = timedSection && segmentSort != "start" ? Visibility.Visible : Visibility.Collapsed;
        ClearSegmentFilterButton.IsEnabled = CanRunDesktopCommand("clear-segment-filter");
        ClearSegmentSortButton.IsEnabled = CanRunDesktopCommand("clear-segment-sort");
        foreach (var (name, group) in desktopMenuGroups)
        {
            if (name == "Video Player") continue;
            if (name is "Original Video" or "Smaller AI Copy")
            {
                var open = name == "Original Video" ? "open-original-video-file" : "open-ai-copy-file";
                group.Visibility = desktopEditorVisible && EditorCommandVisible(open) ? Visibility.Visible : Visibility.Collapsed;
                group.IsEnabled = CanRunDesktopCommand(open);
                continue;
            }
            group.IsEnabled = desktopEditorVisible && Model.Project != null && (Model.Idle || ((name is "Narration" or "Narration Audio") && Model.IsSynthesizingNarration));
            group.Visibility = desktopEditorVisible
                ? (name is "Filter Projects by Source" or "Sort Projects" ? Visibility.Collapsed : Visibility.Visible)
                : (name is "Filter Projects by Source" or "Sort Projects" or "Analysis" ? Visibility.Visible : Visibility.Collapsed);
            if (name is "Filter Projects by Source" or "Sort Projects") group.IsEnabled = !desktopEditorVisible;
            if (name == "Analysis" && !desktopEditorVisible) group.IsEnabled = SelectedGalleryProject() != null && Model.Idle;
            if (name == "Cloud Storage")
            {
                var visible = ProjectManagementTarget() is { } target && ShowsCloudVideoActions(target);
                group.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                group.IsEnabled = visible && Model.Idle;
            }
            if (name == "Summary Reading") {
                group.Visibility = desktopEditorVisible && Section.SelectedIndex == 1 && !summaryEditMode ? Visibility.Visible : Visibility.Collapsed;
                group.IsEnabled &= !summaryEditMode;
            }
            if (name == "Segment Narration") group.Visibility = desktopEditorVisible && EditorCommandVisible("segment-one-preview") ? Visibility.Visible : Visibility.Collapsed;
            if (name == "Segments") group.Visibility = timedSection ? Visibility.Visible : Visibility.Collapsed;
            if (name == "YouTube") group.Visibility = desktopEditorVisible && Model.Project?.IsYouTube == true ? Visibility.Visible : Visibility.Collapsed;
            if (name is "Narration" or "Narration Audio") group.Visibility = desktopEditorVisible && EditorCommandVisible("synthesize-tts") ? Visibility.Visible : Visibility.Collapsed;
            if (name == "AD Segment Generation") group.Visibility = desktopEditorVisible && EditorCommandVisible("generate-ad-cues") ? Visibility.Visible : Visibility.Collapsed;
            if (name == "Sort Segments")
            {
                group.Text = Section.SelectedIndex switch
                {
                    0 => "Sort Transcripts…", 2 => "Sort Descriptions…", 3 => "Sort AD Transcript…", _ => "Sort Segments"
                };
                group.Visibility = timedSection && desktopEditorVisible ? Visibility.Visible : Visibility.Collapsed;
            }
            if (name == "Transcript Overlay")
            {
                group.IsEnabled &= VideoTransportAvailable;
                var mode = Model.Settings.Get("captionDisplayMode", "off");
                group.Text = "Transcript Overlay: " + (mode == "combined" ? "AD Transcript" : mode == "transcript" ? "Transcript" : mode == "descriptions" ? "Descriptions" : "Off");
                group.Visibility = desktopEditorVisible && (Section.SelectedIndex is 0 or 2 or 3) ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        foreach (var menu in galleryMenus.Concat(editorMenus)) {
            menu.Visibility = !desktopEditorVisible && menu.Title is "Playback" ? Visibility.Collapsed : Visibility.Visible;
            if (menu.Title == "YouTube" && !YouTubeMenusVisible) menu.Visibility = Visibility.Collapsed;
            if (!desktopEditorVisible) {
                foreach (var group in menu.Items.OfType<MenuFlyoutSubItem>().Where(g => g.Tag as string is "project-language" or "saved-results"))
                    group.Visibility = Visibility.Collapsed;
            } else {
                foreach (var group in menu.Items.OfType<MenuFlyoutSubItem>().Where(g => g.Tag as string is "project-language" or "saved-results"))
                    group.Visibility = Visibility.Visible;
            }
            NormalizeMenuSeparators(menu.Items);
            AssignMenuAccessKeys(menu.Items);
        }
        // Mac inserts the overlay separator only on timed sections. Hide its
        // Windows counterpart with the submenu rather than leaving two dividers.
        foreach (var menu in galleryMenus.Concat(editorMenus).Where(menu => menu.Title == "Playback"))
        {
            var overlay = menu.Items.OfType<MenuFlyoutSubItem>().First(item => item.Text.StartsWith("Transcript Overlay:", StringComparison.Ordinal));
            var index = menu.Items.IndexOf(overlay);
            if (index > 0 && menu.Items[index - 1] is MenuFlyoutSeparator separator)
                separator.Visibility = overlay.Visibility;
        }
    }

    private bool LibraryCommandVisible(string id)
    {
        if (id == "gemini-files-browser") return PersonalGeminiFilesKey() != null;
        if (id is "new-project" or "new-youtube-project") return true;
        if (id is "new-cloud-project" or "open-cloud-videos") return Model.ShowsCloudStorageCommands;
        if ((id is "delete-project" or "trash-project") && !CanDeleteProjectVideo(ProjectManagementTarget())) return false;
        if (id.StartsWith("cloud-"))
        {
            return ProjectManagementTarget() is { } project && CloudActions(project).Any(action => action.Id == id);
        }
        if (id == "youtube-browser") return !desktopEditorVisible && youtubeBrowserCanRun == null;
        if (id.StartsWith("youtube-", StringComparison.Ordinal)) {
            if (!YouTubeMenusVisible) return false;
            if (id is "youtube-list" or "youtube-table" or "youtube-open-editor" or "youtube-refresh-list" or "youtube-load-videos" or "youtube-load-playlists") return youtubeBrowserCanRun != null;
            if (id == "youtube-open-direct") return youtubeBrowserCanRun?.Invoke("youtube-choose-mode") == true;
            if (id == "youtube-open-studio") return youtubeBrowserCanRun != null;
            if (id == "youtube-open-browser") return youtubeBrowserCanRun != null || ProjectManagementTarget()?.IsYouTube == true;
        }
        if (id is "focus-search" or "clear-search") return true;
        if (desktopEditorVisible) return !id.StartsWith("projects-", StringComparison.Ordinal) && id != "open-selected-project" && EditorCommandVisible(id);
        return id is "new-project" or "open-project" or "youtube-browser" or "youtube-accounts" or "youtube-open-browser"
            or "export" or "delete-project" or "delete-content" or "remove-from-list" or "settings" or "project-settings"
            or "close-window" or "help" or "website" or "about" or "project-list" or "project-grid" or "open-selected-project" or "open-gallery-window" or "generate-ad-cues"
            or "analyze" or "prepare-video" or "transcribe" or "generate-summary" or "show-in-finder" or "open-configuration"
            or "rename-project" or "trash-project" || id.StartsWith("projects-", StringComparison.Ordinal);
    }

    private void UpdatePreviewContextMenu(MenuFlyout playerMenu)
    {
        UpdateDesktopMenuStates();
        var project = Model.Project;
        foreach (var item in playerMenu.Items.OfType<MenuFlyoutItem>())
        {
            if ((item.Tag is "use-youtube-player" or "use-local-video-player" && project?.CanChooseYouTubePlayer != true) ||
                (item.Tag is "regenerate-ai-copy" && project?.AnalysisCopy == null))
                item.Visibility = Visibility.Collapsed;
        }
        NormalizeMenuSeparators(playerMenu.Items);
    }

    private static void NormalizeMenuSeparators(IList<MenuFlyoutItemBase> items)
    {
        MenuFlyoutSeparator? pending = null;
        var hasContent = false;
        foreach (var item in items)
        {
            if (item is MenuFlyoutSeparator separator) {
                separator.Visibility = Visibility.Collapsed;
                if (hasContent) pending = separator;
            } else if (item.Visibility == Visibility.Visible) {
                if (pending != null) pending.Visibility = Visibility.Visible;
                pending = null; hasContent = true;
                if (item is MenuFlyoutSubItem submenu) NormalizeMenuSeparators(submenu.Items);
            }
        }
    }

    private static bool ExtraFlag(Models.StudioProject project, string key) =>
        project.Extra is { } extra && extra.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.True;
    private bool HasHistory(string key) => Model.Project?.Extra is { } extra && extra.TryGetValue(key, out var value)
        && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0;

    private Models.StudioProject? SelectedGalleryProject()
    {
        if (desktopEditorVisible || GalleryPanel.Visibility != Visibility.Visible) return null;
        var selected = (GalleryGrid.Visibility == Visibility.Visible ? GalleryGrid.SelectedItem : GalleryList.SelectedItem) as Models.StudioProject;
        return selected != null && Model.Projects.Contains(selected) ? selected : null;
    }

    private Models.StudioProject? SelectedBrowserProject()
    {
        if (!desktopEditorVisible) return SelectedGalleryProject();
        if (!ProjectSplitView.IsPaneOpen) return null;
        var selected = (ProjectGrid.Visibility == Visibility.Visible ? ProjectGrid.SelectedItem : ProjectList.SelectedItem) as Models.StudioProject;
        return selected != null && Model.Projects.Contains(selected) ? selected : null;
    }

    private Models.StudioProject? ProjectManagementTarget() => desktopEditorVisible ? Model.Project : SelectedGalleryProject();

    private bool CanManageProject(string id)
    {
        if (!Model.Idle || ProjectManagementTarget() is not { } project) return false;
        return id switch
        {
            "rename-project" => !project.IntegrityPlaceholder && project.Integrity?.ManifestUnreadable != true && project.Integrity?.FolderMissing != true,
            "trash-project" => CanDeleteProjectVideo(project),
            "show-in-finder" => Directory.Exists(project.Folder),
            "open-configuration" => Model.Settings.GetBool("developerMode") && File.Exists(Path.Combine(project.Folder, "project.json")),
            _ => false
        };
    }

    // Same tab/source policy as EditorShortcutActions.isCommandVisible on Mac.
    private bool EditorCommandVisible(string id)
    {
        if (id == "open-search-result") return IsProjectSearching;
        if (!EditorCommandVisibleInMode(id)) return false;
        if (id == "stop") return videoPlaybackStarted;
        if (id.StartsWith("segment-one-", StringComparison.Ordinal)) return editMode && RowCommandVisible(id, SingleSelectedSegment()?.IsDescription) && (id != "segment-one-preview-stop" || SingleSelectedSegment() is { } selected && ReferenceEquals(previewingSegment, selected));
        if (id.StartsWith("summary-", StringComparison.Ordinal)) return Section.SelectedIndex == 1;
        return id switch
        {
            "analyze" or "youtube-browser" => false,
            "transcribe" or "import-transcript" or "delete-transcript" => Section.SelectedIndex == 0,
            "generate-summary" or "import-summary" or "delete-summary" => Section.SelectedIndex == 1,
            "generate-ad-cues" or "import-descriptions" or "delete-descriptions" => Section.SelectedIndex == 2,
            "synthesize-tts" or "synthesize-changed" or "review-narration-issues" or "review-narration-voices" or "delete-narration" => Section.SelectedIndex is 2 or 3 or 4,
            "import-ad-audio" or "narration" or "caption-ad-transcript" => Section.SelectedIndex is 2 or 3,
            "add" or "reanalyze-selection" or "undo" or "redo" => Section.SelectedIndex is 0 or 2,
            "segment-select-all" or "segment-deselect-all" or "segment-edit-selected" or "segment-delete-selected" or "follow"
                or "filter-segments" or "clear-segment-filter" or "sort-segments" or "clear-segment-sort" or "sort-start" or "sort-duration-asc" or "sort-duration-desc" or "sort-origin"
                or "caption-cycle" or "caption-off" or "caption-transcript" => Section.SelectedIndex is 0 or 2 or 3,
            "copy-to" or "segment-edit-mode" => Section.SelectedIndex is 0 or 1 or 2 or 3,
            "delete-current" => Section.SelectedIndex is 0 or 1 or 2,
            "youtube-captions" => Model.Project?.IsYouTube == true && Section.SelectedIndex == 0,
            "youtube-details" or "youtube-refresh" or "youtube-project-open-studio" => Model.Project?.IsYouTube == true,
            "import-original-audio" => Model.Project?.IsYouTube == true,
            "remove-original-audio" => Model.Project is { IsYouTube: true, OriginalAudio: not null },
            "open-original-video-file" or "reveal-original-video-file" => ProjectVideoPath(Model.Project, isCopy: false) != null,
            "open-ai-copy-file" or "reveal-ai-copy-file" => ProjectVideoPath(Model.Project, isCopy: true) != null,
            "play-original-video" or "play-smaller-ai-copy" => Model.Project?.IsYouTube != true && Model.Project?.AnalysisCopy != null,
            "regenerate-ai-copy" => Model.Project is { } project && ShowAnalysisCopyAction(project),
            "use-youtube-player" or "use-local-video-player" => Model.Project?.IsYouTube == true,
            "choose-playback-video" => Model.Project?.IsYouTube == true,
            "remove-playback-video" => Model.Project is { IsYouTube: true, YouTubePlaybackVideo: not null },
            _ => true
        };
    }

    private bool CanRunSingleSegmentCommand(string id)
    {
        return editMode && SingleSelectedSegment() is { } segment && CanRunRowCommand(id, segment);
    }

    private Models.Segment? SingleSelectedSegment()
    {
        return Segments.SelectedItems.Count == 1 && Segments.SelectedItems[0] is Models.Segment segment &&
            Segments.Items.Contains(segment) && SegmentBelongsToCurrentTab(segment) ? segment : null;
    }

    private bool SegmentBelongsToCurrentTab(Models.Segment segment)
    {
        return Model.Project is { } p && Section.SelectedIndex is 0 or 2 or 3 &&
            (Section.SelectedIndex == 3 || segment.IsDescription == (Section.SelectedIndex == 2)) &&
            (segment.IsDescription ? p.Cues : p.Transcript).Any(row => row.Id == segment.Id);
    }

    private bool RowCommandVisible(string id, bool? description)
    {
        if (Section.SelectedIndex is not (0 or 2 or 3)) return false;
        if (description.HasValue && Section.SelectedIndex != 3 && description.Value != (Section.SelectedIndex == 2)) return false;
        var effectiveDescription = description ?? (Section.SelectedIndex == 3 ? (bool?)null : Section.SelectedIndex == 2);
        return id switch {
            "segment-one-edit" or "segment-one-play" or "segment-one-skip" or "segment-one-delete" => true,
            "segment-one-preview" or "segment-one-preview-stop" or "segment-one-synthesize" or "segment-one-rewrite" or "segment-one-import-audio" or "segment-one-delete-audio" => effectiveDescription != false,
            "segment-one-reanalyze" => effectiveDescription != true,
            _ => false
        };
    }

    private bool CanRunRowCommand(string id, Models.Segment segment)
    {
        if (!desktopEditorVisible || validationShowcaseActive || windowClosed || !Model.Idle || !Segments.Items.Contains(segment) ||
            !SegmentBelongsToCurrentTab(segment) || !RowCommandVisible(id, segment.IsDescription)) return false;
        return id switch {
            "segment-one-play" => VideoTransportAvailable && Model.Project is { } playbackProject &&
                (!playbackProject.UsesYouTubePlayer || ConnectivityService.Shared.Available(OnlineService.YouTube)),
            "segment-one-skip" => VideoTransportAvailable && (Model.Project?.UsesYouTubePlayer != true || ConnectivityService.Shared.Available(OnlineService.YouTube)),
            "segment-one-reanalyze" => Model.CanUseAI,
            "segment-one-rewrite" => Model.CanUseTextAI,
            "segment-one-synthesize" => Model.CanNarrate,
            "segment-one-preview" => segment.AudioReady || ReferenceEquals(previewingSegment, segment),
            "segment-one-preview-stop" => ReferenceEquals(previewingSegment, segment),
            "segment-one-delete-audio" => segment.Audio != null,
            _ => true
        };
    }

    private string SegmentCommandTitle(string id, Models.Segment? segment = null)
    {
        segment ??= SingleSelectedSegment();
        var description = segment?.IsDescription ?? (Section.SelectedIndex == 3 ? (bool?)null : Section.SelectedIndex == 2);
        var title = description == true ? "Audio description" : description == false ? "Transcript" : "Segment";
        return id switch {
            "segment-one-edit" => $"Edit {title}{(title == "Segment" ? "" : " Segment")}…",
            "segment-one-play" => $"Play from {title}", "segment-one-skip" => $"Skip to {title}",
            "segment-one-preview" => segment != null && ReferenceEquals(previewingSegment, segment) ? (segmentPreviewPaused ? "Resume Narration" : "Pause Narration") : "Play Narration",
            "segment-one-preview-stop" => "Stop Narration",
            "segment-one-synthesize" => segment?.Audio != null ? "Regenerate Segment Narration" : "Synthesize This Segment",
            "segment-one-rewrite" => "Rewrite to Fit", "segment-one-import-audio" => "Import Narration Audio…",
            "segment-one-delete-audio" => "Delete Segment Audio…", "segment-one-reanalyze" => "Re-Analyze This Segment…",
            "segment-one-delete" => "Delete Segment…", _ => id
        };
    }

    private string CurrentSectionCopyTitle => Section.SelectedIndex switch
    {
        0 => "Copy and Translate Transcript…", 1 => "Copy and Translate Summary…",
        2 or 4 => "Copy and Translate Descriptions…", 3 => "Copy and Translate AD Transcript…",
        _ => "Copy and Translate…"
    };

    private string[] CopyDefaultKinds(bool currentSectionOnly)
    {
        if (!currentSectionOnly) return new[] { "transcript", "summary", "descriptions" };
        return Section.SelectedIndex switch
        {
            0 => new[] { "transcript" }, 1 => new[] { "summary" }, 2 or 4 => new[] { "descriptions" },
            3 => new[] { "transcript", "descriptions" }, _ => Array.Empty<string>()
        };
    }

    private bool EditorCommandVisibleInMode(string id)
    {
        if ((IsProjectSearching || IsImportedCombinedTranscript) && (id.StartsWith("segment-", StringComparison.Ordinal) || id.StartsWith("summary-", StringComparison.Ordinal) || id is "filter-segments" or "sort-segments" or "clear-segment-filter" or "clear-segment-sort" or "sort-start" or "sort-duration-asc" or "sort-duration-desc" or "sort-origin" or "add" or "undo" or "redo" or "reanalyze-selection")) return false;
        if (id is "segment-select-all" or "segment-deselect-all" or "segment-edit-selected" or "segment-delete-selected" or "reanalyze-selection" or "undo" or "redo") return editMode;
        if (Section.SelectedIndex == 1 && summaryEditMode)
            return !id.StartsWith("summary-", StringComparison.Ordinal) && id is not ("generate-summary" or "import-summary" or "delete-summary" or "delete-current");
        return true;
    }

    private bool YouTubeMenusVisible => !desktopEditorVisible || Model.Project?.IsYouTube == true || youtubeBrowserCanRun != null;

    private bool CanRunDesktopCommand(string id)
    {
        if (id.StartsWith("cloud-"))
            return ProjectManagementTarget() is { } cloudProject && Model.Idle && CloudActions(cloudProject).Any(action => action.Id == id);
        if (validationShowcaseActive) return false;
        if (windowClosed) return false;
        if (id == "focus-search") return !searchOpening && (desktopEditorVisible ? EditorSearch.Visibility == Visibility.Visible && Model.Project != null : GallerySearchHost.Visibility == Visibility.Visible);
        if (id == "clear-search") return !searchOpening && !string.IsNullOrEmpty(desktopEditorVisible ? EditorSearch.Text : GallerySearch.Text);
        if (id == "open-search-result") return IsProjectSearching && Model.Idle && !HasUnsavedLanguageSummary && !searchOpening && SelectedSearchHit != null;
        if (desktopEditorVisible && !EditorCommandVisible(id)) return false;
        if (!YouTubeMenusVisible && id.StartsWith("youtube-", StringComparison.Ordinal)) return false;
        if (id == "youtube-open-browser") return youtubeBrowserCanRun != null ? youtubeBrowserCanRun(id) : ProjectManagementTarget() is { } youtubeProject && YouTubeService.ProjectWatchURL(youtubeProject.YoutubeURL) != null;
        if (id.StartsWith("projects-source-", StringComparison.Ordinal)) return !desktopEditorVisible;
        if (id.StartsWith("projects-sort-", StringComparison.Ordinal)) return !desktopEditorVisible;
        if (id == "gemini-files-browser") return PersonalGeminiFilesKey() != null;
        if (id == "website") return true;
        if (id == "projects-filter-dialog") return !desktopEditorVisible && !projectFiltersOpen;
        if (id == "projects-reset-filters") return !desktopEditorVisible && (!string.IsNullOrEmpty(GallerySearch.Text)
            || gallerySourceFilter != "all" || Model.LanguageFilter != "all" || Model.AIProviderFilter != "all");
        if (!desktopEditorVisible && id is "project-list" or "project-grid") return true;
        // App information stays reachable while an editor is preparing or processing.
        // Each window has its own model; the gallery's idle state must not determine access.
        if (id is "settings" or "help" or "about") return true;
        if (!Model.Idle) return false;
        if (id == "project-settings") return ProjectManagementTarget() is { IntegrityPlaceholder: false } settingsProject && settingsProject.Integrity?.ManifestUnreadable != true && settingsProject.Integrity?.FolderMissing != true;
        if (OnlineRequirements.Services(id, ProjectManagementTarget(), Model.Settings).Any(service => ConnectivityService.Shared.Reason(service) != null)) return false;
        if (!desktopEditorVisible && id is "open-selected-project" or "open-gallery-window" or "export" or "delete-project" or "delete-content" or "prepare-video" or "analyze" or "transcribe" or "generate-summary" or "generate-ad-cues")
        {
            if (SelectedGalleryProject() is not { } selected) return false;
            if (id == "delete-project") return CanDeleteProjectVideo(selected);
            if (selected.IntegrityPlaceholder || selected.Integrity?.ManifestUnreadable == true || selected.Integrity?.FolderMissing == true) return false;
            return id switch {
                "delete-content" => selected.SavedResults.Count > 0 || selected.Exports.Count > 0 || selected.Thumbnails.Count > 0 || selected.Cues.Count > 0 || selected.HasTranscript || selected.HasSummary || (selected.IsYouTube && (selected.OriginalAudio != null || selected.YouTubePlaybackVideo != null)),
                "analyze" or "transcribe" or "generate-summary" => !selected.RequiresLocalYouTubePlayback && Model.CanUseAIForProject(selected),
                "generate-ad-cues" => !selected.RequiresLocalYouTubePlayback && Model.CanUseAIForProject(selected) && selected.SavedResults.Any(r => r.Kind == "transcript" && r.State == "saved") && selected.SavedResults.Any(r => r.Kind == "summary" && r.State == "saved"),
                "prepare-video" => !selected.IsYouTube || ConnectivityService.Shared.Available(OnlineService.YouTube),
                _ => true
            };
        }
        if (id == "new-cloud-project" && cloudBrowserOpen) return false;
        if (id == "new-cloud-project") return Model.Settings.GetBool("vertexConnected");
        if (id == "open-cloud-videos") return Model.ShowsCloudStorageCommands && !cloudBrowserOpen;
        if (id is "new-project" or "new-youtube-project") return !cloudBrowserOpen;
        if (id is "rename-project" or "trash-project" or "show-in-finder" or "open-configuration") return CanManageProject(id);
        if (id == "remove-from-list") return SelectedBrowserProject() != null;
        if (id is "open-project" or "close-window") return true;
        if (id is "project-list" or "project-grid") return !desktopEditorVisible || !(Section.SelectedIndex == 1 && summaryEditMode);
        if (id == "youtube-accounts") return true;
        if (id is "youtube-list" or "youtube-table" or "youtube-open-editor" or "youtube-open-direct" or "youtube-open-studio" or "youtube-refresh-list" or "youtube-load-videos" or "youtube-load-playlists") return youtubeBrowserCanRun?.Invoke(id) == true;
        if (id == "youtube-browser") return Model.Idle;
        if (id is "youtube-details" or "youtube-refresh" or "youtube-captions") return desktopEditorVisible && Model.Idle && Model.Project?.IsYouTube == true;
        if (!desktopEditorVisible || Model.Project is not { } p) return false;
        if (id.StartsWith("segment-one-", StringComparison.Ordinal)) return CanRunSingleSegmentCommand(id);
        if (id == "youtube-project-open-studio") return ProjectYouTubeStudioUrl(p) != null;
        if (id is ("play" or "stop" or "back" or "forward" or "jump-to-time" or "fullscreen" or "narration" or
                   "caption-cycle" or "caption-off" or "caption-transcript" or "caption-ad-transcript") &&
            (!VideoTransportAvailable || (p.UsesYouTubePlayer && !ConnectivityService.Shared.Available(OnlineService.YouTube)))) return false;
        if (Section.SelectedIndex == 4 && !p.OverviewMatchesEditingResult && id is "synthesize-tts" or "synthesize-changed" or "review-narration-issues" or "review-narration-voices") return false;
        var timed = Section.SelectedIndex is 0 or 2 or 3;
        var hasTranscript = p.HasTranscript || ExtraFlag(p, "transcriptGenerated");
        var canDescribe = p.SavedResults.Any(r => r.Kind == "transcript" && r.State == "saved") && p.SavedResults.Any(r => r.Kind == "summary" && r.State == "saved");
        var ai = Model.CanUseAI;
        var tts = Model.CanNarrate;
        switch (id)
        {
            case "jump-to-time": return double.IsFinite(p.Duration) && p.Duration > 0;
            case "delete-project": return !HasUnsavedLanguageSummary && CanDeleteProjectVideo(p);
            case "delete-content": return !HasUnsavedLanguageSummary && !p.IntegrityPlaceholder;
            case "rename-project": return !p.IntegrityPlaceholder && p.Integrity?.ManifestUnreadable != true && p.Integrity?.FolderMissing != true;
            case "import-assets":
            case "import-transcript":
            case "import-summary":
            case "import-descriptions":
            case "import-ad-audio":
                return !p.IntegrityPlaceholder && p.Integrity?.ManifestUnreadable != true && p.Integrity?.FolderMissing != true;
            case "open-original-video-file":
            case "reveal-original-video-file": return ProjectVideoFile(p, p.Source, isCopy: false) != null;
            case "open-ai-copy-file":
            case "reveal-ai-copy-file": return p.AnalysisCopy is { } copy && ProjectVideoFile(p, copy.Path, isCopy: true) != null;
            case "play-original-video": return Model.Idle && p.AnalysisCopy != null && p.HasLocalSource;
            case "play-smaller-ai-copy": return Model.Idle && p.HasAnalysisCopyFile;
            case "regenerate-ai-copy": return Model.Idle && p.CanManageAnalysisCopy && OriginalExceedsAnalysisCopyLimit(p) && !summaryEditMode;
            case "use-youtube-player": case "use-local-video-player": return p.CanChooseYouTubePlayer && CanChangeYouTubePlayback(p);
            case "choose-playback-video": return CanChooseYouTubePlaybackVideo(p);
            case "remove-playback-video": return p.YouTubePlaybackVideo != null && CanChangeYouTubePlayback(p);
            case "import-original-audio": return p.AllowsOriginalAudioImport && CanChangeYouTubePlayback(p);
            case "remove-original-audio": return p.OriginalAudio != null && CanChangeYouTubePlayback(p);
            case "trash-project": return true;
            case "segment-edit-mode": return timed || Section.SelectedIndex == 1;
            case "add": return Section.SelectedIndex is 0 or 2;
            case "reanalyze-selection": return ai && (Section.SelectedIndex == 0 || Section.SelectedIndex == 2 && canDescribe);
            case "segment-select-all": return timed && editMode && Segments.Items.Count > Segments.SelectedItems.Count;
            case "segment-delete-selected": return timed && Segments.SelectedItems.Count > 0;
            case "segment-deselect-all": case "segment-edit-selected": return timed && editMode && Segments.SelectedItems.Count > 0;
            case "undo": return HasHistory(Section.SelectedIndex == 0 ? "transcriptUndoStack" : "undoStack");
            case "redo": return HasHistory(Section.SelectedIndex == 0 ? "transcriptRedoStack" : "redoStack");
            case "narration": return (Section.SelectedIndex is 2 or 3) && p.Cues.Count > 0;
            case "follow": return timed && Segments.Items.Count > 0;
            case "caption-cycle": case "caption-ad-transcript": return timed && (p.HasTranscript || p.Cues.Count > 0);
            case "caption-transcript": return timed && p.HasTranscript;
            case "clear-segment-filter": return Section.SelectedIndex is 0 or 2 or 3 && segmentFilter.IsActive;
            case "clear-segment-sort": return Section.SelectedIndex is 0 or 2 or 3 && segmentSort != "start";
            case "filter-segments":
            case "sort-segments":
            case "sort-start":
            case "sort-duration-asc":
            case "sort-duration-desc":
            case "sort-origin": return timed;
            case "caption-off": return timed;
            case "saved-results": return !HasUnsavedLanguageSummary && p.SavedResults.Any(r => r.Language == p.SelectedLanguage && CurrentLanguageKinds.Contains(r.Kind));
            case "project-language": return !HasUnsavedLanguageSummary && p.AvailableViewingLanguages.Count > 0;
            case "copy-to": return CanCopyLanguageResults;
            case "language-results": return true;
            case "analyze": case "transcribe": case "generate-summary": return ai;
            case "generate-ad-cues": return ai && canDescribe;
            case "synthesize-tts": return tts && p.Cues.Count > 0;
            case "synthesize-changed": return tts && p.CanGenerateMissingOrChangedAudio;
            case "delete-narration": return p.Cues.Any(c => c.Audio != null);
            case "delete-descriptions": return p.Cues.Count > 0 || ExtraFlag(p, "descriptionsGenerated");
            case "delete-current": return Section.SelectedIndex switch
                { 0 => hasTranscript, 1 => p.HasSummary || ExtraFlag(p, "summaryGenerated"), 2 => p.Cues.Count > 0 || ExtraFlag(p, "descriptionsGenerated"), _ => false };
            case "fullscreen": return !p.UsesYouTubePlayer && p.CanPlayVideo;
        }
        if (id is "summary-zoom-in" or "summary-zoom-out" or "summary-zoom-reset")
            return Section.SelectedIndex == 1 && !summaryEditMode && p.HasSummary && Model.Idle
                && (id != "summary-zoom-in" || SummaryPanel.ZoomFactor < 4)
                && (id != "summary-zoom-out" || SummaryPanel.ZoomFactor > .5);
        if (id.StartsWith("summary-", StringComparison.Ordinal))
        {
            if (Section.SelectedIndex != 1 || summaryEditMode || !p.HasSummary) return false;
            return id switch
            {
                "summary-play" => readback.State is SummaryReadbackState.Stopped or SummaryReadbackState.Paused,
                "summary-pause" => readback.State == SummaryReadbackState.Playing,
                "summary-stop" => readback.State != SummaryReadbackState.Stopped,
                "summary-from-selection" or "summary-read-selection" => SummarySelection().Selected.Length > 0,
                "summary-previous-sentence" => readback.State != SummaryReadbackState.Preparing && readback.CanGoPreviousSentence,
                "summary-next-sentence" => readback.State != SummaryReadbackState.Preparing && readback.CanGoNextSentence,
                "summary-previous-paragraph" => readback.State != SummaryReadbackState.Preparing && readback.CanGoPreviousParagraph,
                "summary-next-paragraph" => readback.State != SummaryReadbackState.Preparing && readback.CanGoNextParagraph,
                _ => true
            };
        }
        return true;
    }

    private string DesktopCommandTitle(string id, Models.StudioProject? contextProject = null)
    {
        if (id == "youtube-open-editor" && youtubeBrowserCanRun?.Invoke("youtube-choose-mode") == true) return "Choose Video";
        if (id.StartsWith("segment-one-", StringComparison.Ordinal)) return SegmentCommandTitle(id);
        var p = contextProject ?? ProjectManagementTarget();
        return id switch
        {
            "open-selected-project" => "Open Selected Project", "open-gallery-window" => "Open in New Window",
            "cloud-upload" => "Upload Video to Cloud Storage…", "cloud-open" => "Open Video in Google Cloud Console", "cloud-rename" => "Rename Cloud Video…", "cloud-remove" => "Remove Cloud Video…",
            "projects-source-all" => "All Projects", "projects-source-local" => "Local Videos", "projects-source-cloud" => "Cloud Storage Videos", "projects-source-youtube" => "YouTube Videos",
            "projects-reset-filters" => "Reset Project Filters",
            "projects-filter-dialog" => "Filter Projects…",
            "projects-sort-opened" => "Last Opened", "projects-sort-name" => "Name (A–Z)",
            "projects-sort-duration" => "Duration (Longest First)", "projects-sort-type" => "Type (Local, then YouTube)",
            "delete-project" => "Delete Project…", "delete-content" => "Choose What to Delete…",
            "remove-from-list" => "Remove from List",
            "gemini-files-browser" => "Browse Gemini Files…",
            "open-cloud-videos" => "Open Cloud Videos…", "new-cloud-project" => "New Cloud Project…", "new-youtube-project" => "New YouTube Project…", "new-project" => "New Project…", "open-project" => "Open Project Folder…", "export" => "Export…",
            "open-editor-window" => "Open Editor in New Window", "settings" => "Settings…", "close-window" => "Close Window",
            "help" => "VidiStudio Help", "website" => "VidiStudio Website", "about" => "About VidiStudio",
            "preview" => PreviewPanel.Visibility == Visibility.Visible ? "Hide Preview" : "Show Preview",
            "toggle-timeline" => timelineVisible ? "Hide Timeline" : "Show Timeline",
            "toggle-thumbnail-images" => ThumbnailImagesRow.Visibility == Visibility.Visible ? "Hide Thumbnail Images" : "Show Thumbnail Images",
            "show-projects" => ProjectSplitView.IsPaneOpen ? "Hide Project List" : "Show Project List",
            "show-inspector" => InspectorSplitView.IsPaneOpen ? "Hide Inspector" : "Show Inspector",
            "project-list" => "Project List View", "project-grid" => "Project Grid View",
            "fullscreen" => fullScreenVideo ? "Exit Full-Screen Video" : "Full-Screen Video", "play" => IsVideoPlaying() ? "Pause Video" : "Play Video", "stop" => "Stop Video",
            "jump-to-time" => "Jump to Time…", "back" => "Rewind 5 Seconds", "forward" => "Fast Forward 5 Seconds", "narration" => "Toggle Narration",
            "caption-cycle" => "Cycle Transcript Overlay", "caption-off" => "Turn Transcript Overlay Off",
            "caption-transcript" => "Show Transcript Overlay", "caption-ad-transcript" => "Show AD Transcript Overlay",
            "summary-zoom-in" => "Zoom In", "summary-zoom-out" => "Zoom Out", "summary-zoom-reset" => "Actual Size (100%)",
            "summary-play" => "Play or Resume Summary Reading", "summary-pause" => "Pause Summary Reading", "summary-stop" => "Stop Summary Reading",
            "summary-previous-sentence" => "Previous Summary Sentence", "summary-next-sentence" => "Next Summary Sentence",
            "summary-previous-paragraph" => "Previous Summary Paragraph", "summary-next-paragraph" => "Next Summary Paragraph",
            "summary-from-start" => "Read Summary from Start", "summary-from-selection" => "Read Summary from Selection", "summary-read-selection" => "Read Selected Summary Text",
            "focus-search" => "Search Project…",
            "clear-search" => "Clear Search",
            "open-search-result" => SelectedSearchHit is { } hit && Model.Project?.SavedResults.FirstOrDefault(r => r.Id == hit.ResultID)?.State == "draft" ? "Review Draft…" : "Open Result",
            "copy-to" => "Copy and Translate…",
            "language-results" => "Language and Saved Results…",
            "transcript" => "Show Transcript", "summary" => "Show Summary", "descriptions" => "Show Descriptions",
            "ad-overview" => "Show Overview", "ad-transcript" => "Show AD Transcript",
            "segment-edit-mode" => Section.SelectedIndex == 1 ? (summaryEditMode ? "Done Editing Summary" : "Edit Summary")
                : editMode ? "Done Editing Segments" : Section.SelectedIndex switch
                    { 0 => "Edit Transcript Segments", 2 => "Edit Audio Description Segments", 3 => "Edit AD Transcript Segments", _ => "Edit Segments" },
            "add" => Section.SelectedIndex switch { 0 => "Add Transcript Segment", 2 => "Add Audio Description Segment", _ => "Add Segment" },
            "reanalyze-selection" => "Re-Analyze a Video Section", "segment-select-all" => "Select All Segments", "segment-deselect-all" => "Deselect All Segments",
            "segment-edit-selected" => "Edit Selected Segments…", "segment-delete-selected" => "Delete Selected Segments…",
            "follow" => "Toggle Transcript Follow", "undo" => "Undo Segment Edit", "redo" => "Redo Segment Edit", "analyze" => "Analyze Video…",
            "prepare-video" => p?.Thumbnails.Count > 0 ? "Regenerate Video Details & Timeline Pictures…" : "Generate Video Details & Timeline Pictures",
            "transcribe" => p?.HasSavedGenerationResult("transcribe") == true ? "Regenerate Transcript…" : "Generate Transcript",
            "generate-summary" => p?.HasSavedGenerationResult("generate-summary") == true ? "Regenerate Summary…" : "Generate Summary",
            "generate-ad-cues" => p?.HasSavedGenerationResult("generate-ad-cues") == true ? "Regenerate Audio Descriptions…" : "Generate Audio Descriptions",
            "synthesize-tts" => Model.IsSynthesizingNarration
                ? (Model.NarratingSegmentIndex is { } idx && p != null ? $"Synthesizing AD Segment {idx} of {p.Cues.Count}…" : "Synthesizing Narration…")
                : p?.AllADAudioTitle ?? "Generate All AD Audio",
            "synthesize-changed" => "Generate Missing or Changed AD Audio",
            "review-narration-issues" => "Review Narration Issues…", "delete-narration" => "Delete All Narration Audio…",
            "review-narration-voices" => "Review Narration Voices…",
            "delete-descriptions" => "Delete Descriptions…",
            "delete-current" => Section.SelectedIndex switch { 0 => "Delete Transcript…", 1 => "Delete Summary…", 2 => "Delete Descriptions…", _ => "Delete Current Page…" },
            "youtube-list" => "List View", "youtube-table" => "Table View", "youtube-accounts" => "YouTube Accounts…",
            "youtube-open-editor" => "Open in Editor",
            "youtube-open-direct" => "Open in Editor", "youtube-open-browser" => "Open in YouTube", "youtube-open-studio" => "Open in YouTube Studio", "youtube-project-open-studio" => "Open in YouTube Studio",
            "youtube-refresh-list" => "Refresh Videos", "youtube-load-videos" => "Load More Videos", "youtube-load-playlists" => "Load More Playlists",
            "project-settings" => "Open Project Settings…",
            "youtube-browser" => "My YouTube Videos…", "youtube-details" => "Video Details…", "youtube-refresh" => "Refresh YouTube Details", "youtube-captions" => "Import YouTube Captions…",
            "import-transcript" => "Import Transcript…", "import-summary" => "Import Summary…",
            "import-descriptions" => "Import Descriptions…", "import-assets" => "Import Existing Assets…",
            "open-original-video-file" => "Open File",
            "open-ai-copy-file" => "Open File",
            "reveal-original-video-file" => "Open Folder",
            "reveal-ai-copy-file" => "Open Folder",
            "play-original-video" => "Play Original Video",
            "play-smaller-ai-copy" => "Play Smaller AI Copy",
            "regenerate-ai-copy" => Model.Project?.AnalysisCopy == null ? "Create Smaller AI Copy" : "Regenerate Smaller AI Copy",
            "use-youtube-player" => "YouTube Player", "use-local-video-player" => "Local Video Player",
            "choose-playback-video" => "Choose Local Playback Video…", "remove-playback-video" => "Remove Local Playback Video…",
            "import-original-audio" => "Import Original Audio…", "remove-original-audio" => "Remove Original Audio…", "import-ad-audio" => "Import AD Audio…",
            "filter-segments" => Section.SelectedIndex switch
            {
                0 => "Filter Transcript…", 2 => "Filter Descriptions…", 3 => "Filter AD Transcript…", _ => "Filter Segments…"
            },
            "clear-segment-filter" => "Clear Filter", "clear-segment-sort" => "Clear Sort",
            "sort-segments" => "Sort Options…",
            "sort-start" => "Start Time",
            "sort-duration-asc" => "Duration — Shortest First",
            "sort-duration-desc" => "Duration — Longest First",
            "sort-origin" => "Origin",
            "show-in-finder" => "Open Project in File Explorer", "open-configuration" => "Open Project Configuration",
            "rename-project" => "Rename Project…", "trash-project" => "Move Project to Recycle Bin…", _ => id
        };
    }

    private IconElement DesktopCommandIcon(string id, Models.Segment? row = null)
    {
        if (id == "segment-one-preview") {
            var segment = row ?? SingleSelectedSegment();
            return new FontIcon { Glyph = segment != null && ReferenceEquals(previewingSegment, segment) && !segmentPreviewPaused ? "\uE769" : "\uE768" };
        }
        if (id == "segment-one-preview-stop") return new FontIcon { Glyph = "\uE71A" };
        if (id.StartsWith("segment-one-", StringComparison.Ordinal)) return Views.MenuIcons.Create(id switch {
            "segment-one-edit" => "Edit segment", "segment-one-play" => "Play from segment", "segment-one-skip" => "Skip to segment",
            "segment-one-preview" => "Preview narration", "segment-one-preview-stop" => "Pause", "segment-one-synthesize" => "Synthesize this segment", "segment-one-rewrite" => "Rewrite description to fit",
            "segment-one-import-audio" => "Import narration audio…", "segment-one-delete-audio" => "Delete narration", "segment-one-reanalyze" => "Re-Analyze this segment",
            _ => "Delete segment"
        });

        if (id == "play") return new FontIcon { Glyph = IsVideoPlaying() ? "\uE769" : "\uE768" };
        if (id == "fullscreen") return new FontIcon { Glyph = fullScreenVideo ? "\uE73F" : "\uE740" };
        if (id is "synthesize-tts" or "Narration" && Model.IsSynthesizingNarration)
            return Views.MenuIcons.Create("Preparing summary…");
        var checkedItem = id switch
        {
            "youtube-list" => Model.Settings.Get("youtubeVideoLayout", "list") == "list",
            "youtube-table" => Model.Settings.Get("youtubeVideoLayout", "list") == "table",
            "narration" => Narration.IsOn, "follow" => Follow.IsOn,
            "caption-off" => Model.Settings.Get("captionDisplayMode", "off") == "off",
            "caption-transcript" => Model.Settings.Get("captionDisplayMode") == "transcript",
            "projects-source-all" => gallerySourceFilter == "all",
            "projects-source-cloud" => gallerySourceFilter == "cloud",
            "projects-source-local" => gallerySourceFilter == "local",
            "projects-source-youtube" => gallerySourceFilter == "youtube",
            "projects-sort-opened" => Model.ProjectSort == "opened", "projects-sort-name" => Model.ProjectSort == "name",
            "projects-sort-duration" => Model.ProjectSort == "duration", "projects-sort-type" => Model.ProjectSort == "type",
            "project-list" => desktopEditorVisible ? ProjectList.Visibility == Visibility.Visible : GalleryTable.Visibility == Visibility.Visible,
            "project-grid" => desktopEditorVisible ? ProjectGrid.Visibility == Visibility.Visible : GalleryGrid.Visibility == Visibility.Visible,
            "caption-ad-transcript" => Model.Settings.Get("captionDisplayMode") == "combined",
            "sort-start" => segmentSort == "start",
            "sort-duration-asc" => segmentSort == "durationAscending",
            "sort-duration-desc" => segmentSort == "durationDescending",
            "sort-origin" => segmentSort == "origin", _ => false
        };
        return checkedItem ? new FontIcon { Glyph = "\uE73E" } : Views.MenuIcons.Create(id switch
        {
            "website" => "Open in YouTube",
            "Sort Projects" or "projects-sort-opened" or "projects-sort-name" or "projects-sort-duration" or "projects-sort-type" => "Sort segments",
            "stop" or "summary-stop" => "Stop summary",
            "preview" or "fullscreen" => "Show / hide preview", "toggle-timeline" => "Show / hide timeline",
            "focus-search" => "Search", "clear-search" => "Clear Search", "open-search-result" => "Open Result",
            "toggle-thumbnail-images" => "Show / hide thumbnail images",
            "show-projects" => "Show / hide projects", "show-inspector" => "Show / hide inspector",
            "project-list" => "Project list", "project-grid" => "List / Grid projects",
            "YouTube" or "youtube-browser" => "My YouTube Videos…",
            "youtube-accounts" => "YouTube Accounts…", "youtube-list" => "Project list", "youtube-table" => "Table View",
            "youtube-open-editor" => "Edit selected", "youtube-open-direct" => "Open in Editor",
            "youtube-open-browser" => "Open in YouTube", "youtube-open-studio" => "Open in YouTube Studio", "youtube-project-open-studio" => "Open in YouTube Studio",
            "youtube-refresh" or "youtube-refresh-list" => "Refresh video details",
            "youtube-load-videos" or "youtube-load-playlists" => "Add segment",
            "youtube-details" => "Video Details…", "youtube-captions" => "Import transcript",
            "Editor Sections" => "Editor sections", "Segments" => "Segments",
            "Transcript Overlay" => "Transcript overlay",
            "caption-cycle" or "caption-off" or "caption-transcript" or "caption-ad-transcript" => "Transcript overlay",
            "Filter Projects by Source" or "projects-source-all" or "projects-source-local" or "projects-source-youtube" or "projects-reset-filters" or "projects-filter-dialog" => "Filter segments",
            "open-selected-project" or "open-gallery-window" => "Open editor in new window",
            "new-project" or "add" => "New project", "open-project" or "show-in-finder" => "Open project folder",
            "Import" => "Import", "import-assets" => "Import existing assets", "import-transcript" => "Import transcript",
            "import-summary" => "Import summary", "import-descriptions" => "Import descriptions", "filter-segments" => "Filter segments",
            "choose-playback-video" or "remove-playback-video" or "remove-original-audio" or "use-youtube-player" or "use-local-video-player" or "play-original-video" or "play-smaller-ai-copy" or "regenerate-ai-copy" or "Video Player" or "Original Video" or "Smaller AI Copy"
                or "open-original-video-file" or "reveal-original-video-file" or "open-ai-copy-file" or "reveal-ai-copy-file" => id,
            "import-original-audio" => "Import original audio", "import-ad-audio" => "Import AD audio",
            "Sort Segments" => "Sort segments",
            "sort-start" => "Sort by start time", "sort-duration-asc" => "Shortest duration first",
            "sort-duration-desc" => "Longest duration first", "sort-origin" => "Sort by origin",
            "open-configuration" => "Open project configuration",
            "remove-from-list" => "Remove from List",
            "rename-project" => "Rename", "trash-project" => "Move to Recycle Bin",
            "open-editor-window" => "Open editor in new window", "export" => "Export", "settings" or "project-settings" => "Settings",
            "close-window" => "Close window", "help" => "Help and keyboard shortcuts", "about" => "About Vidi Studio",
            "jump-to-time" => "Jump to Time…",
            "back" => "Rewind five seconds", "forward" => "Forward five seconds", "follow" => "Follow active segment",
            "summary-play" => "Play summary", "summary-from-start" => "Read summary from start",
            "summary-from-selection" => "Read summary from selection", "summary-read-selection" => "Read selected summary text",
            "summary-pause" => "Pause summary",
            "summary-previous-sentence" => "Previous summary sentence", "summary-next-sentence" => "Next summary sentence",
            "summary-previous-paragraph" => "Previous summary paragraph", "summary-next-paragraph" => "Next summary paragraph",
            "Summary Reading" or "Narration" or "Narration Audio" or "narration" or "synthesize-tts" or "synthesize-changed" => "Narration",
            "AD Segment Generation" => "Generate descriptions", "delete-descriptions" => "Delete selected",
            "review-narration-issues" => "Review Narration Issues…", "delete-narration" => "Delete narration",
            "copy-to" => "Copy",
            "delete-current" or "segment-delete-selected" => "Delete selected",
            "review-narration-voices" => "Review Narration Voices…",
            "segment-edit-mode" or "segment-edit-selected" => "Edit selected", "segment-select-all" => "Select all", "segment-deselect-all" => "Deselect all",
            "undo" => "Undo", "redo" => "Redo", "analyze" or "Analysis" or "reanalyze-selection" => "Analyze video",
            "prepare-video" => "Refresh video details", "transcribe" or "transcript" => "Transcript", "generate-summary" or "summary" => "Summary",
            "generate-ad-cues" or "descriptions" => "Descriptions", "ad-overview" => "Overview", "ad-transcript" => "AD Transcript",
            _ => id
        });
    }

    private (string Text, int Start, string Selected) SummarySelection()
    {
        if (summaryEditMode) return (SummaryEditorBox.Text, SummaryEditorBox.SelectionStart, SummaryEditorBox.SelectedText);
        var all = string.Join("\n", summaryLines.Select(line => line.Text));
        var offset = 0;
        foreach (var (block, text) in summaryLines)
        {
            if (!string.IsNullOrEmpty(block.SelectedText))
            {
                var start = Math.Clamp(block.SelectionStart.Offset, 0, text.Length);
                return (all, offset + start, block.SelectedText);
            }
            offset += text.Length + 1;
        }
        return (all, 0, "");
    }

    private async Task DeleteMenuContentAsync(string component)
    {
        await ShowLanguageDeletionAsync(component);
    }

    private async Task RunDesktopCommandAsync(string id, bool copyCurrentSectionOnly = false)
    {
        if (!CanRunDesktopCommand(id)) return;
        switch (id) {
            case "cloud-open": case "cloud-rename": case "cloud-remove": case "cloud-upload":
                if (ProjectManagementTarget() is { } cloudProject) await CloudActionAsync(id, cloudProject);
                return;
        }
        if (id == "focus-search") { FocusSearch(); return; }
        if (id == "clear-search") { ClearSearch(); return; }
        if (id == "open-search-result") { if (SelectedSearchHit is { } hit) await OpenSearchHitAsync(hit); return; }
        if (!desktopEditorVisible && id is "export" or "delete-content" or "prepare-video" or "analyze" or "transcribe" or "generate-summary" or "generate-ad-cues")
        {
            if (SelectedGalleryProject() is not { } selected) return;
            if (!string.Equals(Model.Project?.Folder, selected.Folder, StringComparison.OrdinalIgnoreCase)) Model.Open(selected.Folder);
        }
        var e = new RoutedEventArgs();
        switch (id)
        {
            case "open-gallery-window":
            case "open-selected-project":
                if (SelectedGalleryProject() is { } openingProject)
                    await OpenGalleryProjectAsync(openingProject, newWindow: id == "open-gallery-window");
                break;
            case "focus-search": FocusSearch(); break;
            case "clear-search": ClearSearch(); break;
            case "open-search-result": if (SelectedSearchHit is { } searchHit) await OpenSearchHitAsync(searchHit); break;
            case "projects-source-all":
            case "projects-source-cloud":
            case "projects-source-local":
            case "projects-source-youtube":
                ApplyGalleryFilters(id["projects-source-".Length..], Model.LanguageFilter, Model.AIProviderFilter); break;
            case "projects-sort-opened": Model.ProjectSort = "opened"; FilterGallery(); break;
            case "projects-sort-name": Model.ProjectSort = "name"; FilterGallery(); break;
            case "projects-sort-duration": Model.ProjectSort = "duration"; FilterGallery(); break;
            case "projects-sort-type": Model.ProjectSort = "type"; FilterGallery(); break;
            case "projects-filter-dialog": await ShowProjectFiltersAsync(); break;
            case "projects-reset-filters":
                GallerySearch.Text = "";
                ApplyGalleryFilters("all", "all", "all"); break;
            case "copy-to":
                var selected = Segments.SelectedItems.OfType<Models.Segment>().ToArray();
                var segmentIDs = selected.GroupBy(s => s.IsDescription ? "descriptions" : "transcript").ToDictionary(g => g.Key, g => g.Select(s => s.Id).ToArray());
                await ShowCopyToAsync(initialKinds: CopyDefaultKinds(copyCurrentSectionOnly), segmentIDs: Section.SelectedIndex is 0 or 2 or 3 ? segmentIDs : null);
                break;
            case "language-results":
                await ShowLanguageResultsDialogAsync();
                break;
            case "open-cloud-videos": await OpenCloudVideosAsync(); break;
            case "gemini-files-browser": await OpenGeminiFilesAsync(); break;
            case "new-cloud-project": await ShowNewProjectDialogAsync(youtube: false, fromStorage: true); break;
            case "new-youtube-project": await ShowNewProjectDialogAsync(youtube: true); break;
            case "new-project": await ShowNewProjectDialogAsync(false); break;
            case "youtube-accounts":
                if (youtubeBrowserRun != null) youtubeBrowserRun(id);
                else await ShowSettingsSectionAsync(8);
                break;
            case "youtube-open-browser":
                if (youtubeBrowserRun != null) youtubeBrowserRun(id); else if (ProjectManagementTarget() is { } youtubeProject) OpenProjectInYouTube(youtubeProject); break;
            case "youtube-list": case "youtube-table": case "youtube-open-editor": case "youtube-open-direct": case "youtube-open-studio":
            case "youtube-refresh-list": case "youtube-load-videos": case "youtube-load-playlists":
                if (youtubeBrowserCanRun?.Invoke(id) == true) youtubeBrowserRun?.Invoke(id); break;
            case "youtube-browser": await ShowYouTubeBrowserAsync(); break;
            case "youtube-details": await ShowYouTubeDetailsAsync(); break;
            case "youtube-refresh":
                if (!InspectorSplitView.IsPaneOpen) ToggleInspector_Click(this, e);
                await RefreshYouTubeInspectorAsync();
                break;
            case "youtube-project-open-studio":
                if (Model.Project is { } studioProject) OpenProjectInYouTubeStudio(studioProject);
                break;
            case "youtube-captions": await ShowYouTubeDetailsAsync(true); break;
            case "open-project": OpenProject_Click(this, e); break;
            case "remove-from-list":
                if (SelectedBrowserProject() is { } listedProject) RemoveProjectFromList(listedProject);
                break;
            case "delete-project": if (ProjectManagementTarget() is { } deletingProject) await DeleteProjectAsync(deletingProject); break;
            case "delete-content": await ShowLanguageDeletionAsync(); break;
            case "export": Export_Click(this, e); break;
            case "settings": Settings_Click(this, e); break;
            case "project-settings": if (ProjectManagementTarget() is { } settingsProject) await ShowSettingsSectionAsync(1, settingsProject); break;
            case "help": HelpSettings_Click(this, e); break;
            case "website": await Launcher.LaunchUriAsync(new Uri("https://vidistudio.varunmanojkumar.in/")); break;
            case "filter-segments": await ShowSegmentFilterAsync(); break;
            case "sort-segments": await ShowSegmentSortAsync(); break;
            case "clear-segment-filter": ClearSegmentFilter(); break;
            case "clear-segment-sort": SetSegmentSort("start"); break;
            case "sort-start": SortStart_Click(this, e); break;
            case "sort-duration-asc": SortDurationAsc_Click(this, e); break;
            case "sort-duration-desc": SortDurationDesc_Click(this, e); break;
            case "sort-origin": SortOrigin_Click(this, e); break;
            case "about": await ShowSettingsSectionAsync(7); break;
            case "close-window": CloseWindowDeferred(); return;
            case "open-editor-window": OpenEditor_Click(this, e); break;
            case "preview": TogglePreview_Click(this, e); break;
            case "toggle-timeline": ToggleTimeline_Click(this, e); break;
            case "toggle-thumbnail-images": ToggleThumbnailImages_Click(this, e); break;
            case "show-projects": ToggleLibrary_Click(this, e); break;
            case "show-inspector": ToggleInspector_Click(this, e); break;
            case "project-list": SetProjectLayout(false); break;
            case "project-grid": SetProjectLayout(true); break;
            case "fullscreen": FullScreen_Click(this, e); break;
            case "play": PlayPause_Click(this, e); break;
            case "stop": StopProjectPlayback(); Seek(0); break;
            case "back": Rewind_Click(this, e); break;
            case "forward": Forward_Click(this, e); break;
            case "jump-to-time": await ShowJumpToTimeAsync(); break;
            case "narration": Narration.IsOn = !Narration.IsOn; break;
            case "caption-cycle":
                var modes = new[] { "off", "transcript", "combined" };
                SetCaptionMode(modes[(Array.IndexOf(modes, Model.Settings.Get("captionDisplayMode", "off")) + 1) % modes.Length]); break;
            case "caption-off": SetCaptionMode("off"); break;
            case "caption-transcript": SetCaptionMode("transcript"); break;
            case "caption-ad-transcript": SetCaptionMode("combined"); break;
            case "transcript": Section.SelectedIndex = 0; break;
            case "summary": Section.SelectedIndex = 1; break;
            case "descriptions": Section.SelectedIndex = 2; break;
            case "ad-overview": Section.SelectedIndex = 4; break;
            case "ad-transcript": Section.SelectedIndex = 3; break;
            case "segment-edit-mode": EditMode_Click(this, e); break;
            case "add": case "reanalyze-selection": await EditSegment(null); break;
            case "segment-select-all": SelectAll_Click(this, e); break;
            case "segment-deselect-all": Deselect_Click(this, e); break;
            case "segment-one-edit":
            case "segment-one-play":
            case "segment-one-skip":
            case "segment-one-preview":
            case "segment-one-preview-stop":
            case "segment-one-synthesize":
            case "segment-one-rewrite":
            case "segment-one-import-audio":
            case "segment-one-delete-audio":
            case "segment-one-reanalyze":
            case "segment-one-delete":
                if (SingleSelectedSegment() is { } segment) await RunSegmentRowCommandAsync(id, segment);
                break;
            case "segment-edit-selected": Edit_Click(this, e); break;
            case "segment-delete-selected": DeleteSegments_Click(this, e); break;
            case "follow": Follow.IsOn = !Follow.IsOn; break;
            case "undo": Undo_Click(this, e); break;
            case "redo": Redo_Click(this, e); break;
            case "analyze": case "transcribe": case "generate-summary": case "generate-ad-cues": case "prepare-video":
                Command_Click(new Button { Tag = id }, e); break;
            case "synthesize-tts": await SynthesizeNarrationWithConfirmationAsync(); break;
            case "synthesize-changed": await SynthesizeNarrationWithConfirmationAsync(new[] { "--changed" }); break;
            case "review-narration-issues": ReviewNarrationIssues_Click(this, e); break;
            case "review-narration-voices":
                if (Model.NarrationVoiceUsageReport() is { } voiceReport) await ShowNarrationVoicesAsync(voiceReport);
                break;
            case "delete-narration": await DeleteMenuContentAsync("narration"); break;
            case "delete-descriptions": await DeleteMenuContentAsync("descriptions"); break;
            case "delete-current": await DeleteMenuContentAsync(Section.SelectedIndex switch { 0 => "transcript", 1 => "summary", _ => "descriptions" }); break;
            case "import-assets": await ImportExistingAssetsAsync(Models.ImportScope.All); break;
            case "import-transcript": await ImportExistingAssetsAsync(Models.ImportScope.Transcript); break;
            case "import-summary": await ImportExistingAssetsAsync(Models.ImportScope.Summary); break;
            case "import-descriptions": await ImportExistingAssetsAsync(Models.ImportScope.Descriptions); break;
            case "use-youtube-player": await SelectYouTubePlayerAsync(embedded: true); break;
            case "open-original-video-file":
            case "reveal-original-video-file":
            case "open-ai-copy-file":
            case "reveal-ai-copy-file":
                if (Model.Project is { } videoProject)
                {
                    var isCopy = id.EndsWith("ai-copy-file", StringComparison.Ordinal);
                    var path = isCopy ? videoProject.AnalysisCopy?.Path : videoProject.Source;
                    if (path != null) await OpenProjectVideoFileAsync(videoProject, path, isCopy, reveal: id.StartsWith("reveal-", StringComparison.Ordinal));
                }
                break;
            case "play-original-video": case "play-smaller-ai-copy":
                var useCopy = id == "play-smaller-ai-copy";
                if (Model.Project?.UsesAnalysisCopyForPlayback != useCopy)
                    await Model.RunAsync("set-copy-playback", new[] { "--playback-copy", useCopy ? "ai" : "original" });
                break;
            case "regenerate-ai-copy": await CreateOrRegenerateAnalysisCopyAsync(); break;
            case "use-local-video-player": await SelectYouTubePlayerAsync(embedded: false); break;
            case "choose-playback-video": await ChangeYouTubePlaybackAsync(remove: false); break;
            case "remove-playback-video": await ChangeYouTubePlaybackAsync(remove: true); break;
            case "import-original-audio": await ImportExistingAssetsAsync(Models.ImportScope.OriginalAudio); break;
            case "remove-original-audio": await RemoveOriginalAudioAsync(); break;
            case "import-ad-audio": await ImportExistingAssetsAsync(Models.ImportScope.ADAudio); break;
            case "show-in-finder": if (ProjectManagementTarget() is { } revealProject) await RevealProjectAsync(revealProject); break;
            case "open-configuration": if (ProjectManagementTarget() is { } configurationProject) await OpenProjectConfigurationAsync(configurationProject); break;
            case "rename-project": if (ProjectManagementTarget() is { } renameProject) await RenameProjectAsync(renameProject); break;
            case "trash-project": if (ProjectManagementTarget() is { } trashProject) await DeleteProjectAsync(trashProject); break;
            case "summary-zoom-in": SetSummaryZoom((Math.Floor(SummaryPanel.ZoomFactor * 10 + .001) + 1) / 10); break;
            case "summary-zoom-out": SetSummaryZoom((Math.Ceiling(SummaryPanel.ZoomFactor * 10 - .001) - 1) / 10); break;
            case "summary-zoom-reset": SetSummaryZoom(1); break;
            case "summary-play": if (readback.State == SummaryReadbackState.Paused) readback.Resume(); else await readback.PlayFromStartAsync(); break;
            case "summary-pause": readback.Pause(); break;
            case "summary-stop": readback.Stop(); break;
            case "summary-previous-sentence": ClearSummaryHighlight(); await readback.PreviousSentenceAsync(); break;
            case "summary-next-sentence": ClearSummaryHighlight(); await readback.NextSentenceAsync(); break;
            case "summary-previous-paragraph": ClearSummaryHighlight(); await readback.PreviousParagraphAsync(); break;
            case "summary-next-paragraph": ClearSummaryHighlight(); await readback.NextParagraphAsync(); break;
            case "summary-from-start": await readback.PlayFromStartAsync(); break;
            case "summary-from-selection": var selection = SummarySelection(); await readback.SpeakAsync(selection.Text[selection.Start..]); break;
            case "summary-read-selection": await readback.SpeakAsync(SummarySelection().Selected); break;
            default: throw new InvalidOperationException("Unknown desktop menu command: " + id);
        }
        UpdateDesktopMenuStates();
    }

    /// <summary>
    /// Closes after the current menu or keyboard handler returns. Calling Window.Close()
    /// synchronously from a menu click can abort with E_ABORT while the flyout is still
    /// dismissing, which previously surfaced as an "Action could not finish" dialog.
    /// </summary>
    private void CloseWindowDeferred()
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (windowClosed) return;
            var wasEditor = desktopEditorVisible;
            if (wasEditor && summaryEditMode && !await SaveSummaryChangesAsync()) return;
            if (wasEditor) App.ProjectLibrary();
            try { Close(); }
            catch (Exception ex)
            {
                Model.Engine.Log(ex.ToString());
                try { AppWindow.Destroy(); }
                catch (Exception fallback) { Model.Engine.Log(fallback.ToString()); }
            }
            if (wasEditor && windowClosed) App.ShowProjectLibrary();
        });
    }

    private void SetCaptionMode(string mode)
    {
        Model.Settings.Set("captionDisplayMode", mode); Model.Settings.Save(); UpdateCaptions();
    }
    private void SetProjectLayout(bool grid)
    {
        if (desktopEditorVisible)
        {
            ProjectGrid.Visibility = grid ? Visibility.Visible : Visibility.Collapsed;
            ProjectList.Visibility = grid ? Visibility.Collapsed : Visibility.Visible;
            ProjectSplitView.IsPaneOpen = true;
        }
        else
        {
            var selected = SelectedGalleryProject();
            GalleryGrid.Visibility = grid ? Visibility.Visible : Visibility.Collapsed;
            GalleryTable.Visibility = grid ? Visibility.Collapsed : Visibility.Visible;
            GalleryGrid.SelectedItem = selected; GalleryList.SelectedItem = selected;
        }
        Model.Settings.Set("projectPresentation", grid ? "grid" : "list"); Model.Settings.Save();
        UpdateEditorProjectButtons();
        UpdateDesktopMenuStates();
    }
}
