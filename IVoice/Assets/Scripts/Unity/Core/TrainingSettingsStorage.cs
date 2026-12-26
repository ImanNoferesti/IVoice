using UnityEngine;
using System.IO;
using System.Text;

public static class TrainingSettingsStorage
{
    // Where to store
    public static string GetDefaultPath()
    {
        return Path.Combine(Application.dataPath, "TrainingJSON/training_settings.json");
    }

    public static void Save(TrainingSettingsDTO dto, string path = null)
    {
        if (string.IsNullOrEmpty(path)) path = GetDefaultPath();
        dto.savedAtIsoUtc = System.DateTime.UtcNow.ToString("o");

        string json = JsonUtility.ToJson(dto, prettyPrint: true);
        File.WriteAllText(path, json, Encoding.UTF8);
        Debug.Log($"[TrainingSettingsStorage] Saved: {path}\n{json}");
    }

    public static TrainingSettingsDTO Load(string path = null)
    {
        if (string.IsNullOrEmpty(path)) path = GetDefaultPath();
        if (!File.Exists(path))
        {
            Debug.LogWarning($"[TrainingSettingsStorage] No file at: {path}");
            return null;
        }

        string json = File.ReadAllText(path, Encoding.UTF8);
        var dto = JsonUtility.FromJson<TrainingSettingsDTO>(json);
        Debug.Log($"[TrainingSettingsStorage] Loaded: {path}\n{json}");
        return dto;
    }
}
