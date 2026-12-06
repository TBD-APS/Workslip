"""Exercise original-package and same-version cache collision refusals."""
import importlib.util
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location('authy_runtime', ROOT / 'tools/boney/verify-authy-runtime.py')
runtime = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(runtime)


class OriginalRuntimeTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory(prefix='workslip-original-sdk-')
        self.root = Path(self.directory.name)
        shutil.copytree(ROOT / 'vendor', self.root / 'vendor')
        for relative in ('authy.features.json', 'Directory.Build.targets',
                         'src/BE/WorkslipApi/Workslip.Infrastructure/Workslip.Infrastructure.csproj'):
            destination = self.root / relative
            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(ROOT / relative, destination)
        (self.root / 'integrity.proj').write_text(
            '<Project><Import Project="Directory.Build.targets" /></Project>')

    def tearDown(self):
        self.directory.cleanup()

    def msbuild(self, expected_success):
        result = subprocess.run([
            'dotnet', 'msbuild', str(self.root / 'integrity.proj'), '-nologo',
            '-target:VerifyWorkslipAuthyOriginals',
            '-property:NuGetPackageRoot=' + str(self.root / 'cache') + '/',
        ], capture_output=True, text=True, timeout=30, check=False)
        if expected_success:
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        else:
            self.assertNotEqual(result.returncode, 0, 'Changed SDK bytes were admitted by the actual build target.')
            self.assertIn('original', (result.stdout + result.stderr).lower())

    def test_original_publication_is_admitted_by_source_and_actual_build_target(self):
        runtime.verify(self.root)
        self.msbuild(True)

    def test_each_changed_archive_is_refused_by_source_and_actual_build_target(self):
        for name, (version, _, _) in runtime.SPECS.items():
            with self.subTest(package=name):
                archive = self.root / 'vendor/boney-authy' / f'{name}.{version}.nupkg'
                original = archive.read_bytes()
                try:
                    archive.write_bytes(original + b'changed-same-version')
                    with self.assertRaisesRegex(ValueError, 'Original SDK bytes changed'):
                        runtime.verify(self.root)
                    self.msbuild(False)
                finally:
                    archive.write_bytes(original)

    def test_changed_manifest_cannot_be_blessed_by_a_consumer_receipt(self):
        vendor = self.root / 'vendor/boney-authy'
        name = 'Boney.ModuleAccess'
        manifest = vendor / f'{name}.source-manifest.json'
        manifest.write_bytes(manifest.read_bytes() + b'\n')
        index = json.loads((vendor / 'selection.json').read_text())
        import hashlib
        next(row for row in index['packages'] if row['id'] == name)['manifestSha256'] = hashlib.sha256(manifest.read_bytes()).hexdigest()
        (vendor / 'selection.json').write_text(json.dumps(index))
        with self.assertRaisesRegex(ValueError, 'Original producer manifest changed'):
            runtime.verify(self.root)

    def test_actual_build_target_refuses_a_different_same_version_cached_archive(self):
        name = 'boney.moduleaccess'
        cached = self.root / 'cache' / name / '0.2.0' / f'{name}.0.2.0.nupkg'
        cached.parent.mkdir(parents=True)
        original = self.root / 'vendor/boney-authy/Boney.ModuleAccess.0.2.0.nupkg'
        shutil.copy2(original, cached)
        self.msbuild(True)
        cached.write_bytes(cached.read_bytes() + b'other-build')
        self.msbuild(False)


if __name__ == '__main__':
    unittest.main()
