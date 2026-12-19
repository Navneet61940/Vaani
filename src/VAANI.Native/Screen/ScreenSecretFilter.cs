// Wave 7 (EXC-06): visible screen text that LOOKS like a secret ("password: hunter2", "मेरा पासवर्ड: ...", "mera password ... hai",
// API keys, Bearer tokens, OTP lines) is redacted with VAANI.Security.SecretRedactor before the screen packet reaches any model or
// overlay. Before Wave 7 only UI Automation password fields were hidden (ScreenMerger). Applied in two places:
//   - ScreenMerger.Merge (the real Windows source: OCR lines, UIA names, document text, window title),
//   - RedactingScreenContextSource, a decorator for ANY IScreenContextSource (the lens wiring wraps its source with it).
using VAANI.Brain.Screen;
using VAANI.Security;

namespace VAANI.Native.Screen;

/// <summary>Redacts secret-looking text in a <see cref="ScreenContext"/> (items, OCR words, document text, window title).</summary>
public static class ScreenSecretFilter
{
    /// <summary>Returns the context with every secret value replaced by "[redacted]" and the number of texts that changed.</summary>
    public static (ScreenContext Context, int Redacted) Apply(ScreenContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (!ctx.Ok) return (ctx, 0);
        var count = 0;

        var items = new List<ScreenItem>(ctx.Items.Count);
        foreach (var it in ctx.Items)
        {
            var text = SecretRedactor.Redact(it.Text);
            if (string.Equals(text, it.Text, StringComparison.Ordinal))
            {
                items.Add(it);
                continue;
            }
            count++;
            // a word box of a redacted line keeps its position (grounding) but never its secret text
            var words = it.Words?.Select(w => text.Contains(w.T, StringComparison.Ordinal) ? w : w with { T = SecretRedactor.Mask }).ToList();
            items.Add(it with { Text = text, Words = words });
        }

        var docs = new List<ScreenDocText>(ctx.DocText.Count);
        foreach (var d in ctx.DocText)
        {
            var t = SecretRedactor.Redact(d.Text);
            var n = SecretRedactor.Redact(d.Name);
            if (!string.Equals(t, d.Text, StringComparison.Ordinal) || !string.Equals(n, d.Name, StringComparison.Ordinal)) count++;
            docs.Add(d with { Text = t, Name = n });
        }

        var title = SecretRedactor.Redact(ctx.Window.Title);
        if (!string.Equals(title, ctx.Window.Title, StringComparison.Ordinal)) count++;

        if (count == 0) return (ctx, 0);
        var notes = new List<string>(ctx.Notes) { $"{count} secret-looking text(s) redacted" };
        return (ctx with { Window = ctx.Window with { Title = title }, Items = items, DocText = docs, Notes = notes }, count);
    }
}

/// <summary>Decorator: reads from the inner source and redacts secret-looking text before anyone else sees the packet.</summary>
public sealed class RedactingScreenContextSource : IScreenContextSource
{
    private readonly IScreenContextSource _inner;

    public RedactingScreenContextSource(IScreenContextSource inner) => _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public async Task<ScreenContext?> ReadAsync(CancellationToken ct)
    {
        var ctx = await _inner.ReadAsync(ct).ConfigureAwait(false);
        return ctx is null ? null : ScreenSecretFilter.Apply(ctx).Context;
    }
}
