using System.Collections.Concurrent;
using ReportStudio.Storage;

namespace ReportStudio.Agent;

/// <summary>
/// A workspace-configured AI skill: business terminology and domain guidance that is injected
/// into the assistant's system prompt so it understands the organization's vocabulary
/// (project names, metric definitions, metric aliases, calculation conventions) without the
/// user repeating them in every question.
/// </summary>
public sealed class AgentSkill
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Empty / null means the skill applies to every project.</summary>
    public string Project { get; set; } = "";

    /// <summary>Markdown or plain text describing terminology, definitions and conventions.</summary>
    public string Content { get; set; } = "";

    public bool Enabled { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

/// <summary>Persistence for workspace AI skills (JSON file by default, PostgreSQL hosted).</summary>
public interface IAgentSkillStore
{
    IReadOnlyList<AgentSkill> List();

    AgentSkill? Get(string id);

    AgentSkill Save(AgentSkill skill);

    bool Delete(string id);
}

/// <summary>Selection / formatting rules shared by the prompt builder and tests.</summary>
public static class AgentSkills
{
    public const int MaxSkills = 30;
    public const int MaxPromptCharsPerSkill = 4000;
    public const int MaxPromptCharsTotal = 12000;

    /// <summary>
    /// Enabled skills that apply to the current project: global skills and skills scoped to the
    /// exact project. When no project is selected (all-projects view), every enabled skill applies.
    /// </summary>
    public static List<AgentSkill> Applicable(IEnumerable<AgentSkill>? skills, string? project)
    {
        var current = (project ?? "").Trim();
        return (skills ?? Enumerable.Empty<AgentSkill>())
            .Where(skill => skill is not null &&
                            skill.Enabled &&
                            !string.IsNullOrWhiteSpace(skill.Name) &&
                            !string.IsNullOrWhiteSpace(skill.Content))
            .Where(skill =>
            {
                var scope = (skill.Project ?? "").Trim();
                if (scope.Length == 0 || current.Length == 0) return true;
                return string.Equals(scope, current, StringComparison.OrdinalIgnoreCase);
            })
            .OrderByDescending(skill => current.Length > 0 &&
                string.Equals((skill.Project ?? "").Trim(), current, StringComparison.OrdinalIgnoreCase))
            .ThenBy(skill => skill.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(MaxSkills)
            .ToList();
    }
}

/// <summary>
/// JSON-file skills under the tenant data directory: <c>agent/skills.json</c>.
/// </summary>
public sealed class JsonAgentSkillStore : IAgentSkillStore
{
    private static readonly ConcurrentDictionary<string, object> Locks = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _directory;
    private readonly string _path;
    private readonly object _gate;

    public JsonAgentSkillStore(string directory)
    {
        _directory = Path.GetFullPath(directory);
        _path = Path.Combine(_directory, "skills.json");
        _gate = Locks.GetOrAdd(_path, _ => new object());
    }

    public IReadOnlyList<AgentSkill> List()
    {
        lock (_gate)
        {
            var items = Json.Read<List<AgentSkill>>(_path);
            return items ?? new List<AgentSkill>();
        }
    }

    public AgentSkill? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return List().FirstOrDefault(skill => string.Equals(skill.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public AgentSkill Save(AgentSkill skill)
    {
        if (skill is null) throw new ArgumentNullException(nameof(skill));
        if (string.IsNullOrWhiteSpace(skill.Id)) throw new ArgumentException("技能 ID 不能为空", nameof(skill));

        lock (_gate)
        {
            var items = Json.Read<List<AgentSkill>>(_path) ?? new List<AgentSkill>();
            var existing = items.FindIndex(item => string.Equals(item.Id, skill.Id, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0) items[existing] = skill;
            else items.Add(skill);
            Directory.CreateDirectory(_directory);
            Json.Write(_path, items);
        }
        return skill;
    }

    public bool Delete(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        lock (_gate)
        {
            var items = Json.Read<List<AgentSkill>>(_path);
            if (items is null) return false;
            var removed = items.RemoveAll(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) Json.Write(_path, items);
            return removed;
        }
    }
}
