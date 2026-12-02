using Microsoft.EntityFrameworkCore;
using Prs.Api.Auth;
using Prs.Api.Data;
using Prs.Api.Services;
using Prs.Contracts;

namespace Prs.Api.Endpoints;

/// <summary>Admins: see "forgot password" requests and answer each with a new password.</summary>
public static class PasswordRequestEndpoints
{
    public static void MapPasswordRequests(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/password-requests").WithTags("Password requests").RequireAuthorization(Policies.Admin);

        g.MapGet("/", async (PrsDbContext db, string? status) =>
        {
            var q = db.PasswordRequests.AsNoTracking().AsQueryable();
            if (status is "open" or "done") q = q.Where(r => r.Status == status);
            var rows = await q.OrderBy(r => r.Status == "open" ? 0 : 1).ThenByDescending(r => r.CreatedUtc).Take(200)
                .Select(r => new { r, r.Employee.Code, r.Employee.FullName, r.Employee.Email }).ToListAsync();
            var handlerIds = rows.Where(x => x.r.HandledById != null).Select(x => x.r.HandledById!.Value).Distinct().ToList();
            var names = await db.Employees.Where(e => handlerIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName);
            return rows.Select(x => new PasswordRequestDto(x.r.Id, x.r.EmployeeId, x.Code, x.FullName, x.Email, x.r.Message, x.r.CreatedUtc, x.r.Status,
                x.r.HandledById is { } h && names.TryGetValue(h, out var n) ? n : null, x.r.HandledUtc)).ToList();
        });

        g.MapGet("/count", async (PrsDbContext db) => new { open = await db.PasswordRequests.CountAsync(r => r.Status == "open") });

        // Set the new password and close the request. The person must change it at their next sign-in.
        g.MapPost("/{id:int}/reset", async (int id, SetPasswordRequest req, PrsDbContext db, CurrentUser me, Audit audit) =>
        {
            var r = await db.PasswordRequests.Include(x => x.Employee).FirstOrDefaultAsync(x => x.Id == id);
            if (r is null) return Results.NotFound();
            if (Passwords.Weakness(req.NewPassword ?? "") is { } weak) return Results.Problem(weak, statusCode: 400);
            r.Employee.PasswordHash = Passwords.Hash(req.NewPassword!);
            r.Employee.MustChangePassword = true;
            r.Status = "done"; r.HandledById = me.Id; r.HandledUtc = DateTime.UtcNow;
            audit.Log("set_password", "employee", r.EmployeeId, new { via = "reset request" });
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // Close without changing anything (e.g. they remembered it).
        g.MapPost("/{id:int}/dismiss", async (int id, PrsDbContext db, CurrentUser me) =>
        {
            var r = await db.PasswordRequests.FirstOrDefaultAsync(x => x.Id == id);
            if (r is null) return Results.NotFound();
            r.Status = "done"; r.HandledById = me.Id; r.HandledUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });
    }
}
