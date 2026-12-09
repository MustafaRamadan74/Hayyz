using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261209140000_NacDataAndWorkflowOverhaul")]
public sealed class NacDataAndWorkflowOverhaul : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var script = typeof(NacDataAndWorkflowOverhaul).Assembly.GetManifestResourceStream("ACUD.Data.Schema.nac-workflow-overhaul.sql")
            ?? throw new InvalidOperationException("Missing NAC workflow overhaul migration.");
        using var reader = new StreamReader(script);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("NAC workflow overhaul uses forward migrations.");
}
