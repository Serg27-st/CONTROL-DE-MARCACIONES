using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    public partial class AjusteRefrigerioCierre : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ajuste_refrigerio",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    trabajador_id = table.Column<long>(type: "INTEGER", nullable: false),
                    periodo_id = table.Column<long>(type: "INTEGER", nullable: false),
                    fecha = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    minutos_descuento_automatico = table.Column<int>(type: "INTEGER", nullable: true),
                    minutos_descuento_corregido = table.Column<int>(type: "INTEGER", nullable: false),
                    estado = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    motivo = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    registrado_por_usuario = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    registrado_en = table.Column<DateTime>(type: "TEXT", nullable: false),
                    resuelta_por_usuario = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    resuelta_en = table.Column<DateTime>(type: "TEXT", nullable: true),
                    motivo_resolucion = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ruta_documento_sustento = table.Column<string>(type: "TEXT", maxLength: 400, nullable: true),
                    version = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    entrada_real_al_aprobar = table.Column<DateTime>(type: "TEXT", nullable: true),
                    salida_real_al_aprobar = table.Column<DateTime>(type: "TEXT", nullable: true),
                    turno_id_al_aprobar = table.Column<long>(type: "INTEGER", nullable: true),
                    requiere_revision = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    creado_en = table.Column<DateTime>(type: "TEXT", nullable: false),
                    creado_por = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    modificado_en = table.Column<DateTime>(type: "TEXT", nullable: true),
                    modificado_por = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    activo = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: true)
                },
                constraints: table => table.PrimaryKey("PK_ajuste_refrigerio", x => x.id));

            migrationBuilder.CreateIndex(
                name: "UQ_ajuste_refrigerio_trabajador_fecha",
                table: "ajuste_refrigerio",
                columns: new[] { "trabajador_id", "fecha" },
                unique: true,
                filter: "estado NOT IN ('Rechazado', 'Cancelado')");

            migrationBuilder.CreateIndex(
                name: "IX_ajuste_refrigerio_periodo_id",
                table: "ajuste_refrigerio",
                column: "periodo_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "ajuste_refrigerio");
        }
    }
}
