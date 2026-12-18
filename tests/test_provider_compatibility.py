"""Offline storage and policy contracts. No credential or provider responses are needed."""
import copy
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'engine'))
import language_results as results
import openai_adapter
import openai_media
import processing_history as history
import provider_policy as policy


class ProviderPolicyTests(unittest.TestCase):
    def test_saved_provider_refresh_is_scoped_to_app_launch(self):
        app = ROOT / 'Vidi Studio Windows'
        launch = (app / 'Services/ProviderCatalogRefresh.cs').read_text()
        self.assertEqual((app / 'App.xaml.cs').read_text().count('ProviderCatalogRefresh.Start('), 1)
        self.assertIn('if (started) return;', launch)
        self.assertIn('Schedule(OnlineService.Gemini, settings.Get("apiKey")', launch)
        self.assertIn('Schedule(OnlineService.OpenAI, OpenAIKeyVerification.Key', launch)
        self.assertIn('if (string.IsNullOrWhiteSpace(key)) return;', launch)
        self.assertIn('network.Changed -= WhenOnline;', launch)
        self.assertIn('if (!current() || result == null) return;', launch)
        self.assertIn('gemini ? "check-api-key" : "check-openai-key"', launch)
        settings = (app / 'Views/SettingsDialog.Gemini.cs').read_text()
        self.assertIn('ApplyLaunchGeminiCatalog(false);', settings)
        self.assertNotIn('_ = CheckApiKeyAndPlanAsync();', settings)

    def test_job_reads_one_settings_snapshot_and_releases_it_on_success_and_cancel(self):
        import vidistudio_engine as engine
        previous = os.environ.get('VIDISTUDIO_CONFIG')
        try:
            with tempfile.TemporaryDirectory() as directory:
                settings = Path(directory) / 'settings.json'
                os.environ['VIDISTUDIO_CONFIG'] = str(settings)
                for cancel in (False, True):
                    settings.write_text(json.dumps({'localAIProvider': 'openai'}))
                    try:
                        with engine.project_settings_snapshot():
                            self.assertEqual(engine.config()['localAIProvider'], 'openai')
                            settings.write_text(json.dumps({'localAIProvider': policy.GEMINI}))
                            self.assertEqual(engine.config()['localAIProvider'], 'openai')
                            if cancel:
                                raise engine.ProcessingCancelled('cancel')
                    except engine.ProcessingCancelled:
                        self.assertTrue(cancel)
                    self.assertEqual(engine.config()['localAIProvider'], policy.GEMINI)
        finally:
            if previous is None:
                os.environ.pop('VIDISTUDIO_CONFIG', None)
            else:
                os.environ['VIDISTUDIO_CONFIG'] = previous

    @unittest.skipUnless(os.environ.get('VIDISTUDIO_TEST_GEMINI_CATALOG') == '1', 'Live Gemini documentation check')
    def test_live_gemini_catalog_keeps_eligible_flash_models_by_task(self):
        from model_catalog import discover_gemini_models
        requested = {'gemini-3.6-flash', 'gemini-3.5-flash-lite', 'gemini-3.1-flash-lite',
                     'gemini-3.8-flash-tts', 'gemini-2.5-flash'}
        self.assertEqual(discover_gemini_models(requested), {
            'gemini-3.6-flash': 'multimodal', 'gemini-3.5-flash-lite': 'multimodal',
            'gemini-3.8-flash-tts': 'narration'})
        cfg = copy.deepcopy(policy.DEFAULTS)
        cfg['models']['summary'] = 'gemini-3.5-flash-lite'
        self.assertEqual(policy.gemini_model(cfg, 'summary'), 'gemini-3.5-flash-lite')
        cfg['models']['tts_audio'] = 'gemini-3.5-flash-lite'
        with self.assertRaises(ValueError):
            policy.gemini_model(cfg, 'tts_audio')

    @unittest.skipUnless(os.environ.get('VIDISTUDIO_TEST_OPENAI_CATALOG') == '1', 'Live OpenAI documentation check')
    def test_live_video_catalog_requires_public_task_support(self):
        # Read the public model cards directly. No project, credentials or inference.
        known_video = policy.DEFAULTS['openAIModels']['summary']
        speech = policy.DEFAULTS['openAIModels']['transcript']
        result = openai_adapter.discover_video_models({known_video, speech})
        self.assertEqual(set(result), set(openai_adapter.VIDEO_TASKS))
        for models in result.values():
            self.assertEqual(models, [known_video])
        self.assertEqual(openai_adapter.discover_video_models({speech}), {})

    def test_quality_profiles_replace_all_custom_analysis_choices(self):
        import vidistudio_engine as engine
        from unittest.mock import patch
        custom = dict(policy.DEFAULTS['openAIModels'], screen_text='gpt-6.3-astra', text_rewrite='gpt-6.1-terra')
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'settings.json'
            with patch.dict(os.environ, VIDISTUDIO_CONFIG=str(path)):
                for profile, text_model, reasoning, detail in [
                    ('lower', 'gpt-6.1-terra', 'low', 'low'),
                    ('balanced', 'gpt-6.2-sol', 'medium', 'low'),
                    ('higher', 'gpt-6.3-astra', 'high', 'medium'),
                    ('custom', None, 'low', 'high')
                ]:
                    with self.subTest(profile=profile):
                        stored = custom if profile == 'custom' else dict.fromkeys(custom, 'stale')
                        path.write_text(json.dumps(dict(openAIProfile=profile, openAIModels=stored,
                            openAIReasoning='low', openAIDetail='high', openAISpeechModel='gpt-realtime-2.1')))
                        settings = engine.config()
                        expected = custom if profile == 'custom' else dict(
                            transcript='gpt-transcribe', local_video='gpt-6.3-astra', summary='gpt-6.3-astra',
                            audio_descriptions='gpt-6.3-astra', screen_text=text_model, text_rewrite=text_model)
                        self.assertEqual(settings['openAIModels'], expected)
                        self.assertEqual(settings['openAIReasoning'], reasoning)
                        self.assertEqual(settings['openAIDetail'], detail)
                        self.assertEqual(settings['openAISpeechModel'], 'gpt-realtime-2.1')
                        for task, model in expected.items():
                            self.assertIn(model, policy.CATALOG['models'][task])

    def test_defaults_overrides_and_project_boundary(self):
        local = dict(sourceType='upload', source='source/local.mp4')
        other_sources = [None, {}, dict(sourceType='youtube'), dict(sourceType='youtube', source='local.mp4',
                         audioSources=dict(transcription='imported'), youtubePlaybackVideo=dict(path='copy.mp4')),
                         dict(local, cloudVideo={'bucket': 'original'}), dict(local, youtubeURL='https://youtu.be/12345678901'),
                         dict(local, youtubeVideoID='12345678901'), dict(local, _exportView=True)]
        mixed = dict(localAIProvider='openai', localProviderOverrides={'transcript': policy.GEMINI,
                     'text_rewrite': policy.GEMINI, 'summary': 'default'})
        for task in (*policy.TASKS, *policy.ALIASES):
            self.assertEqual(policy.provider({}, task, local), policy.GEMINI)
            for project in other_sources:
                with self.subTest(task=task, source=(project or {}).get('sourceType')):
                    self.assertEqual(policy.provider(mixed, task, project), policy.GEMINI)
        for command in ('transcribe', 'reanalyze-transcript-segment', 'align-imported-text', 'rewrite-cue', 'translate-results'):
            self.assertEqual(policy.provider(mixed, command, local), policy.GEMINI)
        for command in ('generate-summary', 'generate-ad-cues', 'reanalyze-segment', 'capture-frame'):
            self.assertEqual(policy.provider(mixed, command, local), policy.OPENAI)
        with self.assertRaisesRegex(ValueError, 'provider'):
            policy.provider(dict(localAIProvider='unknown'), 'transcript', local)

    def test_closed_before_access_to_credentials_media_or_remote_calls(self):
        cfg = dict(localAIProvider='openai', openAIKeyValid=False)
        remote = dict(sourceType='youtube', source='local.mp4', youtubePlaybackVideo={'path':'copy.mp4'})
        with self.assertRaisesRegex(ValueError, 'only available for local'):
            openai_adapter.Client(cfg, 'transcript', remote, None)
        with self.assertRaisesRegex(ValueError, 'requires a local'):
            openai_media.Video(None, remote, None)
        with self.assertRaisesRegex(openai_adapter.OpenAIError, 'Check your OpenAI'):
            openai_adapter.Client(cfg, 'summary', dict(sourceType='upload'), None)
        with self.assertRaisesRegex(ValueError, 'Unsupported'):
            openai_adapter.request('https://example.invalid/')

    def test_optional_narration_is_source_specific_and_cannot_change_analysis(self):
        cfg = dict(ttsMode='openai', openAIVoice='marin', localAIProvider=policy.GEMINI)
        remote = dict(sourceType='youtube')
        with self.assertRaisesRegex(ValueError, 'YouTube narration'):
            policy.speech_settings(cfg, remote)
        cfg['youtubeNarration'] = dict(ttsMode='openai', openAIVoice='cedar', localAIProvider='openai',
                                       openAIKeyValid=True, models={'summary':'override'})
        original = copy.deepcopy(cfg)
        youtube = policy.speech_settings(cfg, remote)
        self.assertEqual(youtube['openAIVoice'], 'cedar')
        self.assertEqual(youtube['localAIProvider'], policy.GEMINI)
        self.assertNotIn('models', youtube)
        self.assertNotIn('openAIKeyValid', youtube)
        self.assertEqual(policy.speech_settings(cfg, dict(sourceType='upload'))['openAIVoice'], 'marin')
        self.assertEqual(original, cfg)

    def test_catalog_does_not_offer_retired_or_unavailable_models(self):
        catalog = policy.CATALOG
        self.assertIn(policy.DEFAULTS['openAIVoice'], catalog['voices'])
        for task, choices in catalog['models'].items():
            choice = policy.openai_model({}, task, set(choices))
            self.assertIn(choice, choices)
            self.assertTrue(set(choices).isdisjoint({'whisper-1','tts-1','tts-1-hd',
                                                    'gpt-4o-mini-tts','gpt-4o-transcribe','gpt-4o-mini-transcribe'}))
            with self.assertRaisesRegex(ValueError, 'unavailable'):
                policy.openai_model({}, task, set(choices) - {choice})
        retired = dict(openAIModels={'summary':'gpt-4o'})
        with self.assertRaisesRegex(ValueError, 'unavailable'):
            policy.openai_model(retired, 'summary', {'gpt-4o', *catalog['models']['summary']})

    def test_model_errors_are_classified_and_shared_errors_do_not_assume_gemini(self):
        from unittest.mock import patch
        import output_languages
        import parity

        with patch.object(openai_adapter, 'available_models', return_value=set()):
            with self.assertRaises(openai_adapter.OpenAIError) as failure:
                openai_adapter.selected({}, 'summary')
        self.assertEqual(failure.exception.status, 'unavailable')
        with self.assertRaisesRegex(ValueError, 'The model did not return a finished summary'):
            parity.final_summary('partial answer')
        with self.assertRaisesRegex(ValueError, 'Settings > AI'):
            output_languages.selected({'outputLanguages': {'summary': 'bad-code'}}, 'summary')

    def test_packaged_key_check_never_uses_a_key_from_settings_or_model_cache(self):
        command = ([os.environ['VIDISTUDIO_TEST_ENGINE']] if os.environ.get('VIDISTUDIO_TEST_ENGINE')
                   else [sys.executable, ROOT/'engine/vidistudio_engine.py'])
        env = {k:v for k,v in os.environ.items() if not k.startswith('VIDISTUDIO_') and not k.endswith('_KEY')}
        with tempfile.TemporaryDirectory() as work:
            settings = Path(work)/'config.json'
            doc = dict(openAIKey='ignored-file-value', openAIKeyValid=True, openAIModelIDs=['gpt-transcribe'])
            settings.write_text(json.dumps(doc))
            env['VIDISTUDIO_CONFIG'] = str(settings)
            result = subprocess.run([*command, 'check-openai-key'], env=env, capture_output=True, timeout=60, check=True)
            self.assertNotIn(b'ignored-file-value', result.stdout + result.stderr)
            event = json.loads(result.stdout.splitlines()[-1])
            self.assertEqual(event['keyStatus'], 'missing')
            self.assertNotIn('keyValid', event)
            self.assertEqual(json.loads(settings.read_text()), doc)

            # An actual command must deliver provider metadata to the native
            # error handler even if Gemini credentials are configured too.
            settings.write_text(json.dumps(dict(ttsMode='openai', openAIKeyValid=False)))
            output = Path(work)/'sample.wav'
            preview = subprocess.run([*command, 'preview-tts', '--text', 'Sample', '--output', output],
                                     env=env, capture_output=True, timeout=60)
            self.assertNotEqual(preview.returncode, 0)
            failure = json.loads(preview.stdout.splitlines()[-1])
            self.assertEqual(failure['provider'], 'openai')
            self.assertIn(failure['keyStatus'], ('missing', 'unchecked'))
            self.assertEqual(failure['aiFailureKind'], 'openai-' + failure['keyStatus'])
            self.assertFalse(output.exists())


class EarlierVersionTests(unittest.TestCase):
    def setUp(self):
        self.project = dict(id='original', schemaVersion=2, selectedLanguage='auto',
                            transcript=[dict(id='a',start=0,end=1,text='One'),dict(id='b',start=2,end=3,text='Two')],
                            summary='Summary', cues=[dict(id='c',start=4,end=6,text='Cue',
                            audio='audio-description/old.mp3',audioSettings='gemini|Kore|historical-voice-model')])
        results.migrate(self.project)
        self.t = results.active(self.project,'transcript')
        self.d = results.active(self.project,'descriptions')

    def test_older_project_labels_survive_reload_without_changing_ids_assets_or_text(self):
        for kind in ('transcript','summary','descriptions'):
            self.assertEqual(results.active(self.project,kind)['aiProcessing']['text'],
                             dict(provider=policy.GEMINI, source='legacy'))
        self.assertEqual(self.d['aiProcessing']['narration'], dict(provider=policy.GEMINI,source='legacy',
                                                                  voice='Kore',model='historical-voice-model'))
        again = json.loads(json.dumps(self.project))
        results.migrate(again)
        self.assertEqual(again,self.project)

    def test_incomplete_label_and_assignment_reset_keep_original_model(self):
        saved = self.t['aiProcessing']['text'] = dict(model='historical-model', returnedModel='original-version',
                                                       customDetail='retain this')
        results.migrate(self.project)
        self.assertEqual(saved['provider'],policy.GEMINI)
        before = copy.deepcopy(self.project)
        results.assign_ai_provider(self.project,self.t['id'],'text','openai')
        self.assertNotIn('model',self.t['aiProcessing']['text'])
        results.migrate(self.project)
        results.assign_ai_provider(self.project,self.t['id'],'text','unknown')
        self.assertEqual(before,self.project)

    def test_edit_and_pre_history_undo_restore_exact_version_and_row_label(self):
        self.t['aiProcessing']['text'] = dict(provider='vertex-ai',source='recorded',model='original',
                                               returnedModel='original-version',customDetail='stored')
        earlier = copy.deepcopy(self.t)
        self.project['transcript'][0]['text'] = 'Edited'
        history.edit(self.project, results.active, results.payload, results.record, 'save-segments')
        self.assertEqual(self.t['aiProcessing']['text']['provider'],'mixed')
        edited = copy.deepcopy(self.t['payload'])
        self.t['payload'] = earlier['payload']
        history.restore(self.t)
        self.assertEqual(self.t['aiProcessing'],earlier['aiProcessing'])
        for row in self.t['payload']['transcript']:
            for channel in ('text','timing'):
                step = self.t['processingSteps'][row['processing'][channel]]
                self.assertEqual((step['provider'],step['model']),('vertex-ai','original'))
        self.t['payload'] = edited
        history.restore(self.t)
        self.assertEqual(self.t['aiProcessing']['text']['provider'],'mixed')

    def test_only_earlier_unattributed_analysis_defaults_to_gemini(self):
        for origin in ('manual','imported','imported_modified'):
            p = dict(id=origin,summary='Summary', summaryOrigin=origin, transcript=[dict(text='Text',origin=origin)],
                     cues=[dict(text='Description',origin=origin,audio='voice.wav',audioOrigin='imported')])
            results.migrate(p)
            self.assertTrue(all('aiProcessing' not in r for r in p['languageResults']))
        for label in ('openai','gemini-developer','vertex-ai','vertex-express','vidi'):
            assigned = dict(provider=label,model='saved-model',source='recorded')
            self.t['aiProcessing']['text'] = copy.deepcopy(assigned)
            results.migrate(self.project)
            self.assertEqual(self.t['aiProcessing']['text'],assigned)
        self.t.pop('aiProcessing')
        self.t['processingHistoryVersion'] = 1
        results.migrate(self.project)
        self.assertNotIn('aiProcessing',self.t)

    def test_empty_generated_result_and_archived_source_do_not_lose_contributors(self):
        self.t['payload']['transcript'] = []
        self.t['payload']['transcriptGenerated'] = True
        fact = history.evidence('openai','gpt-transcribe')
        fact['timing'] = history.evidence('openai','gpt-6.3-astra')
        history.apply(self.t, None, 'transcribe',fact)
        self.assertEqual(self.t['aiProcessing']['text']['provider'],'openai')
        facts = history.input_facts(self.project,{'transcript':self.t['id']})
        self.assertEqual([item['model'] for item in facts['transcript']['contributors']],['gpt-transcribe','gpt-6.3-astra'])
        results.migrate(self.project)
        self.assertEqual(self.t['aiProcessing']['text']['provider'],'openai')
