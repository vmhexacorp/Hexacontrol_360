using System.Security.Claims;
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
            try { return Results.Ok(await chat.ChatAsync(r, oid, ct)); }
            catch (ArgumentException e) { return Results.Problem(title: "Invalid request", detail: e.Message, statusCode: 400); }
            catch (DailyTokenCapExceededException e) { return Results.Problem(title: "Usage limit reached", detail: e.Message, statusCode: 429); }
            catch (Exception e) when (e is HttpRequestException or LlmRejectedException or InvalidOperationException or TaskCanceledException)
            {
                // Only reachable with AdvisorLlm:Mode=Llm (no fallback). Detail is deliberately generic.
                return Results.Problem(title: "AI assistant unavailable", detail: "The AI assistant could not answer. Try again or use a scenario chip.", statusCode: 503);
            }
        });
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
        api.MapGet("/audit", (DemoService s) => s.Audit());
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
