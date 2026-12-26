using UnityEngine;
using UnityEngine.UI;
using System;
using System.Collections.Generic;

[RequireComponent(typeof(CanvasRenderer))]
[DisallowMultipleComponent]
public class UILineGraphSimple : Graphic
{
    [Header("Data Window")]
    public float timeWindowSeconds = 10f;
    public bool  autoY = false;
    public float yRange = 10f;
    public float autoPad = 1.5f;

    [Header("Style")]
    public float axisWidth = 2f;
    public Color axisColor = Color.white;
    public bool  drawGrid = true;
    public int   xTicks = 5;
    public int   yTicks = 5;
    public float gridWidth = 1f;
    public Color gridColor = new Color(1f,1f,1f,0.12f);
    public float lineWidth = 2f;
    public Color lineColor = new Color(0.2f,0.9f,0.4f,1f);  // bright green

    [Header("Target Band")]
    public bool  showTargetBand = false;
    public float targetMin = -2f;
    public float targetMax =  2f;
    public Color targetBandColor = new Color(0.2f, 0.8f, 0.2f, 0.15f);

    [Header("Spotlight Success")]
    [Tooltip("When enabled, draw in-band segments at full opacity and out-of-band segments as a ghosted line.")]
    public bool spotlightSuccess = true;
    [Range(0f, 1f)]
    [Tooltip("Alpha multiplier for out-of-band segments when spotlightSuccess is enabled.")]
    public float outOfBandAlpha = 0.70f;

    [Header("Secondary (Gold) Line")]
    [Tooltip("Enable drawing of the single horizontal gold line.")]
    public bool showSecondary = false;
    [Tooltip("Width of the gold line.")]
    public float secondLineWidth = 2f;
    [Tooltip("Color of the gold line (yellow/gold).")]
    public Color secondLineColor = new Color(1f, 0.84f, 0f, 1f); // gold

    // --------- internal ----------
    private readonly List<Vector2> _pts = new List<Vector2>(2048);
    private float _lastT0;
    private bool  _hasAny = false;
    private float _minSeen, _maxSeen;
    public event Action<float, bool> OnBandChanged; // (t0, nowInBand)
    public bool CurrentInBand { get; private set; } = false;
    private bool _haveBandState = false;

    // Secondary horizontal line state
    private bool _hasSecondary = false;
    private float _secondaryY = 0f;

    // ---- Extents change notifications (throttled) ----
    // (xStart, xEnd, yMin, yMax)
    public event Action<float,float,float,float> OnExtentsChanged;

    [Tooltip("Minimum seconds between extents change events.")]
    [SerializeField] private float extentsEventMinInterval = 0.15f;
    [Tooltip("Minimum delta to consider xStart/xEnd changed.")]
    [SerializeField] private float xDeltaEpsilon = 0.05f;
    [Tooltip("Minimum delta to consider yMin/yMax changed.")]
    [SerializeField] private float yDeltaEpsilon = 0.05f;

    private float _lastEvtTime = -999f;
    private bool  _haveLastExtents = false;
    private float _lx0, _lx1, _ly0, _ly1;

    /// Set/enable the shaded target band (in data units).
    public void SetTargetBand(float min, float max, Color color, bool enabled = true)
    {
        if (min > max) { float t = min; min = max; max = t; }  // normalize
        targetMin = min; targetMax = max; targetBandColor = color; showTargetBand = enabled;
        SetVerticesDirty();
    }

    /// Current graph extents based on time window and autoY/manual settings.
    /// xStart/xEnd are voiced-time seconds; yMin/yMax are in data units of the series.
    public void GetExtents(out float xStart, out float xEnd, out float yMin, out float yMax)
    {
        float span = Mathf.Max(0.1f, timeWindowSeconds);
        xEnd = _hasAny ? Mathf.Max(0f, _lastT0) : span;
        xStart = Mathf.Max(0f, xEnd - span);

        if (autoY && _hasAny)
        {
            float lo = _minSeen, hi = _maxSeen;

            // Keep the target band in view if enabled
            if (showTargetBand)
            {
                if (targetMin < lo) lo = targetMin;
                if (targetMax > hi) hi = targetMax;
            }

            // pad and guard degenerate ranges
            float padLo = Mathf.Floor((lo - autoPad) * 10f) / 10f;
            float padHi = Mathf.Ceil ((hi + autoPad) * 10f) / 10f;
            if (Mathf.Approximately(padLo, padHi)) { padLo -= 1f; padHi += 1f; }

            yMin = padLo; yMax = padHi;
        }
        else
        {
            yMin = -yRange; yMax = +yRange;
        }
    }

    /// Enable/disable the gold horizontal line.
    public void SetSecondaryEnabled(bool on)
    {
        showSecondary = on;
        if (!on) _hasSecondary = false;
        SetVerticesDirty();
    }

    /// Set the Y value (in data units) for the gold horizontal line and mark for redraw.
    public void SetSecondaryHorizontal(float yVal)
    {
        _secondaryY = yVal;
        _hasSecondary = true;
        SetVerticesDirty();
    }

    /// Push one new data sample (t0 in seconds, value in data units). Maintains a sliding window by time.
    public void AddSample(float t0, float value)
    {
        _pts.Add(new Vector2(t0, value));
        _lastT0 = t0;

        float cutoff = t0 - Mathf.Max(0.1f, timeWindowSeconds);
        int rm = 0;
        while (rm < _pts.Count && _pts[rm].x < cutoff) rm++;
        if (rm > 0) _pts.RemoveRange(0, rm);

        if (!_hasAny) { _minSeen = value; _maxSeen = value; _hasAny = true; }
        else { if (value < _minSeen) _minSeen = value; if (value > _maxSeen) _maxSeen = value; }

        // +++ NEW: compute in-band and fire event on change +++
        if (showTargetBand)
        {
            float lo = Mathf.Min(targetMin, targetMax);
            float hi = Mathf.Max(targetMin, targetMax);
            bool inBand = (value >= lo && value <= hi);

            if (!_haveBandState || inBand != CurrentInBand)
            {
                CurrentInBand = inBand;
                _haveBandState = true;
                OnBandChanged?.Invoke(_lastT0, inBand);
            }
        }
        
        MaybeEmitExtentsChanged();
        SetVerticesDirty();
    }

    protected override void OnEnable()
    {
        base.OnEnable();
        // Emit once so labels initialize correctly when root activates
        MaybeEmitExtentsChanged(force:true);
    }

#if UNITY_EDITOR
    protected override void OnValidate()
    {
        base.OnValidate();
        // If designer tweaks window/autoY in inspector, push an update
        MaybeEmitExtentsChanged(force:true);
    }
#endif

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        var rc = rectTransform.rect;
        Vector2 origin = new Vector2(rc.xMin, rc.yMin);
        float W = rc.width, H = rc.height;

        GetExtents(out float xStart, out float xEnd, out float yMin, out float yMax);
        float xSpan = Mathf.Max(0.001f, xEnd - xStart);

        // Target band
        if (showTargetBand)
        {
            // Ensure the band is ordered before clamping to yMin/yMax
            float tMin = Mathf.Min(targetMin, targetMax);
            float tMax = Mathf.Max(targetMin, targetMax);

            float lo = Mathf.Max(tMin, yMin);
            float hi = Mathf.Min(tMax, yMax);

            if (hi > lo + 1e-6f)
            {
                float y0 = Mathf.InverseLerp(yMin, yMax, lo) * H;
                float y1 = Mathf.InverseLerp(yMin, yMax, hi) * H;
                AddFilledQuad(vh, new Rect(rc.xMin, rc.yMin + y0, W, y1 - y0), targetBandColor);
            }
        }

        // Grid
        if (drawGrid)
        {
            int nx = Mathf.Max(1, xTicks);
            for (int i = 0; i <= nx; i++)
            {
                float x = Mathf.Lerp(0f, W, i / (float)nx);
                AddLine(vh, origin + new Vector2(x, 0f), origin + new Vector2(x, H), gridWidth, gridColor);
            }
            int ny = Mathf.Max(1, yTicks);
            for (int j = 0; j <= ny; j++)
            {
                float y = Mathf.Lerp(0f, H, j / (float)ny);
                AddLine(vh, origin + new Vector2(0f, y), origin + new Vector2(W, y), gridWidth, gridColor);
            }
        }

        // Axes
        AddLine(vh, origin + new Vector2(0f, 0f), origin + new Vector2(W, 0f), axisWidth, axisColor);
        AddLine(vh, origin + new Vector2(0f, 0f), origin + new Vector2(0f, H), axisWidth, axisColor);

        // Primary polyline with spotlighting
        if (_pts.Count >= 2)
        {
            Color bright = lineColor;
            Color ghost  = new Color(lineColor.r, lineColor.g, lineColor.b, lineColor.a * Mathf.Clamp01(outOfBandAlpha));

            // Helper to map data point -> UI space
            Vector2 Map(Vector2 pt)
            {
                float nx = (_pts.Count > 1) ? (pt.x - xStart) / xSpan : 0f;
                float ny = Mathf.InverseLerp(yMin, yMax, pt.y);
                return origin + new Vector2(nx * W, ny * H);
            }

            bool ShouldSpotlight(float yVal)
            {
                if (!spotlightSuccess || !showTargetBand) return true; // draw full bright
                float mn = Mathf.Min(targetMin, targetMax);
                float mx = Mathf.Max(targetMin, targetMax);
                return (yVal >= mn && yVal <= mx);
            }

            // Draw each segment (i-1 -> i), splitting at band boundaries if needed
            for (int i = 1; i < _pts.Count; i++)
            {
                Vector2 a = _pts[i - 1];
                Vector2 b = _pts[i];
                if (b.x <= xStart) continue; // completely left of the window

                // clamp X to the window to avoid long segments from far left
                // (optional; harmless if left as-is)

                bool aIn = ShouldSpotlight(a.y);
                bool bIn = ShouldSpotlight(b.y);

                // Map to screen once
                Vector2 A = Map(a);
                Vector2 B = Map(b);

                // If spotlighting disabled or no band: draw single bright segment
                if (!spotlightSuccess || !showTargetBand)
                {
                    AddLine(vh, A, B, lineWidth, bright);
                    continue;
                }

                float y0 = a.y, y1 = b.y;
                float dy = (y1 - y0);

                // Utility to lerp in screen space by t in [0,1]
                Vector2 LerpScreen(float t) => new Vector2(Mathf.Lerp(A.x, B.x, t), Mathf.Lerp(A.y, B.y, t));

                // Gather crossings with targetMin/Max (in data space)
                List<float> tCuts = null;
                if (Mathf.Abs(dy) > 1e-6f)
                {
                    float mn = Mathf.Min(targetMin, targetMax);
                    float mx = Mathf.Max(targetMin, targetMax);

                    float t1 = (mn - y0) / dy;
                    float t2 = (mx - y0) / dy;

                    // Keep those inside segment
                    if (t1 > 0f && t1 < 1f) { if (tCuts == null) tCuts = new List<float>(2); tCuts.Add(t1); }
                    if (t2 > 0f && t2 < 1f) { if (tCuts == null) tCuts = new List<float>(2); tCuts.Add(t2); }

                    if (tCuts != null && tCuts.Count > 1)
                        tCuts.Sort();
                }

                // Helper to draw subsegment from t0->t1 with right color based on midpoint classification
                void DrawSpan(float t0, float t1)
                {
                    if (t1 <= t0) return;
                    float tm = 0.5f * (t0 + t1);
                    float yMid = y0 + tm * dy;
                    bool midIn = ShouldSpotlight(yMid);
                    Vector2 P0 = (t0 <= 0f) ? A : LerpScreen(t0);
                    Vector2 P1 = (t1 >= 1f) ? B : LerpScreen(t1);
                    AddLine(vh, P0, P1, lineWidth, midIn ? bright : ghost);
                }

                if (tCuts == null || tCuts.Count == 0)
                {
                    // Entire segment is either fully in or fully out
                    AddLine(vh, A, B, lineWidth, (aIn && bIn) ? bright : ghost);
                }
                else if (tCuts.Count == 1)
                {
                    // One crossing: split into two
                    float tX = tCuts[0];
                    DrawSpan(0f, tX);
                    DrawSpan(tX, 1f);
                }
                else // two crossings: out -> in -> out  (or in -> out -> in for degenerate slants)
                {
                    float tA = tCuts[0];
                    float tB = tCuts[1];
                    DrawSpan(0f, tA);
                    DrawSpan(tA, tB);
                    DrawSpan(tB, 1f);
                }
            }
        }

        // Secondary horizontal (gold) line
        if (showSecondary && _hasSecondary)
        {
            float ny = Mathf.InverseLerp(yMin, yMax, _secondaryY);
            Vector2 a = origin + new Vector2(0f, ny * H);
            Vector2 b = origin + new Vector2(W,  ny * H);
            AddLine(vh, a, b, secondLineWidth, secondLineColor);
        }
    }

    private void MaybeEmitExtentsChanged(bool force = false)
    {
        if (OnExtentsChanged == null) return;

        GetExtents(out float x0, out float x1, out float y0, out float y1);

        bool changed =
            force ||
            !_haveLastExtents ||
            Mathf.Abs(x0 - _lx0) > xDeltaEpsilon ||
            Mathf.Abs(x1 - _lx1) > xDeltaEpsilon ||
            Mathf.Abs(y0 - _ly0) > yDeltaEpsilon ||
            Mathf.Abs(y1 - _ly1) > yDeltaEpsilon;

        float now = Time.unscaledTime;
        if (changed && (now - _lastEvtTime) >= extentsEventMinInterval)
        {
            _haveLastExtents = true;
            _lx0 = x0; _lx1 = x1; _ly0 = y0; _ly1 = y1;
            _lastEvtTime = now;
            OnExtentsChanged?.Invoke(x0, x1, y0, y1);
        }
    }

    private void AddLine(VertexHelper vh, Vector2 a, Vector2 b, float thick, Color col)
    {
        Vector2 d = (b - a); float L = d.magnitude; if (L < 0.0001f) return;
        d /= L;
        Vector2 n = new Vector2(-d.y, d.x) * (thick * 0.5f);
        int start = vh.currentVertCount;
        var c = col * color;

        UIVertex v = UIVertex.simpleVert; v.color = c;
        v.position = a - n; vh.AddVert(v);
        v.position = a + n; vh.AddVert(v);
        v.position = b + n; vh.AddVert(v);
        v.position = b - n; vh.AddVert(v);

        vh.AddTriangle(start+0, start+1, start+2);
        vh.AddTriangle(start+0, start+2, start+3);
    }

    private void AddFilledQuad(VertexHelper vh, Rect r, Color col)
    {
        var c = col * color;
        int start = vh.currentVertCount;
        UIVertex v = UIVertex.simpleVert; v.color = c;

        v.position = new Vector2(r.xMin, r.yMin); vh.AddVert(v);
        v.position = new Vector2(r.xMin, r.yMax); vh.AddVert(v);
        v.position = new Vector2(r.xMax, r.yMax); vh.AddVert(v);
        v.position = new Vector2(r.xMax, r.yMin); vh.AddVert(v);

        vh.AddTriangle(start+0, start+1, start+2);
        vh.AddTriangle(start+0, start+2, start+3);
    }
}
