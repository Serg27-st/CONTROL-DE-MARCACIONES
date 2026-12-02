using ControlMarcacion.Infrastructure.Persistencia;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Catalogos;

/// <summary>
/// Validación de las dos migraciones pendientes (<c>CorreccionTurnosDiuNoc20261106</c> y
/// <c>AmpliarVentanaIngresoDiu</c>) sobre una SQLite temporal, desde cero y sobre el
/// esquema anterior al par. Comprueba que tras aplicarlas DIU queda en 45 min de
/// anticipación, NOC en 15, las versiones históricas permanecen intactas y no hay
/// versiones duplicadas ni solapamientos.
/// </summary>
#pragma warning disable CA1001 // xUnit libera recursos con IAsyncLifetime.
public sealed class MigracionesPendientesAcceptanceTests : IAsyncLifetime
{
    private const string AntesDeCorreccionDiuNoc = "20261114211410_EquiposBiometricosDefinitivos";
    private const string CorreccionTurnosDiuNoc = "20261117195014_CorreccionTurnosDiuNoc20261106";
    private const string AmpliarVentanaIngresoDiu = "20261117201353_AmpliarVentanaIngresoDiu";

    private readonly SqliteConnection conexion = new("DataSource=:memory:");
    private MarcacionDbContext contexto = null!;

    public async Task InitializeAsync()
    {
        await conexion.OpenAsync();
        contexto = new MarcacionDbContext(
            new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite(conexion).Options);
    }

    public async Task DisposeAsync()
    {
        await contexto.DisposeAsync();
        await conexion.DisposeAsync();
    }

    /// <summary>
    /// Desde cero: aplica <b>todas</b> las migraciones. DIU queda en 45, NOC en 15, las
    /// versiones históricas (Id 1 y 2) cerradas el 05/11/2026 y las corregidas (Id 6 y 7)
    /// abiertas desde el 06/11/2026.
    /// </summary>
    [Fact]
    public async Task Desde_cero_DIU_45_NOC_15_y_sin_duplicados_ni_solapamientos()
    {
        await contexto.GetService<IMigrator>().MigrateAsync();

        await VerificarEstadoFinalAsync();
    }

    /// <summary>
    /// Sobre el esquema <b>anterior</b> al par pendiente: se migra hasta el último inmediato
    /// antes, y luego se aplican las dos pendientes. Resultado idéntico.
    /// </summary>
    [Fact]
    public async Task Sobre_esquema_anterior_las_dos_pendientes_dejan_el_mismo_estado_final()
    {
        var migrador = contexto.GetService<IMigrator>();

        await migrador.MigrateAsync(AntesDeCorreccionDiuNoc);

        // Estado intermedio: el par pendiente aún no corrió. Las dos nuevas filas (6 y 7)
        // no existen todavía.
        var versionesAntes = await contexto.Database.SqlQueryRaw<long>(
            "SELECT id AS Value FROM version_turno WHERE turno_id IN (1,2) ORDER BY id")
            .ToListAsync(CancellationToken.None);
        versionesAntes.ShouldBe([1L, 2L]);

        // Aplicar las dos pendientes en cascada.
        await migrador.MigrateAsync(CorreccionTurnosDiuNoc);
        await migrador.MigrateAsync(AmpliarVentanaIngresoDiu);

        await VerificarEstadoFinalAsync();
    }

    /// <summary>
    /// Una vez aplicadas, idempotencia: volver a invocar MigrateAsync no agrega nuevas
    /// filas de versión ni cambia el estado.
    /// </summary>
    [Fact]
    public async Task Reaplicar_el_par_de_migraciones_es_idempotente()
    {
        var migrador = contexto.GetService<IMigrator>();
        await migrador.MigrateAsync();
        var filasAntes = await ContarVersionesDiuNocAsync();

        // No hay nada pendiente: una segunda llamada no debe alterar la tabla.
        await migrador.MigrateAsync();

        (await ContarVersionesDiuNocAsync()).ShouldBe(filasAntes);
    }

    // ------------------------------------------------------------------

    private async Task VerificarEstadoFinalAsync()
    {
        // DIU hoy: anticipación 45.
        var diuAnticipacion = await EscalarAsync<long>(
            "SELECT minutos_anticipacion_entrada FROM turno WHERE id=1");
        diuAnticipacion.ShouldBe(45L);

        // NOC hoy: anticipación 15.
        var nocAnticipacion = await EscalarAsync<long>(
            "SELECT minutos_anticipacion_entrada FROM turno WHERE id=2");
        nocAnticipacion.ShouldBe(15L);

        // Versión corregida DIU (Id=6): 45, abierta.
        var diuCorregida = await EscalarAsync<long>(
            "SELECT minutos_anticipacion_entrada FROM version_turno WHERE id=6");
        diuCorregida.ShouldBe(45L);
        (await EscalarAsync<object?>("SELECT fecha_fin FROM version_turno WHERE id=6"))
            .ShouldBeNull();

        // Versión corregida NOC (Id=7): 15, abierta.
        var nocCorregida = await EscalarAsync<long>(
            "SELECT minutos_anticipacion_entrada FROM version_turno WHERE id=7");
        nocCorregida.ShouldBe(15L);
        (await EscalarAsync<object?>("SELECT fecha_fin FROM version_turno WHERE id=7"))
            .ShouldBeNull();

        // Versiones históricas (Id 1 y 2): CERRADAS el 2026-11-05, horarios originales
        // (17:22 / 05:22, refrigerio 0, jornada 480) INTACTOS. La ampliación no las tocó.
        var historicaDiu = await FilaVersionAsync(1L);
        historicaDiu.FechaFin.ShouldBe("2026-11-05");
        historicaDiu.HoraFin.ShouldBe("17:22:00");
        historicaDiu.MinutosRefrigerio.ShouldBe(0L);
        historicaDiu.MinutosJornadaOrdinaria.ShouldBe(480L);
        historicaDiu.AnticipacionEntrada.ShouldBe(15L);   // la ampliación no retrocede

        var historicaNoc = await FilaVersionAsync(2L);
        historicaNoc.FechaFin.ShouldBe("2026-11-05");
        historicaNoc.HoraFin.ShouldBe("05:22:00");
        historicaNoc.MinutosRefrigerio.ShouldBe(0L);
        historicaNoc.MinutosJornadaOrdinaria.ShouldBe(480L);
        historicaNoc.AnticipacionEntrada.ShouldBe(15L);

        // Ausencia de versiones duplicadas por turno y fecha: una sola cubre cada día.
        (await EscalarAsync<long>(@"
            SELECT COUNT(*) FROM (
              SELECT turno_id, fecha_inicio, COUNT(*) AS c
              FROM version_turno
              GROUP BY turno_id, fecha_inicio
              HAVING COUNT(*) > 1
            )")).ShouldBe(0L);

        // Ausencia de solapamientos entre versiones del mismo turno.
        (await EscalarAsync<long>(@"
            SELECT COUNT(*) FROM version_turno a
            JOIN version_turno b
              ON a.turno_id = b.turno_id
             AND a.id <> b.id
             AND a.fecha_inicio <= COALESCE(b.fecha_fin, '9999-12-31')
             AND COALESCE(a.fecha_fin, '9999-12-31') >= b.fecha_inicio")).ShouldBe(0L);

        // Exactamente una versión abierta por turno activo.
        var abiertas = await contexto.Database.SqlQueryRaw<long>(
            @"SELECT COUNT(*) AS Value FROM version_turno
              WHERE fecha_fin IS NULL AND activo=1
              GROUP BY turno_id")
            .ToListAsync(CancellationToken.None);
        abiertas.ShouldAllBe(c => c == 1L);

        // Ningún trabajador ni marcación fue tocado por estas migraciones. Las tablas
        // existen pero están vacías: no deben haberse creado filas al aplicar.
        (await EscalarAsync<long>("SELECT COUNT(*) FROM trabajador")).ShouldBe(0L);
        (await EscalarAsync<long>("SELECT COUNT(*) FROM marcacion_cruda")).ShouldBe(0L);
    }

    private async Task<long> ContarVersionesDiuNocAsync() =>
        await EscalarAsync<long>("SELECT COUNT(*) FROM version_turno WHERE turno_id IN (1,2)");

    private async Task<T> EscalarAsync<T>(string sql)
    {
        await using var comando = conexion.CreateCommand();
        comando.CommandText = sql;
        var resultado = await comando.ExecuteScalarAsync();
        if (resultado is null || resultado is DBNull)
        {
            return default!;
        }
        return (T)resultado;
    }

    private async Task<(string FechaFin, string HoraFin, long MinutosRefrigerio,
        long MinutosJornadaOrdinaria, long AnticipacionEntrada)> FilaVersionAsync(long id)
    {
        await using var comando = conexion.CreateCommand();
        comando.CommandText = @"SELECT fecha_fin, hora_fin, minutos_refrigerio,
                                       minutos_jornada_ordinaria, minutos_anticipacion_entrada
                                FROM version_turno WHERE id = $id";
        comando.Parameters.AddWithValue("$id", id);
        await using var lector = await comando.ExecuteReaderAsync();
        (await lector.ReadAsync()).ShouldBeTrue();
        return ((string)lector[0], (string)lector[1], (long)lector[2], (long)lector[3], (long)lector[4]);
    }
}
#pragma warning restore CA1001
