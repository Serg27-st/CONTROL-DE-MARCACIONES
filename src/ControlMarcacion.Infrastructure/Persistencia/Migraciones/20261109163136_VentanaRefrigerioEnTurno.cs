using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    public partial class VentanaRefrigerioEnTurno : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<TimeOnly>(
                name: "hora_fin_refrigerio",
                table: "version_turno",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "hora_inicio_refrigerio",
                table: "version_turno",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "hora_fin_refrigerio",
                table: "turno",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "hora_inicio_refrigerio",
                table: "turno",
                type: "TEXT",
                nullable: true);

            migrationBuilder.UpdateData(
                table: "turno",
                keyColumn: "id",
                keyValue: 1L,
                columns: new[] { "hora_fin_refrigerio", "hora_inicio_refrigerio" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "turno",
                keyColumn: "id",
                keyValue: 2L,
                columns: new[] { "hora_fin_refrigerio", "hora_inicio_refrigerio" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "turno",
                keyColumn: "id",
                keyValue: 3L,
                columns: new[] { "hora_fin_refrigerio", "hora_inicio_refrigerio" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "turno",
                keyColumn: "id",
                keyValue: 4L,
                columns: new[] { "hora_fin_refrigerio", "hora_inicio_refrigerio" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "turno",
                keyColumn: "id",
                keyValue: 5L,
                columns: new[] { "hora_fin_refrigerio", "hora_inicio_refrigerio" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 1L,
                columns: new[] { "hora_fin_refrigerio", "hora_inicio_refrigerio" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 2L,
                columns: new[] { "hora_fin_refrigerio", "hora_inicio_refrigerio" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 3L,
                columns: new[] { "hora_fin_refrigerio", "hora_inicio_refrigerio" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 4L,
                columns: new[] { "hora_fin_refrigerio", "hora_inicio_refrigerio" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 5L,
                columns: new[] { "hora_fin_refrigerio", "hora_inicio_refrigerio" },
                values: new object[] { null, null });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "hora_fin_refrigerio",
                table: "version_turno");

            migrationBuilder.DropColumn(
                name: "hora_inicio_refrigerio",
                table: "version_turno");

            migrationBuilder.DropColumn(
                name: "hora_fin_refrigerio",
                table: "turno");

            migrationBuilder.DropColumn(
                name: "hora_inicio_refrigerio",
                table: "turno");
        }
    }
}
