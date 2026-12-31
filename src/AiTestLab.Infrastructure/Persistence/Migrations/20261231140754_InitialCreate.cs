using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AiTestLab.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "test_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<string>(type: "text", nullable: false),
                    started_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    started_at_offset_minutes = table.Column<short>(type: "smallint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_runs", x => x.id);
                    table.CheckConstraint("ck_test_runs_device_id", "device_id ~ '[^[:space:]]'");
                    table.CheckConstraint("ck_test_runs_local_ticks", "started_at_utc_ticks::numeric + started_at_offset_minutes::numeric * 600000000 BETWEEN 0 AND 3155378975999999999");
                    table.CheckConstraint("ck_test_runs_offset", "started_at_offset_minutes BETWEEN -840 AND 840");
                    table.CheckConstraint("ck_test_runs_utc_ticks", "started_at_utc_ticks BETWEEN 0 AND 3155378975999999999");
                });

            migrationBuilder.CreateTable(
                name: "measurements",
                columns: table => new
                {
                    test_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    type = table.Column<string>(type: "text", nullable: false),
                    unit = table.Column<string>(type: "text", nullable: false),
                    value = table.Column<double>(type: "double precision", nullable: false),
                    allowed_min = table.Column<double>(type: "double precision", nullable: false),
                    allowed_max = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_measurements", x => new { x.test_run_id, x.id });
                    table.CheckConstraint("ck_measurements_allowed_max_finite", "allowed_max > '-Infinity'::float8 AND allowed_max < 'Infinity'::float8");
                    table.CheckConstraint("ck_measurements_allowed_min_finite", "allowed_min > '-Infinity'::float8 AND allowed_min < 'Infinity'::float8");
                    table.CheckConstraint("ck_measurements_position", "position >= 0");
                    table.CheckConstraint("ck_measurements_range", "allowed_min <= allowed_max");
                    table.CheckConstraint("ck_measurements_type", "type ~ '[^[:space:]]'");
                    table.CheckConstraint("ck_measurements_unit", "unit ~ '[^[:space:]]'");
                    table.CheckConstraint("ck_measurements_value_finite", "value > '-Infinity'::float8 AND value < 'Infinity'::float8");
                    table.ForeignKey(
                        name: "FK_measurements_test_runs_test_run_id",
                        column: x => x.test_run_id,
                        principalTable: "test_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_measurements_test_run_id_position",
                table: "measurements",
                columns: new[] { "test_run_id", "position" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "measurements");

            migrationBuilder.DropTable(
                name: "test_runs");
        }
    }
}
