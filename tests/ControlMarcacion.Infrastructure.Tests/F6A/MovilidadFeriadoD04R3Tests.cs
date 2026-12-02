using System.Globalization;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Solicitudes;
using ControlMarcacion.Application.Solicitudes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Justificaciones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using Xunit.Abstractions;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-R3 — movilidad empresarial autorizada, feriado trabajado (todo HE100) y D-04, con los servicios reales sobre SQLite temporal.
/// Líneas <c>R3|…</c> por la salida estándar; matriz antes/después en la sección 17 de <c>docs/10-validacion-integral-multiplanta-f6a.md</c>.
/// </summary>
public sealed class MovilidadFeriadoD04R3Tests(ITestOutputHelper salida) : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private long _planta;
    private long _equipo;
    private long _diu;
    private long _noc;
    private long _p1;
    private long _movilidad;
    private int _numero = 1300;
    private readonly List<long> _trabajadores = [];

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _planta = await _arnes.PlantaPorCodigoAsync("013");
        _equipo = await _arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        _diu = await _arnes.TurnoPorCodigoAsync("DIU");
        _noc = await _arnes.TurnoPorCodigoAsync("NOC");
        _p1 = await _arnes.CrearPeriodoAsync("R3-P1", D(10, 26), D(11, 25));
        await _arnes.CoberturaAsync(_planta, _equipo, D(10, 26), D(11, 25), 0);
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioFeriados>().GuardarAsync(
            new GuardarFeriadoRequest { Fecha = D(11, 18), Descripcion = "Feriado de prueba R3" }, Usuario));
        _movilidad = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTiposAusencia>().GuardarAsync(
            new GuardarTipoAusenciaRequest
            {
                Codigo = "MOV", Nombre = "Movilidad empresarial", Comportamiento = ComportamientoAusencia.MovilidadEmpresarial,
                ComputaComoAsistencia = true, EsPorHoras = true
            }, Usuario));
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    private async Task<(long Id, string Numero)> PersonaAsync(string apellido, long? turno, long? cuadrilla = null)
    {
        var numero = (++_numero).ToString(CultureInfo.InvariantCulture);
        var id = await _arnes.CrearTrabajadorAsync(_planta, _equipo, numero, turno, apellido, D(10, 26), cuadrillaId: cuadrilla);
        _trabajadores.Add(id);

        return (id, numero);
    }

    private async Task MarcarAsync(string numero, params DateTime[] marcas) =>
        await _arnes.ImportarAsync(_planta, _equipo, marcas.Select(m => (numero, m)));

    private async Task<long> CuadrillaAsync(string codigo, long turno, ModalidadProgramacionCuadrilla modalidad)
    {
        var id = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>().GuardarAsync(
            new GuardarCuadrillaRequest { Codigo = codigo, Nombre = $"Cuadrilla {codigo}", PlantaId = _planta }, Usuario));
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>().ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = id, Desde = D(10, 26), Modalidad = modalidad,
                Tramos = [new TramoProgramadoRequest { TurnoId = turno, Dias = 28 }]
            }, Usuario));

        return id;
    }

    private async Task ExcepcionAsync(long trabajador, DateOnly fecha, long turno)
    {
        var solicitud = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioSolicitudes>().GuardarCambioTurnoAsync(
            new GuardarCambioTurnoRequest { TrabajadorId = trabajador, FechaEfectiva = fecha, TurnoId = turno, Motivo = "Feriado trabajado R3" }, Usuario));
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioSolicitudes>()
            .ResolverCambioTurnoAsync(solicitud, true, "Aprobada para la prueba", "coordinadora-r3"));
    }

    private async Task AutorizarMovilidadAsync(long trabajador, DateOnly fecha, TimeOnly desde, TimeOnly hasta)
    {
        await _arnes.ComoCoordinadorAsync(async sp =>
        {
            var solicitudes = sp.GetRequiredService<IServicioSolicitudes>();
            var id = await solicitudes.GuardarAsync(new GuardarSolicitudRequest
            {
                TrabajadorId = trabajador, TipoAusenciaId = _movilidad, FechaInicio = fecha, FechaFin = fecha,
                HoraInicio = desde, HoraFin = hasta, Observacion = "Incidente: la movilidad de la empresa llegó 40 min tarde"
            }, Usuario);
            await solicitudes.AprobarAsync(id, Usuario);
        });
    }

    private static int Brutos(TareoDiario d) =>
        d.EntradaReal is { } e && d.SalidaReal is { } s ? (int)(s - e).TotalMinutes : 0;

    // F6-R3.2: el 100 % es siempre el remanente (un feriado completo guarda 0/0/0, un cruce guarda los ordinarios fuera del feriado).
    private static int He100(TareoDiario d) =>
        Math.Max(0, d.MinutosTrabajados - d.MinutosOrdinarios - d.MinutosExtra25 - d.MinutosExtra35);

    private void Linea(string id, string etiqueta, TareoDiario d) =>
        salida.WriteLine(
            $"R3|{id}|{etiqueta}|{d.Fecha:dd/MM}|{d.Estado} trab={d.MinutosTrabajados} ord={d.MinutosOrdinarios} x25={d.MinutosExtra25} x35={d.MinutosExtra35} " +
            $"he100={He100(d)} tard={d.MinutosTardanza} salAnt={d.MinutosSalidaAnticipada} entrada={d.EntradaReal:HH:mm} salida={d.SalidaReal:HH:mm} tipoDia={d.TipoDiaNoLaborable}");

    // ═════════ A. Movilidad empresarial autorizada ═════════

    [Fact]
    public async Task A_movilidad_autorizada_acredita_los_minutos_y_la_autorizacion_tardia_exige_recalcular_y_genera_una_version_nueva()
    {
        var total = await PersonaAsync("MOVTOTAL", _diu);        // autorizado 40 de 40
        var parcial = await PersonaAsync("MOVPARCIAL", _diu);    // autorizado 30 de 40
        var sinAut = await PersonaAsync("SINAUTORIZAR", _diu);   // retraso sin autorización
        var incidente1 = await PersonaAsync("INCIDENTE1", _diu); // mismo incidente que otros trabajadores
        var incidente2 = await PersonaAsync("INCIDENTE2", _diu);
        var personas = new[] { total, parcial, sinAut, incidente1, incidente2 };

        foreach (var p in personas)
        {
            await MarcarAsync(p.Numero, H(11, 23, 7, 40), H(11, 23, 17, 21));
        }

        // Cálculo inicial sin ninguna autorización: todos con 40 min de tardanza y 536.
        await _arnes.RecalcularAsync(_p1);
        foreach (var p in personas)
        {
            var d = await _arnes.DiaAsync(p.Id, D(11, 23));
            Linea("A", "antes de autorizar", d);
            (d.MinutosTardanza, d.MinutosTrabajados, d.MinutosOrdinarios).ShouldBe((40, 536, 536));
        }

        var v1 = await _arnes.GenerarVersionAsync(_planta, _p1, "R3 antes de la movilidad");

        // La autorización llega DESPUÉS del cálculo.
        await AutorizarMovilidadAsync(total.Id, D(11, 23), new(7, 0), new(7, 40));
        await AutorizarMovilidadAsync(parcial.Id, D(11, 23), new(7, 0), new(7, 30));
        await AutorizarMovilidadAsync(incidente1.Id, D(11, 23), new(7, 0), new(7, 40));
        await AutorizarMovilidadAsync(incidente2.Id, D(11, 23), new(7, 0), new(7, 40));

        // El tareo no cambia hasta recalcular; el periodo avisa y no deja sellar una versión final sobre cifras viejas.
        (await _arnes.DiaAsync(total.Id, D(11, 23))).MinutosTardanza.ShouldBe(40);
        (await _arnes.MetadatosAsync(_planta, _p1)).Calculo.Desactualizado.ShouldBeTrue("una justificación aprobada después del cálculo desactualiza el periodo");
        await Should.ThrowAsync<ReglaNegocioException>(() => _arnes.GenerarVersionAsync(_planta, _p1, "R3 sin recalcular"));

        await _arnes.RecalcularAsync(_p1);
        await _arnes.RecalcularAsync(_p1);   // idempotente: no se acredita dos veces

        var dTotal = await _arnes.DiaAsync(total.Id, D(11, 23));
        var dParcial = await _arnes.DiaAsync(parcial.Id, D(11, 23));
        var dSin = await _arnes.DiaAsync(sinAut.Id, D(11, 23));
        var dI1 = await _arnes.DiaAsync(incidente1.Id, D(11, 23));
        var dI2 = await _arnes.DiaAsync(incidente2.Id, D(11, 23));
        foreach (var (e, d) in new[] { ("autorizado 40/40", dTotal), ("autorizado 30/40", dParcial), ("sin autorización", dSin), ("incidente 1", dI1), ("incidente 2", dI2) })
        {
            Linea("A", e, d);
        }

        (dTotal.MinutosTardanza, dTotal.MinutosTrabajados, dTotal.MinutosOrdinarios, dTotal.Estado).ShouldBe((0, 576, 576, EstadoTareo.Puntual));
        (dParcial.MinutosTardanza, dParcial.MinutosTrabajados, dParcial.MinutosOrdinarios, dParcial.Estado).ShouldBe((10, 566, 566, EstadoTareo.Tardanza));
        (dSin.MinutosTardanza, dSin.MinutosTrabajados, dSin.MinutosOrdinarios).ShouldBe((40, 536, 536));
        foreach (var d in new[] { dI1, dI2 })
        {
            (d.MinutosTardanza, d.MinutosTrabajados, d.MinutosOrdinarios).ShouldBe((0, 576, 576));
        }

        // La entrada biométrica real se conserva y no hay marcas inventadas: solo las dos del equipo.
        dTotal.EntradaReal.ShouldBe(H(11, 23, 7, 40));
        dTotal.Observacion.ShouldNotBeNull().ShouldContain("MOVILIDAD EMPRESARIAL");
        var marcas = await _arnes.LeerAsync(c => c.MarcacionesCrudas.AsNoTracking().CountAsync(m => m.IdMarcador == total.Numero));
        marcas.ShouldBe(2);
        var justificaciones = await _arnes.LeerAsync(c => c.Justificaciones.AsNoTracking()
            .Where(j => j.TrabajadorId == total.Id).Select(j => new { j.Tipo, j.TipoAusenciaId, j.Estado }).ToListAsync());
        justificaciones.Count.ShouldBe(1, "una sola justificación por día: nada se acredita dos veces");
        justificaciones[0].Tipo.ShouldBe(TipoJustificacion.PermisoParcial);
        justificaciones[0].TipoAusenciaId.ShouldBe(_movilidad);

        // Una segunda autorización del mismo día no se acepta (y por tanto no duplica la acreditación).
        await Should.ThrowAsync<Exception>(() => AutorizarMovilidadAsync(total.Id, D(11, 23), new(7, 0), new(7, 40)));
        (await _arnes.DiaAsync(total.Id, D(11, 23))).MinutosOrdinarios.ShouldBe(576);

        // La versión final anterior sigue intacta y la nueva queda aparte.
        (await _arnes.IntegridadAsync(v1.Id)).ShouldBeTrue();
        var v2 = await _arnes.GenerarVersionAsync(_planta, _p1, "R3 con la movilidad autorizada");
        var previa = (await _arnes.VersionesAsync(_planta, _p1)).Single(v => v.Id == v1.Id);
        previa.HuellaContenido.ShouldBe(v1.HuellaContenido);
        previa.HuellaSnapshot.ShouldBe(v1.HuellaSnapshot);
        v2.HuellaContenido.ShouldNotBe(v1.HuellaContenido);

        // TareoDiario = Excel de trabajo = Excel final.
        var diferencias = await ComparadorDeLibros.CompararAsync(_arnes, _planta, _p1, v2.Id, _trabajadores);
        diferencias.ShouldBeEmpty(string.Join(Environment.NewLine, diferencias));
    }

    [Fact]
    public async Task A_el_tipo_movilidad_se_registra_por_horas_y_no_cambia_de_comportamiento_si_ya_se_usa()
    {
        await Should.ThrowAsync<ReglaNegocioException>(() => _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTiposAusencia>().GuardarAsync(
            new GuardarTipoAusenciaRequest { Codigo = "MOV2", Nombre = "Movilidad por días", Comportamiento = ComportamientoAusencia.MovilidadEmpresarial, EsPorHoras = false },
            Usuario)));
    }

    // ═════════ B. Feriado trabajado (18/11): todo HE100 ═════════

    [Fact]
    public async Task B_feriado_trabajado_es_todo_HE100_en_todas_las_fuentes_y_los_libros_coinciden()
    {
        var individual = await PersonaAsync("FERIND", _diu);
        var automatica = await PersonaAsync("FERAUT", null, await CuadrillaAsync("R3A", _diu, ModalidadProgramacionCuadrilla.Automatica));
        var finita = await PersonaAsync("FERFIN", null, await CuadrillaAsync("R3F", _diu, ModalidadProgramacionCuadrilla.Finita));
        var excepcion = await PersonaAsync("FEREXC", _diu);
        var alterno = await _arnes.CrearTurnoAsync("R3ALT", "R3 alterno diurno", new TimeOnly(7, 0), new TimeOnly(17, 21), 45, 0, 576);
        var parcial = await PersonaAsync("FERPARCIAL", _diu);
        var adicional = await PersonaAsync("FERADIC", _diu);
        var nocInicia = await PersonaAsync("FERNOCINI", _noc);
        var nocPrevia = await PersonaAsync("FERNOCPREV", _noc);

        foreach (var p in new[] { individual, automatica, finita, excepcion })
        {
            await MarcarAsync(p.Numero, H(11, 18, 7, 0), H(11, 18, 17, 21));
        }

        await ExcepcionAsync(excepcion.Id, D(11, 18), alterno);
        await MarcarAsync(parcial.Numero, H(11, 18, 7, 0), H(11, 18, 12, 0));
        await MarcarAsync(adicional.Numero, H(11, 18, 7, 0), H(11, 18, 19, 51));
        await MarcarAsync(nocInicia.Numero, H(11, 18, 19, 0), H(11, 19, 5, 21));
        await MarcarAsync(nocPrevia.Numero, H(11, 17, 19, 0), H(11, 18, 5, 21));
        await _arnes.RecalcularAsync(_p1);

        foreach (var (etiqueta, p) in new[] { ("individual", individual), ("cuadrilla automática", automatica), ("cuadrilla finita", finita), ("excepción autorizada", excepcion) })
        {
            var d = await _arnes.DiaAsync(p.Id, D(11, 18));
            Linea("B", etiqueta, d);
            (d.TipoDiaNoLaborable, d.MinutosTrabajados, d.MinutosOrdinarios, d.MinutosExtra25, d.MinutosExtra35, He100(d))
                .ShouldBe((TipoDiaNoLaborable.Feriado, 576, 0, 0, 0, 576), etiqueta);
        }

        var dParcial = await _arnes.DiaAsync(parcial.Id, D(11, 18));
        var dAdicional = await _arnes.DiaAsync(adicional.Id, D(11, 18));
        var dNocInicia = await _arnes.DiaAsync(nocInicia.Id, D(11, 18));
        var dNocPrevia = await _arnes.DiaAsync(nocPrevia.Id, D(11, 17));
        Linea("B", "parcial 07:00–12:00", dParcial);
        Linea("B", "con horas adicionales 07:00–19:51", dAdicional);
        Linea("B", "NOC que inicia en el feriado", dNocInicia);
        Linea("B", "NOC que inicia el día previo (jornada del 17/11)", dNocPrevia);
        (dParcial.MinutosTrabajados, dParcial.MinutosOrdinarios, dParcial.MinutosExtra25, dParcial.MinutosExtra35, He100(dParcial)).ShouldBe((255, 0, 0, 0, 255));
        (dAdicional.MinutosTrabajados, dAdicional.MinutosOrdinarios, dAdicional.MinutosExtra25, dAdicional.MinutosExtra35, He100(dAdicional)).ShouldBe((726, 0, 0, 0, 726));
        // F6-R3.2: la fecha de inicio manda sobre la fila (FER-NAC-05/06), pero lo trabajado dentro del feriado es HE100.
        // NOC que inicia en el feriado: 255 min hasta las 00:00 al 100 %; 321 min del día hábil siguiente, ordinarios.
        (dNocInicia.TipoDiaNoLaborable, dNocInicia.MinutosTrabajados, dNocInicia.MinutosOrdinarios, He100(dNocInicia)).ShouldBe((TipoDiaNoLaborable.Feriado, 576, 321, 255));
        // NOC que inicia el día previo: 255 min ordinarios hasta las 00:00; 321 min dentro del feriado al 100 %.
        (dNocPrevia.TipoDiaNoLaborable, dNocPrevia.MinutosTrabajados, dNocPrevia.MinutosOrdinarios, He100(dNocPrevia)).ShouldBe((TipoDiaNoLaborable.Ninguno, 576, 255, 321));
        (await _arnes.DiaAsync(nocPrevia.Id, D(11, 18))).MinutosTrabajados.ShouldBe(0, "los minutos del feriado ya están en la jornada del 17/11: no se duplican");

        // Libros: HE100 en horas, ordinarias/HE25/HE35 en cero para el feriado.
        var version = await _arnes.GenerarVersionAsync(_planta, _p1, "R3 feriado");
        var trabajo = await _arnes.ExcelDeTrabajoAsync(_planta, _p1);
        using var libroTrabajo = ExcelLector.Abrir(trabajo.Libro);
        using var libroFinal = ExcelLector.Abrir(await _arnes.ExcelFinalAsync(version.Id));
        foreach (var (persona, ordinarias, he100) in new[]
                 { (individual, 0m, 9.60m), (automatica, 0m, 9.60m), (finita, 0m, 9.60m), (excepcion, 0m, 9.60m), (parcial, 0m, 4.25m),
                   (adicional, 0m, 12.10m), (nocInicia, 5.35m, 4.25m), (nocPrevia, 4.25m, 5.35m) })
        {
            var dni = await _arnes.LeerAsync(c => c.Trabajadores.AsNoTracking().Where(t => t.Id == persona.Id).Select(t => t.NumeroDocumento).SingleAsync());
            var filaT = ExcelLector.FilaDeDni(libroTrabajo.Worksheet("Tareo"), dni, 2, 7).ShouldNotBeNull();
            var filaF = ExcelLector.FilaDeDni(libroFinal.Worksheet(1), dni, 2, 4).ShouldNotBeNull();
            foreach (var (hoja, fila, columnas) in new[] { (libroTrabajo.Worksheet("Tareo"), filaT, (30, 31, 32, 33)), (libroFinal.Worksheet(1), filaF, (40, 41, 42, 43)) })
            {
                var (ord, x25, x35, x100) = (ExcelLector.Numero(hoja, fila, columnas.Item1), ExcelLector.Numero(hoja, fila, columnas.Item2),
                    ExcelLector.Numero(hoja, fila, columnas.Item3), ExcelLector.Numero(hoja, fila, columnas.Item4));
                (ord, x25, x35, x100).ShouldBe((ordinarias, 0m, 0m, he100), dni);
            }
        }

        var diferencias = await ComparadorDeLibros.CompararAsync(_arnes, _planta, _p1, version.Id, _trabajadores);
        diferencias.ShouldBeEmpty(string.Join(Environment.NewLine, diferencias));
    }

    // ═════════ C. D-04 ═════════

    [Fact]
    public async Task C_descanso_semanal_no_informa_salida_anticipada_y_los_demas_indicadores_se_conservan()
    {
        var domingo = await PersonaAsync("DOMTEMPRANO", _diu);
        var domTarde = await PersonaAsync("DOMTARDE", _diu);
        var feriado = await PersonaAsync("FERTEMPRANO", _diu);
        var lunes = await PersonaAsync("LUNTEMPRANO", _diu);
        var sabado = await PersonaAsync("SABTEMPRANO", _diu);

        await MarcarAsync(domingo.Numero, H(11, 15, 7, 0), H(11, 15, 13, 0));
        await MarcarAsync(domTarde.Numero, H(11, 15, 9, 0), H(11, 15, 13, 0));
        await MarcarAsync(feriado.Numero, H(11, 18, 9, 0), H(11, 18, 13, 0));
        await MarcarAsync(lunes.Numero, H(11, 16, 7, 0), H(11, 16, 13, 0));
        await MarcarAsync(sabado.Numero, H(11, 14, 9, 0), H(11, 14, 13, 0));
        await _arnes.RecalcularAsync(_p1);

        var a = await _arnes.DiaAsync(domingo.Id, D(11, 15));
        var b = await _arnes.DiaAsync(domTarde.Id, D(11, 15));
        var c = await _arnes.DiaAsync(feriado.Id, D(11, 18));
        var d = await _arnes.DiaAsync(lunes.Id, D(11, 16));
        var e = await _arnes.DiaAsync(sabado.Id, D(11, 14));
        Linea("C", "domingo 07:00–13:00", a);
        Linea("C", "domingo 09:00–13:00", b);
        Linea("C", "feriado 09:00–13:00", c);
        Linea("C", "lunes 07:00–13:00", d);
        Linea("C", "sábado fijo 09:00–13:00", e);

        (a.MinutosSalidaAnticipada, a.MinutosTrabajados, a.MinutosOrdinarios, He100(a)).ShouldBe((0, 315, 0, 315));
        (b.MinutosSalidaAnticipada, b.MinutosTardanza, b.MinutosTrabajados, He100(b)).ShouldBe((0, 120, 195, 195));
        a.Observacion.ShouldNotBeNull().ShouldNotContain("salida anticipada");
        // Conservados: feriado (decisión pendiente de GCA), laborable y sábado fijo.
        (c.MinutosSalidaAnticipada, c.MinutosTardanza, He100(c)).ShouldBe((261, 120, 195));
        d.MinutosSalidaAnticipada.ShouldBe(261);
        e.MinutosSalidaAnticipada.ShouldBe(0);
    }
}
