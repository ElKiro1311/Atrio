"""Reads what a .NET file says about itself: its name and version, whether it is .NET at all, and which assemblies
(with their versions) and native libraries it asks for. Only the tables needed for that are walked (ECMA-335, II.22
and II.24); nothing is loaded or run."""
import struct

# Columns of each table up to AssemblyRef (0x23). A number is that many bytes; 'S', 'G' and 'B' are indexes into the
# strings, GUID and blob heaps; an int in a tuple is an index into that table; a list is a coded index.
_TYPE_DEF_OR_REF = [0x02, 0x01, 0x1B]
_HAS_CONSTANT = [0x04, 0x08, 0x17]
_HAS_CUSTOM_ATTRIBUTE = [0x06, 0x04, 0x01, 0x02, 0x08, 0x09, 0x0A, 0x00, 0x0E, 0x17, 0x14, 0x11, 0x1A, 0x1B, 0x20,
                         0x23, 0x26, 0x27, 0x28, 0x2A, 0x2C, 0x2B]
_HAS_FIELD_MARSHAL = [0x04, 0x08]
_HAS_DECL_SECURITY = [0x02, 0x06, 0x20]
_MEMBER_REF_PARENT = [0x02, 0x01, 0x1A, 0x06, 0x1B]
_HAS_SEMANTICS = [0x14, 0x17]
_METHOD_DEF_OR_REF = [0x06, 0x0A]
_MEMBER_FORWARDED = [0x04, 0x06]
_CUSTOM_ATTRIBUTE_TYPE = [None, None, 0x06, 0x0A, None]
_RESOLUTION_SCOPE = [0x00, 0x1A, 0x23, 0x01]

_TABLES = {
    0x00: [2, 'S', 'G', 'G', 'G'],
    0x01: [_RESOLUTION_SCOPE, 'S', 'S'],
    0x02: [4, 'S', 'S', _TYPE_DEF_OR_REF, (0x04,), (0x06,)],
    0x03: [(0x04,)],
    0x04: [2, 'S', 'B'],
    0x05: [(0x06,)],
    0x06: [4, 2, 2, 'S', 'B', (0x08,)],
    0x07: [(0x08,)],
    0x08: [2, 2, 'S'],
    0x09: [(0x02,), _TYPE_DEF_OR_REF],
    0x0A: [_MEMBER_REF_PARENT, 'S', 'B'],
    0x0B: [2, _HAS_CONSTANT, 'B'],
    0x0C: [_HAS_CUSTOM_ATTRIBUTE, _CUSTOM_ATTRIBUTE_TYPE, 'B'],
    0x0D: [_HAS_FIELD_MARSHAL, 'B'],
    0x0E: [2, _HAS_DECL_SECURITY, 'B'],
    0x0F: [2, 4, (0x02,)],
    0x10: [4, (0x04,)],
    0x11: ['B'],
    0x12: [(0x02,), (0x14,)],
    0x13: [(0x14,)],
    0x14: [2, 'S', _TYPE_DEF_OR_REF],
    0x15: [(0x02,), (0x17,)],
    0x16: [(0x17,)],
    0x17: [2, 'S', 'B'],
    0x18: [2, (0x06,), _HAS_SEMANTICS],
    0x19: [(0x02,), _METHOD_DEF_OR_REF, _METHOD_DEF_OR_REF],
    0x1A: ['S'],
    0x1B: ['B'],
    0x1C: [2, _MEMBER_FORWARDED, 'S', (0x1A,)],
    0x1D: [4, (0x04,)],
    0x1E: [4, 4],
    0x1F: [4],
    0x20: [4, 2, 2, 2, 2, 4, 'B', 'S', 'S'],
    0x21: [4],
    0x22: [4, 4, 4],
    0x23: [2, 2, 2, 2, 4, 'B', 'S', 'S', 'B'],
}


class Assembly:
    """What one .NET file says about itself and what it asks for. name and version are its own assembly name and
    version tuple; references: (name, version tuple, public key token or '') of each referenced assembly; natives: the
    libraries it imports functions from."""

    def __init__(self, name, version, references, natives):
        self.name = name
        self.version = version
        self.references = references
        self.natives = natives


def read(data):
    """The Assembly in these bytes, or None if they aren't a .NET file."""
    try:
        return _read(data)
    except (struct.error, IndexError, ValueError, KeyError):
        return None


def read_file(path):
    with open(path, 'rb') as f:
        return read(f.read())


def _read(data):
    if data[:2] != b'MZ':
        return None
    pe = struct.unpack_from('<I', data, 0x3C)[0]
    if data[pe:pe + 4] != b'PE\0\0':
        return None
    sections_count, optional_size = struct.unpack_from('<H12xH', data, pe + 6)
    optional = pe + 24
    directories = optional + (96 if struct.unpack_from('<H', data, optional)[0] == 0x10B else 112)
    if struct.unpack_from('<I', data, directories - 4)[0] <= 14:
        return None
    cli_rva = struct.unpack_from('<I', data, directories + 14 * 8)[0]
    if not cli_rva:
        return None
    sections = [struct.unpack_from('<IIII', data, optional + optional_size + 40 * i + 8) for i in range(sections_count)]

    def offset(rva):
        for virtual_size, virtual_address, raw_size, raw_address in sections:
            if virtual_address <= rva < virtual_address + max(virtual_size, raw_size):
                return rva - virtual_address + raw_address
        raise ValueError('address outside the sections')

    root = offset(struct.unpack_from('<I', data, offset(cli_rva) + 8)[0])
    if data[root:root + 4] != b'BSJB':
        return None
    position = root + 16 + struct.unpack_from('<I', data, root + 12)[0]
    streams = {}
    count = struct.unpack_from('<H', data, position + 2)[0]
    position += 4
    for _ in range(count):
        start, size = struct.unpack_from('<II', data, position)
        end = data.index(b'\0', position + 8)
        streams[data[position + 8:end].decode('ascii')] = (root + start, size)
        position += 8 + ((end - position - 8) // 4 + 1) * 4

    tables = streams.get('#~', streams.get('#-'))[0]
    heaps = data[tables + 6]
    valid = struct.unpack_from('<Q', data, tables + 8)[0]
    position = tables + 24
    rows = {}
    for table in range(64):
        if valid & (1 << table):
            rows[table] = struct.unpack_from('<I', data, position)[0]
            position += 4
    if heaps & 0x40:
        position += 4

    widths = {'S': 4 if heaps & 1 else 2, 'G': 4 if heaps & 2 else 2, 'B': 4 if heaps & 4 else 2}

    def width(column):
        if isinstance(column, int):
            return column
        if isinstance(column, str):
            return widths[column]
        if isinstance(column, tuple):
            return 4 if rows.get(column[0], 0) >= 0x10000 else 2
        bits = (len(column) - 1).bit_length()
        return 4 if max(rows.get(t, 0) for t in column if t is not None) >= 1 << (16 - bits) else 2

    strings = streams['#Strings'][0]
    blobs = streams.get('#Blob', (0, 0))[0]

    def text(index):
        return data[strings + index:data.index(b'\0', strings + index)].decode('utf-8')

    def blob(index):
        start = blobs + index
        first = data[start]
        if first < 0x80:
            return data[start + 1:start + 1 + first]
        if first < 0xC0:
            return data[start + 2:start + 2 + ((first & 0x3F) << 8 | data[start + 1])]
        length = struct.unpack_from('>I', data, start)[0] & 0x1FFFFFFF
        return data[start + 4:start + 4 + length]

    def cells(table):
        at = position
        for previous in range(table):
            if previous in rows:
                at += rows[previous] * sum(width(c) for c in _TABLES[previous])
        for _ in range(rows.get(table, 0)):
            row = []
            for column in _TABLES[table]:
                size = width(column)
                row.append(int.from_bytes(data[at:at + size], 'little'))
                at += size
            yield row

    own = next(cells(0x20), None)
    if own is None:
        return None
    version = (own[1], own[2], own[3], own[4])
    name = text(own[7])
    references = [(text(row[6]), (row[0], row[1], row[2], row[3]), blob(row[5]).hex()) for row in cells(0x23)]
    natives = [text(row[0]) for row in cells(0x1A)]
    return Assembly(name, version, references, natives)
