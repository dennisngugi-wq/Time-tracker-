using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prs.Api.Data;
using Prs.Contracts;

namespace Prs.Api.Auth;

public static class Policies
{
    public const string SignedIn = "SignedIn";        // allowed even when a password change is pending
    public const string Supervisor = "Supervisor";
    public const string Admin = "Admin";
    public const string PwdClaim = "pwd";
    public const string PermClaim = "perm";

    /// <summary>Signed in, password OK, and holds at least one of these rights.</summary>
    public static AuthorizationPolicy Any(params Permission[] perms) => new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser().RequireClaim(PwdClaim, "ok")
        .RequireClaim(PermClaim, perms.Select(p => p.ToString())).Build();
}

public static class AuthSetup
{
    public static void AddPrsAuth(this IServiceCollection services, IConfiguration config)
    {
        var secure = config.GetValue("Auth:CookieSecure", true);
        var hours = config.GetValue("Auth:SessionHours", 10);
        // Website: the session cookie. Desktop app: its laptop sign-in (read-only, see DeviceTokenHandler).
        services.AddAuthentication("auto")
            .AddPolicyScheme("auto", "Cookie or desktop app", o => o.ForwardDefaultSelector = ctx =>
                ctx.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                    ? DeviceTokenHandler.Scheme : CookieAuthenticationDefaults.AuthenticationScheme)
            .AddScheme<AuthenticationSchemeOptions, DeviceTokenHandler>(DeviceTokenHandler.Scheme, null)
            .AddCookie(o =>
            {
                o.Cookie.Name = "prs_session";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.Cookie.SecurePolicy = secure ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
                o.ExpireTimeSpan = TimeSpan.FromHours(hours);
                o.SlidingExpiration = true;
                o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
                o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
                // Locking an account or changing a role takes effect on the next request.
                o.Events.OnValidatePrincipal = async ctx =>
                {
                    var db = ctx.HttpContext.RequestServices.GetRequiredService<PrsDbContext>();
                    var id = int.Parse(ctx.Principal!.FindFirstValue(ClaimTypes.NameIdentifier)!);
                    var emp = await db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id);
                    var pwd = ctx.Principal!.FindFirstValue(Policies.PwdClaim);
                    if (emp is null || !emp.IsActive)
                    {
                        ctx.RejectPrincipal();
                        await ctx.HttpContext.SignOutAsync();
                    }
                    else if (emp.Role.ToString() != ctx.Principal!.FindFirstValue(ClaimTypes.Role)
                             || (pwd == "ok") == emp.MustChangePassword
                             || ctx.Principal!.FindFirstValue("perms") != Rights.Serialize(Rights.Effective(emp.Role, emp.Permissions))
                             || (ctx.Principal!.FindFirstValue("tz") ?? "") != (emp.TimeZone ?? ""))
                    {
                        ctx.ReplacePrincipal(BuildPrincipal(emp));
                        ctx.ShouldRenew = true;
                    }
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.SignedIn, p => p.RequireAuthenticatedUser())
            .AddPolicy(Policies.Supervisor, p => p.RequireClaim(Policies.PwdClaim, "ok")
                .RequireRole(nameof(Role.Supervisor), nameof(Role.Admin)))
            .AddPolicy(Policies.Admin, p => p.RequireClaim(Policies.PwdClaim, "ok").RequireRole(nameof(Role.Admin)))
            // Everything else: signed in AND password already changed.
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser()
                .RequireClaim(Policies.PwdClaim, "ok").Build());
    }

    public static ClaimsPrincipal BuildPrincipal(Employee e)
    {
        var perms = Rights.Effective(e.Role, e.Permissions);
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, e.Id.ToString()),
            new(ClaimTypes.Name, e.Code),
            new(ClaimTypes.Role, e.Role.ToString()),
            new(Policies.PwdClaim, e.MustChangePassword ? "change" : "ok"),
            new("perms", Rights.Serialize(perms)), // used to notice rights changes on the next request
            new("tz", e.TimeZone ?? ""),
        };
        claims.AddRange(perms.Select(p => new Claim(Policies.PermClaim, p.ToString())));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    }
}
