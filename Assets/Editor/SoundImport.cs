using UnityEditor;
using UnityEngine;

/// <summary>Sounds of the game stay as Tools/Audio/sounds.js has made them: compression and another rate change the grain of 8 bits.</summary>
public sealed class SoundImport : AssetPostprocessor
{
    private void OnPreprocessAudio()
    {
        if (!assetPath.StartsWith("Assets/Audio/")) return;
        var importer = (AudioImporter)assetImporter;
        AudioImporterSampleSettings settings = importer.defaultSampleSettings;
        settings.loadType = AudioClipLoadType.DecompressOnLoad;
        settings.compressionFormat = AudioCompressionFormat.PCM;
        settings.sampleRateSetting = AudioSampleRateSetting.PreserveSampleRate;
        settings.preloadAudioData = true; // otherwise the first start of a sound waits for the disk
        importer.defaultSampleSettings = settings;
    }
}
