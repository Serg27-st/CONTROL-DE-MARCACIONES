using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    public partial class ExactitudNocturnosHe100 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "minutos_extra100_nocturnos",
                table: "version_tareo_dia",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "minutos_extra100_nocturnos",
                table: "tareo_diario",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "minutos_extra100_nocturnos",
                table: "version_tareo_dia");

            migrationBuilder.DropColumn(
                name: "minutos_extra100_nocturnos",
                table: "tareo_diario");
        }
    }
}
