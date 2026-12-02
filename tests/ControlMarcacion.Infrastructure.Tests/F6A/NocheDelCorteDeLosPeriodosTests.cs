using ControlMarcacion.Domain.Asistencia;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-A2, regresión de D-01: la salida de una jornada nocturna del último día del periodo cae en el día siguiente.
/// Si esa marca llega después de calcular, el periodo tiene que figurar desactualizado; las marcas que esa jornada no
/// puede reclamar no lo invalidan. SQLite temporal y migrada, servicios reales.
/// </summary>
public sealed class NocheDelCorteDeLosPeriodosTests : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private long _planta;
    private long _equipo;
    private long _diu;
    private long _noc;

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _planta = await _arnes.PlantaPorCodigoAsync("013");
        _equipo = await _arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        _diu = await _arnes.TurnoPorCodigoAsync("DIU");
        _noc = await _arnes.TurnoPorCodigoAsync("NOC");
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    private async Task<bool> AlDiaAsync(long periodo) =>
        (await _arnes.MetadatosAsync(_planta, periodo)).Calculo.EstaAlDia;

    private async Task<bool> DesactualizadoAsync(long periodo) =>
        (await _arnes.MetadatosAsync(_planta, periodo)).Calculo.Desactualizado;

    /// <summary>La noche del último día del periodo 1 se calcula con la entrada sola (sin la salida del día siguiente).</summary>
    private async Task<(long P1, long P2, long Noche, long Dia, DateOnly UltimoDia)> NocheSinSalidaAsync(DateOnly inicio, DateOnly fin)
    {
        var p1 = await _arnes.CrearPeriodoAsync("D01-P1", inicio, fin);
        var p2 = await _arnes.CrearPeriodoAsync("D01-P2", fin.AddDays(1), fin.AddDays(31));
        var noche = await _arnes.CrearTrabajadorAsync(_planta, _equipo, "16", _noc, "NOCHECORTE");
        var dia = await _arnes.CrearTrabajadorAsync(_planta, _equipo, "17", _diu, "DIURNO");
        await _arnes.CoberturaAsync(_planta, _equipo, inicio, fin.AddDays(31), 0);

        await _arnes.ImportarAsync(_planta, _equipo,
        [
            ("16", fin.ToDateTime(new TimeOnly(19, 0))),
            ("17", fin.ToDateTime(new TimeOnly(7, 0))), ("17", fin.ToDateTime(new TimeOnly(17, 21)))
        ]);
        await _arnes.RecalcularAsync(p1);

        return (p1, p2, noche, dia, fin);
    }

    [Theory]
    [InlineData("26→25", 10, 26, 11, 25)]
    [InlineData("11→10", 10, 11, 11, 10)]
    [InlineData("irregular 1–20", 11, 1, 11, 20)]
    [InlineData("calendario", 11, 1, 11, 30)]
    public async Task D01_la_salida_del_dia_siguiente_desactualiza_el_periodo_y_recalcular_completa_la_noche(
        string corte, int mi, int di, int mf, int df)
    {
        var (p1, p2, noche, _, ultimo) = await NocheSinSalidaAsync(D(mi, di), D(mf, df));
        Console.WriteLine($"D-01 {corte}: último día {ultimo:dd/MM}");

        var incompleta = await _arnes.DiaAsync(noche, ultimo);
        incompleta.Estado.ShouldBe(EstadoTareo.Incompleto);
        incompleta.MinutosTrabajados.ShouldBe(0);
        (await AlDiaAsync(p1)).ShouldBeTrue();

        // Llega la salida: es del día siguiente, ya fuera del rango del periodo.
        await Task.Delay(30);
        await _arnes.ImportarAsync(_planta, _equipo, [("16", ultimo.AddDays(1).ToDateTime(new TimeOnly(5, 21)))]);

        (await DesactualizadoAsync(p1)).ShouldBeTrue("la salida del día siguiente completa la jornada del último día");
        (await AlDiaAsync(p1)).ShouldBeFalse();

        // Congelarlo así ya no es posible.
        var rechazo = await Should.ThrowAsync<ControlMarcacion.Domain.Comun.ReglaNegocioException>(() =>
            _arnes.GenerarVersionAsync(_planta, p1, "Con la noche sin cerrar"));
        rechazo.Message.ShouldContain("no está al día");

        // Recalcular el periodo 1 resuelve la incidencia y actualiza los minutos.
        await _arnes.RecalcularAsync(p1);
        var completa = await _arnes.DiaAsync(noche, ultimo);
        completa.Estado.ShouldBeOneOf(EstadoTareo.Puntual, EstadoTareo.Tardanza);
        completa.SalidaReal.ShouldBe(ultimo.AddDays(1).ToDateTime(new TimeOnly(5, 21)));
        completa.MinutosTrabajados.ShouldBeGreaterThan(0);
        completa.TipoIncidencia.ShouldBeNull();
        completa.RequiereValidacion.ShouldBeFalse();
        (await AlDiaAsync(p1)).ShouldBeTrue();

        // La jornada pertenece a su día de inicio: el periodo siguiente no la duplica.
        await _arnes.RecalcularAsync(p2);
        var enP2 = await _arnes.DiasAsync(noche, p2);
        enP2.ShouldNotContain(d => d.Fecha == ultimo);
        enP2.Single(d => d.Fecha == ultimo.AddDays(1)).MinutosTrabajados.ShouldBe(0, "ese día no hay entrada: la salida ya era de la noche anterior");
        (await _arnes.DiasAsync(noche)).Sum(d => d.MinutosTrabajados).ShouldBe(completa.MinutosTrabajados);
        (await AlDiaAsync(p2)).ShouldBeTrue();
    }

    [Fact]
    public async Task D01_marcaciones_que_la_jornada_no_puede_reclamar_no_invalidan_el_periodo()
    {
        var (p1, _, _, _, ultimo) = await NocheSinSalidaAsync(D(10, 26), D(11, 25));
        (await AlDiaAsync(p1)).ShouldBeTrue();
        var siguiente = ultimo.AddDays(1);

        // Una marca diurna del nocturno, pasado el margen de salida (la noche cierra a las 05:21; el motor acepta hasta 6 h más).
        await Task.Delay(30);
        await _arnes.ImportarAsync(_planta, _equipo, [("16", siguiente.ToDateTime(new TimeOnly(14, 30)))]);
        (await AlDiaAsync(p1)).ShouldBeTrue("14:30 queda fuera de lo que la noche del 25/11 puede reclamar");

        // El diurno que trabaja ese día y la marca de un número que nadie tiene.
        await _arnes.ImportarAsync(_planta, _equipo,
            [("17", siguiente.ToDateTime(new TimeOnly(7, 0))), ("17", siguiente.ToDateTime(new TimeOnly(17, 21))),
             ("7777", siguiente.ToDateTime(new TimeOnly(5, 0)))]);
        (await AlDiaAsync(p1)).ShouldBeTrue("el diurno cierra su jornada el mismo día; el número sin dueño no es de nadie");

        // Y una marca dentro del periodo por el camino de siempre sigue invalidando.
        await _arnes.ImportarAsync(_planta, _equipo, [("17", ultimo.AddDays(-1).ToDateTime(new TimeOnly(7, 0)))]);
        (await DesactualizadoAsync(p1)).ShouldBeTrue();
    }

    [Fact]
    public async Task D01_la_salida_tardia_de_otra_persona_no_invalida_si_su_jornada_no_cruza_el_fin()
    {
        var (p1, _, _, _, ultimo) = await NocheSinSalidaAsync(D(10, 26), D(11, 25));

        // La salida del 26/11 05:21 con el número del DIURNO (su jornada del 25/11 cerró a las 17:21): nada que reclamar.
        await Task.Delay(30);
        await _arnes.ImportarAsync(_planta, _equipo, [("17", ultimo.AddDays(1).ToDateTime(new TimeOnly(5, 21)))]);

        (await AlDiaAsync(p1)).ShouldBeTrue();
    }

    [Fact]
    public async Task D01_anular_la_carga_de_la_salida_tambien_desactualiza_y_la_version_anterior_queda_intacta()
    {
        var (p1, p2, noche, _, ultimo) = await NocheSinSalidaAsync(D(10, 26), D(11, 25));

        // v1 con la noche incompleta (el periodo estaba al día cuando se congeló).
        var v1 = await _arnes.GenerarVersionAsync(_planta, p1, "Antes de la salida");
        var foto = await FotoAsync(v1.Id);

        await Task.Delay(30);
        var carga = await _arnes.ImportarAsync(_planta, _equipo, [("16", ultimo.AddDays(1).ToDateTime(new TimeOnly(5, 21)))]);
        (await DesactualizadoAsync(p1)).ShouldBeTrue();

        await _arnes.RecalcularAsync(p1);
        (await AlDiaAsync(p1)).ShouldBeTrue();
        var v2 = await _arnes.GenerarVersionAsync(_planta, p1, "Con la salida");
        v2.Numero.ShouldBe(2);

        // Anular la carga de la salida cambia lo que cuenta el motor: el periodo 1 vuelve a quedar viejo.
        await Task.Delay(30);
        await _arnes.ComoCoordinadorAsync(sp => sp
            .GetRequiredService<ControlMarcacion.Application.Marcaciones.IServicioImportacion>()
            .AnularAsync(carga.ImportacionId, "Archivo equivocado", Usuario));
        (await DesactualizadoAsync(p1)).ShouldBeTrue("anular la carga de la salida deja la noche otra vez incompleta");

        // Ninguna versión anterior cambió.
        (await FotoAsync(v1.Id)).ShouldBe(foto);
        (await _arnes.IntegridadAsync(v1.Id)).ShouldBeTrue();
        (await _arnes.IntegridadAsync(v2.Id)).ShouldBeTrue();
        (await _arnes.VersionesAsync(_planta, p1)).Select(v => v.Numero).ShouldBe([2, 1]);
        (await _arnes.DiaAsync(noche, ultimo)).Estado.ShouldNotBe(EstadoTareo.Incompleto, "el tareo vivo no cambia hasta recalcular");
    }

    private async Task<string> FotoAsync(long versionId)
    {
        var v = await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking()
            .Include(x => x.Trabajadores).Include(x => x.Dias).AsSplitQuery().SingleAsync(x => x.Id == versionId));

        return $"{v.Numero}|{v.HuellaContenido}|{v.HuellaSnapshot}|{v.Trabajadores.Count}|{v.Dias.Count}|" +
               string.Join(",", v.Dias.OrderBy(d => d.TrabajadorId).ThenBy(d => d.Fecha)
                   .Select(d => $"{d.TrabajadorId}:{d.Fecha:MMdd}:{d.Estado}:{d.MinutosTrabajados}"));
    }
}
