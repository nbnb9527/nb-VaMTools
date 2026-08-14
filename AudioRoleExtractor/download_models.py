"""Download all required HuggingFace models.

Usage:
    # Set your HuggingFace token first:
    set HF_TOKEN=hf_xxxxx

    # Optional: set proxy if needed (for China users):
    set HTTPS_PROXY=http://127.0.0.1:7897
    set HTTP_PROXY=http://127.0.0.1:7897

    # Run:
    python download_models.py
"""
import os

os.environ["HF_HUB_DISABLE_SYMLINKS_WARNING"] = "1"

from huggingface_hub import hf_hub_download

# Token from environment variable
TOKEN = os.environ.get("HF_TOKEN", "")
if not TOKEN:
    print("ERROR: Please set HF_TOKEN environment variable first!")
    print("  Windows:  set HF_TOKEN=hf_xxxxx")
    print("  Linux:    export HF_TOKEN=hf_xxxxx")
    exit(1)

# Models to download
MODELS = {
    "pyannote/speaker-diarization-community-1": [
        "config.yaml",
        "embedding/pytorch_model.bin",
        "plda/plda.npz",
        "plda/xvec_transform.npz",
        "segmentation/pytorch_model.bin",
    ],
    "pyannote/speaker-diarization-3.1": [
        "config.yaml",
    ],
    "pyannote/segmentation": [
        "pytorch_model.bin",
        "config.yaml",
    ],
}

total = sum(len(files) for files in MODELS.values())
done = 0

for repo_id, files in MODELS.items():
    for filename in files:
        done += 1
        print(f"[{done}/{total}] {repo_id}/{filename} ...")
        try:
            path = hf_hub_download(
                repo_id=repo_id,
                filename=filename,
                token=TOKEN,
            )
            print(f"  -> OK: {path}")
        except Exception as e:
            print(f"  -> FAILED: {e}")

print("\nDone!")
