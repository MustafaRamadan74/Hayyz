using Hayyiz.Data;
using Hayyiz.Seed;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

if (Environment.GetEnvironmentVariable("HAYYIZ_ENVIRONMENT") != "Development")
{
    Console.Error.WriteLine("Demo provisioning is restricted to Development.");
    return 2;
}

try
{
    if (args is ["prepare"])
    {
        await DevelopmentSetup.PrepareAsync();
        return 0;
    }

    var connection = DevelopmentSetup.Required("HAYYIZ_SEED_CONNECTION");
    if (new NpgsqlConnectionStringBuilder(connection).Username != "hayyiz_seed")
        throw new InvalidOperationException("The demo tool requires the restricted hayyiz_seed role.");
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddDbContext<HayyizDbContext>(options => options.UseNpgsql(connection, p => p.UseNetTopologySuite()));
    services.AddIdentityCore<HayyizUser>().AddRoles<IdentityRole<Guid>>().AddEntityFrameworkStores<HayyizDbContext>();
    await using var provider = services.BuildServiceProvider();
    await using var scope = provider.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<HayyizDbContext>();
    var users = scope.ServiceProvider.GetRequiredService<UserManager<HayyizUser>>();

    switch (args)
    {
        case ["accounts", "provision", "--if-missing"]:
            await new DemoAccounts(db, users).ProvisionAsync();
            break;
        case ["accounts", "reset", var name]:
            await new DemoAccounts(db, users).ResetAsync(name);
            break;
        case ["seed", "--profile", var profile]:
            await DemoFixtures.ApplyAsync(db, profile);
            break;
        default:
            Console.Error.WriteLine("Use accounts provision --if-missing, accounts reset USER, or seed --profile small|medium|stress.");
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
