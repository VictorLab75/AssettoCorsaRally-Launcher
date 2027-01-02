using System.Collections.ObjectModel;
using System.Windows.Input;
using AcrLauncher.Core;
using Avalonia.Media;
using Avalonia.Threading;

namespace AcrLauncher.App;

public sealed class VoiceModelItem(WhisperModel model)
{
    public WhisperModel Model => model;
    public override string ToString() => L.T(model.Label) + " · " + model.SizeText;
}

public sealed record VoiceMicItem(int Id, string Name)
{
    public override string ToString() => Id < 0 ? L.T("Default microphone") : Name;
}

/// <summary>A game word heard in speech. Replaced: what was said was too far off, so the closest game word took its place.</summary>
public sealed class VoiceChip(VoiceWord word, string category, bool final)
{
    public string Text => word.Token;
    public bool Replaced => word.Replaced;
    public string Tip => word.Replaced ? L.F("Heard \"{0}\": replaced by the closest game word", word.Heard) : L.F("Heard \"{0}\"", word.Heard);
    public double Opacity => final ? 1 : 0.6;
    public IBrush Back => new TokenChip(word.Token, category).Back;
    public IBrush Fore => new TokenChip(word.Token, category).Fore;
    public IBrush Edge => word.Replaced ? new SolidColorBrush(Color.Parse("#F0A030")) : Brushes.Transparent;
}

/// <summary>Voice pacenotes: say a call, the words show as they are heard, then put them on the picked call or a new
/// one. Speech is read by Whisper on this PC; the model is downloaded only when the user presses Download.</summary>
public sealed class PacenoteVoiceViewModel : Observable
{
    readonly PacenotesViewModel _owner;
    readonly LauncherSettings _settings;
    readonly DispatcherTimer _meter;
    PacenoteVoice? _voice;
    VoiceTranscriber? _whisper;
    string? _whisperPath;
    VoiceDictation? _dictation;
    CancellationTokenSource? _download;
    List<VoiceWord> _heard = [];

    public PacenoteVoiceViewModel(PacenotesViewModel owner, LauncherSettings settings)
    {
        _owner = owner;
        _settings = settings;
        Models = WhisperModels.All.Select(m => new VoiceModelItem(m)).ToList();
        _loading = true; // picking the saved choices doesn't write the settings again
        SelectedModel = Models.FirstOrDefault(m => m.Model.Id == settings.VoiceModel) ?? Models.First(m => m.Model.Id == "base");
        ReloadMics();
        _loading = false;
        _meter = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _meter.Tick += (_, _) => Level = _dictation?.Level ?? 0;
    }

    bool _loading;
    void SaveSettings() { if (_loading) return; try { _settings.Save(); } catch { } }

    internal void SetWords(IEnumerable<(string Token, string Category)> tokens)
    {
        _voice = new PacenoteVoice(tokens);
        _ = DropWhisper(); // the prompt holds the game's words
    }

    /// <summary>Set while the Pacenotes page is shown; listening stops when the page is left.</summary>
    public bool PageActive
    {
        get;
        set { field = value; if (!value && Listening) _ = StopAsync(); }
    }

    // --- model ---
    public IReadOnlyList<VoiceModelItem> Models { get; }

    public VoiceModelItem SelectedModel
    {
        get;
        set
        {
            if (value == null || value == field) return;
            if (!NotListening || Downloading) { Raise(); return; }
            field = value;
            if (!_loading) _settings.VoiceModel = value.Model.Id;
            SaveSettings();
            _ = DropWhisper();
            Raise();
            RaiseModel();
        }
    } = null!;

    public bool Installed => WhisperModels.IsInstalled(SelectedModel.Model);
    public bool NotInstalled => !Installed && !Downloading;
    public bool CanSpeak => Installed && !Downloading && !Finishing && _voice != null;

    public string ModelStatus => Downloading ? L.F("Downloading… {0:0} %", DownloadPercent) :
        Installed ? L.T("Downloaded. Speech is read on this PC, nothing is sent online.") :
        L.F("Not downloaded yet ({0}, from Hugging Face; checked before use).", SelectedModel.Model.SizeText);

    void RaiseModel()
    {
        Raise(nameof(Installed)); Raise(nameof(NotInstalled)); Raise(nameof(CanSpeak)); Raise(nameof(ModelStatus));
        Raise(nameof(Downloading));
    }

    public bool Downloading { get; private set { field = value; RaiseModel(); } }
    public double DownloadPercent { get; private set { field = value; Raise(); Raise(nameof(ModelStatus)); } }

    public ICommand Download => new Command(async () =>
    {
        if (Downloading || Installed) return;
        _download = new CancellationTokenSource();
        Downloading = true;
        Error = "";
        var m = SelectedModel.Model;
        var err = await WhisperModels.DownloadAsync(m,
            new Progress<(long Done, long Total)>(p => DownloadPercent = p.Done * 100.0 / p.Total), _download.Token);
        Downloading = false;
        Error = err == "download cancelled" ? "" : err ?? "";
        RaiseModel();
    });

    public ICommand CancelDownload => new Command(() => _download?.Cancel());

    public ICommand DeleteModel => new Command(async () =>
    {
        if (!NotListening || Downloading) return;
        await DropWhisper(); // its file is closed first
        if (!NotListening || Downloading) return;
        try { WhisperModels.Delete(SelectedModel.Model); }
        catch (Exception e) { Error = e.Message; }
        RaiseModel();
    });

    /// <summary>Lets the loaded model go; while a call is said or read, at the next one instead.</summary>
    Task DropWhisper()
    {
        _whisperPath = null;
        if (!NotListening) return Task.CompletedTask;
        var old = _whisper;
        _whisper = null;
        Raise(nameof(CanSpeak));
        return Free(old);
    }

    /// <summary>Not on the window's thread: it waits for the clip being read.</summary>
    static Task Free(VoiceTranscriber? whisper) => whisper == null ? Task.CompletedTask : Task.Run(() =>
    {
        try { whisper.Dispose(); } catch (Exception e) { App.LogError(e); }
    });

    // --- microphone ---
    public ObservableCollection<VoiceMicItem> Mics { get; } = [];

    public VoiceMicItem? SelectedMic
    {
        get;
        set
        {
            if (value == null || value == field) return;
            field = value;
            if (!_loading) _settings.VoiceMic = value.Id < 0 ? null : value.Name;
            SaveSettings();
            Raise();
        }
    }

    public ICommand RefreshMics => new Command(ReloadMics);

    void ReloadMics()
    {
        Mics.Clear();
        Mics.Add(new VoiceMicItem(-1, ""));
        try { foreach (var (id, name) in Microphone.Devices()) Mics.Add(new VoiceMicItem(id, name)); } catch { }
        SelectedMic = Mics.FirstOrDefault(m => m.Id >= 0 && m.Name == _settings.VoiceMic) ?? Mics[0];
    }

    // --- listening ---
    public bool Listening { get; private set { field = value; Raise(); Raise(nameof(SpeakText)); Raise(nameof(NotListening)); } }
    /// <summary>Stop was pressed and the whole call is being read: the model can't go and nothing new starts until it is.</summary>
    public bool Finishing { get; private set { field = value; Raise(); Raise(nameof(NotListening)); Raise(nameof(CanSpeak)); } }
    /// <summary>Neither listening nor reading what was said.</summary>
    public bool NotListening => !Listening && !Finishing;
    public string SpeakText => Listening ? L.T("Stop") : L.T("Speak");
    public double Level { get; private set { field = value; Raise(); } }
    public string Error { get; private set { field = value; Raise(); Raise(nameof(HasError)); } } = "";
    public bool HasError => Error != "";

    public string HeardText { get; private set { field = value; Raise(); Raise(nameof(HasHeard)); } } = "";
    public bool HasHeard => _heard.Count > 0;
    public bool HeardFinal { get; private set { field = value; Raise(); Raise(nameof(CanUse)); } }
    public ObservableCollection<VoiceChip> Words { get; } = [];
    public string ReplacedText { get; private set { field = value; Raise(); Raise(nameof(HasReplaced)); } } = "";
    public bool HasReplaced => ReplacedText != "";
    public bool CanUse => HeardFinal && _heard.Count > 0;
    public bool CanUseOnCall => CanUse && _owner.HasPicked;

    /// <summary>Starts or stops listening (the Speak button, Ctrl+Space).</summary>
    public ICommand ToggleListen => new Command(async () =>
    {
        if (Listening) await StopAsync();
        else Start();
    });

    void Start()
    {
        if (!CanSpeak || !NotListening || _voice == null) return;
        Error = "";
        try
        {
            var path = WhisperModels.PathOf(SelectedModel.Model);
            if (_whisper == null || _whisperPath != path)
            {
                _ = Free(_whisper);
                _whisper = null; // stays so when the new one can't be loaded
                _whisper = new VoiceTranscriber(path, _voice.Prompt());
                _whisperPath = path;
            }
        }
        catch (Exception e) { Error = L.F("The speech model couldn't be loaded: {0}", e.Message); return; }
        var d = new VoiceDictation(_whisper);
        d.Heard += text => Dispatcher.UIThread.Post(() => { if (_dictation == d && Listening) Show(text, false); });
        d.Full += () => Dispatcher.UIThread.Post(() => { if (_dictation == d && Listening) _ = StopAsync(); });
        var err = d.Start(SelectedMic?.Id ?? -1);
        if (err != null) { d.Dispose(); Error = L.T(err); return; }
        _dictation = d;
        _heard = [];
        Words.Clear();
        HeardText = "";
        ReplacedText = "";
        HeardFinal = false;
        Listening = true;
        _meter.Start();
    }

    async Task StopAsync()
    {
        var d = _dictation;
        if (d == null || Finishing) return;
        _meter.Stop();
        Level = 0;
        Finishing = true; // before Listening goes, so nothing can start in between
        Listening = false;
        try
        {
            Show(await d.StopAsync(), true);
            if (d.TooLong) Error = L.F("Only the first {0} s were kept: say one call at a time.", VoiceDictation.MaxSeconds);
        }
        catch (Exception e) { Error = e.Message; }
        finally
        {
            d.Dispose();
            if (_dictation == d) _dictation = null;
            Finishing = false;
        }
    }

    void Show(string text, bool final)
    {
        if (_voice == null) return;
        _heard = _voice.Match(text);
        HeardText = text;
        Words.Clear();
        foreach (var w in _heard) Words.Add(new VoiceChip(w, _owner.CategoryOf(w.Token), final));
        var replaced = _heard.Count(w => w.Replaced);
        ReplacedText = replaced == 0 ? "" : L.N(replaced, "{0} word was too far off: the closest game word took its place (orange).",
            "{0} words were too far off: the closest game words took their place (orange).");
        HeardFinal = final;
        if (final && text == "") Error = L.T("Nothing heard. Check the microphone and speak a little closer.");
        Raise(nameof(HasHeard));
        Raise(nameof(CanUseOnCall));
    }

    internal void PickedChanged() => Raise(nameof(CanUseOnCall));

    public ICommand UseOnCall => new Command(() => { if (CanUseOnCall) { _owner.SetPickedTokens(_heard.Select(w => w.Token)); Clear(); } });
    public ICommand AddAsCall => new Command(() => { if (CanUse) { _owner.AddCallWith(_heard.Select(w => w.Token)); Clear(); } });
    public ICommand Discard => new Command(Clear);

    void Clear()
    {
        _heard = [];
        Words.Clear();
        HeardText = "";
        ReplacedText = "";
        HeardFinal = false;
        Raise(nameof(HasHeard));
        Raise(nameof(CanUseOnCall));
    }
}
