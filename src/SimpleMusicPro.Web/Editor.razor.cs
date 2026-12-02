using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using SimpleMusicPro.Drawing;
using SimpleMusicPro.Editing;
using SimpleMusicPro.Engraving;
using SimpleMusicPro.Score;

namespace SimpleMusicPro.Web;

/// <summary>
/// The editor, as the desktop window is: the control panel on the left, the pages on the right with the shapes
/// laid over them, the toolbar above and the status line below. Its workings follow the desktop app's closely,
/// so the two behave alike; only files differ (opened from the computer, saved as downloads).
/// </summary>
public partial class Editor : IDisposable
{
    [Inject] private IJSRuntime Js { get; set; } = default!;
    private IJSInProcessRuntime JsNow => (IJSInProcessRuntime)Js;

    private DotNetObjectReference<Editor>? _self;
    private ScoreSession? _session;
    private EngravedScore? _engraved;
    private ScoreDocument? _score;
    private List<MarkupString> _svgs = [];
    private double _zoom = 1.3;
    private ItemMap? _selected;
    private string _status = "Start a blank score (New…) or open a MIDI file to begin.";
    private string? _focus;   // the element to focus once drawn

    private const double Space = 5.6;               // the staff space the pages are drawn with, in points
    private const int BottomLine = 4 * 7 + 2;       // E4, the bottom line of the voice staff (as Pitch.Diatonic)
    private const double TabGapPoints = 1.45 * Space;
    private double Scale => _zoom * 96.0 / 72.0;
    private double RowGap => 1.9 * Space * Scale;

    /// <summary>The sizes of the shapes: the whole bar's large circle, a half's triangle, a beat's square, an eighth's diamond, a sixteenth's dot.</summary>
    private static readonly double[] ShapeSizes = [16, 14, 12, 11, 8];

    /// <summary>A shape over a page: where it stands (its middle, on the screen), what it is and what clicking it does.</summary>
    private sealed class Mark
    {
        public int Page;
        public double X, Y;
        public int Shape;
        public bool Red, Clickable = true, Visible = true;
        public string Title = "";
        public Action? Click, Enter;
        public int Node = -1;
        public double Size => ShapeSizes[Shape];
    }

    private readonly List<Mark> _marks = [];          // the selection's shapes, and the gaps' red marks
    private readonly List<Mark> _hoverDots = [];      // the shapes of the bar under the mouse
    private Mark? _hoverChordMark;
    private readonly List<(Mark Mark, int Bar)> _gapMarks = [];

    // ------------------------------------------------------------------ start

    protected override void OnAfterRender(bool firstRender)
    {
        if (firstRender)
        {
            _self = DotNetObjectReference.Create(this);
            JsNow.InvokeVoid("smp.start", _self);
        }
        if (_focus is { } id)
        {
            _focus = null;
            JsNow.InvokeVoid("smp.focus", id);
        }
    }

    public void Dispose() => _self?.Dispose();

    // ------------------------------------------------------------------ files

    private const long MaxFile = 20_000_000;
    private string? _pendingScore;   // a score opened without its MIDI file, waiting for it

    // A blank score: what it starts with, asked in a small window.

    private sealed class NewScore
    {
        public string Title = "";
        public int Time, Key;
        public double Tempo = BlankChoices.DefaultTempo;
        public int Bars = BlankChoices.DefaultBars;
        public string? Problem;
    }

    private NewScore? _newScore;

    private void NewClick()
    {
        if (!ConfirmDiscard()) return;
        _menu = null;
        _picker = null;
        _newScore = new NewScore();
        _focus = "newtitle";
    }

    private void StartBlank()
    {
        if (_newScore is not { } ns) return;
        if (ns.Tempo is < 20 or > 400) { ns.Problem = "The tempo is a number of beats a minute, from 20 to 400."; return; }
        if (ns.Bars < 1 || ns.Bars > ScoreSession.MaxBars) { ns.Problem = $"The bars are a number from 1 to {ScoreSession.MaxBars}."; return; }
        var time = BlankChoices.Times[Math.Clamp(ns.Time, 0, BlankChoices.Times.Length - 1)];
        var key = BlankChoices.Keys[Math.Clamp(ns.Key, 0, BlankChoices.Keys.Length - 1)];
        _newScore = null;
        _session = ScoreSession.Blank(ns.Title, time.Numerator, time.Denominator, key.Sharps, false, ns.Tempo, ns.Bars);
        _selected = null;
        _fileName = null;
        FillPanel();
        double room = JsNow.Invoke<double>("smp.width", ".preview") - 2 * 24 - 20;
        if (room > 200) _zoom = Math.Clamp(room / (595.28 * 96 / 72), 0.5, 3);
        Refresh();
        Show($"A blank score of {_session.BarTotal} bars. Point at a bar of the voice staff, click the circle to pin it on a note, then click a shape to put the note there.");
    }

    private void OpenMidiClick()
    {
        if (!ConfirmDiscard()) return;
        JsNow.InvokeVoid("smp.click", "midiInput");
    }

    private void OpenClick()
    {
        if (!ConfirmDiscard()) return;
        JsNow.InvokeVoid("smp.click", "openInput");
    }

    private async Task FilesChosen(InputFileChangeEventArgs e)
    {
        try
        {
            byte[]? midi = null;
            string? json = null, midiName = null, scoreName = null;
            foreach (var file in e.GetMultipleFiles(2))
            {
                using var stream = file.OpenReadStream(MaxFile);
                using var memory = new MemoryStream();
                await stream.CopyToAsync(memory);
                if (file.Name.EndsWith(".smpro", StringComparison.OrdinalIgnoreCase))
                {
                    json = System.Text.Encoding.UTF8.GetString(memory.ToArray());
                    scoreName = file.Name;
                }
                else
                {
                    midi = memory.ToArray();
                    midiName = file.Name;
                }
            }
            json ??= _pendingScore;
            _pendingScore = null;
            if (json is not null)
            {
                try { _session = ScoreSession.OpenFrom(json, midi); }
                catch (FileNotFoundException)
                {
                    // The score names its MIDI file but does not carry it: ask for it.
                    _pendingScore = json;
                    _status = $"{ScoreProject.FromJson(json).MidiFile} is the MIDI file this score is made from: choose it now.";
                    JsNow.InvokeVoid("smp.click", "midiInput");
                    return;
                }
            }
            else if (midi is not null) _session = ScoreSession.FromMidi(midi, midiName!);
            else return;
            _selected = null;
            _fileName = scoreName;
            FillPanel();
            double room = JsNow.Invoke<double>("smp.width", ".preview") - 2 * 24 - 20;
            if (room > 200) _zoom = Math.Clamp(room / (595.28 * 96 / 72), 0.5, 3);
            Refresh();
            Show(scoreName is not null ? $"Opened {scoreName}." : $"Started a score from {midiName}. Point at a bar of the rhythm or voice staff to add strums and notes.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException)
        {
            Show("That file could not be opened: " + ex.Message);
        }
    }

    private string? _fileName;   // the score's file name, once opened or saved

    private bool Save()
    {
        if (_session is null) return false;
        string json = _session.SaveWithMidi();
        string name = _fileName ?? (_session.Project.Title.Length > 0 ? _session.Project.Title : "Score") + ".smpro";
        _fileName = name;
        JsNow.InvokeVoid("smp.download", name, "application/json", System.Text.Encoding.UTF8.GetBytes(json));
        Show($"Saved {name} to your downloads. It carries the MIDI file inside it: open it alone next time.");
        Refresh();
        return true;
    }

    private void ExportPdf()
    {
        if (_session is null) return;
        // The finished score: empty bars in a row joined into one multi-bar rest.
        var finished = ScoreEngraver.Engrave(_session.Build(), new ScoreOptions());
        string title = _session.Project.Title.Length > 0 ? _session.Project.Title : "Score";
        JsNow.InvokeVoid("smp.download", title + ".pdf", "application/pdf", PdfWriter.Write(finished.Pages, title));
        Show($"Saved {title}.pdf to your downloads: {finished.Pages.Count} page{(finished.Pages.Count == 1 ? "" : "s")}.");
    }

    private bool ConfirmDiscard() =>
        _session is not { Modified: true } || JsNow.Invoke<bool>("smp.confirm", "Leave this score without saving the changes to it?");

    private bool Ask(string question) => JsNow.Invoke<bool>("smp.confirm", question);

    // ------------------------------------------------------------------ the control panel

    private string _title = "", _subtitle = "", _rhythmLabel = "";
    private bool _showChords, _showRhythm, _showVoice, _showLyrics, _showTab;
    private int _track, _bars;
    private List<string> _tracks = [];
    private bool _hasWords;

    private void FillPanel()
    {
        if (_session?.Midi is null) return;
        var p = _session.Project;
        (_title, _subtitle, _rhythmLabel) = (p.Title, p.Subtitle, p.RhythmLabel);
        (_showChords, _showRhythm, _showVoice, _showLyrics, _showTab) = (p.ShowChords, p.ShowRhythm, p.ShowVoice, p.ShowLyrics, p.ShowTab);
        _hasWords = _session.MidiHasWords;
        _tracks = [];
        for (int i = 0; i < _session.Midi.Tracks.Count; i++)
        {
            var t = _session.Midi.Tracks[i];
            string kind = t.IsPercussion ? "drums" : t.MostAtOnce == 1 ? "one note at a time" : $"up to {t.MostAtOnce} at once";
            _tracks.Add($"{i + 1}. {t.Title(i + 1)} ({t.Notes.Count} notes, {kind})");
        }
        _track = p.VoiceTrack;
        _bars = _session.BarTotal;
    }

    private void BarsChanged()
    {
        if (_session is null) return;
        if (_bars == _session.BarTotal) return;
        int asked = _bars;
        _bars = _session.SetBarCount(asked);
        _selected = null;
        Refresh();
        Show(_bars > asked ? $"The score keeps {_bars} bars: the bars up to there have something in them." : $"The score has {_bars} bars.");
    }

    private void HeadingChanged()
    {
        if (_session is null) return;
        string title = _title.Trim(), subtitle = _subtitle.Trim(), label = _rhythmLabel.Trim();
        if (title == _session.Project.Title && subtitle == _session.Project.Subtitle && label == _session.Project.RhythmLabel) return;
        _session.Change(p => { p.Title = title; p.Subtitle = subtitle; p.RhythmLabel = label; });
        Refresh();
    }

    private void StackChanged(string which, bool value)
    {
        if (_session is null) return;
        switch (which)
        {
            case "chords": _showChords = value; break;
            case "rhythm": _showRhythm = value; break;
            case "voice": _showVoice = value; break;
            case "lyrics": _showLyrics = value; break;
            case "tab": _showTab = value; break;
        }
        if (!_showRhythm && !_showVoice)
        {
            // A score needs at least one staff.
            if (which == "rhythm") _showRhythm = true; else _showVoice = true;
            Show("A score needs at least one staff.");
            return;
        }
        bool rhythm = _showRhythm, voice = _showVoice, chords = _showChords, lyrics = _showLyrics, tab = _showTab;
        _session.Change(p => { p.ShowRhythm = rhythm; p.ShowVoice = voice; p.ShowChords = chords; p.ShowLyrics = lyrics; p.ShowTab = tab; });
        _selected = null;
        Refresh();
    }

    // The TAB's instrument and tuning.

    private bool CustomTuning => _session?.Project.TabTuning is { } t && _session.Instrument().Tuning(t) == t;

    private string StandardTuningText => _session is null ? "" : string.Join(" ", _session.Instrument().Standard.Reverse().Select(Instrument.LetterName)) + ", lowest string first";

    private void InstrumentChanged(ChangeEventArgs e)
    {
        if (_session is null || e.Value is not string name || name == _session.Instrument().Name) return;
        ChooseTuning(name, null);
    }

    private void TuningChanged(ChangeEventArgs e)
    {
        if (_session is null) return;
        bool custom = (string?)e.Value == "custom";
        if (custom == (_session.Project.TabTuning is not null)) return;
        // A custom tuning starts from the standard one.
        ChooseTuning(_session.Instrument().Name, custom ? [.. _session.Instrument().Standard] : null);
    }

    private void StringTuningChanged(int @string, ChangeEventArgs e)
    {
        if (_session is null || !int.TryParse((string?)e.Value, out int pitch)) return;
        var tuning = _session.Tuning().ToList();
        tuning[@string - 1] = pitch;
        ChooseTuning(_session.Instrument().Name, tuning);
    }

    /// <summary>Sets the instrument and tuning; the TAB's numbers are written again from the notes to fit them.</summary>
    private void ChooseTuning(string instrument, IReadOnlyList<int>? tuning)
    {
        if (_session is null) return;
        bool had = _session.Project.Tab.Count > 0;
        _session.SetInstrument(instrument, tuning, rewrite: true);
        _selected = null;
        Refresh();
        if (had) Show("The TAB is written again from the notes for this tuning. Undo brings back the numbers as they were.");
    }

    private void TakeTab()
    {
        if (_session is null) return;
        if (_session.Project.Tab.Count > 0 && !Ask("Write the TAB again from the notes, in the place of the numbers there now? Undo brings these back.")) return;
        _session.TakeTabFromNotes();
        _selected = null;
        Refresh();
        Show(_session.Project.Tab.Count == 0 ? "None of the notes can be played on this instrument as tuned." : "The TAB is written from the notes.");
    }

    private void TakeWords()
    {
        if (_session is null) return;
        if (_session.Project.Lyrics.Count > 0 && !Ask("Put the words from the MIDI file on the notes again, in the place of the words there now? Undo brings these back.")) return;
        int count = _session.TakeLyricsFromMidi();
        _selected = null;
        Refresh();
        Show(count == 0 ? "No words from the MIDI file fall on the notes of this track." : $"{count} syllables from the MIDI file put on the notes.");
    }

    private void TrackChanged(ChangeEventArgs e)
    {
        if (_session is null || !int.TryParse((string?)e.Value, out int track) || track == _session.Project.VoiceTrack) return;
        // Notes changed by hand belong to the track they were made from: another track's notes take their place.
        if (_session.MelodyChanged && !Ask("The notes changed by hand will be replaced by the notes of the track chosen. Undo brings them back. Go on?"))
        {
            _track = _session.Project.VoiceTrack;
            return;
        }
        _track = track;
        _session.Change(p => { p.VoiceTrack = track; p.Melody = null; p.Gaps = []; });
        _selected = null;
        Refresh();
    }

    private void TakeNotes()
    {
        if (_session is not { MelodyChanged: true }) return;
        if (!Ask("Put back the voice track's notes as they are in the MIDI file, in the place of the notes changed by hand? Undo brings these back.")) return;
        _session.TakeNotesFromMidi();
        _selected = null;
        Refresh();
        Show("The notes are the MIDI file's again.");
    }

    // ------------------------------------------------------------------ the toolbar

    private int _lengthTag = 4;   // 16, 8, 4, 2 or 1
    private bool _auto, _dot, _rest, _accent;
    private int? _accidental;     // the ♯, ♭ or ♮ chosen for the next notes: 1, -1 or 0

    private bool DotAllowed => _lengthTag is 2 or 4 or 8;

    /// <summary>The length of the next strum, in sixteenths.</summary>
    private int StrumLength => _dot && DotAllowed ? _lengthTag * 3 / 2 : _lengthTag;

    private void ChooseLength(int tag)
    {
        _lengthTag = tag;
        if (!DotAllowed) _dot = false;
        ToolbarChanged();
    }

    private void Toggle(string which)
    {
        switch (which)
        {
            case "auto":
                _auto = !_auto;
                if (_engraved is null) return;
                BuildHoverDots();
                Show(_auto
                    ? "Auto: point at a bar of the rhythm staff. A circle adds a beat, a square an eighth, a diamond a sixteenth."
                    : "Auto off: strums take the length chosen in the toolbar.");
                return;
            case "dot": if (DotAllowed) _dot = !_dot; break;
            case "rest": _rest = !_rest; break;
            case "accent": _accent = !_accent; break;
        }
        ToolbarChanged();
    }

    /// <summary>A length, Dot, Rest or Accent was chosen: it changes the strum selected, if any; else it is for the next one.</summary>
    private void ToolbarChanged()
    {
        if (_selected is { Lane: LaneKind.Rhythm } sel && _session is not null && _score?.Rhythm?.At(sel.Bar, sel.Position) is { } hit)
        {
            int length = StrumLength;
            var changed = _session.ChangeStrum(hit.Bar, hit.Position, length, _rest, _accent);
            Refresh();
            if (changed is null) return;
            SelectStrum(changed);
            Show(changed.Length < length
                ? $"Only a {LengthName(changed.Length)} fits before the end of the bar, so the strum is that long."
                : $"Changed to {Article(LengthName(changed.Length))} {LengthName(changed.Length)}{(changed.Rest ? " rest" : "")}.");
        }
        else if (_selected is { Lane: LaneKind.Tab } number && _session is not null)
        {
            int length = _session.SetTabLength(number.Bar, number.Position, StrumLength);
            Refresh();
            _selected = _engraved?.Items.FirstOrDefault(i => i.Lane == LaneKind.Tab && i.Bar == number.Bar && i.Position == number.Position && i.String == number.String);
            DrawOverlays();
            Show($"The TAB's place is now {Article(LengthName(length))} {LengthName(length)}.");
        }
        else DrawOverlays();   // the shapes say what they will add
    }

    /// <summary>Selects a strum and sets the toolbar to its length, dot, rest and accent, so a click there changes it.</summary>
    private void SelectStrum(RhythmHit hit)
    {
        _selected = _engraved?.Items.Where(i => i.Lane == LaneKind.Rhythm && i.Bar == hit.Bar && hit.Position <= i.Position && i.Position < hit.End)
                                    .OrderBy(i => i.Position).FirstOrDefault();
        ShowOnToolbar(hit);
        DrawOverlays();
    }

    private void ShowOnToolbar(RhythmHit hit)
    {
        (int? tag, bool dot) = hit.Length switch
        {
            16 => (16, false), 12 => (8, true), 8 => (8, false), 6 => (4, true), 4 => (4, false), 3 => (2, true), 2 => (2, false), 1 => (1, false), _ => ((int?)null, false),
        };
        if (tag is { } t) { _lengthTag = t; _dot = dot; }
        _rest = hit.Rest;
        _accent = hit.Accent;
    }

    /// <summary>
    /// ♯, ♭ or ♮: on the note selected, it is put on that note at once; with none selected, it is kept for the next
    /// notes added (one of the three at a time).
    /// </summary>
    private void Accidental(int alter)
    {
        if (_selected is { Lane: LaneKind.Voice } sel && _session is not null && _score is not null && _session.NoteAt(sel.Bar, sel.Position) is { } note)
        {
            int key = _score.Bars[sel.Bar].KeySharps;
            var (midi, flats) = MelodyEdit.WithAccidental(note.Pitches[0], alter, key, note.Flats);
            _session.SetNotePitch(sel.Bar, sel.Position, midi, flats);
            AfterNoteEdit(sel, $"Now {Pitch.FromMidi(midi, key, flats ? true : null).Name}.");
            return;
        }
        _accidental = _accidental == alter ? null : alter;
        UpdateDots();
    }

    private void StepNote(ItemMap sel, int steps)
    {
        if (_session?.NoteAt(sel.Bar, sel.Position) is not { } note || _score is null) return;
        int key = _score.Bars[sel.Bar].KeySharps;
        int midi = MelodyEdit.StepBy(note.Pitches[0], steps, key, note.Flats);
        if (midi is < 0 or > 127) return;
        _session.SetNotePitch(sel.Bar, sel.Position, midi, false);
        AfterNoteEdit(sel, $"Now {Pitch.FromMidi(midi, key).Name}.");
    }

    private void DeleteNote(ItemMap sel)
    {
        if (_session is null) return;
        if (_session.NoteAt(sel.Bar, sel.Position) is null)
        {
            // A rest: its time is left empty, with red shapes for the places to fill.
            if (!_session.DeleteRest(sel.Bar, sel.Position)) return;
            _selected = null;
            Refresh();
            Show("Rest deleted: the red shapes show the time to fill. Point at the bar to put notes there. Undo brings the rest back.");
            return;
        }
        _session.RemoveNote(sel.Bar, sel.Position);
        _selected = null;
        Refresh();
        Show("Note deleted: a rest takes its place. Undo brings it back.");
    }

    private void SetNoteLength(ItemMap sel, int length)
    {
        if (_session?.SetNoteLength(sel.Bar, sel.Position, length) is not { } note) return;
        AfterNoteEdit(sel, note.Length < length ? $"Only {Article(LengthName(note.Length))} {LengthName(note.Length)} fits before the end of the bar." : $"Now {Article(LengthName(note.Length))} {LengthName(note.Length)}.");
    }

    /// <summary>Draws the score again after a change to a note, keeping it selected.</summary>
    private void AfterNoteEdit(ItemMap sel, string message)
    {
        Refresh();
        _selected = _engraved?.Items.Where(i => i.Lane == LaneKind.Voice && i.Bar == sel.Bar && i.Position <= sel.Position).OrderBy(i => i.Position).LastOrDefault();
        DrawOverlays();
        Show(message);
    }

    private void Undo() { _session?.Undo(); AfterHistory(); }
    private void Redo() { _session?.Redo(); AfterHistory(); }

    private void AfterHistory()
    {
        _selected = null;
        FillPanel();
        Refresh();
    }

    // ------------------------------------------------------------------ keys and the mouse (from editor.js)

    [JSInvokable]
    public bool Key(string key, bool ctrl, bool shift, string box, bool typing)
    {
        bool handled = KeyCore(key, ctrl, shift, box, typing);
        if (handled) StateHasChanged();
        return handled;
    }

    private bool KeyCore(string key, bool ctrl, bool shift, string box, bool typing)
    {
        if (box == "editbox" && _box is { } b) return BoxKey(b, key);
        if (box == "chordfilter" && _picker is not null)
        {
            if (key == "Escape") { _picker = null; return true; }
            if (key == "Enter")
            {
                string? name = ChordLibrary.Search(_picker.Filter).FirstOrDefault()?.Name ?? (_picker.Filter.Trim().Length > 0 ? _picker.Filter.Trim() : null);
                if (name is not null) PickChord(name);
                return true;
            }
            return false;
        }
        if (_newScore is not null)
        {
            if (key == "Escape") { _newScore = null; return true; }
            if (key == "Enter") { StartBlank(); return true; }
            return false;
        }
        if (typing && !ctrl) return false;
        if (key == "Escape" && (_menu is not null || _picker is not null)) { _menu = null; _picker = null; return true; }
        if (key == "Escape" && _pinned) { Unpin(); return true; }
        string k = key.ToLowerInvariant();
        if (ctrl && k == "z") { Undo(); return true; }
        if (ctrl && k == "y") { Redo(); return true; }
        if (ctrl && k == "s") { if (_session is not null) Save(); return true; }
        if (ctrl && k == "o") { OpenClick(); return true; }
        if (typing) return false;
        if (key == "Delete" || key == "Backspace")
        {
            switch (_selected)
            {
                case { Lane: LaneKind.Rhythm } strum: DeleteStrum(strum); return true;
                case { Lane: LaneKind.Chords } chord: DeleteChord(chord); return true;
                case { Lane: LaneKind.Lyrics } word: DeleteLyric(word); return true;
                case { Lane: LaneKind.Voice } gone: DeleteNote(gone); return true;
                case { Lane: LaneKind.Tab } fret: DeleteTab(fret); return true;
            }
        }
        if (key is "ArrowUp" or "ArrowDown" && _selected is { Lane: LaneKind.Voice } moved) { StepNote(moved, key == "ArrowUp" ? 1 : -1); return true; }
        return false;
    }

    [JSInvokable]
    public void Zoom(int direction)
    {
        _zoom = Math.Clamp(_zoom * (direction > 0 ? 1.1 : 1 / 1.1), 0.5, 3);
        Refresh();
        StateHasChanged();
    }

    [JSInvokable]
    public void CloseFloating()
    {
        if (_menu is null && _picker is null) return;
        _menu = null;
        _picker = null;
        StateHasChanged();
    }

    [JSInvokable]
    public void PageMouse(int page, double x, double y, string kind)
    {
        switch (kind)
        {
            case "move": if (MouseMove(page, x, y)) StateHasChanged(); break;
            case "leave":
                _hoverBar = -1;
                SetHoverChord(null);
                BuildHoverDots();
                StateHasChanged();
                break;
            case "down": MouseDown(page, x, y); StateHasChanged(); break;
            case "right": RightClick(page, x, y); StateHasChanged(); break;
        }
    }

    // ------------------------------------------------------------------ the preview

    /// <summary>Draws the score again from what the session holds, and lays the shapes over it.</summary>
    private void Refresh()
    {
        _box = null;
        _engraved = null;
        _svgs = [];
        if (_session is null) return;
        _score = _session.Build();
        // While editing, every bar is drawn, empty or not, so each can take strums; gaps show as places to fill.
        _engraved = ScoreEngraver.Engrave(_score, new ScoreOptions { JoinEmptyBars = false, HideGaps = true });
        _svgs = _engraved.Pages.Select(p => new MarkupString(SvgWriter.Write(p))).ToList();
        // What was selected is found again where it now stands (bars widen and lines break anew); gone, it is let go.
        if (_selected is { } was)
            _selected = _engraved.Items.FirstOrDefault(i => i.Lane == was.Lane && i.Bar == was.Bar && i.Position == was.Position && i.String == was.String);
        JsNow.InvokeVoid("smp.setDirty", _session.Modified);
        JsNow.InvokeVoid("smp.setTitle", (_session.Project.Title.Length > 0 ? _session.Project.Title + (_session.Modified ? " *" : "") + " - " : "") + "SimpleMusic Pro");
        DrawOverlays();
    }

    /// <summary>The selection, and the shapes where a strum, a chord or words can be added.</summary>
    private void DrawOverlays()
    {
        _marks.Clear();
        _gapMarks.Clear();
        if (_engraved is null || _score is null) return;

        // A note selected puts the shape of its place (the longest place of the bar's tree that starts there) in the
        // rhythm staff and the chord row above it, and under it where its words go.
        (int, int)? note = _selected is { Lane: LaneKind.Voice } v ? (v.Bar, v.Position) : null;
        foreach (var plus in Placeholders.ForRhythm(_score, note))
        {
            var bar = _engraved.Bars.FirstOrDefault(b => b.Bar == plus.Bar);
            var band = _engraved.Bands.FirstOrDefault(b => b.Lane == LaneKind.Rhythm && b.FirstBar <= plus.Bar && plus.Bar <= b.LastBar);
            if (bar is null || band is null || bar.Page != band.Page) continue;
            var place = PlaceTree.At(PlaceTree.Of(_score.Bars[plus.Bar]), plus.Position);
            bool auto = _auto;
            int length = auto ? NodeLength(place) : StrumLength;
            var p = plus;
            _marks.Add(new Mark
            {
                Page = bar.Page, X = (bar.XOf(plus.Position) + 0.55 * Space) * Scale, Y = (band.Bottom - 2.2 * Space) * Scale, Shape = PlaceTree.Shape(place),
                Title = auto ? StrumWhat(plus, length) : StrumWhat(plus), Click = () => { if (auto) AddStrum(p, length); else AddStrum(p); },
            });
        }

        // The chord row's place: over a note or a strum, at its very moment.
        (int, int)? moment = _selected is { Lane: LaneKind.Voice or LaneKind.Rhythm } m ? (m.Bar, m.Position) : null;
        foreach (var plus in Placeholders.ForChords(_score, moment))
            if (ChordPlace(plus.Bar, plus.Position) is { } mark) _marks.Add(mark);

        // The words' place: under the note, where its syllable would be written.
        foreach (var plus in Placeholders.ForLyrics(_score, note))
        {
            if (LyricPlace(plus.Bar, plus.Position) is not { } at) continue;
            var p = plus;
            _marks.Add(new Mark
            {
                Page = at.Page, X = at.X, Y = at.Y, Shape = ShapeOf(plus.Bar, plus.Position),
                Title = $"Add words here (bar {_score.Bars[plus.Bar].Number}, {BeatName(plus.Position)})", Click = () => OpenLyricEditor(p.Bar, p.Position),
            });
        }

        DrawGaps();
        BuildHoverDots();
    }

    /// <summary>The places of a bar's tree (their indexes) that fill its gaps: the longest that fit, one after another.</summary>
    private List<int> GapPlaces(List<PlaceNode> tree, int barIndex)
    {
        var places = new List<int>();
        if (_score is null) return places;
        foreach (var (b, position, length) in _score.Gaps)
        {
            if (b != barIndex) continue;
            int at = position, end = position + length;
            while (at < end)
            {
                int index = -1;
                for (int i = 0; i < tree.Count; i++)
                    if (tree[i].Start == at && tree[i].Start + tree[i].Length <= end && (index < 0 || tree[i].Length > tree[index].Length)) index = i;
                if (index < 0) break;
                places.Add(index);
                at += tree[index].Length;
            }
        }
        return places;
    }

    /// <summary>The voice staff's gaps (rests deleted): red shapes on the middle line, one for each place that fills them.</summary>
    private void DrawGaps()
    {
        if (_engraved is null || _score is null || !_score.ShowVoice) return;
        foreach (int barIndex in _score.Gaps.Select(g => g.Bar).Distinct())
        {
            var bar = _engraved.Bars.FirstOrDefault(b => b.Bar == barIndex);
            var band = _engraved.Bands.FirstOrDefault(b => b.Lane == LaneKind.Voice && b.FirstBar <= barIndex && barIndex <= b.LastBar);
            if (bar is null || band is null || bar.Page != band.Page) continue;
            var tree = PlaceTree.Of(_score.Bars[barIndex]);
            foreach (int i in GapPlaces(tree, barIndex))
            {
                var mark = new Mark
                {
                    Page = bar.Page, X = (bar.XOf(tree[i].Start) + 0.6 * Space) * Scale, Y = (band.Top + 5 * Space) * Scale,
                    Shape = PlaceTree.Shape(tree[i]), Red = true, Clickable = false,
                };
                _marks.Add(mark);
                _gapMarks.Add((mark, barIndex));
            }
        }
    }

    /// <summary>The shape of a place in a bar: that of the longest place of the bar's tree starting there.</summary>
    private int ShapeOf(int bar, int position) => PlaceTree.Shape(PlaceTree.At(PlaceTree.Of(_score!.Bars[bar]), position));

    /// <summary>The length a place stands for (made dotted with Dot), as a length there is a symbol for.</summary>
    private int NodeLength(PlaceNode place)
    {
        int length = place.Length;
        if (_dot && length is 2 or 4 or 8) length = length * 3 / 2;
        return RhythmLane.Lengths.Where(l => l <= length).DefaultIfEmpty(1).Max();
    }

    /// <summary>The chord row's place at a moment, where the diagram would stand: its middle over the note, halfway down the row.</summary>
    private Mark? ChordPlace(int barIndex, int position)
    {
        if (_engraved is null || _score is null) return null;
        var bar = _engraved.Bars.FirstOrDefault(b => b.Bar == barIndex);
        var band = _engraved.Bands.FirstOrDefault(b => b.Lane == LaneKind.Chords && b.FirstBar <= barIndex && barIndex <= b.LastBar);
        if (bar is null || band is null || bar.Page != band.Page) return null;
        double x = (bar.XOf(position) + 0.6 * Space) * Scale, y = (band.Top + 5.5 * Space) * Scale;
        int page = bar.Page;
        return new Mark
        {
            Page = page, X = x, Y = y, Shape = ShapeOf(barIndex, position),
            Title = $"Add a chord here (bar {_score.Bars[barIndex].Number}, {BeatName(position)})",
            Click = () => OpenChordPicker(page, x - 9, y + 9, barIndex, position, null),
        };
    }

    /// <summary>Where a syllable of a note is written on the screen: its page, and the middle of its place.</summary>
    private (int Page, double X, double Y)? LyricPlace(int barIndex, int position)
    {
        var bar = _engraved?.Bars.FirstOrDefault(b => b.Bar == barIndex);
        var band = _engraved?.Bands.FirstOrDefault(b => b.Lane == LaneKind.Lyrics && b.FirstBar <= barIndex && barIndex <= b.LastBar);
        if (bar is null || band is null || bar.Page != band.Page) return null;
        return (bar.Page, (bar.XOf(position) + 0.6 * Space) * Scale, (band.Bottom - 1.6 * Space) * Scale);
    }

    // ------------------------------------------------------------------ the places of a bar under the mouse

    private int _hoverPage = -1, _hoverBar = -1;
    private LaneKind _hoverLane = LaneKind.Rhythm;
    private List<PlaceNode> _hoverTree = [];
    private List<int> _hoverPath = [];
    private int _hoverSteps;
    private double _hoverStaffTop;
    private double _hoverBaseY;
    private (int Page, int Bar, int Position)? _hoverChord;
    private List<int> _hoverGapPlaces = [];
    private bool _pinned;

    /// <returns>Whether anything shown changed.</returns>
    private bool MouseMove(int page, double ax, double ay)
    {
        if (_engraved is null || _score is null) return false;
        double x = ax / Scale, y = ay / Scale;
        bool changed = false;
        // The chord row's shape goes once the mouse leaves the bar it belongs to.
        if (_hoverChord is { } hc && (hc.Page != page || _engraved.Bars.FirstOrDefault(m => m.Bar == hc.Bar && m.Page == page) is not { } cb || x < cb.X || x >= cb.X + cb.Width))
        {
            SetHoverChord(null);
            changed = true;
        }
        // On a shape, or going from one row of shapes to the next: everything stays as it is (also the pitch).
        if (page == _hoverPage && NearDot(ax, ay)) return changed;
        // Going up to the higher rows, the bar's shapes stay open; once pinned, they stay anywhere over the bar.
        if (page == _hoverPage && InOpenBar(ax, ay)) return changed;
        var band = _engraved.Bands.FirstOrDefault(b => b.Page == page && b.Lane == LaneKind.Rhythm && _score.Rhythm is not null && y >= b.Top && y <= b.Bottom)
                   ?? _engraved.Bands.FirstOrDefault(b => b.Page == page && b.Lane == LaneKind.Voice && y >= b.Top && y <= b.Bottom)
                   ?? _engraved.Bands.FirstOrDefault(b => b.Page == page && b.Lane == LaneKind.Tab && y >= b.Top && y <= b.Bottom);
        var bar = band is null ? null : _engraved.Bars.FirstOrDefault(m => m.Page == page && m.Bar >= band.FirstBar && m.Bar <= band.LastBar && x >= m.X && x < m.X + m.Width);
        int index = bar?.Bar ?? -1;
        var lane = band?.Lane ?? LaneKind.Rhythm;
        int steps = 0;
        if (band is { Lane: LaneKind.Voice })
        {
            // The line or space under the mouse (the voice staff's band starts three spaces above its top line).
            _hoverStaffTop = band.Top + 3 * Space;
            steps = Math.Clamp((int)Math.Round((_hoverStaffTop + 4 * Space - y) / (Space / 2)), -8, 16);
        }
        else if (band is { Lane: LaneKind.Tab })
        {
            // The string under the mouse, 1 at the top down to the lowest (the TAB's band starts a string's gap above it).
            _hoverStaffTop = band.Top + TabGapPoints;
            steps = Math.Clamp((int)Math.Round((y - _hoverStaffTop) / TabGapPoints) + 1, 1, _score.Tab?.Strings ?? 6);
        }
        if (page == _hoverPage && index == _hoverBar && lane == _hoverLane)
        {
            // In the voice staff the shapes follow the mouse up and down, from line to space.
            if (lane is LaneKind.Voice or LaneKind.Tab && steps != _hoverSteps) { _hoverSteps = steps; UpdateDots(); return true; }
            return changed;
        }
        (_hoverPage, _hoverBar, _hoverLane, _hoverSteps, _hoverPath, _pinned) = (page, index, lane, steps, [], false);
        BuildHoverDots();
        return true;
    }

    /// <summary>Whether the mouse is over the bar whose shapes are open, between its highest row and the foot of its staff.</summary>
    private bool InOpenBar(double ax, double ay)
    {
        if (_hoverBar < 0 || _engraved is null || _hoverPath.Count == 0 || _hoverLane is LaneKind.Voice or LaneKind.Tab && !_pinned) return false;
        var bar = _engraved.Bars.FirstOrDefault(b => b.Bar == _hoverBar && b.Page == _hoverPage);
        var band = _engraved.Bands.FirstOrDefault(b => b.Page == _hoverPage && b.Lane == _hoverLane && b.FirstBar <= _hoverBar && _hoverBar <= b.LastBar);
        if (bar is null || band is null || ax < bar.X * Scale || ax > (bar.X + bar.Width) * Scale) return false;
        double top = _hoverDots.Where(d => d.Visible).Select(d => d.Y - d.Size / 2).DefaultIfEmpty(band.Top * Scale).Min() - RowGap / 2;
        return ay >= top && ay <= band.Bottom * Scale;
    }

    /// <summary>Lets go of shapes pinned in the voice staff: they follow the mouse again.</summary>
    private void Unpin()
    {
        if (!_pinned) return;
        (_pinned, _hoverPath) = (false, []);
        UpdateDots();
        Show("Let go: point at a line or space of the voice staff and click the shape to pin it there.");
    }

    /// <summary>Whether the mouse is on a shape shown, or between it and the row above or below.</summary>
    private bool NearDot(double ax, double ay) =>
        _hoverDots.Any(d => d.Visible && Math.Abs(d.X - ax) <= d.Size / 2 + 3 && Math.Abs(d.Y - ay) <= RowGap / 2 + 2);

    private double PitchY(int steps) => (_hoverStaffTop + 4 * Space - steps * Space / 2) * Scale;
    private double StringY(int @string) => (_hoverStaffTop + (@string - 1) * TabGapPoints) * Scale;

    /// <summary>The note the voice staff's shapes add: the line or space under the mouse, with the key's sharp or flat or the one chosen.</summary>
    private (int Midi, bool Flats) HoverPitch(Measure measure)
    {
        int midi = MelodyEdit.OnStaff(BottomLine + _hoverSteps, measure.KeySharps, _accidental);
        return (midi, _accidental < 0);
    }

    private void SetHoverChord((int Page, int Bar, int Position)? place)
    {
        _hoverChordMark = null;
        _hoverChord = place;
        if (place is not { } p || _score is null) return;
        (int, int)? moment = _selected is { Lane: LaneKind.Voice or LaneKind.Rhythm } m ? (m.Bar, m.Position) : null;
        if (Placeholders.ForChords(_score, moment).Any(x => x.Bar == p.Bar && x.Position == p.Position)) return;
        if (Placeholders.ForChords(_score, (p.Bar, p.Position)).Count == 0) return;
        _hoverChordMark = ChordPlace(p.Bar, p.Position);
    }

    /// <summary>Lays the shapes of the bar under the mouse over it, as a tree (see the desktop app's window).</summary>
    private void BuildHoverDots()
    {
        _hoverDots.Clear();
        if (_hoverChord is not null) SetHoverChord(_hoverChord);
        if (_hoverBar < 0 || _engraved is null || _score is null || _session is null || _hoverBar >= _score.Bars.Count) { UpdateGapMarks(); return; }
        var bar = _engraved.Bars.FirstOrDefault(b => b.Bar == _hoverBar && b.Page == _hoverPage);
        if (bar is null) { UpdateGapMarks(); return; }
        bool voice = _hoverLane == LaneKind.Voice, tabLane = _hoverLane == LaneKind.Tab, pitched = voice || tabLane;
        if (!pitched)
        {
            var band = _engraved.Bands.FirstOrDefault(b => b.Page == _hoverPage && b.Lane == LaneKind.Rhythm && b.FirstBar <= _hoverBar && _hoverBar <= b.LastBar);
            if (band is null || _score.Rhythm is null) { UpdateGapMarks(); return; }
            // The whole bar's shape a row above the slashes' line, so the slashes themselves can still be clicked.
            _hoverBaseY = (band.Bottom - 2.2 * Space) * Scale - RowGap;
        }
        var measure = _score.Bars[_hoverBar];
        _hoverTree = PlaceTree.Of(measure);
        _hoverGapPlaces = voice ? GapPlaces(_hoverTree, _hoverBar) : [];
        int barIndex = _hoverBar, page = _hoverPage;
        bool auto = _auto, rest = _rest;
        for (int i = 0; i < _hoverTree.Count; i++)
        {
            var node = _hoverTree[i];
            int shape = PlaceTree.Shape(node), length = auto ? NodeLength(node) : StrumLength, index = i;
            string name = LengthName(length);
            var placeholder = new Placeholder(_hoverLane, barIndex, node.Start);
            var dot = new Mark
            {
                Page = page, Shape = shape, Node = i, Red = _hoverGapPlaces.Contains(i),
                X = (bar.XOf(node.Start) + (pitched ? 0.6 : 0.55) * Space) * Scale,
                Title = tabLane ? $"A fret number here (bar {measure.Number}, {BeatName(node.Start)}), on the string under the mouse"
                    : voice ? $"Add {Article(name)} {name}{(rest ? " rest" : "")} here (bar {measure.Number}, {BeatName(node.Start)}), on the line or space under the mouse"
                    : StrumWhat(placeholder, length),
            };
            dot.Enter = () =>
            {
                // A shape opens up the places it is cut into; in the voice staff only once pinned.
                if (pitched && !_pinned) return;
                _hoverPath = PlaceTree.PathTo(_hoverTree, index);
                UpdateDots();
                if (!pitched) SetHoverChord((page, barIndex, node.Start));
            };
            dot.Click = () =>
            {
                if (pitched && !_pinned)
                {
                    // The first click pins the shapes at this pitch and opens the places this one is cut into.
                    _pinned = true;
                    _hoverPath = PlaceTree.PathTo(_hoverTree, index);
                    UpdateDots();
                    return;
                }
                if (pitched)
                {
                    // The second click adds the note (or, in the TAB, asks for its fret); then the shapes follow the mouse again.
                    (_pinned, _hoverPath) = (false, []);
                    if (tabLane) OpenTabEditor(barIndex, node.Start, _hoverSteps, length);
                    else AddNoteAt(barIndex, node.Start, length);
                    return;
                }
                if (auto)
                {
                    // The next place of the same length stays open, for another of this length.
                    int next = _hoverTree.FindIndex(n => n.Start == node.Start + length && n.Length == node.Length);
                    if (next >= 0) _hoverPath = PlaceTree.PathTo(_hoverTree, next).SkipLast(1).ToList();
                }
                if (auto) AddStrum(placeholder, length);
                else AddStrum(placeholder);
            };
            _hoverDots.Add(dot);
        }
        UpdateDots();
    }

    private void UpdateGapMarks()
    {
        foreach (var (mark, b) in _gapMarks)
            mark.Visible = !(_hoverLane == LaneKind.Voice && b == _hoverBar && _hoverDots.Count > 0);
    }

    /// <summary>Shows the whole bar's shape and the shapes of the places opened up, each row above the one before.</summary>
    private void UpdateDots()
    {
        UpdateGapMarks();
        if (_hoverDots.Count == 0 || _score is null || _hoverBar < 0 || _hoverBar >= _score.Bars.Count) return;
        bool voice = _hoverLane == LaneKind.Voice, tabLane = _hoverLane == LaneKind.Tab;
        var measure = _score.Bars[_hoverBar];
        double baseY = voice ? PitchY(_hoverSteps) : tabLane ? StringY(_hoverSteps) : _hoverBaseY;
        bool coverNote = false;
        if (voice && !_pinned && _session is not null)
        {
            int midi = HoverPitch(measure).Midi;
            coverNote = _session.Melody().Any(n => n.Start == measure.Start && n.Pitches.Contains(midi));
        }
        if (tabLane && !_pinned) coverNote = _score.Tab?.At(_hoverBar, 0, _hoverSteps) is not null;
        foreach (var dot in _hoverDots)
        {
            var node = _hoverTree[dot.Node];
            bool shown;
            int depth = node.Depth;
            if (_hoverGapPlaces.Count > 0)
            {
                int root = GapRootOf(dot.Node);
                shown = root >= 0 && (root == dot.Node || _hoverPath.Contains(node.Parent));
                if (root >= 0) depth -= _hoverTree[root].Depth;
            }
            else shown = node.Parent < 0 ? !coverNote : _hoverPath.Contains(node.Parent);
            dot.Visible = shown;
            dot.Y = baseY - depth * RowGap;
        }
        if (voice)
        {
            var (midi, flats) = HoverPitch(measure);
            string pitch = Pitch.FromMidi(midi, measure.KeySharps, flats ? true : null).Name.Replace("#", "♯").Replace("b", "♭");
            Show(_pinned
                ? $"Bar {measure.Number}, {pitch}, pinned: click a shape to put the note there; point at a shape for shorter places. Esc lets go."
                : $"Bar {measure.Number}: {pitch} — click the circle to pin the shapes at this note.");
        }
        if (tabLane)
        {
            string name = StringName(_hoverSteps);
            Show(_pinned
                ? $"Bar {measure.Number}, {name}, pinned: click a shape for the place, then type the fret. Esc lets go."
                : $"Bar {measure.Number}: {name} — click the circle to pin the shapes on this string.");
        }
    }

    private int GapRootOf(int index)
    {
        for (int i = index; i >= 0; i = _hoverTree[i].Parent)
            if (_hoverGapPlaces.Contains(i)) return i;
        return -1;
    }

    /// <summary>Puts the note under the mouse (or a rest, with Rest on) at a place of a bar, of a length.</summary>
    private void AddNoteAt(int bar, int position, int length)
    {
        if (_session is null || _score is null) return;
        var measure = _score.Bars[bar];
        try
        {
            if (_rest)
            {
                _session.AddRest(bar, position, length);
                Refresh();
                Show($"A rest put in bar {measure.Number}, {BeatName(position)}.");
                return;
            }
            var (midi, flats) = HoverPitch(measure);
            var note = _session.AddNote(bar, position, length, midi, flats);
            Refresh();
            Show($"Added {Article(LengthName(note.Length))} {LengthName(note.Length)}, {Pitch.FromMidi(midi, measure.KeySharps, flats ? true : null).Name}. Click it to select it: ↑ ↓ move it, Delete takes it away.");
        }
        catch (ArgumentOutOfRangeException ex) { Show(ex.Message.Split(" (Parameter")[0]); }
    }

    // ------------------------------------------------------------------ boxes for words and fret numbers

    private sealed class EditBox
    {
        public bool Tab;
        public int Page, Bar, Position, String, Length;
        public double X, Y, Width, FontSize;
        public string Text = "";
        public string Label = "";
        public LyricMark? CurrentWords;
        public TabNote? CurrentFret;
        public bool Done;
    }

    private EditBox? _box;

    /// <summary>A box for typing the syllable of a note, where it is written.</summary>
    private void OpenLyricEditor(int bar, int position)
    {
        if (_session is null || _score is null || LyricPlace(bar, position) is not { } at) return;
        var current = _score.Lyrics?.At(bar, position);
        double size = Math.Max(13, 1.9 * Space * Scale);
        _box = new EditBox
        {
            Page = at.Page, Bar = bar, Position = position, X = at.X - 55, Y = at.Y - size * 0.75, Width = 110, FontSize = size,
            Text = current?.Text ?? "", CurrentWords = current, Label = $"Words of bar {_score.Bars[bar].Number}, {BeatName(position)}",
        };
        _focus = "editbox";
        Show("Type the syllable. Space: next note. Hyphen (-): next syllable of the word. Enter: done. Esc: leave it.");
    }

    /// <summary>A small box for the fret of a string at a place, where the number is written.</summary>
    private void OpenTabEditor(int bar, int position, int @string, int length = 0)
    {
        if (_session is null || _score is null || _engraved is null) return;
        var map = _engraved.Bars.FirstOrDefault(b => b.Bar == bar);
        var band = _engraved.Bands.FirstOrDefault(b => b.Lane == LaneKind.Tab && b.FirstBar <= bar && bar <= b.LastBar);
        if (map is null || band is null) return;
        var current = _score.Tab?.At(bar, position, @string);
        double size = Math.Max(12, 1.55 * Space * Scale);
        double x = (map.XOf(position) + 0.6 * Space) * Scale, y = (band.Top + TabGapPoints + (@string - 1) * TabGapPoints) * Scale;
        _box = new EditBox
        {
            Tab = true, Page = map.Page, Bar = bar, Position = position, String = @string, Length = length,
            X = x - 22, Y = y - size * 0.75, Width = 44, FontSize = size, Text = current?.Fret.ToString() ?? "", CurrentFret = current,
            Label = $"Fret on {StringName(@string)}, bar {_score.Bars[bar].Number}, {BeatName(position)}",
        };
        _focus = "editbox";
        Show($"Type the fret on {StringName(@string)} (0 for the open string), then Enter. Esc leaves it.");
    }

    private bool BoxKey(EditBox b, string key)
    {
        if (b.Tab)
        {
            if (key == "Enter") { FinishTab(b, true); return true; }
            if (key == "Escape") { FinishTab(b, false); return true; }
            return key.Length == 1 && !char.IsDigit(key[0]);   // numbers only
        }
        if (key == " ") { FinishWords(b, true, false, true); return true; }
        if (key == "-") { FinishWords(b, true, b.Text.Trim().Length > 0, true); return true; }
        if (key == "Enter") { FinishWords(b, true, null, false); return true; }
        if (key == "Escape") { FinishWords(b, false, null, false); return true; }
        return false;
    }

    private void BoxLeft()
    {
        if (_box is not { Done: false } b) return;
        if (b.Tab) FinishTab(b, true); else FinishWords(b, true, null, false);
    }

    private void FinishWords(EditBox b, bool keep, bool? hyphen, bool next)
    {
        if (b.Done || _session is null) return;
        b.Done = true;
        string text = b.Text.Trim();
        _box = null;
        if (keep) _session.SetLyric(b.Bar, b.Position, text, hyphen ?? b.CurrentWords?.Hyphen ?? false);
        var following = next ? Placeholders.NextSungNote(_session.Build(), b.Bar, b.Position) : null;
        _selected = null;
        Refresh();
        if (following is { } n)
        {
            _selected = _engraved?.Items.FirstOrDefault(i => i.Lane == LaneKind.Voice && i.Bar == n.Bar && i.Position == n.Position);
            DrawOverlays();
            OpenLyricEditor(n.Bar, n.Position);
        }
        else Show(keep ? "Words kept. Click a word to change it." : "Left as it was.");
    }

    private void FinishTab(EditBox b, bool keep)
    {
        if (b.Done || _session is null) return;
        b.Done = true;
        string text = b.Text.Trim();
        _box = null;
        if (keep)
        {
            if (text.Length == 0) { if (b.CurrentFret is not null) _session.RemoveTab(b.Bar, b.Position, b.String); }
            else if (int.TryParse(text, out int fret) && fret >= 0 && fret <= _session.Instrument().HighestFret) _session.SetTab(b.Bar, b.Position, b.String, fret, b.Length);
            else { Refresh(); Show($"A fret is a number from 0 (the open string) to {_session.Instrument().HighestFret}."); return; }
        }
        _selected = null;
        Refresh();
        Show(keep ? "Kept. Click a number to change it; Delete takes it away." : "Left as it was.");
    }

    private string StringName(int @string)
    {
        var tuning = _session?.Tuning();
        return tuning is not null && @string >= 1 && @string <= tuning.Count ? $"string {@string} ({Instrument.LetterName(tuning[@string - 1])})" : $"string {@string}";
    }

    private void DeleteTab(ItemMap number)
    {
        if (_session is null) return;
        _session.RemoveTab(number.Bar, number.Position, number.String);
        _selected = null;
        Refresh();
        Show("Fret number deleted. Undo brings it back.");
    }

    private void DeleteLyric(ItemMap word)
    {
        if (_session is null) return;
        _session.RemoveLyric(word.Bar, word.Position);
        _selected = null;
        Refresh();
        Show("Words deleted. Undo brings them back.");
    }

    // ------------------------------------------------------------------ chords

    private sealed class ChordPicker
    {
        public int Page, Bar, Position;
        public double X, Y;
        public string Filter = "";
        public string? Current;
    }

    private ChordPicker? _picker;

    private void OpenChordPicker(int page, double x, double y, int bar, int position, string? current)
    {
        _menu = null;
        _picker = new ChordPicker { Page = page, X = x, Y = y, Bar = bar, Position = position, Current = current };
        _focus = "chordfilter";
    }

    private void PickChord(string name)
    {
        if (_picker is not { } p || _session is null) return;
        _picker = null;
        try
        {
            var mark = _session.SetChord(p.Bar, p.Position, name);
            Refresh();
            _selected = _engraved?.Items.FirstOrDefault(i => i.Lane == LaneKind.Chords && i.Bar == mark.Bar && i.Position == mark.Position);
            DrawOverlays();
            Show(ChordLibrary.Find(mark.Name) is null
                ? $"{mark.Name} written without a diagram: there is none for it in the list."
                : $"{mark.Name} added. Click it to change it; Delete takes it away.");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { Show(ex.Message.Split(" (Parameter")[0]); }
    }

    private void DeleteChord(ItemMap chord)
    {
        if (_session is null) return;
        _session.RemoveChord(chord.Bar, chord.Position);
        _selected = null;
        Refresh();
        Show("Chord deleted. Undo brings it back.");
    }

    private void ChangeChord(ItemMap chord)
    {
        if (_score?.Chords?.At(chord.Bar, chord.Position) is not { } mark) return;
        var b = chord.Bounds;
        OpenChordPicker(chord.Page, b.X * Scale, (b.Y + b.Height) * Scale, chord.Bar, chord.Position, mark.Name);
    }

    // ------------------------------------------------------------------ strums

    private string StrumWhat(Placeholder plus, int? sixteenths = null)
    {
        string length = LengthName(sixteenths ?? StrumLength);
        return $"Add {Article(length)} {length}{(_rest ? " rest" : " strum")} here (bar {_score!.Bars[plus.Bar].Number}, {BeatName(plus.Position)})";
    }

    private void AddStrum(Placeholder plus, int? autoLength = null)
    {
        if (_session is null || _score is null) return;
        int length = autoLength ?? StrumLength;
        try
        {
            var cut = _score.Rhythm?.At(plus.Bar, plus.Position);
            var added = _session.AddStrum(plus.Bar, plus.Position, length, _rest, !_rest && _accent);
            if (autoLength is not null)
            {
                _selected = null;
                Refresh();
                Show(cut is not null
                    ? $"Added {Article(LengthName(added.Length))} {LengthName(added.Length)}; the strum before it now ends where this one starts."
                    : $"Added {Article(LengthName(added.Length))} {LengthName(added.Length)}. The same shape after it adds another.");
                return;
            }
            Refresh();
            SelectStrum(added);
            if (added.Length < length) Show($"Only a {LengthName(added.Length)} fits before the end of the bar, so the strum is that long.");
            else if (cut is not null) Show($"Added. The strum before it is now {Article(LengthName(added.Position - cut.Position))} {LengthName(added.Position - cut.Position)}, ending where this one starts.");
            else Show("Added. To change it, choose another length, Dot, Rest or Accent while it is selected.");
        }
        catch (ArgumentOutOfRangeException ex) { Show(ex.Message.Split(" (Parameter")[0]); }
    }

    private void DeleteStrum(ItemMap strum)
    {
        if (_session is null) return;
        _session.EditStrums(l => l.Remove(strum.Bar, strum.Position));
        _selected = null;
        Refresh();
        Show("Deleted. Undo brings it back.");
    }

    // ------------------------------------------------------------------ clicks on the pages

    private void MouseDown(int page, double ax, double ay)
    {
        if (_box is { Done: false }) BoxLeft();
        SelectAt(page, ax, ay);
        if (_selected is { Lane: LaneKind.Chords } chord) ChangeChord(chord);
        else if (_selected is { Lane: LaneKind.Lyrics } word) OpenLyricEditor(word.Bar, word.Position);
        else if (_selected is { Lane: LaneKind.Tab } number) OpenTabEditor(number.Bar, number.Position, number.String);
    }

    /// <summary>Selects what is under the mouse (the smallest thing there), and says what can be done with it.</summary>
    private void SelectAt(int page, double ax, double ay)
    {
        if (_engraved is null) return;
        double x = ax / Scale, y = ay / Scale;
        _selected = _engraved.Items.Where(i => i.Page == page && i.Bounds.Contains(x, y)).OrderBy(i => i.Bounds.Width * i.Bounds.Height).FirstOrDefault();
        // With the shapes pinned in a bar of the voice staff, a click beside them on a rest is no choosing of the rest.
        if (_pinned && _selected is { Lane: LaneKind.Voice } r && r.Bar == _hoverBar && _session?.NoteAt(r.Bar, r.Position) is null) { _selected = null; return; }
        if (_selected is { Lane: LaneKind.Rhythm } s && _score!.Rhythm?.At(s.Bar, s.Position) is { } hit)
        {
            ShowOnToolbar(hit);
            Show("A strum: choose a length, Dot, Rest or Accent to change it. Delete takes it away; right-click for more.");
        }
        else if (_selected is { Lane: LaneKind.Voice } v)
        {
            string where = $"Bar {_score!.Bars[v.Bar].Number}, {BeatName(v.Position)}: ";
            bool strum = Placeholders.ForRhythm(_score, (v.Bar, v.Position)).Count > 0, chord = Placeholders.ForChords(_score, (v.Bar, v.Position)).Count > 0;
            string noChord = _score.Chords is null ? "" : " (No chord here: one stands within a quarter note of it.)";
            Show(where + (strum && chord ? "click a shape above it to add a strum or a chord there."
                : strum ? "click the shape above it to add a strum there." + noChord
                : chord ? "a strum starts there already (click it to change it); the shape in the chord row adds a chord."
                : "a strum starts there already: click it to change it." + noChord)
                + (Placeholders.ForLyrics(_score, (v.Bar, v.Position)).Count > 0 ? " The shape under it adds words." : "")
                + (_session?.NoteAt(v.Bar, v.Position) is not null ? " ↑ ↓ move the note, ♯ ♭ ♮ change it, Delete takes it away; right-click for its length." : " A rest: Delete leaves its time empty, to fill with notes."));
        }
        else if (_selected is { Lane: LaneKind.Chords }) Show("A chord: pick another from the list to change it; Delete takes it away.");
        else if (_selected is { Lane: LaneKind.Lyrics }) Show("Words: type to change them; Delete takes them away.");
        else if (_selected is { Lane: LaneKind.Tab }) Show("A fret number: type another to change it; a length in the toolbar changes how long it lasts; Delete takes it away.");
        DrawOverlays();
    }

    // The right-click menu.

    private sealed record MenuItem(string Label, Action? Act, bool Checked = false);

    private sealed class Menu
    {
        public int Page;
        public double X, Y;
        public List<MenuItem> Items = [];
    }

    private Menu? _menu;

    private void RightClick(int page, double ax, double ay)
    {
        _picker = null;
        _menu = null;
        SelectAt(page, ax, ay);
        if (_session is null) return;
        var menu = new Menu { Page = page, X = ax, Y = ay };
        void Add(string label, Action act, bool check = false) => menu.Items.Add(new MenuItem(label, act, check));
        void Line() => menu.Items.Add(new MenuItem("", null));
        if (_selected is { Lane: LaneKind.Lyrics } word)
        {
            var mark = _score?.Lyrics?.At(word.Bar, word.Position);
            Add("Change the words…", () => OpenLyricEditor(word.Bar, word.Position));
            if (mark is not null)
                Add(mark.Hyphen ? "Take the hyphen away" : "Join to the next syllable (hyphen)", () => { _session.SetLyric(mark.Bar, mark.Position, mark.Text, !mark.Hyphen); Refresh(); });
            Line();
            Add("Delete", () => DeleteLyric(word));
        }
        else if (_selected is { Lane: LaneKind.Chords } chord)
        {
            Add("Change the chord…", () => ChangeChord(chord));
            Line();
            Add("Delete", () => DeleteChord(chord));
        }
        else if (_selected is { Lane: LaneKind.Voice } sel && _session.NoteAt(sel.Bar, sel.Position) is { } note)
        {
            foreach (var (length, name) in new[] { (16, "a whole note"), (12, "a dotted half"), (8, "a half note"), (6, "a dotted quarter"), (4, "a quarter note"), (3, "a dotted eighth"), (2, "an eighth note"), (1, "a sixteenth note") })
            {
                int l = length;
                Add("Make it " + name, () => SetNoteLength(sel, l), note.Length == length);
            }
            Line();
            Add("Sharp (♯)", () => Accidental(1));
            Add("Flat (♭)", () => Accidental(-1));
            Add("Natural (♮)", () => Accidental(0));
            Line();
            Add("Delete (a rest in its place)", () => DeleteNote(sel));
        }
        else if (_selected is { Lane: LaneKind.Rhythm } strum && _score!.Rhythm?.At(strum.Bar, strum.Position) is { } hit)
        {
            if (!hit.Rest) Add(hit.Accent ? "Take the accent off" : "Accent it", () => { _session.EditStrums(l => l.ToggleAccent(strum.Bar, strum.Position)); Refresh(); });
            Add(hit.Rest ? "Make it a strum" : "Make it a rest", () =>
            {
                _session.EditStrums(l => { l.Remove(hit.Bar, hit.Position); l.Restore([hit with { Rest = !hit.Rest, Accent = false }]); });
                Refresh();
            });
            Line();
            Add("Delete", () => DeleteStrum(strum));
        }
        else return;
        _menu = menu;
    }

    private void MenuPick(MenuItem item)
    {
        _menu = null;
        item.Act?.Invoke();
    }

    // ------------------------------------------------------------------ words

    private static string LengthName(int sixteenths) => sixteenths switch
    {
        16 => "whole note", 12 => "dotted half", 8 => "half note", 6 => "dotted quarter", 4 => "quarter note", 3 => "dotted eighth", 2 => "eighth note", 1 => "sixteenth note", _ => $"{sixteenths} sixteenths",
    };

    private static string Article(string word) => word.StartsWith('e') ? "an" : "a";

    private static string BeatName(int position) =>
        position % 4 == 0 ? $"beat {position / 4 + 1}" : $"after beat {position / 4 + 1}";

    private void Show(string message) => _status = message;

    // ------------------------------------------------------------------ drawing helpers for the page

    private static string Px(double v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "px";

    /// <summary>A shape as a small SVG: a circle, a triangle, a square, a diamond or a small dot.</summary>
    private static MarkupString ShapeSvg(int shape, double size)
    {
        string s = size.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string inner = shape switch
        {
            1 => "<path d=\"M50 4 L96 96 L4 96 Z\"/>",
            2 => "<path d=\"M4 4 L96 4 L96 96 L4 96 Z\"/>",
            3 => "<path d=\"M50 3 L97 50 L50 97 L3 50 Z\"/>",
            _ => "<circle cx=\"50\" cy=\"50\" r=\"46\"/>",
        };
        return new MarkupString($"<svg width=\"{s}\" height=\"{s}\" viewBox=\"0 0 100 100\" preserveAspectRatio=\"none\">{inner}</svg>");
    }

    /// <summary>A small chord diagram for the list of chords, drawn as the desktop app's.</summary>
    private static MarkupString ChordIconSvg(ChordShape shape)
    {
        const double Gap = 9, Fret = 10, Top = 12, Left = 8;
        int frets = shape.FretsShown, first = shape.FirstFret;
        double w = 5 * Gap;
        var c = System.Globalization.CultureInfo.InvariantCulture;
        string F(double v) => v.ToString("0.##", c);
        var sb = new System.Text.StringBuilder();
        sb.Append($"<svg width=\"{F(Left + 5 * Gap + 20)}\" height=\"{F(Top + 5 * Fret + 4)}\" class=\"chord-icon\">");
        for (int i = 0; i < 6; i++) sb.Append($"<line x1=\"{F(Left + i * Gap)}\" y1=\"{F(Top)}\" x2=\"{F(Left + i * Gap)}\" y2=\"{F(Top + frets * Fret)}\"/>");
        for (int j = 0; j <= frets; j++) sb.Append($"<line x1=\"{F(Left)}\" y1=\"{F(Top + j * Fret)}\" x2=\"{F(Left + w)}\" y2=\"{F(Top + j * Fret)}\"/>");
        if (first == 1) sb.Append($"<rect x=\"{F(Left - 0.5)}\" y=\"{F(Top - 3)}\" width=\"{F(w + 1)}\" height=\"3\" class=\"ink\"/>");
        else sb.Append($"<text x=\"{F(Left + w + 3)}\" y=\"{F(Top + Fret / 2 + 3)}\" class=\"fr\">{first}fr</text>");
        double FretY(int f) => Top + (f - first + 0.5) * Fret;
        if (shape.Barre is { } barre)
            sb.Append($"<rect x=\"{F(Left + barre.FromString * Gap)}\" y=\"{F(FretY(barre.Fret) - 2.5)}\" width=\"{F((5 - barre.FromString) * Gap)}\" height=\"5\" class=\"ink\"/>");
        for (int i = 0; i < 6; i++)
        {
            double x = Left + i * Gap;
            int f = shape.Frets[i];
            if (f < 0)
            {
                sb.Append($"<line x1=\"{F(x - 2.5)}\" y1=\"{F(Top - 9)}\" x2=\"{F(x + 2.5)}\" y2=\"{F(Top - 4)}\"/>");
                sb.Append($"<line x1=\"{F(x - 2.5)}\" y1=\"{F(Top - 4)}\" x2=\"{F(x + 2.5)}\" y2=\"{F(Top - 9)}\"/>");
            }
            else if (f == 0) sb.Append($"<circle cx=\"{F(x)}\" cy=\"{F(Top - 6.5)}\" r=\"2.6\" class=\"open\"/>");
            else sb.Append($"<circle cx=\"{F(x)}\" cy=\"{F(FretY(f))}\" r=\"3.3\" class=\"ink\"/>");
        }
        sb.Append("</svg>");
        return new MarkupString(sb.ToString());
    }
}
