using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    /// <remarks>
    /// Código único de unidad: <c>Planta.Codigo</c> pasa a llevar directamente el código
    /// oficial de Intradevco (013, 010, 027, 025) y se retira la propiedad
    /// <c>CodigoExterno</c> que había introducido la migración previa
    /// <c>CodigoExternoUnidad</c>.
    ///
    /// ⚠️ La migración previa <c>CodigoExternoUnidad</c> <b>no se aplicó</b> a la BD
    /// principal (última migración registrada: <c>20261111160306_AjusteRefrigerioCierre</c>),
    /// por eso esta migración <b>no incluye</b> <c>DropIndex</c>/<c>DropColumn</c> sobre
    /// <c>codigo_externo</c>: la columna nunca existió en los entornos vigentes. Solo
    /// cambia los valores de <c>planta.codigo</c> para alinearlos con el ERP y renombra la
    /// unidad 4 a «Planta Tumi» (antes Sulfonación). Si un dev tuviera por error la columna
    /// aplicada, la limpieza se hace a mano antes de este update.
    /// </remarks>
    public partial class CodigoDeUnidadDefinitivo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "planta",
                keyColumn: "id",
                keyValue: 1L,
                column: "codigo",
                value: "013");

            migrationBuilder.UpdateData(
                table: "planta",
                keyColumn: "id",
                keyValue: 2L,
                column: "codigo",
                value: "010");

            migrationBuilder.UpdateData(
                table: "planta",
                keyColumn: "id",
                keyValue: 3L,
                column: "codigo",
                value: "027");

            migrationBuilder.UpdateData(
                table: "planta",
                keyColumn: "id",
                keyValue: 4L,
                columns: new[] { "codigo", "nombre" },
                values: new object[] { "025", "Planta Tumi" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "planta",
                keyColumn: "id",
                keyValue: 1L,
                column: "codigo",
                value: "DET");

            migrationBuilder.UpdateData(
                table: "planta",
                keyColumn: "id",
                keyValue: 2L,
                column: "codigo",
                value: "P20M");

            migrationBuilder.UpdateData(
                table: "planta",
                keyColumn: "id",
                keyValue: 3L,
                column: "codigo",
                value: "P01");

            migrationBuilder.UpdateData(
                table: "planta",
                keyColumn: "id",
                keyValue: 4L,
                columns: new[] { "codigo", "nombre" },
                values: new object[] { "SULF", "Planta Sulfonación" });
        }
    }
}
