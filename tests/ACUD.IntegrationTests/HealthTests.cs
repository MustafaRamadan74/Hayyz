using ACUD.Api.Controllers;
using ACUD.Application;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace ACUD.IntegrationTests;

public sealed class HealthTests
{
    [Fact]
    public async Task ReportsUnavailableWhenPostgresRejectsTheLogin()
    {
        var testConnection = Environment.GetEnvironmentVariable("ACUD_TEST_CONNECTION")
            ?? throw new InvalidOperationException("Set ACUD_TEST_CONNECTION using the stage verifier.");
        var rejectedLogin = new NpgsqlConnectionStringBuilder(testConnection)
        {
            Username = "acud_missing_login",
            Password = Guid.NewGuid().ToString("N"),
            Pooling = false
        };
        var options = new DbContextOptionsBuilder<ACUDDbContext>()
            .UseNpgsql(rejectedLogin.ConnectionString, p => p.UseNetTopologySuite()).Options;
        await using var database = new ACUDDbContext(options);
        var response = await new SystemController(database).Health(CancellationToken.None);
        var failure = Assert.IsType<ObjectResult>(response.Result);
        Assert.Equal(503, failure.StatusCode);
        Assert.Equal(new HealthStatus("unavailable"), failure.Value);
    }
}
