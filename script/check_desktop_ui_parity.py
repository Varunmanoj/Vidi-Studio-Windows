#!/usr/bin/env python3
"""Architecture guards for paired desktop forms; native geometry remains a separate required check."""
import argparse
import re
from pathlib import Path

MAC_FILES = ('AIKeyBanner.swift', 'AudioSources.swift', 'ProviderRouting.swift', 'OnlineRequirements.swift', 'AIModelDisplay.swift', 'StudioModel.swift', 'ProjectIntegrityView.swift', 'OpenAISettings.swift', 'ProcessingHistory.swift', 'ADOverviewView.swift', 'StudioHelp.swift', 'CreatedExportsView.swift', 'LanguageResults.swift', 'YouTubeService.swift', 'ContentView.swift', 'SettingsView.swift', 'ImportAssetsView.swift', 'ImportDecision.swift', 'ExportOptionsMenu.swift',
             'GeminiAPISettingsView.swift', 'GeminiFilesBrowser.swift', 'SarvamVoiceSettingsView.swift', 'SystemVoiceCatalog.swift', 'PiperVoiceCatalog.swift', 'GeminiVoicePreview.swift', 'SarvamVoiceBrowser.swift', 'VoiceSampleSession.swift', 'AboutSettingsView.swift', 'KeyboardShortcuts.swift', 'ProjectBrowserPage.swift', 'ProjectGridView.swift',
             'ProjectSourcesSettingsView.swift', 'ProjectFilterSheet.swift', 'YouTubeViews.swift', 'YouTubeProjectPreview.swift', 'YouTubeInspectorInformationView.swift', 'GeneratedContentDeletionView.swift', 'VidiStudioApp.swift', 'SettingsWindowChrome.swift', 'NativeVideoPlayer.swift', 'PlaybackModel.swift')
WIN_FILES = ('Services/ProviderRouting.cs', 'Services/OnlineRequirements.cs', 'MainWindow.BulkActions.cs', 'Models/ProjectVideoInformation.cs', 'Models/StudioProject.cs', 'Models/AIModelDisplay.cs', 'Models/ProcessingHistory.cs', 'MainWindow.Inspector.cs', 'ViewModels/StudioViewModel.cs', 'MainWindow.SegmentFilter.cs', 'MainWindow.Commands.cs', 'Views/SettingsDialog.OpenAI.cs', 'Views/SettingsDialog.Gemini.cs', 'Views/GeminiFilesBrowser.cs', 'Views/SettingsDialog.GeminiVoices.cs', 'Views/HelpWindow.xaml', 'Views/HelpWindow.xaml.cs', 'MainWindow.Presentation.cs', 'MainWindow.ProjectSettings.cs', 'MainWindow.LanguageResults.cs', 'Views/ImportAssetsDialog.cs', 'MainWindow.ImportDecision.cs', 'MainWindow.Accessibility.cs', 'MainWindow.xaml', 'Views/CompactDialogLayout.cs', 'Views/WindowAppearance.cs',
             'Views/SettingsDialog.Compact.cs', 'Views/SettingsDialog.Projects.cs', 'Views/SettingsDialog.Layout.cs', 'Views/SettingsDialog.Appearance.cs',
             'Views/SettingsDialog.ElevenLabs.cs', 'Views/SettingsDialog.SarvamBrowser.cs', 'Views/SettingsDialog.SpeechLayout.cs', 'MainWindow.DialogLayoutSmoke.cs', 'Views/SettingsDialog.cs', 'Views/SettingsDialog.Sarvam.cs', 'Views/PiperVoicesDialog.cs', 'Views/PiperDeleteVoicesDialog.cs', 'Services/VoiceSampleSession.cs', 'Views/SettingsDialog.Information.cs', 'MainWindow.Menus.cs',
             'Views/ProgressOverlay.xaml.cs', 'Views/ProgressOverlay.xaml', 'Views/NewProjectDialog.cs', 'Views/VideoBrowserSelection.cs', 'Views/ProjectSourcesSettingsControl.cs', 'MainWindow.YouTube.cs', 'MainWindow.xaml.cs', 'App.xaml.cs', 'Services/YouTubeService.cs', 'Views/ExportDialog.cs')

def sources(workspace):
    workspace = Path(workspace)
    result = {}
    for platform, folder, source_dir, paths in (
        ('Mac', 'VidiStudio Mac', 'VidiStudio', MAC_FILES),
        ('Windows', 'Vidi-Studio-Windows', 'Vidi Studio Windows', WIN_FILES)):
        for path in paths:
            result[platform + '/' + path] = (workspace / folder / source_dir / path).read_text(encoding='utf-8')
    return result

def swift_blocks(text, name):
    # Match the enclosing layout, not a context-menu copy of the same button title.
    for match in re.finditer(r'\b' + name + r'(?:\([^\n]*?\))?\s*\{', text):
        start = match.end(); depth = 1; quoted = False; escaped = False
        for index in range(start, len(text)):
            char = text[index]
            if quoted:
                if escaped: escaped = False
                elif char == '\\': escaped = True
                elif char == '"': quoted = False
            elif char == '"': quoted = True
            elif char == '{': depth += 1
            elif char == '}':
                depth -= 1
                if not depth:
                    yield text[start:index]
                    break

def validate(source):
    def require(path, token, reason):
        if token not in source[path]: raise ValueError(path + ': ' + reason)

    require('Mac/ContentView.swift', 'ProgressView("Fetching video details…")', 'YouTube fetch progress must remain visible on Mac')
    picker = 'Windows/Views/NewProjectDialog.cs'
    for token in ('youtubeLoadingRing.IsActive = true;', 'youtubeLoading.Visibility = Visibility.Visible;',
                  'AutomationProperties.SetLiveSetting(youtubeLoadingRing, AutomationLiveSetting.Polite);'):
        require(picker, token, 'YouTube fetch must show accessible progress')
    if 'youtubeStatus.Text = "Fetching' in source[picker]:
        raise ValueError('YouTube progress cannot appear as an error')

    for path, tokens in (
        ('Mac/AIKeyBanner.swift', ('@AppStorage("dismissedAIKeyWarning")', 'Gemini and OpenAI API keys missing.',
            'if !dismissed && !notice.message.isEmpty', 'Dismiss API Key Warning', 'action: dismiss')),
        ('Mac/ProjectBrowserPage.swift', ('AIKeyBanner(notice: keyNotice',)),
        ('Mac/ContentView.swift', ('AIKeyBanner(notice: studio.keyNotice(for: project)', 'OriginalAudioImportFields(selection: $assets, iconOnlyRemoval: true)')),
        ('Mac/AudioSources.swift', ('remove.labelStyle(.iconOnly)', '.accessibilityLabel("Remove Selection")',
            '.help("Remove Selection")', 'if canChoose, selection.originalAudio != nil', 'sourceChoices("Use original audio"',
            'sourceChoices("Transcription source"', 'selection.originalAudioTranscription = false', 'selection.originalAudioPlayback = false')),
        ('Windows/Views/ImportAssetsDialog.cs', ('if (!iconOnlyRemoval) remove.Content = clearTitle;', 'Original audio (optional)', 'originalPlayback.Visibility = originalTranscription.Visibility = HasSelectedOriginalAudio',
            'OriginalAudioTranscription: HasSelectedOriginalAudio && originalTranscription.SelectedIndex == 1',
            'OriginalAudioPlayback: HasSelectedOriginalAudio && originalPlayback.SelectedIndex == 1', 'AddSourceChoices(originalTranscription')),
        ('Windows/Views/NewProjectDialog.cs', ('ImportScope.OriginalAudio, width: 630, iconOnlyRemoval: true',
            'OriginalAudioTranscription = IsYouTube && originalAssets.Selection.OriginalAudioTranscription')),
        ('Windows/Services/ProviderRouting.cs', ('Gemini and OpenAI API keys missing.',)),
        ('Windows/MainWindow.xaml', ('IsClosable="True" Closing="ApiKeyWarningBar_Closing"',)),
        ('Windows/App.xaml.cs', ('settings.Values["dismissedAIKeyWarning"] = true', 'window.HideKeyWarning()')),
        ('Windows/MainWindow.xaml.cs', ('App.KeyWarningDismissed', 'Dismiss API Key Warning', 'App.DismissKeyWarning()')),
        ('Windows/Views/SettingsDialog.Gemini.cs', ('ApiKeyCopyButton(key, "Gemini")', 'Copy Gemini API Key',
            'Grid.SetColumn(copy, 2)', 'Grid.SetColumn(deleteKeyButton, 3)', 'copy.ContextFlyout = KeyMenu()')),
        ('Windows/Views/SettingsDialog.OpenAI.cs', ('ApiKeyCopyButton(field, "OpenAI")',
            'button.IsEnabled = !string.IsNullOrWhiteSpace(field.Password)', 'copy.Visibility != Visibility.Visible',
            'IsAllowedInHistory = false, IsRoamable = false', 'copy.ContextFlyout = ConnectionMenu()')),
        ('Mac/GeminiAPISettingsView.swift', ('APIKeyCopyButton(provider: "Gemini", action: copyKey)\n                    .disabled(!hasApiKey)', 'APIKeyClipboard.canCopy(apiKey)', 'Copy Gemini API Key', '.contextMenu { keyMenu }')),
        ('Mac/OpenAISettings.swift', ('APIKeyCopyButton(provider: "OpenAI", action: copyKey)\n                    .disabled(!present)', 'APIKeyClipboard.canCopy(input)', '.currentHostOnly', 'org.nspasteboard.ConcealedType')),
        ('Mac/OpenAISettings.swift', ('SecureField("API key", text: $input)', 'APIKeyStatusIcon(symbol: statusSymbol',
            '.accessibilityLabel("OpenAI API key")', 'HStack(spacing: 8) { connectionButtons }',
            'VStack(alignment: .leading, spacing: 8) { connectionButtons }', 'if let catalog = OpenAICatalog.bundled { modelSection(catalog) }',
            'enabled: ready', '.selectionDisabled(!canSelect(option.0))',
            '.disabled(!enabled || !canSelect(item.0))', 'canSelect: { studio.canSelectProvider($0, task: task.0) }',
            'OpenAI voices are AI-generated.', 'Text("AI Processing")')),
        ('Mac/GeminiAPISettingsView.swift', ('APIKeyStatusIcon(symbol: keyStatusSymbol', '.disabled(!studio.verifiedGeminiKey)')),
        ('Mac/SettingsView.swift', ('.selectionDisabled(!studio.canSelectNarrationEngine("gemini"))',
            '.selectionDisabled(!studio.canSelectNarrationEngine("openai"))',
            '.disabled(!studio.canSelectNarrationEngine(option.0))')),
        ('Mac/LanguageResults.swift', ('!studio.canSelectProvider(provider.rawValue)',)),
        ('Windows/Views/SettingsDialog.OpenAI.cs', ('BuildOpenAIModels(models, ready)',
            'row.IsEnabled = CanSelect?.Invoke(item) != false', 'item.IsEnabled = field.IsEnabled && Allowed(choice)',
            'canSelect: id => CanSelectProvider(id, task)', 'field.SelectedItem = previous')),
        ('Windows/Views/SettingsDialog.cs', ('if (!CanSelectNarrationEngine(selected.Id))',
            'mode.IsEnabled && CanSelectNarrationEngine(option.Id)')),
        ('Windows/MainWindow.LanguageResults.cs', ('!selected && CanChoose(provider)',)),
        ('Windows/Views/SettingsDialog.OpenAI.cs', ('PasswordRevealMode.Hidden', 'ApiKeyStatusIcon(verdict, "openai-key-status")',
            'Grid.SetColumn(icon, 1)', 'Grid.SetColumn(copy, 2)', 'Grid.SetColumn(remove, 3)', 'AutomationProperties.SetName(field, "OpenAI API key")',
            'SpeechActionsRow(group, "openai-key-actions", check, site)', 'OpenAI voices are AI-generated.', '"AI Processing"')),
        ('Windows/Views/SettingsDialog.Gemini.cs', ('ApiKeyStatusIcon(apiKeyStatusText,"gemini-key-status")',)),
        ('Mac/LanguageResults.swift', ('InspectorProcessingHistory(result: result', 'if !overview, let result',
            'result.timingLabel', 'editorActions.selectedSegmentKind == kind', 'AIModelDisplay.active(provider.title')),
        ('Mac/ADOverviewView.swift', ('ForEach(sourceProject.overviewProcessing',)),
        ('Mac/AIModelDisplay.swift', ('struct SegmentProcessingTotals', 'total == 1 ? "segment" : "segments"')),
        ('Mac/ProcessingHistory.swift', ('"Transcript timing" : "Description timing"', 'totals.add(provider:',
            'processingResult(kind, language: overviewLanguageCode)')),
        ('Mac/OpenAISettings.swift', ('($0, AIModelDisplay.name($0))',)),
        ('Windows/Views/SettingsDialog.OpenAI.cs', ('new AIChoice(id, Models.AIModelDisplay.Name(id))',)),
        ('Windows/Models/AIModelDisplay.cs', ('class SegmentProcessingTotals', 'total == 1 ? "segment" : "segments"')),
        ('Windows/Models/ProcessingHistory.cs', ('"Transcript timing" : "Description timing"', 'totals.Add(SegmentProvider.Title(actor)',
            'project.ProcessingResult(kind, project.OverviewLanguageCode)')),
        ('Windows/MainWindow.Presentation.cs', ('in p.OverviewProcessing()',)),
        ('Windows/MainWindow.LanguageResults.cs', ('if (overview || result == null) continue;', 'result.TimingLabel',
            'CurrentLanguageKinds.Contains(kind)', 'AIModelDisplay.Active(SavedAIProcessing.ProviderTitle')),
        ('Mac/ContentView.swift', ('ProviderChoice(title: "Text provider", id: "filter-text-provider"',
            'ProviderChoice(title: "Narration provider", id: "filter-narration-provider"',
            'row.textProvider != textProvider', 'row.narrationProvider != narrationProvider')),
        ('Windows/MainWindow.SegmentFilter.cs', ('ProviderChoice(panel, "Text provider", "filter-text-provider"',
            'ProviderChoice(panel, "Narration provider", "filter-narration-provider"',
            'segmentFilter.TextProvider = textProvider', 'segmentFilter.NarrationProvider = narrationProvider')),
        ('Windows/MainWindow.Commands.cs', ('if (ProjectSplitView.IsPaneOpen) ReturnFocusFromProjectPane(ProjectSplitView)',
            'EditorProjectListButton.Focus(FocusState.Programmatic)')),
        ('Windows/Views/SettingsDialog.cs', ('restoringSpeechEngine = true', 'finally { restoringSpeechEngine = false; }',
            'ReferenceEquals(profile, SpeechDraft)')),
        ('Windows/Views/SettingsDialog.OpenAI.cs', ('field.Loaded += FocusSource', 'field.Loaded -= FocusSource',
            'voiceCancellation?.Cancel()', 'if (closed || SelectedSection != 2')),
        ('Mac/VidiStudioApp.swift', ('.windowResizability(.contentMinSize)',)),
        ('Mac/SettingsWindowChrome.swift', ('[.fullSizeContentView, .resizable]',)),
        ('Mac/ContentView.swift', ('scroll.scrollTo("ai-processing-history", anchor: .top)', 'focusProcessingHistory = true')),
        ('Windows/MainWindow.Inspector.cs', ('section.IsExpanded = true', 'header.Focus(FocusState.Keyboard)', 'header.StartBringIntoView')),
        ('Mac/StudioModel.swift', ('OpenAICatalog.bundled?.voices.contains(settings.openAIVoice)',)),
        ('Mac/ProjectIntegrityView.swift', ('Check the selected voice and connection in Settings.',)),
        ('Windows/ViewModels/StudioViewModel.cs', ('Contains(Settings.SpeechValue("openAIVoice"))',)),
        ('Windows/MainWindow.Accessibility.cs', ('context.Opened += ObserveOpen', 'await WaitForMenuCloseAsync(context)')),
        ('Mac/ProcessingHistory.swift', ('history(result.recordedRows[index].processing',)),
        ('Windows/MainWindow.LanguageResults.cs', ('AddHistory(selectedSegmentHistory, result, row.Processing',
            'InspectorAIProcessingRows.Children.Add(selectedSegmentHistory)')),
    ):
        for token in tokens:
            require(path, token, 'AI provider settings or segment history lost a required element: ' + token)
    for path, token in (
        ('Mac/StudioModel.swift', '$0.capability == capability && !allowed.contains($0.name)'),
        ('Windows/Views/SettingsDialog.Gemini.cs', 'option.Id == id && option.Capability == capability'),
    ):
        require(path, token, 'Gemini task menus must include compatible models discovered for the key')
    for path, guard in (
        ('Mac/OpenAISettings.swift', 'if studio.settings.openAIProfile == "custom" {'),
        ('Windows/Views/SettingsDialog.OpenAI.cs', 'if (id != "custom" || draft["openAIModels"] is not JsonObject models) return;'),
    ):
        body = source[path].partition(guard)[2]
        if not all(token in body for token in ('"openai-model-"', '"openai-reasoning"', '"openai-detail"')):
            raise ValueError(path + ': OpenAI model and level menus require Custom quality')
    for path, token in (
        ("Mac/OpenAISettings.swift", "ProviderDisplay.inherited(studio.settings.localAIProvider)"),
        ("Windows/Views/SettingsDialog.OpenAI.cs", "ProviderRouting.DefaultName(draft)"),
        ("Mac/LanguageResults.swift", 'ProviderInformationRow(label: "Analysis provider"'),
        ("Windows/MainWindow.LanguageResults.cs", 'AddProviderInfo(InspectorAIProcessingRows, "Analysis provider"'),
        ("Mac/AIModelDisplay.swift", '("Gemini", "✦"), ("OpenAI", "◎")'),
        ("Windows/Models/AIModelDisplay.cs", 'const string OpenAI = "◎"'),
        ("Windows/Models/AIModelDisplay.cs", 'const string Gemini = "✦"'),
    ):
        require(path, token, "Missing provider label or icon")
    for path, first, following in (
        ("Mac/OpenAISettings.swift", 'ProviderChoice(title: "Default provider"', 'ProviderChoice(title: task.1'),
        ("Windows/Views/SettingsDialog.OpenAI.cs", 'ProviderChoice(providers, "Default provider"', 'providers.Children.Add(taskRows)'),
    ):
        if not 0 <= source[path].find(first) < source[path].find(following):
            raise ValueError(path + ": Default provider must precede the task choices")
    for path, markers in (
        ("Mac/OpenAISettings.swift", ('ProviderChoice(title: "Default provider"', 'defaultLanguagePicker(forYouTube: false)', 'defaultLanguagePicker(forYouTube: true)', 'Label("Connect to OpenAI"')),
        ("Windows/Views/SettingsDialog.OpenAI.cs", ('ProviderChoice(providers, "Default provider"', 'refreshLanguages = BuildOutputLanguages(providers);', 'AddGeminiGroup(panel, "Connect to OpenAI")')),
        ("Mac/ProjectSourcesSettingsView.swift", ('ProviderChoice(title: "Video analysis provider"', 'projectLanguagePicker(project)', 'LanguageResultControls(studio:')),
        ("Windows/Views/ProjectSourcesSettingsControl.cs", ('SettingsDialog.ProviderChoice(providers, "Video analysis provider"', 'editor.AddProjectLanguageSetting(providers, project, ReloadProject)', 'Header = "AI Processing", Content = providers', 'body.Children.Add(editor.ProjectLanguageSettingsPanel(')),
    ):
        positions = []
        for marker in markers:
            require(path, marker, "Provider-aware settings must put the provider before the language controls")
            positions.append(source[path].index(marker))
        if positions != sorted(positions):
            raise ValueError(path + ": Provider choices must appear before language choices")
    mac_settings = source["Mac/ProjectSourcesSettingsView.swift"]
    if not any('ProviderChoice(title: "Video analysis provider"' in section and "projectLanguagePicker(project)" in section
               for section in swift_blocks(mac_settings, "Section")):
        raise ValueError("Provider-aware settings must group the Mac provider and project language")
    if 'if (editorMatches) editor.AddProjectLanguageSetting(providers, project, ReloadProject);' not in source["Windows/Views/ProjectSourcesSettingsControl.cs"]:
        raise ValueError("Provider-aware settings must show the Windows project language without Edit Result Languages")
    for path, tokens in (
        ("Mac/ProjectSourcesSettingsView.swift", ('appSettings.generationLanguages(project: project)',
            'OutputLanguagePicker(title: "Project Language"', '"select-language"', 'showsChoicesMenu: true')),
        ("Windows/MainWindow.ProjectSettings.cs", ('ProviderRouting.UsesOpenAIForOutputLanguage(Model.Settings.Data, project)',
            'const string title = "Project Language";', 'RunLanguageActionAsync("select-language"', 'AttachLanguageChoices(picker)')),
    ):
        for token in tokens:
            require(path, token, "Provider-aware settings must allow direct language selection")
    for path, tokens in (
        ("Mac/GeminiAPISettingsView.swift", ('Label("Gemini · " + group.title', '"gemini-model-" + row.id',
            'AIModelDisplay.name(current)', 'GeminiModelVersion.latest(choices)')),
        ("Windows/Views/SettingsDialog.Gemini.cs", ('"Gemini · " + group.Title', '"gemini-model-" + row.Id',
            'new GeminiModelOption(id, Models.AIModelDisplay.Name(id), capability)', '"Replace " + Models.AIModelDisplay.Name(expected)')),
        ("Mac/AIModelDisplay.swift", ('case "flashlite": name += " Flash-Lite"', 'case "preview", "latest"')),
        ("Windows/Models/AIModelDisplay.cs", ('case "flashlite": name += " Flash-Lite"', 'case "preview": case "latest":')),
    ):
        for token in tokens:
            require(path, token, 'Keep versioned Gemini model names and task groups consistent')
        if "Gemini Flash — Latest" in source[path]:
            raise ValueError(path + ": Never relabel a numbered Gemini model as Latest")
    for token in ('Content = advanced,', 'HorizontalContentAlignment = HorizontalAlignment.Stretch',
                  'AddSettingsRow(advanced, "API version", version, stackBelow: 320)',
                  'AddSettingsRow(advanced, "Video processing", processing, stackBelow: 320)'):
        require("Windows/Views/SettingsDialog.Gemini.cs", token, "Align Advanced labels and values")
    for path, tokens in (
        ("Mac/OnlineRequirements.swift", ('case "gemini": .gemini', 'case "openai": .openai',
            'case "sarvam": .sarvam', 'case "elevenlabs": .elevenlabs', 'narrationService(engine).map(canReach) ?? true')),
        ("Mac/SettingsView.swift", ('.selectionDisabled(!studio.canSelectNarrationEngine("sarvam"))',
            '.selectionDisabled(!studio.canSelectNarrationEngine("elevenlabs"))')),
        ("Mac/StudioModel.swift", ('OnlineRequirements.narrationAvailable(engine, canReach: ConnectivityService.shared.available)',
            'OnlineRequirements.narrationAvailable(settings.currentNarrationEngine, canReach: ConnectivityService.shared.available)')),
        ("Mac/ContentView.swift", ('shortcutActions.narrationReady = studio.narrationReady', 'return studio.narrationReady')),
        ("Mac/KeyboardShortcuts.swift", ('case "segment-one-synthesize": return narrationReady',
            'return narrationReady && descriptionCount > 0', 'return narrationReady && hasNarrationAudio && hasChangedNarration')),
        ("Windows/Services/OnlineRequirements.cs", ('"gemini" => OnlineService.Gemini', '"openai" => OnlineService.OpenAI',
            '"sarvam" => OnlineService.Sarvam', '"elevenlabs" => OnlineService.ElevenLabs',
            'NarrationService(engine) is not { } service || canReach(service)')),
        ("Windows/Views/SettingsDialog.cs", ('OnlineRequirements.NarrationAvailable(engine, ConnectivityService.Shared.Available)',
            'mode.RefreshChoices();', 'mode.IsEnabled && CanSelectNarrationEngine(option.Id)')),
        ("Windows/ViewModels/StudioViewModel.cs", ('OnlineRequirements.NarrationAvailable(CurrentNarrationEngine(), ConnectivityService.Shared.Available)',)),
        ("Windows/MainWindow.BulkActions.cs", ('var narrationReady = Model.CanNarrate;', 'Model.Idle && narrationReady')),
        ("Windows/MainWindow.xaml.cs", ('UpdateBulkActionState();', '(!narration || Model.CanNarrate)')),
        ("Windows/MainWindow.Menus.cs", ('"segment-one-synthesize" => Model.CanNarrate',
            'case "synthesize-tts": return tts', 'case "synthesize-changed": return tts')),
    ):
        for token in tokens:
            require(path, token, "Preserve narration connectivity gating")
    for path, markers in (
        ("Mac/ContentView.swift", ('Button(synthesisTitle, systemImage: "waveform")',
                                   '.contextMenu { synthesisButton() }',
                                   'saveEditedRows([draft]) { saved in',
                                   'synthesizeSegmentNarration(originalCue.id, in: saved)')),
        ("Windows/MainWindow.xaml.cs", ('new MenuFlyoutItem { Text = label, Icon = DesktopCommandIcon(synthesisCommand, existing) }',
                                        'synthesizeMenuItem.Click += (_, _) => RequestSynthesis();',
                                        'synthesisRequested && saved',
                                        'current.Id == p.Id && current.Folder == p.Folder',
                                        'current.Cues.FirstOrDefault(item => item.Id == draft.Id)',
                                        'savedCue.Text == draft.Text',
                                        'await SynthesizeSegmentNarrationAsync(savedCue)')),
        ("Windows/MainWindow.Commands.cs", ('case "segment-one-synthesize": await SynthesizeSegmentNarrationAsync(segment)',
                                            'await SynthesizeNarrationWithConfirmationAsync(new[] { "--segment", segment.Id })')),
    ):
        for marker in markers:
            require(path, marker, "The segment editor synthesis button and menu must share guarded narration after saving")

    for path, tokens in (
        ("Mac/ProviderRouting.swift", ('func showsGeminiVideoTools(', 'aiProvider != "vertex" && usesGeminiVideo(project)')),
        ("Mac/KeyboardShortcuts.swift", ('return showsGeminiVideoTools && resultProject?.showsAnalysisCopyAction == true',)),
        ("Mac/ContentView.swift", ('shortcutActions.showsGeminiVideoTools = studio.settings.showsGeminiVideoTools(project)',
            'project.analysisCopy != nil || editorActions.isCommandVisible("regenerate-ai-copy")')),
        ("Mac/StudioModel.swift", ('target.map({ settings.showsGeminiVideoTools($0) }) != true',)),
        ("Windows/Services/ProviderRouting.cs", ('bool ShowsGeminiVideoTools(', '!= "vertex" && UsesGeminiVideo(data, project)')),
        ("Windows/MainWindow.Presentation.cs", ('ProviderRouting.ShowsGeminiVideoTools(Model.Settings.Data, project) && project.CanManageAnalysisCopy',
            'p.AnalysisCopy != null || ShowAnalysisCopyAction(p)', 'PrepareAnalysisButton.IsEnabled = RefreshAnalysisButton.IsEnabled = false;')),
        ("Windows/ViewModels/StudioViewModel.cs", ('"check-video-availability") && !ShowsGeminiVideoTools',)),
    ):
        for token in tokens:
            require(path, token, "Gemini project tools follow effective video routing")
    windows_refresh = source["Windows/MainWindow.xaml.cs"].split("internal void RefreshAIAvailability()", 1)[1].split("private void UpdateEditorGenerationTooltip", 1)[0]
    if "UpdateBulkActionState();" not in windows_refresh or "UpdateProjectIntegrityUi();" not in windows_refresh:
        raise ValueError("Windows: Refresh narration controls after connectivity changes")
    for path, start, end, update, warning in (
        ("Mac/SettingsView.swift", ".onChange(of: ConnectivityService.shared.state(", ".onChange(of: studio.voiceSettings.ttsMode)",
         "noteVoiceConnection", "warnVoiceSelection"),
        ("Windows/Views/SettingsDialog.cs", "private void ConnectivityChanged(", "private readonly object nativeSampleOwner",
         "voiceSelectionWarning.NoteConnection", "WarnSelectedVoiceAsync"),
    ):
        require(path, start, "Keep passive connectivity changes quiet")
        handler = source[path].split(start, 1)[1].split(end, 1)[0]
        if update not in handler or warning in handler:
            raise ValueError(path + ": Keep passive connectivity changes quiet")
    for path, display, edit in (
        ("Mac/GeminiAPISettingsView.swift", 'LabeledContent("API version", value: studio.settings.apiVersion)', '$studio.settings.apiVersion'),
        ("Windows/Views/SettingsDialog.Gemini.cs", 'var version = new TextBlock', 'draft["apiVersion"] ='),
    ):
        require(path, display, "Keep Gemini API version read-only")
        if edit in source[path]:
            raise ValueError(path + ": Keep Gemini API version read-only")
    for path, token in (
        ("Mac/StudioModel.swift", '!VertexModelPolicy.isRollingAlias($0.name)'),
        ("Mac/GeminiAPISettingsView.swift", 'current.isEmpty || VertexModelPolicy.isRollingAlias(current)'),
        ("Windows/Views/SettingsDialog.Gemini.cs", 'if (IsRollingAlias(id)) return false;'),
    ):
        require(path, token, 'Gemini model pickers must exclude rolling aliases')
    for path in ("Mac/GeminiAPISettingsView.swift", "Windows/Views/SettingsDialog.Gemini.cs"):
        if any(old in source[path] for old in ('case .latest:', 'return "Latest";', '"Latest", "Flash"')):
            raise ValueError(path + ': Remove the Latest group from Gemini menus')
    for path, tokens in (
        ("Mac/ProjectSourcesSettingsView.swift", ('"Frame rate", value: info.frameRate', '"Video format", value: info.videoCodec')),
        ("Windows/Views/ProjectSourcesSettingsControl.cs", ('new ProjectVideoInformation(project)', '"Frame rate", info.FrameRate', '"Video format", info.VideoCodec', '"Audio", info.Audio')),
        ("Windows/Models/ProjectVideoInformation.cs", ('"avg_frame_rate"', '"r_frame_rate"', '"bit_rate"', 'JsonException')),
        ("Windows/MainWindow.Presentation.cs", ('new ProjectVideoInformation(p)', '"Frame Rate", info.FrameRate',
            '"Video Bit Rate", info.VideoBitRate', 'GeminiAvailabilitySection.Visibility = Model.ShowsGeminiVideoTools')),
        ("Windows/MainWindow.LanguageResults.cs", ('ProviderRouting.AnalysisLabel(Model.Settings.Data, project, kind)',
            'analysisProviderFields[kind] = providerField', 'value.Text = ProviderDisplay.Marked(label)')),
        ("Windows/MainWindow.xaml.cs", ('changed.Contains("localProviderOverrides")', 'RefreshAnalysisProviderFields();', 'InspectorProviderWarning.Text = analysisWarning')),
        ("Windows/ViewModels/StudioViewModel.cs", ('"prepare-analysis-video" or "check-video-availability"', '? CanUseGeminiFiles : CanUseAIForProject(Project, command)')),
        ("Mac/ContentView.swift", ('"Video Bit Rate", information.videoBitRate', 'studio.settings.showsGeminiVideoTools(p)', '!studio.narrationReady')),
    ):
        for token in tokens:
            require(path, token, 'Keep inspector and project information synchronized')
    for path in ("Mac/LanguageResults.swift", "Windows/MainWindow.LanguageResults.cs"):
        require(path, '"Created with · "', 'Inspector must identify saved processing')
        if 'Next run' in source[path] or 'nextrun(' in source[path].lower():
            raise ValueError(path + ': keep future provider choices in Settings')
    require('Mac/SettingsView.swift', '.disabled(!(studio.settings.hasPersonalGeminiKey || studio.openAIReady))', 'disable Developer mode without a personal Gemini or verified OpenAI key')
    require('Windows/Views/SettingsDialog.Appearance.cs', 'IsEnabled = HasAIKey', 'disable Developer mode without a personal Gemini or verified OpenAI key')
    settings = source['Windows/Views/SettingsDialog.cs']
    labels = re.search(r'var labels = new\[\] \{([^}]+)\}', settings)
    glyphs = re.search(r'var glyphs = new\[\] \{([^}]+)\}', settings)
    label_count = len(re.findall(r'"[^"]+"', labels.group(1))) if labels else 0
    glyph_count = len(re.findall(r'"[^"]+"', glyphs.group(1))) if glyphs else 0
    if not label_count or label_count != glyph_count:
        raise ValueError('Windows Settings must keep section labels and icons aligned')

    for path, tokens in (
        ('Mac/SettingsView.swift', ('Account and billing', 'Vidi Account')),
        ('Mac/GeminiAPISettingsView.swift', ('creditModelSections', 'Vidi Account')),
        ('Mac/ContentView.swift', ('InspectorBillingUsage', 'AIAccountAccessNotice')),
        ('Windows/Views/SettingsDialog.cs', ('Account and billing', 'Vidi Account')),
        ('Windows/Views/SettingsDialog.Gemini.cs', ('AddCreditChoice(', 'Vidi Account')),
        ('Windows/MainWindow.xaml', ('InspectorBillingUsage', 'AiAccessAccountAction')),
    ):
        if any(token in source[path] for token in tokens):
            raise ValueError(path + ': Account controls belong on the VidiStudio-Account branch')
    for path, token in (
        ('Mac/GeminiAPISettingsView.swift', 'SecureField("API key", text: $apiKey)'),
        ('Windows/Views/SettingsDialog.Gemini.cs', 'var key = new PasswordBox'),
        ('Mac/SettingsView.swift', 'Label("Apple Voices", systemImage: "speaker.wave.2").tag("system")'),
        ('Windows/Views/SettingsDialog.cs', 'new("windows-core", "Windows OneCore")'),
    ):
        require(path, token, 'keep personal Gemini and on-device narration controls')

    headings = ('Project details', 'Transcript', 'Summary', 'Saved processing by task', 'Audio description details', 'Description origins', 'Create narration audio')
    for path, markers in (
        ('Mac/ADOverviewView.swift', [f'overviewGroup("{title}")' for title in headings[:5]] +
            [f'.accessibilityGroup("{title}")' for title in headings[5:]]),
        ('Windows/MainWindow.xaml', [f'AutomationProperties.Name="{title}"' for title in headings]),
    ):
        section = source[path].split('x:Name="OverviewPanel"', 1)[-1]
        last = -1
        for marker in markers:
            position = section.find(marker, last + 1)
            if position < 0: raise ValueError(path + ': missing or misplaced Overview group ' + marker)
            last = position

    for path in ('Mac/ADOverviewView.swift', 'Windows/MainWindow.Presentation.cs'):
        require(path, '"Summary status"', 'Overview must show summary availability')
        require(path, '"Summary characters"', 'Overview must show summary length')

    for path, marker in (
        ('Mac/ContentView.swift', 'ProgressView(message)'),
        ('Windows/MainWindow.xaml', 'x:Name="SharedVideoRing"'),
        ('Mac/ContentView.swift', '"shared-file-opening"'),
        ('Windows/MainWindow.xaml.cs', '"shared-file-opening"'),
        ('Mac/ContentView.swift', '"shared-youtube-opening"'),
        ('Windows/MainWindow.xaml.cs', '"shared-youtube-opening"'),
    ):
        require(path, marker, 'shared project progress must cover video files and YouTube links')
    require('Mac/GeminiAPISettingsView.swift', '.disabled(!studio.canChooseDeveloperModels || groups.isEmpty)', 'Developer model pickers require a verified key and task models')
    require('Windows/Views/SettingsDialog.Gemini.cs', 'selector.IsEnabled = CanChooseDeveloperModels && choices.Count > 0', 'Developer selectors require a verified catalog')
    require('Mac/VidiStudioApp.swift', 'MainWindowLifetime(isLibrary: true)', 'All Projects must register as the library window')
    require('Mac/VidiStudioApp.swift', 'func application(_ application: NSApplication, open urls: [URL])', 'external activation must not promote the minimized library scene')
    require('Mac/VidiStudioApp.swift', 'andEventID: AEEventID(kAEGetURL)', 'project URLs must bypass the default reopen of minimized All Projects')
    require('Mac/ContentView.swift', 'appDelegate.takeSharedURLs().forEach(handleSharedURL)', 'the library must forward queued and live external activations')
    require('Mac/ContentView.swift', 'AppWindowLifetime.returnToLibrary { openWindow(id: "studio") }', 'editor close must return to All Projects')
    require('Windows/App.xaml.cs', 'var target = ProjectLibrary();', 'external activation must start in All Projects')
    require('Windows/MainWindow.xaml.cs', 'App.OpenOrActivateEditor(folder)', 'external activation must open a separate editor')
    require('Windows/MainWindow.Menus.cs', 'if (wasEditor && windowClosed) App.ShowProjectLibrary();', 'editor close must return to All Projects')
    require('Mac/ContentView.swift', 'geometry.size.height - 180 - dividerHeight', 'reserve height for the active editor section')
    require('Windows/MainWindow.xaml', '<RowDefinition x:Name="PreviewRow" Height="2*" MaxHeight="320"/>', 'share available height between preview and section content')
    require('Windows/MainWindow.xaml.cs', 'PreviewRow.Height = showPreview && !besideTimeline ?', 'return preview space to the active section when hidden')
    for marker in ('SizeChanged="Segments_SizeChanged"', 'Loaded="SegmentContent_Loaded"', 'Unloaded="SegmentContent_Unloaded"',
                   'AutomationProperties.Name="{Binding ProviderLabel}"'):
        require('Windows/MainWindow.xaml', marker, 'keep timed text and its provider accessible in short windows')
    for marker in ('Segments.ActualHeight < ShortSegmentViewport', 'Grid.SetRow(body, compact ? 0 : 1)',
                   'Grid.SetRow(details, compact ? 1 : 0)', 'visibleSegmentPanels.Remove((Grid)sender)'):
        require('Windows/MainWindow.xaml.cs', marker, 'keep timed text and its provider accessible in short windows')
    for marker in ('speechEngineGroup.Children.Remove(speechEngineRow)', 'narrationGroup.Children.Add(speechEngineRow)',
                   'speechEngineRow = AddSettingsRow(narrationGroup, "Speech engine", mode, stretchControl: true)'):
        require('Windows/Views/SettingsDialog.cs', marker, 'retain one labelled speech engine picker across settings rebuilds')
    editor_scene = source['Mac/VidiStudioApp.swift'].split('id: "project-editor"', 1)[1].split('Window("My YouTube Videos"', 1)[0]
    if '.defaultWindowPlacement' not in editor_scene or 'context.defaultDisplay.visibleRect' not in editor_scene:
        raise ValueError('Mac editor must open maximized within the usable display')
    require('Windows/MainWindow.xaml.cs', 'presenter.Maximize();', 'Windows editor must open maximized')
    require('Mac/SettingsWindowChrome.swift', 'guard !libraryWindow.isMiniaturized else { return }', 'keep minimized All Projects minimized')
    require('Windows/App.xaml.cs', 'library.BringToForeground(restoreMinimized: false);', 'keep minimized All Projects minimized')
    require('Windows/MainWindow.xaml.cs', 'if (IsIconic(hWnd))', 'foreground activation must preserve maximized windows')
    require('Windows/MainWindow.Presentation.cs', 'PrivateYouTubeChannel: null, ActiveLocalYouTubePlaybackPath: null', 'opening saved private projects must not require remote YouTube access')
    require('Windows/MainWindow.xaml.cs', 'PrivateYouTubeAccessException => "Video Unavailable"', 'private-video recovery must show an unsupported-video notice')
    for path, token in (
        ("Mac/YouTubeInspectorInformationView.swift", '"Replace Local Playback Video…" : "Choose Local Playback Video…"'),
        ("Windows/MainWindow.xaml", 'x:Name="ChoosePrivatePlaybackVideo"'),
        ("Mac/GeneratedContentDeletionView.swift", '"delete-local-playback-video"'),
        ("Windows/MainWindow.LanguageResults.cs", '"delete-local-playback-video"'),
        ("Mac/GeneratedContentDeletionView.swift", '"delete-original-audio"'),
        ("Windows/MainWindow.LanguageResults.cs", '"delete-original-audio"'),
        ("Mac/GeneratedContentDeletionView.swift", '.disabled(filename == nil)'),
        ("Windows/MainWindow.LanguageResults.cs", 'IsEnabled = filename != null'),
        ("Mac/ExportOptionsMenu.swift", "project.usesStandaloneYouTubeAudio ? [.audio, .text]"),
        ("Windows/Views/ExportDialog.cs", "ExportProject?.UsesStandaloneYouTubeAudio == true && i is 0 or 3"),
        ('Mac/KeyboardShortcuts.swift', 'Menu("Video Player", systemImage: "play.rectangle")'),
        ('Mac/KeyboardShortcuts.swift', '.disabled(editor?.canRun("use-local-video-player") != true)'),
        ('Windows/MainWindow.Menus.cs', 'group.IsEnabled = Model.Project is { } project && (CanChangeYouTubePlayback(project) || (Model.Idle && project.AnalysisCopy != null));'),
        ('Windows/MainWindow.Menus.cs', 'Submenu("Video Player", Command("play-original-video"), Command("play-smaller-ai-copy"), Separator(), Command("regenerate-ai-copy"), Command("use-youtube-player"), Command("use-local-video-player"), Separator(), Command("choose-playback-video"), Command("remove-playback-video"))'),
        ('Mac/ContentView.swift', 'NativeVideoPlayer(player: playback.player, playback: playback, previewMenu: previewMenu)'),
        ('Mac/ContentView.swift', '.contextMenu { previewMenu.items }'),
        ('Mac/ContentView.swift', 'self == .original ? "Play Original Video" : "Play Smaller AI Copy"'),
        ('Mac/NativeVideoPlayer.swift', 'Item(id: file.playbackCommand, title: file.playbackTitle'),
        ('Mac/NativeVideoPlayer.swift', 'item.state = action.selected ? .on : .off'),
        ('Mac/NativeVideoPlayer.swift', 'Item(id: "copy-to", title: "Copy and Translate…"'),
        ('Mac/NativeVideoPlayer.swift', 'Item(id: "project-settings", title: "Open Project Settings…"'),
        ('Mac/NativeVideoPlayer.swift', 'else if actions.canChooseYouTubePlayer'),
        ('Mac/PlaybackModel.swift', 'view.contextMenuMonitor.update(previewMenu, on: view)'),
        ('Windows/MainWindow.Menus.cs', 'playerMenu.Items.Add(Command("copy-to"));'),
        ('Windows/MainWindow.Menus.cs', 'playerMenu.Items.Add(Command("project-settings"));'),
        ('Windows/MainWindow.Menus.cs', 'playerMenu.Items.Add(Command("play-original-video"));'),
        ('Windows/MainWindow.Menus.cs', 'playerMenu.Items.Add(Command("play-smaller-ai-copy"));'),
        ('Windows/MainWindow.Menus.cs', 'playerMenu.Items.Add(Command("use-youtube-player"));'),
        ('Windows/MainWindow.Menus.cs', 'playerMenu.Items.Add(Command("use-local-video-player"));'),
        ('Windows/MainWindow.Menus.cs', 'PreviewPanel.ContextFlyout = playerMenu;'),
        ('Windows/MainWindow.Menus.cs', 'YouTubePlayer.AddHandler(UIElement.PointerReleasedEvent,'),
        ('Windows/MainWindow.Menus.cs', 'NormalizeMenuSeparators(playerMenu.Items);'),
        ('Mac/ContentView.swift', 'informationRow("Preview Source", file.map'),
        ('Windows/MainWindow.Presentation.cs', 'AddInfo(VideoDetails, "Preview Source", preview, spokenValue: preview);'),
        ('Mac/ContentView.swift', 'InspectorSection("Smaller AI Copy")'),
        ('Mac/ContentView.swift', 'LocalVideoFilePolicy.displaySize(copy.size)'),
        ('Mac/ContentView.swift', 'editorActions.run("regenerate-ai-copy")'),
        ('Windows/MainWindow.xaml', 'Text="Smaller AI Copy" FontWeight="SemiBold"'),
        ('Windows/MainWindow.Presentation.cs', 'FormatInspectorFileSize(copy.Size)'),
        ('Windows/MainWindow.Menus.cs', 'await RunDesktopCommandAsync(manageAICopy);'),
        ('Windows/MainWindow.Menus.cs', 'case "regenerate-ai-copy": await CreateOrRegenerateAnalysisCopyAsync();'),
        ('Windows/MainWindow.xaml.cs', 'ConfirmRegenerationAsync("Regenerate Smaller AI Copy?"'),
        ('Windows/Views/ProgressOverlay.xaml', 'AutomationProperties.Name="Smaller AI copy progress"'),
        ('Mac/ContentView.swift', '.accessibilityIdentifier("smaller-ai-copy-progress")'),
        ('Mac/ContentView.swift', 'ProjectVideoFileRow(file: .original,'),
        ('Mac/ContentView.swift', 'ProjectVideoFileRow(file: .analysisCopy,'),
        ('Mac/ContentView.swift', '.confirmationDialog(file.informationTitle'),
        ('Mac/ContentView.swift', 'if editorActions.isCommandVisible("regenerate-ai-copy") {'),
        ('Mac/KeyboardShortcuts.swift', 'case "regenerate-ai-copy": return !hasUnsavedSummaryEdits && resultProject?.originalExceedsAnalysisCopyLimit == true'),
        ('Windows/MainWindow.Presentation.cs', 'AddProjectVideoFileRow(panel, project, project.Source, isCopy: false'),
        ('Windows/MainWindow.Presentation.cs', 'AddProjectVideoFileRow(AICopyDetails, p, copy.Path, isCopy: true'),
        ('Windows/MainWindow.Menus.cs', 'InspectorManageAICopyButton.Visibility = Model.Project is { } copyProject && ShowAnalysisCopyAction(copyProject)'),
        ('Windows/MainWindow.Menus.cs', 'case "regenerate-ai-copy": return Model.Idle && ShowAnalysisCopyAction(p) && OriginalExceedsAnalysisCopyLimit(p) && !summaryEditMode;'),
        ('Windows/MainWindow.Presentation.cs', 'Length > Views.NewProjectDialog.MaximumLocalVideoBytes'),
        ('Windows/MainWindow.Presentation.cs', 'options.ItemsToSelect.Add(file);'),
        ('Mac/YouTubeInspectorInformationView.swift', 'Button("Remove Local Playback Video…", systemImage: "trash")'),
        ('Windows/MainWindow.YouTube.cs', 'button.Content = MenuIcons.Create(id);'),
        ('Mac/ImportAssetsView.swift', 'Section("Local playback video") { playbackVideoRow }'),
        ('Windows/Views/ImportAssetsDialog.cs', 'panel.Children.Insert(0, Section("Local playback video", row));'),
        ('Mac/ImportAssetsView.swift', 'canChoose: project.allowsOriginalAudioImport && selection.localPlaybackVideo == nil'),
        ('Mac/ImportAssetsView.swift', '.disabled(!studio.canChooseYouTubePlaybackVideo(project) || selection.originalAudio != nil)'),
        ('Windows/Views/ImportAssetsDialog.cs', 'CanChooseOriginalAudio => !hasSavedPlaybackVideo && localPlaybackVideo == null'),
        ('Windows/Views/ImportAssetsDialog.cs', 'CanChoosePlaybackVideo => !hasSavedOriginalAudio && originalAudio == null'),
    ):
        require(path, token, 'YouTube playback, deletion and export controls must stay aligned')
    for path, token in (
        ('Mac/GeminiFilesBrowser.swift', 'ProgressView().progressViewStyle(.circular).controlSize(.small)'),
        ('Mac/GeminiFilesBrowser.swift', 'announce("Loading Gemini Files…")'),
        ('Windows/Views/GeminiFilesBrowser.cs', 'refreshRing.IsActive = active;'),
        ('Windows/Views/GeminiFilesBrowser.cs', 'SetRefreshProgress(true);'),
        ('Windows/Views/GeminiFilesBrowser.cs', 'RaiseAutomationEvent(AutomationEvents.LiveRegionChanged)'),
    ):
        require(path, token, 'Gemini Files refresh must show and announce listing progress')
    new_project = source['Mac/ContentView.swift'].split('private struct NewProjectView', 1)[1].split('private struct AICopyProgressView', 1)[0]
    if not all(token in new_project for token in ('.accessibilityIdentifier("new-project-title")',
            '.fixedSize(horizontal: false, vertical: true)', '.frame(minHeight: 0, maxHeight: .infinity)',
            'maxHeight: preferredHeight, alignment: .topLeading')):
        raise ValueError('New Project must keep its title inset while the form shrinks and scrolls')
    for path, start, end in (
        ('Mac/ProjectBrowserPage.swift', '.toolbar {', '.safeAreaInset(edge: .bottom)'),
        ('Windows/MainWindow.xaml', 'x:Name="GalleryToolbarActions"', '</StackPanel>'),
    ):
        toolbar = source[path].split(start, 1)[1].split(end, 1)[0]
        if 'New Cloud Project' in toolbar:
            raise ValueError(path + ': the gallery toolbar must use one New Project action')
    for path, tokens in (
        ('Mac/ProjectBrowserPage.swift', ('Button("Filter Projects", systemImage:',
                                           'actions.run("projects-filter-dialog")', 'aiProviderFilter: $aiProviderFilter',
                                           'ProjectFilterSheet(source: sourceFilter', 'SavedAIProvider.projectFilterOptions(projects)',
                                           'aiProviderOptions: aiProviderOptions')),
        ('Mac/ProjectFilterSheet.swift', ('onFilter(source, language, provider, sort)', '.keyboardShortcut(.cancelAction)',
                                         '.keyboardShortcut(.defaultAction)', '.contextMenu', 'Picker("Sort by", selection: $sort)',
                                         'ForEach(aiProviderOptions')),
        ('Windows/MainWindow.xaml', ('x:Name="GalleryFilterProjects"', 'Click="GalleryFilterProjects_Click"')),
        ('Windows/MainWindow.Presentation.cs', ('ShowProjectFiltersAsync()', 'CompactDialogLayout.Card(fields, "Project filters")',
                                                'result == ContentDialogResult.Primary', 'ApplyGalleryFilters(selectedSource.Id',
                                                'Picker("Sort by", sortOptions, Model.ProjectSort)',
                                                'providerOptions = Model.ProjectFilterAIProviders')),
    ):
        for token in tokens:
            require(path, token, 'All Projects must stage filters in an accessible dialog')
    for path, token in (
        ('Windows/Views/NewProjectDialog.cs', 'Grid.SetRow(sourceCard, 1); layout.Children.Add(sourceCard);'),
        ('Windows/Views/NewProjectDialog.cs', 'Grid.SetRow(form, 2); layout.Children.Add(form);'),
        ('Windows/Views/WindowAppearance.cs', 'keepsSize = dialog is NewProjectDialog;'),
        ('Windows/Views/WindowAppearance.cs', 'if (keepsSize || disposed || observing) return;'),
        ('Windows/MainWindow.xaml.cs', 'ShowDialogAsync(dialog, Views.NewProjectDialog.WindowWidth, Views.NewProjectDialog.WindowHeight);'),
    ):
        require(path, token, 'Windows New Project must use fixed bounds across sources')
    for path, token in (
        ('Mac/ContentView.swift', 'libraryStudio.newProjectPresentation(for: windowOwner)'),
        ('Mac/ContentView.swift', 'studio.pickLocalVideo(attachedTo: sheet)'),
        ('Mac/ContentView.swift', 'Button(chooseVideoTitle, systemImage: "folder", action: chooseVideo)'),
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
        ('Windows/Views/NewProjectDialog.cs', 'chooseVideoItem.Click += async (_, _) => await ChooseVideoAsync();'),
    ):
        require(path, token, 'New Project must keep the native file picker owned and accessible')
    for path, tokens in (
        ('Mac/StudioModel.swift', ['"Use OpenAI"', 'button.isEnabled = available',
            'item.isEnabled = button.isEnabled', 'button.menu = menu', 'case .alertThirdButtonReturn where !asCloud && openAIReady',
            '"--openai-original"', 'needsGeminiCopy(command, project: target, extra: extra)', '"Use OpenAI Instead"',
            'execute(switchProvider ? "set-video-provider" : "regenerate-ai-copy"', 'execute(command, extra: extra, project: updated']),
        ('Mac/ContentView.swift', ['openAIImport: openAIImport', 'if processingLargeVideo { studio.cancelCurrentOperation() }']),
        ('Mac/ProjectSourcesSettingsView.swift', ['ProviderDisplay.inherited(appSettings.localAIProvider)', 'if project.isYouTubeURLProject {', 'LabeledContent("Video analysis provider") { Label("Gemini", systemImage: "sparkle") }', '"youtube-video-provider"', '"project-video-provider"', '"set-video-provider"']),
        ('Windows/Views/ProjectSourcesSettingsControl.cs', ['ProviderRouting.DefaultName(editor.Model.Settings.Data)', 'if (project.IsYouTube)', 'new TextBlock { Text = "Gemini"', '"youtube-video-provider"', '"project-video-provider"', '"set-video-provider"']),
        ('Windows/Views/NewProjectDialog.cs', ['"Use OpenAI"', 'button.ContextFlyout = menu;',
            'button.Click += ChooseOpenAI;', 'item.Click += ChooseOpenAI;', 'OpenAIKeyVerification.Ready(settings.Data)']),
        ('Windows/MainWindow.xaml.cs', ['"--openai-original"', '"Use OpenAI Instead"', 'dialog.VideoChoice)', 'IsSecondaryButtonEnabled = available']),
        ('Windows/ViewModels/StudioViewModel.cs', ['ProviderRouting.NeedsGeminiCopy(Settings.Data, original, command, extra)',
            'RunAsync(useOpenAI ? "set-video-provider" : "regenerate-ai-copy"']),
    ):
        for token in tokens:
            require(path, token, 'Large local video imports must share the guarded OpenAI choice and analysis path')
    for path, start, end in (
        ('Mac/StudioModel.swift', 'func importVideo(at url:', 'private var usesOpenAIForLocalAnalysis'),
        ('Windows/MainWindow.xaml.cs', 'private async Task<string?> ImportLocalVideoAsync(', 'public async Task OpenYouTubeUrlAsync'),
    ):
        creation = source[path].split(start, 1)[1].split(end, 1)[0]
        if any(token in creation for token in ('"analyze"', 'localAIProvider', 'localProviderOverrides', 'Settings.Save()')):
            raise ValueError('Project creation must not start analysis or modify global providers')
    if 'MediaPlayerElement' in source['Windows/Views/NewProjectDialog.cs']:
        raise ValueError('New Project shows local file status without a video player')
    for path, token in (
        ('Mac/ContentView.swift', 'pickProjectLocation(startingAt: projectLocation, attachedTo: sheet)'),
        ('Mac/ContentView.swift', 'smallerAICopy: smallerAICopy, projectLocation: projectLocation, completion: finished'),
        ('Mac/ContentView.swift', 'reuseExisting: false, projectLocation: projectLocation, completion: finished'),
        ('Mac/YouTubeViews.swift', '"--library", projectLocation?.path ?? settings.libraryPath'),
        ('Windows/Views/NewProjectDialog.cs', 'Icon = MenuIcons.Create("choose-project-location")'),
        ('Windows/Views/NewProjectDialog.cs', 'chooseLocationItem.Click += async (_, _) => await ChooseProjectLocationAsync();'),
        ('Windows/Views/NewProjectDialog.cs', 'locationRow.ContextFlyout = locationMenu;'),
    ):
        require(path, token, 'New Project must offer a per-project location and its matching context action')
    for token in ('Key = VirtualKey.F10', 'Modifiers = VirtualKeyModifiers.Shift', 'ScopeOwner = chooseLocation',
                  'chooseLocation.KeyboardAccelerators.Add(locationMenuShortcut);',
                  'locationMenu.ShowAt(chooseLocation, new FlyoutShowOptions { ShowMode = FlyoutShowMode.Standard });'):
        require('Windows/Views/NewProjectDialog.cs', token, 'Windows New Project must open the same location context menu with focused Shift+F10')
    for path, token in (
        ('Mac/ContentView.swift', 'announceProcessingStart(studio, suppress: openProjects.sharedVideoOpening != nil)'),
        ('Mac/ContentView.swift', '.announceProcessingStart(studio, usesGenerationIndicator: true)'),
        ('Mac/ContentView.swift', '.modifier(GenerationProcessingAccessibility(studio: studio))'),
        ('Mac/ContentView.swift', 'content.task(id: appearsActive ? studio.generationAnnouncementStage : nil)'),
        ('Windows/MainWindow.xaml.cs', 'Model.TakeGenerationAnnouncement() is not { } message'),
        ('Windows/MainWindow.xaml.cs', 'AutomationNotificationProcessing.ImportantAll, message, "generation-processing"'),
        ('Windows/MainWindow.xaml.cs', 'StatusRing.Visibility != Visibility.Visible'),
        ('Windows/Views/ProgressOverlay.xaml.cs', 'peer.RaiseNotificationEvent(AutomationNotificationKind.Other,'),
        ('Windows/Views/ProgressOverlay.xaml.cs', 'GetForegroundWindow() != WinRT.Interop.WindowNative.GetWindowHandle(window)'),
        ('Windows/Views/ProgressOverlay.xaml.cs', 'model.HasAnnouncedProcessing = true;'),
        ('Windows/Views/ProgressOverlay.xaml', 'AutomationProperties.AutomationId="ProcessingStatus"'),
    ):
        require(path, token, 'Processing must be announced where it appears without moving focus')
    for path, tokens in (
        ('Mac/ContentView.swift', ('Image(systemName: "xmark.circle.fill")', '.font(.body.weight(.semibold))',
                                  '.foregroundStyle(errorColor)')),
        ('Windows/Views/NewProjectDialog.cs', ('Glyph="&#xE711;"', 'TextWrapping="Wrap" FontSize="16"',
                                               'SystemFillColorCriticalBrush', 'youtubeError.Visibility')),
    ):
        for token in tokens:
            require(path, token, 'New Project YouTube errors need a red cross and larger wrapping text')
    for path, token in (
        ('Mac/ContentView.swift', 'InspectorAIProcessing(studio: studio'),
        ('Mac/LanguageResults.swift', '"assign-result-ai-provider"'),
        ('Windows/MainWindow.xaml', 'x:Name="InspectorAIProcessingRows"'),
        ('Windows/MainWindow.LanguageResults.cs', '"assign-result-ai-provider"'),
    ):
        require(path, token, 'the inspector must show and assign saved AI providers')
    for path, action in [
        ('Mac/YouTubeProjectPreview.swift', 'YouTubeService.shared.video(videoID)'),
        ('Windows/Views/NewProjectDialog.cs', 'FetchYouTubeDetailsAsync(YouTubeService.Shared.VideoAsync)'),
        ('Mac/ProjectSourcesSettingsView.swift', 'Button("YouTube Details…"'),
        ('Windows/Views/ProjectSourcesSettingsControl.cs', 'Action("YouTube Details…", "youtube-details")'),
        ('Mac/YouTubeViews.swift', 'YouTubeService.shared.refreshedProjectVideo('),
        ('Mac/YouTubeInspectorInformationView.swift', 'YouTubeService.shared.refreshedProjectVideo('),
        ('Windows/MainWindow.YouTube.cs', '(YouTubeMetadataClient ?? YouTubeService.Shared).RefreshedProjectVideoAsync(id, project)'),
    ]:
        require(path, action, 'linked YouTube videos must retain metadata lookup and details')
    for path, action in (
        ('Mac/ProjectSourcesSettingsView.swift', 'YouTubePlaybackVideoControls(studio: model, project: project, inProjectSettings: true)'),
        ('Mac/ProjectSourcesSettingsView.swift', 'YouTubeProjectLinkButtons(studio: model, project: project)'),
        ('Mac/ProjectSourcesSettingsView.swift', 'Text("Imported assets").accessibilityAddTraits(.isHeader)'),
        ('Mac/ProjectSourcesSettingsView.swift', 'deleteContentButton(project).contextMenu { deleteContentButton(project) }'),
        ('Windows/Views/ProjectSourcesSettingsControl.cs', 'Header = "Imported assets"'),
        ('Windows/Views/ProjectSourcesSettingsControl.cs', 'item.Click += async (_, _) => await RunAction("delete-content");'),
        ('Windows/Views/ProjectSourcesSettingsControl.cs', 'MainWindow.BuildYouTubeProjectLinks(project)'),
        ('Windows/Views/ProjectSourcesSettingsControl.cs', 'editor.BuildYouTubePlaybackControls(project, RunAction, inProjectSettings: true)'),
        ('Mac/YouTubeInspectorInformationView.swift', 'if showSource && (!inProjectSettings || project.youtubePlaybackVideo != nil || project.originalAudio != nil)'),
        ('Windows/MainWindow.YouTube.cs', 'var fileRow = !inProjectSettings || attachment != null || project.OriginalAudio != null'),
        ('Mac/ProjectSourcesSettingsView.swift', '.accessibilityValue(imported ? "Imported" : "")'),
        ('Windows/Views/ProjectSourcesSettingsControl.cs', 'AutomationProperties.SetHelpText(button, "Imported");'),
        ('Windows/MainWindow.YouTube.cs', 'var item = new MenuFlyoutItem { Text = title, Icon = MenuIcons.Create(id), IsEnabled = enabled };'),
    ):
        require(path, action, 'Project Settings must preserve shared actions and imported assets')
    for path, token in (
        ('Mac/ContentView.swift', 'Visibility: \\(youtubePreview.video.visibility.capitalized)'),
        ('Mac/ContentView.swift', 'return ["public", "unlisted"].contains(video.visibility)'),
        ('Windows/Views/NewProjectDialog.cs', '"Visibility: " + '),
        ('Windows/Views/NewProjectDialog.cs', 'if (video.Visibility == "private") throw new YouTubeLinkIssueException'),
    ):
        require(path, token, 'pasted YouTube links must show visibility and gate private project creation')
    for path, markers in (
        ('Mac/GeminiAPISettingsView.swift', ('"Vertex AI"', 'Google Cloud connection')),
        ('Windows/Views/SettingsDialog.Gemini.cs', ('"Vertex AI"', 'Google Cloud connection')),
        ('Mac/ContentView.swift', ('My YouTube Videos', 'Choose YouTube captions', 'InspectorSection("Cloud Storage")')),
        ('Windows/Views/NewProjectDialog.cs', ('My YouTube Videos', 'Choose YouTube captions', 'Cloud Storage')),
        ('Windows/MainWindow.Presentation.cs', ('"Vertex AI project"', 'Open Video in Google Cloud Console')),
        ('Mac/YouTubeService.swift', ('Authorization', 'oauth2', 'playlistItems', 'captions.download')),
        ('Windows/Services/YouTubeService.cs', ('Authorization', 'oauth2', 'playlistItems', 'captions.download')),
    ):
        if any(marker in source[path] for marker in markers):
            raise ValueError(path + ': a retired Google account or provider action is present')
    for reader in ('Mac/StudioHelp.swift', 'Windows/Views/HelpWindow.xaml.cs'):
        require(reader, 'https://vidistudio.varunmanojkumar.in/docs"', 'Help must load the shared website guide')
        require(reader, 'Documentation requires internet.', 'Help must explain an unavailable connection')
    require('Mac/StudioHelp.swift', 'view.load(URLRequest(url: url', 'Mac Help must render the website directly')
    require('Windows/Views/HelpWindow.xaml.cs', 'core.NavigateWithWebResourceRequest(request)', 'Windows Help must render the website directly')
    for reader in ('Mac/StudioHelp.swift', 'Windows/Views/HelpWindow.xaml'):
        require(reader, '"Retry"', 'Help must offer Retry after a loading error')
        require(reader, 'Open in Browser', 'Help needs a browser action')
        require(reader, 'Loading documentation', 'Help needs an accessible loading indicator')
    mac_about = source['Mac/AboutSettingsView.swift']
    win_about = source['Windows/Views/SettingsDialog.Information.cs'].split('private void BuildAbout(', 1)[1].split('private Button LicenseAction', 1)[0]
    for about in (mac_about, win_about):
        if 'Keyboard shortcuts' in about or 'Jump to Time' in about:
            raise ValueError('About must keep shortcuts in Help')
    if 'Other components' in win_about:
        raise ValueError('Windows About must omit Other components')
    for token in ('"VidiStudio"', '"FFmpeg"', '"Piper voices"', '"Bundled version"', '"License"', '"Open FFmpeg License"', '"Third-party notices"', '"Open Piper License"', '"Piper source code"'):
        if token not in mac_about or token not in win_about:
            raise ValueError('About must retain shared information groups and license actions: ' + token)
    mac_groups = re.findall(r'header: \{ Text\("([^"]+)"\)', mac_about)
    win_groups = re.findall(r'CompactGroup\(panel,"([^"]+)"\)', win_about.split('private Button LicenseAction', 1)[0])
    if mac_groups != win_groups:
        raise ValueError('About group hierarchy/order must match on both desktops')
    help_sources = {'Mac/SettingsView.swift': source['Mac/SettingsView.swift'], 'Windows/Views/SettingsDialog.Information.cs': source['Windows/Views/SettingsDialog.Information.cs'].split('private void BuildHelp(', 1)[1].split('private void BuildAbout(', 1)[0]}
    for path, help_source in help_sources.items():
        for label in ('Open VidiStudio Help', 'Help and keyboard shortcuts', 'Keyboard shortcut reference', 'settings-shortcut-reference'):
            if label not in help_source: raise ValueError(path + ': Help controls and shortcut-reference menu must match')
    require('Windows/Views/SettingsDialog.Information.cs', 'guide.Children.Add(openHelp);', 'Help button must match Mac placement')
    require('Windows/Views/SettingsDialog.Information.cs', 'openHelp.Click += (_,_) => App.OpenHelpWindow', 'opening Help must keep Settings open')
    require('Mac/SettingsView.swift', '@State private var shortcutReferenceExpanded = false', 'Help reference starts collapsed')
    require('Windows/Views/SettingsDialog.Information.cs', 'private bool shortcutReferenceExpanded = false;', 'Help reference starts collapsed')
    require('Windows/Views/SettingsDialog.Information.cs', 'IsExpanded = shortcutReferenceExpanded', 'Help reference must retain expansion across navigation')
    require('Windows/Views/SettingsDialog.Information.cs', 'shortcutReferenceExpanded = reference.IsExpanded', 'Help reference must retain expansion across navigation')
    mac_reference = source['Mac/KeyboardShortcuts.swift'].split('struct ShortcutReferenceView: View', 1)[1]
    win_registry = source['Windows/MainWindow.Menus.cs']
    win_reference = win_registry.split('[] ShortcutReferenceGroups =', 1)[1].split('};', 1)[0]
    mac_categories = dict(re.findall(r'^\s*case (\w+) = "([^"]+)"', mac_reference, re.M))
    mac_order = re.findall(r'^\s*\.(\w+):', mac_reference.split('private static let entries:', 1)[1].split('private var query:', 1)[0], re.M)
    require('Mac/KeyboardShortcuts.swift', r'ForEach(Category.allCases, id: \.self)', 'Help shortcut groups must follow category order')
    if mac_order != list(mac_categories):
        raise ValueError('Mac Expand All must cover the rendered shortcut sections exactly once')
    mac_sections = [mac_categories[category] for category in mac_order]
    win_sections = re.findall(r'\("([^"]+)", new\[\]', win_reference)
    if len(set(mac_sections)) < 2 or mac_sections != win_sections:
        raise ValueError('Help shortcut section headings and order must match on both desktops')
    win_shortcuts = win_registry.split('> DesktopShortcuts = new()', 1)[1].split('};', 1)[0]
    reference_ids = re.findall(r'"([\w-]+)"', re.sub(r'\("[^"]+", new\[\]', '', win_reference))
    if sorted(reference_ids) != sorted(re.findall(r'\["([^"]+)"\] = ', win_shortcuts)):
        raise ValueError('Windows Help must list every keyboard shortcut exactly once')
    require('Mac/KeyboardShortcuts.swift', 'accessibilityHeading(.h3)', 'Help reference sections need accessible headings')
    require('Windows/Views/SettingsDialog.Information.cs', 'ScreenReaderHeading.Mark(section, AutomationHeadingLevel.Level3)', 'Help reference sections need accessible headings')
    require('Mac/SettingsView.swift', 'ShortcutReferenceView(expandedSections: $expandedShortcutSections,', 'Help shortcut sections must retain independent expansion across navigation')
    require('Mac/KeyboardShortcuts.swift', 'DisclosureGroup(isExpanded: expanded)', 'Help shortcut sections must use a native disclosure')
    require('Windows/Views/SettingsDialog.Information.cs', 'expandedShortcutSections.Contains(group.Title)', 'Help shortcut sections must retain independent expansion across navigation')
    for path in ('Mac/KeyboardShortcuts.swift', 'Windows/Views/SettingsDialog.Information.cs'):
        require(path, 'settings-shortcut-section-', 'Help shortcut sections need matching context-menu commands')
        for label in ('Expand All', 'Collapse All', 'settings-shortcut-reference-expand-all', 'settings-shortcut-reference-collapse-all'):
            require(path, label, 'Help bulk controls must have matching context-menu commands')
    for path in ('Mac/KeyboardShortcuts.swift', 'Windows/Views/SettingsDialog.Information.cs'):
        for label in ('Search Shortcuts', 'Clear Shortcut Search', 'settings-shortcut-reference-search',
                      'settings-shortcut-reference-focus-search', 'settings-shortcut-reference-clear-search', 'No shortcuts found'):
            require(path, label, 'Help shortcut search must have matching accessible controls and menu commands')
    require('Mac/KeyboardShortcuts.swift', 'Text(Self.searchHint)', 'Help shortcut search needs a visible hint')
    require('Mac/KeyboardShortcuts.swift', '.accessibilityHint(Self.searchHint)', 'Help shortcut search needs accessible field help')
    require('Windows/Views/SettingsDialog.Information.cs', 'searchRow.Children.Add(hint)', 'Help shortcut search needs a visible hint')
    require('Windows/Views/SettingsDialog.Information.cs', 'AutomationProperties.SetHelpText(search, ShortcutSearchHint)', 'Help shortcut search needs accessible field help')
    require('Mac/KeyboardShortcuts.swift', '!collapsedSearchSections.contains(category)', 'Help search must open matching sections')
    require('Windows/Views/SettingsDialog.Information.cs', 'rowCount > 0 && !collapsedShortcutSearchSections.Contains(group.Title)', 'Help search must open matching sections')
    require('Mac/KeyboardShortcuts.swift', '.disabled(!canSetAllSections(expanded: true))', 'Help must disable bulk commands when already expanded or collapsed')
    require('Mac/KeyboardShortcuts.swift', '.disabled(!canSetAllSections(expanded: false))', 'Help must disable bulk commands when already expanded or collapsed')
    require('Windows/Views/SettingsDialog.Information.cs', 'expand.Button.IsEnabled = expand.Command.IsEnabled = CanSetAllSections(true)', 'Help must disable bulk commands when already expanded or collapsed')
    require('Windows/Views/SettingsDialog.Information.cs', 'collapse.Button.IsEnabled = collapse.Command.IsEnabled = CanSetAllSections(false)', 'Help must disable bulk commands when already expanded or collapsed')
    require('Mac/SettingsView.swift', 'ShortcutSearchKeys(isCaptureFocused: shortcutSearchFocused,', 'Help shortcut capture must follow search field focus')
    require('Mac/SettingsView.swift', 'onFind: { reference.focusSearch() },', 'Settings Find must use the same scoped action as Search Shortcuts')
    require('Mac/KeyboardShortcuts.swift', 'systemImage: "magnifyingglass", action: focusSearch)', 'Settings Find must use the same scoped action as Search Shortcuts')
    require('Windows/Views/SettingsDialog.cs', 'layout.PreviewKeyDown += HandleHelpShortcutSearch;', 'Settings Find must precede search field capture')
    require('Windows/Views/SettingsDialog.cs', 'focusHelpShortcutSearch = null;', 'Find must be scoped to the Settings Help page')
    require('Windows/Views/SettingsDialog.Information.cs', 'focusHelpShortcutSearch = FocusSearch;', 'Settings Find must use the same scoped action as Search Shortcuts')
    require('Windows/Views/SettingsDialog.Information.cs', 'KeyboardAcceleratorTextOverride = "Ctrl+F"', 'Settings Find must be available through the context menu')
    require('Mac/VidiStudioApp.swift', 'AppWindowLifetime.isSettingsWindow(window) || window.identifier == StudioHelp.windowIdentifier', 'Mac close shortcuts must keep Settings and Help separate from Quit')
    require('Windows/Views/SettingsDialog.Information.cs', 'search.PreviewKeyDown +=', 'Help shortcut capture must follow search field focus')
    require('Mac/KeyboardShortcuts.swift', 'revision: searchCaptureRevision', 'Help shortcut searches must announce repeated result counts')
    require('Windows/Views/SettingsDialog.Information.cs', 'RefreshSearch(announce: true)', 'Help shortcut searches must announce repeated result counts')
    require('Windows/Views/SettingsDialog.Information.cs', 'pendingAnnouncement, "settings-shortcut-reference-results"', 'Help shortcut search counts must send a native announcement')
    require('Mac/KeyboardShortcuts.swift', 'entries.values.first?.first?.singleResultAnnouncement', 'A sole shortcut match must announce the action and key')
    require('Windows/Views/SettingsDialog.Information.cs', 'SingleShortcutAnnouncement(match.Label, match.Shortcut)', 'A sole shortcut match must announce the action and key')
    for path in ('Mac/YouTubeInspectorInformationView.swift', 'Windows/MainWindow.YouTube.cs'):
        if '"Information source"' in source[path] or 'YouTube Data API · saved in this project' in source[path]:
            raise ValueError('YouTube Information must start with the saved video details')
    require('Mac/YouTubeInspectorInformationView.swift', 'YouTubeSourceInformationRows(videoID: source.videoID, sourceURL: source.url, identifierSuffix: "-youtube-information")', 'YouTube Information must share the copyable source rows')
    require('Windows/MainWindow.YouTube.cs', 'AddVideoSourceInformation(YouTubeInspectorDetails, project, "-youtube-information");', 'YouTube Information must share the copyable source rows')
    require('Mac/SettingsView.swift', 'reference.searchActions', 'Mac Help must expose search commands in the reference menu')
    require('Mac/SettingsView.swift', 'reference.bulkActions', 'Mac Help must expose bulk commands in the reference menu')
    require('Windows/Views/SettingsDialog.Information.cs', 'command.Click += (_, _) => SetAllSections(expanded)', 'Windows Help menu must share the bulk button action')
    for path in ('Mac/ContentView.swift', 'Windows/MainWindow.Presentation.cs'):
        for label in ('Copy YouTube Video ID', 'copy-youtube-video-id', 'Copy YouTube URL', 'copy-youtube-url'):
            require(path, label, 'YouTube video information must expose matching copy actions')
    require('Mac/KeyboardShortcuts.swift', '.init(id: "jump-to-time", title: "Jump to Time…"', 'Help must retain Jump to Time')
    require('Windows/Views/SettingsDialog.Information.cs', 'menuOwner.DesktopShortcutReference', 'Help must retain the complete shared shortcut list')
    for action in ('about-ffmpeg-license', 'about-license-index', 'about-license-folder'):
        if action not in mac_about or action not in win_about:
            raise ValueError('About license actions must have matching menus: ' + action)
    commands = source['Windows/MainWindow.Menus.cs'].split('private bool CanRunDesktopCommand(string id)', 1)[1]
    require('Windows/MainWindow.Menus.cs', 'if (id is "settings" or "help" or "about") return true;', 'Help/About must stay available during editor processing')
    if commands.index('if (id is "settings" or "help" or "about") return true;') > commands.index('if (!Model.Idle) return false;'):
        raise ValueError('Help/About must stay available during editor processing')
    require('Windows/Views/SettingsDialog.Information.cs', 'TextAlignment = TextAlignment.Right', 'information values must align to the right')
    mac_language = source['Mac/LanguageResults.swift']
    win_language = source['Windows/MainWindow.LanguageResults.cs']
    if mac_language.index('Picker(editorActions.segmentEditMode ?') > mac_language.index('Button(editorActions.currentSectionCopyTitle,') or 'panel.Children.Add(language);' not in win_language or win_language.index('panel.Children.Add(language);') > win_language.index('panel.Children.Add(copyAll);'):
        raise ValueError('Inspector project language must precede all actions')
    for path in ('Mac/LanguageResults.swift', 'Windows/MainWindow.LanguageResults.cs'):
        if any(token in source[path] for token in (' Generation Language', 'Review language filter', 'Keep All Sections in Sync', '"Source Language"')):
            raise ValueError('Inspector and copy must not repeat language choices')
    if 'OutputLanguagePicker(selection:' in source['Mac/ImportAssetsView.swift'] or 'languagePicker' in source['Windows/Views/ImportAssetsDialog.cs']:
        raise ValueError('Imports must inherit the project language')
    for path, token in (('Mac/CreatedExportsView.swift', 'project.languagesForExport(path).contains(project.languageCode)'), ('Windows/MainWindow.Presentation.cs', 'project.LanguagesForExport(path).Contains(project.SelectedLanguage)')):
        require(path, token, 'Created Exports must follow project language')
        if 'Export language filter' in source[path]: raise ValueError('Created Exports must not repeat language selection')
    require('Windows/MainWindow.Accessibility.cs', 'Shared inspector language must be accessible, bounded and above every action.', 'retain native inspector geometry checks')
    for path, tokens in (
        ('Mac/ImportDecision.swift', ('addButton(withTitle: "Okay")', 'canContinue ? alert.addButton(withTitle: "Import Anyway")',
                                     'window.defaultButtonCell = okay.cell', 'button.menu = menu', 'buttons[sender.tag].performClick(nil)')),
        ('Windows/MainWindow.ImportDecision.cs', ('CloseButtonText = "Okay"', 'PrimaryButtonText = canContinue ? "Import Anyway"',
                                                 'DefaultButton = ContentDialogButton.Close', 'dialog.ContextFlyout = actions',
                                                 'Icon = new SymbolIcon(icon)', 'choice = result; dialog.Hide();'))):
        for token in tokens:
            require(path, token, 'import decisions must preserve safe defaults, scoped icon commands, and guarded continuation')
    for path in ('SettingsView.swift', 'ImportAssetsView.swift', 'ExportOptionsMenu.swift'):
        require('Mac/' + path, '.formStyle(.grouped)', 'retain native compact grouped forms')
        require('Mac/' + path, 'Section', 'retain section grouping')
    for path, titles in (
        ('GeminiAPISettingsView.swift', ('Check API Key', 'Open API Keys in Google AI Studio')),
        ('SarvamVoiceSettingsView.swift', ('Check API Key', 'Open Sarvam API Keys')),
        ('ImportAssetsView.swift', ('Distribute Evenly', 'Auto-time with '))):
        if not any(all(title in block for title in titles) for block in swift_blocks(source['Mac/' + path], 'HStack')):
            raise ValueError('Mac/' + path + ': related actions must share a horizontal row')
    for path in ('SystemVoiceCatalog.swift','PiperVoiceCatalog.swift','GeminiVoicePreview.swift','SarvamVoiceSettingsView.swift'):
        require('Mac/' + path, 'VoiceSampleSession.shared.begin(sampleOwner)', 'sample starts must claim the shared session')
        require('Mac/' + path, 'VoiceSampleSession.shared.end(sampleOwner)', 'sample cleanup must release its own session')
    require('Mac/SystemVoiceCatalog.swift', 'playingVoiceID = voice.id; isPlayingSample = true', 'Apple icons must update before speech starts')
    require('Mac/SarvamVoiceSettingsView.swift', 'if sample.preparing { ProgressView()', 'Sarvam generation needs a visible preparation spinner')
    require('Mac/GeminiVoicePreview.swift', 'if preview.loading { ProgressView()', 'Gemini generation needs a visible preparation spinner')
    for path in ('Views/PiperVoicesDialog.cs','Views/PiperDeleteVoicesDialog.cs'):
        require('Windows/' + path, 'VoiceSampleSession.Begin(sampleOwner)', 'catalog samples share the playback guard')
        require('Windows/' + path, 'VoiceSampleSession.End(sampleOwner)', 'catalog samples release the playback guard')
    require('Windows/Views/SettingsDialog.cs', 'nativePreparingRing.IsActive = sampleState == SampleState.Generating', 'native/Gemini sample preparation must be visible')
    for path in ('Mac/GeminiVoicePreview.swift', 'Windows/Views/SettingsDialog.GeminiVoices.cs'):
        for token in ('Search voices', 'Search Voice Library', 'gemini-voice-language',
                      'gemini-voice-style', 'gemini-voice-sort', 'Reset Voice Filters', 'Stop Sample'):
            require(path, token, 'Gemini voice browser controls and context actions must match')
    require('Windows/Views/SettingsDialog.GeminiVoices.cs', 'parent.Children.Add(geminiVoiceControls)', 'embed the browser in the Narration settings card')
    require('Mac/GeminiVoicePreview.swift', 'GeminiNarrationCatalog(studio: studio, sampleText: sample)', 'embed the browser in the Narration settings card')
    for path, provider, summary in (
        ('Mac/SettingsView.swift', 'GeminiVoiceBrowser(studio: studio)', 'SummaryVoiceSettingsView(settings: $studio.voiceSettings)'),
        ('Windows/Views/SettingsDialog.cs', 'panel.Children.Add(sampleSection);', 'BuildAdditionalSpeechControls(panel);'),
    ):
        for token in (provider, summary):
            require(path, token, 'Narration provider settings must precede Summary voice')
        if source[path].index(provider) >= source[path].index(summary):
            raise ValueError(path + ': Narration provider settings must precede Summary voice')
    require('Windows/Views/SettingsDialog.Sarvam.cs', 'sarvamPreparingRing.IsActive = sarvamSamplePreparing', 'Sarvam sample preparation must be visible')
    require('Windows/Views/SettingsDialog.Sarvam.cs', '!VoiceSampleSession.Busy', 'Sarvam and Summary sample actions share the session guard')
    require('Windows/Views/WindowAppearance.cs', 'CompactDialogLayout.PrepareDialog(dialog);', 'all companion forms must use shared presentation')
    require('Windows/Views/WindowAppearance.cs', 'dialog.ReadLocalValue(FrameworkElement.MaxWidthProperty)', 'distinguish explicit width caps from narrow native style defaults')
    require('Windows/Views/WindowAppearance.cs', 'LocalSize(dialog.Resources,"ContentDialogMaxWidth")', 'distinguish local width resources from global theme defaults')
    for token, reason in (
        ('SettingsDialog.AddSettingsRow', 'reuse the responsive aligned row'),
        ('HeaderTemplate', 'preserve native header metadata while rendering inline labels'),
        ('AutomationProperties.SetName(field,name)', 'retain existing accessible names'),
        ('GroupActions(stack)', 'retain adjacent related actions'),
        ('GroupFields(stack)', 'retain compact field groups'),
        ('new CompactActionsPanel()', 'use measured, responsive action placement')):
        require('Windows/Views/CompactDialogLayout.cs', token, reason)
    require('Windows/Views/SettingsDialog.Compact.cs', 'ThemeResource CardBackgroundFillColorDefaultBrush', 'cards must follow light/dark/high contrast themes')
    require('Windows/Views/SettingsDialog.Compact.cs', 'new AccessibilityGroup', 'retain named UI Automation groups')
    for path, token in (
        ('SettingsDialog.ElevenLabs.cs', 'FullWidthVoiceSearch(field);parent.Children.Add(field);'),
        ('SettingsDialog.SarvamBrowser.cs', 'FullWidthVoiceSearch(searchBox);'),
        ('SettingsDialog.Sarvam.cs', 'FullWidthVoiceSearch(search);'),
        ('PiperVoicesDialog.cs', 'SettingsDialog.FullWidthVoiceSearch(search);'),
        ('PiperDeleteVoicesDialog.cs', 'SettingsDialog.FullWidthVoiceSearch(search);'),
        ('CompactDialogLayout.cs', 'field.Tag as string != "voice-search-full-width"'),
        ('SettingsDialog.Layout.cs', 'field.ActualWidth < host.ActualWidth - 2')):
        require('Windows/Views/' + path, token, 'voice search must remain full width')
    require('Windows/Views/SettingsDialog.cs', 'previousVoiceGroup.Children.Remove(piperControls)', 'hidden voice groups must release retained controls before rebuilding')
    require('Windows/Views/SettingsDialog.Sarvam.cs', 'Summary tuning must follow its heading and precede voice browsing.', 'Summary heading and tuning order need native coverage')
    settings = source['Mac/SettingsView.swift']
    empty_projects = next((section for section in swift_blocks(settings, 'Section')
                           if '"settings-no-open-projects-card"' in section), '')
    if not all(marker in empty_projects for marker in (
        'Image(systemName: "rectangle.stack")', 'Text("No Open Projects")', '.multilineTextAlignment(.center)',
        '.frame(maxWidth: .infinity, alignment: .center)', '.accessibilityHidden(true)'
    )):
        raise ValueError('The Mac No Open Projects content must center in the full grouped card')
    for path, markers in (
        ('Mac/SettingsView.swift', ('settingsSectionLabel(item)', 'settingsSectionLabel(section)',
                                   'Image(systemName: sectionIcons[item]')),
        ('Windows/Views/SettingsDialog.cs', ('Glyph = glyphs[i]', 'headingIcon.Glyph = glyphs[section]',
                                            'headingRow.Children.Add(headingIcon)')),
    ):
        for marker in markers:
            require(path, marker, 'Settings headings must reuse the sidebar icons')
    for path, markers in (
        ('Mac/SettingsView.swift', ('Menu("Open Project…", systemImage: "folder")', '.contextMenu { listedProjectOptions }',
                                   'studio.listedProjects', 'Button(project.name, systemImage:', 'studio.prepareProjectForEditor(project, fromGallery: true)')),
        ('Windows/Views/SettingsDialog.Projects.cs', ('Flyout = BuildOpenProjectMenu(), ContextFlyout = BuildOpenProjectMenu()',
            'model.ListedProjectsForOpening()', 'new MenuFlyoutItem { Text = project.Name', '.OpenGalleryProjectAsync(project, confirmationOwner: this)')),
    ):
        for marker in markers:
            require(path, marker, 'Empty Projects must open a listed project through the shared library route')
    for path, markers in (
        ('Mac/SettingsView.swift', ('Text(project.name).accessibilityLabel(project.accessibleProjectName)',
                                   '.accessibilityLabel(project.accessibleProjectName)')),
        ('Mac/ProjectBrowserPage.swift', ('.accessibilityLabel(project.accessibleProjectName)',)),
        ('Mac/ProjectGridView.swift', (r'\(project.accessibleProjectName), duration',)),
        ('Windows/Views/SettingsDialog.Projects.cs', ('new ComboBoxItem { Content = choice.Name, Tag = choice }',
                'AutomationProperties.SetName(option, choice.AccessibleProjectName)',
                'AutomationProperties.SetName(item, project.AccessibleProjectName)')),
        ('Windows/Models/StudioProject.cs', ('$"{AccessibleProjectName}, {ProjectSubtitleAnnouncement}',)),
        ('Windows/MainWindow.xaml.cs', ('project ? project.ProjectAnnouncement : ""',)),
    ):
        for marker in markers:
            require(path, marker, 'Project choices and gallery entries must announce their source')
    for marker in ('CheckCentered(content)', 'CheckCentered(element)', 'card.ActualWidth / 2'):
        require('Windows/Views/SettingsDialog.Projects.cs', marker,
                'The Windows No Open Projects card needs native center alignment checks')
    require('Windows/Views/SettingsDialog.Layout.cs', 'SetLabeledBy(control, title)', 'retain explicit field labels')
    require('Windows/Views/SettingsDialog.Layout.cs', 'args.NewSize.Width < stackBelow', 'reflow according to available width')
    for token in ('MeasureOverride', 'ArrangeOverride', 'Fits(finalSize.Width)'):
        require('Windows/Views/SettingsDialog.SpeechLayout.cs', token, 'measure and arrange actions at their actual width')
    for token, reason in (
        ('TransformToVisual(row)', 'assert actual rendered field positions'),
        ('ActualTheme==ElementTheme.Dark', 'check dark theme card fills'),
        ('CompactActionsPanel', 'check related button geometry'),
        ('picker.SelectedIndex!=1 || events!=0', 'verify presentation preserves values/events'),
        ('project.json', 'verify cancellation preserves project data')):
        require('Windows/MainWindow.DialogLayoutSmoke.cs', token, reason)

if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--workspace', type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument('--allow-missing', action='store_true')
    args = parser.parse_args()
    if not all((args.workspace / folder).is_dir() for folder in ('VidiStudio Mac', 'Vidi-Studio-Windows')) and args.allow_missing:
        print('SKIP: paired desktop UI source check needs both checkouts; native UI parity remains unverified.')
    else:
        validate(sources(args.workspace))
        print('PASS: desktop Help/About groups, shortcuts and menus; Mac grouped forms/adjacent actions and Windows shared responsive, accessible, theme-aware forms; native geometry guards retained.')
