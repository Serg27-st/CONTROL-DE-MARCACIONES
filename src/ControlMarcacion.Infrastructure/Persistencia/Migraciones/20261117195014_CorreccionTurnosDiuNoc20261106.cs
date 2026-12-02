using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    public partial class CorreccionTurnosDiuNoc20261106 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "turno",
                keyColumn: "id",
                keyValue: 1L,
                columns: new[] { "hora_fin", "minutos_jornada_ordinaria", "minutos_refrigerio", "minutos_tolerancia" },
                values: new object[] { new TimeOnly(17, 21, 0), 576, 45, 0 });

            migrationBuilder.UpdateData(
                table: "turno",
                keyColumn: "id",
                keyValue: 2L,
                columns: new[] { "hora_fin", "minutos_jornada_ordinaria", "minutos_refrigerio", "minutos_tolerancia" },
                values: new object[] { new TimeOnly(5, 21, 0), 576, 45, 0 });

            migrationBuilder.UpdateData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 1L,
                column: "fecha_fin",
                value: new DateOnly(2026, 11, 5));

            migrationBuilder.UpdateData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 2L,
                column: "fecha_fin",
                value: new DateOnly(2026, 11, 5));

            migrationBuilder.InsertData(
                table: "version_turno",
                columns: new[] { "id", "activo", "creado_en", "creado_por", "dias_aplicables", "fecha_fin", "fecha_inicio", "hora_fin", "hora_fin_refrigerio", "hora_inicio", "hora_inicio_refrigerio", "minutos_anticipacion_entrada", "minutos_anticipacion_salida", "minutos_gracia_salida", "minutos_jornada_ordinaria", "minutos_refrigerio", "minutos_tolerancia", "modificado_en", "modificado_por", "turno_id", "umbral_salida_refrigerio" },
                values: new object[,]
                {
                    { 6L, true, new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), null, "LunesASabado", null, new DateOnly(2026, 11, 6), new TimeOnly(17, 21, 0), null, new TimeOnly(7, 0, 0), null, 15, 5, 0, 576, 45, 0, null, null, 1L, null },
                    { 7L, true, new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), null, "LunesASabado", null, new DateOnly(2026, 11, 6), new TimeOnly(5, 21, 0), null, new TimeOnly(19, 0, 0), null, 15, 5, 0, 576, 45, 0, null, null, 2L, null }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 6L);

            migrationBuilder.DeleteData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 7L);

            migrationBuilder.UpdateData(
                table: "turno",
                keyColumn: "id",
                keyValue: 1L,
                columns: new[] { "hora_fin", "minutos_jornada_ordinaria", "minutos_refrigerio", "minutos_tolerancia" },
                values: new object[] { new TimeOnly(17, 22, 0), 480, 0, 5 });

            migrationBuilder.UpdateData(
                table: "turno",
                keyColumn: "id",
                keyValue: 2L,
                columns: new[] { "hora_fin", "minutos_jornada_ordinaria", "minutos_refrigerio", "minutos_tolerancia" },
                values: new object[] { new TimeOnly(5, 22, 0), 480, 0, 5 });

            migrationBuilder.UpdateData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 1L,
                column: "fecha_fin",
                value: null);

            migrationBuilder.UpdateData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 2L,
                column: "fecha_fin",
                value: null);
        }
    }
}
