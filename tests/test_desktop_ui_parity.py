"""Reject regressions on either desktop, including mutations of the owning source."""
import importlib.util
import os
import subprocess
import sys
import tempfile
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('desktop_ui_contract', ROOT / 'script/check_desktop_ui_parity.py')
contract = importlib.util.module_from_spec(spec)
spec.loader.exec_module(contract)

class DesktopUILayoutParityTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        workspace = Path(os.environ.get('VIDISTUDIO_DESKTOP_WORKSPACE', ROOT.parent))
        if not all((workspace / name).is_dir() for name in ['VidiStudio Mac','Vidi-Studio-Windows']):
            raise unittest.SkipTest('Paired desktop source checks need both checkouts; native parity remains unverified.')
        cls.source = contract.sources(workspace)

    def test_youtube_fetch_progress_is_separate_from_errors(self):
        path = 'Windows/Views/NewProjectDialog.cs'
        self.mutated(path, 'youtubeLoadingRing.IsActive = true;', '', 'YouTube fetch must show accessible progress')
        self.mutated(path, 'youtubeLoading.Visibility = Visibility.Visible;',
                     'youtubeStatus.Text = "Fetching video details…"; youtubeLoading.Visibility = Visibility.Visible;',
                     'YouTube progress cannot appear as an error')

    def test_inspector_refresh_defaults_to_the_real_youtube_service(self):
        self.mutated('Windows/MainWindow.YouTube.cs', 'YouTubeMetadataClient ?? YouTubeService.Shared',
                     'YouTubeMetadataClient', 'linked YouTube videos must retain metadata lookup')

    def test_short_editor_keeps_timed_text_visible_and_voice_identifiable(self):
        for path, marker in (
            ('Windows/MainWindow.xaml', 'SizeChanged="Segments_SizeChanged"'),
            ('Windows/MainWindow.xaml', 'AutomationProperties.Name="{Binding ProviderLabel}"'),
            ('Windows/MainWindow.xaml.cs', 'Grid.SetRow(body, compact ? 0 : 1)'),
            ('Windows/MainWindow.xaml.cs', 'Grid.SetRow(details, compact ? 1 : 0)'),
        ):
            with self.subTest(marker=marker):
                self.mutated(path, marker, '', 'keep timed text and its provider accessible')

    def test_narration_switch_reuses_one_speech_engine_picker(self):
        for marker in ('speechEngineGroup.Children.Remove(speechEngineRow)', 'narrationGroup.Children.Add(speechEngineRow)'):
            with self.subTest(marker=marker):
                self.mutated('Windows/Views/SettingsDialog.cs', marker, '', 'retain one labelled speech engine picker')

    def test_editor_synthesizes_the_saved_cue_even_if_the_filter_hides_it(self):
        for path, marker in (
            ('Mac/ContentView.swift', 'synthesizeSegmentNarration(originalCue.id, in: saved)'),
            ('Windows/MainWindow.xaml.cs', 'current.Cues.FirstOrDefault(item => item.Id == draft.Id)'),
            ('Windows/MainWindow.xaml.cs', 'savedCue.Text == draft.Text'),
            ('Windows/MainWindow.xaml.cs', 'await SynthesizeSegmentNarrationAsync(savedCue)'),
            ('Windows/MainWindow.Commands.cs', 'await SynthesizeSegmentNarrationAsync(segment)'),
        ):
            with self.subTest(marker=marker):
                self.mutated(path, marker, '', 'share guarded narration after saving')

    def test_project_choices_and_gallery_announce_source(self):
        for path, marker in (
            ('Mac/SettingsView.swift', 'Text(project.name).accessibilityLabel(project.accessibleProjectName)'),
            ('Mac/ProjectBrowserPage.swift', '.accessibilityLabel(project.accessibleProjectName)'),
            ('Mac/ProjectGridView.swift', r'\(project.accessibleProjectName), duration'),
            ('Windows/Views/SettingsDialog.Projects.cs', 'AutomationProperties.SetName(item, project.AccessibleProjectName)'),
            ('Windows/Views/SettingsDialog.Projects.cs', 'AutomationProperties.SetName(option, choice.AccessibleProjectName)'),
            ('Windows/Models/StudioProject.cs', '$"{AccessibleProjectName}, {ProjectSubtitleAnnouncement}'),
        ):
            with self.subTest(path=path, marker=marker):
                self.mutated(path, marker, 'removed', 'must announce their source')

    def test_settings_page_icons_and_empty_projects_alignment(self):
        for path, original, changed, reason in (
            ('Mac/SettingsView.swift', 'settingsSectionLabel(section)', 'Text(section)', 'reuse the sidebar icons'),
            ('Windows/Views/SettingsDialog.cs', 'headingIcon.Glyph = glyphs[section]', 'headingIcon.Glyph = ""', 'reuse the sidebar icons'),
            ('Mac/SettingsView.swift', '.frame(maxWidth: .infinity, alignment: .center)',
             '.frame(maxWidth: .infinity, alignment: .leading)', 'center in the full grouped card'),
            ('Windows/Views/SettingsDialog.Projects.cs', 'CheckCentered(element)', 'CheckCentered(content)', 'native center alignment checks'),
        ):
            with self.subTest(path=path, original=original):
                self.mutated(path, original, changed, reason)

    def test_empty_projects_picker_reuses_the_library_route(self):
        for path, marker in (
            ('Mac/SettingsView.swift', 'studio.prepareProjectForEditor(project, fromGallery: true)'),
            ('Windows/Views/SettingsDialog.Projects.cs', '.OpenGalleryProjectAsync(project, confirmationOwner: this)'),
        ):
            with self.subTest(path=path):
                self.mutated(path, marker, 'removed', 'Empty Projects must open a listed project')

    def test_provider_precedes_generation_languages_in_both_settings_windows(self):
        for path, marker in (
            ('Mac/OpenAISettings.swift', 'defaultLanguagePicker(forYouTube: false)'),
            ('Windows/Views/SettingsDialog.OpenAI.cs', 'refreshLanguages = BuildOutputLanguages(providers);'),
            ('Mac/ProjectSourcesSettingsView.swift', 'projectLanguagePicker(project)'),
            ('Windows/Views/ProjectSourcesSettingsControl.cs', 'editor.AddProjectLanguageSetting(providers, project, ReloadProject)'),
            ('Windows/MainWindow.ProjectSettings.cs', 'AttachLanguageChoices(picker)'),
        ):
            with self.subTest(path=path):
                modified = self.source.copy()
                modified[path] = modified[path].replace(marker, 'removed')
                with self.assertRaisesRegex(ValueError, 'Provider-aware settings'):
                    contract.validate(modified)

    def test_provider_verification_and_current_segment_history(self):
        for path, token in (
            ('Mac/AIKeyBanner.swift', '@AppStorage("dismissedAIKeyWarning")'),
            ('Mac/ProjectBrowserPage.swift', 'AIKeyBanner(notice: keyNotice'),
            ('Mac/ContentView.swift', 'AIKeyBanner(notice: studio.keyNotice(for: project)'),
            ('Windows/App.xaml.cs', 'window.HideKeyWarning()'),
            ('Windows/MainWindow.xaml.cs', 'App.KeyWarningDismissed'),
            ('Mac/AudioSources.swift', 'selection.originalAudioTranscription = false'),
            ('Mac/AudioSources.swift', 'remove.labelStyle(.iconOnly)'),
            ('Mac/AudioSources.swift', '.accessibilityLabel("Remove Selection")'),
            ('Mac/ContentView.swift', 'iconOnlyRemoval: true'),
            ('Windows/Views/NewProjectDialog.cs', 'iconOnlyRemoval: true'),
            ('Windows/Views/ImportAssetsDialog.cs', 'if (!iconOnlyRemoval) remove.Content = clearTitle;'),
            ('Windows/Views/ImportAssetsDialog.cs', 'OriginalAudioTranscription: HasSelectedOriginalAudio'),
            ('Windows/Views/NewProjectDialog.cs', 'OriginalAudioTranscription = IsYouTube'),
            ('Mac/OpenAISettings.swift', 'APIKeyCopyButton(provider: "OpenAI"'),
            ('Mac/GeminiAPISettingsView.swift', 'APIKeyCopyButton(provider: "Gemini"'),
            ('Mac/OpenAISettings.swift', 'APIKeyClipboard.canCopy(input)'),
            ('Mac/GeminiAPISettingsView.swift', 'APIKeyClipboard.canCopy(apiKey)'),
            ('Windows/Views/SettingsDialog.OpenAI.cs', 'button.IsEnabled = !string.IsNullOrWhiteSpace(field.Password)'),
            ('Windows/Views/SettingsDialog.OpenAI.cs', 'copy.Visibility != Visibility.Visible'),
            ('Windows/Views/SettingsDialog.OpenAI.cs', 'Grid.SetColumn(copy, 2)'),
            ('Windows/Views/SettingsDialog.Gemini.cs', 'Grid.SetColumn(copy, 2)'),
            ('Mac/OpenAISettings.swift', 'APIKeyStatusIcon(symbol: statusSymbol'),
            ('Mac/GeminiAPISettingsView.swift', 'APIKeyStatusIcon(symbol: keyStatusSymbol'),
            ('Mac/OpenAISettings.swift', 'VStack(alignment: .leading, spacing: 8) { connectionButtons }'),
            ('Windows/Views/SettingsDialog.OpenAI.cs', 'Grid.SetColumn(icon, 1)'),
            ('Windows/Views/SettingsDialog.OpenAI.cs', 'PasswordRevealMode.Hidden'),
            ('Mac/ProcessingHistory.swift', 'history(result.recordedRows[index].processing'),
            ('Mac/ProcessingHistory.swift', 'processingResult(kind, language: overviewLanguageCode)'),
            ('Mac/AIModelDisplay.swift', 'total == 1 ? "segment" : "segments"'),
            ('Mac/ADOverviewView.swift', 'ForEach(sourceProject.overviewProcessing'),
            ('Mac/LanguageResults.swift', 'if !overview, let result'),
            ('Mac/LanguageResults.swift', 'AIModelDisplay.active(provider.title'),
            ('Mac/OpenAISettings.swift', '($0, AIModelDisplay.name($0))'),
            ('Windows/Models/AIModelDisplay.cs', 'total == 1 ? "segment" : "segments"'),
            ('Windows/Models/ProcessingHistory.cs', 'project.ProcessingResult(kind, project.OverviewLanguageCode)'),
            ('Windows/MainWindow.LanguageResults.cs', 'CurrentLanguageKinds.Contains(kind)'),
            ('Windows/MainWindow.Presentation.cs', 'in p.OverviewProcessing()'),
            ('Windows/Views/SettingsDialog.OpenAI.cs', 'new AIChoice(id, Models.AIModelDisplay.Name(id))'),
            ('Mac/ContentView.swift', 'filter-narration-provider'),
            ('Windows/MainWindow.SegmentFilter.cs', 'filter-text-provider'),
            ('Windows/MainWindow.Commands.cs', 'ReturnFocusFromProjectPane(ProjectSplitView)'),
            ('Mac/VidiStudioApp.swift', '.windowResizability(.contentMinSize)'),
            ('Mac/SettingsWindowChrome.swift', '[.fullSizeContentView, .resizable]'),
            ('Mac/ContentView.swift', 'scroll.scrollTo("ai-processing-history", anchor: .top)'),
            ('Windows/MainWindow.Inspector.cs', 'header.Focus(FocusState.Keyboard)'),
            ('Mac/StudioModel.swift', 'OpenAICatalog.bundled?.voices.contains(settings.openAIVoice)'),
            ('Mac/ProjectIntegrityView.swift', 'Check the selected voice and connection in Settings.'),
            ('Windows/ViewModels/StudioViewModel.cs', 'Contains(Settings.SpeechValue("openAIVoice"))'),
            ('Windows/MainWindow.Accessibility.cs', 'await WaitForMenuCloseAsync(context)'),
            ('Windows/Views/SettingsDialog.cs', 'ReferenceEquals(profile, SpeechDraft)'),
            ('Windows/Views/SettingsDialog.OpenAI.cs', 'field.Loaded += FocusSource'),
            ('Mac/OpenAISettings.swift', '.selectionDisabled(!canSelect(option.0))'),
            ('Mac/OpenAISettings.swift', '.disabled(!enabled || !canSelect(item.0))'),
            ('Mac/SettingsView.swift', '.selectionDisabled(!studio.canSelectNarrationEngine("openai"))'),
            ('Mac/SettingsView.swift', '.selectionDisabled(!studio.canSelectNarrationEngine("gemini"))'),
            ('Mac/LanguageResults.swift', '!studio.canSelectProvider(provider.rawValue)'),
            ('Windows/Views/SettingsDialog.OpenAI.cs', 'row.IsEnabled = CanSelect?.Invoke(item) != false'),
            ('Windows/Views/SettingsDialog.OpenAI.cs', 'field.SelectedItem = previous'),
            ('Windows/Views/SettingsDialog.cs', 'if (!CanSelectNarrationEngine(selected.Id))'),
            ('Windows/MainWindow.LanguageResults.cs', '!selected && CanChoose(provider)'),
            ('Windows/MainWindow.LanguageResults.cs', 'AddHistory(selectedSegmentHistory, result, row.Processing'),
        ):
            with self.subTest(path=path, token=token):
                self.mutated(path, token, '', 'AI provider settings or segment history')

    def test_inspector_separates_saved_work_from_preferences(self):
        for path in ("Mac/LanguageResults.swift", "Windows/MainWindow.LanguageResults.cs"):
            with self.subTest(path=path):
                self.mutated(path, '"Created with · "', '"Created with · " + "Next run"', 'keep future provider choices in Settings')

    def test_editor_preview_shares_height_with_section(self):
        self.mutated('Windows/MainWindow.xaml', 'Height="2*" MaxHeight="320"', 'Height="150"', 'share available height')

    def test_both_desktops_preserve_the_layout_contract(self): contract.validate(self.source)

    def mutated(self, path, before, after, expected):
        self.assertIn(before, self.source[path])
        changed = dict(self.source); changed[path] = changed[path].replace(before, after)
        with self.assertRaisesRegex(ValueError, expected): contract.validate(changed)

    def test_shortcut_search_opens_matches_and_syncs_bulk_commands(self):
        for path, before, after, message in (
            ('Mac/KeyboardShortcuts.swift', '!collapsedSearchSections.contains(category)',
             'expandedSections.contains(category)', 'Help search must open matching sections'),
            ('Windows/Views/SettingsDialog.Information.cs', 'rowCount > 0 && !collapsedShortcutSearchSections.Contains(group.Title)',
             'expandedShortcutSections.Contains(group.Title)', 'Help search must open matching sections'),
            ('Mac/SettingsView.swift', 'ShortcutSearchKeys(isCaptureFocused: shortcutSearchFocused,',
             'ShortcutSearchKeys(isCaptureFocused: true,', 'Help shortcut capture must follow search field focus'),
            ('Windows/Views/SettingsDialog.cs', 'focusHelpShortcutSearch = null;',
             '', 'Find must be scoped to the Settings Help page'),
            ('Windows/Views/SettingsDialog.Information.cs', 'search.PreviewKeyDown +=',
             'shortcuts.PreviewKeyDown +=', 'Help shortcut capture must follow search field focus'),
            ('Mac/KeyboardShortcuts.swift', '.disabled(!canSetAllSections(expanded: true))',
             '.disabled(false)', 'Help must disable bulk commands'),
            ('Windows/Views/SettingsDialog.Information.cs', 'collapse.Button.IsEnabled = collapse.Command.IsEnabled = CanSetAllSections(false)',
             'collapse.Button.IsEnabled = CanSetAllSections(false)', 'Help must disable bulk commands'),
        ):
            with self.subTest(path=path, before=before):
                self.mutated(path, before, after, message)

    def test_summary_voice_follows_the_narration_provider(self):
        path = 'Windows/Views/SettingsDialog.cs'
        call = 'BuildAdditionalSpeechControls(panel);'
        self.mutated(path, call, '', 'Narration provider settings must precede Summary voice')
        changed = dict(self.source)
        changed[path] = changed[path].replace(call, '').replace(
            'var voiceGroup = AddNarrationGroup(panel, "Voices");',
            call + '\n        var voiceGroup = AddNarrationGroup(panel, "Voices");')
        with self.assertRaisesRegex(ValueError, 'Narration provider settings must precede Summary voice'):
            contract.validate(changed)

    def test_import_decision_cannot_lose_safe_default_or_scoped_menu(self):
        for path, token in (
            ('Mac/ImportDecision.swift', 'window.defaultButtonCell = okay.cell'),
            ('Mac/ImportDecision.swift', 'button.menu = menu'),
            ('Windows/MainWindow.ImportDecision.cs', 'DefaultButton = ContentDialogButton.Close'),
            ('Windows/MainWindow.ImportDecision.cs', 'dialog.ContextFlyout = actions'),
        ):
            self.mutated(path, token, 'REMOVED', 'import decisions must preserve safe defaults')

    def test_youtube_playback_controls(self):
        for path, marker in (
            ("Mac/GeneratedContentDeletionView.swift", '"delete-local-playback-video"'),
            ("Windows/MainWindow.LanguageResults.cs", '"delete-local-playback-video"'),
            ("Mac/GeneratedContentDeletionView.swift", '"delete-original-audio"'),
            ("Windows/MainWindow.LanguageResults.cs", '"delete-original-audio"'),
            ("Mac/ExportOptionsMenu.swift", "project.usesStandaloneYouTubeAudio ? [.audio, .text]"),
            ("Windows/Views/ExportDialog.cs", "ExportProject?.UsesStandaloneYouTubeAudio == true && i is 0 or 3"),
            ('Mac/ImportAssetsView.swift', 'Section("Local playback video") { playbackVideoRow }'),
            ('Windows/Views/ImportAssetsDialog.cs', 'panel.Children.Insert(0, Section("Local playback video", row));'),
            ('Mac/YouTubeInspectorInformationView.swift', 'Button("Remove Local Playback Video…", systemImage: "trash")'),
            ('Windows/MainWindow.Menus.cs', 'group.IsEnabled = Model.Project is { } project && (CanChangeYouTubePlayback(project) || (Model.Idle && project.AnalysisCopy != null));'),
            ('Mac/ImportAssetsView.swift', 'canChoose: project.allowsOriginalAudioImport && selection.localPlaybackVideo == nil'),
            ('Windows/Views/ImportAssetsDialog.cs', 'CanChoosePlaybackVideo => !hasSavedOriginalAudio && originalAudio == null'),
        ):
            with self.subTest(path=path):
                self.mutated(path, marker, '', 'YouTube playback, deletion and export controls')

    def test_project_settings_shares_youtube_and_deletion_controls(self):
        for path, marker in (
            ('Mac/ProjectSourcesSettingsView.swift', 'YouTubePlaybackVideoControls(studio: model, project: project, inProjectSettings: true)'),
            ('Mac/ProjectSourcesSettingsView.swift', 'YouTubeProjectLinkButtons(studio: model, project: project)'),
            ('Mac/ProjectSourcesSettingsView.swift', 'deleteContentButton(project).contextMenu { deleteContentButton(project) }'),
            ('Windows/Views/ProjectSourcesSettingsControl.cs', 'item.Click += async (_, _) => await RunAction("delete-content");'),
            ('Windows/Views/ProjectSourcesSettingsControl.cs', 'MainWindow.BuildYouTubeProjectLinks(project)'),
            ('Windows/Views/ProjectSourcesSettingsControl.cs', 'editor.BuildYouTubePlaybackControls(project, RunAction, inProjectSettings: true)'),
            ('Mac/ProjectSourcesSettingsView.swift', '.accessibilityValue(imported ? "Imported" : "")'),
            ('Windows/Views/ProjectSourcesSettingsControl.cs', 'AutomationProperties.SetHelpText(button, "Imported");'),
            ('Mac/YouTubeInspectorInformationView.swift', 'if showSource && (!inProjectSettings || project.youtubePlaybackVideo != nil || project.originalAudio != nil)'),
            ('Windows/MainWindow.YouTube.cs', 'var fileRow = !inProjectSettings || attachment != null || project.OriginalAudio != null'),
        ):
            with self.subTest(path=path):
                self.mutated(path, marker, '', 'Project Settings must preserve shared actions and imported assets')

    def test_inspector_language_stays_first_and_unique(self):
        self.mutated('Windows/MainWindow.LanguageResults.cs', 'panel.Children.Add(language);', '', 'must precede all actions')
        self.mutated('Mac/LanguageResults.swift', 'private var controls: some View {', 'private var controls: some View { /* Review language filter */', 'repeat language choices')
        self.mutated('Windows/Views/ImportAssetsDialog.cs', 'Content = panel;', 'Content = panel; /* languagePicker */', 'inherit the project language')
        self.mutated('Windows/MainWindow.Accessibility.cs', 'Shared inspector language must be accessible, bounded and above every action.', '', 'native inspector geometry')

    def test_overview_preserves_accessible_section_groups(self):
        self.mutated('Mac/ADOverviewView.swift', 'overviewGroup("Summary")', 'overviewGroup("Details")', 'Overview group')
        self.mutated('Windows/MainWindow.xaml', 'AutomationProperties.Name="Transcript" Background=', 'Background=', 'Overview group')

    def test_overview_summary_shows_only_metadata(self):
        mac = self.source['Mac/ADOverviewView.swift'].split('overviewGroup("Summary") {', 1)[1].split('\n                    }', 1)[0]
        self.assertEqual([line.split('"')[1] for line in mac.splitlines() if 'statistic(' in line],
                         ['Summary status', 'Summary characters'])
        self.assertNotIn('Text(', mac)
        windows = self.source['Windows/MainWindow.Presentation.cs'].split('OverviewSummary.Children.Clear();', 1)[1].split('AddInfo(OverviewStatistics', 1)[0]
        self.assertEqual([line.split('"')[1] for line in windows.splitlines() if 'AddInfo(OverviewSummary,' in line],
                         ['Summary status', 'Summary characters'])
        self.assertNotIn('Children.Add', windows)

    def test_created_exports_share_the_project_language(self):
        self.mutated('Mac/CreatedExportsView.swift', 'project.languagesForExport(path).contains(project.languageCode)', 'true', 'Created Exports must follow project language')
        self.mutated('Windows/MainWindow.Presentation.cs', 'project.LanguagesForExport(path).Contains(project.SelectedLanguage)', 'true', 'Created Exports must follow project language')

    def test_shared_project_progress_on_both_desktops(self):
        for path, marker in (
            ('Mac/ContentView.swift', 'ProgressView(message)'),
            ('Windows/MainWindow.xaml', 'x:Name="SharedVideoRing"'),
            ('Mac/ContentView.swift', '"shared-file-opening"'),
            ('Windows/MainWindow.xaml.cs', '"shared-file-opening"'),
            ('Mac/ContentView.swift', '"shared-youtube-opening"'),
            ('Windows/MainWindow.xaml.cs', '"shared-youtube-opening"'),
        ):
            with self.subTest(path=path, marker=marker):
                self.mutated(path, marker, '', 'shared project progress')

    def test_external_projects_keep_all_projects_available(self):
        self.mutated('Mac/VidiStudioApp.swift', 'MainWindowLifetime(isLibrary: true)', 'MainWindowLifetime()', 'library window')
        self.mutated('Mac/VidiStudioApp.swift', 'func application(_ application: NSApplication, open urls: [URL])', '', 'must not promote the minimized library')
        self.mutated('Mac/VidiStudioApp.swift', 'andEventID: AEEventID(kAEGetURL)', '', 'must bypass the default reopen')
        self.mutated('Mac/ContentView.swift', 'appDelegate.takeSharedURLs().forEach(handleSharedURL)', '', 'forward queued and live external activations')
        self.mutated('Mac/ContentView.swift', 'AppWindowLifetime.returnToLibrary { openWindow(id: "studio") }', 'openWindow(id: "studio")', 'editor close must return')
        self.mutated('Windows/App.xaml.cs', 'var target = ProjectLibrary();', 'var target = window;', 'external activation must start')
        self.mutated('Windows/MainWindow.xaml.cs', 'App.OpenOrActivateEditor(folder)', 'ShowEditor()', 'separate editor')
        self.mutated('Windows/MainWindow.Menus.cs', 'if (wasEditor && windowClosed) App.ShowProjectLibrary();', '', 'editor close must return')

    def test_editor_maximize_does_not_change_library_window_state(self):
        for path, marker, expected in (
            ('Mac/VidiStudioApp.swift', 'context.defaultDisplay.visibleRect', 'editor must open maximized'),
            ('Windows/MainWindow.xaml.cs', 'presenter.Maximize();', 'editor must open maximized'),
            ('Mac/SettingsWindowChrome.swift', 'guard !libraryWindow.isMiniaturized else { return }', 'keep minimized All Projects'),
            ('Windows/App.xaml.cs', 'library.BringToForeground(restoreMinimized: false);', 'keep minimized All Projects'),
            ('Windows/MainWindow.xaml.cs', 'if (IsIconic(hWnd))', 'preserve maximized windows'),
            ('Windows/MainWindow.Presentation.cs', 'PrivateYouTubeChannel: null, ActiveLocalYouTubePlaybackPath: null', 'saved private projects must not require remote YouTube access'),
            ('Windows/MainWindow.xaml.cs', 'PrivateYouTubeAccessException => "Video Unavailable"', 'private-video recovery'),
        ):
            with self.subTest(path=path, marker=marker):
                self.mutated(path, marker, '', expected)

    def test_gemini_files_refresh_announces_listing_progress(self):
        for path, token in (
            ('Mac/GeminiFilesBrowser.swift', 'announce("Loading Gemini Files…")'),
            ('Windows/Views/GeminiFilesBrowser.cs', 'SetRefreshProgress(true);'),
            ('Windows/Views/GeminiFilesBrowser.cs', 'RaiseAutomationEvent(AutomationEvents.LiveRegionChanged)'),
        ):
            with self.subTest(path=path, token=token):
                self.mutated(path, token, '', 'Gemini Files refresh must show and announce listing progress')

    def test_youtube_link_preview_requires_visibility_and_private_link_guard(self):
        for path, token in (
            ('Mac/ContentView.swift', 'Visibility: \\(youtubePreview.video.visibility.capitalized)'),
            ('Mac/ContentView.swift', 'return ["public", "unlisted"].contains(video.visibility)'),
            ('Windows/Views/NewProjectDialog.cs', '"Visibility: " + '),
            ('Windows/Views/NewProjectDialog.cs', 'if (video.Visibility == "private") throw new YouTubeLinkIssueException'),
        ):
            with self.subTest(path=path, token=token):
                self.mutated(path, token, '', 'pasted YouTube links must show visibility and gate private project creation')

    def test_new_project_youtube_error_presentation(self):
        self.mutated('Mac/ContentView.swift', 'Image(systemName: "xmark.circle.fill")',
                     'Image(systemName: "exclamationmark.triangle.fill")',
                     'New Project YouTube errors need a red cross')
        self.mutated('Windows/Views/NewProjectDialog.cs', 'SystemFillColorCriticalBrush', 'TextFillColorSecondaryBrush',
                     'New Project YouTube errors need a red cross')

    def test_processing_announcement_follows_the_active_surface(self):
        for path, token in (
            ('Mac/ContentView.swift', '.announceProcessingStart(studio, usesGenerationIndicator: true)'),
            ('Mac/ContentView.swift', '.modifier(GenerationProcessingAccessibility(studio: studio))'),
            ('Mac/ContentView.swift', 'content.task(id: appearsActive ? studio.generationAnnouncementStage : nil)'),
            ('Windows/MainWindow.xaml.cs', 'Model.TakeGenerationAnnouncement() is not { } message'),
            ('Windows/MainWindow.xaml.cs', 'AutomationNotificationProcessing.ImportantAll, message, "generation-processing"'),
            ('Windows/MainWindow.xaml.cs', 'StatusRing.Visibility != Visibility.Visible'),
            ('Windows/Views/ProgressOverlay.xaml.cs', 'peer.RaiseNotificationEvent(AutomationNotificationKind.Other,'),
            ('Windows/Views/ProgressOverlay.xaml.cs', 'model.HasAnnouncedProcessing = true;'),
        ):
            self.mutated(path, token, '', 'Processing must be announced where it appears without moving focus')

    def test_local_video_chooser_remains_owned_and_named(self):
        for path, token in (
            ('Mac/ContentView.swift', 'libraryStudio.newProjectPresentation(for: windowOwner)'),
            ('Mac/ContentView.swift', 'studio.pickLocalVideo(attachedTo: sheet)'),
            ('Windows/Views/NewProjectDialog.cs', 'originalAssets = new ImportAssetsPicker(owner, () => CompanionWindow,'),
            ('Windows/Views/ImportAssetsDialog.cs', 'new FileOpenPicker(pickerOwner.AppWindow.Id)'),
            ('Windows/Views/ImportAssetsDialog.cs', 'choose.IsLoaded && dialogWindow() == pickerOwner'),
            ('Windows/Views/ImportAssetsDialog.cs', 'if (StillOpen()) choose.Focus(FocusState.Programmatic)'),
            ('Windows/Views/ImportAssetsDialog.cs', 'if (!StillOpen() || string.IsNullOrWhiteSpace(path)'),
            ('Windows/Views/NewProjectDialog.cs', 'FileOpenPicker(pickerOwner.AppWindow.Id)'),
            ('Windows/Views/NewProjectDialog.cs', 'fileRow.Children.Add(chooseVideo);'),
            ('Windows/Views/NewProjectDialog.cs', 'localFields.Children.Add(fileRow);'),
            ('Windows/Views/NewProjectDialog.cs', 'localFields.Children.Add(selectedFile);'),
            ('Windows/Views/NewProjectDialog.cs', 'localFields.Children.Add(details);'),
            ('Windows/Views/NewProjectDialog.cs', 'AutomationProperties.SetName(control, label);'),
            ('Windows/Views/NewProjectDialog.cs', 'chooseVideo.Focus(FocusState.Programmatic);'),
        ):
            self.mutated(path, token, '', 'New Project must keep the native file picker owned and accessible')

    def test_provider_order_and_versioned_model_labels(self):
        self.mutated("Windows/Views/SettingsDialog.OpenAI.cs", 'providers.Children.Add(taskRows)', '',
                     'Default provider must precede')
        self.mutated("Mac/OpenAISettings.swift", 'ProviderChoice(title: "Default provider"', '',
                     'Default provider must precede')
        for path, token in (
            ("Mac/GeminiAPISettingsView.swift", 'AIModelDisplay.name(current)'),
            ("Windows/Views/SettingsDialog.Gemini.cs", 'Models.AIModelDisplay.Name(id), capability'),
            ("Windows/Views/SettingsDialog.Gemini.cs", '"Gemini · " + group.Title'),
            ("Windows/Models/AIModelDisplay.cs", 'case "flashlite": name += " Flash-Lite"'),
        ):
            self.mutated(path, token, "", "Keep versioned Gemini")
        self.mutated("Windows/Views/SettingsDialog.Gemini.cs", "private void SelectLatestModels()",
                     '// Gemini Flash — Latest', 'Never relabel')

    def test_gemini_advanced_rows_use_available_width(self):
        for token in ('HorizontalContentAlignment = HorizontalAlignment.Stretch',
                      'AddSettingsRow(advanced, "API version", version, stackBelow: 320)',
                      'AddSettingsRow(advanced, "Video processing", processing, stackBelow: 320)'):
            self.mutated("Windows/Views/SettingsDialog.Gemini.cs", token, "", "Align Advanced labels and values")

    def test_narration_connectivity_matrix_executes_native_policy(self):
        # The build runs this suite. Compile the production policy on the host,
        # using connection states as inputs without calling any provider.
        with tempfile.TemporaryDirectory(prefix="narration-policy-") as name:
            folder = Path(name)
            if sys.platform == "darwin":
                source = self.source["Mac/OnlineRequirements.swift"].split(
                    "    static func narrationService(", 1)[1].split("    static let narrationCommands:", 1)[0]
                entry = folder / "main.swift"
                entry.write_text('''
enum OnlineService { case gemini, openai, sarvam, elevenlabs }
enum OnlineRequirements {
    static func narrationService(''' + source + '''
}
for (engine, provider): (String, OnlineService) in [
    ("gemini", .gemini), ("openai", .openai), ("sarvam", .sarvam), ("elevenlabs", .elevenlabs)
] {
    precondition(OnlineRequirements.narrationService(engine) == provider)
    for online in [false, true, false, true] {
        precondition(OnlineRequirements.narrationAvailable(engine, canReach: { online && $0 == provider }) == online)
        precondition(!OnlineRequirements.narrationAvailable(engine, canReach: { $0 != provider }))
        for local in ["system", "piper"] {
            precondition(OnlineRequirements.narrationAvailable(local, canReach: { _ in false }))
        }
    }
}
''', encoding="utf-8")
                binary = folder / "check"
                subprocess.run(["xcrun", "swiftc", str(entry), "-o", str(binary)], check=True, timeout=60)
                subprocess.run([str(binary)], check=True, timeout=15)
            elif sys.platform == "win32":
                source = self.source["Windows/Services/OnlineRequirements.cs"].split(
                    "    internal static OnlineService? NarrationService(", 1)[1].split("    internal static bool NarrationCommand(", 1)[0]
                (folder / "Program.cs").write_text('''
using System;
foreach (var (engine, provider) in new[] {
    ("gemini", OnlineService.Gemini), ("openai", OnlineService.OpenAI),
    ("sarvam", OnlineService.Sarvam), ("elevenlabs", OnlineService.ElevenLabs)
}) {
    if (OnlineRequirements.NarrationService(engine) != provider) throw new Exception(engine);
    foreach (var online in new[] { false, true, false, true }) {
        if (OnlineRequirements.NarrationAvailable(engine, s => online && s == provider) != online ||
            OnlineRequirements.NarrationAvailable(engine, s => s != provider))
            throw new Exception("Wrong availability for " + engine);
        foreach (var local in new[] { "windows-core", "sapi5", "piper" })
            if (!OnlineRequirements.NarrationAvailable(local, _ => false))
                throw new Exception("Local engine unavailable: " + local);
    }
}
enum OnlineService { Gemini, OpenAI, Sarvam, ElevenLabs }
static class OnlineRequirements {
    internal static OnlineService? NarrationService(''' + source + '\n}', encoding="utf-8")
                major = subprocess.check_output(["dotnet", "--version"], text=True).strip().split(".")[0]
                (folder / "Policy.csproj").write_text(
                    '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
                    f"<TargetFramework>net{major}.0</TargetFramework><UseAppHost>false</UseAppHost></PropertyGroup></Project>", encoding="utf-8")
                (folder / "NuGet.Config").write_text(
                    "<configuration><packageSources><clear /></packageSources></configuration>", encoding="utf-8")
                subprocess.run(["dotnet", "run", "--project", str(folder / "Policy.csproj"),
                                "-p:Platform=AnyCPU", "-p:PlatformTarget=AnyCPU", "-p:RuntimeIdentifier=",
                                "-p:SelfContained=false", "-p:PublishReadyToRun=false"],
                               check=True, timeout=90)
            else:
                self.skipTest("The native policy compiler requires Mac or Windows.")

    def test_online_narration_and_local_voice_gating_stay_consistent(self):
        for path, token in (
            ("Mac/OnlineRequirements.swift", 'case "elevenlabs": .elevenlabs'),
            ("Mac/OnlineRequirements.swift", 'narrationService(engine).map(canReach) ?? true'),
            ("Mac/KeyboardShortcuts.swift", 'case "segment-one-synthesize": return narrationReady'),
            ("Mac/ContentView.swift", 'shortcutActions.narrationReady = studio.narrationReady'),
            ("Windows/Services/OnlineRequirements.cs", '"sarvam" => OnlineService.Sarvam'),
            ("Windows/Services/OnlineRequirements.cs", 'NarrationService(engine) is not { } service || canReach(service)'),
            ("Windows/MainWindow.BulkActions.cs", 'Model.Idle && narrationReady'),
            ("Windows/MainWindow.Menus.cs", '"segment-one-synthesize" => Model.CanNarrate'),
        ):
            self.mutated(path, token, "", "Preserve narration connectivity gating")
        self.mutated("Windows/MainWindow.xaml.cs", "        UpdateProjectIntegrityUi();\n        UpdateDesktopMenuStates();",
                     "        UpdateDesktopMenuStates();", "Refresh narration controls after connectivity changes")

    def test_gemini_project_tools_follow_effective_video_routing(self):
        for path, token in (
            ("Mac/KeyboardShortcuts.swift", "showsGeminiVideoTools && resultProject?.showsAnalysisCopyAction"),
            ("Mac/ContentView.swift", "shortcutActions.showsGeminiVideoTools = studio.settings.showsGeminiVideoTools(project)"),
            ("Mac/StudioModel.swift", "target.map({ settings.showsGeminiVideoTools($0) }) != true"),
            ("Windows/MainWindow.Presentation.cs", "ProviderRouting.ShowsGeminiVideoTools(Model.Settings.Data, project) && project.CanManageAnalysisCopy"),
            ("Windows/MainWindow.Presentation.cs", "PrepareAnalysisButton.IsEnabled = RefreshAnalysisButton.IsEnabled = false;"),
            ("Windows/ViewModels/StudioViewModel.cs", '"check-video-availability") && !ShowsGeminiVideoTools'),
        ):
            self.mutated(path, token, "", "Gemini project tools follow effective video routing")

    def test_passive_connectivity_changes_do_not_open_dialogs(self):
        for path, update, warning in (
            ("Mac/SettingsView.swift", "ConnectivityService.shared.noteVoiceConnection", "ConnectivityService.shared.warnVoiceSelection"),
            ("Windows/Views/SettingsDialog.cs", "voiceSelectionWarning.NoteConnection", "WarnSelectedVoiceAsync"),
        ):
            self.mutated(path, update, warning, "Keep passive connectivity changes quiet")

    def test_gemini_api_version_is_display_only(self):
        self.mutated("Mac/GeminiAPISettingsView.swift", 'LabeledContent("API version", value: studio.settings.apiVersion)',
                     'TextField("API version", text: $studio.settings.apiVersion)', "Keep Gemini API version read-only")
        self.mutated("Windows/Views/SettingsDialog.Gemini.cs", 'var version = new TextBlock',
                     'var version = new TextBox', "Keep Gemini API version read-only")
        self.mutated("Windows/Views/SettingsDialog.Gemini.cs", 'AddSettingsRow(advanced, "API version", version, stackBelow: 320);',
                     'AddSettingsRow(advanced, "API version", version, stackBelow: 320); draft["apiVersion"] = version.Text;', "Keep Gemini API version read-only")

    def test_latest_aliases_stay_out_of_gemini_menus(self):
        for path, token in (
            ("Mac/StudioModel.swift", '!VertexModelPolicy.isRollingAlias($0.name)'),
            ("Mac/GeminiAPISettingsView.swift", 'current.isEmpty || VertexModelPolicy.isRollingAlias(current)'),
            ("Windows/Views/SettingsDialog.Gemini.cs", 'if (IsRollingAlias(id)) return false;'),
        ):
            self.mutated(path, token, "", "exclude rolling aliases")
        self.mutated("Windows/Views/SettingsDialog.Gemini.cs", '"Flash", "Flash-Lite", "Pro"',
                     '"Latest", "Flash", "Flash-Lite", "Pro"', 'Remove the Latest group')

    def test_provider_refresh_and_original_media_details(self):
        for path, token in (
            ("Windows/MainWindow.LanguageResults.cs", 'analysisProviderFields[kind] = providerField'),
            ("Windows/MainWindow.xaml.cs", 'RefreshAnalysisProviderFields();'),
            ("Windows/ViewModels/StudioViewModel.cs", '? CanUseGeminiFiles : CanUseAIForProject(Project, command)'),
            ("Windows/MainWindow.Presentation.cs", '"Video Bit Rate", info.VideoBitRate'),
            ("Windows/Views/ProjectSourcesSettingsControl.cs", '"Frame rate", info.FrameRate'),
            ("Windows/Models/ProjectVideoInformation.cs", '"r_frame_rate"'),
            ("Mac/ContentView.swift", '"Video Bit Rate", information.videoBitRate'),
            ("Mac/ProjectSourcesSettingsView.swift", '"Video format", value: info.videoCodec'),
        ):
            self.mutated(path, token, "", "Keep inspector and project information synchronized")

    def test_large_video_openai_action_is_guarded_on_both_desktops(self):
        for path, token in (
            ('Mac/StudioModel.swift', 'case .alertThirdButtonReturn where !asCloud && openAIReady'),
            ('Mac/ContentView.swift', 'openAIImport: openAIImport'),
            ('Windows/Views/NewProjectDialog.cs', 'item.Click += ChooseOpenAI;'),
            ('Windows/MainWindow.xaml.cs', 'IsSecondaryButtonEnabled = available'),
            ('Mac/ProjectSourcesSettingsView.swift', 'LabeledContent("Video analysis provider") { Label("Gemini", systemImage: "sparkle") }'),
            ('Windows/Views/ProjectSourcesSettingsControl.cs', 'new TextBlock { Text = "Gemini"'),
            ('Mac/ProjectSourcesSettingsView.swift', '"project-video-provider"'),
            ('Windows/Views/ProjectSourcesSettingsControl.cs', '"project-video-provider"'),
            ('Windows/ViewModels/StudioViewModel.cs', 'ProviderRouting.NeedsGeminiCopy(Settings.Data, original, command, extra)'),
        ):
            self.mutated(path, token, '', 'Large local video imports must share the guarded OpenAI choice and analysis path')

    def test_gemini_key_discovery_reaches_both_task_pickers(self):
        for path, token in (
            ('Mac/StudioModel.swift', '$0.capability == capability && !allowed.contains($0.name)'),
            ('Windows/Views/SettingsDialog.Gemini.cs', 'option.Id == id && option.Capability == capability'),
        ):
            self.mutated(path, token, '', 'Gemini task menus must include compatible models discovered for the key')

    def test_only_custom_exposes_openai_analysis_controls(self):
        for path, guard in (
            ('Mac/OpenAISettings.swift', 'if studio.settings.openAIProfile == "custom" {'),
            ('Windows/Views/SettingsDialog.OpenAI.cs', 'if (id != "custom" || draft["openAIModels"] is not JsonObject models) return;'),
        ):
            self.mutated(path, guard, '', 'OpenAI model and level menus require Custom quality')

    def test_named_defaults_and_distinct_provider_icons(self):
        for path, token in (
            ("Mac/OpenAISettings.swift", "ProviderDisplay.inherited(studio.settings.localAIProvider)"),
            ("Windows/Views/SettingsDialog.OpenAI.cs", "ProviderRouting.DefaultName(draft)"),
            ("Mac/LanguageResults.swift", 'ProviderInformationRow(label: "Analysis provider"'),
            ("Windows/MainWindow.LanguageResults.cs", 'AddProviderInfo(InspectorAIProcessingRows, "Analysis provider"'),
            ("Mac/AIModelDisplay.swift", '("Gemini", "✦"), ("OpenAI", "◎")'),
            ("Windows/Models/AIModelDisplay.cs", 'const string OpenAI = "◎"'),
            ("Windows/Models/AIModelDisplay.cs", 'const string Gemini = "✦"'),
        ):
            self.mutated(path, token, '', "Missing provider label or icon")

    def test_creation_cannot_start_automatic_analysis(self):
        for path in ['Mac/StudioModel.swift', 'Windows/MainWindow.xaml.cs']:
            self.mutated(path, '"--openai-original"', '"--openai-original", "analyze"',
                         'Project creation must not start analysis or modify global providers')

    def test_new_project_location_and_local_file_status(self):
        self.mutated('Windows/Views/NewProjectDialog.cs', 'localFields.Children.Add(details);',
                     'localFields.Children.Add(details);\n        localFields.Children.Add(new MediaPlayerElement());',
                     'New Project shows local file status without a video player')
        for path, token in (
            ('Mac/ContentView.swift', 'smallerAICopy: smallerAICopy, projectLocation: projectLocation, completion: finished'),
            ('Mac/ContentView.swift', 'reuseExisting: false, projectLocation: projectLocation, completion: finished'),
            ('Windows/Views/NewProjectDialog.cs', 'locationRow.ContextFlyout = locationMenu;'),
        ):
            self.mutated(path, token, '', 'New Project must offer a per-project location and its matching context action')

    def test_windows_new_project_location_context_shortcut_stays_scoped(self):
        for token in ('ScopeOwner = chooseLocation', 'Modifiers = VirtualKeyModifiers.Shift',
                      'locationMenu.ShowAt(chooseLocation, new FlyoutShowOptions { ShowMode = FlyoutShowMode.Standard });'):
            self.mutated('Windows/Views/NewProjectDialog.cs', token, '',
                         'Windows New Project must open the same location context menu with focused Shift')

    def test_new_project_preserves_title_inset_in_taller_modes(self):
        self.mutated('Mac/ContentView.swift', 'maxHeight: preferredHeight, alignment: .topLeading',
                     'maxHeight: preferredHeight', 'New Project must keep its title inset')

    def test_gallery_filter_dialog(self):
        self.mutated('Mac/ProjectBrowserPage.swift', 'aiProviderFilter: $aiProviderFilter', '',
                     'All Projects must stage filters in an accessible dialog')
        self.mutated('Windows/MainWindow.xaml', 'x:Name="GalleryFilterProjects"', '',
                     'All Projects must stage filters in an accessible dialog')

    def test_gallery_toolbar_has_no_separate_cloud_creation_action(self):
        for path, token in (
            ('Mac/ProjectBrowserPage.swift', 'Button("New Project", systemImage: "plus", action: newProject)'),
            ('Windows/MainWindow.xaml', 'AutomationProperties.Name="New Project"'),
        ):
            with self.subTest(path=path):
                self.mutated(path, token, token.replace("New Project", "New Cloud Project"),
                             'toolbar must use one New Project action')

    def test_windows_new_project_does_not_fit_again_after_source_changes(self):
        self.mutated('Windows/Views/WindowAppearance.cs', 'if (keepsSize || disposed || observing) return;',
                     'if (disposed || observing) return;', 'New Project must use fixed bounds')

    def test_windows_new_project_source_picker_stays_above_scrolling_form(self):
        self.mutated('Windows/Views/NewProjectDialog.cs', 'Grid.SetRow(sourceCard, 1); layout.Children.Add(sourceCard);',
                     'contents.Children.Add(sourceCard);', 'New Project must use fixed bounds')

    def test_sample_players_cannot_overlap_or_leak_the_shared_session(self):
        for file in ['SystemVoiceCatalog.swift','PiperVoiceCatalog.swift','GeminiVoicePreview.swift','SarvamVoiceSettingsView.swift']:
            with self.subTest(file=file):
                self.mutated('Mac/'+file,'VoiceSampleSession.shared.begin(sampleOwner)','true','shared session')
                self.mutated('Mac/'+file,'VoiceSampleSession.shared.end(sampleOwner)','','own session')
        for file in ['PiperVoicesDialog.cs','PiperDeleteVoicesDialog.cs']:
            self.mutated('Windows/Views/'+file,'VoiceSampleSession.Begin(sampleOwner)','true','playback guard')
    def test_ai_sample_preparation_cannot_hide_the_spinner(self):
        self.mutated('Mac/SarvamVoiceSettingsView.swift','if sample.preparing { ProgressView()','if false { ProgressView()','preparation spinner')
        self.mutated('Mac/GeminiVoicePreview.swift','if preview.loading { ProgressView()','if false { ProgressView()','preparation spinner')
        self.mutated('Windows/Views/SettingsDialog.cs','nativePreparingRing.IsActive = sampleState == SampleState.Generating','nativePreparingRing.IsActive = false','preparation must be visible')

    def test_voice_search_cannot_return_to_half_width_rows(self):
        for path, token in [
            ('SettingsDialog.ElevenLabs.cs','FullWidthVoiceSearch(field);parent.Children.Add(field);'),
            ('SettingsDialog.SarvamBrowser.cs','FullWidthVoiceSearch(searchBox);'),
            ('SettingsDialog.Sarvam.cs','FullWidthVoiceSearch(search);'),
            ('PiperVoicesDialog.cs','SettingsDialog.FullWidthVoiceSearch(search);'),
            ('PiperDeleteVoicesDialog.cs','SettingsDialog.FullWidthVoiceSearch(search);'),
        ]:
            with self.subTest(path=path): self.mutated('Windows/Views/'+path,token,'','voice search must remain full width')

    def test_hidden_voice_controls_keep_their_logical_owner_cleanup(self):
        self.mutated('Windows/Views/SettingsDialog.cs','previousVoiceGroup.Children.Remove(piperControls)','','hidden voice groups')

    def test_mac_settings_cannot_drop_grouped_forms(self):
        self.mutated('Mac/SettingsView.swift', '.formStyle(.grouped)', '.formStyle(.columns)', 'grouped forms')
    def test_mac_import_cannot_drop_grouped_forms(self):
        self.mutated('Mac/ImportAssetsView.swift', '.formStyle(.grouped)', '.formStyle(.columns)', 'grouped forms')
    def test_mac_export_cannot_drop_grouped_forms(self):
        self.mutated('Mac/ExportOptionsMenu.swift', '.formStyle(.grouped)', '.formStyle(.columns)', 'grouped forms')
    def test_mac_key_and_timing_actions_cannot_stack(self):
        for file in ['GeminiAPISettingsView.swift','SarvamVoiceSettingsView.swift','ImportAssetsView.swift']:
            with self.subTest(file=file): self.mutated('Mac/'+file, 'HStack', 'VStack', 'horizontal row')
    def test_windows_forms_cannot_bypass_shared_layout(self):
        self.mutated('Windows/Views/WindowAppearance.cs', 'CompactDialogLayout.PrepareDialog(dialog);', '', 'shared presentation')
    def test_windows_wide_dialogs_cannot_inherit_the_narrow_style_cap(self):
        self.mutated('Windows/Views/WindowAppearance.cs', 'dialog.ReadLocalValue(FrameworkElement.MaxWidthProperty)', 'dialog.MaxWidth', 'native style defaults')
        self.mutated('Windows/Views/WindowAppearance.cs', 'LocalSize(dialog.Resources,"ContentDialogMaxWidth")', 'dialog.Resources["ContentDialogMaxWidth"]', 'global theme defaults')
    def test_windows_cards_cannot_use_a_fixed_light_background(self):
        self.mutated('Windows/Views/SettingsDialog.Compact.cs', 'ThemeResource CardBackgroundFillColorDefaultBrush', 'StaticResource LightBackground', 'follow light/dark')
    def test_windows_actions_cannot_drop_width_based_arrangement(self):
        self.mutated('Windows/Views/SettingsDialog.SpeechLayout.cs', 'Fits(finalSize.Width)', 'false', 'actual width')
    def test_windows_cannot_drop_native_alignment_assertions(self):
        self.mutated('Windows/MainWindow.DialogLayoutSmoke.cs', 'TransformToVisual(row)', 'TransformToVisual(dialog)', 'rendered field positions')
    def test_windows_cannot_drop_value_preservation_assertions(self):
        self.mutated('Windows/MainWindow.DialogLayoutSmoke.cs', 'picker.SelectedIndex!=1 || events!=0', 'false', 'values/events')
    def test_windows_cannot_remove_accessible_grouping(self):
        self.mutated('Windows/Views/SettingsDialog.Compact.cs', 'new AccessibilityGroup', 'new ContentControl', 'named UI Automation')
    def test_windows_cannot_remove_narrow_window_reflow(self):
        self.mutated('Windows/Views/SettingsDialog.Layout.cs', 'args.NewSize.Width < stackBelow', 'false', 'available width')

    def test_about_cannot_regain_standalone_shortcuts_or_extra_components(self):
        self.mutated('Mac/AboutSettingsView.swift', 'var body: some View {', 'var body: some View { Text("Keyboard shortcuts")', 'shortcuts in Help')
        self.mutated('Windows/Views/SettingsDialog.Information.cs', 'private void BuildAbout(StackPanel panel)\n    {', 'private void BuildAbout(StackPanel panel)\n    { CompactGroup(panel,"Other components");', 'Other components')

    def test_about_keeps_the_short_version_license_and_right_alignment(self):
        self.mutated('Windows/Views/SettingsDialog.Information.cs', '"Bundled version"', '"Diagnostic output"', 'shared information')
        self.mutated('Windows/Views/SettingsDialog.Information.cs', 'TextAlignment = TextAlignment.Right', 'TextAlignment = TextAlignment.Left', 'align to the right')

    def test_help_cannot_lose_the_shared_shortcut_reference(self):
        self.mutated('Mac/SettingsView.swift', 'Keyboard shortcut reference', 'Shortcuts', 'Help controls')
        self.mutated('Windows/Views/SettingsDialog.Information.cs', 'Keyboard shortcut reference', 'Shortcuts', 'Help controls')
        self.mutated('Mac/KeyboardShortcuts.swift', '.init(id: "jump-to-time", title: "Jump to Time…"', '.init(id: "jump-to-time", title: "Jump"', 'Jump to Time')
        self.mutated('Windows/Views/SettingsDialog.Information.cs', 'private bool shortcutReferenceExpanded = false;', 'private bool shortcutReferenceExpanded = true;', 'starts collapsed')

    def test_about_groups_and_license_menus_cannot_drift(self):
        self.mutated('Windows/Views/SettingsDialog.Information.cs', 'about-license-index', 'unmatched', 'matching menus')
        self.mutated('Windows/Views/SettingsDialog.Information.cs', 'group=CompactGroup(panel,"FFmpeg");', 'group=CompactGroup(panel,"FFmpeg"); group=CompactGroup(panel,"Extra");', 'hierarchy/order')

    def test_help_and_about_cannot_be_disabled_by_editor_processing(self):
        self.mutated('Windows/MainWindow.Menus.cs', 'if (id is "settings" or "help" or "about") return true;', '', 'available during editor processing')

    def test_live_help_destination_and_connection_message_match(self):
        for reader in ('Mac/StudioHelp.swift', 'Windows/Views/HelpWindow.xaml.cs'):
            with self.subTest(reader=reader):
                self.mutated(reader, 'https://vidistudio.varunmanojkumar.in/docs', 'welcome.html', 'shared website guide')
                self.mutated(reader, 'Documentation requires internet.', '', 'unavailable connection')

    def test_help_retry_available_on_both_desktops(self):
        for reader in ('Mac/StudioHelp.swift', 'Windows/Views/HelpWindow.xaml'):
            self.mutated(reader, '"Retry"', '"Reload"', 'must offer Retry')

    def test_opening_help_cannot_close_settings(self):
        self.mutated('Windows/Views/SettingsDialog.Information.cs', 'openHelp.Click += (_,_) => App.OpenHelpWindow', 'openHelp.Click += (_,_) => HideAndOpenHelpWindow', 'keep Settings open')

    def test_help_reference_expansion_survives_navigation(self):
        self.mutated('Windows/Views/SettingsDialog.Information.cs', 'IsExpanded = shortcutReferenceExpanded', 'IsExpanded = false', 'retain expansion')

    def test_help_button_cannot_drift_into_an_extra_labeled_row(self):
        self.mutated('Windows/Views/SettingsDialog.Information.cs', 'guide.Children.Add(openHelp);', 'CompactRow(guide,"VidiStudio Help",openHelp);', 'match Mac placement')

    def test_account_controls_cannot_return_to_default_build(self):
        for path, existing, account_control in (
            ('Mac/SettingsView.swift', 'Label("Apple Voices"', 'Label("Vidi Account"'),
            ('Windows/Views/SettingsDialog.cs', 'new("windows-core", "Windows OneCore")', 'new("vidi", "Vidi Account")'),
            ('Windows/MainWindow.xaml', 'x:Name="InspectorIntegrityButton"', 'x:Name="InspectorBillingUsage"'),
        ):
            with self.subTest(path=path):
                self.mutated(path, existing, account_control, 'Account controls belong on the VidiStudio-Account branch')

    def test_personal_gemini_key_remains_available(self):
        self.mutated('Mac/GeminiAPISettingsView.swift', 'SecureField("API key", text: $apiKey)',
                     'Text("No key entry")', 'keep personal Gemini and on-device narration controls')

    def test_retired_provider_cannot_return_to_ai_settings(self):
        self.mutated('Mac/GeminiAPISettingsView.swift', 'SecureField("API key", text: $apiKey)',
                     'SecureField("API key", text: $apiKey) /* "Vertex AI" */',
                     'a retired Google account or provider action')

    def test_metadata_uses_a_publisher_header_instead_of_key_in_url(self):
        for path in ('Mac/YouTubeService.swift', 'Windows/Services/YouTubeService.cs'):
            self.assertIn('"X-Goog-Api-Key"', self.source[path])
            self.assertNotIn('&key=', self.source[path])
            self.assertNotIn('name: "key"', self.source[path])

    def test_public_metadata_does_not_use_account_authorization(self):
        self.mutated('Windows/Services/YouTubeService.cs', 'http.SendAsync(request, ct)', 'http.SendAsync(Authorization, ct)', 'a retired Google account or provider action')
