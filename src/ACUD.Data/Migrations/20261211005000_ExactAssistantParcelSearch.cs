using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261211005000_ExactAssistantParcelSearch")]
public sealed class ExactAssistantParcelSearch : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var script = typeof(ExactAssistantParcelSearch).Assembly.GetManifestResourceStream("ACUD.Data.Schema.assistant-parcel-search.sql")
            ?? throw new InvalidOperationException("Missing assistant parcel search schema.");
        using var reader = new StreamReader(script);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Assistant parcel search changes use forward migrations.");
}
