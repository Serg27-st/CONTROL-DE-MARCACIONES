using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControlMarcacion.Infrastructure.Persistencia.Migraciones
{
    /// <inheritdoc />
    public partial class EliminarSemillaPeriodoJulio2026 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Elimina solo la semilla pristina del juego de datos (periodo 2026-07 nacido
            // abierto, sin cálculo ni solicitudes). Instalaciones productivas que ya le
            // añadieron tareos, solicitudes, justificaciones o versiones conservan la fila:
            // las subconsultas NOT EXISTS anulan el DELETE en ese caso.
            migrationBuilder.Sql(@"
                DELETE FROM periodo
                WHERE id = 1
                  AND codigo = '2026-07'
                  AND estado = 'Abierto'
                  AND cerrado_en IS NULL
                  AND reabierto_en IS NULL
                  AND NOT EXISTS (SELECT 1 FROM tareo_diario      t WHERE t.periodo_id = 1)
                  AND NOT EXISTS (SELECT 1 FROM justificacion     j WHERE j.periodo_id = 1)
                  AND NOT EXISTS (SELECT 1 FROM version_tareo     v WHERE v.periodo_id = 1)
                  AND NOT EXISTS (SELECT 1 FROM ajuste_refrigerio a WHERE a.periodo_id = 1)
                  AND NOT EXISTS (SELECT 1 FROM reintegro_tareo   r WHERE r.periodo_id = 1);
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "periodo",
                columns: new[] { "id", "activo", "cerrado_en", "cerrado_por", "codigo", "creado_en", "creado_por", "estado", "fecha_fin", "fecha_inicio", "modificado_en", "modificado_por", "motivo_reapertura", "nombre", "reabierto_en", "reabierto_por", "version" },
                values: new object[] { 1L, true, null, null, "2026-07", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), null, "Abierto", new DateOnly(2026, 7, 31), new DateOnly(2026, 7, 1), null, null, null, "Julio 2026", null, null, 0 });
        }
    }
}
