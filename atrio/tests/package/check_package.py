"""Checks a built Atrio folder: what it holds by kind, that nothing left out has come back and that nothing that has to
be there is missing.

  check_package.py <built folder> [--against <folder built before>] [--zip <package.zip>] [--against-zip <zip>]
  check_package.py --selftest

--against also shows the figures of both side by side and fails if a file of the earlier one is gone for no rule.
--selftest tries the check and the rules of atrio/tools/prune.py on a made-up folder, without building Atrio.
"""
import hashlib
import json
import os
import re
import shutil
import struct
import sys
import tempfile
import xml.etree.ElementTree
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, '..', '..', '..'))
sys.path.insert(0, os.path.join(ROOT, 'atrio', 'tools'))
import assemblies  # noqa: E402
import pack_texts  # noqa: E402
import prune  # noqa: E402
import to_lib  # noqa: E402

# Files of the old Chromium browser (CefSharp): none of them may be in the package any more. The list
# stays so the check keeps naming them when one comes back.
CHROMIUM_FILES = [
    'CefSharp.dll', 'CefSharp.Core.dll', 'CefSharp.Core.Runtime.dll', 'CefSharp.Wpf.dll', 'CefSharp.OffScreen.dll',
    'CefSharp.BrowserSubprocess.Core.dll', 'Atrio.Browser.exe', 'Atrio.Browser.exe.config', 'libcef.dll',
    'chrome_elf.dll', 'icudtl.dat', 'resources.pak', 'chrome_100_percent.pak', 'chrome_200_percent.pak',
    'v8_context_snapshot.bin', 'd3dcompiler_47.dll', 'vk_swiftshader.dll', 'vk_swiftshader_icd.json', 'vulkan-1.dll',
    'locales/en-US.pak', 'locales/en-US_FEMININE.pak', 'locales/en-US_MASCULINE.pak', 'locales/en-US_NEUTER.pak']

# The program in the root, what it loads by name (so no reference shows it) and what hasn't been proven useless yet.
# The .NET libraries are not here: they live in lib\, which the .config files of the programs probe.
PROGRAM_FILES = [
    'Atrio.exe', 'Atrio.exe.config', 'Atrio.Fullscreen.exe', 'Atrio.Fullscreen.exe.config', 'Atrio.Updater.exe',
    'Atrio.Updater.exe.config', 'Common.config', 'Playnite.dll', 'Playnite.SDK.dll', 'atrio-archivos.txt',
    'sqlite3.x86.dll', 'SDL2.dll', 'SDL2_mixer.dll', 'SDL3.dll', 'Magick.Native-Q8-x86.dll', 'WebView2Loader.dll',
    'msvcp140.dll', 'msvcp140_1.dll', 'msvcp140_2.dll',
    'msvcp140_atomic_wait.dll', 'msvcp140_codecvt_ids.dll', 'vcruntime140.dll', 'vcruntime140_threads.dll',
    'concrt140.dll', 'vccorlib140.dll', 'Resources/OptiScaler/Atrio.OptiScaler.dll', 'gamecontrollerdb.txt',
    'Safe Mode.bat',
    'license.txt', 'contributors.txt', 'LICENSE.md', 'README.txt', 'LEEME.txt', 'addon-licenses.txt',
    'Licenses/Microsoft.Web.WebView2.txt', 'Localization/locstatus.json', 'Localization/es_ES.xaml',
    'Resources/ExtensionTexts.zip', 'Resources/EmulatorSheets.zip', 'Themes/Desktop/Default/theme.yaml',
    'Themes/Desktop/Default/Images/applogo_full.png', 'Themes/Fullscreen/Default/theme.yaml',
    'Themes/Fullscreen/Default/Images/applogo_full.png']

# The .NET libraries of the program, in lib\.
LIB_FILES = ['lib/' + name for name in [
    'AngleSharp.dll', 'CommandLine.dll', 'Crc32.NET.dll', 'DiscordRPC.dll', 'Flurl.dll',
    'Hardcodet.Wpf.TaskbarNotification.dll', 'HtmlRenderer.dll', 'HtmlRenderer.WPF.dll', 'LiteDB.dll',
    'Magick.NET.Core.dll', 'Magick.NET.SystemWindowsMedia.dll', 'Magick.NET-Q8-x86.dll', 'Markdig.dll',
    'MathConverter.dll', 'Microsoft.Dynamic.dll', 'Microsoft.Practices.ServiceLocation.dll',
    'Microsoft.Scripting.dll', 'Microsoft.Scripting.Metadata.dll', 'Microsoft.Web.WebView2.Core.dll',
    'Microsoft.Web.WebView2.Wpf.dll', 'Microsoft.WindowsAPICodePack.dll',
    'Microsoft.WindowsAPICodePack.ExtendedLinguisticServices.dll', 'Microsoft.WindowsAPICodePack.Sensors.dll',
    'Microsoft.WindowsAPICodePack.Shell.dll', 'Microsoft.WindowsAPICodePack.ShellExtensions.dll',
    'Microsoft.Xaml.Behaviors.dll', 'Nett.dll', 'Newtonsoft.Json.dll', 'NLog.dll',
    'PhotoSauce.MagicScaler.dll', 'Polly.dll', 'Prism.dll', 'Prism.Wpf.dll', 'protobuf-net.dll',
    'SharpCompress.dll', 'SQLNado.dll', 'System.Buffers.dll', 'System.IO.Abstractions.dll',
    'System.Memory.dll', 'System.Numerics.Vectors.dll', 'System.Runtime.CompilerServices.Unsafe.dll',
    'System.ValueTuple.dll',
    'System.Windows.Interactivity.dll', 'VirtualizingWrapPanel.dll', 'YamlDotNet.dll']]

LIB_NAMES = {name.rsplit('/', 1)[-1].lower() for name in LIB_FILES}

PROGRAM_LANGUAGES = 37

# References that nothing in the package answers and nothing has to: Windows and .NET carry them. The last key is
# netstandard, which .NET Framework 4.7.2 and newer carry in the framework itself.
FRAMEWORK_KEYS = {'b77a5c561934e089', 'b03f5f7f11d50a3a', '31bf3856ad364e35', '7cec85d7bea7798e', 'cc7b13ffcd2ddd51'}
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


def read_file(path):
    with open(path, 'rb') as f:
        return f.read()


def archive_contents(path):
    """(manifest sha256 by entry, bytes by entry) of a resource zip, or raises ValueError."""
    with zipfile.ZipFile(path) as archive:
        try:
            comment = json.loads(archive.comment.decode('utf-8'))
            manifest = comment['files']
        except (KeyError, TypeError, ValueError) as e:
            raise ValueError(f'no manifest in the zip comment ({e})')
        contents = {}
        for info in archive.infolist():
            if info.is_dir():
                continue
            contents[info.filename.replace('\\', '/')] = archive.read(info)
    return manifest, contents


def archive_problems(folder):
    """What is wrong with the two resource zips: missing entries, changed bytes or loose copies left behind."""
    problems = []
    for relative, expected_prefix in (('Resources/ExtensionTexts.zip', 'Extensions/'),
                                      ('Resources/EmulatorSheets.zip', 'Emulation/')):
        path = os.path.join(folder, *relative.split('/'))
        if not os.path.isfile(path):
            continue
        try:
            manifest, contents = archive_contents(path)
        except (zipfile.BadZipFile, ValueError, OSError) as e:
            problems.append(f'bad resource archive: {relative} ({e})')
            continue
        for name in sorted(set(manifest) - set(contents)):
            problems.append(f'missing from {relative}: {name}')
        for name in sorted(set(contents) - set(manifest)):
            problems.append(f'not in the manifest of {relative}: {name}')
        for name in sorted(set(manifest) & set(contents)):
            if hashlib.sha256(contents[name]).hexdigest() != manifest[name]:
                problems.append(f'changed in {relative}: {name}')
            if not name.replace('\\', '/').startswith(expected_prefix):
                problems.append(f'unexpected entry in {relative}: {name}')
            loose = os.path.join(folder, *name.replace('\\', '/').split('/'))
            if os.path.isfile(loose):
                problems.append(f'loose copy of a packed file: {name}')
    return problems


def earlier_texts(against):
    """The add-on texts and emulator sheets of an earlier package."""
    found = []
    for path in files_of(against):
        if re.match(r'^Extensions/[^/]+/(Localization|SteamShared)/', path):
            found.append(path)
        elif path.startswith('Emulation/') and path.lower().endswith('.yaml'):
            found.append(path)
    return sorted(found)


def texts_preserved(folder, against):
    """Every text of the earlier package is still there, byte for byte: loose (with the same bytes) or in a zip.
    Emulator sheets compare without their line endings: a build on Windows and one on the integration server write
    the same YAML with different ones."""
    problems = []
    loose = {p.lower(): p for p in files_of(folder)}
    packed = {}
    for relative in ('Resources/ExtensionTexts.zip', 'Resources/EmulatorSheets.zip'):
        path = os.path.join(folder, *relative.split('/'))
        if os.path.isfile(path):
            try:
                _, contents = archive_contents(path)
            except (zipfile.BadZipFile, ValueError, OSError):
                continue
            for name, data in contents.items():
                normalized = hashlib.sha256(data.replace(b'\r\n', b'\n')).hexdigest()
                packed[name.replace('\\', '/').lower()] = (hashlib.sha256(data).hexdigest(), normalized)
    for old in earlier_texts(against):
        old_bytes = read_file(os.path.join(against, *old.split('/')))
        digest = hashlib.sha256(old_bytes).hexdigest()
        normalized = hashlib.sha256(old_bytes.replace(b'\r\n', b'\n')).hexdigest()
        low = old.lower()
        is_sheet = old.startswith('Emulation/')
        if low in loose:
            new_bytes = read_file(os.path.join(folder, *loose[low].split('/')))
            new_normalized = hashlib.sha256(new_bytes.replace(b'\r\n', b'\n')).hexdigest()
            if hashlib.sha256(new_bytes).hexdigest() != digest and not (is_sheet and new_normalized == normalized):
                problems.append(f'text from the earlier package changed loose: {old}')
        elif low in packed and (packed[low][0] == digest or (is_sheet and packed[low][1] == normalized)):
            continue
        elif low in packed:
            problems.append(f'text from the earlier package changed in the zip: {old}')
        else:
            problems.append(f'text from the earlier package is gone: {old}')
    return problems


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
    if (len(parts) == 1 or parts[0] == 'lib') and (name.startswith('System.') or name in ('netstandard.dll', 'Microsoft.Win32.Primitives.dll')):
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


# The two programs probe lib\ for their .NET libraries. The CLR only honors <probing> inside <assemblyBinding>:
# as a direct child of <runtime> it is silently ignored and every library in lib\ stops loading.
PROBING_CONFIGS = ['Atrio.exe.config', 'Atrio.Fullscreen.exe.config']


def probing_problems(folder):
    """What is wrong with the <probing> of the program .config files, one line each."""
    problems = []
    for name in PROBING_CONFIGS:
        path = os.path.join(folder, name)
        if not os.path.isfile(path):
            continue
        try:
            root = xml.etree.ElementTree.parse(path).getroot()
        except xml.etree.ElementTree.ParseError as e:
            problems.append(f'unreadable config: {name} ({e})')
            continue
        runtime = root.find('runtime')
        # <assemblyBinding> carries the asm.v1 namespace, so its children come back namespaced: match local names.
        def local(tag):
            return tag.rsplit('}', 1)[-1]

        children = list(runtime) if runtime is not None else []
        if any(local(a.tag) == 'probing' for a in children):
            problems.append(f'probing outside assemblyBinding, which the CLR ignores: {name}')
            continue
        probing = None
        for binding in children:
            if local(binding.tag) == 'assemblyBinding':
                probing = next((a for a in binding if local(a.tag) == 'probing'), None)
        if probing is None:
            problems.append(f'missing probing in assemblyBinding: {name}')
        elif probing.get('privatePath') != 'lib':
            problems.append(f'probing privatePath is not lib: {name}')
    return problems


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

    for path in CHROMIUM_FILES:
        if path.lower() in lower:
            problems.append(f'chromium file came back: {path}')
    for path in PROGRAM_FILES + LIB_FILES:
        need(path)

    problems += archive_problems(folder)
    problems += probing_problems(folder)

    # A .NET library in the root is in the wrong place: the .config files probe lib\ instead. Playnite.dll,
    # Playnite.SDK.dll and the native libraries stay in the root (see to_lib.py).
    for path in sorted(files):
        if '/' in path or not path.lower().endswith('.dll') or not to_lib.belongs_in_lib(path):
            continue
        if path.lower() in LIB_NAMES or assemblies.read_file(os.path.join(folder, path)) is not None:
            problems.append(f'in the root instead of lib\\: {path}')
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

    # Every library a .NET file asks for is next to it, in the program folder, in lib\ (the probing path), or
    # comes with Windows.
    top = {p.lower() for p in files if '/' not in p}
    for path in sorted(files):
        if not path.lower().endswith(('.dll', '.exe')):
            continue
        assembly = assemblies.read_file(os.path.join(folder, *path.split('/')))
        here = path[:path.rfind('/') + 1].lower()
        for name, _, token in assembly.references if assembly else []:
            wanted = name.lower() + '.dll'
            if wanted in top or here + wanted in lower or name.lower() + '.exe' in top or 'lib/' + wanted in lower:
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
    # A library that moved from the root to lib\ is explained by being there.
    allowed |= {p.lower() for p in files_of(against) if '/' not in p and 'lib/' + p.lower() in now}
    # A text or sheet that is now inside one of the resource zips is explained by the zip.
    for relative in ('Resources/ExtensionTexts.zip', 'Resources/EmulatorSheets.zip'):
        path = os.path.join(folder, *relative.split('/'))
        if os.path.isfile(path):
            try:
                _, contents = archive_contents(path)
            except (zipfile.BadZipFile, ValueError, OSError):
                continue
            allowed |= {name.replace(os.sep, '/').lower() for name in contents}
    return [f'gone for no rule: {p}' for p in sorted(files_of(against)) if p.lower() not in now | allowed]


def known_addons():
    with open(os.path.join(ROOT, 'atrio', 'addons', 'list.json'), encoding='utf-8') as f:
        return json.load(f)


# ---------------------------------------------------------------- selftest

def fake_dll(references=(), natives=(), extra=b'', name='Fake', version=(1, 0, 0, 0)):
    """The smallest .NET library there can be: it says its name, version and what it asks for and nothing else.
    A reference is (name, token) or (name, version, token)."""
    strings, blobs = bytearray(b'\0'), bytearray(b'\0')

    def string(text):
        at = len(strings)
        strings.extend(text.encode('utf-8') + b'\0')
        return at

    def blob(data):
        at = len(blobs)
        blobs.extend(bytes([len(data)]) + data)
        return at

    tables = {
        0x00: [struct.pack('<5H', 0, string(name + '.dll'), 0, 0, 0)],
        0x20: [struct.pack('<I4HIHHH', 0, version[0], version[1], version[2], version[3], 0, 0, string(name), 0)],
    }
    if natives:
        tables[0x1A] = [struct.pack('<H', string(n)) for n in natives]
    if references:
        rows = []
        for reference in references:
            if len(reference) == 3:
                ref_name, ref_version, ref_token = reference
            else:
                ref_name, ref_token = reference
                ref_version = version
            rows.append(struct.pack('<4HI4H', ref_version[0], ref_version[1], ref_version[2], ref_version[3], 0,
                                    blob(bytes.fromhex(ref_token)), string(ref_name), 0, 0))
        tables[0x23] = rows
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


FAKE_ADDONS = [{'id': i, 'name': i} for i in ('Store', 'PlayniteAchievements', 'playnite-indiegala-plugin', 'Quiet', 'Packed')]
SHARED = fake_dll(extra=b'shared', name='Shared')
OWN = 'cc7b13ffcd2ddd52'
# Like netstandard in Viveport: the add-on's copy of this one goes, and what it asks for is its own, in another version.
BRIDGE = fake_dll([('Leaf', OWN)], extra=b'bridge', name='Bridge')


GOOD_CONFIG = ('<?xml version="1.0" encoding="utf-8"?>\n<configuration><startup>'
               '<supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.7.2" /></startup>'
               '<runtime><assemblyBinding xmlns="urn:schemas-microsoft-com:asm.v1">'
               '<probing privatePath="lib" /></assemblyBinding></runtime></configuration>')
# The shape a .config had when <probing> was a direct child of <runtime>: the CLR ignores it there.
WRONG_PROBING_CONFIG = ('<?xml version="1.0" encoding="utf-8"?>\n<configuration><runtime>'
                        '<probing privatePath="lib" />'
                        '<assemblyBinding xmlns="urn:schemas-microsoft-com:asm.v1"></assemblyBinding>'
                        '</runtime></configuration>')
NO_PROBING_CONFIG = ('<?xml version="1.0" encoding="utf-8"?>\n<configuration><runtime>'
                     '<assemblyBinding xmlns="urn:schemas-microsoft-com:asm.v1"></assemblyBinding>'
                     '</runtime></configuration>')


def make_right_package(folder):
    """A package with only what has to be there, including what looks like something a rule would take."""
    for path in PROGRAM_FILES + LIB_FILES:
        write(folder, path, path)
    for name in PROBING_CONFIGS:
        write(folder, name, GOOD_CONFIG)
    for language in ('de_DE', 'fr_FR'):
        write(folder, f'Localization/{language}.xaml', texts(LanguageName=language))
    write(folder, 'lib/Shared.dll', SHARED)
    write(folder, 'lib/Other.dll', fake_dll(extra=b'one version', name='Other', version=(1, 0, 0, 0)))
    write(folder, 'lib/Bridge.dll', BRIDGE)
    write(folder, 'lib/Leaf.dll', fake_dll(extra=b'the program\'s version', name='Leaf'))
    write(folder, 'lib/LibSame.dll', fake_dll(extra=b'program copy', name='LibSame'))
    write(folder, 'lib/OtherVersion.dll', fake_dll(extra=b'program other version', name='OtherVersion'))

    for addon in FAKE_ADDONS:
        base = f"Extensions/{addon['id']}/"
        write(folder, base + 'extension.yaml', f"Id: {addon['id']}\nModule: Module.dll\nIcon: icon.png\n")
        write(folder, base + 'icon.png', 'png')
        write(folder, base + 'Module.dll', fake_dll(name='Module'))

    store = 'Extensions/Store/'
    write(folder, store + 'Module.dll', fake_dll(
        [('Asked', OWN), ('Shared', OWN), ('Other', (2, 0, 0, 0), OWN), ('Bridge', OWN),
         ('LibSame', OWN), ('OtherVersion', (2, 0, 0, 0), OWN),
         ('System.Collections', (4, 0, 11, 0), 'b03f5f7f11d50a3a'),
         ('System.ValueTuple', (4, 0, 3, 0), 'cc7b13ffcd2ddd51'),
         ('mscorlib', 'b77a5c561934e089')],
        ['nativeasked.dll'],
        extra='Loaded.By.Name'.encode('utf-16-le'), name='Module'))
    write(folder, store + 'Asked.dll', fake_dll([('AskedByAsked', OWN)], name='Asked'))
    write(folder, store + 'AskedByAsked.dll', fake_dll(extra=b'second step', name='AskedByAsked'))
    write(folder, store + 'Loaded.By.Name.dll', fake_dll(extra=b'by name', name='Loaded.By.Name'))
    write(folder, store + 'NativeAsked.dll', b'MZ native')
    write(folder, store + 'Native.Unmentioned.dll', b'MZ native, loaded by a path built at run time')
    write(folder, store + 'Other.dll', fake_dll(extra=b'another version', name='Other', version=(2, 0, 0, 0)))
    write(folder, store + 'Leaf.dll', fake_dll(extra=b'the add-on\'s version', name='Leaf', version=(2, 0, 0, 0)))
    write(folder, store + 'OtherVersion.dll', fake_dll(extra=b'addon other version', name='OtherVersion',
                                                      version=(2, 0, 0, 0)))
    # A facade as old as the one .NET Framework 4.7.2 has, but the add-on asks for a newer one: it stays.
    write(folder, store + 'System.ValueTuple.dll', fake_dll(name='System.ValueTuple', version=(4, 0, 2, 0),
                                                           extra=b'same as the framework'))
    write(folder, store + 'Settings.dll', fake_dll(extra=b'OpenExeConfiguration', name='Settings'))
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
    packed = 'Extensions/Packed/'
    write(folder, packed + 'extension.yaml', 'Id: Packed\nModule: Module.dll\nIcon: icon.png\n')
    write(folder, packed + 'icon.png', 'png')
    write(folder, packed + 'Module.dll', fake_dll())
    pack_texts.write_archive(os.path.join(folder, 'Resources', 'ExtensionTexts.zip'), {
        'Extensions/Packed/Localization/en_US.xaml': texts(Hello='Hello').encode('utf-8'),
        'Extensions/Packed/Localization/es_ES.xaml': texts(Hello='Hola').encode('utf-8'),
    })
    pack_texts.write_archive(os.path.join(folder, 'Resources', 'EmulatorSheets.zip'), {
        'Emulation/Platforms.yaml': b'- id: test\n  name: Test\n',
        'Emulation/Regions.yaml': b'- id: tst\n  name: Test\n',
        'Emulation/Emulators/Fake/emulator.yaml': b'Id: Fake\nName: Fake\n',
    })
    write_list(folder)


def add_leftovers(folder):
    """One of everything a rule takes out. Returns the paths."""
    before = set(files_of(folder))
    doc = '<?xml version="1.0"?><doc><assembly><name>Shared</name></assembly><members/></doc>'
    write(folder, 'locales/es.pak', 'pak')
    write(folder, 'Shared.xml', doc)
    write(folder, 'lib/Shared.dll.config', '<configuration/>')
    write(folder, 'Microsoft.Web.WebView2.WinForms.dll', fake_dll(extra=b'forms', name='Microsoft.Web.WebView2.WinForms'))
    write(folder, 'Playnite.Deps.dll', fake_dll(extra=b'no code', name='Playnite.Deps'))
    write(folder, 'runtimes/win-x86/native/WebView2Loader.dll', 'WebView2Loader.dll')
    store = 'Extensions/Store/'
    write(folder, store + 'Shared.dll', SHARED)
    write(folder, store + 'Bridge.dll', BRIDGE)
    write(folder, store + 'System.Collections.dll', fake_dll(name='System.Collections', version=(4, 0, 11, 0),
                                                           extra=b'from the framework'))
    write(folder, store + 'LibSame.dll', fake_dll(name='LibSame', extra=b'add-on copy'))
    write(folder, store + 'Nobody.Asks.dll', fake_dll([('Nobody.Else', OWN)], extra=b'unasked', name='Nobody.Asks'))
    write(folder, store + 'Nobody.Else.dll', fake_dll(extra=b'only asked by the unasked one', name='Nobody.Else'))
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
        expect(sample and sample.name == 'Fake' and sample.version == (1, 0, 0, 0)
               and sample.references == [('Asked', (1, 0, 0, 0), OWN)] and sample.natives == ['kernel32.dll'],
               'the reader understands a made-up library')
        expect(assemblies.read(b'MZ not really') is None, 'the reader turns down what is not .NET')

        make_right_package(folder)
        expect(not problems(), f'a right package passes: {problems()}')
        right = files_of(folder)
        planned = {os.path.relpath(p, folder).replace(os.sep, '/') for p, _ in prune.plan(folder)}
        expect('Extensions/Store/System.ValueTuple.dll' not in planned,
               'a facade newer than .NET Framework 4.7.2 keeps its library')
        expect('Extensions/Store/OtherVersion.dll' not in planned,
               'a library of another version than the program\'s stays')

        leftovers = add_leftovers(folder)
        found = problems()
        for path in leftovers:
            expect(any(p.startswith(f'came back: {path} ') for p in found), f'the check sees {path} come back')
        # Two of the leftovers are also .NET libraries in the root, which the lib\ rule says on top of the prune rule.
        expect(len(found) == len(leftovers) + 2, f'the check says nothing else: {found}')

        removed = sorted(os.path.relpath(p, folder).replace(os.sep, '/') for p, _ in prune.prune(folder))
        expect(removed == leftovers, f'the rules take exactly what was added, not {set(removed) ^ set(leftovers)}')
        write_list(folder)
        expect(set(files_of(folder)) == set(right), 'the rules leave the right package')
        expect(not os.path.exists(os.path.join(folder, 'runtimes')), 'the folders left empty go away')
        expect(not problems(), f'and it passes again: {problems()}')

        # The zip manifest: a missing entry, changed bytes or a loose copy left behind fail the check.
        texts_zip = os.path.join(folder, 'Resources', 'ExtensionTexts.zip')

        def rewrite_texts_zip(drop=None, change=None):
            with zipfile.ZipFile(texts_zip) as archive:
                comment = archive.comment
                entries = {i.filename: archive.read(i) for i in archive.infolist() if not i.is_dir()}
            if drop:
                entries.pop(drop)
            if change:
                entries[change] = entries[change] + b'x'
            with zipfile.ZipFile(texts_zip, 'w', zipfile.ZIP_DEFLATED) as archive:
                for name in sorted(entries):
                    archive.writestr(name, entries[name])
                archive.comment = comment

        old_texts_zip = read_file(texts_zip)
        rewrite_texts_zip(drop='Extensions/Packed/Localization/es_ES.xaml')
        found = problems()
        expect(any(p == 'missing from Resources/ExtensionTexts.zip: Extensions/Packed/Localization/es_ES.xaml' for p in found),
               f'a text taken out of the zip fails: {found}')
        with open(texts_zip, 'wb') as f:
            f.write(old_texts_zip)
        rewrite_texts_zip(change='Extensions/Packed/Localization/en_US.xaml')
        found = problems()
        expect(any(p == 'changed in Resources/ExtensionTexts.zip: Extensions/Packed/Localization/en_US.xaml' for p in found),
               f'changed bytes in the zip fail: {found}')
        with open(texts_zip, 'wb') as f:
            f.write(old_texts_zip)
        write(folder, 'Extensions/Packed/Localization/en_US.xaml', texts(Hello='Hello'))
        found = problems()
        expect('loose copy of a packed file: Extensions/Packed/Localization/en_US.xaml' in found,
               f'a loose copy of a packed text fails: {found}')
        os.remove(os.path.join(folder, 'Extensions', 'Packed', 'Localization', 'en_US.xaml'))
        os.rmdir(os.path.join(folder, 'Extensions', 'Packed', 'Localization'))
        write_list(folder)
        expect(not problems(), f'and it passes with the zips right: {problems()}')

        # A library another file of the add-on loads by its file name stays, even if Windows carries it.
        store = 'Extensions/Store/'
        write(folder, store + 'System.Collections.dll', fake_dll(name='System.Collections', version=(4, 0, 11, 0),
                                                               extra=b'loaded by its file name'))
        write(folder, store + 'ByPath.dll', fake_dll(name='ByPath',
                                                    extra='System.Collections.dll'.encode('utf-16-le')))
        write_list(folder)
        planned = {os.path.relpath(p, folder).replace(os.sep, '/') for p, _ in prune.plan(folder)}
        expect('Extensions/Store/System.Collections.dll' not in planned,
               'a library another file loads by its file name stays')
        for path in ('Extensions/Store/System.Collections.dll', 'Extensions/Store/ByPath.dll'):
            os.remove(os.path.join(folder, *path.split('/')))
        write_list(folder)
        expect(not problems(), f'and it passes after the by-name test: {problems()}')

        # A .NET library back in the root fails the check; moving it to lib\ as to_lib.py does makes it pass.
        write(folder, 'Extra.dll', fake_dll(extra=b'back in the root', name='Extra'))
        write_list(folder)
        expect(problems() == ['in the root instead of lib\\: Extra.dll'], f'a library in the root: {problems()}')
        to_lib.move(folder)
        expect(not os.path.exists(os.path.join(folder, 'Extra.dll'))
               and os.path.isfile(os.path.join(folder, 'lib', 'Extra.dll')), 'the library moved to lib\\')
        write_list(folder)
        expect(not problems(), f'and it passes from lib\\: {problems()}')

        # <probing> only works inside <assemblyBinding>: as a direct child of <runtime> the CLR ignores it,
        # and without it the libraries in lib\ never load. Each bad shape fails on its own.
        write(folder, 'Atrio.exe.config', WRONG_PROBING_CONFIG)
        expect(problems() == ['probing outside assemblyBinding, which the CLR ignores: Atrio.exe.config'],
               f'probing as a child of runtime fails: {problems()}')
        write(folder, 'Atrio.Fullscreen.exe.config', NO_PROBING_CONFIG)
        expect(problems() == ['probing outside assemblyBinding, which the CLR ignores: Atrio.exe.config',
                              'missing probing in assemblyBinding: Atrio.Fullscreen.exe.config'],
               f'missing probing fails too: {problems()}')
        for name in PROBING_CONFIGS:
            write(folder, name, GOOD_CONFIG)
        expect(not problems(), f'and it passes with probing nested in the two: {problems()}')

        # A file of the old Chromium browser back in the package fails the check by name.
        write(folder, 'libcef.dll', 'chromium')
        write_list(folder)
        expect(any(p == 'chromium file came back: libcef.dll' for p in problems()),
               f'a chromium file coming back fails: {problems()}')
        os.remove(os.path.join(folder, 'libcef.dll'))
        write_list(folder)
        expect(not problems(), f'and it passes without it: {problems()}')

        # An add-on with an empty en_US.xaml and nothing else loses both the file and the folder.
        write(folder, 'Extensions/Quiet/Localization/es_es.xaml', texts(Only=''))
        gone = [os.path.relpath(p, folder).replace(os.sep, '/') for p, _ in prune.plan(folder)]
        expect([g.lower() for g in sorted(gone)] == ['extensions/quiet/localization/en_us.xaml',
                                                     'extensions/quiet/localization/es_es.xaml'],
               f'an empty English file goes only when it is alone: {gone}')
        write(folder, 'Extensions/Quiet/Localization/es_es.xaml', texts(Only='Solo'))

        missing = ['Atrio.exe', 'Atrio.Fullscreen.exe', 'WebView2Loader.dll', 'lib/System.IO.Abstractions.dll',
                   'Localization/fr_FR.xaml', 'Extensions/Store/extension.yaml', 'Extensions/Store/Module.dll',
                   'Extensions/Store/icon.png', 'Extensions/Store/Localization/en_US.xaml', 'lib/Shared.dll',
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
            write(earlier, 'Moved.dll', fake_dll(extra=b'was in the root', name='Moved'))
            write(folder, 'lib/Moved.dll', fake_dll(extra=b'was in the root', name='Moved'))
            expect(unexplained(folder, earlier) == ['gone for no rule: Themes/Desktop/Default/Views/Main.xaml'],
                   f'a library that moved to lib\\ is explained: {unexplained(folder, earlier)}')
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
        problems += texts_preserved(folder, options['against'])
    for problem in problems:
        print(problem)
    print(f'FAILED: {len(problems)} problems' if problems else 'RIGHT')
    return 1 if problems else 0


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
