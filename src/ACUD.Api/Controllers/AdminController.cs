using System.ComponentModel.DataAnnotations;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace ACUD.Api.Controllers;

public sealed record CreateAccountInput(
    [Required, StringLength(256)] string UserName,
    [Required, StringLength(128, MinimumLength = 12)] string Password,
    [Required] string Role);
public sealed record SetActiveInput([Required] bool? Active);
public sealed record ResetPasswordInput([Required, StringLength(128, MinimumLength = 12)] string NewPassword);
public sealed record SetRolesInput([Required, MinLength(1), MaxLength(6)] string[] Roles);
public sealed record SetScopeGrantsInput([Required, MaxLength(14)] string[] Expected, [Required, MaxLength(14)] string[] Actions);

[ApiController]
[Route("api/v1/admin")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminController(UserManager<ACUDUser> users, RoleManager<IdentityRole<Guid>> roles,
    IAuthorizationService authorization, AccountChanges changes, AccessCatalog access, WorkSignals signals) : ControllerBase
{
    private const string Manage = nameof(AccessAction.ManageUsers);
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet("users")]
    public async Task<ActionResult<List<AdminAccount>>> Accounts([FromQuery, Range(1, 10001)] int page = 1,
        CancellationToken token = default)
    {
        if (!await CanManageAccounts()) return Forbid();
        return await changes.ListAccountsAsync(page, token);
    }

    [HttpPost("users")]
    public async Task<IActionResult> Create(CreateAccountInput input, CancellationToken token)
    {
        await using var tx = await changes.BeginAsync(Actor, token, serializeAdministration: true);
        if (!await CanManageAccounts()) return Forbid();
        var role = await roles.FindByNameAsync(input.Role.Trim());
        if (role?.Name is null) return BadRequest();
        var account = new ACUDUser { UserName = input.UserName.Trim(), LockoutEnabled = true };
        var created = await users.CreateAsync(account, input.Password);
        if (!created.Succeeded)
            return created.Errors.Any(e => e.Code == "DuplicateUserName") ? Conflict() : Invalid(created);
        var membership = await users.AddToRoleAsync(account, role.Name);
        if (!membership.Succeeded) return Invalid(membership);
        await tx.CommitAsync(token);
        return StatusCode(201, new AdminAccount(account.Id, account.UserName, true, [role.Name]));
    }

    [HttpPut("users/{id:guid}/active")]
    public async Task<IActionResult> SetActive(Guid id, SetActiveInput input, CancellationToken token)
    {
        await using var tx = await changes.BeginAsync(Actor, token, serializeAdministration: true);
        if (!await CanManageAccounts()) return Forbid();
        var active = input.Active == true;
        if (!active && id == Actor) return Conflict();
        var account = await users.FindByIdAsync(id.ToString());
        if (account is null) return NotFound();
        if (account.IsActive != active)
        {
            account.IsActive = active;
            var updated = await users.UpdateSecurityStampAsync(account);
            if (!updated.Succeeded) return Invalid(updated);
        }
        await tx.CommitAsync(token);
        await signals.NotifyActivityAsync(new(Actor, "account_status_changed",
            active ? "Your account was activated by Administrator" : "Your account status was updated",
            active ? "تم تفعيل حسابك بواسطة مسؤول النظام" : "تم تحديث حالة حسابك",
            "/account", null, null, null, id));
        return NoContent();
    }

    [HttpPut("users/{id:guid}/roles")]
    public async Task<IActionResult> SetRoles(Guid id, SetRolesInput input, CancellationToken token)
    {
        await using var tx = await changes.BeginAsync(Actor, token, serializeAdministration: true);
        if (!await CanManageAccounts()) return Forbid();
        if (id == Actor) return Conflict();
        var account = await users.FindByIdAsync(id.ToString());
        if (account is null) return NotFound();

        var requested = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in input.Roles)
        {
            if (string.IsNullOrWhiteSpace(name)) return BadRequest();
            var role = await roles.FindByNameAsync(name.Trim());
            if (role?.Name is null || !requested.Add(role.Name)) return BadRequest();
        }
        var existing = await users.GetRolesAsync(account);
        var removed = existing.Except(requested).ToArray();
        var added = requested.Except(existing).ToArray();
        if (removed.Length > 0)
        {
            var result = await users.RemoveFromRolesAsync(account, removed);
            if (!result.Succeeded) return Invalid(result);
        }
        if (added.Length > 0)
        {
            var result = await users.AddToRolesAsync(account, added);
            if (!result.Succeeded) return Invalid(result);
        }
        await tx.CommitAsync(token);
        await signals.NotifyActivityAsync(new(Actor, "roles_updated",
            "Your platform roles were updated by Administrator",
            "تم تحديث صلاحيات وأدوار حسابك بواسطة مسؤول النظام",
            "/account", null, null, null, id));
        return NoContent();
    }

    [HttpPost("users/{id:guid}/reset-password")]
    public async Task<IActionResult> ResetPassword(Guid id, ResetPasswordInput input, CancellationToken token)
    {
        await using var tx = await changes.BeginAsync(Actor, token, serializeAdministration: true);
        if (!await CanManageAccounts()) return Forbid();
        var account = await users.FindByIdAsync(id.ToString());
        if (account is null) return NotFound();
        if (await users.HasPasswordAsync(account))
        {
            var removed = await users.RemovePasswordAsync(account);
            if (!removed.Succeeded) return Invalid(removed);
        }
        var added = await users.AddPasswordAsync(account, input.NewPassword);
        if (!added.Succeeded) return Invalid(added);
        var attempts = await users.ResetAccessFailedCountAsync(account);
        if (!attempts.Succeeded) return Invalid(attempts);
        if (await users.GetLockoutEnabledAsync(account))
        {
            var unlock = await users.SetLockoutEndDateAsync(account, null);
            if (!unlock.Succeeded) return Invalid(unlock);
        }
        await tx.CommitAsync(token);
        await signals.NotifyActivityAsync(new(Actor, "password_reset",
            "Your password was reset by Administrator",
            "تم إعادة تعيين كلمة المرور الخاصة بك بواسطة مسؤول النظام",
            "/account", null, null, null, id));
        return NoContent();
    }

    [HttpGet("grants/{id:guid}")]
    public async Task<ActionResult<List<AccessGrant>>> Grants(Guid id, CancellationToken token)
    {
        if (!(await access.ListAsync(Actor, token)).Any(g => g.Action == Manage)) return Forbid();
        return await changes.ListGrantsAsync(Actor, id, token);
    }

    [HttpPut("grants/{id:guid}/{layerId}/{scopeId:guid}/{permissionName}")]
    [HttpDelete("grants/{id:guid}/{layerId}/{scopeId:guid}/{permissionName}")]
    public async Task<IActionResult> ChangeGrant(Guid id, string layerId, Guid scopeId, string permissionName, CancellationToken token)
    {
        if (!AccessController.TryAction(permissionName, out var permission)) return BadRequest();
        await using var tx = await changes.BeginAsync(Actor, token, serializeAdministration: true);
        if (!(await authorization.AuthorizeAsync(User, new LayerScopeResource(layerId, scopeId), Manage)).Succeeded)
            return Forbid();
        if (id == Actor) return Conflict();
        if (permission == AccessAction.ManageUsers && !await CanManageAccounts()) return Forbid();
        if (await users.FindByIdAsync(id.ToString()) is null) return NotFound();
        if (HttpMethods.IsPut(Request.Method))
            await changes.AddGrantAsync(Actor, id, layerId, scopeId, permission, token);
        else
            await changes.RemoveGrantAsync(id, layerId, scopeId, permission, token);
        await tx.CommitAsync(token);
        await signals.NotifyActivityAsync(new(Actor, "grants_updated",
            "Your layer and scope permissions were updated",
            "تم تعديل صلاحيات الطبقات والنطاقات الخاصة بك",
            "/workspace", layerId, scopeId, null, id));
        return NoContent();
    }

    [HttpPut("grants/{id:guid}/{layerId}/{scopeId:guid}")]
    public async Task<IActionResult> ReplaceScopeGrants(Guid id, string layerId, Guid scopeId, SetScopeGrantsInput input,
        CancellationToken token)
    {
        var expected = ParseActions(input.Expected);
        var desired = ParseActions(input.Actions);
        if (expected is null || desired is null) return BadRequest();
        await using var tx = await changes.BeginAsync(Actor, token, serializeAdministration: true);
        if (!(await authorization.AuthorizeAsync(User, new LayerScopeResource(layerId, scopeId), Manage)).Succeeded)
            return Forbid();
        if (id == Actor) return Conflict();
        if (await users.FindByIdAsync(id.ToString()) is null) return NotFound();
        var grants = await changes.ListGrantsAsync(Actor, id, token);
        var current = grants.Where(grant => grant.LayerId == layerId && grant.ScopeId == scopeId)
            .Select(grant => Enum.Parse<AccessAction>(grant.Action)).ToHashSet();
        if (!current.SetEquals(expected)) return Problem(statusCode: 409, title: "The scope grants changed. Reload before saving.");
        if (current.Contains(AccessAction.ManageUsers) != desired.Contains(AccessAction.ManageUsers)
            && !await CanManageAccounts()) return Forbid();
        foreach (var action in current.Except(desired)) await changes.RemoveGrantAsync(id, layerId, scopeId, action, token);
        foreach (var action in desired.Except(current)) await changes.AddGrantAsync(Actor, id, layerId, scopeId, action, token);
        await tx.CommitAsync(token);
        await signals.NotifyActivityAsync(new(Actor, "grants_updated",
            "Your layer and scope permissions were updated",
            "تم تعديل صلاحيات الطبقات والنطاقات الخاصة بك",
            "/workspace", layerId, scopeId, null, id));
        return NoContent();
    }

    private static HashSet<AccessAction>? ParseActions(string[] names)
    {
        var actions = new HashSet<AccessAction>();
        foreach (var name in names)
            if (name is null || !AccessController.TryAction(name, out var action) || !actions.Add(action)) return null;
        return actions;
    }

    private async Task<bool> CanManageAccounts() =>
        (await authorization.AuthorizeAsync(User, new AccountAdministrationResource(), Manage)).Succeeded;

    private BadRequestObjectResult Invalid(IdentityResult result) =>
        BadRequest(new { errors = result.Errors.Select(error => error.Code) });
}
