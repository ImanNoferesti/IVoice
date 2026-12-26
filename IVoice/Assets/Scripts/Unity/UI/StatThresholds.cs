using Mono.Cecil.Cil;
using UnityEngine;
using static StatRing;

[CreateAssetMenu(fileName = "QualityThresholds", menuName = "Voice/QualityThresholds", order = 10)]
public class StatThresholds : ScriptableObject
{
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
    public ThresholdSet voicedCPP = new ThresholdSet
    {
        direction = MetricDirection.HigherIsBetter,
        red = 6.5f,
        green = 9.0f,
        hysteresisFrac = 0.10f
    };
    public ThresholdSet voicedCPPS = new ThresholdSet
    {
        direction = MetricDirection.HigherIsBetter,
        red = 2f,
        green = 4f,
        hysteresisFrac = 0.10f
    };
    public ThresholdSet voicedHNR = new ThresholdSet
    {
        direction = MetricDirection.HigherIsBetter,
        red = 10f,
        green = 15f,
        hysteresisFrac = 0.10f
    };
    public ThresholdSet voicedJitterPct = new ThresholdSet
    {
        direction = MetricDirection.LowerIsBetter,
        red = 3.0f,   // >3% red
        green = 1.5f, // ≤1.5% green
        hysteresisFrac = 0.10f
    };
    public ThresholdSet voicedShimmerPct = new ThresholdSet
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

    
}
