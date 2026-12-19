using System.Diagnostics;
using System.Text;

namespace VAANI.AI;

public sealed record EmbeddedModelRecommendation(
    string ModelId,
    string FileName,
    double SizeGb,
    int RecommendedGpuLayersFor2GbVram,
    int ContextSize,
    string Notes);

public sealed record HybridComputeBudget(
    int MaxVramMb,
    int GpuLayers,
    int CpuThreads,
    int ContextSize,
    int BatchSize,
    string ModeLabel);

/// <summary>
/// Zero-external-dependency embedded basic brain provider for VAANI.
/// Runs a bundled 1B–3B quantized GGUF model directly via a local llama-cli binary
/// using a hybrid 2 GB VRAM + System RAM + CPU budget — no Ollama, LM Studio,
/// or Cloud API required.
/// </summary>
public sealed class EmbeddedBasicBrainProvider : IRuntimeProvider
{
    public const int DefaultVramBudgetMb = 2048;

    public static IReadOnlyList<EmbeddedModelRecommendation> RecommendedEmbeddedModels { get; } =
    [
        new("qwen2.5-1.5b-instruct-q4_k_m", "Qwen2.5-1.5B-Instruct-Q4_K_M.gguf", 1.12, 16, 2048,
            "Best all-round basic brain (English + Hindi/Hinglish); fits comfortably in 2 GB VRAM + RAM + CPU."),
        new("llama-3.2-1b-instruct-q4_k_m", "Llama-3.2-1B-Instruct-Q4_K_M.gguf", 0.81, 16, 2048,
            "Ultra-fast everyday chat; fits almost entirely inside 2 GB VRAM with minimal RAM."),
        new("smollm2-1.7b-instruct-q4_k_m", "SmolLM2-1.7B-Instruct-Q4_K_M.gguf", 1.06, 16, 2048,
            "Strong conversational clarity in hybrid 2 GB VRAM + RAM + CPU mode."),
        new("gemma-3-1b-it-q4_k_m", "gemma-3-1b-it-Q4_K_M.gguf", 0.81, 16, 2048,
            "Compact multilingual conversational brain."),
        new("qwen2.5-3b-instruct-q4_k_m", "Qwen2.5-3B-Instruct-Q4_K_M.gguf", 1.93, 12, 2048,
            "Higher intelligence hybrid split: ~12 layers on 2 GB VRAM + remaining layers in System RAM + CPU.")
    ];

    private readonly string[] _searchDirectories;
    private readonly int _vramBudgetMb;

    public EmbeddedBasicBrainProvider(IEnumerable<string>? searchDirectories = null, int vramBudgetMb = DefaultVramBudgetMb)
    {
        _vramBudgetMb = Math.Clamp(vramBudgetMb, 0, 2048);
        _searchDirectories = searchDirectories?.ToArray() ??
        [
            Path.Combine(AppContext.BaseDirectory, "models", "brain"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Vaani", "Models", "brain")
        ];
    }

    public string Name => "Embedded Basic Brain (Hybrid 2GB VRAM+RAM+CPU)";
    public string ProviderKind => "Embedded In-App GGUF";
    public string Endpoint => "local://models/brain";

    public static HybridComputeBudget ComputeHybridBudget(int availableVramMb, int logicalCores, double modelSizeGb = 1.1)
    {
        var cappedVram = Math.Clamp(availableVramMb, 0, DefaultVramBudgetMb);
        var threads = Math.Clamp(logicalCores > 2 ? logicalCores - 2 : logicalCores, 1, 8);

        if (cappedVram < 512)
        {
            return new HybridComputeBudget(0, 0, threads, 2048, 256, "RAM + CPU Only");
        }

        // Split layers between 2 GB VRAM cap and System RAM + CPU
        var gpuLayers = modelSizeGb switch
        {
            <= 1.0 => cappedVram >= 1536 ? 18 : 10,
            <= 1.5 => cappedVram >= 1536 ? 16 : 8,
            _ => cappedVram >= 1536 ? 12 : 6
        };

        return new HybridComputeBudget(
            MaxVramMb: cappedVram,
            GpuLayers: gpuLayers,
            CpuThreads: threads,
            ContextSize: 2048,
            BatchSize: 256,
            ModeLabel: $"Hybrid ({cappedVram} MB VRAM + RAM + {threads} CPU threads)");
    }

    public (string? ModelPath, string? RunnerPath) DiscoverEmbeddedAssets()
    {
        string? modelPath = null;
        string? runnerPath = null;

        foreach (var dir in _searchDirectories)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;

            modelPath ??= Directory.EnumerateFiles(dir, "*.gguf", SearchOption.TopDirectoryOnly)
                .OrderBy(f => new FileInfo(f).Length)
                .FirstOrDefault();

            if (runnerPath is null)
            {
                var cli = Path.Combine(dir, "llama-cli.exe");
                if (File.Exists(cli)) runnerPath = cli;
            }
        }

        return (modelPath, runnerPath);
    }

    public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default)
    {
        var (modelPath, runnerPath) = DiscoverEmbeddedAssets();
        if (modelPath is not null && runnerPath is not null)
        {
            var fi = new FileInfo(modelPath);
            var sizeGb = fi.Length / (1024.0 * 1024.0 * 1024.0);
            var budget = ComputeHybridBudget(_vramBudgetMb, Environment.ProcessorCount, sizeGb);
            return Task.FromResult(new ProviderHealthStatus(
                Name,
                ProviderKind,
                modelPath,
                IsReachable: true,
                LatencyMs: 0,
                StatusDetail: $"Ready — {budget.ModeLabel}, {fi.Name} ({sizeGb:F2} GB)",
                ActiveModel: Path.GetFileNameWithoutExtension(fi.Name)));
        }

        var missing = modelPath is null && runnerPath is null
            ? "Drop a 1B-3B .gguf model + llama-cli.exe into models/brain/ (built-in conversation mind active meanwhile)."
            : modelPath is null
                ? "Embedded runner found; drop a 1B-3B .gguf file into models/brain/."
                : $"Model '{Path.GetFileName(modelPath)}' found; drop llama-cli.exe into models/brain/ to activate.";

        return Task.FromResult(new ProviderHealthStatus(
            Name,
            ProviderKind,
            Endpoint,
            IsReachable: false,
            LatencyMs: 0,
            StatusDetail: missing));
    }

    public Task<ChatCompletionResponse> GenerateAsync(ChatCompletionRequest request, CancellationToken ct = default)
        => GenerateStreamAsync(request, _ => Task.CompletedTask, ct);

    public async Task<ChatCompletionResponse> GenerateStreamAsync(
        ChatCompletionRequest request,
        Func<string, Task> onToken,
        CancellationToken ct = default)
    {
        var (modelPath, runnerPath) = DiscoverEmbeddedAssets();
        if (modelPath is null || runnerPath is null)
        {
            return new ChatCompletionResponse(
                false,
                Name,
                "embedded-basic-brain",
                string.Empty,
                "Embedded GGUF brain assets not bundled in models/brain/ yet.",
                "EMBEDDED_BRAIN_NOT_BUNDLED");
        }

        var fi = new FileInfo(modelPath);
        var sizeGb = fi.Length / (1024.0 * 1024.0 * 1024.0);
        var budget = ComputeHybridBudget(_vramBudgetMb, Environment.ProcessorCount, sizeGb);
        var promptText = BuildChatMlPrompt(request);

        var psi = new ProcessStartInfo
        {
            FileName = runnerPath,
            WorkingDirectory = Path.GetDirectoryName(runnerPath) ?? AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        psi.ArgumentList.Add("-m");
        psi.ArgumentList.Add(modelPath);
        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add(promptText);
        psi.ArgumentList.Add("-n");
        psi.ArgumentList.Add(Math.Clamp(request.MaxTokens, 64, 512).ToString());
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(budget.ContextSize.ToString());
        psi.ArgumentList.Add("-b");
        psi.ArgumentList.Add(budget.BatchSize.ToString());
        psi.ArgumentList.Add("-t");
        psi.ArgumentList.Add(budget.CpuThreads.ToString());
        psi.ArgumentList.Add("-ngl");
        psi.ArgumentList.Add(budget.GpuLayers.ToString());
        psi.ArgumentList.Add("--temp");
        psi.ArgumentList.Add(Math.Clamp(request.Temperature, 0.0, 1.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--no-display-prompt");
        psi.ArgumentList.Add("--simple-io");

        var sw = Stopwatch.StartNew();
        using var proc = new Process { StartInfo = psi };
        try
        {
            if (!proc.Start())
            {
                return new ChatCompletionResponse(false, Name, fi.Name, string.Empty, "Failed to start embedded llama-cli runner.");
            }

            var stderrTask = proc.StandardError.ReadToEndAsync(ct);
            var sb = new StringBuilder();
            var buf = new char[64];
            long? ttft = null;

            while (!ct.IsCancellationRequested)
            {
                var read = await proc.StandardOutput.ReadAsync(buf.AsMemory(0, buf.Length), ct).ConfigureAwait(false);
                if (read <= 0) break;

                ttft ??= sw.ElapsedMilliseconds;
                var chunk = new string(buf, 0, read);
                sb.Append(chunk);
                await onToken(chunk).ConfigureAwait(false);
            }

            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            sw.Stop();

            var content = sb.ToString().Trim();
            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(content))
            {
                return new ChatCompletionResponse(
                    false,
                    Name,
                    fi.Name,
                    string.Empty,
                    $"Embedded runner exited ({proc.ExitCode}): {stderr.Trim()}");
            }

            return new ChatCompletionResponse(
                true,
                Name,
                Path.GetFileNameWithoutExtension(fi.Name),
                content,
                null,
                Metrics: new InferenceMetrics(
                    TtftMs: ttft ?? sw.ElapsedMilliseconds,
                    TurnaroundMs: sw.ElapsedMilliseconds,
                    QueueWaitMs: 0,
                    CompletionTokens: Math.Max(1, content.Length / 4),
                    TotalTokens: Math.Max(1, (promptText.Length + content.Length) / 4),
                    TokensPerSecond: sw.Elapsed.TotalSeconds > 0 ? (content.Length / 4.0) / sw.Elapsed.TotalSeconds : 0,
                    FinishReason: "stop",
                    TimingLabel: budget.ModeLabel));
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(proc);
            throw;
        }
        catch (Exception ex)
        {
            TryKillProcessTree(proc);
            return new ChatCompletionResponse(false, Name, fi.Name, string.Empty, ex.Message);
        }
    }

    private static string BuildChatMlPrompt(ChatCompletionRequest req)
    {
        var sb = new StringBuilder();
        sb.Append("<|im_start|>system\n").Append(req.SystemPrompt).Append("<|im_end|>\n");
        if (req.History is not null)
        {
            foreach (var turn in req.History.TakeLast(6))
            {
                var role = turn.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user";
                sb.Append("<|im_start|>").Append(role).Append('\n').Append(turn.Content).Append("<|im_end|>\n");
            }
        }
        sb.Append("<|im_start|>user\n").Append(req.Prompt).Append("<|im_end|>\n<|im_start|>assistant\n");
        return sb.ToString();
    }

    private static void TryKillProcessTree(Process proc)
    {
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }
}
