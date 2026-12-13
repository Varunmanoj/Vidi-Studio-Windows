"""Provider history belongs to the validated version and individual rows."""
import copy
import json
import sys
import tempfile
import unittest
from collections import Counter
from pathlib import Path
from types import SimpleNamespace

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'engine'))
import language_results as lr
import processing_history as history


def providers(version, channel, key='cues'):
    table = version.get('processingSteps', {})
    return [table.get(row.get('processing', {}).get(channel), {}).get('provider')
            for row in version['payload'][key]]


class HistoryTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.p = dict(id='local', duration=60, sourceType='upload', transcript=[], summary='', cues=[])
        lr.migrate(self.p)
        self.core = SimpleNamespace(atomic_json=lambda path, value: path.write_text(json.dumps(value)),
                                    save=lambda root, value: lr.checkpoint(root, value, self.core.atomic_json) or
                                    self.core.atomic_json(root/'project.json', value), emit=lambda *a, **k: None)
        self.create()

    def produce(self, command, work, provider='openai', model='gpt-6.3-astra'):
        def dispatch(args, root, p):
            if provider:
                lr.note_ai_provider(provider, model)
            work(p)
        lr.produce(SimpleNamespace(command=command), self.root, self.p, self.core, dispatch)
        return lr.active(self.p, lr.PRODUCERS[command][0])

    def create(self):
        def generate(p):
            p['cues'] = [dict(id=str(i), text='Description '+str(i), start=4*i, end=4*i+3)
                         for i in range(1, 6)]
        self.produce('transcribe', lambda p: p.update(transcript=[dict(id='a', text='Hello', start=0, end=2)]),
                     'gemini-developer', 'gemini-transcribe-1')
        self.produce('generate-summary', lambda p: p.update(summary='Scene.'), 'gemini-developer', 'gemini-3.8-flash')
        self.produce('generate-ad-cues', generate, 'gemini-developer', 'gemini-3.8-flash')
        def narrate(p):
            for row in p['cues']:
                row.update(audio=row['id']+'.mp3', audioVoice='Nova')
        self.original = self.produce('synthesize-tts', narrate, 'gemini-developer', 'gemini-3.8-flash-tts')

    def test_five_descriptions_voice_mix_and_deleted_source(self):
        previous = copy.deepcopy(self.original)
        def change(p):
            lr.note_returned_model('gpt-6.3-astra-version')
            p['cues'][2]['text'] = 'She waves.'
            p['cues'][2].pop('audio')
        edited = self.produce('reanalyze-segment', change)
        self.assertEqual(previous, self.original)
        self.assertEqual(providers(edited, 'text'), ['gemini-developer']*2+['openai']+['gemini-developer']*2)
        self.assertEqual(edited['aiProcessing']['text']['provider'], 'mixed')
        self.assertTrue(all(value == 'gemini-developer' for value in providers(edited, 'timing')))
        self.assertIsNone(providers(edited, 'narration')[2])
        def narrate(p):
            for row in p['cues'][1:3]:
                row.update(audio='new'+row['id']+'.mp3', audioVoice='marin')
        version = self.produce('synthesize-tts', narrate, 'openai', 'gpt-realtime-2.1-mini')
        self.assertEqual(Counter(providers(version, 'text')), {'gemini-developer':4, 'openai':1})
        self.assertEqual(Counter(providers(version, 'narration')), {'gemini-developer':3, 'openai':2})
        self.assertEqual(providers(version, 'timing'), ['gemini-developer']*5)
        self.p['languageResults'].remove(self.original)
        self.p['languageResults'].remove(edited)
        saved = lr.active(json.loads(json.dumps(self.p)), 'descriptions')
        row = saved['payload']['cues'][2]
        steps = saved['processingSteps']
        self.assertEqual(steps[row['processing']['text']]['returnedModel'], 'gpt-6.3-astra-version')
        self.assertEqual(steps[row['processing']['narration']]['voice'], 'marin')
        self.assertEqual(steps[row['processing']['narration']]['segmentIDs'], ['2', '3'])
        self.assertEqual(steps[row['processing']['text']]['segmentIDs'], ['3'])
        self.assertEqual(len(row['processing']['history']), 5)
        self.assertNotIn('She waves', json.dumps(steps))
        self.assertNotIn('.mp3', json.dumps(steps))
        self.assertIn('summary', saved['sourceResultIDs'])
        self.assertEqual(lr.active(self.p, 'summary')['aiProcessing']['text']['provider'], 'gemini-developer')

    def test_neighbors_split_merge_and_unchanged(self):
        def change(p):
            rows = p['cues']
            rows[1].update(end=10)
            rows[2].update(text='Different.')
            rows[3:4] = [dict(id='a', text='First', start=16, end=17),
                         dict(id='b', text='Last', start=17, end=19)]
        edited = self.produce('reanalyze-segment', change)
        self.assertEqual(providers(edited, 'text')[:3], ['gemini-developer', 'gemini-developer', 'openai'])
        self.assertEqual(providers(edited, 'timing')[:3], ['gemini-developer', 'openai', 'gemini-developer'])
        rows = edited['payload']['cues']
        self.assertEqual(edited['processingSteps'][rows[3]['processing']['text']]['parentIDs']['a'], ['4'])
        def merge(p):
            p['cues'][3:5] = [dict(id='a', text='Combined', start=16, end=19)]
        merged = self.produce('reanalyze-segment', merge)
        refs = merged['payload']['cues'][3]['processing']
        self.assertEqual(merged['processingSteps'][refs['text']]['parentIDs']['a'], ['b'])
        same = self.produce('reanalyze-segment', lambda _: None, 'gemini-developer', 'gemini-4-neon')
        self.assertEqual(same['processingSteps'], merged['processingSteps'])
        self.assertEqual(same['payload'], merged['payload'])

    def test_failed_partial_voice_checkpoint_keeps_previous_active(self):
        def fail(p):
            p['cues'][3].update(audio='new.mp3', audioVoice='marin')
            self.core.save(self.root, p)
            raise RuntimeError('cancelled')
        with self.assertRaises(RuntimeError):
            self.produce('synthesize-tts', fail, 'openai', 'gpt-realtime-2.1')
        persisted = json.loads((self.root/'project.json').read_text())
        self.assertEqual(lr.active(persisted, 'descriptions'), self.original)
        draft = persisted['languageResults'][-1]
        self.assertEqual(draft['state'], 'draft')
        self.assertEqual(providers(draft, 'narration'), ['gemini-developer']*3+['openai', 'gemini-developer'])

    def test_manual_timing_copy_translation_and_imported_voice(self):
        self.p['cues'][0].update(start=4.25)
        self.p['cues'][1].update(text='Edited')
        history.edit(self.p, lr.active, lr.payload, lr.record, 'save-segments')
        version = lr.active(self.p, 'descriptions')
        self.assertEqual(providers(version, 'timing')[:2], ['manual', 'gemini-developer'])
        self.assertEqual(providers(version, 'text')[:2], ['gemini-developer', 'manual'])
        lr.copy_results(self.p, dict(sourceLanguage='auto', targetLanguage='fr', kinds=['descriptions']))
        self.assertEqual(lr.active(self.p, 'descriptions', 'fr')['processingSteps'], version['processingSteps'])
        def translate(sources, *_):
            lr.note_ai_provider('openai', 'gpt-6.2-sol')
            for row in sources[0][2]['cues']:
                row['text'] += ' en'
                row.pop('audio')
        lr.copy_results(self.p, dict(sourceLanguage='auto', targetLanguage='en', kinds=['descriptions']), translate)
        en = lr.active(self.p, 'descriptions', 'en')
        self.assertEqual(providers(en, 'text'), ['openai']*5)
        self.assertEqual(providers(en, 'timing'), providers(version, 'timing'))
        self.assertEqual(providers(en, 'narration'), [None]*5)
        result = self.produce('import-segment-narration', lambda p: p['cues'][0].update(audio='user.mp3'), None)
        self.assertEqual(result, version)  # Replacement imports require review.
        result = self.p['languageResults'][-1]
        self.assertEqual(result['state'], 'draft')
        self.assertEqual(providers(result, 'narration')[0], 'imported')
        self.assertEqual(providers(result, 'text'), providers(version, 'text'))

    def test_legacy_assigned_does_not_imply_segment_author(self):
        for row in self.original['payload']['cues']:
            row.pop('processing')
        self.original.pop('processingSteps')
        self.original['aiProcessing'] = {'text': dict(provider='gemini-developer', source='assigned')}
        lr.project(self.p)
        result = self.produce('rewrite-cue', lambda p: p['cues'][1].update(text='New'))
        self.assertEqual(providers(result, 'text'), [None, 'openai', None, None, None])
        self.assertEqual(result['previousAIProcessing']['text']['source'], 'assigned')
