using Hayyiz.Application;
using Microsoft.EntityFrameworkCore;

namespace Hayyiz.Data;

public sealed class HayyizDbContext(DbContextOptions<HayyizDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder model) => SourceModel.Configure(model);

    public Task<string> PostgisVersionAsync(CancellationToken cancellationToken) =>
        Database.SqlQuery<string>($"SELECT postgis_lib_version() AS \"Value\"").SingleAsync(cancellationToken);

    // A diagnostic feature in local metres. This query never creates a land record.
    public Task<ReferenceGeometry> ReadReferenceAsync(CancellationToken cancellationToken) =>
        Database.SqlQuery<ReferenceGeometry>($"""
            SELECT ST_AsText(shape) AS "Wkt", ST_SRID(shape) AS "Srid", ST_Area(shape) AS "AreaSquareMetres"
            FROM (SELECT ST_Multi(ST_MakeEnvelope(650000, 750000, 650060, 750040, 22992)) AS shape) AS reference
            """).SingleAsync(cancellationToken);
}
