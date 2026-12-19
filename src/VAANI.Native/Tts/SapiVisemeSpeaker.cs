// SapiVisemeSpeaker (AVATAR wave, AV-b, decision 4): real viseme timelines from SAPI 5 (SpVoice COM) on the Speech_OneCore token category
// (reaches Hemant / Kalpana / David / Mark / Zira; System.Speech does not) or the classic Speech\Voices category.
// Synthesis goes to an SpMemoryStream (22 kHz 16-bit mono), SPEI_VISEME events are collected with ISpEventSource::GetEvents; the audio is
// returned as WAV so the existing player + TimingScheduler release the viseme events by playback position (sync with audio start).
// LPARAM low word = viseme id, LPARAM high word = next viseme, WPARAM high word = duration ms (measured, docs/AVATAR_FACE_RESEARCH.md 2.2).
// Cancellation purges the voice (SVSFPurgeBeforeSpeak) at once. When SAPI cannot be used the call falls back to the wrapped engine and the
// output is labelled LipSyncSource.ApproximateEnvelope: never presented as real lip-sync.
using System.Globalization;
using System.Runtime.InteropServices;

namespace VAANI.Native.Tts;

public sealed class SapiVisemeSpeaker : ISpeechSynthEngine, ILipSyncLatency
{
    public const string OneCoreCategory = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech_OneCore\Voices";
    public const string DesktopCategory = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech\Voices";
    private const int SampleRate = 22050;               // SAFT22kHz16BitMono
    private const int SAFT22kHz16BitMono = 22;
    private const int SPEI_WORD_BOUNDARY = 5, SPEI_PHONEME = 6, SPEI_VISEME = 8;
    private const int SVSFlagsAsync = 1, SVSFPurgeBeforeSpeak = 2;

    private readonly TtsEngineKind _kind;
    private readonly ISpeechSynthEngine? _fallback;
    private double _latencyMs;

    /// <param name="kind">OneCore (Speech_OneCore tokens) or Sapi (classic desktop tokens).</param>
    /// <param name="fallback">Used (and labelled approximate) when SAPI cannot synthesise this voice; null = the failure is thrown.</param>
    public SapiVisemeSpeaker(TtsEngineKind kind = TtsEngineKind.OneCore, ISpeechSynthEngine? fallback = null)
    {
        _kind = kind; _fallback = fallback;
    }

    public TtsEngineKind Kind => _kind;
    public string Category => _kind == TtsEngineKind.OneCore ? OneCoreCategory : DesktopCategory;

    /// <summary>See <see cref="ILipSyncLatency"/>.</summary>
    public double LatencyCompensationMs { get => _latencyMs; set => _latencyMs = LipSyncLatency.Clamp(value); }

    /// <summary>Result of one synthesis with the timeline and the honest lip-sync label.</summary>
    public sealed record Result(byte[] Wav, VisemeTimeline Timeline, string VoiceDescription);

    public async Task<SynthOutput> SynthesizeAsync(VoiceInfo voice, string text, double rate, CancellationToken ct)
    {
        try
        {
            var r = await SynthesizeTimelineAsync(voice, text, rate, ct).ConfigureAwait(false);
            double lat = _latencyMs / 1000.0;
            var events = r.Timeline.Events
                .Select(e => new TtsTimingEvent(TtsTimingKind.Viseme, "v" + e.Id.ToString(CultureInfo.InvariantCulture), 1f, Math.Max(0, e.OffsetSeconds + lat), e.DurationSeconds))
                .ToList();
            return new SynthOutput(r.Wav, events) { LipSync = events.Count > 0 ? LipSyncSource.Visemes : LipSyncSource.ApproximateEnvelope,
                LipSyncNote = events.Count > 0 ? null : "SAPI returned no viseme events for this text" };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (_fallback is not null)
        {
            var o = await _fallback.SynthesizeAsync(voice, text, rate, ct).ConfigureAwait(false);
            return o with { LipSync = LipSyncSource.ApproximateEnvelope, LipSyncNote = "SAPI viseme synthesis failed (" + ex.GetType().Name + ": " + ex.Message + "); loudness envelope only" };
        }
    }

    /// <summary>Synthesises <paramref name="text"/> to memory and returns WAV + the viseme timeline (no latency compensation applied). Never plays anything.</summary>
    public Task<Result> SynthesizeTimelineAsync(VoiceInfo voice, string text, double rate, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
        var th = new Thread(() =>
        {
            try { tcs.SetResult(Run(voice, text, rate, ct)); }
            catch (OperationCanceledException) { tcs.TrySetCanceled(ct); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        }) { IsBackground = true, Name = "vaani-sapi-visemes" };
        th.SetApartmentState(ApartmentState.STA);
        th.Start();
        return tcs.Task;
    }

    // one SAPI synthesis at a time in this process: the late-bound COM binder and SAPI's token objects are shared, and speech is serial anyway
    private static readonly SemaphoreSlim SapiGate = new(1, 1);

    private Result Run(VoiceInfo voice, string text, double rate, CancellationToken ct)
    {
        SapiGate.Wait(ct);
        try { return RunLocked(voice, text, rate, ct); }
        finally { SapiGate.Release(); }
    }

    private Result RunLocked(VoiceInfo voice, string text, double rate, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var voiceType = Type.GetTypeFromProgID("SAPI.SpVoice") ?? throw new InvalidOperationException("SAPI.SpVoice is not registered");
        var memType = Type.GetTypeFromProgID("SAPI.SpMemoryStream") ?? throw new InvalidOperationException("SAPI.SpMemoryStream is not registered");
        var catType = Type.GetTypeFromProgID("SAPI.SpObjectTokenCategory") ?? throw new InvalidOperationException("SAPI.SpObjectTokenCategory is not registered");
        dynamic? v = null;
        try
        {
            dynamic cat = Activator.CreateInstance(catType)!;
            cat.SetId(Category, false);
            dynamic tokens = cat.EnumerateTokens();
            dynamic? chosen = null; string desc = voice.DisplayName;
            int n = tokens.Count;
            for (int i = 0; i < n && chosen is null; i++)
            {
                dynamic tk = tokens.Item(i);
                if (string.Equals((string)tk.Id, voice.Id, StringComparison.OrdinalIgnoreCase)) { chosen = tk; desc = tk.GetDescription(); }
            }
            for (int i = 0; i < n && chosen is null; i++)
            {
                dynamic tk = tokens.Item(i);
                string d = tk.GetDescription();
                if (d.Contains(voice.DisplayName, StringComparison.OrdinalIgnoreCase) || voice.DisplayName.Contains(d, StringComparison.OrdinalIgnoreCase)) { chosen = tk; desc = d; }
            }
            if (chosen is null) throw new InvalidOperationException($"SAPI voice token not found in {Category}: {voice.DisplayName}");

            v = Activator.CreateInstance(voiceType)!;
            dynamic ms = Activator.CreateInstance(memType)!;
            v.Voice = chosen;
            ms.Format.Type = SAFT22kHz16BitMono;
            v.AudioOutputStream = ms;
            v.Rate = (int)Math.Clamp(Math.Round(Math.Log2(Math.Max(0.1, rate)) * 4.0), -10, 10);
            var src = (ISpEventSource)(object)v;
            ulong interest = (1UL << SPEI_VISEME) | (1UL << SPEI_PHONEME) | (1UL << SPEI_WORD_BOUNDARY);
            ulong flagCheck = (1UL << 30) | (1UL << 33);                      // SPFEI_FLAGCHECK is required in every mask
            src.SetInterest(interest | flagCheck, interest | flagCheck);

            v.Speak(text, SVSFlagsAsync);
            while (!(bool)v.WaitUntilDone(30))
            {
                if (ct.IsCancellationRequested)
                {
                    try { v.Speak("", SVSFlagsAsync | SVSFPurgeBeforeSpeak); v.WaitUntilDone(250); } catch (Exception) { }
                    throw new OperationCanceledException(ct);
                }
            }

            var raw = (byte[])ms.GetData();
            var events = ReadVisemes(src);
            double audio = raw.Length / (double)(SampleRate * 2);
            var wav = PcmWavData.Build(ToShorts(raw), SampleRate);
            return new Result(wav, new VisemeTimeline(events, audio, desc), desc);
        }
        finally
        {
            // no FinalReleaseComObject: the SAPI objects are released by the GC (releasing the RCW eagerly raced the dynamic COM binder of other threads)
            v = null;
        }
    }

    private static short[] ToShorts(byte[] raw)
    {
        var s = new short[raw.Length / 2];
        Buffer.BlockCopy(raw, 0, s, 0, s.Length * 2);
        return s;
    }

    private static List<VisemeEvent> ReadVisemes(ISpEventSource src)
    {
        var list = new List<VisemeEvent>();
        int sz = Marshal.SizeOf<SPEVENT>();
        IntPtr mem = Marshal.AllocCoTaskMem(sz * 64);
        try
        {
            while (true)
            {
                src.GetEvents(64, mem, out uint got);
                if (got == 0) break;
                for (int k = 0; k < got; k++)
                {
                    var e = Marshal.PtrToStructure<SPEVENT>(mem + k * sz);
                    if (e.eEventId != SPEI_VISEME) continue;
                    long lp = (long)e.lParam;
                    int id = (int)(lp & 0xFFFF), next = (int)((lp >> 16) & 0xFFFF);
                    int durMs = (int)(((ulong)e.wParam >> 16) & 0xFFFF);
                    if (id < 0 || id >= VisemeEvent.Count) continue;
                    list.Add(new VisemeEvent(id, e.ullAudioStreamOffset / (double)(SampleRate * 2), durMs / 1000.0, next));
                }
            }
        }
        finally { Marshal.FreeCoTaskMem(mem); }
        return list;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SPEVENT
    {
        public ushort eEventId;
        public ushort elParamType;
        public uint ulStreamNum;
        public ulong ullAudioStreamOffset;
        public UIntPtr wParam;
        public IntPtr lParam;
    }

    [ComImport, Guid("BE7A9CCE-5F9E-11D2-960F-00C04F8EE628"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpEventSource
    {
        void SetNotifySink(IntPtr p);
        void SetNotifyWindowMessage(IntPtr h, uint m, UIntPtr w, IntPtr l);
        void SetNotifyCallbackFunction(IntPtr f, UIntPtr w, IntPtr l);
        void SetNotifyCallbackInterface(IntPtr c, UIntPtr w, IntPtr l);
        void SetNotifyWin32Event();
        [PreserveSig] int WaitForNotifyEvent(uint ms);
        IntPtr GetNotifyEventHandle();
        void SetInterest(ulong ullEventInterest, ulong ullQueuedInterest);
        void GetEvents(uint ulCount, IntPtr pEventArray, out uint pulFetched);
        void GetInfo(IntPtr pInfo);
    }
}
