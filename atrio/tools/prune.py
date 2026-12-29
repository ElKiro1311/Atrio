"""Takes out of a built Atrio folder what nothing reads. build.ps1 runs it on the package before listing its files.

  prune.py <folder>          removes it and says how much each rule took
  prune.py --list <folder>   only says what it would remove, file by file

Every rule looks at what a file holds, so it still holds when an add-on is updated: if a new version starts to need
something, that file stays. Names are written down only where the content can't tell, each with its reason.
"""
import hashlib
import os
import re
import sys
import xml.etree.ElementTree as ElementTree

import assemblies

# Libraries of the program folder that Atrio doesn't use. They are named because the rule "nothing in the package asks
# for it" would also take libraries that add-ons from other people may take from there. One stays anyway the moment
# something in the package references it.
LEFTOVERS = {
    'Microsoft.Web.WebView2.WinForms.dll': 'the WebView2 control for Windows Forms; Atrio shows the WPF one',
    'Microsoft.VisualStudio.CodeCoverage.Shim.dll': 'test coverage hook that the DynamicLanguageRuntime package drags in',
    'Playnite.Deps.dll': 'an assembly without any code',
}

# The assemblies .NET Framework 4.7.2 answers for .NET Standard from its own installation: the Facades folder of its
# reference assemblies, plus the three System.* libraries there that .NET Standard forwards to as facades, with the
# assembly version each carries. Windows loads these itself, before looking in an add-on's folder. An add-on that
# references a version newer than the table keeps its copy.
FRAMEWORK_FACADES = {
    'Microsoft.Win32.Primitives': (4, 0, 3, 0),
    'System.AppContext': (4, 1, 2, 0),
    'System.Collections': (4, 0, 11, 0),
    'System.Collections.Concurrent': (4, 0, 11, 0),
    'System.Collections.NonGeneric': (4, 0, 3, 0),
    'System.Collections.Specialized': (4, 0, 3, 0),
    'System.ComponentModel': (4, 0, 1, 0),
    'System.ComponentModel.Annotations': (4, 0, 10, 0),
    'System.ComponentModel.EventBasedAsync': (4, 0, 11, 0),
    'System.ComponentModel.Primitives': (4, 1, 2, 0),
    'System.ComponentModel.TypeConverter': (4, 1, 2, 0),
    'System.Console': (4, 0, 2, 0),
    'System.Data.Common': (4, 2, 0, 0),
    'System.Diagnostics.Contracts': (4, 0, 1, 0),
    'System.Diagnostics.Debug': (4, 0, 11, 0),
    'System.Diagnostics.FileVersionInfo': (4, 0, 2, 0),
    'System.Diagnostics.Process': (4, 1, 2, 0),
    'System.Diagnostics.StackTrace': (4, 1, 0, 0),
    'System.Diagnostics.TextWriterTraceListener': (4, 0, 2, 0),
    'System.Diagnostics.Tools': (4, 0, 1, 0),
    'System.Diagnostics.TraceSource': (4, 0, 2, 0),
    'System.Diagnostics.Tracing': (4, 2, 0, 0),
    'System.Drawing.Primitives': (4, 0, 2, 0),
    'System.Dynamic.Runtime': (4, 0, 11, 0),
    'System.Globalization': (4, 0, 11, 0),
    'System.Globalization.Calendars': (4, 0, 3, 0),
    'System.Globalization.Extensions': (4, 1, 0, 0),
    'System.IO': (4, 1, 2, 0),
    'System.IO.Compression': (4, 2, 0, 0),
    'System.IO.Compression.ZipFile': (4, 0, 3, 0),
    'System.IO.FileSystem': (4, 0, 3, 0),
    'System.IO.FileSystem.DriveInfo': (4, 0, 2, 0),
    'System.IO.FileSystem.Primitives': (4, 0, 3, 0),
    'System.IO.FileSystem.Watcher': (4, 0, 2, 0),
    'System.IO.IsolatedStorage': (4, 0, 2, 0),
    'System.IO.MemoryMappedFiles': (4, 0, 2, 0),
    'System.IO.Pipes': (4, 0, 2, 0),
    'System.IO.UnmanagedMemoryStream': (4, 0, 3, 0),
    'System.Linq': (4, 1, 2, 0),
    'System.Linq.Expressions': (4, 1, 2, 0),
    'System.Linq.Parallel': (4, 0, 1, 0),
    'System.Linq.Queryable': (4, 0, 1, 0),
    'System.Net.Http': (4, 2, 0, 0),
    'System.Net.Http.Rtc': (4, 0, 0, 0),
    'System.Net.NameResolution': (4, 0, 2, 0),
    'System.Net.NetworkInformation': (4, 1, 2, 0),
    'System.Net.Ping': (4, 0, 2, 0),
    'System.Net.Primitives': (4, 0, 11, 0),
    'System.Net.Requests': (4, 0, 11, 0),
    'System.Net.Security': (4, 0, 2, 0),
    'System.Net.Sockets': (4, 2, 0, 0),
    'System.Net.WebHeaderCollection': (4, 0, 1, 0),
    'System.Net.WebSockets': (4, 0, 2, 0),
    'System.Net.WebSockets.Client': (4, 0, 2, 0),
    'System.ObjectModel': (4, 0, 11, 0),
    'System.Reflection': (4, 1, 2, 0),
    'System.Reflection.Emit': (4, 0, 0, 0),
    'System.Reflection.Emit.ILGeneration': (4, 0, 0, 0),
    'System.Reflection.Emit.Lightweight': (4, 0, 0, 0),
    'System.Reflection.Extensions': (4, 0, 1, 0),
    'System.Reflection.Primitives': (4, 0, 1, 0),
    'System.Resources.Reader': (4, 0, 2, 0),
    'System.Resources.ResourceManager': (4, 0, 1, 0),
    'System.Resources.Writer': (4, 0, 2, 0),
    'System.Runtime': (4, 1, 2, 0),
    'System.Runtime.CompilerServices.VisualC': (4, 0, 2, 0),
    'System.Runtime.Extensions': (4, 1, 2, 0),
    'System.Runtime.Handles': (4, 0, 1, 0),
    'System.Runtime.InteropServices': (4, 1, 2, 0),
    'System.Runtime.InteropServices.RuntimeInformation': (4, 0, 2, 0),
    'System.Runtime.InteropServices.WindowsRuntime': (4, 0, 0, 0),
    'System.Runtime.Numerics': (4, 0, 1, 0),
    'System.Runtime.Serialization.Formatters': (4, 0, 2, 0),
    'System.Runtime.Serialization.Json': (4, 0, 1, 0),
    'System.Runtime.Serialization.Primitives': (4, 2, 0, 0),
    'System.Runtime.Serialization.Xml': (4, 1, 3, 0),
    'System.Security.Claims': (4, 0, 3, 0),
    'System.Security.Cryptography.Algorithms': (4, 3, 0, 0),
    'System.Security.Cryptography.Csp': (4, 0, 2, 0),
    'System.Security.Cryptography.Encoding': (4, 0, 2, 0),
    'System.Security.Cryptography.Primitives': (4, 0, 2, 0),
    'System.Security.Cryptography.X509Certificates': (4, 1, 2, 0),
    'System.Security.Principal': (4, 0, 1, 0),
    'System.Security.SecureString': (4, 1, 0, 0),
    'System.ServiceModel.Duplex': (4, 0, 0, 0),
    'System.ServiceModel.Http': (4, 0, 10, 0),
    'System.ServiceModel.NetTcp': (4, 0, 0, 0),
    'System.ServiceModel.Primitives': (4, 0, 0, 0),
    'System.ServiceModel.Security': (4, 0, 0, 0),
    'System.Text.Encoding': (4, 0, 11, 0),
    'System.Text.Encoding.Extensions': (4, 0, 11, 0),
    'System.Text.RegularExpressions': (4, 1, 1, 0),
    'System.Threading': (4, 0, 11, 0),
    'System.Threading.Overlapped': (4, 1, 0, 0),
    'System.Threading.Tasks': (4, 0, 11, 0),
    'System.Threading.Tasks.Parallel': (4, 0, 1, 0),
    'System.Threading.Thread': (4, 0, 2, 0),
    'System.Threading.ThreadPool': (4, 0, 12, 0),
    'System.Threading.Timer': (4, 0, 1, 0),
    'System.ValueTuple': (4, 0, 2, 0),
    'System.Xml.ReaderWriter': (4, 1, 1, 0),
    'System.Xml.XDocument': (4, 0, 11, 0),
    'System.Xml.XPath': (4, 0, 3, 0),
    'System.Xml.XPath.XDocument': (4, 1, 0, 0),
    'System.Xml.XmlDocument': (4, 0, 3, 0),
    'System.Xml.XmlSerializer': (4, 0, 11, 0),
    'netstandard': (2, 0, 0, 0),
}
# Assembly names compare without capitals, as Windows does.
FRAMEWORK_FACADES = {name.lower(): version for name, version in FRAMEWORK_FACADES.items()}

# Windows describes its own API under System32\WinMetadata, and that is what .NET binds to. build.ps1 already leaves
# the copy of the program folder out; Xbox brings another one.
WINDOWS_METADATA = 'Windows.winmd'

# Add-ons that read every text file they have, not only the one of the chosen language: PlayniteAchievements goes
# through all of them to recognize the tags it created, in whatever language it created them.
READS_EVERY_LANGUAGE = {'PlayniteAchievements'}

_XAML = '{http://schemas.microsoft.com/winfx/2006/xaml}'
_PRESERVE = '{http://www.w3.org/XML/1998/namespace}space'


def _bytes(path):
    with open(path, 'rb') as f:
        return f.read()


def _hash(path):
    return hashlib.sha256(_bytes(path)).digest()


def _files(folder):
    for current, _, names in os.walk(folder):
        for name in names:
            yield os.path.join(current, name)


# ---------------------------------------------------------------- what a file is

def is_api_documentation(path):
    """The .xml a library ships for whoever programs against it. Nothing reads it when the program runs."""
    try:
        root = ElementTree.parse(path).getroot()
    except ElementTree.ParseError:
        return False
    return root.tag == 'doc' and root.find('assembly') is not None


def is_unread_library_config(path):
    """.NET only reads the configuration of the program. X.dll.config counts only if X.dll opens it itself."""
    library = path[:-len('.config')]
    if not os.path.isfile(library):
        return False
    data = _bytes(library)
    return b'OpenExeConfiguration' not in data and b'OpenMappedExeConfiguration' not in data


def is_catalogue_sheet(path):
    """The entry or installer manifest of the public add-on database. Atrio reads extension.yaml, never these."""
    if os.path.basename(path).lower() == 'extension.yaml':
        return False
    return re.search(rb'^(\xef\xbb\xbf)?AddonId:', _bytes(path), re.M) is not None


def read_strings(path):
    """{key: (text, keeps spaces)} of a text file as Localization.LoadAddonLocalization loads it, or None if it can't
    be told apart for sure (it doesn't parse, repeats a key or merges other dictionaries)."""
    try:
        root = ElementTree.parse(path).getroot()
    except ElementTree.ParseError:
        return None
    strings = {}
    for element in root:
        if 'ResourceDictionary.' in element.tag:
            return None
        if element.tag.rsplit('}', 1)[-1] != 'String':
            continue
        key = element.get(_XAML + 'Key')
        if key is None or key in strings:
            return None
        keeps = element.get(_PRESERVE, root.get(_PRESERVE)) == 'preserve'
        text = element.text or ''
        # Without xml:space="preserve", XAML leaves nothing of a text that is only blanks.
        strings[key] = ('' if not keeps and not text.strip(' \t\r\n') else text, keeps)
    return strings


def offered_languages(folder):
    """The languages Atrio can be set to, as Localization.GetLanguagesFromFolder lists them, plus English."""
    path = os.path.join(folder, 'Localization')
    names = os.listdir(path) if os.path.isdir(path) else []
    return {'en_US'} | {n[:-5] for n in names if n.lower().endswith('.xaml') and re.search(r'[a-zA-Z]+_[a-zA-Z]+', n)}


def names_library(data, stem):
    """Whether these bytes write the name of a library: how code that loads one by name, XAML or BAML would."""
    low = data.lower()
    for encoding, width in (('utf-8', 1), ('utf-16-le', 2)):
        wanted = stem.lower().encode(encoding)
        at = low.find(wanted)
        while at >= 0:
            tail = low[at + len(wanted):at + len(wanted) + 4 * width].decode(encoding, 'replace')
            # "Name", "Name,", "Name;component" and "Name.dll" name it; "Name.Something" and "Name2" don't.
            if not tail or not (tail[0].isalnum() or tail[0] == '_') and (tail[0] != '.' or tail[1:4] == 'dll'):
                return True
            at = low.find(wanted, at + 1)
    return False


# ---------------------------------------------------------------- the rules

def _program(folder):
    """(path, rule) of what goes from everything outside Extensions."""
    locales = os.path.join(folder, 'locales')
    if os.path.isdir(locales):
        # A Chromium locales folder should not be there at all any more; if one comes back, only its en-US stays out of this rule.
        for name in os.listdir(locales):
            if name.endswith('.pak') and not name.startswith('en-US'):
                yield os.path.join(locales, name), 'Chromium languages'

    referenced = set()
    if any(os.path.isfile(os.path.join(folder, n)) for n in LEFTOVERS):
        for path in _files(folder):
            if path.lower().endswith(('.dll', '.exe')):
                assembly = assemblies.read_file(path)
                if assembly:
                    referenced |= {name.lower() + '.dll' for name, _, _ in assembly.references}
    for name in LEFTOVERS:
        path = os.path.join(folder, name)
        if os.path.isfile(path) and name.lower() not in referenced:
            yield path, 'libraries nothing uses'

    runtimes = os.path.join(folder, 'runtimes')
    for path in _files(runtimes):
        top = os.path.join(folder, os.path.basename(path))
        if os.path.isfile(top) and _hash(top) == _hash(path):
            yield path, 'repeated under runtimes'


def _unasked(addon, shared):
    """The .NET libraries of an add-on that its module doesn't reach: neither referenced nor named, step by step.
    shared is {name: path} of the libraries of the program folder, which the way there can also go through."""
    manifest = os.path.join(addon, 'extension.yaml')
    if not os.path.isfile(manifest):
        return []
    module = re.search(r'^Module:[ \t]*(.+?)\s*$', _bytes(manifest).decode('utf-8-sig'), re.M)
    libraries = {n.lower(): os.path.join(addon, n) for n in os.listdir(addon) if n.lower().endswith('.dll')}
    if not module or module.group(1).lower() not in libraries:
        return []

    # Besides the libraries, the manifests, styles and settings of the add-on can name one.
    others = [p for p in _files(addon)
              if p.lower().endswith(('.yaml', '.xaml', '.json', '.cfg', '.ps1', '.psm1', '.psd1', '.txt'))
              and os.path.basename(os.path.dirname(p)) != 'Localization']
    needed = {module.group(1).lower()}
    pending = [libraries[module.group(1).lower()]] + others
    through = set()
    while pending:
        data = _bytes(pending.pop())
        assembly = assemblies.read(data)
        asked = set()
        if assembly:
            asked = {name.lower() + '.dll' for name, _, _ in assembly.references}
            asked |= {n.lower() for n in assembly.natives} | {n.lower() + '.dll' for n in assembly.natives}
        for low, path in libraries.items():
            if low not in needed and (low in asked or names_library(data, low[:-4])):
                needed.add(low)
                pending.append(path)
        # A library taken from the program folder can ask for one that only the add-on has, or has in another version.
        for low in asked & shared.keys() - through:
            through.add(low)
            pending.append(shared[low])

    # A native library can be loaded by its path, which nothing has to write down: only .NET ones are judged.
    return [path for low, path in libraries.items() if low not in needed and assemblies.read_file(path)]


def _repeated(addon, root_hashes):
    """The .NET libraries of an add-on that are byte for byte in the program folder, where .NET looks first."""
    own = {n.lower(): os.path.join(addon, n) for n in os.listdir(addon) if n.lower().endswith('.dll')}
    same = {low: path for low, path in own.items() if root_hashes.get(low) == _hash(path) and assemblies.read_file(path)}
    if not same:
        return []
    # One that another file of the add-on loads by its file name has to be where it is looked for.
    contents = {low: _bytes(path).lower() for low, path in own.items()}
    return [path for low, path in same.items()
            if not any(other != low and low.encode('utf-16-le') in data for other, data in contents.items())]


def _provided_elsewhere(addon, shared_versions):
    """(path, rule) of the .NET libraries of an add-on that the program already provides with the version the add-on
    looks for: the ones .NET Framework 4.7.2 carries in Windows, and the ones in the program folder (lib\\ in the
    built package, which the .config files probe). A reference to a newer version than the one Windows carries keeps
    the add-on's copy; so does a library the program has in another version, and another file of the add-on that
    loads it by its file name."""
    own = {n.lower(): os.path.join(addon, n) for n in os.listdir(addon) if n.lower().endswith('.dll')}
    info = {}
    for low, path in own.items():
        assembly = assemblies.read_file(path)
        if assembly and assembly.name:
            info[low] = (path, assembly)
    if not info:
        return []
    contents = {low: _bytes(path).lower() for low, path in own.items()}
    asked = {}
    for _, assembly in info.values():
        for name, version, _ in assembly.references:
            low_name = name.lower()
            if version > asked.get(low_name, (0, 0, 0, 0)):
                asked[low_name] = version
    found = []
    for low, (path, assembly) in sorted(info.items()):
        if any(other != low and low.encode('utf-16-le') in data for other, data in contents.items()):
            continue
        name = assembly.name.lower()
        version = assembly.version
        wanted = asked.get(name, (0, 0, 0, 0))
        framework = FRAMEWORK_FACADES.get(name)
        if framework and version <= framework and wanted <= framework:
            found.append((path, 'libraries .NET Framework 4.7.2 provides'))
            continue
        provided = shared_versions.get(name)
        if provided and version == provided and wanted <= provided:
            found.append((path, 'libraries the program already has'))
    return found


def _texts(addon, offered):
    """(path, rule) of the text files of an add-on that change nothing on screen."""
    texts = os.path.join(addon, 'Localization')
    source = os.path.join(texts, 'en_US.xaml')
    english = read_strings(source) if os.path.isfile(source) else None
    if english is None:
        return
    # Windows finds a file whatever its capitals, so languages are compared without them.
    offered = {language.lower() for language in offered}
    others = [p for p in _files(texts)
              if p.lower().endswith('.xaml') and os.path.normcase(p).lower() != os.path.normcase(source).lower()]
    gone = 0
    for path in others:
        language = os.path.basename(path)[:-len('.xaml')]
        if language.lower() == 'en_us' and os.path.dirname(path) != texts:
            continue
        rule = None
        if language.lower() not in offered and os.path.basename(addon) not in READS_EVERY_LANGUAGE:
            rule = 'texts of languages Atrio does not offer'
        # In a subfolder the add-on loads the file by itself, without English underneath (Indiegala does).
        elif os.path.dirname(path) == texts:
            strings = read_strings(path)
            if strings is None:
                continue
            written = {key: value for key, value in strings.items() if value[0]}
            if not written:
                rule = 'empty texts'
            elif all(english.get(key) == value for key, value in written.items()):
                rule = 'texts equal to English'
        if rule:
            gone += 1
            yield path, rule
    # Without en_US.xaml the program loads no language of the add-on, so it goes only when it is empty and alone.
    if gone == len(others) and not any(value[0] for value in english.values()):
        yield source, 'empty texts'


def plan(folder):
    """[(path, rule)] of everything that goes from a built folder, without touching it."""
    found = dict(_program(folder))

    shared = {n.lower(): os.path.join(folder, n) for n in os.listdir(folder)
              if n.lower().endswith('.dll') and os.path.join(folder, n) not in found}
    # The libraries of the program may already live in lib\ (to_lib.py moves them there after this runs in the build).
    lib = os.path.join(folder, 'lib')
    if os.path.isdir(lib):
        shared.update({n.lower(): os.path.join(lib, n) for n in os.listdir(lib) if n.lower().endswith('.dll')})
    root_hashes = {name: _hash(path) for name, path in shared.items()}
    shared_versions = {}
    for path in shared.values():
        assembly = assemblies.read_file(path)
        if assembly and assembly.name:
            name = assembly.name.lower()
            shared_versions[name] = max(shared_versions.get(name, (0, 0, 0, 0)), assembly.version)

    for path in _files(folder):
        low = path.lower()
        if low.endswith('.xml') and is_api_documentation(path):
            found[path] = 'documentation for programmers'
        elif low.endswith('.dll.config') and is_unread_library_config(path):
            found[path] = 'configuration .NET never reads'

    offered = offered_languages(folder)
    extensions = os.path.join(folder, 'Extensions')
    for name in sorted(os.listdir(extensions)) if os.path.isdir(extensions) else []:
        addon = os.path.join(extensions, name)
        for path in _files(addon):
            if path.lower().endswith('.yaml') and is_catalogue_sheet(path):
                found[path] = 'add-on database sheets'
            elif os.path.basename(path) == WINDOWS_METADATA:
                found[path] = 'Windows metadata'
        for path in _repeated(addon, root_hashes):
            found.setdefault(path, 'libraries repeated from the program folder')
        for path, rule in _provided_elsewhere(addon, shared_versions):
            found.setdefault(path, rule)
        for path in _unasked(addon, shared):
            found.setdefault(path, 'libraries their add-on does not ask for')
        for path, rule in _texts(addon, offered):
            found.setdefault(path, rule)

    return sorted(found.items())


def prune(folder):
    """Removes what plan() finds, and the folders that are left empty by it."""
    removed = plan(folder)
    totals = {}
    parents = set()
    for path, rule in removed:
        count, size = totals.get(rule, (0, 0))
        totals[rule] = (count + 1, size + os.path.getsize(path))
        os.remove(path)
        parents.add(os.path.dirname(path))
    top = os.path.normcase(os.path.abspath(folder))
    for parent in sorted(parents, key=len, reverse=True):
        while os.path.normcase(os.path.abspath(parent)) != top and os.path.isdir(parent) and not os.listdir(parent):
            os.rmdir(parent)
            parent = os.path.dirname(parent)
    for rule, (count, size) in sorted(totals.items()):
        print(f'left out: {count:4} files {size / 1e6:6.1f} MB  {rule}')
    print(f'left out: {len(removed):4} files in all')
    return removed


if __name__ == '__main__':
    arguments = [a for a in sys.argv[1:] if a != '--list']
    if len(arguments) != 1 or not os.path.isdir(arguments[0]):
        raise SystemExit(__doc__)
    if '--list' in sys.argv:
        for path, rule in plan(arguments[0]):
            print(f'{os.path.relpath(path, arguments[0])}\t{rule}')
    else:
        prune(arguments[0])
