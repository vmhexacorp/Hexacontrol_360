using System.Security.Claims;
using HexaControl.Core;

namespace HexaControl.Api;

/// <summary>
/// ENG-002 routes under /api/investigations/signin. Every route goes through <see cref="InvestigationAccess"/> first (flag, role, tenant),
/// and everything a caller does is audited. Identifiers travel in POST bodies, not query strings. Nothing here writes to a tenant.
/// </summary>
public static class SignInEndpoints
{
    public static RouteGroupBuilder MapSignInInvestigation(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/investigations/signin").RequireRateLimiting("investigation");

        // What the screen needs to decide which state to show. Open to every signed-in role; returns no tenant data.
        g.MapGet("/status", (InvestigationOptions o, ClaimsPrincipal u) => Results.Ok(new
        {
            enabled = o.Enabled,
            roleAllowed = CallerOf(u).MayInvestigate,
            defaultHalfWindowMinutes = o.HalfWindowMinutes,
            maxWindowDays = o.MaxWindowDays,
            maxEvents = o.MaxEvents,
            retentionDays = o.RetentionDays,
            apps = o.AppAliases.Keys.OrderBy(k => k).ToArray(),
        }));

        g.MapPost("/users/lookup", (SignInLookupRequest r, ClaimsPrincipal u, InvestigationAccess a, SignInCaseService s, CancellationToken ct) =>
            Run(u, a, async c => Results.Ok(await s.LookupAsync(c, r, ct))));

        g.MapPost("/search", (SignInSearchRequest r, ClaimsPrincipal u, InvestigationAccess a, SignInCaseService s, CancellationToken ct) =>
            Run(u, a, async c => Results.Ok(await s.SearchAsync(c, r, ct))));

        g.MapGet("/events/{id}", (string id, string? caseId, ClaimsPrincipal u, InvestigationAccess a, SignInCaseService s) =>
            Run(u, a, c => Task.FromResult(Results.Ok(s.View(c, caseId ?? "", id)))));

        // Audit read access: ProductAdmin only. Returns only investigation events.
        g.MapGet("/audit", (InvestigationOptions o, IAuditStore audit) =>
            o.Enabled
                ? Results.Ok(audit.List().Where(e => e.Decision == InvestigationAudit.Decision).OrderByDescending(e => e.Utc).Take(500))
                : Results.Problem(title: "Not enabled", detail: "Sign-in investigation is switched off.", statusCode: 404))
            .RequireAuthorization("ProductAdmin");

        return api;
    }

    private static async Task<IResult> Run(ClaimsPrincipal u, InvestigationAccess access, Func<Caller, Task<IResult>> body)
    {
        var caller = CallerOf(u);
        switch (access.Check(caller))
        {
            case AccessDecision.NotEnabled: return Results.Problem(title: "Not enabled", detail: "Sign-in investigation is switched off.", statusCode: 404);
            case AccessDecision.RoleDenied: return Results.Problem(title: "Not allowed for your role", detail: "Sign-in investigation needs the Consultant or Product Admin role.", statusCode: 403);
            case AccessDecision.TenantDenied: return Results.Problem(title: "Not allowed", detail: "Your sign-in is not from this organisation's tenant.", statusCode: 403);
        }
        try { return await body(caller); }
        catch (SubjectDeniedException) { return Results.Problem(title: "Not allowed", detail: "You cannot investigate this person.", statusCode: 403); }
        catch (CaseNotFoundException) { return Results.Problem(title: "Not found", detail: "Case not found.", statusCode: 404); }
        catch (ArgumentException e) { return Results.Problem(title: "Invalid request", detail: e.Message, statusCode: 400); }
    }

    public static Caller CallerOf(ClaimsPrincipal u) => new(
        u.FindFirstValue("oid") ?? u.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier") ?? "unknown",
        u.FindFirstValue("tid") ?? u.FindFirstValue("http://schemas.microsoft.com/identity/claims/tenantid"),
        u.IsInRole("Consultant"), u.IsInRole("ProductAdmin"));
}
