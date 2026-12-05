using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UserIdentity.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ActivatedUsersAndSessionReuse : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_refresh_tokens_previous_token",
                table: "refresh_tokens");

            migrationBuilder.DropColumn(
                name: "previous_token",
                table: "refresh_tokens");

            migrationBuilder.AddColumn<DateTime>(
                name: "activated_at",
                table: "user_details",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE user_details AS d
                SET activated_at = COALESCE(d.created_at, now())
                WHERE d.two_factor_method IS NOT NULL
                    OR EXISTS (SELECT 1 FROM users AS u WHERE u.id = d.id AND (u.email_confirmed OR u.phone_number_confirmed))
                    OR EXISTS (SELECT 1 FROM refresh_tokens AS r WHERE r.user_id = d.id);
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "activated_at",
                table: "user_details");

            migrationBuilder.AddColumn<string>(
                name: "previous_token",
                table: "refresh_tokens",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_refresh_tokens_previous_token",
                table: "refresh_tokens",
                column: "previous_token",
                unique: true);
        }
    }
}
