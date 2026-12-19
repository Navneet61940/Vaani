// SK 2026-12-14: unsafe zips are INERT. Each sample (zip-slip, absolute / drive / UNC paths, alternate data streams, device names, links,
// duplicates, bombs, too many / too large entries, too deep nesting, a non-zip) fails the whole zip, writes nothing outside the staging folder,
// leaves nothing in the library, and says why in plain words.
using System.IO.Compression;
using VAANI.Skills;
using Xunit;

namespace VAANI.Tests.Skills;

public class SkillZipSafetyTests
{
    public static IEnumerable<object[]> SlipNames => new[]
    {
        "../evil.txt", "../../outside/SKILL.md", "skills/../../evil.md", "/etc/passwd", "\\Windows\\win.ini", "C:/Windows/evil.txt", "C:evil.txt",
        "//server/share/x.md", "\\\\server\\share\\x.md", "skills/x/SKILL.md:hidden", "CON", "skills/nul/SKILL.md", "aux.md", "COM1.txt", "LPT9.md",
        "skills/x/evil.", "skills/x /SKILL.md", "skills/a\u0001b/SKILL.md", "skills/a|b.md", "skills/a<b.md",
    }.Select(n => new object[] { n });

    [Theory]
    [MemberData(nameof(SlipNames))]
    public void An_unsafe_entry_name_is_refused_before_anything_is_written(string name)
    {
        using var t = new SkTemp();
        var zip = new ZipBuilder().Skill("skills/good", "good", "A good skill. Use when testing.").File(name, "pwned").Save(t.P("src", "slip.zip"));
        var dest = t.P("out");
        var e = Assert.Throws<SkillImportException>(() => SafeExtract.ExtractZip(zip, dest, ExtractLimits.Default, CancellationToken.None));
        Assert.Equal(ImportFailure.Unsafe, e.Code);
        Assert.Empty(Directory.EnumerateFiles(dest, "*", SearchOption.AllDirectories));      // the good entry was not written either
        Assert.False(File.Exists(t.P("evil.txt")));
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "evil.txt")));
    }

    [Theory]
    [InlineData(unchecked((int)0xA1FF0000))]   // unix symlink (S_IFLNK | 0777)
    [InlineData(0x400)]                         // Windows FILE_ATTRIBUTE_REPARSE_POINT
    public void A_link_entry_is_refused(int attributes)
    {
        using var t = new SkTemp();
        var zip = new ZipBuilder().Skill("skills/good", "good", "A good skill. Use when testing.").Attr("skills/good/link", "C:/Windows/System32", attributes).Save(t.P("src", "link.zip"));
        var e = Assert.Throws<SkillImportException>(() => SafeExtract.ExtractZip(zip, t.P("out"), ExtractLimits.Default, CancellationToken.None));
        Assert.Equal(ImportFailure.Unsafe, e.Code);
        Assert.Contains("link", e.Message);
    }

    [Fact]
    public void A_duplicate_name_is_refused_even_in_another_case()
    {
        using var t = new SkTemp();
        var zip = new ZipBuilder().File("skills/a/SKILL.md", "one").File("Skills/A/skill.md", "two").Save(t.P("src", "dup.zip"));
        Assert.Equal(ImportFailure.Unsafe, Assert.Throws<SkillImportException>(() => SafeExtract.ExtractZip(zip, t.P("out"), ExtractLimits.Default, CancellationToken.None)).Code);
    }

    [Fact]
    public void A_highly_compressed_entry_is_a_zip_bomb()
    {
        using var t = new SkTemp();
        var zip = new ZipBuilder().Skill("skills/a", "a", "A skill. Use when testing.").Bytes("skills/a/zeros.bin", new byte[8 * 1024 * 1024], CompressionLevel.SmallestSize).Save(t.P("src", "bomb.zip"));
        Assert.True(new FileInfo(zip).Length < 100_000);
        var e = Assert.Throws<SkillImportException>(() => SafeExtract.ExtractZip(zip, t.P("out"), ExtractLimits.Default, CancellationToken.None));
        Assert.Equal(ImportFailure.ZipBomb, e.Code);
        Assert.Empty(Directory.EnumerateFiles(t.P("out"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Too_many_entries_are_refused()
    {
        using var t = new SkTemp();
        var b = new ZipBuilder();
        for (var i = 0; i < 30; i++) b.File($"f{i}.md", "x");
        var zip = b.Save(t.P("src", "many.zip"));
        Assert.Equal(ImportFailure.TooManyFiles, Assert.Throws<SkillImportException>(() => SafeExtract.ExtractZip(zip, t.P("out"), new ExtractLimits { MaxEntries = 20 }, CancellationToken.None)).Code);
    }

    [Fact]
    public void A_too_large_entry_and_a_too_large_total_are_refused()
    {
        using var t = new SkTemp();
        var rnd = new Random(7);
        var big = new byte[300_000]; rnd.NextBytes(big);
        var zip = new ZipBuilder().Bytes("a.bin", big).Bytes("b.bin", big).Save(t.P("src", "big.zip"));
        Assert.Equal(ImportFailure.TooLarge, Assert.Throws<SkillImportException>(() => SafeExtract.ExtractZip(zip, t.P("o1"), new ExtractLimits { MaxEntryBytes = 200_000 }, CancellationToken.None)).Code);
        Assert.Equal(ImportFailure.TooLarge, Assert.Throws<SkillImportException>(() => SafeExtract.ExtractZip(zip, t.P("o2"), new ExtractLimits { MaxTotalBytes = 500_000 }, CancellationToken.None)).Code);
        Assert.Equal(ImportFailure.TooLarge, Assert.Throws<SkillImportException>(() => SafeExtract.ExtractZip(zip, t.P("o3"), new ExtractLimits { MaxZipBytes = 1000 }, CancellationToken.None)).Code);
    }

    [Fact]
    public void A_file_that_is_not_a_zip_is_reported_as_not_a_zip()
    {
        using var t = new SkTemp();
        var f = t.P("src", "fake.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, "this is not a zip at all");
        Assert.Equal(ImportFailure.NotAZip, Assert.Throws<SkillImportException>(() => SafeExtract.ExtractZip(f, t.P("out"), ExtractLimits.Default, CancellationToken.None)).Code);
        Assert.Equal(ImportFailure.NotFound, Assert.Throws<SkillImportException>(() => SafeExtract.ExtractZip(t.P("missing.zip"), t.P("out2"), ExtractLimits.Default, CancellationToken.None)).Code);
    }

    [Fact]
    public void A_safe_zip_extracts_exactly_its_files()
    {
        using var t = new SkTemp();
        var zip = Kits.Plugin("alpha").Save(t.P("src", "alpha.zip"));
        var n = SafeExtract.ExtractZip(zip, t.P("out"), ExtractLimits.Default, CancellationToken.None);
        Assert.True(n > 0);
        Assert.True(File.Exists(t.P("out", ".claude-plugin", "plugin.json")));
        Assert.True(File.Exists(t.P("out", "skills", "alpha-alpha", "SKILL.md")));
        Assert.Equal(9, Directory.EnumerateFiles(t.P("out"), "*", SearchOption.AllDirectories).Count());
    }

    [Theory]
    [InlineData("skills/x/SKILL.md", "skills/x/SKILL.md")]
    [InlineData("skills\\x\\SKILL.md", "skills/x/SKILL.md")]
    [InlineData("a//b.md", "a/b.md")]
    public void Safe_names_are_normalised(string name, string expected) => Assert.Equal(expected, SafeExtract.SafeRelative(name, 240, out _));

    [Fact]
    public void A_name_longer_than_the_limit_is_refused() => Assert.Null(SafeExtract.SafeRelative(new string('a', 300) + ".md", 240, out _));

    [Fact]
    public async Task Through_the_library_an_unsafe_zip_leaves_nothing_behind()
    {
        using var t = new SkTemp();
        var lib = Kits.Library(t);
        var zip = Kits.Plugin("good").File("../../../escape.md", "x").Save(t.P("src", "evil.zip"));
        var r = await lib.ImportZipsAsync(new[] { zip }, null, CancellationToken.None);
        var item = Assert.Single(r.Items);
        Assert.False(item.Ok);
        Assert.Contains("unsafe", item.Message);
        Assert.Empty(lib.Packs());
        Assert.Empty(Directory.EnumerateFileSystemEntries(lib.PacksDir));
        Assert.True(!Directory.Exists(lib.StagingDir) || !Directory.EnumerateFileSystemEntries(lib.StagingDir).Any());
        Assert.False(File.Exists(Path.Combine(t.Dir, "escape.md")));
        Assert.False(File.Exists(Path.Combine(t.Profile, "escape.md")));
    }

    [Fact]
    public async Task A_zip_of_pack_zips_is_unpacked_one_level_but_a_third_level_is_refused()
    {
        using var t = new SkTemp();
        var inner1 = Kits.Plugin("one").ToBytes();
        var inner2 = Kits.Plugin("two").ToBytes();
        var outer = new ZipBuilder().Bytes("one-1.0.0.zip", inner1).Bytes("two-1.0.0.zip", inner2).Save(t.P("src", "bundle.zip"));
        var lib = Kits.Library(t);
        var r = await lib.ImportZipsAsync(new[] { outer }, null, CancellationToken.None);
        Assert.Equal(2, r.Imported);
        Assert.Equal(new[] { "one", "two" }, lib.Packs().Select(p => p.Id).OrderBy(x => x));

        var deeper = new ZipBuilder().Bytes("bundle.zip", File.ReadAllBytes(outer)).Save(t.P("src2", "deeper.zip"));
        using var t2 = new SkTemp();
        var r2 = await Kits.Library(t2).ImportZipsAsync(new[] { deeper }, null, CancellationToken.None);
        Assert.Equal(0, r2.Imported);
        Assert.Contains("zips inside zips", Assert.Single(r2.Items).Message);
    }
}
