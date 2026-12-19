// "Did we miss anything" is measured, not claimed: inventories are parsed, the atlas' used commands are diffed against them, and the report names
// every gap. These tests pin the mechanics; the numbers themselves are in data/osatlas/dist/COVERAGE.md (osatlas coverage).
using VAANI.OsAtlas;
using Xunit;

namespace VAANI.Tests.Atlas;

public class AtlasCoverageTests
{
    private static IReadOnlyList<Inventory> Inventories() =>
        Directory.EnumerateFiles(Path.Combine(AtlasFx.DataDir(), "inventories"), "*.txt").OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => AtlasCoverage.ParseInventory(f, File.ReadAllText(f))).ToList();

    [Fact]
    public void Inventory_headers_and_items_are_parsed_and_missing_tools_are_left_out()
    {
        var inv = AtlasCoverage.ParseInventory("x.txt", "# inventory: demo\n# os: windows11,windows10\n# kind: test\nipconfig\tpresent\nwinget\tmissing\nnetsh\tpresent\nipconfig\tpresent\n");
        Assert.Equal("demo", inv.Name);
        Assert.Equal(new[] { "windows11", "windows10" }, inv.Os);
        Assert.Equal(new[] { "ipconfig", "netsh" }, inv.Items);
    }

    [Fact]
    public void All_six_named_inventories_exist_and_are_not_empty()
    {
        var names = Inventories().Select(i => i.Name).ToList();
        foreach (var n in new[] { "windows_pwsh", "windows_exe", "linux_commands", "macos_tools", "android_adb", "ios_surfaces" }) Assert.Contains(n, names);
        Assert.All(Inventories(), i => { Assert.NotEmpty(i.Items); Assert.NotEmpty(i.Os); });
    }

    [Fact]
    public void Coverage_counts_what_the_variants_really_use()
    {
        var inv = new Inventory("t", new[] { "windows11" }, "k", new[] { "netsh", "ipconfig", "Get-NetIPAddress", "Format-Volume", "nosuchtool" });
        var d = AtlasCoverage.Diff(AtlasCatalog.Shipped, inv);
        Assert.Contains("netsh", d.CoveredItems);
        Assert.Contains("Get-NetIPAddress", d.CoveredItems);
        Assert.Contains("nosuchtool", d.Missing);
        Assert.Contains("Format-Volume", d.Missing);
        Assert.Equal(d.Total, d.Covered + d.Missing.Count);
        Assert.InRange(d.Percent, 0, 100);
    }

    [Fact]
    public void Multi_word_adb_items_are_matched()
    {
        var d = AtlasCoverage.Diff(AtlasCatalog.Shipped, new Inventory("a", new[] { "android" }, "k", new[] { "dumpsys battery", "pm list packages", "settings get" }));
        Assert.Equal(3, d.Covered);
    }

    [Fact]
    public void Every_inventory_has_measurable_coverage()
    {
        foreach (var inv in Inventories())
        {
            var d = AtlasCoverage.Diff(AtlasCatalog.Shipped, inv);
            Assert.True(d.Covered > 0, inv.Name);
        }
    }

    [Fact]
    public void The_matrix_counts_every_action_once_per_os_and_lists_the_gaps_with_reasons()
    {
        var m = AtlasCoverage.Matrix(AtlasCatalog.Shipped);
        Assert.Equal(8, m.Count);
        Assert.All(m, c => Assert.Equal(AtlasCatalog.Shipped.Actions.Count, c.Available + c.NotAvailable));
        Assert.Equal(0, m.Single(c => c.Os == "ios").Commands);
        Assert.All(m.SelectMany(c => c.Gaps), g => Assert.DoesNotContain(": missing", g));
    }

    [Fact]
    public void The_report_has_the_matrix_the_gaps_and_the_inventory_table()
    {
        var r = AtlasCoverage.Report(AtlasCatalog.Shipped, Inventories());
        Assert.Contains("## Per OS", r);
        Assert.Contains("## Gaps", r);
        Assert.Contains("| windows_pwsh |", r);
        Assert.Contains("| net.ip.show |", r);
    }
}
