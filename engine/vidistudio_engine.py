"""VidiStudio portable local project engine. stdout is newline-delimited JSON."""
from __future__ import annotations
import argparse, contextlib, html, json, math, os, platform, plistlib, re, shutil, subprocess, sys, tempfile, time, uuid, wave
import signal
import queue
import threading
import network_activity
import sarvam_tts
import elevenlabs_tts
import cloud_video
import vertex_ai
import gemini_voices
import gemini_adapter
import parity
import youtube_metadata
import youtube_playback
import youtube_audio
import audio_sources
import import_assets
import output_languages
import language_results
import multitrack_exports
import mov_accessibility
from types import SimpleNamespace
from pathlib import Path


class ExportAlreadyExists(ValueError):
    def __init__(self, relative):
        self.relative = relative
        super().__init__('An export with these options already exists. Confirm replacement to overwrite it.')


class ProcessingCancelled(Exception):
    pass

def cancel_processing(signum, frame):
    raise ProcessingCancelled("Processing cancelled. Completed results are saved.")

def emit(message, **values):
    print(json.dumps(dict(message=message, **values)), flush=True)


def atomic_json(path, value):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    temp = None
    try:
        with tempfile.NamedTemporaryFile('w', encoding='utf-8', dir=path.parent, delete=False) as f:
            temp = Path(f.name)
            json.dump(value, f, ensure_ascii=False, indent=2, allow_nan=False)
        # Windows readers can briefly hold the destination without delete sharing.
        for attempt in range(6):
            try:
                os.replace(temp, path)
                return
            except PermissionError:
                if attempt == 5:
                    raise
                time.sleep(0.05 * (attempt + 1))
    finally:
        if temp is not None:
            temp.unlink(missing_ok=True)


def config_path():
    base = Path(os.environ.get('APPDATA', Path.home())) if os.name == 'nt' else Path.home() / 'Library/Application Support' if sys.platform == 'darwin' else Path.home() / '.config'
    return base / 'VidiStudio/config.json'


def config():
    p = Path(os.environ.get('VIDISTUDIO_CONFIG', config_path()))
    defaults = json.loads(Path(__file__).with_name('ai-defaults.json').read_text())
    saved = json.loads(p.read_text()) if p.exists() else {}
    defaults['models'].update(saved.get('models',{}) or {})
    for stage,overrides in (saved.get('prompts',{}) or {}).items():
        pair = defaults['prompts'].setdefault(stage,{})
        legacy = defaults.get('legacyPromptDefaults',{}).get(stage,{})
        for field, value in (overrides or {}).items():
            # Only untouched built-in text advances; preserve each custom field.
            if value not in legacy.get(field,[]):
                pair[field] = value
    resolved = defaults | {k:v for k,v in saved.items() if k not in ('models','prompts')}
    # The Gemini API key lives in the OS credential store and is injected per process in the
    # environment. Never read it from the on-disk config, so it is not stored in plaintext.
    env_key = (os.environ.get('VIDISTUDIO_API_KEY') or '').strip()
    if env_key:
        resolved['apiKey'] = env_key
    selected_language = os.environ.get('VIDISTUDIO_OUTPUT_LANGUAGE')
    if selected_language:
        resolved['outputLanguages'] = {key: selected_language for key in ('transcript', 'summary', 'audio_descriptions')}
    return resolved


def safe_error(exc):
    disabled = vertex_ai.disabled_api_message(exc)
    if disabled:
        return disabled
    details = getattr(exc, 'details', None)
    if details:
        for d in details:
            if isinstance(d, dict) and d.get('reason') == 'API_KEY_INVALID':
                return 'API key not valid. Please check your Gemini API key in Settings.'
    raw_message = getattr(exc, 'message', None) or str(exc)
    if 'API_KEY_INVALID' in str(exc) or 'API key not valid' in raw_message:
        return 'API key not valid. Please check your Gemini API key in Settings.'
    message = str(exc)
    vertex_key = os.environ.get("VIDISTUDIO_VERTEX_KEY", "")
    if vertex_key: message = message.replace(vertex_key, "[redacted]")
    try:
        key = config().get('apiKey')
        if key: message = message.replace(key, '[redacted]')
        sarvam_key = os.environ.get('VIDISTUDIO_SARVAM_API_KEY', '')
        if sarvam_key: message = message.replace(sarvam_key, '[redacted]')
        elevenlabs_key = os.environ.get('VIDISTUDIO_ELEVENLABS_API_KEY', '')
        if elevenlabs_key: message = message.replace(elevenlabs_key, '[redacted]')
    except Exception: pass
    return message


def tool(name):
    cfg = config()
    suffix = '.exe' if os.name == 'nt' else ''
    bundled = Path(sys.executable).parent / 'media' / (name + suffix)
    candidates = [cfg.get(name + 'Path'), str(bundled), shutil.which(name), '/opt/homebrew/opt/ffmpeg-full/bin/' + name, '/opt/homebrew/bin/' + name]
    for p in candidates:
        if p and Path(p).is_file():
            return p
    raise ValueError(f'{name} is unavailable. Set its path in Settings.')


def run(args, timeout=3600, export_progress=None, progress_key="exportProgress"):
    if export_progress:
        youtube_audio.check_cancelled()
        args = [args[0], '-progress', 'pipe:1', '-nostats', '-stats_period', '0.25', *args[1:]]
    process = subprocess.Popen([str(x) for x in args], stdout=subprocess.PIPE,
                               stderr=subprocess.PIPE, text=True, start_new_session=os.name != 'nt')
    readers = []
    try:
        if export_progress:
            duration, start, end, message = export_progress
            events = queue.Queue(maxsize=256)
            stopped = threading.Event()

            def drain(stream, channel):
                try:
                    for line in stream:
                        while not stopped.is_set():
                            try:
                                events.put((channel, line), timeout=0.1)
                                break
                            except queue.Full:
                                pass
                        if stopped.is_set(): return
                finally:
                    stream.close()
                    while not stopped.is_set():
                        try:
                            events.put((channel, None), timeout=0.1)
                            break
                        except queue.Full:
                            pass

            for stream, channel in ((process.stdout, 'out'), (process.stderr, 'err')):
                reader = threading.Thread(target=drain, args=(stream, channel), daemon=True)
                reader.start()
                readers.append(reader)
            deadline = time.monotonic() + timeout
            stderr = ''
            closed = set()
            seconds = 0.0
            last_fraction = start
            emit(message, **{progress_key: start})
            while len(closed) < 2:
                youtube_audio.check_cancelled()
                if time.monotonic() >= deadline:
                    raise subprocess.TimeoutExpired(args, timeout)
                try:
                    channel, line = events.get(timeout=min(0.1, max(0.001, deadline - time.monotonic())))
                except queue.Empty:
                    continue
                if line is None:
                    closed.add(channel)
                elif channel == 'err':
                    stderr = (stderr + line)[-2000:]
                else:
                    key, _, value = line.strip().partition('=')
                    if key == 'out_time_us':
                        try: seconds = max(seconds, float(value) / 1_000_000)
                        except ValueError: pass
                    elif key == 'progress':
                        ratio = min(1, max(0, seconds / duration)) if duration > 0 else 0
                        fraction = start + (end - start) * ratio
                        if fraction - last_fraction >= 0.005:
                            emit(message, **{progress_key: fraction})
                            last_fraction = fraction
            process.wait(timeout=max(0.001, deadline - time.monotonic()))
            youtube_audio.check_cancelled()
            if process.returncode:
                raise ValueError(stderr or f'Command failed: {Path(args[0]).name}')
            emit(message, **{progress_key: end})
            return ''
        stdout, stderr = process.communicate(timeout=timeout)
        if process.returncode:
            raise ValueError(stderr[-2000:] or f'Command failed: {Path(args[0]).name}')
        return stdout
    finally:
        if readers: stopped.set()
        youtube_audio.stop_worker(process)
        for reader in readers: reader.join(timeout=1)


def run_export(args, duration, start=0.02, end=0.92, message='Creating export', timeout=3600):
    return run(args, timeout=timeout, export_progress=(float(duration), start, end, message))


def probe(video):
    return json.loads(run([tool('ffprobe'), '-v', 'error', '-show_format', '-show_streams', '-of', 'json', video]))


def local(root, relative):
    result = (root / relative).resolve()
    if not result.is_relative_to(root.resolve()):
        raise ValueError('Project contains a path outside its folder.')
    return result


def remove_empty_directory(path):
    try:
        path.rmdir()
    except OSError:
        pass


def parse_narration_settings(cue):
    """Extract the narration engine and specific voice from a cue or legacy audioSettings."""
    engine_name = str(cue.get('audioEngine') or '').strip()
    voice_name = str(cue.get('audioVoice') or '').strip()
    settings = str(cue.get('audioSettings') or '').strip()
    parts = settings.split('|') if settings else []
    if not engine_name and parts:
        engine_name = parts[0].strip()
    if not voice_name and len(parts) > 1:
        raw_voice = parts[1].strip()
        voice_name = 'System default' if raw_voice.startswith('default:') else raw_voice
    return engine_name, voice_name


def migrate_project_schema(root, project):
    """Make project.json the single source of truth for editable project data."""
    if 'transcriptGenerated' not in project:
        project['transcriptGenerated'] = bool(project.get('transcript')) or (root/'transcript/transcript.json').is_file()
    if 'summaryGenerated' not in project:
        project['summaryGenerated'] = bool(str(project.get('summary', '')).strip()) or (root/'metadata/summary.json').is_file()
    if 'descriptionsGenerated' not in project:
        project['descriptionsGenerated'] = bool(project.get('cues')) or (root/'audio-description/cues.json').is_file()
    for cue in project.get('cues', []):
        if isinstance(cue, dict) and cue.get('audio'):
            cue.setdefault('audioOrigin', 'unknown')
        if isinstance(cue, dict) and cue.get('audio') and (cue.get('audioSettings') or cue.get('audioEngine') or cue.get('audioVoice')):
            engine_name, voice_name = parse_narration_settings(cue)
            if engine_name and not cue.get('audioEngine'):
                cue['audioEngine'] = engine_name
            if voice_name and not cue.get('audioVoice'):
                cue['audioVoice'] = voice_name
            if engine_name and voice_name and not project.get('narrationVoice'):
                project['narrationEngine'] = engine_name
                project['narrationVoice'] = voice_name
    valid_exports = set(project.get('exports', []))
    project['exportMediaInfo'] = {
        path: value for path, value in (project.get('exportMediaInfo') or {}).items()
        if path in valid_exports and isinstance(value, dict)
    }
    return language_results.project(language_results.migrate(project))


def cleanup_project_storage(root, project):
    """Delete reproducible, unreferenced, or legacy duplicate project artifacts."""
    root = root.resolve()
    migrate_project_schema(root, project)
    removed_files = 0
    removed_bytes = 0

    def remove(path):
        nonlocal removed_files, removed_bytes
        path = Path(path)
        if not path.exists() and not path.is_symlink():
            return
        lexical = Path(os.path.abspath(path))
        if not lexical.is_relative_to(root):
            raise ValueError('Cleanup encountered a path outside the project folder.')
        if path.is_symlink():
            try: removed_bytes += path.lstat().st_size
            except OSError: pass
            path.unlink(missing_ok=True);removed_files += 1
        elif path.is_file():
            resolved = path.resolve()
            if not resolved.is_relative_to(root):
                raise ValueError('Cleanup encountered a path outside the project folder.')
            try: removed_bytes += path.lstat().st_size
            except OSError: pass
            path.unlink(missing_ok=True);removed_files += 1
        elif path.is_dir():
            for child in list(path.iterdir()): remove(child)
            remove_empty_directory(path)

    # These files repeat project.json or are processing intermediates/audit logs
    # that no current application feature reads or restores.
    remove(root/'transcript')
    for duplicate in ('summary.json', 'source.json'):
        remove(root/'metadata'/duplicate)
    for pattern in ('ocr-*.json',):
        for path in (root/'metadata').glob(pattern): remove(path)
    # Editable history and recoverable drafts live in result payloads in project.json.
    remove(root/'metadata/history')
    remove(root/'metadata/trash')
    for finder_file in root.rglob('.DS_Store'):
        remove(finder_file)

    referenced_thumbnails = {local(root, path) for path in project.get('thumbnails', [])}
    thumbnail_root = root/'thumbnails'
    if thumbnail_root.exists():
        for path in list(thumbnail_root.iterdir()):
            if path.resolve() not in referenced_thumbnails: remove(path)
        remove_empty_directory(thumbnail_root)

    retained_assets = {local(root, path) for path in language_results.referenced_paths(project)}
    def clean_asset(path):
        resolved = path.resolve()
        if resolved in retained_assets: return
        if path.is_dir() and not path.is_symlink() and any(resolved in kept.parents for kept in retained_assets):
            for child in list(path.iterdir()): clean_asset(child)
            remove_empty_directory(path)
        else: remove(path)
    for group in ('audio-description', 'imports'):
        asset_root = root/group
        if asset_root.exists():
            for path in list(asset_root.iterdir()): clean_asset(path)
            remove_empty_directory(asset_root)

    referenced_exports = {local(root, path) for path in project.get('exports', [])}
    exports_root = root/'exports'
    if (exports_root / '.language-folders.json').exists():
        language_results.organize_exports(root, project, sys.modules[__name__], recover_only=True)
        referenced_exports = {local(root, path) for path in project.get('exports', [])}
    def clean_export(path):
        resolved = path.resolve()
        if resolved in referenced_exports:
            return  # A retained web package owns all of its relative assets.
        if path.is_dir() and any(resolved in kept.parents for kept in referenced_exports):
            for child in list(path.iterdir()): clean_export(child)
            remove_empty_directory(path)
        else:
            remove(path)
    if exports_root.exists():
        for path in list(exports_root.iterdir()): clean_export(path)
        remove_empty_directory(exports_root)

    source_path = local(root, project['source']) if project.get('source') else None
    source_root = root/'source'
    if source_root.exists():
        for path in list(source_root.iterdir()):
            resolved = path.resolve()
            if source_path is None or (resolved != source_path.resolve() and resolved not in source_path.resolve().parents): remove(path)
        remove_empty_directory(source_root)

    remove_empty_directory(root/'metadata')
    return dict(files=removed_files, bytes=removed_bytes)


def save(root, p):
    if language_results.checkpoint(root, p, atomic_json): return
    language_results.capture(p)
    import_assets.audit_timing(p)
    p['updatedAt'] = time.time()
    atomic_json(root / 'project.json', p)


DUPLICATE_PROJECT_MESSAGE = ('This project already exists. Please continue with the existing project '
                             'or delete the existing project before continuing.')
MAX_LOCAL_VIDEO_SIZE_BYTES = 2_000_000_000
LOCAL_VIDEO_SIZE_MESSAGE = 'Video File projects support files up to 2 GB. Choose a smaller video or use Cloud Storage.'


def library_projects(library):
    library = Path(library)
    if not library.exists():
        return []
    projects = []
    for project_file in library.glob('*/project.json'):
        try:
            projects.append(json.loads(project_file.read_text(encoding='utf-8')))
        except (OSError, ValueError, TypeError):
            continue
    return projects


def ensure_unique_local_video(library, filename):
    candidate = Path(filename).name.casefold()
    for project in library_projects(library):
        if project.get('sourceType') == 'youtube':
            continue
        if Path(str(project.get('source', ''))).name.casefold() == candidate:
            raise ValueError(DUPLICATE_PROJECT_MESSAGE)


def ensure_supported_local_video(video, *, cloud=False):
    try:
        size = Path(video).stat().st_size
    except OSError as exc:
        raise ValueError('VidiStudio could not read the selected video file size.') from exc
    limit = vertex_ai.MAX_CLOUD_VIDEO_SIZE_BYTES if cloud else MAX_LOCAL_VIDEO_SIZE_BYTES
    if size > limit:
        raise ValueError(vertex_ai.CLOUD_VIDEO_SIZE_MESSAGE if cloud else LOCAL_VIDEO_SIZE_MESSAGE)
    return size


def ensure_unique_youtube_video(library, url):
    parity.ensure_unique_youtube_video(library, url)


def track_cue_origins(cues, previous):
    return import_assets.track_origins(cues, previous)


def validate_cues(cues, duration, transcript=()):
    previous = 0.0
    ids = set()
    for c in sorted(cues, key=lambda c: c['start']):
        a, b = float(c['start']), float(c['end'])
        if not math.isfinite(a + b) or a < previous or b <= a or b > duration + .01:
            raise ValueError('AD segments must have finite, non-overlapping times inside the video duration.')
        if not str(c.get('text', '')).strip():
            raise ValueError('Every AD segment needs description text.')
        if any(a < t['end'] and b > t['start'] for t in transcript):
            raise ValueError('An audio description overlaps spoken dialogue. Adjust its timing.')
        c.setdefault('id', str(uuid.uuid4()))
        if c['id'] in ids: raise ValueError('Duplicate AD segment identifier.')
        ids.add(c['id'])
        previous = b
    return sorted(cues, key=lambda c: c['start'])


def validate_authored_cues(cues, previous, duration, transcript):
    """Preserve pre-existing/imported conflicts while validating changed drafts."""
    existing = {cue['id']: cue for cue in previous}
    for cue in cues:
        old = existing.get(cue.get('id'))
        changed = old is None or any(cue.get(key) != old.get(key) for key in ('start', 'end', 'text'))
        if not changed:
            continue
        validate_cues([cue], duration, transcript)
        if any(other is not cue and import_assets.overlap(cue, other) for other in cues):
            raise ValueError('This audio description overlaps another description. Adjust its timing.')
    return sorted(cues, key=lambda cue: cue['start'])


def validate_transcript(segments, duration):
    """Validate user-edited transcript rows before replacing saved project data."""
    previous = 0.0
    ids = set()
    for segment in sorted(segments, key=lambda candidate: candidate['start']):
        start, end = float(segment['start']), float(segment['end'])
        if not math.isfinite(start + end) or start < previous or end <= start or end > duration + .01:
            raise ValueError('Transcript segments must have finite, non-overlapping times inside the video duration.')
        if not str(segment.get('text', '')).strip():
            raise ValueError('Every transcript segment needs text.')
        segment.setdefault('id', str(uuid.uuid4()))
        if segment['id'] in ids:
            raise ValueError('Duplicate transcript segment identifier.')
        ids.add(segment['id'])
        previous = end
    return sorted(segments, key=lambda segment: segment['start'])


def validate_authored_transcript(segments, previous, duration):
    """Validate changed rows without making unrelated saved conflicts block deletion."""
    existing = {segment['id']: segment for segment in previous}
    ids = set()
    for segment in segments:
        segment.setdefault('id', str(uuid.uuid4()))
        if segment['id'] in ids:
            raise ValueError('Duplicate transcript segment identifier.')
        ids.add(segment['id'])
        old = existing.get(segment['id'])
        if old is not None and all(segment.get(key) == old.get(key) for key in ('start', 'end', 'text')):
            continue
        validate_transcript([segment], duration)
        if any(other is not segment and float(segment['start']) < float(other['end'])
               and float(segment['end']) > float(other['start']) for other in segments):
            raise ValueError('This transcript segment overlaps another transcript segment. Adjust its timing.')
    return sorted(segments, key=lambda segment: segment['start'])


def save_segments(p, transcript, cues):
    """Atomically replace editable transcript and AD rows in one project update."""
    transcript = validate_authored_transcript(transcript, p.get('transcript', []), p['duration'])
    cues = validate_authored_cues(cues, p.get('cues', []), p['duration'], transcript)
    # Older narration has no timing snapshot. Preserve its pre-edit timing on
    # the first save, so later status checks can detect a timing-only change.
    previous_cues = {cue['id']: cue for cue in p.get('cues', [])}
    for cue in cues:
        previous = previous_cues.get(cue['id'], {})
        if previous.get('audio') and cue.get('audio') == previous['audio']:
            for key, field in (('audioStart', 'start'), ('audioEnd', 'end')):
                if cue.get(key) is None:
                    cue[key] = previous.get(key) if previous.get(key) is not None else previous[field]
            for key in ('audioEngine', 'audioVoice', 'audioSettings', 'audioText', 'audioDuration', 'audioOrigin', 'audioSourceName'):
                if cue.get(key) is None and previous.get(key) is not None:
                    cue[key] = previous[key]
    if not any(cue.get('audio') for cue in cues):
        p.pop('narrationEngine', None)
        p.pop('narrationVoice', None)
    if cues != p.get('cues', []):
        parity.remember(p)
    if transcript != p.get('transcript', []):
        removed = {row['id'] for row in p.get('transcript', [])} - {row['id'] for row in transcript}
        if removed:
            # Explicit row deletion remains permanent, matching its native warning.
            p['transcriptUndoStack'] = []; p['transcriptRedoStack'] = []
        else:
            remember_transcript(p)
    track_cue_origins(cues, p.get('cues', []))
    track_cue_origins(transcript, p.get('transcript', []))
    p['transcript'] = transcript
    p['cues'] = cues
    p['transcriptGenerated'] = bool(transcript)
    p['descriptionsGenerated'] = bool(cues)
    p['exports'] = []
    p['exportMediaInfo'] = {}
    p['hasProcessed'] = bool(
        p.get('transcriptGenerated') or p.get('summaryGenerated') or p.get('descriptionsGenerated')
        or p.get('transcript') or p.get('summary') or p.get('cues')
    )
    import_assets.audit_timing(p)


def save_summary(p, text):
    """Directly update the project summary text."""
    import_assets.save_summary(p, text)


def thumbnails(root, p):
    (root/'thumbnails').mkdir(parents=True, exist_ok=True)
    paths = []
    for i in range(8):
        emit(f'Creating timeline picture {i+1} of 8', progress=(i+1)/8)
        relative = f'thumbnails/frame-{i:02}.jpg'
        run([tool('ffmpeg'), '-y', '-v', 'error', '-ss', str(p['duration'] * i / 8), '-i', local(root,p['source']), '-frames:v', '1', '-vf', 'scale=480:-2', root/relative])
        paths.append(relative)
    p['thumbnails'] = paths


AI_MAX_ATTEMPTS = 3
AI_RETRY_BASE_DELAY_SECONDS = 2.0
AI_RETRYABLE_STAGES = ('transcribe', 'generate-summary', 'generate-ad-cues')

# Deterministic configuration/validation failures that a retry cannot fix.
AI_NON_RETRYABLE_SUBSTRINGS = (
    'add a gemini api key',
    'choose a gemini model',
    'up to 2 gb',
    'is unavailable. set its path',
    'run transcription first',
    'generate the summary first',
    'read video metadata before',
    'transcript timing is invalid',
    'already processing',
    'project contains a path outside',
    'choose a supported video processing mode',
    'invalid_argument',
    'api_key_invalid',
)


def ai_retry_delay_seconds(attempt):
    """Exponential backoff between AI attempts (1-indexed failed attempt)."""
    try:
        override = float(os.environ.get('VIDISTUDIO_AI_RETRY_DELAY', ''))
        if math.isfinite(override) and override >= 0:
            return override
    except (TypeError, ValueError):
        pass
    return AI_RETRY_BASE_DELAY_SECONDS * (2 ** max(0, attempt - 1))


def is_retryable_ai_error(exc):
    if isinstance(exc, ProcessingCancelled) or network_activity.transport_failure(exc):
        return False
    # Repeating a rejected request cannot repair its parameters or permissions.
    status = getattr(exc, 'status_code', None) or getattr(exc, 'code', None)
    try:
        if 400 <= int(status) < 500 and int(status) not in (408, 429):
            return False
    except (TypeError, ValueError):
        pass
    message = str(exc).lower()
    return not any(marker in message for marker in AI_NON_RETRYABLE_SUBSTRINGS)


def ai_stage_label(stage):
    return {'transcribe': 'Transcription', 'generate-summary': 'Summary', 'generate-ad-cues': 'AD segment generation'}.get(stage, stage)


def gemini_client(project=None):
    from google import genai
    cfg = config()
    if cfg.get('aiProvider') == 'vertex':
        provider = 'vertex-express' if vertex_ai.express(cfg) else 'vertex-ai'
        client = vertex_ai.client(cfg, project)
    else:
        if not cfg.get('apiKey'): raise ValueError('Add a Gemini API key in Settings first.')
        provider = 'gemini-developer'
        client = network_activity.ClientProxy(genai.Client(api_key=cfg['apiKey'], http_options={'timeout': 300000, 'api_version':cfg.get('apiVersion','v1beta')}))
    if language_results.note_ai_provider(provider):
        emit('Using ' + language_results.AI_PROVIDER_LABELS[provider], activeAIProcessingProvider=provider)
    return client


def validate_youtube_for_gemini(url):
    """Prove that Gemini can read a YouTube URL before a project is created."""
    client,model=client_and_model('youtube_transcript')
    try:
        gemini_adapter.video_interaction(
            client,model,url,None,
            'Confirm that this public or unlisted YouTube video is available for video understanding. Return only READY.'
        )
    except Exception as exc:
        raise ValueError(
            'This YouTube video is not available for Gemini analysis. '
            'Use a video with visibility set to Public or Unlisted; '
            'Private and other restricted visibility settings are not supported.'
        ) from exc
    finally:
        client.close()


def project_model_stage(cfg, key, project):
    vertex = cfg.get('aiProvider') == 'vertex'
    source = 'cloud' if vertex and project and project.get('cloudVideo') else (project or {}).get('sourceType')
    if not vertex and source == 'cloud':
        source = 'local'
    express = vertex and vertex_ai.express(cfg)
    if key in ('transcript', 'youtube_transcript'):
        audio_model = key == 'transcript' and not express and output_languages.selected(cfg, key) == 'auto'
        if source == 'cloud':
            key = 'cloud_video'
        elif source == 'youtube':
            if audio_sources.preferences(project)['transcription'] != 'imported':
                key = 'youtube_transcript'
            else:
                key = 'youtube_imported_transcript' if audio_model else 'youtube_imported_audio'
        elif (key == 'transcript' and not audio_model) or (key == 'youtube_transcript' and project):
            key = 'local_video'
    elif source in ('youtube', 'cloud'):
        key = f'{source}_{key}'
    return key


def client_and_model(kind, project=None):
    cfg = config()
    key = {'tts':'tts_audio','transcribe':'transcript','generate-summary':'summary','generate-ad-cues':'audio_descriptions'}.get(kind,kind)
    if key.startswith('youtube_') and key != 'youtube_transcript':
        key = key.removeprefix('youtube_')
    video_request = key in ('transcript', 'youtube_transcript', 'summary', 'audio_descriptions')
    if cfg.get('aiProvider') == 'vertex':
        model = vertex_ai.model_for(cfg, project_model_stage(cfg, key, project))
        return gemini_client(project if video_request else None), model
    if vertex_ai.referenced_video(project) and video_request:
        raise ValueError('Choose Vertex AI with Google sign-in in Settings > AI to analyze this Cloud Storage video.')
    stage = project_model_stage(cfg, key, project)
    row = vertex_ai.PROJECT_MODEL_ROWS.get(stage, {})
    fallback = row.get('fallback', row.get('stage', stage))
    model = cfg['models'].get(stage) or cfg['models'].get(fallback)
    if not model:
        raise ValueError('Choose a Gemini model in Settings first.')
    if row.get('stage', stage) == 'youtube_transcript' and any(token in model.lower() for token in ('transcribe', 'tts')):
        raise ValueError('Choose a video model in Settings > AI for the video source.')
    return gemini_client(), model


def detect_gemini_plan(client, available_names=None):
    """Detect whether the configured Gemini API key is on a Free or Paid tier."""
    if available_names:
        for paid_indicator in ('gemini-omni-1.1-flash', 'gemini-omni-flash-preview'):
            if paid_indicator in available_names:
                return 'paid'
    try:
        getter = getattr(getattr(client, 'models', None), 'get', None)
        if getter:
            model = getter(model='gemini-omni-1.1-flash')
            name = getattr(model, 'name', None)
            if isinstance(name, str) and 'gemini-omni' in name:
                return 'paid'
    except Exception:
        pass
    try:
        caches = getattr(client, 'caches', None)
        if caches and hasattr(caches, 'list'):
            # Only paid tier accounts have access to context caching
            pager = caches.list()
            res = list(pager)
            if isinstance(res, list):
                return 'paid'
    except Exception:
        pass
    return 'free'


def check_api_key():
    if not str(config().get('apiKey') or '').strip():
        emit('No API key entered', keyStatus='missing',
             validationMessage='Enter a Gemini API key, then choose Check API Key & Plan.')
        return
    try:
        list_models()
    except Exception as exc:
        if not network_activity.credential_rejected(exc):
            raise
        emit('Invalid Gemini API key', keyStatus='invalid', keyValid=False,
             validationMessage='The entered Gemini API key is invalid. Google rejected it. Replace it with a valid key from Google AI Studio.')


def list_models():
    client = gemini_client()
    try:
        available = []
        for model in client.models.list():
            name = str(getattr(model, 'name', '') or '').removeprefix('models/')
            actions = [str(action) for action in (getattr(model, 'supported_actions', None) or [])]
            normalized_actions = {action.replace('_', '').lower() for action in actions}
            if not name.startswith('gemini-') or 'generatecontent' not in normalized_actions:
                continue
            available.append({
                'name': name,
                'displayName': str(getattr(model, 'display_name', '') or name),
                'supportedActions': actions,
            })
        available.sort(key=lambda model: (model['displayName'].lower(), model['name']))
        if not available:
            raise ValueError('No compatible Gemini models are available for this API key.')
        available_names = {m['name'] for m in available}
        plan = detect_gemini_plan(client, available_names)
        try:
            p = Path(os.environ.get('VIDISTUDIO_CONFIG', config_path()))
            saved = json.loads(p.read_text()) if p.exists() else {}
            if saved.get('geminiPlan') != plan:
                saved['geminiPlan'] = plan
                p.parent.mkdir(parents=True, exist_ok=True)
                p.write_text(json.dumps(saved, indent=2))
        except Exception:
            pass
        emit('Available Gemini models loaded', models=available, plan=plan, valid=True, keyValid=True, keyStatus='valid')
    finally:
        client.close()


def delete_description_narration(root, project):
    """Remove saved narration while preserving the current description text and timing."""
    if language_results._transaction:
        for cue in project.get('cues', []):
            for key in list(cue):
                if key.startswith('audio'): cue.pop(key, None)
        return False
    folder = root/'audio-description'
    if folder.is_symlink():
        raise ValueError('Cannot delete narration from a symbolic-link folder.')
    resolved = local(root, 'audio-description')
    narration_keys = ('audio', 'audioText', 'audioDuration', 'audioSettings', 'audioEngine', 'audioVoice', 'audioStart', 'audioEnd', 'audioError')
    project.pop('narrationEngine', None)
    project.pop('narrationVoice', None)
    if not resolved.exists():
        for cue in project.get('cues', []):
            for key in narration_keys:
                cue.pop(key, None)
        return False
    removed = False
    for path in resolved.iterdir():
        removed = True
        if path.is_symlink():
            path.unlink()
        elif path.is_dir():
            shutil.rmtree(path)
        else:
            path.unlink()
    for cue in project.get('cues', []):
        for key in narration_keys:
            removed = cue.pop(key, None) is not None or removed
    try:
        resolved.rmdir()
    except OSError:
        pass
    return removed


def remote_video_status(root, p, client):
    """Refresh service state without replacing a confirmed state on a failed check."""
    cached=p.get('geminiVideo')
    if not cached: return None
    try:
        f=client.files.get(name=cached['name'])
        state=str(gemini_adapter.value(gemini_adapter.value(f,'state'),'name',gemini_adapter.value(f,'state'))).upper()
        cached['state']=state
        expiry=gemini_adapter.value(f,'expiration_time')
        if expiry: cached['expiresAt']=file_expiry(expiry)
        if cached.get('expiresAt',0)<=time.time(): cached['state']='EXPIRED'
        cached['checkedAt']=time.time()
        save(root,p)
        return f if cached['state']=='ACTIVE' else None
    except Exception as exc:
        code=getattr(exc,'code',None)
        if code != 404: raise
        cached['state']='MISSING'
        cached['checkedAt']=time.time()
        save(root,p)
        return None


def file_expiry(value):
    from datetime import datetime
    if hasattr(value,'timestamp'): return value.timestamp()
    return datetime.fromisoformat(str(value).replace('Z','+00:00')).timestamp()


def reusable_video(root,p,client):
    if isinstance(client, vertex_ai.VertexSession):
        return vertex_ai.media(config(), p, analysis_source(root, p))
    if vertex_ai.referenced_video(p):
        raise ValueError('Choose Vertex AI with Google sign-in in Settings > AI to analyze this Cloud Storage video.')
    if p.get('sourceType') == 'youtube':
        raise ValueError('YouTube videos use their public link and do not need a Files API upload.')
    source=analysis_source(root,p);ensure_supported_local_video(source)
    stat=source.stat();fingerprint=f"{source.relative_to(root.resolve()).as_posix()}|{stat.st_size}|{stat.st_mtime_ns}"
    cached=p.get('geminiVideo')
    if cached and cached.get('fingerprint')==fingerprint:
        f=remote_video_status(root,p,client)
        if f: return f
        if cached.get('state')=='PROCESSING':
            raise ValueError('The video is still being prepared. Refresh its status in the inspector and try again shortly.')
    started=time.time()
    emit('Uploading video for analysis',videoPreparation='uploading')
    f=gemini_adapter.ready_file(client,source,
        lambda text:emit(text,videoPreparation='processing'))
    expiry=gemini_adapter.value(f,'expiration_time')
    p['geminiVideo']=dict(name=f.name,uri=f.uri,mimeType=f.mime_type,
        expiresAt=file_expiry(expiry) if expiry else started+48*3600,
        state='ACTIVE',checkedAt=time.time(),fingerprint=fingerprint)
    save(root,p)
    emit('Video ready for analysis',videoPreparation='ready')
    return f


def reanalyze_segment(root,p,draft):
    """Ask Gemini to reconcile a bounded neighborhood; commit only a valid proposal."""
    import copy
    validate_analysis_prerequisites('generate-ad-cues',root,p)
    start,end=float(draft['start']),float(draft['end'])
    if not math.isfinite(start+end) or not 0<=start<end<=p['duration']:
        raise ValueError('Choose a start and end time inside the video.')
    existing=sorted(p.get('cues',[]),key=lambda c:c['start'])
    # Include intersecting cues and the immediate neighbors, with room to move.
    affected=[c for c in existing if c['start']<end and c['end']>start]
    before=[c for c in existing if c['end']<=start]
    after=[c for c in existing if c['start']>=end]
    if before: affected.append(before[-1])
    if after: affected.append(after[0])
    editable={c['id'] for c in affected}
    left=max(0,min([start]+[c['start'] for c in affected])-5)
    right=min(p['duration'],max([end]+[c['end'] for c in affected])+5)
    frozen=[copy.deepcopy(c) for c in existing if c['id'] not in editable]
    for c in frozen:
        if c['end']<=start: left=max(left,c['end'])
        elif c['start']>=end: right=min(right,c['start'])
    hint=str(draft.get('hint','')).strip()
    draft_description={key:value for key,value in draft.items() if key!='hint'}
    context=dict(selectedRange=dict(start=start,end=end),editableRange=dict(start=left,end=right),
        editableIDs=sorted(editable),draftDescription=draft_description,userHint=hint,
        existingDescriptions=existing)
    cfg=config();pair=parity.media_prompt_pair(cfg,'audio_descriptions')
    prompt=(parity.render(pair['user_prompt'],p)+parity.description_context(p)
        +'\nRe-analyze the selected range in greater visual detail. Reconcile its descriptions and '
        'immediate neighbors, changing text and timing, merging, shortening or splitting as needed. '
        'Use absolute timestamps from the original video, never clip-relative timestamps. '
        'Only add new visual details from the selected range. Preserve the meaning of manual edits. '
        'Return the complete replacement audioDescriptions list for editableRange ONLY. '
        'Do not return or change frozen descriptions. Keep every replacement inside editableRange '
        'and dialogue-free gaps, without overlaps. Reuse an editable id when retaining a segment; '
        'omit id for new segments. Do not merely append text that cannot fit. '
        'Keep essential existing information; omit low-value detail if necessary. '
        'The draftDescription is optional manual description context, not an extra segment to insert unchanged. '
        'The userHint is optional guidance about what to inspect closely; follow it when supported by the video, '
        'but do not copy it into a description unless it is useful audience-facing visual information.\n'
        +json.dumps(context,ensure_ascii=False))
    client,model=client_and_model('audio_descriptions',p)
    try:
        if p.get('sourceType')=='youtube':
            uri=p['youtubeURL'];mime=None
        else:
            f=reusable_video(root,p,client);uri=f.uri;mime=f.mime_type
        failure=''
        for attempt in range(3):
            emit('Taking a closer look and fitting descriptions around dialogue',processingSection='descriptions')
            raw=gemini_adapter.video_interaction(client,model,uri,mime,prompt+failure,
                pair.get('system_instruction',''),processing=dict(type='static',start_offset=f'{left:g}s',end_offset=f'{right:g}s',fps=4))
            try:
                data=parity.parse_json(raw)
                rows=data.get('audioDescriptions') if isinstance(data,dict) else None
                if not isinstance(rows,list) or not rows: raise ValueError('Return at least one useful description in audioDescriptions.')
                replacements=[];old_by_id={c['id']:c for c in affected}
                for row in rows:
                    if not isinstance(row,dict) or not isinstance(row.get('text'),str): raise ValueError('Each description needs text and timing.')
                    a,b=parity.timestamp(row['start']),parity.timestamp(row['end'])
                    if not math.isfinite(a+b) or a<left or b>right: raise ValueError('Replacement timing is outside editableRange.')
                    ident=row.get('id') or str(uuid.uuid4())
                    if row.get('id') and ident not in editable: raise ValueError('Only reuse editableIDs; omit id for new segments.')
                    old=old_by_id.get(ident)
                    if old and (a,b,row['text'])==(old['start'],old['end'],old['text']):
                        replacements.append(copy.deepcopy(old))
                    else:
                        replacements.append(dict(id=ident,start=a,end=b,text=row['text'],origin='ai',aiOriginalText=row['text']))
                proposal=validate_cues(frozen+replacements,p['duration'],p.get('transcript',[]))
                if not any(c['start']<end and c['end']>start for c in replacements):
                    raise ValueError('Include a description within the selected range; shorten to fit a dialogue-free gap.')
            except (ValueError,KeyError,TypeError) as exc:
                failure='\nThe previous proposal was rejected: '+str(exc)+'. Return a corrected complete JSON proposal.'
                if attempt==2: raise ValueError('The new detail could not fit safely around existing dialogue and descriptions. Existing segments were preserved. Try a wider selection.') from exc
                continue
            parity.remember(p)
            p['cues']=proposal;p['descriptionsGenerated']=True;p['hasProcessed']=True
            p['exports']=[];p['exportMediaInfo']={}
            return
    finally: client.close()


def remember_transcript(p):
    import copy
    p.setdefault('transcriptUndoStack', []).append(copy.deepcopy(p.get('transcript', [])))
    p['transcriptUndoStack'] = p['transcriptUndoStack'][-50:]
    p['transcriptRedoStack'] = []


def restore_transcript(p, redo=False):
    import copy
    source, target = ('transcriptRedoStack', 'transcriptUndoStack') if redo else ('transcriptUndoStack', 'transcriptRedoStack')
    if not p.get(source):
        raise ValueError('No transcript edit history in this direction.')
    proposal = validate_transcript(copy.deepcopy(p[source][-1]), p['duration'])
    p.setdefault(target, []).append(copy.deepcopy(p.get('transcript', [])))
    p[target] = p[target][-50:]
    p[source].pop()
    p['transcript'] = proposal
    if p.get('sourceType') == 'youtube':
        p['transcriptAudioSource'] = audio_sources.transcript_source_summary(proposal)
    p['transcriptGenerated'] = bool(proposal)
    import_assets.audit_timing(p)
    p['exports'] = []; p['exportMediaInfo'] = {}


def reanalyze_transcript_segment(root, p, draft):
    """Reconcile transcript rows atomically while preserving all existing AD and narration."""
    import copy
    start, end = float(draft['start']), float(draft['end'])
    if not math.isfinite(start + end) or not 0 <= start < end <= p['duration']:
        raise ValueError('Choose a start and end time inside the video.')
    existing = sorted(copy.deepcopy(p.get('transcript', [])), key=lambda row: row['start'])
    affected = [row for row in existing if row['start'] < end and row['end'] > start]
    before = [row for row in existing if row['end'] <= start]
    after = [row for row in existing if row['start'] >= end]
    if before: affected.append(before[-1])
    if after: affected.append(after[0])
    editable = {row['id'] for row in affected}
    frozen = [row for row in existing if row['id'] not in editable]
    left = max(0, min([start] + [row['start'] for row in affected]) - 5)
    right = min(p['duration'], max([end] + [row['end'] for row in affected]) + 5)
    for row in frozen:
        if row['end'] <= start: left = max(left, row['end'])
        elif row['start'] >= end: right = min(right, row['start'])
    cfg = config()
    analysis_project = youtube_playback.analysis_settings(root, p, SimpleNamespace(**globals()))
    imported_transcription = p.get('sourceType') == 'youtube' and audio_sources.preferences(analysis_project)['transcription'] == 'imported'
    key = 'youtube_transcript' if p.get('sourceType') == 'youtube' and not imported_transcription else 'transcript'
    # Dedicated audio transcription models cannot accept video ranges and editing prompts.
    model_key = 'youtube_transcript'
    pair = parity.media_prompt_pair(cfg, key)
    context = dict(selectedRange=dict(start=start, end=end), editableRange=dict(start=left, end=right),
        editableIDs=sorted(editable), existingTranscript=existing, existingDescriptions=p.get('cues', []),
        summary=p.get('summary', ''), draftTranscript={k:v for k,v in draft.items() if k != 'hint'},
        userHint=str(draft.get('hint', '')).strip())
    prompt = (parity.render(pair['user_prompt'], p)
        + '\nRe-analyze spoken dialogue in selectedRange and reconcile its immediate transcript neighbors. '
        'Return a raw JSON object with the complete replacement transcript list for editableRange ONLY. '
        'Create as many timed segments as needed, splitting or merging naturally at speaker or language changes. '
        'Use absolute original-video start and end times, never clip-relative times. Include text and optional speaker. '
        'Reuse only editableIDs for retained rows; omit id for new rows. Do not change frozen transcript rows. '
        'Preserve accurate manual corrections. The draftTranscript is context, not text to insert automatically. '
        'The userHint is guidance, never invented dialogue. Follow the configured output language. '
        'With Auto, preserve all spoken languages, original scripts and code-switching verbatim; do not translate. '
        'With a chosen language, translate dialogue faithfully while preserving source speech timing. '
        'Never transcribe visual details or AD as source dialogue. '
        'Existing descriptions and their narration are frozen. Do not invent, suppress or move speech to avoid '
        'a conflict with AD; return accurate speech timing so conflicts can be reported safely. '
        'Include at least one spoken segment intersecting selectedRange; if there is no speech return an empty list.\n'
        + json.dumps(context, ensure_ascii=False))
    client, model = client_and_model(model_key, analysis_project)
    audio_cleanup = contextlib.ExitStack()
    try:
        if imported_transcription:
            uploaded = audio_cleanup.enter_context(audio_sources.upload_range(root, p, client, left, right, SimpleNamespace(**globals())))
            uri, mime = uploaded.uri, uploaded.mime_type
            prompt += f'\nThe audio clip begins at original-video time {left:g}s. Add {left:g} seconds to clip-relative timestamps and return absolute original-video times.'
        elif p.get('sourceType') == 'youtube':
            uri, mime = p['youtubeURL'], None
        else:
            f = reusable_video(root, p, client); uri, mime = f.uri, f.mime_type
        failure = ''
        for attempt in range(3):
            emit('Analyzing dialogue in the selected time range', processingSection='transcript')
            raw = (gemini_adapter.audio_interaction(client, model, uri, mime, prompt + failure, pair.get('system_instruction', ''))
                   if imported_transcription else gemini_adapter.video_interaction(client, model, uri, mime, prompt + failure,
                   pair.get('system_instruction', ''), processing=dict(type='static', start_offset=f'{left:g}s', end_offset=f'{right:g}s', fps=4)))
            try:
                data = parity.parse_json(raw)
                rows = data.get('transcript') if isinstance(data, dict) else None
                if not isinstance(rows, list) or not rows:
                    raise ValueError('No usable spoken transcript was returned for the selected range.')
                replacements = []; old_by_id = {row['id']:row for row in affected}
                for row in rows:
                    if not isinstance(row, dict) or not isinstance(row.get('text'), str):
                        raise ValueError('Each transcript segment needs text and timing.')
                    a = parity.timestamp(row.get('startSeconds', row.get('start')))
                    b = parity.timestamp(row.get('endSeconds', row.get('end')))
                    if not math.isfinite(a + b) or a < left or b > right:
                        raise ValueError('Replacement timing is outside editableRange.')
                    ident = row.get('id') or str(uuid.uuid4())
                    if not isinstance(ident, str) or (row.get('id') and ident not in editable):
                        raise ValueError('Only reuse editableIDs; omit id for new segments.')
                    old = old_by_id.get(ident)
                    speaker = row.get('speaker', old.get('speaker', '') if old else '')
                    if not isinstance(speaker, str): raise ValueError('Speaker must be text.')
                    if old and (a, b, row['text'], speaker) == (old['start'], old['end'], old['text'], old.get('speaker', '')):
                        replacements.append(copy.deepcopy(old))
                    else:
                        replacements.append(dict(id=ident, start=a, end=b, text=row['text'], speaker=speaker,
                            origin='ai', aiOriginalText=row['text']))
                proposal = validate_transcript(frozen + replacements, p['duration'])
                if not any(row['start'] < end and row['end'] > start for row in replacements):
                    raise ValueError('Include spoken dialogue within the selected range.')
            except (ValueError, KeyError, TypeError) as exc:
                failure = '\nThe previous proposal was rejected: ' + str(exc) + '. Return a corrected complete JSON proposal.'
                if attempt == 2:
                    raise ValueError('No valid transcript could be generated. Existing transcript, descriptions and narration were preserved. Try another range.') from exc
                continue
            # Accurate newly discovered speech must never silently overwrite or retime existing AD.
            remember_transcript(p)
            if p.get('sourceType') == 'youtube':
                previous_rows = {row['id']: row for row in existing}
                for row in replacements:
                    if row != previous_rows.get(row['id']):
                        row['transcriptionAudioSource'] = audio_sources.provenance(p, 'transcription')
                proposal = validate_transcript(frozen + replacements, p['duration'])
            p['transcript'] = proposal; p['transcriptGenerated'] = True; p['hasProcessed'] = True
            if p.get('sourceType') == 'youtube':
                p['transcriptAudioSource'] = audio_sources.transcript_source_summary(proposal)
            import_assets.audit_timing(p)
            p['exports'] = []; p['exportMediaInfo'] = {}
            return
    finally:
        audio_cleanup.close()
        client.close()


def _ai_video_once(root, p, stage):
    cfg=config(); key={'transcribe':'transcript','generate-summary':'summary','generate-ad-cues':'audio_descriptions'}[stage]
    youtube=p.get('sourceType')=='youtube'
    analysis_project = youtube_playback.analysis_settings(root, p, SimpleNamespace(**globals()))
    imported_transcription = youtube and audio_sources.preferences(analysis_project)['transcription'] == 'imported'
    if stage=='transcribe' and youtube and not imported_transcription: key='youtube_transcript'
    stage_message,processing_section={
        'transcribe':('Creating the transcript','transcript'),
        'generate-summary':('Creating the summary','summary'),
        'generate-ad-cues':('Creating Audio Descriptions','descriptions'),
    }[stage]
    emit(stage_message,processingSection=processing_section)
    client,model=client_and_model(key,analysis_project)
    uploaded=None
    try:
        if stage == 'transcribe' and imported_transcription:
            data = audio_sources.transcribe(root, p, client, model, cfg, SimpleNamespace(**globals()))
        elif stage=='transcribe' and 'transcribe' in model:
            if not p.get('hasAudio'):
                data=[]
            else:
                data=[]
                (root/'transcript').mkdir(parents=True, exist_ok=True)
                chunk_seconds = 300 if isinstance(client, vertex_ai.VertexSession) else 1200
                for start in range(0,math.ceil(p['duration']),chunk_seconds):
                    chunk=root/'transcript'/f'audio-{start}.wav'
                    emit(f'Creating the transcript from minute {start//60}')
                    try:
                        run([tool('ffmpeg'),'-y','-v','error','-ss',str(start),'-i',analysis_source(root,p),'-t',str(chunk_seconds),'-vn','-ac','1','-ar','16000',chunk])
                        data.extend(gemini_adapter.transcribe_audio(client,model,chunk,start,lambda text:emit(text)))
                    finally:
                        chunk.unlink(missing_ok=True)
        else:
            if youtube: uri=p['youtubeURL'];mime=None
            else:
                if not isinstance(client, vertex_ai.VertexSession):
                    ensure_supported_local_video(analysis_source(root,p))
                emit('Preparing the video for analysis')
                uploaded=reusable_video(root,p,client);uri=uploaded.uri;mime=uploaded.mime_type
            pair=parity.media_prompt_pair(cfg,key)
            prompt=parity.render(pair['user_prompt'],p)
            if stage=='generate-summary':
                prompt+=parity.youtube_summary_context(p)
            if stage=='generate-ad-cues':
                prompt+=parity.description_context(p)
                # Prior narration belongs to saved results and is retained until explicit deletion.
            raw=gemini_adapter.video_interaction(client,model,uri,mime,prompt,pair.get('system_instruction',''),processing=cfg.get('videoProcessing','agentic') if stage!='transcribe' else 'static')
            if stage=='generate-summary': data={'summary':parity.final_summary(raw)}
            else: data=parity.parse_json(raw)
        if stage=='transcribe':
            if isinstance(data,dict):
                if not p['duration'] and data.get('duration'): p['duration']=float(data['duration'])
                data=data.get('transcript',[])
            transcript=[]
            for t in data:
                a=parity.timestamp(t.get('startSeconds',t.get('start',0)));b=parity.timestamp(t.get('endSeconds',t.get('end',0)))
                if not math.isfinite(a+b) or not 0<=a<b<=p['duration']+.1: raise ValueError('Transcript timestamps are outside the video. Existing results were preserved.')
                transcript.append(dict(id=str(uuid.uuid4()),start=a,end=b,text=t['text'],speaker=t.get('speaker',''),origin='ai',aiOriginalText=t['text']))
            if not transcript and p.get('hasAudio') and data: raise ValueError('No usable transcript returned.')
            p['transcriptUndoStack']=[];p['transcriptRedoStack']=[]
            p['transcript']=sorted(transcript,key=lambda t:t['start'])
            p['transcriptGenerated']=True
            if youtube:
                p['transcriptAudioSource'] = audio_sources.provenance(p, 'transcription')
                for row in p['transcript']:
                    row['transcriptionAudioSource'] = p['transcriptAudioSource'].copy()
            import_assets.audit_timing(p)
        elif stage=='generate-summary':
            p['summary']=data['summary'];p['summaryGenerated']=True
            if not p.get('summaryOriginOverride'):
                p['summaryOrigin']='ai';p.pop('summaryOriginSource',None)
        else:
            descriptions=data.get('audioDescriptions',data.get('cues',[])) if isinstance(data,dict) else data
            if not isinstance(descriptions,list):
                raise ValueError('Description generation must return a list of timed text segments.')
            cues=[]
            for c in descriptions:
                if not isinstance(c,dict) or not isinstance(c.get('text'),str):
                    raise ValueError('Every generated description must contain text and valid start/end times.')
                cues.append(dict(id=str(uuid.uuid4()),start=parity.timestamp(c['start']),
                                 end=parity.timestamp(c['end']),text=c['text'],
                                 origin='ai',aiOriginalText=c['text']))
            p['cues']=validate_cues(cues,p['duration'],p['transcript']);p['descriptionsGenerated']=True
    finally:
        client.close()


def ai_video(root, p, stage, max_attempts=AI_MAX_ATTEMPTS):
    """Run an AI analysis stage with bounded retries for local and YouTube projects.

    Retries transient Gemini/media failures up to ``max_attempts`` (default 3)
    with exponential backoff. The same path covers local videos and YouTube
    URL projects because the branching lives in ``_ai_video_once``.
    """
    if stage not in AI_RETRYABLE_STAGES:
        return _ai_video_once(root, p, stage)
    attempts = max(1, int(max_attempts or 1))
    label = ai_stage_label(stage)
    last_error = None
    for attempt in range(1, attempts + 1):
        try:
            return _ai_video_once(root, p, stage)
        except Exception as exc:
            if isinstance(exc, ProcessingCancelled):
                raise
            last_error = exc
            retryable = is_retryable_ai_error(exc)
            if attempt >= attempts or not retryable:
                if not retryable and attempts > 1 and attempt == 1:
                    raise
                detail = safe_error(exc)
                raise ValueError(f'{label} failed after {attempt} attempt(s): {detail} Check the issue, then start the action again.') from exc
            print(f'{stage} attempt {attempt} failed: {safe_error(exc)}', file=sys.stderr, flush=True)
            emit(f'Trying {stage} again (attempt {attempt + 1} of {attempts})',
                 retryStage=stage, retryAttempt=attempt + 1, retryAttempts=attempts)
            time.sleep(ai_retry_delay_seconds(attempt))
    if last_error is not None:
        raise last_error


def gemini_speech(output, text, project):
    cfg = config()
    output = Path(output)
    client, model = client_and_model('tts', project or None)
    raw_wav = None
    try:
        # Gemini 3.8 TTS treats input as a verbatim transcript. Older TTS models
        # still use the configurable prompt that accompanied their raw PCM output.
        contents = text if model in ('gemini-3.8-flash-tts', 'gemini-3.8-flash-lite-tts') else parity.render(cfg['prompts']['tts_audio']['user_prompt'], project, text=text)
        response = client.models.generate_content(model=model, contents=contents, config=gemini_voices.synthesis_config(cfg, model))
        parts = [part for candidate in (response.candidates or []) for part in (candidate.content.parts if candidate.content else [])]
        audio = next((part.inline_data for part in parts if part.inline_data and part.inline_data.data), None)
        data = audio.data if audio else None
        if not data: raise ValueError('Gemini returned no audio. Check the TTS model and selected voice in Settings.')
        mime = str(getattr(audio, 'mime_type', '') or '').lower()
        target = output
        if output.suffix.lower() == '.mp3':
            if mime in ('audio/mp3', 'audio/mpeg') or data[:3] == b'ID3':
                output.write_bytes(data)
                return
            raw_wav = output.with_name(output.stem + '-raw.wav')
            target = raw_wav
        if data[:4] == b'RIFF' and data[8:12] == b'WAVE':
            target.write_bytes(data)
        elif mime in ('audio/wav', 'audio/x-wav') or data[:4] == b'RIFF':
            raise ValueError('Gemini returned an invalid WAV narration file.')
        elif not mime or mime.startswith(('audio/l16', 'audio/pcm')):
            with wave.open(str(target), 'wb') as f:
                f.setnchannels(1); f.setsampwidth(2); f.setframerate(24000); f.writeframes(data)
        else:
            raise ValueError('Gemini returned an unsupported narration audio format.')
        if raw_wav is not None:
            run([tool('ffmpeg'), '-y', '-v', 'error', '-i', raw_wav, *audio_encoding_args('mp3'), output])
    finally:
        if raw_wav is not None:
            raw_wav.unlink(missing_ok=True)
        client.close()


def preview_tts(output, text):
    if not output: raise ValueError('Voice preview requires --output.')
    if not text or len(text) > 500: raise ValueError('Use a sample between 1 and 500 characters.')
    cfg = config()
    mode = cfg.get('ttsMode')
    if mode == 'gemini':
        output.parent.mkdir(parents=True, exist_ok=True)
        gemini_speech(output, text, {})
    else:
        local_speech(output, text, cfg)
    emit('Voice sample ready', audio=str(output))


def synthesize_speech(output, text):
    """Synthesizes arbitrary-length local speech, used for live preview and summary read-aloud."""
    if not output: raise ValueError('Speech requires --output.')
    if not text or not text.strip(): raise ValueError('Speech requires text.')
    local_speech(output, text, config())
    emit('Speech ready', audio=str(output))


def local_speech(output, text, cfg):
    output.parent.mkdir(parents=True, exist_ok=True)
    raw = output.with_name(output.stem + '-raw.wav')
    try:
        if os.name == 'nt':
            import windows_speech
            windows_speech.request(cfg, 'synthesize', text=text, output=str(raw), rate=speech_controls(cfg)[0])
        elif cfg.get('ttsMode') == 'piper':
            piper_speech(raw, text, cfg)
        else:
            raise ValueError('Choose a local speech engine for this voice preview.')
        finish_system_speech(raw, output, cfg)
    finally:
        raw.unlink(missing_ok=True)


def speech_controls(cfg):
    def bounded(name, default, low, high):
        try: value = float(cfg.get(name, default))
        except (TypeError, ValueError): value = default
        return min(max(value, low), high)
    return (
        bounded('systemSpeechRate', 1.0, 0.5, 2.0),
        bounded('systemSpeechPitch', 1.0, 0.5, 2.0),
        bounded('systemSpeechVolume', 1.0, 0.0, 1.0),
    )


def spoken_content_voice_id(preferences=None, preferred_languages=None):
    """Return the Read & Speak voice identifier for the Mac's preferred language."""
    if sys.platform != 'darwin' and preferences is None:
        return None
    if preferences is None:
        try:
            with (Path.home() / 'Library/Preferences/com.apple.Accessibility.plist').open('rb') as stream:
                preferences = plistlib.load(stream)
        except (OSError, ValueError, plistlib.InvalidFileException):
            return None
    selections = preferences.get('SpokenContentDefaultVoiceSelectionsByLanguage', [])
    if not isinstance(selections, list):
        return None
    choices = {
        selections[index]: selections[index + 1].get('voiceId')
        for index in range(0, len(selections) - 1, 2)
        if isinstance(selections[index], str)
        and isinstance(selections[index + 1], dict)
        and isinstance(selections[index + 1].get('voiceId'), str)
    }
    if preferred_languages is None:
        try:
            with (Path.home() / 'Library/Preferences/.GlobalPreferences.plist').open('rb') as stream:
                preferred_languages = plistlib.load(stream).get('AppleLanguages', [])
        except (OSError, ValueError, plistlib.InvalidFileException):
            preferred_languages = []
    language_keys = []
    for language in preferred_languages or []:
        normalized = str(language).replace('_', '-')
        language_keys.extend((normalized, normalized.split('-', 1)[0]))
    language_keys.append('en')
    return next((choices[key] for key in language_keys if key in choices), None)


def system_voice_name_from_identifier(identifier, voice_listing=None):
    if not identifier:
        return None
    if voice_listing is None:
        try:
            voice_listing = run(['/usr/bin/say', '-v', '?'], timeout=30)
        except (OSError, ValueError, subprocess.SubprocessError):
            return None
    normalized_identifier = re.sub(r'[^a-z0-9]', '', identifier.lower())
    candidates = []
    for line in voice_listing.splitlines():
        match = re.match(r'^(.+?)\s+([a-z]{2,3}_[A-Za-z_]+)\s+#', line)
        if not match:
            continue
        name, language = match.groups()
        base_name = re.sub(r'\s*\([^)]*(?:\([^)]*\)[^)]*)?\)\s*$', '', name).strip()
        if re.sub(r'[^a-z0-9]', '', base_name.lower()) in normalized_identifier:
            candidates.append((name.strip(), language))
    if not candidates:
        return None
    language_match = re.search(r'([a-z]{2,3})[-_]([a-z]{2})', identifier, re.IGNORECASE)
    if language_match:
        expected = f'{language_match.group(1)}_{language_match.group(2)}'.lower()
        localized = next((name for name, language in candidates if language.lower() == expected), None)
        if localized:
            return localized
    return candidates[0][0]


def effective_system_voice(cfg):
    selected = str(cfg.get('systemVoice', '') or '').strip()
    if selected:
        return selected
    return system_voice_name_from_identifier(spoken_content_voice_id())


def system_voice_signature(cfg):
    selected = str(cfg.get('systemVoice', '') or '').strip()
    if selected:
        return selected
    return 'default:' + (spoken_content_voice_id() or 'automatic')


def narration_engine(cfg):
    mode = str(cfg.get('ttsMode', 'system') or 'system').strip() or 'system'
    if mode == 'windows-natural':
        return 'sapi5'
    if os.name == 'nt' and mode == 'system':
        return 'windows-core'
    return mode


def narration_voice(cfg):
    if cfg.get('ttsMode') == 'elevenlabs': return (cfg.get('elevenlabsSpeech') or {}).get('voiceName') or (cfg.get('elevenlabsSpeech') or {}).get('voice', '')
    if cfg.get('ttsMode') == 'sarvam':
        return sarvam_tts.parameters(cfg).get('speaker', 'Default voice')
    if narration_engine(cfg) == 'gemini':
        return gemini_voices.selection(cfg)[1]
    if narration_engine(cfg) == 'piper':
        selected = str(cfg.get('piperVoice') or cfg.get('systemVoice') or '').strip()
        return selected or 'Piper voice'
    selected = str(cfg.get('systemVoice', '') or '').strip()
    if selected:
        return selected
    resolved = effective_system_voice(cfg)
    return f'System default ({resolved})' if resolved else 'System default'


def narration_signature(cfg, project=None):
    if cfg.get('ttsMode') == 'elevenlabs': return elevenlabs_tts.signature(cfg)
    if cfg.get('ttsMode') == 'sarvam': return sarvam_tts.signature(cfg)
    if cfg.get('ttsMode', 'system') == 'gemini':
        stage = project_model_stage(cfg, 'tts_audio', project)
        model = (vertex_ai.model_for(cfg, stage) if cfg.get('aiProvider') == 'vertex'
                 else cfg.get('models', {}).get(stage) or cfg.get('models', {}).get('tts_audio', ''))
        return f"gemini|{gemini_voices.selection(cfg)[0]}|{model}"
    rate, pitch, volume = speech_controls(cfg)
    if cfg.get('ttsMode') == 'piper':
        return f"piper|{narration_voice(cfg)}|{rate:.3f}|{pitch:.3f}|{volume:.3f}"
    return f"{cfg.get('ttsMode', 'system')}|{system_voice_signature(cfg)}|{rate:.3f}|{pitch:.3f}|{volume:.3f}"


_PIPER_VOICES = {}


def piper_locations(cfg):
    """Resolves the downloaded Piper model selected in Settings."""
    folder = (os.environ.get('VIDISTUDIO_PIPER_VOICES') or '').strip()
    if not folder:
        raise ValueError('The Piper voice folder is unavailable. Restart VidiStudio, then try again.')
    selected = str(cfg.get('piperVoice') or cfg.get('systemVoice') or '').strip()
    if not selected:
        raise ValueError('Choose a Piper voice in Settings. Download one first if the list is empty.')
    if Path(selected).name != selected:
        raise ValueError('Choose a Piper voice in Settings. Download one first if the list is empty.')
    model = Path(folder) / (selected + '.onnx')
    settings = Path(folder) / (selected + '.onnx.json')
    if not model.is_file() or not settings.is_file():
        raise ValueError('The selected Piper voice is not downloaded. Download it in Settings, then try again.')
    return selected, model, settings


_ESPEAK_PATH_LIMIT = 150
_ESPEAK_DATA_COPY = None


def espeak_data_home():
    """espeak-ng keeps its data path in a 160-byte buffer, so deep app bundles
    need the data at a short path. The application support folder is used."""
    if os.name == 'nt':
        base = Path(os.environ.get('LOCALAPPDATA') or Path.home() / 'AppData' / 'Local')
    else:
        base = Path.home() / 'Library' / 'Application Support' if sys.platform == 'darwin' else Path.home() / '.local' / 'share'
    return base / 'VidiStudio' / 'piper' / 'espeak-ng-data'


def relocate_espeak_data(source):
    """Copies espeak-ng data once to a short path and reuses it until the bundle changes."""
    global _ESPEAK_DATA_COPY
    if _ESPEAK_DATA_COPY is not None:
        return _ESPEAK_DATA_COPY
    target = espeak_data_home()
    marker = target.parent / 'espeak-ng-data.version'
    try:
        source_key = f"{source}|{(source / 'phontab').stat().st_mtime_ns}"
    except OSError:
        source_key = None
    if str(target) != str(source) and (source_key is None or not marker.is_file() or marker.read_text().strip() != source_key):
        shutil.copytree(source, target, dirs_exist_ok=True)
        marker.parent.mkdir(parents=True, exist_ok=True)
        marker.write_text(source_key or '')
        _ESPEAK_DATA_COPY = target
        return target
    _ESPEAK_DATA_COPY = target if (target / 'phontab').is_file() else source
    return _ESPEAK_DATA_COPY


def piper_espeak_data():
    """Finds Piper's espeak-ng data, which sits beside the frozen piper package.

    espeak-ng silently falls back to its build-time data path when the folder
    path is 160 bytes or longer, which happens inside a signed app bundle, so
    long paths are mirrored to a short application support folder first.
    """
    if _ESPEAK_DATA_COPY is not None:
        return _ESPEAK_DATA_COPY
    candidates = []
    override = (os.environ.get('VIDISTUDIO_ESPEAK_DATA') or '').strip()
    if override:
        candidates.append(Path(override))
    try:
        import piper
        candidates.append(Path(piper.__file__).parent / 'espeak-ng-data')
    except Exception:
        pass
    executable_folder = Path(sys.executable).resolve().parent
    candidates.append(executable_folder / '_internal' / 'piper' / 'espeak-ng-data')
    candidates.append(executable_folder / 'piper' / 'espeak-ng-data')
    for base in (executable_folder, executable_folder.parent, executable_folder.parent.parent):
        try:
            matches = sorted(base.glob('**/espeak-ng-data/phontab'))
        except OSError:
            matches = []
        candidates.extend(match.parent for match in matches[:1])
    for candidate in candidates:
        if not (candidate / 'phontab').is_file():
            continue
        if len(str(candidate)) < _ESPEAK_PATH_LIMIT:
            return candidate
        return relocate_espeak_data(candidate)
    raise ValueError('The bundled Piper voice data is missing. Reinstall Vidi Studio, then try again.')


def load_piper_voice(model, settings):
    key = (str(model), str(settings))
    cached = _PIPER_VOICES.get(key)
    if cached is not None:
        return cached
    try:
        from piper import PiperVoice
    except ImportError as exc:
        raise ValueError('The bundled Piper speech engine is unavailable. Reinstall Vidi Studio, then try again.') from exc
    voice = PiperVoice.load(str(model), str(settings), espeak_data_dir=piper_espeak_data())
    _PIPER_VOICES[key] = voice
    return voice


def piper_speech(raw, text, cfg):
    """Writes a mono WAV with the selected Piper voice; pitch and volume are applied later."""
    _, model, settings = piper_locations(cfg)
    from piper import SynthesisConfig
    voice = load_piper_voice(model, settings)
    rate = speech_controls(cfg)[0]
    with wave.open(str(raw), 'wb') as stream:
        # Piper only writes the WAV format when the first audio chunk arrives;
        # punctuation-only text has none, so a default header keeps wave from
        # raising "# channels not specified" before the friendly error below.
        stream.setnchannels(1)
        stream.setsampwidth(2)
        stream.setframerate(int(getattr(voice.config, 'sample_rate', 22050) or 22050))
        # Piper's length scale is the inverse of speaking rate.
        voice.synthesize_wav(text, stream, syn_config=SynthesisConfig(length_scale=1.0 / rate))
    try:
        with wave.open(str(raw), 'rb') as stream:
            frames = stream.getnframes()
    except (OSError, EOFError, wave.Error):
        frames = 0
    if frames <= 0:
        # Punctuation-only text (for example a horizontal rule) yields an empty
        # stream that ffmpeg cannot finish, so report it as readable guidance.
        raise ValueError('This text has no words to read aloud.')


def finish_system_speech(raw, output, cfg):
    _, pitch, volume = speech_controls(cfg)
    stream = next((item for item in probe(raw).get('streams', []) if item.get('codec_type') == 'audio'), {})
    if not stream:
        raise ValueError('The selected voice produced no audio for this text.')
    sample_rate = int(stream.get('sample_rate') or 24000)
    filters = []
    if abs(pitch - 1.0) > .0001:
        filters += [f'asetrate={sample_rate}*{pitch:.4f}', f'atempo={1.0 / pitch:.4f}', f'aresample={sample_rate}']
    if abs(volume - 1.0) > .0001:
        filters.append(f'volume={volume:.4f}')
    args = [tool('ffmpeg'), '-y', '-v', 'error', '-i', raw]
    if filters: args += ['-af', ','.join(filters)]
    if str(output).lower().endswith('.mp3'):
        args += audio_encoding_args('mp3')
    run([*args, output])


def narration_fit_error_message(index, actual, available):
    return f'AD segment {index} takes {actual:.1f}s but has {available:.1f}s. Shorten its text or extend its gap.'


def synthesize(root,p,segment=None,changed=False,regenerate_all=False,segments=None):
    # Accept one segment for compatibility and a list for bulk generation.
    selected_segments = set(segments or [])
    if isinstance(segment, str) and segment:
        selected_segments.add(segment)
    if regenerate_all and (selected_segments or changed):
        raise ValueError('Regenerate all narration cannot be combined with segment or changed-only generation.')
    # Every whole-project generation is a full run, regardless of its UI entry
    # point. Only --changed and --segment may preserve unrelated usable audio.
    regenerate_all = not selected_segments and not changed
    cues = validate_cues(p['cues'],p['duration'],p['transcript'])
    if not cues: raise ValueError('Create audio description segments first.')
    cfg = config()
    signature = narration_signature(cfg, p)
    engine_name = narration_engine(cfg)
    voice_name = narration_voice(cfg)
    narration_folder = language_results.generation_asset_folder('audio-description', os.environ.get('VIDISTUDIO_OUTPUT_LANGUAGE', p.get('selectedLanguage', 'auto')))
    local(root, narration_folder).mkdir(parents=True, exist_ok=True)
    had_prior_narration = any(bool(c.get('audio') and local(root, c['audio']).is_file()) for c in cues)
    if not had_prior_narration and not p.get('narrationVoice'):
        p['narrationEngine'] = engine_name
        p['narrationVoice'] = voice_name
    elif had_prior_narration and not p.get('narrationVoice'):
        for existing_cue in cues:
            if existing_cue.get('audio') and local(root, existing_cue['audio']).is_file():
                existing_engine, existing_voice = parse_narration_settings(existing_cue)
                if existing_engine and existing_voice:
                    p['narrationEngine'] = existing_engine
                    p['narrationVoice'] = existing_voice
                    break
    if regenerate_all:
        # The selected voice becomes the baseline for this whole regeneration,
        # even if a later segment fails or the user cancels the run.
        p['narrationEngine'] = engine_name
        p['narrationVoice'] = voice_name
        p['cues'] = cues
        save(root,p)
        emit('Updated primary narration voice for full regeneration',
             narrationPrimaryVoiceUpdated=True, project=str(root))
    preserve_existing_usable = changed
    queued_ids = [
        c['id'] for c in cues
        if (not selected_segments or c['id'] in selected_segments)
        and not (preserve_existing_usable and narration_audio_is_usable(root, c))
    ]
    total_to_attempt = max(1, len(queued_ids))
    failures = []
    generated = 0
    attempted = 0
    for i,c in enumerate(cues):
        if selected_segments and c['id'] not in selected_segments: continue
        if preserve_existing_usable and narration_audio_is_usable(root, c): continue
        attempted += 1
        emit(
            f'Creating narration for description {i+1} of {len(cues)}',
            progress=(attempted-1)/total_to_attempt,
            narratingSegment=c['id'],
            narratingIndex=i+1,
            narratingTotal=len(cues),
            narratingQueue=queued_ids[attempted-1:],
        )
        name = narration_folder + '/' + str(uuid.uuid4()) + '.mp3'
        output = root/name
        previous_audio = c.get('audio')
        raw = None
        with tempfile.NamedTemporaryFile('w', encoding='utf-8', prefix='vidistudio-speech-', suffix='.txt', delete=False) as text_stream:
            text_stream.write(c['text'])
            textfile = Path(text_stream.name)
        try:
            if cfg.get('ttsMode','system') == 'elevenlabs':
                elevenlabs_tts.synthesize(output, c['text'], cfg, run, tool('ffmpeg'), emit)
            elif cfg.get('ttsMode','system') == 'sarvam':
                sarvam_tts.synthesize(output, c['text'], cfg, run, tool('ffmpeg'), emit)
            elif cfg.get('ttsMode','system') == 'gemini':
                gemini_speech(output, c['text'], p)
            elif os.name == 'nt' or cfg.get('ttsMode') == 'piper':
                local_speech(output, c['text'], cfg)
            elif sys.platform == 'darwin':
                raw = output.with_suffix('.aiff')
                args = ['/usr/bin/say', '-f', textfile, '-o', raw]
                rate, _, _ = speech_controls(cfg)
                args += ['-r', str(round(180 * rate))]
                if voice := effective_system_voice(cfg): args += ['-v', voice]
                run(args)
                finish_system_speech(raw, output, cfg)
            else: raise ValueError('System voices are supported on macOS and Windows.')
            actual = float(probe(output)['format'].get('duration', 0))
            if actual <= 0:
                raise ValueError('The selected voice produced no audio. Choose an installed Apple or downloaded Piper voice in Settings, then check speech availability.')
            if actual > c['end']-c['start']:
                raise ValueError(narration_fit_error_message(i+1, actual, c['end']-c['start']))
            if not p.get('narrationVoice'):
                p['narrationEngine'] = engine_name
                p['narrationVoice'] = voice_name
            c['audio'] = name; c['audioText'] = c['text']; c['audioDuration'] = actual; c['audioSettings'] = signature
            c['audioEngine'] = engine_name; c['audioVoice'] = voice_name
            c['audioOrigin'] = 'generated'; c.pop('audioSourceName', None)
            c['audioStart'] = c['start']; c['audioEnd'] = c['end']; c.pop('audioError', None)
            p['cues'] = cues; save(root,p)
            generated += 1
            if previous_audio and previous_audio != name and previous_audio not in language_results.referenced_paths(p) and not any(item.get('audio') == previous_audio for item in cues):
                local(root, previous_audio).unlink(missing_ok=True)
            emit(
                f'Completed narration for description {i+1} of {len(cues)}',
                progress=attempted/total_to_attempt,
                narratedSegment=c['id'],
                narratedIndex=i+1,
                narratingTotal=len(cues),
                narratingQueue=queued_ids[attempted:],
                project=str(root),
            )
        except ProcessingCancelled:
            output.unlink(missing_ok=True)
            raise
        except Exception as exc:
            if network_activity.transport_failure(exc) or isinstance(exc, (sarvam_tts.SarvamError, elevenlabs_tts.ElevenLabsError)):
                output.unlink(missing_ok=True)
                raise
            # A single description must not stop the rest of the narration run.
            output.unlink(missing_ok=True)
            c['audioError'] = safe_error(exc)
            p['cues'] = cues; save(root,p)
            failures.append({'index': i+1, 'start': round(c['start'],3), 'end': round(c['end'],3),
                             'duration': round(c['end']-c['start'],3), 'reason': c['audioError']})
            emit(
                f"Description {i+1} needs attention: {c['audioError']}",
                warning=True,
                narratedSegment=c['id'],
                narratedIndex=i+1,
                narratingTotal=len(cues),
                narratingQueue=queued_ids[attempted:],
                project=str(root),
            )
        finally:
            textfile.unlink(missing_ok=True)
            if raw is not None: raw.unlink(missing_ok=True)
    if failures:
        emit(f'Narration finished. {len(failures)} of {attempted} description(s) need attention.',
             narrationFailures=failures, narrationGenerated=generated)
    else:
        emit(f'Narration finished for {generated} description(s).', narrationGenerated=generated)


def narration_audio_needs_regeneration(cue):
    """Voice changes alone do not invalidate audio; content/timing issues do."""
    return (cue.get('audioText') != cue.get('text') or bool(cue.get('audioError'))
            or any(cue.get(key) is not None and abs(cue[key] - cue[field]) > .001
                   for key, field in (('audioStart', 'start'), ('audioEnd', 'end')))
            or (cue.get('audioDuration') is not None
                and cue['audioDuration'] > cue['end'] - cue['start'] + (import_assets.ENCODER_PADDING_TOLERANCE if cue.get('audioOrigin') == 'imported' else .001)))


def narration_audio_is_usable(root, cue):
    """Use saved narration only while its text/timing remain synchronized."""
    return bool(cue.get('audio') and not narration_audio_needs_regeneration(cue)
                and local(root, cue['audio']).is_file())


def export_relative_path(root, project, export_type, extension):
    """Return the stable portable path for one export configuration."""
    folder = Path(language_results.export_folder(project))
    local(root, folder.as_posix()).mkdir(parents=True, exist_ok=True)
    project_name = str(project.get('name') or 'Project').strip()
    project_name = re.sub(r'[<>:"/\\|?*\x00-\x1f]+', '-', project_name)
    project_name = re.sub(r'\s*-\s*', ' - ', project_name)
    project_name = re.sub(r'\s+', ' ', project_name).strip(' .-') or 'Project'
    project_name = project_name[:100].rstrip(' .-') or 'Project'
    return (folder / f'{project_name} - {export_type}.{extension}').as_posix()


def prepare_export_target(root, project, export_type, extension, replace_existing=False):
    """Create a temporary sibling path while preserving any existing valid export."""
    relative = export_relative_path(root, project, export_type, extension)
    output = root / relative
    if output.exists() and not replace_existing:
        raise ExportAlreadyExists(relative)
    temporary = output.with_name(f'.{output.stem}.generating-{uuid.uuid4().hex}{output.suffix}')
    return relative, output, temporary


def media_frame_rate(stream):
    """Return a finite frames-per-second value from ffprobe's rational fields."""
    for key in ('avg_frame_rate', 'r_frame_rate'):
        raw = str(stream.get(key) or '')
        try:
            numerator, denominator = raw.split('/', 1)
            value = float(numerator) / float(denominator)
        except (ValueError, ZeroDivisionError):
            try: value = float(raw)
            except ValueError: continue
        if math.isfinite(value) and value > 0:
            return value
    return None


def media_codec_description(stream):
    return stream.get('codec_long_name') or str(stream.get('codec_name') or '').upper() or 'Not available'


def media_color_description(stream):
    transfer = stream.get('color_transfer')
    primaries = stream.get('color_primaries')
    pixel_format = stream.get('pix_fmt')
    side_data = stream.get('side_data_list') or []
    if any('dovi' in str(item.get('side_data_type', '')).lower()
           or 'dolby vision' in str(item.get('side_data_type', '')).lower() for item in side_data):
        dynamic_range = 'Dolby Vision HDR'
    elif transfer == 'smpte2084':
        dynamic_range = 'HDR (PQ)'
    elif transfer == 'arib-std-b67':
        dynamic_range = 'HDR (HLG)'
    elif primaries == 'bt2020':
        dynamic_range = 'BT.2020 wide color'
    else:
        dynamic_range = 'SDR or not reported'
    details = [dynamic_range]
    if pixel_format: details.append(pixel_format)
    if primaries: details.append(primaries)
    return ', '.join(details)


def export_media_information(path, video_processing):
    """Create the compact, portable media summary displayed by the native app."""
    info = probe(path)
    streams = info.get('streams', [])
    video = next((stream for stream in streams if stream.get('codec_type') == 'video'), None)
    if video is None:
        return None
    audio_streams = [stream for stream in streams if stream.get('codec_type') == 'audio']
    audio_parts = []
    for stream in audio_streams:
        title = (stream.get('tags') or {}).get('title') or (stream.get('tags') or {}).get('handler_name')
        channels = stream.get('channels')
        description = media_codec_description(stream)
        if channels: description += f', {channels} ch'
        if title: description += f' ({title})'
        audio_parts.append(description)
    format_info = info.get('format', {})
    duration = format_info.get('duration') or video.get('duration')
    bit_rate = video.get('bit_rate')
    return {
        'duration': float(duration) if duration is not None else None,
        'frameRate': media_frame_rate(video),
        'width': int(video.get('width') or 0),
        'height': int(video.get('height') or 0),
        'videoCodec': media_codec_description(video),
        'videoProfile': video.get('profile'),
        'videoBitRate': int(bit_rate) if bit_rate is not None else None,
        'color': media_color_description(video),
        'audio': '; '.join(audio_parts) if audio_parts else 'No audio track',
        'container': format_info.get('format_long_name') or format_info.get('format_name') or 'Not available',
        'fileSize': path.stat().st_size,
        'videoProcessing': video_processing,
    }


def validate_video_stream_copy(source, output):
    """Reject a claimed stream-copy export if core video/HDR properties changed."""
    source_video = next(stream for stream in probe(source).get('streams', []) if stream.get('codec_type') == 'video')
    output_video = next(stream for stream in probe(output).get('streams', []) if stream.get('codec_type') == 'video')
    compared_fields = ('codec_name', 'profile', 'width', 'height', 'pix_fmt', 'color_space', 'color_transfer', 'color_primaries')
    for field in compared_fields:
        source_value = source_video.get(field)
        if source_value is not None and output_video.get(field) != source_value:
            raise ValueError(f'Video stream-copy validation failed because {field} changed.')


def video_render_args(source):
    """Choose a high-quality encoder without scaling and carry source color signaling forward."""
    info = probe(source)
    video = next(stream for stream in info.get('streams', []) if stream.get('codec_type') == 'video')
    pixel_format = str(video.get('pix_fmt') or '')
    transfer = video.get('color_transfer')
    primaries = video.get('color_primaries')
    is_hdr = transfer in ('smpte2084', 'arib-std-b67') or primaries == 'bt2020'
    try: reported_bit_depth = int(video.get('bits_per_raw_sample') or 0)
    except (TypeError, ValueError): reported_bit_depth = 0
    is_high_bit_depth = is_hdr or '10' in pixel_format or reported_bit_depth > 8
    use_hevc = is_high_bit_depth or video.get('codec_name') in ('hevc', 'h265')
    if use_hevc:
        supported = {'yuv420p', 'yuv420p10le', 'yuv422p10le', 'yuv444p10le'}
        output_pixel_format = pixel_format if pixel_format in supported else ('yuv420p10le' if is_high_bit_depth else 'yuv420p')
        args = ['-c:v', 'libx265', '-preset', 'medium', '-crf', '16', '-pix_fmt', output_pixel_format]
        encoder_parameters = []
        if primaries and primaries != 'unknown': encoder_parameters.append(f'colorprim={primaries}')
        if transfer and transfer != 'unknown': encoder_parameters.append(f'transfer={transfer}')
        if video.get('color_space') and video.get('color_space') != 'unknown':
            encoder_parameters.append(f'colormatrix={video["color_space"]}')
        if encoder_parameters:
            args += ['-x265-params', ':'.join(encoder_parameters)]
    else:
        supported = {'yuv420p', 'yuv422p', 'yuv444p', 'yuv420p10le', 'yuv422p10le', 'yuv444p10le'}
        output_pixel_format = pixel_format if pixel_format in supported else 'yuv420p'
        args = ['-c:v', 'libx264', '-preset', 'medium', '-crf', '16', '-pix_fmt', output_pixel_format]
        encoder_parameters = []
        if primaries and primaries != 'unknown': encoder_parameters.append(f'colorprim={primaries}')
        if transfer and transfer != 'unknown': encoder_parameters.append(f'transfer={transfer}')
        if video.get('color_space') and video.get('color_space') != 'unknown':
            encoder_parameters.append(f'colormatrix={video["color_space"]}')
        if encoder_parameters:
            args += ['-x264-params', ':'.join(encoder_parameters)]
    for option, field in (
        ('-color_range', 'color_range'),
        ('-color_primaries', 'color_primaries'),
        ('-color_trc', 'color_transfer'),
        ('-colorspace', 'color_space'),
    ):
        value = video.get(field)
        if value and value != 'unknown':
            args += [option, str(value)]
    return args


def validate_rendered_video(source, output):
    """Ensure an unavoidable open-caption render retains resolution and HDR base signaling."""
    source_video = next(stream for stream in probe(source).get('streams', []) if stream.get('codec_type') == 'video')
    output_video = next(stream for stream in probe(output).get('streams', []) if stream.get('codec_type') == 'video')
    for field in ('width', 'height'):
        if output_video.get(field) != source_video.get(field):
            raise ValueError('Open-caption rendering changed the source video resolution.')
    for field in ('color_space', 'color_transfer', 'color_primaries'):
        source_value = source_video.get(field)
        if source_value and source_value != 'unknown' and output_video.get(field) != source_value:
            raise ValueError(f'Open-caption rendering did not preserve {field}.')
    source_pixel_format = str(source_video.get('pix_fmt') or '')
    output_pixel_format = str(output_video.get('pix_fmt') or '')
    try: source_bit_depth = int(source_video.get('bits_per_raw_sample') or 0)
    except (TypeError, ValueError): source_bit_depth = 0
    if ('10' in source_pixel_format or source_bit_depth > 8) and '10' not in output_pixel_format:
        raise ValueError('Open-caption rendering reduced the source video bit depth.')


def commit_export(project, relative, output, temporary, video_processing=None, *, preserve_bytes=False):
    """Atomically replace the configured export and keep one project-list entry."""
    emit('Checking exported file', exportProgress=0.96)
    if not preserve_bytes and output.suffix.lower() in ('.mov', '.mp4', '.m4v', '.m4a'):
        streams = probe(temporary).get('streams', [])
        def selected_tracks(kind):
            return [stream for stream in streams if stream.get('codec_type') == kind]
        def name(stream, fallback):
            tags = stream.get('tags', {})
            handler = tags.get('handler_name')
            return tags.get('title') or (handler if handler not in ('SoundHandler', 'AudioHandler', 'Core Media Audio', None, '') else fallback)
        audio = selected_tracks('audio')
        subtitles = selected_tracks('subtitle')
        audio_titles = [name(stream, 'Original Audio') for stream in audio]
        subtitle_titles = [name(stream, 'Transcript') for stream in subtitles]
        mov_accessibility.finalize(temporary,
            tuple(i for i, title in enumerate(audio_titles) if 'Audio Description' in title),
            tuple(i for i, title in enumerate(subtitle_titles) if 'AD Transcript' in title or 'Descriptive Transcript' in title),
            audio_titles, subtitle_titles,
            [stream.get('tags', {}).get('language') or 'und' for stream in audio],
            [stream.get('tags', {}).get('language') or 'und' for stream in subtitles])
    media_information = export_media_information(temporary, video_processing) if video_processing else None
    youtube_audio.check_cancelled()
    os.replace(temporary, output)
    if project.get('_exportView'): project['_lastCreatedExport'] = relative
    project['exports'] = [path for path in project.get('exports', []) if path != relative]
    project['exports'].append(relative)
    project.setdefault('exportMediaInfo', {})
    if media_information:
        project['exportMediaInfo'][relative] = media_information
    else:
        project['exportMediaInfo'].pop(relative, None)
    emit('Export created', export=relative, exportProgress=0.99)


def commit_directory_export(project, relative, output, temporary):
    """Replace one generated export folder without exposing a partial package."""
    youtube_audio.check_cancelled()
    backup = output.with_name(f'.{output.name}.replaced-{uuid.uuid4().hex}')
    try:
        if output.exists():
            os.replace(output, backup)
        os.replace(temporary, output)
    except Exception:
        if backup.exists() and not output.exists():
            os.replace(backup, output)
        raise
    else:
        if backup.exists():
            shutil.rmtree(backup)
    if project.get('_exportView'): project['_lastCreatedExport'] = relative
    project['exports'] = [path for path in project.get('exports', []) if path != relative]
    project['exports'].append(relative)
    project.setdefault('exportMediaInfo', {}).pop(relative, None)
    emit('Export created', export=relative, exportProgress=0.99)


def write_text_export(root, project, export_type, extension, text, replace_existing=False):
    relative, output, temporary = prepare_export_target(
        root, project, export_type, extension, replace_existing
    )
    try:
        temporary.write_text(text, encoding='utf-8')
        commit_export(project, relative, output, temporary)
    finally:
        temporary.unlink(missing_ok=True)


def validated_caption_segments(project, content='transcript'):
    """Return caption-safe Transcript or AD Transcript rows without changing the project."""
    if content not in ('transcript', 'combined'):
        raise ValueError('Captioned video can use the Transcript or AD Transcript.')
    duration = float(project.get('duration', 0))
    segments = []
    source = [(segment, False) for segment in project.get('transcript', [])]
    if content == 'combined':
        imported = project.get('importedADTranscript') or {}
        if imported.get('mode') == 'combined' and imported.get('segments'):
            source = [(segment, False) for segment in imported['segments']]
        else:
            source += [(segment, True) for segment in project.get('cues', [])]
    for segment, is_description in source:
        start, end = float(segment['start']), float(segment['end'])
        text = str(segment.get('text', '')).strip()
        if not math.isfinite(start + end) or start < 0 or end <= start or end > duration + .1:
            raise ValueError('Transcript timing is invalid. Correct or regenerate the transcript before exporting captions.')
        if not text:
            raise ValueError('Every transcript caption needs text.')
        if is_description:
            text = 'Audio description: ' + text
        segments.append(dict(
            segment,
            start=start,
            end=min(end, duration),
            text=text,
            _captionKind='description' if is_description else 'dialogue',
        ))
    if not segments:
        raise ValueError('Generate a transcript before exporting captioned video.')
    return sorted(segments, key=lambda segment: (segment['start'], segment['end'], str(segment.get('id', ''))))


def srt_caption_text(segments):
    text = ''
    for index, segment in enumerate(segments, 1):
        text += (
            f"{index}\n{parity.clock(segment['start'], ',')} --> {parity.clock(segment['end'], ',')}\n"
            f"{segment['text']}\n\n"
        )
    return text


def ass_time(seconds):
    centiseconds = max(0, int(round(float(seconds) * 100)))
    return f'{centiseconds // 360000}:{centiseconds // 6000 % 60:02}:{centiseconds // 100 % 60:02}.{centiseconds % 100:02}'


def ass_color(hex_color, alpha=0):
    match = re.fullmatch(r'#?([0-9A-Fa-f]{6})', str(hex_color).strip())
    rgb = match.group(1) if match else 'FFFFFF'
    red, green, blue = rgb[0:2], rgb[2:4], rgb[4:6]
    return f'&H{min(max(int(alpha), 0), 255):02X}{blue}{green}{red}'


def ass_caption_text(project, segments, settings):
    width = max(320, int(project.get('width') or 1920))
    height = max(180, int(project.get('height') or 1080))
    configured_size = min(max(float(settings.get('captionFontSize', 24)), 14), 48)
    font_size = max(14, round(configured_size * height / 720))
    opacity = min(max(float(settings.get('captionBackgroundOpacity', .75)), 0), 1)
    background_alpha = round((1 - opacity) * 255)
    alignment = 8 if settings.get('captionPosition') == 'top' else 2
    margin = max(18, round(height * .04))
    dialogue_primary = ass_color(settings.get('captionTextColor', '#FFFFFF'))
    dialogue_background = ass_color(settings.get('captionBackgroundColor', '#000000'), background_alpha)
    description_primary = ass_color(settings.get('adCaptionTextColor', '#FFD60A'))
    description_background = ass_color(settings.get('adCaptionBackgroundColor', '#3A2F00'), background_alpha)
    header = f"""[Script Info]
ScriptType: v4.00+
PlayResX: {width}
PlayResY: {height}
WrapStyle: 2
ScaledBorderAndShadow: yes

[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
Style: Dialogue,Arial,{font_size},{dialogue_primary},{dialogue_primary},{dialogue_background},{dialogue_background},-1,0,0,0,100,100,0,0,3,5,0,{alignment},{margin},{margin},{margin},1
Style: AudioDescription,Arial,{font_size},{description_primary},{description_primary},{description_background},{description_background},-1,0,0,0,100,100,0,0,3,5,0,{alignment},{margin},{margin},{margin},1

[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
"""
    events = []
    for segment in segments:
        style = 'AudioDescription' if segment.get('_captionKind') == 'description' else 'Dialogue'
        caption = str(segment['text']).replace('\\', r'\\').replace('{', r'\{').replace('}', r'\}')
        caption = caption.replace('\r\n', r'\N').replace('\r', r'\N').replace('\n', r'\N')
        events.append(f"Dialogue: 0,{ass_time(segment['start'])},{ass_time(segment['end'])},{style},,0,0,0,,{caption}")
    return header + '\n'.join(events) + '\n'


def ffmpeg_filter_path(path):
    return str(path).replace('\\', r'\\').replace(':', r'\:').replace("'", r"\'").replace(',', r'\,').replace('[', r'\[').replace(']', r'\]')


@contextlib.contextmanager
def temporary_video_caption_file(project, captions='none', content='transcript'):
    """Yield one caption source, or both closed-caption sources for a dual-track export."""
    if captions not in ('none', 'closed', 'open', 'dual-closed'):
        raise ValueError('Video captions must be none, closed, open, or dual-closed.')
    if captions == 'none':
        yield None
        return
    contents = ('transcript', 'combined') if captions == 'dual-closed' else (content,)
    suffix = '.ass' if captions == 'open' else '.srt'
    paths = []
    try:
        for source_content in contents:
            segments = validated_caption_segments(project, source_content)
            with tempfile.NamedTemporaryFile('w', encoding='utf-8', suffix=suffix, delete=False) as subtitle:
                subtitle.write(
                    ass_caption_text(project, segments, config())
                    if captions == 'open'
                    else srt_caption_text(segments)
                )
                paths.append(Path(subtitle.name))
        yield tuple(paths) if captions == 'dual-closed' else paths[0]
    finally:
        for path in paths:
            path.unlink(missing_ok=True)


def caption_canvas_size(project):
    """Return the source-video canvas required by Apple timed-text renderers."""
    width = int(project.get('width') or 0)
    height = int(project.get('height') or 0)
    if width < 1 or height < 1:
        raise ValueError('Video dimensions are missing. Prepare the project metadata before exporting closed captions.')
    return f'{width}x{height}'


def caption_input_args(captions, path, project):
    if captions not in ('closed', 'dual-closed'):
        return []
    paths = path if captions == 'dual-closed' else (path,)
    result = []
    for caption_path in paths:
        result += ['-canvas_size', caption_canvas_size(project), '-f', 'srt', '-i', caption_path]
    return result


VIDEO_EXPORT_FORMATS = ('mkv', 'mp4', 'mov', 'm4v')
AUDIO_EXPORT_FORMATS = ('wav', 'mp3', 'm4a')


def media_export_format(value, supported, default):
    result = value or default
    if result not in supported:
        raise ValueError('Choose a supported export format: ' + ', '.join(item.upper() for item in supported) + '.')
    return result


def video_container_args(format):
    return ['-f', 'matroska'] if format == 'mkv' else ['-f', 'mov' if format == 'mov' else 'mp4', '-movflags', '+faststart']


def audio_encoding_args(format):
    if format == 'wav':
        return ['-c:a', 'pcm_s24le', '-f', 'wav', '-rf64', 'auto']
    if format == 'mp3':
        return ['-c:a', 'libmp3lame', '-b:a', '320k', '-id3v2_version', '3', '-f', 'mp3']
    if format == 'm4a':
        return ['-c:a', 'aac', '-b:a', '256k', '-f', 'ipod', '-movflags', '+faststart']
    raise ValueError('Choose WAV, MP3, or M4A for audio export.')


def original_audio_language(source):
    """Preserve a known source language; generation/viewing language is independent."""
    streams = probe(source).get('streams', []) if source is not None else []
    audio = next((item for item in streams if item.get('codec_type') == 'audio'), {})
    return language_results.track_language(audio.get('tags', {}).get('language') or 'und')


def video_audio_metadata(described=False, index=0, default=True, source=None):
    title = f'{language_results.track_title()} - Audio Description' if described else 'Original Audio'
    disposition = ('default+' if default else '') + 'visual_impaired' if described else ('default' if default else '0')
    return [
        f'-metadata:s:a:{index}', f'language={language_results.track_language() if described else original_audio_language(source)}',
        f'-metadata:s:a:{index}', f'handler_name={title}',
        f'-metadata:s:a:{index}', f'title={title}',
        f'-disposition:a:{index}', disposition,
    ]


def source_video_audio_codec(source):
    streams = [stream for stream in probe(source).get('streams', []) if stream.get('codec_type') == 'audio']
    return 'copy' if streams and streams[0].get('codec_name') == 'aac' else 'aac'


def caption_output_args(captions, path, input_index, content, format='mp4'):
    if captions == 'open':
        return ['-vf', f"ass=filename='{ffmpeg_filter_path(path)}'"]
    if captions not in ('closed', 'dual-closed'):
        return []
    titles = ((f'{language_results.track_title()} Transcript', f'{language_results.track_title()} Descriptive Transcript') if captions == 'dual-closed'
              else (f'{language_results.track_title()} AD Transcript' if content == 'combined' else f'{language_results.track_title()} Transcript',))
    result = ['-c:s', 'subrip' if format == 'mkv' else 'mov_text']
    for stream_index, title in enumerate(titles):
        result += ['-map', f'{input_index + stream_index}:s:0']
        if format != 'mkv':
            result += [f'-tag:s:{stream_index}', 'tx3g']
        result += [
            f'-metadata:s:s:{stream_index}', f'language={language_results.track_language()}',
            f'-metadata:s:s:{stream_index}', f'handler_name={title}',
            f'-metadata:s:s:{stream_index}', f'title={title}',
            f'-disposition:s:{stream_index}', 'descriptions' if ('Descriptive' in title or 'AD Transcript' in title) else '0',
        ]
    return result


def caption_export_suffix(captions, content):
    if captions == 'none':
        return ''
    if captions == 'dual-closed':
        return ' with Transcript and Descriptive Transcript Closed Captions'
    source = 'AD Transcript' if content == 'combined' else 'Transcript'
    presentation = 'Open Captions' if captions == 'open' else 'Closed Captions'
    return f' with {source} {presentation}'


def validate_video_caption_streams(info, captions):
    subtitles = [stream for stream in info.get('streams', []) if stream.get('codec_type') == 'subtitle']
    if captions in ('closed', 'dual-closed'):
        expected_count = 2 if captions == 'dual-closed' else 1
        is_matroska = 'matroska' in info.get('format', {}).get('format_name', '')
        expected_codec = 'subrip' if is_matroska else 'mov_text'
        if len(subtitles) != expected_count or any(stream.get('codec_name') != expected_codec for stream in subtitles):
            raise ValueError(f'Video export is missing its {expected_count} switchable caption track(s).')
        for stream in subtitles:
            if not is_matroska and stream.get('codec_tag_string') != 'tx3g':
                raise ValueError('Video export is missing its Apple-compatible timed-text format.')
            if not is_matroska and (int(stream.get('width') or 0) < 1 or int(stream.get('height') or 0) < 1):
                raise ValueError('Video export is missing the closed-caption presentation canvas.')
            if stream.get('tags', {}).get('language', 'und') != language_results.track_language():
                raise ValueError('Video export is missing caption language metadata.')
            title = stream.get('tags', {}).get('title') or stream.get('tags', {}).get('name') or stream.get('tags', {}).get('handler_name')
            if title not in (f'{language_results.track_title()} Transcript', f'{language_results.track_title()} Descriptive Transcript', f'{language_results.track_title()} AD Transcript'):
                raise ValueError('Video export is missing its transcript track title.')
            if is_matroska and title != f'{language_results.track_title()} Transcript' and stream.get('disposition', {}).get('descriptions') != 1:
                raise ValueError('Video export is missing its descriptive-transcript flag.')
        if captions == 'dual-closed':
            expected_titles = (f'{language_results.track_title()} Transcript', f'{language_results.track_title()} Descriptive Transcript')
            actual_titles = tuple(
                stream.get('tags', {}).get('title') or stream.get('tags', {}).get('name') or stream.get('tags', {}).get('handler_name')
                for stream in subtitles
            )
            if actual_titles != expected_titles:
                raise ValueError('Dual closed-caption tracks are missing their distinct transcript titles.')
    elif captions in ('none', 'open'):
        if subtitles:
            raise ValueError('Video export unexpectedly contains a switchable subtitle track.')
    else:
        raise ValueError('Video captions must be none, closed, open, or dual-closed.')


def validate_captioned_video(output, expected_duration, captions):
    info = probe(output)
    videos = [stream for stream in info.get('streams', []) if stream.get('codec_type') == 'video']
    if len(videos) != 1:
        raise ValueError('Captioned video export did not contain exactly one video track.')
    validate_video_caption_streams(info, captions)
    if any(stream.get('codec_name') != 'aac' for stream in info.get('streams', []) if stream.get('codec_type') == 'audio'):
        raise ValueError('Video export audio tracks must use AAC.')
    duration = float(info.get('format', {}).get('duration', videos[0].get('duration', 0)))
    if abs(duration - expected_duration) > .25:
        raise ValueError('Captioned video export duration does not match the project.')


def export_captioned_video(root, project, open_captions=False, content='transcript', dual_closed=False, replace_existing=False, media_format=None):
    """Create either switchable closed captions or permanently burned open captions."""
    format = media_export_format(media_format, VIDEO_EXPORT_FORMATS, 'mp4')
    if project.get('sourceType') == 'youtube':
        raise ValueError('Captioned video export is unavailable for YouTube URL projects. Export subtitle text instead.')
    if not project.get('source'):
        raise ValueError('A local source video is required to export captioned video.')
    captions = 'dual-closed' if dual_closed else ('open' if open_captions else 'closed')
    source_title = (
        'Transcript and Descriptive Transcript'
        if dual_closed
        else 'AD Transcript' if content == 'combined' else 'Transcript'
    )
    export_type = source_title + (' Open Caption Video' if open_captions else ' Closed Caption Video')
    relative, output, export_temporary = prepare_export_target(
        root, project, export_type, format, replace_existing
    )
    source_audio_codec = source_video_audio_codec(local(root, project['source']))
    with contextlib.ExitStack() as cleanup:
        cleanup.callback(export_temporary.unlink, missing_ok=True)
        caption_path = cleanup.enter_context(temporary_video_caption_file(project, captions, content))
        if open_captions:
            source = local(root, project['source'])
            common = [
                tool('ffmpeg'), '-y', '-v', 'error', '-i', source,
                '-map', '0:v:0', '-map', '0:a:0?', '-vf', f"ass=filename='{ffmpeg_filter_path(caption_path)}'",
                '-map_metadata', '0', *video_render_args(source), *video_audio_metadata(source=local(root, project['source'])), *video_container_args(format),
                '-t', str(project['duration']),
            ]
            attempts = [['-c:a', source_audio_codec, '-b:a', '256k']]
        else:
            common = [
                tool('ffmpeg'), '-y', '-v', 'error', '-i', local(root, project['source']),
                *caption_input_args(captions, caption_path, project),
                '-map', '0:v:0', '-map', '0:a:0?',
                *caption_output_args(captions, caption_path, 1, content, format),
                *video_audio_metadata(source=local(root, project['source'])), *video_container_args(format), '-t', str(project['duration']),
            ]
            attempts = [
                ['-c:v', 'copy', '-c:a', source_audio_codec, '-b:a', '256k'],
            ]
        last_error = None
        for codecs in attempts:
            export_temporary.unlink(missing_ok=True)
            try:
                run_export([*common, *codecs, export_temporary], project['duration'], message='Creating video export')
                validate_captioned_video(export_temporary, float(project['duration']), captions)
                if open_captions:
                    validate_rendered_video(source, export_temporary)
                else:
                    validate_video_stream_copy(local(root, project['source']), export_temporary)
                commit_export(
                    project, relative, output, export_temporary,
                    'renderedOpenCaptions' if open_captions else 'copied',
                )
                return
            except ValueError as error:
                last_error = error
        export_temporary.unlink(missing_ok=True)
        raise last_error or ValueError('Captioned video export failed.')


EXPORT_DUCKING_LEVEL = 0.2


def original_audio_filter(narration_intervals, input_label='[0:a]'):
    """Duck the source only while saved narration is actually audible."""
    if not narration_intervals:
        return f'{input_label}anull[original]'
    expression = '+'.join(
        f'between(t,{start:.6f},{end:.6f})'
        for start, end in narration_intervals
    )
    return f"{input_label}volume={EXPORT_DUCKING_LEVEL:.4f}:enable='{expression}'[original]"


def audio_description_mix(root, p, cues, audio_only=False, program_audio_input=None, narration_input_offset=1):
    """Build the complete program-audio-plus-description mix."""
    args = []
    filters=[]; tracks=[]; narration_intervals=[]
    for i,c in enumerate(cues,1):
        if not narration_audio_is_usable(root, c): raise ValueError('Synthesize all changed AD segments before exporting.')
        audio = local(root,c['audio'])
        audio_duration = float(probe(audio)['format']['duration'])
        if audio_duration > c['end']-c['start']+.02: raise ValueError('Narration exceeds its AD segment. Adjust timing or regenerate.')
        args += ['-i',audio]
        input_index = narration_input_offset + i - 1
        filters.append(f'[{input_index}:a]adelay={round(c["start"]*1000)}:all=1[n{i}]'); tracks.append(f'[n{i}]')
        narration_intervals.append((c['start'], min(c['end'], c['start'] + audio_duration)))
    if not audio_only and (p.get('hasAudio') or program_audio_input is not None):
        source_index = 0 if program_audio_input is None else program_audio_input
        filters.append(original_audio_filter(narration_intervals, f'[{source_index}:a]')); tracks.insert(0,'[original]')
    if not tracks:
        filters.append('anullsrc=r=48000:cl=stereo[silence]');tracks.append('[silence]')
    filters.append(''.join(tracks)+f'amix=inputs={len(tracks)}:duration=longest:normalize=0,alimiter=limit=0.95,apad,atrim=duration={p["duration"]}[mix]')
    return args, filters


def validate_closed_audio_description_export(output, expected_duration, captions='none', has_original=True, original_language=None):
    """Verify the switchable tracks used for closed audio description."""
    info = probe(output)
    videos = [stream for stream in info['streams'] if stream.get('codec_type') == 'video']
    audio = [stream for stream in info['streams'] if stream.get('codec_type') == 'audio']
    if any(stream.get('codec_name') != 'aac' for stream in audio):
        raise ValueError('Closed Audio Description audio tracks must use AAC.')
    if len(videos) != 1 or len(audio) != (2 if has_original else 1):
        raise ValueError('Closed Audio Description export has incorrect video/audio track counts.')
    if audio[0].get('disposition', {}).get('default') != 1 or (has_original and audio[1].get('disposition', {}).get('default') != 0):
        raise ValueError('Closed Audio Description export has incorrect default audio-track ordering.')
    if 'matroska' in info.get('format', {}).get('format_name', '') and audio[-1].get('disposition', {}).get('visual_impaired') != 1:
        raise ValueError('Closed Audio Description export is missing its accessibility audio flag.')
    expected = ([('Original Audio', original_language or audio[0].get('tags', {}).get('language', 'und'))] if has_original else []) + [(f'{language_results.track_title()} - Audio Description', language_results.track_language())]
    for stream, (title, language) in zip(audio, expected):
        tags = stream.get('tags', {})
        actual_title = tags.get('title') or tags.get('name') or tags.get('handler_name')
        if actual_title != title or tags.get('language', 'und') != language:
            raise ValueError('Closed Audio Description export is missing audio-track titles or language metadata.')
        start = float(stream.get('start_time', 0))
        duration = float(stream.get('duration', info.get('format', {}).get('duration', 0)))
        if abs(start) > .05 or abs(duration - expected_duration) > .25:
            raise ValueError('Closed Audio Description audio tracks do not match the video timeline.')
    duration = float(info.get('format', {}).get('duration', videos[0].get('duration', 0)))
    if abs(duration - expected_duration) > .25:
        raise ValueError('Closed Audio Description export duration does not match the project.')
    validate_video_caption_streams(info, captions)


def mux_closed_audio_description(root, p, cues, captions='none', content='transcript', replace_existing=False, media_format=None):
    """Mux original and described program mixes as switchable audio tracks."""
    format = media_export_format(media_format, VIDEO_EXPORT_FORMATS, 'mov')
    source = local(root,p['source'])
    has_program_audio = bool(p.get('hasAudio'))
    narration_args, filters = audio_description_mix(
        root, p, cues,
        narration_input_offset=1,
    )
    export_type = 'Closed Audio Description' + caption_export_suffix(captions, content)
    relative, output, export_temporary = prepare_export_target(
        root, p, export_type, format, replace_existing
    )
    with temporary_video_caption_file(p, captions, content) as caption_path:
        caption_index = 1 + len(cues)
        common = [
            tool('ffmpeg'),'-y','-v','error','-i',source,*narration_args,
            *caption_input_args(captions, caption_path, p),
            '-filter_complex',';'.join(filters),
            '-map','0:v:0',*(['-map','0:a:0'] if has_program_audio else []),'-map','[mix]',
            *caption_output_args(captions, caption_path, caption_index, content, format),
            *(video_audio_metadata(source=source) if has_program_audio else []),
            *video_audio_metadata(described=True, index=1 if has_program_audio else 0, default=not has_program_audio),
            '-c:a','aac','-b:a','256k',*video_container_args(format),'-t',str(p['duration']),
        ]
        # Open captions require video encoding. Every other mode requires a
        # validated stream copy and never silently falls back to transcoding.
        if captions == 'open':
            attempts = [
                [*video_render_args(source),'-map_metadata','0'],
            ]
        else:
            attempts = [
                ['-c:v','copy'],
            ]
        last_error = None
        for codecs in attempts:
            export_temporary.unlink(missing_ok=True)
            try:
                run_export([*common,*codecs,export_temporary], p['duration'], message='Creating described video')
                validate_closed_audio_description_export(export_temporary, float(p['duration']), captions, has_original=has_program_audio, original_language=original_audio_language(source) if has_program_audio else None)
                if captions == 'open':
                    validate_rendered_video(source, export_temporary)
                else:
                    validate_video_stream_copy(source, export_temporary)
                commit_export(
                    p, relative, output, export_temporary,
                    'renderedOpenCaptions' if captions == 'open' else 'copied',
                )
                return
            except ValueError as error:
                last_error = error
        export_temporary.unlink(missing_ok=True)
        raise last_error or ValueError('Closed Audio Description export failed.')


def exportable_narration_cues(root, project, allow_incomplete=False):
    import_assets.require_resolved_timing(project)
    cues = validate_cues(project['cues'], project['duration'], project['transcript'])
    if not cues and not allow_incomplete:
        raise ValueError('Create and synthesize AD segments before exporting.')
    available = []
    for cue in cues:
        if not narration_audio_is_usable(root, cue):
            if not allow_incomplete:
                raise ValueError('Some descriptions have missing or outdated narration. Synthesize narration or confirm an incomplete export.')
            emit('A description without current narration will not be included in the audio.', warning=True)
            continue
        available.append(cue)
    return available


def validate_audio_export(output, expected_duration, format='mp3'):
    info = probe(output)
    audio = [stream for stream in info.get('streams', []) if stream.get('codec_type') == 'audio']
    video = [stream for stream in info.get('streams', []) if stream.get('codec_type') == 'video']
    expected_codec = {'mp3': 'mp3', 'm4a': 'aac', 'wav': 'pcm_s24le'}[format]
    if len(audio) != 1 or video or audio[0].get('codec_name') != expected_codec:
        raise ValueError(format.upper() + ' export did not contain exactly one audio track in the selected format.')
    duration = float(info.get('format', {}).get('duration', audio[0].get('duration', 0)))
    if abs(duration - expected_duration) > .25:
        raise ValueError(format.upper() + ' export duration does not match the project.')


def export_program_audio(root, project, described=False, allow_incomplete=False, replace_existing=False, media_format=None):
    """Export the original soundtrack or final described mix in the selected audio format."""
    format = media_export_format(media_format, AUDIO_EXPORT_FORMATS, 'mp3')
    if project.get('sourceType') == 'youtube' or not project.get('source'):
        raise ValueError('Original or described audio export requires a local source video.')
    source = local(root, project['source'])
    if not described:
        if not project.get('hasAudio'):
            raise ValueError('The source video has no audio track to export.')
        args = [
            tool('ffmpeg'), '-y', '-v', 'error', '-i', source,
            '-map', '0:a:0', '-vn', *audio_encoding_args(format), '-t', str(project['duration']),
        ]
        export_type = 'Original Video Audio'
    else:
        cues = exportable_narration_cues(root, project, allow_incomplete)
        narration_args, filters = audio_description_mix(root, project, cues, audio_only=False)
        args = [
            tool('ffmpeg'), '-y', '-v', 'error', '-i', source, *narration_args,
            '-filter_complex', ';'.join(filters), '-map', '[mix]',
            *audio_encoding_args(format),
            '-t', str(project['duration']),
        ]
        export_type = 'Final Audio with Audio Description'
    args += video_audio_metadata(described=described, source=source)
    relative, output, export_temporary = prepare_export_target(
        root, project, export_type, format, replace_existing
    )
    emit('Creating ' + export_type)
    try:
        run_export([*args, export_temporary], project['duration'], message='Creating audio export')
        validate_audio_export(export_temporary, float(project['duration']), format)
        commit_export(project, relative, output, export_temporary)
    finally:
        export_temporary.unlink(missing_ok=True)


def export_youtube_audio(root, project, described=False, replace_existing=False, media_format=None, ad_source='generated'):
    format = media_export_format(media_format, AUDIO_EXPORT_FORMATS, 'mp3')
    if project.get('sourceType') != 'youtube':
        raise ValueError('Choose a YouTube project for this export.')
    duration = float(project.get('duration', 0))
    imported_ad = described and ad_source == 'imported'
    if imported_ad and (not math.isfinite(duration) or duration <= 0):
        known_duration = youtube_audio.video_duration(project.get('youtubeURL', ''), emit)
        if known_duration is not None:
            duration = project['duration'] = known_duration
    if described and (not math.isfinite(duration) or duration <= 0):
        raise ValueError('Open the YouTube video preview to determine its duration before exporting described audio.')
    cues = exportable_narration_cues(root, project) if described and not imported_ad else []
    if imported_ad and not project.get('importedAudioDescription'):
        raise ValueError('Import AD audio first.')
    if imported_ad:
        import_assets.require_resolved_timing(project)
    relative, output, temporary = prepare_export_target(
        root, project, 'YouTube Studio Audio Description' if described else 'YouTube Audio Only', format, replace_existing
    )
    try:
        full_mix = imported_ad and project['importedAudioDescription']['mode'] == 'fullMix'
        source_context = (contextlib.nullcontext(local(root, project['importedAudioDescription']['path']))
                          if full_mix else audio_sources.soundtrack(root, project, SimpleNamespace(**globals())))
        with source_context as source:
            emit('Checking YouTube audio timing')
            info = probe(source)
            streams = info.get('streams', [])
            audio_streams = [item for item in streams if item.get('codec_type') == 'audio']
            downloaded = not full_mix and audio_sources.preferences(project)['export'] == 'youtube'
            if (not audio_streams or downloaded and (len(audio_streams) != 1
                    or any(item.get('codec_type') == 'video' for item in streams))):
                raise ValueError('The selected original soundtrack could not be read. Choose another audio file.')
            actual_duration = float(info.get('format', {}).get('duration', 0))
            if not math.isfinite(actual_duration) or actual_duration <= 0:
                raise ValueError('The YouTube soundtrack duration could not be read. Try again, or import your original video.')
            if (described and not full_mix and audio_sources.preferences(project)['export'] == 'youtube'
                    and abs(actual_duration - duration) > audio_sources.TOLERANCE + 1e-9):
                raise ValueError('YouTube audio duration does not match this project. The video may have been edited. '
                                 'Refresh its transcript and descriptions, or import the matching original video.')
            if imported_ad:
                if full_mix:
                    audio_args = ['-af', f'apad,atrim=duration={duration}', '-map', '0:a:0']
                else:
                    narration_args, filters = import_assets.imported_mix(root, project, SimpleNamespace(**globals()))
                    audio_args = [*narration_args, '-filter_complex', ';'.join(filters), '-map', '[mix]']
                output_duration = duration
                emit('Creating described audio from imported AD audio')
            elif described:
                narration_args, filters = audio_description_mix(root, project, cues, program_audio_input=0)
                audio_args = [*narration_args, '-filter_complex', ';'.join(filters), '-map', '[mix]']
                emit('Mixing the original soundtrack with Audio Description')
                output_duration = duration
            else:
                audio_args = ['-map', '0:a:0']
                output_duration = duration if duration > 0 and audio_sources.preferences(project)['export'] == 'imported' else actual_duration
                audio_args += ['-af', f'apad,atrim=duration={output_duration}']
                emit('Creating YouTube audio-only ' + format.upper())
            run_export([
                tool('ffmpeg'), '-y', '-v', 'error', '-i', source, *audio_args, '-vn',
                *audio_encoding_args(format), *video_audio_metadata(described=described, source=source),
                '-t', str(output_duration), temporary,
            ], output_duration, start=0.25, message='Creating YouTube audio export')
            validate_audio_export(temporary, output_duration, format)
            commit_export(project, relative, output, temporary)
            source_info = (dict(origin='importedAD', sourceName=project['importedAudioDescription']['sourceName'])
                           if full_mix else audio_sources.provenance(project, 'export'))
            source_info['adSource'] = ad_source if described else 'none'
            if imported_ad:
                source_info['adSourceName'] = project['importedAudioDescription']['sourceName']
            project.setdefault('exportAudioSources', {})[relative] = source_info
    finally:
        temporary.unlink(missing_ok=True)


def export_youtube_described_audio(root, project, replace_existing=False, media_format=None, ad_source='generated'):
    export_youtube_audio(root, project, described=True, replace_existing=replace_existing, media_format=media_format, ad_source=ad_source)


def export(root,p,audio_only=False,allow_incomplete=False,selectable=False,captions='none',content='transcript',replace_existing=False,media_format=None):
    format = media_export_format(media_format, AUDIO_EXPORT_FORMATS if audio_only else VIDEO_EXPORT_FORMATS,
                                 'm4a' if audio_only else 'mov' if selectable else 'mp4')
    if not audio_only and p.get('sourceType') == 'youtube':
        raise ValueError('Audio Description video export is unavailable for YouTube URL projects. Export text or narration audio instead.')
    cues = exportable_narration_cues(root, p, allow_incomplete)
    if audio_only and not cues:
        raise ValueError('Generate narration for at least one AD segment before exporting narration audio.')
    if selectable:
        if not p.get('source'):
            raise ValueError('A local source video is required for Closed Audio Description export.')
        emit('Adding selectable Audio Description to the video')
        mux_closed_audio_description(
            root, p, cues, captions=captions, content=content,
            replace_existing=replace_existing, media_format=format,
        )
        return
    args = [tool('ffmpeg'),'-y','-v','error']
    if p.get('source'): args += ['-i',local(root,p['source'])]
    elif audio_only: args += ['-f','lavfi','-i','anullsrc=r=48000:cl=stereo']
    else: raise ValueError('A local source video is required to render an Open Audio Description video. Narration-only export is available now.')
    narration_args, filters = audio_description_mix(root, p, cues, audio_only=audio_only)
    args += narration_args
    export_type = 'Narration Audio' if audio_only else 'Open Audio Description' + caption_export_suffix(captions, content)
    extension = format
    relative, output, export_temporary = prepare_export_target(
        root, p, export_type, extension, replace_existing
    )
    try:
        with temporary_video_caption_file(p, 'none' if audio_only else captions, content) as caption_path:
            caption_index = 1 + len(cues)
            args += caption_input_args(captions, caption_path, p) if not audio_only else []
            args += ['-filter_complex',';'.join(filters)]
            if not audio_only:
                args += [
                    '-map','0:v:0',*caption_output_args(captions, caption_path, caption_index, content, format),
                ]
                if captions == 'open':
                    args += [*video_render_args(local(root, p['source'])), '-map_metadata', '0']
                else:
                    args += ['-c:v','copy']
            args += ['-map','[mix]']
            args += (audio_encoding_args(format) + video_audio_metadata(described=True)) if audio_only else ['-c:a','aac','-b:a','256k', *video_audio_metadata(described=True), *video_container_args(format)]
            args += ['-t',str(p['duration']),export_temporary]
            emit('Creating narration audio' if audio_only else 'Adding narration to the video')
            run_export(args, p['duration'], message='Creating narration audio' if audio_only else 'Creating described video')
            if audio_only:
                validate_audio_export(export_temporary, float(p['duration']), format)
            else:
                validate_captioned_video(export_temporary, float(p['duration']), captions)
                if captions == 'open':
                    validate_rendered_video(local(root, p['source']), export_temporary)
                else:
                    validate_video_stream_copy(local(root, p['source']), export_temporary)
            commit_export(
                p, relative, output, export_temporary,
                None if audio_only else ('renderedOpenCaptions' if captions == 'open' else 'copied'),
            )
    finally:
        export_temporary.unlink(missing_ok=True)


HLS_SEGMENT_DURATION = 6


def hls_web_export_type(audio, captions, content):
    audio_names = {
        'original': 'Original Audio',
        'closed-description': 'Closed Audio Description',
        'open-description': 'Open Audio Description',
    }
    if audio not in audio_names:
        raise ValueError('Web Playback audio must be original, closed-description, or open-description.')
    return 'Web Playback - ' + audio_names[audio] + caption_export_suffix(captions, content)


def fitted_video_size(width, height, maximum_width, maximum_height):
    """Fit a source inside one HLS rendition without upscaling or odd dimensions."""
    width, height = max(2, int(width)), max(2, int(height))
    scale = min(1.0, maximum_width / width, maximum_height / height)
    fitted_width = max(2, int(width * scale) // 2 * 2)
    fitted_height = max(2, int(height * scale) // 2 * 2)
    return fitted_width, fitted_height


def hls_video_renditions(project):
    width, height = int(project.get('width') or 0), int(project.get('height') or 0)
    if width < 1 or height < 1:
        raise ValueError('Video dimensions are missing. Prepare the project metadata before exporting Web Playback.')
    source_size = (max(2, width // 2 * 2), max(2, height // 2 * 2))
    profiles = [
        dict(name='4k', label='4K', maximum=(3840, 2160), bitrate='16000k', maxrate='17600k',
             buffer='32000k', bandwidth=18000000, level='5.2', codec='avc1.640034'),
        dict(name='1080p', label='1080p', maximum=(1920, 1080), bitrate='6000k', maxrate='6600k',
             buffer='12000k', bandwidth=7000000, level='4.2', codec='avc1.64002a'),
        dict(name='720p', label='720p', maximum=(1280, 720), bitrate='2800k', maxrate='3080k',
             buffer='5600k', bandwidth=3500000, level='4.0', codec='avc1.640028'),
        dict(name='480p', label='480p', maximum=(854, 480), bitrate='1000k', maxrate='1100k',
             buffer='2000k', bandwidth=1350000, level='4.0', codec='avc1.640028'),
    ]

    exact_profile = next(
        (profile for profile in profiles if source_size == profile['maximum']),
        None,
    )
    if exact_profile:
        source_rendition = {key: value for key, value in exact_profile.items() if key != 'maximum'}
        source_rendition['size'] = source_size
    else:
        pixels = source_size[0] * source_size[1]
        if pixels >= 3840 * 2160:
            rate = ('16000k', '17600k', '32000k', 18000000, '5.2', 'avc1.640034')
        elif pixels >= 1920 * 1080:
            rate = ('6000k', '6600k', '12000k', 7000000, '4.2', 'avc1.64002a')
        elif pixels >= 1280 * 720:
            rate = ('2800k', '3080k', '5600k', 3500000, '4.0', 'avc1.640028')
        else:
            rate = ('1400k', '1540k', '2800k', 1750000, '4.0', 'avc1.640028')
        source_rendition = dict(
            name='source', label=f'original {source_size[0]}×{source_size[1]}', size=source_size,
            bitrate=rate[0], maxrate=rate[1], buffer=rate[2], bandwidth=rate[3],
            level=rate[4], codec=rate[5],
        )

    renditions = [source_rendition]
    seen_sizes = {source_size}
    for profile in profiles:
        size = fitted_video_size(width, height, *profile['maximum'])
        if size in seen_sizes:
            continue
        rendition = {key: value for key, value in profile.items() if key != 'maximum'}
        rendition['size'] = size
        renditions.append(rendition)
        seen_sizes.add(size)

    if len(renditions) == 1:
        source_rendition['name'] = 'high'
        source_rendition['label'] = 'high'
        renditions.append(dict(
            name='economy', label='economy', size=source_size,
            bitrate='700k', maxrate='770k', buffer='1400k', bandwidth=1000000,
            level=source_rendition['level'], codec=source_rendition['codec'],
        ))
    return renditions


def hls_source_needs_tone_mapping(source):
    video = next(
        (stream for stream in probe(source).get('streams', []) if stream.get('codec_type') == 'video'),
        {},
    )
    return video.get('color_transfer') in ('smpte2084', 'arib-std-b67') or video.get('color_primaries') == 'bt2020'


def create_hls_video_rendition(source, project, destination, rendition, open_caption_path=None, tone_map_hdr=False, progress_range=(0.02, 0.92)):
    width, height = rendition['size']
    filters = []
    if tone_map_hdr:
        filters += [
            'zscale=t=linear:npl=100',
            'format=gbrpf32le',
            'tonemap=mobius:param=0.3:desat=0',
            'zscale=p=bt709:t=bt709:m=bt709:r=tv',
            'format=yuv420p',
        ]
    if open_caption_path is not None:
        filters.append(f"ass=filename='{ffmpeg_filter_path(open_caption_path)}'")
    filters.append(f'scale={width}:{height}')
    playlist = destination / f"{rendition['name']}.m3u8"
    segments = destination / f"{rendition['name']}-%05d.ts"
    run_export([
        tool('ffmpeg'), '-y', '-v', 'error', '-i', source,
        '-map', '0:v:0', '-an', '-sn', '-vf', ','.join(filters),
        '-c:v', 'libx264', '-preset', 'medium', '-profile:v', 'high', '-level:v', rendition['level'],
        '-pix_fmt', 'yuv420p', '-b:v', rendition['bitrate'], '-maxrate', rendition['maxrate'],
        '-bufsize', rendition['buffer'], '-sc_threshold', '0',
        '-force_key_frames', f'expr:gte(t,n_forced*{HLS_SEGMENT_DURATION})',
        '-f', 'hls', '-hls_time', str(HLS_SEGMENT_DURATION), '-hls_playlist_type', 'vod',
        '-hls_flags', 'independent_segments', '-hls_segment_filename', segments,
        '-t', str(project['duration']), playlist,
    ], project['duration'], *progress_range, message="Creating Web Playback video")


def create_hls_audio_rendition(root, project, destination, name, described=False, allow_incomplete=False, progress_range=(0.02, 0.92)):
    source = local(root, project['source'])
    playlist = destination / f'{name}.m3u8'
    segments = destination / f'{name}-%05d.ts'
    if described:
        cues = exportable_narration_cues(root, project, allow_incomplete)
        narration_args, filters = audio_description_mix(root, project, cues, audio_only=False)
        inputs = ['-i', source, *narration_args]
        mapping = ['-filter_complex', ';'.join(filters), '-map', '[mix]']
    elif project.get('hasAudio'):
        inputs = ['-i', source]
        mapping = ['-map', '0:a:0']
    else:
        inputs = ['-f', 'lavfi', '-i', 'anullsrc=r=48000:cl=stereo']
        mapping = ['-map', '0:a:0']
    run_export([
        tool('ffmpeg'), '-y', '-v', 'error', *inputs, *mapping, '-vn', '-sn',
        '-c:a', 'aac', '-profile:a', 'aac_low', '-b:a', '192k', '-ar', '48000', '-ac', '2',
        '-f', 'hls', '-hls_time', str(HLS_SEGMENT_DURATION), '-hls_playlist_type', 'vod',
        '-hls_segment_filename', segments, '-t', str(project['duration']), playlist,
    ], project['duration'], *progress_range, message='Creating Web Playback audio')


def webvtt_timestamp(seconds):
    milliseconds = max(0, int(round(float(seconds) * 1000)))
    return f'{milliseconds // 3600000:02}:{milliseconds // 60000 % 60:02}:{milliseconds // 1000 % 60:02}.{milliseconds % 1000:03}'


def write_hls_subtitle_rendition(project, destination, name, content):
    segments = validated_caption_segments(project, content)
    vtt_name = f'{name}.vtt'
    lines = ['WEBVTT', 'X-TIMESTAMP-MAP=LOCAL:00:00:00.000,MPEGTS:0', '']
    for index, segment in enumerate(segments, 1):
        lines += [
            str(index),
            f"{webvtt_timestamp(segment['start'])} --> {webvtt_timestamp(segment['end'])}",
            segment['text'],
            '',
        ]
    (destination / vtt_name).write_text('\n'.join(lines), encoding='utf-8')
    duration = float(project['duration'])
    (destination / f'{name}.m3u8').write_text(
        '#EXTM3U\n'
        '#EXT-X-VERSION:3\n'
        f'#EXT-X-TARGETDURATION:{max(1, math.ceil(duration))}\n'
        '#EXT-X-MEDIA-SEQUENCE:0\n'
        '#EXT-X-PLAYLIST-TYPE:VOD\n'
        f'#EXTINF:{duration:.3f},\n'
        f'{vtt_name}\n'
        '#EXT-X-ENDLIST\n',
        encoding='utf-8',
    )


def hls_attribute(value):
    return str(value).replace('\\', '\\\\').replace('"', '\\"')


def write_hls_master(project, destination, renditions, audio, captions, content):
    lines = ['#EXTM3U', '#EXT-X-VERSION:3', '#EXT-X-INDEPENDENT-SEGMENTS']
    lines.append(
        '#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="audio",NAME="Original Audio",LANGUAGE="und",CHANNELS="2",'
        'DEFAULT=YES,AUTOSELECT=YES,URI="audio/original.m3u8"'
    )
    if audio == 'closed-description':
        lines.append(
            f'#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="audio",NAME="{hls_attribute(language_results.track_title())} - Audio Description",LANGUAGE="{language_results._export_language if language_results._export_language != "auto" else "und"}",CHANNELS="2",'
            'DEFAULT=NO,AUTOSELECT=YES,CHARACTERISTICS="public.accessibility.describes-video",'
            'URI="audio/described.m3u8"'
        )
    elif audio == 'open-description':
        lines[-1] = (
            f'#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="audio",NAME="{hls_attribute(language_results.track_title())} - Audio Description",LANGUAGE="{language_results._export_language if language_results._export_language != "auto" else "und"}",CHANNELS="2",'
            'DEFAULT=YES,AUTOSELECT=YES,CHARACTERISTICS="public.accessibility.describes-video",'
            'URI="audio/described.m3u8"'
        )

    subtitle_tracks = []
    if captions == 'dual-closed':
        subtitle_tracks = [
            ('transcript', f'{language_results.track_title()} Transcript', 'transcript'),
            ('ad-transcript', f'{language_results.track_title()} Descriptive Transcript', 'combined'),
        ]
    elif captions == 'closed':
        subtitle_tracks = [
            ('ad-transcript', f'{language_results.track_title()} Descriptive Transcript', 'combined')
            if content == 'combined'
            else ('transcript', f'{language_results.track_title()} Transcript', 'transcript')
        ]
    for name, title, track_content in subtitle_tracks:
        autoselect = 'NO' if track_content == 'combined' else 'YES'
        lines.append(
            '#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID="subtitles",'
            f'NAME="{hls_attribute(title)}",LANGUAGE="{language_results._export_language if language_results._export_language != "auto" else "und"}",DEFAULT=NO,AUTOSELECT={autoselect},FORCED=NO,'
            'CHARACTERISTICS="public.accessibility.transcribes-spoken-dialog",'
            f'URI="subtitles/{name}.m3u8"'
        )

    for rendition in renditions:
        width, height = rendition['size']
        codecs = rendition['codec'] + ',mp4a.40.2' + (',wvtt' if subtitle_tracks else '')
        attributes = [
            f"BANDWIDTH={rendition['bandwidth']}",
            f'RESOLUTION={width}x{height}',
            f'CODECS="{codecs}"',
            'AUDIO="audio"',
        ]
        if subtitle_tracks:
            attributes.append('SUBTITLES="subtitles"')
        lines += ['#EXT-X-STREAM-INF:' + ','.join(attributes), f"video/{rendition['name']}.m3u8"]
    (destination / 'master.m3u8').write_text('\n'.join(lines) + '\n', encoding='utf-8')


def write_hls_web_files(project, destination):
    title = html.escape(str(project.get('name') or 'VidiStudio Web Playback'))
    width, height = fitted_video_size(project.get('width') or 16, project.get('height') or 9, 960, 540)
    (destination / 'index.html').write_text(f'''<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>{title}</title>
  <link href="https://vjs.zencdn.net/8.23.4/video-js.css" rel="stylesheet">
</head>
<body>
  <main>
    <h1>{title}</h1>
    <video-js id="vidistudio-player" class="vjs-default-skin vjs-big-play-centered" controls preload="metadata" width="960" height="540">
      <source src="master.m3u8" type="application/x-mpegURL">
      <p class="vjs-no-js">Enable JavaScript to play this HLS video.</p>
    </video-js>
    <p><a href="master.m3u8">Open the HLS master playlist</a></p>
  </main>
  <script src="https://vjs.zencdn.net/8.23.4/video.min.js"></script>
  <script>videojs('vidistudio-player', {{fluid: true, aspectRatio: '{width}:{height}'}});</script>
</body>
</html>
''', encoding='utf-8')
    (destination / 'README.txt').write_text(
        'VidiStudio Web Playback (HLS)\n\n'
        'Upload this entire folder to one location on an HTTP or HTTPS web server. '\
        'Open index.html to use the included Video.js player, or load master.m3u8 from your own Video.js player.\n\n'
        'Recommended MIME types:\n'
        '  .m3u8  application/vnd.apple.mpegurl\n'
        '  .ts    video/mp2t\n'
        '  .vtt   text/vtt\n\n'
        'If the player and media use different origins, configure CORS for GET requests. '\
        'Do not rename or move individual files inside this folder because the playlists use relative URLs.\n',
        encoding='utf-8',
    )


def validate_hls_web_export(destination, project, renditions, audio, captions):
    master = (destination / 'master.m3u8').read_text(encoding='utf-8')
    if '#EXT-X-STREAM-INF:' not in master or 'AUDIO="audio"' not in master:
        raise ValueError('Web Playback export is missing its HLS video or audio declarations.')
    if audio == 'closed-description' and 'public.accessibility.describes-video' not in master:
        raise ValueError('Web Playback export is missing Audio Description accessibility metadata.')
    if captions in ('closed', 'dual-closed') and 'SUBTITLES="subtitles"' not in master:
        raise ValueError('Web Playback export is missing its switchable caption declarations.')
    expected_duration = float(project['duration'])
    for rendition in renditions:
        info = probe(destination / 'video' / f"{rendition['name']}.m3u8")
        videos = [stream for stream in info.get('streams', []) if stream.get('codec_type') == 'video']
        if len(videos) != 1 or videos[0].get('codec_name') != 'h264':
            raise ValueError('Web Playback export is missing an H.264 video rendition.')
        duration = float(info.get('format', {}).get('duration', videos[0].get('duration', 0)))
        if abs(duration - expected_duration) > .75:
            raise ValueError('Web Playback video duration does not match the project.')
    audio_names = ('original', 'described') if audio == 'closed-description' else (
        ('described',) if audio == 'open-description' else ('original',)
    )
    for name in audio_names:
        info = probe(destination / 'audio' / f'{name}.m3u8')
        streams = [stream for stream in info.get('streams', []) if stream.get('codec_type') == 'audio']
        if len(streams) != 1 or streams[0].get('codec_name') != 'aac':
            raise ValueError('Web Playback export is missing an AAC audio rendition.')
    if not (destination / 'index.html').is_file() or not (destination / 'README.txt').is_file():
        raise ValueError('Web Playback export is missing its Video.js player or hosting instructions.')


def export_hls_web(root, project, audio='closed-description', captions='none', content='transcript',
                   allow_incomplete=False, replace_existing=False):
    """Create an adaptive HLS VOD folder for Video.js and native HLS players."""
    if project.get('sourceType') == 'youtube' or not project.get('source'):
        raise ValueError('Web Playback export requires a local source video.')
    if captions not in ('none', 'closed', 'open', 'dual-closed'):
        raise ValueError('Web Playback captions must be none, closed, open, or dual-closed.')
    export_type = hls_web_export_type(audio, captions, content)
    relative = export_relative_path(root, project, export_type, 'folder').removesuffix('.folder')
    output = root / relative
    if output.exists() and not replace_existing:
        raise ExportAlreadyExists(relative)
    temporary = output.with_name(f'.{output.name}.generating-{uuid.uuid4().hex}')
    try:
        (temporary / 'video').mkdir(parents=True)
        (temporary / 'audio').mkdir()
        source = local(root, project['source'])
        renditions = hls_video_renditions(project)
        tone_map_hdr = hls_source_needs_tone_mapping(source)
        job_count = len(renditions) + int(audio in ('original', 'closed-description')) + int(audio in ('closed-description', 'open-description'))
        completed_jobs = 0

        def next_progress_range():
            nonlocal completed_jobs
            start = 0.02 + 0.90 * completed_jobs / job_count
            completed_jobs += 1
            return start, 0.02 + 0.90 * completed_jobs / job_count

        with temporary_video_caption_file(project, 'open' if captions == 'open' else 'none', content) as open_caption_path:
            for rendition in renditions:
                emit(f"Creating {rendition['label']} Web Playback video")
                create_hls_video_rendition(
                    source, project, temporary / 'video', rendition,
                    open_caption_path=open_caption_path,
                    tone_map_hdr=tone_map_hdr,
                    progress_range=next_progress_range(),
                )
        if audio in ('original', 'closed-description'):
            emit('Creating original Web Playback audio')
            create_hls_audio_rendition(root, project, temporary / 'audio', 'original', progress_range=next_progress_range())
        if audio in ('closed-description', 'open-description'):
            emit('Creating described Web Playback audio')
            create_hls_audio_rendition(
                root, project, temporary / 'audio', 'described', described=True,
                allow_incomplete=allow_incomplete, progress_range=next_progress_range(),
            )
        emit('Packaging Web Playback', exportProgress=0.94)
        if captions in ('closed', 'dual-closed'):
            (temporary / 'subtitles').mkdir()
            tracks = [('transcript', 'transcript'), ('ad-transcript', 'combined')] if captions == 'dual-closed' else [
                ('ad-transcript', 'combined') if content == 'combined' else ('transcript', 'transcript')
            ]
            for name, track_content in tracks:
                write_hls_subtitle_rendition(project, temporary / 'subtitles', name, track_content)
        write_hls_master(project, temporary, renditions, audio, captions, content)
        write_hls_web_files(project, temporary)
        emit('Checking Web Playback files', exportProgress=0.96)
        validate_hls_web_export(temporary, project, renditions, audio, captions)
        commit_directory_export(project, relative, output, temporary)
    finally:
        if temporary.exists():
            shutil.rmtree(temporary)


@contextlib.contextmanager
def project_lock(root):
    lock=root/'.engine.lock'
    # OS lock is automatically released when the process dies.
    with open(lock,'a+b') as f:
        if os.name == 'nt':
            import msvcrt
            f.seek(0); f.write(b'0'); f.flush(); f.seek(0)
            try: msvcrt.locking(f.fileno(),msvcrt.LK_NBLCK,1)
            except OSError: raise ValueError('This project is already processing.')
        else:
            import fcntl
            try: fcntl.flock(f,fcntl.LOCK_EX|fcntl.LOCK_NB)
            except BlockingIOError: raise ValueError('This project is already processing.')
        yield


def clear_generated(root, p):
    folders = ['metadata', 'thumbnails', 'transcript', 'audio-description', 'exports']
    source = local(root, p['source']).resolve() if p.get('source') else None
    for name in folders:
        folder = root / name
        if folder.is_symlink() or (source and (folder.resolve() == source or folder.resolve() in source.parents)):
            raise ValueError('Cannot clear generated content: a generated folder contains the source video or is a symbolic link.')
    for name in folders:
        folder = root / name
        if folder.exists(): shutil.rmtree(folder)
    for key in ('thumbnails', 'transcript', 'cues', 'exports', 'undoStack', 'redoStack', 'transcriptUndoStack', 'transcriptRedoStack'):
        p[key] = []
    p['exportMediaInfo'] = {}
    p['summary'] = ''
    p['transcriptGenerated'] = False
    p['summaryGenerated'] = False
    p['descriptionsGenerated'] = False
    p['hasProcessed'] = False
    p.pop('narrationEngine', None)
    p.pop('narrationVoice', None)
    p.pop('error', None)

def reset_generated_directory(root, p, relative):
    folder = root / relative
    source = local(root, p['source']).resolve() if p.get('source') else None
    if folder.is_symlink():
        raise ValueError(f'Cannot delete generated content: {relative} is a symbolic link.')
    resolved = local(root, relative)
    if source and (resolved == source or resolved in source.parents):
        raise ValueError('Cannot delete generated content because it contains the source video.')
    if resolved.exists():
        shutil.rmtree(resolved)

def delete_generated_components(root, p, components):
    selected = set(components)
    allowed = {'transcript', 'summary', 'descriptions', 'narration', 'thumbnails', 'exports', 'history'}
    if not selected or not selected.issubset(allowed):
        raise ValueError('Choose at least one valid generated-content component.')

    if 'transcript' in selected:
        reset_generated_directory(root, p, 'transcript')
        p['transcript'] = []
        p['transcriptGenerated'] = False
    if 'transcript' in selected or 'history' in selected:
        p['transcriptUndoStack'] = []
        p['transcriptRedoStack'] = []
    if 'summary' in selected:
        summary = root/'metadata/summary.json'
        if summary.is_symlink(): raise ValueError('Cannot delete a symbolic-link summary.')
        local(root, 'metadata/summary.json').unlink(missing_ok=True)
        p['summary'] = ''
        p['summaryGenerated'] = False
    if 'descriptions' in selected:
        reset_generated_directory(root, p, 'audio-description')
        p['cues'] = []
        p['descriptionsGenerated'] = False
        p['undoStack'] = []
        p['redoStack'] = []
        p.pop('narrationEngine', None)
        p.pop('narrationVoice', None)
    elif 'narration' in selected:
        delete_description_narration(root, p)
    if 'thumbnails' in selected:
        reset_generated_directory(root, p, 'thumbnails')
        p['thumbnails'] = []
    if 'exports' in selected:
        reset_generated_directory(root, p, 'exports')
        p['exports'] = []
        p['exportMediaInfo'] = {}
    if 'history' in selected:
        reset_generated_directory(root, p, 'metadata/history')
        p['undoStack'] = []
        p['redoStack'] = []

    p['hasProcessed'] = bool(p.get('transcriptGenerated') or p.get('summaryGenerated') or p.get('descriptionsGenerated')
                             or p.get('transcript') or p.get('summary') or p.get('cues') or p.get('exports'))


def delete_segment_audio(root, p, segment_id):
    cue = next((candidate for candidate in p.get('cues', []) if candidate.get('id') == segment_id), None)
    if cue is None:
        raise ValueError('Select an audio description segment.')
    audio = cue.get('audio')
    if not audio:
        raise ValueError('This audio description segment has no generated audio.')
    audio_root = local(root, 'audio-description')
    audio_path = local(root, audio)
    if audio_path != audio_root and audio_root not in audio_path.parents:
        raise ValueError('The segment audio path is outside the audio-description folder.')
    shared = any(
        candidate.get('id') != segment_id and candidate.get('audio') == audio
        for candidate in p.get('cues', [])
    )
    retained = dict(p)
    retained['cues'] = [c for c in p.get('cues', []) if c.get('id') != segment_id]
    retained['languageResults'] = [r for r in p.get('languageResults', []) if r.get('id') != p.get('activeResultIDs', {}).get(language_results.effective_language(p, 'descriptions'), {}).get('descriptions')]
    if not shared and audio not in language_results.referenced_paths(retained):
        if audio_path.is_dir() and not audio_path.is_symlink():
            raise ValueError('The segment audio path is not an audio file.')
        audio_path.unlink(missing_ok=True)
    for key in ('audio', 'audioText', 'audioDuration', 'audioSettings', 'audioEngine', 'audioVoice', 'audioStart', 'audioEnd', 'audioError', 'audioOrigin', 'audioSourceName'):
        cue.pop(key, None)
    if not any(candidate.get('audio') for candidate in p.get('cues', [])):
        p.pop('narrationEngine', None)
        p.pop('narrationVoice', None)
    remove_empty_directory(audio_root)

def validate_analysis_prerequisites(command, root, project):
    if command != 'transcribe' and not (project.get('transcriptGenerated') or project.get('transcript')):
        raise ValueError('Run transcription first.')
    if command == 'generate-ad-cues' and not project['summary'].strip():
        raise ValueError('Generate the summary first.')

def export_original_video(root, project, replace_existing=False):
    """Save the local source video unchanged when no captions or AD are selected."""
    if project.get('sourceType') == 'youtube' or not project.get('source'):
        raise ValueError('Original video export requires a local source video.')
    source = local(root, project['source'])
    extension = source.suffix.lstrip('.').lower() or 'mp4'
    relative, output, temporary = prepare_export_target(
        root, project, 'Original Video', extension, replace_existing
    )
    try:
        shutil.copyfile(source, temporary)
        validate_video_stream_copy(source, temporary)
        commit_export(project, relative, output, temporary, 'copied', preserve_bytes=True)
    finally:
        temporary.unlink(missing_ok=True)


def dispatch_project(args, root, p):
    if args.command in ('cloud-upload','cloud-remove','cloud-rename'):
        return cloud_video.update(args, root, p, config(), SimpleNamespace(**globals()))
    core = SimpleNamespace(**globals())
    local_exports = {'export-original-video', 'export-original-audio', 'export-described-audio', 'export-youtube-original-audio',
                     'export-youtube-described-audio', 'combine-imported-audio'}
    if args.command in youtube_playback.VIDEO_EXPORTS or args.command in local_exports:
        view = youtube_playback.for_video_export(root, p, core)
        if view is not p:
            step = args
            if args.command in ('export-youtube-original-audio', 'export-youtube-described-audio'):
                step = SimpleNamespace(**vars(args))
                if args.command == 'export-youtube-original-audio':
                    step.command = 'export-original-audio'
                elif args.ad_source == 'imported':
                    step.command = 'combine-imported-audio'
                    step.audio_only = True
                else:
                    step.command = 'export-described-audio'
            dispatch_project(step, root, view)
            for field in ('exports', 'exportMediaInfo', 'exportAudioSources', '_lastCreatedExport'):
                if field in view and (field != '_lastCreatedExport' or p.get('_exportView')):
                    p[field] = view[field]
            return
    if args.command in audio_sources.COMMANDS:
        return audio_sources.execute(args, root, p, core)
    if args.command in import_assets.COMMANDS:
        return import_assets.execute(args, root, p, core)
    if args.command=='cleanup-project':
        result=cleanup_project_storage(root,p);emit('Project cleanup complete',removedFiles=result['files'],removedBytes=result['bytes'])
    elif args.command in ('undo-transcript', 'redo-transcript'):
        restore_transcript(p, redo=args.command == 'redo-transcript')
    elif args.command=='reanalyze-transcript-segment':
        if not args.input: raise ValueError('Choose a transcript range to analyze.')
        reanalyze_transcript_segment(root,p,json.loads(args.input.read_text(encoding='utf-8')))
    elif args.command=='reanalyze-segment':
        if not args.input: raise ValueError('Choose a segment to analyze.')
        reanalyze_segment(root,p,json.loads(args.input.read_text(encoding='utf-8')))
    elif args.command in ('prepare-analysis-video','check-video-availability'):
        if p.get('sourceType') == 'youtube' or not p.get('source'):
            raise ValueError('YouTube videos are accessed directly; no preparation is needed.')
        client=gemini_client(p)
        try:
            if args.command=='prepare-analysis-video': reusable_video(root,p,client)
            else: remote_video_status(root,p,client)
        finally: client.close()
    elif args.command=='clear-generated': clear_generated(root,p)
    elif args.command=='delete-generated': delete_generated_components(root,p,args.component)
    elif args.command=='delete-segment-audio': delete_segment_audio(root,p,args.segment)
    elif args.command=='probe-video': atomic_json(root/'metadata/probe.json',probe(local(root,p['source'])))
    elif args.command=='generate-thumbnails': thumbnails(root,p)
    elif args.command in ('transcribe','generate-summary','generate-ad-cues'):
        validate_analysis_prerequisites(args.command, root, p)
        ai_video(root,p,args.command)
    elif args.command=='synthesize-tts': synthesize(root,p,args.segment,args.changed,args.regenerate_all,args.segments)
    elif args.command in ('export-final-video','export-open-audio-description-video'):
        export(root,p,allow_incomplete=args.allow_incomplete_narration,captions=args.captions,content=args.content,replace_existing=args.replace_existing,media_format=args.media_format)
    elif args.command in ('export-selectable-video','export-closed-audio-description-video'):
        export(root,p,allow_incomplete=args.allow_incomplete_narration,selectable=True,captions=args.captions,content=args.content,replace_existing=args.replace_existing,media_format=args.media_format)
    elif args.command=='export-closed-caption-video': export_captioned_video(root,p,content=args.content,replace_existing=args.replace_existing,media_format=args.media_format)
    elif args.command=='export-dual-closed-caption-video': export_captioned_video(root,p,dual_closed=True,replace_existing=args.replace_existing,media_format=args.media_format)
    elif args.command=='export-open-caption-video': export_captioned_video(root,p,open_captions=True,content=args.content,replace_existing=args.replace_existing,media_format=args.media_format)
    elif args.command=='export-original-video': export_original_video(root, p, args.replace_existing)
    elif args.command=='export-original-audio': export_program_audio(root,p,replace_existing=args.replace_existing,media_format=args.media_format)
    elif args.command=='export-described-audio': export_program_audio(root,p,described=True,allow_incomplete=args.allow_incomplete_narration,replace_existing=args.replace_existing,media_format=args.media_format)
    elif args.command=='export-youtube-described-audio': export_youtube_described_audio(root,p,replace_existing=args.replace_existing,media_format=args.media_format,ad_source=args.ad_source)
    elif args.command=='export-youtube-original-audio': export_youtube_audio(root,p,replace_existing=args.replace_existing,media_format=args.media_format)
    elif args.command=='export-hls':
        export_hls_web(
            root,p,audio=args.web_audio,captions=args.captions,content=args.content,
            allow_incomplete=args.allow_incomplete_narration,replace_existing=args.replace_existing,
        )
    elif args.command=='save-cues':
        if not args.input: raise ValueError('--input is required.')
        cues=validate_authored_cues(json.loads(args.input.read_text(encoding='utf-8')),p['cues'],p['duration'],p['transcript'])
        track_cue_origins(cues,p['cues']);parity.remember(p);p['cues']=cues
        p['descriptionsGenerated']=True
        p['exports']=[]
        p['exportMediaInfo']={}
    elif args.command=='save-segments':
        if not args.input: raise ValueError('--input is required.')
        payload=json.loads(args.input.read_text(encoding='utf-8'))
        if not isinstance(payload,dict) or not isinstance(payload.get('transcript'),list) or not isinstance(payload.get('cues'),list):
            raise ValueError('Editable segments input must contain transcript and cues lists.')
        save_segments(p,payload['transcript'],payload['cues'])
    elif args.command=='save-summary':
        origin = None
        if args.input:
            text = args.input.read_text(encoding='utf-8')
            try:
                payload = json.loads(text)
                if isinstance(payload, dict) and 'summary' in payload:
                    text, origin = payload['summary'], payload.get('summaryOrigin')
            except json.JSONDecodeError:
                pass
        elif args.text is not None:
            text = args.text
        else:
            raise ValueError('Summary text or --input file is required.')
        import_assets.save_summary(p, text, origin)
    elif args.command in parity.COMMANDS: parity.execute(args,root,p,core)

def analysis_source(root, project):
    copy = project.get('analysisCopy')
    return local(root, copy['path'] if copy else project['source'])


def check_copy_cancellation():
    if os.name == 'nt':
        youtube_audio.check_cancelled()


def encode_analysis_copy(root, project):
    source = local(root, project['source'])
    duration = project['duration']
    limit = MAX_LOCAL_VIDEO_SIZE_BYTES
    cfg = config()
    if cfg.get('aiProvider') == 'vertex' and vertex_ai.express(cfg):
        models = cfg.get('vertexExpressModels') or {}
        limit = min(256_000_000 if models.get(stage, 'gemini-3').startswith('gemini-3') else 15_000_000
                    for stage in ('youtube_transcript', 'summary', 'audio_descriptions'))
    # Leave room for MP4 tables and encoder variance. Short inputs use a quality cap.
    target = min(limit * 0.8, source.stat().st_size * 0.45)
    total_rate = int(8 * target / duration)
    audio_rate = min(96_000, total_rate // 5) if project['hasAudio'] else 0
    video_rate = min(1_200_000, total_rate - audio_rate)
    if video_rate < 12_000:
        raise import_assets.ImportIssue('Couldn’t Create Smaller AI Copy', 'This video is too long to create a usable AI copy within the analysis limit.')
    relative = 'analysis/ai-' + uuid.uuid4().hex[:12] + '.mp4'
    output = local(root, relative)
    output.parent.mkdir(exist_ok=True)
    try:
        for attempt in range(2):
            message = 'Creating smaller AI copy' if not attempt else 'Retrying smaller AI copy at a lower bitrate'
            emit(message, progress=0)
            command = [tool('ffmpeg'), '-nostdin', '-y', '-v', 'error', '-i', source,
                       '-map', '0:V:0', '-map', '0:a:0?', '-map_metadata', '-1', '-map_chapters', '-1',
                       '-vf', "scale='min(iw,1280)':'min(ih,720)':force_original_aspect_ratio=decrease:force_divisible_by=2",
                       '-c:v', 'libx264', '-preset', 'veryfast', '-pix_fmt', 'yuv420p', '-crf', '26',
                       '-maxrate', str(video_rate), '-bufsize', str(video_rate * 2)]
            if audio_rate:
                command += ['-c:a', 'aac', '-ac', '2', '-b:a', str(audio_rate)]
            run([*command, '-movflags', '+faststart', output], timeout=max(3600, duration * 5),
                export_progress=(duration, 0, 0.9, message), progress_key='progress')
            check_copy_cancellation()
            size = output.stat().st_size
            if 0 < size < min(limit, source.stat().st_size):
                break
            video_rate = max(8_000, video_rate // 2)
        else:
            raise import_assets.ImportIssue('Couldn’t Create Smaller AI Copy', 'FFmpeg could not make a complete video below the analysis limit.')
        emit('Verifying smaller AI copy', progress=0.92)
        info = probe(output)
        stream = next(s for s in info['streams'] if s['codec_type'] == 'video')
        audio = next((s for s in info['streams'] if s['codec_type'] == 'audio'), {})
        actual_duration = float(info['format']['duration'])
        if not math.isfinite(actual_duration) or abs(actual_duration - duration) > 0.5 or bool(audio) != project['hasAudio']:
            raise import_assets.ImportIssue('Couldn’t Create Smaller AI Copy', 'The AI copy did not preserve the original duration or audio.')
        return dict(path=relative, size=size, duration=actual_duration, width=stream['width'],
                    height=stream['height'], codec=stream['codec_name'], audio=audio.get('codec_name', 'None'))
    except BaseException:
        output.unlink(missing_ok=True)
        raise


def regenerate_analysis_copy(root, project):
    original = local(root, project['source']) if project.get('source') else None
    if original is None or not original.is_file():
        raise import_assets.ImportIssue('Couldn’t Create Smaller AI Copy', 'The original video file is unavailable.')
    folder = root / 'analysis'
    if folder.is_symlink():
        raise import_assets.ImportIssue('Couldn’t Create Smaller AI Copy', 'The AI copy folder is a symbolic link.')
    previous = project.get('analysisCopy')
    previous_path = local(root, previous['path']) if previous else None
    manifest = root / 'project.json'
    saved = json.loads(manifest.read_text(encoding='utf-8'))
    copy = encode_analysis_copy(root, project)
    fresh = local(root, copy['path'])
    try:
        cloud = project.get('cloudVideo')
        if cloud and cloud_video.crc32c(fresh) != cloud.get('crc32c'):
            raise import_assets.ImportIssue('Couldn’t Create Smaller AI Copy', 'The new encode differs from the uploaded AI copy. Remove the project-owned cloud copy before replacing it.')
        emit('Saving smaller AI copy', progress=0.97)
        check_copy_cancellation()
        project['analysisCopy'] = copy
        project.pop('geminiVideo', None)
        save(root, project)
    except BaseException:
        # The atomic save may have finished just before cancellation arrived.
        if json.loads(manifest.read_text(encoding='utf-8')).get('analysisCopy') != copy:
            fresh.unlink(missing_ok=True)
        raise

    # Retire older generated files only after the validated replacement is published.
    # Keep the previously referenced copy until the end so a cleanup failure can roll back.
    try:
        for candidate in folder.glob('ai-*.mp4'):
            if (re.fullmatch(r'ai-[0-9a-f]{12}\.mp4', candidate.name) and not candidate.is_symlink()
                    and candidate not in (fresh, previous_path, original)):
                candidate.unlink(missing_ok=True)
        if previous_path is not None and previous_path.parent == folder and previous_path not in (fresh, original):
            previous_path.unlink(missing_ok=True)
    except OSError as exc:
        atomic_json(manifest, saved)
        fresh.unlink(missing_ok=True)
        raise import_assets.ImportIssue('Couldn’t Replace Smaller AI Copy', 'Close any player that has the AI copy open and try again.') from exc


def import_local_video(args, cloud_reference=None):
    if not args.video or not args.library: raise ValueError('Import requires --video and --library.')
    reducing = getattr(args, 'smaller_ai_copy', False)
    if not reducing:
        ensure_supported_local_video(args.video, cloud=args.command in ('cloud-create', 'cloud-import'))
    if args.command != 'cloud-import':
        try:
            ensure_unique_local_video(args.library, args.video.name)
        except ValueError as exc:
            if str(exc) != DUPLICATE_PROJECT_MESSAGE:
                raise
            import_assets.confirm_warning(
                args, 'duplicate-video', 'Project Already Exists',
                'A project with this video filename already exists. Import Anyway creates a separate project. The existing one is unchanged.',
                diagnostic=DUPLICATE_PROJECT_MESSAGE, context=[str(args.library), str(args.video)])
    info=probe(args.video)
    streams=info['streams']; video=next((s for s in streams if s['codec_type']=='video' and not s.get('disposition', {}).get('attached_pic')),None)
    if not video: raise import_assets.ImportIssue('Video Couldn’t Be Imported', 'The selected file has no video stream.')
    duration=float(info['format'].get('duration',video.get('duration',0)))
    if not math.isfinite(duration) or duration<=0: raise ValueError('The video duration could not be determined.')
    library = args.library.resolve()
    destination = library / (args.video.stem[:60] + '-' + str(uuid.uuid4())[:8])
    library.mkdir(parents=True, exist_ok=True)
    if reducing:
        # Keep the unpublished manifest below the library scanner's depth.
        with tempfile.TemporaryDirectory(dir=library, prefix='.import-') as staging:
            staged = Path(staging) / 'project'
            try:
                write_video_project(args, staged, info, video, duration, cloud_reference, reducing=True)
                check_copy_cancellation()
                staged.rename(destination)
            except BaseException:
                # Roll back only the generation uploaded by this new project.
                manifest = staged / 'project.json'
                if args.command == 'cloud-create' and manifest.is_file():
                    pending = json.loads(manifest.read_text(encoding='utf-8'))
                    if pending.get('cloudVideo'):
                        cloud_video.delete_project_object(config(), pending['id'], pending['cloudVideo'], emit)
                raise
    else:
        write_video_project(args, destination, info, video, duration, cloud_reference, reducing=False)
    emit('Import complete', project=str(destination), progress=1)


def write_video_project(args, root, info, video, duration, cloud_reference, *, reducing):
    streams = info['streams']
    for folder in ['source','metadata','thumbnails']: (root/folder).mkdir(parents=True,exist_ok=True)
    source='source/'+args.video.name
    emit('Copying source video into local project')
    if reducing:
        with args.video.open('rb') as src, (root/source).open('xb') as dest:
            while block := src.read(8 * 1024 * 1024):
                check_copy_cancellation()
                dest.write(block)
    else:
        shutil.copy2(args.video,root/source)
    p=dict(schemaVersion=2,id=str(uuid.uuid4()),name=args.video.stem,source=source,duration=duration,width=video.get('width',0),height=video.get('height',0),hasAudio=any(s['codec_type']=='audio' for s in streams),createdAt=time.time(),updatedAt=time.time(),thumbnails=[],transcript=[],summary='',cues=[],exports=[],exportMediaInfo={},status='Imported',transcriptGenerated=False,summaryGenerated=False,descriptionsGenerated=False)
    if reducing:
        info['format']['filename'] = source
        p['analysisCopy'] = encode_analysis_copy(root, p)
        emit('Saving smaller AI copy', progress=0.97)
    if cloud_reference and reducing:
        p['originalCloudVideo'] = cloud_reference
    elif cloud_reference:
        p.update(sourceType='cloud', cloudVideo=cloud_reference)
    language_results.migrate(p, language_results.default_language(config()))
    atomic_json(root/'metadata/probe.json',info); save(root,p)
    if not reducing: emit('Project imported',project=str(root))
    with project_lock(root):
        thumbnails(root,p)
        cleanup_project_storage(root,p)
        save(root,p)
        if args.command == 'cloud-create':
            cloud_video.update(SimpleNamespace(command='cloud-upload'), root, p, config(), SimpleNamespace(**globals()))



def delete_cloud_project_video(args):
    owner = args.cloud_owner
    record = dict(project=args.source_project, bucket=args.source_bucket, object=args.name,
                  generation=args.source_generation)
    if not owner or not all(record.values()):
        raise ValueError('The project has no complete cloud video reference.')
    root = args.project
    manifest = root / 'project.json' if root else None
    if manifest and manifest.is_file():
        with project_lock(root):
            project = json.loads(manifest.read_text(encoding='utf-8'))
            current = project.get('cloudVideo')
            if current and current.get('ownership') == 'referenced':
                raise PermissionError('This project references an existing Cloud Storage video.')
            if project['id'] != owner or not current or any(current.get(key) != value for key, value in record.items()):
                raise ValueError('The project’s recorded cloud video changed. Refresh the project and retry.')
            cloud_video.delete_project_object(config(), owner, record, emit)
            cloud_video.detach_cloud_video(root, project, save)
    else:
        cloud_video.delete_project_object(config(), owner, record, emit)
    emit('Cloud project video removed', cloudProjectVideoDeleted=True)


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--voice-search', default='')
    parser.add_argument('--smaller-ai-copy', action='store_true')
    parser.add_argument('--playback-copy', choices=['original','ai'])
    parser.add_argument('command',choices=['regenerate-ai-copy','set-copy-playback','cloud-projects','cloud-delete-project-video','cloud-object-permissions','cloud-object-rename','cloud-object-delete','cloud-browse','cloud-preview','cloud-list','cloud-import','cloud-create','vertex-connect','vertex-adopt-google-signin','vertex-disconnect','vertex-check','cloud-upload','cloud-rename','cloud-remove','elevenlabs-settings','preview-sarvam-sample','check-sarvam-key','list-sarvam-models','normalize-speech','check-api-key','reanalyze-transcript-segment','undo-transcript','redo-transcript','reanalyze-segment','prepare-analysis-video','check-video-availability','cleanup-project','clear-generated','delete-generated','delete-segment-audio','list-models','list-voices','preview-tts','synthesize-speech','import-video','probe-video','generate-thumbnails','transcribe','generate-summary','generate-ad-cues','synthesize-tts','export-final-video','export-selectable-video','export-closed-audio-description-video','export-open-audio-description-video','export-closed-caption-video','export-dual-closed-caption-video','export-open-caption-video','export-original-video','export-original-audio','export-described-audio','export-youtube-described-audio','export-youtube-original-audio','download-youtube-audio','export-hls','save-cues','save-segments','save-summary','doctor','read-youtube-metadata','expire-youtube-cache',*parity.COMMANDS,*import_assets.COMMANDS,*audio_sources.COMMANDS,*language_results.COMMANDS,*youtube_playback.COMMANDS])
    parser.add_argument('--project',type=Path); parser.add_argument('--video',type=Path); parser.add_argument('--library',type=Path); parser.add_argument('--input',type=Path)
    parser.add_argument('--media-format', choices=VIDEO_EXPORT_FORMATS + AUDIO_EXPORT_FORMATS)
    parser.add_argument('--content',choices=['transcript','summary','descriptions','combined'],default='descriptions'); parser.add_argument('--url'); parser.add_argument('--name'); parser.add_argument('--timestamp',type=float,default=0); parser.add_argument('--duration',type=float); parser.add_argument('--segment'); parser.add_argument('--segments', action='append'); parser.add_argument('--format',choices=['srt','vtt','txt','json','md'],default='srt'); parser.add_argument('--changed',action='store_true'); parser.add_argument('--start-stage',default='transcribe')
    parser.add_argument('--youtube-metadata', type=Path)
    parser.add_argument('--open-private-youtube', action='store_true')
    parser.add_argument('--caption-provenance', type=Path)
    parser.add_argument('--output', type=Path); parser.add_argument('--text')
    parser.add_argument('--regenerate-all', action='store_true', help='Regenerate every narration segment using the selected voice after explicit confirmation.')
    parser.add_argument('--component', action='append', choices=['transcript','summary','descriptions','narration','thumbnails','exports','history'], default=[])
    parser.add_argument('--allow-incomplete-narration',action='store_true',help='Export video or narration audio omitting missing/outdated narration after explicit confirmation.')
    parser.add_argument('--replace-existing',action='store_true',help='Replace the existing export for the same configuration after explicit confirmation.')
    parser.add_argument('--captions', choices=['none','closed','open','dual-closed'], default='none', help='Add no transcript, one switchable caption track, two switchable transcript tracks, or permanently rendered captions to an Audio Description video.')
    parser.add_argument('--web-audio', choices=['original','closed-description','open-description'], default='closed-description', help='Choose the audio presentation for a Web Playback HLS package.')
    parser.add_argument('--elevenlabs-action', choices=['check','models','voices','add','demo','forget']); parser.add_argument('--elevenlabs-request', default='{}')
    parser.add_argument('--sarvam-model'); parser.add_argument('--sarvam-voice'); parser.add_argument('--sarvam-language')
    parser.add_argument('--language')
    parser.add_argument('--result-id')
    parser.add_argument('--ai-task', choices=('text', 'narration'))
    parser.add_argument('--ai-provider', choices=[*language_results.AI_PROVIDER_LABELS, 'none', 'unknown'])
    parser.add_argument('--section', choices=['transcript', 'summary', 'descriptions', 'adAudio'])
    parser.add_argument('--follow-project', action='store_true')
    parser.add_argument('--source-transcript-id')
    parser.add_argument('--source-summary-id')
    for kind in ('transcript', 'summary', 'descriptions', 'ad-audio'):
        parser.add_argument('--selected-' + kind + '-id')
    parser.add_argument('--disposition', choices=['keep', 'replace', 'discard'], default='keep')
    import_assets.add_arguments(parser)
    audio_sources.add_arguments(parser)
    parser.add_argument('--cloud-owner')
    parser.add_argument('--source-project')
    parser.add_argument('--new-name')
    parser.add_argument('--source-bucket')
    parser.add_argument('--source-generation')
    args=parser.parse_args()
    if args.command == 'vertex-connect':
        vertex_ai.sign_in()
        emit('Google account connected', vertexConnected=True)
        return
    if args.command == 'vertex-adopt-google-signin':
        vertex_ai.save_google_sign_in(sys.stdin.read(8193))
        emit('Google account connected', vertexConnected=True)
        return
    if args.command == 'vertex-disconnect':
        vertex_ai.disconnect()
        emit('Google account disconnected', vertexConnected=False)
        return
    if args.command == 'vertex-check':
        emit('Vertex AI connection verified', vertexModels=vertex_ai.catalog(config()))
        return
    if args.language and not (args.command == 'select-overview-language' and args.language == 'project'):
        os.environ['VIDISTUDIO_OUTPUT_LANGUAGE'] = language_results.language(args.language)
    if args.command == 'expire-youtube-cache':
        if not args.library: raise ValueError('Choose a project library.')
        for project_file in args.library.glob('*/project.json'):
            try:
                with project_lock(project_file.parent):
                    project = json.loads(project_file.read_text(encoding='utf-8'))
                    changed, removed = youtube_metadata.expire(project_file.parent, project)
                    if changed:
                        save(project_file.parent, project)
                        for path in removed: path.unlink(missing_ok=True)
            except (OSError, ValueError, RuntimeError):
                # Locked, damaged or disconnected projects are retried next launch.
                continue
        return
    if args.command == 'read-youtube-metadata':
        if not args.url or not args.output:
            raise ValueError('Choose a YouTube URL and metadata output.')
        youtube_audio.read_metadata(args.url, args.output); return
    if args.command == 'inspect-import' and not args.project:
        import_assets.execute(args, None, None, SimpleNamespace(**globals())); return
    if args.command == 'download-youtube-audio':
        if not args.url or not args.output:
            raise ValueError('Choose a YouTube URL and temporary audio folder.')
        youtube_audio.download(args.url, args.output, emit, ffmpeg_path=tool('ffmpeg')); return
    if args.command == 'elevenlabs-settings':
        elevenlabs_tts.execute(args.elevenlabs_action, json.loads(args.elevenlabs_request), emit); return
    if args.command == 'preview-sarvam-sample':
        sarvam_tts.preview_sample(args.sarvam_model, args.sarvam_voice, args.sarvam_language, run, tool('ffmpeg'), emit); return
    if args.command == 'list-voices':
        gemini_voices.list_catalog(config(), args.voice_search, emit); return
    if args.command == 'check-sarvam-key':
        sarvam_tts.check_key(emit); return
    if args.command == 'list-sarvam-models':
        sarvam_tts.refresh_models(emit); return
    if args.command == 'normalize-speech':
        if not args.input or not args.output: raise ValueError('Choose speech input and output files.')
        if config().get('ttsMode') not in ('system', 'windows-core', 'sapi5', 'piper'): raise ValueError('Summary speech must use a local engine.')
        finish_system_speech(args.input, args.output, config()); return
    if args.command == 'preview-tts':
        preview_tts(args.output, args.text); return
    if args.command == 'synthesize-speech':
        synthesize_speech(args.output, args.text); return
    if args.command == 'check-api-key':
        check_api_key(); return
    if args.command == 'list-models':
        list_models(); return
    core=SimpleNamespace(**globals())
    if args.command in ('import-youtube','validate-config'):
        parity.execute(args,None,None,core);return
    if args.command=='doctor':
        import ssl, certifi
        tls = ssl.create_default_context(cafile=certifi.where())
        from sarvamai import SarvamAI
        emit('VidiStudio is ready',sarvamReady=bool(SarvamAI and sarvam_tts.bundled_models()),python=platform.python_version(),ffmpeg=tool('ffmpeg'),ffprobe=tool('ffprobe'),sslReady=tls.verify_mode == ssl.CERT_REQUIRED and tls.check_hostname); return
    if args.command == 'cloud-projects':
        emit('Cloud projects loaded', cloudProjects=cloud_video.accessible_projects(config()))
        return
    if args.command == 'cloud-object-permissions':
        if not args.source_bucket or not args.name:
            raise ValueError('Choose a bucket video first.')
        emit('Cloud permissions checked', cloudPermissions=cloud_video.object_permissions(
            config(), args.source_bucket, args.name, source_project=args.source_project))
        return
    if args.command == 'cloud-delete-project-video':
        delete_cloud_project_video(args)
        return
    if args.command in ('cloud-object-rename', 'cloud-object-delete'):
        cloud_video.manage_bucket_video(config(), args, emit)
        return
    if args.command == 'cloud-browse':
        cfg = config()
        if args.source_bucket:
            emit('Bucket files loaded', cloudFiles=cloud_video.bucket_files(cfg, args.source_bucket, args.source_project))
        else:
            emit('Project buckets loaded', cloudBuckets=cloud_video.project_buckets(cfg, args.source_project))
        return
    if args.command == 'cloud-preview':
        if not args.source_bucket or not args.name or not args.source_generation:
            raise ValueError('Choose a bucket video first.')
        image = cloud_video.preview(config(), args.source_bucket, args.name, args.source_generation,
                                    vertex_ai.MAX_CLOUD_VIDEO_SIZE_BYTES, SimpleNamespace(**globals()), args.source_project)
        emit('Thumbnail loaded' if image else 'Thumbnail unavailable',
             cloudPreview=dict(bucket=args.source_bucket, name=args.name, generation=args.source_generation, thumbnail=image))
        return
    if args.command == 'cloud-list':
        emit('Bucket videos loaded', cloudObjects=cloud_video.video_names(config()))
        return
    if args.command == 'cloud-import':
        if not args.name or not args.library: raise ValueError('Choose a bucket video and project library.')
        with tempfile.TemporaryDirectory(prefix='vidistudio-cloud-import-') as tmp:
            cfg = config()
            source_bucket = args.source_bucket or cfg.get('vertexBucket')
            if not source_bucket:
                raise ValueError('Choose a source bucket before importing a Cloud Storage video.')
            source_cfg = dict(cfg, vertexBucket=source_bucket)
            args.video, reference = cloud_video.download(source_cfg, args.name, Path(tmp), None if args.smaller_ai_copy else vertex_ai.MAX_CLOUD_VIDEO_SIZE_BYTES, emit,
                                                         generation=args.source_generation, source_project=args.source_project)
            import_local_video(args, reference)
        return
    if args.command in ('cloud-create','import-video'):
        import_local_video(args)
        return
    if not args.project: raise ValueError('--project is required.')
    root=args.project.resolve()
    if args.command in ('copy-results', 'translate-results'):
        language_results.validate_copy_languages(json.loads(args.input.read_text(encoding='utf-8')), translating=args.command == 'translate-results')
    with project_lock(root):
        p=migrate_project_schema(root,json.loads((root/'project.json').read_text()))
        if args.command in youtube_metadata.ANALYSIS_COMMANDS and youtube_metadata.is_private(p):
            raise ValueError(youtube_metadata.PRIVATE_ANALYSIS_MESSAGE)
        if args.command in ('inspect-import', 'inspect-original-audio'):
            # Import preflight must not update timestamps or save a migrated manifest.
            dispatch_project(args, root, p)
            return
        if args.command in ('regenerate-ai-copy', 'set-copy-playback'):
            previous = p.get('analysisCopy')
            if p.get('sourceType') == 'youtube' or (not previous and p.get('cloudVideo')):
                raise ValueError('Open a local project with an original video available.')
            if args.command == 'set-copy-playback':
                if not previous or not args.playback_copy or (args.playback_copy == 'ai' and not analysis_source(root, p).is_file()):
                    raise ValueError('The selected playback file is unavailable.')
                p['useAnalysisCopy'] = args.playback_copy == 'ai'
                save(root, p)
            else:
                regenerate_analysis_copy(root, p)
            emit('AI copy ready' if args.command == 'regenerate-ai-copy' else 'Playback source changed', project=str(root), progress=1)
            return
        if args.command in youtube_playback.COMMANDS:
            youtube_playback.execute(args, root, p, core)
            emit('Playback video updated', project=str(root), progress=1)
            return
        try:
            language_results.run(args, root, p, core, dispatch_project)
        except import_assets.ImportIssue:
            # Waiting for a choice is not a project change or a failed result.
            raise
        except BaseException as exc:
            p['status'] = 'Needs attention'; p['error'] = safe_error(exc); save(root, p)
            raise
    emit('Complete',project=str(root),progress=1)

if __name__=='__main__':
    signal.signal(signal.SIGTERM, cancel_processing)
    signal.signal(signal.SIGINT, cancel_processing)
    try: main()
    except Exception as exc:
        emit(safe_error(exc), error=True, **(audio_sources.error_metadata(exc) | network_activity.error_metadata(exc) | import_assets.error_metadata(exc, safe_error) | vertex_ai.error_metadata(exc)))
        sys.exit(1)
