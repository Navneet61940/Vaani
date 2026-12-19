// AVATAR CHOOSER (owner 2026-12-15): the list of avatars Settings > Look offers. The entries come from a small JSON catalogue, never from
// absolute paths in code: the default catalogue is embedded in Vaani.exe (owner edition: Assets\avatar\catalogue.owner.json; a sale build,
// /p:VaaniSale=true, embeds Assets\avatar\catalogue.sale.json instead, which names no file at all), and the owner can change it without a
// rebuild through <data root>\avatar-catalogue.json (same schema; entries merge by id, "hidden": true removes one, new ids are added).
// Vaani loads VRM files only: a folder or a file of another format (FBX, GLB, OBJ ...) is shown as "needs conversion to VRM", never faked.
// The licence line is read from the model file's own VRM meta; anything else is "unknown". A sale build drops every entry whose licence is
// unknown (the built-in default is always kept: it names no file).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using VAANI.Render.Vrm;

namespace VAANI.Shell.Presence;

/// <summary>default = Vaani's own look (avatar.model.path empty: the hologram over the VRM in the avatar folder, else the clay bust); file = one model file or folder.</summary>
public enum AvatarEntryKind { Default, File }

/// <summary>One catalogue entry as configured. Texts: <see cref="NameKey"/> / <see cref="DescriptionKey"/> are UiText keys (three languages);
/// <see cref="Name"/> / <see cref="Description"/> are literal texts an owner override may give instead.</summary>
public sealed record AvatarCatalogueEntry(string Id, AvatarEntryKind Kind)
{
    /// <summary>The model file or folder as written in the catalogue (environment variables and {data} are expanded by <see cref="AvatarCatalogue.ExpandPath"/>).</summary>
    public string? Path { get; init; }
    public string? NameKey { get; init; }
    public string? DescriptionKey { get; init; }
    public string? Name { get; init; }
    public string? Description { get; init; }
    /// <summary>True when the model is still being made: a missing file is "not built yet" instead of "file not found".</summary>
    public bool InProgress { get; init; }
}

/// <summary>What the chooser can say about an entry right now.</summary>
public enum AvatarAvailability
{
    /// <summary>A VRM that can be selected.</summary>
    Ready,
    /// <summary>The default entry with no VRM in the avatar folder: selecting it shows the built-in clay bust.</summary>
    DefaultClay,
    /// <summary>The file is not there yet and the entry is marked in progress.</summary>
    NotBuiltYet,
    /// <summary>The file or folder is not there.</summary>
    Missing,
    /// <summary>The file / folder holds a model in another format (Vaani loads VRM only).</summary>
    NeedsConversion,
    /// <summary>A .vrm that cannot be used (typed reason in <see cref="AvatarProbe.Detail"/>).</summary>
    Unusable,
}

/// <summary>The licence as the model file states it. <see cref="Known"/> is false when no file meta says anything.</summary>
public sealed record AvatarLicence(bool Known, string Name, string Authors, string Url, IReadOnlyList<(string Key, string Value)> Permissions)
{
    public static AvatarLicence Unknown { get; } = new(false, "", "", "", Array.Empty<(string, string)>());
    /// <summary>The built-in clay bust is Vaani's own asset.</summary>
    public static AvatarLicence BuiltIn { get; } = new(true, "builtin", "", "", Array.Empty<(string, string)>());
    public bool IsBuiltIn => Known && Name == "builtin" && Url.Length == 0;
}

/// <summary>The probe result: availability, the VRM file selecting it would load (null for the default and for anything not loadable), a detail
/// (typed reason / found formats / the path that is missing) and the licence.</summary>
public sealed record AvatarProbe(AvatarAvailability Availability, string? ModelFile, string? Detail, AvatarLicence Licence, string? ModelName = null)
{
    public bool CanSelect => Availability is AvatarAvailability.Ready or AvatarAvailability.DefaultClay;
}

/// <summary>Where the chooser reads from: the embedded default catalogue text, the owner override file, the avatar folder the presence discovers from.</summary>
public sealed record AvatarCatalogueSource(string DefaultJson, string? OverridePath, string AvatarFolder, string DataRoot, bool SaleBuild)
{
    /// <summary>The product configuration: embedded catalogue, &lt;data root&gt;\avatar-catalogue.json, the presence's avatar folder.</summary>
    public static AvatarCatalogueSource Product()
    {
        var root = VAANI.App.Composition.VaaniPaths.Default().Root;
        return new(AvatarCatalogue.EmbeddedJson(), System.IO.Path.Combine(root, AvatarCatalogue.OverrideFileName), AvatarModelDiscovery.DefaultDirectory, root, AvatarCatalogue.IsSaleBuild);
    }
}

/// <summary>The loaded catalogue: the entries (after the override and the sale rule) and any warning about the override file.</summary>
public sealed record AvatarCatalogueLoad(IReadOnlyList<AvatarCatalogueEntry> Entries, string? OverrideWarning);

public static class AvatarCatalogue
{
    public const string OverrideFileName = "avatar-catalogue.json";
    public const string ResourceName = "VAANI.Shell.AvatarCatalogue.json";
    /// <summary>File extensions recognised as 3D models of another format (shown as "needs conversion to VRM").</summary>
    public static readonly IReadOnlyList<string> OtherModelExtensions = new[] { ".fbx", ".glb", ".gltf", ".obj", ".blend", ".dae", ".3ds", ".usd", ".usdz" };

    /// <summary>The public build drops every entry whose licence is unknown (see <see cref="Shown"/>).</summary>
    public const bool IsSaleBuild = true;

    /// <summary>The catalogue embedded in this build (owner or sale file, chosen by the build).</summary>
    public static string EmbeddedJson()
    {
        using var s = typeof(AvatarCatalogue).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("the avatar catalogue resource " + ResourceName + " is missing from the build");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    /// <summary>Parses one catalogue document. Throws <see cref="FormatException"/> with the reason when it is not a valid catalogue.</summary>
    public static IReadOnlyList<(AvatarCatalogueEntry Entry, bool Hidden, HashSet<string> Given)> Parse(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 16 }); }
        catch (JsonException ex) { throw new FormatException("not valid JSON (" + ex.Message + ")", ex); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("entries", out var arr) || arr.ValueKind != JsonValueKind.Array)
                throw new FormatException("the file needs an \"entries\" list");
            var list = new List<(AvatarCatalogueEntry, bool, HashSet<string>)>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in arr.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) throw new FormatException("every entry must be an object");
                var id = Str(e, "id");
                if (string.IsNullOrWhiteSpace(id)) throw new FormatException("an entry has no \"id\"");
                if (!ids.Add(id)) throw new FormatException("the id \"" + id + "\" is used twice");
                var given = new HashSet<string>(e.EnumerateObject().Select(p => p.Name), StringComparer.Ordinal);
                var kindText = Str(e, "kind");
                AvatarEntryKind kind = kindText?.ToLowerInvariant() switch
                {
                    null or "" or "file" => AvatarEntryKind.File,
                    "default" => AvatarEntryKind.Default,
                    _ => throw new FormatException("entry \"" + id + "\": kind must be \"default\" or \"file\", not \"" + kindText + "\""),
                };
                var entry = new AvatarCatalogueEntry(id.Trim(), kind)
                {
                    Path = Str(e, "path"),
                    NameKey = Str(e, "nameKey"), DescriptionKey = Str(e, "descriptionKey"),
                    Name = Str(e, "name"), Description = Str(e, "description"),
                    InProgress = e.TryGetProperty("inProgress", out var ip) && ip.ValueKind == JsonValueKind.True,
                };
                var hidden = e.TryGetProperty("hidden", out var h) && h.ValueKind == JsonValueKind.True;
                list.Add((entry, hidden, given));
            }
            return list;
        }
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// The default catalogue merged with the override file (when it exists): by id, every field the override names replaces the default's,
    /// "hidden": true removes the entry, a new id is added at the end. An override that cannot be read is ignored and reported (never a crash).
    /// The default catalogue itself must be valid (a build error otherwise: the tests parse it).
    /// </summary>
    public static AvatarCatalogueLoad Load(AvatarCatalogueSource src)
    {
        var merged = Parse(src.DefaultJson).Where(x => !x.Hidden).Select(x => x.Entry).ToList();
        string? warning = null;
        if (src.OverridePath is { Length: > 0 } op)
        {
            try
            {
                if (File.Exists(op))
                {
                    foreach (var (o, hidden, given) in Parse(File.ReadAllText(op)))
                    {
                        var i = merged.FindIndex(m => string.Equals(m.Id, o.Id, StringComparison.OrdinalIgnoreCase));
                        if (hidden) { if (i >= 0) merged.RemoveAt(i); continue; }
                        if (i < 0) { merged.Add(o); continue; }
                        var b = merged[i];
                        merged[i] = b with
                        {
                            Kind = given.Contains("kind") ? o.Kind : b.Kind,
                            Path = given.Contains("path") ? o.Path : b.Path,
                            NameKey = given.Contains("nameKey") ? o.NameKey : b.NameKey,
                            DescriptionKey = given.Contains("descriptionKey") ? o.DescriptionKey : b.DescriptionKey,
                            Name = given.Contains("name") ? o.Name : b.Name,
                            Description = given.Contains("description") ? o.Description : b.Description,
                            InProgress = given.Contains("inProgress") ? o.InProgress : b.InProgress,
                        };
                    }
                }
            }
            catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
            {
                warning = op + ": " + ex.Message;
            }
        }
        return new AvatarCatalogueLoad(merged, warning);
    }

    /// <summary>Environment variables (%NAME%) and {data} (the data root) expanded; null when the entry names no path.</summary>
    public static string? ExpandPath(string? path, string dataRoot)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var p = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')).Replace("{data}", dataRoot, StringComparison.OrdinalIgnoreCase);
        return p;
    }

    /// <summary>Looks at the entry on disk now: availability, the VRM to load, the licence from the file's own meta. Never throws.</summary>
    public static AvatarProbe Probe(AvatarCatalogueEntry entry, AvatarCatalogueSource src)
    {
        try
        {
            if (entry.Kind == AvatarEntryKind.Default)
            {
                var disc = AvatarModelDiscovery.Resolve(null, src.AvatarFolder);
                if (disc.Path is null) return new(AvatarAvailability.DefaultClay, null, null, AvatarLicence.BuiltIn);
                var meta = VrmMetaReader.TryRead(disc.Path, out var why);
                // the default names no file of its own: selecting it clears avatar.model.path; the folder's VRM is what then shows
                return meta is null
                    ? new(AvatarAvailability.DefaultClay, null, disc.Path + ": " + why, AvatarLicence.BuiltIn)
                    : new(AvatarAvailability.Ready, null, disc.Path, LicenceOf(meta), ModelNameOf(meta));
            }

            var path = ExpandPath(entry.Path, src.DataRoot);
            if (path is null) return new(AvatarAvailability.Unusable, null, "the catalogue entry names no path", AvatarLicence.Unknown);
            if (!System.IO.Path.IsPathFullyQualified(path)) return new(AvatarAvailability.Unusable, null, "the path must be a full path: " + path, AvatarLicence.Unknown);

            string? vrm = null;
            if (Directory.Exists(path))
            {
                var files = SafeFiles(path);
                vrm = files.Where(f => string.Equals(System.IO.Path.GetExtension(f), ".vrm", StringComparison.OrdinalIgnoreCase))
                           .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (vrm is null)
                {
                    var formats = Formats(files);
                    return formats.Length > 0
                        ? new(AvatarAvailability.NeedsConversion, null, formats, AvatarLicence.Unknown)
                        : new(entry.InProgress ? AvatarAvailability.NotBuiltYet : AvatarAvailability.Missing, null, path, AvatarLicence.Unknown);
                }
            }
            else if (File.Exists(path))
            {
                var ext = System.IO.Path.GetExtension(path);
                if (!string.Equals(ext, ".vrm", StringComparison.OrdinalIgnoreCase))
                    return new(AvatarAvailability.NeedsConversion, null, ext.TrimStart('.').ToUpperInvariant(), AvatarLicence.Unknown);
                vrm = path;
            }
            else return new(entry.InProgress ? AvatarAvailability.NotBuiltYet : AvatarAvailability.Missing, null, path, AvatarLicence.Unknown);

            var bad = AvatarModelDiscovery.CheckFile(vrm);
            if (bad is not null) return new(AvatarAvailability.Unusable, null, bad, AvatarLicence.Unknown);
            var m = VrmMetaReader.TryRead(vrm, out var err);
            if (m is null) return new(AvatarAvailability.Unusable, null, err, AvatarLicence.Unknown);
            return new(AvatarAvailability.Ready, System.IO.Path.GetFullPath(vrm), vrm, LicenceOf(m), ModelNameOf(m));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new(AvatarAvailability.Unusable, null, "cannot be read (" + ex.GetType().Name + ")", AvatarLicence.Unknown);
        }
    }

    private static string? ModelNameOf(VrmMeta m) => string.IsNullOrWhiteSpace(m.Name) ? null : m.Name.Trim();

    /// <summary>Model files under a folder (all levels; unreadable sub-folders skipped).</summary>
    private static List<string> SafeFiles(string dir)
    {
        var o = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 };
        return Directory.EnumerateFiles(dir, "*", o).ToList();
    }

    private static string Formats(IEnumerable<string> files) =>
        string.Join(", ", files.Select(f => System.IO.Path.GetExtension(f).ToLowerInvariant()).Where(e => OtherModelExtensions.Contains(e))
            .Distinct().OrderBy(e => e, StringComparer.Ordinal).Select(e => e.TrimStart('.').ToUpperInvariant()));

    /// <summary>
    /// The licence exactly as the VRM meta states it: the licence name (VRM 1.0 derived name, VRM 0.x licenseName), authors, the licence URL, and
    /// the permissions the meta spells out (VRM 1.0 fields; VRM 0.x the VRoid-Hub style query parameters of the licence URL, else commercialUssageName).
    /// Unknown when the meta states no licence at all.
    /// </summary>
    public static AvatarLicence LicenceOf(VrmMeta meta)
    {
        var name = AvatarInfoFactory.LicenceName(meta);
        var url = (meta.Spec == VrmSpecVersion.Vrm1 ? meta.LicenseUrl : meta.OtherLicenseUrl ?? meta.LicenseUrl)?.Trim() ?? "";
        var authors = string.Join(", ", meta.Authors.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()));
        var perms = new List<(string, string)>();
        if (meta.Spec == VrmSpecVersion.Vrm1)
        {
            if (!string.IsNullOrWhiteSpace(meta.CommercialUsage)) perms.Add(("commercial", meta.CommercialUsage!));
            if (!string.IsNullOrWhiteSpace(meta.Modification)) perms.Add(("modification", meta.Modification!));
            if (meta.AllowRedistribution is { } r) perms.Add(("redistribution", r ? "allow" : "disallow"));
            if (!string.IsNullOrWhiteSpace(meta.CreditNotation)) perms.Add(("credit", meta.CreditNotation!));
        }
        else
        {
            var q = meta.LicenseUrlParameters;
            if (q.TryGetValue("corporate_commercial_use", out var c) && c.Length > 0) perms.Add(("commercial", c));
            else if (!string.IsNullOrWhiteSpace(meta.CommercialUsage)) perms.Add(("commercial", meta.CommercialUsage!));
            if (q.TryGetValue("modification", out var mo) && mo.Length > 0) perms.Add(("modification", mo));
            if (q.TryGetValue("redistribution", out var re) && re.Length > 0) perms.Add(("redistribution", re));
            if (q.TryGetValue("credit", out var cr) && cr.Length > 0) perms.Add(("credit", cr));
        }
        var stated = !string.IsNullOrWhiteSpace(name) && !string.Equals(name, "Licence not stated", StringComparison.OrdinalIgnoreCase);
        return stated || url.Length > 0 ? new AvatarLicence(true, name, authors, url, perms) : AvatarLicence.Unknown with { Authors = authors };
    }

    /// <summary>
    /// The sale rule: in a sale build every entry whose licence is unknown is dropped (the built-in default is always kept: it names no file and
    /// the clay bust is Vaani's own asset). Owner edition: nothing is dropped.
    /// </summary>
    public static bool Shown(AvatarCatalogueEntry entry, AvatarProbe probe, bool saleBuild) =>
        !saleBuild || entry.Kind == AvatarEntryKind.Default || probe.Licence.Known;
}
