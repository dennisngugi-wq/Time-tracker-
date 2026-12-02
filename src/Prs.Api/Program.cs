using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Prs.Api.Auth;
using Prs.Api.Data;
using Prs.Api.Endpoints;
using Prs.Api.Services;
using Prs.Contracts;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

// ---- Database: MySQL in production, PostgreSQL (e.g. Supabase) for hosted testing, SQLite for tests ----
var provider = cfg["Database:Provider"] ?? "mysql";
// PostgreSQL: store DateTime as plain "timestamp" like MySQL does (the code keeps every time in UTC itself).
if (provider == "postgres") AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
var conn = cfg.GetConnectionString("Prs")
           ?? throw new InvalidOperationException("ConnectionStrings:Prs is not set (env ConnectionStrings__Prs).");
// Supabase shows a URL (postgresql://user:password@host:5432/postgres); Npgsql wants Host=...;Username=...
if (provider == "postgres" && (conn.StartsWith("postgres://") || conn.StartsWith("postgresql://"))) conn = PgUrl.ToConnectionString(conn);
builder.Services.AddDbContext<PrsDbContext>(o =>
{
    if (provider == "sqlite") o.UseSqlite(conn);
    else if (provider == "postgres") o.UseNpgsql(conn, pg => pg.EnableRetryOnFailure(3));
    else o.UseMySql(conn, new MySqlServerVersion(new Version(8, 0, 36)),
        my => my.EnableRetryOnFailure(3).UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery));
});

builder.Services.Configure<PrsOptions>(cfg.GetSection("Prs"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<Clock>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<Audit>();
builder.Services.AddScoped<EntryService>();
builder.Services.AddSingleton<WorkTaskCloser>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<WorkTaskCloser>());
builder.Services.AddPrsAuth(cfg);
// Persist the cookie-signing keys so sign-ins survive restarts (mount this folder as a volume).
if (cfg["DataProtection:KeysPath"] is { Length: > 0 } keys)
    builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keys)).SetApplicationName("prs");
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.Converters.Add(new LenientTimeOnlyConverter()); // "09:52" or "09:52:00"
});
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SupportNonNullableReferenceTypes(); o.DocumentFilter<Prs.Api.ContractsSchemaFilter>();
    o.MapType<UnitType>(() => new Microsoft.OpenApi.Models.OpenApiSchema { Type = "string" }); // free text, not an object
});

// ---- Protection for 2,000+ laptops: each computer (by its sign-in token) may make at most N requests a minute.
// A normal app uses ~15 (status checks + uploads); a faulty or looping one is slowed down instead of slowing everyone.
var perLaptop = cfg.GetValue("Agent:RequestsPerMinute", 120);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    // Signed-in laptops: per laptop. Not signed in yet (enrolment): per network address, with a much higher limit,
    // because a whole office (2,000 laptops) usually reaches the server from one public address.
    o.AddPolicy("per-laptop", ctx => ctx.Request.Headers.Authorization.ToString() is { Length: > 0 } token
        ? RateLimitPartition.GetFixedWindowLimiter("t:" + token, _ => new FixedWindowRateLimiterOptions { PermitLimit = perLaptop, Window = TimeSpan.FromMinutes(1) })
        : RateLimitPartition.GetFixedWindowLimiter("ip:" + (ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = cfg.GetValue("Agent:SignInsPerMinutePerAddress", 3000), Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();

// ---- Friendly errors ----
app.UseExceptionHandler(e => e.Run(async ctx =>
{
    var ex = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
    (int code, object body) = ex switch
    {
        EntryValidationException v => (422, new ValidationProblem(v.Message, v.Errors)),
        KeyNotFoundException k => (404, new ValidationProblem(k.Message, [])),
        UnauthorizedAccessException u => (403, new ValidationProblem(string.IsNullOrEmpty(u.Message) ? "Not allowed." : u.Message, [])),
        BadHttpRequestException b => (400, new ValidationProblem("The request was not valid: " + b.Message, [])),
        DbUpdateException => (409, new ValidationProblem("The change conflicts with existing data (duplicate or in use).", [])),
        _ => (500, new ValidationProblem("Something went wrong on the server.", [])),
    };
    if (code == 500) app.Logger.LogError(ex, "Unhandled error");
    ctx.Response.StatusCode = code;
    await ctx.Response.WriteAsJsonAsync(body);
}));

if (app.Environment.IsDevelopment() || cfg.GetValue("Swagger:Enabled", false))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseDefaultFiles();
app.UseStaticFiles(); // the built React app is copied to wwwroot in the Docker image
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapGet("/api/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapAuth();
app.MapEmployees();
app.MapProjects();
app.MapAssignments();
app.MapEntries();
app.MapReports();
app.MapToday();
app.MapBreaks();
app.MapWorkTask();
app.MapSuggestion();
app.MapActivity();
app.MapPmpImport();
app.MapImportSamples();
app.MapPasswordRequests();
app.MapAgent();
// The website: built files from wwwroot (production). In development, when it hasn't been built,
// http://127.0.0.1:5080/ sends you to the live website (Vite) instead of showing a 404.
var hasBuiltSite = File.Exists(Path.Combine(app.Environment.WebRootPath ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot"), "index.html"));
if (hasBuiltSite) app.MapFallbackToFile("index.html").AllowAnonymous();
else if (app.Environment.IsDevelopment())
{
    var site = cfg["Spa:DevServerUrl"] ?? "http://127.0.0.1:5173";
    app.MapFallback((HttpContext ctx) => ctx.Request.Path.StartsWithSegments("/api")
        ? Results.NotFound()
        : Results.Redirect(site + ctx.Request.Path + ctx.Request.QueryString)).AllowAnonymous();
}

// ---- Schema + first admin ----
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PrsDbContext>();
    var log = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
    if (cfg.GetValue("Database:AutoCreate", true))
    {
        await SchemaUpgrade.EnsureCreatedAsync(db, log);
        await SchemaUpgrade.RunAsync(db, log);
    }
    await Seeder.BootstrapAdminAsync(db, cfg, log);
    // Admins and supervisors are always FTE (existing rows are brought in line once at startup).
    await db.Employees.Where(e => e.Role != Role.Employee && e.EmploymentType != EmploymentType.FTE).ExecuteUpdateAsync(s => s.SetProperty(e => e.EmploymentType, EmploymentType.FTE));
    // One-off: copy another database into this one, then exit (see CopyDb).
    if (args.Length >= 3 && args[0] == "copy-from")
    {
        Environment.ExitCode = await CopyDb.RunAsync(args[1], args[2], db, log);
        return;
    }
    if (cfg.GetValue("Seed:Demo", false)) await Seeder.DemoAsync(db, scope.ServiceProvider.GetRequiredService<Clock>(), log);
}

app.Run();

public partial class Program;

static class PgUrl
{
    public static string ToConnectionString(string url)
    {
        var u = new Uri(url);
        var user = Uri.UnescapeDataString(u.UserInfo.Split(':', 2)[0]);
        var pw = u.UserInfo.Contains(':') ? Uri.UnescapeDataString(u.UserInfo.Split(':', 2)[1]) : "";
        var db = u.AbsolutePath.Trim('/') is { Length: > 0 } d ? d : "postgres";
        var b = new Npgsql.NpgsqlConnectionStringBuilder
        {
            Host = u.Host, Port = u.Port > 0 ? u.Port : 5432, Database = db, Username = user, Password = pw,
            SslMode = u.Host is "localhost" or "127.0.0.1" ? Npgsql.SslMode.Prefer : Npgsql.SslMode.Require,
        };
        return b.ConnectionString;
    }
}
