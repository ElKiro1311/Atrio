"""Updates a real installed version (the published folder given with --old) to the folder under test
(--new, output/Bench by default) the way a user
does it: the old Atrio finds the new package at a local address, downloads and unpacks it, copies the package's
own Atrio.Updater.exe out of it and launches that one, which replaces the files and reopens Atrio. No network
beyond 127.0.0.1, no account. Then it checks:

  - no .NET library of the old version is left in the root (they live in lib\\ now, and the old ones are retired),
  - every file of the new package is in place with the new content,
  - no old loose add-on text or emulator sheet is left behind (they travel in the zips now),
  - an add-on of the package that the user updated by itself stays whole, with its own loose texts,
  - the user's own library, settings helpers and add-on data survived, and Atrio reopened on the update.

Usage: python -X utf8 atrio/tests/package/update_layout.py --old <published folder> [--new <folder under test>]
       [--label <new version label, e.g. 1.19.0-beta>]
--old has no default: it is a folder of the machine. --new defaults to output/Bench. Without --label the new
label is the old version with the minor bumped (and the same phase), which is enough for a test package.
Exit code 0 when the update is right, 1 with what failed.
"""
import argparse
import functools
import hashlib
import http.server
import json
import re
import os
import shutil
import subprocess
import sys
import threading
import time
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, '..', '..', '..'))
sys.path.insert(0, os.path.join(ROOT, 'atrio', 'tools'))
import to_lib  # noqa: E402

# Set in main() from the arguments: no path of any machine is written here.
OLD = None
NEW = None
OLD_LABEL = None      # label of the published version, read from the --old argument
OLD_VERSION = None    # its number only (what the program compares)
NEW_LABEL = None      # label of the folder under test (--label, or derived from the old version)
WORK = os.path.join(ROOT, 'output', 'update-layout-work')
APP = os.path.join(WORK, 'app')
CAPTURES = os.path.join(WORK, 'captures')
SERVER_DIR = os.path.join(WORK, 'server')
START_HIDDEN = os.path.join(ROOT, 'atrio', 'tests', 'start_hidden.ps1')

VERSION_RE = re.compile(r'^(\d+)\.(\d+)\.(\d+)(?:-([A-Za-z]+))?$')

problems = []

# A bundled add-on whose installed version is newer than the package's stays whole.
UPDATED_ADDON = 'GogLibrary_Builtin'


def fail(what):
    problems.append(what)
    print('FAIL:', what)


def addon_version(folder):
    manifest = os.path.join(folder, 'extension.yaml')
    if not os.path.isfile(manifest):
        return None
    with open(manifest, encoding='utf-8-sig', errors='replace') as f:
        match = re.search(r'(?m)^Version:\s*[\'"]?([0-9.]+)', f.read())
    if not match:
        return None
    return tuple(int(part) for part in match.group(1).split('.')) if re.fullmatch(r'[0-9.]+', match.group(1)) else None


def newer_installed_addons(target, package):
    """Names of the package's add-ons that the user has in a newer version in target (the updater keeps them)."""
    kept = []
    packaged = os.path.join(package, 'Extensions')
    if not os.path.isdir(packaged):
        return kept
    for name in sorted(os.listdir(packaged)):
        if not os.path.isdir(os.path.join(packaged, name)):
            continue
        installed_version = addon_version(os.path.join(target, 'Extensions', name))
        packaged_version = addon_version(os.path.join(packaged, name))
        if installed_version and packaged_version and installed_version > packaged_version:
            kept.append(name)
    return kept


def sha256(path):
    with open(path, 'rb') as f:
        return hashlib.sha256(f.read()).hexdigest()


def snapshot(folder):
    found = {}
    for current, _, files in os.walk(folder):
        for name in files:
            path = os.path.join(current, name)
            found[os.path.relpath(path, folder).replace('/', '\\')] = sha256(path)
    return found


def put(rel, text):
    path = os.path.join(APP, *rel.split('/'))
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, 'w', encoding='utf-8') as f:
        f.write(text)


def seed_user_data():
    """The user's own things in a portable install: settings, a script add-on of theirs, a theme, a note of
    theirs inside a packaged add-on folder. None of this is in any package list: the update must not touch it."""
    put('config.json', json.dumps({'FirstTimeWizardComplete': True, 'DatabasePath': '{PlayniteDir}\\library',
                                   'Language': 'es_ES', 'DisabledPlugins': []}))
    put('Extensions/UserProbe/extension.yaml', 'Id: UserProbe\nName: User probe\nAuthor: test\nVersion: 1.0\n'
        'Type: Script\nModule: user.psm1\n')
    put('Extensions/UserProbe/user.psm1', '''function OnApplicationStarted
{
    param($e)
    if ($PlayniteApi.Database.Games.Count -eq 0) {
        [void]$PlayniteApi.Database.Games.Add((New-Object Playnite.SDK.Models.Game 'Probe game'))
    }
    Add-Content "$CurrentExtensionDataPath\\seen.txt" "version=$([Playnite.Atrio.AtrioInfo]::Version) games=$($PlayniteApi.Database.Games.Count) plugins=$($PlayniteApi.Addons.Plugins.Count)"
}
''')
    put('Themes/Desktop/UserTheme/theme.yaml', 'Id: UserTheme\nName: User theme\nAuthor: test\nVersion: 1.0\n'
        'Mode: Desktop\nThemeApiVersion: 2.9.0\n')
    put('Themes/Desktop/UserTheme/Views/Mine.xaml', '<mine/>')
    put('Extensions/SteamLibrary_Builtin/user-note.txt', 'mine')
    # One of the add-ons that come with Atrio, updated by the user on their own: a newer version in its manifest and
    # a loose text of theirs. The updater must leave its whole folder as it is, zip or no zip.
    manifest = os.path.join(APP, 'Extensions', UPDATED_ADDON, 'extension.yaml')
    with open(manifest, encoding='utf-8-sig') as f:
        text = f.read()
    text = re.sub(r'(?m)^Version:[ \t]*.*$', 'Version: 99.0', text)
    with open(manifest, 'w', encoding='utf-8', newline='') as f:
        f.write(text)
    put(f'Extensions/{UPDATED_ADDON}/user-updated.txt', 'newer than the package')
    put(f'Extensions/{UPDATED_ADDON}/Localization/user-note.xaml',
        '<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" '
        'xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" '
        'xmlns:sys="clr-namespace:System;assembly=mscorlib">'
        '<sys:String x:Key="UserNote">mine</sys:String></ResourceDictionary>')


def make_env(tmp):
    os.makedirs(tmp, exist_ok=True)
    return dict(os.environ, ATRIO_SIN_RED='1', ATRIO_SIN_TIENDA='1', ATRIO_IMPORTAR='no',
                TEMP=tmp, TMP=tmp)


def gui_log():
    path = os.path.join(CAPTURES, 'guion.log')
    if not os.path.exists(path):
        return ''
    with open(path, encoding='utf-8', errors='replace') as f:
        return f.read()


def write_guion(text):
    with open(os.path.join(CAPTURES, 'guion.txt'), 'w', encoding='ascii') as f:
        f.write(text)


def start_hidden(exe, seconds, env, final_wait=0):
    return subprocess.Popen(['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', START_HIDDEN,
                             '-Exe', exe, '-Arguments', '--hidesplashscreen --nolibupdate',
                             '-Seconds', str(seconds), '-FinalWait', str(final_wait)], env=env,
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)


def own_processes():
    """[(pid, path)] of the processes started from this run's own program folder."""
    script = ("Get-Process Atrio*,PlayniteAchievementsHelper -ErrorAction SilentlyContinue | ForEach-Object { try { "
              "\"$($_.Id)`t$($_.Path)\" } catch { } }")
    out = subprocess.run(['powershell', '-NoProfile', '-Command', script], capture_output=True, text=True).stdout
    return [line.split('\t') for line in out.splitlines()
            if '\t' in line and line.split('\t')[1].lower().startswith(APP.lower())]


def close_own_processes():
    for _ in range(10):
        left = own_processes()
        if not left:
            return
        for pid, path in left:
            print('closing leftover process:', pid, path)
            subprocess.run(['taskkill', '/PID', pid, '/F'], capture_output=True)
        time.sleep(2)


# The achievements add-on plays sounds through its helper. The test copy stays silent: the helper is taken out of
# the copy only, never out of the package. Each copy taken out is kept aside so the file checks can put back the
# one the updater really installed (never one copied from the package under test).
HELPER_RELATIVE = os.path.join('Extensions', 'PlayniteAchievements', 'PlayniteAchievementsHelper.exe')
MUTED_HELPER_DIR = os.path.join(WORK, 'muted-helper')
mute_lock = threading.Lock()
mute_counter = 0


def mute_helper(folder):
    global mute_counter
    source = os.path.join(folder, HELPER_RELATIVE)
    if not os.path.isfile(source):
        return
    with mute_lock:
        mute_counter += 1
        index = mute_counter
    destination_dir = os.path.join(MUTED_HELPER_DIR, str(index))
    try:
        os.makedirs(destination_dir, exist_ok=True)
        shutil.move(source, os.path.join(destination_dir, os.path.basename(HELPER_RELATIVE)))
    except (OSError, shutil.Error):
        pass


def mute_helper_until_stop(folder, stop):
    while not stop.is_set():
        mute_helper(folder)
        stop.wait(0.05)


def restore_last_muted_helper(folder):
    """Puts back the last helper taken out of the copy (the one the updater installed, if it did)."""
    destination = os.path.join(folder, HELPER_RELATIVE)
    if os.path.isfile(destination):
        # Written after the last sweep: it is the newest one, keep it where it is.
        return destination
    if not os.path.isdir(MUTED_HELPER_DIR):
        return None
    candidates = []
    for name in os.listdir(MUTED_HELPER_DIR):
        path = os.path.join(MUTED_HELPER_DIR, name, os.path.basename(HELPER_RELATIVE))
        if os.path.isfile(path):
            try:
                order = int(name)
            except ValueError:
                order = 0
            candidates.append((order, path))
    if not candidates:
        return None
    source = max(candidates)[1]
    os.makedirs(os.path.dirname(destination), exist_ok=True)
    shutil.move(source, destination)
    return destination


def make_package_zip(server_dir):
    """The package of the folder under test, files at its root, named as a release asset."""
    os.makedirs(server_dir, exist_ok=True)
    zip_path = os.path.join(server_dir, f'Atrio-{NEW_LABEL}.zip')
    with zipfile.ZipFile(zip_path, 'w', zipfile.ZIP_DEFLATED) as z:
        for current, _, files in os.walk(NEW):
            for name in files:
                full = os.path.join(current, name)
                z.write(full, os.path.relpath(full, NEW).replace(os.sep, '/'))
    return zip_path


class QuietHandler(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *args):
        pass


def serve(server_dir):
    handler = functools.partial(QuietHandler, directory=server_dir)
    server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), handler)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    return server, server.server_address[1]


def old_label_from(path):
    """The published label in the --old argument: the folder is named after its label
    (e.g. <label>/Atrio), so the last version-like part of the path is the label.
    None when the path carries no version."""
    parts = [part for part in re.split(r'[\\/]+', path) if part]
    for part in reversed(parts):
        if VERSION_RE.match(part):
            return part
    return None


def bumped_label(label):
    """A label newer than the old one, for when --label is not given: the minor bumped, patch at zero."""
    match = VERSION_RE.match(label or '')
    if not match:
        return None
    major, minor, _patch, phase = match.groups()
    bumped = f'{major}.{int(minor) + 1}.0'
    return f'{bumped}-{phase}' if phase else bumped


def main(argv=None):
    global OLD, NEW, OLD_LABEL, OLD_VERSION, NEW_LABEL
    parser = argparse.ArgumentParser(description='Update a published folder to the folder under test, on loopback.')
    parser.add_argument('--old', required=True, help='published folder to update from (no default)')
    parser.add_argument('--new', default=os.path.join(ROOT, 'output', 'Bench'),
                        help='folder under test (default: output/Bench)')
    parser.add_argument('--label', default=None,
                        help='label of the new version (default: the old one with the minor bumped)')
    args = parser.parse_args(argv)
    OLD = os.path.normpath(args.old)
    NEW = args.new if os.path.isabs(args.new) else os.path.join(ROOT, args.new)
    OLD_LABEL = old_label_from(OLD)
    if OLD_LABEL is None:
        print(f'FAIL: the --old path carries no version label (expected a folder named like a version): {OLD}')
        return 1
    OLD_VERSION = OLD_LABEL.split('-')[0]
    NEW_LABEL = args.label or bumped_label(OLD_LABEL)
    print(f'updating the published {OLD_LABEL} ({OLD}) to {NEW_LABEL} ({NEW})')
    if not os.path.isdir(OLD):
        print(f'FAIL: the published {OLD_LABEL} folder is not there: {OLD}')
        return 1
    if not os.path.isfile(os.path.join(NEW, 'Atrio.exe')) or not os.path.isdir(os.path.join(NEW, 'lib')):
        print(f'FAIL: the folder under test is not built: {NEW} (build it first, e.g. build.ps1 -Bench)')
        return 1
    if not os.path.isfile(os.path.join(NEW, HELPER_RELATIVE)):
        fail(f'the package under test does not carry the achievements sound helper ({HELPER_RELATIVE})')

    old_updater = sha256(os.path.join(OLD, 'Atrio.Updater.exe'))
    new_updater = sha256(os.path.join(NEW, 'Atrio.Updater.exe'))
    print(f'updater of {OLD_LABEL}:', old_updater[:12], ' updater of the new package:', new_updater[:12],
          '(same)' if old_updater == new_updater else '(different)')

    if os.path.isdir(WORK):
        shutil.rmtree(WORK)
    os.makedirs(CAPTURES)
    tmp = os.path.join(WORK, 'tmp')
    shutil.copytree(OLD, APP)
    seed_user_data()
    mute_helper(APP)
    mute_stop = threading.Event()
    mute_thread = threading.Thread(target=mute_helper_until_stop, args=(APP, mute_stop), daemon=True)
    mute_thread.start()

    # A first start of the published version as it is, which creates the user's library and settings.
    print(f'--- first start of the published {OLD_LABEL} ---')
    p = start_hidden(os.path.join(APP, 'Atrio.exe'), 40, make_env(tmp))
    try:
        print(p.communicate(timeout=90)[0].strip().replace('\n', ' | '))
    except subprocess.TimeoutExpired:
        p.kill()
        print(p.communicate()[0].strip().replace('\n', ' | '))
    close_own_processes()
    if not os.path.isdir(os.path.join(APP, 'library')):
        fail(f'the first start of {OLD_LABEL} created no library folder')
    before = snapshot(APP)
    with open(os.path.join(APP, 'atrio-archivos.txt'), encoding='utf-8-sig') as f:
        old_list = [line.strip().replace('/', '\\') for line in f if line.strip()]
    seen_path = os.path.join(APP, 'ExtensionsData', 'UserProbe', 'seen.txt')
    seen_before = 0
    if os.path.exists(seen_path):
        with open(seen_path, encoding='utf-8-sig', errors='replace') as f:
            seen_before = len(f.read().splitlines())
    print(f'after the first start: {len(before)} files, user add-on saw {seen_before} start(s)')
    kept_addons = newer_installed_addons(APP, NEW)
    print('add-ons the user has newer (the updater keeps their whole folder):', ', '.join(kept_addons) or '(none)')
    if UPDATED_ADDON not in kept_addons:
        fail(f'the seeded user-updated add-on {UPDATED_ADDON} is not newer than the package')

    # The bench build of the new version on top of the old folder, only so the test can drive the update through
    # bench commands and point it at the local address. The libraries of lib\\ come along, or the bench programs
    # (which probe lib\\) would not start on the old layout at all.
    for name in ('Atrio.exe', 'Atrio.Fullscreen.exe', 'Playnite.dll',
                 'Atrio.exe.config', 'Atrio.Fullscreen.exe.config',
                 'Atrio.Browser.exe', 'Atrio.Browser.exe.config'):
        shutil.copy2(os.path.join(NEW, name), os.path.join(APP, name))
    if os.path.isdir(os.path.join(APP, 'lib')):
        shutil.rmtree(os.path.join(APP, 'lib'))
    shutil.copytree(os.path.join(NEW, 'lib'), os.path.join(APP, 'lib'))

    zip_path = make_package_zip(SERVER_DIR)
    try:
        server, port = serve(SERVER_DIR)
    except OSError as e:
        print(f'FAIL: cannot serve the package on loopback ({e})')
        return 1
    releases = [{'tag_name': NEW_LABEL, 'html_url': f'http://127.0.0.1:{port}/', 'body': 'test',
                 'draft': False, 'prerelease': False,
                 'assets': [{'name': f'Atrio-{NEW_LABEL}.zip',
                             'url': f'http://127.0.0.1:{port}/Atrio-{NEW_LABEL}.zip',
                             'size': os.path.getsize(zip_path),
                             'digest': 'sha256:' + sha256(zip_path)}]}]
    with open(os.path.join(SERVER_DIR, 'releases.json'), 'w', encoding='utf-8') as f:
        json.dump(releases, f)

    env = make_env(tmp)
    env.update(ATRIO_CAPTURA=CAPTURES, ATRIO_RELEASES_URL=f'http://127.0.0.1:{port}/releases.json',
                 ATRIO_VERSION=OLD_VERSION)

    # The update, asked the way the update window asks it.
    write_guion('espera 3000\nactualizacion buscar\nactualizacion ventana\nespera 2000\n'
                'actualizacion instalar\nespera 120000')
    print('--- bench start that looks for and installs the update ---')
    p = start_hidden(os.path.join(APP, 'Atrio.exe'), 150, env, final_wait=100)
    deadline = time.time() + 280
    switched = False
    updater_hashes = set()
    plan_text = ''
    update_updater = os.path.join(APP, 'update', 'Atrio.Updater.exe')
    update_plan = os.path.join(APP, 'update', 'plan.txt')
    try:
        while time.time() < deadline:
            log = gui_log()
            if not switched and 'actualizacion instalar' in log:
                # For the Atrio that the updater reopens at the end (a new process reads the script again).
                write_guion('espera 4000\nestado\nespera 12000\nactualizacion carpeta\n'
                            'complementos\ncaptura despues')
                switched = True
                print('install ordered; watching which updater runs')
            if switched:
                if os.path.isfile(update_updater):
                    try:
                        updater_hashes.add(sha256(update_updater))
                    except OSError:
                        pass
                if os.path.isfile(update_plan) and not plan_text:
                    try:
                        with open(update_plan, encoding='utf-8', errors='replace') as f:
                            plan_text = f.read()
                    except OSError:
                        pass
            lines = log.splitlines()
            if switched and '> captura despues' in log and lines and 'fin' in lines[-1]:
                break
            if p.poll() is not None and switched and not os.path.isdir(os.path.join(APP, 'update')) \
                    and '> captura despues' in log:
                break
            time.sleep(0.5)
        print(p.communicate(timeout=60)[0].strip().replace('\n', ' | '))
    except subprocess.TimeoutExpired:
        print('the hidden-desktop run did not end in time')
        p.kill()
    finally:
        mute_stop.set()
        mute_thread.join(1)
        close_own_processes()
        server.shutdown()
        # Put back the last helper the copy had (the updater's new one, if it wrote it) for the file checks.
        restored = restore_last_muted_helper(APP)
        print('helper put back for the file checks:', restored or '(none)')
    log = gui_log()
    for line in log.splitlines():
        if 'complementos:' not in line:
            print(' ', line[:220])

    # Which updater ran: the one in update\ while it installed, hashed as it went by.
    if new_updater in updater_hashes:
        print(f'RESULT: the NEW updater ran (the one from the package, {new_updater[:12]}); '
              f'the {OLD_LABEL} one ({old_updater[:12]}) never ran')
    elif old_updater in updater_hashes:
        fail(f'the OLD updater of {OLD_LABEL} ran, not the one from the package')
        print(f'RESULT: the OLD updater of {OLD_LABEL} ran ({old_updater[:12]})')
    else:
        fail('never saw update\\Atrio.Updater.exe while it installed (which updater ran is unproven)')
        print('RESULT: which updater ran is unproven')
    if plan_text:
        has_framework = any(line.startswith('FrameworkText=') and line.split('=', 1)[1].strip()
                            for line in plan_text.splitlines())
        print(f'plan written by {OLD_LABEL} carries FrameworkText:' , has_framework,
              '-> the new updater falls back to its built-in .NET 4.7.2 warning text' if not has_framework else
              '-> the warning text comes from the plan')

    if 'instalada:' not in log:
        fail('the bench start never reported the releases it found (actualizacion buscar)')
    if '> captura despues' not in log:
        fail('Atrio did not reopen after the update and run the second script')
    if 'carpeta de la actualizacion: False' not in log:
        fail('the reopened Atrio did not confirm the update folder is gone')

    after = snapshot(APP)
    with zipfile.ZipFile(zip_path) as z:
        new_files = {i.filename.replace('/', '\\'): hashlib.sha256(z.read(i)).hexdigest()
                     for i in z.infolist() if not i.is_dir()}

    def inside_kept(path):
        low = path.lower()
        return any(low.startswith(('extensions\\' + name + '\\').lower()) for name in kept_addons)

    retired = [f for f in old_list if f not in new_files]
    for f in retired:
        if inside_kept(f):
            continue
        if f in after:
            fail(f'should have gone: {f}')
    for f, digest in new_files.items():
        if inside_kept(f):
            continue
        if after.get(f) != digest:
            fail(f'not the new one: {f}')
    # The add-on the user updated is whole and byte for byte as it was: nothing retired from it, nothing new inside.
    for name in kept_addons:
        prefix = 'Extensions\\' + name + '\\'
        before_kept = {f: digest for f, digest in before.items() if f.lower().startswith(prefix.lower())}
        after_kept = {f: digest for f, digest in after.items() if f.lower().startswith(prefix.lower())}
        if set(before_kept) != set(after_kept):
            fail(f'user-updated add-on {name} gained or lost files: '
                 f'gained {sorted(set(after_kept) - set(before_kept))[:5]}, '
                 f'lost {sorted(set(before_kept) - set(after_kept))[:5]}')
        for f, digest in before_kept.items():
            if after_kept.get(f) != digest:
                fail(f'user-updated add-on file changed: {f}')

    # The point of the layout: no old .NET library stays in the root, and its lib\\ copy is the new one.
    lib_names = {name.lower() for name in os.listdir(os.path.join(NEW, 'lib'))}
    left_in_root = [f for f in after if '\\' not in f and to_lib.belongs_in_lib(f) and f.lower() in lib_names]
    for f in left_in_root:
        fail(f'old .NET library still in the root: {f}')
    after_lower = {k.lower(): v for k, v in after.items()}
    missing_lib = [n for n in lib_names if 'lib\\' + n not in after_lower]
    for n in missing_lib:
        fail(f'library missing from lib\\ after the update: {n}')
    print(f'libraries in lib\\: {len(lib_names)}; retired from the old list: {len(retired)}; '
          f'still in the root: {len(left_in_root)}')

    # The user's own things: present, and the seeded ones byte for byte.
    old_set = {f.lower() for f in old_list}
    new_set = {f.lower() for f in new_files}
    for f in sorted(before):
        low = f.lower()
        if low in old_set or low in new_set:
            continue
        if low.endswith(('.log', '.tmp', '.lock', '-wal', '-shm', '-journal')):
            continue
        if f not in after:
            fail(f'lost user file: {f}')
    for rel in ('Extensions\\UserProbe\\user.psm1', 'Themes\\Desktop\\UserTheme\\Views\\Mine.xaml',
                'Extensions\\SteamLibrary_Builtin\\user-note.txt'):
        if after.get(rel) != before.get(rel):
            fail(f'user file changed or lost: {rel}')
    seen_after = 0
    if os.path.exists(seen_path):
        with open(seen_path, encoding='utf-8-sig', errors='replace') as f:
            seen_after = len(f.read().splitlines())
    print(f'user add-on starts seen: before {seen_before}, after {seen_after}')
    if seen_after <= seen_before:
        fail('the user add-on did not see a start after the update (Atrio did not reopen on the data)')

    print(f'update folder left behind: {os.path.isdir(os.path.join(APP, "update"))}')
    for problem in problems[:40]:
        print(' ', problem)
    print('FAILED' if problems else 'RIGHT', f'({len(problems)} problems; work kept at {WORK})')
    return 1 if problems else 0


if __name__ == '__main__':
    sys.exit(main())
