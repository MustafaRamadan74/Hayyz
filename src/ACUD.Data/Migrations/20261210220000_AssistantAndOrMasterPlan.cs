using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261210220000_AssistantAndOrMasterPlan")]
public sealed class AssistantAndOrMasterPlan : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var script = typeof(AssistantAndOrMasterPlan).Assembly.GetManifestResourceStream("ACUD.Data.Schema.assistant-intelligence.sql")
            ?? throw new InvalidOperationException("Missing assistant-intelligence.sql embedded resource.");
        using var reader = new StreamReader(script);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Assistant and OR Master Plan uses forward migrations.");
}
