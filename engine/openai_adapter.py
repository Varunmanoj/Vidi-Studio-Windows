"""Desktop OpenAI integration. Only native credential stores supply credentials.

Use the public HTTPS origin, disable redirects and environment proxy overrides,
and surface reviewed error messages only. A process handles a single command.
"""
import base64
from concurrent.futures import ThreadPoolExecutor
from functools import lru_cache
import hashlib
import json
import os
import re

import httpx

import language_results
from model_catalog import public_cards
import network_activity
import provider_policy as policy

API = 'https://api.openai.com/v1/'
MEDIA_ID = 'clip'
MAX_TURNS = 24
MAX_CALLS = 64
_checked = None


class OpenAIError(ValueError):
    def __init__(self, status, message):
        self.status = status
        super().__init__(message)


def error(status, code=None):
    if status == 401 or code == 'invalid_api_key':
        return OpenAIError('invalid', 'OpenAI rejected this API key. Replace it in Settings > AI.')
    if status == 403:
        return OpenAIError('restricted', 'OpenAI denied access. Check project, model and API key permissions.')
    if status == 404 or code == 'model_not_found':
        return OpenAIError('unavailable', 'OpenAI model unavailable. Check API Key & Reload Models in Settings > AI.')
    if code in ('insufficient_quota', 'billing_hard_limit_reached', 'billing_not_active'):
        return OpenAIError('quota', 'OpenAI API quota exhausted. Check project billing and limits.')
    if status == 429 or code == 'rate_limit_exceeded':
        return OpenAIError('rateLimit', 'OpenAI rate limit reached. Try again later.')
    if status == 413 or code in ('audio_too_large', 'context_length_exceeded', 'string_above_max_length'):
        return OpenAIError('size', 'This request exceeds OpenAI media or context limits. Try a shorter clip.')
    if status >= 500:
        return OpenAIError('service', 'OpenAI service unavailable. Try again later.')
    return OpenAIError('request', 'OpenAI could not accept the request. Check the selected model and content.')


def key():
    value = os.environ.get('VIDISTUDIO_OPENAI_API_KEY', '').strip()
    if not value:
        raise OpenAIError('missing', 'Add an OpenAI API key in Settings > AI.')
    if not value.isascii() or any(ord(ch) < 33 or ord(ch) > 126 for ch in value):
        raise OpenAIError('format', 'Check the OpenAI API key for spaces or invalid characters.')
    return value


def request(route, **kwargs):
    # No user- or model-controlled URLs, headers or client configuration.
    if route not in ('models', 'responses', 'audio/transcriptions'):
        raise ValueError('Unsupported OpenAI operation.')
    with network_activity.activity('openai'):
        try:
            with httpx.Client(base_url=API, headers={'Authorization': 'Bearer ' + key()},
                              follow_redirects=False, trust_env=False,
                              timeout=httpx.Timeout(20 if route == 'models' else 300, connect=15)) as http:
                response = http.request('GET' if route == 'models' else 'POST', route, **kwargs)
        except httpx.HTTPError as exc:
            raise OpenAIError('connectivity', 'Could not reach OpenAI. Check your connection and try again.') from exc
    try:
        payload = response.json()
    except ValueError:
        payload = None
    if not response.is_success:
        details = payload.get('error') if isinstance(payload, dict) else None
        details = details if isinstance(details, dict) else {}
        failure = error(response.status_code, details.get('code'))
        # Never log error bodies. A short field path and documented error code help
        # identify unsupported parameters without exposing input data or credentials.
        if failure.status == 'request':
            info = [v for v in (details.get('code'), details.get('param')) if isinstance(v, str)
                    and re.fullmatch(r'[a-z_][a-z0-9_.\[\]]{0,75}', v)]
            if info:
                failure = OpenAIError('request', f'OpenAI rejected the {route} request ({" / ".join(info)}).')
        raise failure
    if not isinstance(payload, dict):
        raise OpenAIError('service', 'OpenAI returned an unreadable result. Try again later.')
    return payload


VIDEO_TASKS = ('summary', 'audio_descriptions', 'local_video')


def video_tasks(model, card):
    """Read positive capability declarations only, never promotional prose."""
    if not re.search(r'^Model ID: `' + re.escape(model) + r'`\s*$', card, re.M):
        return ()
    sections = {section.partition('\n')[0]: section.partition('\n')[2]
                for section in re.split(r'^## ', card, flags=re.M)}
    if ('- video_read' not in sections.get('Supported tools', '').splitlines()
            or '- structured_outputs' not in sections.get('Supported features', '').splitlines()
            or '| Responses | `v1/responses` | Supported |' not in sections.get('Endpoints', '')
            or '- Reasoning token support' not in card.splitlines()):
        return ()
    # Timing also sends audio directly to Responses.
    inputs = re.search(r'^- Input modalities: (.+)$', card, re.M)
    if inputs and 'audio' in {item.strip() for item in inputs[1].split(',')}:
        return VIDEO_TASKS
    return ('summary', 'audio_descriptions')


def discover_video_models(available):
    """Only look up IDs from the public index. Never send a key or media to the docs site."""
    with public_cards('https://developers.openai.com/api/docs/') as read_card:
        index = read_card('models.md') or read_card('models.md')
        published = re.findall(r'\]\(/api/docs/models/([a-z0-9][a-z0-9.-]{0,94})\.md\)', index)
        candidates = [name for name in dict.fromkeys(published) if name in available]

        def inspect(name):
            return video_tasks(name, read_card('models/' + name + '.md'))

        discovered = {}
        with ThreadPoolExecutor(max_workers=4) as pool:
            for name, tasks in zip(candidates, pool.map(inspect, candidates)):
                for task in tasks:
                    discovered.setdefault(task, []).append(name)
        return discovered


@lru_cache(maxsize=8)
def verified_video_tasks(model):
    # A saved settings file alone cannot authorize a newly selected model.
    options = discover_video_models({model})
    return frozenset(task for task, names in options.items() if model in names)


def available_models(*, reload=False):
    global _checked
    fingerprint = hashlib.sha256(key().encode()).digest()
    if not reload and _checked and _checked[0] == fingerprint:
        return _checked[1]
    _checked = None
    items = request('models').get('data')
    if not isinstance(items, list):
        raise OpenAIError('service', 'OpenAI returned no model catalogue. Try again later.')
    available = frozenset(item['id'] for item in items if isinstance(item, dict)
                          and isinstance(item.get('id'), str)
                          and not item.get('shutdown_date') and not item.get('deprecated'))
    _checked = fingerprint, available
    return available


def check_key(emit):
    try:
        available = available_models(reload=True)
        video_models = discover_video_models(available)
        discovered = {task: [name for name in names if name not in policy.CATALOG['models'][task]]
                      for task, names in video_models.items()}
        supported = {name for names in policy.CATALOG['models'].values() for name in names}
        models = sorted((available & supported) | {name for names in discovered.values() for name in names})
    except OpenAIError as exc:
        emit(str(exc), provider='openai', keyStatus=exc.status, validationMessage=str(exc),
             **({'keyValid': False} if exc.status == 'invalid' else {}))
        return
    message = ('OpenAI API key verified.' if models else 'Key verified. No supported OpenAI models are available.')
    emit(message, provider='openai', keyStatus='valid', keyValid=True, validationMessage=message,
         openAIModelIDs=models, openAIVideoModels=discovered)


def selected(cfg, task):
    if cfg.get('openAIKeyValid') is False:
        raise OpenAIError('unchecked', 'Check your OpenAI API key in Settings > AI.')
    available = available_models()
    choice = cfg.get('openAIModels', {}).get(task)
    if (cfg.get('openAIProfile') == 'custom' and task in VIDEO_TASKS and choice in available
            and choice not in policy.CATALOG['models'][task] and task in verified_video_tasks(choice)):
        return choice
    try:
        return policy.openai_model(cfg, task, available)
    except ValueError as exc:
        raise OpenAIError('unavailable', str(exc)) from exc


def preflight(cfg, task):
    task = policy.ALIASES.get(task, task)
    name = selected(cfg, task)
    if task == 'transcript':
        selected(cfg, 'local_video')  # alignment is required for portable timed segments
    if task == 'tts_audio':
        if cfg.get('openAIVoice') not in policy.CATALOG['voices']:
            raise OpenAIError('voice', 'Choose an OpenAI voice in Settings > Narration.')
    elif any(cfg.get(k) not in policy.CATALOG['levels'] for k in ('openAIReasoning', 'openAIDetail')):
        raise OpenAIError('settings', 'Choose a supported OpenAI reasoning level and output detail in Settings > AI.')
    return name


def strict_schema(schema):
    result = dict(schema)
    if result.get('type') == 'object':
        result['properties'] = {k: strict_schema(v) for k, v in schema['properties'].items()}
        result.update(required=list(result['properties']), additionalProperties=False)
    if result.get('type') == 'array':
        result['items'] = strict_schema(schema['items'])
    return result


def rows_schema(key, **fields):
    properties = {k: {'type': v} for k, v in fields.items()}
    return {'type': 'object', 'properties': {key: {'type': 'array', 'items': {
        'type': 'object', 'properties': properties}}}}


def media_url(mime, data):
    return 'data:' + mime + ';base64,' + base64.b64encode(data).decode('ascii')


def result_text(items):
    chunks = []
    for item in items:
        if item.get('type') != 'message' or item.get('role') != 'assistant':
            continue
        if item.get('status', 'completed') != 'completed':
            raise OpenAIError('incomplete', 'OpenAI returned an incomplete message. Existing results were preserved.')
        for part in item.get('content', []):
            if part.get('type') == 'refusal':
                raise OpenAIError('refusal', 'OpenAI declined this request. Existing results were preserved.')
            if part.get('type') == 'output_text' and isinstance(part.get('text'), str):
                chunks.append(part['text'])
    text = ''.join(chunks).strip()
    if not text:
        raise OpenAIError('incomplete', 'OpenAI returned no usable text. Existing results were preserved.')
    return text


class Client:
    """Stateless Responses and transcription operations for one authorized local source."""
    def __init__(self, cfg, task, project, emit):
        if not policy.local_video(project) or policy.provider(cfg, task, project) != policy.OPENAI:
            raise ValueError('OpenAI analysis is only available for local videos.')
        self.cfg = cfg
        self.emit = emit
        self.task = policy.ALIASES.get(task, task)
        self.model = preflight(cfg, self.task)
        self.announce(self.model)

    def close(self):
        # Each network request has its own bounded lifetime.
        pass

    def announce(self, model, role='text'):
        language_results.note_ai_provider('openai', model, role=role)
        self.emit('Using OpenAI · ' + model, activeAIProcessingProvider='openai', activeAIProcessingModel=model)

    def respond(self, prompt, system='', *, schema=None, image=None, audio=None, video=None, role='text'):
        model = selected(self.cfg, 'local_video') if role == 'timing' else self.model
        if role == 'timing':
            self.announce(model, role)
        content = []
        if self.task == 'audio_descriptions':
            prompt += ('\nPlan for natural speech. Use at most about two short English words per second '
                       'or equivalent speaking time in the requested language. Allow a small pause. '
                       'Omit details that cannot fit, and skip a gap if a concise line will not fit.')
        if video is not None:
            content.append(dict(type='input_video_reference', execution='client', video_id=MEDIA_ID))
            prompt += video.instructions()
        if image is not None:
            content.append(dict(type='input_image', image_url=media_url('image/jpeg', image)))
        if audio is not None:
            content.append(dict(type='input_audio', audio_url=media_url('audio/wav', audio)))
        content.append(dict(type='input_text', text=prompt))
        messages = [dict(role='user', content=content)]
        output = {'verbosity': self.cfg['openAIDetail']}
        if schema:
            output['format'] = dict(type='json_schema', name='vidistudio_result',
                                    strict=True, schema=strict_schema(schema))
        body = dict(model=model, input=messages, store=False, include=['reasoning.encrypted_content'],
                    reasoning=dict(effort=self.cfg['openAIReasoning']), text=output,
                    max_output_tokens=32768, service_tier='default')
        if system:
            body['instructions'] = system
        if video is not None:
            body['tools'] = [dict(type='video_read', execution='client')]
        calls = set()
        for _ in range(MAX_TURNS):
            result = request('responses', json=body)
            if result.get('error'):
                raise error(400, result['error'].get('code'))
            items = result.get('output')
            if result.get('status') != 'completed' or not isinstance(items, list):
                raise OpenAIError('incomplete', 'OpenAI did not complete this request. Existing results were preserved.')
            returned = result.get('model')
            if isinstance(returned, str) and re.fullmatch(r'[a-zA-Z0-9_.-]{1,96}', returned):
                language_results.note_returned_model(returned, role)
            pending = []
            for item in items:
                kind = item.get('type', '')
                if not kind.endswith('_call'):
                    continue
                cid = item.get('call_id')
                if (video is None or kind not in ('video_metadata_call', 'video_read_call')
                        or item.get('execution') != 'client' or item.get('video_id') != MEDIA_ID
                        or not isinstance(cid, str) or not cid or cid in calls or len(calls) >= MAX_CALLS):
                    raise OpenAIError('media', 'OpenAI requested an unsupported video read. Try a shorter clip.')
                calls.add(cid)
                pending.append(video.answer(item))
            if not pending:
                if video is not None and not video.frames_read:
                    raise OpenAIError('media', 'OpenAI did not inspect any video frames. Existing results were preserved.')
                return result_text(items)
            messages.extend(items)  # Replay reasoning and tool calls in exact order.
            messages.extend(pending)
        raise OpenAIError('media', 'Video analysis reached its read limit. Try a shorter clip.')

    def transcribe(self, audio):
        if self.task != 'transcript' or not 0 < len(audio) < 25_000_000:
            raise ValueError('Choose a shorter audio segment for transcription.')
        self.announce(self.model)
        result = request('audio/transcriptions', files={'file': ('clip.wav', audio, 'audio/wav')},
                         data={'model': self.model})
        text = result.get('text')
        if not isinstance(text, str):
            raise OpenAIError('incomplete', 'OpenAI did not return a transcript.')
        return text.strip()
