using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

public class VoiceCalibration : MonoBehaviour, ICalibrationProcessor
{

    [Header("UI Buttons")]
    public Button btnBackground;
    public Button btnSustained;
    public Button btnSentence;

    [Header("Paths")]
    string pythonPath;
    PythonPath pythonPathScript;
    string pythonScriptPath;
    private string calibrationFolder;
    private string calibrationJsonPath;

    [Header("Recording")]
    int recordLengthSeconds = 30;
    int sampleRate = 16000;
    [HideInInspector] public string MicrophoneDevice = null;

    [HideInInspector] public AudioClip Recording;
    [HideInInspector] public string CurrentMode = "";
    [HideInInspector] public bool AnalysisComplete = false;

    // Calibration variables
    public CalibrationData calibrationData = new CalibrationData();

    void OnEnable()
    {
        pythonPathScript = GameObject.Find("Settings").GetComponent<PythonPath>();
        pythonPath = pythonPathScript.pythonPath;
    }
    void Start()
    {
        if (string.IsNullOrEmpty(pythonScriptPath))
            pythonScriptPath = Path.Combine(Application.dataPath, "Scripts/Python/calibration_analysis.py");

        calibrationFolder = Path.Combine(Application.dataPath, "Calibration Files");
        Directory.CreateDirectory(calibrationFolder);

        calibrationJsonPath = Path.Combine(calibrationFolder, "calibration_data.json");

        LoadCalibrationData();

    }


    public void StartRecording(string mode)
    {
        if (Microphone.devices == null || Microphone.devices.Length == 0)
        {
            UnityEngine.Debug.LogError("[VoiceCalibration] No microphone found.");
            return;
        }

        CurrentMode = mode;
        Recording = Microphone.Start(MicrophoneDevice, false, recordLengthSeconds, sampleRate);
        UnityEngine.Debug.Log($"[VoiceCalibration] Recording {mode} started...");
    }

    public void StopRecordingAndAnalyze()
    {
        int position = Microphone.GetPosition(MicrophoneDevice);
        Microphone.End(MicrophoneDevice);

        if (Recording == null || position <= 0)
        {
            UnityEngine.Debug.LogWarning("[VoiceCalibration] No audio captured.");
            return;
        }

        int channels = Recording.channels;
        float[] fullData = new float[Recording.samples * channels];
        Recording.GetData(fullData, 0);
        int samplesRecorded = Mathf.Min(position * channels, fullData.Length);
        float[] trimmed = new float[samplesRecorded];
        Array.Copy(fullData, trimmed, samplesRecorded);

        AudioClip trimmedClip = AudioClip.Create("trimmed_recording", samplesRecorded / channels, channels, sampleRate, false);
        trimmedClip.SetData(trimmed, 0);

        string wavPath = Path.Combine(calibrationFolder, $"{CurrentMode}.wav");
        SaveWav(wavPath, trimmedClip);

        UnityEngine.Debug.Log($"[VoiceCalibration] Saved {CurrentMode} WAV: {wavPath}");

        Task.Run(() => RunPythonAnalysis(wavPath, CurrentMode));
    }

    void SaveWav(string path, AudioClip clip)
    {
        string ignored;
        byte[] wavData = WavUtility.FromAudioClip(clip, out ignored, false);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, wavData);
    }

    void RunPythonAnalysis(string wavPath, string mode)
    {
        try
        {
            string outputCsv = Path.Combine(calibrationFolder, $"{mode}_features.csv");

            string arguments;
            if (mode == "sustained")
            {
                arguments = $"\"{pythonScriptPath}\" \"{wavPath}\" \"{outputCsv}\" \"{mode}\" {calibrationData.backgroundThreshold}";
            }
            else
            {
                arguments = $"\"{pythonScriptPath}\" \"{wavPath}\" \"{outputCsv}\" \"{mode}\"";
            }

            var psi = new ProcessStartInfo
            {
                FileName = pythonPath,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(pythonScriptPath)
            };

            using (Process process = Process.Start(psi))
            {
                string stdout = process.StandardOutput.ReadToEnd();
                string stderr = process.StandardError.ReadToEnd();
                process.WaitForExit();

                if (!string.IsNullOrWhiteSpace(stdout))
                    UnityEngine.Debug.Log($"[VoiceCalibration][py-out]\n{stdout}");
                if (!string.IsNullOrWhiteSpace(stderr))
                    UnityEngine.Debug.LogError($"[VoiceCalibration][py-err]\n{stderr}");

                ParseCsvForAverages(outputCsv, mode);
                SaveCalibrationData(); // Save JSON after each run
                AnalysisComplete = true;
            }
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.LogError($"[VoiceCalibration] Python failed: {ex.Message}");
        }
    }

    void ParseCsvForAverages(string csvPath, string mode)
    {
        if (!File.Exists(csvPath)) return;
        var lines = File.ReadAllLines(csvPath);
        float sumPitch = 0f, sumLoudness = 0f;
        int count = 0;

        for (int i = 1; i < lines.Length; i++)
        {
            var cols = lines[i].Split(',');
            if (float.TryParse(cols[1], out float pitch) && float.TryParse(cols[2], out float loudness))
            {
                if (mode == "background" || pitch > 0)
                {
                    sumPitch += pitch;
                    sumLoudness += loudness;
                    count++;
                }
            }
        }

        float avgPitch = count > 0 ? sumPitch / count : 0f;
        float avgLoudness = count > 0 ? sumLoudness / count : 0f;

        switch (mode)
        {
            case "background": calibrationData.backgroundThreshold = avgLoudness; break;
            case "sustained": calibrationData.sustainedAvgPitch = avgPitch; calibrationData.sustainedAvgLoudness = avgLoudness; break;
            case "sentence": calibrationData.sentenceAvgPitch = avgPitch; calibrationData.sentenceAvgLoudness = avgLoudness; break;
        }

        UnityEngine.Debug.Log($"[VoiceCalibration] {mode} avg pitch={avgPitch:F2} Hz, loudness={avgLoudness:F2} dB");
    }

    void SaveCalibrationData()
    {
        string json = JsonUtility.ToJson(calibrationData, true);
        File.WriteAllText(calibrationJsonPath, json);
        UnityEngine.Debug.Log($"[VoiceCalibration] Calibration data saved to {calibrationJsonPath}");
    }

    void LoadCalibrationData()
    {
        if (File.Exists(calibrationJsonPath))
        {
            string json = File.ReadAllText(calibrationJsonPath);
            calibrationData = JsonUtility.FromJson<CalibrationData>(json);
            UnityEngine.Debug.Log("[VoiceCalibration] Loaded calibration data from JSON");
        }
    }
    
    // ================= ICalibrationProcessor implementation =================

    public CalibrationData RunCalibration(AudioClip rawClip, CalibrationMode mode, string outputDirectory)
    {
        if (rawClip == null)
            throw new ArgumentNullException(nameof(rawClip));

        // Map enum to the mode string used by calibration_analysis.py
        string modeString = mode switch
        {
            CalibrationMode.Background => "background",
            CalibrationMode.Sustained  => "sustained",
            CalibrationMode.Sentence   => "sentence",
            _ => "background"
        };

        // Save the rawClip as WAV into the requested output directory
        Directory.CreateDirectory(outputDirectory);
        string wavPath = Path.Combine(outputDirectory, $"{modeString}.wav");

        string ignored;
        byte[] wavData = WavUtility.FromAudioClip(rawClip, out ignored, false);
        File.WriteAllBytes(wavPath, wavData);

        // Reuse the existing Python pipeline + CSV parsing
        RunPythonAnalysis(wavPath, modeString);

        // At this point, ParseCsvForAverages + SaveCalibrationData have updated calibrationData.
        return calibrationData;
    }

}
