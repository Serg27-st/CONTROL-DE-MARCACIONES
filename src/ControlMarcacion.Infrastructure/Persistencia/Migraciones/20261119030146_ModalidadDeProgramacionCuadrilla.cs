using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    public partial class ModalidadDeProgramacionCuadrilla : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // La restricción en la columna permite a SQLite conservar la tabla, sus
            // referencias y sus índices sin reconstruirlos.
            migrationBuilder.Sql("""
                ALTER TABLE "programacion_cuadrilla"
                    ADD COLUMN "modalidad" INTEGER NOT NULL DEFAULT 0
                    CONSTRAINT "CK_programacion_cuadrilla_modalidad" CHECK ("modalidad" IN (0, 1));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Una versión anterior no puede representar una rotación automática.
            migrationBuilder.Sql("""
                CREATE TEMP TABLE "__validacion_reversion_modalidad" (
                    "finita" INTEGER CONSTRAINT "CK_reversion_sin_rotaciones_automaticas" CHECK ("finita" = 0)
                );
                INSERT INTO "__validacion_reversion_modalidad" ("finita")
                    SELECT 1 FROM "programacion_cuadrilla" WHERE "modalidad" = 1 LIMIT 1;
                DROP TABLE "__validacion_reversion_modalidad";
                ALTER TABLE "programacion_cuadrilla" DROP COLUMN "modalidad";
                """);
        }
    }
}
