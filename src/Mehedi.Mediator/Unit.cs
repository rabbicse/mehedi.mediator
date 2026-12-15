namespace Mehedi.Mediator;

/// <summary>The response of a request that has nothing to return, so void and typed requests share one generic pipeline.</summary>
public readonly struct Unit : IEquatable<Unit>, IComparable<Unit>
{
    /// <summary>The only value of <see cref="Unit"/>.</summary>
    public static readonly Unit Value;

    /// <summary>A completed task whose result is <see cref="Value"/>, cached to avoid allocations.</summary>
    public static Task<Unit> Task { get; } = System.Threading.Tasks.Task.FromResult(Value);

    /// <summary>Always <see langword="true"/>: all <see cref="Unit"/> values are equal.</summary>
    public bool Equals(Unit other) => true;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Unit;

    /// <summary>Always 0.</summary>
    public override int GetHashCode() => 0;

    /// <summary>Always 0: all <see cref="Unit"/> values are equal.</summary>
    public int CompareTo(Unit other) => 0;

    /// <summary>Returns <c>()</c>.</summary>
    public override string ToString() => "()";

    /// <summary>Always <see langword="true"/>.</summary>
    public static bool operator ==(Unit left, Unit right) => true;

    /// <summary>Always <see langword="false"/>.</summary>
    public static bool operator !=(Unit left, Unit right) => false;

    /// <summary>Always <see langword="false"/>.</summary>
    public static bool operator <(Unit left, Unit right) => false;

    /// <summary>Always <see langword="true"/>.</summary>
    public static bool operator <=(Unit left, Unit right) => true;

    /// <summary>Always <see langword="false"/>.</summary>
    public static bool operator >(Unit left, Unit right) => false;

    /// <summary>Always <see langword="true"/>.</summary>
    public static bool operator >=(Unit left, Unit right) => true;
}
