"""Recompute styles/*.npy after editing styles/*.txt.

Needs Qwen3-4B-Q4_K_M.gguf (2.5 GB) in models/: https://huggingface.co/unsloth/Qwen3-4B-GGUF
"""
import subprocess
from pathlib import Path

ROOT = Path(__file__).parent
for text in sorted((ROOT / "styles").glob("*.txt")):
    print(text.name, flush=True)
    subprocess.run([
        str(ROOT / "models/sd/sd-cli.exe"), "-M", "dgl", "--script", str(ROOT / "freeze.dgl"), "--max-vram", "1.5",
        "--log-level", "error",
        "--dgl-arg", "prompt=" + text.read_text(encoding="utf8").strip(),
        "--dgl-arg", f"text_path={ROOT / 'models/Qwen3-4B-Q4_K_M.gguf'}",
        "--dgl-arg", f"target={text.with_suffix('.npy')}",
    ], check=True)
