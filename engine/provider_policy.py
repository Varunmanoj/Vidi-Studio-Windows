"""Source-first routing and the current, bundled capability catalogue."""
import json
import model_catalog
from pathlib import Path

GEMINI = 'gemini-developer'
OPENAI = 'openai'
TASKS = ('transcript', 'summary', 'audio_descriptions', 'screen_text', 'text_rewrite')
ALIASES = {
    'transcribe': 'transcript', 'reanalyze-transcript-segment': 'transcript',
    'youtube_transcript': 'transcript', 'local_video': 'transcript',
    'generate-summary': 'summary', 'generate-ad-cues': 'audio_descriptions',
    'reanalyze-segment': 'audio_descriptions', 'capture-frame': 'screen_text',
    'rewrite-cue': 'text_rewrite', 'translate-results': 'text_rewrite',
    'align-imported-text': 'text_rewrite', 'tts': 'tts_audio',
}
DEFAULTS = json.loads(Path(__file__).with_name('ai-defaults.json').read_text(encoding='utf-8'))
CATALOG = DEFAULTS['providerCatalog']
OPENAI_TUNING = {
    'openAISpeechRate': range(50, 151, 10),
    'openAISpeechPitch': range(80, 121, 5),
    'openAISpeechVolume': range(10, 101, 10),
}
SPEECH_FIELDS = frozenset((
    'ttsMode', 'geminiVoice', 'geminiVoiceName', 'openAISpeechModel', 'openAIVoice',
    *OPENAI_TUNING,
    'systemVoice', 'piperVoice', 'systemSpeechRate', 'systemSpeechPitch', 'systemSpeechVolume',
    'elevenlabsSpeech', 'sarvamSpeech', 'windowsVoice', 'windowsSpeech', 'piperSpeech',
    'systemSpeechVoice', 'windowsVoiceId', 'windowsVoiceName', 'piperVoiceName',
))


def local_video(project):
    # Bound to the original source. An attached file, downloaded soundtrack and
    # export view can never turn a YouTube project into a local analysis job.
    return bool(project and project.get('sourceType', 'upload') in ('upload', 'local', 'file')
                and not project.get('_exportView') and not project.get('cloudVideo')
                and not project.get('youtubeURL') and not project.get('youtubeVideoID'))


def provider(cfg, kind, project):
    if not local_video(project):
        return GEMINI
    task = ALIASES.get(kind, kind)
    if task not in TASKS:
        return GEMINI
    # A project pins only video work. OCR, text tools and voices retain their own routes.
    if task in ('transcript', 'summary', 'audio_descriptions'):
        selected = project.get('videoAnalysisProvider')
        if selected in (OPENAI, GEMINI):
            return selected
    override = (cfg.get('localProviderOverrides') or {}).get(task)
    value = override if override and override != 'default' else cfg.get('localAIProvider', GEMINI)
    if value not in (OPENAI, GEMINI):
        raise ValueError('Choose a supported local provider in Settings > AI.')
    return value


def speech_settings(cfg, project):
    if not project or not (project.get('sourceType') == 'youtube' or project.get('youtubeURL') or project.get('youtubeVideoID')):
        return cfg
    overrides = cfg.get('youtubeNarration') or {}
    # OpenAI narration is opt-in by source, including for older configurations.
    if cfg.get('ttsMode') == OPENAI and not overrides.get('ttsMode'):
        raise ValueError('Choose a YouTube narration voice in Settings > Narration.')
    return (cfg | {key: overrides.get(key) for key in OPENAI_TUNING}
            | {k: v for k, v in overrides.items() if k in SPEECH_FIELDS})


def openai_tuning(cfg):
    values = []
    for key, options in OPENAI_TUNING.items():
        value = cfg.get(key)
        values.append(int(value) if type(value) in (int, float) and value in options else 100)
    return tuple(values)


def openai_model(cfg, task, available):
    allowed = CATALOG['models'][task]
    if task == 'tts_audio':
        choice = cfg.get('openAISpeechModel', DEFAULTS['openAISpeechModel'])
    else:
        choice = (cfg.get('openAIModels') or {}).get(task, DEFAULTS['openAIModels'][task])
    if choice not in allowed or choice not in available:
        substitute = next((name for name in allowed if name in available), None)
        location = 'Narration' if task == 'tts_audio' else 'AI'
        hint = f' Select {substitute} in Settings > {location}.' if substitute else ' Check your model access in Settings > AI.'
        raise ValueError('The selected OpenAI model is unavailable or retiring.' + hint)
    return choice


def gemini_model(cfg, stage):
    policy = cfg['vertexModelPolicy']
    row = next((row for group in policy['projectModelGroups'] if not group.get('signInOnly')
                for row in group['rows'] if row['id'] == stage), {})
    fallback = row.get('fallback', row.get('stage', stage))
    model = cfg['models'].get(stage) or cfg['models'].get(fallback)
    capability = policy['stages'].get(row.get('stage', stage), 'multimodal')
    candidates = policy['preferred'][capability]
    if capability == 'transcription':
        candidates = candidates + policy['preferred']['multimodal']
    if model and model not in candidates and model.startswith('gemini-'):
        discovered = model_catalog.verified_gemini_capability(model)
        if discovered == capability or (capability == 'transcription' and discovered == 'multimodal'):
            return model
    if model not in candidates:
        label = {'multimodal': 'video', 'transcription': 'transcription', 'narration': 'narration'}[capability]
        raise ValueError(f'Choose a {label} model in Settings > AI. Select a current model such as {candidates[0]}.')
    return model
