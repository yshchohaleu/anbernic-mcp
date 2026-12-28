using System.Text.Json;
using System.Text.Json.Serialization;

namespace AnbernicMcp.Dashboard;

public sealed record AuthState(bool Required, bool ReadOnly, bool Unlocked);

public sealed record StorageRoot(string Id, string Label, bool Protected);

internal sealed record RootsReply(IReadOnlyList<StorageRoot> Roots);

internal sealed record SessionReply(string Token, int Idle);

/// <summary>The dashboard writes yes/no values as 1 and 0.</summary>
internal sealed class NumberBooleanConverter : JsonConverter<bool>
{
    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.Number ? reader.GetInt64() != 0 : reader.GetBoolean();

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) =>
        writer.WriteBooleanValue(value);
}
