using System.Globalization;

namespace SpaceWeather.Domain.ValueObjects;

public readonly record struct KpIndex : IComparable<KpIndex>
{
    public KpIndex(double value)
    {
        if (double.IsNaN(value) || value < 0 || value > 9)
            throw new ArgumentOutOfRangeException(nameof(value), value, "Kp must be between 0 and 9.");
        Value = Math.Round(value, 2);
    }

    public double Value { get; }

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

    public static KpIndex Max(KpIndex left, KpIndex right) => left.Value >= right.Value ? left : right;

    public override string ToString() => Value.ToString("0.##", CultureInfo.InvariantCulture);
}
