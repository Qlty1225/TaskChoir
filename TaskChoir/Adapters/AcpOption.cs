using System.Text.Json;

namespace TaskChoir;

// Shared by catalog reads and actual dispatch. Use protocol values, not
// display labels. Each group in a select contains a flat list of options.
internal sealed record AcpOption(string Id, string Current, (string Value, string Name)[] Values)
{
    internal static AcpOption? Read(JsonElement options, string category)
    {
        if (options.ValueKind != JsonValueKind.Array) return null;
        AcpOption? found = null;
        foreach (var item in options.EnumerateArray())
        {
            string id = item.Text("id");
            string key = category == "thought_level" ? "reasoning_effort" : category;
            if (item.Text("category") != category && !(item.Text("category") == "" && id == key)) continue;
            if (found != null || item.Text("type") != "select" || string.IsNullOrWhiteSpace(id) || id.Length > 256) return null;
            List<(string, string)> result = [];
            void Add(JsonElement entry)
            {
                if (entry.Text("value") is { Length: > 0 and <= 160 } value && result.Count < 2048)
                    result.Add((value, entry.Text("name")));
            }
            if (item.TryGetProperty("options", out var values) && values.ValueKind == JsonValueKind.Array)
                foreach (var value in values.EnumerateArray())
                    if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("options", out var group) &&
                        group.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var entry in group.EnumerateArray()) Add(entry);
                    }
                    else Add(value);
            found = new(id, item.Text("currentValue"), result.ToArray());
        }
        return found;
    }

    internal static (string Id, string Current) Model(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return ("", "");
        if (value.TryGetProperty("configOptions", out var options) && Read(options, "model") is { } model)
            return (model.Id, model.Current);
        return ("", value.TryGetProperty("models", out var legacy) ? legacy.Text("currentModelId") : "");
    }
}
