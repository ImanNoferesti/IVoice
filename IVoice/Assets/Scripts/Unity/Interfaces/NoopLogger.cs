using UnityEngine;

[CreateAssetMenu(fileName="NoopLogger", menuName="IVoice/Logger (No-op)")]
public class NoopLogger : ScriptableObject, IRunLogger
{
    public void OnSnapshot(in RealTimeVoiceAnalyzer.FrameSnapshot snap) {}
    public void OnAlert(AlertDecision decision) {}
    public void OnRecordingStarted() {}
    public void OnRecordingStopped() {}
}
