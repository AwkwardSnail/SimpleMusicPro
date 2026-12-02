namespace SimpleMusicPro.Score;

/// <summary>
/// A fret number in the guitar TAB: its bar (index), its place in the bar (in sixteenths), the string (1 the high e
/// at the top, 6 the low E at the bottom) and the fret (0 an open string).
/// </summary>
public sealed record TabNote(int Bar, int Position, int String, int Fret);

/// <summary>
/// The TAB under the other staves: fret numbers on the instrument's strings, with no rhythm of their own (they
/// stand in line with the notes above). Several strings can sound at one place, one number on each.
/// </summary>
public sealed class TabLane(int strings = 6, int highestFret = 24)
{
    public int Strings { get; } = strings;
    public int HighestFret { get; } = highestFret;

    private readonly List<TabNote> _notes = [];

    public IReadOnlyList<TabNote> Notes => _notes;

    public IEnumerable<TabNote> InBar(int bar) => _notes.Where(n => n.Bar == bar).OrderBy(n => n.Position).ThenBy(n => n.String);

    public TabNote? At(int bar, int position, int @string) => _notes.FirstOrDefault(n => n.Bar == bar && n.Position == position && n.String == @string);

    /// <summary>Writes a fret on a string at a place, in the place of the one there.</summary>
    public TabNote Set(int bar, int position, int @string, int fret)
    {
        if (position < 0) throw new ArgumentOutOfRangeException(nameof(position), "The place must be inside the bar.");
        if (@string < 1 || @string > Strings) throw new ArgumentOutOfRangeException(nameof(@string), $"The instrument has {Strings} strings.");
        if (fret < 0 || fret > HighestFret) throw new ArgumentOutOfRangeException(nameof(fret), $"A fret is from 0 (the open string) to {HighestFret}.");
        Remove(bar, position, @string);
        var note = new TabNote(bar, position, @string, fret);
        _notes.Add(note);
        return note;
    }

    public bool Remove(int bar, int position, int @string) => _notes.RemoveAll(n => n.Bar == bar && n.Position == position && n.String == @string) > 0;

    /// <summary>Puts back fret numbers as they were saved.</summary>
    public void Restore(IEnumerable<TabNote> notes)
    {
        foreach (var n in notes)
            if (n.Position >= 0 && n.String >= 1 && n.String <= Strings && n.Fret >= 0 && n.Fret <= HighestFret && At(n.Bar, n.Position, n.String) is null) _notes.Add(n);
    }
}
