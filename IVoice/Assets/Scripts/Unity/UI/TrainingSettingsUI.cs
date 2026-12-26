using System;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

[DisallowMultipleComponent]
public class TrainingSettingsUI : MonoBehaviour
{
    // =========================
    // Data Contracts (DTO + Enum)
    // =========================
    public enum PitchUnit { Hz = 0, Semitone = 1 }
    public enum Mode { SustainedVowel = 0, RunningSpeech = 1 }

    [Serializable]
    public class TrainingSettingsDTO
    {
        public string version = "1.0.0";
        public string savedAtIsoUtc;

        // Mode
        public Mode mode = Mode.SustainedVowel;

        // Toggles
        public bool enablePitch;
        public bool enableLoudness;
        public bool enableDuration;
        public bool enableVoiceQuality;
        public bool enablePitchAlert;
        public bool enableLoudnessAlert;

        // Pitch (raw values; interpreted by pitchUnit later)
        public PitchUnit pitchUnit = PitchUnit.Hz;
        public double pitchMinValue;
        public double pitchMaxValue;

        // Loudness (e.g., dB)
        public double loudMin;
        public double loudMax;

        // Duration (seconds)
        public double durationMaxSec;
        public double inTargetSec;

        // Sliders
        public double outsideThreshold;
        public double alertActivationDelay;
        public double alertCooldown;

        // Thresholds reset
        public int resetVoiceQualityThresholds = 0; // Increment to reset to defaults

        // CPP
        public double redCPP;
        public double greenCPP;
        public double hysteresisCPP;
        // CPPS
        public double redCPPS;
        public double greenCPPS;
        public double hysteresisCPPS;
        // HNR
        public double redHNR;
        public double greenHNR;
        public double hysteresisHNR;
        // Jitter
        public double redJitter;
        public double greenJitter;
        public double hysteresisJitter;
        // Shimmer
        public double redShimmer;
        public double greenShimmer;
        public double hysteresisShimmer;
    }

    // =========================
    // Storage Utilities
    // =========================
    public static class TrainingSettingsStorage
    {
        public static string GetDefaultPath()
        {
            return Path.Combine(Application.dataPath, "TrainingJSON/training_settings.json");
        }

        public static void Save(TrainingSettingsDTO dto, string path = null)
        {
            if (string.IsNullOrEmpty(path)) path = GetDefaultPath();
            dto.savedAtIsoUtc = DateTime.UtcNow.ToString("o");
            string json = JsonUtility.ToJson(dto, prettyPrint: true);
            File.WriteAllText(path, json, Encoding.UTF8);
            Debug.Log($"[TrainingSettingsStorage] Saved to: {path}\n{json}");
        }

        public static TrainingSettingsDTO Load(string path = null)
        {
            if (string.IsNullOrEmpty(path)) path = GetDefaultPath();
            if (!File.Exists(path))
            {
                Debug.LogWarning($"[TrainingSettingsStorage] File not found: {path}");
                return null;
            }
            string json = File.ReadAllText(path, Encoding.UTF8);
            var dto = JsonUtility.FromJson<TrainingSettingsDTO>(json);
            Debug.Log($"[TrainingSettingsStorage] Loaded from: {path}\n{json}");
            return dto;
        }
    }

    // =========================
    // Inspector Wiring
    // =========================

    [Header("Panels")]
    public GameObject[] panels;

    [Header("Mode")]
    [Tooltip("0 = SustainedVowel, 1 = RunningSpeech")]
    public TMP_Dropdown modeDropdown;

    [Header("Toggles")]
    public Toggle tglPitch;
    public Toggle tglLoudness;
    public Toggle tglDuration;
    public Toggle tglVoiceQuality;
    public Toggle tglPitchAlert;
    public Toggle tglLoudnessAlert;

    [Header("Toggles Details")]
    public GameObject[] toggleDetails;

    [Header("Pitch UI")]
    [Tooltip("0 = Hz, 1 = Semitone")]
    public TMP_Dropdown pitchUnitDropdown;
    public TMP_InputField pitchMinField;
    public TMP_InputField pitchMaxField;

    [Header("Loudness UI (e.g., dB)")]
    public TMP_InputField loudMinField;
    public TMP_InputField loudMaxField;

    [Header("Duration UI (seconds)")]
    public TMP_InputField durationMaxField;
    public TMP_InputField inTargetSecField;

    [Header("Sensitivity Sliders")]
    public Slider[] sensitivitySliders;

    [Header("CPP")]
    public TMP_InputField redCPP;
    public TMP_InputField greenCPP;

    [Header("CPPS")]
    public TMP_InputField redCPPS;
    public TMP_InputField greenCPPS;

    [Header("HNR")]
    public TMP_InputField redHNR;
    public TMP_InputField greenHNR;

    [Header("Jitter")]
    public TMP_InputField redJitter;
    public TMP_InputField greenJitter;
    [Header("Shimmer")]
    public TMP_InputField redShimmer;
    public TMP_InputField greenShimmer;

    [Header("VoiceQuality Sliders")]
    public Slider[] voiceQualitySliders;


    [Header("Buttons (optional)")]
    public Button btnSaveJson;
    public Button btnLoadJson;
    public Button btnReset;

    bool qualitySettingsChanged = false;

    // Keeps last saved/loaded DTO (optional)
    public TrainingSettingsDTO LastDTO { get; private set; }

    void Awake()
    {
        // Wire UI events
        if (tglPitch) tglPitch.onValueChanged.AddListener(_ => RefreshInteractables());
        if (tglLoudness) tglLoudness.onValueChanged.AddListener(_ => RefreshInteractables());
        if (tglDuration) tglDuration.onValueChanged.AddListener(_ => RefreshInteractables());
        if (tglVoiceQuality) tglVoiceQuality.onValueChanged.AddListener(_ => RefreshInteractables());
        if (modeDropdown) modeDropdown.onValueChanged.AddListener(_ => RefreshInteractables());
        if (tglPitchAlert) tglPitchAlert.onValueChanged.AddListener(_ => RefreshInteractables());
        if (tglLoudnessAlert) tglLoudnessAlert.onValueChanged.AddListener(_ => RefreshInteractables());

        if (btnSaveJson) btnSaveJson.onClick.AddListener(SaveChoicesAsJsonOnly);
        if (btnLoadJson) btnLoadJson.onClick.AddListener(() =>
        {
            var loaded = TrainingSettingsStorage.Load();
            if (loaded != null)
            {
                LastDTO = loaded;
                PopulateUIFromDTO(loaded);
            }
        });
        if (btnReset) btnReset.onClick.AddListener(ResetFieldsToDefaults);

        RefreshInteractables();

        foreach (var slider in sensitivitySliders)
        {
            var text = slider.gameObject.transform.GetChild(3).GetComponent<TMP_Text>();
            if (slider == sensitivitySliders[0])
            {
                text.text = (100f * slider.value).ToString("0.0") + "%";
            }
            else
            {
                text.text = slider.value.ToString("0.0") + "s";
            }
        }
    }

    void Update()
    {
        if (tglPitch.isOn)
        {
            toggleDetails[0].SetActive(true);
        }
        else
        {
            toggleDetails[0].SetActive(false);
        }

        if (tglLoudness.isOn)
        {
            toggleDetails[1].SetActive(true);
        }
        else
        {
            toggleDetails[1].SetActive(false);
        }

        if (tglDuration.isOn)
        {
            toggleDetails[2].SetActive(true);
        }
        else
        {
            toggleDetails[2].SetActive(false);
        }

        if (tglVoiceQuality.isOn)
        {
            toggleDetails[3].SetActive(true);
        }
        else
        {
            toggleDetails[3].SetActive(false);
        }

    }

    // =========================
    // Public entrypoints
    // =========================

    /// <summary>
    /// Collect the current UI state and save to JSON (no conversions here).
    /// </summary>
    public void SaveChoicesAsJsonOnly()
    {
        var dto = CollectDTOFromUI();

        // Basic cleanup: swap min/max if necessary (pitch & loudness only)
        if (dto.enablePitch && dto.pitchMinValue > dto.pitchMaxValue)
            Swap(ref dto.pitchMinValue, ref dto.pitchMaxValue);
        if (dto.enableLoudness && dto.loudMin > dto.loudMax)
            Swap(ref dto.loudMin, ref dto.loudMax);

        TrainingSettingsStorage.Save(dto);
        LastDTO = dto;
    }

    /// <summary>
    /// Optional helper if you want to load and populate UI externally.
    /// </summary>
    public void LoadChoicesFromJsonAndPopulate(string customPath = null)
    {
        var dto = TrainingSettingsStorage.Load(customPath);
        if (dto != null)
        {
            LastDTO = dto;
            PopulateUIFromDTO(dto);
        }
    }

    // =========================
    // Internal helpers
    // =========================
    TrainingSettingsDTO dto = new TrainingSettingsDTO();
    TrainingSettingsDTO CollectDTOFromUI()
    {
        // Mode
        dto.mode = (modeDropdown != null && modeDropdown.value == 1)
                    ? Mode.RunningSpeech : Mode.SustainedVowel;

        
        if (dto.mode == Mode.SustainedVowel)
        {
            dto.redCPP = 11f;
            dto.greenCPP = 15f;
            dto.hysteresisCPP = 0.10f;
            dto.redCPPS = 3f;
            dto.greenCPPS = 7f;
            dto.hysteresisCPPS = 0.10f;
            dto.redHNR = 10f;
            dto.greenHNR = 15f;
            dto.hysteresisHNR = 0.10f;
            dto.redJitter = 2.0f;
            dto.greenJitter = 1.0f;
            dto.hysteresisJitter = 0.10f;
            dto.redShimmer = 6.0f;
            dto.greenShimmer = 3.5f;
            dto.hysteresisShimmer = 0.10f;
        }

        if (dto.mode == Mode.RunningSpeech)
        {
            dto.redCPP = 6.5f;
            dto.greenCPP = 9.0f;
            dto.hysteresisCPP = 0.10f;
            dto.redCPPS = 2f;
            dto.greenCPPS = 4f;
            dto.hysteresisCPPS = 0.10f;
            dto.redHNR = 10f;
            dto.greenHNR = 15f;
            dto.hysteresisHNR = 0.10f;
            dto.redJitter = 3.5f;
            dto.greenJitter = 1.5f;
            dto.hysteresisJitter = 0.10f;
            dto.redShimmer = 8.0f;
            dto.greenShimmer = 4.0f;
            dto.hysteresisShimmer = 0.10f;
        }

        // Toggles
        dto.enablePitch = tglPitch && tglPitch.isOn;
        dto.enableLoudness = tglLoudness && tglLoudness.isOn;
        dto.enableDuration = tglDuration && tglDuration.isOn;
        dto.enableVoiceQuality = tglVoiceQuality && tglVoiceQuality.isOn;
        dto.enablePitchAlert = tglPitchAlert && tglPitchAlert.isOn;
        dto.enableLoudnessAlert = tglLoudnessAlert && tglLoudnessAlert.isOn;


        // Pitch
        dto.pitchUnit = (pitchUnitDropdown != null && pitchUnitDropdown.value == 1)
                        ? PitchUnit.Semitone : PitchUnit.Hz;
        dto.pitchMinValue = TryGetDouble(pitchMinField);
        dto.pitchMaxValue = TryGetDouble(pitchMaxField);

        // Loudness
        dto.loudMin = TryGetDouble(loudMinField);
        dto.loudMax = TryGetDouble(loudMaxField);

        // Duration
        dto.durationMaxSec = TryGetDouble(durationMaxField);
        dto.inTargetSec = TryGetDouble(inTargetSecField);

        // Sensitivity Sliders
        dto.outsideThreshold = sensitivitySliders[0].value;
        dto.alertActivationDelay = sensitivitySliders[1].value;
        dto.alertCooldown = sensitivitySliders[2].value;

        if (qualitySettingsChanged)
        {
            // Voice Quality Sliders
            dto.hysteresisCPP = voiceQualitySliders[0].value;
            dto.hysteresisCPPS = voiceQualitySliders[1].value;
            dto.hysteresisHNR = voiceQualitySliders[2].value;
            dto.hysteresisJitter = voiceQualitySliders[3].value;
            dto.hysteresisShimmer = voiceQualitySliders[4].value;

            // Voice Quality - CPP
            dto.redCPP = TryGetDouble(redCPP);
            dto.greenCPP = TryGetDouble(greenCPP);
            // CPPS
            dto.redCPPS = TryGetDouble(redCPPS);
            dto.greenCPPS = TryGetDouble(greenCPPS);
            // HNR
            dto.redHNR = TryGetDouble(redHNR);
            dto.greenHNR = TryGetDouble(greenHNR);
            // Jitter
            dto.redJitter = TryGetDouble(redJitter);
            dto.greenJitter = TryGetDouble(greenJitter);
            // Shimmer
            dto.redShimmer = TryGetDouble(redShimmer);
            dto.greenShimmer = TryGetDouble(greenShimmer);

        }
        return dto;
    }

    void PopulateUIFromDTO(TrainingSettingsDTO dto)
    {
        // Mode
        if (modeDropdown) modeDropdown.value = (dto.mode == Mode.RunningSpeech) ? 1 : 0;

        // Toggles
        if (tglPitch) tglPitch.isOn = dto.enablePitch;
        if (tglLoudness) tglLoudness.isOn = dto.enableLoudness;
        if (tglDuration) tglDuration.isOn = dto.enableDuration;
        if (tglVoiceQuality) tglVoiceQuality.isOn = dto.enableVoiceQuality;
        if (tglPitchAlert) tglPitchAlert.isOn = dto.enablePitchAlert;
        if (tglLoudnessAlert) tglLoudnessAlert.isOn = dto.enableLoudnessAlert;

        // Pitch
        if (pitchUnitDropdown) pitchUnitDropdown.value = (dto.pitchUnit == PitchUnit.Semitone) ? 1 : 0;
        if (pitchMinField) pitchMinField.text = dto.pitchMinValue.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        if (pitchMaxField) pitchMaxField.text = dto.pitchMaxValue.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

        // Loudness
        if (loudMinField) loudMinField.text = dto.loudMin.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        if (loudMaxField) loudMaxField.text = dto.loudMax.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

        // Duration
        if (durationMaxField) durationMaxField.text = dto.durationMaxSec.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        if (inTargetSecField) inTargetSecField.text = dto.inTargetSec.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

        if (sensitivitySliders.Length >= 3)
        {
            sensitivitySliders[0].value = (float)dto.outsideThreshold;
            sensitivitySliders[1].value = (float)dto.alertActivationDelay;
            sensitivitySliders[2].value = (float)dto.alertCooldown;
        }

        // Voice Quality - CPP
        if (redCPP) redCPP.text = dto.redCPP.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        if (greenCPP) greenCPP.text = dto.greenCPP.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        // CPPS
        if (redCPPS) redCPPS.text = dto.redCPPS.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        if (greenCPPS) greenCPPS.text = dto.greenCPPS.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        // HNR
        if (redHNR) redHNR.text = dto.redHNR.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        if (greenHNR) greenHNR.text = dto.greenHNR.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        // Jitter
        if (redJitter) redJitter.text = dto.redJitter.ToString("    0.###", System.Globalization.CultureInfo.InvariantCulture);
        if (greenJitter) greenJitter.text = dto.greenJitter.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        // Shimmer
        if (redShimmer) redShimmer.text = dto.redShimmer.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        if (greenShimmer) greenShimmer.text = dto.greenShimmer.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

        RefreshInteractables();
    }

    void RefreshInteractables()
    {
        bool pitchOn = tglPitch && tglPitch.isOn;
        SetInteractable(pitchUnitDropdown, pitchOn);
        SetInteractable(pitchMinField, pitchOn);
        SetInteractable(pitchMaxField, pitchOn);

        bool loudOn = tglLoudness && tglLoudness.isOn;
        SetInteractable(loudMinField, loudOn);
        SetInteractable(loudMaxField, loudOn);

        bool durOn = tglDuration && tglDuration.isOn;
        SetInteractable(durationMaxField, durOn);
        SetInteractable(inTargetSecField, durOn);
        // Voice quality = toggle only
    }



    static double TryGetDouble(TMP_InputField field)
    {
        if (field == null || string.IsNullOrWhiteSpace(field.text)) return 0;
        if (double.TryParse(field.text, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var v))
            return v;
        return 0;
    }

    static void SetInteractable(Selectable selectable, bool state)
    {
        if (selectable != null) selectable.interactable = state;
    }

    static void SetInteractable(TMP_InputField field, bool state)
    {
        if (field != null) field.interactable = state;
    }

    void ResetFieldsToDefaults()
    {
        // Toggles
        if (tglPitch) tglPitch.isOn = false;
        if (tglLoudness) tglLoudness.isOn = false;
        if (tglDuration) tglDuration.isOn = false;
        if (tglVoiceQuality) tglVoiceQuality.isOn = false;

        // Pitch
        if (pitchUnitDropdown) pitchUnitDropdown.value = 0; // Hz
        if (pitchMinField) pitchMinField.text = "";
        if (pitchMaxField) pitchMaxField.text = "";

        // Loudness
        if (loudMinField) loudMinField.text = "";
        if (loudMaxField) loudMaxField.text = "";

        // Duration
        if (durationMaxField) durationMaxField.text = "";
        if (inTargetSecField) inTargetSecField.text = "";

        RefreshInteractables();
    }

    static void Swap(ref double a, ref double b)
    {
        double t = a; a = b; b = t;
    }

    public void VoiceQualitySettings()
    {
        panels[0].SetActive(false);
        panels[1].SetActive(true);

    }

    public void BackToMainPanel(int index)
    {
        if (index == 0)
        {
            qualitySettingsChanged = true;
            dto = CollectDTOFromUI();
            TrainingSettingsStorage.Save(dto);
            LastDTO = dto;
        }

        else
        {
            qualitySettingsChanged = false;
            dto = CollectDTOFromUI();
            TrainingSettingsStorage.Save(dto);
            LastDTO = dto;
        }

        panels[0].SetActive(true);
        panels[1].SetActive(false);
    }

    public void SliderValueChange(int index)
    {
        var text = sensitivitySliders[index].gameObject.transform.GetChild(3).GetComponent<TMP_Text>();
        if (index == 0)
        {
            text.text = (100f * sensitivitySliders[index].value).ToString("0.0") + "%";
        }

        else
        {
            text.text = sensitivitySliders[index].value.ToString("0.0") + "s";
        }
    }

    public void VoiceQualitySliderValueChange(int index)
    {
        var text = voiceQualitySliders[index].gameObject.transform.GetChild(4).GetComponent<TMP_Text>();
        text.text = (100f * voiceQualitySliders[index].value).ToString("0.0") + "%";
    }

}
