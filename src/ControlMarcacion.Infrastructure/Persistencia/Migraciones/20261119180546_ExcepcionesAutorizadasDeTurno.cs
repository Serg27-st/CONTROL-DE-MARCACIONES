using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    public partial class ExcepcionesAutorizadasDeTurno : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "excepcion_turno",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    trabajador_id = table.Column<long>(type: "INTEGER", nullable: false),
                    periodo_laboral_id = table.Column<long>(type: "INTEGER", nullable: false),
                    planta_id = table.Column<long>(type: "INTEGER", nullable: false),
                    fecha_inicio = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    fecha_fin = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    turno_id = table.Column<long>(type: "INTEGER", nullable: false),
                    solicitud_origen_id = table.Column<long>(type: "INTEGER", nullable: true),
                    autorizado_por_usuario = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    autorizado_en = table.Column<DateTime>(type: "TEXT", nullable: false),
                    motivo_autorizacion = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    estado = table.Column<int>(type: "INTEGER", nullable: false),
                    version = table.Column<int>(type: "INTEGER", nullable: false),
                    reemplaza_excepcion_id = table.Column<long>(type: "INTEGER", nullable: true),
                    creado_en = table.Column<DateTime>(type: "TEXT", nullable: false),
                    creado_por = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    modificado_en = table.Column<DateTime>(type: "TEXT", nullable: true),
                    modificado_por = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_excepcion_turno", x => x.id);
                    table.CheckConstraint("CK_excepcion_turno_autorizacion", "length(trim(autorizado_por_usuario)) > 0 AND length(trim(motivo_autorizacion)) > 0");
                    table.CheckConstraint("CK_excepcion_turno_estado_version", "estado IN (1, 2, 3) AND version >= 0");
                    table.CheckConstraint("CK_excepcion_turno_fechas", "fecha_fin >= fecha_inicio");
                    table.CheckConstraint("CK_excepcion_turno_reemplazo", "reemplaza_excepcion_id <> id");
                    table.ForeignKey(
                        name: "fk_excepcion_turno_excepcion_turno_reemplaza_excepcion_id",
                        column: x => x.reemplaza_excepcion_id,
                        principalTable: "excepcion_turno",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_excepcion_turno_periodo_laboral_periodo_laboral_id",
                        column: x => x.periodo_laboral_id,
                        principalTable: "periodo_laboral",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_excepcion_turno_planta_planta_id",
                        column: x => x.planta_id,
                        principalTable: "planta",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_excepcion_turno_solicitud_cambio_turno_solicitud_origen_id",
                        column: x => x.solicitud_origen_id,
                        principalTable: "solicitud_cambio_turno",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_excepcion_turno_trabajador_trabajador_id",
                        column: x => x.trabajador_id,
                        principalTable: "trabajador",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_excepcion_turno_turno_turno_id",
                        column: x => x.turno_id,
                        principalTable: "turno",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_excepcion_turno_periodo_laboral_id",
                table: "excepcion_turno",
                column: "periodo_laboral_id");

            migrationBuilder.CreateIndex(
                name: "ix_excepcion_turno_planta_id",
                table: "excepcion_turno",
                column: "planta_id");

            migrationBuilder.CreateIndex(
                name: "ix_excepcion_turno_reemplaza_excepcion_id",
                table: "excepcion_turno",
                column: "reemplaza_excepcion_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_excepcion_turno_solicitud_origen_id",
                table: "excepcion_turno",
                column: "solicitud_origen_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_excepcion_turno_trabajador_id_fecha_inicio_fecha_fin",
                table: "excepcion_turno",
                columns: new[] { "trabajador_id", "fecha_inicio", "fecha_fin" },
                filter: "estado = 1");

            migrationBuilder.CreateIndex(
                name: "ix_excepcion_turno_turno_id",
                table: "excepcion_turno",
                column: "turno_id");

            migrationBuilder.Sql("""
                CREATE TRIGGER tr_excepcion_turno_insertar
                BEFORE INSERT ON excepcion_turno
                BEGIN
                    SELECT CASE WHEN NOT EXISTS (
                        SELECT 1 FROM periodo_laboral v
                        WHERE v.id = NEW.periodo_laboral_id AND v.trabajador_id = NEW.trabajador_id
                            AND v.fecha_ingreso <= NEW.fecha_inicio
                            AND (v.fecha_cese IS NULL OR v.fecha_cese >= NEW.fecha_fin)
                    ) OR EXISTS (
                        SELECT 1 FROM periodo_laboral v
                        WHERE v.trabajador_id = NEW.trabajador_id AND v.id <> NEW.periodo_laboral_id
                            AND v.fecha_ingreso <= NEW.fecha_fin AND (v.fecha_cese IS NULL OR v.fecha_cese >= NEW.fecha_inicio)
                    ) OR NOT EXISTS (
                        SELECT 1 FROM asignacion_planta a
                        WHERE a.periodo_laboral_id = NEW.periodo_laboral_id AND a.planta_id = NEW.planta_id
                            AND a.fecha_inicio <= NEW.fecha_inicio AND (a.fecha_fin IS NULL OR a.fecha_fin >= NEW.fecha_inicio)
                    ) OR EXISTS (
                        SELECT 1 FROM asignacion_planta a
                        WHERE a.periodo_laboral_id = NEW.periodo_laboral_id AND a.fecha_inicio <= NEW.fecha_fin
                            AND (a.fecha_fin IS NULL OR a.fecha_fin >= NEW.fecha_inicio)
                            AND (
                                a.planta_id <> NEW.planta_id
                                OR (a.fecha_fin < NEW.fecha_fin AND NOT EXISTS (
                                    SELECT 1 FROM asignacion_planta b
                                    WHERE b.periodo_laboral_id = a.periodo_laboral_id AND b.planta_id = a.planta_id
                                        AND b.fecha_inicio = date(a.fecha_fin, '+1 day')
                                ))
                                OR EXISTS (
                                    SELECT 1 FROM asignacion_planta b
                                    WHERE b.periodo_laboral_id = a.periodo_laboral_id AND b.id <> a.id
                                        AND b.fecha_inicio <= NEW.fecha_fin AND (b.fecha_fin IS NULL OR b.fecha_fin >= NEW.fecha_inicio)
                                        AND (a.fecha_fin IS NULL OR b.fecha_inicio <= a.fecha_fin)
                                        AND (b.fecha_fin IS NULL OR a.fecha_inicio <= b.fecha_fin)
                                )
                            )
                    ) THEN RAISE(ABORT, 'excepcion_turno: vinculo o planta incompatibles') END;

                    SELECT CASE WHEN NEW.solicitud_origen_id IS NOT NULL AND NOT EXISTS (
                        SELECT 1 FROM solicitud_cambio_turno s
                        WHERE s.id = NEW.solicitud_origen_id AND s.estado = 'Aprobada'
                            AND s.trabajador_id = NEW.trabajador_id AND s.turno_solicitado_id = NEW.turno_id
                            AND s.fecha_efectiva = NEW.fecha_inicio AND s.fecha_efectiva = NEW.fecha_fin
                            AND s.resuelto_por_usuario = NEW.autorizado_por_usuario
                    ) THEN RAISE(ABORT, 'excepcion_turno: solicitud incompatible') END;

                    SELECT CASE WHEN NEW.reemplaza_excepcion_id IS NOT NULL AND NOT EXISTS (
                        SELECT 1 FROM excepcion_turno e
                        WHERE e.id = NEW.reemplaza_excepcion_id AND e.estado = 2
                            AND e.trabajador_id = NEW.trabajador_id AND e.periodo_laboral_id = NEW.periodo_laboral_id
                            AND e.planta_id = NEW.planta_id AND e.fecha_inicio = NEW.fecha_inicio AND e.fecha_fin = NEW.fecha_fin
                    ) THEN RAISE(ABORT, 'excepcion_turno: reemplazo incompatible') END;

                    SELECT CASE WHEN NEW.estado = 1 AND EXISTS (
                        SELECT 1 FROM excepcion_turno e
                        WHERE e.trabajador_id = NEW.trabajador_id AND e.estado = 1
                            AND e.fecha_inicio <= NEW.fecha_fin AND e.fecha_fin >= NEW.fecha_inicio
                    ) THEN RAISE(ABORT, 'excepcion_turno: solape autorizado') END;
                END;

                CREATE TRIGGER tr_excepcion_turno_actualizar
                BEFORE UPDATE ON excepcion_turno
                BEGIN
                    SELECT CASE WHEN NEW.id IS NOT OLD.id OR NEW.trabajador_id IS NOT OLD.trabajador_id
                        OR NEW.periodo_laboral_id IS NOT OLD.periodo_laboral_id OR NEW.planta_id IS NOT OLD.planta_id
                        OR NEW.fecha_inicio IS NOT OLD.fecha_inicio OR NEW.fecha_fin IS NOT OLD.fecha_fin
                        OR NEW.turno_id IS NOT OLD.turno_id OR NEW.solicitud_origen_id IS NOT OLD.solicitud_origen_id
                        OR NEW.reemplaza_excepcion_id IS NOT OLD.reemplaza_excepcion_id
                        OR NEW.autorizado_por_usuario IS NOT OLD.autorizado_por_usuario OR NEW.autorizado_en IS NOT OLD.autorizado_en
                        OR NEW.motivo_autorizacion IS NOT OLD.motivo_autorizacion
                        OR NEW.creado_en IS NOT OLD.creado_en OR NEW.creado_por IS NOT OLD.creado_por
                    THEN RAISE(ABORT, 'excepcion_turno: identidad inmutable') END;

                    SELECT CASE WHEN NEW.estado IS NOT OLD.estado
                        AND (OLD.estado <> 1 OR NEW.estado NOT IN (2, 3) OR NEW.version <> OLD.version + 1)
                    THEN RAISE(ABORT, 'excepcion_turno: transicion o version incompatible') END;
                END;

                CREATE TRIGGER tr_excepcion_turno_conservar
                BEFORE DELETE ON excepcion_turno
                BEGIN
                    SELECT RAISE(ABORT, 'excepcion_turno: historial inmutable');
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TEMP TABLE __validacion_reversion_excepciones (
                    sin_excepciones INTEGER CONSTRAINT CK_reversion_sin_excepciones CHECK (sin_excepciones = 0)
                );
                INSERT INTO __validacion_reversion_excepciones (sin_excepciones) SELECT 1 FROM excepcion_turno LIMIT 1;
                DROP TABLE __validacion_reversion_excepciones;
                """);

            migrationBuilder.DropTable(
                name: "excepcion_turno");
        }
    }
}
