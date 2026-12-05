"""Версия пакета Windows из единственных метаданных Directory.Build.props."""
import pathlib
import re
import xml.etree.ElementTree as ET
from datetime import datetime


def read_release_date(root):
    tree = ET.parse(pathlib.Path(root) / 'windows/Directory.Build.props')
    value = tree.findtext('.//ReleaseDate') or ''
    if not re.fullmatch(r'[0-9]{2}\.[0-9]{2}\.[0-9]{4}', value):
        raise ValueError('Windows ReleaseDate must use DD.MM.YYYY')
    try:
        datetime.strptime(value, '%d.%m.%Y')
    except ValueError as error:
        raise ValueError('Windows ReleaseDate is not a valid calendar date') from error
    return value


def read_package_version(root):
    tree = ET.parse(pathlib.Path(root) / 'windows/Directory.Build.props')
    version = tree.findtext('.//Version') or ''
    file_version = tree.findtext('.//FileVersion') or ''
    information = tree.findtext('.//InformationalVersion') or ''
    match = re.fullmatch(r'([1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,4})\.0', file_version)
    if not match or any(int(part) > maximum for part, maximum in zip(match.groups(), (255, 255, 65535))):
        raise ValueError('Windows FileVersion must contain a valid MSI version and revision 0')
    package = '.'.join(match.groups())
    suffix = information.removeprefix(package)
    if not information.startswith(package) or not re.fullmatch(r'|-(development|beta\.[1-9][0-9]{0,3})', suffix):
        raise ValueError('Windows informational version does not match FileVersion')
    return version, package, suffix.removeprefix('-')


def verify_version_contract(root, expected):
    read_release_date(root)
    version, package, label = read_package_version(root)
    if version != expected + '.0.0' or package.split('.')[0] != expected:
        raise ValueError('Windows server contract version mismatch')
    return package, label
