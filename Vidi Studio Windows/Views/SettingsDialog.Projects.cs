using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Linq;
using Vidi_Studio_Windows.Models;
using Vidi_Studio_Windows.Services;
using Vidi_Studio_Windows.ViewModels;

namespace Vidi_Studio_Windows.Views;

public sealed partial class SettingsDialog
{
    private StudioProject? projectTarget;
    private bool allowClosedProjectTarget;
    private bool changingProjectChoice;
    private string projectChoiceSignature = "";
    private string ProjectChoiceSignature() => string.Join("\n", App.OpenEditorProjects.Select(p => p.Folder + "|" + p.AccessibleProjectName)) + "|" + projectTarget?.Folder + "|" + projectTarget?.Name;
    public void SetProjectTarget(StudioProject? project) {
        if (project != null) { projectTarget = project; allowClosedProjectTarget = !App.OpenEditorProjects.Any(p => string.Equals(p.Folder, project.Folder, StringComparison.OrdinalIgnoreCase)); }
        if (sectionList?.SelectedIndex == 1 && currentSectionPanel is { } panel) { panel.Children.Clear(); BuildProjects(panel); }
    }
    private ToggleSwitch? projectNarrationToggle;
    private ToggleSwitch? projectFollowToggle;
    private bool applyingProjectPlaybackPreference;
#if DEBUG
    private bool projectsPageEmpty;
#endif

    /// <summary>
    /// Mirrors macOS Settings → Projects: the section always exists, but it lists the
    /// playback toggles only while a project is open and shows an empty state otherwise.
    /// </summary>
    private void BuildProjects(StackPanel panel)
    {
        projectChoiceSignature = ProjectChoiceSignature();
        projectNarrationToggle = null;
        projectFollowToggle = null;
        var choices = App.OpenEditorProjects.ToList();
        if (projectTarget != null && allowClosedProjectTarget && !choices.Any(p => string.Equals(p.Folder, projectTarget.Folder, StringComparison.OrdinalIgnoreCase))) choices.Insert(0, projectTarget);
        var project = choices.FirstOrDefault(p => string.Equals(p.Folder, projectTarget?.Folder, StringComparison.OrdinalIgnoreCase)) ?? choices.FirstOrDefault();
        if (project == null || string.IsNullOrWhiteSpace(project.Id))
        {
#if DEBUG
            projectsPageEmpty = true;
#endif
            panel.Children.Add(new TextBlock
            {
                Text = "Open projects",
                FontSize = 20,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(EmptyProjectsCard());
            return;
        }

#if DEBUG
        projectsPageEmpty = false;
#endif
        projectTarget = project;
        var chooser = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(chooser, "Project settings for");
        AutomationProperties.SetAutomationId(chooser, "settings-project-choice");
        foreach (var choice in choices)
        {
            var option = new ComboBoxItem { Content = choice.Name, Tag = choice };
            AutomationProperties.SetName(option, choice.AccessibleProjectName);
            chooser.Items.Add(option);
            if (ReferenceEquals(choice, project)) chooser.SelectedItem = option;
        }
        chooser.SelectionChanged += (_, _) => {
            if (changingProjectChoice || chooser.SelectedItem is not ComboBoxItem { Tag: StudioProject selected }) return;
            changingProjectChoice = true;
            try { projectTarget = selected; allowClosedProjectTarget = !App.OpenEditorProjects.Any(p => p.Folder == selected.Folder); panel.Children.Clear(); BuildProjects(panel); }
            finally { changingProjectChoice = false; }
        };
        CompactRow(CompactGroup(panel,"Project"),"Project settings for",chooser,true);
        panel.Children.Add(new TextBlock
        {
            Text = project.Name,
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        var rows = new StackPanel { Spacing = 0 };
        var card = CompactCard(rows);
        projectNarrationToggle = AddProjectToggle(rows,
            "Narration during playback",
            "Turns synchronized narration on or off for " + project.Name + " and remembers the choice for this project",
            ProjectPlaybackPreferences.NarrationEnabled(model.Settings, project),
            enabled => SetProjectNarration(project, enabled));
        projectFollowToggle = AddProjectToggle(rows,
            "Follow synchronized transcript",
            "Follows the active transcript or description while " + project.Name + " plays",
            ProjectPlaybackPreferences.FollowEnabled(model.Settings, project),
            enabled => SetProjectFollow(project, enabled));
        panel.Children.Add(card);
        if (menuOwner != null) panel.Children.Add(new ProjectSourcesSettingsControl(this, menuOwner, project));
    }

    private void ReceiveOpenProjectsChanged() {
        if (closed) return;
        DispatcherQueue.TryEnqueue(() => {
            if (!closed && !App.HasMainWindows) { Hide(); return; }
            if (closed || sectionList?.SelectedIndex != 1 || currentSectionPanel is not { } panel) return;
            if (projectChoiceSignature != ProjectChoiceSignature()) { panel.Children.Clear(); BuildProjects(panel); }
        });
    }

    private ToggleSwitch? AddProjectToggle(StackPanel panel, string label, string hint, bool isOn, Action<bool> changed)
    {
        var toggle = new ToggleSwitch
        {
            IsOn = isOn,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(toggle, label);
        AutomationProperties.SetHelpText(toggle, hint);
        ToolTipService.SetToolTip(toggle, hint);
        toggle.Toggled += (_, _) =>
        {
            if (applyingProjectPlaybackPreference) return;
            changed(toggle.IsOn);
        };
        CompactRow(panel,label,CompactSettingsControl(toggle));
        return toggle;
    }

    private void SetProjectNarration(StudioProject project, bool enabled)
    {
        ProjectPlaybackPreferences.SetNarrationEnabled(model.Settings, project, enabled);
        status.Text = enabled
            ? "Narration will play during this project's video playback."
            : "Narration is off during this project's video playback.";
    }

    private void SetProjectFollow(StudioProject project, bool enabled)
    {
        ProjectPlaybackPreferences.SetFollowEnabled(model.Settings, project, enabled);
        status.Text = enabled
            ? "The active transcript or description will follow playback in this project."
            : "Playback will not follow the active transcript or description in this project.";
    }

    /// <summary>
    /// Opening or closing a project while Settings is visible keeps the Projects page in step
    /// with the editor instead of leaving a stale list or empty state on screen.
    /// </summary>
    private void ReceiveModelProjectChange(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(StudioViewModel.Project) or nameof(StudioViewModel.Busy)) || closed || sectionList?.SelectedIndex != 1) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (closed || sectionList?.SelectedIndex != 1 || currentSectionPanel is not { } panel) return;
            if (projectChoiceSignature != ProjectChoiceSignature()) { panel.Children.Clear(); BuildProjects(panel); }
            else if (e.PropertyName == nameof(StudioViewModel.Busy) &&
                panel.Children.OfType<Border>().FirstOrDefault()?.Child is StackPanel content &&
                content.Children.OfType<DropDownButton>().SingleOrDefault() is { } button)
                button.IsEnabled = !model.Busy;
        });
    }

    private void ReceiveProjectPlaybackPreference(ProjectPlaybackPreferenceChange change)
    {
        if (closed || (projectTarget ?? model.Project) is not { } project || project.Id != change.ProjectId) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (closed || (projectTarget ?? model.Project) is not { } current || current.Id != change.ProjectId) return;
            applyingProjectPlaybackPreference = true;
            try
            {
                if (change.Preference == ProjectPlaybackPreference.Narration && projectNarrationToggle != null)
                    projectNarrationToggle.IsOn = change.Enabled;
                else if (change.Preference == ProjectPlaybackPreference.Follow && projectFollowToggle != null)
                    projectFollowToggle.IsOn = change.Enabled;
            }
            finally { applyingProjectPlaybackPreference = false; }
        });
    }

    private Border EmptyProjectsCard()
    {
        var content = new StackPanel
        {
            Spacing = 10,
            Padding = new Thickness(24, 20, 24, 20),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        content.Children.Add(new FontIcon
        {
            Glyph = "\uE8F1",
            FontSize = 34,
            Opacity = .65,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        content.Children.Add(new TextBlock
        {
            Text = "No Open Projects",
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center
        });
        content.Children.Add(new TextBlock
        {
            Text = "Open a project to manage its project-specific settings.",
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Opacity = .72,
            MaxWidth = 420
        });
        var openProject = new DropDownButton
        {
            HorizontalAlignment = HorizontalAlignment.Center, IsEnabled = !model.Busy,
            Flyout = BuildOpenProjectMenu(), ContextFlyout = BuildOpenProjectMenu()
        };
        var buttonContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttonContent.Children.Add(MenuIcons.Create("show-in-finder"));
        buttonContent.Children.Add(new TextBlock { Text = "Open Project…" });
        openProject.Content = buttonContent;
        AutomationProperties.SetName(openProject, "Open Project…");
        AutomationProperties.SetAutomationId(openProject, "settings-open-listed-project");
        content.Children.Add(openProject);
        return new Border
        {
            Style = (Style)Application.Current.Resources["SettingsProjectCardStyle"],
            Padding = new Thickness(12),
            Child = content
        };
    }

    private MenuFlyout BuildOpenProjectMenu()
    {
        var menu = MenuAccessKeys.Create();
        bool CanOpen() => !closed && !model.Busy && !App.OpenEditorProjects.Any();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (!CanOpen()) return;
            var projects = model.ListedProjectsForOpening();
            if (projects.Count == 0)
            {
                var gallery = new MenuFlyoutItem { Text = "Show All Projects", Icon = MenuIcons.Create("All Projects") };
                gallery.Click += (_, _) =>
                {
                    if (!CanOpen()) return;
                    Hide();
                    App.ProjectLibrary().BringToForeground();
                };
                menu.Items.Add(gallery);
            }
            else
            {
                foreach (var project in projects)
                {
                    var item = new MenuFlyoutItem { Text = project.Name,
                        Icon = MenuIcons.Create(project.IsYouTube ? "YouTube" : project.CloudVideo != null ? "Cloud Storage Videos" : "Local Videos"),
                        Tag = project.Folder };
                    AutomationProperties.SetName(item, project.AccessibleProjectName);
                    item.Click += async (_, _) =>
                    {
                        if (CanOpen()) await (menuOwner ?? App.ProjectLibrary()).OpenGalleryProjectAsync(project, confirmationOwner: this);
                    };
                    menu.Items.Add(item);
                }
            }
            MenuAccessKeys.Assign(menu.Items);
        };
        return menu;
    }

#if DEBUG
    internal void VerifyEmptyProjectsSettingsForSmokeTest()
    {
        NavigateForSmokeTest(1);
        if (!projectsPageEmpty || projectNarrationToggle != null || projectFollowToggle != null)
            throw new InvalidOperationException("Projects settings did not show the No Open Projects empty state.");
        layout.UpdateLayout();
        var card = currentSectionPanel!.Children.OfType<Border>().Single();
        var content = (StackPanel)card.Child;
        var openProject = content.Children.OfType<DropDownButton>().Single();
        if (!openProject.IsEnabled || openProject.Flyout is not MenuFlyout || openProject.ContextFlyout is not MenuFlyout ||
            AutomationProperties.GetName(openProject) != "Open Project…")
            throw new InvalidOperationException("Empty Projects settings must expose the accessible library picker and its context menu.");
        void CheckCentered(FrameworkElement element)
        {
            var origin = element.TransformToVisual(card).TransformPoint(new Windows.Foundation.Point());
            if (element.ActualWidth <= 0 || element.ActualHeight <= 0 ||
                Math.Abs(origin.X + element.ActualWidth / 2 - card.ActualWidth / 2) > 1 ||
                origin.X < -1 || origin.X + element.ActualWidth > card.ActualWidth + 1)
                throw new InvalidOperationException($"The empty Projects card must center its content. {element.GetType().Name} x={origin.X} width={element.ActualWidth}, card width={card.ActualWidth}.");
        }
        CheckCentered(content);
        foreach (var element in content.Children.OfType<FrameworkElement>()) CheckCentered(element);
        var position = content.TransformToVisual(card).TransformPoint(new Windows.Foundation.Point());
        if (Math.Abs(position.Y + content.ActualHeight / 2 - card.ActualHeight / 2) > 1)
            throw new InvalidOperationException("The empty Projects content must also have balanced vertical padding.");
        var fill = ((SolidColorBrush)card.Background).Color;
        var surface = ((SolidColorBrush)layout.Background).Color;
        static double Blend(double foreground, double background, double opacity) => foreground * opacity + background * (1 - opacity);
        var red = Blend(fill.R, surface.R, fill.A / 255d);
        var green = Blend(fill.G, surface.G, fill.A / 255d);
        var blue = Blend(fill.B, surface.B, fill.A / 255d);
        if (!new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast && (layout.ActualTheme == ElementTheme.Dark ? red + green + blue > 384 : red + green + blue < 540))
            throw new InvalidOperationException("The empty Projects card did not follow the Settings window theme.");
        static double Linear(double channel) => channel / 255d <= .04045 ? channel / 255d / 12.92 : Math.Pow((channel / 255d + .055) / 1.055, 2.4);
        static double Luminance(double r, double g, double b) => .2126 * Linear(r) + .7152 * Linear(g) + .0722 * Linear(b);
        var background = Luminance(red, green, blue);
        foreach (var text in content.Children.OfType<TextBlock>())
        {
            if (text.TextAlignment != TextAlignment.Center || text.IsTextTrimmed)
                throw new InvalidOperationException("The empty Projects message must be centered and readable at compact widths.");
            var foreground = ((SolidColorBrush)text.Foreground).Color;
            var opacity = foreground.A / 255d * text.Opacity;
            var luminance = Luminance(Blend(foreground.R, red, opacity), Blend(foreground.G, green, opacity), Blend(foreground.B, blue, opacity));
            if ((Math.Max(background, luminance) + .05) / (Math.Min(background, luminance) + .05) < 4.5)
                throw new InvalidOperationException("The empty Projects message is unreadable in the current theme.");
        }
    }
    internal async System.Threading.Tasks.Task VerifyOpenListedProjectForSmokeTestAsync(string folder)
    {
        VerifyEmptyProjectsSettingsForSmokeTest();
        var card = currentSectionPanel!.Children.OfType<Border>().Single();
        var button = ((StackPanel)card.Child).Children.OfType<DropDownButton>().Single();
        var localProject = StudioProject.Load(folder);
        var name = localProject.Name;
        var duplicateFolder = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(folder)!, "settings-menu-" + Guid.NewGuid());
        System.IO.Directory.CreateDirectory(duplicateFolder);
        try
        {
            var manifest = System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(
                System.IO.Path.Combine(folder, "project.json")))!.AsObject();
            manifest["id"] = Guid.NewGuid().ToString();
            manifest["sourceType"] = "youtube";
            manifest["source"] = "";
            manifest["youtubeURL"] = "https://www.youtube.com/watch?v=TESTvideo01";
            manifest["youtubePlaybackVideo"] = new System.Text.Json.Nodes.JsonObject
            {
                ["path"] = "source.mp4", ["sourceName"] = "source.mp4", ["thumbnail"] = "", ["duration"] = localProject.Duration
            };
            System.IO.File.Copy(localProject.Resolve(localProject.Source), System.IO.Path.Combine(duplicateFolder, "source.mp4"));
            System.IO.File.WriteAllText(System.IO.Path.Combine(duplicateFolder, "project.json"), manifest.ToJsonString());
            MenuFlyoutItem FindProject(MenuFlyout menu, string path) => menu.Items.OfType<MenuFlyoutItem>().Single(item =>
                string.Equals(item.Tag as string, path, StringComparison.OrdinalIgnoreCase) && item.Icon != null);
            string PeerName(FrameworkElement element) =>
                Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(element)?.GetName() ?? "";
            var sources = new[] { (Folder: folder, Source: "Local video"), (Folder: duplicateFolder, Source: "YouTube video") };
            void VerifyNames(MenuFlyout menu)
            {
                foreach (var (path, source) in sources)
                {
                    var item = FindProject(menu, path);
                    if (item.Text != name || PeerName(item) != $"{name}, {source}")
                        throw new InvalidOperationException($"Open Project must show the name and expose the {source} source to UI Automation.");
                }
            }
            var context = (MenuFlyout)button.ContextFlyout;
            context.ShowAt(button);
            await System.Threading.Tasks.Task.Delay(100);
            VerifyNames(context);
            context.Hide();
            await System.Threading.Tasks.Task.Delay(100);
            if (App.OpenEditorProjects.Any())
                throw new InvalidOperationException("Showing the library menu must not open a project.");
            var picker = (MenuFlyout)button.Flyout;
            picker.ShowAt(button);
            await System.Threading.Tasks.Task.Delay(100);
            VerifyNames(picker);
            var peer = new Microsoft.UI.Xaml.Automation.Peers.MenuFlyoutItemAutomationPeer(FindProject(picker, folder));
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer.GetPattern(
                Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            for (var attempt = 0; attempt < 200; attempt++)
            {
                if (App.OpenEditorProjects.FirstOrDefault(item => string.Equals(item.Folder, folder, StringComparison.OrdinalIgnoreCase)) is { } opened
                    && !projectsPageEmpty)
                {
                    MainWindow? youtubeEditor = null;
                    try
                    {
                        youtubeEditor = App.OpenOrActivateEditor(duplicateFolder);
                        for (var refresh = 0; refresh < 40; refresh++)
                        {
                            layout.UpdateLayout();
                            var chooser = SpeechItems<ComboBox>(currentSectionPanel!).FirstOrDefault(item =>
                                AutomationProperties.GetAutomationId(item) == "settings-project-choice");
                            if (chooser?.Items.Count == 2)
                            {
                                chooser.IsDropDownOpen = true;
                                foreach (var (path, source) in sources)
                                {
                                    var item = chooser.Items.OfType<ComboBoxItem>().Single(option =>
                                        option.Tag is StudioProject project && string.Equals(project.Folder, path, StringComparison.OrdinalIgnoreCase));
                                    if (!Equals(item.Content, name) || PeerName(item) != $"{name}, {source}")
                                        throw new InvalidOperationException($"Project Settings must show the name and expose the {source} source to UI Automation.");
                                }
                                chooser.IsDropDownOpen = false;
                                await menuOwner!.VerifyGalleryProjectSourcesForSmokeTestAsync(name, sources);
                                return;
                            }
                            await System.Threading.Tasks.Task.Delay(100);
                        }
                        throw new InvalidOperationException("Both test projects must appear in the open project picker.");
                    }
                    finally
                    {
                        youtubeEditor?.Close();
                        App.EditorForProject(opened).Close();
                    }
                }
                await System.Threading.Tasks.Task.Delay(40);
            }
            throw new InvalidOperationException("Selecting the project must open its editor and update the Projects settings tab.");
        }
        finally
        {
            System.IO.Directory.Delete(duplicateFolder, recursive: true);
        }
    }

    internal void VerifyProjectPlaybackSettingsForSmokeTest()
    {
        NavigateForSmokeTest(1);
        if (model.Project is not { } project)
            throw new InvalidOperationException("The Projects settings check needs an open project.");
        if (projectsPageEmpty || projectNarrationToggle == null || projectFollowToggle == null)
            throw new InvalidOperationException("Projects settings did not list the open project's playback toggles.");
        var originalNarration = projectNarrationToggle.IsOn;
        var originalFollow = projectFollowToggle.IsOn;
        try
        {
            var expectedNarration = !originalNarration;
            projectNarrationToggle.IsOn = expectedNarration;
            if (ProjectPlaybackPreferences.NarrationEnabled(model.Settings, project) != expectedNarration)
                throw new InvalidOperationException("Narration during playback was not saved in the project.");
            var expectedFollow = !originalFollow;
            projectFollowToggle.IsOn = expectedFollow;
            if (ProjectPlaybackPreferences.FollowEnabled(model.Settings, project) != expectedFollow)
                throw new InvalidOperationException("Follow synchronized transcript was not saved in the project.");
        }
        finally
        {
            projectNarrationToggle.IsOn = originalNarration;
            projectFollowToggle.IsOn = originalFollow;
        }
        if (ProjectPlaybackPreferences.NarrationEnabled(model.Settings, project) != originalNarration ||
            ProjectPlaybackPreferences.FollowEnabled(model.Settings, project) != originalFollow)
            throw new InvalidOperationException("Restoring the project playback toggles did not save the restored choices.");
    }
#endif
}
