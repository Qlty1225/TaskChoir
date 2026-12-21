using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using static TaskChoir.Words;

namespace TaskChoir;

// Portable templates contain work descriptions, never agent IDs, endpoints,
// executables, credentials, session text, working directories or automatic actions.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record TeamFile(int Version, string Name, string Workflow, string[] Roles, int Limit, int Synthesis = 0)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Coordinator { get; init; }

    public static TeamFile FromRecipe(Recipe recipe) => new(recipe.Managed ? 2 : 1, recipe.Name,
        recipe.Managed ? "Coordinator" : recipe.Flow.ToString(), recipe.Seats.Select(s => s.Instruction).ToArray(), recipe.Limit,
        recipe.Managed ? 0 : recipe.Seats.FindIndex(s => s.AgentId == recipe.Lead) + 1)
    {
        Coordinator = recipe.Managed ? recipe.Seats.FindIndex(s => s.AgentId == recipe.Controller) + 1 : 0
    };

    public string Encode() => JsonSerializer.Serialize(this, new JsonSerializerOptions(Store.Compact) { WriteIndented = true });
    public static TeamFile Parse(string text)
    {
        TeamFile? team;
        try { team = JsonSerializer.Deserialize<TeamFile>(text, Store.Compact); }
        catch (JsonException) { team = null; }
        if (team == null || team.Version is not (1 or 2) ||
            string.IsNullOrWhiteSpace(team.Name) || team.Name.Length > 64 || team.Name.Any(char.IsControl) ||
            team.Roles is not { Length: >= 1 and <= 6 } || team.Roles.Any(role => role == null || role.Length > 2000) ||
            team.Version == 1 && (team.Coordinator != 0 || team.Workflow is not ("Parallel" or "Review" or "Relay")) ||
            team.Version == 2 && (team.Workflow != "Coordinator" || team.Coordinator < 1 || team.Coordinator > team.Roles.Length || team.Synthesis != 0) ||
            team.Workflow != "Parallel" && team.Roles.Length == 1 || team.Limit is < 1 or > 6 ||
            team.Synthesis < 0 || team.Synthesis > team.Roles.Length)
            throw new InvalidDataException(T("无法识别此团队模板，请检查文件格式和字段。", "Unrecognized template. Check the format and allowed fields."));
        return team;
    }
    public Recipe Bind(IReadOnlyList<Agent> agents)
    {
        if (agents.Count != Roles.Length || agents.Select(x => x.Id).Distinct().Count() != Roles.Length || agents.Any(x => x.Local || !x.Ready))
            throw new ArgumentException(T("为每个角色选择不同的已配置成员。", "Choose a different configured agent for each role."));
        return new Recipe(Name, Coordinator > 0 ? Flow.Parallel : Enum.Parse<Flow>(Workflow),
            Roles.Select((r, i) => new Seat(agents[i].Id, r)).ToList(), Synthesis == 0 ? "" : agents[Synthesis - 1].Id, Limit)
        { Controller = Coordinator == 0 ? "" : agents[Coordinator - 1].Id };
    }
}
