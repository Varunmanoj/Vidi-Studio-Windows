"""Vidi account session and explicitly approved managed narration."""
import base64
import hashlib
import hmac
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
import math
from types import SimpleNamespace
import os
from pathlib import Path
import re
import secrets
import tempfile
import time
from urllib.parse import parse_qs, urlencode, urljoin, urlparse, urlsplit
import wave
import webbrowser

import httpx
from vertex_ai import vault

SITE = 'https://vidistudio.varunmanojkumar.in/account/'
API = 'https://asia-south1-vidistudio.cloudfunctions.net/vidiAccount'
WEB_KEY = 'AIzaSyCFD3cFOL00hP4zuxdG3DmdBKm5bEd4J4I'
SERVICE = 'com.vidistudio.account'
SUBJECT = 'vidistudio'
COMMANDS = ('account-sign-in', 'account-sign-out', 'account-dashboard', 'account-watch', 'account-web', 'account-delete')


def post(url, data, token=None):
    headers = {'Authorization': 'Bearer ' + token} if token else {}
    try:
        response = httpx.post(url, json=data, headers=headers, timeout=55 if data.get('action') == 'watchWallet' else 30)
    except httpx.RequestError:
        raise ValueError('Cannot reach Vidi Studio. Check your connection.') from None
    if not response.is_success:
        try:
            message = response.json().get('error')
        except ValueError:
            message = None
        raise ValueError(message if url == API and isinstance(message, str) else 'Vidi Studio account request failed. Sign in again or retry.') from None
    return response.json()


def refresh():
    token = vault().get_password(SERVICE, SUBJECT)
    if not token:
        return None
    data = post('https://securetoken.googleapis.com/v1/token?key=' + WEB_KEY, {'grant_type':'refresh_token','refresh_token':token})
    if data['refresh_token'] != token:
        vault().set_password(SERVICE,SUBJECT,data['refresh_token'])
    return data


def sign_in_page(success, theme):
    title = 'Signed in to VidiStudio' if success else 'Sign-in didn’t finish'
    message = (
        'You can close this tab and continue in the desktop app.' if success
        else 'Open VidiStudio and start sign-in again.'
    )
    theme_attribute = f' data-theme="{theme}"' if theme in ('light', 'dark') else ''
    icon = urljoin(SITE, '/images/mac-app-icon.png')
    return f'''<!doctype html>
<html lang="en"{theme_attribute}>
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>{title} · VidiStudio</title>
<link rel="icon" href="{icon}">
<style>
:root {{ color-scheme: light dark; }}
:root[data-theme="light"] {{ color-scheme: light; }}
:root[data-theme="dark"] {{ color-scheme: dark; }}
* {{ box-sizing: border-box; }}
body {{
    margin: 0; min-height: 100vh; display: grid; place-items: center;
    padding: clamp(1rem, 5vw, 3rem);
    font: 1rem/1.55 system-ui, sans-serif;
    color: light-dark(#182035, #f1f3ff);
    background: radial-gradient(ellipse at top, light-dark(#e8e3ff, #211750), transparent 65%),
                light-dark(#f7f7ff, #050817);
}}
main {{
    width: min(100%, 32rem); padding: clamp(1.5rem, 6vw, 3.25rem); text-align: center;
    border-radius: 1.5rem; border: 1px solid light-dark(#d7d9ed, #38445d);
    background: light-dark(#fff, #11182b); box-shadow: 0 1rem 3.5rem #09062026;
}}
img {{ display: block; margin: 0 auto .75rem; border-radius: 1rem; }}
.brand {{ font-weight: 750; color: light-dark(#5040b4, #b9b0ff); }}
h1 {{ margin: 1rem 0 .5rem; font-size: clamp(1.75rem, 6vw, 2.5rem); line-height: 1.12; letter-spacing: -.035em; }}
p {{ margin: 0; }}
h1 + p {{ color: light-dark(#495467, #b9c2d5); }}
</style>
</head>
<body>
<main>
    <img src="{icon}" width="64" height="64" alt="">
    <p class="brand">VidiStudio</p>
    <h1>{title}</h1>
    <p>{message}</p>
</main>
</body>
</html>'''.encode('utf-8')


def sign_in():
    state, verifier = secrets.token_urlsafe(32), secrets.token_urlsafe(32)
    challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).decode().rstrip('=')
    completed = False
    failure = None
    site = urlparse(SITE)
    site_origin = f'{site.scheme}://{site.netloc}'

    class Callback(BaseHTTPRequestHandler):
        def log_message(self, *_):
            pass

        def do_GET(self):
            nonlocal completed, failure
            url = urlparse(self.path)
            params = parse_qs(url.query)
            code = params.get('code', [''])[0]
            valid = (
                url.path == '/vidi-return'
                and len(code) == 43
                and hmac.compare_digest(params.get('state', [''])[0].encode(), state.encode())
            )
            status = 400
            if valid:
                try:
                    result = post(API, dict(action='exchange', code=code, state=state, verifier=verifier))
                    session = post(
                        'https://identitytoolkit.googleapis.com/v1/accounts:signInWithCustomToken?key=' + WEB_KEY,
                        {'token': result['customToken'], 'returnSecureToken': True},
                    )
                    vault().set_password(SERVICE, SUBJECT, session['refreshToken'])
                    completed = True
                    status = 200
                except Exception as error:
                    failure = error
                    status = 502

            body = sign_in_page(completed, params.get('theme', [''])[0])
            try:
                self.send_response(status)
                self.send_header('Content-Type', 'text/html; charset=utf-8')
                self.send_header('Content-Length', str(len(body)))
                self.send_header('Cache-Control', 'no-store')
                self.send_header('Referrer-Policy', 'no-referrer')
                self.send_header('X-Content-Type-Options', 'nosniff')
                self.send_header(
                    'Content-Security-Policy',
                    f"default-src 'none'; img-src {site_origin}; style-src 'unsafe-inline'; "
                    "base-uri 'none'; frame-ancestors 'none'",
                )
                self.end_headers()
                self.wfile.write(body)
            except OSError:
                # A closed browser tab must not undo a completed sign-in.
                pass

    with HTTPServer(('127.0.0.1', 0), Callback) as server:
        server.timeout = 1
        webbrowser.open(SITE + '?' + urlencode(dict(port=server.server_port, state=state, challenge=challenge)))
        deadline = time.monotonic() + 240
        while not completed and failure is None and time.monotonic() < deadline:
            server.handle_request()
    if failure is not None:
        raise failure
    if not completed:
        raise ValueError('Desktop sign-in expired.')


def dispatch(command,emit,revision=None):
    if command == 'account-sign-out':
        store=vault()
        if store.get_password(SERVICE,SUBJECT): store.delete_password(SERVICE,SUBJECT)
        emit('Signed out',billing={'signedIn':False})
        return
    if command in ('account-web','account-delete'):
        webbrowser.open(SITE + ('#delete-account' if command == 'account-delete' else ''))
        emit('Dashboard opened')
        return
    if command == 'account-sign-in': sign_in()
    session = refresh()
    if not session:
        emit('Signed out',billing={'signedIn':False})
        return
    if command == 'account-watch':
        update = post(API, {'action':'watchWallet','revision':revision}, session['id_token'])
        if not update['changed']:
            emit('Wallet current', billingCurrent=True)
            return
    data = post(API,{'action':'dashboard','includeContact':True},session['id_token'])
    emit('Account refreshed',billing={**data,'signedIn':True})


def pending_request(uid, operation, payload):
    identity = json.dumps([uid, operation, payload], sort_keys=True)
    name = hashlib.sha256(identity.encode()).hexdigest()
    base = Path(os.environ['LOCALAPPDATA']) if os.name == 'nt' else Path.home()/'Library/Application Support'
    folder = base/'VidiStudio'/'pending-billing'
    folder.mkdir(mode=0o700, parents=True, exist_ok=True)
    pending = folder/name
    if not pending.exists():
        with tempfile.NamedTemporaryFile(dir=folder, mode='w', delete=False) as stream:
            stream.write(secrets.token_urlsafe(24))
            candidate = Path(stream.name)
        try:
            os.link(candidate, pending)
        except FileExistsError:
            pass
        finally:
            candidate.unlink(missing_ok=True)
    return pending


def approved_result(operation, payload, emit, media=None):
    session = refresh()
    if not session: raise ValueError('Sign in to Vidi Studio to request a quote.')
    token = session['id_token']
    pending = pending_request(session['user_id'], operation, payload)
    quote = post(API, dict(payload, action='quote', requestId=pending.read_text().strip()), token)
    if quote['status'] == 'quoted':
        emit('Review the managed quote in your browser.', billingEstimate=quote['maxCharge'])
        webbrowser.open(SITE+'?'+urlencode({'job':quote['id']}))
    deadline = time.monotonic()+950
    while quote['status'] in ('quoted','awaiting-upload','reserved','processing') and time.monotonic()<deadline:
        if quote['status'] == 'awaiting-upload':
            if not media: raise ValueError('The approved media is unavailable.')
            post(API,{'action':'upload','id':quote['id'],'data':base64.b64encode(media).decode()},token)
        time.sleep(2)
        quote = post(API,{'action':'job','id':quote['id']},token)
    if quote['status'] in ('expired','failed'):
        pending.unlink(missing_ok=True)
        raise ValueError('The operation was not charged. Request a new quote.')
    if quote['status'] != 'complete': raise ValueError('Operation pending. Retry to retrieve the same job.')
    content = bytearray()
    while True:
        part = post(API,{'action':'audio','id':quote['id'],'offset':len(content)},token)
        data = base64.b64decode(part['audio'],validate=True)
        if not data or part['offset'] != len(content) or len(content)+len(data) != part['next']:
            raise ValueError('Incomplete result. Retry to retrieve the same job.')
        content.extend(data)
        if len(content) == part['size']: break
    return content, pending, quote['charged']


def managed_audio(output,text,params,emit,run,ffmpeg,provider='sarvam'):
    operation = [str(Path(output).resolve().parent),params.get('segmentId')]
    payload = {'provider':provider,'model':params['model'],'text':text,'options':params}
    content, pending, charge = approved_result(operation,payload,emit)
    with tempfile.TemporaryDirectory(prefix='vidi-managed-') as tmp:
        source = Path(tmp)/'narration'
        source.write_bytes(content)
        run([ffmpeg,'-y','-v','error','-i',source,output])
    emit('Managed narration delivered', billingCharge=charge, billingCategory='Narration')
    pending.unlink(missing_ok=True)


def selected_narration():
    """The desktop supplies the eligible, resolved model and voice for this run."""
    raw = os.environ.get('VIDISTUDIO_MANAGED_NARRATION')
    return json.loads(raw) if raw else None


class ManagedAnalysis:
    def __init__(self, provider, model, stage, project, emit):
        self.provider = provider
        self.model = model
        self.stage = stage
        self.project = project
        self.emit = emit
        self.interactions = self

    def close(self):
        pass

    def transcribe_audio(self, model, path, offset):
        import gemini_adapter
        with wave.open(str(path), 'rb') as audio:
            seconds = math.ceil(audio.getnframes() / audio.getframerate())
        if path.stat().st_size > 8 * 1024 * 1024:
            raise ValueError('Use a smaller spoken-audio excerpt for the managed pilot.')
        data = path.read_bytes()
        payload = {'provider': self.provider, 'model': model, 'stage': 'transcript',
                   'prompt': 'Return a timed, verbatim speech transcript.', 'system': '',
                   'size': len(data), 'sha256': hashlib.sha256(data).hexdigest(), 'seconds': seconds}
        result, pending, charge = approved_result([self.project.get('id'), offset], payload, self.emit, data)
        annotation = {'steps': [{'content': [json.loads(result)]}]}
        words = gemini_adapter.speech_segments(annotation, offset)
        pending.unlink(missing_ok=True)
        self.emit('Managed speech transcription delivered', billingCharge=charge, billingCategory='Analysis')
        return words

    def create(self, *, model, input, system_instruction='', **options):
        parts = [{'type':'text','text':input}] if isinstance(input,str) else input
        data = b''
        video_id = None
        for part in parts:
            if part['type'] == 'image':
                data = base64.b64decode(part['data'],validate=True)
            if part['type'] in ('video','audio'):
                uri = part.get('uri','')
                if not uri.startswith('vidi-local:'):
                    link = urlsplit(uri)
                    video_id = parse_qs(link.query).get('v', [''])[0]
                    if (self.project.get('sourceType') != 'youtube' or part['type'] != 'video'
                            or link.scheme != 'https' or link.hostname not in ('www.youtube.com', 'youtube.com')
                            or link.path != '/watch' or not re.fullmatch(r'[A-Za-z0-9_-]{11}', video_id)):
                        raise ValueError('Vidi Account can analyze public YouTube links and supported local media.')
                    continue
                source = Path(uri.removeprefix('vidi-local:'))
                if source.stat().st_size > 8*1024*1024:
                    raise ValueError('Use a smaller analysis copy (up to 8 MiB) for the managed pilot.')
                data = source.read_bytes()
        prompt = '\n'.join(part['text'] for part in parts if part['type']=='text')
        payload = {'provider':self.provider,'model':model,'stage':self.stage,'prompt':prompt,'system':system_instruction or '',
                   'size':len(data),'seconds':max(1,math.ceil(self.project.get('duration') or 1)) if self.stage not in ('screen_text','text_rewrite') else 1,
                   'sha256':hashlib.sha256(data).hexdigest()}
        if video_id:
            if not self.project.get('duration'):
                raise ValueError('Open the YouTube preview to determine the video duration before analysis.')
            payload['videoId'] = video_id
            if self.stage == 'screen_text':
                limits = next(part.get('processing', {}) for part in parts if part['type'] == 'video')
                if not isinstance(limits, dict) or 'start_offset' not in limits:
                    raise ValueError('Choose a timestamp to read YouTube frame text.')
                payload['clipStartMs'] = round(float(limits['start_offset'].removesuffix('s'))*1000)
                payload['seconds'] = math.ceil(float(limits['end_offset'].removesuffix('s'))-payload['clipStartMs']/1000)
                payload['prompt'] += ('\nThe attached excerpt is at most three seconds long. '
                                      'Read text on screen near the center of this excerpt.')
        result,pending,charge = approved_result(self.project.get('id'),payload,self.emit,data)
        text = result.decode()
        self.emit('Managed analysis delivered', billingCharge=charge, billingCategory='Analysis')
        pending.unlink(missing_ok=True)
        return SimpleNamespace(output_text=text)
