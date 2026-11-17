using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    public partial class UmbralSalidaRefrigerio : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<TimeOnly>(
                name: "umbral_salida_refrigerio",
                table: "version_turno",
                type: "TEXT",
                nullable: true);

            migrationBuilder.UpdateData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 1L,
                column: "umbral_salida_refrigerio",
                value: null);

            migrationBuilder.UpdateData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 2L,
                column: "umbral_salida_refrigerio",
                value: null);

            migrationBuilder.UpdateData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 3L,
                column: "umbral_salida_refrigerio",
                value: null);

            migrationBuilder.UpdateData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 4L,
                column: "umbral_salida_refrigerio",
                value: null);

            migrationBuilder.UpdateData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 5L,
                column: "umbral_salida_refrigerio",
                value: null);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "umbral_salida_refrigerio",
                table: "version_turno");
        }
    }
}
