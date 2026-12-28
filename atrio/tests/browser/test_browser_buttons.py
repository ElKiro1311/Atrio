"""Back, forward, reload and the loading bar of the Navegador tab work when their buttons are pressed.

It runs a bench build on test data of its own, on a desktop of its own, with pages on 127.0.0.1. The buttons of the tab
and the links of the pages are pressed from outside through UI Automation (press_buttons.ps1), as a screen reader does,
so nothing calls the program or the engine directly. Which page shows is told by the page itself, to the server.
It checks that:

- each button is off when there is nowhere to go, and takes the page where it says when pressed;
- the loading bar shows only while a page is loading, also after a download and a change of address without a load;
- after the browser process dies and the page is made again, the buttons go on working;
- a first page that fails to load can be reloaded;
- without the browser of Windows the three buttons stay off and nothing is written as an error.

    python test_browser_buttons.py --app output/Bench [--work <folder>] [--pictures <folder>] [--keep]

Nothing sounds: the browser runs muted (start_hidden.ps1) and the pages have no audio. Exit code 0 when all passed.
"""
import argparse
import ctypes
import ctypes.wintypes as W
import http.server
import json
import os
import re
import shutil
import subprocess
import sys
import threading
import time
import urllib.parse

sys.dont_write_bytecode = True
from measure_cost import kernel32, snapshot, started, tree  # noqa: E402
from test_browser_rest import build_app, kill_tree, read_lines  # noqa: E402

HERE = os.path.dirname(os.path.abspath(__file__))
START_HIDDEN = os.path.join(HERE, '..', 'start_hidden.ps1')
HELPER = os.path.join(HERE, 'press_buttons.ps1')
DOWNLOAD = 'atrio-browser-buttons-download.bin'
PATIENCE = 40  # A busy computer can take this long to show a page.


class Site(http.server.BaseHTTPRequestHandler):
    lock = threading.Lock()
    asked = []  # Every page asked for, in order.
    seen = []  # What the pages say they are showing, in order.
    release = threading.Event()  # /slow answers when it is set.
    broken = threading.Event()  # While it is set, /flaky hangs up without answering.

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

    def do_GET(self):
        url = urllib.parse.urlparse(self.path)
        if url.path == '/seen':
            with self.lock:
                self.seen.append(urllib.parse.parse_qs(url.query)['p'][0])
            self.reply('text/plain', b'ok')
            return

        name = url.path.strip('/')
        with self.lock:
            self.asked.append(name)
        if name == 'file':
            self.reply('application/octet-stream', b'0123456789' * 100,
                       [('Content-Disposition', f'attachment; filename="{DOWNLOAD}"')])
            return
        if name == 'flaky' and self.broken.is_set():
            self.close_connection = True
            return
        if name == 'slow':
            self.release.wait(PATIENCE * 2)
        elif name not in ('one', 'two', 'spa', 'flaky'):
            self.send_error(404)
            return

        links = ''.join(f'<p><a href="/{a}">{a}</a></p>' for a in ('one', 'two', 'slow', 'file', 'spa'))
        script = f"""
function say(what) {{ fetch('/seen?p=' + what, {{cache: 'no-store'}}).catch(function () {{}}); }}
window.addEventListener('pageshow', function () {{ say('{name}'); }});
window.addEventListener('popstate', function () {{ say('popstate'); }});"""
        if name == 'spa':
            # A change of address without loading, as many sites do: it can be gone back from. Only once: a page loaded
            # again at the new address (after its browser died) would add history nobody asked for.
            script += """
if (!location.search) {
  setTimeout(function () { history.pushState({}, '', '/spa?inner'); say('pushed'); }, 700);
}"""
        body = f'<!doctype html><meta charset="utf-8"><title>Atrio buttons {name}</title><h1>{name}</h1>{links}<script>{script}</script>'
        self.reply('text/html; charset=utf-8', body.encode())


class STARTUPINFO(ctypes.Structure):
    _fields_ = [('cb', W.DWORD), ('lpReserved', W.LPWSTR), ('lpDesktop', W.LPWSTR), ('lpTitle', W.LPWSTR),
                ('dwX', W.DWORD), ('dwY', W.DWORD), ('dwXSize', W.DWORD), ('dwYSize', W.DWORD),
                ('dwXCountChars', W.DWORD), ('dwYCountChars', W.DWORD), ('dwFillAttribute', W.DWORD),
                ('dwFlags', W.DWORD), ('wShowWindow', W.WORD), ('cbReserved2', W.WORD),
                ('lpReserved2', ctypes.c_void_p), ('hStdInput', W.HANDLE), ('hStdOutput', W.HANDLE),
                ('hStdError', W.HANDLE)]


class PROCESS_INFORMATION(ctypes.Structure):
    _fields_ = [('hProcess', W.HANDLE), ('hThread', W.HANDLE), ('dwProcessId', W.DWORD), ('dwThreadId', W.DWORD)]


def start_on_desktop(desktop, command, env):
    """A process on the desktop of the Atrio under test, without a console of its own."""
    startup = STARTUPINFO()
    startup.cb = ctypes.sizeof(startup)
    startup.lpDesktop = desktop
    info = PROCESS_INFORMATION()
    block = ctypes.create_unicode_buffer(''.join(f'{k}={v}\0' for k, v in env.items()) + '\0')
    create = kernel32.CreateProcessW
    create.argtypes = [W.LPCWSTR, W.LPWSTR, ctypes.c_void_p, ctypes.c_void_p, W.BOOL, W.DWORD, ctypes.c_void_p,
                       W.LPCWSTR, ctypes.POINTER(STARTUPINFO), ctypes.POINTER(PROCESS_INFORMATION)]
    # CREATE_NO_WINDOW and CREATE_UNICODE_ENVIRONMENT.
    if not create(None, ctypes.create_unicode_buffer(subprocess.list2cmdline(command)), None, None, False,
                  0x08000000 | 0x400, block, None, ctypes.byref(startup), ctypes.byref(info)):
        raise ctypes.WinError(ctypes.get_last_error())
    kernel32.CloseHandle(info.hThread)
    return info.hProcess


class Atrio:
    """A bench build on a desktop of its own, its helper, and what the two say."""

    def __init__(self, work, app_source, base, extra, first='one'):
        self.work = work
        self.app = os.path.join(work, 'app')
        self.downloads = os.path.join(work, 'downloads')
        self.requests = os.path.join(work, 'requests')
        captures = os.path.join(work, 'captures')
        temp = os.path.join(work, 'tmp')
        for folder in (self.downloads, self.requests, captures, temp):
            os.makedirs(folder)
        build_app(app_source, self.app, self.downloads)
        # Atrio only tells UI Automation what is in its window when a screen reader runs, or when its settings ask.
        settings = os.path.join(self.app, 'config.json')
        with open(settings, encoding='utf-8') as f:
            config = json.load(f)
        config['AccessibilityInterface'] = 'AlwaysOn'
        with open(settings, 'w', encoding='utf-8') as f:
            json.dump(config, f)
        with open(os.path.join(captures, 'guion.txt'), 'w', encoding='utf-8') as f:
            # The bench only opens the first page; everything after that is pressed from outside.
            f.write(f'enlace {base}/{first}\nespera 600000\nsalir\n')
        self.log = os.path.join(captures, 'guion.log')
        env = dict(os.environ, TEMP=temp, TMP=temp, ATRIO_CAPTURA=captures, ATRIO_CAPTURA_ANCHO='1280',
                   ATRIO_CAPTURA_ALTO='720', ATRIO_CAPTURA_EN_PANTALLA='1', ATRIO_SIN_RED='1', ATRIO_SIN_TIENDA='1',
                   ATRIO_IMPORTAR='no', ATRIO_WV2_DOWNLOADS=self.downloads, **extra)
        env.pop('ATRIO_RELEASES_URL', None)
        env.pop('ATRIO_SESSIONS_STAGE', None)
        self.number = 0
        self.helper = None
        self.root = None
        # WPF draws in software so a picture of the window can be taken on a desktop nobody sees.
        self.host = subprocess.Popen(
            ['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', START_HIDDEN,
             '-Exe', os.path.join(self.app, 'Atrio.exe'), '-Arguments', '--hidesplashscreen --nolibupdate --forcesoftrender',
             '-Seconds', '600'], env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors='replace')
        for line in self.host.stdout:
            print(line.rstrip())
            match = re.match(r'process (\d+) on the desktop (\S+)', line)
            if match:
                pid = int(match.group(1))
                self.root = (pid, started(pid))
                self.helper = start_on_desktop(
                    match.group(2), ['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', HELPER,
                                     '-AtrioId', str(pid), '-Folder', self.requests], env)
                break

    def ask(self, request):
        self.number += 1
        base = os.path.join(self.requests, str(self.number))
        with open(base + '.partial', 'w', encoding='utf-8') as f:
            f.write(request)
        os.replace(base + '.partial', base + '.request')
        limit = time.monotonic() + PATIENCE
        while time.monotonic() < limit:
            try:
                with open(base + '.reply', encoding='utf-8-sig') as f:
                    return f.read()
            except (FileNotFoundError, PermissionError):
                pass  # Not there yet, or the antivirus is looking at it.
            time.sleep(0.05)
        return 'no answer'

    def state(self):
        reply = self.ask('state')
        try:
            return json.loads(reply)
        except ValueError:
            return {'error': reply}

    def close(self):
        if self.helper:
            self.number += 1
            with open(os.path.join(self.requests, f'{self.number}.request'), 'w') as f:
                f.write('quit')
            if kernel32.WaitForSingleObject(W.HANDLE(self.helper), 10000) != 0:
                kernel32.TerminateProcess(W.HANDLE(self.helper), 1)
            kernel32.CloseHandle(W.HANDLE(self.helper))
        # Only what this test started, by its number and the moment it started.
        if self.root and self.root[1] is not None:
            kill_tree(self.root)
        self.host.communicate(timeout=60)

    def errors(self):
        lines = read_lines(os.path.join(self.app, 'atrio.log')) + read_lines(self.log)
        return [ln for ln in lines if re.search(r'\b(ERROR|FATAL)\b', ln)]


def wait(condition, seconds=PATIENCE):
    limit = time.monotonic() + seconds
    while time.monotonic() < limit:
        if condition():
            return True
        time.sleep(0.1)
    return condition()


failures = []


def check(condition, message):
    print('PASS' if condition else 'FAIL', message, flush=True)
    if not condition:
        failures.append(message)
    return condition


def expect(atrio, where, **wanted):
    """The buttons and the bar end up as wanted; a busy computer gets time to draw them."""
    state = {}

    def same():
        state.clear()
        state.update(atrio.state())
        return all(state.get(key) == value for key, value in wanted.items())

    wanted_said = ', '.join(f'{key} {"on" if value else "off"}' for key, value in wanted.items())
    return check(wait(same, 15), f'{where}: {wanted_said}' + ('' if same() else f' (found {state})'))


def press(atrio, request, shows, where):
    """Presses and waits for the page to say it shows `shows`."""
    before = len(Site.seen)
    reply = atrio.ask(request)
    if not check(reply == 'pressed', f'{where}: "{request}" can be pressed ({reply})'):
        return False
    return check(wait(lambda: shows in Site.seen[before:]), f'{where}: "{request}" shows {shows} ({Site.seen[before:]})')


def picture(atrio, pictures, name):
    if pictures:
        reply = atrio.ask('shot ' + os.path.join(pictures, name + '.png'))
        check(reply == 'saved', f'picture {name} ({reply})')


def browser_of(root):
    """The process of the browser of Windows that this Atrio started (its direct child, not a grandchild)."""
    parents = {child: parent for child, parent, _ in snapshot()}
    return [pid for pid, name, _ in tree(root) if name.lower() == 'msedgewebview2.exe' and parents.get(pid) == root[0]]


def with_browser(work, app, base, pictures):
    atrio = Atrio(work, app, base, {})
    try:
        if not check(atrio.helper is not None, 'Atrio started'):
            return
        if not check(wait(lambda: 'one' in Site.seen, 90), 'the first page shows'):
            return
        expect(atrio, 'first page', back=False, forward=False, reload=True, bar=False)
        picture(atrio, pictures, '1-first-page')

        press(atrio, 'link two', 'two', 'from the first page')
        expect(atrio, 'second page', back=True, forward=False, reload=True, bar=False)

        press(atrio, 'back', 'one', 'second page')
        expect(atrio, 'after back', back=False, forward=True, reload=True, bar=False)
        picture(atrio, pictures, '2-after-back')

        press(atrio, 'forward', 'two', 'after back')
        expect(atrio, 'after forward', back=True, forward=False, reload=True, bar=False)

        asked = Site.asked.count('two')
        press(atrio, 'reload', 'two', 'after forward')
        check(Site.asked.count('two') == asked + 1, f'reload asked for the page again ({Site.asked.count("two") - asked})')
        expect(atrio, 'after reload', back=True, forward=False, bar=False)

        # A page that takes its time: the bar is there while it does, and only then.
        for request, where in (('link slow', 'loading a slow page'), ('reload', 'reloading it')):
            Site.release.clear()
            asked = Site.asked.count('slow')
            reply = atrio.ask(request)
            check(reply == 'pressed', f'{where}: "{request}" can be pressed ({reply})')
            check(wait(lambda: Site.asked.count('slow') > asked), f'{where}: the page is asked for')
            expect(atrio, where, bar=True)
            if request == 'link slow':
                picture(atrio, pictures, '3-loading')
            before = len(Site.seen)
            Site.release.set()
            check(wait(lambda: 'slow' in Site.seen[before:]), f'{where}: the page arrives')
            expect(atrio, 'slow page shown', back=True, bar=False)

        # A link to a file downloads it and leaves the page where it was: the loading bar must not stay.
        check(atrio.ask('link file') == 'pressed', 'a link to a file can be pressed')
        check(wait(lambda: os.path.exists(os.path.join(atrio.downloads, DOWNLOAD))), 'the file is downloaded')
        expect(atrio, 'after a download', back=True, bar=False)

        # A change of address without a load can be gone back from, and never shows the bar.
        press(atrio, 'link spa', 'pushed', 'a page that changes its address')
        expect(atrio, 'changed address', back=True, forward=False, bar=False)
        press(atrio, 'back', 'popstate', 'changed address')
        expect(atrio, 'back from the changed address', back=True, forward=True, bar=False)
        press(atrio, 'forward', 'popstate', 'back from the changed address')

        # The browser process dies: the page is made again, with no history, and the buttons work on the new one.
        browsers = browser_of(atrio.root)
        if check(len(browsers) == 1, f'the browser process is found ({len(browsers)})'):
            before = len(Site.seen)
            handle = kernel32.OpenProcess(0x0001, False, browsers[0])
            kernel32.TerminateProcess(handle, 1)
            kernel32.CloseHandle(handle)
            check(wait(lambda: len(Site.seen) > before, 60), 'the page comes back after its browser died')
            expect(atrio, 'after the browser died', back=False, forward=False, reload=True, bar=False)
            press(atrio, 'link two', 'two', 'on the new browser')
            expect(atrio, 'second page on the new browser', back=True, forward=False, bar=False)
            press(atrio, 'back', 'spa', 'on the new browser')
            expect(atrio, 'back on the new browser', back=False, forward=True, bar=False)
            press(atrio, 'forward', 'two', 'on the new browser')
            asked = Site.asked.count('two')
            press(atrio, 'reload', 'two', 'on the new browser')
            check(Site.asked.count('two') == asked + 1, 'reload works on the new browser')

        # The engine saying its browser process died is an error on purpose; nothing else may be.
        errors = [ln for ln in atrio.errors() if 'The engine of Edge failed' not in ln]
        check(not errors, f'no errors in the logs ({len(errors)})')
        for line in errors[:5]:
            print(' ', line)
    finally:
        atrio.close()


def failed_first_page(work, app, base):
    """The first page does not load: there is still a page to ask for again, and nothing to go back to."""
    Site.broken.set()
    atrio = Atrio(work, app, base, {}, 'flaky')
    try:
        if not check(atrio.helper is not None, 'Atrio started'):
            return
        if not check(wait(lambda: 'flaky' in Site.asked, 90), 'the first page is asked for'):
            return
        expect(atrio, 'a first page that fails', back=False, forward=False, reload=True, bar=False)
        Site.broken.clear()
        press(atrio, 'reload', 'flaky', 'a first page that failed')
        expect(atrio, 'after trying again', back=False, forward=False, reload=True, bar=False)
        errors = atrio.errors()
        check(not errors, f'no errors in the logs after a page that fails ({len(errors)})')
        for line in errors[:5]:
            print(' ', line)
    finally:
        atrio.close()


def without_browser(work, app, base, pictures):
    atrio = Atrio(work, app, base, {'ATRIO_NAVEGADOR_CEF': '1'})
    try:
        if not check(atrio.helper is not None, 'Atrio started without the browser of Windows'):
            return
        check(wait(lambda: any('> espera' in ln for ln in read_lines(atrio.log)), 90), 'the tab is opened')
        expect(atrio, 'without the browser of Windows', back=False, forward=False, reload=False, bar=False)
        for button in ('back', 'forward', 'reload'):
            reply = atrio.ask(button)
            check(reply == 'disabled', f'without the browser of Windows "{button}" cannot be pressed ({reply})')
        picture(atrio, pictures, '4-without-webview2')
        errors = atrio.errors()
        check(not errors, f'no errors in the logs without it ({len(errors)})')
        for line in errors[:5]:
            print(' ', line)
    finally:
        atrio.close()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--app', required=True)
    parser.add_argument('--work', default=os.path.join(HERE, 'work'))
    parser.add_argument('--pictures')
    parser.add_argument('--keep', action='store_true')
    options = parser.parse_args()
    work = os.path.abspath(options.work)
    if os.path.exists(work):
        shutil.rmtree(work)
    os.makedirs(work)
    pictures = os.path.abspath(options.pictures) if options.pictures else None
    if pictures:
        os.makedirs(pictures, exist_ok=True)

    server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Site)
    server.daemon_threads = True
    threading.Thread(target=server.serve_forever, daemon=True).start()
    base = f'http://127.0.0.1:{server.server_address[1]}'
    app = os.path.abspath(options.app)
    with_browser(os.path.join(work, 'with'), app, base, pictures)
    Site.release.set()
    failed_first_page(os.path.join(work, 'failed'), app, base)
    without_browser(os.path.join(work, 'without'), app, base, pictures)
    server.shutdown()

    print(f'{len(failures)} failed')
    if failures or options.keep:
        print('left in', work)
    else:
        shutil.rmtree(work, ignore_errors=True)
    sys.exit(1 if failures else 0)


if __name__ == '__main__':
    main()
