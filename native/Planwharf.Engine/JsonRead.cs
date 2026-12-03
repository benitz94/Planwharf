using System.Text.Json;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

// Lenient reads of JSON that other programs wrote (worker logs, AI tool output). JavaScript compares such fields as
// they come (`row.event === 'result'` is false for an object); GetValue<T>() throws when the field is an object or
// array, which stopped every C# snapshot on the owner's computer: a Claude stream line has "event": { ... }.
public static class JsonRead
{
    public static string? Str(this JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    public static bool? Bool(this JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? value.GetValue<bool>() : null;

    public static int? Int(this JsonNode? node)
    {
        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.Number) return null;
        if (value.TryGetValue<int>(out var whole)) return whole;
        return value.TryGetValue<double>(out var number) && number == Math.Floor(number) && number is >= int.MinValue and <= int.MaxValue ? (int)number : null;
    }
}
