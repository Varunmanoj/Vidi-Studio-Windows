"""Check shared tab/source visibility and menu/accelerator wiring."""
import re

SECTIONS = ['transcript', 'summary', 'descriptions', 'ad-transcript', 'ad-overview']


def _policy(source, swift):
    start = source.index('func isCommandVisible(' if swift else 'private bool EditorCommandVisible(')
    end = source.index('\n    }', start)
    body = source[start:end]
    if swift:
        rows = re.findall(r'case\s+(.+?):\s*return\s+(.+?)(?=\n\s*case|\n\s*default)', body, re.S)
    else:
        rows = re.findall(r'((?:"[^"]+"\s*(?:or\s*)?)+)\s*=>\s*([^,]+)', body)
    result = {}
    for keys, expression in rows:
        if swift:
            allowed = {SECTIONS.index(name) for name in re.findall(r'"([^"]+)"', expression) if name in SECTIONS}
        else:
            allowed = {int(number) for number in re.findall(r'\b[0-4]\b', expression)}
        source_only = 'youtubeProject' in expression or 'IsYouTube' in expression
        if not allowed and 'false' not in expression: allowed = set(range(5))
        for key in re.findall(r'"([^"]+)"', keys): result[key] = (allowed, source_only)
    return result


def check_contextual_menus(mac, windows):
    retired_commands = ('youtube-browser', 'youtube-accounts', 'youtube-captions',
                        'youtube-open-editor', 'youtube-refresh-list', 'youtube-list', 'youtube-table',
                        'youtube-load-videos', 'youtube-load-playlists')
    for platform, source in [('Mac', mac), ('Windows', windows)]:
        for command in retired_commands:
            if f'"{command}"' in source:
                raise ValueError(f'{platform} exposes retired YouTube command: {command}')

    mac_filters = ('libraryLanguageMenu()', 'libraryAIProviderMenu()',
                   'Menu("Sort Projects"')
    win_filters = ('LibraryLanguageMenu(),', 'LibraryAIProviderMenu(),', 'Submenu("Sort Projects"')
    for platform, source, filters in [('Mac', mac, mac_filters), ('Windows', windows, win_filters)]:
        positions = [source.find(token, source.find('Menu("Filter Projects by Source"')
                    if platform == 'Mac' else source.find('Submenu("Filter Projects by Source"')) for token in filters]
        if positions[0] < 0 or not positions[0] < positions[1] < positions[2]:
            raise ValueError(platform + ': AI provider submenu must follow the gallery language submenu')
    for token in ('if (desktopEditorVisible) return;', 'item.IsChecked = item.Tag as string == Model.AIProviderFilter;',
                  'ApplyGalleryFilters("all", "all", "all");',
                  'Command("projects-filter-dialog", libraryOnly: true)',
                  'case "projects-filter-dialog": await ShowProjectFiltersAsync();'):
        if token not in windows: raise ValueError('Windows AI provider filter guard missing: ' + token)
    if 'allProjects.run("projects-filter-dialog")' not in mac:
        raise ValueError('The Mac View menu must open the project filter dialog')

    for token in ['allProjects.projectSort.wrappedValue == .lastOpened',
                  'allProjects.projectSort.wrappedValue == .name',
                  'allProjects.projectSort.wrappedValue == .duration',
                  'allProjects.projectSort.wrappedValue == .type',
                  'StudioHelp.openWebsite()', '.accessibilityIdentifier("website")']:
        if token not in mac: raise ValueError('Mac project sort/website contract missing: ' + token)
    for token in ['if (id.StartsWith("projects-sort-", StringComparison.Ordinal)) return !desktopEditorVisible;',
                  'if (name is "Filter Projects by Source" or "Sort Projects") group.IsEnabled = !desktopEditorVisible;',
                  'Model.ProjectSort == "opened"', 'Model.ProjectSort == "name"',
                  'Model.ProjectSort == "duration"', 'Model.ProjectSort == "type"',
                  'if (id == "website") return true;',
                  'case "website": await Launcher.LaunchUriAsync(new Uri("https://vidistudio.varunmanojkumar.in/")); break;']:
        if token not in windows: raise ValueError('Windows project sort/website contract missing: ' + token)
    if _policy(mac, True) != _policy(windows, False):
        raise ValueError('Desktop tab/source visibility policies differ')
    mac_guards = [
        'guard available, handler != nil, isCommandVisible(action) else',
        'guard canRun(action) else',
        'guard isCommandVisibleInMode(action) else',
        'if action == "copy-to" { copyHandler?(false); return }',
        'if editor?.canRun("dismiss-file-warning") == true {',
        'if action == "dismiss-file-warning" { return dismissFileWarning != nil }',
        'func copyCurrentSection()',
        'copyHandler?(true)',
        'if editor?.segmentEditMode == true {',
        'return segmentEditMode',
        'if activeSection == "summary", summaryEditing {',
        'ForEach(shortcuts.filter { editor?.isCommandVisible($0.id) == true })',
        'if editor?.isCommandVisible(id) == true, let shortcut',
        'if editor?.summaryActive == true && editor?.summaryEditing != true {',
        'if editor?.canFilterSegments == true {',
        'if editor?.youtubeProject == true {',
        'if youtubeMenusVisible && browser?.canRun("youtube-open-browser") == true {',
        'ForEach(allProjects.languageOptions)',
        'allProjects != nil || editor?.youtubeProject == true',
        'if action.hasPrefix("summary-") { return activeSection == "summary" }',
    ]
    for action in ('copy-to', 'segment-edit-mode', 'add', 'synthesize-tts', 'generate-ad-cues',
                   'import-transcript', 'import-summary', 'import-descriptions', 'import-original-audio', 'import-ad-audio'):
        mac_guards.append('if editor?.isCommandVisible("' + action + '") == true {')
    for action in ('transcribe', 'generate-summary'):
        mac_guards.append('if allProjects != nil || editor?.isCommandVisible("' + action + '") == true {')
    win_guards = [
        'desktopEditorVisible && !EditorCommandVisible(id)',
        'Concat(Model.ProjectFilterLanguages)',
        'if (!EditorCommandVisibleInMode(id)) return false;',
        'if (Section.SelectedIndex == 1 && summaryEditMode)',
        '&& EditorCommandVisible(id)',
        'if (id == "youtube-open-browser") return ProjectManagementTarget() is { } youtubeProject',
        'if (id == "dismiss-file-warning") return desktopEditorVisible && ProjectIntegrityBar.IsOpen;',
        'case "dismiss-file-warning": DismissFileWarning(); break;',
        'if (!CanRunDesktopCommand(id)) return;',
        'private async Task RunDesktopCommandAsync(string id, bool copyCurrentSectionOnly = false)',
        'await ShowCopyToAsync(initialKinds: CopyDefaultKinds(copyCurrentSectionOnly)',
        '() => CanRunDesktopCommand(id)',
        'if (id.StartsWith("summary-", StringComparison.Ordinal)) return Section.SelectedIndex == 1;',
        'if (name == "Segments") group.Visibility = timedSection',
        'if (name == "Summary Reading") {\n                group.Visibility = desktopEditorVisible && Section.SelectedIndex == 1 && !summaryEditMode',
        'if (name == "YouTube") group.Visibility = desktopEditorVisible && Model.Project?.IsYouTube == true',
        'if (name is "Narration" or "Narration Audio") group.Visibility = desktopEditorVisible && EditorCommandVisible("synthesize-tts")',
        'if (name == "AD Segment Generation") group.Visibility = desktopEditorVisible && EditorCommandVisible("generate-ad-cues")',
    ]
    for platform, source, guards in [('Mac', mac, mac_guards), ('Windows', windows, win_guards)]:
        for guard in guards:
            if guard not in source: raise ValueError(platform + ' contextual menu guard missing: ' + guard)


def check_row_more_actions(mac_content, windows_commands, mac_language, windows_language):
    more_menus = re.findall(r'SegmentActionsMenu\(actions: \[(.*?)\n\s*\]\)', mac_content, re.S)
    if len(more_menus) != 2 or any('Copy' in menu for menu in more_menus):
        raise ValueError('Mac row More Actions must omit copying for transcript and description rows')
    context = mac_content.split('.accessibilityValue(validationHighlightID == row.id ? "Timing validation issue" : "")', 1)[1]
    context = context.split('.contextMenu {', 1)[1].split('}.listStyle(.inset)', 1)[0]
    helper = mac_content.split('@ViewBuilder private func segmentRowContextMenu(', 1)[1].split('private func runSegmentRowAction(', 1)[0]
    if 'Copy' in context or 'Copy' in helper:
        raise ValueError('Mac individual row context menu must omit copying')
    row_branch = windows_commands.split('\n        if (segment != null)\n        {', 1)[1].split('\n        else\n        {', 1)[0]
    if 'Copy' in row_branch or 'ShowCopyToAsync' in row_branch:
        raise ValueError('Windows individual row context and More Actions must omit copying')
    for source, markers in (
        (helper, ('Menu("Delete", systemImage: "trash")', 'segmentDeleteAction("segment-one-delete", icon: "trash", row: row)',
                  'segmentDeleteAction("segment-one-delete-audio", icon: "speaker.slash", row: row)')),
        (row_branch, ('if (!moreActionsOnly && segment.IsDescription && id == "segment-one-delete")',
                      'var deletion = new MenuFlyoutSubItem', 'deletion.Items.Add(CreateRowItem("segment-one-delete"))',
                      'deletion.Items.Add(CreateRowItem("segment-one-delete-audio"))')),
    ):
        if not all(marker in source for marker in markers):
            raise ValueError('Description context menus must group both delete commands under Delete')
    if 'Button(editorActions.currentSectionCopyTitle,' not in mac_language or 'Content = CurrentSectionCopyTitle' not in windows_language:
        raise ValueError('Inspector must retain the current-section Copy and Translate action')
    if 'editorActions.copyCurrentSection()' not in mac_language or 'copyAll.Click += async (_, _) => await RunDesktopCommandAsync("copy-to", copyCurrentSectionOnly: true)' not in windows_language:
        raise ValueError('Inspector must use the guarded current-section copy command')
    if mac_language.count('Button(editorActions.currentSectionCopyTitle,') != 1 or windows_language.count('Content = CurrentSectionCopyTitle') != 1:
        raise ValueError('Inspector must offer exactly one Copy and Translate action')
    if '_selectedOnly = State(initialValue: false)' not in mac_language or 'Content = "Selected Segments Only", IsChecked = false' not in windows_language:
        raise ValueError('Copy dialog must initially allow all preselected content types')
    if 'Text("Copy and Translate")' not in mac_language or 'Title = "Copy and Translate"' not in windows_language:
        raise ValueError('Copy and Translate dialog titles must match')


def check_single_segment_commands(mac, windows, content, commands):
    for source, tokens in [
        (mac, ['segmentEditMode, selectedSegmentCount == 1, let kind = selectedSegmentKind',
               'return canRunRowCommand(action, kind: kind, hasAudio: selectedSegmentHasAudio, audioReady: selectedSegmentAudioReady, isPreviewing: selectedSegmentPreviewing)',
               'segmentEditMode && rowCommandVisible(action, kind: selectedSegmentKind)']),
        (windows, ['return editMode && SingleSelectedSegment() is { } segment && CanRunRowCommand(id, segment);',
                   'Segments.SelectedItems.Count == 1', 'Segments.Items.Contains(segment) && SegmentBelongsToCurrentTab(segment)',
                   'return CanRunSingleSegmentCommand(id);', 'return editMode && RowCommandVisible(id, SingleSelectedSegment()?.IsDescription) &&']),
        (content, ['.contextMenu { segmentRowContextMenu(row) }',
                   'guard canRunSegmentRowAction(action, row: row) else { return }',
                   'guard shortcutActions.canRun(action), selectedSegmentIDs.count == 1, selectedRows.count == 1,']),
        (commands, ['if (!CanRunRowCommand(id, segment)) return;', 'await RunSegmentRowCommandAsync(id, segment)',
                    'RowCommandVisible(id, segment.IsDescription)', 'IsEnabled = CanRunRowCommand(id, segment)'])
    ]:
        for token in tokens:
            if token not in source: raise ValueError('Single-segment command guard missing: ' + token)
    if 'case "segment-one-import-audio": return "Import Segment Audio…"' not in mac or '"segment-one-import-audio" => "Import Segment Audio…"' not in windows:
        raise ValueError('Import Segment Audio must use the same name in both desktops')
    mac_edit = mac.split('CommandGroup(replacing: .pasteboard)', 1)[1].split('CommandGroup(replacing: .textEditing)', 1)[0]
    win_edit = windows.split('Menu("Edit",', 1)[1].split('Menu("View",', 1)[0]
    for action in ['edit', 'play', 'skip', 'synthesize', 'rewrite', 'import-audio', 'delete-audio', 'reanalyze']:
        command = 'segment-one-' + action
        if 'editor?.run("' + command + '")' not in mac_edit or 'Command("' + command + '")' not in win_edit:
            raise ValueError('Edit must mirror individual row actions: ' + command)
    if 'editor?.run("segment-delete-selected")' not in mac_edit or 'Command("segment-delete-selected")' not in win_edit:
        raise ValueError('Edit must retain deletion for any nonempty selection')

    mac_playback = mac.split('CommandMenu("Playback")', 1)[1].split('CommandMenu("Project")', 1)[0]
    win_playback = windows.split('Menu("Playback",', 1)[1].split('Menu("Project",', 1)[0]
    for command in ['segment-one-preview', 'segment-one-preview-stop']:
        if command in mac_edit or command in win_edit:
            raise ValueError('Narration playback belongs in Playback rather than Edit')
        if 'editor?.run("' + command + '")' not in mac_playback or 'Command("' + command + '")' not in win_playback:
            raise ValueError('Playback must expose guarded narration transport: ' + command)

    if 'Menu("Segment Narration"' not in mac_playback or 'Submenu("Segment Narration"' not in win_playback:
        raise ValueError('Segment narration transport must be grouped separately from video controls')
    if 'action != "segment-one-preview-stop" || selectedSegmentPreviewing' not in mac or 'id != "segment-one-preview-stop" || SingleSelectedSegment()' not in windows:
        raise ValueError('Stop narration must be hidden without an active preview for the selected row')
    if 'if action == "stop" { return videoPlaybackStarted }' not in mac or 'if (id == "stop") return videoPlaybackStarted;' not in windows:
        raise ValueError('Stop Video must be hidden before playback and after stopping')


def check_jump_to_time(mac, windows, context, playback, dialog, win_dialog):
    required = [
        ('jump-to-time', mac), ('Jump to Time…', mac),
        ('["play", "stop", "back", "forward", "jump-to-time", "fullscreen"', mac),
        ('playerUnavailable || (drivesYouTubePlayer', mac),
        ('case "jump-to-time": return canJumpToTime', mac),
        ('Command("jump-to-time")', windows), ('case "jump-to-time": await ShowJumpToTimeAsync()', windows),
        ('"play" or "stop" or "back" or "forward" or "jump-to-time" or "fullscreen"', windows),
        ('!VideoTransportAvailable || (p.UsesYouTubePlayer', windows),
        ('case "jump-to-time": return double.IsFinite(p.Duration) && p.Duration > 0', windows),
        ('playback.goTo(seconds)', context), ('!showingJumpToTime', context),
        ('if playbackActive { play(from: seconds) }', playback),
        ('player?.pauseVideo()', playback),
        ('JumpTime.parse(time, duration: duration)', dialog), ('.disabled(target == nil)', dialog),
        ('Button("Jump", action: submit)', dialog), ('Button("Cancel")', dialog), ('.contextMenu', dialog),
        ('var wasPlaying = IsVideoPlaying()', win_dialog), ('await SeekAsync(target)', win_dialog),
        ('wasPlaying ? "window.vidiPlay?.()" : "window.vidiPause?.()"', win_dialog),
        ('JumpTime.Parse(input.Text, project.Duration)', win_dialog),
        ('dialog.PrimaryButtonClick', win_dialog), ('content.ContextFlyout = menu', win_dialog),
    ]
    for token, source in required:
        if token not in source:
            raise ValueError('Jump to Time transport/dialog contract missing: ' + token)


def check_project_video_file_menus(mac, windows):
    mac_row = mac.split('enum ProjectVideoFile {', 1)[-1].split('struct YouTubeSourceInformationRows:', 1)[0]
    win_row = windows.split('private void AddProjectVideoFileRow(', 1)[-1].split('private async void UpdateInspector(', 1)[0]
    for token in ('.contextMenu {', 'Button(file.informationTitle, systemImage: "eye")',
                  'Button("Open File", systemImage: "arrow.up.forward.app") { editorActions.run(file.openCommand) }',
                  'Button("Open Folder", systemImage: "folder") { editorActions.run(file.revealCommand) }',
                  'opensBackIntoStudio(workspace.urlForApplication(toOpen: url))',
                  'workspace.activateFileViewerSelecting([url])'):
        if token not in mac_row:
            raise ValueError('Mac project video file action mismatch: ' + token)
    for token in ('row.ContextFlyout = menu;', 'AddMenuAction(informationTitle, informationId, ShowInformation);',
                  'AddMenuAction("Open File", isCopy ? "open-ai-copy-file" : "open-original-video-file"',
                  'AddMenuAction("Open Folder", isCopy ? "reveal-ai-copy-file" : "reveal-original-video-file"',
                  'Launcher.LaunchFileAsync(file)', 'Launcher.LaunchFolderPathAsync('):
        if token not in win_row:
            raise ValueError('Windows project video file action mismatch: ' + token)


def check_export_completion_sound(mac, windows):
    """All six sound rows share preview/menu dispatch and persistent toggle state."""
    choices = [
        ('Sound when narration is off', 'soundWhenNarrationOff', 'Boink3', 'narration-off-sound'),
        ('Sound when synthesized audio is unavailable', 'soundWhenNarrationMissing', 'ascend', 'narration-missing-sound'),
        ('Play sound after export', 'soundAfterExport', 'descend', 'export-completion-sound'),
        ('Play sound after generation', 'soundAfterGeneration', 'descend', 'generation-completion-sound'),
        ('Play sound after creating a smaller AI copy', 'soundAfterAICopy', 'descend', 'ai-copy-completion-sound'),
        ('Sound when timing validation fails', 'soundWhenTimingInvalid', 'Buzzer1', 'timing-validation-sound'),
    ]
    for template, source in [('SettingsSoundRow(title: "{label}"', mac),
                             ('AddSoundPreference(narrationGroup, "{label}"', windows)]:
        markers = [template.format(label=label) for label, *_ in choices]
        offsets = [source.find(marker) for marker in markers]
        if -1 in offsets or offsets != sorted(offsets):
            raise ValueError('Missing or misordered sound preferences: ' + ', '.join(markers))
    for label, key, resource, identifier in choices:
        for token in (f'SettingsSoundRow(title: "{label}", resource: "{resource}"',
                      f'menuIdentifier: "{identifier}-menu"', f'enabled: $studio.settings.{key}, preview: soundPreview'):
            if token not in mac: raise ValueError('Mac sound preference mapping missing: ' + token)
        token = f'AddSoundPreference(narrationGroup, "{label}", "{key}", "{resource}", "{identifier}", "{identifier}-menu")'
        if token not in windows: raise ValueError('Windows sound preference mapping missing: ' + token)
    for token in ( 'Toggle(isOn: $enabled) { Label(title, systemImage: "speaker.wave.2") }.accessibilityIdentifier(menuIdentifier)',
                  'Button(previewTitle, systemImage: preview.isPlaying(identifier) ? "pause.fill" : "play.fill") { preview.toggle(identifier, resource: resource) }',
                  'Button { preview.toggle(identifier, resource: resource) } label:',
                  'preview.isPlaying(identifier) ? "Pause" : "Play"',
                  '.accessibilityIdentifier(identifier + "-preview-menu")',
                  '.onChange(of: section) { _, _ in soundPreview.stop() }'):
        if token not in mac: raise ValueError('Mac preview/menu state contract missing: ' + token)
    for token in ('SettingsStore.GetBool(draft[key], true)',
                  'choice.IsChecked = toggle.IsOn',
                  'choice.Click += (_, _) => toggle.IsOn = choice.IsChecked;',
                  'toggle.Toggled += (_, _) => draft[key] = toggle.IsOn;',
                  'toggle.ContextFlyout = menu;',
                  'preview.Click += (_, _) => ToggleSoundPreview(id, resource);',
                  'previewItem.Click += (_, _) => ToggleSoundPreview(id, resource);',
                  'soundPreview.IsPlaying(id) ? "Pause" : "Play"',
                  'soundPreview.Dispose();'):
        if token not in windows: raise ValueError('Windows preview/menu state contract missing: ' + token)

    if 'restore-highlight-defaults-menu' not in mac or 'restore-highlight-defaults-menu' not in windows:
        raise ValueError('Missing matching highlight restore menu')
    if ('Button("Restore Defaults", systemImage: "arrow.counterclockwise", action: action)' not in mac or
            'SpeechAction(controls, "Restore Defaults", "restore-speech-defaults", RestoreSpeechDefaults)' not in windows):
        raise ValueError('Narration requires the matching Restore Defaults action and menu')


def check_summary_highlight_appearance(mac, model, readback, windows, voices):
    appearance = mac[mac.index('private var appearanceSections:'):mac.index('private func summaryColorBinding(')]
    narration = mac[mac.index('if section == "Narration"'):mac.index('if section == "Developer prompts"')]
    if 'summaryHighlightSection' not in appearance or 'Summary readback' in narration:
        raise ValueError('Mac summary highlighting must live only in Appearance')
    if 'summaryControls' in voices or 'summaryOnly' in windows:
        raise ValueError('Windows summary highlighting must live only in Appearance')
    for label, key, identifier in [('Highlight the spoken sentence','summarySentenceHighlightEnabled','summary-sentence-highlight'),('Highlight the spoken word','summaryWordHighlightEnabled','summary-word-highlight')]:
        if mac.count(f'Toggle("{label}", isOn: $studio.settings.{key})') != 2:
            raise ValueError('Missing shared Mac highlight switch/menu state: ' + key)
        if f'{identifier}-menu' not in mac or identifier not in windows:
            raise ValueError('Missing highlight menu ID: ' + identifier)
        if f'var {key} = true' not in model: raise ValueError('Highlight default must preserve enabled behavior')
        if key not in readback: raise ValueError('Highlight switch is not wired into native rendering')
    for token in ('menu.Opening += (_, _) => choice.IsChecked = toggle.IsOn;', 'choice.Click += (_, _) => toggle.IsOn = choice.IsChecked;', 'toggle.ContextFlyout = menu;'):
        if token not in windows: raise ValueError('Windows highlight state/menu route missing: ' + token)
    if 'if highlightSentence {' not in readback or 'if highlightWord, let wordRange' not in readback:
        raise ValueError('Summary highlighting must be independent')


def check_search_highlight_settings(mac, windows):
    for label in ('Highlight search matches', 'Search highlight color', 'Search Highlight Color…'):
        if label not in mac or label not in windows: raise ValueError('Search highlight setting/menu label differs: ' + label)
    for identifier in ('search-highlight-menu', 'search-highlight-color-menu'):
        if identifier not in mac or identifier not in windows: raise ValueError('Missing search highlight menu: ' + identifier)
    if mac.count('Toggle("Highlight search matches", isOn: $studio.settings.searchHighlightEnabled)') != 2:
        raise ValueError('Mac search highlight toggle/menu must share state')
    if 'well.activate(true)' not in mac or 'searchHighlightColorRequest += 1' not in mac:
        raise ValueError('Mac search color menu must activate its native color well')
    for token in ('searchHighlightChoice.IsChecked = searchHighlight.IsOn', 'searchHighlight.IsOn = searchHighlightChoice.IsChecked', 'searchColor.Flyout.ShowAt(searchColor)'):
        if token not in windows: raise ValueError('Windows search highlight menu dispatch missing: ' + token)


def check_all_highlight_defaults(mac, model, windows):
    for source, marker in ((mac, 'private var appearanceSections:'), (windows, 'private void BuildAppearance(')):
        body = source[source.index(marker):]
        if body.index('Search highlight color') >= body.index('Button("Restore Highlight Defaults"' if source == mac else 'var restoreHighlights = new Button'):
            raise ValueError('Restore Highlight Defaults must be below search highlighting')
        if 'restore-highlight-defaults-menu' not in source: raise ValueError('Missing shared all-highlight restore menu')
    if mac.count('studio.settings.restoreHighlightDefaults()') != 2: raise ValueError('Mac restore control/menu must share the all-highlight action')
    action = model[model.index('mutating func restoreHighlightDefaults()'):model.index('mutating func restoreCaptionAppearanceDefaults()')]
    for token in ('summarySentenceHighlightEnabled = true', 'summaryWordHighlightEnabled = true', 'searchHighlightEnabled = true', 'searchHighlightColor = ProjectSearchHighlight.defaultColor'):
        if token not in action: raise ValueError('Mac restore omits a highlight preference: ' + token)
    action = windows[windows.index('void RestoreHighlights()'):windows.index('restoreHighlights.Click')]
    for key in ('summarySentenceHighlightColor', 'summaryWordHighlightColor', 'summarySentenceHighlight', 'summaryWordHighlight', 'searchHighlightEnabled', 'searchHighlightColor'):
        if 'draft["' + key + '"] =' not in action: raise ValueError('Windows restore omits ' + key)


def check_sarvam_settings(mac, windows):
    controls = ['sarvam-search-clear-icon','sarvam-style-filter','sarvam-voice-search','sarvam-voice-sort','sarvam-search-focus','sarvam-search-clear','sarvam-filters-reset','sarvam-key-check','sarvam-key-delete-icon','summary-controls-reset','sarvam-controls-reset','sarvam-models-refresh','sarvam-model','sarvam-language','sarvam-voice','sarvam-pace','sarvam-temperature',
                'sarvam-pitch','sarvam-loudness','sarvam-preprocessing','sarvam-sample-rate','sarvam-codec',
                'sarvam-key-edit','sarvam-key-delete','sarvam-key-dashboard','sarvam-sample-play','sarvam-sample-stop',
                'summary-engine','summary-voice','summary-rate','summary-pitch','summary-volume','summary-manage-voices']
    for platform, source in [('Mac',mac),('Windows',windows)]:
        for identifier in controls:
            if '"' + identifier + '"' not in source: raise ValueError(platform + ' speech settings menu missing: ' + identifier)
        for label in ['Speaking speed','Expressiveness','Normalize text','Restore Default','Play Sample','Stop Sample']:
            if label not in source: raise ValueError(platform + ' speech setting label missing: ' + label)
    for token in ['.contextMenu', 'value = option.0', 'id + "-increase"', 'id + "-decrease"', 'id + "-reset"', '.disabled(!canPlaySample)', '!apiKey.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty', '.disabled(sampleVoice == nil || sample.active || sample.preparing || VoiceSampleSession.shared.busy || !studio.settings.hasSarvamApiKey)']:
        if token not in mac: raise ValueError('Mac guarded speech menu missing: ' + token)
    for token in ['picker.ContextFlyout = menu', 'picker.SelectedItem =', 'slider.ContextFlyout = menu', 'button.IsEnabled', 'sampleVoice != null', 'CanPlaySarvamSample', 'UpdateSarvamSampleControls()', 'button.IsEnabled = current || CanPlaySarvamSample', 'SetVoiceSampleMenu(playSample']:
        if token not in windows: raise ValueError('Windows guarded speech menu missing: ' + token)


def check_elevenlabs_settings(mac, windows):
    identifiers = ['elevenlabs-api-key','elevenlabs-key-status','elevenlabs-key-delete-icon','elevenlabs-key-delete','elevenlabs-key-edit','elevenlabs-key-check','elevenlabs-key-dashboard','elevenlabs-model-sort','elevenlabs-model','elevenlabs-language','elevenlabs-source','elevenlabs-voice-search','elevenlabs-voice-sort','elevenlabs-category','elevenlabs-gender','elevenlabs-age','elevenlabs-refresh','elevenlabs-more','elevenlabs-filters-reset','elevenlabs-format','elevenlabs-controls-reset']
    for identifier in identifiers:
        if identifier not in mac or identifier not in windows: raise ValueError('Missing ElevenLabs paired control/menu: ' + identifier)
    for source, token in [(mac, '.contextMenu'),(windows,'ContextFlyout = menu')]:
        if token.replace(' ','') not in source.replace(' ',''): raise ValueError('ElevenLabs controls need context menus')
    for title in ['Account Plan','Usage this period','Remaining allowance','Add & Select','Play Demo','Stop Demo','Play Sample','Stop Sample','Sample unavailable']:
        if title not in mac or title not in windows: raise ValueError('Missing ElevenLabs shared workflow: ' + title)

def check_gemini_controls(settings, inspector, win_settings, win_inspector):
    """Advanced settings and per-project file actions share a guarded menu path."""
    for code, tokens in (
        (settings, ('"Use latest available models"', 'guard canSelectLatest else', '.contextMenu { latestModelsAction }',
                    'choiceMenu($studio.settings.videoProcessing', '"gemini-video-processing"', '"gemini-api-version"')),
        (win_settings, ('"Use latest available models"', 'latest.ContextFlyout = latestMenu;',
                        'if (latest.IsEnabled) SelectLatestModels();', 'processing.ContextFlyout = processingMenu;',
                        'processing.IsEnabled && CanSelectProvider("gemini-developer")', 'item.IsChecked = Equals(processing.SelectedItem, option)')),
        (inspector, ('fileAction("Prepare Video for Analysis"', 'fileAction("Refresh Status"', '.contextMenu { readFrame }',
                     'studio.execute(command, project: project)')),
        (win_inspector, ('LinkAction(PrepareAnalysisButton, Symbol.Upload, Command_Click)',
                         'LinkAction(RefreshAnalysisButton, Symbol.Refresh, Command_Click)',
                         'LinkAction(OcrFrameButton, Symbol.Scan, Ocr_Click)', 'button.IsEnabled && button.Visibility == Visibility.Visible',
                         'button.ContextFlyout = menu;')),
    ):
        for token in tokens:
            if token not in code:
                raise ValueError('Gemini controls require matching guarded menus: ' + token)
    if inspector.count('.contextMenu { action }') < 2:
        raise ValueError('Gemini controls require both file menus')


def check_provider_settings(mac, mac_settings, windows, windows_settings):
    """Both desktops must offer the same choices through guarded keyboard menus."""
    ids = ('local-ai-provider', 'local-provider-', 'openai-quality', 'openai-model-',
           'openai-reasoning', 'openai-detail', 'openai-speech-model', 'openai-voice')
    for name in ids + ('narration-source',):
        owner = mac_settings if name == 'narration-source' else mac
        if not re.search(
                r'ProviderChoice\(title: [^,]+, id: "' + name + '"', owner):
            raise ValueError("Mac provider choice missing its menu: " + name)
        if not re.search(r'ProviderChoice\([^,]+, [^,]+, "' + name + '"', windows):
            raise ValueError("Windows provider choice missing its menu: " + name)
    for name in ('openai-speech-rate', 'openai-speech-pitch', 'openai-speech-volume'):
        if not re.search(r'tuningSlider\("[^"]+", id: "' + name + '"', mac):
            raise ValueError("Mac OpenAI tuning slider missing: " + name)
        if not re.search(r'AddOpenAISpeechSlider\(rows, "[^"]+", "' + name + '"', windows):
            raise ValueError("Windows OpenAI tuning slider missing: " + name)
    for source, required in (
        (mac, ('Picker(title, selection: selection)', '.contextMenu {', 'Toggle(item.1, systemImage: symbol(item)',
               'value == item.0', 'guard enabled, canSelect(next)', 'if checked { selection.wrappedValue = item.0 }',
               '.disabled(!enabled || !canSelect(item.0))', '.selectionDisabled(!canSelect(option.0))',
               'action: play).disabled(!canPlay)', 'action: stop).disabled(!active)',
               'return speechSlider(title, value: selection', 'if checked { selection.wrappedValue = Double(percent) / 100 }',
               'action: copyKey).disabled(!present)', 'action: delete).disabled(!present || studio.busy)', 'action: check).disabled(!canCheck)',
               'action: manage)', '.contextMenu { connectionMenu }')),
        (windows, ('new ToggleMenuFlyoutItem', 'field.ContextFlyout = menu', 'item.IsEnabled = field.IsEnabled && Allowed(choice)',
                   'slider.ContextFlyout = menu;', 'if (slider.IsEnabled) slider.Value = target;',
                   'item.IsChecked = Math.Abs(slider.Value - target) < .001;',
                   'item.IsChecked = Equals(field.SelectedItem, choice)', 'if (field.IsEnabled && Allowed(choice)) field.SelectedItem = choice',
                   'verify.IsEnabled = check.IsEnabled', 'copyItem.IsEnabled = copy.IsEnabled', 'delete.IsEnabled = remove.IsEnabled',
                   'verify.Click += async (_, _) => await Check()', 'manage.Click += async (_, _) => await OpenSite()',
                   'delete.Click += async (_, _) => await Delete()', 'check.ContextFlyout = ConnectionMenu()',
                   'site.ContextFlyout = ConnectionMenu()', 'remove.ContextFlyout = ConnectionMenu()')),
        (mac_settings, ('guard studio.canSelectNarrationEngine(engine)',
                       '.disabled(!studio.canSelectNarrationEngine(option.0))')),
        (windows_settings, ('mode.IsEnabled && CanSelectNarrationEngine(option.Id)',
                            'if (!CanSelectNarrationEngine(selected.Id))', 'SetVoiceSampleMenu(samplePlayButton', 'CanSampleOnline((mode.SelectedItem as SpeechEngineOption)?.Id)',
                            '() => _ = Preview(sample.Text)', '() => StopSample()')),
    ):
        for token in required:
            if token not in source:
                raise ValueError("Provider menu lost shared state or an action: " + token)
    actions = ('Check API Key & Reload Models', 'Open OpenAI API Keys', 'Copy OpenAI API Key', 'Delete OpenAI API Key…')
    for action in actions:
        if action not in mac or action not in windows:
            raise ValueError("Connection action differs across desktops: " + action)


def check_processing_menu(mac, windows):
    """Settings destinations stay on both menus. Only an editor can focus history."""
    actions = [('ai-provider-settings', 'AI Provider Settings…', 'P'),
               ('narration-settings', 'Narration Settings…', 'V'),
               ('show-processing-history', 'Show Processing History', 'H')]
    m = mac.partition('Menu("AI Processing", systemImage: "cpu")')[2].partition('Menu("Analysis"')[0]
    w = windows.partition('Submenu("AI Processing",')[2].partition('Submenu("Analysis"')[0]
    for source, call in ((m, 'processingActions.run'), (w, 'Command')):
        positions = [source.find(f'{call}("{key}")') for key, _, _ in actions]
        if min(positions) < 0 or positions != sorted(positions):
            raise ValueError("AI Processing menu order or dispatch")
    for key, title, letter in actions:
        if f'Button("{title}", systemImage:' not in m or f'"{key}" => "{title}"' not in windows:
            raise ValueError("AI Processing menu title " + key)
        shortcut = f'.keyboardShortcut("{letter.lower()}", modifiers: [.command, .option, .shift])'
        if not m.partition(f'processingActions.run("{key}") }}')[2].strip().startswith(shortcut):
            raise ValueError("AI Processing Mac shortcut " + key)
        expected = f'["{key}"] = (VirtualKey.{letter}, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift, "Ctrl+Alt+Shift+{letter}")'
        if expected not in windows or f'case "{key}":' not in windows or f'case "{key}":' not in mac:
            raise ValueError("AI Processing shortcut or action " + key)
    for source, token in ((m, 'if allProjects == nil'), (m, '.disabled(browser?.requestProcessingHistory == nil)'),
                          (mac, 'editor?.youtubeProject ?? allProjects?.project?.isYouTubeURLProject'),
                          (windows, 'if (id == "show-processing-history") return desktopEditorVisible && Model.Project != null'),
                          (windows, 'ShowSettingsSectionAsync(2, ProjectManagementTarget())'),
                          (windows, 'case "ai-provider-settings": await ShowSettingsSectionAsync(3)')):
        if token not in source:
            raise ValueError("AI Processing source or editor scope " + token)
