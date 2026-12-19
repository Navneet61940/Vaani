// osatlas - the OS Atlas tool for content engineers (docs/OS_ATLAS.md "Authoring guide").
//   osatlas validate [dataDir]                    every rule; exit 1 on any issue (also run after each build of this project)
//   osatlas compile  [dataDir] [outFile]          one bundle JSON (all actions + playbooks) + <outFile>.sha256 for the installer
//   osatlas coverage [dataDir] [outFile]          action x OS matrix + inventory coverage (Markdown); prints the % per inventory
//   osatlas find     "<sentence>" [os] [dataDir]  ranked retrieval as the runtime does it (with timing)
//   osatlas explain  <id> [os] [dataDir]          the plain-words explanation
// dataDir defaults to the nearest data/osatlas above the current folder (or above this tool).
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using VAANI.OsAtlas;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length == 0) return Usage();
try
{
    switch (args[0])
    {
        case "validate": return Validate(Data(args, 1));
        case "compile": return Compile(Data(args, 1), args.Length > 2 ? args[2] : null);
        case "coverage": return Coverage(Data(args, 1), args.Length > 2 ? args[2] : null);
        case "find": return Find(args.Length > 1 ? args[1] : "", args.Length > 2 ? args[2] : "windows11", Data(args, 3));
        case "explain": return ExplainCmd(args.Length > 1 ? args[1] : "", args.Length > 2 ? args[2] : "windows11", Data(args, 3));
        case "verify-local": return await VerifyLocal(Data(args, 1));
        default: return Usage();
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine("osatlas: " + ex.Message);
    return 2;
}

static int Usage()
{
    Console.Error.WriteLine("usage: osatlas validate|compile|coverage|find|explain ... (see docs/OS_ATLAS.md)");
    return 2;
}

static string Data(string[] a, int i)
{
    if (a.Length > i && Directory.Exists(a[i])) return Path.GetFullPath(a[i]);
    foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
    {
        var d = new DirectoryInfo(start);
        while (d is not null)
        {
            var c = Path.Combine(d.FullName, "data", "osatlas");
            if (Directory.Exists(c)) return c;
            d = d.Parent;
        }
    }
    throw new DirectoryNotFoundException("data/osatlas not found; pass the folder");
}

static int Validate(string dir)
{
    var sources = AtlasLoader.DirectorySources(dir);
    var load = AtlasLoader.Load(sources);
    var issues = AtlasValidator.Validate(load);
    foreach (var i in issues) Console.Error.WriteLine("error " + i);
    var cat = AtlasCatalog.FromSources(sources);
    Console.WriteLine($"osatlas validate: {sources.Count} files, {load.Actions.Count} actions, {load.Playbooks.Count} playbooks, {issues.Count} issue(s); base hash {cat.BaseHash[..16]}");
    return issues.Count == 0 ? 0 : 1;
}

static int Compile(string dir, string? outFile)
{
    var sources = AtlasLoader.DirectorySources(dir);
    var load = AtlasLoader.Load(sources);
    var issues = AtlasValidator.Validate(load);
    if (issues.Count > 0) { foreach (var i in issues) Console.Error.WriteLine("error " + i); return 1; }
    var bundle = new AtlasFileDto { SchemaVersion = AtlasVocabulary.SchemaVersion, Actions = load.Actions.Select(a => a.Dto).ToList(), Playbooks = load.Playbooks.Select(p => p.Dto).ToList() };
    outFile ??= Path.Combine(dir, "dist", "atlas.bundle.json");
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile))!);
    var json = JsonSerializer.Serialize(bundle, AtlasJson.Options);
    File.WriteAllText(outFile, json, new UTF8Encoding(false));
    var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    File.WriteAllText(outFile + ".sha256", hash + "  " + Path.GetFileName(outFile) + "\n");
    Console.WriteLine($"osatlas compile: {bundle.Actions.Count} actions, {bundle.Playbooks.Count} playbooks -> {outFile} (sha256 {hash[..16]}...)");
    return 0;
}

static int Coverage(string dir, string? outFile)
{
    var cat = AtlasCatalog.FromSources(AtlasLoader.DirectorySources(dir));
    var invDir = Path.Combine(dir, "inventories");
    var inventories = Directory.Exists(invDir)
        ? Directory.EnumerateFiles(invDir, "*.txt").OrderBy(f => f, StringComparer.Ordinal).Select(f => AtlasCoverage.ParseInventory(f, File.ReadAllText(f))).ToList()
        : new List<Inventory>();
    var report = AtlasCoverage.Report(cat, inventories);
    outFile ??= Path.Combine(dir, "dist", "COVERAGE.md");
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile))!);
    File.WriteAllText(outFile, report, new UTF8Encoding(false));
    foreach (var c in AtlasCoverage.Matrix(cat)) Console.WriteLine($"{c.Os,-14} available {c.Available,3}  n/a {c.NotAvailable,3}  commands {c.Commands,3}  V {c.VerifiedLocal,3}  H {c.HelpChecked,3}  R {c.ReferenceOnly,3}");
    foreach (var inv in inventories)
    {
        var d = AtlasCoverage.Diff(cat, inv);
        Console.WriteLine($"inventory {d.Name,-18} {d.Covered,4}/{d.Total,-4} = {d.Percent,5} %");
    }
    Console.WriteLine("report: " + outFile);
    return 0;
}

static int Find(string q, string os, string dir)
{
    var cat = AtlasCatalog.FromSources(AtlasLoader.DirectorySources(dir));
    var sw = Stopwatch.StartNew();
    var hits = cat.Find(q, os, 8, includeUnavailable: true);
    var ms = sw.Elapsed.TotalMilliseconds;
    foreach (var h in hits) Console.WriteLine($"{h.Score,7:0.00}  {h.Id,-28} {(h.Available ? "" : "(not on " + os + ") ")}{h.Summary}");
    Console.WriteLine($"({hits.Count} hits in {ms:0.000} ms)");
    return 0;
}

// Runs every READ-ONLY (L1), non-admin command variant of THIS host's OS with its example_args and reports exit code + output shape.
// Nothing that changes the system is ever run here (L2 / L3 / admin are skipped and listed).
static async Task<int> VerifyLocal(string dir)
{
    var cat = AtlasCatalog.FromSources(AtlasLoader.DirectorySources(dir));
    var host = OsDetector.Current();
    if (!host.CanExecute) { Console.Error.WriteLine("this host cannot execute atlas commands: " + host.Reason); return 2; }
    var exec = new AtlasExecutor(new SystemProcessRunner());
    int ok = 0, failed = 0, skipped = 0;
    foreach (var a in cat.Actions.OrderBy(a => a.Id, StringComparer.Ordinal))
    {
        var v = a.For(host.Os);
        if (v is null || !v.IsCommand || v.Risk != AtlasRisk.L1 || v.NeedsElevation) { skipped++; continue; }
        if (a.Id == "logs.reliability.open") { skipped++; continue; }   // opens a window
        var sw = Stopwatch.StartNew();
        var r = await exec.RunAsync(cat, host, a.Id, a.ExampleArgs, CancellationToken.None);
        var lines = r.Output.Split('\n').Where(l => l.Trim().Length > 0).ToList();
        var first = lines.FirstOrDefault()?.Trim() ?? "";
        if (first.Length > 90) first = first[..90];
        Console.WriteLine($"{(r.Ran ? "OK  " : "FAIL")} {a.Id,-26} {v.Verified,-15} exit={r.ExitCode,-3} lines={lines.Count,-4} {sw.ElapsedMilliseconds,6} ms  {(r.Ran ? first : r.Code + ": " + r.Detail)}");
        if (r.Ran) ok++; else failed++;
    }
    Console.WriteLine($"verify-local on {host.Os} build {host.Build}: {ok} ran, {failed} failed, {skipped} skipped (L2/L3/admin/non-command)");
    return failed == 0 ? 0 : 1;
}

static int ExplainCmd(string id, string os, string dir)
{
    var cat = AtlasCatalog.FromSources(AtlasLoader.DirectorySources(dir));
    var svc = new OsAtlasService(cat, new OsHost(os, "", 0, false, "explain"), new AtlasExecutor(new SystemProcessRunner()));
    Console.WriteLine(svc.Explain(id, os) ?? "unknown id " + id);
    return 0;
}
