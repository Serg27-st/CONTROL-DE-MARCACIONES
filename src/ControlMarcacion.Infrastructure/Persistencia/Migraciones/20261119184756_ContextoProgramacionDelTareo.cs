using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    public partial class ContextoProgramacionDelTareo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "contexto_programacion_json",
                table: "tareo_diario",
                type: "TEXT",
                maxLength: 12000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TEMP TABLE __validacion_reversion_contexto_tareo (
                    sin_contexto INTEGER CONSTRAINT CK_reversion_sin_contexto_tareo CHECK (sin_contexto = 0)
                );
                INSERT INTO __validacion_reversion_contexto_tareo (sin_contexto)
                    SELECT 1 FROM tareo_diario WHERE contexto_programacion_json IS NOT NULL LIMIT 1;
                DROP TABLE __validacion_reversion_contexto_tareo;
                """);

            migrationBuilder.DropColumn(
                name: "contexto_programacion_json",
                table: "tareo_diario");
        }
    }
}
