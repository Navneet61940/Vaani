using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VAANI.Shell.Presence;

/// <summary>Where the avatar model comes from: the setting avatar.model.path, else the first *.vrm in %LOCALAPPDATA%\Vaani\avatar, else none (clay bust).</summary>
public static class AvatarModelDiscovery
{
    /// <summary>Largest model file the shell will even try to open (the loader has its own, tighter caps).</summary>
    public const long MaxFileBytes = 256L * 1024 * 1024;

    public enum Source { None, Setting, Folder }

    /// <param name="Path">The file to load, or null (clay bust).</param>
    /// <param name="Failure">Why a model the person asked for (setting) cannot be used; null when nothing was asked for.</param>
    public sealed record Result(string? Path, Source From, string? Failure);

    public static string DefaultDirectory { get; } =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vaani", "avatar");

    /// <summary>Resolves the model file. Never throws: an unreadable folder is "none", a bad explicit path is a typed failure.</summary>
    public static Result Resolve(string? settingPath, string? directory = null)
    {
        var p = settingPath?.Trim().Trim('"') ?? "";
        if (p.Length > 0)
        {
            var failure = CheckFile(p);
            return failure is null ? new Result(System.IO.Path.GetFullPath(p), Source.Setting, null) : new Result(null, Source.None, failure);
        }
        try
        {
            var dir = directory ?? DefaultDirectory;
            if (!Directory.Exists(dir)) return new Result(null, Source.None, null);
            var first = Directory.EnumerateFiles(dir, "*.vrm", SearchOption.TopDirectoryOnly)
                .Where(f => string.Equals(System.IO.Path.GetExtension(f), ".vrm", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            return first is null ? new Result(null, Source.None, null) : new Result(first, Source.Folder, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new Result(null, Source.None, null);
        }
    }

    /// <summary>Typed reason a path is not usable, or null when it looks usable (the loader still validates the content).</summary>
    public static string? CheckFile(string path)
    {
        try
        {
            if (!string.Equals(System.IO.Path.GetExtension(path), ".vrm", StringComparison.OrdinalIgnoreCase)) return "not a .vrm file";
            var fi = new FileInfo(path);
            if (!fi.Exists) return "file not found";
            if (fi.Length == 0) return "file is empty";
            if (fi.Length > MaxFileBytes) return "file is larger than " + (MaxFileBytes / (1024 * 1024)) + " MiB";
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "file cannot be read (" + ex.GetType().Name + ")";
        }
    }
}
