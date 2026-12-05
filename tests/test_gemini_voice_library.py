import json
import unittest
from unittest.mock import patch

import httpx
from google import genai

from test_engine import engine

voices = engine.gemini_voices


class GeminiVoiceLibraryTests(unittest.TestCase):
    def test_preserves_developer_voice_and_ignores_retired_provider_values(self):
        self.assertEqual(voices.selection({'aiProvider': 'vertex', 'geminiVoice': 'Puck'}), ('Puck', 'Puck'))
        self.assertEqual(voices.selection({'geminiVoice': 'catalog-id', 'geminiVoiceName': 'Narrator',
                                           'vertexGeminiVoice': 'old-id'}), ('catalog-id', 'Narrator'))
        self.assertEqual(voices.selection({}), ('Kore', 'Kore'))

    def test_new_library_voice_requires_gemini_38_and_uses_the_voice_id_field(self):
        cfg = {'geminiVoice': 'catalog-id', 'geminiVoiceName': 'Narrator'}
        with self.assertRaisesRegex(ValueError, 'Gemini 3.8 TTS'):
            voices.speech_voice(cfg, 'gemini-3.1-flash-tts-preview')
        self.assertEqual(voices.speech_voice(cfg, 'gemini-3.8-flash-tts').voice, 'catalog-id')
        self.assertEqual(voices.speech_voice({'geminiVoice': 'Achernar'}, 'gemini-3.8-flash-tts')
                         .prebuilt_voice_config.voice_name, 'Achernar')

    def test_search_uses_developer_endpoint_and_prebuilt_catalog_filter(self):
        factory = genai.Client
        requests = []

        def respond(request):
            requests.append(request)
            return httpx.Response(200, json={'voices': [
                {'id': 'Kore', 'display_name': 'Kore'},
                {'id': 'catalog-id', 'display_name': 'Narrator', 'language_code': 'en-GB', 'description': 'Warm'},
            ], 'next_page_token': 'another-page'})

        def connect(**kwargs):
            options = dict(kwargs.pop('http_options'))
            options['httpx_client'] = httpx.Client(transport=httpx.MockTransport(respond))
            return factory(**kwargs, http_options=options)

        results = []
        with patch.object(genai, 'Client', side_effect=connect):
            voices.list_catalog({'apiKey': 'sample-key'}, ' warm ', lambda _, **data: results.append(data))
        self.assertEqual(requests[-1].url.path, '/v1beta/voices')
        self.assertEqual(requests[-1].url.params.get('search'), 'warm')
        self.assertEqual(requests[-1].url.params.get_list('type'), ['prebuilt'])
        self.assertEqual(results, [{'voices': [
            {'id': 'catalog-id', 'name': 'Narrator', 'language': 'en-GB', 'description': 'Warm'},
        ], 'hasMore': True}])

    def test_catalog_requires_a_developer_key(self):
        with patch.object(genai, 'Client') as connect, self.assertRaisesRegex(ValueError, 'Gemini Developer API'):
            voices.list_catalog({'aiProvider': 'vertex', 'vertexAuth': 'express'}, 'voice', None)
        connect.assert_not_called()

    def test_library_voice_id_reaches_the_developer_synthesis_request(self):
        requests = []

        def respond(request):
            requests.append(json.loads(request.content))
            return httpx.Response(200, json={'candidates': [{'content': {'parts': [
                {'inlineData': {'mimeType': 'audio/wav', 'data': 'UklGRg=='}}
            ]}}]})

        cfg = {'geminiVoice': 'dev-id', 'geminiVoiceName': 'Narrator'}
        model = 'gemini-3.8-flash-tts'
        options = {'api_version': 'v1beta',
                   'httpx_client': httpx.Client(transport=httpx.MockTransport(respond))}
        with genai.Client(api_key='test', http_options=options) as client:
            client.models.generate_content(model=model, contents='A bird lands.', config=voices.synthesis_config(cfg, model))
        self.assertEqual(requests[-1]['generationConfig']['speechConfig']['voiceConfig'], {'voice': 'dev-id'})
