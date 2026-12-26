using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class Calibration : MonoBehaviour
{
    public GameObject[] calibrationPanels;
    private bool counterActive = false;
    private float counter = 5;
    private int currentPanelIndex = -1;
    private VoiceCalibration voiceCalibration;
    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        voiceCalibration = GetComponent<VoiceCalibration>();
    }

    // Update is called once per frame
    void Update()
    {
        if (counterActive)
        {
            counter -= Time.deltaTime;

            TextUpdater(currentPanelIndex);

            if (counter <= 0)
            {
                counterActive = false;
                counter = 5;

            }
        }
        else
        {
            RecordStopper(currentPanelIndex);
        }
    }

    public void RecordAndActivateCounter(int index)
    {

        counterActive = true;
        currentPanelIndex = index;

        if (counterActive)
        {
            voiceCalibration.AnalysisComplete = false;

            // Activate the counter text and animation for the selected calibration panel
            calibrationPanels[index].transform.GetChild(1).gameObject.SetActive(true);
            calibrationPanels[index].transform.GetChild(2).gameObject.SetActive(true);
            calibrationPanels[index].transform.GetChild(4).gameObject.SetActive(false);

            // Deactivate the button to prevent multiple clicks during analysis
            calibrationPanels[index].transform.GetChild(3).GetComponent<Button>().interactable = false;


            // Start recording based on the selected panel
            if (index == 0)
            {
                voiceCalibration.StartRecording("background");
            }
            else if (index == 1)
            {
                voiceCalibration.StartRecording("sustained");
            }
            else if (index == 2)
            {
                voiceCalibration.StartRecording("sentence");
            }
        }

    }

    void TextUpdater(int index)
    {
        var text = calibrationPanels[index].transform.GetChild(2).GetComponent<TMP_Text>();
        text.color = Color.white;
        text.fontStyle = FontStyles.Bold;
        text.text = Mathf.Ceil(counter).ToString();
    }

    void RecordStopper(int index)
    {
        if (index == -1) return;

        // Deactivate the counter text and animation for the selected calibration panel
        calibrationPanels[index].transform.GetChild(1).gameObject.SetActive(false);

        // Deactivate the button to prevent multiple clicks during analysis
        calibrationPanels[index].transform.GetChild(3).GetComponent<Button>().interactable = false;

        var text = calibrationPanels[index].transform.GetChild(2).GetComponent<TMP_Text>();
        text.fontStyle = FontStyles.Normal;
        text.color = Color.yellow;
        text.text = "Analyzing the recording...";

        // Stop recording and analyze based on the selected panel
        int position = Microphone.GetPosition(voiceCalibration.MicrophoneDevice);
        if (voiceCalibration.Recording != null && position > 0)
        {
            voiceCalibration.StopRecordingAndAnalyze();
        }

        if (voiceCalibration.AnalysisComplete)
        {
            calibrationPanels[index].transform.GetChild(4).gameObject.SetActive(true);
            text.text = "Analysis is complete! You may proceed.";
            currentPanelIndex = -1;

            // Reactivate the button after analysis is complete
            calibrationPanels[index].transform.GetChild(3).GetComponent<Button>().interactable = true;
            calibrationPanels[index].transform.GetChild(3).GetChild(0).GetComponent<TMP_Text>().text = "Re-record";
        }

    }

    public void DisplayPanel(int index)
    {
        foreach (GameObject panel in calibrationPanels)
        {
            panel.SetActive(false);
        }
        
        calibrationPanels[index].SetActive(true);
    }
}
