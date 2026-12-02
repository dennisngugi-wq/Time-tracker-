using Microsoft.EntityFrameworkCore;
using Prs.Api.Services;
using Prs.Contracts;

namespace Prs.Api.Data;

public static class Seeder
{
    /// <summary>Creates the first admin from config when the database has no employees.</summary>
    public static async Task BootstrapAdminAsync(PrsDbContext db, IConfiguration cfg, ILogger log)
    {
        if (await db.Employees.AnyAsync()) return;
        var code = cfg["Auth:BootstrapAdminCode"];
        var pw = cfg["Auth:BootstrapAdminPassword"];
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(pw))
        {
            log.LogWarning("No employees and no Auth:BootstrapAdminCode/Password set - nobody can sign in yet.");
            return;
        }
        db.Employees.Add(new Employee
        {
            Code = code.Trim().ToUpperInvariant(), FullName = "System Administrator", Role = Role.Admin,
            PasswordHash = Passwords.Hash(pw), MustChangePassword = true, Department = "IT",
        });
        await db.SaveChangesAsync();
        log.LogInformation("Bootstrap admin {Code} created. Change the password at first sign-in.", code);
    }

    /// <summary>Fake demo data (fictional people) so the dashboard can be evaluated. Never enable in production.</summary>
    public static async Task DemoAsync(PrsDbContext db, Clock clock, ILogger log)
    {
        if (await db.Projects.AnyAsync()) return;
        const string demoPw = "Demo@2026";
        var hash = Passwords.Hash(demoPw);
        var rnd = new Random(42);

        var downtime = new Project { Name = "Company Downtime - NBO", IsInternal = true, Description = "Breaks, meetings, training and other non-production time." };
        foreach (var n in new[] { "Break Time", "Idle Time", "Lateness", "Meeting", "Typing Practice", "Project Downtime", "Training", "Technical Downtime" })
            downtime.Tasks.Add(new TaskItem { Name = n, UnitType = UnitType.Hour, Subtasks = [new Subtask { Name = n }] });

        var projects = new List<(Project P, string Dept)>
        {
            (new Project { Code = "103869", Name = "103869 Source Coverage Expansion, Phase 1: GCC and US", Client = "Northwind Research",
                Tasks = [Task("Source Validation", UnitType.Record, 42, "First Pass", "QA"), Task("Metadata Capture", UnitType.Record, 30, "Capture", "Review")] }, "Data Services"),
            (new Project { Code = "104210", Name = "104210 Retail Catalog Tagging", Client = "Contoso Retail",
                Tasks = [Task("Image Tagging", UnitType.Image, 120, "Tagging", "QA"), Task("Attribute Entry", UnitType.Record, 55, "Entry")] }, "Content"),
            (new Project { Code = "104377", Name = "104377 Legal Document Digitisation", Client = "Fabrikam Legal",
                Tasks = [Task("Page Keying", UnitType.Page, 18, "Double Key", "Compare"), Task("Indexing", UnitType.Record, 60, "Indexing")] }, "Digitisation"),
            (new Project { Code = "104402", Name = "104402 AI Training Data Annotation", Client = "Adatum AI",
                Tasks = [Task("MSL Workflow", UnitType.Record, 25, "First Pass", "Second Pass"), Task("FTE", UnitType.FTE, null, "FTE")] }, "AI Services"),
            (new Project { Code = "104455", Name = "104455 Health Records Abstraction", Client = "Litware Health",
                Tasks = [Task("Abstraction", UnitType.Record, 12, "Abstraction", "Audit")] }, "Data Services"),
        };
        db.Projects.Add(downtime);
        db.Projects.AddRange(projects.Select(p => p.P));

        var admin = await db.Employees.FirstAsync(e => e.Role == Role.Admin);
        string[] first = ["Amani", "Baraka", "Chebet", "Dalia", "Eli", "Faith", "Gitau", "Halima", "Imani", "Jabari", "Kamau", "Lulu", "Makena", "Njeri", "Otieno", "Pendo", "Rehema", "Sefu", "Tumaini", "Wanjiru", "Zawadi", "Akinyi", "Kip", "Nia"];
        string[] last = ["Demo", "Sample", "Tester", "Example", "Trial", "Placeholder"];
        var sups = new List<Employee>();
        for (var i = 0; i < projects.Count; i++)
            sups.Add(new Employee { Code = $"SUP{i + 1:000}", FullName = $"{first[i * 3 % first.Length]} Supervisor{i + 1}", Role = Role.Supervisor,
                Department = projects[i].Dept, Position = "Team Lead", PasswordHash = hash, MustChangePassword = false, SupervisorId = admin.Id });
        db.Employees.AddRange(sups);
        await db.SaveChangesAsync();

        var staff = new List<(Employee E, int ProjectIdx)>();
        var n0 = 9000;
        for (var i = 0; i < 48; i++)
        {
            var pi = i % projects.Count;
            var e = new Employee
            {
                Code = $"NBO{n0 + i}", FullName = $"{first[(i * 7) % first.Length]} {last[i % last.Length]}{i + 1}",
                Role = Role.Employee, Department = projects[pi].Dept, Position = "Data Associate",
                PasswordHash = hash, MustChangePassword = false, SupervisorId = sups[pi].Id,
                IsActive = i != 47,
            };
            staff.Add((e, pi));
        }
        db.Employees.AddRange(staff.Select(s => s.E));
        await db.SaveChangesAsync();

        var today = clock.Today;
        foreach (var (e, pi) in staff)
            db.Assignments.Add(new Assignment { EmployeeId = e.Id, ProjectId = projects[pi].P.Id, StartDate = today.AddDays(-120), AssignedById = sups[pi].Id });
        await db.SaveChangesAsync();

        // ~45 working days of entries
        var skill = staff.ToDictionary(s => s.E.Id, _ => 0.7 + rnd.NextDouble() * 0.5);
        var breakTask = downtime.Tasks.First(t => t.Name == "Break Time");
        var entries = new List<ProductivityEntry>();
        for (var d = today.AddDays(-45); d <= today.AddDays(-1); d = d.AddDays(1))
        {
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            foreach (var (e, pi) in staff.Where(s => s.E.IsActive))
            {
                if (rnd.NextDouble() < 0.05) continue; // absent
                var proj = projects[pi].P;
                var task = proj.Tasks[rnd.Next(proj.Tasks.Count)];
                var sub = task.Subtasks[rnd.Next(task.Subtasks.Count)];
                var start = new TimeOnly(8, rnd.Next(0, 4) * 5);
                var end = new TimeOnly(12, 30);
                Add(entries, e, proj, task, sub, d, start, end, rnd, skill[e.Id], sups[pi].Id, 15);
                entries.Add(Make(e, downtime, breakTask, breakTask.Subtasks[0], d, new TimeOnly(12, 30), new TimeOnly(13, 30), 0, sups[pi].Id));
                var task2 = proj.Tasks[rnd.Next(proj.Tasks.Count)];
                Add(entries, e, proj, task2, task2.Subtasks[0], d, new TimeOnly(13, 30), new TimeOnly(17, rnd.Next(0, 6) * 5), rnd, skill[e.Id], sups[pi].Id, 10);
            }
        }
        // A few pending self-entries for the approval queue
        foreach (var x in entries.Where(x => x.WorkDate >= today.AddDays(-2)).Take(12)) { x.Status = EntryStatus.Pending; x.CreatedById = x.EmployeeId; }
        db.Entries.AddRange(entries);
        await db.SaveChangesAsync();
        log.LogWarning("DEMO DATA loaded: {Count} entries. Demo sign-ins SUP001..SUP005 and NBO9000..NBO9046, password {Pw}", entries.Count, demoPw);
    }

    private static TaskItem Task(string name, UnitType ut, double? target, params string[] subs) =>
        new() { Name = name, UnitType = ut, TargetPerHour = target, Subtasks = subs.Select(s => new Subtask { Name = s }).ToList() };

    private static void Add(List<ProductivityEntry> list, Employee e, Project p, TaskItem t, Subtask s, DateOnly d,
        TimeOnly start, TimeOnly end, Random rnd, double skill, int supId, int brk)
    {
        var dur = ProductivityMath.DurationMinutes(start, end);
        var work = dur - brk;
        double units;
        if (t.UnitType == UnitType.FTE) units = Math.Round(work / 480.0, 2);
        else if (t.TargetPerHour is { } tgt) units = Math.Round(tgt * work / 60.0 * skill * (0.85 + rnd.NextDouble() * 0.3));
        else units = Math.Round(work / 60.0, 2);
        var entry = Make(e, p, t, s, d, start, end, units, supId, brk);
        var pct = ProductivityMath.PercentOfTarget(units, t.TargetPerHour, work);
        if (pct < 90) entry.LowReason = new[] { "Complex batch", "System slowness", "New guidelines", "Tool outage for 30 min" }[rnd.Next(4)];
        list.Add(entry);
    }

    private static ProductivityEntry Make(Employee e, Project p, TaskItem t, Subtask s, DateOnly d, TimeOnly start, TimeOnly end,
        double units, int createdBy, int brk = 0)
    {
        var dur = ProductivityMath.DurationMinutes(start, end);
        return new ProductivityEntry
        {
            EmployeeId = e.Id, Project = p, Task = t, Subtask = s, WorkDate = d, StartTime = start, EndTime = end,
            BreakMinutes = brk, DurationMinutes = dur, WorkMinutes = dur - brk, UnitType = t.UnitType,
            TargetPerHour = t.TargetPerHour, UnitsCompleted = t.UnitType == UnitType.Hour ? Math.Round((dur - brk) / 60.0, 2) : units,
            Status = EntryStatus.Approved, CreatedById = createdBy, CreatedAt = d.ToDateTime(end).ToUniversalTime(),
        };
    }
}
