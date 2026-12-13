using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Data;

public sealed record ChatPerson(Guid UserId, string UserName);
public sealed record ChatThread(Guid ConversationId, Guid UserId, string UserName, bool Active, long Unread,
    DateTimeOffset? Latest);
public sealed record ChatMessage(Guid MessageId, long Position, Guid SenderId, string Body, DateTimeOffset SentAt,
    Guid? ReplyToId, string? ReplyBody, JsonElement Attachments, bool HasFeatureDocument, Guid? FeatureId, string? ParcelCode);
public sealed record ChatFeatureLink(Guid FeatureId, Guid DocumentId, int VersionNo);
public sealed record ChatReceipt(Guid ConversationId, Guid MessageId, Guid ClientMessageId, bool Created);

public sealed class DirectMessages(ACUDDbContext db, DocumentStore documents)
{
    public Task<List<ChatPerson>> PeopleAsync(Guid actor, string query, int page, CancellationToken token) =>
        db.Database.SqlQuery<ChatPerson>($"""
            SELECT "Id" AS "UserId", "UserName" AS "UserName" FROM auth.users
            WHERE "IsActive" AND "Id"<>{actor} AND strpos(lower("UserName"),lower({query}))>0
            ORDER BY "UserName","Id" LIMIT 30 OFFSET {(page-1)*30}
            """).ToListAsync(token);

    public Task<List<ChatThread>> InboxAsync(Guid actor, CancellationToken token) =>
        db.Database.SqlQuery<ChatThread>($"""
            SELECT p.conversation_id AS "ConversationId", u."Id" AS "UserId", u."UserName" AS "UserName",
                u."IsActive" AS "Active", summary.unread AS "Unread", summary.latest AS "Latest"
            FROM chat.direct_pairs p JOIN chat.members m USING (conversation_id)
            JOIN auth.users u ON u."Id"=CASE WHEN p.first_user={actor} THEN p.second_user ELSE p.first_user END
            CROSS JOIN LATERAL (
                SELECT count(*) FILTER (WHERE s.sender_id<>{actor} AND s.position>m.read_position) AS unread,
                    max(s.sent_at) AS latest FROM chat.messages s WHERE s.conversation_id=p.conversation_id
            ) summary
            WHERE m.user_id={actor} AND {actor} IN (p.first_user,p.second_user)
            ORDER BY summary.latest DESC NULLS LAST,p.conversation_id
            """).ToListAsync(token);

    public Task<bool> ContainsAsync(Guid conversation, Guid actor, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM chat.direct_pairs WHERE conversation_id={conversation}
                AND {actor} IN (first_user,second_user)) AS "Value"
            """).SingleAsync(token);

    public Task<List<ChatMessage>> HistoryAsync(Guid conversation, Guid actor, long after, long before,
        CancellationToken token) =>
        db.Database.SqlQuery<ChatMessage>($"""
            SELECT m.message_id AS "MessageId", m.position AS "Position", m.sender_id AS "SenderId",
                m.body AS "Body", m.sent_at AS "SentAt", m.reply_to_message_id AS "ReplyToId",
                left(r.body,200) AS "ReplyBody", attachments.data AS "Attachments",
                (f.message_id IS NOT NULL) AS "HasFeatureDocument", parcel.feature_id AS "FeatureId",
                parcel.label AS "ParcelCode"
            FROM chat.messages m JOIN chat.direct_pairs p USING (conversation_id)
            LEFT JOIN chat.messages r ON r.message_id=m.reply_to_message_id
            LEFT JOIN chat.feature_links f ON f.message_id=m.message_id
            LEFT JOIN catalog.feature_read parcel ON parcel.feature_id=f.feature_id
                AND docs.feature_has_grant(f.feature_id, {actor}, 'View')
                AND docs.can_open_feature_version(f.feature_id,f.document_id,f.version_no,{actor})
            CROSS JOIN LATERAL (
                SELECT coalesce(jsonb_agg(jsonb_build_object('documentId',v.document_id,
                    'name',v.original_filename,'size',v.size_bytes) ORDER BY v.document_id),'[]'::jsonb) AS data
                FROM chat.message_document_versions v WHERE v.message_id=m.message_id AND v.version_no=1
            ) attachments
            WHERE m.conversation_id={conversation} AND {actor} IN (p.first_user,p.second_user)
                AND m.position>{after} AND ({before}=0 OR m.position<{before})
            ORDER BY CASE WHEN {after}>0 THEN m.position END,m.position DESC LIMIT 60
            """).ToListAsync(token);

    public Task MarkAsync(Guid conversation, Guid actor, long position, CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"""
            UPDATE chat.members m SET read_position=greatest(m.read_position,{position})
            FROM chat.direct_pairs p, chat.messages s
            WHERE m.conversation_id={conversation} AND m.user_id={actor} AND p.conversation_id=m.conversation_id
                AND {actor} IN (p.first_user,p.second_user)
                AND s.conversation_id=p.conversation_id AND s.position={position}
            """, token);

    public async Task<ChatReceipt> SendAsync(Guid actor, Guid recipient, Guid key, string body, Guid? reply,
        IReadOnlyList<DocumentUpload> files, ChatFeatureLink? link, CancellationToken token)
    {
        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            recipient, body, reply, link,
            files = files.Select(file => new { file.OriginalFilename, file.ContentType, hash = SHA256.HashData(file.Content) })
        })));
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await LockAsync($"chat-request:{actor:D}:{key:D}", token);
        var existing = await db.Database.SqlQuery<Existing>($"""
            SELECT conversation_id AS "ConversationId",message_id AS "MessageId",request_digest AS "Digest"
            FROM chat.messages WHERE sender_id={actor} AND client_message_id={key}
            """).SingleOrDefaultAsync(token);
        if (existing is not null)
        {
            if (existing.Digest != digest) throw new UploadKeyConflictException();
            return new ChatReceipt(existing.ConversationId, existing.MessageId, key, false);
        }

        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM auth.users WHERE "Id"={recipient} AND "IsActive") AS "Value"
            """).SingleAsync(token)) throw new KeyNotFoundException();

        var pair = new[] { actor.ToString("D"), recipient.ToString("D") }.Order(StringComparer.Ordinal).ToArray();
        await LockAsync($"chat-pair:{pair[0]}:{pair[1]}", token);
        var conversation = await db.Database.SqlQuery<Guid?>($"""
            SELECT conversation_id AS "Value" FROM chat.direct_pairs
            WHERE first_user=least({actor},{recipient}) AND second_user=greatest({actor},{recipient})
            """).SingleOrDefaultAsync(token);
        if (conversation is null)
        {
            conversation = Guid.NewGuid();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO chat.conversations (conversation_id,created_by) VALUES ({conversation},{actor});
                INSERT INTO chat.members (conversation_id,user_id) VALUES ({conversation},{actor}),({conversation},{recipient});
                INSERT INTO chat.direct_pairs VALUES ({conversation},least({actor},{recipient}),greatest({actor},{recipient}));
                """, token);
        }

        if (reply is Guid replyId && !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM chat.messages WHERE conversation_id={conversation} AND message_id={replyId}) AS "Value"
            """).SingleAsync(token)) throw new KeyNotFoundException();
        if (link is not null && await documents.ReadMetadataAsync(link.FeatureId, link.DocumentId, link.VersionNo,
            actor, token) is null) throw new KeyNotFoundException();

        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO chat.messages (message_id,conversation_id,sender_id,client_message_id,body,reply_to_message_id,request_digest)
            VALUES ({id},{conversation},{actor},{key},{body},{reply},{digest})
            """, token);
        foreach (var file in files)
            await documents.AddMessageDocumentAsync(id, actor, file.OriginalFilename, file, token);
        if (link is not null)
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO chat.feature_links VALUES ({id},{link.FeatureId},{link.DocumentId},{link.VersionNo})
                """, token);
        await tx.CommitAsync(token);
        return new ChatReceipt(conversation.Value, id, key, true);
    }

    public Task<DocumentContent?> DownloadAsync(Guid message, Guid document, Guid actor, CancellationToken token) =>
        db.Database.SqlQuery<DocumentContent>($"""
            SELECT v.original_filename AS "OriginalFilename",v.content_type AS "ContentType",v.content AS "Content"
            FROM chat.message_documents a JOIN chat.messages m USING (message_id)
            JOIN chat.direct_pairs p USING (conversation_id) JOIN docs.document_versions v USING (document_id)
            WHERE a.message_id={message} AND a.document_id={document} AND v.version_no=1
                AND {actor} IN (p.first_user,p.second_user)
            """).SingleOrDefaultAsync(token);

    public Task<string?> SenderNameAsync(Guid actor, CancellationToken token) =>
        db.Database.SqlQuery<string?>($"""
            SELECT "UserName" AS "Value" FROM auth.users WHERE "Id" = {actor}
            """).SingleOrDefaultAsync(token);

    public async Task<DocumentContent?> DownloadOriginalAsync(Guid message, Guid actor, CancellationToken token) =>
        await db.Database.SqlQuery<DocumentContent>($"""
            SELECT v.original_filename AS "OriginalFilename", v.content_type AS "ContentType", v.content AS "Content"
            FROM chat.feature_links f
            JOIN chat.messages m USING (message_id)
            JOIN chat.direct_pairs p USING (conversation_id)
            JOIN docs.document_versions v ON v.document_id = f.document_id AND v.version_no = f.version_no
            JOIN gis.feature_registry fr ON fr.feature_id = f.feature_id
            WHERE f.message_id = {message}
              AND {actor} IN (p.first_user, p.second_user)
              AND v.content IS NOT NULL
              AND NOT fr.archived
              AND docs.feature_has_grant(f.feature_id,{actor},'View')
              AND docs.can_open_feature_version(f.feature_id,f.document_id,f.version_no,{actor})
              AND NOT EXISTS (
                  SELECT 1 FROM operations.document_archive_entries ae
                  WHERE ae.document_id = f.document_id AND ae.version_no = f.version_no AND ae.restored_at IS NULL
              )
            """).SingleOrDefaultAsync(token);

    private Task LockAsync(string key, CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key},0))", token);

    private sealed record Existing(Guid ConversationId, Guid MessageId, string? Digest);
}
