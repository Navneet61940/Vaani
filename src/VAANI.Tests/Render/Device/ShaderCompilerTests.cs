using VAANI.Render.Device;
using VAANI.Render.Shaders;
using Xunit;

namespace VAANI.Tests.Render.Device;

public sealed class ShaderCompilerTests
{
    [Fact]
    public void RealAvatarShaderSource_CompilesBothStages()
    {
        var vs = ShaderCompiler.Compile(AvatarShaderSource.Hlsl, AvatarShaderSource.VertexEntryPoint, AvatarShaderSource.VertexProfile, AvatarShaderSource.SourceName);
        Assert.True(vs.Success, vs.ErrorMessage);
        Assert.NotNull(vs.Bytecode);
        Assert.True(vs.Bytecode!.Length > 100);
        Assert.Null(vs.ErrorMessage);

        var ps = ShaderCompiler.Compile(AvatarShaderSource.Hlsl, AvatarShaderSource.PixelEntryPoint, AvatarShaderSource.PixelProfile, AvatarShaderSource.SourceName);
        Assert.True(ps.Success, ps.ErrorMessage);
        Assert.True(ps.Bytecode!.Length > 100);
    }

    [Fact]
    public void ShaderSource_DeclaresBrandRimNoSpecularAndRowMajorPalette()
    {
        var src = AvatarShaderSource.Hlsl;
        Assert.Contains("row_major float4x4 Palette[MAX_JOINTS]", src);
        Assert.Contains("#define MAX_JOINTS 128", src);
        Assert.Contains("float4 MorphWeights[MAX_MORPH_TARGETS / 4]", src);
        Assert.Contains("SV_VertexID", src);
        Assert.DoesNotContain("reflect(", src);   // no Phong / Blinn specular
        Assert.DoesNotContain("halfway", src, StringComparison.OrdinalIgnoreCase);
    }

    private const string BrokenHlsl = """
        float4 VSMain(float3 p : POSITION) : SV_Position { return float4(p, 1.0f) + undefinedSymbol; }
        float4 PSMain() : SV_Target { return float4(1, 0, 0, 1); }
        """;

    [Fact]
    public void CompileError_ReturnsFailureWithCompilerMessage()
    {
        var r = ShaderCompiler.Compile(BrokenHlsl, "VSMain", "vs_5_0", "broken.hlsl");
        Assert.False(r.Success);
        Assert.Null(r.Bytecode);
        Assert.NotNull(r.ErrorMessage);
        Assert.Contains("error X", r.ErrorMessage);
        Assert.Contains("undefinedSymbol", r.ErrorMessage);
        Assert.Contains("broken.hlsl", r.ErrorMessage);

        // valid source, missing entry point: the compiler's own message names the entry point
        var missingEntry = ShaderCompiler.Compile(AvatarShaderSource.Hlsl, "NoSuchEntry", "ps_5_0", AvatarShaderSource.SourceName);
        Assert.False(missingEntry.Success);
        Assert.Contains("error X", missingEntry.ErrorMessage);
        Assert.Contains("NoSuchEntry", missingEntry.ErrorMessage);
    }

    [Fact]
    public void CompileOrThrow_AndAvatarDrawPassCreate_ThrowShaderCompileExceptionWithCompilerMessage()
    {
        var ex = Assert.Throws<ShaderCompileException>(() => ShaderCompiler.CompileOrThrow(BrokenHlsl, "VSMain", "vs_5_0", "broken.hlsl"));
        Assert.Contains("error X", ex.CompilerMessage);
        Assert.Contains("undefinedSymbol", ex.CompilerMessage);
        Assert.Contains(ex.CompilerMessage, ex.Message);

        using var device = D3DDevice.Create(DevicePreference.Warp);
        int baseline = device.Resources.LiveCount;
        var passEx = Assert.Throws<ShaderCompileException>(() => AvatarDrawPass.Create(device, BrokenHlsl, "broken.hlsl"));
        Assert.Contains("error X", passEx.CompilerMessage);
        Assert.Equal("VSMain", passEx.EntryPoint);
        Assert.Equal(baseline, device.Resources.LiveCount); // nothing created / leaked on failure
    }
}
