using System;

namespace VAANI.Shell.Tray;

/// <summary>The system tray icon as the shell controller sees it (the real one is <see cref="TrayHost"/>; tests use a recording fake).</summary>
public interface ITrayIcon : IDisposable
{
    bool IsAvailable { get; }
    TrayStartResult Start();
}
