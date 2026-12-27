#!/usr/bin/env python3
# Low-latency realtime streamer with optional Silero VAD, throttled heavy metrics,
# and truncated Vosk STT (last N words).
# Usage: real_time_stream.py <calibration_json> [cpp|cpps]

import os
os.environ.setdefault("OMP_NUM_THREADS", "1")
os.environ.setdefault("MKL_NUM_THREADS", "1")

import sys
import io
import json
import struct
import warnings
import contextlib
import traceback

warnings.filterwarnings("ignore", category=UserWarning)

import numpy as np
import torch
torch.set_num_threads(1)
torch.set_num_interop_threads(1)
import torchaudio
import pysptk  # pip install pysptk

# ---------------------------------------------------------
# Speed knobs via environment (safe defaults if not set)
# ---------------------------------------------------------
METRIC_STRIDE   = int(os.getenv("RTV_METRIC_STRIDE", "5"))   # HNR/Jitter/Shimmer cadence (frames)
VAD_STRIDE      = int(os.getenv("RTV_VAD_STRIDE", "6"))      # Silero VAD cadence (frames)
CPPS_STRIDE     = int(os.getenv("RTV_CPPS_STRIDE", "15"))    # CPPS cadence (frames)
DISABLE_SILERO  = os.getenv("RTV_DISABLE_SILERO", "0") == "1"

# ---------- Praat / Parselmouth (CPP/CPPS, HNR, jitter, shimmer) ----------
try:
    import parselmouth # pip install praat-parselmouth
    from parselmouth.praat import call
    _pm_ok = True
except Exception:
    _pm_ok = False

# =========================================================
# Args: real_time_stream.py <calibration_json> [cpp|cpps]
# 'cpp' field mirrors the selected variant; we ALSO emit
# cpp_cpp (CPP) and cpp_cpps (CPPS) every line.
# =========================================================

if len(sys.argv) < 2 or len(sys.argv) > 3:
    print("Usage: real_time_stream.py <calibration_json> [cpp|cpps]", file=sys.stderr)
    sys.exit(1)

calib_path = sys.argv[1]
cpp_variant = (sys.argv[2].lower() if len(sys.argv) == 3 else "cpps")
USE_CPPS = (cpp_variant == "cpps")

if not os.path.exists(calib_path):
    print(f"[ERROR] Calibration JSON not found: {calib_path}", file=sys.stderr)
    sys.exit(1)

with open(calib_path, "r") as f:
    calib = json.load(f)

bg_threshold            = float(calib.get("backgroundThreshold", -35.0))
sustained_avg_pitch     = float(calib.get("sustainedAvgPitch", 0.0))
sustained_avg_loudness  = float(calib.get("sustainedAvgLoudness", 0.0))
sentence_avg_pitch      = float(calib.get("sentenceAvgPitch", 0.0))
sentence_avg_loudness   = float(calib.get("sentenceAvgLoudness", 0.0))

# --------- Stream / analysis params ---------
FRAME_DUR = 0.03
PROC_SR   = 16000
HOP_SAMP  = int(round(FRAME_DUR * PROC_SR))

SWIPE_WIN_SEC  = 0.12
SWIPE_WIN_SAMP = int(round(SWIPE_WIN_SEC * PROC_SR))

VAD_WIN_SEC    = 1.5
VAD_WIN_SAMP   = int(round(VAD_WIN_SEC * PROC_SR))

F0_MIN = 75.0
F0_MAX = 500.0

LOUDNESS_OFFSET_DB = 100.0
THRESHOLD_DB_OFFSET = 3.0
SUSTAINED_DB_THRESHOLD = bg_threshold + THRESHOLD_DB_OFFSET

# --------- Silero VAD (optional) ---------
silero_ready = False
VAD_THRESH     = 0.15
MIN_SPEECH_MS  = 20
MIN_SIL_MS     = 60
if not DISABLE_SILERO:
    try:
        with contextlib.redirect_stderr(io.StringIO()):
            vad_model, vad_utils = torch.hub.load('snakers4/silero-vad', 'silero_vad', force_reload=False)
        (get_speech_timestamps, save_audio, read_audio, VADIterator, collect_chunks) = vad_utils
        silero_ready = True
    except Exception as e:
        print(f"[WARN] Silero VAD unavailable: {e}", file=sys.stderr)
        silero_ready = False

# --------- I/O helpers ---------
def to_float32_array(b): return np.frombuffer(b, dtype=np.float32)

def resample_np(x_np, from_sr, to_sr):
    if from_sr == to_sr:
        return x_np
    t = torch.from_numpy(x_np).unsqueeze(0)
    out = torchaudio.functional.resample(t, from_sr, to_sr)
    return out.squeeze(0).numpy()

# --------- Pitch (pysptk.swipe) ---------
def compute_f0_swipe(buf_np, sr):
    min_len = max(int(sr / F0_MIN * 2.0), HOP_SAMP * 2)
    if buf_np.size < min_len:
        return 0.0
    try:
        f0 = pysptk.swipe(
            buf_np.astype(np.float64),
            fs=sr, hopsize=HOP_SAMP,
            min=F0_MIN, max=F0_MAX,
            otype='f0'
        )
        k = min(3, f0.size)
        if k > 0:
            tail = f0[-k:]
            tail = tail[np.isfinite(tail) & (tail > 0)]
            if tail.size > 0:
                return float(np.median(tail))
        return 0.0
    except Exception:
        return 0.0

# --------- Loudness (K-ish, positive dB) ---------
def _k_weight_block(x_t, sr):
    y = torchaudio.functional.highpass_biquad(x_t, sr, cutoff_freq=60.0)
    if hasattr(torchaudio.functional, "treble_biquad"):
        y = torchaudio.functional.treble_biquad(y, sr, gain=4.0, central_freq=4000.0, Q=0.707)
    else:
        # simple preemphasis fallback
        y = y - 0.97 * torch.nn.functional.pad(y, (1, 0))[:, : y.shape[-1]]
    return y

def k_weighted_db_pos(frame_np, sr):
    if frame_np.size == 0:
        return 0.0
    x_t = torch.from_numpy(frame_np.astype(np.float32)).unsqueeze(0)
    y = _k_weight_block(x_t, sr)
    rms = torch.sqrt(torch.mean(y ** 2) + 1e-12)
    dbfs = 20.0 * torch.log10(rms + 1e-12)
    return float(dbfs.item() + LOUDNESS_OFFSET_DB)

def simple_rms_db(block_np):
    rms = np.sqrt(np.mean(block_np ** 2) + 1e-10)
    return 20.0 * np.log10(rms + 1e-12)

def _safe(val, default=0.0):
    return float(val) if (val is not None and np.isfinite(val)) else default

# --------- CPP/CPPS (compute both, slice just before the end) ---------
def compute_cpp_metrics(clean_ring, sr):
    """Return (cpp_cpp, cpp_cpps)."""
    if not _pm_ok or clean_ring.size < int(0.06 * sr):
        return 0.0, 0.0
    try:
        snd = parselmouth.Sound(clean_ring, sr)
        dur = snd.get_total_duration()
        if dur <= 0.06:
            return 0.0, 0.0

        # Build cepstrogram once
        pcg = call(snd, "To PowerCepstrogram", 60.0, FRAME_DUR, 5000.0, 50.0)

        # Slice a tiny epsilon before the end to avoid boundary issues
        t_slice = max(1e-4, dur - 1e-4)

        # CPP (classic, from a slice)
        ceps = call(pcg, "To PowerCepstrum (slice)", t_slice)
        cpp_cpp = call(ceps, "Get peak prominence",
                       60.0, 333.3,
                       "parabolic", 0.001, 0.05, "straight", "robust slow")
        cpp_cpp = _safe(cpp_cpp, 0.0)

        # CPPS (time-smoothed variant)
        cpp_cpps = call(
            pcg, "Get CPPS",
            True,            # include power normalization
            0.05,            # time smoothing
            0.005,           # quefrency smoothing
            60.0, 333.3,     # pitch floor/ceil
            0.05,            # tolerance
            "parabolic",
            0.001, 0.050,    # qmin/qmax
            "straight",
            "robust slow"
        )
        cpp_cpps = _safe(cpp_cpps, 0.0)

        return float(cpp_cpp), float(cpp_cpps)
    except Exception:
        return 0.0, 0.0

# --------- Small fixed rings ---------
def append_trim(buf_np, new_np, max_len):
    if buf_np.size == 0:
        return new_np if new_np.size <= max_len else new_np[-max_len:]
    if new_np.size == 0:
        return buf_np if buf_np.size <= max_len else buf_np[-max_len:]
    combined = np.concatenate([buf_np, new_np])
    if combined.size > max_len:
        combined = combined[-max_len:]
    return combined

# --------- State ---------
vad_ring      = np.zeros(0, dtype=np.float32)
clean_ring    = np.zeros(0, dtype=np.float32)
t0_voiced     = 0.0
frames_seen   = 0
hop_idx       = 0

last_metrics = {
    "jitter": 0.0, "shimmer": 0.0, "hnr": 0.0,
    "cpp": 0.0, "cpp_cpp": 0.0, "cpp_cpps": 0.0,
    "jitter_ok": False, "shimmer_ok": False, "hnr_ok": False, "cpp_ok": False
}
last_vad_ok = False

   

MAGIC = b'FRAM'
HEADER_SIZE = 4 + 4 + 4 + 4
stdin  = sys.stdin.buffer
stdout = sys.stdout

# -----------------------------------------
# Startup status
# -----------------------------------------
print(json.dumps({"status": "ready"})); stdout.flush()
if silero_ready:
    print(json.dumps({"status": "vad_ready"})); stdout.flush()
if not _pm_ok:
    print(json.dumps({"status": "praat_unavailable"})); stdout.flush()

# -----------------------------------------
# Main loop
# -----------------------------------------
try:
    while True:
        header = stdin.read(HEADER_SIZE)
        if not header or len(header) < HEADER_SIZE:
            break

        magic, sr_in, n_samp, mode_id = struct.unpack('<4siii', header)
        if magic != MAGIC or n_samp <= 0 or sr_in <= 0:
            continue

        body = stdin.read(n_samp * 4)
        if not body or len(body) < n_samp * 4:
            break

        mono = to_float32_array(body)
        mono = resample_np(mono, sr_in, PROC_SR)

        vad_ring   = append_trim(vad_ring,   mono, VAD_WIN_SAMP)
        hop_idx += 1

        # ----- Gate this hop (energy every hop; Silero every VAD_STRIDE) -----
        if mode_id == 0:  # voiced
            energy_ok = simple_rms_db(mono) > (bg_threshold + THRESHOLD_DB_OFFSET)
            if silero_ready and (hop_idx % VAD_STRIDE == 0) and vad_ring.size >= HOP_SAMP * 3:
                wav_t = torch.from_numpy(vad_ring)
                with torch.no_grad():
                    ts = get_speech_timestamps(
                        wav_t, vad_model, sampling_rate=PROC_SR,
                        threshold=VAD_THRESH,
                        min_speech_duration_ms=MIN_SPEECH_MS,
                        min_silence_duration_ms=MIN_SIL_MS
                    )
                last_vad_ok = bool(ts and ts[-1].get('end', 0) >= vad_ring.size - HOP_SAMP)
            is_ok = energy_ok and (last_vad_ok if silero_ready else True)
                

        else:  # sustained
            is_ok = simple_rms_db(mono) > SUSTAINED_DB_THRESHOLD

        # ----- Build clean analysis buffer -----
        if is_ok:
            clean_ring = append_trim(clean_ring, mono, SWIPE_WIN_SAMP)
        else:
            if clean_ring.size > SWIPE_WIN_SAMP:
                clean_ring = clean_ring[-SWIPE_WIN_SAMP:]

        # ----- Analyze & metrics -----
        jitter = shimmer = 0.0
        hnr = cpp = 0.0
        cpp_cpp = 0.0
        cpp_cpps = 0.0
        jitter_ok = shimmer_ok = hnr_ok = cpp_ok = False

        if is_ok:
            f0 = compute_f0_swipe(clean_ring, PROC_SR)
            loud_db_pos = k_weighted_db_pos(clean_ring, PROC_SR)

            # HNR/Jitter/Shimmer at METRIC_STRIDE cadence
            if (hop_idx % METRIC_STRIDE) == 0 and _pm_ok and clean_ring.size >= int(0.06 * PROC_SR):
                try:
                    snd  = parselmouth.Sound(clean_ring, PROC_SR)
                    dur  = snd.get_total_duration()

                    # HNR / Jitter / Shimmer
                    harm = call(snd, "To Harmonicity (cc)", 0.01, F0_MIN, 0.10, 4.5)
                    hnr  = _safe(call(harm, "Get mean", 0.0, dur), 0.0)
                    hnr_ok = np.isfinite(hnr)

                    pp    = call(snd, "To PointProcess (periodic, cc)", F0_MIN, F0_MAX)
                    jit   = _safe(call(pp,        "Get jitter (local)",  0.0, dur, 0.0001, 0.0200, 1.3), 0.0)
                    shim  = _safe(call([snd, pp], "Get shimmer (local)", 0.0, dur, 0.0001, 0.0200, 1.3, 1.6), 0.0)
                    jitter, shimmer = jit, max(0.0, shim)
                    jitter_ok  = np.isfinite(jitter) and jitter > 0.0
                    shimmer_ok = np.isfinite(shimmer) and shimmer > 0.0
                except Exception:
                    pass
            else:
                hnr        = last_metrics["hnr"]
                jitter     = last_metrics["jitter"]
                shimmer    = last_metrics["shimmer"]
                hnr_ok     = last_metrics["hnr_ok"]
                jitter_ok  = last_metrics["jitter_ok"]
                shimmer_ok = last_metrics["shimmer_ok"]

            # CPP/CPPS at CPPS_STRIDE cadence (heavier)
            if _pm_ok and clean_ring.size >= int(0.06 * PROC_SR):
                if (hop_idx % CPPS_STRIDE) == 0:
                    cpp_cpp, cpp_cpps = compute_cpp_metrics(clean_ring, PROC_SR)
                else:
                    cpp_cpp  = last_metrics.get("cpp_cpp", 0.0)
                    cpp_cpps = last_metrics.get("cpp_cpps", 0.0)
                cpp = cpp_cpps if USE_CPPS else cpp_cpp
                cpp_ok = np.isfinite(cpp)
            else:
                cpp        = last_metrics["cpp"]
                cpp_cpp    = last_metrics.get("cpp_cpp", 0.0)
                cpp_cpps   = last_metrics.get("cpp_cpps", 0.0)
                cpp_ok     = last_metrics["cpp_ok"]

            # stash latest heavy metrics
            last_metrics = {
                "jitter": float(jitter), "shimmer": float(shimmer), "hnr": float(hnr),
                "cpp": float(cpp), "cpp_cpp": float(cpp_cpp), "cpp_cpps": float(cpp_cpps),
                "jitter_ok": bool(jitter_ok), "shimmer_ok": bool(shimmer_ok),
                "hnr_ok": bool(hnr_ok), "cpp_ok": bool(cpp_ok)
            }

        else:
            f0 = 0.0
            loud_db_pos = k_weighted_db_pos(mono, PROC_SR)

        # ----- Timing & diffs -----
        t_wall = round(frames_seen * FRAME_DUR, 3)
        frames_seen += 1

        if is_ok and f0 > 0.0:
            t0_now = round(t0_voiced, 3)
            t0_voiced += FRAME_DUR
        else:
            t0_now = round(t0_voiced, 3)

        if mode_id == 1:  # sustained
            rel_pitch = (f0 - sustained_avg_pitch) if f0 > 0 else 0.0
            rel_loud  = (loud_db_pos - sustained_avg_loudness)
            mode_str  = "sustained"
        else:
            rel_pitch = (f0 - sentence_avg_pitch) if f0 > 0 else 0.0
            rel_loud  = (loud_db_pos - sentence_avg_loudness)
            mode_str  = "voiced"

        out = {
            "t": t_wall,
            "t0": t0_now,
            "pitch_Hz": float(f0),
            "loudness_dB": float(loud_db_pos),
            "rel_pitch_diff": float(rel_pitch),
            "rel_loud_diff": float(rel_loud),
            "jitter": float(jitter),
            "shimmer": float(shimmer),
            "hnr_dB": float(hnr),
            # Legacy 'cpp' (selected variant for UI compatibility)
            "cpp": float(cpp),
            # Explicit fields for BOTH:
            "cpp_cpp": float(cpp_cpp),     # always CPP
            "cpp_cpps": float(cpp_cpps),   # always CPPS
            "mode": mode_str,
            "ok": bool(is_ok),
            "jitter_ok": bool(jitter_ok),
            "shimmer_ok": bool(shimmer_ok),
            "hnr_ok": bool(hnr_ok),
            "cpp_ok": bool(cpp_ok),
        }

        print(json.dumps(out)); stdout.flush()

except Exception:
    print("[STREAMER-EXCEPTION]", file=sys.stderr)
    traceback.print_exc(file=sys.stderr)
    sys.stderr.flush()
    sys.exit(1)
