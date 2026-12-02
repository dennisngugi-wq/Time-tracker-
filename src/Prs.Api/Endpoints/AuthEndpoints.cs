using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Prs.Api.Auth;
using Prs.Api.Data;
using Prs.Api.Services;
using Prs.Contracts;

namespace Prs.Api.Endpoints;

public static class AuthEndpoints
{
    public static void MapAuth(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/auth").WithTags("Auth");

        g.MapPost("/login", async (LoginRequest req, PrsDbContext db, HttpContext http, Audit audit, IConfiguration cfg) =>
        {
            var emp = await EmployeeIds.FindForLoginAsync(db, req.Code);
            // Staff imported from PMP have no password yet. First sign-in uses the digits of their
            // Employee ID (NBO2041 -> 2041) and they must choose their own password immediately.
            var firstLogin = emp is not null && emp.PasswordHash is null && cfg.GetValue("Auth:FirstLoginWithIdDigits", true)
                             && (req.Password ?? "") == Passwords.IdDigits(emp.Code);
            if (emp is null || (!firstLogin && !Passwords.Verify(req.Password ?? "", emp.PasswordHash)))
                return Results.Problem("Wrong employee ID or password.", statusCode: 401);
            if (!emp.IsActive)
                return Results.Problem("This account is locked. Contact your supervisor.", statusCode: 403);
            // Remember where this person works from (their browser's time zone).
            var tzHeader = http.Request.Headers[Clock.Header].ToString();
            if (Clock.Find(tzHeader) is not null) emp.TimeZone = tzHeader.Trim();
            await http.SignInAsync(AuthSetup.BuildPrincipal(emp), req.Remember
                ? new Microsoft.AspNetCore.Authentication.AuthenticationProperties { IsPersistent = true, ExpiresUtc = DateTimeOffset.UtcNow.AddDays(30) }
                : new Microsoft.AspNetCore.Authentication.AuthenticationProperties());
            audit.Log("login", "employee", emp.Id);
            await db.SaveChangesAsync();
            return Results.Ok(await ToMe(emp, http));
        }).AllowAnonymous();

        g.MapPost("/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync();
            return Results.NoContent();
        }).AllowAnonymous();

        g.MapGet("/me", async (CurrentUser me, HttpContext http) => await ToMe(await me.GetAsync(), http))
            .RequireAuthorization(Policies.SignedIn);

        // Everyone can edit their own name and email. Position, role, employee type, department and rights are admin-only.
        g.MapPut("/me/profile", async (MyProfile req, CurrentUser me, PrsDbContext db, HttpContext http, Audit audit) =>
        {
            var name = (req.FullName ?? "").Trim();
            if (name.Length < 2) return Results.BadRequest(new { errors = new[] { "Name cannot be blank." } });
            if (name.Length > 120) return Results.BadRequest(new { errors = new[] { "Name is too long." } });
            var email = EmployeeEndpoints.Clean(req.Email);
            if (email is not null && !System.Text.RegularExpressions.Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
                return Results.BadRequest(new { errors = new[] { "Enter a valid email address." } });
            var emp = await me.GetAsync();
            var before = new { emp.FullName, emp.Email };
            emp.FullName = name; emp.Email = email;
            audit.Log("update_profile", "employee", emp.Id, new { before, after = new { emp.FullName, emp.Email } });
            await db.SaveChangesAsync();
            return Results.Ok(await ToMe(emp, http));
        }).RequireAuthorization(Policies.SignedIn);

        // Login page: "Forgot password". Needs no sign-in. The ID or email must match a real person; admins see the request.
        g.MapPost("/reset-request", async (PasswordResetAsk req, PrsDbContext db, Audit audit) =>
        {
            var who = (req.Identifier ?? "").Trim();
            var message = (req.Message ?? "").Trim();
            if (who.Length == 0) return Results.BadRequest(new { errors = new[] { "Enter your Employee ID or email." } });
            if (message.Length < 3) return Results.BadRequest(new { errors = new[] { "Write a short message for the admin." } });
            if (message.Length > 500) return Results.BadRequest(new { errors = new[] { "Message is too long (500 characters at most)." } });
            Employee? emp = who.Contains('@')
                ? await db.Employees.FirstOrDefaultAsync(e => e.Email != null && e.Email.ToLower() == who.ToLower())
                : await EmployeeIds.FindForLoginAsync(db, who);
            if (emp is null || !emp.IsActive)
                return Results.BadRequest(new { errors = new[] { "No active account matches that Employee ID or email." } });
            // One open request per person: asking again updates it.
            var open = await db.PasswordRequests.FirstOrDefaultAsync(r => r.EmployeeId == emp.Id && r.Status == "open");
            if (open is null) db.PasswordRequests.Add(new PasswordRequest { EmployeeId = emp.Id, Message = message, CreatedUtc = DateTime.UtcNow });
            else { open.Message = message; open.CreatedUtc = DateTime.UtcNow; }
            audit.Log("password_request", "employee", emp.Id);
            await db.SaveChangesAsync();
            return Results.Ok(new { ok = true });
        }).AllowAnonymous().DisableAntiforgery();

        g.MapPost("/change-password", async (ChangePasswordRequest req, CurrentUser me, PrsDbContext db,
            HttpContext http, Audit audit) =>
        {
            var emp = await me.GetAsync();
            var firstLogin = emp.PasswordHash is null && req.CurrentPassword == Passwords.IdDigits(emp.Code);
            if (!firstLogin && !Passwords.Verify(req.CurrentPassword, emp.PasswordHash))
                return Results.Problem("Current password is wrong.", statusCode: 400);
            if (Passwords.Weakness(req.NewPassword) is { } weak) return Results.Problem(weak, statusCode: 400);
            emp.PasswordHash = Passwords.Hash(req.NewPassword);
            emp.MustChangePassword = false;
            audit.Log("change_password", "employee", emp.Id);
            await db.SaveChangesAsync();
            await http.SignInAsync(AuthSetup.BuildPrincipal(emp));
            return Results.Ok(await ToMe(emp, http));
        }).RequireAuthorization(Policies.SignedIn);
    }

    private static async Task<MeDto> ToMe(Employee e, HttpContext http)
    {
        var db = http.RequestServices.GetRequiredService<PrsDbContext>();
        var projects = e.Role == Role.Admin ? [] : await db.ProjectAccess.Where(a => a.EmployeeId == e.Id).Select(a => a.ProjectId).ToListAsync();
        return new MeDto(e.Id, e.Code, e.FullName, e.Role, e.MustChangePassword,
            http.RequestServices.GetRequiredService<IOptions<PrsOptions>>().Value.AllowSelfEntry,
            Rights.Effective(e.Role, e.Permissions), projects, e.TimeZone,
            e.Role == Role.Employee ? e.EmploymentType : EmploymentType.FTE, e.Email, e.Position);
    }
}
