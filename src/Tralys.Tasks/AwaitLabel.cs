namespace Tralys.Tasks;

/// <summary>Names an await for a host's metrics and profiler. Every continuation shares one CLR type, so labelling by type would collapse all async work into one series.</summary>
public readonly struct AwaitLabel : IEquatable<AwaitLabel>
{
    private const string UnlabeledName = "Unlabeled";

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, AwaitLabel> Interned = [];

    private readonly string? _name;

    private AwaitLabel(string name, int index)
    {
        _name = name;
        Index = index;
    }

    /// <summary>How many names a process keeps. Past it every new name folds onto <see cref="Overflow"/>.</summary>
    public static int MaxLabels => 192;

    /// <summary>One past the highest <see cref="Index"/> a label can have.</summary>
    public static int IndexCount => MaxLabels + 2;

    /// <summary>The metric tag value, verbatim: "Login.Load". A label never assigned reads as <see cref="Unlabeled"/>.</summary>
    public string Name => _name ?? UnlabeledName;

    /// <summary>This label's place among every label, below <see cref="IndexCount"/>, so what a host keeps for each one is an array and not a lookup. A label never assigned reads as <see cref="Unlabeled"/>.</summary>
    public int Index { get; }

    /// <summary>False only for a <c>default</c> label, one that was never assigned.</summary>
    public bool IsValid => _name is not null;

    /// <summary>This label, or <see cref="Unlabeled"/> in place of one that was never assigned.</summary>
    public AwaitLabel OrUnlabeled => IsValid ? this : Unlabeled;

    /// <summary>The one label of <paramref name="name"/>, made on first use. Assign the result to a <c>static readonly</c> field: this locks, and a name built per call earns only <see cref="Overflow"/>.</summary>
    public static AwaitLabel Create(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name == Overflow.Name)
            return Overflow;
        if (name == Unlabeled.Name)
            return Unlabeled;

        lock (Gate)
        {
            if (Interned.TryGetValue(name, out var existing))
                return existing;

            if (Interned.Count >= MaxLabels)
                return Overflow;

            var label = new AwaitLabel(name, Interned.Count + 1);
            Interned[name] = label;
            return label;
        }
    }

    /// <summary>Distinct labels interned so far, excluding the two built-ins.</summary>
    public static int Count
    {
        get
        {
            lock (Gate)
                return Interned.Count;
        }
    }

    /// <summary>What every name past <see cref="MaxLabels"/> becomes.</summary>
    public static AwaitLabel Overflow { get; } = new("Overflow", MaxLabels + 1);

    /// <summary>What an await given no label counts under.</summary>
    public static AwaitLabel Unlabeled { get; } = new(UnlabeledName, 0);

    /// <summary>Whether both have the same <see cref="Name"/>.</summary>
    public bool Equals(AwaitLabel other) => Name == other.Name;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is AwaitLabel other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => Name.GetHashCode(StringComparison.Ordinal);

    /// <summary>The <see cref="Name"/>.</summary>
    public override string ToString() => Name;

    /// <inheritdoc cref="Equals(AwaitLabel)"/>
    public static bool operator ==(AwaitLabel left, AwaitLabel right) => left.Equals(right);

    /// <summary>Whether the two differ in <see cref="Name"/>.</summary>
    public static bool operator !=(AwaitLabel left, AwaitLabel right) => !left.Equals(right);
}
