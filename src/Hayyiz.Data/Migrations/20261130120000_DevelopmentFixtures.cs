using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hayyiz.Data.Migrations;

[DbContext(typeof(HayyizDbContext))]
[Migration("20261130120000_DevelopmentFixtures")]
public sealed class DevelopmentFixtures : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA demo;
        CREATE TABLE demo.feature_keys (
            fixture_key text PRIMARY KEY,
            feature_id uuid NOT NULL UNIQUE REFERENCES gis.feature_registry
        );
        CREATE TABLE demo.completed_bundles (
            bundle_key text PRIMARY KEY,
            completed_at timestamptz NOT NULL DEFAULT clock_timestamp()
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE demo.feature_keys, demo.completed_bundles;
        DROP SCHEMA demo;
        """);
}
