// Mic Lab device classification (Remote-Audio / virtual devices are flagged with a banner) and the real catalog.
using VAANI.Native.Mic;

namespace VAANI.MicLab.Core;

public static class DeviceClassifier
{
    /// <summary>English banner for the RDP remote-audio device.</summary>
    public const string RdpBannerEn = "This is the RDP remote-audio device; enable 'Record from this computer' in your RDP client (Local Resources > Remote audio > Settings) or run on the PC with its own mic.";
    /// <summary>Hindi (Devanagari) banner for the RDP remote-audio device.</summary>
    public const string RdpBannerHi = "यह RDP का रिमोट-ऑडियो डिवाइस है; अपने RDP क्लाइंट में 'Record from this computer' (इस कंप्यूटर से रिकॉर्ड करें) चालू करें (Local Resources > Remote audio > Settings), या इस PC पर चलाएँ जिसका अपना माइक हो।";
    public const string VirtualBannerEn = "This is a virtual or loopback audio device (virtual cable, mixer or 'Stereo Mix'). It carries software audio, not a real microphone, unless you routed a microphone into it.";
    public const string VirtualBannerHi = "यह वर्चुअल या लूपबैक ऑडियो डिवाइस है (वर्चुअल केबल, मिक्सर या 'Stereo Mix')। जब तक आपने इसमें माइक नहीं जोड़ा है, यह असली माइक नहीं बल्कि सॉफ़्टवेयर की आवाज़ देता है।";

    private static readonly string[] VirtualMarkers = { "virtual", "vb-audio", "cable", "voicemeeter", "stereo mix" };

    public static DeviceKind Classify(string name)
    {
        var n = (name ?? "").ToLowerInvariant();
        if (n.Contains("remote audio") || n.Contains("rdp")) return DeviceKind.RdpRemoteAudio;
        foreach (var m in VirtualMarkers) if (n.Contains(m)) return DeviceKind.Virtual;
        return DeviceKind.Physical;
    }

    public static LabDevice Describe(MicDevice d)
    {
        var kind = Classify(d.Name);
        return kind switch
        {
            DeviceKind.RdpRemoteAudio => new LabDevice(d.Index, d.Name, d.Channels, kind, RdpBannerEn, RdpBannerHi),
            DeviceKind.Virtual => new LabDevice(d.Index, d.Name, d.Channels, kind, VirtualBannerEn, VirtualBannerHi),
            _ => new LabDevice(d.Index, d.Name, d.Channels, kind, null, null),
        };
    }
}

/// <summary>The real catalog: the app's NAudio device list, each device classified. Enumeration failure = empty list (never throws).</summary>
public sealed class NAudioLabDeviceCatalog : ILabDeviceCatalog
{
    private readonly IMicDeviceCatalog _inner;
    public NAudioLabDeviceCatalog() : this(new NAudioMicDeviceCatalog()) { }
    public NAudioLabDeviceCatalog(IMicDeviceCatalog inner) => _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public IReadOnlyList<LabDevice> List()
    {
        try { return _inner.List().Select(DeviceClassifier.Describe).ToList(); }
        catch (Exception) { return Array.Empty<LabDevice>(); }
    }
}
