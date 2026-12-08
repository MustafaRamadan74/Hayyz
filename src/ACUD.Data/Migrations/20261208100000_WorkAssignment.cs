using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ACUD.Data.Migrations;

[DbContext(typeof(ACUDDbContext))]
[Migration("20261208100000_WorkAssignment")]
public sealed class WorkAssignment : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var script = typeof(WorkAssignment).Assembly.GetManifestResourceStream("ACUD.Data.Schema.work-assignment.sql")
            ?? throw new InvalidOperationException("Missing work assignment migration.");
        using var reader = new StreamReader(script);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Work assignment history uses forward migrations.");
}
