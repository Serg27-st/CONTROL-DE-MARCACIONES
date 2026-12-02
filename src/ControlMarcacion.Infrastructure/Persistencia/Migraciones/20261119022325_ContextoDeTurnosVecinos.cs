using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    /// <summary>
    /// F5-B3.1. Agrega a <c>tareo_diario</c> el contexto de turnos vecinos con que se calculó cada día: una
    /// marca de captura (falso por omisión: las filas existentes no se inventan) y los turnos del día
    /// anterior y siguiente. Aditiva y nula: no toca ningún dato, y revertirla solo quita las tres columnas.
    /// </summary>
    public partial class ContextoDeTurnosVecinos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "contexto_vecinos_capturado",
                table: "tareo_diario",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "turno_dia_anterior_id",
                table: "tareo_diario",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "turno_dia_siguiente_id",
                table: "tareo_diario",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "contexto_vecinos_capturado",
                table: "tareo_diario");

            migrationBuilder.DropColumn(
                name: "turno_dia_anterior_id",
                table: "tareo_diario");

            migrationBuilder.DropColumn(
                name: "turno_dia_siguiente_id",
                table: "tareo_diario");
        }
    }
}
