# IVoice user guide

This guide describes the supplied Unity editor workflow, from installation to session export. IVoice is intended for research use. Do not interpret its feedback as a diagnosis or treatment recommendation.

[Return to README](../README.md) | [Technical guide](technical-guide.md)

## 1. Installation

### Requirements

- Ubuntu 22.04 LTS (the platform reported as tested in the original documentation).
- Unity Editor 6000.0.58f2, installed using Unity Hub.
- Python 3.12, a working microphone, and headphones or speakers for audio feedback.
- Internet access on first use if Unity packages or the Silero VAD model are not already cached.

The source requests audio at 16 kHz; microphone input may be converted to mono and resampled as needed. No specific minimum performance or latency is guaranteed. Windows and macOS have not been validated.

### Set up Python

Open a terminal in the repository root:

```bash
python3.12 -m venv .venv
source .venv/bin/activate
python -m pip install --upgrade pip
python -m pip install -r requirements.txt
python -m pip check
which python
```

If needed on Ubuntu, install FFmpeg using `sudo apt install ffmpeg`. If the Python dependency installation fails, check compatibility among the installed PyTorch, TorchAudio and TorchCodec versions and the host platform. The original documentation does not specify exact dependency versions. Building pysptk may require a compiler and Python development headers.

Test imports in the same environment:

```bash
python -c "import numpy, torch, torchaudio, soundfile, pandas, pysptk, pydub, parselmouth; print('Core imports OK')"
```

Successful imports are a preliminary check, not a real-time performance test. Sentence calibration also requires a working Silero VAD model, which Python obtains through PyTorch Hub. The first download may take time; review and pin external model code for controlled experiments.

If trying Windows, use `py -3.12 -m venv .venv` and then `.\.venv\Scripts\python.exe -m pip install -r requirements.txt` from PowerShell. Enter the absolute path to `.venv\Scripts\python.exe` in Unity. This is an environment setup adaptation, not a tested Windows workflow.

### Open the Unity project

1. Open Unity Hub and add the local project folder named `IVoice/` (the folder containing Assets, Packages, and ProjectSettings).
2. Allow Unity to import the project and restore its declared packages.
3. In the Project panel, open `Assets/Scenes/Main.unity`.
4. In the Hierarchy select **Settings**. In the Inspector locate the **PythonPath** component.
5. Replace element 0 of **Python Paths** with the complete path printed by `which python` (for example, `/home/user/IVoice/.venv/bin/python`). Leave **Selected Path Index** at 0. Save the scene locally.
6. Confirm microphone access in your operating system and press Play.

The environment is deliberately not bundled. The placeholder interpreter path must be replaced before launching. Avoid committing your absolute path when contributing changes.

The initial screen advances to calibration. A successful Python interpreter launch during calibration and later recording is a more meaningful check than simply reaching the opening screen.

## 2. Calibrate your voice

Use the same room, microphone, position, and gain intended for the training session. Complete the steps in order; each recording uses a five-second UI countdown.

| Step | Action | Purpose |
| --- | --- | --- |
| Background noise | Remain quiet during the recording. | Estimate the digital background-noise RMS threshold. |
| Sustained vowel | Produce a comfortable steady vowel for the countdown. | Establish a sustained-vowel pitch and loudness baseline. |
| Sentence | Speak naturally during the recording. | Establish a running-speech pitch and loudness baseline. |

Wait for each analysis to finish before continuing. If the environment or voice setup changes, recalibrate. If a recording is empty or Python reports an error, repeat that step and confirm that its latest CSV and WAV files were created in `IVoice/Assets/Calibration Files/`. The UI's completion indicator alone does not guarantee valid calibration.

The calibration JSON includes `backgroundThreshold`, `sustainedAvgPitch`, `sustainedAvgLoudness`, `sentenceAvgPitch`, and `sentenceAvgLoudness`. The background threshold uses digital RMS in dBFS; the loudness baselines use an offset digital estimate. Verify that pitch baselines are positive and plausible for the recording. These values are not clinical reference ranges.

## 3. Configure a training session

After calibration, the session settings screen lets you choose the mode and relevant goals.

- **Sustained vowel:** basic pitch and loudness feedback, a duration-oriented view, or a voice-quality view. The scene selects voice quality before duration if both options are enabled.
- **Running speech:** pitch and loudness feedback with speech-specific alert behavior.
- **Pitch targets:** set minimum and maximum deviations relative to the calibrated pitch. The settings support Hz or semitones; the controller converts semitone target bounds to Hz deviations.
- **Loudness targets:** set a relative lower and upper bound in dB units.
- **Duration:** configure phonation and time-in-target goals in seconds where applicable.
- **Voice quality:** configure the red/green criteria and hysteresis for jitter, shimmer, HNR, CPP, and CPPS when using the corresponding view.
- **Alerts:** select pitch and/or loudness alerts and adjust outside-target sensitivity, activation delay, and cooldown.

Use study-specific goals selected by the researcher or appropriate professional. Save/continue using the session settings interface to generate the settings JSON and open the corresponding feedback screen. Do not start recording until your calibration and session settings are valid.

## 4. Run the session

Select **Record** to begin and select the recording control again to stop. The controller also supports holding the Space key to record and releasing it to stop (when the Unity Game view has keyboard focus).

While recording, the microphone stream is analyzed in Python and the returned estimates update the feedback panels.

| Feedback | Interpretation |
| --- | --- |
| Pitch and loudness trackers | Current value relative to the configured below-target, target, and above-target regions. |
| Line graphs | Recent/averaged feature trends, depending on the selected panel configuration. |
| Voice-quality rings | Red, intermediate, and green states relative to the configured metric thresholds. Higher values are not always better: jitter and shimmer have different threshold directions from HNR and CPP. |
| Time-in-target | Accumulated estimated voiced time within target bands. |
| Audio cues | Feedback triggered by goal deviations or praise logic, subject to the alert timing configuration. |

In running-speech mode, an alert can temporarily pause analysis. Use the resume control or press **R** to resume. The microphone can continue recording while the stream is paused. Stop the session explicitly when finished. Recording clips are non-looping and the supplied scene uses 60- or 120-second capacities depending on the analyzer; stop before reaching that limit.

## 5. Locate and manage the outputs

All generated files are local to the Unity project.

| Path (relative to IVoice/) | Contents |
| --- | --- |
| `Assets/Calibration Files/calibration_data.json` | Calibration baselines; overwritten during subsequent calibration. |
| `Assets/Calibration Files/{mode}.wav` | Microphone recordings for background, sustained, and sentence modes. |
| `Assets/Calibration Files/{mode}_features.csv` | Calibration frame estimates. |
| `Assets/Calibration Files/{mode}_features_raw.wav` | Resampled audio used for analysis. |
| `Assets/Calibration Files/{mode}_features_clean.wav` | Cleaned sustained/sentence audio, when generated. |
| `Assets/TrainingJSON/training_settings.json` | Latest saved training settings. |
| `Assets/Logs/` | Non-overwriting session CSV files, typically Test.csv, Test_1.csv, etc., in the supplied scene. |
| `Assets/AudioInput/temp_recording.wav` | Latest recording saved when recording stops; subsequent sessions may overwrite it. |

CSV files contain acoustic estimates, validity flags, baseline-relative differences, rolling averages, cumulative target time, and session target settings. The built-in logger samples the latest snapshot on Unity Update rather than guaranteeing every analysis frame. With the supplied settings, rows are buffered until recording stops. A crash may lose unflushed rows.

The timestamps are processed-audio clocks, not wall-clock timestamps. The supplied implementation has a frame-advancement issue that can affect timing. See [known limitations](known-limitations.md) before analyzing session results.

Copy files needed for your research to an approved storage location after each session. Do not use GitHub as a participant data repository. The supplied ignore rules exclude generated files; they do not protect data already tracked or manually uploaded.

## 6. Troubleshooting

| Symptom | Checks |
| --- | --- |
| Python fails to start | Verify the selected executable path points to the environment with the installed dependencies; inspect the Unity Console and Python errors. |
| Calibration stalls | Check microphone access, Python dependencies, PyTorch Hub network/cache, and the console. Validate calibration outputs rather than trusting completion alone. |
| No pitch or weak feedback | Check microphone input, recalibrate in the current noise conditions, and test a comfortable steady voiced sound. SWIPE is configured for 75–500 Hz in the live stream. |
| Missing quality metrics | Check Parselmouth installation and flags in the JSON/CSV; some values only update periodically, and short or unvoiced segments may not support all estimates. |
| UI not advancing | Confirm that the Main scene is open, settings were saved, and the original Unity version and package configuration are in use. |
| CSV missing | Stop recording explicitly, inspect the Logs folder and Unity Console, and verify write permissions. |
| High latency | Check CPU load, model initialization, dependency configuration, and the known streaming issue; do not assume a guaranteed update rate. |

If reporting a problem, include the Unity and Python versions, operating system, relevant sanitized Console output, and reproduction steps. Do not share personal recordings, credentials, or participant data.
