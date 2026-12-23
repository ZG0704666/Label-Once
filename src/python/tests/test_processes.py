from types import SimpleNamespace
from unittest.mock import Mock

import pytest

from studio import processes


@pytest.mark.parametrize(
    ('returncode', 'poll_results', 'kill_count'),
    [(1, [None, None], 1), (0, [None], 0), (1, [None, 0], 0)],
)
def test_windows_force_stop_falls_back_only_for_a_live_process(
        tmp_path, monkeypatch, returncode, poll_results, kill_count):
    taskkill = Mock(return_value=SimpleNamespace(returncode=returncode))
    monkeypatch.setattr(processes, 'os', SimpleNamespace(name='nt'))
    monkeypatch.setattr(processes, 'subprocess', SimpleNamespace(
        run=taskkill, DEVNULL=-3, CREATE_NO_WINDOW=0))
    manager = processes.ProcessManager(lambda event: None)
    manager.task = {'run': str(tmp_path)}
    manager.process = Mock(pid=123)
    manager.process.poll.side_effect = poll_results
    manager._busy = True

    result = manager.cancel(force=True)

    assert (tmp_path/'cancel').read_text(encoding='utf-8') == 'stop'
    taskkill.assert_called_once_with(
        ['taskkill', '/PID', '123', '/T', '/F'],
        stdout=-3, stderr=-3, creationflags=0)
    assert manager.process.kill.call_count == kill_count
    # The watcher clears busy after collecting the process exit and final event.
    assert result == {'busy': True}


def test_windows_force_stop_falls_back_when_taskkill_cannot_start(tmp_path, monkeypatch):
    taskkill = Mock(side_effect=OSError('taskkill unavailable'))
    monkeypatch.setattr(processes, 'os', SimpleNamespace(name='nt'))
    monkeypatch.setattr(processes, 'subprocess', SimpleNamespace(
        run=taskkill, DEVNULL=-3, CREATE_NO_WINDOW=0))
    manager = processes.ProcessManager(lambda event: None)
    manager.task = {'run': str(tmp_path)}
    manager.process = Mock(pid=123)
    manager.process.poll.side_effect = [None, None]
    manager._busy = True

    manager.cancel(force=True)

    taskkill.assert_called_once()
    manager.process.kill.assert_called_once_with()
