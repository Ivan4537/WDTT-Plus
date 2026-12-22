"""Host-side test driver. The tested Linux executable never invokes Python."""
import fcntl
import base64
import json
import os
from pathlib import Path
import signal
import subprocess
import tempfile
import time
import unittest
import uuid

REPO = Path(__file__).resolve().parents[2]
SOURCE = REPO / 'app/src/main/assets/server-operation'


class OperationTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        subprocess.run(['go', 'build', '-buildvcs=false', '-trimpath', '-ldflags=-s -w', '-o', str(SOURCE), './server-update'], cwd=REPO,
                       env={**os.environ, 'GOOS': 'linux', 'GOARCH': 'amd64', 'CGO_ENABLED': '0'}, check=True)

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix='wdtt-operation-test-')
        self.root = Path(self.temp.name); self.attempt = str(uuid.uuid4())
        self.restored = self.root / 'restored'
        self.callback = self.script('recover.sh', f"touch '{self.restored}'\n")
        self.tools = self.root / 'tools'; self.tools.mkdir()
        for name in ['bash', 'touch', 'sleep']: self.tools.joinpath(name).symlink_to('/usr/bin/' + name)
        self.env = {**os.environ, 'PATH': str(self.tools)}  # No Python, Go or package manager.

    def command(self, *args): return [str(SOURCE), '--test-root', str(self.root), *args]

    def run_operation(self, *args, good=True):
        result = subprocess.run(self.command(*args), env=self.env, capture_output=True, text=True, timeout=15)
        if good: self.assertEqual(0, result.returncode, result.stderr)
        else: self.assertNotEqual(0, result.returncode, result.stdout)
        return result.stdout

    @property
    def job(self): return self.root / 'var/lib/wdtt-server-installer/update-runtime' / self.attempt
    def read(self): return json.loads((self.job / 'state.json').read_text())
    def edit(self, **values):
        with (self.job.parent / 'lock').open('rb') as lock:
            fcntl.flock(lock, fcntl.LOCK_EX); state = self.read(); state.update(values)
            tmp = self.job / 'fixture-new'; tmp.write_text(json.dumps(state)); tmp.chmod(0o600); tmp.replace(self.job / 'state.json')
    def script(self, name, text):
        p = self.root / name; p.write_text(text); p.chmod(0o600); return p
    def tearDown(self):
        subprocess.run(self.command('recover', self.attempt), env=self.env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=10)
        time.sleep(.08); self.temp.cleanup()
    def arm(self): self.run_operation('arm', self.attempt, str(self.callback))

    def test_missing_python_does_not_block_install_step_or_recovery(self):
        self.arm(); self.run_operation('step', self.attempt, str(self.script('apply', f"touch '{self.root / 'applied'}'\n")))
        self.assertTrue((self.root / 'applied').exists()); self.run_operation('recover', self.attempt); self.assertTrue(self.restored.exists())

    def test_disappeared_client_after_preparation_is_recovered(self):
        self.arm(); self.run_operation('step', self.attempt, str(self.script('prepare', 'true\n'))); self.edit(heartbeat=0)
        self.until(lambda: self.read()['phase'] == 'recovered'); self.assertTrue(self.restored.exists())

    def test_wall_clock_change_cannot_extend_a_stopped_operation(self):
        self.arm(); self.edit(heartbeat=10**20, lease_mono=self.read()['lease_mono']-121)
        self.until(lambda: self.read()['phase'] == 'recovered'); self.assertTrue(self.restored.exists())

    def test_committed_result_is_never_rolled_back(self):
        self.arm(); self.run_operation('step', self.attempt, str(self.script('apply', 'true\n')))
        for _ in range(2): self.assertIn('WDTT_OPERATION_COMPLETE=' + self.attempt, self.run_operation('finish', self.attempt))
        self.run_operation('boot'); self.assertFalse(self.restored.exists())

    def test_boot_recovers_incomplete_operation_without_client(self):
        self.arm(); self.run_operation('boot'); self.assertEqual('recovered', self.read()['phase'])

    def test_restored_baseline_cannot_be_reported_as_successful_install(self):
        self.arm(); self.run_operation('step', self.attempt, str(self.script('prepare', 'true\n')))
        self.run_operation('recover', self.attempt); self.run_operation('finish', self.attempt, good=False)

    def test_foreign_or_changed_recovery_callback_is_not_executed(self):
        self.arm(); (self.job / 'recovery.sh').write_text('exit 0\n'); self.run_operation('recover', self.attempt, good=False)
        self.assertFalse(self.restored.exists())

    def test_action_error_triggers_independent_recovery(self):
        self.arm(); self.run_operation('step', self.attempt, str(self.script('fail', 'exit 7\n')), good=False)
        self.until(lambda: self.read()['phase'] == 'recovered')

    def test_failed_recovery_cannot_be_hidden_by_new_operation(self):
        self.callback.write_text('exit 7\n'); self.arm(); self.run_operation('recover', self.attempt, good=False)
        self.assertEqual('recovery_failed', self.read()['phase']); self.run_operation('arm', str(uuid.uuid4()), str(self.callback), good=False)

    def test_duplicate_attempt_and_parallel_operation_refused(self):
        self.arm(); self.run_operation('arm', str(uuid.uuid4()), str(self.callback), good=False)
        self.run_operation('recover', self.attempt); self.run_operation('arm', self.attempt, str(self.callback), good=False)

    def test_symlink_and_permissive_callback_refused_before_arm(self):
        self.callback.chmod(0o644); self.run_operation('arm', self.attempt, str(self.callback), good=False)
        self.callback.chmod(0o600); link = self.root / 'link'; link.symlink_to(self.callback)
        self.run_operation('arm', self.attempt, str(link), good=False)

    def test_killed_action_and_descendants_are_recovered(self):
        self.arm(); action = self.script('hang', 'sleep 30\n')
        observer = subprocess.Popen(self.command('step', self.attempt, str(action)), env=self.env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        self.until(lambda: self.read().get('child_pid')); state = self.read(); observer.kill(); observer.wait()
        os.kill(state['worker_pid'], signal.SIGKILL); self.run_operation('boot'); self.assertTrue(self.restored.exists())
        path = Path('/proc/%s/stat' % state['child_pid'])
        self.assertFalse(path.exists() and path.read_text().rsplit(')', 1)[1].split()[0] != 'Z')

    def utility(self, *args, request=None):
        data = None if request is None else base64.b64encode(json.dumps(request).encode()).decode()
        return subprocess.run([str(SOURCE), 'util', *args], input=data, text=True, env=self.env, capture_output=True, timeout=10)

    def test_native_password_check_requires_current_password_and_private_database(self):
        database = self.script('passwords.json', '{"main_password":"synthetic-owner"}')
        for password, expected in [('synthetic-owner', 'ok'), ('wrong', 'invalid')]:
            result = self.utility('verify-reset', str(database), request=password)
            self.assertEqual(0, result.returncode, result.stderr)
            self.assertEqual('WDTT_DEPLOY_PASSWORD=' + expected, result.stdout.strip())
            self.assertNotIn(password, result.stdout + result.stderr)
        database.chmod(0o644)
        self.assertNotEqual(0, self.utility('verify-reset', str(database), request='synthetic-owner').returncode)

    def test_native_saved_settings_work_without_python(self):
        database = self.script('passwords.json', '{"default_ports":"56000,56001,9000","dns":"9.9.9.9,2001:4860:4860::8888","max_passwords":123}')
        result = self.utility('saved-settings', str(database))
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual('56000 56001 123 9.9.9.9,2001:4860:4860::8888', result.stdout.strip())

    def test_native_stopped_read_authenticates_and_never_executes_mutations(self):
        self.script('passwords.json', '{"main_password":"synthetic-owner","passwords":{},"devices":{}}')
        invoked = self.root / 'invoked'
        server = self.script('server', f"#!/bin/bash\nprintf '%s\\n' \"$@\" > '{invoked}'\nprintf '{{\"ok\":true}}\\n'\n")
        server.chmod(0o700)
        for password, args, expected in [('wrong', ['list'], 0), ('synthetic-owner', ['delete', 'all'], 1)]:
            result = self.utility('stopped-read', str(self.root), str(server), request={'main_password': password, 'args': args})
            self.assertEqual(expected, result.returncode)
            self.assertFalse(invoked.exists())
        result = self.utility('stopped-read', str(self.root), str(server), request={'main_password': 'synthetic-owner', 'args': ['list']})
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual({'ok': True}, json.loads(result.stdout))
        self.assertEqual(['admin', '--config-dir', str(self.root), '--offline', 'list'], invoked.read_text().splitlines())

    @staticmethod
    def until(check):
        end = time.monotonic() + 8
        while not check():
            if time.monotonic() >= end: raise AssertionError('operation did not settle')
            time.sleep(.02)


if __name__ == '__main__': unittest.main()
