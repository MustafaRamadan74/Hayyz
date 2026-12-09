using ACUD.Application;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Data;

public sealed class ACUDDbContext(DbContextOptions<ACUDDbContext> options)
    : IdentityDbContext<ACUDUser, IdentityRole<Guid>, Guid>(options)
{
    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<ACUDUser>().ToTable("users", "auth");
        model.Entity<IdentityRole<Guid>>().ToTable("roles", "auth");
        model.Entity<IdentityUserClaim<Guid>>().ToTable("user_claims", "auth");
        model.Entity<IdentityUserRole<Guid>>().ToTable("user_roles", "auth");
        model.Entity<IdentityUserLogin<Guid>>().ToTable("user_logins", "auth");
        model.Entity<IdentityUserToken<Guid>>().ToTable("user_tokens", "auth");
        model.Entity<IdentityRoleClaim<Guid>>().ToTable("role_claims", "auth");
        SourceModel.Configure(model);
    }

    public Task<string> PostgisVersionAsync(CancellationToken cancellationToken) =>
        Database.SqlQuery<string>($"SELECT postgis_lib_version() AS \"Value\"").SingleAsync(cancellationToken);

    // A diagnostic feature in New Administrative Capital (EPSG:22992). This query never creates a land record.
    public Task<ReferenceGeometry> ReadReferenceAsync(CancellationToken cancellationToken) =>
        Database.SqlQuery<ReferenceGeometry>($"""
            SELECT ST_AsText(shape) AS "Wkt", ST_SRID(shape) AS "Srid", ST_Area(shape) AS "AreaSquareMetres"
            FROM (SELECT ST_Multi(ST_MakeEnvelope(686000, 811200, 686060, 811240, 22992)) AS shape) AS reference
            """).SingleAsync(cancellationToken);
}
