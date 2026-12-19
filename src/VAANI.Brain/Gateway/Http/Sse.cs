// Server-sent events line parser + per-wire stream state base. Line handling follows the SSE format (event:/data:/blank line,
// ':' comments), extending the inline loop of src/VAANI.Connectors/RuntimeConnectors.cs lines 271-304 with multi-line data and a
// flush for streams that end without a trailing blank line.
using System.Text;

namespace VAANI.Brain.Gateway.Http;

public sealed record SseEvent(string? Event, string Data);

public sealed class SseLineParser
{
    private string? _event;
    private readonly StringBuilder _data = new();
    private bool _hasData;

    /// <summary>Feeds one line; returns a completed event when a blank line ends one.</summary>
    public SseEvent? Accept(string line)
    {
        if (line.Length == 0) return Dispatch();
        if (line[0] == ':') return null;

        var colon = line.IndexOf(':');
        var field = colon < 0 ? line : line[..colon];
        var value = colon < 0 ? string.Empty : line[(colon + 1)..];
        if (value.StartsWith(' ')) value = value[1..];

        switch (field)
        {
            case "event":
                _event = value;
                break;
            case "data":
                if (_hasData) _data.Append('\n');
                _data.Append(value);
                _hasData = true;
                break;
        }
        return null;
    }

    /// <summary>Returns a pending event at end of stream (no trailing blank line), else null.</summary>
    public SseEvent? Flush() => Dispatch();

    private SseEvent? Dispatch()
    {
        SseEvent? ev = _hasData ? new SseEvent(_event, _data.ToString()) : null;
        _event = null;
        _data.Clear();
        _hasData = false;
        return ev;
    }
}

/// <summary>Accumulated state of one streamed completion.</summary>
public abstract class WireStreamState
{
    private readonly StringBuilder _text = new();

    public int? TokensIn { get; protected set; }
    public int? TokensOut { get; protected set; }
    public string? FinishReason { get; protected set; }
    public string? Model { get; protected set; }

    /// <summary>True when the wire's end marker was seen.</summary>
    public bool Done { get; protected set; }

    /// <summary>Provider-reported or parse error (unredacted; the provider base redacts it).</summary>
    public string? Error { get; protected set; }

    public string Text => _text.ToString();

    /// <summary>Handles one event; returns the text delta (or null).</summary>
    public string? Accept(SseEvent ev)
    {
        var delta = OnEvent(ev);
        if (!string.IsNullOrEmpty(delta)) _text.Append(delta);
        return delta;
    }

    protected abstract string? OnEvent(SseEvent ev);

    /// <summary>Called at end of stream; a wire without an explicit end marker may decide completion here.</summary>
    public virtual void OnEndOfStream() { }
}
