using Corfedo.Client.Serialization;

namespace Corfedo.Client.Models;

/// <summary>
/// A response enum value. Responses are open sets: a later platform version can send a label this version does not know. <see cref="Known"/>
/// is the enum member, or null for such a label; <see cref="Label"/> is the label as received and is written back unchanged.
/// </summary>
public readonly struct Open<T> : IEquatable<Open<T>> where T : struct, Enum
{
    private readonly string? label;

    public Open(T value)
    {
        label = EnumLabels<T>.Label(value);
        Known = value;
    }

    /// <summary>A value from its wire label, known or not.</summary>
    public Open(string label)
    {
        ArgumentException.ThrowIfNullOrEmpty(label);
        this.label = label;
        Known = EnumLabels<T>.Value(label);
    }

    /// <summary>The enum member, or null when this version does not know the label.</summary>
    public T? Known { get; }

    /// <summary>The wire label, such as <c>partial</c>.</summary>
    public string Label => label ?? "";

    public static implicit operator Open<T>(T value) => new(value);
    public bool Equals(Open<T> other) => string.Equals(Label, other.Label, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is Open<T> other && Equals(other);
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Label);
    public static bool operator ==(Open<T> left, Open<T> right) => left.Equals(right);
    public static bool operator !=(Open<T> left, Open<T> right) => !left.Equals(right);
    public override string ToString() => Label;
}
