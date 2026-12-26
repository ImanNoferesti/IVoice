using UnityEngine;
using UnityEngine.UI;
using TMPro;

[DisallowMultipleComponent]
public class StackBar9Raw : MonoBehaviour
{
    [Header("Textures")]
    public Texture2D texGray;
    public Texture2D texBlue;
    public Texture2D texGreen;
    public Texture2D texOrange;

    [Header("Tiles (bottom -> top)")]
    public RawImage[] tiles = new RawImage[9];   // 0..2 blue, 3..5 green, 6..8 orange

    [Header("Labels (optional)")]
    public TMP_Text valueLabel;                  // instantaneous value
    public TMP_Text[] edgeLabels = new TMP_Text[10]; // −∞ .. +∞

    [Header("Targets")]
    public float targetMin = 30f;
    public float targetMax = 90f;

    // cached boundaries
    private float _step;
    private float _b2, _b1, _g1, _g2, _g3, _gTop, _o1, _o2;
    private int _currentIndex = -1;

    void Awake()
    {
        ValidateTiles();
        SetTargets(targetMin, targetMax);
        ResetVisuals();
    }

    public void SetTargets(float min, float max)
    {
        targetMin = min;
        targetMax = max;
        _step = Mathf.Max(1e-6f, (targetMax - targetMin) / 3f);

        _b2   = targetMin - 2f * _step;
        _b1   = targetMin - 1f * _step;
        _g1   = targetMin;
        _g2   = targetMin + 1f * _step;
        _g3   = targetMin + 2f * _step;
        _gTop = targetMax;
        _o1   = targetMax + 1f * _step;
        _o2   = targetMax + 2f * _step;

        _currentIndex = -1;
        UpdateEdgeLabels();
        ResetVisuals();
    }

    public void UpdateValue(float v, string unit = "")
    {
        int idx = BinIndex(v);
        if (idx != _currentIndex)
        {
            for (int i = 0; i < tiles.Length; i++)
            {
                if (!tiles[i]) continue;
                tiles[i].texture = (i <= idx) ? GroupTextureForIndex(i) : texGray;
                // Optional for crisp squares if you scale:
                tiles[i].uvRect = new Rect(0, 0, 1, 1);
            }
            _currentIndex = idx;
        }

        if (valueLabel)
            valueLabel.text = unit == "" ? v.ToString("0.##") : $"{v:0.##} {unit}";
    }

    private int BinIndex(float v)
    {
        // Blue (below)
        if (v < _b2)              return 0;      // (-∞, min-2*step)
        else if (v < _b1)         return 1;      // [min-2*step, min-step)
        else if (v < _g1)         return 2;      // [min-step, min)

        // Green (target)
        else if (v < _g2)         return 3;      // [min, min+step)
        else if (v < _g3)         return 4;      // [min+step, min+2*step)
        else if (v <= _gTop)      return 5;      // [min+2*step, max]

        // Orange (above)
        else if (v <= _o1)        return 6;      // (max, max+step]
        else if (v <= _o2)        return 7;      // (max+step, max+2*step]
        else                      return 8;      // (max+2*step, +∞)
    }

    private Texture2D GroupTextureForIndex(int i)
    {
        if      (i < 3) return texBlue;   // 0..2
        else if (i < 6) return texGreen;  // 3..5
        else            return texOrange; // 6..8
    }

    private void UpdateEdgeLabels()
    {
        if (edgeLabels == null || edgeLabels.Length != 10) return;
        string F(float x) => x.ToString("0.##");
        TrySet(edgeLabels, 0, "−∞");
        TrySet(edgeLabels, 1, F(_b2));
        TrySet(edgeLabels, 2, F(_b1));
        TrySet(edgeLabels, 3, F(_g1));    // min
        TrySet(edgeLabels, 4, F(_g2));
        TrySet(edgeLabels, 5, F(_g3));
        TrySet(edgeLabels, 6, F(_gTop));  // max
        TrySet(edgeLabels, 7, F(_o1));
        TrySet(edgeLabels, 8, F(_o2));
        TrySet(edgeLabels, 9, "+∞");
    }

    private void ResetVisuals()
    {
        for (int i = 0; i < tiles.Length; i++)
            if (tiles[i]) tiles[i].texture = texGray;
    }

    private void ValidateTiles()
    {
        if (tiles == null || tiles.Length != 9)
            Debug.LogError("[StackBar9Raw] Please assign exactly 9 RawImage tiles (bottom->top).");
        if (!texGray || !texBlue || !texGreen || !texOrange)
            Debug.LogError("[StackBar9Raw] Please assign all 4 textures.");
    }

    private static void TrySet(TMP_Text[] arr, int i, string s)
    {
        if (arr != null && i >= 0 && i < arr.Length && arr[i] != null)
            arr[i].text = s;
    }
}