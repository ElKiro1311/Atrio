"""Packs the texts of the add-ons that come with Atrio and the emulator sheets into two zips in Resources\\.

build.ps1 runs it after prune.py. The loose copies are removed from the built folder once they are inside a zip;
the ones an add-on opens for itself stay loose, because nothing tells Atrio about those reads:

 - PlayniteAchievements walks its whole Localization folder (tags in every language).
 - playnite-indiegala-plugin opens Localization/Common/<language>.xaml by itself.
 - The settings views of ATLauncherInstanceImporter, FanaticalLibrary, RiotGamesLibrary and RobotCacheLibrary
   merge Localization/en_US.xaml through XAML (Source="Localization/en_US.xaml" in the compiled BAML).
 - SteamLibrary_Builtin and Universal_Steam_Metadata read SteamShared/TagCategories and SteamShared/TagLocalization
   from their own folders.

Each zip carries the sha256 of every entry in its comment; check_package.py checks it against the package.

  pack_texts.py <built folder>
"""
import hashlib
import json
import os
import sys
import zipfile

TEXTS_ZIP = 'ExtensionTexts.zip'
SHEETS_ZIP = 'EmulatorSheets.zip'

# Add-on folder -> what stays loose under Localization: '' is all of it, 'Common/' a subfolder, 'en_US.xaml' one file.
LEAVE_LOOSE_LOCALIZATION = {
    'PlayniteAchievements': '',
    'playnite-indiegala-plugin': 'Common/',
    'ATLauncherInstanceImporter_40e56f44-4955-40ec-9bf3-682c4007e55b': 'en_US.xaml',
    'FanaticalLibrary_ef17cc27-95d4-45e7-bd49-214ba2e5f4b2': 'en_US.xaml',
    'RiotGamesLibrary_91d13c6f-63d3-42ed-a100-6f811a8387ea': 'en_US.xaml',
    'RobotCacheLibrary_4de579c6-7179-4229-b776-7a3a9e902052': 'en_US.xaml',
}

# Add-on folder -> all its SteamShared files stay loose.
LEAVE_LOOSE_STEAM_SHARED = {
    'SteamLibrary_Builtin': '',
    'Universal_Steam_Metadata': '',
}


def leaves_loose(addon, subpath):
    """Whether this text of the add-on stays loose, subpath with / and relative to Localization or SteamShared."""
    rule = LEAVE_LOOSE_LOCALIZATION.get(addon)
    if rule is not None:
        if rule == '':
            return True
        if rule.endswith('/'):
            return subpath.startswith(rule)
        return subpath == rule
    return False


def leaves_loose_steam(addon):
    return addon in LEAVE_LOOSE_STEAM_SHARED


def write_archive(zip_path, entries):
    """Writes {entry name: bytes} sorted into a normal zip and puts their sha256 in the zip comment."""
    os.makedirs(os.path.dirname(zip_path), exist_ok=True)
    if os.path.exists(zip_path):
        os.remove(zip_path)
    manifest = {}
    with zipfile.ZipFile(zip_path, 'w', zipfile.ZIP_DEFLATED) as archive:
        for name in sorted(entries):
            data = entries[name]
            archive.writestr(name, data)
            manifest[name] = hashlib.sha256(data).hexdigest()
        comment = json.dumps({'files': manifest}, sort_keys=True, separators=(',', ':')).encode('utf-8')
        archive.comment = comment
    return manifest


def collect(folder):
    """[(zip name, loose path), ...] for the texts and for the sheets."""
    texts = []
    extensions = os.path.join(folder, 'Extensions')
    if os.path.isdir(extensions):
        for addon in sorted(os.listdir(extensions)):
            addon_dir = os.path.join(extensions, addon)
            if not os.path.isdir(addon_dir):
                continue
            for kind in ('Localization', 'SteamShared'):
                base = os.path.join(addon_dir, kind)
                if not os.path.isdir(base):
                    continue
                for current, _, names in os.walk(base):
                    for name in sorted(names):
                        path = os.path.join(current, name)
                        sub = os.path.relpath(path, base).replace(os.sep, '/')
                        if kind == 'Localization' and leaves_loose(addon, sub):
                            continue
                        if kind == 'SteamShared' and leaves_loose_steam(addon):
                            continue
                        name_in_zip = f'Extensions/{addon}/{kind}/{sub}'
                        texts.append((name_in_zip, path))

    sheets = []
    emulation = os.path.join(folder, 'Emulation')
    for current, _, names in os.walk(emulation):
        for name in sorted(names):
            if not name.lower().endswith('.yaml'):
                continue
            path = os.path.join(current, name)
            name_in_zip = os.path.relpath(path, folder).replace(os.sep, '/')
            sheets.append((name_in_zip, path))
    return sorted(texts), sorted(sheets)


def remove_packed(folder, entries):
    """Removes the loose copies and the folders they leave empty."""
    top = os.path.normcase(os.path.abspath(folder))
    parents = set()
    for _, path in entries:
        os.remove(path)
        parents.add(os.path.dirname(path))
    for parent in sorted(parents, key=len, reverse=True):
        while os.path.normcase(os.path.abspath(parent)) != top and os.path.isdir(parent) and not os.listdir(parent):
            os.rmdir(parent)
            parent = os.path.dirname(parent)


def pack(folder):
    folder = os.path.abspath(folder)
    texts, sheets = collect(folder)
    resources = os.path.join(folder, 'Resources')
    texts_zip = os.path.join(resources, TEXTS_ZIP)
    sheets_zip = os.path.join(resources, SHEETS_ZIP)

    text_bytes = {}
    for name, path in texts:
        with open(path, 'rb') as f:
            text_bytes[name] = f.read()
    sheet_bytes = {}
    for name, path in sheets:
        with open(path, 'rb') as f:
            sheet_bytes[name] = f.read()

    write_archive(texts_zip, text_bytes)
    write_archive(sheets_zip, sheet_bytes)
    remove_packed(folder, texts + sheets)

    print(f'packed: {len(texts):4} add-on texts ({sum(len(v) for v in text_bytes.values()) / 1e6:6.1f} MB) -> '
          f'Resources\\{TEXTS_ZIP} ({os.path.getsize(texts_zip) / 1e6:5.1f} MB)')
    print(f'packed: {len(sheets):4} emulator sheets ({sum(len(v) for v in sheet_bytes.values()) / 1e6:6.1f} MB) -> '
          f'Resources\\{SHEETS_ZIP} ({os.path.getsize(sheets_zip) / 1e6:5.1f} MB)')
    return texts, sheets


if __name__ == '__main__':
    if len(sys.argv) != 2 or not os.path.isdir(sys.argv[1]):
        raise SystemExit(__doc__)
    pack(sys.argv[1])
