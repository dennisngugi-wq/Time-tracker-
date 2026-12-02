using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Prs.Api.Auth;
using Prs.Api.Data;
using Prs.Api.Services;
using Prs.Contracts;

namespace Prs.Api.Endpoints;

/// <summary>
/// One-off migration: loads employees, projects, tasks and subtasks exported from the old PMP.
/// Re-running is safe (matches on PMP ids / codes). PMP's data-quality problems are reported, not copied.
/// </summary>
public static class PmpImportEndpoints
{
    public record PmpImportSummary(int EmployeesAdded, int EmployeesUpdated, int ProjectsAdded, int TasksAdded, int SubtasksAdded,
        int TargetsFound, IReadOnlyList<string> DuplicateCodes, IReadOnlyList<string> SameNameDifferentCodes, IReadOnlyList<string> Notes);

    public static void MapPmpImport(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/admin/import/pmp", async (IFormFile file, PrsDbContext db, Audit audit) =>
        {
            using var doc = await JsonDocument.ParseAsync(file.OpenReadStream());
            var root = doc.RootElement;
            var notes = new List<string>();

            // ---------- Employees ----------
            var rawEmps = new List<(int? PmpId, string Code, string Name, bool Locked)>();
            if (root.TryGetProperty("employees", out var emps))
                foreach (var e in emps.EnumerateArray())
                {
                    var code = Str(e, "code").Trim().ToUpperInvariant();
                    var name = Regex.Replace(Str(e, "name").Replace(" - ", " "), @"\s+", " ").Trim();
                    if (code.Length == 0 && e.TryGetProperty("text", out var t)) // "NBO2103 - David Nyaga" dropdown format
                    {
                        var parts = t.GetString()!.Split(" - ", 2);
                        code = parts[0].Trim().ToUpperInvariant(); name = parts.Length > 1 ? parts[1].Trim() : "";
                    }
                    int? pmpId = e.TryGetProperty("pmpId", out var pid) && pid.ValueKind == JsonValueKind.Number ? pid.GetInt32()
                               : e.TryGetProperty("id", out var id2) && id2.ValueKind == JsonValueKind.Number ? id2.GetInt32() : null;
                    var locked = e.TryGetProperty("locked", out var l) && l.ValueKind == JsonValueKind.True;
                    if (code.Length > 0 && name.Length > 0) rawEmps.Add((pmpId, code, name, locked));
                }
            var dupCodes = rawEmps.GroupBy(x => x.Code).Where(g => g.Select(x => x.Name.ToLowerInvariant()).Distinct().Count() > 1)
                .Select(g => $"{g.Key}: {string.Join(" / ", g.Select(x => x.Name).Distinct())}").ToList();
            var sameName = rawEmps.GroupBy(x => x.Name.ToLowerInvariant()).Where(g => g.Select(x => x.Code).Distinct().Count() > 1)
                .Select(g => $"{g.First().Name}: {string.Join(", ", g.Select(x => x.Code).Distinct())}").ToList();

            var existing = await db.Employees.ToListAsync();
            var byCode = existing.ToDictionary(e => e.Code, StringComparer.OrdinalIgnoreCase);
            int eAdded = 0, eUpdated = 0;
            foreach (var g in rawEmps.GroupBy(x => x.Code))
            {
                var first = g.First(); // duplicate codes: keep the first, the rest are reported for HR to fix
                if (byCode.TryGetValue(first.Code, out var cur))
                {
                    cur.PmpId ??= first.PmpId;
                    if (cur.PasswordHash is null) cur.FullName = first.Name;
                    eUpdated++;
                    continue;
                }
                var emp = new Employee { Code = first.Code, FullName = first.Name, PmpId = first.PmpId, Role = Role.Employee,
                    IsActive = !first.Locked, MustChangePassword = false, PasswordHash = null };
                db.Employees.Add(emp); byCode[emp.Code] = emp; eAdded++;
            }
            await db.SaveChangesAsync();

            // ---------- Projects / tasks / subtasks ----------
            int pAdded = 0, tAdded = 0, sAdded = 0, targets = 0;
            if (root.TryGetProperty("projects", out var projs))
                foreach (var p in projs.EnumerateArray())
                {
                    var pmpId = p.GetProperty("id").GetInt32();
                    var name = Str(p, "name").Trim();
                    var codeMatch = Regex.Match(name, @"^(\d{6})\b");
                    var proj = await db.Projects.Include(x => x.Tasks).ThenInclude(t => t.Subtasks)
                        .FirstOrDefaultAsync(x => x.PmpId == pmpId || x.Name == name);
                    if (proj is null)
                    {
                        proj = new Project
                        {
                            PmpId = pmpId, Name = name, Code = codeMatch.Success ? codeMatch.Groups[1].Value : null,
                            Client = ClientOf(name), IsInternal = name.StartsWith("Company Downtime", StringComparison.OrdinalIgnoreCase),
                        };
                        if (proj.Code is not null && await db.Projects.AnyAsync(x => x.Code == proj.Code)) proj.Code = null;
                        db.Projects.Add(proj); pAdded++;
                    }
                    if (!p.TryGetProperty("tasks", out var tasks)) continue;
                    foreach (var t in tasks.EnumerateArray())
                    {
                        var tname = Str(t, "name").Trim();
                        if (tname.Length == 0) continue;
                        var task = proj.Tasks.FirstOrDefault(x => x.Name.Equals(tname, StringComparison.OrdinalIgnoreCase));
                        var unit = t.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.Object ? Str(d, "name") : "";
                        // PMP sets targets per subtask only. Never copy one subtask's target onto the whole task,
                        // or every subtask without a target would show someone else's.
                        var targetCount = 0;
                        if (t.TryGetProperty("subtasks", out var subsEl))
                            foreach (var s in subsEl.EnumerateArray())
                                if (TargetOf(s) is not null) targetCount++;
                        if (task is null)
                        {
                            task = new TaskItem { Name = tname, PmpId = t.GetProperty("taskId").GetInt32(), UnitType = UnitOf(unit),
                                IsActive = !t.TryGetProperty("isActive", out var ia) || ia.ValueKind != JsonValueKind.False };
                            proj.Tasks.Add(task); tAdded++;
                        }
                        targets += targetCount;
                        if (!t.TryGetProperty("subtasks", out var subs)) continue;
                        foreach (var s in subs.EnumerateArray())
                        {
                            var sname = Str(s, "name").Trim();
                            if (sname.Length == 0 || task.Subtasks.Any(x => x.Name.Equals(sname, StringComparison.OrdinalIgnoreCase))) continue;
                            task.Subtasks.Add(new Subtask { Name = sname, PmpId = s.TryGetProperty("id", out var sid) ? sid.GetInt32() : null,
                                TargetPerHour = TargetOf(s),
                                StartDate = DateOf(s, "startDate"), EndDate = DateOf(s, "endDate") });
                            sAdded++;
                        }
                        if (task.Subtasks.Count == 0) { task.Subtasks.Add(new Subtask { Name = task.Name }); sAdded++; notes.Add($"{proj.Name} / {tname}: no subtasks in PMP, added a default one."); }
                    }
                }
            await db.SaveChangesAsync();
            var summary = new PmpImportSummary(eAdded, eUpdated, pAdded, tAdded, sAdded, targets, dupCodes, sameName, notes);
            audit.Log("import_pmp", "system", null, new { eAdded, pAdded, tAdded, sAdded, duplicates = dupCodes.Count, sameName = sameName.Count });
            await db.SaveChangesAsync();
            return Results.Ok(summary);
        }).WithTags("Admin").RequireAuthorization(Policies.Admin).DisableAntiforgery();
    }

    private static string Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static DateOnly? DateOf(JsonElement e, string prop) =>
        DateOnly.TryParse(Str(e, prop), CultureInfo.InvariantCulture, out var d) ? d : null;

    private static double? TargetOf(JsonElement s)
    {
        if (!s.TryGetProperty("target", out var t)) return null;
        if (t.ValueKind == JsonValueKind.Number) return t.GetDouble() > 0 ? t.GetDouble() : null;
        if (t.ValueKind == JsonValueKind.String && double.TryParse(t.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return v > 0 ? v : null;
        if (t.ValueKind == JsonValueKind.Object)
            foreach (var p in t.EnumerateObject())
                if (p.Name.Contains("target", StringComparison.OrdinalIgnoreCase))
                {
                    if (p.Value.ValueKind == JsonValueKind.Number && p.Value.GetDouble() > 0) return p.Value.GetDouble();
                    if (p.Value.ValueKind == JsonValueKind.String && double.TryParse(p.Value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && x > 0) return x;
                }
        if (t.ValueKind == JsonValueKind.Array) foreach (var item in t.EnumerateArray()) { var w = JsonDocument.Parse($"{{\"target\":{item.GetRawText()}}}").RootElement; if (TargetOf(w) is { } r) return r; }
        return null;
    }

    private static UnitType UnitOf(string s) => s.Trim().ToLowerInvariant() switch
    {
        // PMP leaves the unit blank on company time (Break Time, Idle Time, Meeting...): that time is counted in hours.
        "" or "hour" or "hours" or "hr" => UnitType.Hour,
        "fte" => UnitType.FTE,
        "record" or "records" => UnitType.Record,
        "image" or "images" => UnitType.Image,
        "page" or "pages" => UnitType.Page,
        "kchar" => UnitType.Kchar,
        "book" or "books" => UnitType.Book,
        "frame" or "frames" => UnitType.Frame,
        "link" or "links" => UnitType.Link,
        _ => UnitType.From(s), // a unit PMP has that we don't know yet: keep its name

    };

    private static string? ClientOf(string name)
    {
        var m = Regex.Match(name, @"^\d{6}\s+(.+?)(\s+-\s+|$)");
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }
}
