using UnityEngine;

[CreateAssetMenu(fileName="DefaultFeedbackPresenter", menuName="IVoice/Feedback Presenter (Default)")]
public class DefaultFeedbackPresenter : ScriptableObject, IFeedbackPresenter
{
    // We bind these at runtime from the analyzer (keep them public to be set from code)
    [HideInInspector] public GameObject[] FeedbackScenes;
    [HideInInspector] public GameObject[] SpeechStopFeedback;
    [HideInInspector] public AudioSource Audio;
    [HideInInspector] public AudioClip[] Clips;

    public void HideAll(){
        if (FeedbackScenes!=null) foreach (var s in FeedbackScenes) if (s) s.SetActive(false);
    }
    public void ShowTooHigh(bool isPitch, bool speechMode){
        HideAll();
        if (!speechMode){
            if (isPitch) FeedbackScenes?[4]?.SetActive(true); else FeedbackScenes?[5]?.SetActive(true);
        } else {
            if (isPitch) FeedbackScenes?[2]?.SetActive(true); else FeedbackScenes?[3]?.SetActive(true);
            if (SpeechStopFeedback!=null){ SpeechStopFeedback[0]?.SetActive(false); SpeechStopFeedback[1]?.SetActive(false); }
        }
        Play(1);
    }
    public void ShowTooLow(bool isPitch, bool speechMode){
        HideAll();
        if (!speechMode){
            if (isPitch) FeedbackScenes?[2]?.SetActive(true); else FeedbackScenes?[3]?.SetActive(true);
        } else {
            if (isPitch) FeedbackScenes?[0]?.SetActive(true); else FeedbackScenes?[1]?.SetActive(true);
            if (SpeechStopFeedback!=null){ SpeechStopFeedback[0]?.SetActive(false); SpeechStopFeedback[1]?.SetActive(false); }
        }
        Play(0);
    }
    public void ShowPraise(bool speechMode){
        HideAll();
        if (!speechMode) FeedbackScenes?[1]?.SetActive(true);
        // (no audio for praise in your current flow)
    }
    public void OnEnterPause(){ /* optional */ }
    public void OnResumePause(){
        if (SpeechStopFeedback!=null){ SpeechStopFeedback[0]?.SetActive(true); SpeechStopFeedback[1]?.SetActive(true); }
    }
    private void Play(int idx){
        if (Audio==null || Clips==null) return;
        if (idx<0 || idx>=Clips.Length) return;
        Audio.clip = Clips[idx];
        Audio.Play();
    }
}
