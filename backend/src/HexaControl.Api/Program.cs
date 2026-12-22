using HexaControl.Api;
using HexaControl.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Identity.Web;

var builder = WebApplication.CreateBuilder(args);

var authMode = builder.Configuration["Auth:Mode"] ?? "Entra";
if (authMode == "Dev")
{
    builder.Services.AddAuthentication(DevAuthHandler.SchemeName)
        .AddScheme<AuthenticationSchemeOptions, DevAuthHandler>(DevAuthHandler.SchemeName, null);
}
else
{
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddMicrosoftIdentityWebApi(builder.Configuration.GetSection("AzureAd"));
}

builder.Services.AddAuthorizationBuilder()
    .AddPolicy("Viewer", p => p.RequireRole("Viewer", "Consultant", "ProductAdmin"))
    .AddPolicy("Consultant", p => p.RequireRole("Consultant", "ProductAdmin"))
    .AddPolicy("ProductAdmin", p => p.RequireRole("ProductAdmin"));

// Per-user limit on the advisor chat (spec 5.10): protects the AI budget and the tenant. Partitioned by object id, falling back to IP.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("advisor-chat", ctx => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirst("oid")?.Value ?? ctx.User.FindFirst("http://schemas.microsoft.com/identity/claims/objectidentifier")?.Value
            ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("Advisor:ChatPerMinute", 20),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        }));
});

builder.Services.Configure<Microsoft.AspNetCore.RateLimiting.RateLimiterOptions>(o =>
    o.AddPolicy("advisor-lookup", ctx => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirst("oid")?.Value ?? ctx.User.FindFirst("http://schemas.microsoft.com/identity/claims/objectidentifier")?.Value
            ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions { PermitLimit = 90, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })));

// ENG-002 sign-in investigation routes: per-user limit, in addition to the shared Graph reporting limiter.
builder.Services.Configure<Microsoft.AspNetCore.RateLimiting.RateLimiterOptions>(o =>
    o.AddPolicy("investigation", ctx => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirst("oid")?.Value ?? ctx.User.FindFirst("http://schemas.microsoft.com/identity/claims/objectidentifier")?.Value
            ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("Investigations:SignIn:RequestsPerMinute", 30), Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })));

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [])
    .AllowAnyHeader().AllowAnyMethod().WithExposedHeaders("Content-Disposition")));
builder.Services.AddHexaControl(builder.Configuration);
builder.Services.AddHostedService<LiveWarmup>();

var app = builder.Build();
if (!app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("Approvals:AllowSelfApproval"))
    throw new InvalidOperationException("Approvals:AllowSelfApproval is for local development only. Separation of duties is required elsewhere.");

// The fake auth handler must never ship enabled. Checked on the built app so the final environment is used.
if (authMode == "Dev" && !app.Environment.IsDevelopment())
    throw new InvalidOperationException("Auth:Mode=Dev is only allowed in the Development environment.");

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

// OpenAPI document + Swagger UI. Always on in Development; elsewhere only when Swagger:Enabled=true
// (set it in Azure App Settings while testing, turn it off for production).
if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.MapOpenApi().AllowAnonymous();
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/openapi/v1.json", "HexaControl API v1"));
}

// Anonymous endpoints. None return tenant data (NFR-04).
app.MapGet("/", () => Results.Text("HexaControl API is running. Health: /healthz, readiness: /healthz/ready")).AllowAnonymous();
app.MapGet("/healthz", () => Results.Ok()).AllowAnonymous();
// Readiness: 200 only if the seed data shipped with the deployment and the audit folder is writable.
app.MapGet("/healthz/ready", (IConfiguration cfg) =>
{
    string Resolve(string key, string fallback)
    {
        var p = cfg[key] ?? fallback;
        return Path.IsPathRooted(p) ? p : Path.Combine(AppContext.BaseDirectory, p);
    }
    var seedOk = Directory.Exists(Resolve("Seed:Path", "data/seed"))
        && Directory.EnumerateFiles(Resolve("Seed:Path", "data/seed"), "*.json").Any();
    bool auditOk;
    try
    {
        var dir = Path.GetDirectoryName(Resolve("Audit:Path", "data/audit.jsonl"))!;
        Directory.CreateDirectory(dir);
        var probe = Path.Combine(dir, ".write-test");
        File.WriteAllText(probe, "ok"); File.Delete(probe);
        auditOk = true;
    }
    catch { auditOk = false; }
    var ready = seedOk && auditOk;
    return Results.Json(new { status = ready ? "ready" : "not-ready", seedData = seedOk, auditWritable = auditOk },
        statusCode: ready ? 200 : 503);
}).AllowAnonymous();
app.MapGroup("/api").RequireAuthorization("Viewer").MapHexaEndpoints();

app.Run();

public partial class Program;


