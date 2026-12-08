using System.Security.Cryptography;
using ACUD.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace ACUD.IntegrationTests;

public sealed class DemoDatabaseFactAttribute : FactAttribute
{
    public DemoDatabaseFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("ACUD_DEMO_TEST_CONNECTION") is null)
            Skip = "Run scripts/Verify-Stage06.ps1 to provision a development fixture database.";
    }
}

public sealed class DemoSeedTests
{
    private static readonly (string Name, string Role)[] Accounts =
    [
        ("clerk01", "Administrative Officer"), ("clerk02", "Administrative Officer"),
        ("editor01", "GIS Editor"), ("editor02", "GIS Editor"),
        ("reviewer01", "GIS Reviewer"), ("reviewer02", "GIS Reviewer"),
        ("sysadmin01", "System Administrator"), ("sysadmin02", "System Administrator"),
        ("planning01", "Planning Sector Engineer"), ("planning02", "Planning Sector Engineer"),
        ("board01", "Board Member"), ("board02", "Board Member")
    ];

    [DemoDatabaseFact]
    public async Task IdentityPasswordsAndSeedFixturesPersist()
    {
        var connection = Environment.GetEnvironmentVariable("ACUD_DEMO_TEST_CONNECTION")!;
        var phase = Environment.GetEnvironmentVariable("ACUD_DEMO_TEST_PHASE");
        Assert.Contains(phase, new[] { "initial", "repeat", "reset", "live" });
        var dbName = new NpgsqlConnectionStringBuilder(connection).Database;
        if (phase == "live") Assert.Equal("hayyiz", dbName);
        else Assert.StartsWith("acud_seed_test_", dbName);
        var folder = Environment.GetEnvironmentVariable("ACUD_DEMO_CREDENTIALS_DIR")!;
        var initial = ReadLogins(Path.Combine(folder, "demo-logins.txt"));
        Assert.Equal(Accounts.Length, initial.Count);
        Assert.Equal(Accounts.Length, initial.Values.Distinct().Count());
        var changedPath = Path.Combine(folder, "changed-test-password.txt");
        var reset = phase == "reset" ? ReadLogins(Path.Combine(folder, "demo-reset-clerk02.txt")) : null;

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ACUDDbContext>(o => o.UseNpgsql(connection, p => p.UseNetTopologySuite()));
        services.AddIdentityCore<ACUDUser>().AddRoles<IdentityRole<Guid>>().AddEntityFrameworkStores<ACUDDbContext>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ACUDDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ACUDUser>>();

        foreach (var (name, role) in Accounts)
        {
            var account = await users.FindByNameAsync(name);
            Assert.NotNull(account);
            Assert.True(account.IsActive);
            Assert.Equal(role, Assert.Single(await users.GetRolesAsync(account)));
            if ((phase is "repeat" or "reset") && name == "clerk01")
            {
                Assert.False(await users.CheckPasswordAsync(account, initial[name]));
                Assert.True(await users.CheckPasswordAsync(account, await File.ReadAllTextAsync(changedPath)));
            }
            else if (phase == "reset" && name == "clerk02")
            {
                Assert.False(await users.CheckPasswordAsync(account, initial[name]));
                Assert.True(await users.CheckPasswordAsync(account, reset![name]));
            }
            else Assert.True(await users.CheckPasswordAsync(account, initial[name]));
        }
        if (phase == "live") return;

        var shape = await db.Database.SqlQuery<double>($"""
            SELECT ST_Area(p."Shape") AS "Value" FROM gis.cp_parcel p JOIN demo.feature_keys k USING (feature_id)
            WHERE k.fixture_key='parcel-a-20'
            """).SingleAsync();
        Assert.Equal(2400, shape);
        Assert.Equal(2, await CountAsync(db, $"""
            SELECT count(*) AS "Value" FROM gis.cp_parcel p JOIN auth.feature_scopes s USING (feature_id)
            WHERE p.parcel_number='MU 20'
            """));
        Assert.Equal(1, await CountAsync(db, $"""
            SELECT count(*) AS "Value" FROM gis.cp_parcel p JOIN auth.feature_scopes s USING (feature_id)
            JOIN auth.scopes a USING (scope_id) WHERE p.parcel_number='MU 20' AND a.code='A'
            """));
        Assert.Equal(5, await CountAsync(db, $"""
            SELECT count(DISTINCT f.layer_id) AS "Value" FROM gis.feature_registry f JOIN demo.feature_keys k USING (feature_id)
            """));
        Assert.Equal(6, await CountAsync(db, $"""SELECT count(*) AS "Value" FROM docs.document_versions"""));
        Assert.Equal(2, await CountAsync(db, $"""
            SELECT count(DISTINCT (uploaded_at AT TIME ZONE 'UTC')::date) AS "Value"
            FROM docs.document_versions WHERE document_id='a6500000-0000-4000-8000-000000000004'
            """));
        Assert.Equal(2, await CountAsync(db, $"""
            SELECT count(DISTINCT sha256) AS "Value" FROM docs.document_versions
            WHERE document_id='a6500000-0000-4000-8000-000000000004'
            """));
        Assert.Equal(0, await CountAsync(db, $"""
            SELECT count(*) AS "Value" FROM auth.access_grants g JOIN auth.users u ON u."Id"=g.user_id
            WHERE u."UserName" LIKE 'sysadmin%' AND g.action IN ('ProposeEdit','Review')
            """));
        Assert.False(await db.Database.SqlQuery<bool>($"""
            SELECT has_schema_privilege(current_user, 'auth', 'CREATE')
                OR has_table_privilege(current_user, 'auth.roles', 'UPDATE') AS "Value"
            """).SingleAsync());

        var snapshot = await db.Database.SqlQuery<string>($"""
            SELECT jsonb_build_object(
                'users', (SELECT jsonb_object_agg("UserName","Id") FROM auth.users),
                'keys', (SELECT jsonb_object_agg(fixture_key,feature_id) FROM demo.feature_keys WHERE fixture_key NOT LIKE 'perf-parcel-%'),
                'files', (SELECT jsonb_object_agg(document_id::text || ':' || version_no, encode(sha256,'hex')) FROM docs.document_versions),
                'sheets', (SELECT count(*) FROM records.sheet_rows),
                'reviews', (SELECT jsonb_object_agg(request_id,status) FROM review.change_requests),
                'messages', (SELECT count(*) FROM chat.messages),
                'imports', (SELECT jsonb_object_agg(job_id, encode(source_sha256,'hex')) FROM imports.jobs)
            )::text AS "Value"
            """).SingleAsync();
        var snapshotPath = Path.Combine(folder, "seed-verification-fingerprints.json");
        if (phase == "initial")
        {
            Assert.Equal(10, await CountAsync(db, $"""SELECT count(*) AS "Value" FROM demo.feature_keys"""));
            await File.WriteAllTextAsync(snapshotPath, snapshot);
            var account = await users.FindByNameAsync("clerk01");
            var changed = "Aa1!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            Assert.True((await users.ChangePasswordAsync(account!, initial["clerk01"], changed)).Succeeded);
            await File.WriteAllTextAsync(changedPath, changed);
        }
        else
        {
            Assert.Equal(await File.ReadAllTextAsync(snapshotPath), snapshot);
            Assert.Equal(10010, await CountAsync(db, $"""SELECT count(*) AS "Value" FROM demo.feature_keys"""));
        }
    }

    private static Task<long> CountAsync(ACUDDbContext db, FormattableString sql) =>
        db.Database.SqlQuery<long>(sql).SingleAsync();

    private static Dictionary<string, string> ReadLogins(string path) =>
        File.ReadAllLines(path).Select(line => line.Split('\t')).ToDictionary(parts => parts[0], parts => parts[1]);
}
