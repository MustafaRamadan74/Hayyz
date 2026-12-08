using System.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Data;

/// <summary>
/// Owns the database transaction around an approved request. The publication handler
/// applies its business changes through the supplied context within that transaction.
/// </summary>
public sealed class ReviewPublication(ACUDDbContext database)
{
    public async Task<bool> PublishAsync(
        Guid requestId,
        Guid reviewerId,
        Func<ACUDDbContext, Guid, CancellationToken, Task> applyBusinessChanges,
        CancellationToken cancellationToken = default,
        string? decisionReason = null)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        try
        {
            var gate = await database.Database.SqlQuery<string>(
                    $"""SELECT review.lock_publication({requestId}, {reviewerId}) AS "Value" """)
                .SingleAsync(cancellationToken);
            if (gate == "already_approved")
            {
                await transaction.CommitAsync(cancellationToken);
                return false;
            }

            await database.Database.ExecuteSqlAsync($"SELECT operations.archive_review_sources({requestId})", cancellationToken);
            await applyBusinessChanges(database, requestId, cancellationToken);
            await database.SaveChangesAsync(cancellationToken);
            await database.Database.ExecuteSqlAsync($"""
                UPDATE gis.feature_registry AS f
                SET version = f.version + 1,
                    archived = f.archived OR item.operation = 'archive'
                FROM review.change_items AS item
                WHERE item.request_id = {requestId} AND item.feature_id = f.feature_id
                """, cancellationToken);
            await database.Database.ExecuteSqlAsync($"""
                UPDATE review.change_requests
                SET status = 'approved', reviewer_id = {reviewerId}, decided_at = clock_timestamp(), decision_reason = {decisionReason}
                WHERE request_id = {requestId}
                """, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch
        {
            database.ChangeTracker.Clear();
            throw;
        }
    }
}
