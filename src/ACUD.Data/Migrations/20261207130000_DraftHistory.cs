using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261207130000_DraftHistory")]
public sealed class DraftHistory : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(DraftHistory).Assembly.GetManifestResourceStream("ACUD.Data.Schema.draft-history.sql")
            ?? throw new InvalidOperationException("Missing draft history migration.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Draft operation history is retained through forward migrations.");
}
