"""Portable, content-free provenance. A version owns its operations, rows own references.

A channel points at the operation which last changed it. History is intentionally
independent of current settings and surviving source versions. Never copy model
output, media, file paths, credentials or prompt text into operation records.
"""
import copy
import time
import uuid

PRIMARY = {'transcript': 'transcript', 'descriptions': 'cues'}
CHANNELS = ('text', 'timing', 'narration')
PARTIAL = {'reanalyze-segment', 'reanalyze-transcript-segment', 'rewrite-cue',
           'synthesize-tts', 'import-segment-narration', 'translate-results',
           'save-cues', 'save-segments', 'save-summary', 'delete-segment-audio'}


def evidence(provider, model=None, returned=None, voice=None):
    info = {'provider': provider, 'source': 'recorded'}
    for key, value in (('model', model), ('returnedModel', returned), ('voice', voice)):
        if value:
            info[key] = str(value)
    return info


def _label(info):
    return {k: info[k] for k in ('provider', 'source', 'model', 'returnedModel', 'voice') if info.get(k)}


LEGACY_GEMINI = 'gemini-developer'
NON_AI = {'manual', 'imported', 'imported_modified'}
LEGACY_AUDIO = {'gemini': LEGACY_GEMINI, 'openai': 'openai', 'system': 'system',
                'apple': 'system', 'windows-core': 'windows-core', 'sapi5': 'sapi5',
                'piper': 'piper', 'elevenlabs': 'elevenlabs', 'sarvam': 'sarvam',
                'azure': 'azure', 'imported': 'imported'}


def _old_text(result):
    """Earlier desktop and Store projects had only Gemini for AI analysis.

    Never consult current Settings. Explicit providers (even a historical or
    assigned one), manual content, imports and newly recorded steps win.
    """
    kind = result.get('kind')
    if kind not in (*PRIMARY, 'summary') or result.get('state') != 'saved':
        return False
    if result.get('processingHistoryVersion') or result.get('processingSteps') or result.get('processing'):
        return False
    data = result.get('payload') or {}
    origin = result.get('origin')
    if kind == 'summary':
        source = data.get('summaryOrigin') or origin
        if result.get('sourceAsset') and source not in ('ai', 'ai_modified'):
            return False
        return source not in NON_AI and bool(
            data.get('summary') or data.get('summaryGenerated'))
    rows = data.get(PRIMARY[kind]) or []
    if rows:
        return any((row.get('origin') or origin) not in NON_AI and
                   (row.get('origin') in ('ai', 'ai_modified') or
                    (not result.get('sourceAsset') and not data.get('youtubeCaptionSource')
                     and not data.get('importedADTranscript')))
                   for row in rows if isinstance(row, dict))
    return origin not in NON_AI and bool(data.get(
        'transcriptGenerated' if kind == 'transcript' else 'descriptionsGenerated'))


def _legacy_audio(row, data, saved):
    if not row.get('audio'):
        return {}
    if row.get('audioOrigin') == 'imported':
        return dict(provider='imported', source='legacy')
    parts = str(row.get('audioSettings') or '').split('|')
    engine = row.get('audioEngine') or parts[0] or data.get('narrationEngine')
    provider = LEGACY_AUDIO.get(engine)
    # A version-level Gemini connection can also be a historical Vertex label.
    info = dict(saved or {})
    if provider and provider != LEGACY_GEMINI and provider != info.get('provider'):
        info = {}
    if not info.get('provider'):
        info.update(provider=provider or LEGACY_GEMINI, source='legacy')
    voice = row.get('audioVoice') or (parts[1] if len(parts) > 1 else None) or data.get('narrationVoice')
    if voice:
        info['voice'] = voice
    if len(parts) > 2 and parts[0] in ('gemini', 'openai') and parts[2]:
        info['model'] = parts[2]
    return _label(info)


def restore_legacy(project):
    """Upgrade in memory. Only the engine's normal save path writes a manifest."""
    versions = project.get('languageResults', [])
    for result in versions:
        if result.get('processingSteps') or result.get('processingHistoryVersion') or result.get('state') != 'saved':
            continue
        labels = result.get('aiProcessing') or {}
        for channel in ('text', 'narration'):
            label = labels.get(channel)
            if label is not None:
                if label.get('provider') in (None, '', 'unknown') and label.get('source') != 'assigned':
                    label.update(provider=LEGACY_GEMINI, source='legacy')
                else:
                    label.setdefault('source', 'recorded')
        if not labels.get('text') and _old_text(result):
            labels['text'] = dict(provider=LEGACY_GEMINI, source='legacy')
        if result.get('kind') == 'descriptions' and not labels.get('narration'):
            data = result.get('payload') or {}
            audio = [_legacy_audio(row, data, {}) for row in data.get('cues', []) if row.get('audio')]
            if audio and all(item.get('provider') == LEGACY_GEMINI for item in audio):
                labels['narration'] = audio[0] if all(a == audio[0] for a in audio) else dict(provider=LEGACY_GEMINI, source='legacy')
        if labels:
            result['aiProcessing'] = labels

    # Only snapshot a named source when it still exists and has not changed
    # since the output was made. Never replace stored snapshots or use an
    # arbitrary active language/version as a substitute.
    lookup = {r.get('id'): r for r in versions if r.get('id')}
    cache = {}
    for result in versions:
        for kind, identity in (result.get('sourceResultIDs') or {}).items():
            source = lookup.get(identity)
            if (not source or source.get('kind') != kind or source is result or
                    kind in (result.get('sourceProcessing') or {}) or
                    not result.get('createdAt') or not source.get('updatedAt') or
                    source['updatedAt'] > result['createdAt']):
                continue
            if identity not in cache:
                cache[identity] = input_facts({'languageResults': [source]}, {kind: identity}).get(kind)
            if cache[identity]:
                result.setdefault('sourceProcessing', {})[kind] = copy.deepcopy(cache[identity])


def _legacy_steps(previous):
    """Attach inherited facts to the new version before a partial edit.

    A step marked earlier-version is an inherited result label, never a new
    provider call. An assignment stays at version level. Per-cue voice metadata
    takes priority over the most recent engine used for a whole result.
    """
    if not previous or previous.get('processingSteps'):
        return previous
    result = copy.deepcopy(previous)
    kind = result['kind']
    labels = result.get('aiProcessing') or {}
    data = result['payload']
    rows = data.get(PRIMARY[kind], []) if kind in PRIMARY else [result]
    table = {}
    for row in rows:
        origin = row.get('origin') or result.get('origin')
        fact = labels.get('text') or {}
        if (result.get('sourceAsset') or data.get('youtubeCaptionSource') or data.get('importedADTranscript')) and origin not in ('ai', 'ai_modified', 'manual'):
            origin = 'imported'
        if origin in NON_AI:
            fact = dict(provider='manual' if origin == 'manual' else 'imported', source='legacy')
        actors = {'text': fact}
        if kind in PRIMARY:
            actors['timing'] = fact
        if kind == 'descriptions' and row.get('audio'):
            actors['narration'] = _legacy_audio(row, data, labels.get('narration'))
        refs = {}
        for channel, info in actors.items():
            if info.get('source') == 'assigned' or info.get('provider') in (None, 'unknown', 'mixed'):
                continue
            key = (result['id'], channel, info['provider'], info.get('model'), info.get('returnedModel'), info.get('voice'))
            step_id = str(uuid.uuid5(uuid.NAMESPACE_URL, repr(key)))
            step = table.setdefault(step_id, dict(_label(info), operation='earlier-version',
                createdAt=result.get('createdAt') or 0, channel=channel, segmentIDs=[]))
            if kind in PRIMARY and row.get('id'):
                step['segmentIDs'].append(row['id'])
            refs[channel] = step_id
            refs.setdefault('history', []).append(step_id)
        if refs:
            row['processing'] = refs
    if table:
        result['processingSteps'] = table
    return result


def input_facts(project, sources):
    """Freeze the input version and its current contributors without copying content."""
    facts = {}
    for version in project.get('languageResults', []):
        kind = version.get('kind')
        if kind not in (*PRIMARY, 'summary') or sources.get(kind) != version.get('id'):
            continue
        steps = version.get('processingSteps', {})
        rows = (version['payload'].get(PRIMARY[kind]) or [version]) if kind in PRIMARY else [version]
        contributors = []
        for row in rows:
            for channel in ('text', 'timing'):
                step = steps.get(row.get('processing', {}).get(channel))
                if step and (fact := dict(_label(step), channel=channel)) not in contributors:
                    contributors.append(fact)
        if not any(f['channel'] == 'text' for f in contributors):
            label = version.get('aiProcessing', {}).get('text')
            if label:
                contributors.append(dict(_label(label), channel='text'))
        facts[kind] = dict(version=version.get('version', 1), language=version.get('language', 'auto'),
                           contributors=contributors)
    return facts


def _sync_labels(result):
    """Keep the old version-level display usable without guessing legacy row authors."""
    table = result.get('processingSteps', {})
    key = PRIMARY.get(result['kind'])
    rows = (result['payload'].get(key) or ([result] if result.get('processing') else [])) if key else [result]
    labels = result.get('aiProcessing', {})
    for channel in ('text', 'narration'):
        if channel == 'narration' and result['kind'] != 'descriptions':
            continue
        eligible = [row for row in rows if channel != 'narration' or row.get('audio')]
        facts = [table.get(row.get('processing', {}).get(channel)) for row in eligible]
        known = [_label(info) for info in facts if info]
        if known:
            if len(known) < len(facts) or len({info['provider'] for info in known}) > 1:
                labels[channel] = evidence('mixed')
            elif all(info == known[0] for info in known):
                # Preserve any additional fields from old desktop builds when an
                # unrelated edit leaves the contributor and model untouched.
                prior = (result.get('previousAIProcessing') or {}).get(channel, {})
                if _label(prior) == known[0]:
                    labels[channel] = copy.deepcopy(prior)
                elif _label(labels.get(channel, {})) != known[0]:
                    labels[channel] = known[0]
            else:
                labels[channel] = evidence(known[0]['provider'])
        elif not eligible or labels.get(channel, {}).get('provider') == 'mixed':
            labels.pop(channel, None)
    if labels:
        result['aiProcessing'] = labels
    else:
        result.pop('aiProcessing', None)


def restore(result):
    """Keep saved references, including when an undo predates per-row history."""
    table = result.get('processingSteps')
    if not table:
        return
    key = PRIMARY.get(result['kind'])
    rows = result['payload'].get(key, []) if key else []
    old = [row for row in rows if not row.get('processing')]
    if old and result.get('previousAIProcessing'):
        # Older undo stacks store rows without refs. Resolve them against the
        # original version, never the current edit or today's Settings.
        earlier = dict(result, processingSteps={}, aiProcessing=result['previousAIProcessing'],
                       payload=dict(result['payload'], **{key: old}))
        restored = _legacy_steps(earlier)
        for identity, step in restored.get('processingSteps', {}).items():
            if identity in table:
                ids = table[identity]['segmentIDs']
                ids.extend(x for x in step['segmentIDs'] if x not in ids)
            else:
                table[identity] = step
        for row, saved in zip(old, restored['payload'][key]):
            if saved.get('processing'):
                row['processing'] = saved['processing']
    _sync_labels(result)


def _parents(rows, prior, command):
    """Link new IDs to intersecting inputs, including a retained ID in a merge."""
    if command not in ('reanalyze-segment', 'reanalyze-transcript-segment', 'save-cues', 'save-segments'):
        return {}
    # Interrupted legacy jobs can leave incomplete rows in review drafts.
    if any(not {'start', 'end', 'id'}.issubset(r) for r in (*rows, *prior.values())):
        return {}
    remaining = {r['id'] for r in rows}
    ordered = sorted(prior.values(), key=lambda r: r['start'])
    links = {}
    i = 0
    for row in sorted(rows, key=lambda r: r['start']):
        while i < len(ordered) and ordered[i]['end'] <= row['start']:
            i += 1
        j = i
        while j < len(ordered) and ordered[j]['start'] < row['end']:
            parent = ordered[j]
            if (parent['end'] > row['start'] and row['id'] != parent['id']
                    and (row['id'] not in prior or parent['id'] not in remaining)):
                links.setdefault(row['id'], []).append(parent['id'])
            j += 1
    return links


def apply(result, previous, command, processing=None, token=None, timestamp=None):
    """Derive references after validation, recomputing a draft from its immutable base."""
    kind = result['kind']
    if kind not in (*PRIMARY, 'summary'):
        return
    previous = (previous or {}) if command in PARTIAL else {}
    inherited = previous.get('aiProcessing') if not previous.get('processingSteps') else None
    previous = _legacy_steps(previous)
    result['processingHistoryVersion'] = 1
    for field in ('processingSteps', 'aiProcessing', 'processing', 'previousAIProcessing'):
        result.pop(field, None)
        if previous.get(field):
            result[field] = copy.deepcopy(previous[field])
    table = result.get('processingSteps', {})
    key = PRIMARY.get(kind)
    data = result['payload']
    rows = data.get(key, []) if key else [result]
    before = previous.get('payload', {})
    prior = {r['id']: r for r in before.get(key, [])} if key else {}
    actor = processing or {}
    imported = command.startswith('import-')
    manual = command.startswith('save-')
    text = (evidence('imported') if imported else evidence('manual') if manual else _label(actor))
    timing = actor.get('timing', text)
    links = _parents(rows, prior, command) if key else {}
    # UUIDs based on the in-flight job keep partial narration checkpoints stable.
    namespace = uuid.UUID(token) if token else uuid.uuid4()
    instant = timestamp or time.time()
    updates = {}

    def add(row, refs, role, fact, operation):
        if not fact.get('provider'):
            return
        identity = (operation, role, fact['provider'], fact.get('model'), fact.get('returnedModel'), fact.get('voice'))
        if identity not in updates:
            step_id = str(uuid.uuid5(namespace, repr(identity)))
            updates[identity] = step_id
            table[step_id] = dict(_label(fact), operation=operation, channel=role,
                                  createdAt=instant, segmentIDs=[],
                                  sourceResultIDs=dict(result.get('sourceResultIDs', {})),
                                  sourceProcessing=copy.deepcopy(result.get('sourceProcessing', {})))
        step_id = updates[identity]
        item = table[step_id]
        if key and row is not result:
            item['segmentIDs'].append(row['id'])
            if row['id'] in links:
                item.setdefault('parentIDs', {})[row['id']] = links[row['id']]
        refs[role] = step_id
        refs.setdefault('history', []).append(step_id)

    for row in rows:
        old = prior.get(row['id'], {}) if key else previous
        refs = copy.deepcopy(old.get('processing', {}))
        if key:
            row.pop('processing', None)  # Native edit input cannot assign its own provenance.
            parents = links.get(row['id'], [])
            if parents:
                history = set(refs.get('history', []))
                for parent in parents:
                    history.update(prior[parent].get('processing', {}).get('history', []))
                refs['history'] = sorted(history, key=lambda k: (table.get(k, {}).get('createdAt', 0), k))
            wording = row.get('text') != old.get('text')
            timed = any(old.get(k) != row.get(k) for k in ('start', 'end', 'speaker'))
        else:
            wording = bool(data.get('summary')) and data.get('summary') != before.get('summary')
            timed = False
        if command == 'translate-results':
            wording = True
        if wording and command not in ('synthesize-tts', 'import-segment-narration'):
            recovered = actor.get('recoveredSpeech', {}).get((row.get('start'), row.get('end')))
            if recovered:
                add(row, refs, 'text', recovered, 'recover-speech')
            else:
                add(row, refs, 'text', text, command)
            if actor.get('translation'):
                add(row, refs, 'text', actor['translation'], 'translate-results')
        if timed:
            if imported and actor.get('proposedTiming'):
                proposal = actor['proposedTiming']
                if (row.get('text'), row.get('start'), row.get('end')) in proposal['accepted']:
                    add(row, refs, 'timing', proposal['actor'], 'align-imported-text')
                else:
                    add(row, refs, 'timing', evidence('manual'), 'save-segments')
            elif imported and actor.get('reviewedTiming'):
                add(row, refs, 'timing', evidence('manual'), 'save-segments')
            else:
                add(row, refs, 'timing', timing, 'align-transcript' if actor.get('timing') else command)
        if key and not row.get('audio'):
            refs.pop('narration', None)
        elif key and row.get('audio') != old.get('audio'):
            voice = (evidence('imported') if imported or row.get('audioOrigin') == 'imported'
                     else _label(actor) if actor else evidence(row.get('audioEngine') or 'unknown'))
            if row.get('audioVoice'):
                voice['voice'] = row['audioVoice']
            add(row, refs, 'narration', voice, command)
        if refs:
            row['processing'] = refs
    # A successful silent transcript/empty description pass is a real result.
    # Keep its provider even though no row can hold the references.
    if key and not rows and command in ('transcribe', 'generate-ad-cues') and actor.get('provider'):
        refs = {}
        add(result, refs, 'text', text, command)
        if actor.get('timing'):
            add(result, refs, 'timing', timing, 'align-transcript')
        result['processing'] = refs
    if table:
        result['processingSteps'] = table
    if inherited and (updates or table):
        result['previousAIProcessing'] = copy.deepcopy(inherited)
    if updates or table:
        _sync_labels(result)


def edit(project, active, payload, record, command):
    """Called after a native edit but before the normal project projection is saved."""
    if command not in ('save-cues', 'save-segments', 'save-summary', 'delete-segment-audio'):
        return
    for kind, key in (('summary', 'summary'),) if command == 'save-summary' else PRIMARY.items():
        result = active(project, kind)
        data = payload(project, kind)
        if result and result['payload'].get(key) == data.get(key):
            continue
        if not result and not data.get(key):
            continue
        previous = copy.deepcopy(result)
        if not result:
            result = record(project, kind, project['selectedLanguage'], data)
            project['languageResults'].append(result)
            project['activeResultIDs'].setdefault(project['selectedLanguage'], {})[kind] = result['id']
        result.update(payload=data, updatedAt=time.time())
        apply(result, previous, command)
        project[key] = copy.deepcopy(data.get(key))
