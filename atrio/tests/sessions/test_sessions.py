"""The sessions of the stores survive turning the Windows browser on and off.

A test add-on signs in to a fake store on 127.0.0.1 with the browser of Atrio, turns on the option "open the stores
with the Windows browser", and asks the store who is signed in; and the other way round. Four runs of the program, so
that closing it is covered too. A fifth one does the same things on a page with each browser (dialogs, permissions,
pop-ups, downloads...) and compares what happens. Atrio runs on a separate desktop, on a copy of a bench build with only the test
add-on; nothing is asked of the network.

    python test_sessions.py --app output/Bench [--work <folder>] [--keep] [--stages 1234]

Runs 1 to 4 are one chain, run 5 stands alone, and runs 6 to 7 are a chain of their own: with the option on and
the passing done, run 6 deletes every cookie of the browser of Atrio and run 7 must still be signed in, from the
encrypted file Atrio keeps itself. "--stages 1234", "--stages 5" and "--stages 67" can go at the same time.

Exit code 0 when every check passed. It needs the .NET SDK (dotnet on PATH) to build the add-on.
"""
import argparse
import glob
import http.server
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import urllib.parse
import uuid

HERE = os.path.dirname(os.path.abspath(__file__))
START_HIDDEN = os.path.join(HERE, '..', 'start_hidden.ps1')
COOKIES = ['session', 'remember', 'plain', 'cross', 'shared', 'odd']
# A name that every Chromium takes as this computer, with a domain that two hosts could share.
HOST, DOMAIN = 'www.atrio.localhost', 'atrio.localhost'
# A long value with the characters that real stores put in theirs.
ODD = '{user}|a=b%7C"c d"/+==' + 'x' * 3000
STAGES = ['1', '2', '3', '4', '5', '6', '7']
# What must happen to a page the same way with both browsers. "identity" is only shown.
SAME = ['dialog', 'password', 'download', 'permission', 'popup', 'popup-click', 'download-window']
DOWNLOAD = f'atrio-sessions-test-{uuid.uuid4().hex}.bin'

PAGES = {
    'dialog': "<p id=r>before</p><script>alert('a');var c=confirm('b');r.textContent='answered '+c</script>",
    'before': '<p>before the download</p>',
    'permission': "<p id=r>pending</p><script>var n='pending',g='pending';"
                  "function show(){r.textContent='notification='+n+' geolocation='+g}"
                  "Notification.requestPermission().then(function(a){n=a;show()});"
                  "navigator.geolocation.getCurrentPosition(function(){g='granted';show()},"
                  "function(e){g='refused '+e.code;show()},{timeout:3000});"
                  "setTimeout(function(){r.textContent='notification='+(n=='pending'?'unanswered':n)+' geolocation='+"
                  "(g=='pending'?'unanswered':g)},6000)</script>",
    'popup': "<p id=r>waiting</p><script>addEventListener('message',function(e){r.textContent='message='+e.data+"
             "' cookie='+(document.cookie.indexOf('popup=1')>=0)});"
             "var w=window.open('/probe/popup-child','p','width=300,height=200');"
             "setTimeout(function(){if(r.textContent=='waiting'){r.textContent='message=blocked'}},4000)</script>",
    'popup-child': "<script>document.cookie='popup=1; path=/';if(window.opener){window.opener.postMessage('hello','*')}"
                   "setTimeout(function(){window.close()},500)</script>",
    # A sign in done in a window the page opens when the person clicks, like the "sign in with..." of many stores.
    'popup-click': "<p id=r>waiting</p><button style='position:fixed;left:0;top:0;width:100%;height:100%;opacity:.2'"
                   " onclick='go()'>open</button><script>var t=String(Math.random()).slice(2);"
                   "function go(){window.open('/probe/popup-click-child?t='+t,'q','width=300,height=200')}"
                   "addEventListener('message',function(e){r.textContent='message='+e.data+"
                   "' cookie='+(document.cookie.indexOf('popupclick='+t)>=0)})</script>",
    'popup-click-child': "<script>document.cookie='popupclick='+new URLSearchParams(location.search).get('t')+"
                         "'; path=/; max-age=3600';if(window.opener){window.opener.postMessage('hello','*')}"
                         "setTimeout(function(){window.close()},500)</script>",
}


class Store(http.server.BaseHTTPRequestHandler):
    """Signs in with several kinds of cookie and with the storage of the page."""

    def log_message(self, *args):
        pass

    def page(self, body, cookies=()):
        data = ('<!doctype html><meta charset="utf-8"><title>Fake store</title>' + body).encode()
        self.send_response(200)
        self.send_header('Content-Type', 'text/html; charset=utf-8')
        self.send_header('Content-Length', str(len(data)))
        self.send_header('Cache-Control', 'no-store')
        for cookie in cookies:
            self.send_header('Set-Cookie', cookie)
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        url = urllib.parse.urlparse(self.path)
        if url.path.startswith('/probe/'):
            self.probe(url.path[len('/probe/'):])
        elif url.path == '/login':
            user = urllib.parse.parse_qs(url.query)['user'][0]
            self.page(f"<p>welcome {user}</p><script>localStorage.setItem('bsauth','{user}')</script>", [
                f'session={user}; Path=/; HttpOnly',                          # of the session
                f'remember={user}; Path=/; HttpOnly; Max-Age=86400',          # lasting
                f'plain={user}; Path=/',                                      # of the session, scripts see it
                f'cross={user}; Path=/; HttpOnly; Secure; SameSite=None',
                f'shared={user}; Domain={DOMAIN}; Path=/; HttpOnly',          # of the domain
                f'odd={ODD.format(user=user)}; Path=/; Max-Age=86400',
                'visitor=1; Path=/; Max-Age=86400',                           # not part of the sign in
            ])
        elif url.path == '/logout':
            self.page("<p>bye</p><script>localStorage.removeItem('bsauth')</script>",
                      [f'{name}=; Path=/; Max-Age=0; Secure' + (f'; Domain={DOMAIN}' if name == 'shared' else '')
                       for name in COOKIES])
        else:
            sent = dict(part.strip().split('=', 1) for part in self.headers.get('Cookie', '').split(';') if '=' in part)
            if 'odd' in sent:
                user = sent['odd'].split('|')[0]
                sent['odd'] = user if sent['odd'] == ODD.format(user=user) else 'changed'
            who = ' '.join(f'{name}={sent.get(name, "none")}' for name in COOKIES)
            self.page(f"<p>{who}</p><p id='s'></p><script>document.getElementById('s').textContent="
                      "'storage='+(localStorage.getItem('bsauth')||'none')</script>")

    def probe(self, name):
        if name == 'file':
            self.send_response(200)
            self.send_header('Content-Type', 'application/octet-stream')
            self.send_header('Content-Disposition', f'attachment; filename="{DOWNLOAD}"')
            self.send_header('Content-Length', '4')
            self.end_headers()
            self.wfile.write(b'test')
        elif name == 'password':
            data = b'<p>asked for a password</p>'
            self.send_response(401)
            self.send_header('WWW-Authenticate', 'Basic realm="test"')
            self.send_header('Content-Type', 'text/html')
            self.send_header('Content-Length', str(len(data)))
            self.end_headers()
            self.wfile.write(data)
        elif name == 'identity':
            sent = ' | '.join(f'{header}={self.headers.get(header, "none")}'
                              for header in ('User-Agent', 'Accept-Language', 'sec-ch-ua'))
            self.page(f"<p>{sent}</p><p id=r></p><script>r.textContent='script='+navigator.language+' '+"
                      "navigator.languages.join(',')+' webdriver='+navigator.webdriver+' brands='+"
                      "(navigator.userAgentData?navigator.userAgentData.brands.map(function(a){return a.brand}).join(','):'none')+"
                      "' cefsharp='+(typeof window.CefSharp)+' chrome='+(typeof window.chrome)</script>")
        else:
            self.page(PAGES.get(name, ''))


def run(arguments, **options):
    return subprocess.run(arguments, capture_output=True, text=True, errors='replace', **options)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--app', required=True, help='a bench build (build.ps1 -Bench)')
    parser.add_argument('--work', help='where to copy it; a temporary folder by default')
    parser.add_argument('--keep', action='store_true', help='keep the copy and its logs')
    parser.add_argument('--stages', default=''.join(STAGES), help='which of the runs 1 to 7 to do')
    options = parser.parse_args()

    source = os.path.abspath(options.app)
    work = os.path.abspath(options.work) if options.work else None
    if work:
        os.makedirs(work, exist_ok=True)
    work = tempfile.mkdtemp(prefix='sessions-', dir=work)
    app = os.path.join(work, 'app')
    print('work:', work)
    # Only the test add-on: the stores of the package are not part of this.
    shutil.copytree(source, app, ignore=lambda folder, names: names if os.path.basename(folder) == 'Extensions' else [])
    # A build that was used keeps no data of its own in this copy.
    for data in ('library', 'ExtensionsData', 'browser', 'browsercache'):
        shutil.rmtree(os.path.join(app, data), ignore_errors=True)

    addon = os.path.join(app, 'Extensions', 'SessionsTest')
    built = os.path.join(work, 'addon')
    shutil.copytree(os.path.join(HERE, 'addon'), built)
    build = run(['dotnet', 'build', os.path.join(built, 'SessionsTest.csproj'), '-nologo', '-c', 'Release', '-v:q',
                 f'-p:AtrioApp={app}', f'-p:OutputPath={addon}{os.sep}', '-p:AppendTargetFrameworkToOutputPath=false',
                 '-p:DebugType=none', '-p:RestoreIgnoreFailedSources=true'])
    if build.returncode != 0:
        print(build.stdout[-4000:], build.stderr[-4000:])
        sys.exit('the test add-on did not build')
    shutil.copy(os.path.join(HERE, 'addon', 'extension.yaml'), addon)

    # Whatever either browser downloads stays in the work folder, never in the person's Downloads.
    downloads = {name: os.path.join(work, 'downloads-' + name) for name in ('atrio', 'windows')}
    for folder in downloads.values():
        os.makedirs(folder)
    os.makedirs(os.path.join(app, 'browsercache', 'Default'))
    with open(os.path.join(app, 'browsercache', 'Default', 'Preferences'), 'w', encoding='utf-8') as preferences:
        json.dump({'download': {'default_directory': downloads['atrio'], 'prompt_for_download': False}}, preferences)

    with open(os.path.join(app, 'config.json'), 'w', encoding='utf-8') as config:
        config.write('{"FirstTimeWizardComplete":true,"DatabasePath":"{PlayniteDir}\\\\library","Language":"es_ES",'
                     '"DisabledPlugins":[],"StoreWebViewsUseWindowsBrowser":false}')

    server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Store)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    store = f'http://{HOST}:{server.server_address[1]}'
    results = os.path.join(work, 'results.txt')
    temp = os.path.join(work, 'tmp')
    os.makedirs(temp)
    environment = dict(os.environ, TEMP=temp, TMP=temp, ATRIO_SIN_RED='1', ATRIO_SIN_TIENDA='1', ATRIO_IMPORTAR='no',
                       ATRIO_SESSIONS_STORE=store, ATRIO_SESSIONS_RESULT=results,
                       ATRIO_PAGE_STORAGE_ORIGINS=store, ATRIO_WV2_DOWNLOADS=downloads['windows'],
                       ATRIO_SESSIONS_DOWNLOADS_off=downloads['atrio'], ATRIO_SESSIONS_DOWNLOADS_on=downloads['windows'],
                       ATRIO_WV2_ARGS='--host-resolver-rules="MAP *.localhost 127.0.0.1, MAP * ~NOTFOUND, EXCLUDE 127.0.0.1"')
    environment.pop('ATRIO_RELEASES_URL', None)
    environment.pop('ATRIO_CAPTURA', None)

    failures = []
    for stage in options.stages:
        environment['ATRIO_SESSIONS_STAGE'] = stage
        shown = run(['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', START_HIDDEN,
                     '-Exe', os.path.join(app, 'Atrio.exe'), '-Arguments', '--hidesplashscreen --nolibupdate',
                     '-Seconds', '240', '-FinalWait', '3'], env=environment)
        lines = open(results, encoding='utf-8-sig').read().splitlines() if os.path.exists(results) else []
        print(f'--- run {stage}: {" / ".join(shown.stdout.split(chr(10))[:3])}')
        if f'END {stage}' not in lines:
            failures.append(f'run {stage} did not finish')
            break

    lines = open(results, encoding='utf-8-sig').read().splitlines() if os.path.exists(results) else []
    server.shutdown()
    for line in lines:
        print(line)
    failures += [line for line in lines if line.startswith('FAIL')]
    probes = {}
    for line in lines:
        if line.startswith('PROBE '):
            option, name = line.split(':', 1)[0].split()[1:3]
            probes[option, name] = line.split(':', 1)[1].strip()

    for name in SAME if '5' in options.stages else []:
        off, on = probes.get(('off', name)), probes.get(('on', name))
        # A permission is never given: the browser of Atrio leaves the question unanswered, the one of Windows says no
        # (and would show it to the person if nobody answered for them).
        refused = name == 'permission' and off and on and 'denied' in on and 'granted' not in off + on
        if off is None or on is None or (off != on and not refused):
            failures.append(f'a page behaves differently ({name}): "{off}" / "{on}"')
            print('FAIL', failures[-1])

    # A download of a page is saved by both browsers, or by neither.
    saved = {name: os.path.exists(os.path.join(folder, DOWNLOAD)) for name, folder in downloads.items()}
    print('downloads saved:', saved if '5' in options.stages else 'not run')
    if saved['atrio'] != saved['windows']:
        failures.append(f'a download is saved by one browser only: {saved}')
        print('FAIL', failures[-1])
    # A second download of the same name gets a number: all of them carry the random name of this run.
    for stray in glob.glob(os.path.join(os.path.expanduser('~'), 'Downloads', DOWNLOAD[:-4] + '*')):
        os.remove(stray)    # the four bytes of this run
        failures.append('a download got out of the work folder')
        print('FAIL', failures[-1])

    log = os.path.join(app, 'atrio.log')
    if os.path.exists(log):
        with open(log, encoding='utf-8', errors='replace') as text:
            for line in text:
                if 'Sessions of the stores' in line or 'sessions' in line.lower() and ('WARN' in line or 'ERROR' in line):
                    print('log:', line.rstrip()[:250])

    passed = sum(1 for line in lines if line.startswith('PASS'))
    print(f'{passed} passed, {len(failures)} failed')
    if not options.keep and not failures:
        shutil.rmtree(work, ignore_errors=True)
    sys.exit(1 if failures else 0)


if __name__ == '__main__':
    main()
