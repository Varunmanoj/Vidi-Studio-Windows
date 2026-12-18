import json
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[2]


class NarrationPlaybackOptions(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        if not (ROOT/'VidiStudio Mac/VidiStudio/StudioModel.swift').is_file() or not (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/Services/SettingsStore.cs').is_file():
            raise unittest.SkipTest('Playback option checks require both desktop checkouts.')

    def test_project_playback_toggles_are_per_project_on_both_desktops(self):
        mac_settings = (ROOT/'VidiStudio Mac/VidiStudio/SettingsView.swift').read_text()
        mac_model = (ROOT/'VidiStudio Mac/VidiStudio/StudioModel.swift').read_text()
        win_prefs = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/Services/ProjectPlaybackPreferences.cs').read_text()
        win_projects = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/Views/SettingsDialog.Projects.cs').read_text()
        self.assertIn('var sections = ["Appearance", "Projects", "Narration", "Gemini"]', mac_settings)
        self.assertIn('sections.append("Developer prompts")', mac_settings)
        self.assertIn('sections += ["Storage", "Help", "About"]', mac_settings)
        self.assertIn('Text("No Open Projects")', mac_settings)
        self.assertIn('Toggle("Narration during playback", isOn: $narrationEnabled)', mac_settings)
        self.assertIn('Toggle("Follow synchronized transcript", isOn: $followEnabled)', mac_settings)
        self.assertIn('"projectNarrationEnabled.\\(projectID)"', mac_model)
        self.assertIn('"projectFollowTranscript.\\(projectID)"', mac_model)
        self.assertIn('"projectNarrationEnabled." + projectId', win_prefs)
        self.assertIn('"projectFollowTranscript." + projectId', win_prefs)
        self.assertIn('"No Open Projects"', win_projects)
        self.assertIn('"Narration during playback"', win_projects)
        self.assertIn('"Follow synchronized transcript"', win_projects)

    def test_mac_keeps_engines_visible_and_locks_cloud_playback(self):
        settings = (ROOT/'VidiStudio Mac/VidiStudio/SettingsView.swift').read_text()
        overview = (ROOT/'VidiStudio Mac/VidiStudio/ADOverviewView.swift').read_text()
        for source in (settings, overview):
            self.assertNotIn('allowsGeminiNarration', source)
        self.assertIn('Label("Apple Voices", systemImage: "speaker.wave.2").tag("system")', settings)
        self.assertIn('Label("Piper Voices", systemImage: "waveform.circle").tag("piper")', settings)
        self.assertIn('Label("Gemini Voices", systemImage: "sparkle").tag("gemini")', settings)
        self.assertIn('Label("OpenAI Voices", systemImage: "circle.circle").tag("openai")', settings)
        self.assertIn('.selectionDisabled(!studio.canSelectNarrationEngine("gemini"))', settings)
        self.assertIn('.selectionDisabled(!studio.canSelectNarrationEngine("openai"))', settings)
        self.assertIn('if studio.voiceSettings.ttsMode == "openai" { OpenAIVoiceSettings(studio: studio) }', settings)
        # Choice belongs in source-specific Settings. The overview reports the effective profile.
        self.assertIn('statistic("Speech engine", value: NarrationVoiceFormatting.engineDisplayName(studio.projectSpeech.currentNarrationEngine))', overview)
        self.assertIn('statistic("Selected voice", value: studio.currentNarrationSummary)', overview)
        self.assertIn('studio.projectSpeech.currentNarrationLanguage', overview)
        self.assertNotIn('Picker("Speech engine"', overview)
        self.assertIn('if studio.voiceSettings.ttsMode == "gemini" {\n                    GeminiVoiceBrowser(studio: studio)', settings)
        self.assertIn('if studio.voiceSettings.ttsMode == "piper" {', settings)
        self.assertIn('PiperVoiceSettingsView(settings: $studio.voiceSettings)', settings)
        self.assertIn('if studio.voiceSettings.ttsMode == "system" {', settings)
        self.assertIn('.disabled(studio.voiceSettings.usesCloudNarration)', settings)

    def test_mac_no_longer_resets_the_engine_for_preview_playback(self):
        source = (ROOT/'VidiStudio Mac/VidiStudio/StudioModel.swift').read_text()
        self.assertNotIn('normalizeNarrationPlaybackEngine', source)
        self.assertNotIn('allowsGeminiNarration', source)
        self.assertIn('var ttsMode = "system" {', source)
        self.assertIn('var narrationPlayback = "generated" {', source)
        self.assertIn('let migratedNarrationPlayback = settings.normalizeNarrationPlayback()', source)
        self.assertIn('case "gemini", "gemini-developer": return "Gemini Voices"', source)
        self.assertIn('case "system": return "Apple Voices"', source)

    def test_windows_switches_gemini_to_generated_playback(self):
        source = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/Views/SettingsDialog.cs').read_text()
        self.assertNotIn('LocalNarrationPreview', source)
        self.assertIn('new("windows-core", "Windows OneCore")', source)
        self.assertIn('new("sapi5", "Windows SAPI 5")', source)
        self.assertIn('new("piper", "Piper Voices")', source)
        self.assertIn('new("gemini", "Gemini Voices")', source)
        self.assertIn('new("openai", "OpenAI Voices")', source)
        self.assertIn('BuildOpenAIVoice(voiceGroup);', source)
        self.assertIn('SpeechDraft["ttsMode"] = selected.Id;\n                UpdateNarrationPlaybackChoice();', source)
        self.assertIn('field.IsEnabled = SettingsStore.GetString(SpeechDraft["ttsMode"]) is not ("gemini" or "sarvam" or "elevenlabs" or "openai");', source)
        self.assertIn('SettingsStore.NormalizeNarrationPlayback(SpeechDraft);', source)

    def test_windows_gemini_browser_uses_bundled_voices_and_hides_local_sliders(self):
        gemini = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/Views/SettingsDialog.Gemini.cs').read_text()
        dialog = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/Views/SettingsDialog.cs').read_text()
        self.assertIn('geminiPrebuiltVoices', gemini)
        for folder in ('VidiStudio Mac', 'Vidi-Studio-Windows'):
            catalog = json.loads((ROOT/folder/'engine/ai-defaults.json').read_text())['geminiPrebuiltVoices']
            self.assertEqual(len(catalog), 30)
            self.assertEqual(catalog['Kore'], 'Firm')
            self.assertEqual(catalog['Achernar'], 'Soft')
        self.assertNotIn('LoadGeminiVoicesAsync', dialog)
        self.assertNotIn('Header = "Filter voices"', dialog)
        self.assertIn('localSpeechControls.Visibility = provider is "gemini" or "sarvam" or "elevenlabs" or "openai" ? Visibility.Collapsed : Visibility.Visible;', dialog)
        self.assertIn('samplePlayButton.IsEnabled = sampleState != SampleState.Stopped || (!VoiceSampleSession.Busy && CanSampleOnline(provider));', dialog)

        availability = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/Views/SettingsDialog.OpenAI.cs').read_text()
        self.assertIn('"gemini" => HasDraftApiKey && ConnectivityService.Shared.Available(OnlineService.Gemini)', availability)
        self.assertIn('"openai" => !model.Busy && ProviderRouting.Available(draft, "tts_audio", SpeechDraft)', availability)

    def test_windows_migrates_legacy_engines_without_resetting_preview_choice(self):
        source = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/Services/SettingsStore.cs').read_text()
        self.assertNotIn('NormalizeNarrationPlaybackEngine', source)
        self.assertIn('if (key is "ttsMode" or "narrationPlayback") NormalizeNarrationPlayback();', source)
        self.assertIn('if (Get("ttsMode") == "windows-natural")', source)
        self.assertIn('if (Get("ttsMode") == "azure")', source)
        self.assertIn('Data["ttsMode"] = "windows-core";', source)

    def test_windows_overview_refreshes_as_settings_apply(self):
        presentation = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/MainWindow.Presentation.cs').read_text()
        window = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/MainWindow.xaml.cs').read_text()
        self.assertIn('private static string EngineTitle(string mode)', presentation)
        self.assertIn('"gemini" => "Gemini Voices"', presentation)
        self.assertIn('"sapi5" => "Windows SAPI 5"', presentation)
        self.assertIn('"piper" => "Piper Voices"', presentation)
        self.assertIn('_ => "Windows OneCore"', presentation)
        inspector = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/MainWindow.Inspector.cs').read_text()
        self.assertIn('OverviewVoice.Text = $"Speech engine: {engine}\\nLanguage: {language}\\nSelected voice: {voice}";', inspector)
        apply = window[window.index('    internal void ApplySettingsChanges('):window.index('    private async Task ShowSettingsSectionAsync(')]
        self.assertIn('Model.Settings.Reload();', apply)
        self.assertIn('UpdateCaptions();', apply)
        self.assertIn('UpdateSectionPresentation();', apply)

    def test_windows_bundles_piper_and_removes_the_natural_voice_bridge_promotion(self):
        dialog = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/Views/SettingsDialog.cs').read_text()
        voices = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/Views/SettingsDialog.Voices.cs').read_text()
        host = (ROOT/'Vidi-Studio-Windows/SpeechHost/Program.cs').read_text()
        app = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/Vidi Studio Windows.csproj').read_text()
        self.assertNotIn('new("windows-natural"', dialog)
        self.assertNotIn('new("azure", "Azure Voices")', dialog)
        self.assertIn('new("piper", "Piper Voices")', dialog)
        self.assertIn('piperControls.Visibility = provider == "piper" ? Visibility.Visible : Visibility.Collapsed;', voices)
        self.assertIn('new PiperVoicesDialog()', voices)
        self.assertNotIn('sapiHelp', voices)
        self.assertNotIn('GroupSapiVoices', voices)
        self.assertNotIn('NaturalVoiceSAPIAdapter', voices)
        self.assertNotIn('AzureSpeechKey', voices)
        self.assertIn('container.IsEnabled = voice?.Available != false;', voices)
        # A stalled or silent voice must fail clearly instead of hanging or producing empty narration.
        self.assertIn('speech.Speak(r.Text, 1 | 16);', host)
        self.assertIn('speech.WaitUntilDone(SpeakTimeoutMs)', host)
        self.assertIn('The selected voice produced no audio.', host)
        self.assertIn('request.Engine is not ("windows-core" or "sapi5" or "piper")', host)
        self.assertIn('private static void PiperSpeech(Request r)', host)
        self.assertIn('"--length_scale"', host)
        self.assertNotIn('PackageManager', host)
        # The runtime ships with the app and is fetched once, with a checksum, at build time.
        self.assertIn('Content Include="..\\runtime\\piper\\**\\*" Link="piper\\%(RecursiveDir)%(Filename)%(Extension)"', app)
        self.assertIn('Content Include="Assets\\piper-voices.json"', app)
        self.assertIn('<Target Name="FetchPiperRuntime" BeforeTargets="PrepareForBuild"', app)
        self.assertIn('fetch-piper.ps1', app)
        # Visual Studio builds republish a stale speech helper instead of packaging it.
        self.assertIn('<Target Name="PublishSpeechHost" BeforeTargets="PrepareForBuild"', app)
        self.assertIn('Inputs="@(SpeechHostSource)" Outputs="$(SpeechHostPublishDir)\\VidiStudio.SpeechHost.exe"', app)
        self.assertIn('ContinueOnError="WarnAndContinue"', app)
        self.assertIn('the copy in runtime\\speech\\$(Platform) is used', app)

    def test_mac_offers_piper_and_removes_azure(self):
        settings = (ROOT/'VidiStudio Mac/VidiStudio/SettingsView.swift').read_text()
        overview = (ROOT/'VidiStudio Mac/VidiStudio/ADOverviewView.swift').read_text()
        model = (ROOT/'VidiStudio Mac/VidiStudio/StudioModel.swift').read_text()
        catalog = (ROOT/'VidiStudio Mac/VidiStudio/PiperVoiceCatalog.swift').read_text()
        self.assertNotIn('Azure Voices', settings)
        self.assertNotIn('Azure Voices', overview)
        self.assertNotIn('AzureSpeechKeySettings', settings)
        self.assertNotIn('azureSpeechKey', model)
        self.assertNotIn('KeychainStore.azureSpeech', model)
        self.assertIn('case "piper": return "Piper Voices"', model)
        self.assertIn('var piperVoice = ""', model)
        self.assertIn('return piperSpeechSignature', model)
        self.assertIn('if settings.ttsMode == "azure" {', model)
        self.assertNotIn('if settings.ttsMode == "azure" || settings.ttsMode == "piper" {', model)
        self.assertIn('looksLikePiperVoiceIdentifier', model)
        self.assertIn('settings.piperVoice = legacyVoice', model)
        # Both desktops offer the same catalog: filters, sorting, hosted samples,
        # per-row download progress, removal progress, and checksum verification.
        self.assertIn('PiperVoiceBrowser', catalog)
        self.assertIn('PiperVoiceManager', catalog)
        self.assertIn('Picker("Language", selection: $language)', catalog)
        self.assertIn('Picker("Quality", selection: $quality)', catalog)
        self.assertIn('Picker("Sort by", selection: $sort)', catalog)
        self.assertIn('Play Sample', catalog)
        # Both voice dialogs show a fixed-width loading/playing indicator per row.
        self.assertIn('PiperSampleStatusIcon(', catalog)
        self.assertIn('systemName: "waveform"', catalog)
        self.assertIn('isPlaying: sample.playingID == voice.id', catalog)
        self.assertIn('isLoading: sample.loadingID == voice.id', catalog)
        self.assertIn('deletingIDs', catalog)
        self.assertIn('progress[voice.id]', catalog)
        self.assertIn('Insecure.MD5', catalog)
        self.assertIn('huggingface.co/rhasspy/piper-voices', catalog)
        self.assertIn('piper-voices.json', (ROOT/'VidiStudio Mac/script/xcode_bundle_engine.sh').read_text())
        self.assertIn('piper-tts==1.8.0', (ROOT/'VidiStudio Mac/engine/requirements-build.lock').read_text())
        self.assertIn('--collect-all piper', (ROOT/'VidiStudio Mac/script/prepare_engine.sh').read_text())
        # A dedicated delete list offers the same filters, sorting, and samples.
        self.assertIn('struct PiperDeleteVoicesView: View', catalog)
        self.assertIn('Button("Delete Voices…", systemImage: "trash")', catalog)
        self.assertIn('Text("Delete Piper Voices")', catalog)
        self.assertIn('PiperVoiceQuery.sortOptions', catalog)
        self.assertIn('.onExitCommand { dismiss() }', catalog)
        # Buttons carry SF Symbols in the settings page and both dialogs.
        self.assertIn('Button("Download or Remove Voices…", systemImage: "arrow.down.circle")', catalog)
        self.assertIn('Button("Delete Voices…", systemImage: "trash")', catalog)
        self.assertIn('systemImage: downloaded || deleting ? "trash" : "arrow.down.circle"', catalog)
        self.assertIn('.foregroundStyle(downloaded || deleting ? Color.red : Color.primary)', catalog)
        self.assertIn('Label(deleting ? "Deleting…" : "Delete", systemImage: "trash")', catalog)
        # Fixed label widths keep the Play Sample column aligned for every row state.
        self.assertIn('.frame(width: 112)', catalog)
        self.assertIn('.frame(width: 142)', catalog)
        self.assertNotIn('Piper Voices are free neural voices that run entirely on this Mac', catalog)
        self.assertNotIn('open-source project by Rhasspy', catalog)
        # The frozen engine must find espeak-ng data from its own folder, not the bundle.
        engine = (ROOT/'VidiStudio Mac/engine/vidistudio_engine.py').read_text()
        self.assertIn('def piper_espeak_data():', engine)
        self.assertIn('espeak_data_dir=piper_espeak_data()', engine)

    def test_summary_read_aloud_resolves_to_local_voices(self):
        mac_settings = (ROOT/'VidiStudio Mac/VidiStudio/SettingsView.swift').read_text()
        mac_reader = (ROOT/'VidiStudio Mac/VidiStudio/SummaryReadback.swift').read_text()
        mac_preview = (ROOT/'VidiStudio Mac/VidiStudio/PlaybackModel.swift').read_text()
        mac_content = (ROOT/'VidiStudio Mac/VidiStudio/ContentView.swift').read_text()
        win_reader = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/Services/SummaryReadback.cs').read_text()
        win_live = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/Services/OnDeviceNarrator.cs').read_text()
        main_window = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/MainWindow.xaml.cs').read_text()
        self.assertNotIn('Read aloud with', mac_settings)
        self.assertNotIn('usesAzure', mac_reader)
        self.assertIn('private func startSpeech(_ text: String) throws', mac_reader)
        self.assertIn('if settings.ttsMode == "piper" {', mac_reader)
        self.assertIn('PiperSpeech.request(text: text, settings: settings)', mac_reader)
        self.assertIn('audioPlayerDidFinishPlaying', mac_reader)
        self.assertIn('.onChange(of: settings.ttsMode) { _, _ in model.updateSettings(settings) }', mac_reader)
        self.assertIn('.onChange(of: settings.piperVoice) { _, _ in model.updateSettings(settings) }', mac_reader)
        # The reader names the engine it actually uses, and Piper errors stay readable.
        self.assertIn('speechEngineLabel', mac_reader)
        self.assertIn('settings.resolvedSummarySettings.ttsMode == "piper" ? "Piper Speech" : "Apple Speech"', mac_reader)
        self.assertNotIn('Text("Apple Speech")', mac_reader)
        self.assertIn('UserFacingIssueReporter.speechMessage(', mac_reader)
        # Punctuation-only lines are skipped so Piper never renders empty audio.
        self.assertIn('static func isSpeakable(_ text: String) -> Bool', mac_reader)
        self.assertIn('guard SummarySpeechParser.isSpeakable(sentences[index].text) else {', mac_reader)
        self.assertIn('guard !text.isEmpty, SummarySpeechParser.isSpeakable(text) else { return }', mac_reader)
        # Live preview renders upcoming Piper cues and starts new cues at the first word.
        self.assertIn('prefetchPiperNarration(cues: project.cues, settings: settings)', mac_preview)
        self.assertIn('let offset = elapsed > 1.5 ? elapsed : 0', mac_preview)
        self.assertIn('var profile = SummarySpeechProfile.Resolve(settings);', win_reader)
        self.assertNotIn('azure', win_reader.lower())
        # Summary playback speaks Piper and SAPI through the speech host, not a second engine process.
        self.assertIn('await SpeechService.SynthesizeAsync(host, mode, voice, sentence, path, profile.Rate, token);', win_reader)
        self.assertIn('remaining.Any(char.IsLetterOrDigit)', win_reader)
        # Piper sentences are rendered in one long-lived batch so the voice
        # model is not reloaded between summary sentences.
        win_speech = (ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/Services/SpeechService.cs').read_text()
        win_host = (ROOT/'Vidi-Studio-Windows/SpeechHost/Program.cs').read_text()
        self.assertIn('public static Task SynthesizeBatchAsync', win_speech)
        self.assertIn('command = "synthesize-batch"', win_speech)
        self.assertIn('request.Command == "synthesize-batch"', win_host)
        self.assertIn('"--json-input"', win_host)
        self.assertIn('output + ".done"', win_host)
        self.assertIn('piperBatch = SpeechService.SynthesizeBatchAsync', win_reader)
        self.assertIn('WaitForReadbackAudioAsync', win_reader)
        self.assertIn('CacheReadbackAudioAsync', win_reader)
        self.assertEqual(win_reader.count('SetState(SummaryReadbackState.Preparing);'), 1)
        # Live on-device speech includes Piper and never creates project files.
        self.assertIn('if (mode is "sapi5" or "piper")', win_live)
        self.assertIn('public void Prepare(string text)', win_live)
        self.assertIn('onDeviceNarrator.Prepare(nextCue.Text)', main_window)
        # Summary playback stops when the project changes or the video starts.
        self.assertIn('if playing { summaryReader.stop() }', mac_content)
        self.assertIn('summaryReader.stop()\n            refreshEditorShortcutActions(updateHandler: true)', mac_content)
        self.assertIn('Model.ProjectReloaded += (_, _) => { readback.Stop(); RefreshProject(); };', main_window)
        self.assertIn('if (playing && !wasPlaying) readback.Stop();', main_window)
        self.assertIn('mode == "piper" ? settings.SpeechValue("piperVoice", settings.SpeechValue("systemVoice"))', win_live)
        self.assertNotIn('preview-tts', win_live)
        self.assertNotIn('engine.RunAsync', win_live)

    def test_piper_catalog_is_shared_and_has_published_samples(self):
        mac = json.loads((ROOT/'VidiStudio Mac/VidiStudio/Assets/piper-voices.json').read_text())
        windows = json.loads((ROOT/'Vidi-Studio-Windows/Vidi Studio Windows/Assets/piper-voices.json').read_text())
        self.assertEqual(mac, windows)
        self.assertEqual(len(mac), 178)
        for voice_id, voice in mac.items():
            self.assertEqual(voice['key'], voice_id)
            self.assertIn(voice['quality'], ('x_low', 'low', 'medium', 'high'))
            model = next(path for path in voice['files'] if path.endswith('.onnx'))
            config = next(path for path in voice['files'] if path.endswith('.onnx.json'))
            self.assertEqual(model.rsplit('/', 1)[0], config.rsplit('/', 1)[0])
            self.assertTrue(voice['files'][model]['md5_digest'])
            self.assertTrue(voice['files'][config]['md5_digest'])


if __name__ == '__main__':
    unittest.main()
