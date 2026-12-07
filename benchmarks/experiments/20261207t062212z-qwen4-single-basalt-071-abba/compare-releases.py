"""Compare two Windows Basalt builds with one pinned Qwen4 pack and fixed requests."""
import argparse
import base64
import hashlib
import json
import os
import re
import struct
import subprocess
import threading
import time
import zlib
from datetime import datetime, timezone
from pathlib import Path
from urllib.error import URLError
from urllib.request import ProxyHandler, Request, build_opener

import psutil

PORT = 18132
BASE = f'http://127.0.0.1:{PORT}'
MODEL = 'qwen4-single-release-comparison'
EXPECTED_SHA = 'bf3508be2b110236fe6142182821ef774a7dce3fa18f0c5dc94cd7c49d2531fb'
CONTEXT = 32768
CLIENT = build_opener(ProxyHandler({}))
START_FLAGS = subprocess.CREATE_NO_WINDOW


def utc():
    return datetime.now(timezone.utc).isoformat()


def save(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')


def sha(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def request(path, payload=None, base=BASE, timeout=100):
    data = None if payload is None else json.dumps(payload).encode('utf-8')
    req = Request(base + path, data=data, headers={'Content-Type': 'application/json'})
    with CLIENT.open(req, timeout=timeout) as response:
        return json.load(response)


def listening():
    return {c.laddr.port: c.pid for c in psutil.net_connections(kind='tcp') if c.status == psutil.CONN_LISTEN}


def ensure_exclusive():
    sockets = listening()
    if PORT in sockets:
        raise RuntimeError(f'Test port {PORT} already listens')
    checks = {}
    for port in (18096, 18097, 18126, 18127, 18128, 18129, 18130, 18131, 18133):
        if port not in sockets:
            continue
        state = request('/health', base=f'http://127.0.0.1:{port}', timeout=5)
        checks[str(port)] = {k: state.get(k) for k in ('model', 'loaded', 'loading', 'max_context', 'images')}
        if state.get('loaded') or state.get('loading'):
            raise RuntimeError(f'Model on {port} is already using GPUs; no change made')
    return checks


def runtime_env(args, engine):
    cards = subprocess.check_output(['nvidia-smi','--query-gpu=name,uuid','--format=csv,noheader'],
                                    text=True, timeout=8, creationflags=START_FLAGS)
    matches = [row.split(',', 1)[1].strip() for row in cards.splitlines() if row.split(',', 1)[0].strip() == 'NVIDIA GeForce RTX 5060 Ti']
    if len(matches) != 1:
        raise RuntimeError('Expected exactly one RTX 5060 Ti')
    directories = [engine.parent, args.cuda_dir, args.runtime_python.parent]
    packages = args.runtime_python.parent.parent / 'Lib/site-packages'
    for dll in ('cudart64_13.dll', 'cublas64_13.dll', 'cublasLt64_13.dll'):
        if not (args.cuda_dir/dll).is_file():
            raise RuntimeError(f'Missing runtime {dll}')
        directories.extend(sorted({x.parent for x in packages.rglob(dll)}))
    env = os.environ.copy()
    env.update(CUDA_DEVICE_ORDER='PCI_BUS_ID', CUDA_VISIBLE_DEVICES=matches[0])
    env['PATH'] = os.pathsep.join([*(str(p) for p in dict.fromkeys(directories)), env.get('PATH','')])
    return env, matches[0]


def sample_memory(pid, gpu, rows, stop):
    while not stop.is_set():
        try:
            text = subprocess.check_output(['nvidia-smi','-i',gpu,'--query-gpu=memory.used,utilization.gpu','--format=csv,noheader,nounits'],
                                           timeout=5, text=True, creationflags=START_FLAGS)
            vram, util = map(int, text.strip().split(','))
            processes = [psutil.Process(pid), *psutil.Process(pid).children(recursive=True)]
            resident = sum(p.memory_info().rss for p in processes)
            ram = psutil.virtual_memory()
            rows.append({'utc':utc(),'vram_mib':vram,'gpu_util_pct':util,'process_tree_rss_mib':round(resident/2**20,2),
                         'system_used_mib':round(ram.used/2**20,2),'system_available_mib':round(ram.available/2**20,2)})
        except (OSError, ValueError, psutil.Error, subprocess.SubprocessError):
            pass
        stop.wait(2)


def await_ready(proc):
    until = time.monotonic() + 100
    while time.monotonic() < until:
        if proc.poll() is not None:
            raise RuntimeError(f'Engine exited {proc.returncode}')
        try:
            health = request('/health', timeout=3)
            if health.get('loaded'):
                if (health.get('model'), health.get('max_context'), health.get('images')) != (MODEL, CONTEXT, True):
                    raise RuntimeError(f'Unexpected health: {health}')
                return health
        except (URLError, TimeoutError, ConnectionError):
            pass
        time.sleep(0.7)
    raise TimeoutError('No loaded test server')


def stop_own(proc):
    if proc.poll() is not None:
        return
    parent = psutil.Process(proc.pid)
    try:
        request('/v1/unload', {}, timeout=30)
    except (OSError, ValueError):
        pass
    processes = [*reversed(parent.children(recursive=True)), parent]
    for process in processes:
        try:
            process.terminate()
        except psutil.NoSuchProcess:
            pass
    _, alive = psutil.wait_procs(processes, timeout=12)
    if alive or PORT in listening():
        raise RuntimeError('Test engine cleanup did not release its port')


def user(content):
    return {'role':'user','content':content}


def chat(messages, tokens=512, **kwargs):
    req = {'model':MODEL,'messages':messages,'temperature':0,'top_p':1,'seed':128,'max_tokens':tokens,
           'relaxed_drafting':False,'stream':False,'chat_template_kwargs':{'enable_thinking':False}, **kwargs}
    tick = time.perf_counter()
    data = request('/v1/chat/completions', req)
    wall = time.perf_counter()-tick
    choice = data['choices'][0]
    return choice['message'], {'wall_s':round(wall,4),'usage':data.get('usage',{}),'timings':data.get('timings',{}),
                               'finish':choice.get('finish_reason'),'logprobs':choice.get('logprobs')}


def solid_red():
    def chunk(tag, content):
        return struct.pack('!I',len(content))+tag+content+struct.pack('!I',zlib.crc32(tag+content))
    size=128
    data=b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',struct.pack('!IIBBBBB',size,size,8,2,0,0,0))
    data+=chunk(b'IDAT',zlib.compress((b'\0'+bytes([255,0,0])*size)*size))+chunk(b'IEND',b'')
    return 'data:image/png;base64,'+base64.b64encode(data).decode('ascii')


SPEED = {
    'prose': 'Write an atmospheric English short story about a mechanic in a remote railway station. Develop the scene and dialogue in at least 600 words.',
    'code': 'Implement a complete bounded LRU cache in Python with type hints, edge case handling, and a thorough suite of pytest tests. Output the implementation and tests. Include enough coverage to exceed 700 English words.',
    'structured': 'Output one valid JSON array of 256 objects. Start now, do not shorten the array. For each integer from 1 to 256 use keys id, label and active. id is the integer, label is the string "item" and active is true. No prose.',
}
TOOL = {'type':'function','function':{'name':'read_fixture','description':'Return a test fixture.',
        'parameters':{'type':'object','properties':{'name':{'type':'string'}},'required':['name'],'additionalProperties':False}}}
NEEDLES = ('MAPLE-514', 'ATLAS-936', 'COBALT-417')
ATTEMPTS = ('0.7.0','0.7.1','0.7.1','0.7.0')


def long_prompt():
    ledger = [f'Record {i}: staff filed a standard archive inventory and checked the shelves.' for i in range(1600)]
    for i, marker, name in zip((22, 748, 1560), NEEDLES, ('north', 'east', 'west')):
        ledger[i] = f'Special archive checkpoint {name}: exact code {marker}.'
    return 'Read this archive audit. Keep the three special checkpoint codes.\n'+'\n'.join(ledger)+'\nReturn only JSON keys north, east, west with their exact codes.'


def parse_json(s):
    try:
        return json.loads(s.strip().removeprefix('```json').removesuffix('```').strip())
    except (ValueError, AttributeError):
        return None


def execute_cases(out):
    def run(name, messages, tokens=512, match=None, **options):
        message, metrics = chat(messages, tokens, **options)
        content = message.get('content') or ''
        logprobs = metrics.pop('logprobs')
        row={'case':name, **metrics, 'output_sha256':hashlib.sha256(content.encode()).hexdigest()}
        if match is not None:
            row['pass']=bool(match(message))
        if logprobs:
            row['top_logprobs']=logprobs.get('content')
        if tokens <= 128 and name != 'tool_call':
            row['answer']=content
        out.append(row)
        print(json.dumps({k:row[k] for k in ('case','wall_s','pass') if k in row}),flush=True)
        return message
    run('warmup', [user('Ответь только словом ГОТОВО.')], 32, lambda m:m.get('content','').strip()=='ГОТОВО')
    for name,prompt in SPEED.items():
        for attempt in range(2):
            run(f'{name}-{attempt+1}', [user(prompt)])
    run('long_recall',[user(long_prompt())],128,lambda m:parse_json(m.get('content'))==dict(zip(('north','east','west'),NEEDLES)))
    statement = 'Sum the following exact integers by account: A 120, B -7, A -25, B 20, A 5. Output one JSON object with keys A and B only.'
    run('structured_quality',[user(statement)],128,lambda m:parse_json(m.get('content'))=={'A':100,'B':13})
    messages = [user('Call read_fixture with name sample and then return its result verbatim.')]
    def valid_call(m):
        calls=m.get('tool_calls') or []
        return len(calls)==1 and calls[0]['function']['name']=='read_fixture' and parse_json(calls[0]['function']['arguments'])=={'name':'sample'}
    tool_message=run('tool_call',messages,128,valid_call,tools=[TOOL],tool_choice={'type':'function','function':{'name':'read_fixture'}})
    if valid_call(tool_message):
        call=tool_message['tool_calls'][0]
        run('tool_result',[*messages,tool_message,{'role':'tool','tool_call_id':call['id'],'content':'COBALT-417'}],128,
            lambda m:m.get('content','').strip()=='COBALT-417',tools=[TOOL],tool_choice='none')
    else:
        out.append({'case':'tool_result','pass':False,'skipped':'Malformed tool call'})
    run('vision',[user([{'type':'text','text':'Which solid color is this picture? Reply only RED or BLUE.'},
                        {'type':'image_url','image_url':{'url':solid_red()}}])],32,lambda m:m.get('content','').strip().upper()=='RED')
    run('logprobs',[user('Continue this text naturally and with no meta-commentary: A small research team traveled to the coast to examine')],64,
        logprobs=True,top_logprobs=5)


def run_probe(out):
    chat([user('Ответь только словом ГОТОВО.')], 32)
    prompt='Continue this text naturally and with no meta-commentary: A small research team traveled to the coast to examine'
    message, metrics=chat([user(prompt)],64,logprobs=True,top_logprobs=5)
    out.append({'case':'logprobs','answer':message.get('content'),**metrics})


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    for key in ('baseline','candidate','weights','runtime-python','cuda-dir','out'):
        parser.add_argument('--'+key,type=Path,required=True)
    parser.add_argument('--probe-without-draft', action='store_true')
    args=parser.parse_args()
    args.out.mkdir(exist_ok=True,parents=True)
    if (args.out/'series.json').exists():
        raise FileExistsError('Refusing to overwrite an existing series')
    start=utc()
    original=ensure_exclusive()
    for path in (args.baseline,args.candidate,args.weights,args.runtime_python):
        if not path.is_file(): raise FileNotFoundError(path)
    weights_sha=sha(args.weights)
    if weights_sha!=EXPECTED_SHA: raise ValueError(f'Unexpected weight SHA: {weights_sha}')
    print('Same pinned weight file verified',flush=True)
    engines={'0.7.0':args.baseline,'0.7.1':args.candidate}
    manifest={'start':start,'weight_sha256':weights_sha,'weights_bytes':args.weights.stat().st_size,'before':original,
              'engine_sha256':{k:sha(p) for k,p in engines.items()},'arms':[]}
    try:
        for i,version in enumerate(ATTEMPTS[:2] if args.probe_without_draft else ATTEMPTS,1):
            ensure_exclusive()
            env,gpu=runtime_env(args,engines[version])
            check=subprocess.check_output([str(engines[version]),'--version'],env=env,encoding='utf-8',timeout=10,creationflags=START_FLAGS).strip()
            if check!='v'+version: raise ValueError(f'Expected {version}, got {check}')
            label=f'{i}-{version}'
            argv=[str(engines[version]),'serve',str(args.weights),'--python',str(args.runtime_python),'--alias',MODEL,
                  '--host','127.0.0.1','--port',str(PORT),'--gpu','0','--max-context',str(CONTEXT),'--max-running','1',
                  '--kv','int8','--ple-io','direct','--vision','dynamic','--spec','0' if args.probe_without_draft else '8','--drafter','dflash2','--suffix-draft','0',
                  '--vram-reserve-mib','1024','--ram-reserve-mib','4096','--fit-max-tokens']
            arm={'label':label,'version':version,'started':utc(),'measurements':[],'memory':[]}
            manifest['arms'].append(arm)
            print('Starting '+label,flush=True)
            with (args.out/f'{label}.log').open('wb') as log:
                tick=time.perf_counter()
                proc=subprocess.Popen(argv,cwd=engines[version].parent.parent,env=env,stdout=log,stderr=subprocess.STDOUT,
                                      creationflags=START_FLAGS)
                stop=threading.Event()
                sampler=threading.Thread(target=sample_memory,args=(proc.pid,gpu,arm['memory'],stop),daemon=True)
                sampler.start()
                try:
                    arm['health']=await_ready(proc)
                    arm['load_s']=round(time.perf_counter()-tick,4)
                    cases = run_probe if args.probe_without_draft else execute_cases
                    cases(arm['measurements'])
                except Exception as error:
                    arm['error']=repr(error)
                    print(f'{label} failed: {error}',flush=True)
                finally:
                    stop.set()
                    sampler.join(timeout=8)
                    stop_own(proc)
                    arm['finished']=utc()
                    save(args.out/'series.json',manifest)
    finally:
        manifest['finish']=utc()
        manifest['after']=ensure_exclusive()
        save(args.out/'series.json',manifest)
    return int(any('error' in arm for arm in manifest['arms']))


if __name__=='__main__':
    raise SystemExit(main())
