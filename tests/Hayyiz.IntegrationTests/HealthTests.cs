using Hayyiz.Api.Controllers;
using Hayyiz.Application;
using Hayyiz.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Hayyiz.IntegrationTests;

public sealed class HealthTests
{
    [Fact]
    public async Task ReportsUnavailableWhenPostgresRejectsTheLogin()
    {
        var testConnection = Environment.GetEnvironmentVariable("HAYYIZ_TEST_CONNECTION")
            ?? throw new InvalidOperationException("Set HAYYIZ_TEST_CONNECTION using the stage verifier.");
        var rejectedLogin = new NpgsqlConnectionStringBuilder(testConnection)
        {
            Username = "hayyiz_missing_login",
            Password = Guid.NewGuid().ToString("N"),
            Pooling = false
        };
        var options = new DbContextOptionsBuilder<HayyizDbContext>()
            .UseNpgsql(rejectedLogin.ConnectionString, p => p.UseNetTopologySuite()).Options;
        await using var database = new HayyizDbContext(options);
        var response = await new SystemController(database).Health(CancellationToken.None);
        var failure = Assert.IsType<ObjectResult>(response.Result);
        Assert.Equal(503, failure.StatusCode);
        Assert.Equal(new HealthStatus("unavailable"), failure.Value);
    }
}
