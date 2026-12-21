using System.IO;
using static TaskChoir.Words;

namespace TaskChoir;

// Local team presets remember configuration only. Portable templates use separate,
// position-based data so they cannot grant execution or resolve a local connection.
internal static class TeamPreset
{
    internal static string[] Participants(this Recipe recipe) =>
        recipe.Seats.Select(s => s.AgentId).Append(recipe.Lead).Where(id => !string.IsNullOrEmpty(id)).Distinct().ToArray();

    internal static bool WellFormed(this Recipe recipe)
    {
        if (recipe == null || string.IsNullOrWhiteSpace(recipe.Name) || recipe.Name.Length > 64 ||
            !Enum.IsDefined(recipe.Flow) || recipe.Limit is < 1 or > 6 || recipe.Seats is not { Count: >= 1 and <= 6 } ||
            recipe.Seats.Any(s => s == null || string.IsNullOrWhiteSpace(s.AgentId) || s.Instruction is not { Length: <= 2000 }) ||
            recipe.Seats.Select(s => s.AgentId).Distinct().Count() != recipe.Seats.Count ||
            recipe.Lead == null || recipe.Controller == null ||
            recipe.Managed && (recipe.Lead != "" || recipe.Seats.Count < 2 || !recipe.Seats.Any(s => s.AgentId == recipe.Controller)) ||
            recipe.Flow != Flow.Parallel && recipe.Seats.Count < 2) return false;
        if (recipe.Models == null) return true;
        var expected = recipe.Participants().ToHashSet();
        return recipe.Models.Length is > 0 and <= 7 && recipe.Models.All(m =>
            m != null && expected.Remove(m.Id) && ModelOptions.Valid(m.Kind, m.Model, m.Effort));
    }

    internal static bool Available(this Recipe recipe, string id, IReadOnlyDictionary<string, Agent> current) =>
        current.TryGetValue(id, out var a) && !a.Local && a.Ready &&
        (recipe.Models?.FirstOrDefault(m => m.Id == id) is not { } m || m.Kind == a.Kind);

    internal static Recipe Reassign(this Recipe source, IReadOnlyDictionary<string, Agent> assigned)
    {
        if (!source.WellFormed()) throw new InvalidDataException(T("无法识别这个预设。", "Invalid team preset."));
        var ids = source.Participants();
        if (ids.Any(id => !assigned.TryGetValue(id, out var a) || a.Local || !a.Ready) ||
            ids.Select(id => assigned[id].Id).Distinct().Count() != ids.Length)
            throw new ArgumentException(T("请为每个位置选择不同的已配置成员。", "Choose a distinct configured agent for each position."));
        string Map(string id) => id.Length == 0 ? "" : assigned[id].Id;
        // Never transfer a model override to a replacement agent, even on the same protocol.
        var retained = source.Models?.Where(m => assigned[m.Id].Id == m.Id && assigned[m.Id].Kind == m.Kind).ToArray();
        return source with
        {
            Seats = source.Seats.Select(s => new Seat(Map(s.AgentId), s.Instruction)).ToList(),
            Controller = Map(source.Controller), Lead = Map(source.Lead),
            Models = retained is { Length: > 0 } ? retained : null
        };
    }
}
