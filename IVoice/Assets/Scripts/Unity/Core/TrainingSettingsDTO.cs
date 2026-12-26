using System;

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

    // Thresholds reset
    public int resetVoiceQualityThresholds = 0; // Increment to reset to defaults

    // Sliders
    public double outsideThreshold;
    public double alertActivationDelay;
    public double alertCooldown;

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

public enum PitchUnit { Hz = 0, Semitone = 1 }
public enum Mode {SustainedVowel = 0, RunningSpeech = 1}

