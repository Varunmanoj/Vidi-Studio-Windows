"""Exercise tab/source isolation in the production desktop command policies."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
WORKSPACE = Path(os.environ.get('VIDISTUDIO_DESKTOP_WORKSPACE', ROOT.parent))
MAC = WORKSPACE / 'VidiStudio Mac'
WIN = Path(os.environ.get('VIDISTUDIO_WINDOWS_ROOT', WORKSPACE / 'Vidi-Studio-Windows'))
SECTIONS = ['transcript', 'summary', 'descriptions', 'ad-transcript', 'ad-overview']
# Expected user-visible destinations, independent of implementation language.
SCOPES = {
    'transcribe': [0], 'import-transcript': [0], 'delete-transcript': [0],
    'generate-summary': [1], 'import-summary': [1], 'delete-summary': [1],
    'generate-ad-cues': [2], 'import-descriptions': [2], 'delete-descriptions': [2],
    'synthesize-tts': [2,3,4], 'synthesize-changed': [2,3,4], 'review-narration-issues': [2,3,4],
    'review-narration-voices': [2,3,4], 'delete-narration': [2,3,4],
    'import-ad-audio': [2,3], 'narration': [2,3], 'caption-ad-transcript': [0,2,3],
    'add': [0,2], 'reanalyze-selection': [0,2], 'undo': [0,2], 'redo': [0,2],
    'segment-select-all': [0,2,3], 'segment-delete-selected': [0,2,3], 'segment-edit-selected': [0,2,3],
    'segment-deselect-all': [0,2,3], 'follow': [0,2,3], 'filter-segments': [0,2,3],
    'caption-cycle': [0,2,3], 'caption-off': [0,2,3], 'caption-transcript': [0,2,3],
    'copy-to': [0,1,2,3], 'segment-edit-mode': [0,1,2,3], 'delete-current': [0,1,2],
    'summary-play': [1], 'summary-stop': [1], 'summary-zoom-in': [1], 'analyze': [],
    'prepare-video': [0,1,2,3,4], 'export': [0,1,2,3,4], 'import-assets': [0,1,2,3,4],
    'transcript': [0,1,2,3,4], 'summary': [0,1,2,3,4], 'descriptions': [0,1,2,3,4],
    'ad-overview': [0,1,2,3,4], 'ad-transcript': [0,1,2,3,4],
    'youtube-details': [0,1,2,3,4], 'youtube-refresh': [0,1,2,3,4],
    'import-original-audio': [0,1,2,3,4],
}
SOURCE_ONLY = {'youtube-details', 'youtube-refresh', 'import-original-audio'}


def declaration(source, marker):
    start = source.index(marker); end = source.index('{', start) + 1; depth = 1
    while depth:
        depth += (source[end] == '{') - (source[end] == '}'); end += 1
    return source[start:end]


EDIT_ONLY = {'segment-select-all', 'segment-deselect-all', 'segment-edit-selected', 'segment-delete-selected', 'reanalyze-selection', 'undo', 'redo'}
SUMMARY_VIEW_ONLY = {'generate-summary', 'import-summary', 'delete-summary', 'delete-current'}

def cases():
    return [(section, youtube, editing, command,
             index in allowed and (youtube or command not in SOURCE_ONLY)
             and (editing or command not in EDIT_ONLY)
             and not (index == 1 and editing and (command.startswith('summary-') or command in SUMMARY_VIEW_ONLY)))
            for index, section in enumerate(SECTIONS) for youtube in (False, True)
            for editing in (False, True) for command, allowed in SCOPES.items()]


class ContextualMenus(unittest.TestCase):
    def test_mac_provider_selection_and_execution_matrix(self):
        """Compile the production rules with availability inputs. No keys, AI responses or network access."""
        if sys.platform != 'darwin': self.skipTest('macOS Swift SDK required')
        def function(file, marker):
            return declaration((MAC / 'VidiStudio' / file).read_text(), marker)
        swift = """
struct StudioProject {
    var sourceType: String? = "upload"
    var cloudVideo: String?, youtubeURL: String?, youtubeVideoID: String?
    var videoAnalysisProvider: String?
    var isYouTubeURLProject: Bool { sourceType == "youtube" }
    var requiresLocalYouTubePlayback = false
}
enum OnlineService { case openai }
struct ConnectivityService {
    static let shared = ConnectivityService()
    func available(_ service: OnlineService) -> Bool { true }
}
enum OnlineRequirements {
    static let privateYouTubeAnalysisCommands: Set<String> = ["analyze"]
""" + function('OnlineRequirements.swift', 'static func tasks(') + """
}
struct Choices {
    var localAIProvider = "gemini-developer"
    var aiProvider = "developer"
    var localProviderOverrides: [String:String] = [:]
    var openAIModels: [String:String] = [:]
    func openAIChoices(_ task: String) -> [String] { openAIModels[task].map { [$0] } ?? [] }
""" + function('OpenAISettings.swift', 'func localProvider(') + '\n' + function('ProviderRouting.swift', 'func provider(') + '\n' + function('ProviderRouting.swift', 'func showsGeminiVideoTools(') + '\n' + function('ProviderRouting.swift', 'func usesGeminiVideo(') + """
}
struct Policy {
    let verifiedGeminiKey, openAIReady: Bool
    var geminiReady: Bool { verifiedGeminiKey }
    var settings = Choices()
""" + function('OpenAISettings.swift', 'func canSelectProvider(') + '\n' + function('ProviderRouting.swift', 'func openAIAvailable(') + '\n' + function('ProviderRouting.swift', 'func readyForAI(') + """
}
let local = StudioProject(), youtube = StudioProject(sourceType: "youtube")
var inherited = Choices(), pinned = local
precondition(inherited.showsGeminiVideoTools(local))
inherited.localAIProvider = "openai"
precondition(!inherited.showsGeminiVideoTools(local))
inherited.localProviderOverrides["screen_text"] = "gemini-developer"
precondition(!inherited.showsGeminiVideoTools(local))
inherited.localProviderOverrides["summary"] = "gemini-developer"
precondition(inherited.showsGeminiVideoTools(local))
pinned.videoAnalysisProvider = "openai"
precondition(!inherited.showsGeminiVideoTools(pinned))
pinned.videoAnalysisProvider = "gemini-developer"
inherited.localProviderOverrides = [:]
precondition(inherited.showsGeminiVideoTools(pinned))
precondition(!inherited.showsGeminiVideoTools(youtube))
let routes = ["transcribe":"transcript", "reanalyze-transcript-segment":"transcript",
              "generate-summary":"summary", "generate-ad-cues":"audio_descriptions",
              "reanalyze-segment":"audio_descriptions", "capture-frame":"screen_text",
              "rewrite-cue":"text_rewrite", "translate-results":"text_rewrite",
              "align-imported-text":"text_rewrite"]
for gemini in [false,true] {
    for openAI in [false,true] {
        var policy = Policy(verifiedGeminiKey: gemini, openAIReady: openAI)
        for task in Set(routes.values).union(["local_video", "tts_audio"]) {
            policy.settings.openAIModels[task] = task
        }
        precondition(policy.canSelectProvider("openai", task: "tts_audio") == openAI)
        precondition(policy.canSelectProvider("gemini", task: "tts_audio") == gemini)
        precondition(policy.canSelectProvider("system", task: "tts_audio"))
        for (id, available) in [("gemini-developer",gemini), ("openai",openAI)] {
            policy.settings.localAIProvider = id
            let other = id == "openai" ? "gemini-developer" : "openai"
            precondition(policy.canSelectProvider(id) == available)
            for (command, task) in routes {
                precondition(policy.canSelectProvider("default", task: task) == available)
                precondition(policy.readyForAI(command, project: local) == available, command)
                policy.settings.localProviderOverrides[task] = other
                precondition(policy.readyForAI(command, project: local) == (id == "openai" ? gemini : openAI))
                precondition(policy.readyForAI(command, project: youtube) == gemini)
                policy.settings.localProviderOverrides[task] = nil
            }
            precondition(policy.readyForAI("analyze", project: local) == available)
            policy.settings.localProviderOverrides["transcript"] = other
            precondition(policy.readyForAI("analyze", project: local) == (gemini && openAI))
            precondition(policy.readyForAI("analyze", project: local, extra:["--start-stage","generate-summary"]) == available)
            policy.settings.localProviderOverrides["transcript"] = nil
        }
        policy.settings.openAIModels["local_video"] = nil
        precondition(!policy.canSelectProvider("openai", task:"transcript"))
        precondition(!policy.readyForAI("transcribe", project: local))
        precondition(policy.readyForAI("generate-summary", project: local) == openAI)
    }
}
"""
        with tempfile.TemporaryDirectory() as directory:
            main = Path(directory) / "main.swift"
            main.write_text(swift)
            check = subprocess.run(['xcrun','swift',str(main)], capture_output=True, text=True, timeout=60)
            self.assertEqual(check.returncode, 0, check.stderr)

    def test_mac_visibility_and_guarded_dispatch_across_all_tabs_and_sources(self):
        if sys.platform != 'darwin': self.skipTest('macOS Swift SDK required')
        source = (MAC / 'VidiStudio/KeyboardShortcuts.swift').read_text()
        production = declaration(source, 'final class EditorShortcutActions')
        harness = """import SwiftUI
import AppKit
struct OutputLanguage { let id: String; let title: String }
struct SavedLanguageResult { let id: String; let language: String; let kind: String }
struct StudioProject {
    var ownsCloudVideo = false
    var originalCloudVideo: [String: String]?
    var analysisCopy: Int?
    var originalAudio: Int?
    var youtubePlaybackVideo: Int?
    var hasVideoExportSource = true
    var originalExceedsAnalysisCopyLimit = false
    var showsAnalysisCopyAction = false
    var activeLocalYouTubePlaybackURL: URL? = nil
    var availableAnalysisCopyURL: URL? = nil
    var offersYouTubePlayerChoice = false
    var canChooseYouTubePlayer = false
    var cloudVideo: [String: String]?
    var savedLanguageResults: [SavedLanguageResult] = []
    func languageResults(kind: String, includingDrafts: Bool) -> [SavedLanguageResult] { [] }
    func activeLanguageResultID(_ kind: String) -> String? { nil }
}
enum ProjectVideoFile {
    case original, analysisCopy
    func path(in project: StudioProject) -> String? { nil }
    func url(in project: StudioProject) -> URL? { nil }
}
enum OnlineService { case gemini, youtube }
struct ConnectivityService { static let shared = ConnectivityService(); func available(_ service: OnlineService) -> Bool { true } }
@MainActor @Observable
""" + production + """
@main struct Main { @MainActor static func main() {
    let actions = EditorShortcutActions()
    var calls: [String] = []
    actions.handler = { calls.append($0) }; actions.youtubeHandler = { calls.append($0) }
    actions.available = true; actions.hasApiKey = true; actions.canGenerateDescriptions = true
    actions.hasNarrationAudio = true; actions.hasChangedNarration = true
    actions.hasGeneratedTranscript = true; actions.hasGeneratedSummary = true; actions.hasDescriptions = true
    actions.descriptionCount = 3; actions.canImportOriginalAudio = true
    actions.canToggleNarration = true; actions.canToggleFollow = true; actions.canAddSegment = true
    actions.canUndoSegment = true; actions.canRedoSegment = true
    actions.segmentEditingAvailable = true; actions.segmentEditMode = true
    actions.segmentCount = 3; actions.selectedSegmentCount = 1
    actions.summaryActive = true; actions.summaryReadable = true; actions.summaryIsReading = true
    actions.hasCopyableResults = true; actions.hasTranscriptText = true
"""
        for section, youtube, editing, command, expected in cases():
            harness += f'actions.segmentEditMode = {str(editing).lower()}; actions.summaryEditing = {str(section == "summary" and editing).lower()}\n'
            harness += f'actions.activeSection = "{section}"; actions.youtubeProject = {str(youtube).lower()}\n'
            harness += f'precondition(actions.isCommandVisible("{command}") == {str(expected).lower()}, "visibility: {section} {youtube} {command}")\n'
            if not expected:
                harness += f'precondition(!actions.canRun("{command}")); calls = []; actions.run("{command}"); precondition(calls.isEmpty, "hidden command dispatched: {command}")\n'
        defaults = [['transcript'], ['summary'], ['descriptions'], ['transcript', 'descriptions'], ['descriptions']]
        titles = ['Transcript', 'Summary', 'Descriptions', 'AD Transcript', 'Descriptions']
        for section, kinds, title in zip(SECTIONS, defaults, titles):
            harness += f'actions.activeSection = "{section}"; precondition(actions.copyKinds(currentSectionOnly: true) == {json.dumps(kinds)}); precondition(actions.copyKinds(currentSectionOnly: false) == ["transcript", "summary", "descriptions"]); precondition(actions.currentSectionCopyTitle == "Copy and Translate {title}…")\n'
        harness += """
    actions.activeSection = "transcript"; actions.available = true
    var copyScopes: [Bool] = []
    actions.copyHandler = { copyScopes.append($0) }
    actions.copyCurrentSection(); actions.run("copy-to")
    precondition(copyScopes == [true, false])
    actions.available = false; actions.copyCurrentSection(); actions.run("copy-to")
    precondition(copyScopes == [true, false])
    actions.activeSection = "descriptions"; actions.available = true; actions.narrationReady = true
    calls = []; actions.run("synthesize-tts"); precondition(calls == ["synthesize-tts"])
    actions.activeSection = "transcript"; actions.youtubeProject = true
    calls = []; actions.run("youtube-details"); precondition(calls == ["youtube-details"])
    actions.activeSection = "summary"; actions.summaryEditing = false
    calls = []; actions.run("import-summary"); precondition(calls == ["import-summary"])
    actions.available = false
    precondition(actions.isCommandVisible("import-summary") && !actions.canRun("import-summary"))
    calls = []; actions.run("import-summary"); precondition(calls.isEmpty)
    let rowActions = ["segment-one-edit", "segment-one-play", "segment-one-skip", "segment-one-preview", "segment-one-preview-stop", "segment-one-synthesize", "segment-one-rewrite", "segment-one-import-audio", "segment-one-delete-audio", "segment-one-reanalyze", "segment-one-delete"]
    actions.available = true; actions.youtubeProject = false; actions.narrationReady = true
    // A verified key for a different task must never enable this command.
    // Exercise the same dispatch path used by menus and shortcuts.
    actions.summaryEditing = false; actions.segmentEditMode = false
    for (section, command) in [("transcript","transcribe"), ("summary","generate-summary"), ("descriptions","generate-ad-cues")] {
        actions.activeSection = section
        for allowed in [false,true] {
            actions.hasApiKey = !allowed
            actions.aiCommands = allowed ? [command] : ["capture-frame"]
            precondition(actions.isCommandVisible(command) && actions.canRun(command) == allowed)
            calls = []; actions.run(command); precondition(calls == (allowed ? [command] : []))
        }
    }
    actions.segmentEditMode = true
    for (kind, task) in [("transcript","reanalyze-transcript-segment"), ("descriptions","reanalyze-segment")] {
        actions.activeSection = kind
        for allowed in [false,true] {
            actions.aiCommands = allowed ? [task] : ["rewrite-cue"]
            precondition(actions.canRun("reanalyze-selection") == allowed)
            calls = []; actions.run("reanalyze-selection"); precondition(calls == (allowed ? ["reanalyze-selection"] : []))
        }
    }
    actions.hasApiKey = true; actions.aiCommands = []
    actions.activeSection = "descriptions"; actions.selectedSegmentCount = 1; actions.selectedSegmentKind = "descriptions"
    for allowed in [false, true, false, true] {
        actions.narrationReady = allowed
        for command in ["synthesize-tts", "synthesize-changed", "segment-one-synthesize"] {
            precondition(actions.canRun(command) == allowed)
            calls = []; actions.run(command); precondition(calls == (allowed ? [command] : []))
        }
    }
    precondition(actions.canRun("synthesize-tts"), "Local voice must not require a cloud key")
    actions.aiCommands = nil
    actions.hasApiKey = true; actions.selectedSegmentHasAudio = true; actions.selectedSegmentAudioReady = true
    for tab in ["transcript", "summary", "descriptions", "ad-overview", "ad-transcript"] {
      actions.activeSection = tab; actions.summaryEditing = false
      for editing in [false, true] { actions.segmentEditMode = editing
        for count in [0, 1, 2] { actions.selectedSegmentCount = count
          precondition(actions.canRun("segment-delete-selected") == (["transcript", "descriptions", "ad-transcript"].contains(tab) && editing && count > 0), "bulk delete selection guard")
          for kind in ["transcript", "descriptions"] { actions.selectedSegmentKind = count == 1 ? kind : nil
            for command in rowActions {
              let timed = ["transcript", "descriptions", "ad-transcript"].contains(tab)
              let kindAllowed = tab == "ad-transcript" || tab == kind
              let descriptionOnly = ["segment-one-preview", "segment-one-preview-stop", "segment-one-synthesize", "segment-one-rewrite", "segment-one-import-audio", "segment-one-delete-audio"].contains(command)
              let actionAllowed = command != "segment-one-preview-stop" && (!descriptionOnly || kind == "descriptions") && (command != "segment-one-reanalyze" || kind == "transcript")
              let expected = timed && editing && count == 1 && kindAllowed && actionAllowed
              precondition(actions.canRun(command) == expected, "single selection guard")
              calls = []; actions.run(command); precondition(calls == (expected ? [command] : []))
              precondition(actions.canRunRowCommand(command, kind: kind, hasAudio: true, audioReady: true) == (timed && kindAllowed && actionAllowed), "context row policy")
            }
          }
        }
      }
    }
    actions.activeSection = "ad-transcript"; actions.segmentEditMode = true; actions.selectedSegmentCount = 1; actions.selectedSegmentKind = "descriptions"
    actions.hasApiKey = false; actions.narrationReady = false; actions.selectedSegmentHasAudio = false; actions.selectedSegmentAudioReady = false
    for command in ["segment-one-rewrite", "segment-one-synthesize", "segment-one-delete-audio", "segment-one-preview"] { precondition(!actions.canRun(command)) }
    actions.selectedSegmentPreviewing = true; actions.segmentPreviewPaused = false
    precondition(actions.canRun("segment-one-preview") && actions.canRun("segment-one-preview-stop"))
    precondition(actions.segmentCommandTitle("segment-one-preview") == "Pause Narration")
    precondition(actions.segmentCommandTitle("segment-one-preview-stop") == "Stop Narration")
    actions.segmentPreviewPaused = true
    precondition(actions.segmentCommandTitle("segment-one-preview") == "Resume Narration")
    actions.selectedSegmentPreviewing = false
    precondition(!actions.canRun("segment-one-preview-stop"))
    precondition(actions.segmentCommandTitle("segment-one-preview") == "Play Narration")
    actions.videoPlaybackStarted = false; precondition(!actions.isCommandVisible("stop") && !actions.canRun("stop"))
    actions.videoPlaybackStarted = true; precondition(actions.isCommandVisible("stop") && actions.canRun("stop"))
    actions.videoPlaybackStarted = false
    actions.available = false; precondition(!actions.canRun("segment-one-edit"))
    final class MenuChanges: @unchecked Sendable { var count = 0 }
    let menuChanges = MenuChanges()
    actions.activeSection = "transcript"; actions.segmentEditMode = true; actions.selectedSegmentCount = 1; actions.selectedSegmentKind = "transcript"; actions.available = true
    withObservationTracking { _ = actions.canRun("segment-one-edit") } onChange: { menuChanges.count += 1 }
    actions.handler = { calls.append("latest:" + $0) }
    precondition(menuChanges.count == 0, "Replacing a callback must not recreate the visible menu")
    actions.run("segment-one-edit"); precondition(calls.last == "latest:segment-one-edit")
    actions.selectedSegmentCount = 2
    precondition(menuChanges.count == 1, "A real selection change must still invalidate menu availability")
    var oversized = StudioProject()
    oversized.showsAnalysisCopyAction = true
    oversized.originalExceedsAnalysisCopyLimit = true
    actions.resultProject = oversized
    actions.handler = { calls.append($0) }
    for usesGemini in [false, true, false] {
        actions.showsGeminiVideoTools = usesGemini
        calls = []
        precondition(actions.isCommandVisible("regenerate-ai-copy") == usesGemini)
        precondition(actions.canRun("regenerate-ai-copy") == usesGemini)
        actions.run("regenerate-ai-copy")
        precondition(calls == (usesGemini ? ["regenerate-ai-copy"] : []))
    }
    print("PASS: all tabs, both source types, hidden dispatch rejection, active dispatch and busy guards")
} }
"""
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder); (path / 'Main.swift').write_text(harness)
            result = subprocess.run(['xcrun', 'swiftc', '-parse-as-library', '-module-cache-path', str(path/'modules'), str(path/'Main.swift'), '-o', str(path/'check')], capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            result = subprocess.run([str(path/'check')], capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_windows_production_visibility_across_all_tabs_and_sources(self):
        if not shutil.which('dotnet'): self.skipTest('.NET SDK required')
        source = (WIN / 'Vidi Studio Windows/MainWindow.Menus.cs').read_text()
        production = declaration(source, '    private bool RowCommandVisible(') + declaration(source, '    private bool EditorCommandVisible(') + declaration(source, '    private bool EditorCommandVisibleInMode(') + declaration(source, '    private string[] CopyDefaultKinds(') + declaration(source, '    private string CurrentSectionCopyTitle') + ';'
        harness = """using System;
using System.Linq;
class Picker { public int SelectedIndex; }
class Project { public bool IsYouTube; public object? AnalysisCopy, OriginalAudio, YouTubePlaybackVideo; }
class Studio { public Project? Project = new(); }
class Check {
    class Row { public bool IsDescription; }
    class Warning { public bool IsOpen; }
    Warning ProjectIntegrityBar = new();
    Row? SingleSelectedSegment() => null;
    string? ProjectVideoPath(Project? project, bool isCopy) => null;
    bool ShowAnalysisCopyAction(Project? project) => false;
    Row? previewingSegment; bool videoPlaybackStarted; bool IsProjectSearching, IsImportedCombinedTranscript;
    Picker Section = new(); Studio Model = new(); bool editMode, summaryEditMode;
""" + production + """
    static void Main() {
        var check = new Check();
"""
        for section, youtube, editing, command, expected in cases():
            harness += f'check.editMode = {str(editing).lower()}; check.summaryEditMode = {str(section == "summary" and editing).lower()};\n'
            harness += f'check.Section.SelectedIndex = {SECTIONS.index(section)}; check.Model.Project!.IsYouTube = {str(youtube).lower()};\n'
            harness += f'if (check.EditorCommandVisible("{command}") != {str(expected).lower()}) throw new Exception("{section} {youtube} {command}");\n'
        defaults = [['transcript'], ['summary'], ['descriptions'], ['transcript', 'descriptions'], ['descriptions']]
        titles = ['Transcript', 'Summary', 'Descriptions', 'AD Transcript', 'Descriptions']
        for index, (kinds, title) in enumerate(zip(defaults, titles)):
            expected = 'new[] { ' + ', '.join(json.dumps(kind) for kind in kinds) + ' }'
            harness += f'check.Section.SelectedIndex = {index}; if (!check.CopyDefaultKinds(true).SequenceEqual({expected}) || !check.CopyDefaultKinds(false).SequenceEqual(new[] {{ "transcript", "summary", "descriptions" }}) || check.CurrentSectionCopyTitle != "Copy and Translate {title}…") throw new Exception("Copy defaults {index}");\n'
        harness += 'Console.WriteLine("PASS: Windows production tab/source visibility matrix"); } }'
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder); (path / 'Program.cs').write_text(harness)
            (path / 'Check.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable></PropertyGroup></Project>')
            result = subprocess.run(['dotnet', 'run', '--project', str(path/'Check.csproj')], capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_menu_rendering_and_accelerators_share_context_guards(self):
        import runpy
        contract = runpy.run_path(str(ROOT / 'script/contextual_menu_contract.py'))
        mac = (MAC/'VidiStudio/KeyboardShortcuts.swift').read_text()
        win = (WIN/'Vidi Studio Windows/MainWindow.Menus.cs').read_text()
        contract['check_contextual_menus'](mac, win)
        for text in ['isCommandVisible(action)', 'shortcuts.filter { editor?.isCommandVisible($0.id) == true }', 'if editor?.youtubeProject == true {', 'if editor?.summaryActive == true && editor?.summaryEditing != true {']:
            with self.subTest(text=text), self.assertRaises(ValueError):
                contract['check_contextual_menus'](mac.replace(text, 'missing-context-guard'), win)
        for text in ['desktopEditorVisible && !EditorCommandVisible(id)', '&& EditorCommandVisible(id)', 'if (id == "youtube-open-browser") return ProjectManagementTarget() is { } youtubeProject']:
            with self.subTest(text=text), self.assertRaises(ValueError):
                contract['check_contextual_menus'](mac, win.replace(text, 'missing-context-guard'))

if __name__ == '__main__': unittest.main()
