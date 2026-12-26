using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static StatRing;

public class RealTimeVoiceAnalyzer : MonoBehaviour, IVoiceCapture, IVoiceAnalysisEngine
{
    [Header("Alert Controllers")]
    public bool LoudAlert;
    public bool PitchAlert;

    public enum VoiceMode { Speech, Sustained }
    public VoiceMode currentMode = VoiceMode.Speech;

    [Header("Feedback Scenes")]
    public GameObject[] FeedbackScenes;
    private int currentSceneIndex = -1;
    public GameObject[] SpeechStopFeedback;

    [Header("Warning AudioClips")]
    public AudioClip[] alertClips;
    private AudioSource _audioSource;

    [Header("Controls")]
    public Button recordButton;
    private bool isClicked = false;

    [Header("Paths")]
    public GameObject referenceSettings;
    string pythonPath;
    PythonPath pythonPathScript;
    string pythonStreamScriptPath;  // real_time_stream.py (streamer)

    string tempWavPath;
    string outputCSVPath;
    string calibrationJsonPath;

    [Header("Policy Assets (optional)")]
    public ScriptableObject alertPolicyAsset;   // IAlertPolicy
    public ScriptableObject feedbackAsset;      // IFeedbackPresenter
    public ScriptableObject loggerAsset;        // IRunLogger

    private IAlertPolicy _alertPolicy;
    private IFeedbackPresenter _feedback;
    private IRunLogger _logger;

    public enum GraphMetric
    {
        RelPitch,
        RelLoud,
        RelPitchUp,
        RelPitchDown,
        RelLoudUp,
        RelLoudDown
    }

    [Header("Graphs (add as many as you like)")]
    [SerializeField]
    private List<GraphPanel> panels = new List<GraphPanel> { new GraphPanel() };

    [Header("Which panel drives the Time-In-Target ring?")]
    [Tooltip("Index into 'panels'. Only this panel controls the ringTimeInTarget gauge.")]
    public int ringSourcePanelIndex = 0;

    // Track last raw (per-frame) rel values to decide the trend, only meaningful in Speech mode.
    private bool _hasPrevRelPitch = false, _hasPrevRelLoud = false;
    private float _prevRelPitch = 0f, _prevRelLoud = 0f;

    [Header("Stack Bars")]
    public StackBar9Raw pitchBar;
    public StackBar9Raw loudBar;

    // --- StackBar UI response state ---
    private int   _stackPitchZone = 0;   // -1/0/+1
    private int   _stackLoudZone  = 0;   // -1/0/+1
    private float _stackPitchT0   = -1f; // last change t0
    private float _stackLoudT0    = -1f; // last change t0

    // --- Per-panel graph in-band state ---
    private int[]   _panelInBand;        // 0/1 per panel
    private float[] _panelInBandT0;      // last change t0 per panel

    // ---------- RINGS ----------
    [Header("Quality Rings")]
    public StatRing ringCPP;
    public StatRing ringHNR;
    public StatRing ringJitter;
    public StatRing ringShimmer;

    [Header("Time Control Ring")]
    public StatRing ringTime;
    public float targetT0Seconds = 10f; // set per task
    // cumulative time-in-target (since StartRecording)
    private double _cumInTargetPitchSec = 0.0;
    private double _cumInTargetLoudSec  = 0.0;

    public enum CppMode { CPP, CPPS }
    [Header("Quality Metric Variant")]
    public CppMode cppMode = CppMode.CPP; // default to CPP

    [Header("Targets (for bars/graph band)")]
    public float pitchTargetMin = -2f;
    public float pitchTargetMax = 2f;
    public float loudTargetMin  = -2f;
    public float loudTargetMax  = 2f;

    [Header("Time-In-Target")]
    public StatRing ringTimeInTarget;
    [Tooltip("Goal for how many seconds the graphed avg should be within target this run (used elsewhere if needed).")]
    public float targetInTargetSeconds = 6f;

    [Header("Recording")]
    public int recordLengthSeconds = 60;
    int sampleRate = 16000;
    string microphoneDevice = null;

    public enum RelAveragingMode { AllFrames, VoicedOnly }

    [Header("Averaging Content")]
    [Tooltip("Averaging for rel pitch/loud: All frames or only voiced frames (pitch>0 && ok).")]
    public RelAveragingMode relAveragingMode = RelAveragingMode.AllFrames;

    public enum AverageMode { BySeconds, ByCount }
    [Header("Averaging Settings")]
    public AverageMode averageMode = AverageMode.BySeconds;
    [Tooltip("Used if AverageMode=BySeconds")]
    public float averageWindowSeconds = 1.0f;
    [Tooltip("Used if AverageMode=ByCount")]
    public int averageWindowCount = 20;

    // ---- Trend-filtered primary graph window ----
    private struct GraphSamp { public float t0, val, instInTargetSec; }

    // ---- Extrema-driven gold line (phrase level) ----
    [Serializable] private struct ExtPt { public float t0; public float val; public bool isPeak; }
    [SerializeField] private float extremaMinSepSec = 0.12f;  // ~4 hops @30ms
    [SerializeField] private float extremaMinDelta  = 0.15f;  // min swing (Δrel)

    // Weighted midpoint between adjacent peak/trough (envelope center)
    private struct MidPt
    {
        public float t0;
        public float mid;   // envelope center
        public float span;  // |peak - trough| weight (>= extremaMinDelta)
    }

    // ====== Alerting controls (global) ======
    [Header("Alerts (Global)")]
    [Tooltip("Enable speech-mode gold-line outside alerts + pause")]
    [Header("Positive Messages")]
    public bool enableOnTargetMessages = true;

    public bool enableAlertsVoiced = true;
    [Tooltip("Enable sustained-mode outside alerts (no pause)")]
    public bool enableAlertsSustained = true;
    [Tooltip("Outside fraction threshold to trigger (0..1). Default 0.50")]
    [Range(0f, 1f)] public float outsideThreshold01 = 0.50f;
    [Tooltip("Start checking alerts this many seconds after recording starts")]
    public float alertActivationDelaySec = 1.0f;
    [Tooltip("Minimum seconds between consecutive alerts (both modes)")]
    public float alertCooldownSec = 1.0f;
    [Tooltip("Key to resume after a voiced-mode pause")]
    public KeyCode resumeKey = KeyCode.R;

    // t0-based alert gating
    private float _lastAlertT0 = -999f; // last alert time in t0 seconds

    private bool _alertsPaused = false;           // speech-mode soft pause
    private float _recStartWallTime = 0f;         // Time.time when StartRecording() called
    private float _lastAlertWallTime = -999f;     // last alert time (for cooldown)

    // runtime
    private AudioClip recording;
    private bool isRecording = false;
    private bool isAnalyzing = false;
    private Coroutine streamRoutine;

    // streaming pipe
    private Process streamProc;
    private BinaryWriter streamStdin;
    private StreamReader streamStdout;

    // pitches
    private float voicedBaselineF0Hz = 0f;
    private float sustainedBaselineF0Hz = 0f;

    // last pitch/loudness targets (for bar updates)
    private float _lastPitchMin = float.NaN, _lastPitchMax = float.NaN;
    private float _lastLoudMin  = float.NaN, _lastLoudMax  = float.NaN;

    // background reader
    private readonly ConcurrentQueue<FrameMsg> _inbound = new ConcurrentQueue<FrameMsg>();
    private CancellationTokenSource _readerCts;
    private Task _readerTask;

    private const float FrameDuration = 0.03f;
    private int _frameSamples;

    private byte[] _monoBytes; // reused for writes

    // Analysis engine config (last used)
    private VoiceAnalysisConfig _engineConfig;

    // rolling window for averages
    private struct Samp
    {
        public float t0, rp, rl;           // relative pitch/loud (diffs)
        public float jit, shim, hnr, cpp, cpp_cpp, cpp_cpps;
        public bool jitOk, shimOk, hnrOk, cppOk;
        public bool voiced;                // voiced frame flag
    }

    // count of voiced frames currently in the averaging window (for RP/RL voiced-only averaging)
    private int _cntRelVoiced = 0;

    private readonly Queue<Samp> _avgWin = new Queue<Samp>(256);

    private double _sumRP = 0.0, _sumRL = 0.0;
    private double _sumJit = 0.0, _sumShim = 0.0, _sumHNR = 0.0, _sumCPP = 0.0;
    private int    _cntJit = 0,   _cntShim = 0,   _cntHNR = 0,   _cntCPP = 0;
    private double _sumCPP_CPP = 0.0;
    private double _sumCPP_CPPS = 0.0;
    private int    _cntCPP_CPP = 0;
    private int    _cntCPP_CPPS = 0;

    // sliding-window time-in-target tracking (seconds) synced to averaging window
    private struct Hit
    {
        public float t0;        // frame t0
        public float dtPitch;   // this-frame seconds in target for pitch (0 or FrameDuration)
        public float dtLoud;    // this-frame seconds in target for loud
    }
    private readonly Queue<Hit> _hitWin = new Queue<Hit>(256);
    private double _sumHitPitchWin = 0.0;
    private double _sumHitLoudWin  = 0.0;

    // optional dt tracking from t0 stream
    private float _lastT0 = -1f;

    // small reusable formatter to avoid GC
    private readonly StringBuilder _fmt = new StringBuilder(64);

    // Training setup JSON
    TrainingSettingsDTO dto = new TrainingSettingsDTO();

    // Python stream stub
    [Serializable]
    private class StatusStub { public string status; }

    // Calibration data JSON
    [Serializable]
    private class CalibJson {
        public float backgroundThreshold;
        public float sustainedAvgPitch;
        public float sustainedAvgLoudness;
        public float sentenceAvgPitch;
        public float sentenceAvgLoudness;
    }

    // ====== Per-panel alert fields/state ======
    [Serializable]
    private class GraphPanel
    {
        [Header("Wiring")]
        public UILineGraphSimple graph;
        public GraphAxisLabels axisLabels;
        public TMP_Dropdown dropdown;
        [Tooltip("Optional per-panel readout (e.g., '0.00 s') for this graph.")]
        public TMP_Text txtTimeInTarget;
        [Header("On-Target (per panel)")]
        public bool praiseEnabled = true;
        [Range(0f, 1f)] public float onTargetThreshold01 = 0.70f;
        [TextArea] public string msgOnTarget = "Nice — you're right in the target.";

        [NonSerialized] public float lastInsideRatio = float.NaN; // 0..1 across the averaging window


        [Header("Selection")]
        public GraphMetric metric = GraphMetric.RelPitch;

        [Header("Alerting (per panel)")]
        public bool alertEnabled = true;
        public string panelName = "Panel";
        [Tooltip("Lower is higher priority (speech mode tie-breaker)")]
        public int alertPriority = 100;
        [TextArea] public string msgAbove = "Trending too high.";
        [TextArea] public string msgBelow = "Trending too low.";


        // ---- Runtime (per-panel) ----
        [NonSerialized] public bool labelsPrimed = false;

        // primary graph window
        [NonSerialized] public readonly Queue<GraphSamp> graphWin = new Queue<GraphSamp>(256);
        [NonSerialized] public double sumGraphVals = 0.0, sumGraphInTargetSec = 0.0;
        [NonSerialized] public int    cntGraph = 0;

        // slope & last filtered point (for extremum detection)
        [NonSerialized] public float  lastGraphFilteredVal = float.NaN, lastGraphFilteredT0 = 0f, lastGraphSlope = 0f;

        // last accepted extremum (for pairing)
        [NonSerialized] public float  lastExtremumT0 = -999f, lastExtremumVal = 0f;
        [NonSerialized] public bool   hasLastExtremum = false, lastExtremumIsPeak = false;

        // midpoint accumulator (envelope center)
        [NonSerialized] public readonly Queue<MidPt> midPts = new Queue<MidPt>(128);
        
        [NonSerialized] public double sumWValMid = 0.0, sumWMid = 0.0;

        // per-panel phrase in-target (used in Speech mode)
        [NonSerialized] public double cumPhraseInTargetSec = 0.0;

        // ====== outside-band tracking (for alerts) ======
        [Serializable]
        public struct OutSamp
        {
            public float t0;
            public float dtAbove;
            public float dtBelow;

            public OutSamp(float t0, float dtAbove, float dtBelow)
            {
                this.t0 = t0;
                this.dtAbove = dtAbove;
                this.dtBelow = dtBelow;
            }
        }
        [NonSerialized] public readonly Queue<OutSamp> outWin = new Queue<OutSamp>(256);
        // ---- On-target ("praise") runtime ----
        [Serializable]
        public struct InSamp { public float t0; public float dt; public InSamp(float t0, float dt){ this.t0=t0; this.dt=dt; } }
        [NonSerialized] public readonly Queue<InSamp> inWin = new Queue<InSamp>(256);
        [NonSerialized] public double sumInTargetAlert = 0.0; // t0 seconds inside band for alerts basis

        [NonSerialized] public double sumOutAbove = 0.0, sumOutBelow = 0.0;
        // Inside class GraphPanel (runtime section)
        [NonSerialized] public float lastPhraseLevel = float.NaN;     // gold line (Speech mode)
        [NonSerialized] public float lastOutsideRatio = float.NaN;    // 0..1 across the averaging window
        [NonSerialized] public float lastOutPctAbove = float.NaN;     // 0..1 of out-of-band that is 'above'
        [NonSerialized] public float lastOutPctBelow = float.NaN;     // 0..1 of out-of-band that is 'below'


        // Helpers to clear alert windows quickly
        public void ClearAlertsWindow()
        {
            outWin.Clear();
            sumOutAbove = 0.0;
            sumOutBelow = 0.0;
        }
    }

    // ================= SNAPSHOT SURFACE (public, read-only) =================
    [Serializable]
    public struct FrameSnapshot
    {
        public string timestamp;

        public float t, t0;
        public string mode;
        public float pitch_Hz, loudness_dB, rel_pitch_diff, rel_loud_diff;
        public bool ok, jitter_ok, shimmer_ok, hnr_ok, cpp_ok;
        public float jitter, shimmer, hnr_dB, cpp;
        public float cpp_cpp, cpp_cpps;

        public float avg_rel_pitch, avg_rel_loud, avg_jitter_pct, avg_shimmer_pct, avg_hnr_dB, avg_cpp;
        public float avg_cpp_cpp;
        public float avg_cpp_cpps;

        public float inst_in_target_pitch_sec, inst_in_target_loud_sec;
        public float win_in_target_pitch_sec, win_in_target_loud_sec;
        public float cum_in_target_pitch_sec, cum_in_target_loud_sec;

        public float pitchTargetMin, pitchTargetMax, loudTargetMin, loudTargetMax;
        public float targetT0Seconds, targetInTargetSeconds, averageWindowSeconds;

        public float outsideThreshold01;          // copy of analyzer.outsideThreshold01

        // Per-panel arrays, index matches 'panels' ordering
        public float[] panel_gold;                // gold line (phrase level) per panel (NaN when not applicable)
        public float[] panel_outside_ratio;       // 0..1 outside fraction across the averaging window
        public float[] panel_pct_above;           // 0..1 of outside that is above
        public float[] panel_pct_below;           // 0..1 of outside that is below

        // --- UI response (StackBar) ---
        public int   stack_pitch_zone;   // -1/0/+1 (Below/In/Above)
        public float stack_pitch_t0;     // last t0 of zone change
        public int   stack_loud_zone;    // -1/0/+1
        public float stack_loud_t0;      // last t0 of zone change

        // --- UI response (Graphs) ---
        public int[]   panel_inband;     // 0/1 per panel (in-band)
        public float[] panel_inband_t0;  // last t0 band-change per panel

    }

    private FrameSnapshot _lastSnapshot;
    public bool IsRecording => isRecording;

    private int _writesSinceFlush = 0;
    private const int FlushStride = 3;

    // Reuse buffers (avoid per-hop allocations)
    private float[] _frameBuf;
    private float[] _monoBuf;


    // ----- Instantaneous gold (no horizon) for bars in Speech mode -----
    [Serializable]
    private struct InstantGoldState
    {
        public bool hasLast;           // have a confirmed extremum?
        public bool lastWasPeak;       // type of the confirmed extremum
        public float lastExtT0;        // t0 of confirmed extremum
        public float lastExtVal;       // value of confirmed extremum

        public bool hasCand;           // live candidate (current run toward next extremum)
        public bool candIsPeak;        // candidate type
        public float candT0;           // candidate t0
        public float candVal;          // candidate value

        public float lastFilteredVal;  // last filtered sample (same stream you feed bars)
        public float lastSlope;        // last slope
        public float lastFilteredT0;   // t0 of last filtered sample

        // outputs (updated every frame)
        public float currentMid;       // instantaneous midpoint (what we send to bars)
        public float currentSpan;      // |lastExtVal - candVal| (debug)
    }

    private InstantGoldState _goldPitch, _goldLoud;
    private float _goldPitchNow = float.NaN;
    private float _goldLoudNow  = float.NaN;

    [Header("Sustained (/a/) — healthy-ish")]
    public ThresholdSet sustainedCPP = new ThresholdSet
    {
        direction = MetricDirection.HigherIsBetter,
        red = 11f,
        green = 15f,
        hysteresisFrac = 0.10f
    };
    public ThresholdSet sustainedCPPS = new ThresholdSet
    {
        direction = MetricDirection.HigherIsBetter,
        red = 3f,
        green = 7f,
        hysteresisFrac = 0.10f
    };
    public ThresholdSet sustainedHNR = new ThresholdSet
    {
        direction = MetricDirection.HigherIsBetter,
        red = 10f,
        green = 15f,
        hysteresisFrac = 0.10f
    };
    // Jitter/Shimmer expect % → feed values already converted to percent
    public ThresholdSet sustainedJitterPct = new ThresholdSet
    {
        direction = MetricDirection.LowerIsBetter,
        red = 2.0f,   // >2% red
        green = 1.0f, // ≤1% green
        hysteresisFrac = 0.10f
    };
    public ThresholdSet sustainedShimmerPct = new ThresholdSet
    {
        direction = MetricDirection.LowerIsBetter,
        red = 6.0f,    // >6% red
        green = 3.5f,  // ≤3.5% green
        hysteresisFrac = 0.10f
    };

    [Header("Voiced (running speech) — looser")]
    public ThresholdSet speechCPP = new ThresholdSet
    {
        direction = MetricDirection.HigherIsBetter,
        red = 6.5f,
        green = 9.0f,
        hysteresisFrac = 0.10f
    };
    public ThresholdSet speechCPPS = new ThresholdSet
    {
        direction = MetricDirection.HigherIsBetter,
        red = 2f,
        green = 4f,
        hysteresisFrac = 0.10f
    };
    public ThresholdSet speechHNR = new ThresholdSet
    {
        direction = MetricDirection.HigherIsBetter,
        red = 10f,
        green = 15f,
        hysteresisFrac = 0.10f
    };
    public ThresholdSet speechJitterPct = new ThresholdSet
    {
        direction = MetricDirection.LowerIsBetter,
        red = 3.0f,   // >3% red
        green = 1.5f, // ≤1.5% green
        hysteresisFrac = 0.10f
    };
    public ThresholdSet speechShimmerPct = new ThresholdSet
    {
        direction = MetricDirection.LowerIsBetter,
        red = 8.0f,  // >8% red
        green = 5.0f,// ≤5% green
        hysteresisFrac = 0.10f
    };

    [Header("Time Control (percent toward target)")]
    public ThresholdSet timePct01 = new ThresholdSet
    {
        direction = MetricDirection.HigherIsBetter,
        red = 0.60f,    // <60% red
        green = 1.00f,  // ≥100% green
        hysteresisFrac = 0.10f
    };

    void Awake()
    {
        pythonPathScript = referenceSettings.GetComponent<PythonPath>();
        pythonPath = pythonPathScript.pythonPath;
    }

    void Start()
    {
        if (currentMode == VoiceMode.Sustained)
        {
            FeedbackScenes[0].SetActive(true);
        }

        _audioSource = GetComponent<AudioSource>();

        // Bind policies (fall back to internal behavior if not set)
        _alertPolicy = alertPolicyAsset as IAlertPolicy;
        _feedback = feedbackAsset as IFeedbackPresenter;
        _logger = loggerAsset as IRunLogger;

        // If using our default presenter, pass your scene refs and audio source
        var dfp = _feedback as DefaultFeedbackPresenter;
        if (dfp != null)
        {
            dfp.FeedbackScenes = FeedbackScenes;
            dfp.SpeechStopFeedback = SpeechStopFeedback;
            dfp.Audio = _audioSource;
            dfp.Clips = alertClips;
        }
        
        if (string.IsNullOrEmpty(tempWavPath))
            tempWavPath = Path.Combine(Application.dataPath, "AudioInput", "temp_recording.wav");

        if (string.IsNullOrEmpty(pythonStreamScriptPath))
            pythonStreamScriptPath = Path.Combine(Application.dataPath, "Scripts/Python/real_time_stream.py");
        if (string.IsNullOrEmpty(calibrationJsonPath))
            calibrationJsonPath = Path.Combine(Application.dataPath, "Calibration Files", "calibration_data.json");

        LoadCalibrationAverages();

        _frameSamples = Mathf.RoundToInt(FrameDuration * sampleRate);

        NormalizeRange(ref pitchTargetMin, ref pitchTargetMax);
        NormalizeRange(ref loudTargetMin, ref loudTargetMax);

        if (pitchBar) pitchBar.SetTargets(pitchTargetMin, pitchTargetMax);
        if (loudBar) loudBar.SetTargets(loudTargetMin, loudTargetMax);

        if (ringCPP) { ringCPP.SetLabel("CPP"); ringCPP.unitsSuffix = " dB"; ringCPP.decimals = 1; }
        if (ringHNR) { ringHNR.SetLabel("HNR"); ringHNR.unitsSuffix = " dB"; ringHNR.decimals = 1; }
        if (ringJitter) { ringJitter.SetLabel("Jitter"); ringJitter.unitsSuffix = " %"; ringJitter.decimals = 1; }
        if (ringShimmer) { ringShimmer.SetLabel("Shimmer"); ringShimmer.unitsSuffix = " %"; ringShimmer.decimals = 1; }
        if (ringTime) { ringTime.SetLabel("Time"); }
        if (ringTimeInTarget) { ringTimeInTarget.SetLabel("Time-In-Target"); }

        if (recordButton)
        {
            recordButton.onClick.RemoveAllListeners();
            recordButton.onClick.AddListener(ToggleRecord);
        }

        // Wire up all panels
        for (int i = 0; i < panels.Count; i++)
        {
            var p = panels[i];
            if (p.dropdown)
            {
                int capture = i; // closure
                p.dropdown.onValueChanged.RemoveAllListeners();
                p.dropdown.onValueChanged.AddListener((idx) => OnGraphMetricDropdownChanged(capture, idx));
            }
            UpdateTargetBandForPanel(i);
            if (p.txtTimeInTarget) p.txtTimeInTarget.text = "0.00 s";
            p.labelsPrimed = false;
            if (p.axisLabels && p.graph) p.axisLabels.RefreshFromGraphWindow();
        }

        // Allocate per-panel in-band trackers
        _panelInBand = new int[panels.Count];
        _panelInBandT0 = new float[panels.Count];
        for (int i = 0; i < panels.Count; i++)
        {
            _panelInBand[i] = 0;
            _panelInBandT0[i] = -1f;

            var p = panels[i];
            if (p.graph != null)
            {
                int idx = i; // capture
                p.graph.OnBandChanged += (t0, inBand) =>
                {
                    _panelInBand[idx] = inBand ? 1 : 0;
                    _panelInBandT0[idx] = t0;
                };
            }
        }

        dto = TrainingSettingsStorage.Load();

        
    }

    void Update()
    {

        dto = TrainingSettingsStorage.Load();

        LoudAlert = dto.enableLoudnessAlert;
        PitchAlert = dto.enablePitchAlert;
        outsideThreshold01 = (float)dto.outsideThreshold;
        alertActivationDelaySec = (float)dto.alertActivationDelay;
        alertCooldownSec = (float)dto.alertCooldown;

        if (dto.mode == Mode.SustainedVowel)
        {
            sustainedCPP.red = (float)dto.redCPP;
            sustainedCPP.green = (float)dto.greenCPP;
            sustainedCPP.hysteresisFrac = (float)dto.hysteresisCPP;

            sustainedCPPS.red = (float)dto.redCPPS;
            sustainedCPPS.green = (float)dto.greenCPPS;
            sustainedCPPS.hysteresisFrac = (float)dto.hysteresisCPPS;

            sustainedHNR.red = (float)dto.redHNR;
            sustainedHNR.green = (float)dto.greenHNR;
            sustainedHNR.hysteresisFrac = (float)dto.hysteresisHNR;

            sustainedJitterPct.red = (float)dto.redJitter;
            sustainedJitterPct.green = (float)dto.greenJitter;
            sustainedJitterPct.hysteresisFrac = (float)dto.hysteresisJitter;

            sustainedShimmerPct.red = (float)dto.redShimmer;
            sustainedShimmerPct.green = (float)dto.greenShimmer;
            sustainedShimmerPct.hysteresisFrac = (float)dto.hysteresisShimmer;
        }

        else
        {
            speechCPP.red = (float)dto.redCPP;
            speechCPP.green = (float)dto.greenCPP;
            speechCPP.hysteresisFrac = (float)dto.hysteresisCPP;

            speechCPPS.red = (float)dto.redCPPS;
            speechCPPS.green = (float)dto.greenCPPS;
            speechCPPS.hysteresisFrac = (float)dto.hysteresisCPPS;

            speechHNR.red = (float)dto.redHNR;
            speechHNR.green = (float)dto.greenHNR;
            speechHNR.hysteresisFrac = (float)dto.hysteresisHNR;

            speechJitterPct.red = (float)dto.redJitter;
            speechJitterPct.green = (float)dto.greenJitter;
            speechJitterPct.hysteresisFrac = (float)dto.hysteresisJitter;

            speechShimmerPct.red = (float)dto.redShimmer;
            speechShimmerPct.green = (float)dto.greenShimmer;
            speechShimmerPct.hysteresisFrac = (float)dto.hysteresisShimmer;
        }
    

        if (LoudAlert)
        {
            panels[0].alertEnabled = true;
        }
        else
        {
            panels[0].alertEnabled = false;
        }

        if (PitchAlert)
        {
            panels[1].alertEnabled = true;
        }
        else
        {
            panels[1].alertEnabled = false;
        }


        // ---- Resume from pause? ----
        if ((_alertsPaused && Input.GetKeyDown(resumeKey)) || (_alertsPaused && isClicked))
        {
            isClicked = false;
            ResumeFromPause();
        }

        // ---- Training settings -> targets ----
        RecomputePitchTargetsFromDTO();

        loudTargetMin = (float)dto.loudMin;
        loudTargetMax = (float)dto.loudMax;
        NormalizeRange(ref loudTargetMin, ref loudTargetMax);

        targetT0Seconds = (float)dto.durationMaxSec;
        targetInTargetSeconds = (float)dto.inTargetSec;

        // Update all graph target bands once per frame
        UpdateTargetBandsAll();

        // ---- Refresh bar targets if changed ----
        if (pitchBar && (!Mathf.Approximately(pitchTargetMin, _lastPitchMin) ||
                        !Mathf.Approximately(pitchTargetMax, _lastPitchMax)))
        {
            pitchBar.SetTargets(pitchTargetMin, pitchTargetMax);
            _lastPitchMin = pitchTargetMin; _lastPitchMax = pitchTargetMax;
        }
        if (loudBar && (!Mathf.Approximately(loudTargetMin, _lastLoudMin) ||
                        !Mathf.Approximately(loudTargetMax, _lastLoudMax)))
        {
            loudBar.SetTargets(loudTargetMin, loudTargetMax);
            _lastLoudMin = loudTargetMin; _lastLoudMax = loudTargetMax;
        }

        // ---- Hotkeys ----
        if (Input.GetKeyDown(KeyCode.Space) && !isRecording && !isAnalyzing) StartRecording();
        else if (Input.GetKeyUp(KeyCode.Space) && isRecording) StopRecordingAndAnalyze();

        // ---- Drain stream ----
        if (_inbound.IsEmpty) return;

        FrameMsg m;
        while (_inbound.TryDequeue(out m))
        {

            // Notify any listeners via IVoiceAnalysisEngine
            if (OnFrameAnalyzed != null)
            {
                var af = new AnalysisFrame
                {
                    t = m.t,
                    t0 = m.t0,
                    pitch_Hz = m.pitch_Hz,
                    loudness_dB = m.loudness_dB,
                    rel_pitch_diff = m.rel_pitch_diff,
                    rel_loud_diff = m.rel_loud_diff,
                    jitter = m.jitter,
                    shimmer = m.shimmer,
                    hnr_dB = m.hnr_dB,
                    cpp = m.cpp,
                    cpp_cpp = m.cpp_cpp,
                    cpp_cpps = m.cpp_cpps,
                    mode = m.mode,
                    ok = m.ok,
                    jitter_ok = m.jitter_ok,
                    shimmer_ok = m.shimmer_ok,
                    hnr_ok = m.hnr_ok,
                    cpp_ok = m.cpp_ok
                };
                OnFrameAnalyzed.Invoke(af);
            }

            // per-panel axis-label priming
            for (int i = 0; i < panels.Count; i++)
            {
                var p = panels[i];
                if (!p.labelsPrimed && p.graph != null && p.axisLabels != null)
                {
                    p.axisLabels.RefreshFromGraphWindow();
                    p.labelsPrimed = true;
                }
            }

            // Averaging window push
            bool voiced = (m.ok && m.pitch_Hz > 0f);
            PushAvgSample(
                m.t0,
                m.rel_pitch_diff, m.rel_loud_diff,
                m.jitter, m.shimmer, m.hnr_dB,
                m.cpp, m.cpp_cpp, m.cpp_cpps,
                m.jitter_ok, m.shimmer_ok, m.hnr_ok, m.cpp_ok,
                voiced
            );

            int denomRP = (relAveragingMode == RelAveragingMode.AllFrames) ? _avgWin.Count : _cntRelVoiced;
            if (denomRP <= 0) { _lastT0 = m.t0; continue; }

            double avgRP = _sumRP / denomRP;
            double avgRL = _sumRL / denomRP;

            // --- Stackbars: use instantaneous gold line in Speech mode; fallback to filtered avg otherwise ---
            float barPitchVal = (float)avgRP;
            float barLoudVal = (float)avgRL;

            if (currentMode == VoiceMode.Speech && denomRP > 0)
            {
                // Feed the *same filtered series* already compute for the panels
                UpdateInstantGold(ref _goldPitch, m.t0, (float)avgRP);
                UpdateInstantGold(ref _goldLoud, m.t0, (float)avgRL);

                _goldPitchNow = _goldPitch.currentMid;
                _goldLoudNow = _goldLoud.currentMid;

                barPitchVal = _goldPitchNow;
                barLoudVal = _goldLoudNow;
            }


            // NOTE: Units stay aligned with rel diffs (Hz for pitch diff, dB for loud diff).
            if (pitchBar) pitchBar.UpdateValue(barPitchVal, "Hz");
            if (loudBar) loudBar.UpdateValue(barLoudVal, "dB");


            // Secondary averages for labels
            bool haveJit = _cntJit > 0;
            bool haveShim = _cntShim > 0;
            bool haveHNR = _cntHNR > 0;
            bool haveCPP = _cntCPP > 0;
            bool haveCPP_CPP = _cntCPP_CPP > 0;
            bool haveCPP_CPPS = _cntCPP_CPPS > 0;

            double avgJit = haveJit ? (_sumJit / _cntJit) : double.NaN;
            double avgShim = haveShim ? (_sumShim / _cntShim) : double.NaN;
            double avgHNR = haveHNR ? (_sumHNR / _cntHNR) : double.NaN;
            double avgCPP = haveCPP ? (_sumCPP / _cntCPP) : double.NaN;
            double avgCPP_CPP = haveCPP_CPP ? (_sumCPP_CPP / _cntCPP_CPP) : double.NaN;
            double avgCPP_CPPS = haveCPP_CPPS ? (_sumCPP_CPPS / _cntCPP_CPPS) : double.NaN;

            // ---- Time base & canonical in-target ----
            float dt0 = Mathf.Max(0f, m.t0 - Mathf.Max(0f, _lastT0));
            float instPitch = 0f, instLoud = 0f;
            if (dt0 > 0f)
            {
                if ((float)avgRP >= pitchTargetMin && (float)avgRP <= pitchTargetMax) instPitch = dt0;
                if ((float)avgRL >= loudTargetMin && (float)avgRL <= loudTargetMax) instLoud = dt0;
            }

            _hitWin.Enqueue(new Hit { t0 = m.t0, dtPitch = instPitch, dtLoud = instLoud });
            _sumHitPitchWin += instPitch;
            _sumHitLoudWin += instLoud;

            _cumInTargetPitchSec += instPitch;
            _cumInTargetLoudSec += instLoud;

            if (averageMode == AverageMode.BySeconds)
            {
                float horizon = Mathf.Max(0.03f, averageWindowSeconds);
                float cutoff = m.t0 - horizon;
                while (_hitWin.Count > 0 && _hitWin.Peek().t0 < cutoff)
                {
                    var old = _hitWin.Dequeue();
                    _sumHitPitchWin -= old.dtPitch;
                    _sumHitLoudWin -= old.dtLoud;
                }
            }
            else
            {
                int maxN = Mathf.Max(1, averageWindowCount);
                while (_hitWin.Count > maxN)
                {
                    var old = _hitWin.Dequeue();
                    _sumHitPitchWin -= old.dtPitch;
                    _sumHitLoudWin -= old.dtLoud;
                }
            }

            // Time goal ring
            if (ringTime)
            {
                bool timeReady = (_lastT0 >= 0f);
                ringTime.UpdateProgressSeconds(m.t0, Mathf.Max(1e-6f, targetT0Seconds), timeReady, timePct01, showFill: true);
            }

            // QUALITY rings
            bool qReady = QualityDataReady();
            if (currentMode == VoiceMode.Sustained)
            {
                if (ringCPP) { if (haveCPP) ringCPP.UpdateStat((float)avgCPP, qReady, sustainedCPP); else ringCPP.ResetGray(); }
                if (ringHNR) { if (haveHNR) ringHNR.UpdateStat((float)avgHNR, qReady, sustainedHNR); else ringHNR.ResetGray(); }
                if (ringJitter) { if (haveJit) ringJitter.UpdateStat((float)(avgJit * 100f), qReady, sustainedJitterPct); else ringJitter.ResetGray(); }
                if (ringShimmer) { if (haveShim) ringShimmer.UpdateStat((float)(avgShim * 100f), qReady, sustainedShimmerPct); else ringShimmer.ResetGray(); }
            }
            else
            {
                if (ringCPP) { if (haveCPP) ringCPP.UpdateStat((float)avgCPP, qReady, speechCPP); else ringCPP.ResetGray(); }
                if (ringHNR) { if (haveHNR) ringHNR.UpdateStat((float)avgHNR, qReady, speechHNR); else ringHNR.ResetGray(); }
                if (ringJitter) { if (haveJit) ringJitter.UpdateStat((float)(avgJit * 100f), qReady, speechJitterPct); else ringJitter.ResetGray(); }
                if (ringShimmer) { if (haveShim) ringShimmer.UpdateStat((float)(avgShim * 100f), qReady, speechShimmerPct); else ringShimmer.ResetGray(); }
            }


            // ================= Per-panel graphing + alert tracking =================
            // We'll collect alert candidates after the panel loop, then resolve per mode.
            List<(int panelIndex, float outsideRatio, float pctAbove, float pctBelow)> alertCandidates = null;

            for (int i = 0; i < panels.Count; i++)
            {
                var p = panels[i];
                if (p.graph == null) continue;

                bool graphIsPitch = IsPitchSelection(p.metric);
                bool useTrendGate =
                    (currentMode == VoiceMode.Speech) &&
                    (p.metric == GraphMetric.RelPitchUp || p.metric == GraphMetric.RelPitchDown ||
                     p.metric == GraphMetric.RelLoudUp || p.metric == GraphMetric.RelLoudDown);

                float rawRP = m.rel_pitch_diff;
                float rawRL = m.rel_loud_diff;
                float rawValForGraph = graphIsPitch ? rawRP : rawRL;

                bool graphUseThisFrame = true;
                if (useTrendGate)
                {
                    if (graphIsPitch) graphUseThisFrame = _hasPrevRelPitch && TrendAllowsUse(rawRP, _prevRelPitch, p.metric);
                    else graphUseThisFrame = _hasPrevRelLoud && TrendAllowsUse(rawRL, _prevRelLoud, p.metric);
                }

                // Only graph when the frame is actually valid audio
                bool passGraphGate = graphIsPitch ? voiced : m.ok;

                float instThisFrameForGraph = 0f;
                if (graphUseThisFrame && dt0 > 0f && passGraphGate)
                {
                    if (graphIsPitch)
                    {
                        if (rawValForGraph >= pitchTargetMin && rawValForGraph <= pitchTargetMax) instThisFrameForGraph = dt0;
                    }
                    else
                    {
                        if (rawValForGraph >= loudTargetMin && rawValForGraph <= loudTargetMax) instThisFrameForGraph = dt0;
                    }

                    p.graphWin.Enqueue(new GraphSamp { t0 = m.t0, val = rawValForGraph, instInTargetSec = instThisFrameForGraph });
                    p.sumGraphVals += rawValForGraph;
                    p.sumGraphInTargetSec += instThisFrameForGraph;
                    p.cntGraph++;
                }

                // Trim to match AverageMode
                if (averageMode == AverageMode.BySeconds)
                {
                    float horizon = Mathf.Max(0.03f, averageWindowSeconds);
                    float cutoff = m.t0 - horizon;
                    while (p.graphWin.Count > 0 && p.graphWin.Peek().t0 < cutoff)
                    {
                        var old = p.graphWin.Dequeue();
                        p.sumGraphVals -= old.val;
                        p.sumGraphInTargetSec -= old.instInTargetSec;
                        p.cntGraph = Mathf.Max(0, p.cntGraph - 1);
                    }
                }
                else
                {
                    int maxN = Mathf.Max(1, averageWindowCount);
                    while (p.graphWin.Count > maxN)
                    {
                        var old = p.graphWin.Dequeue();
                        p.sumGraphVals -= old.val;
                        p.sumGraphInTargetSec -= old.instInTargetSec;
                        p.cntGraph = Mathf.Max(0, p.cntGraph - 1);
                    }
                }




                bool haveGraphAvg = (p.cntGraph > 0);
                float graphAvgValFiltered = haveGraphAvg ? (float)(p.sumGraphVals / p.cntGraph) : float.NaN;

                if (haveGraphAvg) p.graph.AddSample(m.t0, graphAvgValFiltered);

                // Gold line (phrase level in Voiced)
                p.graph.SetSecondaryEnabled(currentMode == VoiceMode.Speech);
                float phraseLevel = graphAvgValFiltered; // fallback


                if (currentMode == VoiceMode.Speech && haveGraphAvg)
                {
                    // Extremum detection on filtered series
                    float slope = float.IsNaN(p.lastGraphFilteredVal) ? 0f : (graphAvgValFiltered - p.lastGraphFilteredVal);
                    bool isPeak = (p.lastGraphSlope > 0f && slope <= 0f);
                    bool isTrough = (p.lastGraphSlope < 0f && slope >= 0f);

                    if (isPeak || isTrough)
                    {
                        bool sepOK = (!p.hasLastExtremum) || ((m.t0 - p.lastExtremumT0) >= extremaMinSepSec);
                        float span = p.hasLastExtremum ? Mathf.Abs(p.lastGraphFilteredVal - p.lastExtremumVal) : 0f;
                        bool promOK = (!p.hasLastExtremum) || (span >= extremaMinDelta);

                        if (sepOK && promOK)
                        {
                            if (p.hasLastExtremum && (p.lastExtremumIsPeak != isPeak))
                            {
                                float w = Mathf.Max(extremaMinDelta, span);
                                float mid = 0.5f * (p.lastExtremumVal + p.lastGraphFilteredVal);

                                p.midPts.Enqueue(new MidPt { t0 = m.t0, mid = mid, span = w });
                                p.sumWValMid += mid * w;
                                p.sumWMid += w;
                            }
                            p.lastExtremumT0 = m.t0;
                            p.lastExtremumVal = p.lastGraphFilteredVal;
                            p.lastExtremumIsPeak = isPeak;
                            p.hasLastExtremum = true;
                        }
                    }

                    // Trim midpoint window
                    if (averageMode == AverageMode.BySeconds)
                    {
                        float horizon = Mathf.Max(0.03f, averageWindowSeconds);
                        float cutoff = m.t0 - horizon;
                        while (p.midPts.Count > 0 && p.midPts.Peek().t0 < cutoff)
                        {
                            var old = p.midPts.Dequeue();
                            p.sumWValMid -= old.mid * old.span;
                            p.sumWMid -= old.span;
                        }
                    }
                    else
                    {
                        int maxN = Mathf.Max(1, Mathf.CeilToInt(averageWindowCount * 0.5f));
                        while (p.midPts.Count > maxN)
                        {
                            var old = p.midPts.Dequeue();
                            p.sumWValMid -= old.mid * old.span;
                            p.sumWMid -= old.span;
                        }
                    }

                    phraseLevel = (p.sumWMid > 1e-6) ? (float)(p.sumWValMid / p.sumWMid) : graphAvgValFiltered;
                    p.graph.SetSecondaryHorizontal(phraseLevel);
                    p.lastPhraseLevel = phraseLevel;
                }
                else
                {
                    p.graph.SetSecondaryEnabled(false);
                }


                // store panel-local slope/filter states
                p.lastGraphSlope = float.IsNaN(p.lastGraphFilteredVal) ? 0f : (graphAvgValFiltered - p.lastGraphFilteredVal);
                p.lastGraphFilteredVal = graphAvgValFiltered;
                p.lastGraphFilteredT0 = m.t0;


                // ====== Outside-band accounting for alerts ======
                if (dt0 > 0f && graphUseThisFrame && passGraphGate)
                {
                    float valForAlert =
                        (currentMode == VoiceMode.Speech) ? phraseLevel : graphAvgValFiltered;

                    bool above = false, below = false;

                    if (IsPitchSelection(p.metric))
                    {
                        above = valForAlert > pitchTargetMax;
                        below = valForAlert < pitchTargetMin;
                    }
                    else
                    {
                        above = valForAlert > loudTargetMax;
                        below = valForAlert < loudTargetMin;
                    }

                    if (above || below)
                    {
                        var entry = new GraphPanel.OutSamp(m.t0, above ? dt0 : 0f, below ? dt0 : 0f);
                        p.outWin.Enqueue(entry);
                        if (above) p.sumOutAbove += dt0;
                        if (below) p.sumOutBelow += dt0;
                    }

                    // Trim outWin by the same horizon logic
                    if (averageMode == AverageMode.BySeconds)
                    {
                        float horizon = Mathf.Max(0.03f, averageWindowSeconds);
                        float cutoff = m.t0 - horizon;
                        while (p.outWin.Count > 0 && p.outWin.Peek().t0 < cutoff)
                        {
                            var old = p.outWin.Dequeue();
                            p.sumOutAbove -= old.dtAbove;
                            p.sumOutBelow -= old.dtBelow;
                        }
                    }
                    else
                    {
                        int maxN = Mathf.Max(1, averageWindowCount);
                        while (p.outWin.Count > maxN)
                        {
                            var old = p.outWin.Dequeue();
                            p.sumOutAbove -= old.dtAbove;
                            p.sumOutBelow -= old.dtBelow;
                        }
                    }

                    // ====== Inside-band accounting for praise (same gating, same signal, same horizon) ======
                    if (dt0 > 0f && graphUseThisFrame && passGraphGate)
                    {
                        // If not above and not below, it's inside the band for alerts
                        if (!(above || below))
                        {
                            var wasIn = new GraphPanel.InSamp(m.t0, dt0);
                            p.inWin.Enqueue(wasIn);
                            p.sumInTargetAlert += dt0;
                        }

                        // Trim inWin using the SAME window policy as outside/graph
                        if (averageMode == AverageMode.BySeconds)
                        {
                            float horizon = Mathf.Max(0.03f, averageWindowSeconds);
                            float cutoff = m.t0 - horizon;
                            while (p.inWin.Count > 0 && p.inWin.Peek().t0 < cutoff)
                            {
                                var old = p.inWin.Dequeue();
                                p.sumInTargetAlert -= old.dt;
                            }
                        }
                        else
                        {
                            int maxN = Mathf.Max(1, averageWindowCount);
                            while (p.inWin.Count > maxN)
                            {
                                var old = p.inWin.Dequeue();
                                p.sumInTargetAlert -= old.dt;
                            }
                        }
                    }

                }

                // ====== Collect alert candidates (ratio >= threshold) ======
                // Denominator is total considered time in the window for this panel: in-band + out-of-band
                // ====== Outside-band accounting summary (for logging + alerts) ======
                // ====== Alerts basis: use t₀-integrated inside/outside over the same window ======
                double inBand = p.sumInTargetAlert;                 // <-- use inside time from the alerts basis
                double outTot = p.sumOutAbove + p.sumOutBelow;
                double denom = inBand + outTot;

                float outsideRatio = (denom > 1e-6) ? (float)(outTot / denom) : float.NaN;
                float pctAbove = (outTot > 1e-6) ? (float)(p.sumOutAbove / outTot) : float.NaN;
                float pctBelow = (outTot > 1e-6) ? 1f - pctAbove : float.NaN;

                float insideRatio = (denom > 1e-6) ? (float)(inBand / denom) : float.NaN;
                p.lastInsideRatio = insideRatio;

                // Stash for the logger
                p.lastOutsideRatio = outsideRatio;
                p.lastOutPctAbove = pctAbove;
                p.lastOutPctBelow = pctBelow;

                // ====== Alert candidate collection (unchanged behavior) ======
                if (!float.IsNaN(outsideRatio) && outsideRatio >= outsideThreshold01)
                {
                    if (alertCandidates == null) alertCandidates = new List<(int, float, float, float)>(2);
                    alertCandidates.Add((i, outsideRatio,
                        float.IsNaN(pctAbove) ? 0f : pctAbove,
                        float.IsNaN(pctBelow) ? 0f : pctBelow));
                }


                // In-target ring/labels per panel (existing behavior)
                if (currentMode == VoiceMode.Speech)
                {
                    bool inBandNow = IsPitchSelection(p.metric)
                        ? (phraseLevel >= pitchTargetMin && phraseLevel <= pitchTargetMax)
                        : (phraseLevel >= loudTargetMin && phraseLevel <= loudTargetMax);

                    if (inBandNow && dt0 > 0f) p.cumPhraseInTargetSec += dt0;

                    if (i == ringSourcePanelIndex && ringTimeInTarget)
                    {
                        bool ready = QualityDataReady();
                        ringTimeInTarget.UpdateProgressSeconds(
                            (float)p.cumPhraseInTargetSec,
                            Mathf.Max(1e-6f, targetInTargetSeconds),
                            ready,
                            timePct01,
                            showFill: true
                        );
                    }
                    if (p.txtTimeInTarget)
                        p.txtTimeInTarget.text = ((float)p.cumPhraseInTargetSec).ToString("0.00", CultureInfo.InvariantCulture) + " s";
                }
                else
                {
                    // Sustained mode: accumulate per-panel time-in-target (like Speech)
                    bool inBandNow = IsPitchSelection(p.metric)
                        ? (graphAvgValFiltered >= pitchTargetMin && graphAvgValFiltered <= pitchTargetMax)
                        : (graphAvgValFiltered >= loudTargetMin && graphAvgValFiltered <= loudTargetMax);

                    if (inBandNow && dt0 > 0f)
                        p.cumPhraseInTargetSec += dt0;

                    if (i == ringSourcePanelIndex && ringTimeInTarget)
                    {
                        bool ready = QualityDataReady();
                        ringTimeInTarget.UpdateProgressSeconds(
                            (float)p.cumPhraseInTargetSec,
                            Mathf.Max(1e-6f, targetInTargetSeconds),
                            ready,
                            timePct01,
                            showFill: true
                        );
                    }

                    if (p.txtTimeInTarget)
                        p.txtTimeInTarget.text = ((float)p.cumPhraseInTargetSec).ToString("0.00", CultureInfo.InvariantCulture) + " s";
                }

            }

            // ---- global trend trackers ----
            if (currentMode == VoiceMode.Speech)
            {
                _prevRelPitch = m.rel_pitch_diff; _hasPrevRelPitch = true;
                _prevRelLoud = m.rel_loud_diff; _hasPrevRelLoud = true;
            }
            else
            {
                _hasPrevRelPitch = _hasPrevRelLoud = false;
            }

            // ====== Decide + fire alerts (once per frame) ======
            TryFireAlertsIfNeeded(alertCandidates);

            _lastT0 = m.t0;

            int nPanels = panels.Count;
            var goldArr = new float[nPanels];
            var outArr = new float[nPanels];
            var paArr = new float[nPanels];
            var pbArr = new float[nPanels];
            var goldDerivArr = new float[nPanels];
            var derivAvgArr = new float[nPanels];

            for (int i = 0; i < nPanels; i++)
            {
                var p = panels[i];
                goldArr[i] = p.lastPhraseLevel;
                outArr[i] = p.lastOutsideRatio;
                paArr[i] = p.lastOutPctAbove;
                pbArr[i] = p.lastOutPctBelow;
            }

            // Snapshot
            _lastSnapshot = new FrameSnapshot
            {
                timestamp = System.DateTime.Now.ToString("o", CultureInfo.InvariantCulture),
                t = m.t,
                t0 = m.t0,
                mode = m.mode,
                pitch_Hz = m.pitch_Hz,
                loudness_dB = m.loudness_dB,
                rel_pitch_diff = m.rel_pitch_diff,
                rel_loud_diff = m.rel_loud_diff,
                ok = m.ok,
                jitter_ok = m.jitter_ok,
                shimmer_ok = m.shimmer_ok,
                hnr_ok = m.hnr_ok,
                cpp_ok = m.cpp_ok,
                jitter = m.jitter,
                shimmer = m.shimmer,
                hnr_dB = m.hnr_dB,
                cpp = m.cpp,
                cpp_cpp = m.cpp_cpp,
                cpp_cpps = m.cpp_cpps,
                avg_rel_pitch = (float)avgRP,
                avg_rel_loud = (float)avgRL,
                avg_jitter_pct = haveJit ? (float)(avgJit * 100.0) : float.NaN,
                avg_shimmer_pct = haveShim ? (float)(avgShim * 100.0) : float.NaN,
                avg_hnr_dB = haveHNR ? (float)avgHNR : float.NaN,
                avg_cpp = haveCPP ? (float)avgCPP : float.NaN,
                avg_cpp_cpp = haveCPP_CPP ? (float)avgCPP_CPP : float.NaN,
                avg_cpp_cpps = haveCPP_CPPS ? (float)avgCPP_CPPS : float.NaN,
                inst_in_target_pitch_sec = instPitch,
                inst_in_target_loud_sec = instLoud,
                win_in_target_pitch_sec = (float)_sumHitPitchWin,
                win_in_target_loud_sec = (float)_sumHitLoudWin,
                cum_in_target_pitch_sec = (float)_cumInTargetPitchSec,
                cum_in_target_loud_sec = (float)_cumInTargetLoudSec,
                pitchTargetMin = pitchTargetMin,
                pitchTargetMax = pitchTargetMax,
                loudTargetMin = loudTargetMin,
                loudTargetMax = loudTargetMax,
                targetT0Seconds = targetT0Seconds,
                targetInTargetSeconds = targetInTargetSeconds,
                averageWindowSeconds = averageWindowSeconds,
                outsideThreshold01 = outsideThreshold01,
                panel_gold = goldArr,
                panel_outside_ratio = outArr,
                panel_pct_above = paArr,
                panel_pct_below = pbArr,

            };

            _lastSnapshot.stack_pitch_zone = _stackPitchZone;
            _lastSnapshot.stack_pitch_t0 = _stackPitchT0;
            _lastSnapshot.stack_loud_zone = _stackLoudZone;
            _lastSnapshot.stack_loud_t0 = _stackLoudT0;

            // ensure arrays exist & sized to panels.Count
            if (_lastSnapshot.panel_inband == null || _lastSnapshot.panel_inband.Length != panels.Count)
            {
                _lastSnapshot.panel_inband = new int[panels.Count];
                _lastSnapshot.panel_inband_t0 = new float[panels.Count];
            }
            for (int i = 0; i < panels.Count; i++)
            {
                _lastSnapshot.panel_inband[i] = _panelInBand[i];
                _lastSnapshot.panel_inband_t0[i] = _panelInBandT0[i];
            }

        }
        
        _logger?.OnSnapshot(_lastSnapshot);

    }

    

    // ====== Alert resolution ======
   private void TryFireAlertsIfNeeded(List<(int panelIndex, float outsideRatio, float pctAbove, float pctBelow)> candidates)
    {
        // ---- Mode toggles / paused state (for outside alerts) ----
        bool outsideAlertsEnabled =
            (currentMode == VoiceMode.Speech)    ? (enableAlertsVoiced && !_alertsPaused)
        : /* Sustained */                        enableAlertsSustained;

        // Shared t0-based gating
        float t0Now   = Mathf.Max(0f, _lastT0);
        float horizon = GetAlertHorizonSec(); // window length in seconds

        // Need both: user-specified activation delay AND a full window of data
        bool armed = t0Now >= Mathf.Max(alertActivationDelaySec, horizon);

        // Cooldown is at least the horizon
        bool cooledDown = (_lastAlertT0 < 0f) || ((t0Now - _lastAlertT0) >= Mathf.Max(alertCooldownSec, horizon));

        // ===================== 1) OUTSIDE ALERTS (highest priority) =====================
        bool hasOutside = (candidates != null && candidates.Count > 0);

        // === POLICY PATH START: insert this block exactly here ===
        // If a policy asset is set, let it decide. If it fires, we handle visuals/audio and RETURN.
        if (_alertPolicy != null)
        {
            // Build per-panel stats from your existing 'panels' list
            var stats = new List<PanelStats>(panels.Count);
            for (int i = 0; i < panels.Count; i++)
            {
                var p = panels[i];
                bool isPitch = (p.metric == GraphMetric.RelPitch || p.metric == GraphMetric.RelPitchUp || p.metric == GraphMetric.RelPitchDown);
                stats.Add(new PanelStats(
                    index: i,
                    out01: p.lastOutsideRatio,
                    above01: p.lastOutPctAbove,
                    below01: p.lastOutPctBelow,
                    priority: p.alertPriority,
                    praiseEnabled: p.praiseEnabled,
                    inside01: p.lastInsideRatio,
                    alertEnabled: p.alertEnabled,
                    isPitch: isPitch
                ));
            }

            // pick a per-panel on-target threshold; use the ring panel if available, else panel 0, else 0.70
            float onTargetThreshold01 =
                (panels != null && panels.Count > 0)
                    ? Mathf.Clamp01(panels[Mathf.Clamp(ringSourcePanelIndex, 0, panels.Count - 1)].onTargetThreshold01)
                    : 0.70f;

            var decision = _alertPolicy.Decide(
                panels: stats,
                speechMode: (currentMode == VoiceMode.Speech),
                ringSourcePanel: ringSourcePanelIndex,
                outsideThreshold01: outsideThreshold01,
                onTargetThreshold01: onTargetThreshold01,
                horizonSec: horizon,
                t0Now: t0Now,
                lastAlertT0: _lastAlertT0,
                alertCooldownSec: alertCooldownSec,
                activationDelaySec: alertActivationDelaySec,
                alertsPaused: _alertsPaused
            );

            if (decision.Kind != AlertKind.None && armed && cooledDown)
            {
                bool isPitch = stats[decision.PanelIndex].IsPitch;

                // Hide all scenes first; presenter applies visuals/sounds
                foreach (var s in FeedbackScenes) { s.SetActive(false); }

                if (_feedback != null)
                {
                    switch (decision.Kind)
                    {
                        case AlertKind.TooHigh: _feedback.ShowTooHigh(isPitch, currentMode == VoiceMode.Speech); break;
                        case AlertKind.TooLow:  _feedback.ShowTooLow (isPitch, currentMode == VoiceMode.Speech); break;
                        case AlertKind.Praise:  _feedback.ShowPraise (currentMode == VoiceMode.Speech); break;
                    }
                }
                else
                {
                    // (Optional) If no presenter assigned, you could leave the legacy visuals here,
                    // but recommended is to rely on DefaultFeedbackPresenter.
                }

                _lastAlertWallTime = Time.time;
                _lastAlertT0 = t0Now;

                if (currentMode == VoiceMode.Speech && (decision.Kind == AlertKind.TooHigh || decision.Kind == AlertKind.TooLow))
                {
                    EnterPause(); // resume via resumeKey or UI
                    _feedback?.OnEnterPause();
                }

                _logger?.OnAlert(decision);
                return; // IMPORTANT: stop here so legacy selection doesn't run
            }
            // If policy returned None, we fall through to your existing logic below.
        }
        // === POLICY PATH END ===

        if (outsideAlertsEnabled && armed && cooledDown && hasOutside)
        {
            // --- Choose a winner among outside candidates (existing logic preserved) ---
            int winnerIndex = -1;
            float winnerOutside = -1f;
            float wPctAbove = 0f, wPctBelow = 0f;

            if (currentMode == VoiceMode.Speech)
            {
                int bestPriority = int.MaxValue;
                for (int i = 0; i < candidates.Count; i++)
                {
                    var c = candidates[i];
                    var p = panels[c.panelIndex];
                    if (!p.alertEnabled) continue;

                    int pri = p.alertPriority;
                    bool isBetter = false;

                    if (pri < bestPriority)
                    {
                        isBetter = true;
                    }
                    else if (pri == bestPriority)
                    {
                        if (c.panelIndex == ringSourcePanelIndex && winnerIndex != ringSourcePanelIndex)
                            isBetter = true;
                        else if (winnerIndex != ringSourcePanelIndex && (winnerIndex < 0 || c.panelIndex < winnerIndex))
                            isBetter = true;
                    }

                    if (isBetter)
                    {
                        bestPriority   = pri;
                        winnerIndex    = c.panelIndex;
                        winnerOutside  = c.outsideRatio;
                        wPctAbove      = c.pctAbove;
                        wPctBelow      = c.pctBelow;
                    }
                }
            }
            else // Sustained: pick the highest outside ratio; tie -> lowest index
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    var c = candidates[i];
                    var p = panels[c.panelIndex];
                    if (!p.alertEnabled) continue;

                    if (c.outsideRatio > winnerOutside ||
                        (Mathf.Approximately(c.outsideRatio, winnerOutside) && (winnerIndex < 0 || c.panelIndex < winnerIndex)))
                    {
                        winnerIndex    = c.panelIndex;
                        winnerOutside  = c.outsideRatio;
                        wPctAbove      = c.pctAbove;
                        wPctBelow      = c.pctBelow;
                    }
                }
            }

            if (winnerIndex >= 0)
            {
                var wp = panels[winnerIndex];
                bool chooseAbove = wPctAbove >= wPctBelow;
                string msg = chooseAbove ? wp.msgAbove : wp.msgBelow;

                float pctOutside = Mathf.Clamp01(winnerOutside) * 100f;
                float pctA = Mathf.Clamp01(wPctAbove) * 100f;
                float pctB = Mathf.Clamp01(wPctBelow) * 100f;

                foreach (var s in FeedbackScenes)
                {
                    s.SetActive(false);
                }

                var p = panels[winnerIndex];
                if (currentMode == VoiceMode.Sustained)
                {
                    if (chooseAbove)
                    {
                        if (p.metric == GraphMetric.RelPitch || p.metric == GraphMetric.RelPitchUp || p.metric == GraphMetric.RelPitchDown)
                        {
                            FeedbackScenes[4].SetActive(true);
                        }
                        else
                        {
                            FeedbackScenes[5].SetActive(true);
                        }

                        _audioSource.clip = alertClips[1];
                        _audioSource.Play();
                    }
                    else
                    {
                        if (p.metric == GraphMetric.RelPitch || p.metric == GraphMetric.RelPitchUp || p.metric == GraphMetric.RelPitchDown)
                        {
                            FeedbackScenes[2].SetActive(true);
                        }
                        else
                        {
                            FeedbackScenes[3].SetActive(true);
                        }
                        _audioSource.clip = alertClips[0];
                        _audioSource.Play();
                    }
                }

                if (currentMode == VoiceMode.Speech)
                {
                    if (chooseAbove)
                    {
                    
                        if (p.metric == GraphMetric.RelPitch || p.metric == GraphMetric.RelPitchUp || p.metric == GraphMetric.RelPitchDown)
                        {
                            FeedbackScenes[2].SetActive(true);
                            currentSceneIndex = 2;
                        }
                        else
                        {
                            FeedbackScenes[3].SetActive(true);
                            currentSceneIndex = 3;
                        }
                        _audioSource.clip = alertClips[1];
                        _audioSource.Play();
                    }
                    else
                    {
                        
                        if (p.metric == GraphMetric.RelPitch || p.metric == GraphMetric.RelPitchUp || p.metric == GraphMetric.RelPitchDown)
                        {
                            FeedbackScenes[0].SetActive(true);
                            currentSceneIndex = 0;
                        }
                        else
                        {
                            FeedbackScenes[1].SetActive(true);
                            currentSceneIndex = 1;
                        }
                        _audioSource.clip = alertClips[0];
                        _audioSource.Play();
                    }
                }

                UnityEngine.Debug.Log($"[Alert] {wp.panelName} — outside {pctOutside:0.#}% (Above {pctA:0.#}%, Below {pctB:0.#}%). {msg}");

                _lastAlertWallTime = Time.time;
                _lastAlertT0 = t0Now;

                if (currentMode == VoiceMode.Speech)
                {
                    EnterPause(); // resume via resumeKey
                }

                return; // outside alerts take precedence over praise
            }
        }

        // ===================== 2) IN-TARGET PRAISE (lowest priority) =====================
        if (!enableOnTargetMessages) return;            // global toggle
        if (!armed || !cooledDown) return;             // same gating as alerts

        // Collect in-target candidates (ratio >= threshold)
        int praiseIndex = -1;
        float bestInside = -1f;

        if (currentMode == VoiceMode.Speech)
        {
            // Use the same priority scheme as outside alerts: lowest alertPriority wins; tie -> ring panel; then lowest index
            int bestPriority = int.MaxValue;

            for (int i = 0; i < panels.Count; i++)
            {
                var p = panels[i];
                if (!p.praiseEnabled) continue;

                float r = p.lastInsideRatio;
                if (float.IsNaN(r) || r < p.onTargetThreshold01) continue;

                int pri = p.alertPriority; // reuse priority for deterministic ordering
                bool isBetter = false;

                if (pri < bestPriority) isBetter = true;
                else if (pri == bestPriority)
                {
                    if (i == ringSourcePanelIndex && praiseIndex != ringSourcePanelIndex) isBetter = true;
                    else if (praiseIndex != ringSourcePanelIndex && (praiseIndex < 0 || i < praiseIndex)) isBetter = true;
                }

                if (isBetter)
                {
                    bestPriority = pri;
                    praiseIndex  = i;
                    bestInside   = r;
                }
            }
        }
        else // Sustained: pick highest inside ratio; tie -> lowest index
        {
            for (int i = 0; i < panels.Count; i++)
            {
                var p = panels[i];
                if (!p.praiseEnabled) continue;

                float r = p.lastInsideRatio;
                if (float.IsNaN(r) || r < p.onTargetThreshold01) continue;

                if (r > bestInside || (Mathf.Approximately(r, bestInside) && (praiseIndex < 0 || i < praiseIndex)))
                {
                    praiseIndex = i;
                    bestInside  = r;
                }
            }
        }

        if (praiseIndex >= 0)
        {
            var pp = panels[praiseIndex];
            float pctInside = Mathf.Clamp01(bestInside) * 100f;

            foreach (var s in FeedbackScenes)
            {
                s.SetActive(false);
            }

            if (currentMode == VoiceMode.Sustained)
            {
            FeedbackScenes[1].SetActive(true); 
            }

            UnityEngine.Debug.Log($"[OnTarget] {pp.panelName} — inside {pctInside:0.#}% of the window. {pp.msgOnTarget}");

            _lastAlertWallTime = Time.time;
            _lastAlertT0 = t0Now; // share cooldown with outside alerts
            // Note: No pause on praise.
        }
    }



    private void EnterPause()
    {
        if (_alertsPaused) return;
        _alertsPaused = true;
        _feedback?.OnEnterPause();
    }

    private void ResumeFromPause()
    {
        if (!_alertsPaused) return;
        _alertsPaused = false;
        _lastAlertWallTime = Time.time;      // you can keep this if you like for diagnostics
        _lastAlertT0 = Mathf.Max(0f, _lastT0); // <-- start t0 cooldown from now
        ClearAlertWindowsAllPanels();        // avoid instant retrigger
        UnityEngine.Debug.Log("[Alert] Resumed.");
        _feedback?.OnResumePause();
    }


    private void ClearAlertWindowsAllPanels()
    {
        for (int i = 0; i < panels.Count; i++)
        {
            panels[i].ClearAlertsWindow();
        }
    }

    // -------------- Recording --------------
    void StartRecording()
    {

        if (Microphone.devices == null || Microphone.devices.Length == 0)
        {
            UnityEngine.Debug.LogError("[VoiceAnalyzer] No microphone devices found.");
            return;
        }

        // make sure no stale mic/process is hanging around
        try { Microphone.End(microphoneDevice); } catch { }
        DisposeClip(ref recording);

        isRecording = true;
        _alertsPaused = false;
        _recStartWallTime = Time.time;
        _lastAlertWallTime = -999f;

        _lastT0 = -1f;
        _avgWin.Clear();
        _sumRP = _sumRL = 0.0;
        _sumJit = _sumShim = _sumHNR = _sumCPP = 0.0;
        _cntJit = _cntShim = _cntHNR = _cntCPP = 0;
        _sumCPP_CPP = _sumCPP_CPPS = 0.0;
        _cntCPP_CPP = _cntCPP_CPPS = 0;

        _voicedFramesInWin = 0;
        _cntRelVoiced = 0;
        _writesSinceFlush = 0;

        _hasPrevRelPitch = _hasPrevRelLoud = false;
        _prevRelPitch = _prevRelLoud = 0f;

        _lastAlertT0 = -999f;    // no alert yet this run

        _goldPitch = new InstantGoldState { lastFilteredVal = float.NaN };
        _goldLoud  = new InstantGoldState { lastFilteredVal = float.NaN };
        _goldPitchNow = float.NaN;
        _goldLoudNow  = float.NaN;

        
        // RESET all panels
        for (int i = 0; i < panels.Count; i++)
        {
            var p = panels[i];

            p.graphWin.Clear();
            p.sumGraphVals = 0.0; p.sumGraphInTargetSec = 0.0; p.cntGraph = 0;

            p.midPts.Clear();
            p.sumWValMid = 0.0; p.sumWMid = 0.0;

            p.hasLastExtremum = false;
            p.lastExtremumIsPeak = false;
            p.lastExtremumVal = 0f; p.lastExtremumT0 = -999f;

            p.lastGraphFilteredVal = float.NaN; p.lastGraphSlope = 0f; p.lastGraphFilteredT0 = 0f;

            p.cumPhraseInTargetSec = 0.0;


            p.ClearAlertsWindow();  // clear outside-band accumulators

            if (p.txtTimeInTarget) p.txtTimeInTarget.text = "0.00 s";
            p.labelsPrimed = false;
            if (p.axisLabels && p.graph) p.axisLabels.RefreshFromGraphWindow();

            p.lastPhraseLevel = float.NaN;
            p.lastOutsideRatio = float.NaN;
            p.lastOutPctAbove = float.NaN;
            p.lastOutPctBelow = float.NaN;

            p.inWin.Clear();
            p.sumInTargetAlert = 0.0;
            p.lastInsideRatio = float.NaN;

        }

        ClearInboundQueue();

        _cumInTargetPitchSec = 0.0;
        _cumInTargetLoudSec  = 0.0;

        if (ringTimeInTarget) ringTimeInTarget.ResetGray();

        _hitWin.Clear();
        _sumHitPitchWin = 0.0;
        _sumHitLoudWin  = 0.0;

        recording = Microphone.Start(microphoneDevice, false, recordLengthSeconds, sampleRate);
        UnityEngine.Debug.Log("[VoiceAnalyzer] Recording started...");

        // Build engine config for this run
        var config = new VoiceAnalysisConfig
        {
            calibrationJsonPath = calibrationJsonPath,
            cppMode = cppMode,
            frameDurationSeconds = FrameDuration,
            metricStride = 5,    // matches RTV_METRIC_STRIDE default
            vadStride = 6,       // matches RTV_VAD_STRIDE default
            cppsStride = 15      // matches RTV_CPPS_STRIDE default
        };

        StartEngine(config);

        if (!IsRunning)
        {
            UnityEngine.Debug.LogError("[VoiceAnalyzer] Analysis engine failed to start; aborting recording setup.");
            try { Microphone.End(microphoneDevice); } catch { }
            DisposeClip(ref recording);
            isRecording = false;
            return;
        }

        _logger?.OnRecordingStarted();

        // Start sending frames to the engine
        streamRoutine = StartCoroutine(StreamToPythonCoroutine());

    }

    void StopRecordingAndAnalyze()
    {
        int position = Microphone.GetPosition(microphoneDevice);
        Microphone.End(microphoneDevice);
        isRecording = false;

        if (streamRoutine != null) { StopCoroutine(streamRoutine); streamRoutine = null; }
        StopEngine();    // <- stop background reader + Python analysis engine

        ClearInboundQueue();
        _avgWin.Clear();
        _sumRP = _sumRL = 0.0;
        _sumJit = _sumShim = _sumHNR = _sumCPP = 0.0;
        _cntJit = _cntShim = _cntHNR = _cntCPP = 0;
        _sumCPP_CPP = _sumCPP_CPPS = 0.0;
        _cntCPP_CPP = _cntCPP_CPPS = 0;

        _voicedFramesInWin = 0;
        _lastT0 = -1f;

        _hitWin.Clear();
        _sumHitPitchWin = 0.0;
        _sumHitLoudWin = 0.0;

        _cumInTargetPitchSec = 0.0;
        _cumInTargetLoudSec = 0.0;
        _cntRelVoiced = 0;

        _hasPrevRelPitch = _hasPrevRelLoud = false;
        _prevRelPitch = _prevRelLoud = 0f;

        _lastAlertT0 = -999f;


        _goldPitch = new InstantGoldState { lastFilteredVal = float.NaN };
        _goldLoud = new InstantGoldState { lastFilteredVal = float.NaN };
        _goldPitchNow = float.NaN;
        _goldLoudNow = float.NaN;


        // Clear all panels
        for (int i = 0; i < panels.Count; i++)
        {
            var p = panels[i];

            p.graphWin.Clear();
            p.sumGraphVals = 0.0; p.sumGraphInTargetSec = 0.0; p.cntGraph = 0;

            p.midPts.Clear();
            p.sumWValMid = 0.0; p.sumWMid = 0.0;

            p.hasLastExtremum = false;
            p.lastExtremumIsPeak = false;
            p.lastExtremumVal = 0f; p.lastExtremumT0 = -999f;


            p.lastGraphFilteredVal = float.NaN; p.lastGraphSlope = 0f; p.lastGraphFilteredT0 = 0f;

            p.cumPhraseInTargetSec = 0.0;
            p.ClearAlertsWindow();

            if (p.txtTimeInTarget) p.txtTimeInTarget.text = "0.00 s";
            p.inWin.Clear();
            p.sumInTargetAlert = 0.0;
            p.lastInsideRatio = float.NaN;

        }

        if (recording == null)
        {
            UnityEngine.Debug.LogError("[VoiceAnalyzer] Recording is null.");
            return;
        }

        if (position <= 0)
        {
            UnityEngine.Debug.LogWarning("[VoiceAnalyzer] No audio captured (position <= 0).");
            return;
        }

        // Save trimmed WAV
        int channels = recording.channels;
        float[] fullData = new float[recording.samples * channels];
        recording.GetData(fullData, 0);

        int samplesRecorded = Mathf.Min(position * channels, fullData.Length);
        float[] trimmed = new float[samplesRecorded];
        Array.Copy(fullData, trimmed, samplesRecorded);

        AudioClip trimmedClip = AudioClip.Create("trimmed_recording", position, channels, recording.frequency, false);
        trimmedClip.SetData(trimmed, 0);

        SaveWav(tempWavPath, trimmedClip);
        DisposeClip(ref trimmedClip);
        UnityEngine.Debug.Log($"[VoiceAnalyzer] Saved WAV to {tempWavPath}");

        _logger?.OnRecordingStopped();
        
        // fully release runtime audio objects so next run starts clean
        _audioSource?.Stop();
        if (_audioSource != null) _audioSource.clip = null;

        DisposeClip(ref recording);        // microphone clip

    }

    void SaveWav(string path, AudioClip clip)
    {
        string ignored;
        byte[] wavData = WavUtility.FromAudioClip(clip, out ignored, false);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, wavData);

    }

    // -------------- Streaming Python --------------
    void StartPythonStream()
    {
        try
        {
            if (string.IsNullOrEmpty(pythonPath) || !File.Exists(pythonPath))
            {
                UnityEngine.Debug.LogError($"[py-stream] Invalid pythonPath: {pythonPath}");
                return;
            }
            if (string.IsNullOrEmpty(pythonStreamScriptPath) || !File.Exists(pythonStreamScriptPath))
            {
                UnityEngine.Debug.LogError($"[py-stream] Stream script not found: {pythonStreamScriptPath}");
                return;
            }
            if (!File.Exists(calibrationJsonPath))
            {
                UnityEngine.Debug.LogError($"[py-stream] Calibration file not found: {calibrationJsonPath}");
                return;
            }

            var psi = new ProcessStartInfo
            {
                FileName = pythonPath,
                Arguments = $"-u \"{pythonStreamScriptPath}\" \"{calibrationJsonPath}\" {(cppMode == CppMode.CPPS ? "cpps" : "cpp")}",
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding  = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(pythonStreamScriptPath)
            };

            psi.EnvironmentVariables["RTV_METRIC_STRIDE"]  = "5";
            psi.EnvironmentVariables["RTV_CPPS_STRIDE"]    = "15";
            psi.EnvironmentVariables["RTV_VAD_STRIDE"]     = "6";

            streamProc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            streamProc.Start();

            Task.Run(() =>
            {
                try
                {
                    string err;
                    while (streamProc != null && !streamProc.HasExited &&
                           (err = streamProc.StandardError.ReadLine()) != null)
                    {
                        UnityEngine.Debug.LogError($"[py-stream][stderr] {err}");
                    }
                }
                catch (Exception ex)
                {
                    UnityEngine.Debug.LogError($"[py-stream][stderr-read] {ex.Message}");
                }
            });

            streamStdin  = new BinaryWriter(streamProc.StandardInput.BaseStream);
            streamStdout = streamProc.StandardOutput;

            var sw = new System.Diagnostics.Stopwatch();
            sw.Start();
            string first = null;

            while (sw.Elapsed < TimeSpan.FromSeconds(20))
            {
                if (streamProc.HasExited)
                {
                    UnityEngine.Debug.LogError($"[py-stream] Streamer exited early with code {streamProc.ExitCode}.");
                    break;
                }

                if (streamStdout.Peek() >= 0)
                {
                    first = streamStdout.ReadLine();
                    if (!string.IsNullOrEmpty(first)) break;
                }

                System.Threading.Thread.Sleep(50);
            }

            if (string.IsNullOrEmpty(first))
            {
                UnityEngine.Debug.LogError("[py-stream] No 'ready' (or any stdout) from streamer within timeout.");
            }
            else
            {
                bool looksReady = false;
                try
                {
                    if (first.TrimStart().StartsWith("{"))
                    {
                        var stub = JsonUtility.FromJson<StatusStub>(first);
                        if (stub != null && !string.IsNullOrEmpty(stub.status) &&
                            stub.status.ToLowerInvariant().Contains("ready"))
                            looksReady = true;
                    }
                    else if (first.ToLowerInvariant().Contains("ready"))
                    {
                        looksReady = true;
                    }
                }
                catch { }

                UnityEngine.Debug.Log($"[py-stream] First line: {first}");
                if (!looksReady)
                    UnityEngine.Debug.LogWarning("[py-stream] First line did not contain 'ready' — continuing anyway.");
            }
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.LogError($"[VoiceAnalyzer] Failed to start streaming python: {ex.Message}");
        }
    }

    void StopPythonStream()
    {
        // closing stdin first signals the child we’re done
        try { streamStdin?.Flush(); } catch { }
        try { streamStdin?.Close(); } catch { }
        streamStdin = null;
        _writesSinceFlush = 0;

        try
        {
            if (streamProc != null && !streamProc.HasExited)
            {
                // give it a brief moment to exit cleanly
                streamProc.WaitForExit(500);
                if (!streamProc.HasExited)
                {
                    try { streamProc.Kill(); } catch { }
                }
            }
        }
        catch { }

        // drop stdout reference so the reader loop condition can fall through
        streamStdout = null;

        try { streamProc?.Dispose(); } catch { }
        streamProc = null;
    }


    // Background reader that blocks off the main thread
    void StartBackgroundReader()
    {
        if (streamStdout == null) return;
        _readerCts = new CancellationTokenSource();
        var token = _readerCts.Token;

        _readerTask = Task.Run(() =>
        {
            try
            {
                while (!token.IsCancellationRequested && streamStdout != null)
                {
                    string line = streamStdout.ReadLine(); // blocking
                    if (line == null) break;
                    if (!line.StartsWith("{")) continue;   // skip non-JSON (e.g., status)

                    try
                    {
                        var msg = JsonUtility.FromJson<FrameMsg>(line);
                        if (msg != null) _inbound.Enqueue(msg);
                    }
                    catch
                    {
                        // ignore malformed lines
                    }
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError($"[py-stream][reader] {ex.Message}");
            }
        }, token);
    }

    void StopBackgroundReader()
    {
        try { _readerCts?.Cancel(); } catch { }
        try { _readerTask?.Wait(1000); } catch { }  // give the task up to 1s to finish
        _readerCts = null;
        _readerTask = null;
    }


    // Send audio frames every ~30ms with buffer reuse and batched flushing
    IEnumerator StreamToPythonCoroutine()
    {
        if (recording == null || streamStdin == null) yield break;

        int channels = recording.channels;
        int lastSampleRead = 0;

        float[] frameBuf = new float[_frameSamples * channels];
        float[] monoBuf = new float[_frameSamples];

        while (isRecording && streamStdin != null)
        {
            if (!isRecording || streamStdin == null || streamProc == null || streamProc.HasExited)
            {
                yield break;
            }

            int micPos = Microphone.GetPosition(microphoneDevice);
            if (micPos < 0 || !Microphone.IsRecording(microphoneDevice))
            {
                yield return null;
                continue;
            }

            int available = micPos - lastSampleRead;
            if (available < _frameSamples)
            {
                yield return new WaitForSeconds(FrameDuration * 0.5f);
                continue;
            }

            while (available >= _frameSamples)
            {
                recording.GetData(frameBuf, lastSampleRead);

                if (channels == 1)
                {
                    Array.Copy(frameBuf, monoBuf, _frameSamples);
                }
                else
                {
                    int idx = 0;
                    for (int i = 0; i < _frameSamples; i++)
                    {
                        double s = 0.0;
                        for (int c = 0; c < channels; c++) s += frameBuf[idx++];
                        monoBuf[i] = (float)(s / channels);
                    }
                }

                    // ====== Soft pause — discard frames while paused ======
                    if (_alertsPaused)
                    {
                        lastSampleRead += _frameSamples;
                        available -= _frameSamples;
                        continue; // do not send to engine, do not raise capture event
                    }

                    // --- 1) Raise capture event (IVoiceCapture) ---
                    if (OnFrameCaptured != null)
                    {
                        var capCopy = new float[_frameSamples];
                        Array.Copy(monoBuf, capCopy, _frameSamples);

                        float frameTimeSeconds = lastSampleRead / (float)sampleRate;
                        var capMode = currentMode == VoiceMode.Speech
                            ? VoiceCaptureMode.Speech
                            : VoiceCaptureMode.Sustained;

                        OnFrameCaptured.Invoke(
                            new VoiceFrame(
                                capCopy,
                                sampleRate,
                                FrameDuration,
                                frameTimeSeconds,
                                capMode
                            )
                        );
                    }

                    // --- 2) Submit frame to analysis engine (IVoiceAnalysisEngine) ---
                    var engMode = currentMode == VoiceMode.Speech
                        ? VoiceCaptureMode.Speech
                        : VoiceCaptureMode.Sustained;

                    // Use monoBuf directly; SubmitFrame copies into _monoBytes internally
                    SubmitFrame(monoBuf, sampleRate, engMode);

                    lastSampleRead += _frameSamples;
                    available -= _frameSamples;


                lastSampleRead += _frameSamples;
                available -= _frameSamples;
            }

            yield return new WaitForSeconds(FrameDuration * 0.25f);
        }

        try { streamStdin?.Flush(); } catch { }
        _writesSinceFlush = 0;
    }

    void OnApplicationQuit()
    {
        if (isRecording)
        {
            Microphone.End(microphoneDevice);
            isRecording = false;
        }
        StopEngine();
    }

    // ----- helpers -----

    private static bool IsPitchSelection(GraphMetric sel)
    {
        return sel == GraphMetric.RelPitch || sel == GraphMetric.RelPitchUp || sel == GraphMetric.RelPitchDown;
    }
    private static bool IsLoudSelection(GraphMetric sel)
    {
        return sel == GraphMetric.RelLoud || sel == GraphMetric.RelLoudUp || sel == GraphMetric.RelLoudDown;
    }

    private bool TrendAllowsUse(float current, float prev, GraphMetric sel)
    {
        switch (sel)
        {
            case GraphMetric.RelPitchUp:
            case GraphMetric.RelLoudUp:
                return current > prev;
            case GraphMetric.RelPitchDown:
            case GraphMetric.RelLoudDown:
                return current < prev;
            default:
                return true;
        }
    }

    // Load calibration averages from JSON
    private void LoadCalibrationAverages()
    {
        try
        {
            if (!File.Exists(calibrationJsonPath)) return;
            var json = File.ReadAllText(calibrationJsonPath, Encoding.UTF8);
            var c = JsonUtility.FromJson<CalibJson>(json);
            if (c != null)
            {
                voicedBaselineF0Hz = c.sentenceAvgPitch;
                sustainedBaselineF0Hz = c.sustainedAvgPitch;
            }
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.LogWarning($"[Calib] Load failed: {ex.Message}");
        }
    }

    private static float SemitoneToHzDiff(float semitoneOffset, float fRefHz)
    {
        if (fRefHz <= 0f) return 0f;
        double ratio = Math.Pow(2.0, semitoneOffset / 12.0);
        return (float)(fRefHz * ratio - fRefHz);
    }

    private void RecomputePitchTargetsFromDTO()
    {
        float fRef = (currentMode == VoiceMode.Sustained) ? sustainedBaselineF0Hz : voicedBaselineF0Hz;

        if (dto.pitchUnit == PitchUnit.Semitone)
        {
            pitchTargetMin = SemitoneToHzDiff((float)dto.pitchMinValue, fRef);
            pitchTargetMax = SemitoneToHzDiff((float)dto.pitchMaxValue, fRef);
        }
        else
        {
            pitchTargetMin = (float)dto.pitchMinValue;
            pitchTargetMax = (float)dto.pitchMaxValue;
        }

        NormalizeRange(ref pitchTargetMin, ref pitchTargetMax);
    }

    private void UpdateTargetBandForPanel(int i)
    {
        if (i < 0 || i >= panels.Count) return;
        var p = panels[i];
        if (p.graph == null) return;

        if (IsPitchSelection(p.metric))
            p.graph.SetTargetBand(pitchTargetMin, pitchTargetMax, new Color(0.2f, 1f, 0.6f, 0.15f), enabled: true);
        else
            p.graph.SetTargetBand(loudTargetMin,  loudTargetMax,  new Color(0.2f, 1f, 0.6f, 0.15f), enabled: true);

        if (p.axisLabels) p.axisLabels.RefreshFromGraphWindow();
    }

    private void UpdateTargetBandsAll()
    {
        for (int i = 0; i < panels.Count; i++) UpdateTargetBandForPanel(i);
    }

    public void OnGraphMetricDropdownChanged(int panelIndex, int index)
    {
        if (panelIndex < 0 || panelIndex >= panels.Count) return;
        var p = panels[panelIndex];

        GraphMetric newSel = p.metric;
        switch (index)
        {
            case 0: newSel = GraphMetric.RelPitch;     break;
            case 1: newSel = GraphMetric.RelLoud;      break;
            case 2: newSel = GraphMetric.RelPitchUp;   break;
            case 3: newSel = GraphMetric.RelPitchDown; break;
            case 4: newSel = GraphMetric.RelLoudUp;    break;
            case 5: newSel = GraphMetric.RelLoudDown;  break;
            default: newSel = GraphMetric.RelPitch;    break;
        }

        if (p.metric != newSel)
        {
            p.metric = newSel;
            UpdateTargetBandForPanel(panelIndex);

            // Reset per-panel windows
            p.graphWin.Clear();
            p.sumGraphVals = 0.0; p.sumGraphInTargetSec = 0.0; p.cntGraph = 0;

            p.midPts.Clear();
            p.sumWValMid = 0.0; p.sumWMid = 0.0;

            p.hasLastExtremum = false;
            p.lastExtremumIsPeak = false;
            p.lastExtremumVal = 0f; p.lastExtremumT0 = -999f;

            p.lastGraphFilteredVal = float.NaN; p.lastGraphSlope = 0f; p.lastGraphFilteredT0 = 0f;

            p.cumPhraseInTargetSec = 0.0;

            p.ClearAlertsWindow(); // NEW

            if (p.txtTimeInTarget) p.txtTimeInTarget.text = "0.00 s";

            // Reset global trend trackers
            _hasPrevRelPitch = _hasPrevRelLoud = false;
            _prevRelPitch = _prevRelLoud = 0f;
        }
    }

    private int _voicedFramesInWin = 0;

    private void PushAvgSample(
        float t0, float rp, float rl,
        float jit, float shim, float hnr,
        float cpp_selected, float cpp_cpp, float cpp_cpps,
        bool jitOk, bool shimOk, bool hnrOk, bool cppOk,
        bool voiced
    )
    {
        _avgWin.Enqueue(new Samp {
            t0 = t0, rp = rp, rl = rl,
            jit = jit, shim = shim, hnr = hnr,
            cpp = cpp_selected, cpp_cpp = cpp_cpp, cpp_cpps = cpp_cpps,
            jitOk = jitOk, shimOk = shimOk, hnrOk = hnrOk, cppOk = cppOk,
            voiced = voiced
        });

        if (relAveragingMode == RelAveragingMode.AllFrames)
        {
            _sumRP += rp; _sumRL += rl;
        }
        else
        {
            if (voiced)
            {
                _sumRP += rp; _sumRL += rl;
                _cntRelVoiced++;
            }
        }

        if (jitOk)  { _sumJit  += jit;  _cntJit++; }
        if (shimOk) { _sumShim += shim; _cntShim++; }
        if (hnrOk)  { _sumHNR  += hnr;  _cntHNR++; }
        if (cppOk)  {
            _sumCPP      += cpp_selected; _cntCPP++;
            _sumCPP_CPP  += cpp_cpp;      _cntCPP_CPP++;
            _sumCPP_CPPS += cpp_cpps;     _cntCPP_CPPS++;
        }

        if (jitOk || shimOk || hnrOk || cppOk) _voicedFramesInWin++;

        if (averageMode == AverageMode.BySeconds)
        {
            float horizon = Mathf.Max(0.03f, averageWindowSeconds);
            float cutoff = t0 - horizon;
            while (_avgWin.Count > 0 && _avgWin.Peek().t0 < cutoff)
            {
                var old = _avgWin.Dequeue();

                if (relAveragingMode == RelAveragingMode.AllFrames)
                {
                    _sumRP -= old.rp; _sumRL -= old.rl;
                }
                else
                {
                    if (old.voiced)
                    {
                        _sumRP -= old.rp; _sumRL -= old.rl;
                        _cntRelVoiced = Mathf.Max(0, _cntRelVoiced - 1);
                    }
                }

                if (old.jitOk)  { _sumJit  -= old.jit;  _cntJit--; }
                if (old.shimOk) { _sumShim -= old.shim; _cntShim--; }
                if (old.hnrOk)  { _sumHNR  -= old.hnr;  _cntHNR--; }
                if (old.cppOk) {
                    _sumCPP      -= old.cpp;       _cntCPP--;
                    _sumCPP_CPP  -= old.cpp_cpp;   _cntCPP_CPP--;
                    _sumCPP_CPPS -= old.cpp_cpps;  _cntCPP_CPPS--;
                }

                if (old.jitOk || old.shimOk || old.hnrOk || old.cppOk)
                    _voicedFramesInWin--;
            }
        }
        else
        {
            int maxN = Mathf.Max(1, averageWindowCount);
            while (_avgWin.Count > maxN)
            {
                var old = _avgWin.Dequeue();

                if (relAveragingMode == RelAveragingMode.AllFrames)
                {
                    _sumRP -= old.rp; _sumRL -= old.rl;
                }
                else
                {
                    if (old.voiced)
                    {
                        _sumRP -= old.rp; _sumRL -= old.rl;
                        _cntRelVoiced = Mathf.Max(0, _cntRelVoiced - 1);
                    }
                }

                if (old.jitOk)  { _sumJit  -= old.jit;  _cntJit--; }
                if (old.shimOk) { _sumShim -= old.shim; _cntShim--; }
                if (old.hnrOk)  { _sumHNR  -= old.hnr;  _cntHNR--; }
                if (old.cppOk) {
                    _sumCPP      -= old.cpp;       _cntCPP--;
                    _sumCPP_CPP  -= old.cpp_cpp;   _cntCPP_CPP--;
                    _sumCPP_CPPS -= old.cpp_cpps;  _cntCPP_CPPS--;
                }

                if (old.jitOk || old.shimOk || old.hnrOk || old.cppOk)
                    _voicedFramesInWin--;
            }
        }
    }

    private string FormatSigned(float v)
    {
        _fmt.Length = 0;
        _fmt.Append(v >= 0f ? '+' : '-');
        _fmt.Append(Mathf.Abs(v).ToString("0.##", CultureInfo.InvariantCulture));
        return _fmt.ToString();
    }

    private void ClearInboundQueue()
    {
        FrameMsg tmp;
        while (_inbound.TryDequeue(out tmp)) { }
    }

    private bool QualityDataReady()
    {
        if (_avgWin.Count == 0) return false;

        float needSec = (averageMode == AverageMode.BySeconds)
            ? Mathf.Clamp(averageWindowSeconds, 0.3f, 1.0f)
            : Mathf.Clamp(averageWindowCount * FrameDuration, 0.3f, 1.0f);

        float oldestT0 = _avgWin.Peek().t0;
        float span = Mathf.Max(0f, _lastT0 - oldestT0);
        if (span >= needSec) return true;

        float voicedSec = _voicedFramesInWin * FrameDuration;
        return voicedSec >= 0.5f;
    }

    private void ToggleRecord()
    {
        if (!isRecording && !isAnalyzing)
            StartRecording();
        else if (isRecording)
            StopRecordingAndAnalyze();
    }

    public bool TryGetLastSnapshot(out FrameSnapshot snap)
    {
        snap = _lastSnapshot;
        return _lastT0 >= 0f;
    }

    private static void NormalizeRange(ref float min, ref float max)
    {
        if (min > max) { float t = min; min = max; max = t; }
    }

    private float GetAlertHorizonSec()
    {
        // Match the averaging window length in seconds
        if (averageMode == AverageMode.BySeconds)
            return Mathf.Max(0.03f, averageWindowSeconds);
        else
            return Mathf.Max(1, averageWindowCount) * FrameDuration;
    }

    public void SetTrue()
    {
        isClicked = true;
        FeedbackScenes[currentSceneIndex].SetActive(false);
        UnityEngine.Debug.Log("Button clicked! Boolean is now true.");
    }

    // Convert a pitch rate (Hz/s) to semitone/s using current absolute Hz ===
    private static float DerivativeHzToSemitonePerSec(float dfdt_HzPerSec, float fAbs_Hz)
    {
        if (fAbs_Hz <= 1e-6f) return float.NaN;
        return (12f / Mathf.Log(2f)) * (dfdt_HzPerSec / fAbs_Hz);
    }

    // Convert a relative pitch difference (ΔHz vs fRef) into semitone offset.
    private static float HzDiffToSemitoneOffset(float dHz, float fRefHz)
    {
        if (fRefHz <= 1e-6f) return float.NaN;
        float fAbs = fRefHz + dHz;
        if (fAbs <= 1e-6f) return float.NaN;
        // 12 * log2(fAbs / fRef)
        return 12f * (Mathf.Log(fAbs / fRefHz) / Mathf.Log(2f));
    }

    // Update an instantaneous gold from a single filtered stream value (no horizon).
    // Uses last confirmed extremum + *live* candidate to compute a midpoint "right now".
    private void UpdateInstantGold(ref InstantGoldState s, float t0, float v)
    {
        // Slope & sign change detection on the same filtered stream you already use
        float slope = float.IsNaN(s.lastFilteredVal) ? 0f : (v - s.lastFilteredVal);
        bool isPeak   = (s.lastSlope > 0f && slope <= 0f);
        bool isTrough = (s.lastSlope < 0f && slope >= 0f);
        bool isExt    = isPeak || isTrough;

        // Maintain a live candidate that tracks the run toward the next extremum
        if (!s.hasCand)
        {
            s.hasCand   = true;
            s.candIsPeak = slope < 0f; // initial guess from slope
            s.candT0    = t0;
            s.candVal   = v;
        }
        else
        {
            if (s.candIsPeak)
            {
                if (v > s.candVal) { s.candVal = v; s.candT0 = t0; }
            }
            else
            {
                if (v < s.candVal) { s.candVal = v; s.candT0 = t0; }
            }
        }

        // On a sign change, consider promoting the previous candidate to a confirmed extremum
        if (isExt)
        {
            bool sepOK  = (!s.hasLast) || ((t0 - s.lastExtT0) >= extremaMinSepSec);
            float span  = s.hasLast ? Mathf.Abs(s.lastFilteredVal - s.lastExtVal) : 0f;
            bool promOK = (!s.hasLast) || (span >= extremaMinDelta);

            if (sepOK && promOK)
            {
                // Confirm the *previous* candidate as the last extremum
                s.lastExtT0   = s.candT0;
                s.lastExtVal  = s.candVal;
                s.lastWasPeak = isPeak;
                s.hasLast     = true;

                // Start a fresh candidate from "now", opposite type
                s.hasCand     = true;
                s.candIsPeak  = !s.lastWasPeak;
                s.candT0      = t0;
                s.candVal     = v;
            }
            else
            {
                // Reset candidate at current point if not enough separation/prominence
                s.hasCand   = true;
                s.candIsPeak = (slope < 0f);
                s.candT0    = t0;
                s.candVal   = v;
            }
        }

        // Compute instantaneous midpoint if we have structure; otherwise fall back to current v
        if (s.hasLast && s.hasCand)
        {
            float span = Mathf.Abs(s.candVal - s.lastExtVal);
            s.currentSpan = span;
            s.currentMid  = (span >= extremaMinDelta) ? 0.5f * (s.candVal + s.lastExtVal) : v;
        }
        else
        {
            s.currentMid  = v;
            s.currentSpan = 0f;
        }

        // Update filter state
        s.lastSlope       = float.IsNaN(s.lastFilteredVal) ? 0f : (v - s.lastFilteredVal);
        s.lastFilteredVal = v;
        s.lastFilteredT0  = t0;
    }

    private void DisposeClip(ref AudioClip clip)
    {
        try
        {
            if (clip != null) { UnityEngine.Object.Destroy(clip); }
        }
        catch { /* ignore */ }
        clip = null;
    }

    public void LoadSettingsPanel(GameObject settingsPanel)
    {
        settingsPanel.SetActive(true);
        gameObject.SetActive(false);
    }

    // ================= IVoiceCapture implementation =================

    public int SampleRate => sampleRate;

    public float FrameDurationSeconds => FrameDuration;

    public int FrameSampleCount => _frameSamples;

    public bool IsCapturing => isRecording;

    /// IVoiceCapture.StartCapture simply forwards to the existing Unity capture + streaming setup.
    public void StartCapture()
    {
        if (!isRecording && !isAnalyzing) // isAnalyzing is your existing flag
        {
            StartRecording();
        }
    }

    /// IVoiceCapture.StopCapture forwards to your existing stop + cleanup pipeline.
    public void StopCapture()
    {
        if (isRecording)
        {
            StopRecordingAndAnalyze();
        }
    }

    /// Event raised whenever a new ~30 ms frame is captured and ready.
    public event Action<VoiceFrame> OnFrameCaptured;



    // ================= IVoiceAnalysisEngine implementation =================

    public bool IsRunning => streamProc != null && !streamProc.HasExited;

    /// Event raised whenever a new analysis frame has been produced by the engine.
    public event Action<AnalysisFrame> OnFrameAnalyzed;

    public void StartEngine(VoiceAnalysisConfig config)
    {
        _engineConfig = config;

        // Optional: allow config to override calibration path and CPP mode
        if (!string.IsNullOrEmpty(config.calibrationJsonPath))
            calibrationJsonPath = config.calibrationJsonPath;

        cppMode = config.cppMode;

        // Engine start = start Python stream + background reader
        StartPythonStream();
        if (streamProc == null || streamProc.HasExited || streamStdin == null)
        {
            UnityEngine.Debug.LogError("[VoiceAnalyzer] Analysis engine failed to start (Python process).");
            return;
        }

        StartBackgroundReader();
    }

    public void StopEngine()
    {
        StopBackgroundReader();
        StopPythonStream();
    }

    /// Submit a single frame to the analysis engine (Python in this implementation).
    public void SubmitFrame(float[] samples, int sampleRate, VoiceCaptureMode mode)
    {
        if (samples == null || samples.Length == 0) return;
        if (streamProc == null || streamProc.HasExited || streamStdin == null) return;

        try
        {
            // Header: magic + sr + nSamples + mode
            streamStdin.Write(Encoding.ASCII.GetBytes("FRAM"));
            streamStdin.Write(sampleRate);
            streamStdin.Write(samples.Length);
            streamStdin.Write(mode == VoiceCaptureMode.Speech ? 0 : 1);

            // Body: mono float32 samples
            int bytes = samples.Length * sizeof(float);
            if (_monoBytes == null || _monoBytes.Length != bytes)
                _monoBytes = new byte[bytes];

            Buffer.BlockCopy(samples, 0, _monoBytes, 0, bytes);
            streamStdin.Write(_monoBytes);

            _writesSinceFlush++;
            if (_writesSinceFlush >= FlushStride)
            {
                streamStdin.Flush();
                _writesSinceFlush = 0;
            }
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.LogError($"[VoiceEngine] SubmitFrame error: {ex.Message}");
        }
    }



    // ----- incoming frame schema -----
    [Serializable]
    private class FrameMsg
    {
        public float t;
        public float t0;
        public float pitch_Hz;
        public float loudness_dB;
        public float rel_pitch_diff;
        public float rel_loud_diff;
        public float jitter;
        public float shimmer;
        public float hnr_dB;
        public float cpp;
        public float cpp_cpp;
        public float cpp_cpps;
        public string mode;
        public bool ok;

        public bool jitter_ok;
        public bool shimmer_ok;
        public bool hnr_ok;
        public bool cpp_ok;
    }
}
