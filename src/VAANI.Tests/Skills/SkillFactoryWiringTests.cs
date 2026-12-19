// SK 2026-12-14: the real runtime factory connects the skill library: it lives in <profile>\skills of the runtime's own data root (a temp folder
// here), the Settings page gets it from VaaniRuntimeParts.Skills, the runtime asks it every turn, and the health check has a "skills" line.
using VAANI.Diagnostics;
using VAANI.Tests.Wiring.W6b;
using VAANI.Wiring.Skills;
using Xunit;

namespace VAANI.Tests.Skills;

public class SkillFactoryWiringTests
{
    [Fact]
    public async Task The_factory_builds_the_library_in_the_profile_and_hands_it_to_the_runtime_and_the_settings()
    {
        await using var fx = await W6bFactoryFx.OpenAsync();
        var lib = fx.Parts.Skills;
        Assert.NotNull(lib);
        Assert.Equal(Path.GetFullPath(Path.Combine(fx.Dir, "skills")), lib!.Root);
        Assert.Same(lib, fx.Parts.Runtime.Skills);
        Assert.Empty(lib.Packs());

        using var t = new SkTemp();
        var r = await lib.ImportZipsAsync(new[] { Kits.Plugin("alpha").Save(t.P("src", "alpha.zip")) }, null, CancellationToken.None);
        Assert.Equal(1, r.Imported);
        Assert.True(Directory.Exists(Path.Combine(fx.Dir, "skills", "packs", "alpha")));

        var probe = DiagnosticsRegistry.Default.Probes.OfType<SkillsHealthProbe>().FirstOrDefault();
        Assert.NotNull(probe);
        var result = await probe!.RunAsync(new ProbeContext(TimeSpan.FromSeconds(5), false), CancellationToken.None);
        Assert.Contains(result.Health, h => h.Id == "skills" && h.TitleKey == "health.skills.title");
    }
}
