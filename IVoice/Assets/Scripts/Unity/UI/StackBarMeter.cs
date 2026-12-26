using System.Collections.Generic;
using TMPro;
using UnityEngine;

[ExecuteAlways]
public class StackBarMeter : MonoBehaviour
{
    public enum Metric { RelativePitchHz, RelativeLoudnessDb }

    [Header("Bar Layout")]
    [Range(3, 40)] public int barCubes = 10;
    [Range(0, 10)] public int headroomCubes = 2;
    public Vector3 cubeSize = new Vector3(0.25f, 0.15f, 0.25f);
    public float cubeGap = 0.03f;
    public bool centerOnPivot = true;

    [Header("Range & Mode")]
    public Metric metric = Metric.RelativePitchHz;
    public float minValue = -200f;
    public float maxValue =  200f;
    public bool clampToRange = true;

    [Header("Materials (URP-friendly)")]
    public Material baseMaterial;      // optional: assign URP/Lit material
    public Material activeMaterial;    // optional
    public Material overshootMaterial; // optional

    [Header("Fallback Colors (used if materials not assigned)")]
    public Color baseColor = new Color(0.15f, 0.15f, 0.18f, 1f);
    public Color activeColor = new Color(0.20f, 0.75f, 1.00f, 1f);
    public Color overshootColor = new Color(1.00f, 0.35f, 0.35f, 1f);

    [Header("Labels")]
    public TMP_FontAsset labelFont;
    public float labelScale = 0.008f;
    public float tickOffset = 0.18f;
    public float liveLabelOffset = 0.25f;
    public string pitchUnit = "Hz";
    public string loudUnit = "dB";

    [Header("Smoothing (display only)")]
    [Range(0f, 0.95f)] public float lerpFactor = 0.3f;

    // runtime
    private Transform _barRoot, _tickRoot, _labelRoot;
    private readonly List<MeshRenderer> _cubeMRs = new();
    private TMP_Text _liveLabel;
    private float _smoothedValue = 0f;

    // cached inspector values to detect structural changes
    int _c_barCubes, _c_headroom;
    Vector3 _c_cubeSize;
    float _c_cubeGap;
    bool _c_centerOnPivot;

    // queued rebuild flag (prevents DestroyImmediate in forbidden callbacks)
    private bool _rebuildQueued;

    void Awake()
    {
        EnsureRoots();
        EnsureMaterials();
        QueueRebuild();
    }

    void OnEnable()
    {
        EnsureRoots();
        EnsureMaterials();
        QueueRebuild();
    }

    // DO NOT rebuild here; just queue it. Unity may call OnValidate in unsafe contexts.
    void OnValidate()
    {
        EnsureMaterials();
        QueueRebuild();
    }

    void Update()
    {
        // Run queued rebuild on a safe frame
        if (_rebuildQueued)
        {
            _rebuildQueued = false;
            BuildOrResizeBar();
            UpdateTickLabels();
            UpdateLiveLabel(0f, true);
        }

        // Detect structural changes (play & edit)
        if (HasStructuralChanges())
        {
            CacheStructural();
            QueueRebuild();
        }
    }

    // -------- Public API --------
    public void SetMode(Metric m)
    {
        metric = m;
        UpdateTickLabels();
        UpdateLiveLabel(0f, true);
    }

    public void SetRange(float min, float max)
    {
        minValue = min; maxValue = max;
        UpdateTickLabels();
    }

    public void SetHeadroom(int extraCubes)
    {
        headroomCubes = Mathf.Max(0, extraCubes);
        QueueRebuild();
    }

    // Call on each new instantaneous value (e.g., every 30–45ms)
    public void UpdateInstant(float value, bool force = false)
    {
        _smoothedValue = force ? value
            : Mathf.Lerp(_smoothedValue, value, 1f - Mathf.Pow(1f - lerpFactor, Time.deltaTime * 60f));

        Colorize(_smoothedValue);
        UpdateLiveLabel(_smoothedValue, force);
    }

    // -------- Internals --------
    void EnsureMaterials()
    {
        // If user didn’t assign materials, create simple URP/Lit ones so we don’t get magenta.
        var urpLit = Shader.Find("Universal Render Pipeline/Lit");
        var fallback = Shader.Find("Sprites/Default");

        if (baseMaterial == null)
        {
            baseMaterial = new Material(urpLit != null ? urpLit : fallback);
            baseMaterial.color = baseColor;
            baseMaterial.name = "SB_Base (auto)";
        }
        if (activeMaterial == null)
        {
            activeMaterial = new Material(urpLit != null ? urpLit : fallback);
            activeMaterial.color = activeColor;
            activeMaterial.name = "SB_Active (auto)";
        }
        if (overshootMaterial == null)
        {
            overshootMaterial = new Material(urpLit != null ? urpLit : fallback);
            overshootMaterial.color = overshootColor;
            overshootMaterial.name = "SB_Overshoot (auto)";
        }
    }

    void EnsureRoots()
    {
        _barRoot = GetOrCreate("BarRoot");
        _tickRoot = GetOrCreate("TickRoot");
        _labelRoot = GetOrCreate("LabelRoot");
    }

    Transform GetOrCreate(string name)
    {
        var t = transform.Find(name);
        if (t == null)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            t = go.transform;
        }
        return t;
    }

    void QueueRebuild() => _rebuildQueued = true;

    bool HasStructuralChanges()
    {
        return _c_barCubes != barCubes ||
               _c_headroom != headroomCubes ||
               _c_cubeSize != cubeSize ||
               !Mathf.Approximately(_c_cubeGap, cubeGap) ||
               _c_centerOnPivot != centerOnPivot;
    }

    void CacheStructural()
    {
        _c_barCubes = barCubes;
        _c_headroom = headroomCubes;
        _c_cubeSize = cubeSize;
        _c_cubeGap = cubeGap;
        _c_centerOnPivot = centerOnPivot;
    }

    void BuildOrResizeBar()
    {
        if (barCubes < 1) barCubes = 1;

        // Clear old cubes & labels safely (not in OnValidate)
        SafeClearChildren(_barRoot);
        SafeClearChildren(_tickRoot);
        SafeClearChildren(_labelRoot);
        _cubeMRs.Clear();

        // Live label
        _liveLabel = CreateTMP(_labelRoot, "0.0", Vector3.zero, labelScale);
        _liveLabel.alignment = TextAlignmentOptions.Center;
        _liveLabel.rectTransform.pivot = new Vector2(0.5f, 1f);

        // Build cubes
        int totalCubes = barCubes + headroomCubes;
        float stepY = cubeSize.y + cubeGap;
        float totalHeight = totalCubes * stepY - cubeGap;

        for (int i = 0; i < totalCubes; i++)
        {
            Vector3 localPos = new Vector3(0f, i * stepY, 0f);
            if (centerOnPivot) localPos.y -= (totalHeight - cubeSize.y) * 0.5f;

            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = $"Cube_{i}";
            cube.transform.SetParent(_barRoot, false);
            cube.transform.localPosition = localPos;
            cube.transform.localScale = cubeSize;

            var collider = cube.GetComponent<Collider>();
            if (collider) SafeDestroy(collider.gameObject.GetComponent<Collider>());

            var mr = cube.GetComponent<MeshRenderer>();
            mr.sharedMaterial = baseMaterial;
            _cubeMRs.Add(mr);
        }

        // Position live label under bar
        var bottomY = centerOnPivot ? -(totalHeight - cubeSize.y) * 0.5f : 0f;
        _liveLabel.transform.localPosition = new Vector3(0f, bottomY - liveLabelOffset, 0f);
    }

    void UpdateTickLabels()
    {
        SafeClearChildren(_tickRoot);

        int totalCubes = barCubes + headroomCubes;
        float stepY = cubeSize.y + cubeGap;
        float totalHeight = totalCubes * stepY - cubeGap;
        string unit = (metric == Metric.RelativePitchHz) ? pitchUnit : loudUnit;

        for (int i = 0; i <= barCubes; i++)
        {
            float norm = i / (float)barCubes;  // 0..1
            float value = Mathf.Lerp(minValue, maxValue, norm);

            Vector3 yPos = new Vector3(
                (cubeSize.x * 0.5f) + tickOffset,
                (centerOnPivot ? -(totalHeight - cubeSize.y) * 0.5f : 0f) + i * stepY,
                0f
            );

            var txt = CreateTMP(_tickRoot, value.ToString("F1"), yPos, labelScale);
            txt.alignment = TextAlignmentOptions.MidlineLeft;
            txt.text = value.ToString("F1");
            if (i == barCubes) txt.text += $" {unit}";
        }
    }

    void Colorize(float value)
    {
        if (_cubeMRs.Count == 0) return;

        float t = Mathf.InverseLerp(minValue, maxValue, value);
        float exactLevel = t * barCubes;
        int lit = Mathf.FloorToInt(exactLevel);

        // reset to base
        for (int i = 0; i < _cubeMRs.Count; i++)
            _cubeMRs[i].sharedMaterial = baseMaterial;

        // in-range lighting
        for (int i = 0; i < Mathf.Clamp(lit, 0, barCubes); i++)
            _cubeMRs[i].sharedMaterial = activeMaterial;

        // partial blend (optional look)
        if (lit >= 0 && lit < barCubes)
        {
            // simple approach: mark the next one active as well when fraction > 0.5
            float frac = exactLevel - lit;
            if (frac > 0.5f) _cubeMRs[lit].sharedMaterial = activeMaterial;
        }

        // overshoot
        if (t > 1f && headroomCubes > 0)
        {
            int over = Mathf.Clamp(Mathf.CeilToInt((t - 1f) * headroomCubes), 0, headroomCubes);
            for (int i = 0; i < over; i++)
            {
                int idx = barCubes + i;
                if (idx >= 0 && idx < _cubeMRs.Count)
                    _cubeMRs[idx].sharedMaterial = overshootMaterial;
            }
            if (!clampToRange && barCubes < _cubeMRs.Count && over == 0)
                _cubeMRs[barCubes].sharedMaterial = overshootMaterial;
        }

        // undershoot (optional): tint bottom cube
        if (t < 0f && _cubeMRs.Count > 0)
            _cubeMRs[0].sharedMaterial = overshootMaterial;
    }

    TMP_Text CreateTMP(Transform parent, string text, Vector3 localPos, float scale)
    {
        var go = new GameObject("Label");
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;

        var tmp = go.AddComponent<TextMeshPro>();
        tmp.enableAutoSizing = true;
        tmp.fontSizeMin = 1;
        tmp.fontSizeMax = 500;
        tmp.text = text;
        tmp.color = Color.white;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.rectTransform.sizeDelta = new Vector2(2f, 0.5f);
        go.transform.localScale = Vector3.one * scale;
        if (labelFont) tmp.font = labelFont;
        return tmp;
    }

    void UpdateLiveLabel(float value, bool force)
    {
        if (_liveLabel == null) return;
        string unit = (metric == Metric.RelativePitchHz) ? pitchUnit : loudUnit;
        _liveLabel.text = $"{value:+0.0;-0.0} {unit}";
    }

    void SafeClearChildren(Transform root)
    {
        if (root == null) return;
        for (int i = root.childCount - 1; i >= 0; --i)
            SafeDestroy(root.GetChild(i).gameObject);
    }

    void SafeDestroy(Object obj)
    {
        if (obj == null) return;
        if (Application.isPlaying) Destroy(obj);
        else DestroyImmediate(obj);
    }
}
