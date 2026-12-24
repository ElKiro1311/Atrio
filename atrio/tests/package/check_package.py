"""Checks a built Atrio folder: what it holds by kind, that nothing left out has come back and that nothing that has to
be there is missing.

  check_package.py <built folder> [--against <folder built before>] [--zip <package.zip>] [--against-zip <zip>]
  check_package.py --selftest

--against also shows the figures of both side by side and fails if a file of the earlier one is gone for no rule.
--selftest tries the check and the rules of atrio/tools/prune.py on a made-up folder, without building Atrio.
"""
import json
import os
import re
import shutil
import struct
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, '..', '..', '..'))
sys.path.insert(0, os.path.join(ROOT, 'atrio', 'tools'))
import assemblies  # noqa: E402
import prune  # noqa: E402

CHROMIUM_FILES = [
    'CefSharp.dll', 'CefSharp.Core.dll', 'CefSharp.Core.Runtime.dll', 'CefSharp.Wpf.dll', 'CefSharp.OffScreen.dll',
    'CefSharp.BrowserSubprocess.Core.dll', 'Atrio.Browser.exe', 'Atrio.Browser.exe.config', 'libcef.dll',
    'chrome_elf.dll', 'icudtl.dat', 'resources.pak', 'chrome_100_percent.pak', 'chrome_200_percent.pak',
    'v8_context_snapshot.bin', 'd3dcompiler_47.dll', 'vk_swiftshader.dll', 'vk_swiftshader_icd.json', 'vulkan-1.dll',
    'locales/en-US.pak', 'locales/en-US_FEMININE.pak', 'locales/en-US_MASCULINE.pak', 'locales/en-US_NEUTER.pak']

# The program, what it loads by name (so no reference shows it) and what hasn't been proven useless yet.
PROGRAM_FILES = [
    'Atrio.exe', 'Atrio.exe.config', 'Atrio.Fullscreen.exe', 'Atrio.Fullscreen.exe.config', 'Atrio.Updater.exe',
    'Atrio.Updater.exe.config', 'Common.config', 'Playnite.dll', 'Playnite.SDK.dll', 'atrio-archivos.txt',
    'sqlite3.x86.dll', 'SDL2.dll', 'SDL2_mixer.dll', 'SDL3.dll', 'Magick.Native-Q8-x86.dll', 'WebView2Loader.dll',
    'MathConverter.dll', 'Microsoft.Xaml.Behaviors.dll', 'System.Windows.Interactivity.dll', 'System.Buffers.dll',
    'System.Memory.dll', 'System.Numerics.Vectors.dll', 'System.Runtime.CompilerServices.Unsafe.dll',
    'System.IO.Abstractions.dll', 'Microsoft.Dynamic.dll', 'Microsoft.Scripting.dll', 'Microsoft.Scripting.Metadata.dll',
    'Microsoft.WindowsAPICodePack.ExtendedLinguisticServices.dll', 'Microsoft.WindowsAPICodePack.Sensors.dll',
    'Microsoft.WindowsAPICodePack.ShellExtensions.dll', 'msvcp140.dll', 'msvcp140_1.dll', 'msvcp140_2.dll',
    'msvcp140_atomic_wait.dll', 'msvcp140_codecvt_ids.dll', 'vcruntime140.dll', 'vcruntime140_threads.dll',
    'concrt140.dll', 'vccorlib140.dll', 'Resources/OptiScaler/Atrio.OptiScaler.dll', 'gamecontrollerdb.txt',
    'license.txt', 'contributors.txt', 'LICENSE.md', 'README.txt', 'LEEME.txt', 'addon-licenses.txt',
    'Licenses/Microsoft.Web.WebView2.txt', 'Localization/locstatus.json', 'Localization/es_ES.xaml',
    'Emulation/Platforms.yaml', 'Emulation/Regions.yaml', 'Themes/Desktop/Default/theme.yaml',
    'Themes/Desktop/Default/Images/applogo_full.png', 'Themes/Fullscreen/Default/theme.yaml',
    'Themes/Fullscreen/Default/Images/applogo_full.png']

PROGRAM_LANGUAGES = 37

# References that nothing in the package answers and nothing has to: Windows and .NET carry them.
FRAMEWORK_KEYS = {'b77a5c561934e089', 'b03f5f7f11d50a3a', '31bf3856ad364e35', '7cec85d7bea7798e'}
# And these, which the package has never had: a part of SharpDX that PlayniteAchievements doesn't use, and what the
# bridge to OptiScaler Client takes from that program's own .NET.
FROM_OUTSIDE = {'SharpDX.Direct3D9': None, 'System.Text.Json': 'Atrio.OptiScaler.dll',
                'System.Text.Encodings.Web': 'Atrio.OptiScaler.dll'}


def files_of(folder):
    """{path with forward slashes: bytes} of everything in the folder."""
    found = {}
    for current, _, names in os.walk(folder):
        for name in names:
            path = os.path.join(current, name)
            found[os.path.relpath(path, folder).replace(os.sep, '/')] = os.path.getsize(path)
    return found


def kind(path):
    parts = path.split('/')
    name = parts[-1]
    if path in CHROMIUM_FILES or parts[0] == 'locales' or name == 'CefSharp.Core.Runtime.xml':
        return 'Chromium'
    if parts[0] == 'Localization' or (parts[0] == 'Extensions' and 'Localization' in parts):
        return 'Texts'
    if parts[0] == 'Extensions':
        return 'Add-ons without texts'
    if parts[0] == 'Themes':
        return 'Themes'
    if parts[0] == 'Emulation':
        return 'Emulator sheets'
    if len(parts) == 1 and (name.startswith('System.') or name in ('netstandard.dll', 'Microsoft.Win32.Primitives.dll')):
        return 'System.*'
    if name.endswith(('.dll', '.exe', '.dat', '.bin')):
        return 'Program and libraries'
    return 'Other'


KINDS = ['Chromium', 'Texts', 'Add-ons without texts', 'Themes', 'System.*', 'Emulator sheets', 'Program and libraries',
         'Other']


def figures(folder):
    files = files_of(folder)
    table = {k: [0, 0] for k in KINDS}
    for path, size in files.items():
        table[kind(path)][0] += 1
        table[kind(path)][1] += size
    return files, table


def report(folder, against=None, zip_path=None, against_zip=None):
    columns = [figures(f) for f in ([against] if against else []) + [folder]]
    heading = ['before', 'after'] if against else ['this package']
    print(f"{'kind':24}" + ''.join(f'{h:>20}' for h in heading))

    def line(label, cells):
        print(f'{label:24}' + ''.join(f'{c:>20}' for c in cells))

    for k in KINDS:
        line(k, [f'{t[k][0]:5} {t[k][1] / 1e6:7.1f} MB' for _, t in columns])
    line('total', [f'{len(f):5} {sum(f.values()) / 1e6:7.1f} MB' for f, _ in columns])
    line('in sight at the root', [f"{sum('/' not in p for p in f):5}" for f, _ in columns])
    if zip_path:
        zips = ([against_zip] if against else []) + [zip_path]
        line('zip', [f'{os.path.getsize(z) / 1e6:.1f} MB' if z else '?' for z in zips])


def check(folder, addons, languages=PROGRAM_LANGUAGES):
    """Everything wrong with a built folder, one line each. Empty when it is right."""
    problems = []
    files = files_of(folder)
    lower = {p.lower() for p in files}

    def need(path, why=''):
        if path.lower() not in lower:
            problems.append(f'missing: {path}{why}')

    for path, rule in prune.plan(folder):
        problems.append(f'came back: {os.path.relpath(path, folder).replace(os.sep, "/")} ({rule})')

    for path in CHROMIUM_FILES + PROGRAM_FILES:
        need(path)
    found = sum(1 for p in files if re.fullmatch(r'Localization/[a-zA-Z]+_[a-zA-Z]+\.xaml', p))
    if found < languages:
        problems.append(f'missing: languages of the program, {found} of {languages}')

    for item in addons:
        base = 'Extensions/' + re.sub(r'[<>:"/\\|?*]', '_', item['id']) + '/'
        need(base + 'extension.yaml', f" ({item['name']})")
        manifest = os.path.join(folder, *(base + 'extension.yaml').split('/'))
        if os.path.isfile(manifest):
            with open(manifest, encoding='utf-8-sig') as f:
                text = f.read()
            for field in ('Module', 'Icon'):
                value = re.search(rf'^{field}:[ \t]*(.+?)\s*$', text, re.M)
                if value:
                    need(base + value.group(1).strip('\'"').replace('\\', '/'), f" ({field.lower()} of {item['name']})")
        texts = [p for p in files if p.startswith(base + 'Localization/') and p.count('/') == 3 and p.endswith('.xaml')]
        if texts:
            need(base + 'Localization/en_US.xaml', ' (without it no language of the add-on loads)')

    # Every library a .NET file asks for is next to it, in the program folder, or comes with Windows.
    top = {p.lower() for p in files if '/' not in p}
    for path in sorted(files):
        if not path.lower().endswith(('.dll', '.exe')):
            continue
        assembly = assemblies.read_file(os.path.join(folder, *path.split('/')))
        here = path[:path.rfind('/') + 1].lower()
        for name, token in assembly.references if assembly else []:
            wanted = name.lower() + '.dll'
            if wanted in top or here + wanted in lower or name.lower() + '.exe' in top:
                continue
            if token in FRAMEWORK_KEYS or name == 'Windows' or name.startswith('Windows.'):
                continue
            if name in FROM_OUTSIDE and FROM_OUTSIDE[name] in (None, path.rsplit('/', 1)[-1]):
                continue
            problems.append(f'missing: {name}, which {path} asks for')

    # The updater removes and places what this list says, so it has to say exactly what is there.
    listing = os.path.join(folder, 'atrio-archivos.txt')
    if os.path.isfile(listing):
        with open(listing, encoding='utf-8-sig') as f:
            listed = {line.strip().replace('\\', '/').lower() for line in f if line.strip()}
        for path in sorted(lower - listed):
            problems.append(f'not in atrio-archivos.txt: {path}')
        for path in sorted(listed - lower):
            problems.append(f'listed in atrio-archivos.txt but not there: {path}')
    return problems


def unexplained(folder, against):
    """Files of the earlier package that are gone without any rule saying so."""
    now = {p.lower() for p in files_of(folder)}
    allowed = {os.path.relpath(p, against).replace(os.sep, '/').lower() for p, _ in prune.plan(against)}
    return [f'gone for no rule: {p}' for p in sorted(files_of(against)) if p.lower() not in now | allowed]


def known_addons():
    with open(os.path.join(ROOT, 'atrio', 'addons', 'list.json'), encoding='utf-8') as f:
        return json.load(f)


# ---------------------------------------------------------------- selftest

def fake_dll(references=(), natives=(), extra=b''):
    """The smallest .NET library there can be: it says what it asks for and nothing else."""
    strings, blobs = bytearray(b'\0'), bytearray(b'\0')

    def string(text):
        at = len(strings)
        strings.extend(text.encode('utf-8') + b'\0')
        return at

    def blob(data):
        at = len(blobs)
        blobs.extend(bytes([len(data)]) + data)
        return at

    tables = {0x00: [struct.pack('<5H', 0, string('Fake.dll'), 0, 0, 0)]}
    if natives:
        tables[0x1A] = [struct.pack('<H', string(n)) for n in natives]
    if references:
        tables[0x23] = [struct.pack('<4HI4H', 1, 0, 0, 0, 0, blob(bytes.fromhex(token)), string(name), 0, 0)
                        for name, token in references]
    stream = struct.pack('<I4BQQ', 0, 2, 0, 0, 1, sum(1 << t for t in tables), 0)
    stream += b''.join(struct.pack('<I', len(tables[t])) for t in sorted(tables))
    stream += b''.join(b''.join(tables[t]) for t in sorted(tables))

    def pad(data):
        return bytes(data) + b'\0' * (-len(data) % 4)

    streams = [('#~', pad(stream)), ('#Strings', pad(strings)), ('#Blob', pad(blobs))]
    version = pad(b'v4.0.30319\0')
    start = 16 + len(version) + 4 + sum(8 + len(pad(n.encode() + b'\0')) for n, _ in streams)
    headers, bodies = b'', b''
    for name, data in streams:
        headers += struct.pack('<II', start + len(bodies), len(data)) + pad(name.encode() + b'\0')
        bodies += data
    metadata = b'BSJB' + struct.pack('<HHII', 1, 1, 0, len(version)) + version + struct.pack('<HH', 0, 3) + headers + bodies

    section = struct.pack('<IHHII', 72, 2, 5, 0x2000 + 72, len(metadata)).ljust(72, b'\0') + metadata + extra
    optional = bytearray(224)
    struct.pack_into('<H', optional, 0, 0x10B)
    struct.pack_into('<I', optional, 92, 16)
    struct.pack_into('<II', optional, 96 + 14 * 8, 0x2000, 72)
    header = bytearray(b'MZ'.ljust(0x80, b'\0'))
    struct.pack_into('<I', header, 0x3C, 0x80)
    header += b'PE\0\0' + struct.pack('<HHIIIHH', 0x14C, 1, 0, 0, 0, len(optional), 0x2102) + bytes(optional)
    header += b'.text'.ljust(8, b'\0') + struct.pack('<IIIIIIHHI', len(section), 0x2000, len(section), 0x400, 0, 0, 0, 0, 0)
    return bytes(header.ljust(0x400, b'\0')) + section


def write(folder, path, content=b''):
    target = os.path.join(folder, *path.split('/'))
    os.makedirs(os.path.dirname(target), exist_ok=True)
    with open(target, 'wb') as f:
        f.write(content.encode('utf-8') if isinstance(content, str) else content)


def texts(**strings):
    body = ''.join(f'<sys:String x:Key="{k}">{v}</sys:String>' for k, v in strings.items())
    return ('<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" '
            'xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:sys="clr-namespace:System;assembly=mscorlib">'
            f'{body}</ResourceDictionary>')


def write_list(folder):
    listed = sorted(set(files_of(folder)) | {'atrio-archivos.txt'})
    write(folder, 'atrio-archivos.txt', '\ufeff' + '\r\n'.join(p.replace('/', '\\') for p in listed) + '\r\n')


FAKE_ADDONS = [{'id': i, 'name': i} for i in ('Store', 'PlayniteAchievements', 'playnite-indiegala-plugin', 'Quiet')]
SHARED = fake_dll(extra=b'shared')
OWN = 'cc7b13ffcd2ddd51'
# Like netstandard in Viveport: the add-on's copy of this one goes, and what it asks for is its own, in another version.
BRIDGE = fake_dll([('Leaf', OWN)], extra=b'bridge')


def make_right_package(folder):
    """A package with only what has to be there, including what looks like something a rule would take."""
    for path in CHROMIUM_FILES + PROGRAM_FILES:
        write(folder, path, path)
    for language in ('de_DE', 'fr_FR'):
        write(folder, f'Localization/{language}.xaml', texts(LanguageName=language))
    write(folder, 'Shared.dll', SHARED)
    write(folder, 'Other.dll', fake_dll(extra=b'one version'))
    write(folder, 'Bridge.dll', BRIDGE)
    write(folder, 'Leaf.dll', fake_dll(extra=b'the program\'s version'))

    for addon in FAKE_ADDONS:
        base = f"Extensions/{addon['id']}/"
        write(folder, base + 'extension.yaml', f"Id: {addon['id']}\nModule: Module.dll\nIcon: icon.png\n")
        write(folder, base + 'icon.png', 'png')
        write(folder, base + 'Module.dll', fake_dll())

    store = 'Extensions/Store/'
    write(folder, store + 'Module.dll', fake_dll(
        [('Asked', OWN), ('Shared', OWN), ('Other', OWN), ('Bridge', OWN), ('mscorlib', 'b77a5c561934e089')],
        ['nativeasked.dll'],
        extra='Loaded.By.Name'.encode('utf-16-le')))
    write(folder, store + 'Asked.dll', fake_dll([('AskedByAsked', OWN)]))
    write(folder, store + 'AskedByAsked.dll', fake_dll(extra=b'second step'))
    write(folder, store + 'Loaded.By.Name.dll', fake_dll(extra=b'by name'))
    write(folder, store + 'NativeAsked.dll', b'MZ native')
    write(folder, store + 'Native.Unmentioned.dll', b'MZ native, loaded by a path built at run time')
    write(folder, store + 'Other.dll', fake_dll(extra=b'another version'))
    write(folder, store + 'Leaf.dll', fake_dll(extra=b'the add-on\'s version'))
    write(folder, store + 'Settings.dll', fake_dll(extra=b'OpenExeConfiguration'))
    write(folder, store + 'Settings.dll.config', '<configuration/>')
    write(folder, store + 'library.yaml', 'UsesLibrary: Settings.dll\n')
    write(folder, store + 'data.xml', '<games/>')
    write(folder, store + 'Localization/en_US.xaml', texts(Hello='Hello', Bye='Bye'))
    write(folder, store + 'Localization/es_ES.xaml', texts(Hello='Hola', Bye='Bye', Empty=''))
    write(folder, store + 'Localization/de_DE.xaml', texts(Hello='Hello', OnlyHere='Nur hier'))

    write(folder, 'Extensions/PlayniteAchievements/Localization/en_US.xaml', texts(Tag='Rare'))
    write(folder, 'Extensions/PlayniteAchievements/Localization/af_ZA.xaml', texts(Tag='Skaars'))
    common = 'Extensions/playnite-indiegala-plugin/Localization/'
    write(folder, common + 'en_US.xaml', texts(Title='Store'))
    write(folder, common + 'Common/en_US.xaml', texts(Title='Store'))
    # Loaded by the add-on itself, without English underneath: it stays although it says the same.
    write(folder, common + 'Common/es_ES.xaml', texts(Title='Store'))
    # An empty English file with another language next to it: without it that language would not load.
    # With other capitals, which Windows loads all the same.
    write(folder, 'Extensions/Quiet/Localization/en_us.xaml', texts())
    write(folder, 'Extensions/Quiet/Localization/es_es.xaml', texts(Only='Solo'))
    write_list(folder)


def add_leftovers(folder):
    """One of everything a rule takes out. Returns the paths."""
    before = set(files_of(folder))
    doc = '<?xml version="1.0"?><doc><assembly><name>Shared</name></assembly><members/></doc>'
    write(folder, 'locales/es.pak', 'pak')
    write(folder, 'Shared.xml', doc)
    write(folder, 'Shared.dll.config', '<configuration/>')
    write(folder, 'Microsoft.Web.WebView2.WinForms.dll', fake_dll(extra=b'forms'))
    write(folder, 'Playnite.Deps.dll', fake_dll(extra=b'no code'))
    write(folder, 'runtimes/win-x86/native/WebView2Loader.dll', 'WebView2Loader.dll')
    store = 'Extensions/Store/'
    write(folder, store + 'Shared.dll', SHARED)
    write(folder, store + 'Bridge.dll', BRIDGE)
    write(folder, store + 'Nobody.Asks.dll', fake_dll([('Nobody.Else', OWN)], extra=b'unasked'))
    write(folder, store + 'Nobody.Else.dll', fake_dll(extra=b'only asked by the unasked one'))
    write(folder, store + 'Module.xml', doc)
    write(folder, store + 'manifest.yaml', '\ufeffAddonId: Store\nPackages: []\n')
    write(folder, store + 'Windows.winmd', 'BSJB')
    write(folder, store + 'Localization/fr_FR.xaml', texts(Hello='', Bye=''))
    write(folder, store + 'Localization/it_IT.xaml', texts(Hello='Ciao'))
    write(folder, 'Extensions/playnite-indiegala-plugin/Localization/Common/it_IT.xaml', texts(Title='Negozio'))
    write(folder, 'Extensions/PlayniteAchievements/Localization/es_ES.xaml', texts(Tag='Rare'))
    write_list(folder)
    return sorted(set(files_of(folder)) - before)


def selftest():
    # Under output/, which git ignores, so it stays on the drive of the copy.
    home = os.path.join(ROOT, 'output')
    os.makedirs(home, exist_ok=True)
    folder = tempfile.mkdtemp(prefix='package-selftest-', dir=home)
    failures = []
    done = [0]

    def expect(condition, what):
        done[0] += 1
        if not condition:
            failures.append(what)

    def problems():
        return check(folder, FAKE_ADDONS, languages=3)

    try:
        sample = assemblies.read(fake_dll([('Asked', OWN)], ['kernel32.dll']))
        expect(sample and sample.references == [('Asked', OWN)] and sample.natives == ['kernel32.dll'],
               'the reader understands a made-up library')
        expect(assemblies.read(b'MZ not really') is None, 'the reader turns down what is not .NET')

        make_right_package(folder)
        expect(not problems(), f'a right package passes: {problems()}')
        right = files_of(folder)

        leftovers = add_leftovers(folder)
        found = problems()
        for path in leftovers:
            expect(any(p.startswith(f'came back: {path} ') for p in found), f'the check sees {path} come back')
        expect(len(found) == len(leftovers), f'the check says nothing else: {found}')

        removed = sorted(os.path.relpath(p, folder).replace(os.sep, '/') for p, _ in prune.prune(folder))
        expect(removed == leftovers, f'the rules take exactly what was added, not {set(removed) ^ set(leftovers)}')
        write_list(folder)
        expect(set(files_of(folder)) == set(right), 'the rules leave the right package')
        expect(not os.path.exists(os.path.join(folder, 'runtimes')), 'the folders left empty go away')
        expect(not problems(), f'and it passes again: {problems()}')

        # An add-on with an empty en_US.xaml and nothing else loses both the file and the folder.
        write(folder, 'Extensions/Quiet/Localization/es_es.xaml', texts(Only=''))
        gone = [os.path.relpath(p, folder).replace(os.sep, '/') for p, _ in prune.plan(folder)]
        expect([g.lower() for g in sorted(gone)] == ['extensions/quiet/localization/en_us.xaml',
                                                     'extensions/quiet/localization/es_es.xaml'],
               f'an empty English file goes only when it is alone: {gone}')
        write(folder, 'Extensions/Quiet/Localization/es_es.xaml', texts(Only='Solo'))

        missing = ['Atrio.exe', 'libcef.dll', 'locales/en-US.pak', 'System.IO.Abstractions.dll',
                   'Localization/fr_FR.xaml', 'Extensions/Store/extension.yaml', 'Extensions/Store/Module.dll',
                   'Extensions/Store/icon.png', 'Extensions/Store/Localization/en_US.xaml', 'Shared.dll',
                   'Extensions/Store/Asked.dll']
        for path in missing:
            target = os.path.join(folder, *path.split('/'))
            os.replace(target, folder + '.aside')
            expect(any(p.startswith('missing:') for p in problems()), f'the check misses {path}')
            os.replace(folder + '.aside', target)

        write(folder, 'stray.txt', 'x')
        expect(problems() == ['not in atrio-archivos.txt: stray.txt'], f'a file outside the list: {problems()}')
        os.remove(os.path.join(folder, 'stray.txt'))

        earlier = tempfile.mkdtemp(prefix='package-selftest-before-', dir=home)
        try:
            shutil.copytree(folder, earlier, dirs_exist_ok=True)
            add_leftovers(earlier)
            expect(unexplained(folder, earlier) == [], f'what a rule takes is explained: {unexplained(folder, earlier)}')
            write(earlier, 'Themes/Desktop/Default/Views/Main.xaml', 'x')
            expect(unexplained(folder, earlier) == ['gone for no rule: Themes/Desktop/Default/Views/Main.xaml'],
                   'what no rule takes is not')
        finally:
            shutil.rmtree(earlier)
    finally:
        shutil.rmtree(folder)

    for failure in failures:
        print('FAILED:', failure)
    print(f'selftest: {done[0] - len(failures)} of {done[0]} right')
    return not failures


def main(arguments):
    if arguments == ['--selftest']:
        return 0 if selftest() else 1
    options = {}
    for name in ('--against', '--zip', '--against-zip'):
        if name in arguments:
            at = arguments.index(name)
            options[name[2:].replace('-', '_')] = arguments[at + 1]
            del arguments[at:at + 2]
    if len(arguments) != 1 or not os.path.isdir(arguments[0]):
        print(__doc__)
        return 2
    folder = arguments[0]
    report(folder, options.get('against'), options.get('zip'), options.get('against_zip'))
    problems = check(folder, known_addons())
    if options.get('against'):
        problems += unexplained(folder, options['against'])
    for problem in problems:
        print(problem)
    print(f'FAILED: {len(problems)} problems' if problems else 'RIGHT')
    return 1 if problems else 0


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
