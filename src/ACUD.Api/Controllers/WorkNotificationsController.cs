using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Controllers;

[Authorize]
public sealed class WorkHub : Hub { }

public sealed record WorkNotification(
    long EventId,
    string Kind,
    Guid? TicketId,
    string Action,
    string ActorName,
    string TitleEn,
    string TitleAr,
    string? TargetPath,
    Guid? FeatureId,
    DateTime HappenedAt,
    DateTime? ReadAt);

[ApiController]
[Route("api/v1/work/notifications")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class WorkNotificationsController(ACUDDbContext database) : ControllerBase
{
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet]
    public async Task<List<WorkNotification>> List(CancellationToken token)
    {
        var hasActivityTable = await database.Database.SqlQuery<bool>($"""
            SELECT to_regclass('operations.activity_notifications') IS NOT NULL AS "Value"
            """).SingleAsync(token);

        if (!hasActivityTable)
        {
            return await database.Database.SqlQuery<WorkNotification>($"""
                SELECT e.event_id AS "EventId", 'ticket'::text AS "Kind", e.ticket_id AS "TicketId",
                    e.action AS "Action", e.actor_name AS "ActorName",
                    CASE e.action
                        WHEN 'SourceUploaded' THEN 'Official source document uploaded'
                        WHEN 'Assigned' THEN 'Workflow task assigned'
                        WHEN 'Claimed' THEN 'Workflow task claimed'
                        WHEN 'Submitted' THEN 'Work package submitted for review'
                        WHEN 'Approved' THEN 'Work package approved'
                        WHEN 'Rejected' THEN 'Work package returned with comments'
                        WHEN 'Discussion' THEN 'New clarification message posted'
                        ELSE initcap(regexp_replace(e.action, '([a-z])([A-Z])', '\1 \2', 'g'))
                    END AS "TitleEn",
                    CASE e.action
                        WHEN 'SourceUploaded' THEN 'تم رفع مستند رسمي جديد'
                        WHEN 'Assigned' THEN 'تم إسناد مهمة عمل'
                        WHEN 'Claimed' THEN 'تم استلام مهمة عمل'
                        WHEN 'Submitted' THEN 'تم إرسال حزمة العمل للمراجعة'
                        WHEN 'Approved' THEN 'تم اعتماد حزمة العمل'
                        WHEN 'Rejected' THEN 'تم رفض أو إرجاع حزمة العمل'
                        WHEN 'Discussion' THEN 'تم إضافة رسالة استفسار جديدة'
                        ELSE 'تحديث في سير العمل'
                    END AS "TitleAr",
                    '/workspace/planning?ticket=' || e.ticket_id AS "TargetPath",
                    (SELECT tf.feature_id FROM operations.ticket_features tf WHERE tf.ticket_id=e.ticket_id ORDER BY tf.feature_id LIMIT 1) AS "FeatureId",
                    e.happened_at AS "HappenedAt", n.read_at AS "ReadAt"
                FROM operations.notifications n JOIN operations.events e USING (event_id)
                WHERE n.recipient_id={Actor} AND operations.can_open(e.ticket_id,{Actor})
                ORDER BY e.happened_at DESC, e.event_id DESC LIMIT 40
                """).ToListAsync(token);
        }

        return await database.Database.SqlQuery<WorkNotification>($"""
            SELECT * FROM (
                SELECT e.event_id AS "EventId", 'ticket'::text AS "Kind", e.ticket_id AS "TicketId",
                    e.action AS "Action", e.actor_name AS "ActorName",
                    CASE e.action
                        WHEN 'SourceUploaded' THEN 'Official source document uploaded'
                        WHEN 'Assigned' THEN 'Workflow task assigned'
                        WHEN 'Claimed' THEN 'Workflow task claimed'
                        WHEN 'Submitted' THEN 'Work package submitted for review'
                        WHEN 'Approved' THEN 'Work package approved'
                        WHEN 'Rejected' THEN 'Work package returned with comments'
                        WHEN 'Discussion' THEN 'New clarification message posted'
                        ELSE initcap(regexp_replace(e.action, '([a-z])([A-Z])', '\1 \2', 'g'))
                    END AS "TitleEn",
                    CASE e.action
                        WHEN 'SourceUploaded' THEN 'تم رفع مستند رسمي جديد'
                        WHEN 'Assigned' THEN 'تم إسناد مهمة عمل'
                        WHEN 'Claimed' THEN 'تم استلام مهمة عمل'
                        WHEN 'Submitted' THEN 'تم إرسال حزمة العمل للمراجعة'
                        WHEN 'Approved' THEN 'تم اعتماد حزمة العمل'
                        WHEN 'Rejected' THEN 'تم رفض أو إرجاع حزمة العمل'
                        WHEN 'Discussion' THEN 'تم إضافة رسالة استفسار جديدة'
                        ELSE 'تحديث في سير العمل'
                    END AS "TitleAr",
                    '/workspace/planning?ticket=' || e.ticket_id AS "TargetPath",
                    (SELECT tf.feature_id FROM operations.ticket_features tf WHERE tf.ticket_id=e.ticket_id ORDER BY tf.feature_id LIMIT 1) AS "FeatureId",
                    e.happened_at AS "HappenedAt", n.read_at AS "ReadAt"
                FROM operations.notifications n JOIN operations.events e USING (event_id)
                WHERE n.recipient_id={Actor} AND operations.can_open(e.ticket_id,{Actor})
                UNION ALL
                SELECT a.notification_id AS "EventId", 'activity'::text AS "Kind", NULL::uuid AS "TicketId",
                    a.action_type AS "Action", a.actor_name AS "ActorName",
                    a.title_en AS "TitleEn", a.title_ar AS "TitleAr",
                    CASE
                        WHEN a.action_type IN ('review_approved','review_rejected')
                             AND starts_with(a.target_path,'/workspace/editor?draft=')
                            THEN replace(a.target_path,'/workspace/editor?draft=','/workspace/review?request=')
                        WHEN a.action_type='planning_source_uploaded' AND starts_with(a.target_path,'/workspace/review?ticket=')
                            THEN replace(a.target_path,'/workspace/review?ticket=','/workspace/planning?ticket=')
                        WHEN a.action_type IN ('removal_requested','document_removal_requested')
                             AND NOT coalesce(a.target_path,'') LIKE '/workspace/admin?tab=removals%'
                            THEN '/workspace/admin?tab=removals'
                        WHEN a.action_type='direct_message' AND a.actor_id IS NOT NULL
                            THEN '/workspace/messages?user=' || a.actor_id
                        WHEN a.action_type='document_uploaded' AND a.feature_id IS NOT NULL
                            THEN '/workspace/office?feature=' || a.feature_id || '&tab=documents'
                        WHEN a.feature_id IS NOT NULL AND coalesce(a.target_path,'/workspace') LIKE '/workspace?%'
                            THEN replace(a.target_path,'/workspace?','/workspace/office?')
                        WHEN a.feature_id IS NOT NULL AND coalesce(a.target_path,'/workspace')='/workspace'
                            THEN '/workspace/office?feature=' || a.feature_id
                        ELSE a.target_path
                    END AS "TargetPath", a.feature_id AS "FeatureId",
                    a.created_at AS "HappenedAt", a.read_at AS "ReadAt"
                FROM operations.activity_notifications a
                WHERE a.recipient_id={Actor}
            ) combined
            ORDER BY "HappenedAt" DESC, "EventId" DESC
            LIMIT 40
            """).ToListAsync(token);
    }

    [HttpPost("{id:long:min(1)}/read")]
    public async Task<IActionResult> Read(long id, [FromQuery] string? kind = null, CancellationToken token = default)
    {
        if (kind == "activity")
        {
            var updated = await database.Database.ExecuteSqlAsync($"""
                UPDATE operations.activity_notifications
                SET read_at = COALESCE(read_at, clock_timestamp())
                WHERE notification_id = {id} AND recipient_id = {Actor}
                """, token);
            return updated == 1 ? NoContent() : NotFound();
        }

        return await database.Database.ExecuteSqlAsync($"""
            UPDATE operations.notifications n SET read_at=COALESCE(n.read_at,clock_timestamp())
            FROM operations.events e WHERE n.event_id={id} AND e.event_id=n.event_id
                AND n.recipient_id={Actor} AND operations.can_open(e.ticket_id,{Actor})
            """, token) == 1 ? NoContent() : NotFound();
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> ReadAll(CancellationToken token)
    {
        await database.Database.ExecuteSqlAsync($"""
            UPDATE operations.notifications n SET read_at=COALESCE(n.read_at,clock_timestamp())
            FROM operations.events e
            WHERE n.event_id=e.event_id AND n.recipient_id={Actor} AND n.read_at IS NULL
              AND operations.can_open(e.ticket_id,{Actor})
            """, token);

        var hasActivityTable = await database.Database.SqlQuery<bool>($"""
            SELECT to_regclass('operations.activity_notifications') IS NOT NULL AS "Value"
            """).SingleAsync(token);
        if (hasActivityTable)
        {
            await database.Database.ExecuteSqlAsync($"""
                UPDATE operations.activity_notifications
                SET read_at = COALESCE(read_at, clock_timestamp())
                WHERE recipient_id = {Actor} AND read_at IS NULL
                """, token);
        }
        return NoContent();
    }
}

public sealed record ActivityEventInput(
    Guid ActorId,
    string ActionType,
    string TitleEn,
    string TitleAr,
    string? TargetPath = null,
    string? LayerId = null,
    Guid? ScopeId = null,
    Guid? FeatureId = null,
    Guid? TargetUserId = null,
    string? RequiredAction = null);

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
            if (users.Count > 0)
                await hub.Clients.Users(users.Select(user => user.ToString()).ToArray()).SendAsync("Changed", deadline.Token);
        }
        catch (Exception failure)
        {
            logger.LogWarning("Could not signal a committed work event ({ErrorType}).", failure.GetType().Name);
        }
    }

    public async Task NotifyActivityAsync(ActivityEventInput input)
    {
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var token = deadline.Token;
            var actorName = await database.Database.SqlQuery<string?>($"""
                SELECT "UserName" AS "Value" FROM auth.users WHERE "Id"={input.ActorId}
                """).SingleOrDefaultAsync(token) ?? "system";

            var recipients = new List<Guid>();
            if (input.TargetUserId is Guid directUser && directUser != input.ActorId)
            {
                recipients.Add(directUser);
            }
            else if (input.FeatureId is Guid fid)
            {
                recipients = await database.Database.SqlQuery<Guid>($"""
                    SELECT DISTINCT g.user_id AS "Value"
                    FROM gis.feature_registry f
                    JOIN auth.feature_scopes fs USING (feature_id)
                    JOIN auth.effective_grants g ON g.layer_id=f.layer_id AND g.scope_id=fs.scope_id
                    WHERE f.feature_id={fid} AND g.user_id<>{input.ActorId}
                      AND g.action = COALESCE({input.RequiredAction}::text, 'View')
                    """).ToListAsync(token);
            }
            else if (!string.IsNullOrEmpty(input.LayerId) && input.ScopeId is Guid sid)
            {
                recipients = await database.Database.SqlQuery<Guid>($"""
                    SELECT DISTINCT g.user_id AS "Value"
                    FROM auth.effective_grants g
                    WHERE g.layer_id={input.LayerId} AND g.scope_id={sid} AND g.user_id<>{input.ActorId}
                      AND g.action = COALESCE({input.RequiredAction}::text, 'View')
                    """).ToListAsync(token);
            }
            else if (!string.IsNullOrEmpty(input.RequiredAction))
            {
                recipients = await database.Database.SqlQuery<Guid>($"""
                    SELECT DISTINCT g.user_id AS "Value"
                    FROM auth.effective_grants g
                    WHERE g.user_id<>{input.ActorId}
                      AND g.action = {input.RequiredAction}
                    """).ToListAsync(token);
            }

            if (recipients.Count == 0) return;

            var hasActivityTable = await database.Database.SqlQuery<bool>($"""
                SELECT to_regclass('operations.activity_notifications') IS NOT NULL AS "Value"
                """).SingleAsync(token);

            if (hasActivityTable)
            {
                var ids = recipients.Distinct().ToArray();
                await database.Database.ExecuteSqlAsync($"""
                    INSERT INTO operations.activity_notifications
                        (recipient_id, actor_id, actor_name, action_type, title_en, title_ar, target_path, layer_id, scope_id, feature_id)
                    SELECT recipient, {input.ActorId}, {actorName}, {input.ActionType}, {input.TitleEn}, {input.TitleAr},
                        {input.TargetPath}, {input.LayerId}, {input.ScopeId}, {input.FeatureId}
                    FROM unnest({ids}::uuid[]) AS recipient
                    """, token);
            }

            await hub.Clients.Users(recipients.Distinct().Select(u => u.ToString()).ToArray())
                .SendAsync("Activity", new
                {
                    action = input.ActionType,
                    actorName,
                    titleEn = input.TitleEn,
                    titleAr = input.TitleAr,
                    targetPath = input.TargetPath,
                    featureId = input.FeatureId,
                }, token);
        }
        catch (Exception failure)
        {
            logger.LogWarning("Could not broadcast workflow activity notification ({ErrorType}).", failure.GetType().Name);
        }
    }

    public async Task MapUpdatedAsync(Guid? scopeId = null, string? layerId = null, Guid? featureId = null)
    {
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await hub.Clients.All.SendAsync("MapUpdated", new { scopeId, layerId, featureId }, deadline.Token);
        }
        catch (Exception failure)
        {
            logger.LogWarning("Could not broadcast map update event ({ErrorType}).", failure.GetType().Name);
        }
    }
}
