"""Measures what the browser of Atrio costs, in its own processes, in each situation.

It runs a bench build on a desktop of its own, with test data of its own, and a page on 127.0.0.1 that never stops
moving. The script follows the phases and samples memory and processor time of every process under Atrio, and of the
WebView2 ones apart:

    python measure_cost.py --app output/Bench --work <folder> --label before

Each way of not seeing the page is sampled three times: a few seconds after leaving it, after more than the thirty
seconds the page takes to rest, and about a minute and a half after leaving it, when the engine of a suspended page
has handed its memory back. It also times how long the page takes to send a beat again once shown.

It prints a table and keeps <work>/<label>.json. Nothing of the person's Atrio or data is touched.
"""
import argparse
import ctypes
import ctypes.wintypes as W
import http.server
import json
import os
import shutil
import subprocess
import sys
import threading
import time
import urllib.parse

HERE = os.path.dirname(os.path.abspath(__file__))
START_HIDDEN = os.path.join(HERE, '..', 'start_hidden.ps1')

ANIM_PAGE = """<!doctype html><meta charset="utf-8"><title>Atrio browser cost</title>
<style>body{margin:0;overflow:hidden;background:#123}#m{position:absolute;width:120px;height:120px;
background:linear-gradient(135deg,#f60,#08f);border-radius:16px}</style>
<div id="m"></div><input id="f" autocomplete="off">
<script>
document.cookie = 'session=cost; path=/; HttpOnly';
localStorage.setItem('persist', 'cost');
var box = document.getElementById('m'), n = 0, t = 0;
function work() {
  var x = 0;
  for (var i = 0; i < 40000; i++) { x += Math.sqrt(i + n) - Math.sin(i * 0.01 + n); }
  t += x > 0 ? 1 : 0;
  n++;
  box.style.transform = 'translate(' + (n % 800) + 'px,' + (n % 500) + 'px)';
}
setInterval(work, 5);
setInterval(function () { fetch('/beat', {cache: 'no-store'}).catch(function () {}); }, 100);
</script>"""


class Store(http.server.BaseHTTPRequestHandler):
    beats = []

    def log_message(self, *args):
        pass

    def do_GET(self):
        url = urllib.parse.urlparse(self.path)
        if url.path == '/beat':
            self.beats.append(time.monotonic())
            self.send_response(204)
            self.end_headers()
        elif url.path in ('/anim', '/probe/anim'):
            data = ANIM_PAGE.encode()
            self.send_response(200)
            self.send_header('Content-Type', 'text/html; charset=utf-8')
            self.send_header('Content-Length', str(len(data)))
            self.send_header('Cache-Control', 'no-store')
            self.send_header('Set-Cookie', 'session=cost; Path=/; HttpOnly')
            self.end_headers()
            self.wfile.write(data)
        else:
            data = b'<!doctype html><title>ok</title><p id="r">ready</p>'
            self.send_response(200)
            self.send_header('Content-Type', 'text/html; charset=utf-8')
            self.send_header('Content-Length', str(len(data)))
            self.end_headers()
            self.wfile.write(data)


class PROCESSENTRY32W(ctypes.Structure):
    _fields_ = [
        ('dwSize', W.DWORD), ('cntUsage', W.DWORD), ('th32ProcessID', W.DWORD),
        ('th32DefaultHeapID', ctypes.c_size_t), ('th32ModuleID', W.DWORD), ('cntThreads', W.DWORD),
        ('th32ParentProcessID', W.DWORD), ('pcPriClassBase', W.LONG), ('dwFlags', W.DWORD),
        ('szExeFile', W.WCHAR * 260),
    ]


class PMC_EX(ctypes.Structure):
    _fields_ = [
        ('cb', W.DWORD), ('PageFaultCount', W.DWORD), ('PeakWorkingSetSize', ctypes.c_size_t),
        ('WorkingSetSize', ctypes.c_size_t), ('QuotaPeakPagedPoolUsage', ctypes.c_size_t),
        ('QuotaPagedPoolUsage', ctypes.c_size_t), ('QuotaPeakNonPagedPoolUsage', ctypes.c_size_t),
        ('QuotaNonPagedPoolUsage', ctypes.c_size_t), ('PagefileUsage', ctypes.c_size_t),
        ('PeakPagefileUsage', ctypes.c_size_t), ('PrivateUsage', ctypes.c_size_t),
        # From PROCESS_MEMORY_COUNTERS_EX2: the private memory that is in RAM now, which is what a game would get back.
        ('PrivateWorkingSetSize', ctypes.c_size_t), ('SharedCommitUsage', ctypes.c_ulonglong),
    ]


kernel32 = ctypes.WinDLL('kernel32', use_last_error=True)
psapi = ctypes.WinDLL('psapi', use_last_error=True)
kernel32.CreateToolhelp32Snapshot.restype = W.HANDLE
kernel32.OpenProcess.restype = W.HANDLE
kernel32.OpenProcess.argtypes = [W.DWORD, W.BOOL, W.DWORD]
kernel32.CloseHandle.argtypes = [W.HANDLE]
psapi.GetProcessMemoryInfo.argtypes = [W.HANDLE, ctypes.POINTER(PMC_EX), W.DWORD]


def snapshot():
    handle = kernel32.CreateToolhelp32Snapshot(0x2, 0)
    if handle in (None, W.HANDLE(-1).value, -1):
        raise OSError(ctypes.get_last_error(), 'snapshot failed')
    entries = []
    try:
        entry = PROCESSENTRY32W()
        entry.dwSize = ctypes.sizeof(PROCESSENTRY32W)
        if kernel32.Process32FirstW(handle, ctypes.byref(entry)):
            while True:
                entries.append((entry.th32ProcessID, entry.th32ParentProcessID, entry.szExeFile))
                if not kernel32.Process32NextW(handle, ctypes.byref(entry)):
                    break
    finally:
        kernel32.CloseHandle(handle)
    return entries


def started(pid):
    """When a process started, None when it is gone."""
    handle = kernel32.OpenProcess(0x1000, False, pid)
    if not handle:
        return None
    try:
        creation, left, kernel, user = W.FILETIME(), W.FILETIME(), W.FILETIME(), W.FILETIME()
        if not kernel32.GetProcessTimes(handle, ctypes.byref(creation), ctypes.byref(left), ctypes.byref(kernel),
                                        ctypes.byref(user)):
            return None
        return (creation.dwHighDateTime << 32) | creation.dwLowDateTime
    finally:
        kernel32.CloseHandle(handle)


def tree(root):
    """An Atrio and what it started: number, name and start of each process, never an older one that only
    had the number of its parent before."""
    pid, since = root
    found = [(pid, 'Atrio.exe', since)] if started(pid) == since else []
    entries = snapshot()
    parents = [(pid, since)]
    while parents:
        parent, parent_since = parents.pop()
        for child, its_parent, name in entries:
            if its_parent != parent or any(child == f[0] for f in found):
                continue
            child_since = started(child)
            if child_since is not None and child_since >= parent_since:
                found.append((child, name, child_since))
                parents.append((child, child_since))
    return found


def times(h):
    creation, exit_time, kernel, user = W.FILETIME(), W.FILETIME(), W.FILETIME(), W.FILETIME()
    if not kernel32.GetProcessTimes(h, ctypes.byref(creation), ctypes.byref(exit_time), ctypes.byref(kernel), ctypes.byref(user)):
        return None
    def val(ft):
        return (ft.dwHighDateTime << 32) | ft.dwLowDateTime
    return val(kernel) + val(user)


def memory(h):
    counters = PMC_EX()
    counters.cb = ctypes.sizeof(PMC_EX)
    if not psapi.GetProcessMemoryInfo(h, ctypes.byref(counters), counters.cb):
        return None
    return counters.WorkingSetSize, counters.PrivateUsage, counters.PrivateWorkingSetSize


def sample(root, seconds=5.0):
    def snap():
        out = {}
        for pid, name, _ in tree(root):
            h = kernel32.OpenProcess(0x1000 | 0x0400 | 0x0010, False, pid)
            if not h:
                h = kernel32.OpenProcess(0x1000, False, pid)
                if not h:
                    continue
            try:
                cpu = times(h)
                mem = memory(h)
                if cpu is not None and mem is not None:
                    out[pid] = (name, cpu, mem[0], mem[1], mem[2])
            finally:
                kernel32.CloseHandle(h)
        return out

    start = snap()
    t0 = time.perf_counter()
    time.sleep(seconds)
    end = snap()
    dt = time.perf_counter() - t0
    rows = []
    for pid, (name, cpu1, ws1, priv1, in_ram1) in end.items():
        before = start.get(pid)
        delta = (cpu1 - before[1]) / 10000.0 if before else cpu1 / 10000.0
        rows.append({'pid': pid, 'name': name, 'cpu_ms': round(delta, 1),
                     'working_mb': round(ws1 / 1048576.0, 1), 'private_mb': round(priv1 / 1048576.0, 1),
                     'private_working_mb': round(in_ram1 / 1048576.0, 1),
                     'new': before is None})
    view2 = [r for r in rows if r['name'].lower() == 'msedgewebview2.exe']
    atrio = [r for r in rows if r['name'].lower() == 'atrio.exe' or r['name'].lower().startswith('atrio.')]
    def total(items):
        return {
            'count': len(items),
            'cpu_ms': round(sum(a['cpu_ms'] for a in items), 1),
            'cpu_pct_one_core': round(100.0 * sum(a['cpu_ms'] for a in items) / (dt * 1000.0), 2),
            'private_mb': round(sum(a['private_mb'] for a in items), 1),
            'working_mb': round(sum(a['working_mb'] for a in items), 1),
            'private_working_mb': round(sum(a['private_working_mb'] for a in items), 1),
        }
    return {
        'seconds': round(dt, 2),
        'all': total(rows),
        'webview2': total(view2),
        'other_atrio': total(atrio),
        'processes': sorted(rows, key=lambda a: -a['private_mb']),
    }


def sampled(root):
    """A sample, with the beats the page sent meanwhile: none means it isn't running."""
    since = time.monotonic()
    result = sample(root)
    result['beats'] = sum(1 for b in Store.beats if b >= since)
    return result


def read_lines(path):
    if not os.path.exists(path):
        return []
    try:
        with open(path, encoding='utf-8-sig', errors='replace') as f:
            return f.read().splitlines()
    except OSError:
        return []


def build_app(source, app, addon=None):
    if os.path.exists(app):
        shutil.rmtree(app)
    shutil.copytree(source, app, ignore=lambda folder, names: names if os.path.basename(folder) == 'Extensions' else [])
    if addon:
        os.makedirs(os.path.join(app, 'Extensions'), exist_ok=True)
        for entry in os.listdir(addon):
            src = os.path.join(addon, entry)
            dst = os.path.join(app, 'Extensions', entry)
            if os.path.isdir(src):
                shutil.copytree(src, dst)
            else:
                shutil.copy2(src, dst)
    for data in ('library', 'ExtensionsData', 'browser', 'browsercache'):
        shutil.rmtree(os.path.join(app, data), ignore_errors=True)
    os.makedirs(os.path.join(app, 'library'), exist_ok=True)
    config = {
        'FirstTimeWizardComplete': True,
        'DatabasePath': os.path.join(app, 'library').replace('/', '\\'),
        'Language': 'es_ES',
        'DisabledPlugins': [],
        'StoreWebViewsUseWindowsBrowser': True,
    }
    with open(os.path.join(app, 'config.json'), 'w', encoding='utf-8') as f:
        json.dump(config, f)


def build_addon(work, app):
    source = os.path.join(work, 'addon-src')
    if os.path.exists(source):
        shutil.rmtree(source)
    shutil.copytree(os.path.join(HERE, 'addon'), source)
    out = os.path.join(app, 'Extensions', 'BrowserProbe')
    os.makedirs(out, exist_ok=True)
    cmd = ['dotnet', 'build', os.path.join(source, 'BrowserProbe.csproj'), '-nologo', '-c', 'Release', '-v:q',
           f'-p:AtrioApp={app}', f'-p:OutputPath={out}', '-p:AppendTargetFrameworkToOutputPath=false',
           '-p:DebugType=none', '-p:RestoreIgnoreFailedSources=true']
    built = subprocess.run(cmd, capture_output=True, text=True)
    if built.returncode != 0:
        print(built.stdout[-3000:], built.stderr[-3000:])
        raise SystemExit('the probe add-on did not build')
    shutil.copy2(os.path.join(source, 'extension.yaml'), out)


def run_script(script, work, app, port, phases, store=False):
    captures = os.path.join(work, 'captures')
    os.makedirs(captures, exist_ok=True)
    log = os.path.join(captures, 'guion.log')
    if os.path.exists(log):
        os.remove(log)
    with open(os.path.join(captures, 'guion.txt'), 'w', encoding='utf-8') as f:
        f.write('\n'.join(script) + '\n')
    temp = os.path.join(work, 'tmp')
    os.makedirs(temp, exist_ok=True)
    env = dict(os.environ, TEMP=temp, TMP=temp, ATRIO_CAPTURA=captures, ATRIO_CAPTURA_ANCHO='1720',
               ATRIO_CAPTURA_ALTO='1000', ATRIO_SIN_RED='1', ATRIO_SIN_TIENDA='1', ATRIO_IMPORTAR='no')
    env.pop('ATRIO_RELEASES_URL', None)
    env.pop('ATRIO_SESSIONS_STAGE', None)
    probe = os.path.join(work, 'probe.txt')
    if store:
        if os.path.exists(probe):
            os.remove(probe)
        env['ATRIO_BROWSER_PROBE'] = f'http://127.0.0.1:{port}'
        env['ATRIO_BROWSER_PROBE_RESULT'] = probe
        env['ATRIO_BROWSER_PROBE_DELAY'] = '12'
    proc = subprocess.Popen(['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', START_HIDDEN,
                             '-Exe', os.path.join(app, 'Atrio.exe'), '-Arguments', '--hidesplashscreen --nolibupdate',
                             '-Seconds', '600', '-FinalWait', '2'],
                            env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors='replace')
    root_pid = None
    deadline = time.time() + 20
    while time.time() < deadline:
        line = proc.stdout.readline()
        if not line:
            break
        print(line.rstrip())
        if line.startswith('process '):
            root_pid = int(line.split()[1])
            break
    if root_pid is None:
        proc.kill()
        raise SystemExit('Atrio did not start')
    root = (root_pid, started(root_pid))
    phases = sorted(phases, key=lambda a: a[0])
    next_phase = 0
    command = 0
    results = {}
    back = {}  # How long the page took to send a beat again, in ms, by the command that showed it.
    shown = []
    while proc.poll() is None:
        for name, when in list(shown):
            after = next((b for b in Store.beats if b > when), None)
            if after is not None:
                back[name] = round(1000 * (after - when))
                shown.remove((name, when))
        lines = read_lines(log)
        cmds = [ln for ln in lines if len(ln) > 9 and ln[2] == ':' and ln[8:11] == ' > ']
        while command < len(cmds):
            text = cmds[command][11:]
            if text in ('barra Navegador', 'vrestaura', 'vmuestra'):
                shown.append((f'{command} {text}', time.monotonic()))
            if next_phase < len(phases) and command == phases[next_phase][0]:
                name = phases[next_phase][1]
                delay = phases[next_phase][2] if len(phases[next_phase]) > 2 else 0
                if delay:
                    time.sleep(delay)
                print(f'--- sampling {name} (command {command}: {cmds[command][11:]})')
                results[name] = sampled(root)
                row = results[name]
                print(f"    webview2 {row['webview2']['count']} procs, {row['webview2']['private_mb']} MB, "
                      f"{row['webview2']['cpu_pct_one_core']} % of a core; all {row['all']['private_mb']} MB")
                next_phase += 1
                lines = read_lines(log)
                cmds = [ln for ln in lines if len(ln) > 9 and ln[2] == ':' and ln[8:11] == ' > ']
            command += 1
        if store:
            markers = read_lines(probe)
            for marker_name, phase_name in (('OPEN', 'store_open'), ('CLOSED', 'store_closed')):
                if marker_name in markers and phase_name not in results:
                    print(f'--- probe {marker_name}')
                    if marker_name == 'CLOSED':
                        time.sleep(1.0)
                    results[phase_name] = sampled(root)
                    row = results[phase_name]
                    print(f"    webview2 {row['webview2']['count']} procs, {row['webview2']['private_mb']} MB, "
                          f"{row['webview2']['cpu_pct_one_core']} % of a core; all {row['all']['private_mb']} MB")
        time.sleep(0.05)
    proc.wait()
    rest = proc.stdout.read()
    if rest:
        print(rest.rstrip())
    lines = read_lines(log)
    errors = [ln for ln in lines if 'ERROR' in ln or 'FATAL' in ln]
    print('guion lines:', len(lines), 'errors:', len(errors))
    for ln in errors[:10]:
        print(' ', ln)
    return results, lines, back


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--app', required=True)
    parser.add_argument('--work', required=True)
    parser.add_argument('--label', required=True)
    parser.add_argument('--scenario', default='tab', choices=['tab', 'store'])
    parser.add_argument('--keep', action='store_true')
    options = parser.parse_args()

    work = os.path.abspath(options.work)
    os.makedirs(work, exist_ok=True)
    app = os.path.join(work, 'app-' + options.label)
    build_app(os.path.abspath(options.app), app)
    if options.scenario == 'store':
        build_addon(work, app)

    server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Store)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    port = server.server_address[1]
    url = f'http://127.0.0.1:{port}/anim'

    script = []
    phases = []
    def add(line, phase=None, delay=0):
        if phase:
            phases.append((len(script), phase, delay))
        script.append(line)

    def unseen(leave, name, come_back):
        """Sampled 4 to 9 seconds after leaving the page, again after more than the thirty it takes to rest, and once
        more about 90 seconds after leaving it."""
        add(leave)
        add('espera 4000')
        add('espera 8000', name)
        add('espera 24000')
        add('espera 8000', name + '_rested')
        add('espera 40000')
        add('espera 8000', name + '_long')
        add(come_back)
        add('espera 5000')

    if options.scenario == 'tab':
        add('espera 8000', 'never_opened')
        add(f'enlace {url}')
        add('esperanavegador 30')
        add('espera 5000')
        add('espera 8000', 'page_open')
        unseen('barra Biblioteca', 'other_tab', 'barra Navegador')
        unseen('vminimiza', 'minimized', 'vrestaura')
        unseen('voculta', 'in_tray', 'vmuestra')
        # A game the normal way: Atrio minimizes when one is launched.
        add('jugando si')
        unseen('vminimiza', 'game', 'vrestaura')
        add('jugando no')
        add('espera 8000', 'back_again')
        add('salir')
    else:
        add('espera 8000', 'never_opened')
        add('espera 50000')
        add('salir')

    results, lines, back = run_script(script, work, app, port, phases, store=options.scenario == 'store')
    server.shutdown()
    out = os.path.join(work, options.label + '.json')
    with open(out, 'w', encoding='utf-8') as f:
        json.dump({'label': options.label, 'scenario': options.scenario, 'phases': results, 'back_ms': back}, f, indent=2)
    print('saved', out)
    print('\n| Situation | WebView2 procs | WebView2 private MB | WebView2 working MB | WebView2 private in RAM MB | '
          'WebView2 CPU % of a core | All Atrio private MB | All Atrio working MB | All Atrio private in RAM MB | Beats |')
    print('|---|---|---|---|---|---|---|---|---|---|')
    for name, r in results.items():
        print(f"| {name} | {r['webview2']['count']} | {r['webview2']['private_mb']} | "
              f"{r['webview2']['working_mb']} | {r['webview2']['private_working_mb']} | "
              f"{r['webview2']['cpu_pct_one_core']} | {r['all']['private_mb']} | {r['all']['working_mb']} | "
              f"{r['all']['private_working_mb']} | {r['beats']} |")
    print('back after (ms):', back)
    if not options.keep:
        shutil.rmtree(app, ignore_errors=True)


if __name__ == '__main__':
    main()
