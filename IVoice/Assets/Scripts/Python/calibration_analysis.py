#!/usr/bin/env python3
import sys, os, json, warnings, io, contextlib
warnings.filterwarnings("ignore", category=UserWarning)

import numpy as np
import torch
import torchaudio
import soundfile as sf
import pandas as pd
import pysptk  # pitch: SWIPE
import tempfile
import shutil
import wave
from pydub import AudioSegment
from pydub.silence import detect_nonsilent

# ----------------------------
# Args
# ----------------------------
if len(sys.argv) < 4:
    print("Usage: calibration_analysis.py <input_wav> <output_csv> <mode> [background_threshold_dBFS]")
    sys.exit(1)

input_wav = sys.argv[1]
output_csv = sys.argv[2]
mode = sys.argv[3].lower()
background_threshold_dBFS = float(sys.argv[4]) if len(sys.argv) > 4 else -40.0  # negative dBFS (noise floor)

os.makedirs(os.path.dirname(output_csv), exist_ok=True)
clean_audio_path = output_csv.replace(".csv", "_clean.wav")
raw_audio_path   = output_csv.replace(".csv", "_raw.wav")

# ----------------------------
# Constants / params
# ----------------------------
PROC_SR   = 16000
FRAME_DUR = 0.03
HOP_SAMP  = int(round(FRAME_DUR * PROC_SR))

# SWIPE
F0_MIN = 75.0
F0_MAX = 500.0

# Loudness (K-weighted) – we’ll output **positive dB** for sustained/sentence
LOUDNESS_OFFSET_DB = 100.0  # keep > 0 for plotting

# ----------------------------
# Helpers
# ----------------------------
def load_mono_16k(path):
    wav, sr = torchaudio.load(path)  # (C, T)
    if wav.shape[0] > 1:
        wav = wav.mean(dim=0, keepdim=True)
    if sr != PROC_SR:
        wav = torchaudio.functional.resample(wav, sr, PROC_SR)
    return wav.squeeze(0), PROC_SR

def save_wav_pcm16(path, y, sr):
    """
    Robust PCM_16 writer with atomic replace:
      1) torchaudio.save (preferred)
      2) soundfile.write (fallback)
      3) wave module (last resort)
    Accepts torch Tensor (1D or 2D [T] or [C,T]) or numpy (same).
    """
    # ---- normalize to float32 numpy, shape [T] or [T,] ----
    if isinstance(y, torch.Tensor):
        y_np = y.detach().cpu().numpy()
    else:
        y_np = np.asarray(y)

    # Guard: empty => write 1 sample of silence (FMOD hates 0-length)
    if y_np.size == 0:
        y_np = np.zeros(1, dtype=np.float32)

    # Ensure mono 1D (libs often expect [T] or [1,T])
    if y_np.ndim == 2:
        # If [C,T], make mono
        if y_np.shape[0] <= y_np.shape[1]:  # ambiguous, assume [T,C] or [C,T]
            # collapse any second dim by mean
            if y_np.shape[1] == 1:
                y_np = y_np[:, 0]
            else:
                y_np = y_np.mean(axis=-1)
        else:
            y_np = y_np.mean(axis=0)
    y_np = y_np.astype(np.float32, copy=False)

    # Clip to [-1,1] just in case
    y_np = np.clip(y_np, -1.0, 1.0)

    # Atomic write
    dirpath = os.path.dirname(path)
    os.makedirs(dirpath, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=dirpath, suffix=".wav", delete=False) as tmp:
        tmpname = tmp.name

    try:
        # --- 1) torchaudio.save ---
        try:
            y_t = torch.from_numpy(y_np).unsqueeze(0)  # [1, T]
            torchaudio.save(
                tmpname, y_t, int(sr),
                encoding="PCM_S", bits_per_sample=16, format="wav"
            )
        except Exception:
            # --- 2) soundfile.write fallback ---
            try:
                sf.write(tmpname, y_np, int(sr), format="WAV", subtype="PCM_16")
            except Exception:
                # --- 3) wave module (int16) ---
                pcm16 = (np.clip(y_np, -1.0, 1.0) * 32767.0).astype(np.int16)
                with wave.open(tmpname, "wb") as wf:
                    wf.setnchannels(1)
                    wf.setsampwidth(2)  # 16-bit
                    wf.setframerate(int(sr))
                    wf.writeframes(pcm16.tobytes())

        # move into place atomically
        shutil.move(tmpname, path)
    finally:
        if os.path.exists(tmpname):
            try:
                os.remove(tmpname)
            except:
                pass

def swipe_f0_series(x_np, sr):
    if x_np.size == 0:
        return np.zeros(0, dtype=np.float32)
    f0 = pysptk.swipe(
        x_np.astype(np.float64),
        fs=sr,
        hopsize=HOP_SAMP,
        min=F0_MIN,
        max=F0_MAX,
        otype='f0'
    )
    f0 = np.where(np.isfinite(f0) & (f0 > 0), f0, 0.0)
    return f0.astype(np.float32)

def _k_weight_block(x_t, sr):
    """K-weighting using ops available in most torchaudio versions."""
    # High-pass ~60 Hz
    y = torchaudio.functional.highpass_biquad(x_t, sr, cutoff_freq=60.0)
    # Try highshelf_biquad; if not present, use treble_biquad as a shelf-ish proxy
    if hasattr(torchaudio.functional, "highshelf_biquad"):
        y = torchaudio.functional.highshelf_biquad(y, sr, cutoff_freq=4000.0, gain_db=4.0)
    elif hasattr(torchaudio.functional, "treble_biquad"):
        # center freq ~4 kHz, gentle Q
        y = torchaudio.functional.treble_biquad(y, sr, gain=4.0, central_freq=4000.0, Q=0.707)
    else:
        # Fallback pre-emphasis (light HF tilt)
        y = y - 0.97 * torch.nn.functional.pad(y, (1, 0))[:, : y.shape[-1]]
    return y

def k_weighted_db_pos(frame_np, sr):
    """Approximate BS.1770 K-weighted short-term dB, shifted positive."""
    if frame_np.size == 0:
        return 0.0
    x_t = torch.from_numpy(frame_np.astype(np.float32)).unsqueeze(0)  # (1, T)
    y = _k_weight_block(x_t, sr)
    rms = torch.sqrt(torch.mean(y ** 2) + 1e-12)
    dbfs = 20.0 * torch.log10(rms + 1e-12)
    return float(dbfs.item() + LOUDNESS_OFFSET_DB)

def rms_dbfs(frame_np):
    """Simple RMS dBFS (negative), for noise/background."""
    if frame_np.size == 0:
        return -120.0
    rms = np.sqrt(np.mean(frame_np ** 2) + 1e-12)
    return 20.0 * np.log10(rms + 1e-12)

def extract_table(x_np, sr, *, loudness_mode="k_weighted_pos"):
    """
    Build a table with columns: frame_time_s, pitch_Hz, loudness_dB, t_0
    - loudness_mode: 'k_weighted_pos' or 'rms_dbfs'
    """
    N = x_np.shape[0]
    num_frames = int(np.floor((N - 1) / HOP_SAMP)) + 1 if N > 0 else 0
    f0 = swipe_f0_series(x_np, sr)
    if f0.size != num_frames:
        L = min(num_frames, f0.size)
        f0 = f0[:L]
        num_frames = L

    rows = []
    t0_clock = 0.0
    for i in range(num_frames):
        start = i * HOP_SAMP
        end   = min(start + HOP_SAMP, N)
        frame = x_np[start:end]

        loud_i = k_weighted_db_pos(frame, sr) if loudness_mode == "k_weighted_pos" else rms_dbfs(frame)
        pitch_i = float(f0[i])

        if pitch_i > 0.0:
            t0_val = round(t0_clock, 3)
            t0_clock += FRAME_DUR
        else:
            t0_val = ""

        rows.append({
            "frame_time_s": round(i * FRAME_DUR, 3),
            "pitch_Hz": pitch_i,
            "loudness_dB": loud_i,
            "t_0": t0_val
        })

    return pd.DataFrame(rows)

def merge_and_pad_timestamps(ts, sr, *, max_gap_ms=120, pad_ms=60):
    """
    Merge Silero timestamp dicts when gaps are tiny; pad each segment.
    ts: list of {"start": sample_idx, "end": sample_idx} in samples @ sr
    Returns new list of {"start": ..., "end": ...} (int, clamped 0..len)
    """
    if not ts:
        return []

    # sort just in case
    ts = sorted(ts, key=lambda d: d["start"])

    # merge small gaps
    merged = []
    gap_samp = int(round(max_gap_ms / 1000.0 * sr))
    for seg in ts:
        if not merged:
            merged.append(dict(seg))
            continue
        if seg["start"] - merged[-1]["end"] <= gap_samp:
            merged[-1]["end"] = max(merged[-1]["end"], seg["end"])
        else:
            merged.append(dict(seg))

    # pad
    pad_samp = int(round(pad_ms / 1000.0 * sr))
    for seg in merged:
        seg["start"] = max(0, seg["start"] - pad_samp)
        seg["end"]   = seg["end"] + pad_samp
    return merged


def vad_collect_chunks_multi_pass(wav_1d_t, sr, model, utils):
    """
    VAD-only collection with progressively looser settings if too short.
    Returns np.ndarray mono audio of concatenated voiced regions (or empty).
    """
    (get_speech_timestamps, _, _, _, collect_chunks) = utils

    # passes: (threshold, min_speech_ms, min_sil_ms, pad_ms, merge_gap_ms)
    passes = [
        # your “good defaults”
        (0.35, 150, 150,  50, 120),
        # slightly more permissive
        (0.30, 120, 120,  70, 150),
        # permissive for soft talkers / noisy mics
        (0.25, 100, 100, 100, 180),
    ]

    for (thr, min_sp_ms, min_sil_ms, pad_ms, merge_gap_ms) in passes:
        with torch.no_grad():
            ts = get_speech_timestamps(
                wav_1d_t.unsqueeze(0), model, sampling_rate=sr,
                threshold=thr,
                min_speech_duration_ms=min_sp_ms,
                min_silence_duration_ms=min_sil_ms,
                speech_pad_ms=0  # we’ll pad manually
            )
        if not ts:
            continue

        ts2 = merge_and_pad_timestamps(ts, sr, max_gap_ms=merge_gap_ms, pad_ms=pad_ms)
        if not ts2:
            continue

        # collect voiced chunks manually (so we use our merged/padded segments)
        x = wav_1d_t.detach().cpu().numpy()
        pieces = []
        for seg in ts2:
            s = max(0, seg["start"])
            e = min(x.shape[0], seg["end"])
            if e > s:
                pieces.append(x[s:e])
        if not pieces:
            continue

        voiced = np.concatenate(pieces, axis=0)
        # if still too short, try next pass
        dur_ms = 1000.0 * (voiced.size / float(sr))
        if dur_ms < 300.0:
            continue

        return voiced.astype(np.float32)

    # all passes failed → return empty (caller decides)
    return np.zeros(0, dtype=np.float32)


# ----------------------------
# Load / preprocess
# ----------------------------
wav, sr = load_mono_16k(input_wav)
save_wav_pcm16(raw_audio_path, wav, sr)

# ----------------------------
# Modes
# ----------------------------
if mode == "background":
    # Write CSV with **RMS dBFS (negative)** in loudness_dB column
    x = wav.detach().cpu().numpy()
    df = extract_table(x, sr, loudness_mode="rms_dbfs")
    df.to_csv(output_csv, index=False)
    print(f"[INFO] Background CSV saved (loudness_dB = RMS dBFS).")

elif mode == "sustained":
    # Use pydub to find non-silent region (indexes in ms), then slice samples and save PCM_16
    x_np = wav.detach().cpu().numpy()
    audio = AudioSegment(
        (x_np * 32767.0).astype(np.int16).tobytes(), frame_rate=sr, sample_width=2, channels=1
    )
    nonsilent = detect_nonsilent(audio, min_silence_len=500, silence_thresh=background_threshold_dBFS)
    if not nonsilent:
        print("[WARN] No nonsilent segments detected; using full audio.")
        start_ms, end_ms = 0, len(audio)
    else:
        start_ms, end_ms = nonsilent[0][0], nonsilent[-1][1]

    # Convert ms->sample indices and slice directly (avoids pydub.export)
    start_samp = max(0, int(round(start_ms / 1000.0 * sr)))
    end_samp   = min(x_np.size, int(round(end_ms / 1000.0 * sr)))
    trimmed_np = x_np[start_samp:end_samp]
    if trimmed_np.size == 0:
        print("[WARN] Trim produced empty signal; using full audio.")
        trimmed_np = x_np

    save_wav_pcm16(clean_audio_path, trimmed_np, sr)

    # CSV with **K-weighted positive dB**
    df = extract_table(trimmed_np, sr, loudness_mode="k_weighted_pos")
    df.to_csv(output_csv, index=False)
    print(f"[INFO] Sustained clean features saved to {output_csv}")

elif mode == "sentence":
    try:
        # Load Silero VAD quietly
        with contextlib.redirect_stderr(io.StringIO()):
            vad_model, vad_utils = torch.hub.load('snakers4/silero-vad', 'silero_vad', force_reload=False)

        # VAD-only, multi-pass with merges/padding
        clean_np = vad_collect_chunks_multi_pass(wav, sr, vad_model, vad_utils)

        if clean_np.size == 0:
            print("[INFO] No voiced segments detected by Silero (after multi-pass).")
            sys.exit(0)

        # Write WAV for Unity to inspect (robust PCM16 writer you already added)
        save_wav_pcm16(clean_audio_path, clean_np, sr)

        # Build CSV from memory (no re-open): SWIPE pitch + K-weighted positive dB
        df = extract_table(clean_np, sr, loudness_mode="k_weighted_pos")
        df.to_csv(output_csv, index=False)
        print(f"[INFO] Sentence clean features saved to {output_csv}")

    except Exception as e:
        import traceback
        traceback.print_exc()
        print(f"[ERROR] VAD error: {e}")
        sys.exit(1)



else:
    print(f"[ERROR] Unknown mode: {mode}")
    sys.exit(1)

print(f"[INFO] {mode} features saved to {output_csv}")
