using Microsoft.EntityFrameworkCore;
using Prs.Api.Auth;
using Prs.Api.Data;
using Prs.Api.Services;
using Prs.Contracts;

namespace Prs.Api.Endpoints;

/// <summary>Pause / Resume and "were you on a break?" answers. The desktop app calls the same functions (see AgentEndpoints).</summary>
public static class BreakEndpoints
{
    public static void MapBreaks(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/breaks").WithTags("Breaks");
        g.MapGet("/me", (PrsDbContext db, CurrentUser me, Clock clock) => MeAsync(db, me.Id, clock));
        g.MapPost("/pause", (PauseRequest? req, PrsDbContext db, CurrentUser me, Clock clock, Audit audit) => PauseAsync(db, me.Id, clock, audit, "website", req?.Reason));
        g.MapPost("/resume", (PrsDbContext db, CurrentUser me, Clock clock, Audit audit) => ResumeAsync(db, me.Id, clock, audit));
        g.MapPost("/{id:int}/decide", (int id, BreakDecision req, PrsDbContext db, CurrentUser me, Clock clock, Audit audit) => DecideAsync(db, me.Id, id, req, clock, audit, "website"));
    }

    public static async Task<IResult> MeAsync(PrsDbContext db, int empId, Clock clock)
    {
        var today = clock.Today; var now = clock.UtcNow;
        await Breaks.RefreshAsync(db, empId, today, clock.Tz, now);
        var list = await db.Breaks.AsNoTracking().Where(b => b.EmployeeId == empId && b.LocalDate >= today.AddDays(-1))
            .OrderBy(b => b.StartUtc).ToListAsync();
        var open = list.FirstOrDefault(b => b.Status == "open");
        var todays = list.Where(b => b.LocalDate == today).ToList();
        return Results.Ok(new BreaksMeDto(
            open is null ? null : Breaks.ToDto(open, now),
            list.Where(b => b.Status == "pending").Select(b => Breaks.ToDto(b, now)).ToList(),
            todays.Select(b => Breaks.ToDto(b, now)).ToList(),
            DayClock.UnionSeconds(Breaks.Spans(todays, now).Off),
            Breaks.Reasons));
    }

    public static async Task<IResult> PauseAsync(PrsDbContext db, int empId, Clock clock, Audit audit, string via, string? reason)
    {
        if (await db.Employees.Where(e => e.Id == empId).Select(e => e.Role).FirstAsync() == Role.Admin)
            return Results.Problem("Admins are not tracked.", statusCode: 409);
        await Breaks.RefreshAsync(db, empId, clock.Today, clock.Tz, clock.UtcNow);
        if (!await db.Breaks.AnyAsync(b => b.EmployeeId == empId && b.Status == "open"))
        {
            var b = new WorkBreak
            {
                EmployeeId = empId, LocalDate = clock.Today, StartUtc = clock.UtcNow, Source = via, Status = "open",
                Reason = Clean(reason), CreatedUtc = clock.UtcNow,
            };
            db.Breaks.Add(b);
            await db.SaveChangesAsync();
            audit.Log("break_start", "break", b.Id, new { via });
            await db.SaveChangesAsync();
        }
        return await MeAsync(db, empId, clock);
    }

    public static async Task<IResult> ResumeAsync(PrsDbContext db, int empId, Clock clock, Audit audit)
    {
        var open = await db.Breaks.Where(b => b.EmployeeId == empId && b.Status == "open").ToListAsync();
        foreach (var b in open)
        {
            b.EndUtc = clock.UtcNow;
            if (b.EndUtc - b.StartUtc < TimeSpan.FromMinutes(1)) { db.Breaks.Remove(b); continue; } // pressed by mistake
            b.Status = "pending"; b.AskedUtc = clock.UtcNow;
            audit.Log("break_end", "break", b.Id);
        }
        await db.SaveChangesAsync();
        return await MeAsync(db, empId, clock);
    }

    public static async Task<IResult> DecideAsync(PrsDbContext db, int empId, int id, BreakDecision req, Clock clock, Audit audit, string via)
    {
        var b = await db.Breaks.FirstOrDefaultAsync(x => x.Id == id && x.EmployeeId == empId);
        if (b is null) return Results.NotFound();
        if (b.Status == "open") return Results.Problem("Resume first.", statusCode: 409);
        if (b.LocalDate < clock.Today.AddDays(-1)) return Results.Problem("This break can no longer be changed.", statusCode: 409);
        b.Status = req.IsBreak ? "break" : "worked";
        b.Reason = req.IsBreak ? Clean(req.Reason) ?? b.Reason ?? "Break" : "Working";
        b.DecidedUtc = clock.UtcNow; b.DecidedVia = via;
        audit.Log(req.IsBreak ? "break_record" : "break_worked", "break", b.Id,
            new { minutes = (int)((b.EndUtc ?? clock.UtcNow) - b.StartUtc).TotalMinutes, b.Reason, via });
        await db.SaveChangesAsync();
        return await MeAsync(db, empId, clock);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(40, s.Trim().Length)];
}
