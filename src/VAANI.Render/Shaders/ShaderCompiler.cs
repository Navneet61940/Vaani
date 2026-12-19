using SharpGen.Runtime;
using Vortice.D3DCompiler;
using Vortice.Direct3D;

namespace VAANI.Render.Shaders;

/// <summary>Outcome of one HLSL compile. On failure <see cref="ErrorMessage"/> is the compiler's own text (never swallowed).</summary>
public sealed record ShaderCompileResult(bool Success, byte[]? Bytecode, string? ErrorMessage);

/// <summary>An HLSL compile failed; <see cref="CompilerMessage"/> is the D3DCompiler output verbatim.</summary>
public sealed class ShaderCompileException : Exception
{
    public ShaderCompileException(string sourceName, string entryPoint, string profile, string compilerMessage)
        : base($"Shader '{sourceName}' {entryPoint} ({profile}) failed to compile: {compilerMessage}")
    {
        SourceName = sourceName;
        EntryPoint = entryPoint;
        Profile = profile;
        CompilerMessage = compilerMessage;
    }

    public string SourceName { get; }
    public string EntryPoint { get; }
    public string Profile { get; }
    public string CompilerMessage { get; }
}

/// <summary>Runtime HLSL compilation through d3dcompiler_47 (Vortice.D3DCompiler).</summary>
public static class ShaderCompiler
{
    /// <summary>Compiles <paramref name="source"/>; returns Success=false with the compiler message instead of throwing on HLSL errors.</summary>
    public static ShaderCompileResult Compile(string source, string entryPoint, string profile, string sourceName)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(entryPoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);

        Blob? code = null;
        Blob? errors = null;
        try
        {
            Result hr;
            try
            {
                hr = Compiler.Compile(source, null!, null!, entryPoint, sourceName, profile,
                    ShaderFlags.OptimizationLevel3 | ShaderFlags.EnableStrictness, out code, out errors);
            }
            catch (SharpGenException ex)
            {
                hr = ex.ResultCode;
            }

            string? message = errors is not null && errors.BufferSize > 0 ? errors.AsString().TrimEnd('\0', '\r', '\n', ' ') : null;
            if (hr.Failure || code is null || code.BufferSize == 0)
            {
                return new ShaderCompileResult(false, null,
                    string.IsNullOrEmpty(message) ? $"D3DCompile failed with HRESULT 0x{hr.Code:X8} and no compiler message." : message);
            }
            return new ShaderCompileResult(true, code.AsBytes(), null);
        }
        finally
        {
            code?.Dispose();
            errors?.Dispose();
        }
    }

    /// <summary>Compiles or throws <see cref="ShaderCompileException"/> carrying the compiler message.</summary>
    public static byte[] CompileOrThrow(string source, string entryPoint, string profile, string sourceName)
    {
        var r = Compile(source, entryPoint, profile, sourceName);
        if (!r.Success) throw new ShaderCompileException(sourceName, entryPoint, profile, r.ErrorMessage!);
        return r.Bytecode!;
    }
}
