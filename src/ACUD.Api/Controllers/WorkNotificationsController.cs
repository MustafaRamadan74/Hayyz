using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Controllers;

[Authorize]
public sealed class WorkHub : Hub { }

public sealed record WorkNotification(long EventId, Guid TicketId, string Action, DateTime HappenedAt, DateTime? ReadAt);

[ApiController]
[Route("api/v1/work/notifications")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class WorkNotificationsController(ACUDDbContext database) : ControllerBase
{
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet]
    public Task<List<WorkNotification>> List(CancellationToken token) =>
        database.Database.SqlQuery<WorkNotification>($"""
            SELECT e.event_id AS "EventId",e.ticket_id AS "TicketId",e.action AS "Action",
                e.happened_at AS "HappenedAt", n.read_at AS "ReadAt"
            FROM operations.notifications n JOIN operations.events e USING (event_id)
            WHERE n.recipient_id={Actor} AND operations.can_open(e.ticket_id,{Actor})
            ORDER BY n.read_at IS NOT NULL,e.event_id DESC LIMIT 40
            """).ToListAsync(token);

    [HttpPost("{id:long:min(1)}/read")]
    public async Task<IActionResult> Read(long id, CancellationToken token) =>
        await database.Database.ExecuteSqlAsync($"""
            UPDATE operations.notifications n SET read_at=COALESCE(n.read_at,clock_timestamp())
            FROM operations.events e WHERE n.event_id={id} AND e.event_id=n.event_id
                AND n.recipient_id={Actor} AND operations.can_open(e.ticket_id,{Actor})
            """,token)==1 ? NoContent() : NotFound();
}

public sealed class WorkSignals(ACUDDbContext database, IHubContext<WorkHub> hub, ILogger<WorkSignals> logger)
{
    public async Task ChangedAsync(Guid ticket)
    {
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var users = await database.Database.SqlQuery<Guid>($"""
                SELECT DISTINCT n.recipient_id AS "Value"
                FROM operations.notifications n JOIN operations.events e USING (event_id)
                WHERE e.ticket_id={ticket} AND n.read_at IS NULL AND operations.can_open(ticket_id,n.recipient_id)
                """).ToListAsync(deadline.Token);
            if (users.Count>0)
                await hub.Clients.Users(users.Select(user=>user.ToString()).ToArray()).SendAsync("Changed",deadline.Token);
        }
        catch (Exception failure)
        {
            logger.LogWarning("Could not signal a committed work event ({ErrorType}).",failure.GetType().Name);
        }
    }
}
