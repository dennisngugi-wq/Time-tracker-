using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Prs.Api.Data;

namespace Prs.Api.Auth;

/// <summary>
/// Lets the desktop app READ the same pages as the website (My Productivity, Reports, Attendance...), signed in as the
/// person on that computer with exactly their website rights - so the app can never show different numbers.
/// Only GET requests: every change still goes through the app's own checked routes (/api/agent/...).
/// The laptop's sign-in (Authorization: Bearer ...) is the one it got when the person signed in on it; a revoked
/// computer or a locked account gets nothing.
/// </summary>
public sealed class DeviceTokenHandler(IOptionsMonitor<AuthenticationSchemeOptions> o, ILoggerFactory l, UrlEncoder e, PrsDbContext db)
    : AuthenticationHandler<AuthenticationSchemeOptions>(o, l, e)
{
    public const string Scheme = "device";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var h = Request.Headers.Authorization.ToString();
        if (!h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();
        // The app's own routes (/api/agent/...) check the laptop themselves; and only reading is allowed here.
        // NoResult (not Fail): a change through a website route is simply not signed in (401), with no log noise.
        if (Request.Path.StartsWithSegments("/api/agent") || !HttpMethods.IsGet(Request.Method)) return AuthenticateResult.NoResult();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(h[7..].Trim())));
        var device = await db.Devices.AsNoTracking().Include(d => d.Employee).FirstOrDefaultAsync(d => d.TokenHash == hash);
        if (device is null || device.Status == "revoked" || !device.Employee.IsActive) return AuthenticateResult.Fail("Not signed in.");
        // Same claims as the website session (rights, role, time zone), marked as the desktop app.
        var web = AuthSetup.BuildPrincipal(device.Employee);
        var claims = web.Claims.Where(c => c.Type != Policies.PwdClaim).Append(new Claim(Policies.PwdClaim, "ok"));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Endpoints.AgentEndpoints.AgentAuth));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme));
    }
}
