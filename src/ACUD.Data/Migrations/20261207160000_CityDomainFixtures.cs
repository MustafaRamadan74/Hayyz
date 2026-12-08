using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261207160000_CityDomainFixtures")]
public sealed class CityDomainFixtures : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE FUNCTION demo.ensure_city_domain() RETURNS void
        LANGUAGE sql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
            INSERT INTO ref.primary_use (code,label) VALUES
                (1,'سكني'),(3,'تجاري'),(5,'خدمات تعليمية'),(13,'خدمات إدارية'),(25,'حديقة خاصة')
            ON CONFLICT (code) DO NOTHING;
        $$;
        REVOKE ALL ON FUNCTION demo.ensure_city_domain() FROM PUBLIC;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("City fixture reference values use forward migrations.");
}
