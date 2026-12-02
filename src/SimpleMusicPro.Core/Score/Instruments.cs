namespace SimpleMusicPro.Score;

/// <summary>
/// A fretted instrument for the TAB: its strings in standard tuning (as MIDI pitches, string 1 at the top of the
/// TAB first) and how far its frets go. The banjo's fifth string is the short one: it starts at the fifth fret,
/// so its first fret is numbered 6.
/// </summary>
public sealed record Instrument(string Name, IReadOnlyList<int> Standard, int HighestFret, int ShortString = 0, int ShortFrom = 0)
{
    public int Strings => Standard.Count;

    public static readonly Instrument Guitar = new("Guitar", [64, 59, 55, 50, 45, 40], 24);
    /// <summary>Five-string banjo in open G (g D G B D), the fifth string starting at the fifth fret.</summary>
    public static readonly Instrument Banjo = new("Banjo", [62, 59, 55, 50, 67], 22, ShortString: 5, ShortFrom: 5);
    public static readonly Instrument Mandolin = new("Mandolin", [76, 69, 62, 55], 20);

    public static readonly IReadOnlyList<Instrument> All = [Guitar, Banjo, Mandolin];

    /// <summary>The instrument of a name, the guitar for none or one not known.</summary>
    public static Instrument Named(string? name) => All.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)) ?? Guitar;

    /// <summary>The tuning used: the one given when it fits the strings, else the standard one.</summary>
    public IReadOnlyList<int> Tuning(IReadOnlyList<int>? custom) => custom is { } t && t.Count == Strings && t.All(p => p is >= 0 and <= 127) ? t : Standard;

    /// <summary>The fret that sounds a pitch on a string, or null when the string cannot sound it.</summary>
    public int? FretFor(int pitch, int @string, IReadOnlyList<int> tuning)
    {
        int above = pitch - tuning[@string - 1];
        if (above < 0) return null;
        if (@string == ShortString && above > 0) above += ShortFrom;   // the short string's frets go on from the neck's
        return above <= HighestFret ? above : null;
    }

    /// <summary>
    /// Where to play a note or chord: each pitch on a string of its own, as low on the neck as can be and the hand
    /// stretching as little as can be; for one note, the lowest fret that sounds it (the higher string when two
    /// are as low). Pitches no string can sound are left out.
    /// </summary>
    public IReadOnlyList<(int String, int Fret)> Place(IEnumerable<int> pitches, IReadOnlyList<int> tuning)
    {
        var wanted = pitches.Distinct().OrderByDescending(p => p).ToList();
        // A chord of more notes than strings keeps its highest ones.
        if (wanted.Count > Strings) wanted = wanted.Take(Strings).ToList();
        while (wanted.Count > 0)
        {
            List<(int, int)>? best = null;
            double bestCost = double.MaxValue;
            var used = new bool[Strings + 1];
            var current = new List<(int, int)>();
            void Search(int i)
            {
                if (i == wanted.Count)
                {
                    var fretted = current.Select(c => c.Item2).Where(f => f > 0).ToList();
                    double span = fretted.Count > 1 ? fretted.Max() - fretted.Min() : 0;
                    double cost = current.Sum(c => c.Item2) + 3 * span + current.Sum(c => c.Item1) * 0.01;
                    if (span <= 4 && cost < bestCost) { bestCost = cost; best = [.. current]; }
                    return;
                }
                for (int s = 1; s <= Strings; s++)
                {
                    if (used[s] || FretFor(wanted[i], s, tuning) is not int fret) continue;
                    used[s] = true; current.Add((s, fret));
                    Search(i + 1);
                    used[s] = false; current.RemoveAt(current.Count - 1);
                }
            }
            Search(0);
            if (best is not null) return best.OrderBy(b => b.Item1).ToList();
            // No way to play them all: leave out the lowest note and try again.
            wanted.RemoveAt(wanted.Count - 1);
        }
        return [];
    }

    private static readonly string[] Sharps = ["C", "C♯", "D", "D♯", "E", "F", "F♯", "G", "G♯", "A", "A♯", "B"];

    /// <summary>A pitch's name with its octave, such as E2 (middle C is C4).</summary>
    public static string PitchName(int pitch) => Sharps[pitch % 12] + (pitch / 12 - 1);

    /// <summary>A pitch's name without its octave, such as E.</summary>
    public static string LetterName(int pitch) => Sharps[pitch % 12];
}
