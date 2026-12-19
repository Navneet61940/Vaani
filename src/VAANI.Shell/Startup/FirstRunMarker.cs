using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace VAANI.Shell.Startup;

/// <summary>
/// First-run state kept in a tiny marker file under LocalAppData\Vaani. The settings port has no first-run field
/// and its storage is not connected yet, so the shell owns this one bit itself instead of guessing.
/// </summary>
public sealed class FirstRunMarker
{
    private readonly string _path;
    public FirstRunMarker(string? path = null) =>
        _path = path ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vaani", "first-run-done.txt");

    public string Path => _path;
    public bool IsFirstRun => !File.Exists(_path);

    /// <summary>Records that the first-run card was dismissed. Returns an error text when it could not be written (never swallowed).</summary>
    public string? MarkDone()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, "dismissed " + DateTimeOffset.UtcNow.ToString("O"));
            return null;
        }
        catch (Exception e) { return "could not store the first-run flag: " + e.Message; }
    }
}
