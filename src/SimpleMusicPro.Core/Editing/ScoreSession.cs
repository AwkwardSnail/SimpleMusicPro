using System.Text.Json;
using SimpleMusicPro.Midi;
using SimpleMusicPro.Score;

namespace SimpleMusicPro.Editing;

/// <summary>
/// What is kept in a SimpleMusic Pro file (.smpro): which MIDI file the score is made from and which of its
/// tracks is the voice staff, the staves of the stack, and everything entered by hand (the strums). The notes
/// themselves stay in the MIDI file.
/// </summary>
public sealed class ScoreProject
{
    public int Version { get; set; } = 1;
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    /// <summary>The MIDI file: relative to the project file when it is beside it or below it, else in full.</summary>
    public string MidiFile { get; set; } = "";
    /// <summary>The track of the voice staff, counted from 0 among the file's tracks of notes.</summary>
    public int VoiceTrack { get; set; }
    public bool ShowVoice { get; set; } = true;
    public bool ShowRhythm { get; set; } = true;
    public string RhythmLabel { get; set; } = "";
    public List<RhythmHit> Rhythm { get; set; } = [];
    public bool ShowChords { get; set; } = true;
    public List<ChordMark> Chords { get; set; } = [];
    public bool ShowLyrics { get; set; } = true;
    public List<LyricMark> Lyrics { get; set; } = [];
    /// <summary>The melody as changed by hand, in the place of the voice track's notes; null while it is the MIDI file's.</summary>
    public List<MelodyNote>? Melody { get; set; }
    /// <summary>Whether the TAB is part of the stack (off unless chosen), and its fret numbers.</summary>
    public bool ShowTab { get; set; }
    public List<TabNote> Tab { get; set; } = [];
    /// <summary>The TAB's instrument (Guitar, Banjo or Mandolin) and its strings' pitches when not in standard tuning.</summary>
    public string TabInstrument { get; set; } = "Guitar";
    public List<int>? TabTuning { get; set; }
    /// <summary>Rests deleted from the voice staff: time left to fill (from, in sixteenths from the start, and how long).</summary>
    public List<MelodyGap> Gaps { get; set; } = [];
    /// <summary>
    /// The MIDI file itself (base64), kept in the score by the web version, where there are no folders to find it
    /// in; null when the score only names its MIDI file.
    /// </summary>
    public string? MidiData { get; set; }
    /// <summary>A score started blank (its MIDI file made up, with no notes), not from a MIDI file.</summary>
    public bool Blank { get; set; }
    /// <summary>The fewest bars the score has: more than its MIDI file's notes fill (0 for as many as they fill).</summary>
    public int BarCount { get; set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <exception cref="InvalidDataException">The text is not a SimpleMusic Pro file.</exception>
    public static ScoreProject FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<ScoreProject>(json) ?? throw new InvalidDataException("The file is empty."); }
        catch (JsonException e) { throw new InvalidDataException("This is not a SimpleMusic Pro file.", e); }
    }
}

/// <summary>Time in the voice staff with no note and no rest drawn while editing: a rest deleted, to be filled.</summary>
public sealed record MelodyGap(long Start, int Length)
{
    public long End => Start + Length;
}

/// <summary>
/// A score being worked on: the MIDI file it is made from, what has been entered by hand, undo and redo, and
/// the score as it now stands, ready to be drawn.
/// </summary>
public sealed class ScoreSession
{
    private readonly Stack<string> _undo = new(), _redo = new();
    private IReadOnlyList<Measure>? _bars;
    private int _barsTrack = -1, _barsAtLeast;

    public ScoreProject Project { get; private set; } = new();
    public MidiFile? Midi { get; private set; }
    /// <summary>The MIDI file's contents, when the score was started or opened from them.</summary>
    public byte[]? MidiBytes { get; private set; }
    /// <summary>The MIDI file's full path.</summary>
    public string? MidiPath { get; private set; }
    /// <summary>Where the project was last saved or opened from; null for a new one.</summary>
    public string? ProjectPath { get; private set; }
    public bool Modified { get; private set; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Starts a new score from a MIDI file, with the track that looks most like a melody as the voice staff.</summary>
    public static ScoreSession FromMidi(string path)
    {
        var session = FromMidi(File.ReadAllBytes(path), Path.GetFileName(path));
        session.MidiPath = Path.GetFullPath(path);
        session.Project.MidiFile = session.MidiPath;
        return session;
    }

    /// <summary>Starts a score from a MIDI file's contents (the name gives the title when the file has none).</summary>
    public static ScoreSession FromMidi(byte[] data, string fileName)
    {
        var midi = MidiFile.Read(data);
        var session = new ScoreSession { Midi = midi, MidiBytes = data, Modified = true };
        session.Project.MidiFile = fileName;
        session.Project.Title = midi.Title.Length > 0 ? midi.Title : Path.GetFileNameWithoutExtension(fileName);
        session.Project.VoiceTrack = MelodyTrack(midi);
        // The song's words, when the file has them, are put on the voice staff's notes to start with.
        var bars = session.Bars();
        session.Project.Lyrics = LyricImport.FromMidi(midi, bars);
        return session;
    }

    /// <summary>
    /// Starts a blank score: no notes, in a time signature and key, at a tempo, with so many empty bars. Its MIDI file
    /// is made up and kept in the score when it is saved.
    /// </summary>
    public static ScoreSession Blank(string title, int numerator, int denominator, int sharps, bool minor, double beatsPerMinute, int bars)
    {
        var session = FromMidi(MidiFile.Blank(numerator, denominator, sharps, minor, beatsPerMinute), "Blank.mid");
        session.Project.Blank = true;
        session.Project.BarCount = Math.Clamp(bars, 1, MaxBars);
        session.Project.Title = title.Trim();
        session.Project.Lyrics = [];
        session._bars = null;
        return session;
    }

    /// <summary>The most bars a score can be given.</summary>
    public const int MaxBars = 999;

    /// <summary>How many bars the score has.</summary>
    public int BarTotal => Bars().Count;

    /// <summary>The fewest bars the score can be cut to: those its MIDI file's notes fill, and those with anything in them.</summary>
    public int FewestBars
    {
        get
        {
            if (Midi is null || Midi.Tracks.Count == 0) return 1;
            int own = Quantizer.Voice(Midi, Midi.Tracks[Math.Clamp(Project.VoiceTrack, 0, Midi.Tracks.Count - 1)]).Count;
            var p = Project;
            int used = new[]
            {
                p.Rhythm.Select(h => h.Bar).DefaultIfEmpty(-1).Max(), p.Chords.Select(c => c.Bar).DefaultIfEmpty(-1).Max(),
                p.Lyrics.Select(l => l.Bar).DefaultIfEmpty(-1).Max(), p.Tab.Select(t => t.Bar).DefaultIfEmpty(-1).Max(),
                (p.Melody ?? []).Select(n => BarOf(n.Start)?.Bar ?? int.MaxValue - 1).DefaultIfEmpty(-1).Max(),
            }.Max() + 1;
            return Math.Max(1, Math.Max(own, used));
        }
    }

    /// <summary>Gives the score so many bars (no fewer than <see cref="FewestBars"/>), as one step; returns how many it has.</summary>
    public int SetBarCount(int bars)
    {
        bars = Math.Clamp(bars, FewestBars, MaxBars);
        Change(p => p.BarCount = bars);
        _bars = null;
        return BarTotal;
    }

    /// <summary>Opens a saved score; its MIDI file must still be where it was (or beside the project file).</summary>
    /// <exception cref="FileNotFoundException">The MIDI file the score is made from cannot be found.</exception>
    public static ScoreSession Open(string projectPath)
    {
        var project = ScoreProject.FromJson(File.ReadAllText(projectPath));
        if (project.Blank && project.MidiData is not null)
        {
            // A blank score's made-up MIDI file is carried in the score.
            var blank = OpenFrom(File.ReadAllText(projectPath), null);
            blank.ProjectPath = Path.GetFullPath(projectPath);
            return blank;
        }
        string folder = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
        string midiPath = Path.IsPathRooted(project.MidiFile) ? project.MidiFile : Path.GetFullPath(Path.Combine(folder, project.MidiFile));
        if (!File.Exists(midiPath))
        {
            // Moved together with the project: look beside it.
            string beside = Path.Combine(folder, Path.GetFileName(project.MidiFile));
            if (!File.Exists(beside))
            {
                // A score saved by the web version carries its MIDI file.
                if (project.MidiData is not null)
                {
                    var carried = OpenFrom(File.ReadAllText(projectPath), null);
                    carried.ProjectPath = Path.GetFullPath(projectPath);
                    return carried;
                }
                throw new FileNotFoundException($"The MIDI file this score is made from, {Path.GetFileName(project.MidiFile)}, could not be found.", midiPath);
            }
            midiPath = beside;
        }
        var midi = MidiFile.Read(midiPath);
        project.MidiData = null;   // the MIDI file found is the one used
        project.VoiceTrack = Math.Clamp(project.VoiceTrack, 0, Math.Max(0, midi.Tracks.Count - 1));
        return new ScoreSession { Project = project, Midi = midi, MidiPath = midiPath, ProjectPath = Path.GetFullPath(projectPath) };
    }

    /// <summary>
    /// Opens a saved score from its text: with the MIDI file it carries, or else the one given.
    /// </summary>
    /// <exception cref="FileNotFoundException">The score carries no MIDI file and none was given.</exception>
    public static ScoreSession OpenFrom(string json, byte[]? midiData)
    {
        var project = ScoreProject.FromJson(json);
        byte[] data = project.MidiData is { } b64 ? Convert.FromBase64String(b64)
            : midiData ?? throw new FileNotFoundException($"This score is made from the MIDI file {Path.GetFileName(project.MidiFile)}: open it with the score.");
        var midi = MidiFile.Read(data);
        project.MidiData = null;   // kept as bytes, not in the undo steps
        project.VoiceTrack = Math.Clamp(project.VoiceTrack, 0, Math.Max(0, midi.Tracks.Count - 1));
        return new ScoreSession { Project = project, Midi = midi, MidiBytes = data };
    }

    /// <summary>The score as the text of a .smpro file, carrying its MIDI file (as the web version saves it).</summary>
    public string SaveWithMidi()
    {
        Project.MidiFile = Path.GetFileName(Project.MidiFile);
        Project.MidiData = MidiBytes is null ? null : Convert.ToBase64String(MidiBytes);
        string json = Project.ToJson();
        Project.MidiData = null;   // not kept in memory, nor in the undo steps
        Modified = false;
        return json;
    }

    public void Save(string path)
    {
        string full = Path.GetFullPath(path), folder = Path.GetDirectoryName(full)!;
        // Kept relative when the MIDI file is beside the project or below it, so the two can be moved together.
        if (MidiPath is null)
        {
            // No MIDI file on disk (a blank score, or one opened from a score that carried it): carried in the score.
            File.WriteAllText(full, SaveWithMidi());
            ProjectPath = full;
            return;
        }
        string relative = Path.GetRelativePath(folder, MidiPath);
        Project.MidiFile = !relative.StartsWith("..") && !Path.IsPathRooted(relative) ? relative : MidiPath;
        File.WriteAllText(full, Project.ToJson());
        ProjectPath = full;
        Modified = false;
    }

    /// <summary>The track of a MIDI file most like a melody: one note at a time, not drums, the most notes.</summary>
    public static int MelodyTrack(MidiFile midi)
    {
        var tracks = midi.Tracks.Select((t, i) => (Track: t, Index: i)).Where(x => !x.Track.IsPercussion && x.Track.Notes.Count > 0).ToList();
        var single = tracks.Where(x => x.Track.MostAtOnce == 1).OrderByDescending(x => x.Track.Notes.Count).FirstOrDefault();
        if (single.Track is not null) return single.Index;
        return tracks.Count > 0 ? tracks.OrderBy(x => x.Track.MostAtOnce).ThenByDescending(x => x.Track.Notes.Count).First().Index : 0;
    }

    /// <summary>The score as it now stands.</summary>
    public ScoreDocument Build()
    {
        if (Midi is null || Midi.Tracks.Count == 0) return new ScoreDocument();
        var frame = Bars();
        // The bars (their places, time and key signatures) are the MIDI file's; the notes are the hand-made melody's, once there is one.
        var bars = Project.Melody is null ? frame : Quantizer.Rewrite(frame, Project.Melody);
        RhythmLane? lane = null;
        if (Project.ShowRhythm)
        {
            lane = new RhythmLane { Label = Project.RhythmLabel };
            lane.Restore(Project.Rhythm.Where(h => h.Bar < bars.Count && h.Position < bars[h.Bar].Length).OrderBy(h => h.Bar).ThenBy(h => h.Position));
        }
        ChordLane? chords = null;
        if (Project.ShowChords)
        {
            chords = new ChordLane();
            chords.Restore(Project.Chords.Where(c => c.Bar < bars.Count && c.Position < bars[c.Bar].Length));
        }
        LyricLane? lyrics = null;
        if (Project.ShowLyrics)
        {
            lyrics = new LyricLane();
            lyrics.Restore(Project.Lyrics.Where(l => l.Bar < bars.Count && l.Position < bars[l.Bar].Length));
        }
        TabLane? tab = null;
        if (Project.ShowTab)
        {
            var instrument = Instrument();
            tab = new TabLane(instrument.Strings, instrument.HighestFret);
            tab.Restore(Project.Tab.Where(t => t.Bar < bars.Count && t.Position < bars[t.Bar].Length));
        }
        return new ScoreDocument
        {
            Title = Project.Title, Subtitle = Project.Subtitle, Tempo = Midi.TempoAt(0),
            Gaps = GapsByBar(bars),
            Bars = bars, ShowVoice = Project.ShowVoice, Rhythm = lane, Chords = chords, Lyrics = lyrics, Tab = tab,
        };
    }

    /// <summary>The bars of the voice track, made once for each track chosen.</summary>
    private IReadOnlyList<Measure> Bars()
    {
        if (Midi is null || Midi.Tracks.Count == 0) return [];
        int track = Math.Clamp(Project.VoiceTrack, 0, Midi.Tracks.Count - 1);
        if (_bars is null || _barsTrack != track || _barsAtLeast != Project.BarCount)
        {
            _bars = Quantizer.Voice(Midi, Midi.Tracks[track], Project.BarCount);
            (_barsTrack, _barsAtLeast) = (track, Project.BarCount);
        }
        return _bars;
    }

    /// <summary>Whether the MIDI file has words to take.</summary>
    public bool MidiHasWords => Midi is not null && LyricImport.Words(Midi).Count > 0;

    /// <summary>Takes the words from the MIDI file again, onto the notes of the voice staff as it now is, in the place of all the words there; one step.</summary>
    public int TakeLyricsFromMidi()
    {
        if (Midi is null) return 0;
        var marks = LyricImport.FromMidi(Midi, Build().Bars);
        Change(p => p.Lyrics = marks);
        return marks.Count;
    }

    // ------------------------------------------------------------------ the melody

    /// <summary>Whether the melody has been changed by hand (it is no longer the voice track's notes as they are).</summary>
    public bool MelodyChanged => Project.Melody is not null;

    /// <summary>The melody's notes as they now are: the hand-made ones, or the voice track's.</summary>
    public IReadOnlyList<MelodyNote> Melody()
    {
        if (Project.Melody is not null) return Project.Melody;
        if (Midi is null || Midi.Tracks.Count == 0) return [];
        return Quantizer.Notes(Midi, Midi.Tracks[Math.Clamp(Project.VoiceTrack, 0, Midi.Tracks.Count - 1)]);
    }

    /// <summary>Where a place of a bar is, in sixteenths from the start of the piece, and where its bar ends.</summary>
    private (long Moment, long BarEnd) Place(int bar, int position)
    {
        var bars = Bars();
        if (bar < 0 || bar >= bars.Count || position < 0 || position >= bars[bar].Length)
            throw new ArgumentOutOfRangeException(nameof(position), "The place must be inside the bar.");
        return (bars[bar].Start + position, bars[bar].Start + bars[bar].Length);
    }

    /// <summary>
    /// Changes the melody as one step; the first change makes the voice track's notes the score's own. With the TAB
    /// in the stack, the numbers of the part changed (a bar, from a place, so long) are written again from its notes.
    /// </summary>
    private T EditMelody<T>(Func<List<MelodyNote>, T> edit, Func<T, (int Bar, int Position, int Length)?>? changed = null)
    {
        T result = default!;
        var notes = Melody().ToList();
        Change(p =>
        {
            result = edit(notes);
            p.Melody = [.. notes.OrderBy(n => n.Start)];
            p.Gaps = Tidy(p.Gaps, notes);
            if (p.ShowTab && changed?.Invoke(result) is (var bar, var position, var length)) Retab(p, notes, bar, position, length);
        });
        return result;
    }

    /// <summary>The instrument of the TAB.</summary>
    public Instrument Instrument() => Score.Instrument.Named(Project.TabInstrument);

    /// <summary>The pitches its strings are tuned to, string 1 first.</summary>
    public IReadOnlyList<int> Tuning() => Instrument().Tuning(Project.TabTuning);

    /// <summary>The bar a moment is in, and its place in it.</summary>
    private (int Bar, int Position)? BarOf(long moment)
    {
        var bars = Bars();
        for (int k = 0; k < bars.Count; k++)
            if (moment >= bars[k].Start && moment < bars[k].Start + bars[k].Length) return (k, (int)(moment - bars[k].Start));
        return null;
    }

    /// <summary>Writes again the TAB numbers of part of a bar from the notes that start there.</summary>
    private void Retab(ScoreProject p, IReadOnlyList<MelodyNote> notes, int bar, int position, int length)
    {
        var bars = Bars();
        if (bar < 0 || bar >= bars.Count) return;
        length = Math.Max(1, length);
        long from = bars[bar].Start + position, to = from + length;
        p.Tab.RemoveAll(t => t.Bar == bar && t.Position >= position && t.Position < position + length);
        var instrument = Instrument();
        var tuning = Tuning();
        foreach (var note in notes.Where(n => n.Start >= from && n.Start < to))
            foreach (var (str, fret) in instrument.Place(note.Pitches, tuning))
                p.Tab.Add(new TabNote(bar, (int)(note.Start - bars[bar].Start), str, fret, InBar(note, bars[bar])));
        p.Tab = [.. p.Tab.OrderBy(n => n.Bar).ThenBy(n => n.Position).ThenBy(n => n.String)];
    }

    /// <summary>The TAB numbers for all the melody's notes, on the instrument as tuned.</summary>
    private List<TabNote> TabFromNotes()
    {
        var instrument = Instrument();
        var tuning = Tuning();
        var tab = new List<TabNote>();
        foreach (var note in Melody())
            if (BarOf(note.Start) is (var bar, var position))
                foreach (var (str, fret) in instrument.Place(note.Pitches, tuning)) tab.Add(new TabNote(bar, position, str, fret, InBar(note, Bars()[bar])));
        return [.. tab.OrderBy(n => n.Bar).ThenBy(n => n.Position).ThenBy(n => n.String)];
    }

    /// <summary>A note's length for the TAB: as long as it is, up to the end of its bar.</summary>
    private static int InBar(MelodyNote note, Measure bar) => (int)Math.Min(note.Length, bar.Start + bar.Length - note.Start);

    /// <summary>Writes the whole TAB again from the melody's notes, in the place of the numbers there; one step.</summary>
    public void TakeTabFromNotes() => Change(p => p.Tab = TabFromNotes());

    /// <summary>
    /// Chooses the TAB's instrument and tuning (null for standard, else custom even when it is the same) as one step. With <paramref name="rewrite"/> the
    /// numbers are written again from the notes; else those on strings the instrument does not have are dropped.
    /// </summary>
    public void SetInstrument(string name, IReadOnlyList<int>? tuning, bool rewrite)
    {
        var instrument = Score.Instrument.Named(name);
        bool custom = tuning is not null && instrument.Tuning(tuning) == tuning;
        Change(p =>
        {
            p.TabInstrument = instrument.Name;
            p.TabTuning = custom ? [.. tuning!] : null;
            if (rewrite) p.Tab = TabFromNotes();
            else p.Tab.RemoveAll(t => t.String > instrument.Strings || t.Fret > instrument.HighestFret);
        });
    }

    /// <summary>The note sounding at a place, or null for a rest.</summary>
    public MelodyNote? NoteAt(int bar, int position) => MelodyEdit.At(Melody(), Place(bar, position).Moment);

    /// <summary>Adds a note at a place, cut to fit the bar, in the place of what sounds there; one step.</summary>
    public MelodyNote AddNote(int bar, int position, int length, int pitch, bool flats)
    {
        var (moment, end) = Place(bar, position);
        return EditMelody(n => MelodyEdit.Add(n, moment, length, pitch, flats, end), note => (bar, position, note.Length));
    }

    /// <summary>Puts a rest of a length at a place (shortening or taking away the notes there); one step.</summary>
    public void AddRest(int bar, int position, int length)
    {
        var (moment, end) = Place(bar, position);
        int cleared = (int)Math.Min(length, end - moment);
        EditMelody(n => { MelodyEdit.Clear(n, moment, cleared); return 0; }, _ => (bar, position, cleared));
    }

    /// <summary>Takes away the note sounding at a place (a rest takes its place); one step.</summary>
    public void RemoveNote(int bar, int position)
    {
        if (NoteAt(bar, position) is not { } note) return;
        var at = BarOf(note.Start);
        EditMelody(n => n.RemoveAll(x => x.Start == note.Start), _ => at is (var b, var p) ? (b, p, note.Length) : null);
    }

    /// <summary>Gives the note sounding at a place another length, cut to fit its bar; one step. Returns it, or null for none.</summary>
    public MelodyNote? SetNoteLength(int bar, int position, int length)
    {
        if (NoteAt(bar, position) is not { } note) return null;
        long end = Bars().Where(m => m.Start <= note.Start).Select(m => m.Start + m.Length).DefaultIfEmpty(note.End).Last();
        var at = BarOf(note.Start);
        return EditMelody(n => MelodyEdit.SetLength(n, note.Start, length, end),
            changed => at is (var b, var p) ? (b, p, Math.Max(note.Length, changed?.Length ?? 0)) : null);
    }

    /// <summary>Gives the note sounding at a place another pitch (and spelling); one step. Returns it, or null for none.</summary>
    public MelodyNote? SetNotePitch(int bar, int position, int pitch, bool flats)
    {
        if (NoteAt(bar, position) is not { } note) return null;
        return EditMelody(n =>
        {
            int i = n.FindIndex(x => x.Start == note.Start);
            n[i] = note with { Pitches = [Math.Clamp(pitch, 0, 127)], Flats = flats };
            return n[i];
        }, changed => BarOf(changed.Start) is (var b, var p) ? (b, p, 1) : null);
    }

    /// <summary>Writes a fret number on a string at a place (in the place of the one there), as one step.</summary>
    public TabNote SetTab(int bar, int position, int @string, int fret, int length = 0)
    {
        Place(bar, position);   // inside the bar
        var instrument = Instrument();
        var lane = new TabLane(instrument.Strings, instrument.HighestFret);
        lane.Restore(Project.Tab);
        TabNote note = null!;
        Change(p =>
        {
            note = lane.Set(bar, position, @string, fret, length > 0 ? Math.Min(length, Bars()[bar].Length - position) : 0);
            p.Tab = [.. lane.Notes.OrderBy(n => n.Bar).ThenBy(n => n.Position).ThenBy(n => n.String)];
        });
        return note;
    }

    /// <summary>Gives the TAB's place a length (cut to fit the bar), as one step; returns the length given.</summary>
    public int SetTabLength(int bar, int position, int length)
    {
        length = Math.Min(length, Bars()[bar].Length - position);
        Change(p =>
        {
            for (int i = 0; i < p.Tab.Count; i++)
                if (p.Tab[i].Bar == bar && p.Tab[i].Position == position) p.Tab[i] = p.Tab[i] with { Length = length };
        });
        return length;
    }

    /// <summary>Takes away the fret number on a string at a place, as one step.</summary>
    public void RemoveTab(int bar, int position, int @string) =>
        Change(p => p.Tab.RemoveAll(n => n.Bar == bar && n.Position == position && n.String == @string));

    /// <summary>Goes back to the voice track's notes, as they are in the MIDI file; one step.</summary>
    public void TakeNotesFromMidi() => Change(p => { p.Melody = null; p.Gaps = []; });

    /// <summary>
    /// Deletes the rest at a place of the voice staff: its time becomes a gap, shown while editing as places to fill
    /// (and written as a rest on paper); one step. Returns false when no rest starts there.
    /// </summary>
    public bool DeleteRest(int bar, int position)
    {
        var (moment, _) = Place(bar, position);
        var built = Project.Melody is null ? Bars() : Quantizer.Rewrite(Bars(), Project.Melody);
        if (built[bar].Items.FirstOrDefault(i => i.Start == position && i.IsRest) is not { } rest) return false;
        var notes = Melody();
        Change(p => p.Gaps = Tidy([.. p.Gaps, new MelodyGap(moment, rest.Length)], notes));
        return true;
    }

    /// <summary>Gaps joined where they touch, and cut back where notes sound.</summary>
    private static List<MelodyGap> Tidy(IEnumerable<MelodyGap> gaps, IReadOnlyList<MelodyNote> notes)
    {
        var free = new SortedSet<long>();
        foreach (var g in gaps)
            for (long t = g.Start; t < g.End; t++)
                if (!notes.Any(n => t >= n.Start && t < n.End)) free.Add(t);
        var tidy = new List<MelodyGap>();
        foreach (long t in free)
            if (tidy.Count > 0 && tidy[^1].End == t) tidy[^1] = tidy[^1] with { Length = tidy[^1].Length + 1 };
            else tidy.Add(new MelodyGap(t, 1));
        return tidy;
    }

    /// <summary>The gaps as stretches of bars (one split at a bar line becomes two).</summary>
    private List<(int Bar, int Position, int Length)> GapsByBar(IReadOnlyList<Measure> bars)
    {
        var list = new List<(int, int, int)>();
        foreach (var g in Project.Gaps)
            for (int k = 0; k < bars.Count; k++)
            {
                long from = Math.Max(g.Start, bars[k].Start), to = Math.Min(g.End, bars[k].Start + bars[k].Length);
                if (from < to) list.Add((k, (int)(from - bars[k].Start), (int)(to - from)));
            }
        return list;
    }

    /// <summary>Writes a syllable at a place (empty text takes it away), as one step. Returns it, or null when taken away.</summary>
    public LyricMark? SetLyric(int bar, int position, string text, bool hyphen)
    {
        var lane = new LyricLane();
        lane.Restore(Project.Lyrics);
        LyricMark? mark = null;
        Change(p =>
        {
            mark = lane.Set(bar, position, text, hyphen);
            p.Lyrics = [.. lane.Marks.OrderBy(m => m.Bar).ThenBy(m => m.Position)];
        });
        return mark;
    }

    /// <summary>Takes away the syllable at a place, as one step.</summary>
    public void RemoveLyric(int bar, int position) =>
        Change(p => p.Lyrics.RemoveAll(m => m.Bar == bar && m.Position == position));

    /// <summary>Writes a chord at a place (in the place of the one there), as one step that can be undone.</summary>
    public ChordMark SetChord(int bar, int position, string name)
    {
        var score = Build();
        var lane = score.Chords ?? throw new InvalidOperationException("There is no chord row in the stack.");
        if (score.ChordTooClose(bar, position))
            throw new ArgumentOutOfRangeException(nameof(position), "Chords stand at least a quarter note apart.");
        ChordMark mark = null!;
        Change(p =>
        {
            mark = lane.Set(bar, position, name);
            p.Chords = [.. lane.Marks.OrderBy(m => m.Bar).ThenBy(m => m.Position)];
        });
        return mark;
    }

    /// <summary>Takes away the chord at a place, as one step.</summary>
    public void RemoveChord(int bar, int position) =>
        Change(p => p.Chords.RemoveAll(m => m.Bar == bar && m.Position == position));

    /// <summary>Makes a change as one step that can be undone.</summary>
    public void Change(Action<ScoreProject> change)
    {
        string before = Project.ToJson();
        change(Project);
        if (Project.ToJson() == before) return;
        _undo.Push(before);
        _redo.Clear();
        Modified = true;
    }

    /// <summary>Adds a strum (or rest) through a rhythm staff, which settles what it replaces, as one step.</summary>
    public RhythmHit AddStrum(int bar, int position, int length, bool rest, bool accent)
    {
        var score = Build();
        var lane = score.Rhythm ?? throw new InvalidOperationException("There is no rhythm staff in the stack.");
        RhythmHit added = null!;
        Change(p =>
        {
            added = lane.Add(bar, position, length, score.Bars[bar].Length, rest, accent);
            p.Rhythm = [.. lane.Hits.OrderBy(h => h.Bar).ThenBy(h => h.Position)];
        });
        return added;
    }

    /// <summary>
    /// Gives the strum sounding at a place a new length (and makes it a strum or a rest, with or without an accent),
    /// as one step. It keeps its start; a longer one takes the place of what follows it, cut to fit the bar.
    /// Returns the strum as it now is, or null when there was none.
    /// </summary>
    public RhythmHit? ChangeStrum(int bar, int position, int length, bool rest, bool accent)
    {
        var score = Build();
        var lane = score.Rhythm;
        if (lane?.At(bar, position) is not { } old) return null;
        RhythmHit changed = null!;
        Change(p =>
        {
            lane.Remove(old.Bar, old.Position);
            changed = lane.Add(old.Bar, old.Position, length, score.Bars[old.Bar].Length, rest, !rest && accent);
            p.Rhythm = [.. lane.Hits.OrderBy(h => h.Bar).ThenBy(h => h.Position)];
        });
        return changed;
    }

    /// <summary>Changes the strum sounding at a place with a function of the lane (remove it, accent it...), as one step.</summary>
    public void EditStrums(Action<RhythmLane> edit)
    {
        var lane = Build().Rhythm;
        if (lane is null) return;
        Change(p => { edit(lane); p.Rhythm = [.. lane.Hits.OrderBy(h => h.Bar).ThenBy(h => h.Position)]; });
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Push(Project.ToJson());
        Project = ScoreProject.FromJson(_undo.Pop());
        Modified = true;
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Push(Project.ToJson());
        Project = ScoreProject.FromJson(_redo.Pop());
        Modified = true;
    }
}
