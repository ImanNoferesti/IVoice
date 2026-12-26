# IVoice

**An open-source real-time closed-loop voice monitoring and feedback testbed for cognitively assistive robots in therapy.**

[![Paper](https://img.shields.io/badge/Paper-HRI%202026-1d4b68)](https://doi.org/10.1145/3757279.3788809)
[![Unity](https://img.shields.io/badge/Unity-6000.0.58f2-202020)](https://unity.com/)
[![Python](https://img.shields.io/badge/Python-3.12-3776AB)](https://www.python.org/)
[![License: MIT](https://img.shields.io/badge/Code%20license-MIT-green)](LICENSE)

IVoice is a research testbed for investigating how real-time vocal analysis and personalized feedback can support voice training and human-robot interaction (HRI). It combines a Unity interface with a Python signal-processing backend to monitor vocal behavior, compare acoustic features with individually calibrated targets, and provide visual and audio feedback during sustained vowel production and running speech.

The system was developed at the University of Iowa and presented at the 2026 ACM/IEEE International Conference on Human-Robot Interaction (HRI).

![IVoice interface showing loudness and pitch trackers with below-target, target, and above-target feedback](media/IVoice-preview.png)

**[Watch the demonstration](media/IVoice-Demo.mp4)** · **[User guide](docs/user-guide.md)** · **[Technical guide](docs/technical-guide.md)** · **[Paper](https://doi.org/10.1145/3757279.3788809)**

## Capabilities

| Component | Function |
| --- | --- |
| Real-time acoustic analysis | Fundamental frequency (SWIPE), relative loudness, jitter, shimmer, harmonic-to-noise ratio (HNR), cepstral peak prominence (CPP), and smoothed CPP (CPPS). |
| Individual calibration | Records background noise, sustained vowels, and running speech to estimate session-specific baselines. |
| Voice activity detection | Energy gating, with optional Silero VAD in the live speech stream. Sentence calibration uses Silero VAD. |
| Configurable training | Pitch and loudness target bands, duration goals, voice-quality thresholds, and alert timing. |
| Closed-loop feedback | Visual trackers, graphs, quality indicators, and audio alerts based on configured goals. |
| Research data collection | Local CSV session summaries and WAV recordings. |
| Extension interfaces | C# contracts for capture, estimation, calibration, alert policy, feedback presentation, and logging. |

IVoice provides a basis for experimenting with cognitively assistive robots (CARs), alternative feedback strategies, and voice-based interactive systems. A robot integration is not included in this source release.

## Architecture

```mermaid
flowchart LR
    M[Microphone] --> U[Unity capture]
    U -->|Float32 audio frames| P[Python acoustic analysis]
    P -->|JSON feature estimates| C[Unity controller]
    CAL[Individual calibration] --> P
    CAL --> C
    C --> T[Targets and alert policy]
    T --> F[Visual and audio feedback]
    F --> H[Participant]
    H --> M
    C --> L[Session CSV]
```

Unity manages microphone capture, session settings, visualization, feedback, and logging. Python estimates acoustic features and returns JSON results over subprocess pipes. See the [technical guide](docs/technical-guide.md) for the packet format, timing, metrics, and extension boundaries.

## Getting started

The original documentation reports testing on Ubuntu 22.04 LTS with Unity 6000.0.58f2 and Python 3.12. Other platforms have not been verified for this package.

1. Clone this repository or extract the source archive.
2. Install Unity Editor **6000.0.58f2** through Unity Hub.
3. From the repository root, create a Python environment:

   ```bash
   python3.12 -m venv .venv
   source .venv/bin/activate
   python -m pip install --upgrade pip
   python -m pip install -r requirements.txt
   ```

   Install FFmpeg if required by your audio backend. Make sure PyTorch, TorchAudio, and TorchCodec are mutually compatible. Silero VAD may need network access on first use.

4. In Unity Hub, open the nested `IVoice/` folder, then open `Assets/Scenes/Main.unity`.
5. Select the **Settings** GameObject. In its **PythonPath** component, replace the first `Python Paths` entry with the absolute path to your environment's Python executable and leave **Selected Path Index** at 0. On Ubuntu, run `which python` in the activated environment to find it.
6. Press Play. Complete all three calibration steps, set up training goals, and start recording.

For detailed setup, calibration, operating instructions, and troubleshooting, read the [user guide](docs/user-guide.md).

## Repository structure

```text
IVoice/
├── Assets/
│   ├── Scenes/Main.unity
│   ├── Scripts/
│   │   ├── Python/             # Calibration and real-time acoustic analysis
│   │   └── Unity/
│   │       ├── Core/           # Capture, process management, settings, logging
│   │       ├── Interfaces/     # Extension contracts and example implementations
│   │       └── UI/             # Session setup and feedback widgets
│   ├── Calibration Files/     # Generated calibration data (local only)
│   ├── TrainingJSON/           # Generated session settings (local only)
│   ├── AudioInput/             # Generated recording (local only)
│   └── Logs/                   # Generated session CSVs (local only)
├── Packages/
└── ProjectSettings/
docs/
├── user-guide.md
├── technical-guide.md
└── known-limitations.md
media/
requirements.txt
CITATION.cff
LICENSE
```

## Research use and limitations

IVoice is research software, not a validated diagnostic or clinical decision-making tool. Loudness estimates are relative digital signal measurements, not calibrated sound-pressure levels. The source is provided for research and extension; verify the timing, calibration, and logging behavior before collecting research data. See [known limitations](docs/known-limitations.md). Recordings and session logs can contain sensitive information; keep them local and follow your approved data-management protocol.

## Citation

If you use IVoice in your research, please cite:

Iman Noferesti and Rahul Singh. 2026. IVoice: An Open-Source Real-Time Closed-Loop Voice Monitoring and Feedback Testbed for Cognitively Assistive Robots in Therapy. *Proceedings of the 2026 ACM/IEEE International Conference on Human-Robot Interaction*, 1303–1307. [https://doi.org/10.1145/3757279.3788809](https://doi.org/10.1145/3757279.3788809).

```bibtex
@inproceedings{noferesti2026ivoice,
  author    = {Noferesti, Iman and Singh, Rahul},
  title     = {IVoice: An Open-Source Real-Time Closed-Loop Voice Monitoring and Feedback Testbed for Cognitively Assistive Robots in Therapy},
  booktitle = {Proceedings of the 2026 ACM/IEEE International Conference on Human-Robot Interaction},
  year      = {2026},
  pages     = {1303--1307},
  doi       = {10.1145/3757279.3788809}
}
```

## License and contact

The original project includes an [MIT license](LICENSE). Third-party dependencies and assets retain their respective license terms; see [third-party materials](docs/third-party.md).

**Iman Noferesti** · University of Iowa · [imannoferesti.com](https://imannoferesti.com)

For questions or reproducible software issues, use the repository's Issues tab. Do not attach identifiable recordings or participant data.
