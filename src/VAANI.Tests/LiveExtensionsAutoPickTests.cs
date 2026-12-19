using VAANI.Agents;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests;

public sealed class LiveExtensionsAutoPickTests
{
    private readonly ITestOutputHelper _output;

    public LiveExtensionsAutoPickTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task AutoPicksRealImportedPluginsAndSkillsAndLoadsInstructions()
    {
        // LIVE test: reads the owner's real vaani.db. Never part of the default (sandboxed) run.
        if (Environment.GetEnvironmentVariable("VAANI_LIVE_TESTS") != "1")
        {
            _output.WriteLine("LIVE-SKIPPED: set VAANI_LIVE_TESTS=1 to read the real user database. Default runs stay sandboxed.");
            return;
        }

        var liveDbPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Vaani", "vaani.db");

        if (!File.Exists(liveDbPath))
        {
            _output.WriteLine("No live user vaani.db present on this host; skipping live user-DB check.");
            return;
        }

        var db = new VaaniDatabase(liveDbPath);
        var audit = new AuditLogService(db.ConnectionString);
        var reg = new PluginAndSkillRegistryService(db, audit);

        var all = await reg.ListAsync(null);
        var plugins = all.Where(x => x.Kind == "plugin").ToList();
        var skills = all.Where(x => x.Kind == "skill").ToList();

        _output.WriteLine($"LIVE DB: {liveDbPath}");
        _output.WriteLine($"Installed: {plugins.Count} Plugins + {skills.Count} Skills = {all.Count} Total");
        Assert.True(plugins.Count > 0, "Expected imported plugins in live DB.");
        Assert.True(skills.Count > 0, "Expected imported skills in live DB.");

        var scenarios = new (string Prompt, string ExpectedFragment)[]
        {
            ("Run a technical SEO audit on my website", "seo"),
            ("Build a Manifest V3 Chrome extension for productivity", "chrome-extension-builder"),
            ("Convert my Figma design link to clean UI code", "figma-to-code"),
            ("Draw my project software architecture as an animated SVG diagram", "archgram"),
            ("Write Vitest unit tests for my React components", "testing-vitest"),
            ("Verify my code for security vulnerabilities and hardcoded secrets", "verify-security"),
            ("Scaffold a Shopify Online Store 2.0 theme directory", "theme-init"),
            ("Analyze a UI screen recording video for user interactions", "video-interaction-mapper"),
            ("Deploy a parallel agent hierarchy for large parallelizable work", "agent-army"),
            ("Build a SwiftUI interface using Apple Liquid Glass material", "liquid-glass")
        };

        int passed = 0;
        foreach (var (prompt, expected) in scenarios)
        {
            var matches = await reg.SelectBestForPromptAsync(prompt, 3);
            var hit = matches.Any(m => m.Extension.Name.Contains(expected, StringComparison.OrdinalIgnoreCase));
            var excerpt = matches.Count > 0
                ? await PluginAndSkillRegistryService.LoadInstructionExcerptAsync(matches[0].Extension, 400)
                : string.Empty;

            // Also verify BuiltInConversationMind surfaces the auto-picked plugin/skill during work
            var mindReply = BuiltInConversationMind.Respond(new ConversationMindContext(
                UserText: prompt,
                Language: LanguageCode.English,
                Memories: Array.Empty<MemoryItem>(),
                FocusTasks: Array.Empty<FocusTask>(),
                MatchedExtensions: matches,
                TotalInstalledExtensions: all.Count,
                KnowledgeHits: Array.Empty<ConversationKnowledgeSnippet>()));

            if (hit && excerpt.Length > 20 && mindReply.Intent == "extension_hint")
            {
                passed++;
            }

            var picked = string.Join(" | ", matches.Select(m => $"{m.Extension.Name} [{m.Extension.Kind}, score={m.MatchScore}]"));
            _output.WriteLine($"[{(hit ? "PASS" : "MISS")}] \"{prompt}\"");
            _output.WriteLine($"        Auto-Picked: {picked}");
            _output.WriteLine($"        Loaded Guide: {excerpt.Length} chars | Mind Intent: {mindReply.Intent}");
        }

        _output.WriteLine($"TOTAL SCORE: {passed} / {scenarios.Length}");
        Assert.Equal(scenarios.Length, passed);
    }
}
