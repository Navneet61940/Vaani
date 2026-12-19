// Is the voicemic live speech engine installed for THIS Windows user the way the installer's setup (tools\voicemic-sidecar\setup\Setup-Voicemic.ps1)
// leaves it? Files only, nothing is started: the venv's python.exe (%USERPROFILE%\.voicemic\venv\Scripts\python.exe), the Shruti model
// (%USERPROFILE%\.voicemic\shruti.cact, sane size) and the cached speech engine library (%USERPROFILE%\.cache\cactus\engine\<version>\<revision>\
// libcactus.dll, or under XDG_CACHE_HOME like Python's cactus package). The sidecar runs Hugging Face offline, so without that cached library
// voicemic cannot start; Vaani only offers voicemic when all three are there.
using System;
using System.IO;
using System.Linq;

namespace VAANI.Native.Stt.VoiceMic;

/// <summary>What <see cref="VoiceMicInstall.Check"/> found. <see cref="Missing"/> names the first missing part (null when complete).</summary>
public sealed record VoiceMicInstallState(bool VenvPython, bool Model, bool EngineLibrary)
{
    public bool IsComplete => VenvPython && Model && EngineLibrary;
    public string? Missing => !VenvPython ? "venv" : !Model ? "model" : !EngineLibrary ? "engine_library" : null;
}

public static class VoiceMicInstall
{
    public const string EngineLibraryName = "libcactus.dll";

    public static string UserProfile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string VenvPython(string? userProfile = null) => Path.Combine(userProfile ?? UserProfile, ".voicemic", "venv", "Scripts", "python.exe");

    public static string Model(string? userProfile = null) => Path.Combine(userProfile ?? UserProfile, ".voicemic", "shruti.cact");

    /// <summary>The cactus cache root Python uses: $XDG_CACHE_HOME\cactus, else ~\.cache\cactus (~ = USERPROFILE on Windows).</summary>
    public static string CactusCacheRoot(string? userProfile = null, string? xdgCacheHome = null)
    {
        var xdg = xdgCacheHome ?? (userProfile is null ? Environment.GetEnvironmentVariable("XDG_CACHE_HOME") : null);
        return string.IsNullOrWhiteSpace(xdg) ? Path.Combine(userProfile ?? UserProfile, ".cache", "cactus") : Path.Combine(xdg, "cactus");
    }

    /// <summary>True when some engine\&lt;version&gt;\&lt;revision&gt;\libcactus.dll of a believable size exists (any pinned version).</summary>
    public static bool EngineLibraryCached(string? userProfile = null, string? xdgCacheHome = null)
    {
        try
        {
            var engine = Path.Combine(CactusCacheRoot(userProfile, xdgCacheHome), "engine");
            if (!Directory.Exists(engine)) return false;
            return Directory.EnumerateFiles(engine, EngineLibraryName, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true })
                .Any(f => { try { return new FileInfo(f).Length > 64 * 1024; } catch (Exception) { return false; } });
        }
        catch (Exception) { return false; }
    }

    /// <summary>Files only. <paramref name="userProfile"/> null = this user's profile (tests pass a temp folder).</summary>
    public static VoiceMicInstallState Check(string? userProfile = null, string? xdgCacheHome = null)
    {
        bool venv, model;
        try { venv = File.Exists(VenvPython(userProfile)); } catch (Exception) { venv = false; }
        try { var m = new FileInfo(Model(userProfile)); model = m.Exists && m.Length >= VoiceMicTranscriber.MinModelBytes; } catch (Exception) { model = false; }
        return new VoiceMicInstallState(venv, model, EngineLibraryCached(userProfile, xdgCacheHome));
    }
}
