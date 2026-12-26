using UnityEngine;
using System.Collections;
using System.IO;

public static class MicrophoneRecorder
{
    // Coroutine to record audio for a set duration and save as WAV
    public static IEnumerator RecordToFile(string filePath, int recordSeconds, int sampleRate = 44100)
    {
        if (Microphone.devices.Length == 0)
        {
            Debug.LogError("No microphone detected!");
            yield break;
        }

        string micName = Microphone.devices[0];
        Debug.Log("Recording from: " + micName);

        AudioClip clip = Microphone.Start(micName, false, recordSeconds, sampleRate);
        while (Microphone.GetPosition(micName) <= 0)
            yield return null;

        yield return new WaitForSeconds(recordSeconds);

        Microphone.End(micName);

        SaveWav(filePath, clip);
        Debug.Log("Recording saved to: " + filePath);
    }

    private static void SaveWav(string filePath, AudioClip clip)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath));
        using (var fileStream = new FileStream(filePath, FileMode.Create))
        {
            var samples = new float[clip.samples * clip.channels];
            clip.GetData(samples, 0);

            byte[] wavData = ConvertAudioClipToWav(samples, clip.channels, clip.frequency);
            fileStream.Write(wavData, 0, wavData.Length);
        }
    }

    private static byte[] ConvertAudioClipToWav(float[] samples, int channels, int sampleRate)
    {
        int sampleCount = samples.Length;
        int byteCount = sampleCount * 2; // 16-bit audio

        using (MemoryStream stream = new MemoryStream())
        {
            // RIFF header
            WriteString(stream, "RIFF");
            WriteInt(stream, 36 + byteCount);
            WriteString(stream, "WAVE");

            // fmt chunk
            WriteString(stream, "fmt ");
            WriteInt(stream, 16);
            WriteShort(stream, 1); // PCM
            WriteShort(stream, (short)channels);
            WriteInt(stream, sampleRate);
            WriteInt(stream, sampleRate * channels * 2);
            WriteShort(stream, (short)(channels * 2));
            WriteShort(stream, 16);

            // data chunk
            WriteString(stream, "data");
            WriteInt(stream, byteCount);

            // Write PCM samples
            foreach (var sample in samples)
            {
                short intSample = (short)Mathf.Clamp(sample * 32767, short.MinValue, short.MaxValue);
                stream.WriteByte((byte)(intSample & 0xFF));
                stream.WriteByte((byte)((intSample >> 8) & 0xFF));
            }

            return stream.ToArray();
        }
    }

    private static void WriteString(Stream stream, string value)
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes(value);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static void WriteInt(Stream stream, int value)
    {
        stream.WriteByte((byte)(value & 0xFF));
        stream.WriteByte((byte)((value >> 8) & 0xFF));
        stream.WriteByte((byte)((value >> 16) & 0xFF));
        stream.WriteByte((byte)((value >> 24) & 0xFF));
    }

    private static void WriteShort(Stream stream, short value)
    {
        stream.WriteByte((byte)(value & 0xFF));
        stream.WriteByte((byte)((value >> 8) & 0xFF));
    }
}
