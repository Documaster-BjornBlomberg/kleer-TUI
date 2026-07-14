namespace SystematiqTimeReporter.Core;

// ---------------------------------------------------------------------------
//  Lättviktiga DTO:er för Jira-metadata (skapa-/sök-dialogerna i TUI:t).
// ---------------------------------------------------------------------------

public class JiraProject
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public List<JiraIssueType> IssueTypes { get; set; } = new();

    public string Display => $"{Key,-9} {Name}";
}

public class JiraIssueType
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Subtask { get; set; }
    public int HierarchyLevel { get; set; }

    public string Display => Name;
}

public class JiraUser
{
    public string AccountId { get; set; } = "";
    public string DisplayName { get; set; } = "";

    public string Display => DisplayName;
}

public class JiraIssueRef
{
    public string Key { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Status { get; set; } = "";
    public string Assignee { get; set; } = "";

    public string Display
    {
        get
        {
            var s = Summary.Length > 48 ? Summary[..45] + "..." : Summary;
            var who = string.IsNullOrEmpty(Assignee) ? "" : $"  ({Assignee})";
            var st = string.IsNullOrEmpty(Status) ? "" : $"  [{Status}]";
            return $"{Key,-12} {s}{st}{who}";
        }
    }
}
