using System.Text.Json;
using ACUD.Data;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Assistant.Tools.Implementations;

internal sealed class DocumentTextWorker(IServiceScopeFactory scopes, IHttpClientFactory clients,
    ILogger<DocumentTextWorker> logger) : BackgroundService
{
    private const int MaxBytes = 16 * 1024 * 1024;

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        using var reader = clients.CreateClient("shapefile-reader");

        while (!token.IsCancellationRequested)
        {
            var processed = false;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                processed = await ProcessAsync(scope.ServiceProvider.GetRequiredService<ACUDDbContext>(), reader, token);
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                logger.LogWarning("Document indexing will retry after {ErrorType}.", error.GetType().Name);
            }
            await Task.Delay(processed ? TimeSpan.FromMilliseconds(250) : TimeSpan.FromSeconds(8), token);
        }
    }

    private async Task<bool> ProcessAsync(ACUDDbContext db, HttpClient reader, CancellationToken token)
    {
        var lease = Guid.NewGuid();
        var jobs = await db.Database.SqlQuery<Job>($"""
            WITH pending AS (
                SELECT document_id,version_no FROM docs.document_text_jobs
                WHERE status='pending' AND available_at<=clock_timestamp()
                ORDER BY available_at,document_id,version_no LIMIT 1 FOR UPDATE SKIP LOCKED
            ), claimed AS (
                UPDATE docs.document_text_jobs j SET lease={lease},available_at=clock_timestamp()+interval '5 minutes'
                FROM pending p WHERE j.document_id=p.document_id AND j.version_no=p.version_no
                RETURNING j.document_id,j.version_no
            )
            SELECT v.document_id AS "DocumentId",v.version_no AS "VersionNo",v.original_filename AS "Filename",
                   CASE WHEN v.size_bytes<={MaxBytes} THEN v.content ELSE NULL END AS "Content"
            FROM claimed c JOIN docs.document_versions v USING (document_id,version_no)
            """).ToListAsync(token);
        if (jobs is not [var job]) return false;

        var result = job.Content is { Length: > 0 } data
            ? await DocumentTextExtractor.ExtractAsync(reader, job.Filename, data, token)
            : new DocumentTextExtractor.Result([]);
        var pages = JsonSerializer.Serialize(result.Pages.Select(page => new { page = page.Number, label = page.Label, text = page.Text }));
        if (result.Pages.Length == 0 && !result.Retryable)
            logger.LogWarning("Document {DocumentId} version {VersionNo} has no indexable text.", job.DocumentId, job.VersionNo);

        await db.Database.ExecuteSqlAsync($"""
            WITH decoded AS MATERIALIZED (
                SELECT item FROM jsonb_array_elements({pages}::jsonb) AS item
                WHERE nullif(btrim(item->>'text'),'') IS NOT NULL
            ), finished AS (
                UPDATE docs.document_text_jobs SET lease=NULL,
                    status=CASE WHEN EXISTS (SELECT FROM decoded) THEN 'indexed'
                        WHEN {result.Retryable} THEN 'pending'
                        WHEN EXISTS (SELECT FROM docs.document_text_index i WHERE i.document_id={job.DocumentId}
                            AND i.version_no={job.VersionNo}) THEN 'indexed' ELSE 'unreadable' END,
                    available_at=clock_timestamp()+interval '5 minutes'
                WHERE document_id={job.DocumentId} AND version_no={job.VersionNo} AND lease={lease}
                RETURNING document_id,version_no
            ), removed AS (
                DELETE FROM docs.document_text_index i USING finished f
                WHERE i.document_id=f.document_id AND i.version_no=f.version_no
                    AND EXISTS (SELECT FROM decoded)
                    AND NOT EXISTS (SELECT FROM decoded d WHERE (d.item->>'page')::int=i.page_number)
            )
            INSERT INTO docs.document_text_index(document_id,version_no,page_number,page_label,extracted_text)
            SELECT f.document_id,f.version_no,(d.item->>'page')::int,d.item->>'label',d.item->>'text'
            FROM finished f CROSS JOIN decoded d
            ON CONFLICT (document_id,version_no,page_number)
            DO UPDATE SET page_label=EXCLUDED.page_label,extracted_text=EXCLUDED.extracted_text
            """, token);
        return true;
    }

    private sealed record Job(Guid DocumentId, int VersionNo, string Filename, byte[]? Content);
}
