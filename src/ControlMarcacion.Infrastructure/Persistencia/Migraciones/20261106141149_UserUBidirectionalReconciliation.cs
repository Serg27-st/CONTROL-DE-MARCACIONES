using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    public partial class UserUBidirectionalReconciliation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "documento_operativo",
                table: "decision_vinculacion_biometrica",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "identificacion_operativa_biometrica",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    equipo_id = table.Column<long>(type: "INTEGER", nullable: false),
                    pin = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    numero_documento = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    fecha_inicio = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    fecha_fin = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    huella_respaldo = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    decision_origen_id = table.Column<long>(type: "INTEGER", nullable: false),
                    estado = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    trabajador_id = table.Column<long>(type: "INTEGER", nullable: true),
                    asignacion_marcador_id = table.Column<long>(type: "INTEGER", nullable: true),
                    conciliada_en = table.Column<DateTime>(type: "TEXT", nullable: true),
                    creado_en = table.Column<DateTime>(type: "TEXT", nullable: false),
                    creado_por = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    modificado_en = table.Column<DateTime>(type: "TEXT", nullable: true),
                    modificado_por = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    activo = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_identificacion_operativa_biometrica", x => x.id);
                    table.CheckConstraint("CK_identificacion_operativa_vigencia", "[fecha_fin] IS NULL OR [fecha_fin] >= [fecha_inicio]");
                    table.ForeignKey(
                        name: "fk_identificacion_operativa_biometrica_asignacion_marcador_asignacion_marcador_id",
                        column: x => x.asignacion_marcador_id,
                        principalTable: "asignacion_marcador",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_identificacion_operativa_biometrica_decision_vinculacion_biometrica_decision_origen_id",
                        column: x => x.decision_origen_id,
                        principalTable: "decision_vinculacion_biometrica",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_identificacion_operativa_biometrica_equipo_marcador_equipo_id",
                        column: x => x.equipo_id,
                        principalTable: "equipo_marcador",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_identificacion_operativa_biometrica_trabajador_trabajador_id",
                        column: x => x.trabajador_id,
                        principalTable: "trabajador",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_identificacion_operativa_biometrica_asignacion_marcador_id",
                table: "identificacion_operativa_biometrica",
                column: "asignacion_marcador_id");

            migrationBuilder.CreateIndex(
                name: "ix_identificacion_operativa_biometrica_decision_origen_id",
                table: "identificacion_operativa_biometrica",
                column: "decision_origen_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_identificacion_operativa_biometrica_equipo_id_pin_fecha_inicio",
                table: "identificacion_operativa_biometrica",
                columns: new[] { "equipo_id", "pin", "fecha_inicio" });

            migrationBuilder.CreateIndex(
                name: "ix_identificacion_operativa_biometrica_trabajador_id",
                table: "identificacion_operativa_biometrica",
                column: "trabajador_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "identificacion_operativa_biometrica");

            migrationBuilder.DropColumn(
                name: "documento_operativo",
                table: "decision_vinculacion_biometrica");
        }
    }
}
