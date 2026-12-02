using SimpleMusicPro.Editing;
using SimpleMusicPro.Engraving;
using SimpleMusicPro.Score;

namespace SimpleMusicPro.Core.Tests;

public class TabTests
{
    [Fact]
    public void Fret_numbers_stand_on_their_strings_under_their_notes()
    {
        var (midi, track) = QuantizerHelper.Make((0, 4, 64), (4, 4, 67), (8, 8, 71));
        var score = new ScoreDocument { Bars = Quantizer.Voice(midi, track), Tab = new TabLane() };
        score.Tab.Set(0, 0, 1, 0);        // the open high e
        score.Tab.Set(0, 4, 2, 8);
        score.Tab.Set(0, 8, 3, 4);        // a chord: three strings at once
        score.Tab.Set(0, 8, 4, 14);
        score.Tab.Set(0, 8, 6, 12);
        using var engraved = ScoreEngraver.Engrave(score, new ScoreOptions());
        var numbers = engraved.Items.Where(i => i.Lane == LaneKind.Tab).ToList();
        Assert.Equal(5, numbers.Count);
        var notes = engraved.Items.Where(i => i.Lane == LaneKind.Voice).ToList();
        var band = engraved.Bands.Single(b => b.Lane == LaneKind.Tab);
        foreach (var n in numbers)
        {
            var above = notes.First(v => v.Position == n.Position);
            Assert.InRange(n.Bounds.X + n.Bounds.Width / 2 - (above.Bounds.X + above.Bounds.Width / 2), -3, 3);
            Assert.True(n.Bounds.Y > above.Bounds.Y + above.Bounds.Height, "under the voice staff");
            Assert.InRange(n.Bounds.Y + n.Bounds.Height / 2, band.Top, band.Bottom);
        }
        // Strings go down from the high e: string 6 lowest on the page.
        var chord = numbers.Where(n => n.Position == 8).OrderBy(n => n.String).ToList();
        Assert.True(chord.Zip(chord.Skip(1)).All(p => p.First.Bounds.Y < p.Second.Bounds.Y));
    }

    [Fact]
    public void Frets_are_checked_saved_and_undone_and_the_tab_is_off_until_chosen()
    {
        var lane = new TabLane();
        Assert.Throws<ArgumentOutOfRangeException>(() => lane.Set(0, 0, 7, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => lane.Set(0, 0, 1, 25));
        Assert.Equal(5, lane.Set(0, 0, 1, 5).Fret);
        Assert.Equal(7, lane.Set(0, 0, 1, 7).Fret);   // in the place of the 5
        Assert.Single(lane.Notes);

        string folder = Path.Combine(Path.GetTempPath(), "SimpleMusicPro-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string midiPath = Path.Combine(folder, "tune.mid");
            File.WriteAllBytes(midiPath, MidiFileTests.Sample());
            var session = ScoreSession.FromMidi(midiPath);
            Assert.Null(session.Build().Tab);
            session.Change(p => p.ShowTab = true);
            session.SetTab(0, 0, 2, 3);
            session.SetTab(0, 4, 5, 10);
            session.RemoveTab(0, 0, 2);
            session.Undo();
            string path = Path.Combine(folder, "tune.smpro");
            session.Save(path);
            var again = ScoreSession.Open(path).Build().Tab!;
            Assert.Equal([(0, 2, 3), (4, 5, 10)], again.Notes.Select(n => (n.Position, n.String, n.Fret)).ToArray());
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}

public class FrettingTests
{
    [Fact]
    public void A_note_goes_on_the_lowest_fret_and_a_chord_on_strings_of_its_own()
    {
        var guitar = Instrument.Guitar;
        Assert.Equal([(2, 1)], guitar.Place([60], guitar.Standard));          // middle C: B string, 1st fret
        Assert.Equal([(1, 0)], guitar.Place([64], guitar.Standard));          // the open high e
        Assert.Equal([(1, 0), (2, 1), (3, 0), (4, 2), (5, 3)], guitar.Place([48, 52, 55, 60, 64], guitar.Standard));   // open C
        Assert.Empty(guitar.Place([30], guitar.Standard));                    // below the low E
        // Drop D: the low D is the open sixth string.
        Assert.Equal([(6, 0)], guitar.Place([38], [64, 59, 55, 50, 45, 38]));
        var mandolin = Instrument.Mandolin;
        Assert.Equal([(4, 5)], mandolin.Place([60], mandolin.Standard));
        // The banjo's short fifth string: its open g, and its first fret numbered 6.
        var banjo = Instrument.Banjo;
        Assert.Equal([(5, 0)], banjo.Place([67], banjo.Standard));
        Assert.Equal(6, banjo.FretFor(68, 5, banjo.Standard));
        Assert.Null(banjo.FretFor(66, 5, banjo.Standard));
    }

    [Fact]
    public void Notes_put_in_the_voice_staff_get_their_numbers_on_the_instrument_as_tuned()
    {
        string folder = Path.Combine(Path.GetTempPath(), "SimpleMusicPro-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string midiPath = Path.Combine(folder, "tune.mid");
            File.WriteAllBytes(midiPath, MidiFileTests.Sample());       // 3/4: C4 and E4, a quarter each
            var session = ScoreSession.FromMidi(midiPath);
            session.AddNote(0, 8, 4, 67, flats: false);                  // no TAB yet: no numbers
            Assert.Empty(session.Project.Tab);
            session.Change(p => p.ShowTab = true);
            session.AddNote(0, 8, 4, 67, flats: false);                  // G4: high e, 3rd fret
            Assert.Equal([(8, 1, 3)], Numbers(session));
            session.TakeTabFromNotes();
            Assert.Equal([(0, 2, 1), (4, 1, 0), (8, 1, 3)], Numbers(session));
            Assert.All(session.Project.Tab, t => Assert.Equal(4, t.Length));   // the notes' own lengths, to start with
            Assert.Equal(2, session.SetTabLength(0, 4, 2));                     // then the TAB's own
            Assert.Equal(2, session.Project.Tab.Single(t => t.Position == 4).Length);
            Assert.Equal(4, session.SetTabLength(0, 8, 16));                    // cut to fit the bar
            session.Undo();
            session.SetNotePitch(0, 4, 62, flats: false);                // D4: B string, 3rd fret
            Assert.Equal([(0, 2, 1), (4, 2, 3), (8, 1, 3)], Numbers(session));
            session.RemoveNote(0, 8);
            Assert.Equal([(0, 2, 1), (4, 2, 3)], Numbers(session));
            session.Undo();
            Assert.Equal([(0, 2, 1), (4, 2, 3), (8, 1, 3)], Numbers(session));

            session.SetInstrument("Mandolin", null, rewrite: true);
            Assert.Equal(4, session.Build().Tab!.Strings);
            Assert.Equal([(0, 4, 5), (4, 3, 0), (8, 3, 5)], Numbers(session));
            session.SetInstrument("Guitar", [64, 59, 55, 50, 45, 40], rewrite: false);   // custom, though standard
            string path = Path.Combine(folder, "tune.smpro");
            session.Save(path);
            var again = ScoreSession.Open(path);
            Assert.Equal("Guitar", again.Instrument().Name);
            Assert.NotNull(again.Project.TabTuning);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static (int, int, int)[] Numbers(ScoreSession session) =>
        session.Project.Tab.Select(n => (n.Position, n.String, n.Fret)).ToArray();
}
