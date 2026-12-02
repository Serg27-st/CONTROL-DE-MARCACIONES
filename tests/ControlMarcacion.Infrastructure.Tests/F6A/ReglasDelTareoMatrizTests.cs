using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Asistencia.Dto;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Justificaciones;
using ControlMarcacion.Application.Solicitudes;
using ControlMarcacion.Application.Solicitudes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using Xunit.Abstractions;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6 — validación de las reglas del tareo con los servicios reales y el catálogo migrado. Cada caso es una persona, un
/// día y unas marcaciones; los minutos esperados están calculados a mano a partir de las reglas documentadas del
/// motor (ventana del turno vigente a la fecha, refrigerio del catálogo, umbral de HE de 15 min, sábado todo extra,
/// domingo y feriado al 100 %, franja nocturna 22:00–06:00) y se comparan con lo que guardó <c>TareoDiario</c>.
/// </summary>
/// <remarks>
/// No cambia reglas: cuando lo calculado difiere de lo esperado, la prueba lo dice y el caso se clasifica (error de la
/// expectativa o defecto) en el informe. Salida legible: líneas «ESC|…» con programación, marcas, esperado y calculado.
/// </remarks>
public sealed class ReglasDelTareoMatrizTests(ITestOutputHelper salida) : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private long _planta;
    private long _equipo;
    private long _diu;
    private long _noc;
    private long _p1;

    private readonly List<Caso> _casos = [];
    private int _numero = 100;

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _planta = await _arnes.PlantaPorCodigoAsync("013");
        _equipo = await _arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        _diu = await _arnes.TurnoPorCodigoAsync("DIU");
        _noc = await _arnes.TurnoPorCodigoAsync("NOC");
        _p1 = await _arnes.CrearPeriodoAsync("F6-P1", D(10, 26), D(11, 25));
        await _arnes.CrearPeriodoAsync("F6-P2", D(11, 26), D(12, 25));
        await _arnes.CoberturaAsync(_planta, _equipo, D(10, 26), D(12, 25), 0);

        // Feriado nacional de prueba: miércoles 18/11.
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioFeriados>().GuardarAsync(
            new GuardarFeriadoRequest { Fecha = D(11, 18), Descripcion = "Feriado de prueba F6" }, Usuario));
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    /// <summary>Minutos esperados. <c>null</c> = no se comprueba ese campo.</summary>
    private sealed record Esperado(
        EstadoTareo Estado, int Trabajados, int Ordinarios, int Extra25 = 0, int Extra35 = 0,
        int Nocturnos = 0, int Tardanza = 0, int SalidaAnticipada = 0,
        TipoDiaNoLaborable Tipo = TipoDiaNoLaborable.Ninguno, TipoIncidencia? Incidencia = null);

    private sealed record Caso(
        string Id, string Escenario, string Programacion, string Marcas, long Trabajador, DateOnly Fecha, Esperado Esperado, string? Desviacion = null);

    /// <summary>Da de alta a la persona (turno fijo desde el ingreso), importa sus marcas y registra el caso.</summary>
    private async Task<long> CasoAsync(
        string id, string escenario, long turno, string codigoTurno, DateOnly fecha, string descripcionMarcas,
        (int Dia, int Mes, int H, int M)[] marcas, Esperado esperado, Func<long, Task>? preparacion = null, string? desviacion = null)
    {
        var numero = (++_numero).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var trabajador = await _arnes.CrearTrabajadorAsync(_planta, _equipo, numero, turno, $"CASO{id}");

        if (marcas.Length > 0)
        {
            await _arnes.ImportarAsync(_planta, _equipo,
                marcas.Select(m => (numero, H(m.Mes, m.Dia, m.H, m.M))));
        }

        if (preparacion is not null)
        {
            await preparacion(trabajador);
        }

        _casos.Add(new Caso(id, escenario, $"{codigoTurno} desde el ingreso", descripcionMarcas, trabajador, fecha, esperado, desviacion));

        return trabajador;
    }

    private static (int, int, int, int) M(int dia, int mes, int hora, int minuto) => (dia, mes, hora, minuto);

    [Fact]
    public async Task Matriz_de_reglas_DIU_NOC_dias_especiales_incidencias_y_justificaciones()
    {
        // ───── 1. DIU: entrada, salida, tardanza, refrigerio, ordinarias y HE (horario corregido desde el 06/11) ─────
        await CasoAsync("D01", "DIU puntual", _diu, "DIU", D(11, 10), "07:00–17:21", [M(10, 11, 7, 0), M(10, 11, 17, 21)],
            new Esperado(EstadoTareo.Puntual, 576, 576));
        await CasoAsync("D02", "DIU 30 min tarde", _diu, "DIU", D(11, 11), "07:30–17:21", [M(11, 11, 7, 30), M(11, 11, 17, 21)],
            new Esperado(EstadoTareo.Tardanza, 546, 546, Tardanza: 30));
        await CasoAsync("D03", "DIU sale 9 min después (bajo el umbral de HE)", _diu, "DIU", D(11, 12), "07:00–17:30", [M(12, 11, 7, 0), M(12, 11, 17, 30)],
            new Esperado(EstadoTareo.Puntual, 576, 576));
        await CasoAsync("D04", "DIU sale 15 min después (umbral de HE)", _diu, "DIU", D(11, 13), "07:00–17:36", [M(13, 11, 7, 0), M(13, 11, 17, 36)],
            new Esperado(EstadoTareo.Puntual, 591, 576, Extra25: 15));
        await CasoAsync("D05", "DIU con 2 h 30 de HE (25 % y 35 %)", _diu, "DIU", D(11, 16), "07:00–19:51", [M(16, 11, 7, 0), M(16, 11, 19, 51)],
            new Esperado(EstadoTareo.Puntual, 726, 576, Extra25: 120, Extra35: 30));
        await CasoAsync("D06", "DIU sale 81 min antes", _diu, "DIU", D(11, 17), "07:00–16:00", [M(17, 11, 7, 0), M(17, 11, 16, 0)],
            new Esperado(EstadoTareo.Puntual, 495, 495, SalidaAnticipada: 81));

        // ───── horario histórico (vigente hasta el 05/11): catálogo por fecha, sin refrigerio ─────
        await CasoAsync("H01", "DIU histórico 07:00–17:22", _diu, "DIU", D(11, 3), "07:00–17:22", [M(3, 11, 7, 0), M(3, 11, 17, 22)],
            new Esperado(EstadoTareo.Puntual, 622, 622));
        await CasoAsync("H02", "DIU histórico con 15 min de HE", _diu, "DIU", D(11, 4), "07:00–17:37", [M(4, 11, 7, 0), M(4, 11, 17, 37)],
            new Esperado(EstadoTareo.Puntual, 637, 622, Extra25: 15));

        // ───── 2. Sábado, domingo, feriado ─────
        await CasoAsync("S01", "Sábado de turno fijo: todo sobretiempo", _diu, "DIU", D(11, 14), "07:00–15:00", [M(14, 11, 7, 0), M(14, 11, 15, 0)],
            new Esperado(EstadoTareo.Puntual, 435, 0, Extra25: 120, Extra35: 315));
        await CasoAsync("S02", "Domingo trabajado: todo al 100 %", _diu, "DIU", D(11, 15), "07:00–13:00", [M(15, 11, 7, 0), M(15, 11, 13, 0)],
            new Esperado(EstadoTareo.Puntual, 315, 0, Tipo: TipoDiaNoLaborable.DescansoSemanal));
        await CasoAsync("F01", "Feriado trabajado (miércoles 18/11)", _diu, "DIU", D(11, 18), "07:00–17:21", [M(18, 11, 7, 0), M(18, 11, 17, 21)],
            new Esperado(EstadoTareo.Puntual, 576, 0, Tipo: TipoDiaNoLaborable.Feriado));

        // ───── NOC y cruces nocturnos ─────
        await CasoAsync("N01", "NOC puntual cruza medianoche", _noc, "NOC", D(11, 9), "19:00–05:21 (+1)", [M(9, 11, 19, 0), M(10, 11, 5, 21)],
            new Esperado(EstadoTareo.Puntual, 576, 576, Nocturnos: 441));
        await CasoAsync("N02", "NOC con 39 min de HE", _noc, "NOC", D(11, 10), "19:00–06:00 (+1)", [M(10, 11, 19, 0), M(11, 11, 6, 0)],
            new Esperado(EstadoTareo.Puntual, 615, 576, Extra25: 39, Nocturnos: 480));
        await CasoAsync("N03", "NOC 20 min tarde", _noc, "NOC", D(11, 11), "19:20–05:21 (+1)", [M(11, 11, 19, 20), M(12, 11, 5, 21)],
            new Esperado(EstadoTareo.Tardanza, 556, 556, Nocturnos: 441, Tardanza: 20));
        await CasoAsync("N04", "NOC que cruza el corte de periodo (25/11→26/11)", _noc, "NOC", D(11, 25), "19:00–05:21 (+1)", [M(25, 11, 19, 0), M(26, 11, 5, 21)],
            new Esperado(EstadoTareo.Puntual, 576, 576, Nocturnos: 441));
        await CasoAsync("N05", "NOC del sábado que entra al domingo", _noc, "NOC", D(11, 14), "19:00–05:21 (+1)", [M(14, 11, 19, 0), M(15, 11, 5, 21)],
            new Esperado(EstadoTareo.Puntual, 576, 0, Extra25: 120, Extra35: 180, Nocturnos: 441));

        // ───── 4. Incompletas, faltas y días sin archivo ─────
        await CasoAsync("I01", "Solo entrada", _diu, "DIU", D(11, 19), "07:00", [M(19, 11, 7, 0)],
            new Esperado(EstadoTareo.Incompleto, 0, 0, Incidencia: TipoIncidencia.SalidaNoRegistrada));
        await CasoAsync("I02", "Solo salida", _diu, "DIU", D(11, 20), "17:21", [M(20, 11, 17, 21)],
            new Esperado(EstadoTareo.Incompleto, 0, 0, Incidencia: TipoIncidencia.IngresoNoRegistrado));
        await CasoAsync("I03", "Falta real (el aparato sí entregó archivo)", _diu, "DIU", D(11, 19), "sin marcas", [],
            new Esperado(EstadoTareo.Falta, 0, 0));

        // ───── 5. Regularización, movilidad autorizada, capacitación, licencia sin goce, refrigerio extraordinario ─────
        await CasoAsync("R01", "Regularización autorizada de la salida", _diu, "DIU", D(11, 25), "07:00 + salida regularizada 17:21", [M(25, 11, 7, 0)],
            new Esperado(EstadoTareo.Puntual, 576, 576),
            async trabajador => await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioJustificaciones>().RegularizarAsync(
                new RegistrarRegularizacionRequest
                {
                    TrabajadorId = trabajador, Fecha = D(11, 25), SalidaRegularizada = H(11, 25, 17, 21),
                    TipoIncidencia = TipoIncidencia.SalidaNoRegistrada, Motivo = "Olvidó marcar la salida; verificado"
                }, Usuario, apruebaDirectamente: true)));

        await CasoAsync("M01", "Movilidad autorizada 07:00–07:45, entra 07:40", _diu, "DIU", D(11, 23), "07:40–17:21 + permiso 07:00–07:45", [M(23, 11, 7, 40), M(23, 11, 17, 21)],
            new Esperado(EstadoTareo.Puntual, 536, 536),
            async trabajador => await AprobarSolicitudAsync(trabajador, "PER", D(11, 23), new TimeOnly(7, 0), new TimeOnly(7, 45),
                "Retraso de movilidad empresarial"));

        await CasoAsync("C01", "Capacitación (licencia con goce) sin marcas", _diu, "DIU", D(11, 24), "LCG el día completo", [],
            new Esperado(EstadoTareo.AusenciaJustificada, 576, 576),
            async trabajador => await AprobarSolicitudAsync(trabajador, "LCG", D(11, 24), null, null, "Capacitación autorizada"));

        await CasoAsync("L01", "Licencia sin goce", _diu, "DIU", D(11, 5), "LSG el día completo", [],
            new Esperado(EstadoTareo.AusenciaJustificada, 0, 0),
            async trabajador => await AprobarSolicitudAsync(trabajador, "LSG", D(11, 5), null, null, "Licencia sin goce"));

        // El ajuste de refrigerio queda atado a las marcas reales con que se aprobó: el día se calcula primero, el
        // coordinador registra el ajuste sobre ese resultado y se recalcula (si las marcas cambian después, pide revisión).
        var ajustado = await CasoAsync("A01", "Refrigerio extraordinario: descuento corregido a 30 min", _diu, "DIU", D(11, 6), "07:00–17:21 + ajuste 30", [M(6, 11, 7, 0), M(6, 11, 17, 21)],
            new Esperado(EstadoTareo.Puntual, 591, 591));
        await _arnes.RecalcularAsync(_p1);
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioAjusteRefrigerio>().RegistrarAsync(
            new RegistrarAjusteRefrigerioRequest
            {
                TrabajadorId = ajustado, Fecha = D(11, 6), MinutosDescuentoCorregido = 30,
                MinutosDescuentoAutomatico = 45, Motivo = "Refrigerio de 30 min por trabajo continuo autorizado"
            }, Usuario, apruebaDirectamente: true));
        // ───── ejecutar y comparar ─────
        await _arnes.RecalcularAsync(_p1);

        var diferencias = new List<string>();
        foreach (var caso in _casos)
        {
            var dia = await _arnes.DiaAsync(caso.Trabajador, caso.Fecha);
            var e = caso.Esperado;
            var calculado = $"{dia.Estado} trab={dia.MinutosTrabajados} ord={dia.MinutosOrdinarios} x25={dia.MinutosExtra25} x35={dia.MinutosExtra35} " +
                            $"noct={dia.MinutosNocturnos} tard={dia.MinutosTardanza} salAnt={dia.MinutosSalidaAnticipada} tipo={dia.TipoDiaNoLaborable} inc={dia.TipoIncidencia}";
            var esperado = $"{e.Estado} trab={e.Trabajados} ord={e.Ordinarios} x25={e.Extra25} x35={e.Extra35} " +
                           $"noct={e.Nocturnos} tard={e.Tardanza} salAnt={e.SalidaAnticipada} tipo={e.Tipo} inc={e.Incidencia}";
            // Una desviación documentada (defecto demostrado) se acepta SOLO con ese valor exacto: si cambia, la prueba avisa.
            var parcial = caso.Desviacion?.Split('|');
            var conDesviacion = parcial is { Length: 2 } ? esperado.Replace(parcial[0], parcial[1], StringComparison.Ordinal) : esperado;
            var veredicto = calculado == esperado ? "PASS" : calculado == conDesviacion ? "DEFECTO-DOCUMENTADO" : "FAIL";
            salida.WriteLine($"ESC|{caso.Id}|{caso.Escenario}|{caso.Programacion}|{caso.Fecha:dd/MM}|{caso.Marcas}|ESP {esperado}|CALC {calculado}|{veredicto}");

            if (veredicto == "FAIL")
            {
                diferencias.Add($"{caso.Id} {caso.Escenario}: esperado [{esperado}] ≠ calculado [{calculado}] | {dia.Observacion}");
            }
        }

        // ───── 8. Los mismos minutos en el Excel de trabajo y en el Excel final de la versión congelada ─────
        var trabajadores = _casos.Select(c => c.Trabajador).ToList();
        var v1 = await _arnes.GenerarVersionAsync(_planta, _p1, "F6 · primera versión con la matriz de reglas");
        var enLibros = await ComparadorDeLibros.CompararAsync(_arnes, _planta, _p1, v1.Id, trabajadores);
        enLibros.ForEach(d => salida.WriteLine($"LIBROS|FAIL|{d}"));
        salida.WriteLine($"LIBROS|{trabajadores.Count} personas × 8 conceptos|{(enLibros.Count == 0 ? "PASS" : "FAIL")}");

        // ───── 9. Una modificación efectiva invalida el tareo; v2 cambia solo lo que corresponde y v1 queda intacta ─────
        var foto1 = await FotoAsync(v1.Id);
        var antes = (await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking().Where(v => v.Id == v1.Id)
            .SelectMany(v => v.Dias).ToListAsync())).ToDictionary(d => (d.TrabajadorId, d.Fecha), d => d.MinutosTrabajados);
        (await _arnes.MetadatosAsync(_planta, _p1)).Calculo.EstaAlDia.ShouldBeTrue();

        await Task.Delay(30);
        await _arnes.ComoCoordinadorAsync(async sp =>
        {
            // El refrigerio del DIU pasa de 45 a 30 minutos desde el 17/11.
            var turnos = sp.GetRequiredService<IServicioTurnos>();
            var actual = (await turnos.ObtenerAsync(_diu)).ShouldNotBeNull();
            await turnos.GuardarAsync(new GuardarTurnoRequest
            {
                Id = actual.Id, Codigo = actual.Codigo, Nombre = actual.Nombre, HoraInicio = actual.HoraInicio, HoraFin = actual.HoraFin,
                MinutosRefrigerio = 30, MinutosTolerancia = actual.MinutosTolerancia,
                MinutosAnticipacionEntrada = actual.MinutosAnticipacionEntrada, MinutosAnticipacionSalida = actual.MinutosAnticipacionSalida,
                MinutosGraciaSalida = actual.MinutosGraciaSalida, MinutosJornadaOrdinaria = actual.MinutosJornadaOrdinaria,
                DiasAplicables = actual.DiasAplicables, Activo = actual.Activo, RigeDesde = D(11, 17)
            }, Usuario);
        });

        (await _arnes.MetadatosAsync(_planta, _p1)).Calculo.Desactualizado.ShouldBeTrue("cambiar el refrigerio desde el 17/11 es un cambio efectivo");
        await Should.ThrowAsync<ControlMarcacion.Domain.Comun.ReglaNegocioException>(() =>
            _arnes.GenerarVersionAsync(_planta, _p1, "Sin recalcular"));

        await _arnes.RecalcularAsync(_p1);
        var v2 = await _arnes.GenerarVersionAsync(_planta, _p1, "F6 · refrigerio de 30 min desde el 17/11");
        v2.Numero.ShouldBe(2);
        (await FotoAsync(v1.Id)).ShouldBe(foto1, "la v1 no cambia al generar la v2");
        (await _arnes.IntegridadAsync(v1.Id)).ShouldBeTrue();

        var despues = (await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking().Where(v => v.Id == v2.Id)
            .SelectMany(v => v.Dias).ToListAsync())).ToDictionary(d => (d.TrabajadorId, d.Fecha), d => d.MinutosTrabajados);
        var cambiaron = despues.Where(p => antes.TryGetValue(p.Key, out var m) && m != p.Value).ToList();
        cambiaron.ShouldNotBeEmpty();
        cambiaron.ShouldAllBe(p => p.Key.Fecha >= D(11, 17), "solo cambian los días desde la vigencia nueva");
        var d06 = _casos.Single(c => c.Id == "D06");
        antes[(d06.Trabajador, d06.Fecha)].ShouldBe(495);
        despues[(d06.Trabajador, d06.Fecha)].ShouldBe(510, "con 30 min de refrigerio el 17/11 suma 15 minutos");
        var d05 = _casos.Single(c => c.Id == "D05");
        despues[(d05.Trabajador, d05.Fecha)].ShouldBe(726, "el 16/11 es anterior a la vigencia: no cambia");
        salida.WriteLine($"V2|{cambiaron.Count} días cambiaron entre v1 y v2, todos desde el 17/11|PASS");

        enLibros.ShouldBeEmpty(string.Join(Environment.NewLine, enLibros));
        diferencias.ShouldBeEmpty(string.Join(Environment.NewLine, diferencias));
    }

    private async Task<string> FotoAsync(long versionId)
    {
        var v = await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking()
            .Include(x => x.Trabajadores).Include(x => x.Dias).AsSplitQuery().SingleAsync(x => x.Id == versionId));

        return $"{v.Numero}|{v.HuellaContenido}|{v.HuellaSnapshot}|{v.Trabajadores.Count}|{v.Dias.Count}|" +
               string.Join(",", v.Dias.OrderBy(d => d.TrabajadorId).ThenBy(d => d.Fecha)
                   .Select(d => $"{d.TrabajadorId}:{d.Fecha:MMdd}:{d.Estado}:{d.MinutosTrabajados}"));
    }

    private async Task AprobarSolicitudAsync(long trabajador, string codigoTipo, DateOnly fecha, TimeOnly? desde, TimeOnly? hasta, string observacion)
    {
        var tipo = await _arnes.LeerAsync(c => c.TiposAusencia.AsNoTracking().Where(t => t.Codigo == codigoTipo).Select(t => t.Id).SingleAsync());

        await _arnes.ComoCoordinadorAsync(async sp =>
        {
            var solicitudes = sp.GetRequiredService<IServicioSolicitudes>();
            var id = await solicitudes.GuardarAsync(new GuardarSolicitudRequest
            {
                TrabajadorId = trabajador, TipoAusenciaId = tipo, FechaInicio = fecha, FechaFin = fecha,
                HoraInicio = desde, HoraFin = hasta, Observacion = observacion
            }, Usuario);
            await solicitudes.AprobarAsync(id, Usuario);
        });
    }
}
