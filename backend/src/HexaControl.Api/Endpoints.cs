using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using HexaControl.Core;

namespace HexaControl.Api;

public static class Endpoints
{
    /// <summary>All routes are GET, or POST meaning "simulate or generate". Nothing writes to a tenant.</summary>
    public static RouteGroupBuilder MapHexaEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/tenant", (DemoService s, CancellationToken ct) => s.TenantAsync(ct));

        api.MapGet("/posture", (DemoService s, CancellationToken ct) => s.PostureAsync(ct));
        api.MapGet("/posture/conflicts", (DemoService s, CancellationToken ct) => s.ConflictsAsync(ct));
        api.MapGet("/posture/{workload}", async (string workload, DemoService s, CancellationToken ct) =>
            await s.FindingsAsync(workload, ct) is { } f
                ? Results.Ok(f)
                : Results.Problem(title: "Unknown workload", detail: "Use defender, entra, intune, purview or azure.", statusCode: 404));

        api.MapGet("/scenarios", async (DemoService s, CancellationToken ct) => (await s.AdvisorAsync(ct)).Catalogue());
        api.MapPost("/advisor/analyse", async (AdvisorRequest r, DemoService s, TimeProvider t, CancellationToken ct) =>
        {
            var a = await s.AdvisorAsync(ct);
            return Advisor(() => a.Analyse(r, t.GetUtcNow()));
        });
        api.MapGet("/advisor/suggestions", async (DemoService s, CancellationToken ct) =>
            AdvisorSuggestions.Build(await s.PostureAsync(ct), (await s.AdvisorAsync(ct)).Catalogue().Scenarios));
        api.MapPost("/advisor/chat", async (ChatRequest r, AdvisorChatService chat, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var oid = user.FindFirstValue("oid") ?? user.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier") ?? "unknown";
            var canSeeUserLevel = user.IsInRole("Consultant") || user.IsInRole("ProductAdmin");
            try { return Results.Ok(await chat.ChatAsync(r, oid, ct, canSeeUserLevel)); }
            catch (UserLevelForbiddenException) { return Results.Problem(title: "Not allowed for your role", detail: "Questions about specific users, devices or sign-ins need the Consultant or Product Admin role.", statusCode: 403); }
            catch (ArgumentException e) { return Results.Problem(title: "Invalid request", detail: e.Message, statusCode: 400); }
            catch (DailyTokenCapExceededException e) { return Results.Problem(title: "Usage limit reached", detail: e.Message, statusCode: 429); }
            catch (Exception e) when (e is HttpRequestException or LlmRejectedException or InvalidOperationException or TaskCanceledException)
            {
                // Only reachable with AdvisorLlm:Mode=Llm (no fallback). Detail is deliberately generic.
                return Results.Problem(title: "AI assistant unavailable", detail: "The AI assistant could not answer. Try again or use a scenario chip.", statusCode: 503);
            }
        }).RequireRateLimiting("advisor-chat");
        // Picker for @ in the composer. Consultant and Product Admin only, and only while user-level evidence is switched on (decision D1).
        api.MapGet("/advisor/lookup", async (string? type, string? q, IDirectoryLookup dir, AdvisorFeatureOptions features, CancellationToken ct) =>
        {
            if (!features.UserLevelEvidence)
                return Results.Problem(title: "User-level evidence is switched off", detail: "A Product Owner must approve it before people, groups and devices can be searched.", statusCode: 403);
            if (!LookupQuery.TryValidate(type, q, out var clean, out var error))
                return Results.Problem(title: "Invalid search", detail: error, statusCode: 400);
            var r = await dir.SearchAsync(type!, clean, ct);
            return Results.Ok(new { items = r.Items, missingPermissions = r.MissingPermissions });
        }).RequireAuthorization("Consultant").RequireRateLimiting("advisor-lookup");
        // Table paging and CSV export of the caller's own answer. The rows live in memory for 30 minutes; no export file is stored.
        api.MapGet("/advisor/answers/{id}/rows", (string id, int? offset, AnswerStore store, AdvisorFeatureOptions features, ClaimsPrincipal u) =>
        {
            if (!features.UserLevelEvidence) return Results.NotFound();
            var t = Regex.IsMatch(id, "^[0-9a-f]{24}$") ? store.Get(Oid(u), id) : null;
            if (t is null) return Results.Problem(title: "This table has expired", detail: "Ask the question again to see the rows.", statusCode: 404);
            var from = Math.Clamp(offset ?? 0, 0, t.Rows.Count);
            return Results.Ok(new { rows = t.Rows.Skip(from).Take(LicenceService.PageSize), total = t.Rows.Count, offset = from });
        }).RequireAuthorization("Consultant").RequireRateLimiting("advisor-lookup");
        api.MapGet("/advisor/answers/{id}/export", (string id, string? format, AnswerStore store, IAuditStore audit, AdvisorFeatureOptions features, ClaimsPrincipal u, TimeProvider clock, HttpContext http) =>
        {
            if (!features.UserLevelEvidence) return Results.NotFound();
            if (!string.Equals(format ?? "csv", "csv", StringComparison.OrdinalIgnoreCase))
                return Results.Problem(title: "Unsupported format", detail: "Only csv is available.", statusCode: 400);
            var oid = Oid(u);
            var t = Regex.IsMatch(id, "^[0-9a-f]{24}$") ? store.Get(oid, id) : null;
            if (t is null) return Results.Problem(title: "This table has expired", detail: "Ask the question again, then download.", statusCode: 404);
            var now = clock.GetUtcNow();
            audit.Append(new AuditEvent(Guid.NewGuid().ToString(), now, oid, "", "export:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..8],
                "export", $"rows={t.Rows.Count}", "downloaded"));
            http.Response.Headers.CacheControl = "no-store";
            var body = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(CsvSafe.Document(t.Columns, t.Rows))).ToArray();   // BOM so Excel reads UTF-8
            return Results.File(body, "text/csv; charset=utf-8", $"{t.Title.ToLowerInvariant().Replace(' ', '-')}-{now:yyyyMMdd}.csv");
        }).RequireAuthorization("Consultant").RequireRateLimiting("advisor-lookup");
        api.MapPost("/advisor/policy-draft", async (AdvisorRequest r, DemoService s, CancellationToken ct) => { var a = await s.AdvisorAsync(ct); return Advisor(() => a.Draft(r)); });
        api.MapPost("/advisor/impact-preview", async (AdvisorRequest r, DemoService s, CancellationToken ct) => { var a = await s.AdvisorAsync(ct); return Advisor(() => a.Impact(r)); });

        api.MapGet("/readiness", (DemoService s, CancellationToken ct) => s.ReadinessAsync(ct));
        api.MapPost("/readiness/validate", (DemoService s, CancellationToken ct) => s.ValidateReadinessAsync(ct));

        api.MapGet("/plan", (DemoService s, CancellationToken ct) => s.PlanAsync(ct));
        api.MapPost("/plan/generate", (DemoService s, CancellationToken ct) => s.GeneratePlanAsync(ct));

        api.MapGet("/approvals/package", (DemoService s) => s.Package());
        api.MapPost("/approvals/decision", (DecisionRequest r, ClaimsPrincipal user, DemoService s) =>
        {
            var oid = user.FindFirstValue("oid") ?? user.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier") ?? "unknown";
            var name = user.FindFirstValue("name") ?? user.Identity?.Name ?? "unknown";
            try { return Results.Ok(s.Decide(oid, name, r)); }
            catch (ArgumentException e) { return Results.Problem(title: "Invalid decision", detail: e.Message, statusCode: 400); }
        }).RequireAuthorization("Consultant");
        // Sign-in investigation events are for Product Admin only; change-request and other events stay visible as before.
        api.MapGet("/audit", (DemoService s, ClaimsPrincipal u) =>
            u.IsInRole("ProductAdmin") ? s.Audit() : s.Audit().Where(e => e.Decision != InvestigationAudit.Decision).ToList());
        api.MapGet("/audit/verify", (DemoService s) => s.VerifyAudit());

        // Change requests: advisor plan -> human approval. Recommendation only; ProductionChange is always false.
        api.MapGet("/changes", (ChangeRequestService c, ClaimsPrincipal u) => c.List(Oid(u)));
        api.MapGet("/changes/{id}", (string id, ChangeRequestService c, ClaimsPrincipal u) => Change(() => Results.Ok(c.Get(Oid(u), id))));
        api.MapPost("/changes", async (SubmitChangeRequest r, ChangeRequestService c, ClaimsPrincipal u, CancellationToken ct) =>
        {
            try { var cr = await c.SubmitAsync(Oid(u), Name(u), r, ct); return Results.Created($"/api/changes/{cr.Id}", c.Get(Oid(u), cr.Id)); }
            catch (Exception e) when (ChangeProblem(e) is { } p) { return p; }
        }).RequireAuthorization("Consultant");
        api.MapPost("/changes/{id}/decision", (string id, ChangeDecisionRequest r, ChangeRequestService c, ClaimsPrincipal u) =>
            Change(() => Results.Ok(c.Decide(Oid(u), Name(u), id, r)))).RequireAuthorization("Consultant");
        api.MapPost("/changes/{id}/withdraw", (string id, ChangeRequestService c, ClaimsPrincipal u) =>
            Change(() => Results.Ok(c.Withdraw(Oid(u), Name(u), id)))).RequireAuthorization("Consultant");

        api.MapSignInInvestigation();

        api.MapGet("/connectors", (DemoService s, CancellationToken ct) => s.ConnectorsAsync(ct));
        api.MapPost("/connectors/simulate-connection", (DemoService s, CancellationToken ct) =>
            s.IsLive ? s.ConnectorsAsync(ct) : Task.FromResult(s.SimulateConnection()));

        api.MapGet("/report/executive", async (DemoService s, CancellationToken ct) =>
            Results.Content(ExecutiveReport.Render(await s.TenantAsync(ct), await s.PostureAsync(ct), await s.PlanAsync(ct)), "text/html"));

        api.MapPost("/demo/reset", (DemoService s, ChangeRequestService c) => { s.Reset(); c.Reset(); return Results.NoContent(); })
            .RequireAuthorization("ProductAdmin");

        return api;
    }

    private static string Oid(ClaimsPrincipal u) =>
        u.FindFirstValue("oid") ?? u.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier") ?? "unknown";
    private static string Name(ClaimsPrincipal u) => u.FindFirstValue("name") ?? u.Identity?.Name ?? "unknown";

    private static IResult Change(Func<IResult> run)
    {
        try { return run(); }
        catch (Exception e) when (ChangeProblem(e) is { } p) { return p; }
    }

    /// <summary>Maps workflow exceptions to problem responses with generic, safe details. Anything else is not handled here.</summary>
    private static IResult? ChangeProblem(Exception e) => e switch
    {
        ArgumentException a => Results.Problem(title: "Invalid request", detail: a.Message, statusCode: 400),
        KeyNotFoundException => Results.Problem(title: "Not found", detail: "Change request not found.", statusCode: 404),
        ChangeForbiddenException f => Results.Problem(title: "Not allowed", detail: f.Message, statusCode: 403),
        ChangeConflictException c => Results.Problem(title: "Conflict", detail: c.Message, statusCode: 409),
        _ => null,
    };

    private static IResult Advisor<T>(Func<T> run)
    {
        try { return Results.Ok(run()); }
        catch (UnsupportedScenarioException e)
        {
            return Results.Problem(title: "Unsupported request", detail: e.Message, statusCode: 422,
                extensions: new Dictionary<string, object?> { ["supportedScenarios"] = e.Supported });
        }
        catch (ArgumentException e)
        {
            return Results.Problem(title: "Invalid request", detail: e.Message, statusCode: 400);
        }
    }
}
