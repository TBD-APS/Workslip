"""Verify original published SDKs used by Workslip's native runtime.

The historical .github smoke is a separate, unchanged consumer. No registry,
provider, sign-in, feature activation or shared foundation rebuild is performed.
"""
import base64
import hashlib
import json
from pathlib import Path
import sys
import xml.etree.ElementTree as ET
import zipfile

SPECS = {
    'Boney.FeatureFlags': ('0.4.0', 'bba6007fe15f3f4a176ed3cd958e2be71b072eb5',
                          '2b9abdc39d39fcc45c064c3cb3f4777d739a5e2f21536b677357756d3bbb5619'),
    'Boney.Integration': ('0.3.0', 'a1e181063992108739c877d23a178d0f53ab121a',
                         '6a8356da54cab4ef3e42b09ba626b1de67e446a4eeaf9e759c5cea52f2eaac20'),
    'Boney.ModuleAccess': ('0.2.0', '72092b56984ae4ea816953666f01362c822ca0a1',
                          '17667cea57e7a3e27e8de904dcdb374c0cd0657ba55288a8313a13961faa266c'),
}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def verify(root):
    root = Path(root)
    vendor = root / 'vendor/boney-authy'

    def original(name):
        file = vendor / name
        require(file.is_file() and not file.is_symlink(), 'Original regular producer file required')
        return file.read_bytes()

    index = json.loads(original('selection.json'))
    require(index['schemaVersion'] == 1 and index['role'] == 'native-runtime' and
            len(index['packages']) == len(SPECS), 'Complete native-runtime selection required')
    project = ET.parse(root / 'src/BE/WorkslipApi/Workslip.Infrastructure/Workslip.Infrastructure.csproj')
    for name, (version, commit, digest) in SPECS.items():
        manifest_name = name + '.source-manifest.json'
        raw = original(manifest_name)
        require(hashlib.sha256(raw).hexdigest() == digest, 'Original producer manifest changed: ' + name)
        manifest = json.loads(raw)
        source = manifest['source']
        require(source['repository'] == 'https://github.com/TBD-APS/boney' and source['commit'] == commit and
                source['dirty'] is False and source['releaseEligible'] is True, 'Unqualified producer: ' + name)
        selected = [a for a in manifest['artifacts'] if a['id'] == name and a['version'] == version]
        require(len(selected) == 1, 'Original SDK identity missing: ' + name)
        entry = selected[0]
        archive_name = name + '.' + version + '.nupkg'
        archive = original(archive_name)
        integrity = 'sha512-' + base64.b64encode(hashlib.sha512(archive).digest()).decode()
        require(entry['file'] == 'nuget/' + archive_name and entry['integrity'] == integrity, 'Original SDK bytes changed: ' + name)
        rows = [a for a in index['packages'] if a['id'] == name]
        require(len(rows) == 1 and rows[0] == {'id': name, 'version': version, 'source': source,
            'manifest': manifest_name, 'manifestSha256': digest, 'archive': archive_name,
            'integrity': integrity, 'archiveSha512': hashlib.sha512(archive).hexdigest()}, 'Consumer receipt changed: ' + name)
        references = [a for a in project.iter('PackageReference') if a.get('Include') == name]
        require(len(references) == 1 and references[0].get('Version') == '[' + version + ']', 'Native SDK pin changed: ' + name)
        with zipfile.ZipFile(vendor / archive_name) as package:
            metadata = ET.fromstring(package.read(name + '.nuspec'))
            repository = next(a for a in metadata.iter() if a.tag.endswith('}repository'))
            require(repository.get('commit') == commit and repository.get('url') == source['repository'], 'SDK archive producer differs: ' + name)
    catalogue = json.loads((root / 'authy.features.json').read_text())
    require(catalogue == {'schemaVersion': 1, 'applicationId': 'workslip', 'features': [{
        'key': 'power-bi-reporting', 'name': 'Power BI-rapportering',
        'description': 'Virksomhedsstatistik og den planlagte Power BI-eksport.',
        'group': 'Rapporter', 'dependencies': [], 'customImplementation': False}]}, 'Installed capability contract changed')


if __name__ == '__main__':
    verify(Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).resolve().parents[2])
    print('Workslip Authy runtime: three original SDKs, producer manifests, native pins and catalogue verified.')
