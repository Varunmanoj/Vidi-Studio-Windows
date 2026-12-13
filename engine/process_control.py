"""Cancellation and child process cleanup for media processing."""
import os
import signal
import subprocess
from pathlib import Path


def child_environment():
    """Media, system-speech, downloader and cleanup processes need no provider keys."""
    return {name: value for name, value in os.environ.items()
            if not name.upper().endswith(('_API_KEY', '_VERTEX_KEY'))}


def check_cancelled():
    marker = os.environ.get('VIDISTUDIO_CANCEL_FILE')
    if marker and Path(marker).exists():
        raise RuntimeError('Processing cancelled. Completed results are saved.')


def stop_worker(process):
    if process.poll() is None:
        try:
            if os.name == 'nt':
                subprocess.run(['taskkill', '/PID', str(process.pid), '/T', '/F'],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=10, env=child_environment())
                if process.poll() is None:
                    process.kill()
            else:
                os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
        process.wait()
