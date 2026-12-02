using SimpleMusicPro.Editing;
using SimpleMusicPro.Engraving;

namespace SimpleMusicPro.Core.Tests;

public class BlankScoreTests
{
    [Fact]
    public void A_blank_score_has_its_bars_time_key_and_tempo_and_takes_notes()
    {
        var session = ScoreSession.Blank("My tune", 3, 4, -2, false, 90, 12);
        var score = session.Build();
        Assert.Equal("My tune", score.Title);
        Assert.Equal(12, score.Bars.Count);
        Assert.All(score.Bars, b => { Assert.Equal(3, b.Numerator); Assert.Equal(4, b.Denominator); Assert.Equal(-2, b.KeySharps); Assert.Equal(12, b.Length); });
        Assert.Equal(90, score.Tempo, 0.5);
        Assert.True(session.Project.Blank);
        Assert.All(score.Bars, b => Assert.True(b.IsWholeRest || b.Items.All(i => i.IsRest)));

        session.AddNote(4, 0, 4, 70, flats: true);
        Assert.Equal(12, session.Build().Bars.Count);
        Assert.Contains(session.Build().Bars[4].Items, i => !i.IsRest);
        using var engraved = ScoreEngraver.Engrave(session.Build(), new ScoreOptions());
        Assert.NotEmpty(engraved.Pages);
    }

    [Fact]
    public void Bars_are_added_and_taken_away_but_not_those_in_use_and_a_blank_score_saves_and_opens()
    {
        var session = ScoreSession.Blank("", 4, 4, 0, false, 120, 8);
        Assert.Equal(20, session.SetBarCount(20));
        session.AddNote(9, 0, 4, 60, flats: false);
        Assert.Equal(10, session.FewestBars);
        Assert.Equal(10, session.SetBarCount(2));   // not below the bar with the note
        session.Undo();
        Assert.Equal(20, session.BarTotal);

        string folder = Path.Combine(Path.GetTempPath(), "SimpleMusicPro-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "blank.smpro");
            session.Save(path);
            var again = ScoreSession.Open(path);
            Assert.Equal(20, again.BarTotal);
            Assert.Contains(again.Build().Bars[9].Items, i => !i.IsRest);
            Assert.Equal(20, ScoreSession.OpenFrom(again.SaveWithMidi(), null).BarTotal);

            // A MIDI score can be carried on past its last note too.
            string midiPath = Path.Combine(folder, "tune.mid");
            File.WriteAllBytes(midiPath, MidiFileTests.Sample());
            var tune = ScoreSession.FromMidi(midiPath);
            int own = tune.BarTotal;
            Assert.Equal(own + 4, tune.SetBarCount(own + 4));
            Assert.Equal(own, tune.SetBarCount(1));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
