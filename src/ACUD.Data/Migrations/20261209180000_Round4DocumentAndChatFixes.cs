using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261209180000_Round4DocumentAndChatFixes")]
public sealed class Round4DocumentAndChatFixes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var script = typeof(Round4DocumentAndChatFixes).Assembly.GetManifestResourceStream("ACUD.Data.Schema.round4-fixes.sql")
            ?? throw new InvalidOperationException("Missing Round 4 document and chat migration.");
        using var reader = new StreamReader(script);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Round 4 document and chat fixes use forward migrations.");
}
