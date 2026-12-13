"""Behavioral regressions for portable language results and safe alternatives."""
import copy
import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'engine'))
import language_results as lr


class LanguageResultsTests(unittest.TestCase):
    def setUp(self):
        self.p = dict(id='project', schemaVersion=2, name='Example', duration=10,
                      transcript=[dict(id='t', start=0, end=1, text='Original')],
                      summary='Original summary', cues=[dict(id='a', start=2, end=4, text='Scene', audio='audio-description/old.mp3')],
                      exports=['exports/old.txt'], undoStack=[[dict(audio='audio-description/history.mp3')]])
        lr.migrate(self.p)
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.core = SimpleNamespace(atomic_json=lambda path, value: path.write_text(json.dumps(value)),
                                    save=lambda root, value: lr.checkpoint(root, value, self.core.atomic_json) or self.core.atomic_json(root/'project.json', value),
                                    emit=lambda *a, **k: None)

    def args(self, command, **kwargs):
        return SimpleNamespace(command=command, replace_existing=False, source_transcript_id=None,
                               source_summary_id=None, **kwargs)

    def test_assign_ai_provider_changes_only_selected_legacy_result_metadata(self):
        legacy_id = lr.active(self.p, 'transcript')['id']
        before = copy.deepcopy(self.p)
        lr.run(self.args('assign-result-ai-provider', result_id=legacy_id, ai_task='text', ai_provider='gemini-developer'),
               self.root, self.p, self.core, lambda *_: self.fail('Assignment must not run AI.'))
        recorded = json.loads((self.root / 'project.json').read_text())
        info = lr.find(recorded, legacy_id)['aiProcessing']
        original = lr.find(before, legacy_id)['aiProcessing']
        self.assertEqual(original['text'], {'provider': 'gemini-developer', 'source': 'legacy'})
        self.assertEqual(info, {'text': {'provider': 'gemini-developer', 'source': 'assigned'}})
        lr.find(recorded, legacy_id)['aiProcessing'] = original
        self.assertEqual(recorded, before)
        lr.assign_ai_provider(self.p, legacy_id, 'text', 'unknown')
        self.assertEqual(self.p, before)

    def test_provider_is_saved_with_new_text_version_and_cannot_replace_recorded_provenance(self):
        previous = copy.deepcopy(lr.active(self.p, 'summary'))
        def generate(args, root, working):
            lr.note_ai_provider('gemini-developer')
            working['summary'] = 'Summary from Gemini Developer API'
        lr.produce(self.args('generate-summary'), self.root, self.p, self.core, generate)
        result = lr.active(self.p, 'summary')
        self.assertEqual(result['aiProcessing']['text'], {'provider': 'gemini-developer', 'source': 'recorded'})
        self.assertEqual(lr.find(self.p, previous['id']), previous)
        with self.assertRaisesRegex(ValueError, 'already has a recorded AI provider'):
            lr.assign_ai_provider(self.p, result['id'], 'text', 'gemini-developer')
        copy_request = dict(sourceLanguage='auto', targetLanguage='hi', kinds=['summary'])
        lr.copy_results(self.p, copy_request)
        self.assertEqual(lr.active(self.p, 'summary', 'hi')['aiProcessing'], result['aiProcessing'])
        def translate(sources, source, target):
            lr.note_ai_provider('vidi')
            sources[0][2]['summary'] = 'Translated summary'
        lr.copy_results(self.p, copy_request, translate)
        self.assertEqual(lr.active(self.p, 'summary', 'hi')['aiProcessing']['text']['provider'], 'vidi')

    def test_narration_records_own_provider_without_relabeling_description_text(self):
        previous = lr.active(self.p, 'descriptions')
        lr.assign_ai_provider(self.p, previous['id'], 'text', 'gemini-developer')
        def narrate(args, root, working):
            lr.note_ai_provider('vidi')
            working['cues'][0]['audio'] = 'audio-description/new.wav'
        lr.produce(self.args('synthesize-tts'), self.root, self.p, self.core, narrate)
        result = lr.active(self.p, 'descriptions')
        self.assertEqual(result['aiProcessing'], {
            'text': {'provider': 'gemini-developer', 'source': 'assigned'},
            'narration': {'provider': 'vidi', 'source': 'recorded'},
        })
        self.assertEqual(previous['aiProcessing']['narration'],
                         {'provider': 'gemini-developer', 'source': 'legacy'})

    def test_copy_all_creates_independent_versions_and_preserves_source(self):
        before = copy.deepcopy(self.p)
        ids = lr.copy_results(self.p, dict(sourceLanguage='auto', targetLanguage='hi', kinds=['transcript', 'summary', 'descriptions']))
        self.assertEqual(len(ids), 3)
        self.assertEqual(self.p['selectedLanguage'], 'auto')
        for kind in ('transcript', 'summary', 'descriptions'):
            self.assertEqual(lr.active(self.p, kind, 'auto'), lr.active(before, kind, 'auto'))
            new = lr.active(self.p, kind, 'hi')
            self.assertEqual(new['payload'], lr.active(before, kind, 'auto')['payload'])
            self.assertNotEqual(new['id'], lr.active(before, kind, 'auto')['id'])
        lr.active(self.p, 'transcript', 'hi')['payload']['transcript'][0]['text'] = 'Edited copy'
        self.assertEqual(lr.active(self.p, 'transcript', 'auto')['payload']['transcript'][0]['text'], 'Original')
        self.assertIn('audio-description/history.mp3', lr.referenced_paths(self.p))

    def test_copy_to_existing_language_keeps_all_previous_versions(self):
        previous = copy.deepcopy(lr.active(self.p, 'summary'))
        for code in ('hi', 'hi'):
            lr.copy_results(self.p, dict(sourceLanguage='auto', targetLanguage=code, kinds=['summary']))
        self.assertEqual(lr.find(self.p, previous['id']), previous)
        self.assertEqual(lr.active(self.p, 'summary', 'auto')['version'], 1)
        self.assertEqual(lr.active(self.p, 'summary', 'hi')['version'], 2)
        self.assertEqual(len([r for r in self.p['languageResults'] if r['kind'] == 'summary']), 3)

    def test_same_language_copy_and_translation_preserve_every_result_and_skip_translator(self):
        from unittest.mock import Mock
        lr.copy_results(self.p, dict(sourceLanguage='auto', targetLanguage='en', kinds=['transcript', 'summary', 'descriptions']))
        before = copy.deepcopy(self.p)
        for code in ('auto', 'en'):
            for translating in (False, True):
                translator = Mock() if translating else None
                request = dict(sourceLanguage=code, targetLanguage=code, kinds=['transcript', 'summary', 'descriptions'])
                with self.subTest(code=code, translating=translating), self.assertRaises(ValueError):
                    lr.copy_results(self.p, request, translator=translator)
                self.assertEqual(self.p, before)
                if translator is not None: translator.assert_not_called()

    def test_copy_selected_segments_retains_timing_audio_without_unselected_history(self):
        self.p['cues'].append(dict(id='b', start=6, end=8, text='Other'))
        lr.capture(self.p)
        lr.copy_results(self.p, dict(sourceLanguage='auto', targetLanguage='en', kinds=['descriptions'], segmentIDs={'descriptions': ['a']}))
        new = lr.active(self.p, 'descriptions', 'en')['payload']
        self.assertEqual(new['cues'], [self.p['cues'][0]])
        self.assertNotIn('undoStack', new)
        self.assertEqual(len(self.p['cues']), 2)

    def test_copy_rejects_invalid_sources_without_partial_changes(self):
        for overrides in (dict(targetLanguage='unsupported'), dict(kinds=['summary', 'adAudio']),
                          dict(segmentIDs={'transcript': ['missing']}), dict(resultIDs={'summary': 'missing'}),
                          dict(sourceLanguage='hi'), dict(kinds=[]), dict(kinds=['summary', 'summary'])):
            with self.subTest(overrides=overrides):
                before = copy.deepcopy(self.p)
                request = dict(sourceLanguage='auto', targetLanguage='en', kinds=['summary', 'transcript'])
                request.update(overrides)
                with self.assertRaises(ValueError): lr.copy_results(self.p, request)
                self.assertEqual(before, self.p)

    def test_copy_explicit_saved_version_and_reject_draft_or_wrong_language(self):
        original = lr.active(self.p, 'summary')['id']
        latest = lr.record(self.p, 'summary', 'auto', dict(summary='Later'))
        self.p['languageResults'].append(latest)
        self.p['activeResultIDs']['auto']['summary'] = latest['id']
        lr.project(self.p)
        request = dict(sourceLanguage='auto', targetLanguage='en', kinds=['summary'], resultIDs={'summary': original})
        lr.copy_results(self.p, request)
        self.assertEqual(lr.active(self.p, 'summary', 'en')['payload']['summary'], 'Original summary')
        for changes in (dict(state='draft'), dict(state='saved', language='hi')):
            lr.find(self.p, original).update(changes)
            before = copy.deepcopy(self.p)
            with self.assertRaises(ValueError): lr.copy_results(self.p, request)
            self.assertEqual(self.p, before)

    def test_copy_command_saves_and_reopens_without_ai(self):
        self.core.local = lambda root, relative: (root / relative).resolve()
        self.core.cleanup_project_storage = lambda root, project: None
        request = self.root / 'copy.json'
        request.write_text(json.dumps(dict(sourceLanguage='auto', targetLanguage='en', kinds=['summary'])))
        lr.run(self.args('copy-results', input=request, language=None), self.root, self.p, self.core,
               lambda *args: self.fail('Copy must not dispatch an AI or media operation'))
        reopened = json.loads((self.root / 'project.json').read_text())
        self.assertEqual(lr.active(reopened, 'summary', 'en')['payload']['summary'], 'Original summary')
        self.assertEqual(lr.active(reopened, 'summary', 'auto')['payload']['summary'], 'Original summary')

    def test_migration_is_idempotent_and_keeps_history(self):
        first = copy.deepcopy(self.p)
        lr.migrate(self.p)
        self.assertEqual(first, self.p)
        self.assertEqual(self.p['schemaVersion'], 3)
        self.assertIn('audio-description/history.mp3', lr.referenced_paths(self.p))

    def test_completed_generation_selects_new_result_and_preserves_previous_versions(self):
        commands = ('transcribe', 'generate-summary', 'generate-ad-cues',
                    'reanalyze-transcript-segment', 'reanalyze-segment', 'rewrite-cue')
        for command in commands:
            for code in ('auto', 'hi'):
                with self.subTest(command=command, language=code):
                    p = copy.deepcopy(self.p)
                    kind = lr.PRODUCERS[command][0]
                    if code != 'auto':
                        lr.copy_results(p, dict(sourceLanguage='auto', targetLanguage=code, kinds=[kind]))
                    previous = copy.deepcopy(p['languageResults'])
                    selections = copy.deepcopy(p['activeResultIDs'])
                    field = lr.PRIMARY[kind]
                    value = 'New summary' if kind == 'summary' else [dict(id='new', start=5, end=6, text='New segment')]
                    events = []
                    core = copy.copy(self.core)
                    core.emit = lambda message, **data: events.append(data)
                    def generate(args, root, working):
                        # Intermediate checkpoints must not change the selection.
                        working[field] = copy.deepcopy(value)
                        core.save(root, working)
                        self.assertEqual(p['activeResultIDs'], selections)
                    made = lr.produce(self.args(command, language=code), self.root, p, core, generate)
                    result = lr.find(p, made[kind])
                    self.assertEqual(result['state'], 'saved')
                    self.assertIsNone(result['replacesResultID'])
                    self.assertEqual(result['payload'][field], value)
                    self.assertEqual(lr.active(p, kind, code)['id'], result['id'])
                    self.assertEqual(p['languageResults'][:-1], previous)
                    selections.setdefault(code, {})[kind] = result['id']
                    self.assertEqual(p['activeResultIDs'], selections)
                    self.assertEqual(p['selectedLanguage'], 'auto')
                    self.assertEqual(p['sectionLanguages'], self.p['sectionLanguages'])
                    self.assertEqual(p[field], value if code == 'auto' else self.p[field])
                    self.assertFalse(events[-1]['reviewRequired'])
                    reopened = json.loads((self.root / 'project.json').read_text())
                    lr.project(reopened)
                    self.assertEqual(lr.active(reopened, kind, code)['id'], result['id'])
                    self.assertEqual(reopened[field], p[field])
                    # Selecting the older version still restores the older content.
                    old = next(r for r in previous if r['language'] == code and r['kind'] == kind)
                    reopened['selectedLanguage'] = code
                    reopened['activeResultIDs'][code][kind] = old['id']
                    lr.project(reopened)
                    self.assertEqual(reopened[field], old['payload'][field])

    def test_failed_or_cancelled_generation_keeps_selection_in_every_section(self):
        for command in ('transcribe', 'generate-summary', 'generate-ad-cues',
                        'reanalyze-transcript-segment', 'reanalyze-segment', 'rewrite-cue'):
            for error in (ValueError('Unavailable'), KeyboardInterrupt()):
                with self.subTest(command=command, error=type(error).__name__):
                    p = copy.deepcopy(self.p)
                    previous = copy.deepcopy(p['languageResults'])
                    selections = copy.deepcopy(p['activeResultIDs'])
                    kind = lr.PRODUCERS[command][0]
                    field = lr.PRIMARY[kind]
                    def fail(args, root, working):
                        working[field] = 'Partial' if kind == 'summary' else [dict(id='partial', text='Partial')]
                        self.core.save(root, working)
                        raise error
                    with self.assertRaises(type(error)):
                        lr.produce(self.args(command), self.root, p, self.core, fail)
                    self.assertEqual(p['activeResultIDs'], selections)
                    self.assertEqual(p['languageResults'][:-1], previous)
                    self.assertEqual(p[field], self.p[field])
                    self.assertEqual(p['languageResults'][-1]['state'], 'draft')
                    reopened = json.loads((self.root / 'project.json').read_text())
                    lr.project(reopened)
                    self.assertEqual(reopened[field], self.p[field])

    def test_new_language_is_saved_without_changing_auto(self):
        self.p['selectedLanguage'] = 'hi'; lr.project(self.p)
        ids = lr.produce(self.args('generate-summary'), self.root, self.p, self.core,
                         lambda args, root, p: p.update(summary='Hindi'))
        self.assertEqual(lr.find(self.p, ids['summary'])['state'], 'saved')
        self.assertEqual(self.p['summary'], 'Hindi')
        self.p['selectedLanguage'] = 'auto'; lr.project(self.p)
        self.assertEqual(self.p['summary'], 'Original summary')

    def test_narration_regeneration_activates_audio_and_preserves_previous_result(self):
        for flags in ({'segment': 'b'}, {'changed': True}, {'regenerate_all': True}):
            with self.subTest(flags=flags):
                p = copy.deepcopy(self.p)
                p['cues'].append(dict(id='b', start=5, end=7, text='Edited title', audioError='Old fit error'))
                lr.capture(p)
                previous = copy.deepcopy(lr.active(p, 'descriptions'))
                def generate(args, root, working):
                    cue = working['cues'][1]
                    cue.update(audio='audio-description/new.mp3', audioText=cue['text'],
                               audioDuration=1.5, audioStart=5, audioEnd=7)
                    cue.pop('audioError', None)
                    self.core.save(root, working)
                made = lr.produce(self.args('synthesize-tts', **flags), self.root, p, self.core, generate)
                current = lr.active(p, 'descriptions')
                self.assertEqual(current['id'], made['descriptions'])
                self.assertEqual(current['state'], 'saved')
                self.assertEqual(lr.find(p, previous['id']), previous)
                self.assertEqual(p['cues'][1]['audio'], 'audio-description/new.mp3')
                self.assertNotIn('audioError', p['cues'][1])
                reopened = json.loads((self.root/'project.json').read_text())
                lr.project(reopened)
                self.assertEqual(reopened['cues'], p['cues'])

    def test_partial_narration_run_activates_successes_and_remaining_issues(self):
        previous = copy.deepcopy(lr.active(self.p, 'descriptions'))
        def generate(args, root, working):
            working['cues'][0].update(audio='audio-description/new.mp3', audioText='Scene')
            working['cues'].append(dict(id='b', start=5, end=7, text='Long text', audioError='Does not fit'))
            self.core.save(root, working)
        lr.produce(self.args('synthesize-tts'), self.root, self.p, self.core, generate)
        self.assertEqual(self.p['cues'][0]['audio'], 'audio-description/new.mp3')
        self.assertEqual(self.p['cues'][1]['audioError'], 'Does not fit')
        self.assertEqual(lr.active(self.p, 'descriptions')['state'], 'saved')
        self.assertEqual(lr.find(self.p, previous['id']), previous)

    def test_interrupted_narration_keeps_selected_audio_and_recoverable_draft(self):
        previous = copy.deepcopy(lr.active(self.p, 'descriptions'))
        def interrupt(args, root, working):
            working['cues'][0]['audio'] = 'audio-description/partial.mp3'
            self.core.save(root, working)
            raise KeyboardInterrupt()
        with self.assertRaises(KeyboardInterrupt):
            lr.produce(self.args('synthesize-tts'), self.root, self.p, self.core, interrupt)
        self.assertEqual(lr.active(self.p, 'descriptions'), previous)
        draft = next(r for r in self.p['languageResults'] if r['state'] == 'draft')
        self.assertEqual(draft['payload']['cues'][0]['audio'], 'audio-description/partial.mp3')

    def test_generation_failure_never_changes_saved_result(self):
        def fail(args, root, p):
            p['summary'] = 'Partial'; self.core.save(root, p)
            raise ValueError('Unavailable')
        with self.assertRaises(ValueError):
            lr.produce(self.args('generate-summary'), self.root, self.p, self.core, fail)
        self.assertEqual(self.p['summary'], 'Original summary')
        self.assertEqual(len([r for r in self.p['languageResults'] if r['state'] == 'draft']), 1)

    def test_delete_one_result_preserves_other_language_and_audio(self):
        base = lr.active(self.p, 'descriptions')
        other = lr.record(self.p, 'descriptions', 'hi', copy.deepcopy(base['payload']))
        self.p['languageResults'].append(other)
        lr.delete(self.p, dict(resultIDs=[base['id']], components=['descriptions']))
        self.assertEqual(lr.find(self.p, other['id'])['language'], 'hi')
        self.assertIn('audio-description/old.mp3', lr.referenced_paths(self.p))
        self.assertEqual(self.p['cues'], [])

    def test_default_migration_and_language_validation(self):
        self.assertEqual(lr.default_language(dict(outputLanguages=dict(transcript='hi', summary='hi', audio_descriptions='hi'))), 'hi')
        self.assertEqual(lr.default_language(dict(outputLanguages=dict(transcript='hi'))), 'auto')
        with self.assertRaises(ValueError): lr.language('all')

    def test_generation_restores_operation_language_environment(self):
        with patch.dict(os.environ, {'VIDISTUDIO_OUTPUT_LANGUAGE': 'fr'}):
            self.p['sectionLanguages']['summary'] = 'hi'
            def generate(args, root, p):
                self.assertEqual(os.environ['VIDISTUDIO_OUTPUT_LANGUAGE'], 'hi')
                p['summary'] = 'Hindi'
            lr.produce(self.args('generate-summary'), self.root, self.p, self.core, generate)
            self.assertEqual(os.environ['VIDISTUDIO_OUTPUT_LANGUAGE'], 'fr')

    def test_generation_target_does_not_retarget_view_or_edit_history(self):
        self.p['sectionLanguages']['summary'] = 'hi'
        made = lr.produce(self.args('generate-summary'), self.root, self.p, self.core,
            lambda args, root, p: p.update(summary='Hindi alternative'))
        self.assertEqual(self.p['summary'], 'Original summary')
        self.p['summary'] = 'Edited viewed Auto summary'
        lr.capture(self.p)
        self.assertEqual(lr.active(self.p, 'summary')['payload']['summary'], 'Edited viewed Auto summary')
        self.assertEqual(lr.find(self.p, made['summary'])['payload']['summary'], 'Hindi alternative')

    def test_older_schema3_projection_does_not_overwrite_view_language(self):
        p = copy.deepcopy(self.p)
        hi = lr.record(p, 'summary', 'hi', dict(summary='Hindi saved text'))
        p['languageResults'].append(hi)
        p['sectionLanguages']['summary'] = 'hi'
        p['summary'] = 'Hindi saved text'  # Projection from the previous section-target behavior.
        p.pop('languageViewVersion', None)
        lr.migrate(p); lr.capture(p)
        self.assertEqual(p['summary'], 'Original summary')
        self.assertEqual(lr.active(p, 'summary')['payload']['summary'], 'Original summary')
        self.assertEqual(lr.find(p, hi['id'])['payload']['summary'], 'Hindi saved text')
        before = copy.deepcopy(p); lr.migrate(p)
        self.assertEqual(before, p)

    def test_language_folders_move_files_and_web_assets_without_overwrite(self):
        self.core.local = lambda root, relative: (root/relative).resolve()
        (self.root/'exports').mkdir()
        (self.root/'exports/old.txt').write_text('old')
        (self.root/'exports/hi').mkdir()
        (self.root/'exports/hi/old.txt').write_text('retained')
        (self.root/'exports/web/video').mkdir(parents=True)
        (self.root/'exports/web/index.m3u8').write_text('video/stream.m3u8')
        (self.root/'exports/web/video/stream.m3u8').write_text('media')
        self.p['exports'].append('exports/web')
        self.p['exportResults'] = {'exports/old.txt': dict(language='hi'), 'exports/web': dict(language='hi')}
        self.p['exportMediaInfo'] = {'exports/old.txt': dict(duration=2)}
        self.p['exportAudioSources'] = {'exports/old.txt': dict(origin='original')}
        lr.organize_exports(self.root, self.p, self.core)
        self.assertEqual((self.root/'exports/hi/old.txt').read_text(), 'retained')
        self.assertIn('exports/hi/old.txt', self.p['exports'])
        self.assertEqual((self.root/'exports/hi/old (2).txt').read_text(), 'old')
        self.assertEqual((self.root/'exports/hi/web/index.m3u8').read_text(), 'video/stream.m3u8')
        self.assertTrue((self.root/'exports/hi/web/video/stream.m3u8').is_file())
        self.assertIn('exports/hi/old (2).txt', self.p['exportResults'])
        self.assertIn('exports/hi/old (2).txt', self.p['exportMediaInfo'])
        self.assertIn('exports/hi/old (2).txt', self.p['exportAudioSources'])
        before = copy.deepcopy(self.p); lr.organize_exports(self.root, self.p, self.core)
        self.assertEqual(before, self.p)

    def test_export_move_recovers_after_rename_before_manifest_save(self):
        self.core.local = lambda root, relative: (root/relative).resolve()
        (self.root/'exports/auto').mkdir(parents=True)
        (self.root/'exports/auto/old.txt').write_text('kept')
        (self.root/'exports/.language-folders.json').write_text(json.dumps({'exports/old.txt': 'exports/auto/old.txt'}))
        lr.organize_exports(self.root, self.p, self.core, recover_only=True)
        self.assertEqual(self.p['exports'], ['exports/auto/old.txt'])
        self.assertFalse((self.root/'exports/.language-folders.json').exists())

    def test_cleanup_preserves_nested_exports_and_all_web_package_assets(self):
        import vidistudio_engine as engine
        (self.root/'exports/hi/web/video').mkdir(parents=True)
        (self.root/'exports/hi/keep.mp4').write_bytes(b'kept')
        (self.root/'exports/hi/web/video/media.ts').write_bytes(b'kept media')
        (self.root/'exports/hi/orphan.tmp').write_bytes(b'orphan')
        project = dict(id='nested', schemaVersion=2, source='', transcript=[], summary='', cues=[], thumbnails=[], exports=['exports/hi/keep.mp4', 'exports/hi/web'])
        engine.cleanup_project_storage(self.root, project)
        self.assertTrue((self.root/'exports/hi/keep.mp4').is_file())
        self.assertTrue((self.root/'exports/hi/web/video/media.ts').is_file())
        self.assertFalse((self.root/'exports/hi/orphan.tmp').exists())

    def test_combined_imported_audio_export_remains_tracked(self):
        self.core.local = lambda root, relative: (root/relative).resolve()
        self.core.cleanup_project_storage = lambda root, project: None
        args = self.args('combine-imported-audio', language=None)
        def combine(args, root, project):
            project['exports'].append('exports/auto/combined.mp4')
        lr.run(args, self.root, self.p, self.core, combine)
        self.assertIn('exports/auto/combined.mp4', self.p['exports'])

    def test_export_move_journal_cannot_move_project_source_files(self):
        self.core.local = lambda root, relative: (root/relative).resolve()
        (self.root/'exports').mkdir()
        (self.root/'source').mkdir()
        source = self.root/'source/video.mp4'; source.write_bytes(b'original')
        (self.root/'exports/.language-folders.json').write_text(json.dumps({'exports/../source/video.mp4': 'exports/auto/video.mp4'}))
        with self.assertRaisesRegex(ValueError, 'exports folder'):
            lr.organize_exports(self.root, self.p, self.core, recover_only=True)
        self.assertEqual(source.read_bytes(), b'original')
        self.assertFalse((self.root/'exports/auto/video.mp4').exists())

    def test_container_language_is_never_assumed_english(self):
        with patch.object(lr, '_export_language', 'auto'): self.assertEqual(lr.track_language(), 'und')
        with patch.object(lr, '_export_language', 'hi'): self.assertEqual(lr.track_language(), 'hin')


class HistoricalNarrationRepairTests(unittest.TestCase):
    def test_relinks_exact_audio_and_keeps_unmatched_edits_without_dangling_paths(self):
        import vidistudio_engine as core
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp); (root/'audio-description').mkdir()
            good = 'audio-description/current.mp3'; (root/good).write_bytes(b'usable recording')
            current = dict(id='cue', start=1, end=3, text='Current words', audio=good, audioText='Current words', audioDuration=1, audioStart=1, audioEnd=3, audioVoice='New voice')
            old = dict(current, audio='audio-description/lost.mp3', audioVoice='Old voice')
            changed = dict(old, text='Earlier words', audio='audio-description/earlier.mp3')
            p = dict(id='history', cues=[current], undoStack=[[old,changed]], redoStack=[[dict(old)]], exports=[])
            lr.migrate(p); before = copy.deepcopy(p['cues'])
            self.assertEqual(lr.repair_missing_history_audio(root,p,core),dict(relinked=1,needsNarration=1))
            self.assertEqual(p['cues'],before)
            rows = p['undoStack'][0]
            self.assertEqual(rows[0]['audio'],good); self.assertEqual(rows[0]['audioVoice'],'New voice')
            self.assertEqual(rows[0]['historyNarrationRepair']['previousVoice'],'Old voice')
            self.assertEqual(rows[1]['text'],'Earlier words'); self.assertEqual(rows[1]['start'],1)
            self.assertNotIn('audio',rows[1]); self.assertEqual(rows[1]['historyNarrationRepair']['disposition'],'needsNarration')
            self.assertEqual(p['redoStack'][0][0]['audio'],good)
            self.assertEqual(lr.referenced_paths(p),{good})
            snapshot=copy.deepcopy(p); lr.repair_missing_history_audio(root,p,core); self.assertEqual(p,snapshot)

    def test_repair_does_not_use_other_languages_drafts_wrong_timing_or_empty_audio(self):
        import vidistudio_engine as core
        with tempfile.TemporaryDirectory() as temp:
            root=Path(temp); (root/'audio-description').mkdir()
            good='audio-description/hi.mp3'; (root/good).write_bytes(b'voice')
            row=dict(id='cue',start=1,end=3,text='Same text',audio=good,audioText='Same text',audioDuration=1)
            missing=dict(row,audio='audio-description/missing.mp3')
            p=dict(id='history',cues=[missing],undoStack=[[dict(missing)]],exports=[]);lr.migrate(p)
            for code,state,cue in [('hi','saved',row),('auto','draft',row),('auto','saved',dict(row,start=2)),('auto','saved',dict(row,audio='audio-description/empty.mp3'))]:
                p['languageResults'].append(lr.record(p,'descriptions',code,dict(cues=[cue]),state))
            (root/'audio-description/empty.mp3').touch()
            before=copy.deepcopy(lr.active(p,'descriptions')['payload']['cues'])
            self.assertEqual(lr.repair_missing_history_audio(root,p,core,{'auto'}),dict(relinked=0,needsNarration=1))
            self.assertEqual(p['cues'],before)  # A missing saved-result recording is still a real issue.
            self.assertNotIn('audio',p['undoStack'][0][0])
            self.assertEqual(len(p['languageResults']),5)


class LanguageAssetStorageTests(unittest.TestCase):
    def test_moves_all_result_history_and_draft_links_preserving_bytes(self):
        import vidistudio_engine as core
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp); (root/'audio-description').mkdir()
            old = 'audio-description/voice.mp3'; (root/old).write_bytes(b'original recording')
            p = dict(id='assets', cues=[dict(id='a', start=0, end=1, text='Scene', audio=old)], undoStack=[[dict(audio=old)]], exports=[])
            lr.migrate(p); result = lr.active(p, 'descriptions'); result['language'] = 'en'
            p['activeResultIDs'] = {'en': {'descriptions': result['id']}}; p['selectedLanguage'] = 'en'; lr.project(p)
            lr.organize_assets(root, p, core)
            new = p['cues'][0]['audio']
            self.assertTrue(new.startswith('audio-description/English (en)/Descriptions - Version 1 - '))
            self.assertEqual((root/new).read_bytes(), b'original recording')
            self.assertEqual(result['payload']['undoStack'][0][0]['audio'], old)  # detached pre-move object
            self.assertEqual(lr.active(p, 'descriptions')['payload']['undoStack'][0][0]['audio'], new)
            core.cleanup_project_storage(root, p)
            self.assertTrue((root/new).is_file())
            snapshot = copy.deepcopy(p); lr.organize_assets(root, p, core); self.assertEqual(snapshot, p)
            # Assigning another language moves the result without losing history or audio.
            lr.active(p, 'descriptions')['language'] = 'hi'
            lr.organize_assets(root, p, core)
            moved = lr.find(p, result['id'])['payload']['cues'][0]['audio']
            self.assertIn('/Hindi (hi)/', moved); self.assertEqual((root/moved).read_bytes(), b'original recording')

    def test_recovery_and_shared_files_keep_every_reference(self):
        import vidistudio_engine as core
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp); (root/'audio-description').mkdir()
            old = 'audio-description/shared.mp3'; (root/old).write_bytes(b'voice')
            p = dict(id='assets', cues=[dict(audio=old)], exports=[]); lr.migrate(p)
            other = lr.record(p, 'descriptions', 'hi', copy.deepcopy(lr.active(p, 'descriptions')['payload']), state='draft')
            p['languageResults'].append(other); lr.organize_assets(root, p, core)
            paths = lr.referenced_paths(p); self.assertEqual(len(paths), 1)
            moved = next(iter(paths)); self.assertIn('/Shared/Shared Results/', moved)
            target = 'audio-description/Shared/Shared Results/recovered.mp3'
            (root/moved).rename(root/target)
            (root/'metadata').mkdir(exist_ok=True)
            core.atomic_json(root/'metadata/.language-assets.json', dict(moves={moved:target}))
            lr.organize_assets(root, p, core)
            self.assertEqual(lr.referenced_paths(p), {target}); self.assertTrue((root/target).is_file())
            self.assertFalse((root/'metadata/.language-assets.json').exists())


class LanguageResultCLITests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.project = self.root / 'project.json'
        self.project.write_text(json.dumps(dict(schemaVersion=2, id='cli', name='CLI project', source='',
            duration=10, width=0, height=0, hasAudio=False, createdAt=1, updatedAt=1, thumbnails=[],
            transcript=[dict(id='t', start=0, end=1, text='Original dialogue')],
            summary='Original summary', cues=[], exports=[], status='Ready')))
        self.input = self.root / 'import.md'
        self.input.write_text('Imported alternative')
        self.config = self.root / 'config.json'
        self.config.write_text('{}')

    def cli(self, command, *arguments, succeeds=True):
        env = dict(os.environ, VIDISTUDIO_CONFIG=str(self.config))
        env.pop('VIDISTUDIO_API_KEY', None)
        env.pop('VIDISTUDIO_OUTPUT_LANGUAGE', None)
        prefix = [os.environ['VIDISTUDIO_TEST_ENGINE']] if os.environ.get('VIDISTUDIO_TEST_ENGINE') else [sys.executable, str(Path(lr.__file__).with_name('vidistudio_engine.py'))]
        result = subprocess.run([*prefix, command, '--project', str(self.root), *map(str, arguments)], env=env, capture_output=True, text=True)
        if succeeds:
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        else:
            self.assertNotEqual(result.returncode, 0, result.stdout)
        return result

    def read(self):
        return json.loads(self.project.read_text())

    def test_translate_cli_rejects_auto_target_without_requesting_ai(self):
        request = self.root / 'translate.json'
        request.write_text(json.dumps(dict(sourceLanguage='auto', targetLanguage='auto', kinds=['summary'])))
        result = self.cli('translate-results', '--input', request, succeeds=False)
        self.assertIn('Choose a specific target language', result.stdout + result.stderr)
        p = self.read()
        self.assertEqual(p['summary'], 'Original summary')
        self.assertEqual(p['transcript'][0]['text'], 'Original dialogue')
        self.assertFalse(any(r.get('origin') == 'ai' for r in p.get('languageResults', [])))

    def test_same_language_cli_rejection_preserves_manifest_bytes_and_assets(self):
        p = self.read()
        lr.migrate(p)
        lr.copy_results(p, dict(sourceLanguage='auto', targetLanguage='en', kinds=['summary']))
        self.project.write_text(json.dumps(p))
        audio = self.root / 'kept-audio.wav'
        audio.write_bytes(b'unchanged saved narration')
        request = self.root / 'same-language.json'
        for command, code in [('copy-results', 'auto'), ('copy-results', 'en'), ('translate-results', 'en')]:
            request.write_text(json.dumps(dict(sourceLanguage=code, targetLanguage=code, kinds=['summary'])))
            before = self.project.read_bytes()
            result = self.cli(command, '--input', request, succeeds=False)
            self.assertIn('different from the source', result.stdout + result.stderr)
            self.assertEqual(self.project.read_bytes(), before)
            self.assertEqual(audio.read_bytes(), b'unchanged saved narration')

    def test_copy_cli_preserves_sources_existing_targets_and_shared_audio(self):
        p = self.read()
        audio = self.root / 'audio-description' / 'scene.mp3'
        audio.parent.mkdir(); audio.write_bytes(b'original recording')
        p['cues'] = [dict(id='a', start=2, end=4, text='Scene', audio='audio-description/scene.mp3')]
        self.project.write_text(json.dumps(p))
        request = self.root / 'copy.json'
        request.write_text(json.dumps(dict(sourceLanguage='auto', targetLanguage='hi', kinds=['transcript', 'summary', 'descriptions'])))
        self.cli('copy-results', '--input', request)
        original = self.read()
        self.cli('copy-results', '--input', request)
        result = self.read()
        self.assertEqual(len(result['languageResults']), 9)
        self.assertEqual(result['selectedLanguage'], 'auto')
        for kind in ('transcript', 'summary', 'descriptions'):
            self.assertEqual(lr.active(original, kind, 'auto')['payload'], lr.active(result, kind, 'hi')['payload'])
            self.assertEqual(lr.active(result, kind, 'hi')['version'], 2)
        path = lr.active(result, 'descriptions', 'hi')['payload']['cues'][0]['audio']
        self.assertEqual((self.root / path).read_bytes(), b'original recording')
        request.write_text(json.dumps(dict(sourceLanguage='auto', targetLanguage='en', kinds=['summary', 'transcript'], segmentIDs={'transcript': ['missing']})))
        before = self.read()
        self.cli('copy-results', '--input', request, succeeds=False)
        after = self.read()
        for key in ('languageResults', 'activeResultIDs', 'selectedLanguage', 'transcript', 'summary', 'cues', 'exports'):
            self.assertEqual(before[key], after[key])
        source = lr.active(after, 'descriptions', 'auto')['id']
        request.write_text(json.dumps(dict(resultIDs=[source], components=['descriptions'], exportPaths=[])))
        self.cli('delete-results', '--input', request)
        retained = self.read()
        self.assertIsNone(lr.active(retained, 'descriptions', 'auto'))
        remaining = lr.active(retained, 'descriptions', 'hi')['payload']['cues'][0]['audio']
        self.assertEqual((self.root / remaining).read_bytes(), b'original recording')

    def test_import_review_keep_replace_discard_and_reopen(self):
        for disposition in ('keep', 'replace', 'discard'):
            self.cli('import-summary', '--input', self.input)
            p = self.read()
            self.assertEqual(p['summary'], 'Original summary' if disposition == 'keep' else self.expected)
            draft = next(r for r in p['languageResults'] if r['state'] == 'draft')
            self.cli('review-result', '--result-id', draft['id'], '--disposition', disposition)
            p = self.read()
            self.expected = 'Imported alternative'
            self.assertEqual(p['summary'], self.expected)
            self.assertFalse(any(r['state'] == 'draft' for r in p['languageResults']))
        self.assertGreaterEqual(len([r for r in self.read()['languageResults'] if r['kind'] == 'summary']), 2)

    def test_batch_export_has_frozen_language_selections_and_provenance(self):
        self.cli('import-summary', '--input', self.input, '--language', 'hi')
        p = self.read()
        self.cli('select-language', '--language', 'auto')
        jobs = []
        for code in ('auto', 'hi'):
            rid = next(r['id'] for r in p['languageResults'] if r['kind'] == 'summary' and r['language'] == code)
            jobs.append(dict(language=code, resultIDs=dict(summary=rid), command='export-subtitles', options=dict(content='summary', format='md')))
        request = self.root/'batch.json'; request.write_text(json.dumps(dict(jobs=jobs)))
        self.cli('export-batch', '--input', request)
        p = self.read()
        self.assertEqual(p['selectedLanguage'], 'auto')
        self.assertEqual(len(p['exports']), 2)
        self.assertEqual({Path(path).parts[1] for path in p['exports']}, {'auto', 'hi'})
        self.assertEqual({v['language'] for v in p['exportResults'].values()}, {'auto', 'hi'})
        self.assertEqual({(self.root/path).read_text().strip() for path in p['exports']}, {'# Summary\n\nOriginal summary', '# Summary\n\nImported alternative'})

    def test_audio_only_and_segments_with_audio_delete_have_distinct_effects(self):
        p=self.read(); audio='audio-description/voice.mp3'; (self.root/'audio-description').mkdir(); (self.root/audio).write_bytes(b'preserved recording')
        cue=dict(id='ad',start=2,end=4,text='Keep this description',audio=audio,audioText='Keep this description',audioDuration=1)
        p.update(cues=[cue],undoStack=[[dict(cue,text='Older description')]])
        self.project.write_text(json.dumps(p)); self.cli('select-language','--language','auto')
        p=self.read(); rid=next(r['id'] for r in p['languageResults'] if r['kind']=='descriptions')
        request=self.root/'delete.json'; request.write_text(json.dumps(dict(resultIDs=[rid],components=['narration'])))
        self.cli('delete-results','--input',request)
        p=self.read(); self.assertEqual(p['cues'][0]['text'],'Keep this description'); self.assertNotIn('audio',p['cues'][0])
        self.assertTrue(any(r['id']==rid for r in p['languageResults']))
        history_path=p['undoStack'][0][0]['audio']; self.assertEqual((self.root/history_path).read_bytes(),b'preserved recording')
        request.write_text(json.dumps(dict(resultIDs=[rid],components=['descriptions'])))
        self.cli('delete-results','--input',request)
        p=self.read(); self.assertEqual(p['cues'],[]); self.assertFalse(any(r['id']==rid for r in p['languageResults']))
        self.assertFalse((self.root/history_path).exists())

    def test_cleanup_repairs_missing_history_audio_without_erasing_undo_steps(self):
        p=self.read(); folder=self.root/'audio-description'; folder.mkdir()
        audio='audio-description/current.mp3'; (self.root/audio).write_bytes(b'preserved audio')
        cue=dict(id='ad',start=2,end=4,text='Scene',audio=audio,audioText='Scene',audioDuration=1)
        p.update(cues=[cue],undoStack=[[dict(cue,audio='audio-description/lost.mp3'),dict(cue,text='Older scene',audio='audio-description/older.mp3')]])
        self.project.write_text(json.dumps(p))
        self.cli('cleanup-project')
        saved=self.read(); rows=saved['undoStack'][0]
        self.assertEqual(len(rows),2); self.assertEqual(rows[0]['audio'],saved['cues'][0]['audio'])
        self.assertEqual((self.root/rows[0]['audio']).read_bytes(),b'preserved audio')
        self.assertEqual(rows[1]['text'],'Older scene'); self.assertNotIn('audio',rows[1])
        before=copy.deepcopy(saved['languageResults'])
        self.cli('cleanup-project'); self.assertEqual(self.read()['languageResults'],before)

    def test_existing_batch_outputs_skip_or_replace_only_after_choice(self):
        self.cli('select-language', '--language', 'auto')
        p = self.read(); rid = next(r['id'] for r in p['languageResults'] if r['kind'] == 'summary')
        job = dict(language='auto', resultIDs=dict(summary=rid), command='export-subtitles', options=dict(content='summary', format='md'))
        request = self.root/'batch.json'; request.write_text(json.dumps(dict(jobs=[job])))
        self.cli('export-batch', '--input', request)
        p = self.read(); relative = p['exports'][0]; output = self.root/relative
        output.write_bytes(b'Keep original bytes')
        before = output.stat().st_mtime_ns; provenance = p['exportResults'][relative]
        # An untracked matching filename also belongs to the user and must survive cleanup.
        p['exports'] = []; p['exportResults'] = {}; self.project.write_text(json.dumps(p))
        skipped = self.cli('export-batch', '--input', request)
        self.assertEqual(output.read_bytes(), b'Keep original bytes')
        self.assertEqual(output.stat().st_mtime_ns, before)
        self.assertIn(relative, self.read()['exports'])
        self.assertIn('"skipped": 1', skipped.stdout)
        job['replaceExisting'] = True
        request.write_text(json.dumps(dict(jobs=[job])))
        replaced = self.cli('export-batch', '--input', request)
        self.assertIn('Original summary', output.read_text())
        self.assertIn('"created": 1', replaced.stdout)
        self.assertEqual(self.read()['exportResults'][relative]['resultIDs'], provenance['resultIDs'])

    def test_mixed_batch_skips_existing_and_creates_remaining_language(self):
        self.cli('import-summary', '--input', self.input, '--language', 'hi')
        p = self.read(); jobs = []
        for code in ('auto', 'hi'):
            rid = next(r['id'] for r in p['languageResults'] if r['kind'] == 'summary' and r['language'] == code)
            jobs.append(dict(language=code, resultIDs=dict(summary=rid), command='export-subtitles', options=dict(content='summary', format='md')))
        request = self.root/'batch.json'; request.write_text(json.dumps(dict(jobs=jobs[:1])))
        self.cli('export-batch', '--input', request)
        relative = self.read()['exports'][0]; before = (self.root/relative).read_bytes()
        request.write_text(json.dumps(dict(jobs=jobs)))
        result = self.cli('export-batch', '--input', request)
        self.assertEqual((self.root/relative).read_bytes(), before)
        self.assertEqual(len(self.read()['exports']), 2)
        self.assertIn('"created": 1, "skipped": 1, "failed": 0', result.stdout)

    def test_invalid_batch_selection_writes_no_exports(self):
        self.cli('select-language', '--language', 'auto')
        p = self.read(); rid = next(r['id'] for r in p['languageResults'] if r['kind'] == 'summary')
        request = self.root/'batch.json'
        request.write_text(json.dumps(dict(jobs=[
            dict(language='auto', resultIDs=dict(summary=rid), command='export-subtitles', options=dict(content='summary', format='md')),
            dict(language='hi', resultIDs=dict(summary=rid), command='export-subtitles', options=dict(content='summary', format='md'))])))
        self.cli('export-batch', '--input', request, succeeds=False)
        self.assertEqual(self.read()['exports'], [])

    def test_deletion_preview_is_read_only_and_scoped(self):
        self.cli('import-summary', '--input', self.input, '--language', 'hi')
        p = self.read(); original = self.project.read_bytes()
        rid = next(r['id'] for r in p['languageResults'] if r['kind'] == 'summary' and r['language'] == 'hi')
        request = self.root/'delete.json'; request.write_text(json.dumps(dict(resultIDs=[rid], components=['summary'])))
        preview = self.root/'preview.json'
        self.cli('preview-delete-results', '--input', request, '--output', preview)
        self.assertEqual(self.project.read_bytes(), original)
        self.assertEqual(json.loads(preview.read_text())['resultCount'], 1)
        self.cli('delete-results', '--input', request)
        self.cli('select-language', '--language', 'auto')
        self.cli('sync-section-languages')
        self.assertEqual(self.read()['summary'], 'Original summary')

    def test_view_language_switches_content_without_changing_generation_targets(self):
        self.cli('import-summary', '--input', self.input, '--language', 'hi')
        self.assertEqual(self.read()['summary'], 'Original summary')
        self.assertEqual(self.read()['sectionLanguages'], {})
        self.cli('select-section-language', '--section', 'summary', '--language', 'hi')
        self.cli('select-section-language', '--section', 'transcript', '--language', 'en')
        self.assertEqual(self.read()['transcript'][0]['text'], 'Original dialogue')
        self.cli('select-language', '--language', 'hi')
        self.assertEqual(self.read()['summary'], 'Imported alternative')
        self.assertEqual(self.read()['transcript'], [])
        self.cli('select-language', '--language', 'ta')
        self.assertEqual(self.read()['summary'], '')
        self.assertEqual(self.read()['sectionLanguages'], dict(summary='hi', transcript='en'))
        self.cli('sync-section-languages')
        self.assertEqual(self.read()['sectionLanguages'], {})
        self.cli('select-language', '--language', 'auto')
        self.assertEqual(self.read()['summary'], 'Original summary')
        self.cli('select-section-language', '--section', 'summary', '--language', 'auto')
        self.cli('select-language', '--language', 'hi')
        self.assertEqual(self.read()['summary'], 'Imported alternative')
        self.assertEqual(self.read()['sectionLanguages']['summary'], 'auto')

    def test_edit_targets_captured_result_id(self):
        self.cli('import-summary', '--input', self.input)
        draft = next(r for r in self.read()['languageResults'] if r['state'] == 'draft')
        old_id = draft['replacesResultID']
        self.cli('review-result', '--result-id', draft['id'], '--disposition', 'keep')
        edit = self.root/'edit.json'; edit.write_text(json.dumps(dict(summary='Edited older result')))
        self.cli('save-summary', '--input', edit, '--selected-summary-id', old_id)
        results = {r['id']: r for r in self.read()['languageResults']}
        self.assertEqual(results[old_id]['payload']['summary'], 'Edited older result')
        self.assertEqual(results[draft['id']]['payload']['summary'], 'Imported alternative')


    def test_review_another_language_does_not_change_generation_target(self):
        self.cli('select-section-language', '--section', 'summary', '--language', 'hi')
        self.cli('import-summary', '--input', self.input)
        self.cli('import-summary', '--input', self.input)
        draft = next(r for r in json.loads(self.project.read_text())['languageResults'] if r['state'] == 'draft')
        self.cli('select-section-language', '--section', 'summary', '--language', 'auto')
        self.cli('review-result', '--result-id', draft['id'], '--disposition', 'keep')
        saved = json.loads(self.project.read_text())
        self.assertEqual(saved['sectionLanguages']['summary'], 'auto')
        self.assertEqual(saved['summary'], 'Original summary')
        self.assertEqual(next(r for r in saved['languageResults'] if r['id'] == draft['id'])['state'], 'saved')
        self.cli('select-language', '--language', 'hi')
        self.assertEqual(json.loads(self.project.read_text())['summary'], 'Imported alternative')


    def test_reopening_uses_saved_results_before_capturing_stale_projection(self):
        p = self.read(); lr.migrate(p)
        p['sectionLanguages']['summary'] = 'hi'
        p['summary'] = 'Stale top-level text'
        self.project.write_text(json.dumps(p))
        self.cli('select-overview-language', '--language', 'project')
        self.assertEqual(self.read()['summary'], 'Original summary')
        self.assertEqual(next(r for r in self.read()['languageResults'] if r['kind'] == 'summary')['payload']['summary'], 'Original summary')

    def test_shared_view_language_ignores_legacy_overview_override(self):
        p = self.read(); p['overviewLanguage'] = 'hi'
        self.project.write_text(json.dumps(p))
        self.cli('select-language', '--language', 'auto')
        self.assertNotIn('overviewLanguage', self.read())
        self.assertEqual(self.read()['summary'], 'Original summary')
        self.assertEqual(self.read()['sectionLanguages'], {})

    def test_export_organizes_legacy_files_and_updates_metadata_links(self):
        self.cli('select-language', '--language', 'auto')
        p = self.read()
        (self.root/'exports').mkdir(exist_ok=True)
        (self.root/'exports/legacy.txt').write_text('older export')
        p['exports'] = ['exports/legacy.txt']
        p['exportResults'] = {'exports/legacy.txt': dict(language='hi', resultIDs={}, createdAt=1)}
        p['exportMediaInfo'] = {'exports/legacy.txt': dict(duration=1)}
        self.project.write_text(json.dumps(p))
        rid = next(r['id'] for r in p['languageResults'] if r['kind'] == 'summary')
        request = self.root/'export.json'
        request.write_text(json.dumps(dict(jobs=[dict(language='auto', resultIDs=dict(summary=rid), command='export-subtitles', options=dict(content='summary', format='md'))])))
        self.cli('export-batch', '--input', request)
        saved = self.read()
        self.assertFalse((self.root/'exports/legacy.txt').exists())
        self.assertEqual((self.root/'exports/hi/legacy.txt').read_text(), 'older export')
        self.assertIn('exports/hi/legacy.txt', saved['exportResults'])
        self.assertIn('exports/hi/legacy.txt', saved['exportMediaInfo'])
        self.assertEqual(saved['selectedLanguage'], 'auto')
        self.assertFalse((self.root/'exports/.language-folders.json').exists())

    def test_overview_results_use_shared_view_language_without_changing_targets(self):
        p = self.read(); lr.migrate(p)
        result = lr.record(p, 'descriptions', 'hi', dict(cues=[dict(id='h', start=2, end=3, text='Hindi scene')]))
        p['languageResults'].append(result)
        p['sectionLanguages']['descriptions'] = 'en'
        self.project.write_text(json.dumps(p))
        self.cli('select-language', '--language', 'hi')
        self.cli('select-result', '--result-id', result['id'])
        saved = self.read()
        self.assertEqual(saved['cues'][0]['text'], 'Hindi scene')
        self.assertEqual(saved['sectionLanguages']['descriptions'], 'en')
        self.cli('select-language', '--language', 'auto')
        self.assertEqual(self.read()['cues'], [])
        self.cli('select-result', '--result-id', result['id'], succeeds=False)



    def test_select_review_draft_keeps_both_and_reopens_for_every_content_kind(self):
        self.cli('select-language', '--language', 'auto')
        for kind, data in [
            ('summary', dict(summary='Alternative summary')),
            ('transcript', dict(transcript=[dict(id='new-t', start=1, end=2, text='New dialogue')])),
            ('descriptions', dict(cues=[dict(id='new-ad', start=3, end=4, text='No narration yet')], undoStack=[[dict(id='history', start=2, end=3, text='Older edit')]])),
            ('adAudio', dict(importedAudioDescription=dict(path='imports/not-yet-available.wav', sourceName='Missing audio'))),
        ]:
            with self.subTest(kind=kind):
                p = self.read()
                previous = copy.deepcopy(p['languageResults'])
                draft = lr.record(p, kind, 'auto', data, state='draft')
                draft['replacesResultID'] = p['activeResultIDs'].get('auto', {}).get(kind)
                p['languageResults'].append(draft)
                p['sectionLanguages'][kind] = 'hi'
                self.project.write_text(json.dumps(p))
                self.cli('select-result', '--result-id', draft['id'])
                selected = self.read()
                self.assertEqual(selected['activeResultIDs']['auto'][kind], draft['id'])
                self.assertEqual(lr.find(selected, draft['id'])['state'], 'saved')
                self.assertEqual(lr.find(selected, draft['id'])['payload'], data)
                self.assertEqual(selected['sectionLanguages'][kind], 'hi')
                self.assertEqual([r for r in selected['languageResults'] if r['id'] != draft['id']], previous)
                self.cli('select-language', '--language', 'auto')
                self.assertEqual(self.read()[lr.PRIMARY[kind]], data[lr.PRIMARY[kind]])
                old = next((r for r in previous if r['kind'] == kind), None)
                if old:
                    self.cli('select-result', '--result-id', old['id'])
                    self.assertEqual(self.read()[lr.PRIMARY[kind]], old['payload'][lr.PRIMARY[kind]])
                    self.cli('select-result', '--result-id', draft['id'])

    def test_draft_only_language_is_selectable_without_approving_other_drafts(self):
        self.cli('select-language', '--language', 'auto')
        p = self.read()
        draft = lr.record(p, 'summary', 'ta', dict(summary='Draft in Tamil'), state='draft')
        empty = lr.record(p, 'transcript', 'ta', dict(transcript=[]), state='draft')
        p['languageResults'] += [draft, empty]
        self.project.write_text(json.dumps(p))
        self.cli('select-result', '--result-id', draft['id'], succeeds=False)
        self.assertEqual(lr.find(self.read(), draft['id'])['state'], 'draft')
        self.cli('select-language', '--language', 'ta')
        self.cli('select-result', '--result-id', draft['id'])
        self.assertEqual(self.read()['summary'], 'Draft in Tamil')
        self.assertEqual(lr.find(self.read(), empty['id'])['state'], 'draft')
        self.cli('select-result', '--result-id', empty['id'])
        self.assertEqual(self.read()['transcript'], [])
        self.cli('select-language', '--language', 'auto')
        self.assertEqual(self.read()['summary'], 'Original summary')


@unittest.skipUnless(sys.platform == 'darwin', 'AVFoundation metadata verification requires macOS')
class AppleLanguageExportTests(unittest.TestCase):
    def test_hindi_language_survives_native_mov_accessibility_finalization(self):
        import vidistudio_engine as engine
        repo = Path(__file__).resolve().parents[1]
        mac = repo if (repo/'VidiStudio/AccessibilityMetadataWriter.swift').exists() else repo.parent/'VidiStudio Mac'
        with tempfile.TemporaryDirectory() as temporary, patch.object(engine, 'config', return_value={}), patch.object(lr, '_export_language', 'hi'):
            root = Path(temporary)
            helper = root/'inspect'
            compiled = subprocess.run(['xcrun', 'swiftc', '-parse-as-library', '-module-cache-path', str(root/'modules'),
                str(mac/'VidiStudio/AccessibilityMetadataWriter.swift'), str(mac/'tests/export_track_inspector.swift'),
                '-o', str(helper)], capture_output=True, text=True)
            self.assertEqual(compiled.returncode, 0, compiled.stdout + compiled.stderr)
            ffmpeg = engine.tool('ffmpeg')
            engine.run([ffmpeg, '-y', '-v', 'error', '-f', 'lavfi', '-i', 'testsrc2=size=64x64:rate=24',
                '-f', 'lavfi', '-i', 'sine=frequency=440:sample_rate=48000', '-t', '2', '-c:v', 'libx264', '-c:a', 'aac', root/'source.mp4'])
            (root/'audio-description').mkdir()
            engine.run([ffmpeg, '-y', '-v', 'error', '-f', 'lavfi', '-i', 'sine=frequency=880:sample_rate=48000',
                '-t', '0.3', root/'audio-description/ad.mp3'])
            p = dict(name='Hindi', source='source.mp4', duration=2, width=64, height=64, hasAudio=True, exports=[],
                transcript=[dict(id='t', start=1, end=1.5, text='नमस्ते')],
                cues=[dict(id='ad', start=.1, end=.8, text='दृश्य', audio='audio-description/ad.mp3',
                    audioText='दृश्य', audioDuration=.3, audioSettings='imported', audioOrigin='imported')])
            engine.export(root, p, selectable=True, captions='closed', content='transcript', media_format='mov')
            output = root/p['exports'][0]
            original_bytes = output.read_bytes()
            inspected = subprocess.run([str(helper), str(output), '--finalize', '--described'], capture_output=True, text=True)
            self.assertEqual(inspected.returncode, 0, inspected.stdout + inspected.stderr)
            data = json.loads(inspected.stdout)
            self.assertTrue(data['playable'])
            self.assertEqual(output.read_bytes(), original_bytes)
            self.assertIn('Original Audio', data['groups']['audio'][0]['displayName'])
            self.assertIn(data['tracks']['audio'][-1]['language'], ('hi', 'hin'))
            self.assertTrue(data['tracks']['audio'][-1]['describesVideo'])
            self.assertIn(data['tracks']['subtitles'][0]['language'], ('hi', 'hin'))
            self.assertTrue(data['tracks']['subtitles'][0]['spokenDialog'])


if __name__ == '__main__':
    unittest.main()
