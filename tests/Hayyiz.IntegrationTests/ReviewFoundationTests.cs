using Hayyiz.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Hayyiz.IntegrationTests;

public sealed class ReviewDatabaseFactAttribute : FactAttribute
{
    public ReviewDatabaseFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("HAYYIZ_REVIEW_TEST_CONNECTION") is null)
            Skip = "Run scripts/Verify-Stage04.ps1 to provision the disposable review database.";
    }
}

[Collection("Review database")]
public sealed class ReviewFoundationTests
{
    [ReviewDatabaseFact]
    public async Task IdentityAndMultiItemPublicationAreAuditedAndAtomic()
    {
        var connection = Environment.GetEnvironmentVariable("HAYYIZ_REVIEW_TEST_CONNECTION")!;
        Assert.StartsWith("hayyiz_review_test_", new NpgsqlConnectionStringBuilder(connection).Database);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<HayyizDbContext>(options => options.UseNpgsql(connection, p => p.UseNetTopologySuite()));
        services.AddIdentityCore<HayyizUser>().AddRoles<IdentityRole<Guid>>().AddEntityFrameworkStores<HayyizDbContext>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<HayyizUser>>();
        var db = scope.ServiceProvider.GetRequiredService<HayyizDbContext>();
        Assert.Equal(4, await db.Roles.CountAsync());
        var proposer = new HayyizUser { UserName = "fixture-proposer" };
        var reviewer = new HayyizUser { UserName = "fixture-reviewer" };
        var password = $"Aa1!{Guid.NewGuid()}";
        Assert.True((await users.CreateAsync(proposer, password)).Succeeded);
        Assert.True((await users.CreateAsync(reviewer, password)).Succeeded);
        Assert.True(await users.CheckPasswordAsync((await users.FindByNameAsync(reviewer.UserName))!, password));
        Assert.NotEqual(password, reviewer.PasswordHash);

        var scopeId = Guid.NewGuid();
        var request = Guid.NewGuid();
        var first = await AddParcel(db);
        var second = await AddParcel(db);
        await using (var setup = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlAsync($"""
                SELECT set_config('hayyiz.actor_id', {proposer.Id.ToString()}, true);
                """);
            Assert.True((await users.AddToRoleAsync(reviewer, "GIS Reviewer")).Succeeded);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO auth.scopes VALUES ({scopeId}, 'A', 'Test scope');
                INSERT INTO auth.feature_scopes VALUES ({first}, {scopeId}), ({second}, {scopeId});
                INSERT INTO auth.access_grants (user_id, layer_id, scope_id, action, granted_by)
                    VALUES ({reviewer.Id}, 'cp_parcel', {scopeId}, 'Review', {proposer.Id});
                INSERT INTO review.change_requests (request_id, proposer_id, scope_id)
                    VALUES ({request}, {proposer.Id}, {scopeId});
                """);
            await setup.CommitAsync();
        }

        var invalid = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync($"""
            INSERT INTO review.change_items (request_id, layer_id, feature_id, base_version, operation, proposed_values)
            VALUES ({request}, 'au_cluster', {first}, 1, 'update', jsonb_build_object())
            """));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, invalid.SqlState);
        var partialDecision = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync($"""
            UPDATE review.change_requests SET reviewer_id={reviewer.Id} WHERE request_id={request}
            """));
        Assert.Equal(PostgresErrorCodes.CheckViolation, partialDecision.SqlState);
        await using (var submission = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlAsync($$"""
                SELECT set_config('hayyiz.actor_id', {{proposer.Id.ToString()}}, true);
                INSERT INTO review.change_items
                    (request_id, layer_id, feature_id, base_version, operation, proposed_values)
                VALUES ({{request}}, 'cp_parcel', {{first}}, 1, 'update', '{}'),
                       ({{request}}, 'cp_parcel', {{second}}, 1, 'archive', '{}');
                INSERT INTO review.base_versions (item_id, feature_id, version, values_snapshot)
                    SELECT item_id, feature_id, base_version, '{}' FROM review.change_items WHERE request_id={{request}};
                INSERT INTO ref.au_lut_status_review (id) VALUES (93);
                UPDATE review.change_requests SET status='submitted' WHERE request_id={{request}};
                """);
            await submission.CommitAsync();
        }
        var originalAudit = await Scalar(db, $"""SELECT count(*) AS "Value" FROM audit.events""");
        var publisher = new ReviewPublication(db);
        var selfApproval = await Assert.ThrowsAsync<PostgresException>(
            () => publisher.PublishAsync(request, proposer.Id, (_, _, _) => Task.CompletedTask));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, selfApproval.SqlState);
        await Assert.ThrowsAsync<InvalidOperationException>(() => publisher.PublishAsync(request, reviewer.Id,
            async (context, _, token) =>
            {
                await context.Database.ExecuteSqlAsync(
                    $"""
                    UPDATE gis.cp_parcel SET parcel_number='partial' WHERE feature_id={first};
                    UPDATE gis.feature_registry SET version=version+1 WHERE feature_id={first};
                    """, token);
                throw new InvalidOperationException("Simulated failure after the first write.");
            }));
        Assert.Equal(2, await Scalar(db, $"""SELECT count(*) AS "Value" FROM gis.feature_registry WHERE feature_id IN ({first},{second}) AND version=1"""));
        Assert.Equal(0, await Scalar(db, $"""SELECT count(*) AS "Value" FROM gis.cp_parcel WHERE parcel_number='partial'"""));
        Assert.Equal(originalAudit, await Scalar(db, $"""SELECT count(*) AS "Value" FROM audit.events"""));
        Assert.Equal(1, await Scalar(db, $"""SELECT count(*) AS "Value" FROM review.change_requests WHERE request_id={request} AND status='submitted'"""));

        Assert.True(await publisher.PublishAsync(request, reviewer.Id, (context, _, token) =>
            context.Database.ExecuteSqlAsync(
                $"""UPDATE gis.cp_parcel SET parcel_number='published' WHERE feature_id={first}""", token)));
        Assert.False(await publisher.PublishAsync(request, reviewer.Id, (_, _, _) =>
            throw new InvalidOperationException("Replayed the publication callback.")));
        Assert.Equal(2, await Scalar(db, $"""SELECT count(*) AS "Value" FROM gis.feature_registry WHERE feature_id IN ({first},{second}) AND version=2"""));
        Assert.Equal(1, await Scalar(db, $"""SELECT count(*) AS "Value" FROM gis.feature_registry WHERE feature_id={second} AND archived"""));
        Assert.Equal(1, await Scalar(db, $"""SELECT count(*) AS "Value" FROM gis.cp_parcel WHERE feature_id={first} AND parcel_number='published'"""));
        Assert.Equal(1, await Scalar(db, $"""SELECT count(*) AS "Value" FROM ref.au_lut_status_review WHERE id=93"""));
        Assert.Equal(1, await Scalar(db, $"""
            SELECT count(*) AS "Value" FROM audit.events WHERE entity='review.change_requests'
              AND actor_id={reviewer.Id} AND before_values->>'status'='submitted'
              AND after_values->>'status'='approved' AND after_values->>'proposer_id'={proposer.Id.ToString()}
            """));
    }

    private static async Task<Guid> AddParcel(HayyizDbContext db)
    {
        var name = Guid.NewGuid().ToString("N");
        await db.Database.ExecuteSqlAsync($"""INSERT INTO gis.cp_parcel (parcel_number) VALUES ({name})""");
        return await db.Database.SqlQuery<Guid>(
            $"""SELECT feature_id AS "Value" FROM gis.cp_parcel WHERE parcel_number={name}""").SingleAsync();
    }

    private static Task<long> Scalar(HayyizDbContext db, FormattableString query) =>
        db.Database.SqlQuery<long>(query).SingleAsync();
}
