# IVoice technical guide

[Return to README](../README.md) | [User guide](user-guide.md) | [Known limitations](known-limitations.md)

## 1. Architecture and execution

IVoice uses a Unity C# application and two Python entry points. Unity launches calibration as a separate Python process per recording; during live analysis, it launches a persistent Python subprocess and writes audio to its standard input. The subprocess returns newline-delimited JSON on standard output. Process orchestration, state, feedback and disk logging stay in Unity.

The provided application is a single scene, `Assets/Scenes/Main.unity`. Its custom `SceneManager` switches among GameObjects for opening, calibration, training settings, and enabled feedback views. The source does not implement a separate network service or robot driver.

### Main application files

Relative to `IVoice/Assets/Scripts/`:

| File | Responsibility |
| --- | --- |
| `Unity/Core/RealTimeVoiceAnalyzer.cs` | Microphone capture, audio framing, child-process management, feature reception, relative targets, rolling statistics, alert logic, and snapshots. |
| `Unity/Core/VoiceCalibration.cs` | Records calibration audio, invokes Python, parses its CSV, saves calibration JSON. Implements ICalibrationProcessor. |
| `Unity/Core/PythonPath.cs` | Selects an absolute Python executable path from the scene-configured array. |
| `Unity/Core/VoiceSessionLogger.cs` | Polls the selected analyzer and writes CSV records to disk. |
| `Unity/Core/TrainingSettingsDTO.cs`, `TrainingSettingsStorage.cs` | Session configuration representation and JSON persistence. |
| `Unity/Core/WavUtility.cs`, `MicrophoneRecorder.cs` | WAV encoding and microphone-related utilities. The main live pipeline resides in RealTimeVoiceAnalyzer. |
| `Unity/UI/Calibration.cs`, `TrainingSettingsUI.cs`, `SceneManager.cs` | Calibration countdown, session settings controls and activation of feedback views. |
| `Unity/UI/StackBarMeter.cs`, `StackBar9Raw.cs`, `UILineGraphSimple.cs`, `GraphAxisLabels.cs`, `StatRing.cs`, `StatThresholds.cs` | Feedback widgets and visual threshold handling. |
| `Unity/Interfaces/Abstractions.cs` | Contracts and data structures for extensions. |
| `Python/calibration_analysis.py` | Offline feature extraction and calibration preprocessing. |
| `Python/real_time_stream.py` | Live packet parsing, gating, feature estimates, and JSON output. |

## 2. Calibration pipeline

The C# calibration controller creates WAVs under `Assets/Calibration Files/`. It invokes the Python script with the input WAV, output CSV, and mode. For sustained mode it also passes the background threshold.

- **Background:** estimate simple RMS in dBFS across the recording.
- **Sustained:** trim low-energy leading/trailing sections using pydub and the estimated noise floor; extract pitch and loudness from the retained signal.
- **Sentence:** use multi-pass Silero VAD to isolate speech and extract features from retained audio.

Python standardizes the analysis signal to mono 16 kHz, and its acoustic calculations use a 30 ms hop. Unity parses the feature CSV and stores mode-specific mean pitch and loudness in `calibration_data.json`. Sustained and sentence means use voiced rows. The original WAV and additional analysis WAVs may remain on disk.

Calibration can mark analysis complete even when Python did not produce a new valid CSV; validate results and avoid stale files. There is no clinical calibration of microphone gain or sound pressure.

## 3. Live Unity–Python protocol

The live process is launched using the selected interpreter, unbuffered Python output, the stream script, calibration JSON, and the desired CPP variant:

```bash
python -u real_time_stream.py path/to/calibration_data.json cpp
```

Run this through the Unity application for normal operation. A standalone invocation waits for binary input on stdin, not text or microphone access.

### Audio packet

Each packet contains a 16-byte header followed by the sample payload. Python parses the header with `struct.unpack('<4siii', header)`.

| Offset | Type | Meaning |
| --- | --- | --- |
| 0 | 4 ASCII bytes | FRAM |
| 4 | signed int32, little-endian | Input sample rate in Hz |
| 8 | signed int32, little-endian | Number of mono samples |
| 12 | signed int32, little-endian | Mode: 0 running speech, 1 sustained |
| 16 | n little-endian float32 samples | Mono digital audio amplitude |

The nominal hop at 16 kHz is 480 samples (30 ms). The payload is floating-point audio, not 16-bit WAV PCM. Unity averages channels when needed and Python resamples to 16 kHz when required. The controller batches its pipe flushes. A known duplicate cursor advance in the archived sender can skip alternate input frames; see [known limitations](known-limitations.md).

### Output

Python emits initial JSON status records such as `{"status":"ready"}`, `vad_ready`, and `praat_unavailable` where applicable. Each accepted input packet processed by the main loop produces a JSON estimate record. Treat status records separately from feature data.

| Field | Meaning |
| --- | --- |
| t | Processed-frame counter multiplied by 0.03 s, starting from zero. It is not elapsed wall time. |
| t0 | Cumulative accepted voiced-frame clock in nominal 30 ms increments. |
| mode | voiced or sustained. |
| pitch_Hz | SWIPE fundamental frequency estimate; zero when unavailable or unvoiced. |
| loudness_dB | Approximate K-weighted digital RMS on an offset scale. |
| rel_pitch_diff | Pitch difference in Hz from mode-specific calibration. Zero for unvoiced frames. |
| rel_loud_diff | Loudness difference from the corresponding calibration baseline in dB. |
| jitter, shimmer | Local voice-quality perturbation measures; rolling CSV values are expressed as percentages. |
| hnr_dB | Harmonics-to-noise ratio in dB. |
| cpp_cpp, cpp_cpps | Classic CPP and smoothed CPP; cpp is the selected variant retained for compatibility. |
| ok | Gate acceptance, not a guarantee of valid F0 or every quality metric. |
| jitter_ok, shimmer_ok, hnr_ok, cpp_ok | Metric availability flags, not clinical validity or freshness guarantees. |

## 4. Acoustic analysis

| Operation | Supplied implementation |
| --- | --- |
| Nominal hop | 30 ms at 16 kHz. |
| Pitch | SWIPE using pysptk, configured 75–500 Hz, with a 120 ms accepted-audio context. |
| Loudness | Approximate K-weighted RMS; the stream includes a treble/pre-emphasis approximation. Features use a +100 dB offset for the positive loudness scale. Not SPL, calibrated LUFS or a clinical measure. |
| Energy gate | Compare hop RMS to background threshold + 5 dB. |
| Running-speech VAD | Optional Silero model with a 1.5 s rolling buffer, refreshed every six hops (nominal 180 ms). Uses the energy gate when Silero is unavailable. |
| Sustained gate | Energy-based; does not require speech VAD. |
| Jitter, shimmer, HNR | Praat-Parselmouth, recalculated at five-hop intervals (nominal 150 ms). |
| CPP/CPPS | Praat PowerCepstrogram calculations at fifteen-hop intervals (nominal 450 ms). |

The live cadence defaults can be overridden by environment variables RTV_METRIC_STRIDE, RTV_VAD_STRIDE, and RTV_CPPS_STRIDE (check the stream source for the available settings). RTV_DISABLE_SILERO=1 disables Silero during live estimation. Intervals refer to processed hops, not observed latency or actual elapsed time. Metrics are cached between recalculations. The accepted-audio context can span gaps because the clean buffer retains preceding accepted samples. This matters when interpreting short voice-quality windows and discontinuous speech.

Silero is fetched using `torch.hub.load('snakers4/silero-vad', 'silero_vad', force_reload=False)`. The source does not pin a revision. Live analysis can proceed with energy gating without Silero; sentence calibration requires it. Parselmouth is optional in the live Python stream, but necessary for the associated quality estimates.

## 5. Targets, feedback, and session state

The controller loads the session DTO and calibration values. It uses baseline-relative pitch in Hz and loudness differences in dB to calculate target states. Semitone bounds are converted using the calibrated frequency. Panel configurations control statistical windows, graphs, alert eligibility and the feedback indicators. Separate thresholds govern voice-quality rings.

The default alert logic is implemented within the analyzer. It evaluates outside-target proportions and configured delays/cooldowns, and can select a high/low alert or praise. The speech-mode soft pause discards incoming frames before they enter Python until the user resumes. It does not end microphone acquisition. Sustained-mode feedback does not use the same speech pause behavior.

Four analyzer variants exist in the scene: sustained basic, sustained duration, sustained voice quality, and running speech. SceneManager selects running speech for the speech mode, otherwise voice quality, duration, or basic in that order.

## 6. Extension points

`Abstractions.cs` defines the interfaces and shared structs. The contracts provide useful seams, but not every module is independently injectable in the supplied scene.

| Interface | Current implementation and extension route |
| --- | --- |
| IVoiceCapture | RealTimeVoiceAnalyzer implements capture and raises OnFrameCaptured with a VoiceFrame. A different capture source requires integrating it with the existing controller. |
| IVoiceAnalysisEngine | RealTimeVoiceAnalyzer also implements engine start/stop, SubmitFrame, and OnFrameAnalyzed. An alternative backend can implement the contract, but integration changes are required because the supplied controller calls its own methods. |
| ICalibrationProcessor | VoiceCalibration implements the contract and wraps the calibration script. Replace or adapt it deliberately in the scene. |
| IAlertPolicy | Optional policy ScriptableObject; DefaultAlertPolicy is included. Implement the interface to consume panel statistics and return alert decisions. |
| IFeedbackPresenter | Optional presentation ScriptableObject; DefaultFeedbackPresenter is included. Custom presentation can dispatch robot commands or other feedback after a separate integration is built. |
| IRunLogger | Optional logging lifecycle and snapshot hooks; NoopLogger is included. Implement an event-based logger when complete analysis-event capture is required. |

The optional alert, presentation, and logging slots are not assigned on the four supplied analyzers, so the built-in paths are used. VoiceSessionLogger is an independent MonoBehaviour and does not implement IRunLogger. No physical robot communication, robot SDK, or reinforcement-learning policy is supplied. Extending those interfaces is a development task.

## 7. Data model and export

Session settings are saved to `Assets/TrainingJSON/training_settings.json`. They include mode, target bounds and units, toggles, duration goals, quality thresholds, and alert timing. The Unity scene references the training settings UI and logging object.

The default logger assigns a non-overwriting CSV path based on its base name (Test in the provided scene). It checks IsRecording and polls TryGetLastSnapshot in Update, accepting snapshots with a newer t value. Multiple analysis results between Update calls can be omitted. Rows are buffered; optional periodic flushing and row caps can be configured, but both are disabled in the supplied scene.

The header groups are:

| Group | Columns |
| --- | --- |
| Time and mode | t, t0, mode |
| Current estimates | pitch_Hz, loudness_dB, rel_pitch_diff, rel_loud_diff |
| Availability | ok, jitter_ok, shimmer_ok, hnr_ok, cpp_ok |
| Quality | jitter, shimmer, hnr_dB, cpp_cpp, cpp_cpps |
| Rolling statistics | avg_rel_pitch, avg_rel_loud, avg_jitter_pct, avg_shimmer_pct, avg_hnr_dB, avg_cpp_cpp, avg_cpp_cpps |
| Time in target | cum_in_target_pitch_sec, cum_in_target_loud_sec |
| Goals | pitchTargetMin, pitchTargetMax, loudTargetMin, loudTargetMax, targetMaxPhonation, targetInTargetSeconds, averageWindowSeconds |

The raw header includes a leading space before avg_cpp_cpps and a trailing delimiter; rows also end in a comma. Strip whitespace and handle the empty trailing column in analysis software. The built-in CSV does not export arbitrary per-panel thresholds. Panel and zone state can be obtained from FrameSnapshot for custom logging.

The current recording is written to AudioInput/temp_recording.wav on stop and may be overwritten. Save and protect any required outputs before starting another session.

## 8. Reproducibility

The supplied Unity package manifest and lock file are retained. The Python dependencies are listed in requirements.txt, but no verified environment lock was available. Record the exact package and model versions, operating system, microphone settings, calibration and session configuration with research results. Test the packet cadence, timestamps, quality availability and record/log behavior on the actual study machine before collecting data.

This source release has been statically reviewed, not independently tested in Unity. See [known limitations](known-limitations.md) for source-level findings and [third-party materials](third-party.md) for dependency and licensing considerations.
