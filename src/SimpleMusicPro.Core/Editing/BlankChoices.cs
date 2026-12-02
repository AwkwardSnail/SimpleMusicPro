namespace SimpleMusicPro.Editing;

/// <summary>What a blank score can start in: the time signatures and keys offered, alike on the desktop and the web.</summary>
public static class BlankChoices
{
    public static readonly (string Name, int Numerator, int Denominator)[] Times =
        [("4/4", 4, 4), ("3/4", 3, 4), ("2/4", 2, 4), ("2/2", 2, 2), ("6/8", 6, 8), ("9/8", 9, 8), ("12/8", 12, 8), ("5/4", 5, 4)];

    /// <summary>The keys by their sharps (above 0) or flats (below 0), with the major and minor key of each.</summary>
    public static readonly (string Name, int Sharps)[] Keys =
    [
        ("C major / A minor", 0), ("G major / E minor (1♯)", 1), ("D major / B minor (2♯)", 2), ("A major / F♯ minor (3♯)", 3),
        ("E major / C♯ minor (4♯)", 4), ("B major / G♯ minor (5♯)", 5), ("F♯ major / D♯ minor (6♯)", 6), ("C♯ major / A♯ minor (7♯)", 7),
        ("F major / D minor (1♭)", -1), ("B♭ major / G minor (2♭)", -2), ("E♭ major / C minor (3♭)", -3), ("A♭ major / F minor (4♭)", -4),
        ("D♭ major / B♭ minor (5♭)", -5), ("G♭ major / E♭ minor (6♭)", -6), ("C♭ major / A♭ minor (7♭)", -7),
    ];

    public const double DefaultTempo = 100;
    public const int DefaultBars = 32;
}
