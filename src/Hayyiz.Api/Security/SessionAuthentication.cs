using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Hayyiz.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace Hayyiz.Api.Security;

public sealed class SessionAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, LocalSessions sessions)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Name = "HayyizSession";
    public const string Cookie = "hayyiz_session";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var digest = Digest(Request.Cookies[Cookie]);
        if (digest is null) return AuthenticateResult.NoResult();
        var account = await sessions.FindAsync(digest, Context.RequestAborted);
        if (account is null) return AuthenticateResult.NoResult();
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, account.UserId.ToString()),
            new Claim(ClaimTypes.Name, account.UserName)
        ], Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Name));
    }

    public static (string Token, byte[] Digest) Generate()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return (WebEncoders.Base64UrlEncode(bytes), SHA256.HashData(bytes));
    }

    public static byte[]? Digest(string? cookie)
    {
        if (cookie?.Length != 43) return null;
        try
        {
            var bytes = WebEncoders.Base64UrlDecode(cookie);
            return bytes.Length == 32 ? SHA256.HashData(bytes) : null;
        }
        catch (FormatException) { return null; }
    }

    public static Guid UserId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
