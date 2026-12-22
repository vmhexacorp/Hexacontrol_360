using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace HexaControl.Api;

/// <summary>
/// LOCAL DEVELOPMENT ONLY. Issues a role from the X-Dev-Role header (or Auth:DevDefaultRole).
/// Program.cs refuses to enable it outside the Development environment.
/// </summary>
public sealed class DevAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IConfiguration config)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Dev";
    private static readonly string[] Roles = ["Viewer", "Consultant", "ProductAdmin"];

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var role = Request.Headers["X-Dev-Role"].FirstOrDefault() ?? config["Auth:DevDefaultRole"];
        if (string.IsNullOrWhiteSpace(role)) return Task.FromResult(AuthenticateResult.NoResult());
        if (!Roles.Contains(role)) return Task.FromResult(AuthenticateResult.Fail("Unknown dev role."));

        var identity = new ClaimsIdentity(
        [
            new Claim("oid", "00000000-0000-0000-0000-000000000001"),
            new Claim("name", $"Dev {role}"),
            new Claim(ClaimTypes.Role, role),
        ], SchemeName, "name", ClaimTypes.Role);
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}

