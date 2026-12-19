namespace VAANI.Shell.Ports;

/// <summary>The kill switch of the permission layer: while engaged every action is blocked until a person releases it.</summary>
public interface IKillSwitchControl
{
    bool IsEngaged { get; }
    void Set(bool engaged);
}
