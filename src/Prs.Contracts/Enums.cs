using System.Text.Json.Serialization;

namespace Prs.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<Role>))]
public enum Role { Employee, Supervisor, Admin }

/// <summary>How the person is engaged: staff (FTE) or consultant. Not the same as the FTE unit type on tasks.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EmploymentType>))]
public enum EmploymentType { FTE, Consultant, Contractor }

/// <summary>
/// What a task's work is counted in. The built-in ones (Hour, FTE, Record...) behave as before; admins can add their
/// own (e.g. "Video", "Minute") on the Projects page. Stored and sent as plain text; matching ignores case.
/// </summary>
[JsonConverter(typeof(UnitTypeJsonConverter))]
public readonly struct UnitType : IEquatable<UnitType>
{
    public const int MaxLength = 20;
    private readonly string? _value;
    private UnitType(string value) => _value = value;
    public string Value => _value ?? "Other";

    public static readonly UnitType Hour = new("Hour"), FTE = new("FTE"), Record = new("Record"), Image = new("Image"),
        Page = new("Page"), Kchar = new("Kchar"), Book = new("Book"), Frame = new("Frame"), Link = new("Link"), Other = new("Other");
    public static IReadOnlyList<UnitType> BuiltIn { get; } = [Hour, FTE, Record, Image, Page, Kchar, Book, Frame, Link, Other];

    /// <summary>"hour" -> Hour (built-in spelling); anything else is kept as typed (trimmed, max 20 characters).</summary>
    public static UnitType From(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return Other;
        foreach (var b in BuiltIn) if (string.Equals(b.Value, t, StringComparison.OrdinalIgnoreCase)) return b;
        return new UnitType(t.Length > MaxLength ? t[..MaxLength] : t);
    }

    public bool Equals(UnitType other) => string.Equals(Value, other.Value, StringComparison.OrdinalIgnoreCase);
    public override bool Equals(object? obj) => obj is UnitType u && Equals(u);
    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Value);
    public static bool operator ==(UnitType a, UnitType b) => a.Equals(b);
    public static bool operator !=(UnitType a, UnitType b) => !a.Equals(b);
    public override string ToString() => Value;
}

public sealed class UnitTypeJsonConverter : JsonConverter<UnitType>
{
    public override UnitType Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
        => UnitType.From(reader.TokenType == System.Text.Json.JsonTokenType.String ? reader.GetString() : null);
    public override void Write(System.Text.Json.Utf8JsonWriter writer, UnitType value, System.Text.Json.JsonSerializerOptions options)
        => writer.WriteStringValue(value.Value);
}

[JsonConverter(typeof(JsonStringEnumConverter<EntryStatus>))]
/// <summary>InProgress is never stored: it is today's running task, shown in PRS lists until the day is ended.</summary>
public enum EntryStatus { Pending, Approved, Rejected, InProgress }

[JsonConverter(typeof(JsonStringEnumConverter<ReviewAction>))]
public enum ReviewAction { Approve, Reject }

[JsonConverter(typeof(JsonStringEnumConverter<ReportGroupBy>))]
public enum ReportGroupBy { Employee, Project, Task, Subtask, Date, Supervisor }
