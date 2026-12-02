using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Comun;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-A, secciones 1, 5 y 6: configuración por catálogo (nada depende de ids de planta, equipo, turno ni trabajador),
/// integridad del esquema migrado y de las versiones, y ausencia de duplicados, entregas a Planillas e importes.
/// </summary>
public sealed class ConfiguracionEIntegridadTests : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;

    public async Task InitializeAsync() => _arnes = await ArnesMultiPlanta.CrearAsync();

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    [Fact]
    public async Task G1_dos_plantas_nuevas_con_catalogos_propios_se_miden_cada_una_contra_su_horario_sin_mezclarse()
    {
        var empresa1 = await _arnes.EmpresaDeAsync(await _arnes.PlantaPorCodigoAsync("013"));
        var empresa2 = await _arnes.EmpresaDeAsync(await _arnes.PlantaPorCodigoAsync("027"));
        var px = await _arnes.CrearPlantaAsync(empresa1, "097", "PLANTA X F6A");
        var py = await _arnes.CrearPlantaAsync(empresa2, "098", "PLANTA Y F6A");
        var ex = await _arnes.CrearEquipoAsync(px, "X-01", "Aparato X");
        var ey = await _arnes.CrearEquipoAsync(py, "Y-01", "Aparato Y");
        var tx = await _arnes.CrearTurnoAsync("TX", "Turno X", new TimeOnly(6, 0), new TimeOnly(14, 0), 0, 0, 480, [px]);
        var ty = await _arnes.CrearTurnoAsync("TY", "Turno Y", new TimeOnly(8, 0), new TimeOnly(16, 0), 0, 0, 480, [py]);
        var p1 = await _arnes.CrearPeriodoAsync("G1-P1", D(10, 26), D(11, 25));

        // El mismo número «1» en dos aparatos de dos plantas de razones sociales distintas.
        var wx = await _arnes.CrearTrabajadorAsync(px, ex, "1", tx, "XX", D(10, 26), comoPlantas: [px]);
        var wy = await _arnes.CrearTrabajadorAsync(py, ey, "1", ty, "YY", D(10, 26), comoPlantas: [py]);
        await _arnes.CoberturaAsync(px, ex, D(10, 26), D(11, 25), 0, [px]);
        await _arnes.CoberturaAsync(py, ey, D(10, 26), D(11, 25), 1, [py]);

        await _arnes.ImportarAsync(px, ex,
            [("1", H(11, 10, 6, 0)), ("1", H(11, 10, 14, 0)), ("1", H(11, 11, 8, 0)), ("1", H(11, 11, 16, 0))], [px]);
        await _arnes.ImportarAsync(py, ey,
            [("1", H(11, 10, 8, 0)), ("1", H(11, 10, 16, 0)), ("1", H(11, 11, 8, 5)), ("1", H(11, 11, 16, 0))], [py]);
        await _arnes.RecalcularAsync(p1);

        var x10 = await _arnes.DiaAsync(wx, D(11, 10));
        var y10 = await _arnes.DiaAsync(wy, D(11, 10));
        x10.TurnoId.ShouldBe(tx);
        x10.Estado.ShouldBe(EstadoTareo.Puntual);
        y10.TurnoId.ShouldBe(ty);
        y10.Estado.ShouldBe(EstadoTareo.Puntual);

        // Cada uno se mide contra el horario de SU planta: el mismo 08:00 es puntual en Y y dos horas tarde en X.
        (await _arnes.DiaAsync(wx, D(11, 11))).MinutosTardanza.ShouldBe(120);
        (await _arnes.DiaAsync(wy, D(11, 11))).MinutosTardanza.ShouldBe(5);

        // El catálogo lo confirma: el turno de cada una está habilitado solo en ella.
        (await _arnes.LeerAsync(c => c.TurnosPlanta.AsNoTracking().Where(t => t.TurnoId == tx).Select(t => t.PlantaId).ToListAsync()))
            .ShouldBe([px]);
        (await _arnes.LeerAsync(c => c.TurnosPlanta.AsNoTracking().Where(t => t.TurnoId == ty).Select(t => t.PlantaId).ToListAsync()))
            .ShouldBe([py]);
    }

    /// <summary>
    /// <b>DEFECTO D-02 (general, severidad media).</b> El catálogo dice en qué plantas está habilitado cada turno y lo
    /// respetan la programación masiva, las cuadrillas, el cambio de turno y el conciliador; pero el alta y la edición de
    /// la ficha (<c>ServicioTrabajadores</c>, que también usa la carga masiva) aceptan un turno fijo habilitado solo en
    /// otra planta: el filtro vive únicamente en el desplegable (<c>ConsultaCatalogos</c>), que no es un control.
    /// Consecuencia: la persona se calcula con el horario de otra planta sin que nada lo señale como configuración.
    /// </summary>
    /// <remarks>Caracterización: el día que el servicio rechace el turno ajeno, este test pasará a fallar y habrá que invertirlo.</remarks>
    [Fact]
    public async Task G1b_defecto_D02_la_ficha_acepta_un_turno_fijo_habilitado_solo_en_otra_planta()
    {
        var empresa = await _arnes.EmpresaDeAsync(await _arnes.PlantaPorCodigoAsync("013"));
        var px = await _arnes.CrearPlantaAsync(empresa, "097", "PLANTA X F6A");
        var py = await _arnes.CrearPlantaAsync(empresa, "098", "PLANTA Y F6A");
        await _arnes.CrearEquipoAsync(px, "X-01", "Aparato X");
        var ey = await _arnes.CrearEquipoAsync(py, "Y-01", "Aparato Y");
        var tx = await _arnes.CrearTurnoAsync("TX", "Turno X", new TimeOnly(6, 0), new TimeOnly(14, 0), 0, 0, 480, [px]);

        // Un administrador de Y le asigna a su trabajador un turno que solo existe en X: el servicio no lo rechaza.
        var ajeno = await _arnes.CrearTrabajadorAsync(py, ey, "2", tx, "AJENO", D(10, 26), comoPlantas: [py]);

        (await _arnes.LeerAsync(c => c.AsignacionesTurno.AsNoTracking()
            .Where(a => a.TrabajadorId == ajeno).Select(a => a.TurnoId).SingleAsync())).ShouldBe(tx);
    }

    [Fact]
    public async Task G2_editar_un_turno_compartido_desactualiza_a_todas_las_plantas_que_lo_usan_y_uno_exclusivo_solo_a_la_suya()
    {
        var m = await DosPlantas.CrearAsync(_arnes);
        var empresa = await _arnes.EmpresaDeAsync(m.PlantaA);
        var pc = await _arnes.CrearPlantaAsync(empresa, "096", "PLANTA C F6A");
        var ec = await _arnes.CrearEquipoAsync(pc, "C-01", "Aparato C");
        var tc = await _arnes.CrearTurnoAsync("TC", "Turno C", new TimeOnly(6, 0), new TimeOnly(14, 0), 0, 0, 480, [pc]);
        var wc = await _arnes.CrearTrabajadorAsync(pc, ec, "1", tc, "CC", D(10, 26));
        await _arnes.CoberturaAsync(pc, ec, D(10, 26), D(11, 25), 4);
        await _arnes.ImportarAsync(pc, ec, [("1", H(11, 10, 6, 0)), ("1", H(11, 10, 14, 0))]);
        await _arnes.RecalcularAsync(m.Periodo1);

        async Task<bool> AlDiaAsync(long planta) => (await _arnes.MetadatosAsync(planta, m.Periodo1)).Calculo.EstaAlDia;
        (await AlDiaAsync(m.PlantaA)).ShouldBeTrue();
        (await AlDiaAsync(m.PlantaB)).ShouldBeTrue();
        (await AlDiaAsync(pc)).ShouldBeTrue();

        // Editar el turno exclusivo de C (desde el 3/11): solo C pide recalcular.
        await Task.Delay(30);
        await EditarTurnoAsync(tc, [pc], t => t with { MinutosGraciaSalida = t.MinutosGraciaSalida + 10, RigeDesde = D(11, 3) });
        (await AlDiaAsync(pc)).ShouldBeFalse();
        (await AlDiaAsync(m.PlantaA)).ShouldBeTrue("la A no usa el turno de la C");
        (await AlDiaAsync(m.PlantaB)).ShouldBeTrue();
        await _arnes.RecalcularAsync(m.Periodo1);
        (await AlDiaAsync(pc)).ShouldBeTrue();

        // Editar el DIU compartido: lo usan la A y la B, no la C.
        await Task.Delay(30);
        await EditarTurnoAsync(m.Diu, [], t => t with { MinutosGraciaSalida = t.MinutosGraciaSalida + 10, RigeDesde = D(11, 3) });
        (await AlDiaAsync(m.PlantaA)).ShouldBeFalse("el DIU es compartido: cambia el cálculo de las dos plantas que lo usan");
        (await AlDiaAsync(m.PlantaB)).ShouldBeFalse();
        (await AlDiaAsync(pc)).ShouldBeTrue("la C no usa el DIU");
    }

    [Fact]
    public async Task G3_el_esquema_migrado_esta_completo_integro_y_alineado_con_el_modelo()
    {
        var m = await DosPlantas.CrearAsync(_arnes);
        await _arnes.RecalcularAsync(m.Periodo1);
        await _arnes.GenerarVersionAsync(m.PlantaA, m.Periodo1, "Integridad");

        var pendientes = await _arnes.ComoCoordinadorAsync(sp =>
            sp.GetRequiredService<ControlMarcacion.Infrastructure.Persistencia.MarcacionDbContext>()
                .Database.GetPendingMigrationsAsync());
        pendientes.ShouldBeEmpty("todas las migraciones se aplicaron sobre la base temporal");

        var sinMigrar = await _arnes.ComoCoordinadorAsync(sp =>
            Task.FromResult(sp.GetRequiredService<ControlMarcacion.Infrastructure.Persistencia.MarcacionDbContext>()
                .Database.HasPendingModelChanges()));
        sinMigrar.ShouldBeFalse("el modelo no tiene cambios sin migración");

        (await _arnes.TextoAsync("PRAGMA integrity_check")).ShouldBe("ok");
        (await _arnes.FilasAsync("PRAGMA foreign_key_check")).ShouldBeEmpty("ninguna fila apunta a algo que no existe");
        (await _arnes.EscalarAsync("SELECT COUNT(*) FROM \"__EFMigrationsHistory\"")).ShouldBeGreaterThan(20);
    }

    [Fact]
    public async Task G4_una_version_final_esta_protegida_por_triggers_y_por_huellas_y_alterarla_no_afecta_a_las_otras()
    {
        var m = await DosPlantas.CrearAsync(_arnes);
        await _arnes.RecalcularAsync(m.Periodo1);
        var a = await _arnes.GenerarVersionAsync(m.PlantaA, m.Periodo1, "A íntegra");
        var b = await _arnes.GenerarVersionAsync(m.PlantaB, m.Periodo1, "B íntegra");
        (await _arnes.IntegridadAsync(a.Id)).ShouldBeTrue();
        (await _arnes.ExcelFinalAsync(a.Id)).Length.ShouldBeGreaterThan(0);

        const string alterar =
            "UPDATE version_tareo_dia SET minutos_trabajados = minutos_trabajados + 1 WHERE rowid = " +
            "(SELECT MIN(rowid) FROM version_tareo_dia WHERE version_tareo_id = {0} AND minutos_trabajados > 0)";
        var sql = string.Format(System.Globalization.CultureInfo.InvariantCulture, alterar, a.Id);

        // Primera defensa: la base rechaza cualquier UPDATE o DELETE de lo congelado, venga de donde venga.
        (await Should.ThrowAsync<Microsoft.Data.Sqlite.SqliteException>(() => _arnes.EjecutarAsync(sql)))
            .Message.ShouldContain("no se modifica");
        (await Should.ThrowAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
            _arnes.EjecutarAsync($"DELETE FROM version_tareo_dia WHERE version_tareo_id = {a.Id}")))
            .Message.ShouldContain("no se elimina");
        (await _arnes.IntegridadAsync(a.Id)).ShouldBeTrue("el intento rechazado no dejó nada");

        // Segunda defensa: aun quitando el trigger a mano (alguien con una herramienta de SQLite sobre el archivo),
        // la huella lo delata y el sistema deja de verificar y de exportar esa versión.
        await _arnes.EjecutarAsync("DROP TRIGGER trg_version_tareo_dia_sin_update");
        (await _arnes.EjecutarAsync(sql)).ShouldBe(1);

        (await _arnes.IntegridadAsync(a.Id)).ShouldBeFalse();
        (await Should.ThrowAsync<ReglaNegocioException>(() => _arnes.ExcelFinalAsync(a.Id))).Message.ShouldContain("integridad");

        // La otra planta sigue íntegra y exportable.
        (await _arnes.IntegridadAsync(b.Id)).ShouldBeTrue();
        (await _arnes.ExcelFinalAsync(b.Id)).Length.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task G5_importar_y_recalcular_dos_veces_no_duplica_marcaciones_ni_jornadas()
    {
        var m = await DosPlantas.CrearAsync(_arnes);
        var marcasAntes = await _arnes.EscalarAsync("SELECT COUNT(*) FROM marcacion_cruda");

        // Las mismas marcas otra vez (otro archivo con parte del contenido): no se insertan de nuevo.
        var repetido = await _arnes.ImportarAsync(m.PlantaA, m.EquipoA, [("14", H(11, 10, 7, 0)), ("14", H(11, 10, 17, 21)), ("14", H(11, 11, 7, 0))]);
        repetido.FilasInsertadas.ShouldBe(1, "solo la marca nueva del 11/11");
        repetido.FilasDuplicadas.ShouldBe(2);
        (await _arnes.EscalarAsync("SELECT COUNT(*) FROM marcacion_cruda")).ShouldBe(marcasAntes + 1);

        await _arnes.RecalcularAsync(m.Periodo1);
        var primera = await VolcadoDelTareoAsync();
        await _arnes.RecalcularAsync(m.Periodo1);
        await _arnes.RecalcularAsync(m.Periodo1, [m.PlantaA]);
        (await VolcadoDelTareoAsync()).ShouldBe(primera, "recalcular es idempotente, por todas las vías");

        // La base lo garantiza además: una fila por (trabajador, día) y por (aparato, número, instante).
        await Should.ThrowAsync<Microsoft.Data.Sqlite.SqliteException>(() => _arnes.EjecutarAsync(
            "INSERT INTO tareo_diario (periodo_id, trabajador_id, fecha, estado, calculado_en, creado_en) " +
            $"SELECT periodo_id, trabajador_id, fecha, estado, calculado_en, creado_en FROM tareo_diario LIMIT 1"));
        (await _arnes.EscalarAsync(
            "SELECT COUNT(*) FROM (SELECT equipo_id, id_marcador, fecha_hora FROM marcacion_cruda GROUP BY 1,2,3 HAVING COUNT(*) > 1)"))
            .ShouldBe(0);
    }

    private async Task<string> VolcadoDelTareoAsync() =>
        string.Join("\n", (await _arnes.FilasAsync(
            "SELECT trabajador_id, fecha, estado, minutos_trabajados, minutos_ordinarios, minutos_extra25, minutos_extra35, " +
            "minutos_tardanza, minutos_nocturnos, turno_id FROM tareo_diario ORDER BY trabajador_id, fecha"))
            .Select(f => string.Join("|", f)));

    [Fact]
    public async Task G6_el_sistema_no_registra_entregas_a_planillas_ni_guarda_importes_en_las_versiones()
    {
        var m = await DosPlantas.CrearAsync(_arnes);
        await _arnes.RecalcularAsync(m.Periodo1);
        var version = await _arnes.GenerarVersionAsync(m.PlantaA, m.Periodo1, "Sin entrega");
        await _arnes.ExcelFinalAsync(version.Id);

        var tablas = (await _arnes.FilasAsync("SELECT name FROM sqlite_master WHERE type='table' ORDER BY name")).Select(t => t[0]).ToList();
        Console.WriteLine("tablas: " + string.Join(", ", tablas));

        // La tabla de entregas existe en el esquema (entrega_version_tareo) pero ningún flujo de este sistema la escribe:
        // generar la versión y exportar el Excel final no registran entrega alguna a Planillas.
        tablas.Where(t => t.Contains("planilla", StringComparison.OrdinalIgnoreCase)
                          || t.Contains("pago", StringComparison.OrdinalIgnoreCase))
            .ShouldBeEmpty();
        tablas.ShouldContain("entrega_version_tareo");
        (await _arnes.EscalarAsync("SELECT COUNT(*) FROM entrega_version_tareo")).ShouldBe(0);

        // Las tablas de la versión congelada no tienen ninguna columna de dinero.
        var columnas = new List<string>();
        foreach (var tabla in tablas.Where(t => t.StartsWith("version_tareo", StringComparison.Ordinal)))
        {
            columnas.AddRange((await _arnes.FilasAsync($"PRAGMA table_info({tabla})")).Select(f => $"{tabla}.{f[1]}"));
        }

        columnas.ShouldNotBeEmpty();
        columnas.Where(c => PalabrasDeDinero
                .Any(p => c.Contains(p, StringComparison.OrdinalIgnoreCase)))
            .ShouldBeEmpty("la versión congelada guarda minutos, días y estados; nunca importes");
    }

    private static readonly string[] PalabrasDeDinero = ["monto", "importe", "sol", "sueldo", "remuner", "moneda", "pago"];

    // ───────────────────────── ayudas ─────────────────────────

    private async Task EditarTurnoAsync(long turnoId, long[] plantas, Func<GuardarTurnoRequest, GuardarTurnoRequest> cambio)
    {
        await _arnes.ComoCoordinadorAsync(async sp =>
        {
            var turnos = sp.GetRequiredService<IServicioTurnos>();
            var actual = (await turnos.ObtenerAsync(turnoId)).ShouldNotBeNull();
            var pedido = new GuardarTurnoRequest
            {
                Id = actual.Id, Codigo = actual.Codigo, Nombre = actual.Nombre, HoraInicio = actual.HoraInicio,
                HoraFin = actual.HoraFin, MinutosRefrigerio = actual.MinutosRefrigerio,
                MinutosTolerancia = actual.MinutosTolerancia, MinutosAnticipacionEntrada = actual.MinutosAnticipacionEntrada,
                MinutosAnticipacionSalida = actual.MinutosAnticipacionSalida, MinutosGraciaSalida = actual.MinutosGraciaSalida,
                MinutosJornadaOrdinaria = actual.MinutosJornadaOrdinaria, DiasAplicables = actual.DiasAplicables,
                PlantasHabilitadas = [.. plantas], Activo = actual.Activo
            };

            await turnos.GuardarAsync(cambio(pedido), Usuario);
        });
    }
}
