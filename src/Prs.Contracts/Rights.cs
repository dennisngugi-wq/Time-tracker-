using System.Text.Json.Serialization;

namespace Prs.Contracts;

/// <summary>What a person is allowed to do. The server enforces these; the website shows only what is allowed.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Permission>))]
public enum Permission
{
    CreateProductivity,   // log own productivity (goes to approval)
    CreateForOthers,      // create/edit productivity for other employees
    ApproveProductivity,  // approve / reject entries
    ViewTeamToday,        // live "Today" board for their people
    ManageEmployees,      // add/edit employees, lock/unlock, change passwords
    AssignProjects,       // assign employees to projects
    ManageProjects,       // projects, tasks, subtasks, targets
    ViewReports,          // dashboard + reports (own data, or their scope)
    ViewAuditLog,         // audit log
    ManageRights,         // change other people's rights
}

public static class Rights
{
    public static readonly Permission[] All = Enum.GetValues<Permission>();

    /// <summary>Starting rights for each role; an admin can then switch individual rights on or off.</summary>
    public static Permission[] Defaults(Role role) => role switch
    {
        Role.Admin => All,
        Role.Supervisor =>
        [
            Permission.CreateProductivity, Permission.CreateForOthers, Permission.ApproveProductivity,
            Permission.ViewTeamToday, Permission.ManageEmployees, Permission.AssignProjects, Permission.ViewReports,
        ],
        _ => [Permission.CreateProductivity, Permission.ViewReports],
    };

    /// <summary>Effective rights: admins always have everything; otherwise custom list or role defaults.</summary>
    public static Permission[] Effective(Role role, string? custom)
    {
        if (role == Role.Admin || custom is null) return Defaults(role);
        return custom.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => Enum.TryParse<Permission>(s, out var p) ? (Permission?)p : null)
            .Where(p => p is not null).Select(p => p!.Value).Distinct().OrderBy(p => p).ToArray();
    }

    public static string Serialize(IEnumerable<Permission> p) => string.Join(',', p.Distinct().OrderBy(x => x));
}
