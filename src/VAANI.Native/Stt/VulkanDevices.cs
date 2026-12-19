// Plan "Vaani ko Skydive jaisa banane" step 3 (2026-12-19): which Vulkan device index is a real graphics card. Whisper.net (Vulkan build) takes a DEVICE INDEX, and on a PC with an
// integrated GPU the index of the second card is not 1 (measured here: 0 = RTX 5060 Ti, 1 = Intel iGPU, 2 = the second RTX 5060 Ti; the iGPU gave 2x, the second RTX 5x over the CPU).
// So the list is asked from the Vulkan loader itself. Never throws; no Vulkan = an empty list = Whisper stays on the CPU.
using System.Runtime.InteropServices;
using System.Text;

namespace VAANI.Native.Stt;

public static class VulkanDevices
{
    public sealed record Device(int Index, string Name, bool Discrete);

    [DllImport("vulkan-1.dll")] private static extern int vkCreateInstance(byte[] createInfo, IntPtr allocator, out IntPtr instance);
    [DllImport("vulkan-1.dll")] private static extern int vkEnumeratePhysicalDevices(IntPtr instance, ref uint count, IntPtr[]? devices);
    [DllImport("vulkan-1.dll")] private static extern void vkGetPhysicalDeviceProperties(IntPtr device, byte[] props);
    [DllImport("vulkan-1.dll")] private static extern void vkDestroyInstance(IntPtr instance, IntPtr allocator);

    private static IReadOnlyList<Device>? _cache;

    public static IReadOnlyList<Device> List()
    {
        if (_cache is not null) return _cache;
        var list = new List<Device>();
        try
        {
            var info = new byte[64]; info[0] = 1;   // VkInstanceCreateInfo { sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO (1), everything else 0 }
            if (vkCreateInstance(info, IntPtr.Zero, out var inst) == 0 && inst != IntPtr.Zero)
            {
                try
                {
                    uint n = 0;
                    if (vkEnumeratePhysicalDevices(inst, ref n, null) == 0 && n is > 0 and <= 16)
                    {
                        var devs = new IntPtr[n];
                        if (vkEnumeratePhysicalDevices(inst, ref n, devs) == 0)
                            for (var i = 0; i < n; i++)
                            {
                                var p = new byte[824];   // VkPhysicalDeviceProperties: deviceType at 16, deviceName[256] at 20
                                vkGetPhysicalDeviceProperties(devs[i], p);
                                var type = BitConverter.ToUInt32(p, 16);
                                var name = Encoding.UTF8.GetString(p, 20, 256).TrimEnd('\0');
                                list.Add(new Device(i, name, type == 2));   // 2 = VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU
                            }
                    }
                }
                finally { vkDestroyInstance(inst, IntPtr.Zero); }
            }
        }
        catch (Exception) { /* no Vulkan loader / driver: the CPU is used */ }
        return _cache = list;
    }

    /// <summary>The card for speech-to-text: the LAST discrete GPU (so the first stays free for the brain), the only discrete GPU when there is one, none (= CPU) when there is no discrete GPU.</summary>
    public static Device? ChooseForSpeech(IReadOnlyList<Device> all)
    {
        var d = all.Where(x => x.Discrete).ToList();
        return d.Count == 0 ? null : d[^1];
    }
}
