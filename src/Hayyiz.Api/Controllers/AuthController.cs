using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Hayyiz.Api.Security;
using Hayyiz.Data;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Hayyiz.Api.Controllers;

public sealed record LoginInput([Required, StringLength(256)] string UserName, [Required, StringLength(128)] string Password);
public sealed record PasswordInput(
    [Required, StringLength(128)] string CurrentPassword,
    [Required, StringLength(128, MinimumLength = 12)] string NewPassword);
public sealed record SessionProfile(Guid Id, string UserName, IReadOnlyList<string> Roles, IReadOnlyList<AccessGrant> Grants);

[ApiController]
[Route("api/v1")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AuthController(UserManager<HayyizUser> users, SignInManager<HayyizUser> signIn,
    LocalSessions sessions, AccessCatalog grants, IAntiforgery antiforgery, AccountChanges changes,
    IWebHostEnvironment environment) : ControllerBase
{
    private static readonly HayyizUser DummyUser = new();
    private static readonly string DummyHash = new PasswordHasher<HayyizUser>().HashPassword(
        DummyUser, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));

    [AllowAnonymous]
    [HttpGet("auth/csrf")]
    public IActionResult Csrf() => Ok(new { token = antiforgery.GetAndStoreTokens(HttpContext).RequestToken });

    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [HttpPost("auth/login")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Login(LoginInput input, CancellationToken token)
    {
        var account = await users.FindByNameAsync(input.UserName.Trim());
        if (account is null || !account.IsActive || await users.IsLockedOutAsync(account))
        {
            users.PasswordHasher.VerifyHashedPassword(DummyUser, DummyHash, input.Password);
            return Unauthorized();
        }
        var result = await signIn.CheckPasswordSignInAsync(account, input.Password, lockoutOnFailure: true);
        if (!result.Succeeded || await users.GetTwoFactorEnabledAsync(account)) return Unauthorized();

        var expires = DateTime.UtcNow.AddHours(8);
        var (value, digest) = SessionAuthentication.Generate();
        if (SessionAuthentication.Digest(Request.Cookies[SessionAuthentication.Cookie]) is { } previous)
            await sessions.RemoveAsync(previous, token);
        await sessions.AddAsync(digest, account, expires, token);
        var cookie = CookieSettings();
        cookie.Expires = expires;
        Response.Cookies.Append(SessionAuthentication.Cookie, value, cookie);
        return NoContent();
    }

    [HttpGet("me")]
    public async Task<ActionResult<SessionProfile>> Me(CancellationToken token)
    {
        var account = await users.GetUserAsync(User);
        if (account is not { IsActive: true }) return Unauthorized();
        return new SessionProfile(account.Id, account.UserName!, (await users.GetRolesAsync(account)).ToArray(),
            await grants.ListAsync(account.Id, token));
    }

    [HttpPost("auth/logout")]
    public async Task<IActionResult> Logout(CancellationToken token)
    {
        if (SessionAuthentication.Digest(Request.Cookies[SessionAuthentication.Cookie]) is { } digest)
            await sessions.RemoveAsync(digest, token);
        Response.Cookies.Delete(SessionAuthentication.Cookie, CookieSettings());
        return NoContent();
    }

    [HttpPost("auth/password")]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> ChangePassword(PasswordInput input, CancellationToken token)
    {
        var account = await users.GetUserAsync(User);
        if (account is not { IsActive: true }) return Unauthorized();
        await using var tx = await changes.BeginAsync(account.Id, token);
        var result = await users.ChangePasswordAsync(account, input.CurrentPassword, input.NewPassword);
        if (!result.Succeeded) return BadRequest(new { errors = result.Errors.Select(error => error.Code) });
        await tx.CommitAsync(token);
        Response.Cookies.Delete(SessionAuthentication.Cookie, CookieSettings());
        return NoContent();
    }

    private CookieOptions CookieSettings() => new()
    {
        HttpOnly = true,
        Secure = !environment.IsDevelopment() || Request.IsHttps,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        IsEssential = true
    };
}
