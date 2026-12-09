namespace SpaceWeather.Domain.ValueObjects;

/// <summary>Planetary K-index (0–9). Kp ≥ 5 is a geomagnetic storm (NOAA G1..G5).</summary>
public readonly record struct KpIndex : IComparable<KpIndex>
{
    public KpIndex(double value)
    {
        if (double.IsNaN(value) || value < 0 || value > 9)
            throw new ArgumentOutOfRangeException(nameof(value), value, "Kp must be between 0 and 9.");
        Value = Math.Round(value, 2);
    }

    public double Value { get; }

    /// <summary>NOAA G-scale: 0 (none) .. 5 (extreme).</summary>
    public int GScale => Value switch
    {
        >= 9 => 5,
        >= 8 => 4,
        >= 7 => 3,
        >= 6 => 2,
        >= 5 => 1,
        _ => 0,
    };

    public bool IsStorm => GScale > 0;

    public int CompareTo(KpIndex other) => Value.CompareTo(other.Value);

    public static KpIndex Max(KpIndex a, KpIndex b) => a.Value >= b.Value ? a : b;

    public override string ToString() => Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
}
