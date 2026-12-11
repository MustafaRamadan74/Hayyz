using System.ComponentModel.DataAnnotations;
using ACUD.Api.Assistant.Orchestration;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;

namespace ACUD.Api.Controllers;

public sealed record CreateSessionInput([StringLength(120)] string? Title = null, [StringLength(8)] string? Lang = null);

public sealed record PatchSessionInput(
    [StringLength(120)] string? Title = null,
    bool? IsPinned = null,
    bool? IsArchived = null);

[ApiController]
[Route("api/v1/assistant/sessions")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AssistantSessionsController(
    AccessCatalog access,
    SessionContextBuilder sessions) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? q = null,
        [FromQuery, Range(1, 1000)] int page = 1,
        [FromQuery, Range(1, 50)] int pageSize = 20,
        CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanUseAssistantAsync(actor, token)) return Forbid();
        var items = await sessions.ListSessionsAsync(actor, q, page, pageSize, token);
        return Ok(items);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateSessionInput? input, CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanUseAssistantAsync(actor, token)) return Forbid();
        var session = await sessions.CreateSessionAsync(actor, input?.Title, input?.Lang ?? "ar", token);
        return CreatedAtAction(nameof(Get), new { sessionId = session.SessionId }, new
        {
            session.SessionId,
            session.Title,
            session.IsPinned,
            session.IsArchived,
            session.MessageCount,
            session.CreatedAt,
            session.UpdatedAt
        });
    }

    [HttpGet("{sessionId:guid}")]
    public async Task<IActionResult> Get(Guid sessionId, CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanUseAssistantAsync(actor, token)) return Forbid();
        var detail = await sessions.GetSessionDetailAsync(sessionId, actor, token);
        return detail is null ? NotFound() : Ok(detail);
    }

    [HttpPatch("{sessionId:guid}")]
    public async Task<IActionResult> Patch(Guid sessionId, [FromBody] PatchSessionInput input, CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanUseAssistantAsync(actor, token)) return Forbid();
        var updated = await sessions.PatchSessionAsync(sessionId, actor, input.Title, input.IsPinned, input.IsArchived, token);
        return updated ? NoContent() : NotFound();
    }

    private Task<bool> CanUseAssistantAsync(Guid actor, CancellationToken token) => access.AllowsAssistantAsync(actor, token);
}
