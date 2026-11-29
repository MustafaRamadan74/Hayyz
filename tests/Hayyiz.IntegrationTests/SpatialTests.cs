using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Npgsql;
using Xunit;

namespace Hayyiz.IntegrationTests;

public sealed class Probe
{
    public Guid Id { get; set; }
    public required MultiPolygon Shape { get; set; }
}

internal sealed class ProbeContext(DbContextOptions<ProbeContext> options) : DbContext(options)
{
    public DbSet<Probe> Probes => Set<Probe>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var probe = modelBuilder.Entity<Probe>();
        probe.ToTable("spatial_probe");
        probe.Property(p => p.Shape).HasColumnType("geometry(MultiPolygon,22992)");
    }
}

public sealed class SpatialTests
{
    private static async Task<ProbeContext> OpenAsync()
    {
        var connection = Environment.GetEnvironmentVariable("HAYYIZ_TEST_CONNECTION")
            ?? throw new InvalidOperationException("Run the stage 01 verification script to set HAYYIZ_TEST_CONNECTION.");
        if (new NpgsqlConnectionStringBuilder(connection).Database != "hayyiz_spatial_test")
            throw new InvalidOperationException("The probe requires the isolated hayyiz_spatial_test database.");
        var options = new DbContextOptionsBuilder<ProbeContext>()
            .UseNpgsql(connection, p => p.UseNetTopologySuite()).Options;
        var db = new ProbeContext(options);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS spatial_probe (
                "Id" uuid PRIMARY KEY, "Shape" geometry(MultiPolygon,22992) NOT NULL
            )
            """);
        return db;
    }

    private static MultiPolygon Rectangle(int srid)
    {
        var factory = new GeometryFactory(new PrecisionModel(), srid);
        Coordinate[] corners = [
            new(650000, 750000), new(650060, 750000), new(650060, 750040),
            new(650000, 750040), new(650000, 750000)
        ];
        return factory.CreateMultiPolygon([factory.CreatePolygon(corners)]);
    }

    [Fact]
    public async Task MetricRectangleSurvivesRoundTrip()
    {
        // The verifier passes one fresh id to two processes across a restart.
        var phase = Environment.GetEnvironmentVariable("HAYYIZ_PROBE_PHASE") ?? "both";
        var id = Guid.TryParse(Environment.GetEnvironmentVariable("HAYYIZ_PROBE_ID"), out var supplied)
            ? supplied : Guid.NewGuid();
        Assert.Contains(phase, new[] { "write", "read", "both" });
        if (phase is "both" or "write")
        {
            await using var writer = await OpenAsync();
            writer.Add(new Probe { Id = id, Shape = Rectangle(22992) });
            await writer.SaveChangesAsync();
        }
        if (phase is "both" or "read")
        {
            await using var reader = await OpenAsync();
            var result = await reader.Probes.AsNoTracking().Where(p => p.Id == id)
                .Select(p => new { p.Shape, Area = p.Shape.Area, Srid = p.Shape.SRID }).SingleAsync();
            Assert.Equal(22992, result.Srid);
            Assert.Equal(2400d, result.Area);
            Assert.True(result.Shape.EqualsExact(Rectangle(22992)));
            await reader.Probes.Where(p => p.Id == id).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task RejectsWrongSpatialReference()
    {
        await using var db = await OpenAsync();
        var id = Guid.NewGuid();
        db.Add(new Probe { Id = id, Shape = Rectangle(4326) });
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("22023", Assert.IsType<PostgresException>(error.InnerException).SqlState);
        Assert.False(await db.Probes.AsNoTracking().AnyAsync(p => p.Id == id));
    }
}
