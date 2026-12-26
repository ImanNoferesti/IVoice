using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using UnityEngine.EventSystems;
using System.IO;
using UnityEngine.Networking;
using System;
using System.Diagnostics;



public class SceneManager : MonoBehaviour
{
    public GameObject[] scenes;
    AudioSource audioSource;

    public GameObject ReferenceTrainingSettingsObject;
    public GameObject ReferenceLoggerObject;
    
    TrainingSettingsUI trainingSettingsUI;
    VoiceSessionLogger logger;


    void OnEnable()
    {
        foreach (GameObject scene in scenes)
        {
            scene.SetActive(false); // Deactivate all scenes initially
        }

        trainingSettingsUI = ReferenceTrainingSettingsObject.GetComponent<TrainingSettingsUI>();
        logger = ReferenceLoggerObject.GetComponent<VoiceSessionLogger>();
    }

    void Start()
    {
        audioSource = GetComponent<AudioSource>();
        scenes[0].SetActive(true); // Load opening scene
        StartCoroutine(InitialWait());
    }

    IEnumerator InitialWait()
    {
        yield return new WaitForSeconds(2f);
        LoadCalibration();
    }

    public void LoadSessionSettings()
    {
        scenes[1].SetActive(false);
        scenes[2].SetActive(true); // Load session settings scene
    }

    public void LoadCalibration()
    {
        scenes[0].SetActive(false);
        scenes[1].SetActive(true); // Load calibration scene
    }

    public void LoadFeedback()
    {
        scenes[2].SetActive(false);

        if (trainingSettingsUI.modeDropdown.value == 1) // If the training mode is speech
        {
            logger.analyzer = scenes[6].GetComponent<RealTimeVoiceAnalyzer>();
            scenes[6].SetActive(true); // Activate speech analyzer
        }

        else if (trainingSettingsUI.modeDropdown.value == 0 && trainingSettingsUI.tglVoiceQuality.isOn)
        {
            logger.analyzer = scenes[5].GetComponent<RealTimeVoiceAnalyzer>();
            scenes[5].SetActive(true); // Activate voice quality analyzer
        }

        else if (trainingSettingsUI.modeDropdown.value == 0 && trainingSettingsUI.tglDuration.isOn)
        {
            logger.analyzer = scenes[3].GetComponent<RealTimeVoiceAnalyzer>();
            scenes[3].SetActive(true); // Activate duration analyzer
        }
        else if (trainingSettingsUI.modeDropdown.value == 0) // Basic mode
        {
            logger.analyzer = scenes[4].GetComponent<RealTimeVoiceAnalyzer>();
            scenes[4].SetActive(true); // Activate basic analyzer
        }
    }    


}
