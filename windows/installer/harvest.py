#!/usr/bin/env python3
"""Проверка состава локальной сборки и воспроизводимые компоненты WiX."""
import argparse
import hashlib
import json
import os
import pathlib
import re
import stat
import struct
import tempfile
import xml.etree.ElementTree as ET

NS = 'http://wixtoolset.org/schemas/v4/wxs'
ET.register_namespace('', NS)
HOSTS = {'service/Tarvis.Service.exe': 'ServiceExe', 'cli/tarvisctl.exe': 'CliExe', 'app/Tarvis.App.exe': 'ApplicationExe'}
REQUIRED = ['service/Tarvis.Service.exe', 'service/Tarvis.Service.dll', 'service/Tarvis.Service.runtimeconfig.json',
            'service/tarvis-client.exe', 'service/tarvis-client.exe.sha256', 'service/wintun.dll', 'service/Wintun-LICENSE.txt',
            'service/WireGuard-Windows-LICENSE.txt', 'cli/tarvisctl.exe', 'cli/tarvisctl.dll', 'cli/tarvisctl.runtimeconfig.json']
REQUIRED += ['cli/deploy/wdtt-server', 'cli/deploy/wdtt-server.sha256']
REQUIRED += [f'{component}/{name}' for component in ('service', 'cli') for name in ('LICENSE.txt', 'THIRD_PARTY_NOTICES.txt', 'ZXing-LICENSE.txt', 'WiX-DTF-LICENSE.txt')]
REQUIRED += ['service/Tailscale-WFP-LICENSE.txt', 'service/Netipx-LICENSE.txt', 'service/WARP-MASQUE-NOTICES.txt']
DESKTOP_REQUIRED = ['app/Tarvis.App.exe', 'app/Tarvis.App.dll', 'app/Tarvis.App.pri', 'app/Tarvis.App.runtimeconfig.json',
                    'app/Tarvis.png', 'app/Tarvis.ico',
                    'app/deploy/wdtt-server', 'app/deploy/wdtt-server.sha256']
DESKTOP_REQUIRED += ['app/' + name for name in ('LICENSE.txt', 'THIRD_PARTY_NOTICES.txt', 'ZXing-LICENSE.txt', 'WiX-DTF-LICENSE.txt')]
ALLOWED = {'.exe', '.dll', '.json', '.pri', '.xml', '.txt', '.sha256', '.png', '.ico', '.mui', '.xbf', '.dat', '.config', '.bin', '.winmd', '.html'}
MAX_FILES = 4000
MAX_BYTES = 2 * 1024**3


def regular(path):
    st = path.lstat()
    if getattr(st, 'st_file_attributes', 0) & 0x400 or stat.S_ISLNK(st.st_mode):
        raise ValueError('Ссылка или reparse point в составе сборки')
    if stat.S_ISREG(st.st_mode) and st.st_nlink != 1:
        raise ValueError('Файл сборки имеет дополнительные жёсткие ссылки')


def inventory(root, desktop):
    root = pathlib.Path(os.path.abspath(root))
    for ancestor in [root, *root.parents]:
        regular(ancestor)
    required = REQUIRED + (DESKTOP_REQUIRED if desktop else [])
    files, seen, total = {}, set(), 0
    for folder in ['service', 'cli'] + (['app'] if desktop else []):
        tree = root / folder
        regular(tree)
        if not tree.is_dir():
            raise ValueError('Отсутствует каталог опубликованного компонента')
        for path in sorted(tree.rglob('*')):
            relative = path.relative_to(root).as_posix()
            key = relative.casefold()
            if key in seen or any(part.endswith((' ', '.')) or any(ord(c) < 32 or c in ':\\<>"|?*' for c in part)
                                  or re.fullmatch(r'(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\..*)?', part, re.I)
                                  for part in path.relative_to(root).parts):
                raise ValueError('Неоднозначный путь Windows в составе сборки')
            seen.add(key)
            # Reserved names can address Windows devices even when the path
            # looks like a file. Reject them before metadata or content access.
            regular(path)
            if not path.is_file():
                if not path.is_dir():
                    raise ValueError('Необычный тип файла сборки')
                continue
            if path.suffix.lower() == '.pdb':
                continue  # Символы сохраняются отдельно, не входят в MSI.
            flag_asset = re.fullmatch(r'app/Assets/Flags/[a-z]{2}\.svg', relative) is not None
            if (path.suffix.lower() not in ALLOWED and not flag_asset and relative not in ('cli/deploy/wdtt-server', 'app/deploy/wdtt-server')) or path.stat().st_size == 0 or path.stat().st_size > 512 * 1024**2:
                raise ValueError('Недопустимый файл в составе сборки')
            if re.search(r'(^|[._-])(password|credentials|secret|profile|vault|key)([._-]|$)', path.name, re.I):
                raise ValueError('Пользовательские данные не должны входить в MSI')
            total += path.stat().st_size
            if total > MAX_BYTES or len(files) >= MAX_FILES:
                raise ValueError('Сборка превышает предел упаковки')
            with path.open('rb') as source:
                digest = hashlib.file_digest(source, 'sha256').hexdigest()
            files[relative] = {'bytes': path.stat().st_size, 'sha256': digest}
    if any(name.endswith('.svg') for name in files) and 'app/Assets/Flags/LICENSE.txt' not in files:
        raise ValueError('Для флагов отсутствует лицензия')
    if any(name not in files for name in required):
        raise ValueError('Отсутствуют обязательные файлы сборки')
    expected = (root / 'service/tarvis-client.exe.sha256').read_text(encoding='ascii').strip().lower()
    if expected != files['service/tarvis-client.exe']['sha256']:
        raise ValueError('Хеш транспорта не совпал')
    for frontend in ['cli'] + (['app'] if desktop else []):
        name = frontend + '/deploy/wdtt-server'
        expected = (root / (name + '.sha256')).read_text(encoding='ascii').strip().lower()
        if expected != files[name]['sha256'] or files[name]['bytes'] > 64 * 1024**2:
            raise ValueError('Хеш серверного бинарника Deploy не совпал')
        with (root / name).open('rb') as source:
            header = source.read(20)
        if len(header) != 20 or header[:6] != b'\x7fELF\x02\x01' or header[18:20] != b'\x3e\x00':
            raise ValueError('Deploy требует общий Linux AMD64 бинарник')
    if desktop and files['cli/deploy/wdtt-server'] != files['app/deploy/wdtt-server']:
        raise ValueError('Серверные бинарники компонентов различаются')
    for name in ['service/Tarvis.Service.exe', 'service/tarvis-client.exe', 'service/wintun.dll', 'cli/tarvisctl.exe'] + (['app/Tarvis.App.exe'] if desktop else []):
        with (root / name).open('rb') as source:
            if source.read(2) != b'MZ':
                raise ValueError('Некорректный исполняемый файл')
            source.seek(0x3c)
            offset = struct.unpack('<I', source.read(4))[0]
            if offset > 1024**2:
                raise ValueError('Некорректный заголовок PE')
            source.seek(offset)
            if source.read(6) != b'PE\0\0\x64\x86':
                raise ValueError('MSI x64 требует бинарные файлы AMD64')
    return files


def create_manifest(root, output, desktop=True):
    data = {'version': 1, 'architecture': 'x64', 'desktop': desktop, 'files': inventory(root, desktop)}
    atomic_write(output, json.dumps(data, ensure_ascii=False, sort_keys=True, indent=2).encode('utf-8'))
    return data


def atomic_write(output, content):
    output = pathlib.Path(output)
    for ancestor in [output.parent, *output.parent.parents]:
        regular(ancestor)
    descriptor, name = tempfile.mkstemp(prefix=output.name + '.', suffix='.tmp', dir=output.parent)
    temporary = pathlib.Path(name)
    try:
        with os.fdopen(descriptor, 'wb') as stream:
            stream.write(content)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, output)
    finally:
        if temporary.exists():
            temporary.unlink()


def generate(root, output, manifest):
    root = pathlib.Path(os.path.abspath(root))
    regular(pathlib.Path(manifest))
    if pathlib.Path(manifest).stat().st_size > 1024**2:
        raise ValueError('Манифест слишком велик')
    def unique(pairs):
        result = {}
        for key, value in pairs:
            if key in result:
                raise ValueError('Дубликат поля манифеста')
            result[key] = value
        return result
    data = json.loads(pathlib.Path(manifest).read_text(encoding='utf-8'), object_pairs_hook=unique)
    if not isinstance(data, dict) or set(data) != {'version', 'architecture', 'desktop', 'files'} or type(data.get('version')) is not int or data['version'] != 1 or data.get('architecture') != 'x64' or type(data.get('desktop')) is not bool:
        raise ValueError('Неподдерживаемый манифест')
    if not isinstance(data['files'], dict) or any(not isinstance(value, dict) or set(value) != {'bytes', 'sha256'}
           or type(value.get('bytes')) is not int or not isinstance(value.get('sha256'), str)
           or re.fullmatch('[0-9a-f]{64}', value['sha256']) is None for value in data['files'].values()):
        raise ValueError('Некорректные поля файлов манифеста')
    files = inventory(root, data['desktop'])
    if files != data.get('files'):
        raise ValueError('Состав или содержимое сборки изменилось после проверки')
    document = ET.Element(f'{{{NS}}}Wix')
    fragment = ET.SubElement(document, f'{{{NS}}}Fragment')
    groups = {n: ET.SubElement(fragment, f'{{{NS}}}ComponentGroup', Id=n) for n in ('RuntimePayload', 'DesktopPayload')}
    directories = {}
    for path in files:
        if path in HOSTS:
            continue
        relative = pathlib.PurePosixPath(path)
        folder = relative.parts[0]
        directory = {'service': 'ServiceDir', 'cli': 'CliDir', 'app': 'AppDir'}[folder]
        if directory not in directories:
            directories[directory] = ET.SubElement(fragment, f'{{{NS}}}DirectoryRef', Id=directory)
        parent = directories[directory]
        prefix = folder
        for part in relative.parts[1:-1]:
            prefix += '/' + part
            identity = 'D' + hashlib.sha256(prefix.encode()).hexdigest()[:24]
            if identity not in directories:
                directories[identity] = ET.SubElement(parent, f'{{{NS}}}Directory', Id=identity, Name=part)
            parent = directories[identity]
        identity = hashlib.sha256(path.encode()).hexdigest()[:24]
        component = ET.SubElement(parent, f'{{{NS}}}Component', Id='C' + identity, Guid='*', Bitness='always64')
        ET.SubElement(component, f'{{{NS}}}File', Id='F' + identity, Source='$(var.PayloadRoot)\\' + path.replace('/', '\\'), KeyPath='yes')
        ET.SubElement(groups['DesktopPayload' if folder == 'app' else 'RuntimePayload'], f'{{{NS}}}ComponentRef', Id='C' + identity)
    ET.indent(document)
    atomic_write(output, ET.tostring(document, encoding='utf-8', xml_declaration=True))
    return data['desktop']


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('root', type=pathlib.Path)
    parser.add_argument('output', type=pathlib.Path)
    parser.add_argument('--create-manifest', action='store_true')
    parser.add_argument('--runtime-only', action='store_true')
    parser.add_argument('--manifest', type=pathlib.Path)
    args = parser.parse_args()
    try:
        if args.create_manifest:
            create_manifest(args.root, args.output, not args.runtime_only)
        else:
            if args.runtime_only:
                raise ValueError('Возможности пакета задаются манифестом')
            generate(args.root, args.output, args.manifest or args.root / 'payload-manifest.json')
    except (ValueError, OSError, KeyError, struct.error, json.JSONDecodeError):
        parser.exit(2, 'Состав сборки не прошёл проверку. Файлы MSI не изменены.\n')


if __name__ == '__main__':
    main()
