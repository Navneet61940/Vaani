// What the shell needs from any portrait style (the 3D scan on D3D11, the photo warp on the CPU).
using VAANI.Render.Device;

namespace VAANI.Render.Portrait;

public interface IPortraitAnimator : IDisposable
{
    int Width { get; }
    int Height { get; }
    DeviceKind DeviceKind { get; }
    string AdapterName { get; }
    PortraitFace Face { get; }
    void Resize(int width, int height);
    void Update(double dt);
    void Render();
    /// <summary>Straight-alpha BGRA of the last frame, rows top to bottom.</summary>
    byte[] ReadbackBgra();
    bool PushViseme(string? id, float weight);
    void SetEnvelope(float level);
    void HaltLipSync();
}
