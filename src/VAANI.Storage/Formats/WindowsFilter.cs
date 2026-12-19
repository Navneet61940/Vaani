// Owner 2026-12-15 ("if any new file type comes, she adds it herself"): Windows' own text filters (IFilter, the ones Windows Search uses). Windows ships
// filters for many formats, and every app that is installed with a Windows Search filter (Office, PDF readers, CAD / e-mail / e-book apps ...) registers
// one for ITS formats: a file type Vaani has no reader for is still read when this PC has a filter for it, with no change to Vaani. Read only; a filter
// that fails or is missing gives null (the caller says why).
using System.Runtime.InteropServices;
using System.Text;

namespace VAANI.Storage.Formats;

public static class WindowsFilter
{
    [Flags]
    private enum IFILTER_INIT : uint
    {
        CANON_PARAGRAPHS = 1, HARD_LINE_BREAKS = 2, CANON_HYPHENS = 4, CANON_SPACES = 8, APPLY_INDEX_ATTRIBUTES = 16, APPLY_OTHER_ATTRIBUTES = 32,
        INDEXING_ONLY = 64, SEARCH_LINKS = 128, FILTER_OWNED_VALUE_OK = 512,
    }

    private enum CHUNKSTATE { CHUNK_TEXT = 1, CHUNK_VALUE = 2, CHUNK_FILTER_OWNED_VALUE = 4 }
    private enum CHUNK_BREAKTYPE { CHUNK_NO_BREAK = 0, CHUNK_EOW = 1, CHUNK_EOS = 2, CHUNK_EOP = 3, CHUNK_EOC = 4 }

    [StructLayout(LayoutKind.Sequential)]
    private struct FULLPROPSPEC
    {
        public Guid guidPropSet;
        public uint ulKind;
        public IntPtr propIdOrName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STAT_CHUNK
    {
        public uint idChunk;
        public CHUNK_BREAKTYPE breakType;
        public CHUNKSTATE flags;
        public uint locale;
        public FULLPROPSPEC attribute;
        public uint idChunkSource;
        public uint cwcStartSource;
        public uint cwcLenSource;
    }

    [ComImport, Guid("89BCB740-6119-101A-BCB7-00DD010655AF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFilter
    {
        [PreserveSig] int Init(IFILTER_INIT grfFlags, uint cAttributes, IntPtr aAttributes, out uint pdwFlags);
        [PreserveSig] int GetChunk(out STAT_CHUNK pStat);
        [PreserveSig] int GetText(ref uint pcwcBuffer, [Out, MarshalAs(UnmanagedType.LPArray)] char[] awcBuffer);
        [PreserveSig] int GetValue(out IntPtr ppPropValue);
        [PreserveSig] int BindRegion(IntPtr origPos, ref Guid riid, out IntPtr ppunk);
    }

    [DllImport("query.dll", CharSet = CharSet.Unicode)]
    private static extern int LoadIFilter(string pwcsPath, IntPtr pUnkOuter, out IntPtr ppIUnk);

    private const int FILTER_E_END_OF_CHUNKS = unchecked((int)0x80041700);
    private const int FILTER_E_NO_MORE_TEXT = unchecked((int)0x80041701);
    private const int FILTER_E_NO_TEXT = unchecked((int)0x80041705);
    private const int FILTER_S_LAST_TEXT = 0x00041709;

    /// <summary>True when Windows has a text filter registered for this file's type (the plain-text "null" filter does not count).</summary>
    public static bool HasFilter(string path) => Read(path, probeOnly: true) is not null;

    /// <summary>The text Windows' filter for this file type gives, or null (no filter, the filter failed, or no text). Runs on its own STA thread (some
    /// filters need one); <paramref name="ct"/> is checked between chunks.</summary>
    public static string? Read(string path, CancellationToken ct = default) => Read(path, false, ct);

    private static string? Read(string path, bool probeOnly, CancellationToken ct = default)
    {
        string? result = null;
        var t = new Thread(() =>
        {
            try { result = ReadOnThisThread(path, probeOnly, ct); } catch (Exception) { result = null; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        t.Join();
        return result;
    }

    private static string? ReadOnThisThread(string path, bool probeOnly, CancellationToken ct)
    {
        if (LoadIFilter(Path.GetFullPath(path), IntPtr.Zero, out var unk) != 0 || unk == IntPtr.Zero) return null;
        object? obj = null;
        try
        {
            obj = Marshal.GetObjectForIUnknown(unk);
            if (obj is not IFilter f) return null;
            // the null filter (no real filter for the type) reads nothing useful for binary files; it identifies itself by its CLSID through IPersist,
            // which we do not query: a binary file read by it simply gives no text and the caller goes on
            var init = IFILTER_INIT.CANON_PARAGRAPHS | IFILTER_INIT.HARD_LINE_BREAKS | IFILTER_INIT.CANON_HYPHENS | IFILTER_INIT.CANON_SPACES
                | IFILTER_INIT.APPLY_INDEX_ATTRIBUTES | IFILTER_INIT.INDEXING_ONLY;
            if (f.Init(init, 0, IntPtr.Zero, out _) < 0) return null;
            if (probeOnly) return "";
            var sb = new StringBuilder();
            var buf = new char[16 * 1024];
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var hr = f.GetChunk(out var chunk);
                if (hr == FILTER_E_END_OF_CHUNKS || hr < 0) break;
                if ((chunk.flags & CHUNKSTATE.CHUNK_TEXT) == 0) continue;
                if (chunk.breakType is CHUNK_BREAKTYPE.CHUNK_EOP or CHUNK_BREAKTYPE.CHUNK_EOC or CHUNK_BREAKTYPE.CHUNK_EOS && sb.Length > 0) sb.Append('\n');
                while (true)
                {
                    uint n = (uint)buf.Length;
                    var th = f.GetText(ref n, buf);
                    if (th == FILTER_E_NO_MORE_TEXT || th == FILTER_E_NO_TEXT || th < 0) break;
                    sb.Append(buf, 0, (int)Math.Min(n, (uint)buf.Length));
                    if (th == FILTER_S_LAST_TEXT) break;
                }
            }
            var text = sb.ToString().Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            return text.Length == 0 ? null : text;
        }
        finally
        {
            if (obj is not null) { try { Marshal.ReleaseComObject(obj); } catch (Exception) { } }
            Marshal.Release(unk);
        }
    }
}
