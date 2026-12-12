using System.Net;
using System.Net.Http.Json;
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
        if (reader.BaseAddress is null) return;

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

    private static async Task<bool> ProcessAsync(ACUDDbContext db, HttpClient reader, CancellationToken token)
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

        var pages = "[]";
        if (job.Content is { Length: > 0 } data)
        {
            using var body = new ByteArrayContent(data);
            using var response = await reader.PostAsync("/extract-text?filename=" + Uri.EscapeDataString(job.Filename), body, token);
            if (response.IsSuccessStatusCode)
            {
                var result = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: token);
                pages = result.GetProperty("pages").GetRawText();
            }
            else if (response.StatusCode is not (HttpStatusCode.UnprocessableEntity or HttpStatusCode.RequestEntityTooLarge))
            {
                return false;
            }
        }

        await db.Database.ExecuteSqlAsync($"""
            WITH decoded AS MATERIALIZED (
                SELECT item FROM jsonb_array_elements({pages}::jsonb) AS item
                WHERE nullif(btrim(item->>'text'),'') IS NOT NULL
            ), finished AS (
                UPDATE docs.document_text_jobs SET lease=NULL,
                    status=CASE WHEN EXISTS (SELECT FROM decoded) THEN 'indexed' ELSE 'unreadable' END
                WHERE document_id={job.DocumentId} AND version_no={job.VersionNo} AND lease={lease}
                RETURNING document_id,version_no
            )
            INSERT INTO docs.document_text_index(document_id,version_no,page_number,page_label,extracted_text)
            SELECT f.document_id,f.version_no,(d.item->>'page')::int,d.item->>'label',d.item->>'text'
            FROM finished f CROSS JOIN decoded d ON CONFLICT DO NOTHING
            """, token);
        return true;
    }

    private sealed record Job(Guid DocumentId, int VersionNo, string Filename, byte[]? Content);
}
