using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    /// <remarks>
    /// Siembra idempotente (vía <c>InsertData</c>) de los cinco aparatos ZKTeco iniciales:
    /// INTRACAN-01, DETERGENTES-01, TUMI-01, PLANTA1-AL, PLANTA1-MZ. Las series van en
    /// NULL — se aprenden del primer archivo cargado. Ids ≥ 10 para no chocar con el
    /// EQ-MIG (Id=1) que creó <c>EquipoMarcadorComoIdentidad</c> en instalaciones
    /// existentes.
    /// </remarks>
    public partial class EquiposBiometricosDefinitivos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "equipo_marcador",
                columns: new[] { "id", "activo", "codigo", "creado_en", "creado_por", "descripcion", "modificado_en", "modificado_por", "nombre", "planta_id", "serie" },
                values: new object[,]
                {
                    { 10L, true, "INTRACAN-01", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), null, null, null, null, "Intracan / 20 mil", 2L, null },
                    { 11L, true, "DETERGENTES-01", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), null, null, null, null, "Detergentes Lurín", 1L, null },
                    { 12L, true, "TUMI-01", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), null, null, null, null, "Tumi", 4L, null },
                    { 13L, true, "PLANTA1-AL", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), null, null, null, null, "Planta 1 — Apellidos A-L", 3L, null },
                    { 14L, true, "PLANTA1-MZ", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), null, null, null, null, "Planta 1 — Apellidos M-Z", 3L, null }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "equipo_marcador",
                keyColumn: "id",
                keyValue: 10L);

            migrationBuilder.DeleteData(
                table: "equipo_marcador",
                keyColumn: "id",
                keyValue: 11L);

            migrationBuilder.DeleteData(
                table: "equipo_marcador",
                keyColumn: "id",
                keyValue: 12L);

            migrationBuilder.DeleteData(
                table: "equipo_marcador",
                keyColumn: "id",
                keyValue: 13L);

            migrationBuilder.DeleteData(
                table: "equipo_marcador",
                keyColumn: "id",
                keyValue: 14L);
        }
    }
}
