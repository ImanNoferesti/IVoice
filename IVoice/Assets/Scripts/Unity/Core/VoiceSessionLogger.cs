using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

[DisallowMultipleComponent]
public class VoiceSessionLogger : MonoBehaviour
{
    [Header("Source")]
    public RealTimeVoiceAnalyzer analyzer;

    [Header("Output")]
    [Tooltip("Directory to write the CSV file into. Will be created if missing.")]
    public string outputDirectory = "Logs";
    [Tooltip("Base filename without extension. The logger will append .csv and avoid overwriting by adding _1, _2, ... if needed.")]
    public string fileBaseName = "voice_session";

    [Header("Performance")]
    [Tooltip("Optional cap for in-memory rows to prevent runaway memory use (0 = no cap). Oldest rows are kept; we are only logging while recording.")]
    public int maxRows = 0;

    private readonly List<string> _rows = new List<string>(4096);
    private float _lastLoggedT = float.NegativeInfinity; // to avoid duplicate rows when Update runs faster than stream
    private string _resolvedPath;

    private string _header;

    private bool _wasRecording = false;
    [Tooltip("If >0, also flush to disk while recording every N seconds.")]
    public float flushEverySeconds = 0f;
    private float _lastFlushWall = 0f;

    // expose a safe manual flush
    public void FlushNow() => FlushToDisk();


    void Awake()
    {
        if (analyzer == null)
            analyzer = FindFirstObjectByType<RealTimeVoiceAnalyzer>();

        // Prepare the directory and create an in-memory buffer for the first session.
        BeginNewSessionFile();
    }


    private void BeginNewSessionFile()
    {
        string dir = ResolveDirectory();
        Directory.CreateDirectory(dir);

        // Use base name and add _1, _2, ... if needed.
        string desired = Path.Combine(dir, fileBaseName + ".csv");
        _resolvedPath = GetUniqueCsvPath(desired);

        _rows.Clear();
        _header = BuildHeader();
        _rows.Add(_header);
        _lastLoggedT = float.NegativeInfinity;
        _lastFlushWall = Time.unscaledTime;

    }

    private string BuildHeader()
    {
        // Base columns (unchanged order)
        var sb = new StringBuilder();
        sb.Append("t,t0,mode,pitch_Hz,loudness_dB,rel_pitch_diff,rel_loud_diff,ok,");
        sb.Append("jitter_ok,shimmer_ok,hnr_ok,cpp_ok,");
        sb.Append("jitter,shimmer,hnr_dB,");
        sb.Append("cpp_cpp,cpp_cpps,");
        sb.Append("avg_rel_pitch,avg_rel_loud,avg_jitter_pct,avg_shimmer_pct,avg_hnr_dB,avg_cpp_cpp, avg_cpp_cpps,");
        sb.Append("cum_in_target_pitch_sec,cum_in_target_loud_sec,");
        sb.Append("pitchTargetMin,pitchTargetMax,loudTargetMin,loudTargetMax,");
        sb.Append("targetMaxPhonation,targetInTargetSeconds,averageWindowSeconds,");



        return sb.ToString();
    }

    // Small shim to safely read panel names without exposing internals
    private struct RealTimeVoiceAnalyzer_GetPanelsShim { public string Name; }
    private RealTimeVoiceAnalyzer_GetPanelsShim[] GetPanels()
    {
        var list = new List<RealTimeVoiceAnalyzer_GetPanelsShim>();
        var analyzerPanelsField = analyzer.GetType().GetField("panels", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var panelsObj = analyzerPanelsField?.GetValue(analyzer) as System.Collections.IEnumerable;
        if (panelsObj != null)
        {
            foreach (var p in panelsObj)
            {
                var nameField = p.GetType().GetField("panelName");
                string name = nameField != null ? (nameField.GetValue(p) as string) : null;
                list.Add(new RealTimeVoiceAnalyzer_GetPanelsShim { Name = name });
            }
        }
        return list.ToArray();
    }

    private static string SanitizeName(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "Panel";
        // CSV header-safe: strip commas/quotes/newlines and spaces -> underscores
        var cleaned = s.Replace(",", "").Replace("\"", "").Replace("\n", " ").Replace("\r", " ").Trim();
        return cleaned.Replace(' ', '_');
    }


    void Update()
    {
        if (analyzer == null) return;

        bool isRec = analyzer.IsRecording;

        // on rising edge (not recording -> recording), start a NEW session CSV
        if (!_wasRecording && isRec)
        {
            BeginNewSessionFile();
        }

        // ---- log rows only while recording ----
        if (isRec && analyzer.TryGetLastSnapshot(out var s))
        {
            // Avoid duplicates if Update is faster than the stream
            if (s.t > _lastLoggedT)
            {
                _lastLoggedT = s.t;

                var sb = new StringBuilder(256);
                Append(sb, s.t); Append(sb, s.t0); Append(sb, s.mode);
                Append(sb, s.pitch_Hz); Append(sb, s.loudness_dB);
                Append(sb, s.rel_pitch_diff); Append(sb, s.rel_loud_diff);
                Append(sb, s.ok); Append(sb, s.jitter_ok); Append(sb, s.shimmer_ok); Append(sb, s.hnr_ok); Append(sb, s.cpp_ok);

                Append(sb, s.jitter); Append(sb, s.shimmer); Append(sb, s.hnr_dB); Append(sb, s.cpp_cpp); Append(sb, s.cpp_cpps);

                Append(sb, s.avg_rel_pitch); Append(sb, s.avg_rel_loud);
                Append(sb, s.avg_jitter_pct); Append(sb, s.avg_shimmer_pct);
                Append(sb, s.avg_hnr_dB); Append(sb, s.avg_cpp_cpp); Append(sb, s.avg_cpp_cpps);

                
                Append(sb, s.cum_in_target_pitch_sec);  Append(sb, s.cum_in_target_loud_sec);

                Append(sb, s.pitchTargetMin); Append(sb, s.pitchTargetMax);
                Append(sb, s.loudTargetMin);  Append(sb, s.loudTargetMax);

                Append(sb, s.targetT0Seconds); Append(sb, s.targetInTargetSeconds);
                Append(sb, s.averageWindowSeconds);

                _rows.Add(sb.ToString());

                if (maxRows > 0 && _rows.Count > maxRows + 1)
                {
                    int toRemove = _rows.Count - (maxRows + 1);
                    _rows.RemoveRange(1, toRemove);
                }
            }

            // optional periodic flush while recording
            if (flushEverySeconds > 0f && (Time.unscaledTime - _lastFlushWall) >= flushEverySeconds)
            {
                FlushToDisk();
                _lastFlushWall = Time.unscaledTime;
            }
        }

        // ---- edge-triggered flush when recording stops ----
        if (_wasRecording && !isRec)
        {
            FlushToDisk();
        }

        _wasRecording = isRec;
    }


    void OnDisable()  => FlushToDisk();
    void OnApplicationQuit() => FlushToDisk();

    // ---------- helpers ----------

    private string ResolveDirectory()
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
            return Application.dataPath;
        // If relative, put under persistentDataPath; if absolute, use as-is
        return Path.IsPathRooted(outputDirectory)
            ? outputDirectory
            : Path.Combine(Application.dataPath, outputDirectory);
    }

    private static string GetUniqueCsvPath(string desiredPath)
    {
        if (!File.Exists(desiredPath)) return desiredPath;
        string dir = Path.GetDirectoryName(desiredPath);
        string baseName = Path.GetFileNameWithoutExtension(desiredPath);
        string ext = Path.GetExtension(desiredPath);
        int i = 1;
        string candidate;
        do
        {
            candidate = Path.Combine(dir, $"{baseName}_{i}{ext}");
            i++;
        } while (File.Exists(candidate));
        return candidate;
    }

    private void FlushToDisk()
    {
        try
        {
            if (_rows.Count <= 1) return; // only header -> nothing recorded
            // Ensure directory still exists (user may delete during run)
            Directory.CreateDirectory(Path.GetDirectoryName(_resolvedPath));
            File.WriteAllLines(_resolvedPath, _rows, Encoding.UTF8);
#if UNITY_EDITOR
            Debug.Log($"[VoiceSessionLogger] Wrote CSV: {_resolvedPath}");
#endif
        }
        catch (Exception ex)
        {
            Debug.LogError($"[VoiceSessionLogger] Failed to write CSV: {ex.Message}");
        }
    }

    // CSV-safe appender (quotes only when needed)
    private static void Append(StringBuilder sb, string s, bool isLast = false)
    {
        if (s == null) s = "";
        bool needQuotes = s.Contains(",") || s.Contains("\"") || s.Contains("\n");
        if (needQuotes)
        {
            sb.Append('"');
            sb.Append(s.Replace("\"", "\"\""));
            sb.Append('"');
        }
        else sb.Append(s);

        if (!isLast) sb.Append(',');
    }

    private static void Append(StringBuilder sb, bool v, bool isLast = false)
        => Append(sb, v ? "true" : "false", isLast);

    private static void Append(StringBuilder sb, float v, bool isLast = false)
        => Append(sb, v.ToString("G9", CultureInfo.InvariantCulture), isLast);

    private static void Append(StringBuilder sb, double v, bool isLast = false)
        => Append(sb, v.ToString("G17", CultureInfo.InvariantCulture), isLast);

    private static void Append(StringBuilder sb, int v, bool isLast = false)
        => Append(sb, v.ToString(CultureInfo.InvariantCulture), isLast);
}
