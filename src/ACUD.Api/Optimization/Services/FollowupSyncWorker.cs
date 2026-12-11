using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Optimization.Services;

/// <summary>
/// Background automation worker (Section 6.3):
/// Periodically inspects open / in_progress parcel_followups against gis.cp_parcel licensing/violation status
/// and accepted official documents, automatically transitioning compliant parcels to 'resolved' (Green).
/// </summary>
public sealed class FollowupSyncWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<FollowupSyncWorker> logger) : BackgroundService
{
    public async Task<int> SyncOnceAsync(CancellationToken token)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ACUDDbContext>();

        var resolvedCount = await db.Database.ExecuteSqlAsync($"""
            UPDATE operations.parcel_followups pf
            SET status = 'resolved',
                notes = coalesce(nullif(btrim(pf.notes), '') || ' · ', '') ||
                        'Auto-resolved cleanly upon verified license issuance & compliant documentation.',
                updated_at = clock_timestamp()
            FROM catalog.feature_read p
            JOIN gis.feature_registry r ON r.feature_id = p.feature_id
            WHERE pf.feature_id = p.feature_id
              AND pf.status IN ('open', 'in_progress')
              AND NOT r.archived
              AND p.layer_id = 'cp_parcel'
              AND pf.action_type = 'track'
              AND coalesce((p.attributes->>'violation_status')::int, 0) = 0
              AND coalesce((p.attributes->>'license_status')::int, 0) IN (1, 3)
              AND (
                  EXISTS (SELECT 1 FROM docs.feature_documents fd WHERE fd.feature_id = p.feature_id)
                  OR EXISTS (SELECT 1 FROM operations.ticket_features tf JOIN operations.accepted_sources a USING (ticket_id)
                             WHERE tf.feature_id = p.feature_id)
              )
            """, token);

        if (resolvedCount > 0)
            logger.LogInformation("FollowupSyncWorker automatically resolved {Count} compliant parcel followup(s).", resolvedCount);

        return resolvedCount;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Delay slightly after startup so migrations run first
        await Task.Delay(TimeSpan.FromSeconds(8), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SyncOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "FollowupSyncWorker background cycle encountered an error.");
            }

            await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken);
        }
    }
}
