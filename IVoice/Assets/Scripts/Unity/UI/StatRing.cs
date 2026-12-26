using UnityEngine;
using UnityEngine.UI;
using TMPro;

[DisallowMultipleComponent]
public class StatRing : MonoBehaviour
{
    public enum RingState { Gray, Red, Orange, Green }
    public enum MetricDirection { HigherIsBetter, LowerIsBetter }

    [System.Serializable]
    public struct ThresholdSet
    {
        public MetricDirection direction;
        [Tooltip("Boundary between RED and ORANGE.\nHigher-better: v < red → RED.\nLower-better: v > red → RED.")]
        public float red;
        [Tooltip("Boundary between ORANGE and GREEN.\nHigher-better: v ≥ green → GREEN.\nLower-better: v ≤ green → GREEN.")]
        public float green;
        [Range(0f, 0.5f), Tooltip("Fractional slack to avoid flicker across boundaries (e.g., 0.1 = 10%).")]
        public float hysteresisFrac;
    }

    [Header("Wiring")]
    [Tooltip("Your colored ring as a RawImage (preferred). Assign exactly ONE of RawImage or Image.")]
    public RawImage ringRaw;   // use this when your assets are plain textures (not Sprites)
    [Tooltip("Fallback if you imported your rings as Sprites instead of textures.")]
    public Image ringImage;    // optional alternative if you import as Sprite

    [Tooltip("Optional overlay used ONLY for progress (time ring). Should be an Image with Type=Filled, Radial360.")]
    public Image fill;               // radial 360 overlay (kept from previous design)

    public TMP_Text valueText;       // centered value
    public TMP_Text labelText;       // optional caption (CPP/HNR/etc.)
    public string unitsSuffix = "";  // " dB", " %", etc.
    public int decimals = 1;
    public bool useThousandsSeparator = false;

    [Header("Ring Textures (RawImage mode)")]
    public Texture2D texGray;
    public Texture2D texRed;
    public Texture2D texOrange;
    public Texture2D texGreen;

    [Header("Ring Sprites (Image fallback mode)")]
    public Sprite sprGray;
    public Sprite sprRed;
    public Sprite sprOrange;
    public Sprite sprGreen;

    [Header("Fill (optional mapping)")]
    public bool mapValueToFill = false;
    public float fillMin = 0f;
    public float fillMax = 1f;

    private RingState _state = RingState.Gray;
    private float _lastValue = 0f;

    string Format(float v)
    {
        string fmt = useThousandsSeparator
            ? "N" + Mathf.Clamp(decimals, 0, 6).ToString()
            : "F" + Mathf.Clamp(decimals, 0, 6).ToString();
        return v.ToString(fmt) + unitsSuffix;
    }

    void SetRingVisual(RingState s)
    {
        // Prefer RawImage + textures
        if (ringRaw != null)
        {
            Texture2D t = null;
            switch (s)
            {
                case RingState.Red:    t = texRed;    break;
                case RingState.Orange: t = texOrange; break;
                case RingState.Green:  t = texGreen;  break;
                default:               t = texGray;   break;
            }
            ringRaw.texture = t;
            if (ringRaw) ringRaw.enabled = (t != null);
        }
        // Fallback: Image + sprites
        else if (ringImage != null)
        {
            Sprite sp = null;
            switch (s)
            {
                case RingState.Red:    sp = sprRed;    break;
                case RingState.Orange: sp = sprOrange; break;
                case RingState.Green:  sp = sprGreen;  break;
                default:               sp = sprGray;   break;
            }
            ringImage.sprite = sp;
            if (ringImage) ringImage.enabled = (sp != null);
        }
    }

    RingState Classify(float v, ThresholdSet t, RingState prev)
    {
        // Base classification
        RingState baseState;
        if (t.direction == MetricDirection.HigherIsBetter)
        {
            if (v < t.red) baseState = RingState.Red;
            else if (v < t.green) baseState = RingState.Orange;
            else baseState = RingState.Green;
        }
        else // LowerIsBetter
        {
            if (v <= t.green) baseState = RingState.Green;
            else if (v <= t.red) baseState = RingState.Orange;
            else baseState = RingState.Red;
        }

        // Hysteresis to prevent flicker near boundaries
        float h = Mathf.Clamp01(t.hysteresisFrac);
        if (baseState == prev) return prev;

        if (t.direction == MetricDirection.HigherIsBetter)
        {
            if (prev == RingState.Red && baseState == RingState.Orange)
                return (v >= t.red * (1f + h)) ? RingState.Orange : RingState.Red;

            if (prev == RingState.Orange && baseState == RingState.Green)
                return (v >= t.green * (1f + h)) ? RingState.Green : RingState.Orange;

            if (prev == RingState.Green && baseState == RingState.Orange)
                return (v < t.green * (1f - h)) ? RingState.Orange : RingState.Green;

            if (prev == RingState.Orange && baseState == RingState.Red)
                return (v < t.red * (1f - h)) ? RingState.Red : RingState.Orange;
        }
        else // LowerIsBetter
        {
            if (prev == RingState.Red && baseState == RingState.Orange)
                return (v <= t.red * (1f - h)) ? RingState.Orange : RingState.Red;

            if (prev == RingState.Orange && baseState == RingState.Green)
                return (v <= t.green * (1f - h)) ? RingState.Green : RingState.Orange;

            if (prev == RingState.Green && baseState == RingState.Orange)
                return (v > t.green * (1f + h)) ? RingState.Orange : RingState.Green;

            if (prev == RingState.Orange && baseState == RingState.Red)
                return (v > t.red * (1f + h)) ? RingState.Red : RingState.Orange;
        }

        return baseState;
    }

    public void SetLabel(string label)
    {
        if (labelText) labelText.text = label ?? "";
    }

    public void ResetGray()
    {
        _state = RingState.Gray;
        SetRingVisual(_state);
        if (fill) fill.fillAmount = 0f;
        if (valueText) valueText.text = "—";
    }

    public void UpdateStat(float displayValue, bool dataReady, ThresholdSet thresholds)
    {
        _lastValue = displayValue;

        if (valueText)
            valueText.text = dataReady ? Format(displayValue) : "—";

        if (!dataReady)
        {
            _state = RingState.Gray;
            SetRingVisual(_state);
            if (fill) fill.fillAmount = 0f;
            return;
        }

        var prev = (_state == RingState.Gray) ? RingState.Orange : _state;
        var newState = Classify(displayValue, thresholds, prev);
        _state = newState;
        SetRingVisual(_state);

        if (fill)
        {
            if (mapValueToFill)
            {
                float t = Mathf.InverseLerp(fillMin, fillMax, displayValue);
                fill.fillAmount = Mathf.Clamp01(t);
            }
            else
            {
                fill.fillAmount = 1f; // metrics show a full ring
            }
        }
    }

    public void UpdateProgress01(float pct01, bool dataReady, ThresholdSet thresholds, bool showPercent = true)
    {
        pct01 = Mathf.Max(0f, pct01); // allow >1 for green color; fill clamps to 1

        if (valueText)
        {
            if (!dataReady) valueText.text = "—";
            else valueText.text = showPercent ? Mathf.RoundToInt(Mathf.Min(pct01, 1f) * 100f) + "%" : Format(pct01);
        }

        if (!dataReady)
        {
            _state = RingState.Gray;
            SetRingVisual(_state);
            if (fill) fill.fillAmount = 0f;
            return;
        }

        var prev = (_state == RingState.Gray) ? RingState.Orange : _state;
        var newState = Classify(pct01, thresholds, prev);
        _state = newState;
        SetRingVisual(_state);

        if (fill) fill.fillAmount = Mathf.Clamp01(pct01);
    }

    // Show SECONDS while still coloring by percentage of a goal
    public void UpdateProgressSeconds(float seconds, float goalSeconds, bool dataReady, ThresholdSet thresholds, bool showFill = true)
    {
        seconds = Mathf.Max(0f, seconds);
        goalSeconds = Mathf.Max(1e-6f, goalSeconds);
        float pct = seconds / goalSeconds;

        if (valueText)
        {
            if (!dataReady) valueText.text = "—";
            else
            {
                string s = seconds.ToString("0.##");
                valueText.text = s.EndsWith(" s") ? s : s + " s";
            }
        }

        if (!dataReady)
        {
            _state = RingState.Gray;
            SetRingVisual(_state);
            if (fill) fill.fillAmount = 0f;
            return;
        }

        // classify using percent of goal (unchanged thresholds)
        var prev = (_state == RingState.Gray) ? RingState.Orange : _state;
        var newState = Classify(pct, thresholds, prev);
        _state = newState;
        SetRingVisual(_state);

        if (fill) fill.fillAmount = showFill ? Mathf.Clamp01(pct) : 1f;
    }
}
