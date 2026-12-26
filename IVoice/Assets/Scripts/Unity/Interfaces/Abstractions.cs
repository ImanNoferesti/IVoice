using System.Collections.Generic;
using UnityEngine;
using System;

public enum AlertKind { None, TooHigh, TooLow, Praise }

public enum VoiceCaptureMode
{
    Speech = 0,
    Sustained = 1
}

public enum CalibrationMode
{
    Background,
    Sustained,
    Sentence
}

public readonly struct PanelStats
{
    public readonly int Index;
    public readonly float OutsideRatio01;
    public readonly float PctAbove01;
    public readonly float PctBelow01;
    public readonly int Priority;
    public readonly bool PraiseEnabled;
    public readonly float InsideRatio01;
    public readonly bool AlertEnabled;
    public readonly bool IsPitch;
    public PanelStats(int index, float out01, float above01, float below01,
                      int priority, bool praiseEnabled, float inside01, bool alertEnabled, bool isPitch)
    {
        Index = index; OutsideRatio01 = out01; PctAbove01 = above01; PctBelow01 = below01;
        Priority = priority; PraiseEnabled = praiseEnabled; InsideRatio01 = inside01; AlertEnabled = alertEnabled; IsPitch = isPitch;
    }
}

public readonly struct AlertDecision
{
    public readonly AlertKind Kind;
    public readonly int PanelIndex;
    public readonly float Strength01; // use as intensity (outside/inside ratio)
    public AlertDecision(AlertKind kind, int panelIdx, float strength01) { Kind = kind; PanelIndex = panelIdx; Strength01 = strength01; }
}


/// A single captured audio frame (~30 ms, mono, 16 kHz).
public readonly struct VoiceFrame
{
    // Mono PCM samples (float32, length = FrameSampleCount).
    public readonly float[] Samples;

    // Sample rate in Hz (e.g., 16000).
    public readonly int SampleRate;

    // Duration in seconds of this frame (~0.03).
    public readonly float DurationSeconds;

    /// Logical stream time for this frame (e.g., seconds since capture start).
    public readonly float Time;

    //Capture mode (speech or sustained).
    public readonly VoiceCaptureMode Mode;

    public VoiceFrame(float[] samples, int sampleRate, float durationSeconds, float time, VoiceCaptureMode mode)
    {
        Samples = samples;
        SampleRate = sampleRate;
        DurationSeconds = durationSeconds;
        Time = time;
        Mode = mode;
    }
}

// Output of the calibration interface.
// These values populate the calibration JSON used by the live engine.
[Serializable]
public struct CalibrationData
{
    public float backgroundThreshold;
    public float sustainedAvgPitch;
    public float sustainedAvgLoudness;
    public float sentenceAvgPitch;
    public float sentenceAvgLoudness;

    public string csvPath;
    public string cleanedWavPath;
    public string rawWavPath;
}

// One per-frame analysis result, conceptually identical to the JSON produced by
// real_time_stream.py. Any analysis backend must populate these fields.
[Serializable]
public struct AnalysisFrame
{
    // Time bases
    public float t;   // wall-clock-like: frames * 0.03
    public float t0;  // "voiced time" clock used in your UI (stays flat during unvoiced)

    // Core acoustic metrics
    public float pitch_Hz;
    public float loudness_dB;
    public float rel_pitch_diff;  // relative to calibration (Hz diff vs sentence/sustained baseline)
    public float rel_loud_diff;   // relative to calibration (dB diff vs baseline)

    // Quality metrics
    public float jitter;
    public float shimmer;
    public float hnr_dB;
    public float cpp;       // "selected" variant (CPP or CPPS, depending on mode/config)
    public float cpp_cpp;   // always CPP
    public float cpp_cpps;  // always CPPS

    // Mode string ("voiced" / "sustained")
    public string mode;

    // Validity flags
    public bool ok; // overall validity (voice detected, metrics valid)
    public bool jitter_ok;
    public bool shimmer_ok;
    public bool hnr_ok;
    public bool cpp_ok;
}

/// Configuration for a voice analysis engine instance.
/// (calibration JSON path, CPP/CPPS choice, stride controls, etc.).
[Serializable]
public struct VoiceAnalysisConfig
{
    // Path to the calibration JSON used by the engine.
    public string calibrationJsonPath;

    // Which CPP variant the engine should expose (CPP or CPPS).
    public RealTimeVoiceAnalyzer.CppMode cppMode;

    // 30 ms frame duration in seconds (typically 0.03).
    public float frameDurationSeconds;

    /// Optional engine-specific environment overrides, e.g., metric stride, VAD stride.
    public int metricStride; // HNR/Jitter/Shimmer cadence (frames)
    public int vadStride; // Silero VAD cadence (frames)
    public int cppsStride; // CPPS cadence (frames)
}

public interface IAlertPolicy
{
    AlertDecision Decide(IReadOnlyList<PanelStats> panels,
                         bool speechMode,
                         int ringSourcePanel,
                         float outsideThreshold01,
                         float onTargetThreshold01,
                         float horizonSec,
                         float t0Now,
                         float lastAlertT0,
                         float alertCooldownSec,
                         float activationDelaySec,
                         bool alertsPaused);
}

public interface IFeedbackPresenter {
    void HideAll();
    void ShowTooHigh(bool isPitch, bool speechMode);
    void ShowTooLow (bool isPitch, bool speechMode);
    void ShowPraise (bool speechMode);
    void OnEnterPause();
    void OnResumePause();
}

public interface IRunLogger
{
    void OnSnapshot(in RealTimeVoiceAnalyzer.FrameSnapshot snap);
    void OnAlert(AlertDecision decision);
    void OnRecordingStarted();
    void OnRecordingStopped();
}

public interface IVoiceCapture
{
    // Current output sample rate (Hz). For IVoice, this is 16000.
    int SampleRate { get; }

    // Duration of each emitted frame in seconds (e.g., 0.03).
    float FrameDurationSeconds { get; }

    // Number of samples per frame (SampleRate * FrameDurationSeconds).
    int FrameSampleCount { get; }

    // True while the capture/streaming pipeline is active.
    bool IsCapturing { get; }

    // Start capturing microphone input and streaming frames.
    void StartCapture();

    // Stop capturing microphone input and streaming frames.
    void StopCapture();

    // Raised whenever a new ~30 ms frame is ready.
    // Implementations guarantee steady frame timing and mono float samples.
    event Action<VoiceFrame> OnFrameCaptured;
}


public interface ICalibrationProcessor
{
    // Perform calibration from a recorded AudioClip.
    /// <param name="rawClip">Raw microphone recording in Unity.</param>
    /// <param name="mode">background / sustained / sentence</param>
    /// <param name="outputDirectory">Directory to save WAV + CSV files.</param>
    /// <returns>CalibrationData object with extracted values.</returns>
    CalibrationData RunCalibration(AudioClip rawClip, CalibrationMode mode, string outputDirectory);
}

// Analysis / estimation interface for IVoice.
// Conceptually corresponds to the Python real-time engine (real_time_stream.py),
// but can be implemented using *any* backend (Python, C#, C++, remote service, etc.).
// 
// Responsibilities:
//  - Accept ~30 ms mono audio frames (float32) with mode (speech vs sustained)
//  - Produce per-frame analysis metrics (pitch, loudness, jitter, shimmer, HNR, CPP/CPPS, etc.)
//  - Respect the calibration JSON (background threshold + baseline pitch/loudness)
//  - Stream results back to Unity in real time via an event.
public interface IVoiceAnalysisEngine
{
    /// True while the analysis engine is running and able to accept frames.
    bool IsRunning { get; }

    // Start the analysis engine.
    // <param name="config">Configuration including calibration JSON path and options.</param>
    void StartEngine(VoiceAnalysisConfig config);

    // Stop the analysis engine and release any resources (process, threads, sockets, etc.).
    void StopEngine();

    // Submit a new audio frame for analysis.
    // <param name="samples">Mono float32 samples (length = FrameSampleCount).</param>
    // <param name="sampleRate">Sample rate in Hz (e.g., 16000).</param>
    // <param name="mode">Speech vs Sustained mode.</param>
    void SubmitFrame(float[] samples, int sampleRate, VoiceCaptureMode mode);

    
    // Event raised whenever a new analysis result is available (one per submitted frame).
    // Mirrors the JSON fields produced by real_time_stream.py so that the Unity controller
    // code (RealTimeVoiceAnalyzer) does not need to know which algorithm is used.
    event Action<AnalysisFrame> OnFrameAnalyzed;
}









