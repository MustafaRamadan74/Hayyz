using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hayyiz.Data.Migrations;

[DbContext(typeof(HayyizDbContext))]
[Migration("20261130200000_ReviewWorkflow")]
public sealed class ReviewWorkflow : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(ReviewWorkflow).Assembly.GetManifestResourceStream("Hayyiz.Data.Schema.review-workflow.sql")
            ?? throw new InvalidOperationException("Missing review workflow migration.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException(
        "Review workflow records are retained through forward migrations.");
}
