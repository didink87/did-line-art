"""DID Line Art engine: one JSON job per line on stdin, one JSON report per line on stdout.

In : {"id": 1, "photo": "...", "style": "outline|simple|detail", "text": false, "output": "..." or null}
Out: {"id": 1, "percent": 42, "stage": "..."} | {"id": 1, "svg": "...", "lines": 287, "match": null} | {"id": 1, "error": "..."}
match is a percentage, sent only when the drawing differs too much from the photo and should be checked.
Closing stdin means stop right now: every photo is done, the user cancelled, or the app died.
"""
import json
import os
import sys
import tempfile
import threading
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

from photo2vector import MIN_MATCH, process, stop

LOCK = threading.Lock()


def send(**fields):
    with LOCK:
        print(json.dumps(fields, ensure_ascii=False), flush=True)


def work(job):
    try:
        svg, n, match = process(Path(job["photo"]), job["output"] and Path(job["output"]), job["style"],
                                report=lambda f, stage: send(id=job["id"], percent=int(f * 100), stage=stage),
                                text=job["text"])
        send(id=job["id"], svg=str(svg), lines=n, match=None if match > MIN_MATCH else int(match * 100))
    except Exception as e:  # one broken photo must not stop the queue
        send(id=job["id"], error=str(e) or type(e).__name__)


# Two workers: one photo on the GPU while the previous one is traced on the CPU.
pool = ThreadPoolExecutor(2)
with tempfile.TemporaryDirectory(prefix="did-line-art-", ignore_cleanup_errors=True) as tempfile.tempdir:
    for line in sys.stdin:
        pool.submit(work, json.loads(line))
    stop()
os._exit(0)  # do not wait for CPU tracing that is still running
