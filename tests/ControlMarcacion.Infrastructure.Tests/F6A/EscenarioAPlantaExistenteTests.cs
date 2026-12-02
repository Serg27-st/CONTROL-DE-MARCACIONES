using ControlMarcacion.Domain.Asistencia;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-A, escenario A: una planta que ya existe en el catálogo sembrado (identificada por su código, nunca por su id),
/// con turnos DIU/NOC del catálogo, incidencias y cálculo completo sobre dos periodos 26→25.
/// </summary>
/// <remarks>
/// Todo lo que se espera del cálculo se deriva de las filas del catálogo (<c>version_turno</c>) vigentes en cada fecha,
/// no de horarios escritos en la prueba: si el cálculo dejara de leer el catálogo, las cifras dejarían de coincidir.
/// </remarks>
public sealed class EscenarioAPlantaExistenteTests : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private long _planta;
    private long _equipo;
    private long _diu;
    private long _noc;
    private long _p1;
    private long _p2;

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _planta = await _arnes.PlantaPorCodigoAsync("013");
        _equipo = await _arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        _diu = await _arnes.TurnoPorCodigoAsync("DIU");
        _noc = await _arnes.TurnoPorCodigoAsync("NOC");
        _p1 = await _arnes.CrearPeriodoAsync("F6A-P1", D(10, 26), D(11, 25));
        _p2 = await _arnes.CrearPeriodoAsync("F6A-P2", D(11, 26), D(12, 25));
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    [Fact]
    public async Task A1_el_calculo_lee_el_horario_del_catalogo_vigente_en_cada_fecha_y_declara_tardanza_domingo_incompleto_y_falta()
    {
        var diu = await _arnes.CrearTrabajadorAsync(_planta, _equipo, "14", _diu, "DETERGENTES");
        var inc = await _arnes.CrearTrabajadorAsync(_planta, _equipo, "15", _diu, "INCOMPLETO");
        var sin = await _arnes.CrearTrabajadorAsync(_planta, _equipo, "16", _diu, "SINMARCAS");

        await _arnes.CoberturaAsync(_planta, _equipo, D(10, 26), D(11, 25), 0);

        // 3/11 con el horario histórico (hasta 05/11) y 10/11 con el corregido (desde 06/11).
        var antes = await _arnes.VersionDeTurnoAsync(_diu, D(11, 3));
        var despues = await _arnes.VersionDeTurnoAsync(_diu, D(11, 10));
        antes.Id.ShouldNotBe(despues.Id, "el catálogo sembrado trae dos versiones del horario DIU");

        await _arnes.ImportarAsync(_planta, _equipo,
        [
            ("14", H(11, 3, antes.HoraInicio.Hour, antes.HoraInicio.Minute)),
            ("14", H(11, 3, antes.HoraFin.Hour, antes.HoraFin.Minute)),
            ("14", H(11, 10, despues.HoraInicio.Hour, despues.HoraInicio.Minute)),
            ("14", H(11, 10, despues.HoraFin.Hour, despues.HoraFin.Minute)),
            // 12/11: entra 12 minutos después del inicio.
            ("14", H(11, 12, despues.HoraInicio.Hour, despues.HoraInicio.Minute + 12)),
            ("14", H(11, 12, despues.HoraFin.Hour, despues.HoraFin.Minute)),
            // 15/11 es domingo: el turno DIU solo aplica de lunes a sábado.
            ("14", H(11, 15, 7, 0)),
            ("14", H(11, 15, 15, 0)),
            // 16/11: una sola marca.
            ("15", H(11, 16, 7, 0))
        ]);

        await _arnes.RecalcularAsync(_p1);

        var dia3 = await _arnes.DiaAsync(diu, D(11, 3));
        var dia10 = await _arnes.DiaAsync(diu, D(11, 10));
        Console.WriteLine($"3/11: {dia3.Estado} trab={dia3.MinutosTrabajados} ord={dia3.MinutosOrdinarios} x25={dia3.MinutosExtra25} x35={dia3.MinutosExtra35} | {dia3.Observacion}");
        Console.WriteLine($"10/11: {dia10.Estado} trab={dia10.MinutosTrabajados} ord={dia10.MinutosOrdinarios} x25={dia10.MinutosExtra25} x35={dia10.MinutosExtra35} | {dia10.Observacion}");

        // Los minutos efectivos salen de la ventana y del refrigerio de la versión vigente a la fecha. De lunes a viernes
        // (y sábado en turno fijo) el ordinario llega hasta el fin teórico del turno: con las marcas justo en los
        // extremos de la ventana no hay sobretiempo. MinutosJornadaOrdinaria rige solo en rotación y días no laborables
        // (CalculadoraTareo.Repartir), así que lo que distingue a las dos versiones es la ventana y el refrigerio.
        dia3.TurnoId.ShouldBe(_diu);
        dia3.MinutosTrabajados.ShouldBe(
            (int)(antes.HoraFin - antes.HoraInicio).TotalMinutes - antes.MinutosRefrigerio);
        dia3.MinutosOrdinarios.ShouldBe(dia3.MinutosTrabajados);
        (dia3.MinutosExtra25 + dia3.MinutosExtra35).ShouldBe(0);
        dia10.MinutosTrabajados.ShouldBe(
            (int)(despues.HoraFin - despues.HoraInicio).TotalMinutes - despues.MinutosRefrigerio);
        dia10.MinutosOrdinarios.ShouldBe(dia10.MinutosTrabajados);
        (dia10.MinutosExtra25 + dia10.MinutosExtra35).ShouldBe(0);
        dia3.MinutosTrabajados.ShouldNotBe(dia10.MinutosTrabajados, "las dos versiones del catálogo difieren en ventana y refrigerio");

        // Tardanza: 12 minutos tarde con la tolerancia del catálogo (0 en la versión corregida).
        var dia12 = await _arnes.DiaAsync(diu, D(11, 12));
        Console.WriteLine($"12/11: {dia12.Estado} tard={dia12.MinutosTardanza} | {dia12.Observacion}");
        dia12.Estado.ShouldBe(EstadoTareo.Tardanza);
        dia12.MinutosTardanza.ShouldBe(12 - despues.MinutosTolerancia);

        // Domingo trabajado.
        var domingo = await _arnes.DiaAsync(diu, D(11, 15));
        Console.WriteLine($"15/11: {domingo.Estado} tipo={domingo.TipoDiaNoLaborable} trab={domingo.MinutosTrabajados} | {domingo.Observacion}");
        domingo.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.DescansoSemanal);
        domingo.MinutosTrabajados.ShouldBeGreaterThan(0);

        // Una sola marca: incompleto, y pide revisión.
        var incompleto = await _arnes.DiaAsync(inc, D(11, 16));
        Console.WriteLine($"16/11 inc: {incompleto.Estado} req={incompleto.RequiereValidacion} tipo={incompleto.TipoIncidencia} | {incompleto.Observacion}");
        incompleto.Estado.ShouldBe(EstadoTareo.Incompleto);

        // Quien no marcó ningún día tiene falta todos los días laborables del turno, y el aparato sí entregó archivo.
        var diasSin = await _arnes.DiasAsync(sin, _p1);
        diasSin.Count.ShouldBe(31, "el periodo 26/10–25/11 tiene 31 días y se calculan todos");
        diasSin.Count(d => d.Estado == EstadoTareo.Falta)
            .ShouldBe(diasSin.Count(d => d.Fecha.DayOfWeek != DayOfWeek.Sunday));
        diasSin.Where(d => d.Fecha.DayOfWeek == DayOfWeek.Sunday)
            .ShouldAllBe(d => d.Estado != EstadoTareo.Falta, "el domingo no es día de turno DIU");
        diasSin.ShouldAllBe(d => d.Estado != EstadoTareo.PendienteValidacion, "no hay días sin cobertura del aparato");
    }

    [Fact]
    public async Task A2_el_turno_nocturno_que_cruza_el_limite_de_periodo_pertenece_al_dia_de_inicio_y_no_se_duplica()
    {
        var noc = await _arnes.CrearTrabajadorAsync(_planta, _equipo, "21", _noc, "NOCTURNO");
        await _arnes.CoberturaAsync(_planta, _equipo, D(10, 26), D(12, 25), 0);

        var v = await _arnes.VersionDeTurnoAsync(_noc, D(11, 25));
        var entrada = new TimeOnly(v.HoraInicio.Hour, v.HoraInicio.Minute);
        var salida = new TimeOnly(v.HoraFin.Hour, v.HoraFin.Minute);

        // Noches del 24, 25 (cruza el corte) y 26 (ya en el periodo siguiente).
        var marcas = new List<(string, DateTime)>();
        foreach (var noche in new[] { D(11, 24), D(11, 25), D(11, 26) })
        {
            marcas.Add(("21", noche.ToDateTime(entrada)));
            marcas.Add(("21", noche.AddDays(1).ToDateTime(salida)));
        }

        await _arnes.ImportarAsync(_planta, _equipo, marcas);
        await _arnes.RecalcularAsync(_p1);
        await _arnes.RecalcularAsync(_p2);

        var enP1 = await _arnes.DiasAsync(noc, _p1);
        var enP2 = await _arnes.DiasAsync(noc, _p2);

        enP1.Select(d => d.Fecha).Min().ShouldBe(D(10, 26));
        enP1.Select(d => d.Fecha).Max().ShouldBe(D(11, 25));
        enP2.Select(d => d.Fecha).Min().ShouldBe(D(11, 26));
        enP2.Select(d => d.Fecha).Max().ShouldBe(D(12, 25));
        enP1.Select(d => d.Fecha).Intersect(enP2.Select(d => d.Fecha)).ShouldBeEmpty("ningún día está en los dos periodos");

        // La noche del 25/11 es del día 25/11 (periodo 1) y se cierra a las 05:xx del 26/11, ya dentro del periodo 2.
        var corte = enP1.Single(d => d.Fecha == D(11, 25));
        Console.WriteLine($"25/11 NOC: {corte.Estado} ent={corte.EntradaReal} sal={corte.SalidaReal} trab={corte.MinutosTrabajados} | {corte.Observacion}");
        corte.EntradaReal.ShouldBe(D(11, 25).ToDateTime(entrada));
        corte.SalidaReal.ShouldBe(D(11, 26).ToDateTime(salida));
        corte.MinutosTrabajados.ShouldBe((int)(TimeSpan.FromHours(24) - (entrada.ToTimeSpan() - salida.ToTimeSpan())).TotalMinutes - v.MinutosRefrigerio);
        corte.Estado.ShouldBeOneOf(EstadoTareo.Puntual, EstadoTareo.Tardanza);

        // Y esa misma marca de las 05:xx no se vuelve a contar en el día 26/11 del periodo 2.
        var siguiente = enP2.Single(d => d.Fecha == D(11, 26));
        siguiente.EntradaReal.ShouldBe(D(11, 26).ToDateTime(entrada), "el 26/11 empieza con la entrada de esa noche, no con la salida de la anterior");
        siguiente.SalidaReal.ShouldBe(D(11, 27).ToDateTime(salida));

        // Sin duplicar jornadas: cada minuto trabajado del trabajador sale de exactamente una jornada.
        var totalMarcado = marcas.Count / 2;
        (enP1.Concat(enP2).Count(d => d.MinutosTrabajados > 0)).ShouldBe(totalMarcado);
    }
}
