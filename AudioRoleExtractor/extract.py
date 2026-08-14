#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
AudioRoleExtractor - Extract audio from video with AI-based voice separation.

Pipeline:
  Video -> FFmpeg extract -> Demucs (vocals/background) -> pyannote (speaker diarization)
        -> pitch analysis (gender classification) -> WAV output

Output depends on mode:
  Mode 1: seg.ogg (audio only, handled by AudioExtractor.exe)
  Mode 2: seg.ogg + seg_people.ogg + seg_background.ogg
  Mode 3: seg.ogg + seg_male.ogg + seg_female.ogg + seg_background.ogg

Usage:
  python extract.py <video_path> <start_ms> <end_ms> <output_dir> <seg_name> [options]

Options:
  --mode MODE        Extraction mode: 2=vocals+bg, 3=role-separated (default: 2)
  --hf_token TOKEN   HuggingFace token for model access
  --device DEVICE    Force device: 'cuda' or 'cpu' (default: auto-detect)
  --f0_threshold HZ  Pitch threshold for gender classification (default: 180)
"""

# Set HuggingFace mirror BEFORE any imports (for China users)
import os
if not os.environ.get("HF_ENDPOINT"):
    os.environ["HF_ENDPOINT"] = "https://hf-mirror.com"

import argparse
import sys
import subprocess
import tempfile
import shutil
import time
import warnings
import gc
import numpy as np

# Suppress torchcodec/torch warnings (we use FFmpeg directly)
warnings.filterwarnings("ignore", category=UserWarning)
os.environ["TORCHCODEC_NO_AUTO_LOAD"] = "1"
os.environ["HF_HUB_DISABLE_SYMLINKS_WARNING"] = "1"

# ============================================================
# Utility functions
# ============================================================

def log_memory(label=""):
    """Log current process memory usage for diagnostics."""
    try:
        import ctypes
        import ctypes.wintypes

        class PROCESS_MEMORY_COUNTERS(ctypes.Structure):
            _fields_ = [
                ("cb", ctypes.wintypes.DWORD),
                ("PageFaultCount", ctypes.wintypes.DWORD),
                ("PeakWorkingSetSize", ctypes.c_size_t),
                ("WorkingSetSize", ctypes.c_size_t),
                ("QuotaPeakPagedPoolUsage", ctypes.c_size_t),
                ("QuotaPagedPoolUsage", ctypes.c_size_t),
                ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t),
                ("QuotaNonPagedPoolUsage", ctypes.c_size_t),
                ("PagefileUsage", ctypes.c_size_t),
                ("PeakPagefileUsage", ctypes.c_size_t),
            ]

        psapi = ctypes.WinDLL("psapi", use_last_error=True)
        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

        pmc = PROCESS_MEMORY_COUNTERS()
        pmc.cb = ctypes.sizeof(PROCESS_MEMORY_COUNTERS)
        handle = kernel32.GetCurrentProcess()
        if psapi.GetProcessMemoryInfo(handle, ctypes.byref(pmc), pmc.cb):
            mem_mb = pmc.WorkingSetSize / (1024 * 1024)
            log(f"  [MEM] {label}: {mem_mb:.0f} MB")
        else:
            log(f"  [MEM] {label}: (failed to query)")
    except Exception as e:
        log(f"  [MEM] {label}: (error: {e})")

def force_unload_models():
    """Aggressively free all AI model references from memory."""
    import torch
    gc.collect()
    torch.cuda.empty_cache()
    gc.collect()
    # Clear any cached modules that might hold model references
    for mod_name in list(sys.modules.keys()):
        if 'demucs' in mod_name or 'pyannote' in mod_name:
            try:
                del sys.modules[mod_name]
            except Exception:
                pass
    gc.collect()
    torch.cuda.empty_cache()
    gc.collect()


def find_ffmpeg():
    """Find FFmpeg executable."""
    # Check PATH
    ffmpeg = shutil.which("ffmpeg")
    if ffmpeg:
        return ffmpeg
    # Check common locations on Windows
    common = [
        r"C:\ffmpeg\bin\ffmpeg.exe",
        r"C:\Program Files\ffmpeg\bin\ffmpeg.exe",
        r"C:\Program Files (x86)\ffmpeg\bin\ffmpeg.exe",
        os.path.join(os.environ.get("LOCALAPPDATA", ""), "ffmpeg", "bin", "ffmpeg.exe"),
    ]
    for p in common:
        if os.path.isfile(p):
            return p
    return None


def log(msg):
    """Print a log message."""
    print(f"[AudioRoleExtractor] {msg}", flush=True)


def log_error(msg):
    """Print an error message."""
    print(f"[AudioRoleExtractor] ERROR: {msg}", file=sys.stderr, flush=True)


def format_time(seconds):
    """Format seconds to MM:SS."""
    m = int(seconds) // 60
    s = seconds - m * 60
    return f"{m:02d}:{s:05.2f}"


# ============================================================
# Step 1: Extract audio from video using FFmpeg
# ============================================================

def extract_audio(video_path, output_wav, start_ms=0, end_ms=None):
    """Extract audio from video file using FFmpeg. Outputs mono 44100Hz PCM16 WAV."""
    ffmpeg = find_ffmpeg()
    if not ffmpeg:
        raise RuntimeError("FFmpeg not found. Please install FFmpeg and add to PATH.")

    cmd = [ffmpeg, "-y", "-i", video_path]
    if start_ms > 0:
        cmd.extend(["-ss", f"{start_ms / 1000.0:.3f}"])
    if end_ms is not None and end_ms > 0:
        duration_sec = (end_ms - start_ms) / 1000.0
        cmd.extend(["-t", f"{duration_sec:.3f}"])
    cmd.extend(["-vn", "-acodec", "pcm_s16le", "-ar", "44100", "-ac", "1", output_wav])

    log(f"Extracting audio: {os.path.basename(video_path)}")
    if start_ms > 0 or (end_ms and end_ms > 0):
        log(f"  Range: {start_ms}ms - {end_ms}ms")

    result = subprocess.run(cmd, capture_output=True, text=True)
    if result.returncode != 0:
        raise RuntimeError(f"FFmpeg failed: {result.stderr[-500:]}")
    if not os.path.isfile(output_wav):
        raise RuntimeError("FFmpeg did not produce output file.")

    file_size = os.path.getsize(output_wav)
    log(f"  Audio extracted: {file_size // 1024} KB")
    return output_wav


def extract_seg_ogg_ffmpeg(video_path, output_ogg, start_ms=0, end_ms=None):
    """Generate seg.ogg directly via FFmpeg - no Python memory needed.
    Outputs 22050Hz mono OGG Vorbis for small file size."""
    ffmpeg = find_ffmpeg()
    if not ffmpeg:
        raise RuntimeError("FFmpeg not found.")

    cmd = [ffmpeg, "-y", "-i", video_path]
    if start_ms > 0:
        cmd.extend(["-ss", f"{start_ms / 1000.0:.3f}"])
    if end_ms is not None and end_ms > 0:
        duration_sec = (end_ms - start_ms) / 1000.0
        cmd.extend(["-t", f"{duration_sec:.3f}"])
    cmd.extend(["-vn", "-acodec", "libvorbis", "-q:a", "3",
                "-ar", "22050", "-ac", "1", output_ogg])

    result = subprocess.run(cmd, capture_output=True, text=True)
    if result.returncode != 0:
        raise RuntimeError(f"FFmpeg seg.ogg failed: {result.stderr[-500:]}")
    if not os.path.isfile(output_ogg):
        raise RuntimeError("FFmpeg did not produce seg.ogg.")

    file_size = os.path.getsize(output_ogg)
    log(f"  Saved: {os.path.basename(output_ogg)} ({file_size // 1024} KB, OGG Vorbis 22050Hz mono, via FFmpeg)")


# ============================================================
# Step 2: Source separation with Demucs
# ============================================================

def separate_sources(audio_path, device):
    """Use Demucs to separate vocals from background. Memory-optimized for long audio."""
    import torch
    import demucs.separate

    # Estimate audio duration to choose chunk size
    import soundfile as sf
    info = sf.info(audio_path)
    duration_sec = info.duration
    del info

    # Adaptive segment size based on duration
    # Longer audio needs smaller segments to avoid OOM
    # --segment controls the model's internal processing window
    if duration_sec > 600:      # > 10 min
        seg_size = 2
    elif duration_sec > 300:    # > 5 min
        seg_size = 3
    else:
        seg_size = 5

    log(f"Separating vocals from background (Demucs)...")
    log(f"  Device: {device}")
    log(f"  Audio duration: {duration_sec:.0f}s -> segment={seg_size}s")

    out_dir = os.path.join(os.path.dirname(audio_path), "_demucs_output")
    os.makedirs(out_dir, exist_ok=True)

    demucs.separate.main([
        "--two-stems", "vocals",
        "-n", "htdemucs",
        "--device", device,
        "--segment", str(seg_size),
        "-o", out_dir,
        audio_path,
    ])

    # Demucs output: out_dir/htdemucs/<filename>/vocals.wav and no_vocals.wav
    stem_name = os.path.splitext(os.path.basename(audio_path))[0]
    stem_dir = os.path.join(out_dir, "htdemucs", stem_name)

    vocals_path = os.path.join(stem_dir, "vocals.wav")
    no_vocals_path = os.path.join(stem_dir, "no_vocals.wav")

    if not os.path.isfile(vocals_path):
        raise RuntimeError(f"Demucs did not produce vocals.wav in {stem_dir}")
    if not os.path.isfile(no_vocals_path):
        raise RuntimeError(f"Demucs did not produce no_vocals.wav in {stem_dir}")

    log("  Vocals and background separated.")
    return vocals_path, no_vocals_path


# ============================================================
# Step 3: Speaker diarization with pyannote
# ============================================================

def diarize_speakers(audio_path, hf_token, device):
    """Use pyannote.audio to identify who speaks when (2 speakers)."""
    from pyannote.audio import Pipeline
    from huggingface_hub import snapshot_download

    log("Running speaker diarization (pyannote)...")
    log(f"  Device: {device}")

    # Pre-download model files via mirror to avoid direct huggingface.co access
    model_id = "pyannote/speaker-diarization-3.1"
    pipeline = None

    # 1. Try offline first (models already cached) - instant, no network
    try:
        snapshot_download(
            repo_id="pyannote/speaker-diarization-community-1",
            local_files_only=True,
            token=hf_token,
        )
        model_path = snapshot_download(
            repo_id=model_id,
            local_files_only=True,
            token=hf_token,
        )
        log(f"  Model loaded from cache: {model_path}")
        pipeline = Pipeline.from_pretrained(model_path)
    except Exception:
        pass

    # 2. If not cached, download via mirror
    if pipeline is None:
        log(f"  Downloading model (mirror)...")
        try:
            snapshot_download(
                repo_id="pyannote/speaker-diarization-community-1",
                token=hf_token,
                endpoint=os.environ.get("HF_ENDPOINT")
            )
            model_path = snapshot_download(
                repo_id=model_id,
                token=hf_token,
                endpoint=os.environ.get("HF_ENDPOINT")
            )
            log(f"  Model cached at: {model_path}")
            pipeline = Pipeline.from_pretrained(model_path)
        except Exception as e:
            log(f"  Mirror download failed: {e}")

    # 3. Last resort: direct download from huggingface.co
    if pipeline is None:
        log(f"  Trying direct download...")
        try:
            pipeline = Pipeline.from_pretrained(model_id, token=hf_token)
        except TypeError:
            pipeline = Pipeline.from_pretrained(model_id, use_auth_token=hf_token)

    if device == "cuda":
        import torch
        pipeline.to(torch.device("cuda"))

    # Load audio manually to avoid torchcodec dependency
    import soundfile as sf
    import torch
    data, sample_rate = sf.read(audio_path, dtype='float32')
    if data.ndim == 1:
        waveform = torch.from_numpy(data).unsqueeze(0)  # mono -> (1, time)
    else:
        waveform = torch.from_numpy(data).T  # (channels, time)
    audio_input = {"waveform": waveform, "sample_rate": sample_rate}

    diarization = pipeline(audio_input, num_speakers=2)

    # Free pipeline and large tensors immediately after use
    del pipeline, waveform, data, audio_input
    gc.collect()
    try:
        import torch
        torch.cuda.empty_cache()
    except Exception:
        pass

    # New pyannote returns DiarizeOutput, extract actual diarization
    if hasattr(diarization, 'speaker_diarization'):
        diarization = diarization.speaker_diarization

    # Parse results into list of (start, end, speaker_id)
    segments = []
    for turn, _, speaker in diarization.itertracks(yield_label=True):
        segments.append((turn.start, turn.end, speaker))

    log(f"  Found {len(segments)} speech segments")
    speakers = set(s for _, _, s in segments)
    for spk in sorted(speakers):
        total = sum(e - s for s, e, sp in segments if sp == spk)
        log(f"    {spk}: {format_time(total)} total")

    return segments


# ============================================================
# Step 4: Gender classification by pitch analysis
# ============================================================

def classify_gender(vocals_path, segments, f0_threshold):
    """Classify each speaker as male or female by analyzing pitch (F0)."""
    import librosa

    log("Classifying speaker gender by pitch analysis...")

    # Load vocals audio
    y, sr = librosa.load(vocals_path, sr=None)

    # For each speaker, collect F0 values from their segments
    speaker_f0s = {}
    for start, end, speaker in segments:
        # Extract segment
        start_sample = int(start * sr)
        end_sample = int(end * sr)
        segment = y[start_sample:end_sample]

        # Skip very short segments (< 0.3s)
        if len(segment) < sr * 0.3:
            continue

        # Compute F0 using pyin
        f0, voiced_flag, voiced_probs = librosa.pyin(
            segment,
            fmin=librosa.note_to_hz("C2"),   # ~65 Hz
            fmax=librosa.note_to_hz("C6"),   # ~1047 Hz
            sr=sr
        )

        # Only use voiced frames
        f0_voiced = f0[voiced_flag] if voiced_flag is not None else f0[~np.isnan(f0)]
        f0_voiced = f0_voiced[~np.isnan(f0_voiced)]

        if len(f0_voiced) > 0:
            if speaker not in speaker_f0s:
                speaker_f0s[speaker] = []
            speaker_f0s[speaker].extend(f0_voiced.tolist())

    # Classify each speaker
    speaker_gender = {}
    for speaker in sorted(speaker_f0s.keys()):
        f0s = speaker_f0s[speaker]
        if len(f0s) == 0:
            log(f"  WARNING: No voiced frames for {speaker}, defaulting to male")
            speaker_gender[speaker] = "male"
            continue

        mean_f0 = np.mean(f0s)
        median_f0 = np.median(f0s)
        gender = "male" if median_f0 < f0_threshold else "female"
        speaker_gender[speaker] = gender
        log(f"  {speaker}: median F0 = {median_f0:.1f} Hz -> {gender}")

    # Verify we have both genders
    genders_found = set(speaker_gender.values())
    if "male" not in genders_found:
        log("  WARNING: No male speaker detected. Check --f0_threshold if result is wrong.")
    if "female" not in genders_found:
        log("  WARNING: No female speaker detected. Check --f0_threshold if result is wrong.")

    return speaker_gender


# ============================================================
# Step 5: Generate output OGG files
# ============================================================

def load_audio_mono_resampled(filepath, target_sr, chunk_sec=30):
    """Load audio file, convert to mono, and resample - all in chunks to minimize memory.
    Returns (data, target_sr) as float32 numpy array.
    Peak memory: ~chunk_sec * sr * 4 bytes instead of full file."""
    import soundfile as sf
    import librosa

    with sf.SoundFile(filepath) as f:
        sr = f.samplerate
        channels = f.channels
        total_frames = len(f)
        duration_sec = total_frames / sr

        # Pre-calculate output size
        ratio = target_sr / sr
        total_out = int(np.ceil(total_frames * ratio))

        log(f"    File: {os.path.basename(filepath)}")
        log(f"    Source: {sr}Hz, {channels}ch, {duration_sec:.0f}s, {total_frames} frames")
        log(f"    Target: {target_sr}Hz mono, {total_out} samples ({total_out * 4 / 1024 / 1024:.1f} MB)")
        log_memory("before alloc")

        result = np.zeros(total_out, dtype=np.float32)
        log_memory("after alloc")

        chunk_frames = sr * chunk_sec
        pos = 0
        out_pos = 0

        while pos < total_frames:
            read_n = min(chunk_frames, total_frames - pos)
            f.seek(pos)
            chunk = f.read(frames=read_n, dtype='float32')

            # Stereo to mono
            if channels > 1 and chunk.ndim > 1:
                chunk = np.mean(chunk, axis=1)

            # Resample this chunk
            if sr != target_sr:
                chunk = librosa.resample(chunk, orig_sr=sr, target_sr=target_sr)

            end_pos = min(out_pos + len(chunk), total_out)
            result[out_pos:end_pos] = chunk[:end_pos - out_pos]
            out_pos = end_pos
            pos += read_n

    log_memory("chunked load done")
    return result, target_sr


def write_ogg_via_ffmpeg(audio_data, sample_rate, output_path):
    """Encode float32 numpy array to OGG Vorbis using FFmpeg pipe.
    Avoids libsndfile's OGG encoder which can crash on long audio."""
    ffmpeg = find_ffmpeg()
    if not ffmpeg:
        raise RuntimeError("FFmpeg not found.")

    cmd = [
        ffmpeg, "-y",
        "-f", "f32le",            # raw float32 PCM
        "-ar", str(sample_rate),
        "-ac", "1",               # mono
        "-i", "pipe:0",           # read from stdin
        "-c:a", "libvorbis",
        "-q:a", "3",
        output_path
    ]

    pcm_bytes = audio_data.astype(np.float32).tobytes()
    result = subprocess.run(cmd, input=pcm_bytes, capture_output=True)
    if result.returncode != 0:
        stderr_text = result.stderr.decode('utf-8', errors='replace')[-500:]
        raise RuntimeError(f"FFmpeg OGG encoding failed: {stderr_text}")
    if not os.path.isfile(output_path):
        raise RuntimeError("FFmpeg did not produce output file.")

    file_size = os.path.getsize(output_path)
    log(f"    Saved: {os.path.basename(output_path)} ({file_size // 1024} KB, via FFmpeg)")


def generate_outputs(vocals_path, no_vocals_path, segments, speaker_gender, output_dir, base_name, mode):
    """Generate OGG files based on mode.
    Mode 2: people (all vocals) + background
    Mode 3: male + female + background
    Memory-optimized: chunked loading + resampling to avoid OOM on long audio."""

    OUTPUT_SR = 22050  # downsample target (human voice only needs ~11kHz)

    log("Generating output OGG files...")

    # Load vocals: chunked read + mono + resample (peak ~15 MB instead of ~588 MB)
    log("  Loading vocals (chunked)...")
    vocals_data, _ = load_audio_mono_resampled(vocals_path, OUTPUT_SR)

    total_samples = len(vocals_data)
    log(f"  Vocals: {total_samples / OUTPUT_SR:.1f}s at {OUTPUT_SR}Hz mono")

    # Create tracks at target sample rate (much smaller than original rate)
    people_track = np.zeros(total_samples, dtype=np.float32)
    male_track = np.zeros(total_samples, dtype=np.float32) if mode == 3 else None
    female_track = np.zeros(total_samples, dtype=np.float32) if mode == 3 else None

    # Map speaker to gender
    male_speakers = [s for s, g in speaker_gender.items() if g == "male"]
    female_speakers = [s for s, g in speaker_gender.items() if g == "female"]

    # Fill in speech segments
    for start, end, speaker in segments:
        start_sample = int(start * OUTPUT_SR)
        end_sample = min(int(end * OUTPUT_SR), total_samples)
        start_sample = max(0, start_sample)

        if start_sample >= end_sample:
            continue

        segment_data = vocals_data[start_sample:end_sample]

        # Always add to people track
        people_track[start_sample:end_sample] = segment_data

        if mode == 3:
            if speaker in male_speakers:
                male_track[start_sample:end_sample] = segment_data
            elif speaker in female_speakers:
                female_track[start_sample:end_sample] = segment_data

    # Free vocals data - no longer needed
    del vocals_data
    gc.collect()

    # Load background: same chunked approach
    log("  Loading background (chunked)...")
    bg_data, _ = load_audio_mono_resampled(no_vocals_path, OUTPUT_SR)
    gc.collect()

    # Ensure same length
    min_len = min(len(people_track), len(bg_data))
    people_track = people_track[:min_len]
    bg_data = bg_data[:min_len]
    if mode == 3:
        male_track = male_track[:min_len]
        female_track = female_track[:min_len]

    # Write output files based on mode (OGG via FFmpeg to avoid libsndfile OGG crashes)
    people_path = os.path.join(output_dir, f"{base_name}_people.ogg")
    bg_path = os.path.join(output_dir, f"{base_name}_background.ogg")

    if mode == 2:
        log("  Writing people.ogg via FFmpeg...")
        write_ogg_via_ffmpeg(people_track, OUTPUT_SR, people_path)
        del people_track
        log("  Writing background.ogg via FFmpeg...")
        write_ogg_via_ffmpeg(bg_data, OUTPUT_SR, bg_path)
        del bg_data
    elif mode == 3:
        male_path = os.path.join(output_dir, f"{base_name}_male.ogg")
        female_path = os.path.join(output_dir, f"{base_name}_female.ogg")
        log("  Writing male.ogg via FFmpeg...")
        write_ogg_via_ffmpeg(male_track, OUTPUT_SR, male_path)
        del male_track
        log("  Writing female.ogg via FFmpeg...")
        write_ogg_via_ffmpeg(female_track, OUTPUT_SR, female_path)
        del female_track
        log("  Writing background.ogg via FFmpeg...")
        write_ogg_via_ffmpeg(bg_data, OUTPUT_SR, bg_path)
        del bg_data
    gc.collect()

    duration = min_len / OUTPUT_SR
    log(f"  Output: {OUTPUT_SR}Hz mono float32 (memory-optimized)")
    if mode == 3:
        log(f"  Male voice:      {os.path.basename(male_path)} ({format_time(duration)})")
        log(f"  Female voice:    {os.path.basename(female_path)} ({format_time(duration)})")
    else:
        log(f"  All voices:      {os.path.basename(people_path)} ({format_time(duration)})")
    log(f"  Background:      {os.path.basename(bg_path)} ({format_time(duration)})")

    if mode == 3:
        return male_path, female_path, bg_path
    return people_path, bg_path


# ============================================================
# Main pipeline
# ============================================================

def main():
    parser = argparse.ArgumentParser(
        description="Extract male voice, female voice, and background from video.",
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog="""
Examples:
  python extract.py video.mp4 0 60000 ./output segment1 --mode 2 --hf_token hf_xxxxx
  python extract.py video.mp4 5000 30000 ./output myseg --mode 3 --device cpu
        """
    )
    parser.add_argument("video_path", help="Path to the video file")
    parser.add_argument("start_ms", type=int, help="Start time in milliseconds")
    parser.add_argument("end_ms", type=int, help="End time in milliseconds")
    parser.add_argument("output_dir", help="Output directory for WAV files")
    parser.add_argument("seg_name", help="Segment name, used as prefix for output files")
    parser.add_argument("--mode", type=int, default=2, choices=[2, 3],
                        help="Extraction mode: 2=vocals+bg, 3=role-separated (default: 2)")
    parser.add_argument("--hf_token", type=str, default=None,
                        help="HuggingFace token (or set HF_TOKEN env var)")
    parser.add_argument("--device", type=str, default=None,
                        help="Force device: 'cuda' or 'cpu' (default: auto)")
    parser.add_argument("--f0_threshold", type=float, default=180.0,
                        help="Pitch threshold for gender classification in Hz (default: 180)")

    args = parser.parse_args()

    # Validate inputs
    if not os.path.isfile(args.video_path):
        log_error(f"Video file not found: {args.video_path}")
        sys.exit(1)

    if args.end_ms <= args.start_ms:
        log_error("end_ms must be greater than start_ms")
        sys.exit(1)

    os.makedirs(args.output_dir, exist_ok=True)

    # Get HuggingFace token
    hf_token = args.hf_token or os.environ.get("HF_TOKEN")
    if not hf_token:
        log_error("HuggingFace token required for pyannote models.")
        log_error("Set HF_TOKEN environment variable or use --hf_token argument.")
        log_error("Get your token at: https://huggingface.co/settings/tokens")
        sys.exit(1)

    # Check Python bitness
    import struct
    bitness = struct.calcsize("P") * 8
    log(f"Python: {bitness}-bit")
    if bitness == 32:
        log_error("WARNING: Running 32-bit Python! Maximum memory is ~2GB.")
        log_error("For long videos, install 64-bit Python from https://www.python.org/")

    # Auto-detect device
    if args.device:
        device = args.device
    else:
        import torch
        device = "cuda" if torch.cuda.is_available() else "cpu"
        if device == "cpu" and torch.cuda.is_available() is False:
            # Check if NVIDIA GPU exists but CUDA wasn't installed
            try:
                subprocess.run(["nvidia-smi", "--query-gpu=name", "--format=csv,noheader"],
                               capture_output=True, check=True)
                log("WARNING: NVIDIA GPU detected but PyTorch CUDA not available.")
                log("  Reinstall PyTorch with CUDA: pip install torch torchaudio")
            except Exception:
                pass  # No NVIDIA GPU, CPU is correct

    log(f"=== AudioRoleExtractor ===")
    log(f"Video: {args.video_path}")
    log(f"Range: {args.start_ms}ms - {args.end_ms}ms")
    log(f"Segment: {args.seg_name}")
    log(f"Output: {args.output_dir}")
    log(f"Device: {device}")

    # Estimate audio duration for memory warning
    duration_min = (args.end_ms - args.start_ms) / 60000.0
    log(f"Duration: {duration_min:.1f} minutes")
    if duration_min > 10:
        log(f"WARNING: Long audio ({duration_min:.0f}min). Using aggressive memory savings.")
        log(f"  If OOM persists, consider processing shorter segments.")
    start_time = time.time()

    # Create temp directory for intermediate files
    temp_dir = tempfile.mkdtemp(prefix="audiorextract_")
    base_name = args.seg_name
    try:
        # Step 1: Extract audio
        log("=== Step 1/5: Extract audio ===")
        audio_path = os.path.join(temp_dir, "full_audio.wav")
        extract_audio(args.video_path, audio_path, args.start_ms, args.end_ms)

        # Save seg.ogg to output directory - use FFmpeg directly (zero Python memory)
        log("=== Generating seg.ogg (via FFmpeg) ===")
        seg_ogg_path = os.path.join(args.output_dir, f"{base_name}.ogg")
        extract_seg_ogg_ffmpeg(args.video_path, seg_ogg_path, args.start_ms, args.end_ms)

        # Backward compat: remove old .wav if it exists from previous version
        old_wav = os.path.join(args.output_dir, f"{base_name}.wav")
        if os.path.isfile(old_wav):
            try:
                os.remove(old_wav)
                log(f"  Removed old WAV: {os.path.basename(old_wav)}")
            except Exception:
                pass

        # Step 2: Separate vocals from background
        log("=== Step 2/5: Separate vocals (Demucs) ===")
        log_memory("before Demucs")
        vocals_path, no_vocals_path = separate_sources(audio_path, device)
        log_memory("after Demucs")
        force_unload_models()
        log_memory("after cleanup")

        # Step 3: Speaker diarization
        log("=== Step 3/5: Speaker diarization (pyannote) ===")
        log_memory("before pyannote")
        segments = diarize_speakers(vocals_path, hf_token, device)
        log_memory("after pyannote")
        force_unload_models()
        log_memory("after cleanup")
        if len(segments) == 0:
            log_error("No speech segments detected. The video may not contain speech.")
            sys.exit(2)

        # Step 4: Gender classification
        log("=== Step 4/5: Gender classification ===")
        log_memory("before gender")
        speaker_gender = classify_gender(vocals_path, segments, args.f0_threshold)
        log_memory("after gender")

        # Step 5: Generate output files
        log("=== Step 5/5: Generate output files ===")
        log_memory("before output")
        result = generate_outputs(
            vocals_path, no_vocals_path, segments, speaker_gender,
            args.output_dir, base_name, args.mode
        )

        elapsed = time.time() - start_time
        log(f"=== Done in {elapsed:.1f}s ===")
        log(f"Output dir: {args.output_dir}")

    except MemoryError:
        log_error("OUT OF MEMORY! The audio is too long for available RAM.")
        log_error("Try processing shorter segments (e.g., 5 minutes at a time).")
        sys.exit(14)
    except Exception as e:
        log_error(f"Unexpected error: {type(e).__name__}: {e}")
        import traceback
        traceback.print_exc()
        sys.exit(15)
    finally:
        # Clean up temp directory
        try:
            shutil.rmtree(temp_dir)
        except Exception:
            pass


if __name__ == "__main__":
    main()
