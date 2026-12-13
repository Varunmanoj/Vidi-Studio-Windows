"""Shared Gemini contracts; no credentials, defaults or storage ownership here."""
import math, time
from pathlib import Path

MAX_FILE_SIZE_BYTES = 2_000_000_000
FILE_SIZE_ERROR = ('VidiStudio supports files up to 2 GB for Gemini processing. '
                   'Choose a smaller video or create a YouTube project instead.')

def value(obj,key,default=None):
    return obj.get(key,default) if isinstance(obj,dict) else getattr(obj,key,default)

def note_model(result):
    import language_results
    language_results.note_returned_model(value(result, 'model_version') or value(result, 'model'))


def output_text(result):
    note_model(result)
    direct=value(result,'output_text')
    # The SDK helper already isolates the final output, including an empty result.
    if isinstance(direct,str): return direct
    texts=[]
    collecting=False
    for step in reversed(value(result,'steps',[]) or []):
        kind=value(step,'type')
        if kind=='user_input': break
        if kind=='thought': continue
        if kind!='model_output':
            if collecting: break
            continue
        stop=False
        for content in reversed(value(step,'content',[]) or []):
            if value(content,'type')=='text':
                collecting=True
                text=value(content,'text','')
                texts.append(text if isinstance(text,str) else '')
            elif collecting:
                stop=True
                break
        if stop: break
    return ''.join(reversed(texts))

def ready_file(client,path,emit=lambda *_:None):
    if Path(path).stat().st_size > MAX_FILE_SIZE_BYTES:
        raise ValueError(FILE_SIZE_ERROR)
    f=client.files.upload(file=str(path)); deadline=time.monotonic()+900
    try:
        while str(value(value(f,'state'),'name',value(f,'state'))).upper()=='PROCESSING':
            if time.monotonic()>deadline: raise TimeoutError('Gemini file preparation timed out.')
            emit('Preparing the video for analysis'); time.sleep(2); f=client.files.get(name=f.name)
        if str(value(value(f,'state'),'name',value(f,'state'))).upper()!='ACTIVE': raise ValueError('Gemini rejected this media file.')
        return f
    except BaseException:
        try: client.files.delete(name=f.name)
        except Exception: pass
        raise

def seconds(raw):
    if isinstance(raw,str): raw=raw.removesuffix('s')
    number=float(raw)
    if not math.isfinite(number): raise ValueError('Non-finite transcript timestamp.')
    return number

def speech_segments(result, offset=0):
    note_model(result)
    words=[]
    for step in value(result,'steps',[]) or []:
        for content in value(step,'content',[]) or []:
            for word in value(content,'annotations',[]) or []:
                if value(word,'type')=='word_info':
                    a=seconds(value(word,'start_offset')); b=seconds(value(word,'end_offset'))
                    if a<0 or b<a: raise ValueError('Invalid word annotation timing.')
                    words.append(dict(start=a+offset,end=b+offset,text=value(word,'text',''),speaker=value(word,'speaker','')))
    words.sort(key=lambda w:w['start'])
    if not words:
        raise ValueError('Transcription returned no word timestamps. No existing transcript was replaced. Check model/API availability or choose a video model for transcription.')
    segments=[]
    for word in words:
        if segments and word['speaker']==segments[-1].get('speaker') and word['start']-segments[-1]['end']<.7 and word['end']-segments[-1]['start']<=7:
            segments[-1]['text']+=' '+word['text'];segments[-1]['end']=word['end']
        else: segments.append(word.copy())
    return segments

def transcribe_audio(client,model,path,offset=0,emit=lambda *_:None):
    f=ready_file(client,path,emit)
    try:
        result=client.interactions.create(model=model,input=[{'type':'audio','uri':f.uri,'mime_type':f.mime_type}],generation_config={'transcription_config':{'language_codes':[],'mode':{'type':'verbatim','timestamp_granularities':['word'],'diarization_mode':'speaker'}}})
        return speech_segments(result,offset)
    finally:
        try: client.files.delete(name=f.name)
        except Exception: emit('Finishing narration preparation')

def audio_interaction(client, model, uri, mime, prompt, system=''):
    args = dict(model=model, input=[dict(type='audio', uri=uri, mime_type=mime), dict(type='text', text=prompt)])
    if system:
        args['system_instruction'] = system
    text = output_text(client.interactions.create(**args))
    if not text:
        raise ValueError('Gemini returned no text; existing results were preserved.')
    return text


def video_processing(processing):
    """Translate the legacy UI value before constructing a Gemini request."""
    if processing == 'standard':
        return 'static'
    if processing is None or processing in ('', 'static', 'agentic'):
        return processing
    if isinstance(processing, dict) and processing.get('type') in ('static', 'agentic'):
        return processing
    raise ValueError('Choose a supported video processing mode: static or agentic.')


def video_interaction(client,model,uri,mime,prompt,system='',schema=None,processing='agentic'):
    processing = video_processing(processing)
    media={'type':'video','uri':uri}
    if mime: media['mime_type']=mime
    if processing: media['processing']=processing
    args=dict(model=model,input=[media,{'type':'text','text':prompt}],
              generation_config={'thinking_summaries':'none'})
    if system: args['system_instruction']=system
    if schema: args['response_format']={'type':'text','mime_type':'application/json','schema':schema}
    result=client.interactions.create(**args)
    text=output_text(result)
    if not text: raise ValueError('Gemini returned no text; existing results were preserved.')
    return text
