using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    public partial class AmpliarVentanaIngresoDiu : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "turno",
                keyColumn: "id",
                keyValue: 1L,
                column: "minutos_anticipacion_entrada",
                value: 45);

            migrationBuilder.UpdateData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 6L,
                column: "minutos_anticipacion_entrada",
                value: 45);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "turno",
                keyColumn: "id",
                keyValue: 1L,
                column: "minutos_anticipacion_entrada",
                value: 15);

            migrationBuilder.UpdateData(
                table: "version_turno",
                keyColumn: "id",
                keyValue: 6L,
                column: "minutos_anticipacion_entrada",
                value: 15);
        }
    }
}
