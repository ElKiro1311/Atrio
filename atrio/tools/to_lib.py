"""Moves the .NET libraries of a built Atrio folder from its root to lib, which the <probing privatePath="lib"/>
element of the three program .config files looks into. build.ps1 runs it after prune.py and before listing the files
of the package, so atrio-archivos.txt says where everything ended up.

  to_lib.py <folder>          moves them and says how many
  to_lib.py --list <folder>   only says what it would move

What stays in the root: the programs and their .config, Playnite.dll and Playnite.SDK.dll (add-ons and themes look
for them there), everything of CefSharp (the browser subprocess expects it next to libcef.dll) and the native
libraries, which .NET probing does not reach and which the root still serves through the usual Windows search.
"""
import os
import shutil
import sys

import assemblies

# The .NET libraries that stay in the root, lower case. CefSharp is matched by prefix below.
STAYS = {'playnite.dll', 'playnite.sdk.dll'}


def belongs_in_lib(name):
    """Whether a file named name, alone in the root of the folder, is a .NET library that goes to lib\\."""
    low = name.lower()
    return low.endswith('.dll') and low not in STAYS and not low.startswith('cefsharp.')


def plan(folder):
    """[(path, path in lib\\)] of what moves, without touching anything. Only real .NET libraries move: a native
    library, or a file that is not a library at all, stays where it is."""
    found = []
    if not os.path.isdir(folder):
        return found
    for name in sorted(os.listdir(folder)):
        path = os.path.join(folder, name)
        if not os.path.isfile(path) or not belongs_in_lib(name):
            continue
        if assemblies.read_file(path) is None:
            continue
        found.append((path, os.path.join(folder, 'lib', name)))
    return found


def move(folder):
    """Moves what plan() finds into lib\\, which it creates when there is something to put in it."""
    moved = plan(folder)
    if moved:
        os.makedirs(os.path.join(folder, 'lib'), exist_ok=True)
    for source, target in moved:
        shutil.move(source, target)
    print(f'libraries in lib\\: {len(moved)}')
    return moved


if __name__ == '__main__':
    arguments = [a for a in sys.argv[1:] if a != '--list']
    if len(arguments) != 1 or not os.path.isdir(arguments[0]):
        raise SystemExit(__doc__)
    if '--list' in sys.argv:
        for source, target in plan(arguments[0]):
            print(f'{os.path.relpath(source, arguments[0])}\t{os.path.relpath(target, arguments[0])}')
    else:
        move(arguments[0])
