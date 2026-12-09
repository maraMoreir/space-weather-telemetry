using System.Globalization;

namespace SpaceWeather.Domain.ValueObjects;

/// <summary>GOES X-ray flare classification (A, B, C, M, X) with magnitude, e.g. "X8.7".</summary>
public readonly record struct FlareClass
{
    private const string Letters = "ABCMX";

    private FlareClass(char letter, double magnitude)
    {
        Letter = letter;
        Magnitude = magnitude;
    }

    public char Letter { get; }
    public double Magnitude { get; }

    /// <summary>Peak X-ray flux in W/m² (A = 1e-8 ... X = 1e-4).</summary>
    public double PeakFluxWm2 => Magnitude * Math.Pow(10, -8 + Letters.IndexOf(Letter));

    public bool IsX => Letter == 'X';
    public bool IsM => Letter == 'M';

    /// <summary>X-class or a strong M (≥ M5), i.e. R2+/R3 radio blackout territory.</summary>
    public bool IsStrong => IsX || (IsM && Magnitude >= 5.0);

    public static FlareClass Parse(string value) =>
        TryParse(value, out var fc) ? fc : throw new FormatException($"Invalid flare class '{value}'.");

    public static bool TryParse(string? value, out FlareClass flareClass)
    {
        flareClass = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var trimmed = value.Trim().ToUpperInvariant();
        var letter = trimmed[0];
        if (!Letters.Contains(letter)) return false;
        var magnitude = 1.0;
        if (trimmed.Length > 1 &&
            !double.TryParse(trimmed.AsSpan(1), NumberStyles.Float, CultureInfo.InvariantCulture, out magnitude))
            return false;
        if (magnitude <= 0) return false;
        flareClass = new FlareClass(letter, magnitude);
        return true;
    }

    public override string ToString() =>
        Letter == default ? string.Empty : $"{Letter}{Magnitude.ToString("0.0", CultureInfo.InvariantCulture)}";
}
