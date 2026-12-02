using SimpleMusicPro.Editing;

namespace SimpleMusicPro.Core.Tests;

public class GapTests
{
    [Fact]
    public void A_deleted_rest_leaves_a_gap_that_notes_fill_and_undo_brings_back()
    {
        string folder = Path.Combine(Path.GetTempPath(), "SimpleMusicPro-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string midiPath = Path.Combine(folder, "tune.mid");
            File.WriteAllBytes(midiPath, MidiFileTests.Sample());       // 3/4: C4 and E4, a quarter each, then a quarter rest
            var session = ScoreSession.FromMidi(midiPath);
            Assert.False(session.DeleteRest(0, 0));                      // a note, not a rest
            Assert.True(session.DeleteRest(0, 8));
            Assert.Equal([(0, 8, 4)], session.Build().Gaps);
            Assert.True(session.Build().InGap(0, 8, 4));
            session.AddNote(0, 8, 2, 67, flats: false);                  // an eighth fills half the gap
            Assert.Equal([(0, 10, 2)], session.Build().Gaps);
            session.Undo();
            session.Undo();
            Assert.Empty(session.Build().Gaps);
            session.Redo();
            string path = Path.Combine(folder, "tune.smpro");
            session.Save(path);
            Assert.Equal([(0, 8, 4)], ScoreSession.Open(path).Build().Gaps);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
