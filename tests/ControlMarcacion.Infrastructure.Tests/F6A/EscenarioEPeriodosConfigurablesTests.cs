using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Comun;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-A, escenario E: varios periodos configurables. Los cortes salen de <c>FechaInicio</c>/<c>FechaFin</c> y nada más;
/// los turnos nocturnos que atraviesan un corte pertenecen a su día de inicio; las versiones finales son
/// independientes por planta y por periodo.
/// </summary>
public sealed class EscenarioEPeriodosConfigurablesTests : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;

    public async Task InitializeAsync() => _arnes = await ArnesMultiPlanta.CrearAsync();

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    /// <summary>
    /// Los mismos trabajadores y las mismas marcaciones, con tres juegos de cortes distintos (26→25, 11→10 y uno
    /// irregular que no coincide con ningún mes): el resultado de cada día de noviembre es idéntico.
    /// </summary>
    [Theory]
    [InlineData("26→25", 10, 26, 11, 25, 11, 26, 12, 25)]
    [InlineData("11→10", 10, 11, 11, 10, 11, 11, 12, 10)]
    [InlineData("irregular", 11, 1, 11, 20, 11, 21, 12, 31)]
    [InlineData("calendario", 11, 1, 11, 30, 12, 1, 12, 31)]
    public async Task E1_el_resultado_de_cada_dia_no_depende_de_donde_se_corte_el_periodo(
        string nombre, int m1i, int d1i, int m1f, int d1f, int m2i, int d2i, int m2f, int d2f)
    {
        var corte = await ResultadoDelCorteAsync(_arnes, D(m1i, d1i), D(m1f, d1f), D(m2i, d2i), D(m2f, d2f));
        Console.WriteLine($"E1 {nombre}: {corte.Count} días comparables, huella {corte.GetHashCode():X}");
        corte.Count.ShouldBe(2 * 30, "dos trabajadores × los 30 días de noviembre");

        // El resultado de referencia, con los cortes 26→25, calculado en otra base.
        await using var referencia = await ArnesMultiPlanta.CrearAsync();
        var esperado = await ResultadoDelCorteAsync(referencia, D(10, 26), D(11, 25), D(11, 26), D(12, 25));

        corte.Keys.OrderBy(k => k).ShouldBe(esperado.Keys.OrderBy(k => k));
        foreach (var (clave, valor) in corte)
        {
            valor.ShouldBe(esperado[clave], $"{clave}: el corte «{nombre}» no debe cambiar el resultado del día");
        }
    }

    /// <summary>
    /// Calcula dos periodos con esos cortes y devuelve el resultado de cada día de noviembre de dos trabajadores
    /// (un diurno y un nocturno que cruza el 15→16, el 25→26 y el 30/11→1/12).
    /// </summary>
    private static async Task<Dictionary<string, string>> ResultadoDelCorteAsync(
        ArnesMultiPlanta arnes, DateOnly i1, DateOnly f1, DateOnly i2, DateOnly f2)
    {
        var planta = await arnes.PlantaPorCodigoAsync("013");
        var equipo = await arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        var diu = await arnes.TurnoPorCodigoAsync("DIU");
        var noc = await arnes.TurnoPorCodigoAsync("NOC");
        var p1 = await arnes.CrearPeriodoAsync("E1-P1", i1, f1);
        var p2 = await arnes.CrearPeriodoAsync("E1-P2", i2, f2);
        var dia = await arnes.CrearTrabajadorAsync(planta, equipo, "14", diu, "DIURNO");
        var noche = await arnes.CrearTrabajadorAsync(planta, equipo, "15", noc, "NOCTURNO");

        await arnes.CoberturaAsync(planta, equipo, i1, f2, 0);

        var marcas = new List<(string, DateTime)>();
        foreach (var d in new[] { D(11, 3), D(11, 4), D(11, 5), D(11, 12), D(11, 13), D(11, 14), D(11, 18), D(11, 20) })
        {
            marcas.Add(("14", d.ToDateTime(new TimeOnly(7, 0))));
            marcas.Add(("14", d.ToDateTime(new TimeOnly(17, 21))));
        }

        // Noches: 14→15, 15→16 (cruza 15/16), 24→25, 25→26 (cruza el 25/26) y 30/11→1/12.
        foreach (var d in new[] { D(11, 14), D(11, 15), D(11, 24), D(11, 25), D(11, 30) })
        {
            marcas.Add(("15", d.ToDateTime(new TimeOnly(19, 0))));
            marcas.Add(("15", d.AddDays(1).ToDateTime(new TimeOnly(5, 21))));
        }

        await arnes.ImportarAsync(planta, equipo, marcas);
        await arnes.RecalcularAsync(p1);
        await arnes.RecalcularAsync(p2);

        var filas = await arnes.LeerAsync(c => c.TareosDiarios.AsNoTracking()
            .Where(t => (t.TrabajadorId == dia || t.TrabajadorId == noche) && t.Fecha >= new DateOnly(2026, 11, 1) && t.Fecha <= new DateOnly(2026, 11, 30))
            .OrderBy(t => t.TrabajadorId).ThenBy(t => t.Fecha).ToListAsync());

        // Un mismo día jamás figura en dos periodos.
        filas.GroupBy(t => (t.TrabajadorId, t.Fecha)).ShouldAllBe(g => g.Count() == 1);

        var nombres = new Dictionary<long, string> { [dia] = "diurno", [noche] = "nocturno" };

        return filas.ToDictionary(
            t => $"{nombres[t.TrabajadorId]} {t.Fecha:dd/MM}",
            t => $"{t.Estado}|{t.MinutosTrabajados}|{t.MinutosOrdinarios}|{t.MinutosExtra25}|{t.MinutosExtra35}|" +
                 $"{t.MinutosTardanza}|{t.MinutosNocturnos}|{t.EntradaReal:MMdd HHmm}|{t.SalidaReal:MMdd HHmm}|{t.TipoDiaNoLaborable}");
    }

    [Fact]
    public async Task E2_las_versiones_son_independientes_por_planta_y_por_periodo_y_la_noche_del_corte_consta_una_sola_vez()
    {
        var m = await DosPlantas.CrearAsync(_arnes);
        var p2 = await _arnes.CrearPeriodoAsync("F6A-P2", D(11, 26), D(12, 25));
        var noche = await _arnes.CrearTrabajadorAsync(m.PlantaA, m.EquipoA, "16", m.Noc, "NOCHECORTE");
        await _arnes.CoberturaAsync(m.PlantaA, m.EquipoA, D(11, 26), D(12, 25), 0);
        await _arnes.ImportarAsync(m.PlantaA, m.EquipoA,
        [
            ("16", H(11, 25, 19, 0)), ("16", H(11, 26, 5, 21)),
            ("16", H(11, 26, 19, 0)), ("16", H(11, 27, 5, 21))
        ]);

        await _arnes.RecalcularAsync(m.Periodo1);
        await _arnes.RecalcularAsync(p2);

        var a1 = await _arnes.GenerarVersionAsync(m.PlantaA, m.Periodo1, "A · periodo 1");
        var a2 = await _arnes.GenerarVersionAsync(m.PlantaA, p2, "A · periodo 2");
        var b1 = await _arnes.GenerarVersionAsync(m.PlantaB, m.Periodo1, "B · periodo 1");
        new[] { a1.Numero, a2.Numero, b1.Numero }.ShouldBe([1, 1, 1], "cada (planta, periodo) numera sus versiones desde 1");

        // Una corrección en la planta B, periodo 1, abre su v2 sin tocar ninguna otra serie.
        await _arnes.ImportarAsync(m.PlantaB, m.EquipoBmz, [("14", H(11, 12, 7, 0)), ("14", H(11, 12, 17, 21))]);
        await _arnes.RecalcularAsync(m.Periodo1, [m.PlantaB]);
        var b2 = await _arnes.GenerarVersionAsync(m.PlantaB, m.Periodo1, "B · periodo 1 corregido", [m.PlantaB]);
        b2.Numero.ShouldBe(2);
        (await _arnes.VersionesAsync(m.PlantaA, m.Periodo1)).Select(v => v.Numero).ShouldBe([1]);
        (await _arnes.VersionesAsync(m.PlantaA, p2)).Select(v => v.Numero).ShouldBe([1]);
        (await _arnes.VersionesAsync(m.PlantaB, p2)).ShouldBeEmpty();

        // La noche del 25/11 consta en la versión del periodo 1 (con su salida del 26/11) y NO en la del periodo 2.
        async Task<List<(DateOnly Fecha, DateTime? Salida)>> DiasDeAsync(long versionId) =>
            (await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking().Where(v => v.Id == versionId)
                .SelectMany(v => v.Dias).Where(d => d.TrabajadorId == noche).OrderBy(d => d.Fecha)
                .Select(d => new { d.Fecha, d.SalidaReal }).ToListAsync())).Select(x => (x.Fecha, (DateTime?)x.SalidaReal)).ToList();

        var enP1 = await DiasDeAsync(a1.Id);
        var enP2 = await DiasDeAsync(a2.Id);
        enP1.Single(d => d.Fecha == D(11, 25)).Salida.ShouldBe(H(11, 26, 5, 21));
        enP1.ShouldNotContain(d => d.Fecha >= D(11, 26));
        enP2.ShouldNotContain(d => d.Fecha == D(11, 25));
        enP2.Select(d => d.Fecha).Min().ShouldBe(D(11, 26));
        enP1.Select(d => d.Fecha).Intersect(enP2.Select(d => d.Fecha)).ShouldBeEmpty();

        foreach (var version in new[] { a1, a2, b1, b2 })
        {
            (await _arnes.IntegridadAsync(version.Id)).ShouldBeTrue($"{version.PlantaNombre} {version.PeriodoCodigo} v{version.Numero}");
        }
    }

    // D-01 (marca del día siguiente que completa la noche del corte) está corregido: la caracterización E3 pasó a ser la
    // regresión de NocheDelCorteDeLosPeriodosTests.

    /// <summary>
    /// Las reglas actuales de cierre y reapertura no se tocan: un periodo cerrado no se recalcula, el otro sí, y reabrir
    /// exige motivo.
    /// </summary>
    [Fact]
    public async Task E4_las_reglas_de_cierre_y_reapertura_siguen_como_estaban()
    {
        var m = await DosPlantas.CrearAsync(_arnes);
        var p2 = await _arnes.CrearPeriodoAsync("F6A-P2", D(11, 26), D(12, 25));
        await _arnes.CoberturaAsync(m.PlantaA, m.EquipoA, D(11, 26), D(12, 25), 0);
        await _arnes.CoberturaAsync(m.PlantaB, m.EquipoBal, D(11, 26), D(12, 25), 1);
        await _arnes.CoberturaAsync(m.PlantaB, m.EquipoBmz, D(11, 26), D(12, 25), 2);
        await _arnes.RecalcularAsync(m.Periodo1);
        var v1 = await _arnes.GenerarVersionAsync(m.PlantaA, m.Periodo1, "Antes de cerrar");

        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioPeriodos>().CerrarAsync(m.Periodo1, Usuario));

        await Should.ThrowAsync<PeriodoCerradoException>(() => _arnes.RecalcularAsync(m.Periodo1));
        (await _arnes.RecalcularAsync(p2)).TrabajadoresProcesados.ShouldBe(4, "el otro periodo sigue abierto");

        // Reabrir exige motivo.
        await Should.ThrowAsync<ReglaNegocioException>(() => _arnes.ComoCoordinadorAsync(sp =>
            sp.GetRequiredService<IServicioPeriodos>().ReabrirAsync(m.Periodo1, "  ", Usuario)));
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioPeriodos>()
            .ReabrirAsync(m.Periodo1, "Corrección autorizada de la jefa de planilla", Usuario));
        (await _arnes.RecalcularAsync(m.Periodo1)).TrabajadoresProcesados.ShouldBe(4);

        // La versión congelada antes del cierre sigue intacta a lo largo de todo el ciclo.
        (await _arnes.IntegridadAsync(v1.Id)).ShouldBeTrue();
        (await _arnes.VersionesAsync(m.PlantaA, m.Periodo1)).Select(v => v.Numero).ShouldBe([1]);
    }
}
