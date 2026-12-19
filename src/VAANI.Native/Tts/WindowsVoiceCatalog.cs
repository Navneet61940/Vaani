namespace VAANI.Native.Tts;

/// <summary>Probes OneCore then SAPI. Probe failures are recorded in ProbeNotes, never hidden.</summary>
public sealed class WindowsVoiceCatalog : IVoiceCatalog
{
    public VoiceInventory Probe()
    {
        var voices = new List<VoiceInfo>(); var notes = new List<string>();
        try { voices.AddRange(OneCoreEngine.ListVoices()); } catch (Exception ex) { notes.Add("OneCore probe failed: " + ex.Message); }
        try { voices.AddRange(SapiEngine.ListVoices()); } catch (Exception ex) { notes.Add("SAPI probe failed: " + ex.Message); }
        return new VoiceInventory(voices, notes);
    }
}
