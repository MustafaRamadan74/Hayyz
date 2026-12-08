using System.Security.Cryptography;
using Amazon.Runtime;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api;

public sealed class FileMirrorWorker(IServiceScopeFactory scopes, IConfiguration configuration, ObjectMirror objects,
    ILogger<FileMirrorWorker> logger) : BackgroundService
{
    private readonly Dictionary<string, MirrorRoot> roots = configuration.GetSection("ACUD:Storage:FileRoots")
        .GetChildren().ToDictionary(root => root.Key, root => new MirrorRoot(
            Path.GetFullPath(root["Path"] ?? throw new InvalidOperationException("Configure the storage mount path.")),
            root["Identity"] ?? throw new InvalidOperationException("Configure the storage root identity.")));

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        if (roots.Count == 0 && !objects.RootIds.Any()) return;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var database = scope.ServiceProvider.GetRequiredService<ACUDDbContext>();
                for (var i = 0; i < 10 && await ProcessAsync(database, token); i++) { }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                logger.LogWarning("The file mirror could not process its queue ({ErrorType}).", error.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(token));
    }

    private async Task<bool> ProcessAsync(ACUDDbContext database, CancellationToken token)
    {
        var leaseToken = Guid.NewGuid();
        var rootIds = roots.Keys.ToArray();
        var objectIds = objects.RootIds.ToArray();
        var leased = await database.Database.SqlQuery<MirrorJob>($"""
            WITH next_job AS (
                SELECT c.document_id,c.version_no,c.root_id
                FROM docs.share_copies c JOIN docs.mirror_roots r USING (root_id)
                WHERE ((c.root_id=ANY({rootIds}) AND r.storage_mode='FileSystem')
                    OR (c.root_id=ANY({objectIds}) AND r.storage_mode='ObjectStorage'))
                    AND operations.version_available(c.document_id,c.version_no)
                    AND (c.lease_until IS NULL OR c.lease_until < clock_timestamp())
                    AND ((c.status IN ('Pending','Retrying') AND c.next_attempt_at<=clock_timestamp())
                        OR (c.status='Verified' AND c.last_checked_at<clock_timestamp()-interval '15 minutes'))
                ORDER BY c.next_attempt_at,c.root_id,c.relative_path LIMIT 1 FOR UPDATE OF c SKIP LOCKED
            ), leased AS (
                UPDATE docs.share_copies c SET lease_token={leaseToken},lease_until=clock_timestamp()+interval '2 minutes',
                    attempts=CASE WHEN c.status='Verified' THEN c.attempts ELSE c.attempts+1 END
                FROM next_job n WHERE (c.document_id,c.version_no,c.root_id)=(n.document_id,n.version_no,n.root_id)
                RETURNING c.document_id,c.version_no,c.root_id,c.relative_path,c.attempts,c.status
            )
            SELECT job.document_id AS "DocumentId",job.version_no AS "VersionNo",job.root_id AS "RootId",
                job.relative_path AS "RelativePath",job.attempts AS "Attempts",job.status AS "Status",
                v.sha256 AS "Hash",v.size_bytes AS "Size",v.content AS "Content"
            FROM leased job JOIN docs.document_versions v USING (document_id,version_no)
            """).ToListAsync(token);
        var job = leased.SingleOrDefault();
        if (job is null) return false;

        string status;
        string? error;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(95));
        try
        {
            status = roots.TryGetValue(job.RootId, out var fileRoot)
                ? await MirrorAsync(fileRoot, job, deadline.Token)
                : await objects.CopyAsync(job.RootId, job.RelativePath, job.Content, job.Hash,
                    job.Status == "Verified", deadline.Token);
            error = status == "Verified" ? null : status;
        }
        catch (Exception failure) when (!token.IsCancellationRequested
            && failure is IOException or UnauthorizedAccessException or OperationCanceledException or AmazonServiceException)
        {
            status = job.Status == "Verified" || job.Attempts >= 12 ? "NeedsAttention" : "Retrying";
            error = failure switch
            {
                MirrorUnavailableException => "RootIdentityUnavailable",
                UnauthorizedAccessException => "DestinationAccessDenied",
                OperationCanceledException => "DestinationTimedOut",
                _ => "DestinationUnavailable"
            };
        }
        var retryDelay = TimeSpan.FromSeconds(Math.Min(300, 3 * Math.Pow(2, Math.Min(job.Attempts, 7))));
        await database.Database.ExecuteSqlAsync($"""
            UPDATE docs.share_copies SET status={status},last_error={error},last_checked_at=clock_timestamp(),
                verified_at=CASE WHEN {status}='Verified' THEN clock_timestamp() ELSE verified_at END,
                verified_hash=CASE WHEN {status}='Verified' THEN {job.Hash} ELSE verified_hash END,
                lease_until=NULL,lease_token=NULL,next_attempt_at=clock_timestamp()+{retryDelay}
            WHERE document_id={job.DocumentId} AND version_no={job.VersionNo} AND root_id={job.RootId}
                AND lease_token={leaseToken}
            """, token);
        return true;
    }

    private static async Task<string> MirrorAsync(MirrorRoot root, MirrorJob job, CancellationToken token)
    {
        await RequireRootAsync(root, token);
        var segments = job.RelativePath.Split('/');
        if (segments.Length != 4 || segments.Any(segment => segment.Length == 0 ||
            segment is "." or ".." || segment.Contains('\\') || segment.Contains(':')))
            throw new IOException("The planned destination is invalid.");

        var directory = root.Path;
        foreach (var segment in segments[..^1])
        {
            directory = Path.Combine(directory, segment);
            if (job.Status == "Verified" && !Directory.Exists(directory)) return "Missing";
            Directory.CreateDirectory(directory);
            RequireRegularPath(directory);
        }
        var destination = Path.Combine(directory, segments[^1]);
        if (File.Exists(destination))
            return await MatchesAsync(destination, job, token) ? "Verified" : job.Status == "Verified" ? "Changed" : "Conflict";
        if (job.Status == "Verified") return "Missing";

        var temporary = Path.Combine(directory, $".acud-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 65536, FileOptions.Asynchronous))
            {
                await output.WriteAsync(job.Content, token);
                await output.FlushAsync(token);
                output.Flush(flushToDisk: true);
            }
            if (!await MatchesAsync(temporary, job, token))
                throw new IOException("The temporary mirror failed verification.");
            await RequireRootAsync(root, token);
            try { File.Move(temporary, destination, overwrite: false); }
            catch (IOException) when (File.Exists(destination)) { }
            return await MatchesAsync(destination, job, token) ? "Verified" : "Conflict";
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static async Task RequireRootAsync(MirrorRoot root, CancellationToken token)
    {
        var marker = Path.Combine(root.Path, ".acud-root");
        if (!File.Exists(marker)) throw new MirrorUnavailableException();
        RequireRegularPath(marker);
        await using var stream = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.Read, 512, useAsync: true);
        if (stream.Length > 256) throw new MirrorUnavailableException();
        using var reader = new StreamReader(stream);
        if ((await reader.ReadToEndAsync(token)).Trim() != root.Identity)
            throw new MirrorUnavailableException();
    }

    private static async Task<bool> MatchesAsync(string path, MirrorJob job, CancellationToken token)
    {
        RequireRegularPath(path);
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return input.Length == job.Size && CryptographicOperations.FixedTimeEquals(
            await SHA256.HashDataAsync(input, token), job.Hash);
    }

    private static void RequireRegularPath(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new UnauthorizedAccessException("Storage links cannot be used as mirror destinations.");
    }

    private sealed record MirrorRoot(string Path, string Identity);
    private sealed record MirrorJob(Guid DocumentId, int VersionNo, string RootId, string RelativePath,
        int Attempts, string Status, byte[] Hash, int Size, byte[] Content);
    private sealed class MirrorUnavailableException : IOException;
}
