using UnityEngine;
using TMPro;

[DisallowMultipleComponent]
public class GraphAxisLabels : MonoBehaviour
{
    [Header("Refs")]
    public UILineGraphSimple graph;
    public TextMeshProUGUI labelPrefab;
    public RectTransform xLabelLayer;
    public RectTransform yLabelLayer;

    [Header("Ticks")]
    public int xTicks = 5;
    public int yTicks = 5;

    [Header("Formatting")]
    public string xSuffix = "s";
    public int    xDecimals = 1;
    public int    yDecimals = 1;

    [Header("Dynamic Follow")]
    public bool followXAxis = true;
    public bool followYAxis = true;

    [Header("Position Offsets")]
    public float xLabelYOffset = -6f;            // pixels
    public float yLabelXOffset = -8f;            // pixels

    [Header("Pivots")]
    public Vector2 xLabelPivot = new Vector2(0.5f, 1f);
    public Vector2 yLabelPivot = new Vector2(1f, 0.5f);

    private TextMeshProUGUI[] _x;
    private TextMeshProUGUI[] _y;
    private bool _builtOnce = false;

    // cached extents so we can freeze one axis if requested
    private float _xStart, _xEnd, _yMin, _yMax;

    private void Reset()
    {
        graph = GetComponent<UILineGraphSimple>();
    }

    private void OnEnable()
    {
        SafeBuildAndPlace();
        if (graph != null)
        {
            graph.OnExtentsChanged += HandleExtentsChanged;
            graph.GetExtents(out _xStart, out _xEnd, out _yMin, out _yMax);
            UpdateNumbers(_xStart, _xEnd, _yMin, _yMax);
        }
    }

    private void OnDisable()
    {
        if (graph != null) graph.OnExtentsChanged -= HandleExtentsChanged;
    }

    private void HandleExtentsChanged(float xStart, float xEnd, float yMin, float yMax)
    {
        // Respect follow flags
        if (!followXAxis) { xStart = _xStart; xEnd = _xEnd; } else { _xStart = xStart; _xEnd = xEnd; }
        if (!followYAxis) { yMin = _yMin; yMax = _yMax; } else { _yMin = yMin; _yMax = yMax; }

        UpdateNumbers(xStart, xEnd, yMin, yMax);
    }

    public void RefreshFromGraphWindow()
    {
        if (graph == null) return;
        graph.GetExtents(out _xStart, out _xEnd, out _yMin, out _yMax);
        UpdateNumbers(_xStart, _xEnd, _yMin, _yMax);
    }

    public void UpdateNumbers(float xStart, float xEnd, float yMin, float yMax)
    {
        if (_x == null || _y == null) return;

        int nx = _x.Length - 1;
        int ny = _y.Length - 1;

        float xSpan = Mathf.Max(0.001f, xEnd - xStart);

        for (int i = 0; i <= nx; i++)
        {
            float t = xStart + (i / (float)nx) * xSpan;
            _x[i].text = t.ToString($"0.{new string('0', Mathf.Max(0, xDecimals))}") + xSuffix;
        }
        for (int j = 0; j <= ny; j++)
        {
            float v = Mathf.Lerp(yMin, yMax, j / (float)ny);
            _y[j].text = v.ToString($"0.{new string('0', Mathf.Max(0, yDecimals))}");
        }
    }

    private void SafeBuildAndPlace()
    {
        if (graph == null || labelPrefab == null || xLabelLayer == null || yLabelLayer == null)
        {
            Debug.LogError("[GraphAxisLabels] Missing references.");
            return;
        }

        ClearChildren(xLabelLayer);
        ClearChildren(yLabelLayer);

        int nx = Mathf.Max(1, xTicks);
        int ny = Mathf.Max(1, yTicks);

        _x = new TextMeshProUGUI[nx + 1];
        _y = new TextMeshProUGUI[ny + 1];

        for (int i = 0; i <= nx; i++)
        {
            var tm = Instantiate(labelPrefab, xLabelLayer);
            tm.name = $"XTick_{i}";
            tm.raycastTarget = false;
            _x[i] = tm;
        }
        for (int j = 0; j <= ny; j++)
        {
            var tm = Instantiate(labelPrefab, yLabelLayer);
            tm.name = $"YTick_{j}";
            tm.raycastTarget = false;
            _y[j] = tm;
        }

        PlaceExistingLabels();
        _builtOnce = true;
    }

    private void PlaceExistingLabels()
    {
        if (graph == null) return;
        var rc = (RectTransform)graph.transform;
        float W = rc.rect.width;
        float H = rc.rect.height;

        int nx = Mathf.Max(1, xTicks);
        for (int i = 0; i < _x.Length; i++)
        {
            float x = Mathf.Lerp(0f, W, i / (float)nx);
            var r = _x[i].rectTransform;
            r.anchorMin = r.anchorMax = new Vector2(0f, 0f);
            r.pivot = xLabelPivot;
            r.anchoredPosition = new Vector2(x, xLabelYOffset);
        }

        int ny = Mathf.Max(1, yTicks);
        for (int j = 0; j < _y.Length; j++)
        {
            float y = Mathf.Lerp(0f, H, j / (float)ny);
            var r = _y[j].rectTransform;
            r.anchorMin = r.anchorMax = new Vector2(0f, 0f);
            r.pivot = yLabelPivot;
            r.anchoredPosition = new Vector2(yLabelXOffset, y);
        }
    }

    private void ClearChildren(RectTransform layer)
    {
        for (int i = layer.childCount - 1; i >= 0; i--)
        {
            var ch = layer.GetChild(i);
            if (Application.isPlaying) Destroy(ch.gameObject);
            else DestroyImmediate(ch.gameObject);
        }
    }

    private void OnRectTransformDimensionsChange()
    {
        if (_builtOnce) PlaceExistingLabels();
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        if (_builtOnce) PlaceExistingLabels();
    }
#endif
}
