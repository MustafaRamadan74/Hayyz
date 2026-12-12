using ACUD.Data;
using ACUD.Seed;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

var mode = Environment.GetEnvironmentVariable("ACUD_ENVIRONMENT");
var hosted = mode == "HostedDemo";
if (mode != "Development" && (!hosted || Environment.GetEnvironmentVariable("ACUD_ALLOW_HOSTED_PROVISION") != "1"))
{
    Console.Error.WriteLine("Use Development or explicitly enable provisioning on the isolated HostedDemo database.");
    return 2;
}

try
{
    if (args is ["prepare"])
    {
        var migrationConnection = DevelopmentSetup.Required("ACUD_MIGRATION_CONNECTION");
        if (hosted) DevelopmentSetup.RequireHostedDatabase(migrationConnection);
        await DevelopmentSetup.PrepareAsync(migrationConnection, hosted);
        return 0;
    }

    var connection = DevelopmentSetup.Required("ACUD_SEED_CONNECTION");
    if (hosted) DevelopmentSetup.RequireHostedDatabase(connection);
    var connectionSettings = new NpgsqlConnectionStringBuilder(connection);
    var legacyFixtures = Environment.GetEnvironmentVariable("ACUD_LEGACY_RELEASE_FIXTURES") == "1";
    if (legacyFixtures && (hosted || connectionSettings.Database?.StartsWith("acud_release_upgrade_", StringComparison.Ordinal) != true))
        throw new InvalidOperationException("Legacy fixtures are restricted to the disposable release upgrade database.");
    if (connectionSettings.Username != "hayyiz_seed")
        throw new InvalidOperationException("The demo tool requires the restricted hayyiz_seed role.");
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddDbContext<ACUDDbContext>(options => options.UseNpgsql(connection, p => p.UseNetTopologySuite()));
    services.AddIdentityCore<ACUDUser>().AddRoles<IdentityRole<Guid>>().AddEntityFrameworkStores<ACUDDbContext>();
    await using var provider = services.BuildServiceProvider();
    await using var scope = provider.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ACUDDbContext>();
    var users = scope.ServiceProvider.GetRequiredService<UserManager<ACUDUser>>();

    switch (args)
    {
        case ["accounts", "provision", "--if-missing"]:
            await new DemoAccounts(db, users, legacyFixtures).ProvisionAsync();
            break;
        case ["accounts", "reset", var name]:
            await new DemoAccounts(db, users).ResetAsync(name);
            break;
        case ["seed", "--profile", var profile]:
            await DemoFixtures.ApplyAsync(db, profile, legacyFixtures);
            break;
        default:
            Console.Error.WriteLine("Use accounts provision --if-missing, accounts reset USER, or seed --profile small|medium|stress|city50|nac259.");
            return 2;
    }
    return 0;
}
catch (PostgresException error)
{
    Console.Error.WriteLine($"Database operation failed (SQLSTATE {error.SqlState}, constraint {error.ConstraintName ?? "none"}).");
    return 1;
}
catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or DbUpdateException or NpgsqlException)
{
    Console.Error.WriteLine(error is InvalidOperationException ? error.Message : $"Demo operation failed ({error.GetType().Name}).");
    return 1;
}
