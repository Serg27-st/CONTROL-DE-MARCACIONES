using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    public partial class SustitucionesTemporalesDeCuadrilla : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sustitucion_temporal_cuadrilla",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    cuadrilla_id = table.Column<long>(type: "INTEGER", nullable: false),
                    desde = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    hasta = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    creado_en = table.Column<DateTime>(type: "TEXT", nullable: false),
                    creado_por = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    modificado_en = table.Column<DateTime>(type: "TEXT", nullable: true),
                    modificado_por = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    activo = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sustitucion_temporal_cuadrilla", x => x.id);
                    table.CheckConstraint("CK_sustitucion_cuadrilla_fechas", "desde <= hasta");
                    table.ForeignKey(
                        name: "fk_sustitucion_temporal_cuadrilla_cuadrilla_cuadrilla_id",
                        column: x => x.cuadrilla_id,
                        principalTable: "cuadrilla",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "derivacion_programacion_cuadrilla",
                columns: table => new
                {
                    sustitucion_id = table.Column<long>(type: "INTEGER", nullable: false),
                    fuente_id = table.Column<long>(type: "INTEGER", nullable: false),
                    resultante_id = table.Column<long>(type: "INTEGER", nullable: false),
                    tipo = table.Column<int>(type: "INTEGER", nullable: false),
                    ultimo_cambio_ordinario_fuente = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_derivacion_programacion_cuadrilla", x => new { x.sustitucion_id, x.resultante_id, x.fuente_id, x.tipo });
                    table.CheckConstraint("CK_derivacion_cuadrilla_valida", "fuente_id <> resultante_id AND tipo IN (1, 2, 3)");
                    table.ForeignKey(
                        name: "fk_derivacion_programacion_cuadrilla_programacion_cuadrilla_fuente_id",
                        column: x => x.fuente_id,
                        principalTable: "programacion_cuadrilla",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_derivacion_programacion_cuadrilla_programacion_cuadrilla_resultante_id",
                        column: x => x.resultante_id,
                        principalTable: "programacion_cuadrilla",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_derivacion_programacion_cuadrilla_sustitucion_temporal_cuadrilla_sustitucion_id",
                        column: x => x.sustitucion_id,
                        principalTable: "sustitucion_temporal_cuadrilla",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "impacto_sustitucion_cuadrilla",
                columns: table => new
                {
                    sustitucion_id = table.Column<long>(type: "INTEGER", nullable: false),
                    trabajador_id = table.Column<long>(type: "INTEGER", nullable: false),
                    desde = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    hasta = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    antes = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    despues = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    por_continuidad = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_impacto_sustitucion_cuadrilla", x => new { x.sustitucion_id, x.trabajador_id, x.desde });
                    table.CheckConstraint("CK_impacto_sustitucion_cuadrilla_valido", "desde <= hasta AND antes <> despues");
                    table.ForeignKey(
                        name: "fk_impacto_sustitucion_cuadrilla_sustitucion_temporal_cuadrilla_sustitucion_id",
                        column: x => x.sustitucion_id,
                        principalTable: "sustitucion_temporal_cuadrilla",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_impacto_sustitucion_cuadrilla_trabajador_trabajador_id",
                        column: x => x.trabajador_id,
                        principalTable: "trabajador",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_derivacion_programacion_cuadrilla_fuente_id",
                table: "derivacion_programacion_cuadrilla",
                column: "fuente_id");

            migrationBuilder.CreateIndex(
                name: "ix_derivacion_programacion_cuadrilla_resultante_id",
                table: "derivacion_programacion_cuadrilla",
                column: "resultante_id");

            migrationBuilder.CreateIndex(
                name: "ix_impacto_sustitucion_cuadrilla_trabajador_id_desde_hasta",
                table: "impacto_sustitucion_cuadrilla",
                columns: new[] { "trabajador_id", "desde", "hasta" });

            migrationBuilder.CreateIndex(
                name: "ix_sustitucion_temporal_cuadrilla_cuadrilla_id",
                table: "sustitucion_temporal_cuadrilla",
                column: "cuadrilla_id");

            migrationBuilder.Sql("""
                CREATE TRIGGER tr_derivacion_cuadrilla_validar
                BEFORE INSERT ON derivacion_programacion_cuadrilla
                WHEN NOT EXISTS (
                    SELECT 1 FROM sustitucion_temporal_cuadrilla s
                    JOIN programacion_cuadrilla f ON f.id = NEW.fuente_id AND f.cuadrilla_id = s.cuadrilla_id
                    JOIN programacion_cuadrilla r ON r.id = NEW.resultante_id AND r.cuadrilla_id = s.cuadrilla_id
                    WHERE s.id = NEW.sustitucion_id AND (
                        (NEW.tipo = 1 AND f.tipo_vigencia = 1 AND r.tipo_vigencia = 1
                            AND f.programacion_origen_id = r.programacion_origen_id
                            AND f.modalidad = r.modalidad AND f.fecha_ancla = r.fecha_ancla
                            AND r.fecha_inicio >= f.fecha_inicio AND r.fecha_fin <= f.fecha_fin
                            AND (r.fecha_fin < s.desde OR r.fecha_inicio > s.hasta))
                        OR (NEW.tipo = 2 AND r.tipo_vigencia = 1
                            AND r.fecha_inicio = s.desde AND r.fecha_fin = s.hasta
                            AND f.fecha_inicio <= s.hasta AND (f.fecha_fin IS NULL OR f.fecha_fin >= s.desde
                                OR (f.activo AND f.fecha_fin = date(s.desde, '-1 day'))))
                        OR (NEW.tipo = 3 AND f.tipo_vigencia = 2 AND r.tipo_vigencia = 2
                            AND f.modalidad = r.modalidad AND f.fecha_ancla = r.fecha_ancla
                            AND r.fecha_inicio >= f.fecha_inicio AND (f.fecha_fin IS NULL OR r.fecha_fin <= f.fecha_fin))
                    )
                ) OR EXISTS (
                    WITH RECURSIVE origenes(id) AS (
                        SELECT NEW.fuente_id
                        UNION
                        SELECT d.fuente_id FROM derivacion_programacion_cuadrilla d JOIN origenes o ON d.resultante_id = o.id
                        UNION
                        SELECT p.programacion_origen_id FROM programacion_cuadrilla p JOIN origenes o ON p.id = o.id
                        WHERE p.programacion_origen_id IS NOT NULL
                    )
                    SELECT 1 FROM origenes WHERE id = NEW.resultante_id
                )
                BEGIN
                    SELECT RAISE(ABORT, 'derivacion de programacion: fuente incompatible o ciclo');
                END;

                CREATE TRIGGER tr_derivacion_cuadrilla_inmutable
                BEFORE UPDATE ON derivacion_programacion_cuadrilla
                BEGIN
                    SELECT RAISE(ABORT, 'derivacion de programacion: inmutable');
                END;

                CREATE TRIGGER tr_sustitucion_cuadrilla_inmutable
                BEFORE UPDATE ON sustitucion_temporal_cuadrilla
                BEGIN
                    SELECT RAISE(ABORT, 'sustitucion de programacion: inmutable');
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TEMP TABLE __validacion_reversion_sustituciones (
                    sin_sustituciones INTEGER CONSTRAINT CK_reversion_sin_sustituciones CHECK (sin_sustituciones = 0)
                );
                INSERT INTO __validacion_reversion_sustituciones (sin_sustituciones)
                    SELECT 1 FROM sustitucion_temporal_cuadrilla LIMIT 1;
                DROP TABLE __validacion_reversion_sustituciones;
                """);

            migrationBuilder.DropTable(
                name: "derivacion_programacion_cuadrilla");

            migrationBuilder.DropTable(
                name: "impacto_sustitucion_cuadrilla");

            migrationBuilder.DropTable(
                name: "sustitucion_temporal_cuadrilla");
        }
    }
}
