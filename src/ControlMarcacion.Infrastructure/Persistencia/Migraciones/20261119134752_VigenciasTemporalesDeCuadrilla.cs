using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    public partial class VigenciasTemporalesDeCuadrilla : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Columnas aditivas para conservar la tabla y las referencias de sus tramos.
            migrationBuilder.Sql("""
                ALTER TABLE "programacion_cuadrilla" ADD COLUMN "programacion_origen_id" INTEGER
                    CONSTRAINT "fk_programacion_cuadrilla_programacion_cuadrilla_programacion_origen_id"
                    REFERENCES "programacion_cuadrilla" ("id") ON DELETE RESTRICT;
                ALTER TABLE "programacion_cuadrilla" ADD COLUMN "tipo_vigencia" INTEGER NOT NULL DEFAULT 0
                    CONSTRAINT "CK_programacion_cuadrilla_tipo_vigencia" CHECK (
                        (tipo_vigencia = 0 AND programacion_origen_id IS NULL) OR
                        (tipo_vigencia IN (1, 2) AND programacion_origen_id IS NOT NULL
                            AND programacion_origen_id <> id AND
                            (tipo_vigencia <> 1 OR (fecha_fin IS NOT NULL AND fecha_fin >= fecha_inicio)))
                    );
                """);

            migrationBuilder.CreateIndex(
                name: "ix_programacion_cuadrilla_programacion_origen_id",
                table: "programacion_cuadrilla",
                column: "programacion_origen_id");

            migrationBuilder.Sql("""
                CREATE TRIGGER "tr_programacion_cuadrilla_origen_insert"
                BEFORE INSERT ON "programacion_cuadrilla"
                WHEN NEW.tipo_vigencia IN (1, 2) AND NOT EXISTS (
                    SELECT 1 FROM "programacion_cuadrilla" origen
                    WHERE origen.id = NEW.programacion_origen_id AND origen.cuadrilla_id = NEW.cuadrilla_id
                    AND (
                        (NEW.tipo_vigencia = 1 AND origen.tipo_vigencia IN (0, 2))
                        OR (NEW.tipo_vigencia = 2 AND origen.tipo_vigencia = 1
                            AND NEW.fecha_inicio = date(origen.fecha_fin, '+1 day')
                            AND EXISTS (
                                SELECT 1 FROM "programacion_cuadrilla" habitual
                                WHERE habitual.id = origen.programacion_origen_id
                                AND habitual.fecha_ancla = NEW.fecha_ancla AND habitual.modalidad = NEW.modalidad
                            )
                            AND NOT EXISTS (
                                SELECT 1 FROM "programacion_cuadrilla" retorno
                                WHERE retorno.programacion_origen_id = origen.id AND retorno.tipo_vigencia = 2
                            )
                        )
                    )
                )
                BEGIN
                    SELECT RAISE(ABORT, 'programacion_cuadrilla: origen incompatible');
                END;
                CREATE TRIGGER "tr_programacion_cuadrilla_origen_update"
                BEFORE UPDATE OF tipo_vigencia, programacion_origen_id, cuadrilla_id, fecha_inicio, fecha_fin
                ON "programacion_cuadrilla"
                WHEN NEW.tipo_vigencia IS NOT OLD.tipo_vigencia
                    OR NEW.programacion_origen_id IS NOT OLD.programacion_origen_id
                    OR (NEW.cuadrilla_id IS NOT OLD.cuadrilla_id AND
                        (OLD.tipo_vigencia <> 0 OR EXISTS (
                            SELECT 1 FROM "programacion_cuadrilla" hija WHERE hija.programacion_origen_id = OLD.id
                        )))
                    OR (OLD.tipo_vigencia <> 0 AND NEW.fecha_inicio IS NOT OLD.fecha_inicio)
                    OR (OLD.tipo_vigencia = 1 AND NEW.fecha_fin IS NOT OLD.fecha_fin)
                BEGIN
                    SELECT RAISE(ABORT, 'programacion_cuadrilla: procedencia inmutable');
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TEMP TABLE "__validacion_reversion_vigencias" (
                    habitual INTEGER CONSTRAINT "CK_reversion_sin_vigencias_derivadas" CHECK (habitual = 0)
                );
                INSERT INTO "__validacion_reversion_vigencias" (habitual)
                    SELECT 1 FROM "programacion_cuadrilla" WHERE tipo_vigencia <> 0 LIMIT 1;
                DROP TABLE "__validacion_reversion_vigencias";
                DROP TRIGGER "tr_programacion_cuadrilla_origen_insert";
                DROP TRIGGER "tr_programacion_cuadrilla_origen_update";
                DROP INDEX "ix_programacion_cuadrilla_programacion_origen_id";
                ALTER TABLE "programacion_cuadrilla" DROP COLUMN "tipo_vigencia";
                ALTER TABLE "programacion_cuadrilla" DROP COLUMN "programacion_origen_id";
                """);
        }
    }
}
