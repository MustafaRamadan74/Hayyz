using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261209170000_Round3PublishAndSearchFix")]
public sealed class Round3PublishAndSearchFix : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var script = typeof(Round3PublishAndSearchFix).Assembly.GetManifestResourceStream("ACUD.Data.Schema.round3-publish-search.sql")
            ?? throw new InvalidOperationException("Missing Round 3 publish and search migration.");
        using var reader = new StreamReader(script);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Round 3 publish and search fix uses forward migrations.");
}
