# Known limitations

The acoustic algorithms and C# research implementation in this repository were retained from the supplied archive. The following findings come from static inspection, not a run of the Unity application.

## Timing and logging

- **Duplicate sample cursor advancement:** In RealTimeVoiceAnalyzer.StreamToPythonCoroutine, the unpaused branch consumes one frame immediately after SubmitFrame, and then increments the same cursor and decrements available again. This can omit alternate audio frames and affect analysis timestamps, voiced-time totals, and features. A proposed, unapplied two-line removal is included in [review/fix-skipped-frames.patch](../review/fix-skipped-frames.patch). Validate on synthetic or consented data before using it, and report which revision was used for new experiments. No conclusion about data used in the published paper is warranted from this archive alone.
- The Python t and t0 clocks represent processed frames, not elapsed real-world time.
- VoiceSessionLogger polls the latest snapshot once per Unity Update. It can miss intermediate results and, by default, buffers records until stop.
- Analysis windows and metric strides are nominal; the application has no verified latency or fixed UI refresh guarantee.

## Calibration and runtime

- Calibration completion does not reliably distinguish successful output from missing/stale CSVs or nonzero Python exit status. Inspect outputs manually and repeat failed steps.
- The live startup readiness loop uses synchronous StreamReader.Peek; a stalled subprocess may block the expected timeout.
- Frame quality measures may be cached between computations. Accepted-audio context may bridge gaps. The loudness measures are relative digital estimates, not calibrated SPL or clinical diagnostic values.
- Session settings are read repeatedly during runtime. The analyzer expects valid saved DTO settings; the settings writer expects its destination directory to exist.
- Non-looping recording buffers limit session length. Speech soft pauses suppress analysis but may leave microphone recording active.

## Portability

The source documentation reports testing on Ubuntu 22.04 LTS, Unity 6000.0.58f2 and Python 3.12. Other OSes, current Python package combinations, fresh installs, standalone builds, and integration with physical robots have not been independently validated. The application is documented for the Unity editor because Python scripts and generated outputs are referenced through Application.dataPath.

The code uses PyTorch Hub to retrieve Silero VAD without a revision pin. For reproducible research, review and pin the model revision and create a verified Python environment lock.

[Back to technical guide](technical-guide.md)
