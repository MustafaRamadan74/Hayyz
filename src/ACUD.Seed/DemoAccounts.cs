using System.Security.Cryptography;
using System.Text;
using ACUD.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Seed;

internal sealed record DemoAccount(string Name, string Role, Guid Id)
{
    public static readonly DemoAccount[] Active =
    [
        new("clerk01", "Administrative Officer", Guid.Parse("a6000000-0000-4000-8000-000000000001")),
        new("editor01", "GIS Editor", Guid.Parse("a6000000-0000-4000-8000-000000000003")),
        new("reviewer01", "GIS Reviewer", Guid.Parse("a6000000-0000-4000-8000-000000000005")),
        new("sysadmin01", "System Administrator", Guid.Parse("a6000000-0000-4000-8000-000000000007")),
        new("planning01", "Planning Sector Engineer", Guid.Parse("a6000000-0000-4000-8000-000000000009")),
        new("board01", "Board Member", Guid.Parse("a6000000-0000-4000-8000-00000000000b"))
    ];

    public static readonly DemoAccount[] Legacy =
    [
        Active[0],
        new("clerk02", "Administrative Officer", Guid.Parse("a6000000-0000-4000-8000-000000000002")),
        Active[1],
        new("editor02", "GIS Editor", Guid.Parse("a6000000-0000-4000-8000-000000000004")),
        Active[2],
        new("reviewer02", "GIS Reviewer", Guid.Parse("a6000000-0000-4000-8000-000000000006")),
        Active[3],
        new("sysadmin02", "System Administrator", Guid.Parse("a6000000-0000-4000-8000-000000000008"))
    ];

    public static readonly string[] RetiredNames =
        ["clerk02", "editor02", "reviewer02", "sysadmin02", "planning02", "board02"];

    public static readonly DemoAccount[] All = Active;
}

internal sealed class DemoAccounts(ACUDDbContext database, UserManager<ACUDUser> users, bool legacyFixtures = false)
{
    private readonly string credentialDirectory = Path.GetFullPath(DevelopmentSetup.Required("ACUD_DEMO_CREDENTIALS_DIR"));

    public async Task ProvisionAsync()
    {
        await using var transaction = await database.Database.BeginTransactionAsync();
        await database.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(22992, 601)");
        var targetAccounts = legacyFixtures ? DemoAccount.Legacy : DemoAccount.Active;
        var missing = new List<DemoAccount>();
        foreach (var account in targetAccounts)
        {
            var existing = await users.FindByNameAsync(account.Name);
            if (existing is null) missing.Add(account);
            else if (existing.Id != account.Id)
                throw new InvalidOperationException($"The name {account.Name} belongs to a different account.");
            else if (!existing.IsActive)
            {
                existing.IsActive = true;
                RequireSuccess(await users.UpdateSecurityStampAsync(existing));
            }
        }
        if (!legacyFixtures)
        {
            await database.Database.ExecuteSqlAsync($"""
                UPDATE auth.users SET "IsActive" = false
                WHERE "UserName" = ANY({DemoAccount.RetiredNames}) AND "IsActive" = true
                """);
        }
        var path = Path.Combine(credentialDirectory, "demo-logins.txt");
        if (missing.Count == 0)
        {
            await transaction.CommitAsync();
            Console.WriteLine(File.Exists(path) ? "Demo accounts already exist." :
                "Demo accounts already exist. Use accounts reset USER for a lost credential.");
            return;
        }
        var credentials = ReadCredentials(path);
        var amended = false;
        foreach (var account in missing)
            if (credentials.TryAdd(account.Name, NewPassword())) amended = true;
        // Store the intended initial passwords before creating the users so an interrupted run can retry.
        if (amended)
            File.Move(WritePending(path, credentials), path, overwrite: true);
        foreach (var account in missing)
        {
            var user = new ACUDUser { Id = account.Id, UserName = account.Name };
            RequireSuccess(await users.CreateAsync(user, credentials[account.Name]));
            await database.Database.ExecuteSqlAsync($"""
                SELECT set_config('hayyiz.actor_id', {account.Id.ToString()}, true)
                """);
            RequireSuccess(await users.AddToRoleAsync(user, account.Role));
        }
        await transaction.CommitAsync();
        Console.WriteLine($"Provisioned {missing.Count} demo account(s). Initial credentials: {path}");
    }

    public async Task ResetAsync(string name)
    {
        var account = DemoAccount.All.SingleOrDefault(a => a.Name == name)
            ?? throw new InvalidOperationException("Select a configured demo username.");
        await using var transaction = await database.Database.BeginTransactionAsync();
        await database.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(22992, 601)");
        var user = await users.FindByNameAsync(account.Name);
        if (user?.Id != account.Id)
            throw new InvalidOperationException("The configured demo account does not exist.");
        var password = NewPassword();
        var path = Path.Combine(credentialDirectory, $"demo-reset-{account.Name}.txt");
        var pending = WritePending(path, new Dictionary<string, string> { [account.Name] = password });
        if (await users.HasPasswordAsync(user)) RequireSuccess(await users.RemovePasswordAsync(user));
        RequireSuccess(await users.AddPasswordAsync(user, password));
        await transaction.CommitAsync();
        File.Move(pending, path, overwrite: true);
        Console.WriteLine($"Reset credentials: {path}");
    }

    private static Dictionary<string, string> ReadCredentials(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(path)) return result;
        foreach (var line in File.ReadLines(path))
        {
            var parts = line.Split('\t');
            if (parts.Length != 2 || (!DemoAccount.Legacy.Any(a => a.Name == parts[0]) && !DemoAccount.RetiredNames.Contains(parts[0])) ||
                parts[1].Length < 24 || !result.TryAdd(parts[0], parts[1]))
                throw new InvalidOperationException("The private initial credentials file is malformed.");
        }
        return result;
    }

    private static string WritePending(string path, Dictionary<string, string> credentials)
    {
        var pending = $"{path}.{Guid.NewGuid():N}.pending";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = new FileStream(pending, options);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        foreach (var (username, password) in credentials) writer.WriteLine($"{username}\t{password}");
        writer.Flush();
        stream.Flush(flushToDisk: true);
        return pending;
    }

    private static string NewPassword() => "Aa1!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24));

    private static void RequireSuccess(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException("Identity rejected the demo change: " +
                string.Join(", ", result.Errors.Select(error => error.Code)));
    }
}
