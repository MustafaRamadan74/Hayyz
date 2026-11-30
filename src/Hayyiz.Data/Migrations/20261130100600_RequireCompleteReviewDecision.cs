using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hayyiz.Data.Migrations;

[DbContext(typeof(HayyizDbContext))]
[Migration("20261130100600_RequireCompleteReviewDecision")]
public sealed class RequireCompleteReviewDecision : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE review.change_requests ADD CONSTRAINT review_request_complete_decision
        CHECK (
            (status IN ('approved', 'rejected') AND reviewer_id IS NOT NULL AND decided_at IS NOT NULL)
            OR
            (status IN ('draft', 'submitted') AND reviewer_id IS NULL AND decided_at IS NULL
             AND decision_reason IS NULL)
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE review.change_requests DROP CONSTRAINT review_request_complete_decision;
        """);
}
