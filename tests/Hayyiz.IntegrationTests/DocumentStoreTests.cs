using System.Security.Cryptography;
using Hayyiz.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Hayyiz.IntegrationTests;

[Collection("Review database")]
public sealed class DocumentStoreTests
{
    [ReviewDatabaseFact]
    public async Task StoresOriginalBytesAndSerializesConcurrentUploads()
    {
        var connection = Environment.GetEnvironmentVariable("HAYYIZ_REVIEW_TEST_CONNECTION")!;
        Assert.StartsWith("hayyiz_review_test_", new NpgsqlConnectionStringBuilder(connection).Database);
        var options = new DbContextOptionsBuilder<HayyizDbContext>()
            .UseNpgsql(connection, p => p.UseNetTopologySuite()).Options;
        await using var db = new HayyizDbContext(options);
        var owner = Guid.NewGuid();
        var participant = Guid.NewGuid();
        var outsider = Guid.NewGuid();
        var scope = Guid.NewGuid();
        var conversation = Guid.NewGuid();
        var message = Guid.NewGuid();
        var marker = Guid.NewGuid().ToString("N");

        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO auth.users ("Id","IsActive","EmailConfirmed","PhoneNumberConfirmed",
                    "TwoFactorEnabled","LockoutEnabled","AccessFailedCount") VALUES
                    ({owner},true,false,false,false,false,0), ({participant},true,false,false,false,false,0),
                    ({outsider},true,false,false,false,false,0);
                SELECT set_config('hayyiz.actor_id', {owner.ToString()}, true);
                INSERT INTO auth.user_roles ("UserId","RoleId")
                    SELECT {owner},"Id" FROM auth.roles WHERE "NormalizedName"='ADMINISTRATIVE OFFICER';
                INSERT INTO auth.scopes VALUES ({scope}, {marker}, 'Attachment test');
                INSERT INTO gis.cp_parcel (parcel_number) VALUES ({marker});
                INSERT INTO auth.feature_scopes (feature_id, scope_id)
                    SELECT feature_id, {scope} FROM gis.cp_parcel WHERE parcel_number={marker};
                INSERT INTO auth.access_grants (user_id,layer_id,scope_id,action,granted_by)
                    VALUES ({owner},'cp_parcel',{scope},'View',{owner}),
                           ({owner},'cp_parcel',{scope},'UploadDocument',{owner});
                INSERT INTO chat.conversations (conversation_id, created_by) VALUES ({conversation},{owner});
                INSERT INTO chat.members (conversation_id,user_id)
                    VALUES ({conversation},{owner}), ({conversation},{participant});
                INSERT INTO chat.messages (message_id,conversation_id,sender_id,client_message_id,body)
                    VALUES ({message},{conversation},{owner},{message},'Attachment test');
                """);
            await tx.CommitAsync();
        }
        var feature = await db.Database.SqlQuery<Guid>($"""
            SELECT feature_id AS "Value" FROM gis.cp_parcel WHERE parcel_number={marker}
            """).SingleAsync();
        var store = new DocumentStore(db);
        var pdf = await Fixture("attachment-v1.pdf", "application/pdf");
        var newerPdf = await Fixture("attachment-v2.pdf", "application/pdf");
        var jpg = await Fixture("attachment.jpg", "image/jpeg");
        var featureDoc = await store.CreateFeatureDocumentAsync(feature, owner, "Survey", pdf);
        var messageDoc = await store.CreateMessageDocumentAsync(message, owner, "Picture", jpg);

        await using var firstDb = new HayyizDbContext(options);
        await using var secondDb = new HayyizDbContext(options);
        var secondUpload = jpg with { UploadKey = Guid.NewGuid() };
        var uploadTasks = await Task.WhenAll(
            new DocumentStore(firstDb).AppendFeatureVersionAsync(feature, featureDoc, owner, newerPdf),
            new DocumentStore(secondDb).AppendFeatureVersionAsync(feature, featureDoc, owner, secondUpload));
        Assert.Equal([2, 3], uploadTasks.Order().ToArray());
        Assert.Equal(uploadTasks[0], await store.AppendFeatureVersionAsync(feature, featureDoc, owner, newerPdf));
        var reusedKey = await Assert.ThrowsAsync<PostgresException>(() =>
            store.AppendFeatureVersionAsync(feature, featureDoc, owner, pdf with { UploadKey = newerPdf.UploadKey }));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, reusedKey.SqlState);
        await AssertBytes(db, featureDoc, 1, pdf);
        await AssertBytes(db, featureDoc, uploadTasks[0], newerPdf);
        await AssertBytes(db, featureDoc, uploadTasks[1], secondUpload);
        await AssertBytes(db, messageDoc, 1, jpg);
        var featureList = await store.ListFeatureVersionsAsync(feature, owner);
        Assert.Equal([3, 2, 1], featureList.Select(v => v.VersionNo).ToArray());
        Assert.All(featureList, version => Assert.Equal(featureDoc, version.DocumentId));
        Assert.Empty(await store.ListFeatureVersionsAsync(feature, participant));
        Assert.Equal(messageDoc, Assert.Single(await store.ListMessageVersionsAsync(conversation, message, participant)).DocumentId);
        Assert.Empty(await store.ListMessageVersionsAsync(conversation, message, outsider));

        var badAttachment = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync($"""
            INSERT INTO chat.message_documents (message_id,document_id) VALUES ({message},{featureDoc})
            """));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, badAttachment.SqlState);
        var missingDocument = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync($"""
            INSERT INTO docs.feature_documents (feature_id,document_id) VALUES ({feature},{Guid.NewGuid()})
            """));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, missingDocument.SqlState);
        var outsiderSend = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync($"""
            INSERT INTO chat.messages (conversation_id,sender_id,client_message_id,body)
                VALUES ({conversation},{outsider},{Guid.NewGuid()},'Rejected');
            """));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, outsiderSend.SqlState);
        var deniedUpload = await Assert.ThrowsAsync<PostgresException>(() =>
            store.CreateMessageDocumentAsync(message, participant, "Disallowed upload", pdf));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, deniedUpload.SqlState);
        Assert.False(await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM docs.documents WHERE created_by={participant}) AS "Value"
            """).SingleAsync());
    }

    private static async Task<DocumentUpload> Fixture(string filename, string contentType) =>
        new(Guid.NewGuid(), filename, contentType,
            await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", filename)));

    private static async Task AssertBytes(HayyizDbContext db, Guid document, int version, DocumentUpload upload)
    {
        var row = await db.Database.SqlQuery<StoredFile>($"""
            SELECT content AS "Content", size_bytes AS "SizeBytes", sha256 AS "Sha256"
            FROM docs.document_versions WHERE document_id={document} AND version_no={version}
            """).SingleAsync();
        Assert.Equal(upload.Content, row.Content);
        Assert.Equal(upload.Content.Length, row.SizeBytes);
        Assert.Equal(SHA256.HashData(upload.Content), row.Sha256);
    }

    private sealed record StoredFile(byte[] Content, int SizeBytes, byte[] Sha256);
}
