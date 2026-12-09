namespace SpaceWeather.Domain.ValueObjects;

/// <summary>Ordered severity scale used by every assessment in the domain.</summary>
public readonly record struct RiskLevel : IComparable<RiskLevel>
{
    public static readonly RiskLevel Low = new(0, nameof(Low));
    public static readonly RiskLevel Moderate = new(1, nameof(Moderate));
    public static readonly RiskLevel High = new(2, nameof(High));
    public static readonly RiskLevel Critical = new(3, nameof(Critical));

    public static IReadOnlyList<RiskLevel> All { get; } = [Low, Moderate, High, Critical];

    private RiskLevel(int severity, string name)
    {
        Severity = severity;
        Name = name;
    }

    public int Severity { get; }
    public string Name { get; }

    public static RiskLevel FromSeverity(int severity) => severity switch
    {
        <= 0 => Low,
        1 => Moderate,
        2 => High,
        _ => Critical,
    };

    public static RiskLevel Parse(string value) =>
        TryParse(value, out var level) ? level : throw new ArgumentException($"Unknown risk level '{value}'.", nameof(value));

    public static bool TryParse(string? value, out RiskLevel level)
    {
        foreach (var candidate in All)
        {
            if (string.Equals(candidate.Name, value, StringComparison.OrdinalIgnoreCase))
            {
                level = candidate;
                return true;
            }
        }
        level = Low;
        return false;
    }

    public static RiskLevel Max(RiskLevel a, RiskLevel b) => a.Severity >= b.Severity ? a : b;

    public RiskLevel Escalate(int steps = 1) => FromSeverity(Severity + steps);

    public int CompareTo(RiskLevel other) => Severity.CompareTo(other.Severity);
    public static bool operator >(RiskLevel a, RiskLevel b) => a.Severity > b.Severity;
    public static bool operator <(RiskLevel a, RiskLevel b) => a.Severity < b.Severity;
    public static bool operator >=(RiskLevel a, RiskLevel b) => a.Severity >= b.Severity;
    public static bool operator <=(RiskLevel a, RiskLevel b) => a.Severity <= b.Severity;

    public override string ToString() => Name ?? nameof(Low);
}
