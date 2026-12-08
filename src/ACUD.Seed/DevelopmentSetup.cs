using ACUD.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ACUD.Seed;

internal static class DevelopmentSetup
{
    public static string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException($"Configure {key} for the development tool.");

    public static Stream Resource(string name) =>
        typeof(DevelopmentSetup).Assembly.GetManifestResourceStream(name)
        ?? throw new InvalidOperationException($"Missing seed resource {name}.");

    public static void RequireHostedDatabase(string connection)
    {
        var settings = new NpgsqlConnectionStringBuilder(connection);
        if (settings.Database != Required("ACUD_DEMO_DATABASE") || settings.SslMode != SslMode.VerifyFull)
            throw new InvalidOperationException("HostedDemo provisioning requires the declared isolated database and SSL Mode=VerifyFull.");
    }

    public static async Task PrepareAsync(string connection, bool hosted)
    {
        var options = new DbContextOptionsBuilder<ACUDDbContext>()
            .UseNpgsql(connection, p => p.UseNetTopologySuite()).Options;
        await using (var db = new ACUDDbContext(options))
            await db.Database.MigrateAsync();

        await using var setup = new NpgsqlConnection(connection);
        await setup.OpenAsync();
        await using var transaction = await setup.BeginTransactionAsync();
        await using var initialize = new NpgsqlCommand("""
            SELECT pg_advisory_xact_lock(22992, 606);
            DO $$ BEGIN
                IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_seed') THEN
                    CREATE ROLE hayyiz_seed LOGIN NOSUPERUSER NOCREATEROLE NOCREATEDB NOINHERIT;
                END IF;
            END $$;
            """, setup, transaction);
        await initialize.ExecuteNonQueryAsync();
        await using var format = new NpgsqlCommand(
            "SELECT format('ALTER ROLE hayyiz_seed PASSWORD %L', $1::text)", setup, transaction);
        format.Parameters.Add(new NpgsqlParameter { Value = Required("DB_SEED_PASSWORD") });
        var passwordStatement = (string)(await format.ExecuteScalarAsync()
            ?? throw new InvalidOperationException("Could not configure the restricted seed role."));
        await using var applyPassword = new NpgsqlCommand(passwordStatement, setup, transaction);
        await applyPassword.ExecuteNonQueryAsync();
        using var script = new StreamReader(Resource("demo-privileges.sql"));
        await using var grants = new NpgsqlCommand(await script.ReadToEndAsync(), setup, transaction);
        await grants.ExecuteNonQueryAsync();
        if (hosted)
        {
            await using var register = new NpgsqlCommand("""
                INSERT INTO docs.mirror_roots (root_id,storage_mode,label)
                VALUES ('hosted-demo','ObjectStorage','Cloud demo copy') ON CONFLICT (root_id) DO NOTHING;
                """, setup, transaction);
            await register.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();
        Console.WriteLine("Development schema and restricted seed role are ready.");
    }
}
