// Where the optional Piper voice lives and whether it can be offered. Nothing is bundled with Vaani: the person installs it with
// setup\Setup-Vaani.ps1 -WithPiperVoice (see docs\VOICES.md). Layout under the models folder (VAANI_MODELS_DIR, else VAANI_DATA_DIR\models,
// else %LOCALAPPDATA%\Vaani\models):
//   piper\piper\piper.exe           (the MIT-licensed Piper CLI build with espeak-ng-data and its DLLs next to it)
//   piper\voices\hi_IN-priyamvada-medium.onnx  and  .onnx.json   (CC BY-NC-SA 4.0, non-commercial: see docs\VOICES.md)
// The voice is offered only when both are found; otherwise there is a typed "not installed" state with the reason, never a silent fallback.
using System.IO;
using VAANI.Native.SelfBrain;

namespace VAANI.Native.Tts;

/// <summary>What <see cref="PiperLocator.Locate"/> found. When <see cref="Available"/> is false, <see cref="Reason"/> says what is missing.</summary>
public sealed record PiperLocation(bool Available, string? ExePath, string? ModelPath, string? ConfigPath, string Reason);

public static class PiperLocator
{
    public const string ExeFolder = "piper";
    public const string VoicesFolder = "voices";
    public const string VoiceName = "hi_IN-priyamvada-medium";
    public const string DisplayName = "Piper (Hindi, female)";

    /// <summary>The Piper folder inside the models folder.</summary>
    public static string PiperRoot(string? modelsDir = null) => Path.Combine(modelsDir ?? SelfBrainPaths.ModelsDir(), "piper");

    public static string ExpectedExe(string? modelsDir = null) => Path.Combine(PiperRoot(modelsDir), "piper", "piper.exe");
    public static string ExpectedModel(string? modelsDir = null) => Path.Combine(PiperRoot(modelsDir), VoicesFolder, VoiceName + ".onnx");

    /// <summary>Looks for piper.exe and the voice model (and its .onnx.json). Never throws.</summary>
    public static PiperLocation Locate(string? modelsDir = null)
    {
        try
        {
            var exe = ExpectedExe(modelsDir); var model = ExpectedModel(modelsDir); var cfg = model + ".json";
            var missing = new List<string>();
            if (!File.Exists(exe)) missing.Add("piper.exe (" + exe + ")");
            if (!File.Exists(model)) missing.Add(VoiceName + ".onnx (" + model + ")");
            else if (!File.Exists(cfg)) missing.Add(VoiceName + ".onnx.json (" + cfg + ")");
            if (missing.Count > 0)
                return new PiperLocation(false, null, null, null, "not installed: missing " + string.Join(" and ", missing) + ". Run setup\\Setup-Vaani.ps1 -WithPiperVoice (see docs\\VOICES.md).");
            return new PiperLocation(true, exe, model, cfg, "");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new PiperLocation(false, null, null, null, "not installed: the Piper folder could not be read (" + ex.GetType().Name + ")");
        }
    }
}
