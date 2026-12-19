using System.Collections.ObjectModel;
using System.Globalization;
using VAANI.MicLab.Core;
using VAANI.Native.Stt;

namespace VAANI.MicLab.Ui;

/// <summary>
/// Main view model of Vaani Mic Lab. Wraps the contract (ILabController / ILabAudio / ILabTranscriber ...) by constructor injection.
/// With <c>services == null</c> it is the SAMPLE selftest state: no engine exists, commands do nothing and say so.
/// Audio and controller events arrive on other threads and are marshalled with <see cref="LabServices.Post"/>.
/// </summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly LabServices? _s;
    private readonly Action<Action> _post;
    private readonly List<AccuracyItem> _accItems = new();
    private readonly List<CompareTable> _compareTables = new();
    private readonly Dictionary<string, ReferenceSentence> _refByTake = new();
    private ReferenceSentence? _pendingRef;
    private CancellationTokenSource? _opCts;
    private int _historyNumber;
    private int _modelDescribeSeq;
    private bool _initialized;

    public const double MinDbfs = -60;
    public const int MinSilenceMs = EndpointOptions.MinSilenceMs, MaxSilenceMs = EndpointOptions.MaxSilenceMs;
    public const int MinThreads = TranscribeSettings.MinThreads, MaxThreads = TranscribeSettings.MaxThreads;

    public MainViewModel(LabServices? services, bool isSample = false)
    {
        _s = services;
        IsSample = isSample;
        _post = services?.Post ?? (a => a());
        _threads = Math.Clamp(WhisperNetTranscriber.DefaultThreads, MinThreads, MaxThreads);
        LanguageOptions = new[]
        {
            new LanguageOption(LabLanguage.Auto, "Auto-detect", "Whisper picks the language"),
            new LanguageOption(LabLanguage.Hindi, "Hindi (hi)", "Devanagari output"),
            new LanguageOption(LabLanguage.English, "English (en)", "English output"),
            new LanguageOption(LabLanguage.Hinglish, "Hinglish (Hindi words, Roman letters)", "Hindi decoding with a Roman-script prompt, best effort"),
        };
        _selectedLanguage = LanguageOptions[0];

        RecordCommand = new RelayCommand(ToggleRecord, () => RecordEnabled);
        CancelCommand = new RelayCommand(CancelAll);
        RefreshDevicesCommand = new AsyncRelayCommand(RefreshDevicesAsync, ReportError);
        RoomCheckCommand = new AsyncRelayCommand(RoomCheckAsync, ReportError, () => _s is not null && SelectedDevice is not null && !IsRecording && !IsTranscribing);
        BrowseModelCommand = new RelayCommand(BrowseModel);
        RefreshModelsCommand = new RelayCommand(RefreshModels);
        RetranscribeCommand = new AsyncRelayCommand(RetranscribeAsync, ReportError, () => _s is not null && SelectedHistory is not null && !IsRecording && !IsTranscribing);
        AddToCompareCommand = new RelayCommand(AddToCompare, () => SelectedHistory is not null);
        RunThreadGridCommand = new AsyncRelayCommand(() => RunGridAsync("threads"), ReportError, CanRunCompare);
        RunModelGridCommand = new AsyncRelayCommand(() => RunGridAsync("models"), ReportError, CanRunCompare);
        RunLanguageGridCommand = new AsyncRelayCommand(() => RunGridAsync("languages"), ReportError, CanRunCompare);
        ClearCompareCommand = new RelayCommand(ClearCompare);
        PrevSentenceCommand = new RelayCommand(() => MoveSentence(-1), () => Sentences.Count > 1);
        NextSentenceCommand = new RelayCommand(() => MoveSentence(1), () => Sentences.Count > 1);
        RecordAndScoreCommand = new RelayCommand(RecordAndScore, () => CurrentSentence is not null && (RecordEnabled || IsRecording));
        SyntheticSelfTestCommand = new AsyncRelayCommand(SyntheticSelfTestAsync, ReportError, () => _s is not null && CurrentSentence is not null && !IsRecording && !IsTranscribing);
        SaveReportCommand = new RelayCommand(SaveReport, () => _s?.Session is not null);
        OpenSessionFolderCommand = new RelayCommand(() => OpenFolder(_s?.Session?.Folder), () => _s?.Session is not null);
        RefreshDiagnosticsCommand = new AsyncRelayCommand(RefreshDiagnosticsAsync, ReportError);
        ClearErrorCommand = new RelayCommand(ClearError);

        if (_s is not null)
        {
            _s.Audio.Level += OnLevel;
            _s.Audio.Endpoint += OnEndpoint;
            _s.Audio.Fault += OnFault;
            _s.Controller.StateChanged += OnStateChanged;
            _s.Controller.ResultReady += OnResultReady;
            _s.Controller.Partial += OnPartial;
            _s.Controller.StreamingSummaryReady += OnStreamingSummary;
            foreach (var r in _s.References.All) Sentences.Add(r);
            if (Sentences.Count > 0) { _sentenceIndex = 0; _referenceText = Sentences[0].Text; }
            PushSettings();
        }
    }

    public bool IsSample { get; }
    public bool HasEngine => _s is not null;

    // ------------------------------------------------------------------ commands
    public RelayCommand RecordCommand { get; }
    public RelayCommand CancelCommand { get; }
    public AsyncRelayCommand RefreshDevicesCommand { get; }
    public AsyncRelayCommand RoomCheckCommand { get; }
    public RelayCommand BrowseModelCommand { get; }
    public RelayCommand RefreshModelsCommand { get; }
    public AsyncRelayCommand RetranscribeCommand { get; }
    public RelayCommand AddToCompareCommand { get; }
    public AsyncRelayCommand RunThreadGridCommand { get; }
    public AsyncRelayCommand RunModelGridCommand { get; }
    public AsyncRelayCommand RunLanguageGridCommand { get; }
    public RelayCommand ClearCompareCommand { get; }
    public RelayCommand PrevSentenceCommand { get; }
    public RelayCommand NextSentenceCommand { get; }
    public RelayCommand RecordAndScoreCommand { get; }
    public AsyncRelayCommand SyntheticSelfTestCommand { get; }
    public RelayCommand SaveReportCommand { get; }
    public RelayCommand OpenSessionFolderCommand { get; }
    public AsyncRelayCommand RefreshDiagnosticsCommand { get; }
    public RelayCommand ClearErrorCommand { get; }

    // ------------------------------------------------------------------ input: device
    public ObservableCollection<DeviceItem> Devices { get; } = new();
    private DeviceItem? _selectedDevice;
    public DeviceItem? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (!Set(ref _selectedDevice, value)) return;
            Raise(nameof(DeviceBannerEn)); Raise(nameof(DeviceBannerHi)); Raise(nameof(HasDeviceBanner));
            Raise(nameof(DeviceKindText)); Raise(nameof(DeviceTone)); RaiseRecordState();
            if (_initialized && value is not null) _ = OpenMonitorAsync(value.Index);
        }
    }
    public string? DeviceBannerEn => SelectedDevice?.Device.WarningEn;
    public string? DeviceBannerHi => SelectedDevice?.Device.WarningHi;
    public bool HasDeviceBanner => !string.IsNullOrWhiteSpace(DeviceBannerEn) || !string.IsNullOrWhiteSpace(DeviceBannerHi);
    public string DeviceKindText => SelectedDevice is null ? "no device" : SelectedDevice.Device.Kind switch
    {
        DeviceKind.RdpRemoteAudio => "remote audio (RDP)",
        DeviceKind.Virtual => "virtual device",
        _ => "physical mic",
    };
    public ChipTone DeviceTone => SelectedDevice is null ? ChipTone.Bad : SelectedDevice.Device.Kind == DeviceKind.Physical ? ChipTone.Ok : ChipTone.Warn;

    private string _roomText = "not measured";
    public string RoomText { get => _roomText; internal set => Set(ref _roomText, value); }
    private string _roomVerdictEn = "", _roomVerdictHi = "";
    public string RoomVerdictEn { get => _roomVerdictEn; internal set => Set(ref _roomVerdictEn, value); }
    public string RoomVerdictHi { get => _roomVerdictHi; internal set => Set(ref _roomVerdictHi, value); }
    private bool _roomBusy;
    public bool RoomBusy { get => _roomBusy; private set => Set(ref _roomBusy, value); }

    // ------------------------------------------------------------------ input: model, language, threads
    public ObservableCollection<ModelItem> Models { get; } = new();
    private ModelItem? _selectedModel;
    public ModelItem? SelectedModel
    {
        get => _selectedModel;
        set
        {
            if (!Set(ref _selectedModel, value)) return;
            Raise(nameof(ModelName)); RaiseRecordState(); PushSettings();
            _ = DescribeModelAsync(value?.Path);
        }
    }
    public string ModelName => SelectedModel?.Display ?? "no model";
    private string _modelInfoText = "No model selected.";
    public string ModelInfoText { get => _modelInfoText; internal set => Set(ref _modelInfoText, value); }
    private ModelInfo? _modelInfo;
    public ModelInfo? CurrentModelInfo { get => _modelInfo; private set { _modelInfo = value; Raise(); } }

    public IReadOnlyList<LanguageOption> LanguageOptions { get; }
    private LanguageOption _selectedLanguage;
    public LanguageOption SelectedLanguage
    {
        get => _selectedLanguage;
        set { if (value is not null && Set(ref _selectedLanguage, value)) { Raise(nameof(LanguageHint)); PushSettings(); } }
    }
    public string LanguageHint => SelectedLanguage.Hint;

    private int _threads;
    public int Threads
    {
        get => _threads;
        set { var v = Math.Clamp(value, MinThreads, MaxThreads); if (Set(ref _threads, v)) PushSettings(); else if (value != v) Raise(); }
    }
    public string ThreadsText => _threads.ToString(CultureInfo.InvariantCulture) + " threads";

    private bool _useTemperature;
    public bool UseTemperature { get => _useTemperature; set { if (Set(ref _useTemperature, value)) PushSettings(); } }
    private double _temperature;
    public double Temperature { get => _temperature; set { var v = Math.Round(Math.Clamp(value, 0, 1), 2); if (Set(ref _temperature, v)) PushSettings(); } }
    public string TemperatureText => UseTemperature ? _temperature.ToString("0.00", CultureInfo.InvariantCulture) : "model default";
    private int _beam;
    public int BeamSize { get => _beam; set { var v = Math.Clamp(value, 0, 8); if (Set(ref _beam, v)) { Raise(nameof(BeamText)); PushSettings(); } } }
    public string BeamText => _beam == 0 ? "model default" : _beam.ToString(CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ input: recording
    private bool _autoStop = true;
    public bool AutoStop { get => _autoStop; set { if (Set(ref _autoStop, value)) PushSettings(); } }
    private int _silenceMs = 700;
    public int SilenceMs
    {
        get => _silenceMs;
        set { var v = Math.Clamp(value, MinSilenceMs, MaxSilenceMs); if (Set(ref _silenceMs, v)) { Raise(nameof(SilenceText)); PushSettings(); } else if (v != value) Raise(); }
    }
    public string SilenceText => _silenceMs.ToString(CultureInfo.InvariantCulture) + " ms";
    private double _threshold = 0.02;
    public double Threshold { get => _threshold; set { var v = Math.Round(Math.Clamp(value, 0.005, 0.10), 3); if (Set(ref _threshold, v)) { Raise(nameof(ThresholdText)); PushSettings(); } } }
    public string ThresholdText => _threshold.ToString("0.000", CultureInfo.InvariantCulture) + " RMS";
    private int _maxSeconds = 30;
    public int MaxSeconds { get => _maxSeconds; set { var v = Math.Clamp(value, 5, 60); if (Set(ref _maxSeconds, v)) { Raise(nameof(MaxLengthText)); PushSettings(); } } }
    public string MaxLengthText => _maxSeconds.ToString(CultureInfo.InvariantCulture) + " s";
    private bool _holdMode;
    public bool HoldMode { get => _holdMode; set { if (Set(ref _holdMode, value)) { Raise(nameof(ToggleMode)); Raise(nameof(RecordHint)); PushSettings(); } } }
    public bool ToggleMode { get => !_holdMode; set => HoldMode = !value; }
    private bool _streaming;
    public bool Streaming { get => _streaming; set { if (Set(ref _streaming, value)) PushSettings(); } }
    public string RecordHint => HoldMode ? "Hold Space (or hold the button) to record, release to stop. Esc cancels." : "Space / Enter / click starts and stops. Esc cancels.";

    // ------------------------------------------------------------------ state + record button
    private LabState _state = LabState.Idle;
    public LabState State => _state;
    public bool IsRecording => _state == LabState.Recording;
    public bool IsTranscribing => _state == LabState.Transcribing;
    public bool IsError => _state == LabState.Error;
    public string StateText => _state switch
    {
        LabState.Idle => "idle", LabState.Recording => "recording", LabState.Transcribing => "transcribing", _ => "error",
    };
    public ChipTone StateTone => _state switch
    {
        LabState.Idle => ChipTone.Neutral, LabState.Recording => ChipTone.Pulse, LabState.Transcribing => ChipTone.Primary, _ => ChipTone.Bad,
    };
    public string RecordLabelEn => _state switch { LabState.Recording => "Stop", LabState.Transcribing => "Transcribing...", _ => "Record" };
    public string RecordLabelHi => _state switch { LabState.Recording => "रोकें", LabState.Transcribing => "लिखा जा रहा है", _ => "रिकॉर्ड करें" };
    public string? RecordBlockedReason =>
        _s is null ? "SAMPLE view: no engine is attached"
        : SelectedDevice is null ? "No microphone selected"
        : SelectedModel is null ? "No Whisper model selected (Browse...)"
        : IsTranscribing ? "Transcribing: press Esc to cancel"
        : null;
    public bool RecordEnabled => IsSample || RecordBlockedReason is null || (IsRecording && _s is not null);

    private void RaiseRecordState()
    {
        Raise(nameof(State)); Raise(nameof(IsRecording)); Raise(nameof(IsTranscribing)); Raise(nameof(IsError));
        Raise(nameof(StateText)); Raise(nameof(StateTone)); Raise(nameof(RecordLabelEn)); Raise(nameof(RecordLabelHi));
        Raise(nameof(RecordBlockedReason)); Raise(nameof(RecordEnabled)); Raise(nameof(CanEditInput));
        RecordCommand?.RaiseCanExecuteChanged();
        RecordAndScoreCommand?.RaiseCanExecuteChanged();
        RoomCheckCommand?.RaiseCanExecuteChanged();
        RetranscribeCommand?.RaiseCanExecuteChanged();
        SyntheticSelfTestCommand?.RaiseCanExecuteChanged();
        RaiseCompareState();
    }
    public bool CanEditInput => !IsRecording && !IsTranscribing;

    /// <summary>Sets the displayed state (event handlers and the SAMPLE state use it).</summary>
    internal void SetState(LabState st) { _state = st; RaiseRecordState(); }

    // ------------------------------------------------------------------ live level
    private const double LevelFloor = -96;
    private double _peakDb = LevelFloor, _rmsDb = LevelFloor;
    public double PeakDbfs { get => _peakDb; internal set { if (Set(ref _peakDb, value)) { Raise(nameof(PeakNorm)); Raise(nameof(PeakText)); } } }
    public double RmsDbfs { get => _rmsDb; internal set { if (Set(ref _rmsDb, value)) { Raise(nameof(RmsNorm)); Raise(nameof(RmsText)); } } }
    public double PeakNorm => Norm(_peakDb);
    public double RmsNorm => Norm(_rmsDb);
    public string PeakText => Fmt.Db(_peakDb);
    public string RmsText => Fmt.Db(_rmsDb);
    public static double Norm(double db) => Math.Clamp((db - MinDbfs) / -MinDbfs, 0, 1);
    private bool _speech;
    public bool SpeechDetected { get => _speech; internal set { if (Set(ref _speech, value)) Raise(nameof(SpeechText)); } }
    public string SpeechText => _speech ? "speech detected" : "no speech";
    private bool _noSignal;
    public bool NoSignal { get => _noSignal; internal set => Set(ref _noSignal, value); }
    private bool _clipping;
    public bool Clipping { get => _clipping; internal set => Set(ref _clipping, value); }
    public const string NoSignalTextEn = "NO SIGNAL: the input has been digitally silent for 3 s. Check the device, the mute switch and the Windows microphone privacy setting.";
    public const string NoSignalTextHi = "कोई सिग्नल नहीं: इनपुट पूरी तरह शांत है। डिवाइस और म्यूट जाँचें।";
    public const string ClippingTextEn = "CLIPPING: the input is too loud. Lower the input volume.";
    public const string ClippingTextHi = "क्लिपिंग: आवाज़ बहुत तेज़ है। इनपुट वॉल्यूम कम करें।";

    // ------------------------------------------------------------------ current result
    private bool _hasResult;
    public bool HasResult { get => _hasResult; internal set { if (Set(ref _hasResult, value)) Raise(nameof(ShowEmptyResult)); } }
    public bool ShowEmptyResult => !_hasResult && string.IsNullOrEmpty(_errorText);
    private string _resultText = "";
    public string ResultText { get => _resultText; internal set => Set(ref _resultText, value); }
    private string _resultLanguage = "";
    public string ResultLanguage { get => _resultLanguage; internal set => Set(ref _resultLanguage, value); }
    private string _resultConfidence = "";
    public string ResultConfidence { get => _resultConfidence; internal set => Set(ref _resultConfidence, value); }
    private string _resultAudio = "";
    public string ResultAudio { get => _resultAudio; internal set => Set(ref _resultAudio, value); }
    private string _resultRtf = "";
    public string ResultRtf { get => _resultRtf; internal set => Set(ref _resultRtf, value); }
    private string _resultEngine = "";
    public string ResultEngine { get => _resultEngine; internal set => Set(ref _resultEngine, value); }
    private string _afterSpeech = "";
    public string AfterSpeechText { get => _afterSpeech; internal set => Set(ref _afterSpeech, value); }
    private IReadOnlyList<TimingSegment> _segments = Array.Empty<TimingSegment>();
    public IReadOnlyList<TimingSegment> TimingSegments { get => _segments; internal set => Set(ref _segments, value); }
    private string _errorText = "";
    public string ErrorText { get => _errorText; internal set { if (Set(ref _errorText, value)) { Raise(nameof(HasError)); Raise(nameof(ShowEmptyResult)); } } }
    public bool HasError => !string.IsNullOrEmpty(_errorText);
    private string _partialText = "";
    public string PartialText { get => _partialText; internal set { if (Set(ref _partialText, value)) Raise(nameof(HasPartial)); } }
    public bool HasPartial => !string.IsNullOrEmpty(_partialText);
    private string _partialLatency = "";
    public string PartialLatencyText { get => _partialLatency; internal set => Set(ref _partialLatency, value); }

    // ------------------------------------------------------------------ history
    public ObservableCollection<HistoryItem> History { get; } = new();
    private HistoryItem? _selectedHistory;
    public HistoryItem? SelectedHistory
    {
        get => _selectedHistory;
        set { if (Set(ref _selectedHistory, value)) { RetranscribeCommand.RaiseCanExecuteChanged(); AddToCompareCommand.RaiseCanExecuteChanged(); } }
    }

    // ------------------------------------------------------------------ compare
    public ObservableCollection<HistoryItem> CompareTakes { get; } = new();
    private HistoryItem? _selectedCompareTake;
    public HistoryItem? SelectedCompareTake { get => _selectedCompareTake; set { if (Set(ref _selectedCompareTake, value)) RaiseCompareState(); } }
    public ObservableCollection<CompareRowVm> CompareRows { get; } = new();
    private string _compareStatus = "Add a take from History, then run a grid.";
    public string CompareStatus { get => _compareStatus; internal set => Set(ref _compareStatus, value); }
    private bool _compareBusy;
    private bool CanRunCompare() => _s is not null && SelectedCompareTake is not null && !IsRecording && !IsTranscribing && !_compareBusy;
    private void RaiseCompareState()
    {
        RunThreadGridCommand?.RaiseCanExecuteChanged(); RunModelGridCommand?.RaiseCanExecuteChanged(); RunLanguageGridCommand?.RaiseCanExecuteChanged();
    }

    // ------------------------------------------------------------------ accuracy lab
    public ObservableCollection<ReferenceSentence> Sentences { get; } = new();
    private int _sentenceIndex = -1;
    public ReferenceSentence? CurrentSentence => _sentenceIndex >= 0 && _sentenceIndex < Sentences.Count ? Sentences[_sentenceIndex] : null;
    public string SentencePosition => CurrentSentence is null ? "no sentences" : (_sentenceIndex + 1) + " / " + Sentences.Count;
    public string SentenceHeader => CurrentSentence is null ? "" : CurrentSentence.Id + "  |  " + CurrentSentence.Language + "  |  " + CurrentSentence.Category + (CurrentSentence.Hard ? "  |  hard" : "");
    private string _referenceText = "";
    public string ReferenceText { get => _referenceText; set => Set(ref _referenceText, value); }
    public ObservableCollection<AccuracyRowVm> AccuracyRows { get; } = new();
    public ObservableCollection<LanguageAverageVm> LanguageAverages { get; } = new();
    public ObservableCollection<AccuracyRowVm> WorstRows { get; } = new();
    private string _accuracyOverall = "No scored sentences yet.";
    public string AccuracyOverall { get => _accuracyOverall; internal set => Set(ref _accuracyOverall, value); }
    private string _accuracyStatus = "";
    public string AccuracyStatus { get => _accuracyStatus; internal set => Set(ref _accuracyStatus, value); }
    private string _reportStatus = "";
    public string ReportStatus { get => _reportStatus; internal set => Set(ref _reportStatus, value); }
    public const string SyntheticLabel = "Self-test (SYNTHETIC voice, not a human)";

    // ------------------------------------------------------------------ diagnostics + errors
    public ObservableCollection<string> Errors { get; } = new();
    private string _diagCpu = "", _diagModel = "", _diagDll = "", _diagThreads = "";
    public string DiagCpu { get => _diagCpu; internal set => Set(ref _diagCpu, value); }
    public string DiagThreads { get => _diagThreads; internal set => Set(ref _diagThreads, value); }
    public string DiagModel { get => _diagModel; internal set => Set(ref _diagModel, value); }
    public string DiagWhisperDll { get => _diagDll; internal set => Set(ref _diagDll, value); }
    public string SessionFolder => _s?.Session?.Folder ?? (IsSample ? "(SAMPLE: no session folder)" : "(no session)");
    public string LogPath => _s?.Session?.LogPath ?? (IsSample ? "(SAMPLE: no log)" : "(no log)");

    // ================================================================== behaviour
    public async Task InitializeAsync()
    {
        if (_s is null) return;
        await RefreshDevicesAsync().ConfigureAwait(true);
        RefreshModels();
        _initialized = true;
        if (SelectedDevice is not null) _ = OpenMonitorAsync(SelectedDevice.Index);
        await RefreshDiagnosticsAsync().ConfigureAwait(true);
    }

    public TranscribeSettings BuildSettings() => new(SelectedModel?.Path ?? "", SelectedLanguage.Value, _threads, null,
        UseTemperature ? (float)_temperature : null, _beam == 0 ? null : _beam);

    public RecorderOptions BuildRecorder() => new(HoldMode ? RecordMode.HoldToTalk : RecordMode.Toggle, AutoStop,
        new EndpointOptions(_silenceMs, _threshold, 60, _maxSeconds * 1000, 300));

    private void PushSettings()
    {
        Raise(nameof(ThreadsText)); Raise(nameof(TemperatureText)); Raise(nameof(SilenceText)); Raise(nameof(ThresholdText));
        Raise(nameof(MaxLengthText));
        if (_s is null) return;
        _s.Controller.Settings = BuildSettings();
        _s.Controller.Recorder = BuildRecorder();
        _s.Controller.StreamingEnabled = Streaming;
    }

    // ---- devices
    private async Task RefreshDevicesAsync()
    {
        if (_s is null) { ReportError(new InvalidOperationException("No engine attached (SAMPLE view).")); return; }
        var keep = SelectedDevice?.Device.Name;
        var list = await Task.Run(() => _s.Audio.ListDevices()).ConfigureAwait(true);
        Devices.Clear();
        foreach (var d in list) Devices.Add(new DeviceItem(d));
        SelectedDevice = Devices.FirstOrDefault(d => d.Device.Name == keep) ?? Devices.FirstOrDefault(d => d.Device.Kind == DeviceKind.Physical) ?? Devices.FirstOrDefault();
        if (Devices.Count == 0) AddError("No capture device found. Check that a microphone is connected and enabled in Windows Sound settings.");
    }

    private async Task OpenMonitorAsync(int index)
    {
        if (_s is null || IsRecording) return;
        try
        {
            var r = await Task.Run(() => _s.Audio.OpenMonitor(index)).ConfigureAwait(true);
            if (!r.Started) AddError("Microphone monitor did not open (" + r.Failure + "): " + r.Detail);
        }
        catch (Exception e) { ReportError(e); }
    }

    private async Task RoomCheckAsync()
    {
        if (_s is null) return;
        RoomBusy = true; RoomText = "measuring 1.5 s - stay quiet..."; RoomVerdictEn = ""; RoomVerdictHi = "";
        try
        {
            if (SelectedDevice is not null && !_s.Audio.IsMonitoring) await OpenMonitorAsync(SelectedDevice.Index).ConfigureAwait(true);
            var r = await _s.Audio.RoomCheckAsync(TimeSpan.FromSeconds(1.5), CancellationToken.None).ConfigureAwait(true);
            if (!string.IsNullOrEmpty(r.Error)) { RoomText = "failed"; AddError("Room check failed: " + r.Error); }
            else RoomText = "noise floor " + Fmt.Db(r.NoiseFloorDbfs) + ", peak " + Fmt.Db(r.PeakDbfs);
            RoomVerdictEn = r.VerdictEn; RoomVerdictHi = r.VerdictHi;
        }
        finally { RoomBusy = false; }
    }

    // ---- models
    public void RefreshModels()
    {
        if (_s is null) return;
        var keep = SelectedModel?.Path;
        IReadOnlyList<string> found;
        try { found = _s.Models.FindModels(); }
        catch (Exception e) { ReportError(e); return; }
        Models.Clear();
        foreach (var p in found) Models.Add(new ModelItem(p));
        SelectedModel = Models.FirstOrDefault(m => string.Equals(m.Path, keep, StringComparison.OrdinalIgnoreCase)) ?? Models.FirstOrDefault();
        if (Models.Count == 0)
            ModelInfoText = "No ggml-*.bin model found in: " + string.Join("; ", _s.Models.Folders) + ". Use Browse...";
    }

    private void BrowseModel()
    {
        if (_s?.BrowseModel is null) { ReportError(new InvalidOperationException("Browse is not available here.")); return; }
        string? p;
        try { p = _s.BrowseModel(); } catch (Exception e) { ReportError(e); return; }
        if (string.IsNullOrWhiteSpace(p)) return;
        var item = Models.FirstOrDefault(m => string.Equals(m.Path, p, StringComparison.OrdinalIgnoreCase));
        if (item is null) { item = new ModelItem(p); Models.Add(item); }
        SelectedModel = item;
    }

    private async Task DescribeModelAsync(string? path)
    {
        var seq = ++_modelDescribeSeq;
        CurrentModelInfo = null;
        if (_s is null || string.IsNullOrEmpty(path)) return;
        ModelInfoText = "Checking model file (size + hash)...";
        try
        {
            var info = await Task.Run(() => _s.Transcriber.DescribeModel(path)).ConfigureAwait(true);
            if (seq != _modelDescribeSeq) return;
            CurrentModelInfo = info;
            ModelInfoText = info.Usable
                ? Fmt.Bytes(info.SizeBytes) + "  |  sha256 " + info.Sha256Prefix + "...  |  ggml header OK"
                : "NOT USABLE: " + (info.Problem ?? "unknown problem") + "  (" + Fmt.Bytes(info.SizeBytes) + ")";
            await RefreshDiagnosticsAsync().ConfigureAwait(true);
        }
        catch (Exception e) { if (seq == _modelDescribeSeq) { ModelInfoText = "Model check failed: " + e.Message; ReportError(e); } }
    }

    // ---- record
    private void ToggleRecord()
    {
        if (_s is null) { AddError("SAMPLE view: no engine is attached, nothing was recorded."); return; }
        if (IsRecording) { _s.Controller.StopRecording(); return; }
        StartRecord(null);
    }

    private void StartRecord(ReferenceSentence? scoreRef)
    {
        if (_s is null) return;
        var reason = RecordBlockedReason;
        if (reason is not null) { AddError(reason); return; }
        PushSettings();
        ErrorText = "";
        _pendingRef = scoreRef;
        if (!_s.Controller.StartRecording(SelectedDevice!.Index))
        {
            _pendingRef = null;
            AddError(_s.Controller.LastError ?? ("Recording could not start (state " + _s.Controller.State + ")."));
        }
    }

    /// <summary>Hold-to-talk: key / mouse down.</summary>
    public void HoldPress() { if (_s is not null && HoldMode && !IsRecording && !IsTranscribing) StartRecord(null); }
    /// <summary>Hold-to-talk: key / mouse up.</summary>
    public void HoldRelease() { if (_s is not null && HoldMode && IsRecording) _s.Controller.StopRecording(); }

    private void CancelAll()
    {
        if (_s is null) return;
        _pendingRef = null;
        if (IsRecording) _s.Controller.CancelRecording();
        else if (IsTranscribing) { _opCts?.Cancel(); _s.Controller.CancelTranscription(); }
        else if (IsError) ClearError();
    }

    private void ClearError() { _s?.Controller.ClearError(); ErrorText = ""; }

    // ---- events from other threads
    private void OnLevel(SignalStatus st) => _post(() =>
    {
        PeakDbfs = st.Level.PeakDbfs; RmsDbfs = st.Level.RmsDbfs;
        SpeechDetected = st.SpeechDetected; NoSignal = st.NoSignal; Clipping = st.ClippingWarning;
    });
    private void OnEndpoint(EndpointEvent e) => _post(() =>
    {
        if (e == EndpointEvent.SpeechStarted) SpeechDetected = true;
        else if (e is EndpointEvent.SpeechEnded or EndpointEvent.MaxLengthReached) SpeechDetected = false;
    });
    private void OnFault(string msg) => _post(() => AddError("Audio fault: " + msg));
    private void OnStateChanged(LabStateChange c) => _post(() =>
    {
        _state = c.To;
        if (c.To == LabState.Recording) { PartialText = ""; PartialLatencyText = ""; StreamingSummaryText = ""; }
        if (c.To == LabState.Error) { _pendingRef = null; AddError(c.Detail ?? _s?.Controller.LastError ?? "Unknown error"); }
        RaiseRecordState();
    });
    private void OnPartial(PartialResult p) => _post(() =>
    {
        PartialText = p.Text;
        PartialLatencyText = "partial #" + p.Sequence + "  |  " + Fmt.Seconds(p.AudioSeconds) + " audio  |  latency " + Fmt.Ms(p.LatencyMs);
    });
    private void OnStreamingSummary(StreamingSummary s, Take t) => _post(() => StreamingSummaryText = DescribeStreaming(s));
    public static string DescribeStreaming(StreamingSummary s) =>
        "Streaming: " + s.Partials + " partials, mean partial latency " + Fmt.Ms(s.MeanPartialLatencyMs) + ". Final text after stop: full transcription "
        + Fmt.Ms(s.FinalLatencyMs) + " vs streaming " + Fmt.Ms(s.StreamingFinalLatencyMs) + " (saved " + Fmt.Ms(s.SavedMs) + "). " + s.Note;
    private string _streamingSummary = "";
    public string StreamingSummaryText { get => _streamingSummary; internal set { if (Set(ref _streamingSummary, value)) Raise(nameof(HasStreamingSummary)); } }
    public bool HasStreamingSummary => !string.IsNullOrEmpty(_streamingSummary);

    private void OnResultReady(TranscribeResult r, Take t) => _post(() => AcceptResult(r, t, false, null));

    // ---- result handling
    private void AcceptResult(TranscribeResult r, Take t, bool synthetic, ReferenceSentence? scoreRef)
    {
        if (r.Cancelled) { AccuracyStatus = "Cancelled."; _pendingRef = null; return; }
        ShowResult(r);
        if (History.Any(h => ReferenceEquals(h.Result, r))) return;
        scoreRef ??= _pendingRef; _pendingRef = null;
        if (scoreRef is not null) _refByTake[t.Id] = scoreRef;
        var item = new HistoryItem(++_historyNumber, t, r, synthetic, scoreRef?.Id);
        History.Insert(0, item);
        SelectedHistory = item;
        if (scoreRef is not null && r.Ok) ScoreInto(scoreRef, r.Text, t.Id, synthetic, r);
        else if (scoreRef is not null) AccuracyStatus = "Not scored: " + r.Error;
    }

    private void ShowResult(TranscribeResult r)
    {
        HasResult = true;
        if (r.Ok) { ErrorText = ""; ResultText = r.Text; }
        else { ResultText = ""; ErrorText = r.Error ?? "transcription failed (no error text)"; AddError(ErrorText, showInCard: false); }
        ResultLanguage = Fmt.Lang(r.DetectedLanguage);
        ResultConfidence = "confidence " + (r.Confidence * 100).ToString("0", CultureInfo.InvariantCulture) + " %";
        ResultAudio = Fmt.Seconds(r.AudioSeconds) + " audio";
        ResultRtf = "RTF " + Fmt.Rtf(r.RealtimeFactor);
        ResultEngine = r.Engine + (r.Settings.ModelPath.Length > 0 ? "  |  " + System.IO.Path.GetFileName(r.Settings.ModelPath) : "") + "  |  " + r.Settings.Language + "  |  " + r.Settings.Threads + " threads";
        var t = r.Timings;
        TimingSegments = new[]
        {
            new TimingSegment("record", Math.Max(0, t.RecordMs - t.VadTailMs), ChipTone.Primary),
            new TimingSegment("VAD tail", t.VadTailMs, ChipTone.Warn),
            new TimingSegment("model load", t.ModelLoadMs, ChipTone.Neutral),
            new TimingSegment("transcribe", t.TranscribeMs, ChipTone.Pulse),
        };
        AfterSpeechText = "You wait " + Fmt.Ms(t.AfterSpeechMs) + " after you stop speaking (VAD tail + load + transcribe)";
    }

    // ---- re-transcribe
    private async Task RetranscribeAsync()
    {
        if (_s is null || SelectedHistory is null) return;
        var item = SelectedHistory;
        PushSettings();
        _opCts = new CancellationTokenSource();
        var r = await _s.Controller.RetranscribeAsync(item.Take, BuildSettings(), _opCts.Token).ConfigureAwait(true);
        if (r is null) { AddError("Re-transcribe returned no result (controller state: " + _s.Controller.State + ")."); return; }
        var sref = _refByTake.TryGetValue(item.Take.Id, out var rf) ? rf : null;
        if (!History.Any(h => ReferenceEquals(h.Result, r))) AcceptResult(r, item.Take, item.Synthetic, sref);
        else ShowResult(r);
    }

    // ---- compare
    private void AddToCompare()
    {
        if (SelectedHistory is null) return;
        if (!CompareTakes.Contains(SelectedHistory)) CompareTakes.Add(SelectedHistory);
        SelectedCompareTake = SelectedHistory;
        CompareStatus = "Take #" + SelectedHistory.Number + " added. Choose a grid to run.";
    }

    private async Task RunGridAsync(string kind)
    {
        if (_s is null || SelectedCompareTake is null) return;
        var number = SelectedCompareTake.Number;
        var take = SelectedCompareTake.Take;
        var baseline = BuildSettings();
        IReadOnlyList<TranscribeSettings> variants = kind switch
        {
            "threads" => _s.Compare.Grid(baseline, new[] { 4, 8, 12, 14 }, null, null),
            "models" => _s.Compare.Grid(baseline, null, Models.Select(m => m.Path).ToList(), null),
            _ => _s.Compare.Grid(baseline, null, null, new[] { LabLanguage.Auto, LabLanguage.Hindi, LabLanguage.English, LabLanguage.Hinglish }),
        };
        _refByTake.TryGetValue(take.Id, out var reference);
        _compareBusy = true; RaiseCompareState();
        _opCts = new CancellationTokenSource();
        CompareStatus = "Running " + variants.Count + " variants of take #" + number + " one after the other...";
        try
        {
            var progress = new Progress<CompareRow>(row => CompareRows.Add(CompareRowVm.From(row)));
            var table = await _s.Compare.RunAsync(take, variants, reference, progress, _opCts.Token).ConfigureAwait(true);
            _compareTables.Add(table);
            CompareStatus = "Done: " + table.Rows.Count + " rows for take #" + number + ".";
        }
        finally { _compareBusy = false; RaiseCompareState(); }
    }

    private void ClearCompare() { CompareRows.Clear(); _compareTables.Clear(); CompareStatus = "Cleared."; }

    // ---- accuracy
    internal void LoadSampleSentences(IEnumerable<ReferenceSentence> items)
    {
        Sentences.Clear();
        foreach (var i in items) Sentences.Add(i);
        _sentenceIndex = Sentences.Count > 0 ? 0 : -1;
        ReferenceText = CurrentSentence?.Text ?? "";
        Raise(nameof(CurrentSentence)); Raise(nameof(SentencePosition)); Raise(nameof(SentenceHeader));
    }

    private void MoveSentence(int delta)
    {
        if (Sentences.Count == 0) return;
        _sentenceIndex = (_sentenceIndex + delta + Sentences.Count) % Sentences.Count;
        ReferenceText = CurrentSentence!.Text;
        Raise(nameof(CurrentSentence)); Raise(nameof(SentencePosition)); Raise(nameof(SentenceHeader));
    }

    private ReferenceSentence EditedReference() => CurrentSentence! with { Text = string.IsNullOrWhiteSpace(ReferenceText) ? CurrentSentence.Text : ReferenceText.Trim() };

    private void RecordAndScore()
    {
        if (_s is null || CurrentSentence is null) return;
        if (IsRecording) { _s.Controller.StopRecording(); return; }
        AccuracyStatus = "Recording: read the sentence above aloud...";
        StartRecord(EditedReference());
    }

    private async Task SyntheticSelfTestAsync()
    {
        if (_s is null || CurrentSentence is null) return;
        var reference = EditedReference();
        var voice = await _s.Synthetic.SynthesizeAsync(reference.Text, reference.Language, CancellationToken.None).ConfigureAwait(true);
        if (!voice.Ok) { AccuracyStatus = "Synthetic voice failed: " + voice.Error; AddError("Synthetic voice failed: " + voice.Error); return; }
        AccuracyStatus = "Transcribing SYNTHETIC voice '" + voice.VoiceName + "' (not a human)...";
        var ms = voice.Pcm16k.Length * 1000.0 / Take.SampleRate;
        var take = new Take("synthetic-" + Guid.NewGuid().ToString("N")[..8], DateTimeOffset.Now, voice.Pcm16k, StopReason.User,
            "SYNTHETIC: " + voice.VoiceName, ms, 0, null, false, false, null);
        PushSettings();
        _opCts = new CancellationTokenSource();
        var r = await _s.Controller.RetranscribeAsync(take, BuildSettings(), _opCts.Token).ConfigureAwait(true);
        if (r is null) { AddError("Synthetic self-test returned no result (controller state: " + _s.Controller.State + ")."); return; }
        if (History.Any(h => ReferenceEquals(h.Result, r))) { ShowResult(r); if (r.Ok) ScoreInto(reference, r.Text, take.Id, true, r); }
        else AcceptResult(r, take, true, reference);
    }

    private void ScoreInto(ReferenceSentence reference, string hypothesis, string? takeId, bool synthetic, TranscribeResult? result)
    {
        if (_s is null) return;
        try
        {
            var item = _s.Score(reference, hypothesis, takeId, synthetic, result);
            _accItems.RemoveAll(a => a.Reference.Id == reference.Id && a.Synthetic == synthetic);
            _accItems.Add(item);
            RebuildAccuracy();
            AccuracyStatus = (synthetic ? "SYNTHETIC voice, not a human: " : "") + reference.Id + "  WER " + Fmt.Pct(item.Wer.Rate) + "  CER " + Fmt.Pct(item.Cer.Rate);
        }
        catch (Exception e) { ReportError(e); }
    }

    private void RebuildAccuracy()
    {
        if (_s is null) return;
        var sum = _s.Summarize(_accItems);
        AccuracyRows.Clear(); foreach (var a in sum.Items) AccuracyRows.Add(AccuracyRowVm.From(a));
        LanguageAverages.Clear(); foreach (var l in sum.PerLanguage) LanguageAverages.Add(LanguageAverageVm.From(l));
        WorstRows.Clear(); foreach (var w in sum.Worst) WorstRows.Add(AccuracyRowVm.From(w));
        AccuracyOverall = sum.Items.Count + " scored  |  overall WER " + Fmt.Pct(sum.OverallWer) + "  |  CER " + Fmt.Pct(sum.OverallCer);
    }

    private void SaveReport()
    {
        if (_s?.Session is null) return;
        try
        {
            var sum = _accItems.Count > 0 ? _s.Summarize(_accItems) : null;
            var paths = _s.Session.WriteReport(sum, _compareTables, _s.Controller.StreamingSummaries);
            ReportStatus = "Saved: " + string.Join("; ", paths);
        }
        catch (Exception e) { ReportStatus = "Report failed: " + e.Message; ReportError(e); }
    }

    private void OpenFolder(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return;
        try
        {
            if (_s?.OpenFolder is null) throw new InvalidOperationException("Opening folders is not available here.");
            System.IO.Directory.CreateDirectory(folder);
            _s.OpenFolder(folder);
        }
        catch (Exception e) { ReportError(e); }
    }

    // ---- diagnostics + errors
    private async Task RefreshDiagnosticsAsync()
    {
        if (_s?.Diagnostics is null) return;
        var model = CurrentModelInfo; var thr = _threads; var d = _s.Diagnostics;
        var snap = await Task.Run(() => d(model, thr)).ConfigureAwait(true);
        DiagCpu = snap.Cpu + "  (" + snap.LogicalCores + " logical cores)";
        DiagThreads = snap.ThreadsUsed + " threads";
        DiagModel = snap.ModelPath.Length == 0 ? "(no model)" : snap.ModelPath + "  |  " + Fmt.Bytes(snap.ModelSizeBytes) + "  |  sha256 " + snap.ModelShaPrefix;
        DiagWhisperDll = snap.WhisperDllPath;
        foreach (var e in snap.RecentErrors) if (!Errors.Contains(e)) Errors.Add(e);
        Raise(nameof(SessionFolder)); Raise(nameof(LogPath));
    }

    public void AddError(string text, bool showInCard = true)
    {
        Errors.Insert(0, DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + text);
        while (Errors.Count > 50) Errors.RemoveAt(Errors.Count - 1);
        if (showInCard) ErrorText = text;
        try { _s?.Session?.Log("ERROR " + text); } catch { /* the log write itself failed: the error is still on screen and in the list */ }
    }

    private void ReportError(Exception e) => AddError(e.GetType().Name + ": " + e.Message);

    public void Dispose()
    {
        if (_s is not null)
        {
            _s.Audio.Level -= OnLevel; _s.Audio.Endpoint -= OnEndpoint; _s.Audio.Fault -= OnFault;
            _s.Controller.StateChanged -= OnStateChanged; _s.Controller.ResultReady -= OnResultReady; _s.Controller.Partial -= OnPartial;
            _s.Controller.StreamingSummaryReady -= OnStreamingSummary;
        }
        _opCts?.Cancel(); _opCts?.Dispose();
    }
}
