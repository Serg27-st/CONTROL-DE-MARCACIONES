using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    public partial class TrasladosTemporalesDeCuadrilla : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "traslado_temporal_cuadrilla",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    trabajador_id = table.Column<long>(type: "INTEGER", nullable: false),
                    planta_id = table.Column<long>(type: "INTEGER", nullable: false),
                    periodo_laboral_id = table.Column<long>(type: "INTEGER", nullable: false),
                    cuadrilla_origen_id = table.Column<long>(type: "INTEGER", nullable: false),
                    cuadrilla_destino_id = table.Column<long>(type: "INTEGER", nullable: false),
                    desde = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    hasta = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    inicio_origen = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    fin_origen = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    asignacion_origen_id = table.Column<long>(type: "INTEGER", nullable: false),
                    asignacion_destino_id = table.Column<long>(type: "INTEGER", nullable: false),
                    asignacion_retorno_id = table.Column<long>(type: "INTEGER", nullable: true),
                    autorizado_por_usuario = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    autorizado_en = table.Column<DateTime>(type: "TEXT", nullable: false),
                    motivo = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    impacto_json = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    creado_en = table.Column<DateTime>(type: "TEXT", nullable: false),
                    creado_por = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    modificado_en = table.Column<DateTime>(type: "TEXT", nullable: true),
                    modificado_por = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    activo = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_traslado_temporal_cuadrilla", x => x.id);
                    table.CheckConstraint("CK_traslado_temporal_cuadrilla_autorizacion", "length(trim(autorizado_por_usuario)) > 0 AND length(trim(motivo)) > 0");
                    table.CheckConstraint("CK_traslado_temporal_cuadrilla_fechas", "inicio_origen <= desde AND desde <= hasta AND (fin_origen IS NULL OR hasta <= fin_origen)");
                    table.CheckConstraint("CK_traslado_temporal_cuadrilla_grupos", "cuadrilla_origen_id <> cuadrilla_destino_id");
                    table.CheckConstraint("CK_traslado_temporal_cuadrilla_impacto", "json_valid(impacto_json) AND json_type(impacto_json) = 'array'");
                    table.ForeignKey(
                        name: "fk_traslado_temporal_cuadrilla_asignacion_turno_asignacion_destino_id",
                        column: x => x.asignacion_destino_id,
                        principalTable: "asignacion_turno",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_traslado_temporal_cuadrilla_asignacion_turno_asignacion_origen_id",
                        column: x => x.asignacion_origen_id,
                        principalTable: "asignacion_turno",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_traslado_temporal_cuadrilla_asignacion_turno_asignacion_retorno_id",
                        column: x => x.asignacion_retorno_id,
                        principalTable: "asignacion_turno",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_traslado_temporal_cuadrilla_cuadrilla_cuadrilla_destino_id",
                        column: x => x.cuadrilla_destino_id,
                        principalTable: "cuadrilla",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_traslado_temporal_cuadrilla_cuadrilla_cuadrilla_origen_id",
                        column: x => x.cuadrilla_origen_id,
                        principalTable: "cuadrilla",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_traslado_temporal_cuadrilla_periodo_laboral_periodo_laboral_id",
                        column: x => x.periodo_laboral_id,
                        principalTable: "periodo_laboral",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_traslado_temporal_cuadrilla_planta_planta_id",
                        column: x => x.planta_id,
                        principalTable: "planta",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_traslado_temporal_cuadrilla_trabajador_trabajador_id",
                        column: x => x.trabajador_id,
                        principalTable: "trabajador",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_traslado_temporal_cuadrilla_asignacion_destino_id",
                table: "traslado_temporal_cuadrilla",
                column: "asignacion_destino_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_traslado_temporal_cuadrilla_asignacion_origen_id",
                table: "traslado_temporal_cuadrilla",
                column: "asignacion_origen_id");

            migrationBuilder.CreateIndex(
                name: "ix_traslado_temporal_cuadrilla_asignacion_retorno_id",
                table: "traslado_temporal_cuadrilla",
                column: "asignacion_retorno_id");

            migrationBuilder.CreateIndex(
                name: "ix_traslado_temporal_cuadrilla_cuadrilla_destino_id",
                table: "traslado_temporal_cuadrilla",
                column: "cuadrilla_destino_id");

            migrationBuilder.CreateIndex(
                name: "ix_traslado_temporal_cuadrilla_cuadrilla_origen_id",
                table: "traslado_temporal_cuadrilla",
                column: "cuadrilla_origen_id");

            migrationBuilder.CreateIndex(
                name: "ix_traslado_temporal_cuadrilla_periodo_laboral_id",
                table: "traslado_temporal_cuadrilla",
                column: "periodo_laboral_id");

            migrationBuilder.CreateIndex(
                name: "ix_traslado_temporal_cuadrilla_planta_id",
                table: "traslado_temporal_cuadrilla",
                column: "planta_id");

            migrationBuilder.CreateIndex(
                name: "ix_traslado_temporal_cuadrilla_trabajador_id_desde_hasta",
                table: "traslado_temporal_cuadrilla",
                columns: new[] { "trabajador_id", "desde", "hasta" });

            migrationBuilder.Sql("""
                CREATE TRIGGER tr_traslado_temporal_cuadrilla_insertar
                BEFORE INSERT ON traslado_temporal_cuadrilla
                BEGIN
                    SELECT CASE WHEN EXISTS (
                        SELECT 1 FROM traslado_temporal_cuadrilla t
                        WHERE t.trabajador_id = NEW.trabajador_id AND t.desde <= NEW.hasta AND t.hasta >= NEW.desde
                    ) THEN RAISE(ABORT, 'traslado_temporal_cuadrilla: solape') END;

                    SELECT CASE WHEN NOT EXISTS (
                        SELECT 1 FROM cuadrilla a JOIN cuadrilla b ON b.id = NEW.cuadrilla_destino_id
                        JOIN periodo_laboral v ON v.id = NEW.periodo_laboral_id
                        WHERE a.id = NEW.cuadrilla_origen_id AND a.planta_id = NEW.planta_id AND b.planta_id = NEW.planta_id
                          AND a.activo = 1 AND b.activo = 1 AND v.trabajador_id = NEW.trabajador_id
                          AND v.fecha_ingreso <= NEW.desde AND (v.fecha_cese IS NULL OR v.fecha_cese >= NEW.hasta)
                    ) THEN RAISE(ABORT, 'traslado_temporal_cuadrilla: cuadrillas o vinculo incompatibles') END;

                    SELECT CASE WHEN NOT EXISTS (
                        SELECT 1 FROM asignacion_turno a
                        WHERE a.id = NEW.asignacion_destino_id AND a.trabajador_id = NEW.trabajador_id
                          AND a.cuadrilla_id = NEW.cuadrilla_destino_id AND a.fecha_inicio = NEW.desde AND a.fecha_fin = NEW.hasta
                    ) OR EXISTS (
                        SELECT 1 FROM asignacion_turno a
                        WHERE a.trabajador_id = NEW.trabajador_id AND a.id <> NEW.asignacion_destino_id
                          AND a.fecha_inicio <= NEW.hasta AND (a.fecha_fin IS NULL OR a.fecha_fin >= NEW.desde)
                    ) THEN RAISE(ABORT, 'traslado_temporal_cuadrilla: destino incompatible o solapado') END;

                    SELECT CASE WHEN (NEW.inicio_origen = NEW.desde AND NEW.asignacion_origen_id <> NEW.asignacion_destino_id)
                      OR (NEW.inicio_origen < NEW.desde AND NOT EXISTS (
                        SELECT 1 FROM asignacion_turno a
                        WHERE a.id = NEW.asignacion_origen_id AND a.trabajador_id = NEW.trabajador_id
                          AND a.cuadrilla_id = NEW.cuadrilla_origen_id AND a.fecha_inicio = NEW.inicio_origen
                          AND a.fecha_fin = date(NEW.desde, '-1 day')
                    )) THEN RAISE(ABORT, 'traslado_temporal_cuadrilla: origen incompatible') END;

                    SELECT CASE WHEN (NEW.fin_origen = NEW.hasta AND NEW.asignacion_retorno_id IS NOT NULL)
                      OR ((NEW.fin_origen IS NULL OR NEW.fin_origen > NEW.hasta) AND NOT EXISTS (
                        SELECT 1 FROM asignacion_turno a
                        WHERE a.id = NEW.asignacion_retorno_id AND a.trabajador_id = NEW.trabajador_id
                          AND a.cuadrilla_id = NEW.cuadrilla_origen_id AND a.fecha_inicio = date(NEW.hasta, '+1 day')
                          AND a.fecha_fin IS NEW.fin_origen
                    )) THEN RAISE(ABORT, 'traslado_temporal_cuadrilla: retorno incompatible') END;
                END;

                CREATE TRIGGER tr_traslado_temporal_cuadrilla_conservar_update
                BEFORE UPDATE ON traslado_temporal_cuadrilla
                BEGIN
                    SELECT RAISE(ABORT, 'traslado_temporal_cuadrilla: historial inmutable');
                END;

                CREATE TRIGGER tr_traslado_temporal_cuadrilla_conservar_delete
                BEFORE DELETE ON traslado_temporal_cuadrilla
                BEGIN
                    SELECT RAISE(ABORT, 'traslado_temporal_cuadrilla: historial inmutable');
                END;

                CREATE TRIGGER tr_traslado_temporal_cuadrilla_asignacion_insertar
                BEFORE INSERT ON asignacion_turno
                WHEN EXISTS (
                    SELECT 1 FROM traslado_temporal_cuadrilla t
                    WHERE t.trabajador_id = NEW.trabajador_id
                      AND NEW.fecha_inicio <= t.hasta AND (NEW.fecha_fin IS NULL OR NEW.fecha_fin >= t.desde)
                )
                BEGIN
                    SELECT RAISE(ABORT, 'traslado_temporal_cuadrilla: nueva asignacion solapada');
                END;

                CREATE TRIGGER tr_traslado_temporal_cuadrilla_asignacion_actualizar
                BEFORE UPDATE OF trabajador_id, cuadrilla_id, turno_id, fecha_inicio, fecha_fin, activo ON asignacion_turno
                WHEN EXISTS (
                    SELECT 1 FROM traslado_temporal_cuadrilla t
                    WHERE (t.asignacion_destino_id = OLD.id AND (
                        NEW.trabajador_id IS NOT OLD.trabajador_id OR NEW.cuadrilla_id IS NOT OLD.cuadrilla_id
                        OR NEW.turno_id IS NOT OLD.turno_id OR NEW.fecha_inicio IS NOT OLD.fecha_inicio
                        OR NEW.fecha_fin IS NOT OLD.fecha_fin OR NEW.activo IS NOT OLD.activo))
                    OR (t.asignacion_destino_id <> OLD.id AND t.trabajador_id = NEW.trabajador_id
                        AND NEW.fecha_inicio <= t.hasta AND (NEW.fecha_fin IS NULL OR NEW.fecha_fin >= t.desde))
                )
                BEGIN
                    SELECT RAISE(ABORT, 'traslado_temporal_cuadrilla: asignacion incompatible con tramo confirmado');
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER tr_traslado_temporal_cuadrilla_asignacion_insertar;
                DROP TRIGGER tr_traslado_temporal_cuadrilla_asignacion_actualizar;
                """);
            migrationBuilder.DropTable(
                name: "traslado_temporal_cuadrilla");
        }
    }
}
