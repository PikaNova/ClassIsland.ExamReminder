using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClassIsland.ExamReminder.Models;

namespace ClassIsland.ExamReminder.Services;

public static class ManagedSettingsSchema
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly Dictionary<string, JsonElement> Fields = Load();
    private static Dictionary<string, JsonElement> Load()
    {
        using var stream = typeof(ManagedSettingsSchema).Assembly.GetManifestResourceStream("PluginSettingsSchema.json")!;
        return JsonSerializer.Deserialize<List<JsonElement>>(stream)!.ToDictionary(f => f.GetProperty("id").GetString()!, StringComparer.Ordinal);
    }
    public static IEnumerable<string> Ids => Fields.Keys;
    public static PropertyInfo Property(string id)
    {
        if (!Fields.ContainsKey(id)) throw new ArgumentException($"不支持的学校设置：{id}");
        return typeof(PluginSettings).GetProperty(char.ToUpperInvariant(id[0]) + id[1..])!;
    }
    public static Dictionary<string, JsonElement> Snapshot(PluginSettings settings) => Fields.Keys.ToDictionary(id => id,
        id => JsonSerializer.SerializeToElement(Property(id).GetValue(settings), Property(id).PropertyType));
    public static void Set(PluginSettings settings, string id, JsonElement value) =>
        Property(id).SetValue(settings, JsonSerializer.Deserialize(value.GetRawText(), Property(id).PropertyType, JsonOptions));
    public static void Validate(IReadOnlyDictionary<string, JsonElement> values)
    {
        foreach (var (id, value) in values)
        {
            if (!Fields.TryGetValue(id, out var field)) throw new ArgumentException($"不支持的学校设置：{id}");
            var type = field.GetProperty("type").GetString();
            bool valid = type switch
            {
                "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "number" => value.TryGetInt32(out var number) && number >= field.GetProperty("min").GetInt32() && number <= field.GetProperty("max").GetInt32(),
                "string" => value.ValueKind == JsonValueKind.String && value.GetString()!.Length <= 2000,
                "integer-list" or "string-list" => value.ValueKind == JsonValueKind.Array && value.GetArrayLength() <= field.GetProperty("maxItems").GetInt32(),
                _ => false
            };
            if (valid && type is "integer-list" or "string-list")
            {
                var items = value.EnumerateArray().ToArray();
                valid = items.Select(x => x.GetRawText()).Distinct().Count() == items.Length && items.All(x => type == "integer-list"
                    ? x.TryGetInt32(out var n) && n >= field.GetProperty("min").GetInt32() && n <= field.GetProperty("max").GetInt32()
                    : x.ValueKind == JsonValueKind.String && Guid.TryParseExact(x.GetString(), "D", out _));
            }
            if (valid && field.TryGetProperty("format", out var format))
            {
                if (format.GetString() == "time") valid = Regex.IsMatch(value.GetString()!, @"^([01]\d|2[0-3]):[0-5]\d$");
                if (format.GetString() == "timezone") { try { TimeZoneInfo.FindSystemTimeZoneById(value.GetString()!); } catch { valid = false; } }
            }
            if (!valid) throw new ArgumentException($"学校设置 {id} 的值或范围无效");
        }
    }
}
