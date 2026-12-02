using Microsoft.EntityFrameworkCore;
using Prs.Api.Auth;
using Prs.Api.Data;
using Prs.Api.Services;
using Prs.Contracts;

namespace Prs.Api.Endpoints;

public static class EmployeeEndpoints
{
    public static void MapEmployees(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/employees").WithTags("Employees")
            .RequireAuthorization(Policies.Any(Permission.ManageEmployees, Permission.AssignProjects, Permission.ManageRights, Permission.CreateForOthers));

        g.MapGet("/", async (PrsDbContext db, CurrentUser me, string? q, Role? role, string? department,
            bool? active, int? supervisorId, string? employmentType, int page = 1, int pageSize = 25, string? format = null, string? sort = null) =>
        {
            var query = (await me.ScopeEmployees(db.Employees)).Include(e => e.Supervisor).AsQueryable();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var s = q.Trim().ToLower(); // case-insensitive on every database ("mary" finds "Mary")
                query = query.Where(e => e.Code.ToLower().Contains(s) || e.FullName.ToLower().Contains(s) || (e.Email != null && e.Email.ToLower().Contains(s)));
            }
            if (role is not null) query = query.Where(e => e.Role == role);
            if (!string.IsNullOrWhiteSpace(department)) query = query.Where(e => e.Department == department);
            if (active is not null) query = query.Where(e => e.IsActive == active);
            if (supervisorId is not null) query = query.Where(e => e.SupervisorId == supervisorId);
            if (employmentType == "none") query = query.Where(e => e.EmploymentType == null);
            else if (Enum.TryParse<EmploymentType>(employmentType, true, out var et)) query = query.Where(e => e.EmploymentType == et);
            query = sort switch
            {
                "code" => query.OrderBy(e => e.Code), "-code" => query.OrderByDescending(e => e.Code),
                "email" => query.OrderBy(e => e.Email), "-email" => query.OrderByDescending(e => e.Email),
                "role" => query.OrderByDescending(e => e.Role).ThenBy(e => e.FullName), "-role" => query.OrderBy(e => e.Role).ThenBy(e => e.FullName),
                "-name" => query.OrderByDescending(e => e.FullName),
                _ => query.OrderBy(e => e.FullName),
            };

            if (Export.IsExport(format))
            {
                var all = await query.ToListAsync();
                return Export.File("employees",
                    ["Employee ID", "Full name", "Email", "Department", "Position", "Role", "Type", "Supervisor", "Status"],
                    all.Select(e => new object?[] { e.Code, e.FullName, e.Email, e.Department, e.Position,
                        e.Role.ToString(), e.EmploymentType?.ToString() ?? "", e.Supervisor?.FullName, e.IsActive ? "Active" : "Locked" }), format!);
            }
            pageSize = Math.Clamp(pageSize, 1, 200);
            var total = await query.CountAsync();
            var items = await query.Skip((Math.Max(page, 1) - 1) * pageSize).Take(pageSize).ToListAsync();
            return Results.Ok(new PagedResult<EmployeeDto>(items.Select(e => e.ToDto()).ToList(), total, page, pageSize));
        });

        g.MapGet("/{id:int}", async (int id, PrsDbContext db, CurrentUser me) =>
        {
            if (!await me.CanSeeAsync(id)) return Results.NotFound();
            var e = await db.Employees.Include(x => x.Supervisor).FirstOrDefaultAsync(x => x.Id == id);
            return e is null ? Results.NotFound() : Results.Ok(e.ToDto());
        });

        g.MapPost("/", async (EmployeeUpsert req, PrsDbContext db, Audit audit, CurrentUser me) =>
        {
            if (req.Role != Role.Employee && !await me.HasAsync(Permission.ManageRights))
                return Results.Problem("Only people with the 'Manage rights' right can create supervisors or admins.", statusCode: 403);
            if (req.Role == Role.Admin && !await me.IsAdminAsync())
                return Results.Problem("Only admins can register admins.", statusCode: 403);
            if (await Validate(req, db, null) is { } problem) return problem;
            var temp = Passwords.IdDigits(req.Code.Trim().ToUpperInvariant());
            var e = new Employee
            {
                Code = req.Code.Trim().ToUpperInvariant(), FullName = Clean(req.FullName)!, Email = Clean(req.Email),
                Department = Clean(req.Department), Position = Clean(req.Position), Role = req.Role,
                SupervisorId = req.SupervisorId, PasswordHash = null, MustChangePassword = false,
                TimeZone = Clock.Find(req.TimeZone) is null ? null : req.TimeZone!.Trim(),
                NightShift = req.NightShift ?? false,
                EmploymentType = req.EmploymentType,
            };
            db.Employees.Add(e);
            await db.SaveChangesAsync();
            audit.Log("create", "employee", e.Id, new { e.Code, e.FullName, Role = e.Role.ToString() });
            await db.SaveChangesAsync();
            await db.Entry(e).Reference(x => x.Supervisor).LoadAsync();
            return Results.Ok(new CreatedEmployeeDto(e.ToDto(), temp));
        }).RequireAuthorization(Policies.Any(Permission.ManageEmployees));

        g.MapPut("/{id:int}", async (int id, EmployeeUpsert req, PrsDbContext db, Audit audit, CurrentUser me) =>
        {
            var e = await db.Employees.FirstOrDefaultAsync(x => x.Id == id);
            if (e is null) return Results.NotFound();
            if (await Validate(req, db, id) is { } problem) return problem;
            if (req.Role != e.Role && !await me.HasAsync(Permission.ManageRights))
                return Results.Problem("Only people with the 'Manage rights' right can change a role.", statusCode: 403);
            if (req.Role != e.Role && await AdminChangeProblem(db, me, e, req.Role) is { } adminProblem) return adminProblem;
            var before = new { e.Code, e.FullName, Role = e.Role.ToString(), e.SupervisorId, e.Department };
            e.Code = req.Code.Trim().ToUpperInvariant(); e.FullName = Clean(req.FullName)!; e.Email = Clean(req.Email);
            e.Department = Clean(req.Department); e.Position = Clean(req.Position); e.Role = req.Role;
            e.SupervisorId = req.SupervisorId;
            if (req.TimeZone is not null) e.TimeZone = Clock.Find(req.TimeZone) is null ? null : req.TimeZone.Trim();
            if (req.NightShift is not null) e.NightShift = req.NightShift.Value;
            if (req.EmploymentType is not null) e.EmploymentType = req.EmploymentType;
            audit.Log("update", "employee", id, new { before, after = new { e.Code, e.FullName, Role = e.Role.ToString(), e.SupervisorId, e.Department } });
            await db.SaveChangesAsync();
            await db.Entry(e).Reference(x => x.Supervisor).LoadAsync();
            return Results.Ok(e.ToDto());
        }).RequireAuthorization(Policies.Any(Permission.ManageEmployees));

        g.MapPost("/{id:int}/lock", async (int id, LockRequest req, PrsDbContext db, CurrentUser me, Audit audit) =>
        {
            if (!await me.CanManageAsync(id)) return Results.Forbid();
            var e = await db.Employees.FirstOrDefaultAsync(x => x.Id == id);
            if (e is null) return Results.NotFound();
            if (req.Locked && id == me.Id) return Results.Problem("You cannot lock your own account.", statusCode: 400);
            if (e.Role == Role.Admin && !await me.IsAdminAsync()) return Results.Problem("Only admins can lock or unlock admins.", statusCode: 403);
            if (req.Locked && e.Role == Role.Admin && e.IsActive && await db.Employees.CountAsync(x => x.Role == Role.Admin && x.IsActive) <= 1)
                return Results.Problem("This is the last admin. Make someone else an admin first.", statusCode: 400);
            e.IsActive = !req.Locked;
            audit.Log(req.Locked ? "lock" : "unlock", "employee", id);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // "Change password | Name" (PMP employee/change): the supervisor/admin enters the new password twice.
        g.MapPost("/{id:int}/password", async (int id, SetPasswordRequest req, PrsDbContext db, CurrentUser me, Audit audit) =>
        {
            if (!await me.CanManageAsync(id)) return Results.Forbid();
            var e = await db.Employees.FirstOrDefaultAsync(x => x.Id == id);
            if (e is null) return Results.NotFound();
            if (Passwords.Weakness(req.NewPassword ?? "") is { } weak) return Results.Problem(weak, statusCode: 400);
            e.PasswordHash = Passwords.Hash(req.NewPassword!);
            e.MustChangePassword = false;
            audit.Log("set_password", "employee", id);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // ---------- Admin panel: who has which role ----------
        g.MapGet("/role-counts", async (PrsDbContext db) =>
        {
            var by = await db.Employees.Where(e => e.IsActive).GroupBy(e => e.Role).Select(x => new { x.Key, N = x.Count() }).ToListAsync();
            int N(Role r) => by.FirstOrDefault(x => x.Key == r)?.N ?? 0;
            return Results.Ok(new RoleCounts(N(Role.Admin), N(Role.Supervisor), N(Role.Employee), await db.Employees.CountAsync(e => !e.IsActive)));
        }).RequireAuthorization(Policies.Admin);

        g.MapPut("/{id:int}/role", async (int id, RoleChange req, PrsDbContext db, CurrentUser me, Audit audit) =>
        {
            var e = await db.Employees.FirstOrDefaultAsync(x => x.Id == id);
            if (e is null) return Results.NotFound();
            if (e.Role == req.Role) return Results.Ok(e.ToDto());
            if (await AdminChangeProblem(db, me, e, req.Role) is { } problem) return problem;
            var before = e.Role.ToString();
            e.Role = req.Role;
            e.Permissions = null; // the new role's default rights; fine-tune on the Rights page
            if (req.Role == Role.Admin) db.ProjectAccess.RemoveRange(db.ProjectAccess.Where(a => a.EmployeeId == id)); // admins see every project
            audit.Log("set_role", "employee", id, new { before, after = req.Role.ToString() });
            await db.SaveChangesAsync();
            await db.Entry(e).Reference(x => x.Supervisor).LoadAsync();
            return Results.Ok(e.ToDto());
        }).RequireAuthorization(Policies.Admin);

        g.MapPost("/roles", async (BulkRoleChange req, PrsDbContext db, CurrentUser me, Audit audit) =>
        {
            var ids = req.EmployeeIds.Distinct().Take(500).ToList();
            var people = await db.Employees.Where(e => ids.Contains(e.Id)).OrderBy(e => e.FullName).ToListAsync();
            var skipped = new List<SkippedPerson>();
            var updated = 0;
            foreach (var e in people)
            {
                if (e.Role == req.Role) continue;
                if (await AdminChangeProblem(db, me, e, req.Role) is not null)
                {
                    skipped.Add(new SkippedPerson(e.Id, e.FullName, e.Id == me.Id ? "You cannot change your own role." : "They are the last admin."));
                    continue;
                }
                var before = e.Role.ToString();
                e.Role = req.Role; e.Permissions = null;
                if (req.Role == Role.Admin) db.ProjectAccess.RemoveRange(db.ProjectAccess.Where(a => a.EmployeeId == e.Id));
                audit.Log("set_role", "employee", e.Id, new { before, after = req.Role.ToString(), bulk = true });
                await db.SaveChangesAsync(); // one at a time, so the "last admin" rule sees each change
                updated++;
            }
            return Results.Ok(new BulkRoleResult(updated, skipped));
        }).RequireAuthorization(Policies.Admin);

        g.MapGet("/last-seen", async (string ids, PrsDbContext db) =>
        {
            var list = ids.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => int.TryParse(x, out var i) ? i : 0).Where(i => i > 0).Distinct().Take(200).ToList();
            var web = await db.AuditLogs.Where(a => a.Action == "login" && a.EntityId != null && list.Contains(a.EntityId.Value))
                .GroupBy(a => a.EntityId!.Value).Select(g => new { Id = g.Key, At = g.Max(a => a.At) }).ToListAsync();
            var desk = await db.Devices.Where(d => list.Contains(d.EmployeeId) && d.LastSeenAt != null)
                .GroupBy(d => d.EmployeeId).Select(g => new { Id = g.Key, At = g.Max(d => d.LastSeenAt) }).ToListAsync();
            return Results.Ok(list.Select(id => new LastSeen(id, web.FirstOrDefault(w => w.Id == id)?.At, desk.FirstOrDefault(d => d.Id == id)?.At)));
        }).RequireAuthorization(Policies.Admin);

        // ---------- Rights: role + individual rights + project limit ----------
        g.MapGet("/{id:int}/rights", async (int id, PrsDbContext db) =>
        {
            var e = await db.Employees.FirstOrDefaultAsync(x => x.Id == id);
            if (e is null) return Results.NotFound();
            var projects = await db.ProjectAccess.Where(a => a.EmployeeId == id).Select(a => a.ProjectId).ToListAsync();
            return Results.Ok(new RightsDto(e.Id, e.Code, e.FullName, e.Role, e.Permissions is null, Rights.Effective(e.Role, e.Permissions), projects));
        }).RequireAuthorization(Policies.Any(Permission.ManageRights));

        g.MapPut("/{id:int}/rights", async (int id, RightsUpdate req, PrsDbContext db, CurrentUser me, Audit audit) =>
        {
            if (id == me.Id) return Results.Problem("You cannot change your own rights. Ask another administrator.", statusCode: 400);
            var e = await db.Employees.FirstOrDefaultAsync(x => x.Id == id);
            if (e is null) return Results.NotFound();
            if (req.Role != e.Role && await AdminChangeProblem(db, me, e, req.Role) is { } adminProblem) return adminProblem;
            var before = new { Role = e.Role.ToString(), Perms = Rights.Effective(e.Role, e.Permissions).Select(p => p.ToString()) };
            e.Role = req.Role;
            e.Permissions = req.UseRoleDefaults || req.Role == Role.Admin ? null : Rights.Serialize(req.Permissions);
            var validProjects = await db.Projects.Where(p => req.ProjectIds.Contains(p.Id)).Select(p => p.Id).ToListAsync();
            db.ProjectAccess.RemoveRange(db.ProjectAccess.Where(a => a.EmployeeId == id));
            if (req.Role != Role.Admin) db.ProjectAccess.AddRange(validProjects.Distinct().Select(p => new ProjectAccess { EmployeeId = id, ProjectId = p }));
            audit.Log("set_rights", "employee", id, new { before, after = new { Role = e.Role.ToString(), Perms = Rights.Effective(e.Role, e.Permissions).Select(p => p.ToString()), projects = validProjects } });
            await db.SaveChangesAsync();
            return Results.Ok(new RightsDto(e.Id, e.Code, e.FullName, e.Role, e.Permissions is null, Rights.Effective(e.Role, e.Permissions), validProjects));
        }).RequireAuthorization(Policies.Any(Permission.ManageRights));

        // HRIS export import: columns code, full_name, email, department, position, role, supervisor_code
        g.MapPost("/import", async (IFormFile file, PrsDbContext db, Audit audit, bool dryRun = true) =>
        {
            List<Dictionary<string, string>> rows;
            try { rows = await SheetReader.ReadAsync(file); }
            catch (Exception ex) { return Results.Problem(ex.Message, statusCode: 400); }

            var existing = await db.Employees.ToListAsync();
            var byCode = existing.ToDictionary(e => e.Code, StringComparer.OrdinalIgnoreCase);
            var byName = existing.GroupBy(e => e.FullName.Trim().ToLowerInvariant()).ToDictionary(g => g.Key, g => g.ToList());
            var seenCodes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var results = new List<RowResult>();
            var toAdd = new List<(Employee Emp, string? SupCode)>();

            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; var rowNo = i + 2; var warnings = new List<string>();
                var code = Get(r, "code", "employee_id", "employee_code").ToUpperInvariant();
                var name = Get(r, "full_name", "name", "employee_name");
                if (code.Length == 0 || name.Length == 0) { results.Add(new(rowNo, false, "Code and full name are required.", [])); continue; }
                if (seenCodes.TryGetValue(code, out var firstRow))
                { results.Add(new(rowNo, false, $"Duplicate code {code} in this file (also on row {firstRow}).", [])); continue; }
                seenCodes[code] = rowNo;
                if (byCode.TryGetValue(code, out var ex))
                {
                    var msg = ex.FullName.Equals(name, StringComparison.OrdinalIgnoreCase)
                        ? $"{code} already exists." : $"{code} already belongs to {ex.FullName}, not {name}.";
                    results.Add(new(rowNo, false, msg, [])); continue;
                }
                if (byName.TryGetValue(name.ToLowerInvariant(), out var same))
                    warnings.Add($"Same name already exists under {string.Join(", ", same.Select(s => s.Code))}. Possible duplicate person.");
                var roleText = Get(r, "role");
                var role = Enum.TryParse<Role>(roleText, true, out var parsed) ? parsed : Role.Employee;
                if (roleText.Length > 0 && !Enum.TryParse<Role>(roleText, true, out _)) warnings.Add($"Unknown role '{roleText}', using Employee.");
                var sup = Get(r, "supervisor_code", "supervisor");
                if (sup.Length > 0 && !byCode.ContainsKey(sup) && !seenCodes.ContainsKey(sup))
                    warnings.Add($"Supervisor {sup} not found; left empty.");
                toAdd.Add((new Employee
                {
                    Code = code, FullName = name, Email = Clean(Get(r, "email")), Department = Clean(Get(r, "department")),
                    Position = Clean(Get(r, "position")), Role = role, MustChangePassword = false,
                    EmploymentType = TypeOf(Get(r, "employment_type", "type"), warnings),
                }, sup.Length > 0 ? sup : null));
                results.Add(new(rowNo, true, null, warnings));
            }

            if (!dryRun && toAdd.Count > 0)
            {
                foreach (var (emp, _) in toAdd) { emp.PasswordHash = null; db.Employees.Add(emp); }
                await db.SaveChangesAsync();
                var all = await db.Employees.ToDictionaryAsync(e => e.Code, StringComparer.OrdinalIgnoreCase);
                foreach (var (emp, sup) in toAdd)
                    if (sup is not null && all.TryGetValue(sup, out var s)) emp.SupervisorId = s.Id;
                audit.Log("import", "employee", null, new { count = toAdd.Count, file = file.FileName });
                await db.SaveChangesAsync();
            }
            return Results.Ok(new ImportResult(dryRun, dryRun ? 0 : toAdd.Count, results.Count(r => !r.Ok), results));
        }).RequireAuthorization(Policies.Any(Permission.ManageEmployees)).DisableAntiforgery();

        // "These people are FTE, everyone else is a consultant" (or just set the listed people).
        g.MapPost("/employment-type", async (EmploymentTypeBulk req, PrsDbContext db, Audit audit) =>
        {
            var codes = req.Codes.Select(c => c.Trim().ToUpperInvariant()).Where(c => c.Length > 0).ToHashSet();
            if (codes.Count == 0) return Results.Problem("Give at least one employee ID.", statusCode: 400);
            var emps = await db.Employees.Where(x => x.Role != Role.Admin).ToListAsync();
            int updated = 0, others = 0;
            foreach (var emp in emps)
            {
                if (codes.Contains(emp.Code)) { if (emp.EmploymentType != req.Type) { emp.EmploymentType = req.Type; updated++; } }
                else if (req.OthersType is { } other && emp.EmploymentType != other) { emp.EmploymentType = other; others++; }
            }
            var known = (await db.Employees.Select(x => x.Code).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unknown = codes.Where(c => !known.Contains(c)).OrderBy(c => c).ToList();
            audit.Log("employment_type", "employee", null, new { type = req.Type.ToString(), listed = codes.Count, updated, othersUpdated = others, othersType = req.OthersType?.ToString() });
            await db.SaveChangesAsync();
            return Results.Ok(new EmploymentTypeBulkResult(updated, others, unknown));
        }).RequireAuthorization(Policies.Any(Permission.ManageEmployees));

        g.MapGet("/departments", async (PrsDbContext db) =>
            await db.Employees.Where(e => e.Department != null).Select(e => e.Department!).Distinct().OrderBy(d => d).ToListAsync());
    }

    private static async Task<IResult?> Validate(EmployeeUpsert req, PrsDbContext db, int? id)
    {
        var code = (req.Code ?? "").Trim().ToUpperInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(code, "^[A-Z0-9-]{3,20}$"))
            return Results.Problem("Employee ID must be 3-20 letters/numbers (e.g. NBO2041).", statusCode: 400);
        if (string.IsNullOrWhiteSpace(req.FullName)) return Results.Problem("Full name is required.", statusCode: 400);
        var clash = await db.Employees.FirstOrDefaultAsync(e => e.Code == code && e.Id != id);
        if (clash is not null)
            return Results.Problem($"Employee ID {code} is already used by {clash.FullName}.", statusCode: 409);
        if (req.SupervisorId is not null)
        {
            if (req.SupervisorId == id) return Results.Problem("An employee cannot supervise themselves.", statusCode: 400);
            var sup = await db.Employees.FirstOrDefaultAsync(e => e.Id == req.SupervisorId);
            if (sup is null || sup.Role == Role.Employee)
                return Results.Problem("The supervisor must have the Supervisor or Admin role.", statusCode: 400);
            // prevent cycles: walk up from the proposed supervisor
            var cur = sup; var guard = 0;
            while (cur?.SupervisorId is not null && guard++ < 50)
            {
                if (cur.SupervisorId == id) return Results.Problem("That would create a reporting loop.", statusCode: 400);
                cur = await db.Employees.FirstOrDefaultAsync(e => e.Id == cur.SupervisorId);
            }
        }
        return null;
    }

    internal static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    internal static string Get(Dictionary<string, string> r, params string[] keys)
    {
        foreach (var k in keys) if (r.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v)) return v.Trim();
        return "";
    }

    /// <summary>
    /// Rules for making or removing admins: only admins can do it, nobody changes their own role
    /// (so an admin cannot lock themselves out), and the last active admin always stays.
    /// </summary>
    private static async Task<IResult?> AdminChangeProblem(PrsDbContext db, CurrentUser me, Employee target, Role newRole)
    {
        var involvesAdmin = newRole == Role.Admin || target.Role == Role.Admin;
        if (involvesAdmin && !await me.IsAdminAsync()) return Results.Problem("Only admins can make or remove admins.", statusCode: 403);
        if (target.Id == me.Id) return Results.Problem("You cannot change your own role. Ask another admin.", statusCode: 400);
        if (target.Role == Role.Admin && newRole != Role.Admin && target.IsActive
            && await db.Employees.CountAsync(x => x.Role == Role.Admin && x.IsActive) <= 1)
            return Results.Problem("This is the last admin. Make someone else an admin first.", statusCode: 400);
        return null;
    }

    private static EmploymentType? TypeOf(string text, List<string> warnings)
    {
        var t = text.Trim().ToLowerInvariant();
        if (t is "fte" or "staff" or "full time" or "full-time" or "permanent") return EmploymentType.FTE;
        if (t.StartsWith("consult")) return EmploymentType.Consultant;
        if (t.StartsWith("contract")) return EmploymentType.Contractor;
        if (t.Length > 0) warnings.Add($"Unknown employment type '{text}', left empty.");
        return null;
    }
}
