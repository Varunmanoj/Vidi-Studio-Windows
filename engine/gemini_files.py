"""Project file operations for the personal Gemini Developer API key."""
from datetime import datetime, timezone
import re
import time

import httpx

from gemini_adapter import MAX_FILE_SIZE_BYTES

PROJECT_BYTES = 20 * 1024**3
RETENTION_HOURS = 48
URL = 'https://generativelanguage.googleapis.com/v1beta/files'


class FilesError(ValueError):
    pass


def require_key(key):
    if not key:
        raise FilesError('Add and verify a personal Gemini API key in Settings.')


def inventory(key, client):
    require_key(key)
    params = {'pageSize': 100}
    seen = set()
    files = {}
    deadline = time.monotonic() + 45
    while True:
        if time.monotonic() >= deadline:
            raise FilesError('The Gemini Files list took too long. Try again.')
        response = client.get(URL, params=params, headers={'x-goog-api-key': key})
        if response.status_code in (400, 401, 403):
            raise FilesError('Gemini Files access failed. Check your personal API key and its project permissions.')
        if response.status_code == 429:
            raise FilesError('Gemini is limiting Files requests. Try again later.')
        if not response.is_success:
            raise FilesError('Gemini Files is unavailable. Try again.')
        page = response.json()
        for file in page.get('files', []):
            file_id = file.get('name')
            if not isinstance(file_id, str) or not file_id.startswith('files/'):
                continue
            size = file.get('sizeBytes')
            try:
                size = int(size) if size is not None else None
                if size is not None and not 0 <= size < 2**63:
                    size = None
            except (TypeError, ValueError):
                size = None
            files[file_id] = {
                'id': file_id, 'title': file.get('displayName') or file_id,
                'mime': file.get('mimeType') or '', 'state': file.get('state') or '',
                'source': file.get('source') or '', 'sizeBytes': size,
                'createdAt': file.get('createTime'), 'expiresAt': file.get('expirationTime'),
            }
        token = page.get('nextPageToken')
        if not token:
            break
        if token in seen:
            raise FilesError('Gemini returned an incomplete Files list. Try again.')
        seen.add(token)
        params['pageToken'] = token

    uploads = [file for file in files.values() if file['source'] not in ('GENERATED','REGISTERED')]
    used = sum(file['sizeBytes'] or 0 for file in uploads)
    expiries = []
    for file in uploads:
        if not file['expiresAt']:
            continue
        try:
            expires = datetime.fromisoformat(file['expiresAt'])
        except ValueError:
            continue
        if expires.tzinfo:
            expiries.append(expires)
    complete = all(file['sizeBytes'] is not None for file in uploads)
    return {
        'files': list(files.values()), 'perFileBytes': MAX_FILE_SIZE_BYTES, 'projectBytes': PROJECT_BYTES,
        'usedBytes': used if complete else None, 'availableBytes': max(0, PROJECT_BYTES - used) if complete else None,
        'retentionHours': RETENTION_HOURS, 'nextExpiry': min(expiries).isoformat() if expiries else None,
        'checkedAt': datetime.now(timezone.utc).isoformat(),
    }


def delete(key, file_id, client):
    require_key(key)
    if not isinstance(file_id, str) or not re.fullmatch(r'files/[a-z0-9](?:[a-z0-9-]{0,38}[a-z0-9])?', file_id):
        raise FilesError('Select a valid Gemini file.')
    response = client.delete(URL + '/' + file_id.removeprefix('files/'),
                             headers={'x-goog-api-key': key})
    if response.status_code == 429:
        raise FilesError('Gemini is limiting Files requests. Try again later.')
    if response.status_code in (401, 403, 404):
        raise FilesError('Gemini could not delete this file. Refresh the list and check your project permissions.')
    if not response.is_success:
        raise FilesError('Gemini could not delete this file. Try again.')


def dispatch(key, emit, *, deleting=False, file_id=None):
    try:
        with httpx.Client(timeout=15, follow_redirects=False) as client:
            if deleting:
                delete(key, file_id, client)
            else:
                result = inventory(key, client)
    except httpx.RequestError:
        emit('Could not connect to Gemini Files. Check your connection and try again.', geminiFilesError=True)
    except FilesError as error:
        emit(str(error), geminiFilesError=True)
    except (AttributeError, TypeError, ValueError):
        emit('Gemini returned an unreadable Files response. Try again.', geminiFilesError=True)
    else:
        if deleting:
            emit('Gemini file deleted', geminiFileDeleted=True)
        else:
            emit('Gemini Files loaded', geminiFiles=result)
