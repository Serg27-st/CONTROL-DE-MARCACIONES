using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    public partial class VersionesFinalesDeTareo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "version_tareo",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    planta_id = table.Column<long>(type: "INTEGER", nullable: false),
                    periodo_id = table.Column<long>(type: "INTEGER", nullable: false),
                    numero = table.Column<int>(type: "INTEGER", nullable: false),
                    planta_nombre = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    periodo_codigo = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    periodo_nombre = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    fecha_inicio = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    fecha_fin = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    razon_social = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    nombre_mes = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    validada_en = table.Column<DateTime>(type: "TEXT", nullable: false),
                    validada_por = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    motivo = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    calculo_mas_antiguo = table.Column<DateTime>(type: "TEXT", nullable: true),
                    pendientes_autorizados = table.Column<int>(type: "INTEGER", nullable: false),
                    motivo_autorizacion = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    version_motor = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    huella_contenido = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    huella_snapshot = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_version_tareo", x => x.id);
                    table.ForeignKey(
                        name: "fk_version_tareo_periodo_periodo_id",
                        column: x => x.periodo_id,
                        principalTable: "periodo",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_version_tareo_planta_planta_id",
                        column: x => x.planta_id,
                        principalTable: "planta",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "entrega_version_tareo",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    version_tareo_id = table.Column<long>(type: "INTEGER", nullable: false),
                    entregada_en = table.Column<DateTime>(type: "TEXT", nullable: false),
                    entregada_por = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    observacion = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_entrega_version_tareo", x => x.id);
                    table.ForeignKey(
                        name: "fk_entrega_version_tareo_version_tareo_version_tareo_id",
                        column: x => x.version_tareo_id,
                        principalTable: "version_tareo",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "version_tareo_trabajador",
                columns: table => new
                {
                    version_tareo_id = table.Column<long>(type: "INTEGER", nullable: false),
                    trabajador_id = table.Column<long>(type: "INTEGER", nullable: false),
                    orden = table.Column<int>(type: "INTEGER", nullable: false),
                    documento = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    apellidos_y_nombres = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    empresa = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    planta = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    centro = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    centro_costo = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    descripcion_ceco = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    area = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    fecha_ingreso = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    fecha_cese = table.Column<DateOnly>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_version_tareo_trabajador", x => new { x.version_tareo_id, x.trabajador_id });
                    table.ForeignKey(
                        name: "fk_version_tareo_trabajador_trabajador_trabajador_id",
                        column: x => x.trabajador_id,
                        principalTable: "trabajador",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_version_tareo_trabajador_version_tareo_version_tareo_id",
                        column: x => x.version_tareo_id,
                        principalTable: "version_tareo",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "version_tareo_anexo",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    version_tareo_id = table.Column<long>(type: "INTEGER", nullable: false),
                    tipo = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    orden = table.Column<int>(type: "INTEGER", nullable: false),
                    trabajador_id = table.Column<long>(type: "INTEGER", nullable: false),
                    mes = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    empresa = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    fecha_inicio = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    fecha_fin = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    dias_en_el_mes = table.Column<int>(type: "INTEGER", nullable: false),
                    dias = table.Column<int>(type: "INTEGER", nullable: false),
                    dias_mes_periodo = table.Column<int>(type: "INTEGER", nullable: false),
                    dias_mes_siguiente = table.Column<int>(type: "INTEGER", nullable: false),
                    fecha_retorno = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    contingencia = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    centro_atencion = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    observacion = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_version_tareo_anexo", x => x.id);
                    table.ForeignKey(
                        name: "fk_version_tareo_anexo_version_tareo_trabajador_version_tareo_id_trabajador_id",
                        columns: x => new { x.version_tareo_id, x.trabajador_id },
                        principalTable: "version_tareo_trabajador",
                        principalColumns: new[] { "version_tareo_id", "trabajador_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_version_tareo_anexo_version_tareo_version_tareo_id",
                        column: x => x.version_tareo_id,
                        principalTable: "version_tareo",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "version_tareo_dia",
                columns: table => new
                {
                    version_tareo_id = table.Column<long>(type: "INTEGER", nullable: false),
                    trabajador_id = table.Column<long>(type: "INTEGER", nullable: false),
                    fecha = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    turno_id = table.Column<long>(type: "INTEGER", nullable: true),
                    codigo_turno = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    estado = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    tipo_incidencia = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    requiere_validacion = table.Column<bool>(type: "INTEGER", nullable: false),
                    entrada_real = table.Column<DateTime>(type: "TEXT", nullable: true),
                    salida_real = table.Column<DateTime>(type: "TEXT", nullable: true),
                    minutos_trabajados = table.Column<int>(type: "INTEGER", nullable: false),
                    minutos_ordinarios = table.Column<int>(type: "INTEGER", nullable: false),
                    minutos_extra25 = table.Column<int>(type: "INTEGER", nullable: false),
                    minutos_extra35 = table.Column<int>(type: "INTEGER", nullable: false),
                    minutos_nocturnos = table.Column<int>(type: "INTEGER", nullable: false),
                    minutos_extra25_nocturnos = table.Column<int>(type: "INTEGER", nullable: false),
                    minutos_extra35_nocturnos = table.Column<int>(type: "INTEGER", nullable: false),
                    minutos_tardanza = table.Column<int>(type: "INTEGER", nullable: false),
                    minutos_salida_anticipada = table.Column<int>(type: "INTEGER", nullable: false),
                    tipo_dia_no_laborable = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    es_descanso_programado = table.Column<bool>(type: "INTEGER", nullable: false),
                    coincidencia_feriado_descanso = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    marcaciones_fuera_ventana = table.Column<int>(type: "INTEGER", nullable: false),
                    codigo_ausencia = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    observacion = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    calculado_en = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_version_tareo_dia", x => new { x.version_tareo_id, x.trabajador_id, x.fecha });
                    table.ForeignKey(
                        name: "fk_version_tareo_dia_turno_turno_id",
                        column: x => x.turno_id,
                        principalTable: "turno",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_version_tareo_dia_version_tareo_trabajador_version_tareo_id_trabajador_id",
                        columns: x => new { x.version_tareo_id, x.trabajador_id },
                        principalTable: "version_tareo_trabajador",
                        principalColumns: new[] { "version_tareo_id", "trabajador_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_version_tareo_dia_version_tareo_version_tareo_id",
                        column: x => x.version_tareo_id,
                        principalTable: "version_tareo",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "uq_entrega_version_tareo_version",
                table: "entrega_version_tareo",
                column: "version_tareo_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_version_tareo_periodo_id",
                table: "version_tareo",
                column: "periodo_id");

            migrationBuilder.CreateIndex(
                name: "uq_version_tareo_planta_periodo_numero",
                table: "version_tareo",
                columns: new[] { "planta_id", "periodo_id", "numero" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_version_tareo_anexo_version_tareo_id_trabajador_id",
                table: "version_tareo_anexo",
                columns: new[] { "version_tareo_id", "trabajador_id" });

            migrationBuilder.CreateIndex(
                name: "uq_version_tareo_anexo_tipo_orden",
                table: "version_tareo_anexo",
                columns: new[] { "version_tareo_id", "tipo", "orden" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_version_tareo_dia_turno_id",
                table: "version_tareo_dia",
                column: "turno_id");

            migrationBuilder.CreateIndex(
                name: "ix_version_tareo_trabajador_trabajador_id",
                table: "version_tareo_trabajador",
                column: "trabajador_id");

            migrationBuilder.CreateIndex(
                name: "uq_version_tareo_trabajador_orden",
                table: "version_tareo_trabajador",
                columns: new[] { "version_tareo_id", "orden" },
                unique: true);

            // Inmutabilidad: una versión final del tareo no se edita ni se elimina. Los triggers
            // son la última defensa —detienen también ExecuteUpdate, ExecuteDelete y SQL directo—;
            // el contexto ya rechaza guardar filas modificadas o eliminadas. Con EnsureCreated
            // (las pruebas que no migran) estos triggers NO existen.
            foreach (var tabla in TablasInmutables)
            {
                migrationBuilder.Sql(
                    $"CREATE TRIGGER trg_{tabla}_sin_update BEFORE UPDATE ON {tabla} " +
                    $"BEGIN SELECT RAISE(ABORT, 'Una version final del tareo no se modifica: genere una version nueva.'); END;");
                migrationBuilder.Sql(
                    $"CREATE TRIGGER trg_{tabla}_sin_delete BEFORE DELETE ON {tabla} " +
                    $"BEGIN SELECT RAISE(ABORT, 'Una version final del tareo no se elimina.'); END;");
            }
        }

        /// <summary>Las tablas de la versión final, que no admiten UPDATE ni DELETE.</summary>
        internal static readonly string[] TablasInmutables =
        [
            "version_tareo", "version_tareo_trabajador", "version_tareo_dia",
            "version_tareo_anexo", "entrega_version_tareo"
        ];

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Dejar caer una tabla arrastra sus triggers. Revertir la migración es posible solo
            // porque nada la usa todavía; con versiones guardadas sería destruir historia.
            migrationBuilder.DropTable(
                name: "entrega_version_tareo");

            migrationBuilder.DropTable(
                name: "version_tareo_anexo");

            migrationBuilder.DropTable(
                name: "version_tareo_dia");

            migrationBuilder.DropTable(
                name: "version_tareo_trabajador");

            migrationBuilder.DropTable(
                name: "version_tareo");
        }
    }
}
