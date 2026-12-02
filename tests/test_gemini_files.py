import os
from pathlib import Path
import subprocess
import sys
import unittest

import httpx

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'engine'))
import gemini_files


class GeminiFilesTests(unittest.TestCase):
    def test_project_inventory_pages_and_ignores_registered_storage(self):
        requests = []
        def respond(request):
            self.assertEqual(request.url.host, 'generativelanguage.googleapis.com')
            self.assertEqual(request.url.path, '/v1beta/files')
            self.assertEqual(request.headers['x-goog-api-key'], 'fixture-key')
            self.assertNotIn('fixture-key', str(request.url))
            requests.append(request.url.params.get('pageToken'))
            if len(requests) == 1:
                return httpx.Response(200, json={'files': [
                    {'name': 'files/first', 'sizeBytes': '512', 'source': 'UPLOADED',
                     'expirationTime': '2026-12-04T15:00:00Z'},
                    {'name': 'files/bucket', 'sizeBytes': '1234567', 'source': 'REGISTERED'},
                ], 'nextPageToken': 'page-2'})
            return httpx.Response(200, json={'files': [
                {'name': 'files/second', 'displayName': 'Clip', 'sizeBytes': '256', 'source': 'UPLOADED',
                 'expirationTime': '2026-12-04T15:00:00.012345678Z', 'state': 'ACTIVE'},
                {'name': 'files/generated', 'sizeBytes': '998877', 'source': 'GENERATED'},
            ]})

        with httpx.Client(transport=httpx.MockTransport(respond)) as client:
            result = gemini_files.inventory('fixture-key', client)
        self.assertEqual(requests, [None, 'page-2'])
        self.assertEqual(len(result['files']), 4)
        self.assertEqual(result['perFileBytes'], 2_000_000_000)
        self.assertEqual(result['projectBytes'], 20 * 1024**3)
        self.assertEqual(result['usedBytes'], 768)
        self.assertEqual(result['availableBytes'], 20 * 1024**3 - 768)
        self.assertEqual(result['retentionHours'], 48)
        self.assertEqual(result['nextExpiry'], '2026-12-04T15:00:00+00:00')
        self.assertEqual(result['files'][2]['title'], 'Clip')

    def test_missing_size_does_not_report_full_quota_as_free(self):
        response = httpx.Response(200, json={'files': [
            {'name': 'files/finalizing', 'state': 'PROCESSING', 'source': 'UPLOADED'}]})
        with httpx.Client(transport=httpx.MockTransport(lambda _: response)) as client:
            result = gemini_files.inventory('fixture-key', client)
        self.assertIsNone(result['availableBytes'])
        self.assertIsNone(result['usedBytes'])

    def test_api_refusals_do_not_return_provider_body(self):
        response = httpx.Response(403, json={'error': 'secret test diagnostics'})
        with httpx.Client(transport=httpx.MockTransport(lambda _: response)) as client:
            with self.assertRaisesRegex(ValueError, 'Check your personal API key') as failure:
                gemini_files.inventory('fixture-key', client)
        self.assertNotIn('secret test diagnostics', str(failure.exception))

    def test_delete_sends_only_the_selected_resource_to_gemini(self):
        def respond(request):
            self.assertEqual(request.method, 'DELETE')
            self.assertEqual(str(request.url), gemini_files.URL + '/chosen-file')
            self.assertEqual(request.headers['x-goog-api-key'], 'fixture-key')
            self.assertFalse(request.content)
            return httpx.Response(200, json={})
        with httpx.Client(transport=httpx.MockTransport(respond)) as client:
            gemini_files.delete('fixture-key', 'files/chosen-file', client)
            for invalid in ('..', 'https://example.com/file', 'files/file/other', 'files/-name', 'files/name?key=x'):
                with self.assertRaisesRegex(ValueError, 'valid Gemini file'):
                    gemini_files.delete('fixture-key', invalid, client)
            with self.assertRaisesRegex(ValueError, 'personal Gemini API key'):
                gemini_files.delete('', 'files/chosen-file', client)

    def test_delete_refusal_does_not_report_success(self):
        with httpx.Client(transport=httpx.MockTransport(lambda _: httpx.Response(403))) as client:
            with self.assertRaisesRegex(ValueError, 'could not delete'):
                gemini_files.delete('fixture-key', 'files/missing', client)

    def test_engine_requires_personal_key_without_managed_fallback(self):
        exe = os.environ.get('VIDISTUDIO_TEST_ENGINE')
        command = [exe] if exe else [sys.executable, str(ROOT / 'engine' / 'vidistudio_engine.py')]
        env = {**os.environ, 'VIDISTUDIO_API_KEY': '', 'VIDISTUDIO_MANAGED_AI_MODEL': 'gemini-fixture'}
        for arguments in (['gemini-files'], ['gemini-files-delete', '--name', 'files/example']):
            result = subprocess.run([*command, *arguments], env=env, capture_output=True, text=True, timeout=30)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertIn('"geminiFilesError": true', result.stdout)
            self.assertIn('personal Gemini API key', result.stdout)
            self.assertNotIn('geminiFileDeleted', result.stdout)
