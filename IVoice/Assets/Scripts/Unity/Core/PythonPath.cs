using UnityEngine;
using System;

public class PythonPath : MonoBehaviour
{
    public string[] PythonPaths;
    public int SelectedPathIndex = 0;
    [HideInInspector] public string pythonPath;

    void OnEnable()
    {
        pythonPath = PythonPaths[SelectedPathIndex];
    }

}



