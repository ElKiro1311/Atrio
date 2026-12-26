"""The page of the browser rests while nobody sees it, and comes back as it was.

It is the browser of the Navegador tab in Atrio, on a bench build and test data of its own, on a desktop of its own.
A test page on 127.0.0.1 sends a beat every 200 ms and has a field with something written, a cookie and a value in
localStorage. The script leaves the tab, minimizes the window, hides it as in the tray, plays audio and downloads a
file, and checks from outside that:

- unseen, the beats stop after a while (two seconds here, thirty for people), but not at once;
- back, it is the same page (a JavaScript value survived) with the written field, the cookies and the storage;
- while audio sounds or a download is running, the page goes on: the beats continue and the file is saved; once it
  is silent or the download is done, it rests too.

    python test_browser_rest.py --app output/Bench [--work <folder>] [--keep]

Nothing of it can be heard. Edge doesn't count a page as playing audio with the mute flags the other tests run it
with, so here the test build of Atrio keeps its browser muted itself (ATRIO_BROWSER_MUTED, CoreWebView2.IsMuted), writes
in its log what the engine then says IsMuted is, and the server hands out no audio before that line says True. The test
stops everything if it ever says False or the engine of Edge gives way to the other one, and the tone is next to silent
(24 of 32767). Exit code 0 when every check passed.
"""
import argparse
import http.server
import io
import json
import math
import os
import re
import shutil
import struct
import subprocess
import sys
import threading
import time
import urllib.parse
import wave

sys.dont_write_bytecode = True
from measure_cost import kernel32, started, tree  # noqa: E402  The same processes the cost is measured on.

HERE = os.path.dirname(os.path.abspath(__file__))
START_HIDDEN = os.path.join(HERE, '..', 'start_hidden.ps1')
DOWNLOAD = 'atrio-browser-rest-download.bin'
CHUNKS = 60  # Of 512 bytes, one every 150 ms: nine seconds of download.
REST_SECONDS = 2
SLACK = 6  # How late a busy computer can be to suspend the page: the checks of rest start that much later.
BACK = "yes/typed/kept/plain=abc"


def tone():
    stream = io.BytesIO()
    with wave.open(stream, 'wb') as wav:
        wav.setnchannels(1)
        wav.setsampwidth(2)
        wav.setframerate(8000)
        # Next to nothing on purpose (24 of 32767): muted as the browser is, and hardly heard if it weren't.
        frames = b''.join(struct.pack('<h', int(24 * math.sin(2 * math.pi * 440 * i / 8000))) for i in range(8000))
        wav.writeframes(frames * 2)
    return stream.getvalue()


TONE = tone()


def kill_tree(root):
    for pid, _, since in tree(root):
        handle = kernel32.OpenProcess(0x0001 | 0x1000, False, pid)  # PROCESS_TERMINATE
        if handle:
            if started(pid) == since:
                kernel32.TerminateProcess(handle, 1)
            kernel32.CloseHandle(handle)


def sound_of_browser(log):
    """What the log of Atrio says about the sound of its browser: the values of IsMuted read back from the engine,
    whether Edge ever counted a page as playing audio, and why the test has to stop, None while all is well."""
    lines = read_lines(log)
    said = [ln.split('Browser muted for the test: ', 1)[1] for ln in lines if 'Browser muted for the test: ' in ln]
    muted = [ln.rsplit('IsMuted = ', 1)[1].strip() for ln in said if 'IsMuted = ' in ln]
    playing = any('playing audio = True' in ln for ln in said)
    wrong = None
    if any(value != 'True' for value in muted):
        wrong = 'the browser was not muted'
    elif any('The engine of Edge failed' in ln or 'the other engine takes its place' in ln for ln in lines):
        wrong = 'the engine of Edge gave way to the other one'
    return muted, playing, wrong


def page(kind):
    extra = '<a id="d" href="/slowfile" download>file</a>' if kind == 'download' else ''
    sound = '<audio id="a" src="/tone.wav" loop preload="auto"></audio>' if kind == 'audio' else ''
    body = f"""<!doctype html><meta charset="utf-8"><title>Atrio rest {kind}</title>
<input id="f" autocomplete="off"><p id="r">ready</p>{extra}{sound}
<script>
document.cookie = 'plain=abc; path=/';
localStorage.setItem('persist', 'kept');
window.__alive = 'yes';
function beat() {{
  fetch('/beat?page={kind}', {{cache: 'no-store'}}).catch(function () {{}});
}}
setInterval(beat, 200);
beat();
</script>"""
    return body.encode()


class Store(http.server.BaseHTTPRequestHandler):
    beats = []
    lock = threading.Lock()
    log = None  # The log of the Atrio under test.
    sent = None  # When the last of the download left: later than planned on a busy computer.

    def log_message(self, *args):
        pass

    def reply(self, kind, data, extra=()):
        self.send_response(200)
        self.send_header('Content-Type', kind)
        self.send_header('Content-Length', str(len(data)))
        self.send_header('Cache-Control', 'no-store')
        for name, value in extra:
            self.send_header(name, value)
        self.end_headers()
        try:
            self.wfile.write(data)
        except OSError:
            pass

    def silent(self):
        muted, _, wrong = sound_of_browser(self.log)
        return bool(muted) and wrong is None

    def do_GET(self):
        url = urllib.parse.urlparse(self.path)
        if url.path in ('/audio', '/tone.wav') and not self.silent():
            # Nothing that sounds leaves this server before the engine said it is muted.
            self.send_error(503)
        elif url.path == '/beat':
            with self.lock:
                self.beats.append((time.time(), urllib.parse.parse_qs(url.query).get('page', [''])[0]))
            self.reply('text/plain', b'ok')
        elif url.path == '/tone.wav':
            self.reply('audio/wav', TONE)
        elif url.path == '/slowfile':
            self.send_response(200)
            self.send_header('Content-Type', 'application/octet-stream')
            self.send_header('Content-Disposition', f'attachment; filename="{DOWNLOAD}"')
            self.send_header('Content-Length', str(512 * CHUNKS))
            self.end_headers()
            began = time.monotonic()
            for i in range(CHUNKS):
                try:
                    self.wfile.write(bytes([i]) * 512)
                    self.wfile.flush()
                except OSError:
                    return
                # By the clock: a busy computer must not stretch the download.
                time.sleep(max(0, began + 0.15 * (i + 1) - time.monotonic()))
            Store.sent = time.time()
        elif url.path in ('/rest', '/audio', '/download'):
            self.reply('text/html; charset=utf-8', page(url.path[1:]),
                       [('Set-Cookie', 'session=abc; Path=/; HttpOnly')])
        else:
            self.reply('text/html', b'<!doctype html><title>ok</title>ok')


def build_app(source, app, downloads):
    if os.path.exists(app):
        shutil.rmtree(app)
    shutil.copytree(source, app, ignore=lambda folder, names: names if os.path.basename(folder) == 'Extensions' else [])
    for data in ('library', 'ExtensionsData', 'browser', 'browsercache', 'Extensions'):
        shutil.rmtree(os.path.join(app, data), ignore_errors=True)
    os.makedirs(os.path.join(app, 'library'), exist_ok=True)
    config = {
        'FirstTimeWizardComplete': True,
        'DatabasePath': os.path.join(app, 'library').replace('/', '\\'),
        'Language': 'es_ES',
        'DisabledPlugins': [],
        'StoreWebViewsUseWindowsBrowser': False,
    }
    with open(os.path.join(app, 'config.json'), 'w', encoding='utf-8') as f:
        json.dump(config, f)
    # Also in the profile of the Browser tab, so a build without the test folder of downloads doesn't write outside.
    profile = os.path.join(app, 'browser', 'edge', 'EBWebView', 'Default')
    os.makedirs(profile, exist_ok=True)
    with open(os.path.join(profile, 'Preferences'), 'w', encoding='utf-8') as f:
        json.dump({'download': {'default_directory': downloads, 'prompt_for_download': False}}, f)


def read_lines(path):
    if not os.path.exists(path):
        return []
    try:
        with open(path, encoding='utf-8-sig', errors='replace') as f:
            return f.read().splitlines()
    except OSError:
        return []


def script(base):
    back = ["jsnavegador window.__alive + '/' + document.getElementById('f').value + '/' + "
            "localStorage.getItem('persist') + '/' + document.cookie",
            'valorcookie 127.0.0.1 session']
    return [
        f'enlace {base}/rest', 'esperanavegador 30', 'espera 3000',
        "jsnavegador document.getElementById('f').value = 'typed'",
        'espera 500',
        # Another tab, the window minimized and the window in the tray.
        'barra Biblioteca', 'espera 14000', 'barra Navegador', 'espera 4500', *back,
        'vminimiza', 'espera 14000', 'vrestaura', 'espera 4500', *back,
        'voculta', 'espera 14000', 'vmuestra', 'espera 4500', *back,
        # Sound: the page goes on; once it falls silent, it rests.
        f'enlace {base}/audio', 'esperanavegador 30', 'espera 3000',
        "jsnavegador document.getElementById('a').play(); 'asked'",
        'espera 1500',
        'vminimiza', 'espera 7000',
        "jsnavegador document.getElementById('a').paused ? 'paused' : 'playing'",
        "jsnavegador document.getElementById('a').pause(); 'stopped'",
        'espera 15000',
        'vrestaura', 'espera 2500',
        # A download: the page goes on until it is done, and then rests.
        f'enlace {base}/download', 'esperanavegador 30', 'espera 3000',
        "jsnavegador document.getElementById('d').click(); 'clicked'",
        'espera 600',
        'vminimiza', 'espera 28000', 'vrestaura', 'espera 2500',
        "jsnavegador window.__alive",
        'salir',
    ]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--app', required=True)
    parser.add_argument('--work', default=os.path.join(HERE, 'work'))
    parser.add_argument('--keep', action='store_true')
    options = parser.parse_args()
    work = os.path.abspath(options.work)
    if os.path.exists(work):
        shutil.rmtree(work)
    os.makedirs(work)
    app = os.path.join(work, 'app')
    downloads = os.path.join(work, 'downloads')
    os.makedirs(downloads)
    build_app(os.path.abspath(options.app), app, downloads)
    temp = os.path.join(work, 'tmp')
    os.makedirs(temp)
    captures = os.path.join(work, 'captures')
    os.makedirs(captures)

    Store.beats = []
    Store.sent = None
    Store.log = os.path.join(app, 'atrio.log')
    server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Store)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    with open(os.path.join(captures, 'guion.txt'), 'w', encoding='utf-8') as f:
        f.write('\n'.join(script(f'http://127.0.0.1:{server.server_address[1]}')) + '\n')
    env = dict(os.environ, TEMP=temp, TMP=temp, ATRIO_CAPTURA=captures, ATRIO_CAPTURA_ANCHO='1720',
               ATRIO_CAPTURA_ALTO='1000', ATRIO_SIN_RED='1', ATRIO_SIN_TIENDA='1', ATRIO_IMPORTAR='no',
               ATRIO_WV2_DOWNLOADS=downloads, ATRIO_BROWSER_REST_SECONDS=str(REST_SECONDS), ATRIO_BROWSER_MUTED='1')
    env.pop('WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS', None)
    env.pop('ATRIO_RELEASES_URL', None)
    env.pop('ATRIO_SESSIONS_STAGE', None)
    proc = subprocess.Popen(['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', START_HIDDEN,
                             '-Exe', os.path.join(app, 'Atrio.exe'), '-Arguments', '--hidesplashscreen --nolibupdate',
                             '-Seconds', '600', '-FinalWait', '2', '-BrowserMutedByAtrio'],
                            env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors='replace')
    log = os.path.join(captures, 'guion.log')
    root = None
    for line in proc.stdout:
        print(line.rstrip())
        match = re.match(r'process (\d+) ', line)
        if match:
            root = (int(match.group(1)), started(int(match.group(1))))
            break
    if root is None or root[1] is None:
        proc.wait()
        print('FAIL Atrio did not start')
        sys.exit(1)
    wrong = None
    try:
        while proc.poll() is None and wrong is None:
            wrong = sound_of_browser(Store.log)[2]
            time.sleep(0.05)
    finally:
        # Also when something here fails: nothing of the test is left running without being watched.
        if proc.poll() is None:
            kill_tree(root)
    print(proc.stdout.read().rstrip())
    proc.wait()
    server.shutdown()
    muted, playing, wrong = sound_of_browser(Store.log)
    if wrong:
        print(f'FAIL {wrong}: the test was stopped')
        sys.exit(1)
    lines = read_lines(log)
    # Times come from the bench log, which writes each command down as it runs, so a busy computer can't shift them.
    # It keeps whole seconds: a command ran at the second written or less than one later.
    commands = [(ln[11:].strip(), int(ln[0:2]) * 3600 + int(ln[3:5]) * 60 + int(ln[6:8]))
                for ln in lines if ln[8:11] == ' > ']
    origin = commands[0][1] if commands else 0

    def since_origin(seconds):
        return (seconds - origin) % 86400  # A run can cross midnight.

    def clock(stamp):
        local = time.localtime(stamp)
        return local.tm_hour * 3600 + local.tm_min * 60 + local.tm_sec + stamp % 1

    events = [(command, since_origin(when)) for command, when in commands]
    beats = [(since_origin(clock(when)), its_page) for when, its_page in Store.beats]

    failures = []

    def check(condition, message):
        print('PASS' if condition else 'FAIL', message)
        if not condition:
            failures.append(message)

    # Each span the page was unseen: from the command that hid it to the one that showed it.
    spans = []
    hidden = None
    for command, when in events:
        if command in ('barra Biblioteca', 'vminimiza', 'voculta'):
            hidden = when
        elif hidden is not None and command in ('barra Navegador', 'vrestaura', 'vmuestra'):
            spans.append((hidden, when))
            hidden = None

    def count(start, end, name):
        return sum(1 for when, its_page in beats if start <= when < end and its_page == name)

    def resting(start, end, name, since):
        """The beats of a span where there should be none: how many, and how long after `since` each one came."""
        late = [f'{when - since:.0f}' for when, its_page in beats if start <= when < end and its_page == name]
        return len(late), f'{len(late)} beats' + (f', {", ".join(late[:8])} s after being left' if late else '')

    paused = next((when for command, when in events if '.pause()' in command), None)
    if len(spans) == 5 and paused is not None:
        for (start, end), where in zip(spans, ('in another tab', 'minimized', 'in the tray')):
            early = count(start + 1, start + 2.9, 'rest')
            check(early >= 1, f'{where}, the page still runs right after being left ({early} beats)')
            late, said = resting(start + 1 + REST_SECONDS + SLACK, end, 'rest', start)
            check(late == 0, f'{where}, the page rests after a while ({said})')
            after = count(end + 1, end + 5, 'rest')
            check(after >= 3, f'back from {where}, the page runs again ({after} beats)')

        start, end = spans[3]
        sounding = count(start + REST_SECONDS + 3, paused, 'audio')
        check(sounding >= 3, f'minimized with audio sounding, the page goes on ({sounding} beats)')
        silent, said = resting(paused + 1 + REST_SECONDS + SLACK, end, 'audio', start)
        check(silent == 0, f'once the audio stops, it rests ({said})')

        start, end = spans[4]
        downloading = count(start + REST_SECONDS + 3, start + 8, 'download')
        check(downloading >= 3, f'minimized with a download running, the page goes on ({downloading} beats)')
        over = since_origin(clock(Store.sent)) if Store.sent else end
        calm = max(start + 16, over + REST_SECONDS + SLACK)
        done, said = resting(calm, end, 'download', start)
        check(done == 0 and end - calm >= 2,
              f'once the download is done, it rests ({said}; sent {over - start:.0f} s after being left)')
    else:
        check(False, f'all the unseen spans were seen ({len(spans)} of 5)')

    check(muted, f'the engine said its browser is muted every time it was asked ({len(muted)} times)')
    check(playing, 'Edge counted the muted page as playing audio')
    values = [ln.split('js:', 1)[1].strip().strip('"') for ln in lines if 'js:' in ln]
    print('js values:', values)
    check(values.count(BACK) == 3, f'the same page comes back with its field, cookie and storage '
                                   f'({values.count(BACK)} of 3 times)')
    sessions = sum(1 for ln in lines if 'edge [abc]' in ln)
    check(sessions == 3, f'the session cookie is still there ({sessions} of 3 times)')
    check('playing' in values, 'the audio was still playing while minimized')
    check('yes' in values, 'the page of the download is the same after being minimized')
    saved = os.path.join(downloads, DOWNLOAD)
    check(os.path.exists(saved) and os.path.getsize(saved) == 512 * CHUNKS, 'the download was saved whole')
    errors = [ln for ln in lines if ' ERROR ' in ln or ' FATAL ' in ln]
    check(not errors, f'no errors in the bench log ({len(errors)})')
    for ln in errors[:5]:
        print(' ', ln)
    print(f'{len(failures)} failed')
    if failures or options.keep:
        print('left in', work)
    else:
        shutil.rmtree(work, ignore_errors=True)
    sys.exit(1 if failures else 0)


if __name__ == '__main__':
    main()
