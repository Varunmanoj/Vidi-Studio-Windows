"""Cancellation and child process cleanup for media processing."""
import os
import signal
import subprocess
from pathlib import Path


def check_cancelled():
    marker = os.environ.get('VIDISTUDIO_CANCEL_FILE')
    if marker and Path(marker).exists():
        raise RuntimeError('Processing cancelled. Completed results are saved.')


def stop_worker(process):
    if process.poll() is None:
        try:
            if os.name == 'nt':
                subprocess.run(['taskkill', '/PID', str(process.pid), '/T', '/F'],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=10)
                if process.poll() is None:
                    process.kill()
            else:
                os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
        process.wait()
