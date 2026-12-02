using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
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
/// F6 — conciliación de reglas de negocio del tareo (solo lectura de producción). Reproduce los casos prioritarios con los
/// servicios reales, imprime líneas «CONC|…» (resultado actual) y fija el comportamiento ACTUAL para que cualquier cambio
/// futuro se note. Que algo pase aquí no significa que la regla esté confirmada: la clasificación PASS / PENDIENTE DE
/// CONFIRMACIÓN / FAIL está en <c>docs/10-validacion-integral-multiplanta-f6a.md</c> (sección 13).
/// </summary>
public sealed class ConciliacionDeReglasDelTareoTests(ITestOutputHelper salida) : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private long _planta;
    private long _equipo;
    private long _diu;
    private long _noc;
    private long _p1;
    private int _numero = 500;
    private readonly List<long> _trabajadores = [];

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _planta = await _arnes.PlantaPorCodigoAsync("013");
        _equipo = await _arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        _diu = await _arnes.TurnoPorCodigoAsync("DIU");
        _noc = await _arnes.TurnoPorCodigoAsync("NOC");
        _p1 = await _arnes.CrearPeriodoAsync("CONC-P1", D(10, 26), D(11, 25));
        await _arnes.CrearPeriodoAsync("CONC-P2", D(11, 26), D(12, 25));
        await _arnes.CoberturaAsync(_planta, _equipo, D(10, 26), D(12, 25), 0);
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioFeriados>().GuardarAsync(
            new GuardarFeriadoRequest { Fecha = D(11, 18), Descripcion = "Feriado de prueba" }, Usuario));
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    private async Task<(long Trabajador, string Numero)> PersonaAsync(string apellido, long? turno, long? cuadrilla = null)
    {
        var numero = (++_numero).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var id = await _arnes.CrearTrabajadorAsync(_planta, _equipo, numero, turno, apellido, D(10, 26), cuadrillaId: cuadrilla);
        _trabajadores.Add(id);

        return (id, numero);
    }

    private async Task MarcarAsync(string numero, params DateTime[] marcas) =>
        await _arnes.ImportarAsync(_planta, _equipo, marcas.Select(m => (numero, m)));

    private async Task<long> CuadrillaAsync(string codigo, long turno, int dias)
    {
        var id = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>().GuardarAsync(
            new GuardarCuadrillaRequest { Codigo = codigo, Nombre = $"Cuadrilla {codigo}", PlantaId = _planta }, Usuario));
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>().ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = id, Desde = D(10, 26), Modalidad = ModalidadProgramacionCuadrilla.Automatica,
                Tramos = [new TramoProgramadoRequest { TurnoId = turno, Dias = dias }]
            }, Usuario));

        return id;
    }

    private string Linea(string id, string tema, TareoDiario d)
    {
        var linea = $"CONC|{id}|{tema}|{d.Fecha:dd/MM}|{d.Estado} trab={d.MinutosTrabajados} ord={d.MinutosOrdinarios} x25={d.MinutosExtra25} " +
                    $"x35={d.MinutosExtra35} he100={Dominio100(d)} noct={d.MinutosNocturnos} tard={d.MinutosTardanza} salAnt={d.MinutosSalidaAnticipada} " +
                    $"tipo={d.TipoDiaNoLaborable} turno={d.TurnoId}";
        salida.WriteLine(linea);

        return linea;
    }

    private static int Dominio100(TareoDiario d) =>
        d.TipoDiaNoLaborable != TipoDiaNoLaborable.Ninguno
            ? d.MinutosTrabajados
            : Math.Max(0, d.MinutosTrabajados - d.MinutosOrdinarios - d.MinutosExtra25 - d.MinutosExtra35);

    // ═════════════════ 1. Movilidad autorizada ═════════════════

    [Fact]
    public async Task K1_movilidad_autorizada_solo_exonera_la_tardanza_y_no_acredita_los_minutos_de_la_ventana()
    {
        var (sin, nSin) = await PersonaAsync("SINPERMISO", _diu);
        var (cubre, nCubre) = await PersonaAsync("PERMISO45", _diu);
        var (parcial, nParcial) = await PersonaAsync("PERMISO30", _diu);

        foreach (var n in new[] { nSin, nCubre, nParcial })
        {
            await MarcarAsync(n, H(11, 23, 7, 40), H(11, 23, 17, 21));
        }

        await Permiso(cubre, new TimeOnly(7, 0), new TimeOnly(7, 45));
        await Permiso(parcial, new TimeOnly(7, 0), new TimeOnly(7, 30));
        await _arnes.RecalcularAsync(_p1);

        var a = await _arnes.DiaAsync(sin, D(11, 23));
        var b = await _arnes.DiaAsync(cubre, D(11, 23));
        var c = await _arnes.DiaAsync(parcial, D(11, 23));
        Linea("K1a", "ingreso 07:40 sin permiso", a);
        Linea("K1b", "ingreso 07:40, permiso 07:00–07:45 (cubre toda la tardanza)", b);
        Linea("K1c", "ingreso 07:40, permiso 07:00–07:30 (cubre 30 de 40)", c);

        // Sin permiso: tardanza 40 y los mismos 536 minutos trabajados.
        (a.Estado, a.MinutosTardanza, a.MinutosTrabajados, a.MinutosOrdinarios).ShouldBe((EstadoTareo.Tardanza, 40, 536, 536));
        // Con permiso que cubre: tardanza 0 y SIGUEN siendo 536: no se acreditan los 40 minutos de la ventana.
        (b.Estado, b.MinutosTardanza, b.MinutosTrabajados, b.MinutosOrdinarios).ShouldBe((EstadoTareo.Puntual, 0, 536, 536));
        (c.Estado, c.MinutosTardanza, c.MinutosTrabajados, c.MinutosOrdinarios).ShouldBe((EstadoTareo.Tardanza, 10, 536, 536));
        b.Observacion.ShouldNotBeNull().ShouldContain("PERMISO PARCIAL de 07:00 a 07:45");
    }

    private async Task Permiso(long trabajador, TimeOnly desde, TimeOnly hasta)
    {
        var tipo = await _arnes.LeerAsync(c => c.TiposAusencia.AsNoTracking().Where(t => t.Codigo == "PER").Select(t => t.Id).SingleAsync());
        await _arnes.ComoCoordinadorAsync(async sp =>
        {
            var solicitudes = sp.GetRequiredService<IServicioSolicitudes>();
            var id = await solicitudes.GuardarAsync(new GuardarSolicitudRequest
            {
                TrabajadorId = trabajador, TipoAusenciaId = tipo, FechaInicio = D(11, 23), FechaFin = D(11, 23),
                HoraInicio = desde, HoraFin = hasta, Observacion = "Retraso de movilidad empresarial"
            }, Usuario);
            await solicitudes.AprobarAsync(id, Usuario);
        });
    }

    // ═════════════════ 2. Sábado: fijo individual vs rotación colectiva ═════════════════

    [Fact]
    public async Task K2_el_mismo_sabado_como_turno_fijo_y_como_rotacion_solo_difiere_cuando_el_turno_aplica_todos_los_dias()
    {
        // Turno de «todos los días» con refrigerio de 30 (07:00–15:30): lo único distinto entre los dos trabajadores es la fuente.
        var todos = await _arnes.CrearTurnoAsync("TODOS", "Todos los días", new TimeOnly(7, 0), new TimeOnly(15, 30), 30, 0, 480,
            dias: DiasSemana.Todos);
        var cuadrillaDiu = await CuadrillaAsync("SABDIU", _diu, 28);
        var cuadrillaTodos = await CuadrillaAsync("SABTODOS", todos, 28);

        var (fijoDiu, nFd) = await PersonaAsync("FIJODIU", _diu);
        var (rotDiu, nRd) = await PersonaAsync("ROTDIU", null, cuadrillaDiu);
        var (fijoTodos, nFt) = await PersonaAsync("FIJOTODOS", todos);
        var (rotTodos, nRt) = await PersonaAsync("ROTTODOS", null, cuadrillaTodos);

        // Mismo sábado 14/11 y las mismas marcas para cada tipo de turno.
        await MarcarAsync(nFd, H(11, 14, 7, 0), H(11, 14, 15, 0));
        await MarcarAsync(nRd, H(11, 14, 7, 0), H(11, 14, 15, 0));
        await MarcarAsync(nFt, H(11, 14, 7, 0), H(11, 14, 15, 30));
        await MarcarAsync(nRt, H(11, 14, 7, 0), H(11, 14, 15, 30));
        await _arnes.RecalcularAsync(_p1);

        var fd = await _arnes.DiaAsync(fijoDiu, D(11, 14));
        var rd = await _arnes.DiaAsync(rotDiu, D(11, 14));
        var ft = await _arnes.DiaAsync(fijoTodos, D(11, 14));
        var rt = await _arnes.DiaAsync(rotTodos, D(11, 14));
        Linea("K2a", "sábado DIU fijo", fd);
        Linea("K2b", "sábado DIU en cuadrilla (rotación colectiva)", rd);
        Linea("K2c", "sábado turno «todos los días» fijo", ft);
        Linea("K2d", "sábado turno «todos los días» en cuadrilla", rt);

        static (EstadoTareo, int, int, int, int, int, int) Huella(TareoDiario d) =>
            (d.Estado, d.MinutosTrabajados, d.MinutosOrdinarios, d.MinutosExtra25, d.MinutosExtra35, d.MinutosTardanza, d.MinutosSalidaAnticipada);

        // Turno de lunes a sábado: la fuente de programación NO cambia nada.
        Huella(rd).ShouldBe(Huella(fd));
        (fd.MinutosOrdinarios, fd.MinutosExtra25, fd.MinutosExtra35).ShouldBe((0, 120, 315));

        // Turno de «todos los días»: refrigerio idéntico (30) en las dos fuentes; la clasificación SÍ cambia por la fuente.
        ft.MinutosTrabajados.ShouldBe(rt.MinutosTrabajados);
        ft.MinutosTrabajados.ShouldBe(480);
        (ft.MinutosOrdinarios, ft.MinutosExtra25, ft.MinutosExtra35).ShouldBe((0, 120, 360), "turno fijo: sábado todo sobretiempo");
        (rt.MinutosOrdinarios, rt.MinutosExtra25, rt.MinutosExtra35).ShouldBe((480, 0, 0), "régimen rotativo semanal: el sábado programado es ordinario");
    }

    // ═════════════════ 3. NOC sábado → domingo ═════════════════

    [Fact]
    public async Task K3_noc_sabado_a_domingo_conserva_los_minutos_y_se_atribuye_al_sabado()
    {
        var (sab, nSab) = await PersonaAsync("NOCSAB", _noc);
        var (vie, nVie) = await PersonaAsync("NOCVIE", _noc);
        var (dom, nDom) = await PersonaAsync("NOCDOM", _noc);

        await MarcarAsync(nSab, H(11, 14, 19, 0), H(11, 15, 5, 21));    // sábado → domingo
        await MarcarAsync(nVie, H(11, 13, 19, 0), H(11, 14, 5, 21));    // viernes → sábado
        await MarcarAsync(nDom, H(11, 15, 19, 0), H(11, 16, 5, 21));    // domingo → lunes
        await _arnes.RecalcularAsync(_p1);

        var s = await _arnes.DiaAsync(sab, D(11, 14));
        var sDom = await _arnes.DiaAsync(sab, D(11, 15));
        var v = await _arnes.DiaAsync(vie, D(11, 13));
        var vSab = await _arnes.DiaAsync(vie, D(11, 14));
        var d = await _arnes.DiaAsync(dom, D(11, 15));
        Linea("K3a", "NOC sábado 19:00 → domingo 05:21", s);
        Linea("K3a'", "   fila del domingo de la misma persona", sDom);
        Linea("K3b", "NOC viernes 19:00 → sábado 05:21", v);
        Linea("K3b'", "   fila del sábado de la misma persona", vSab);
        Linea("K3c", "NOC domingo 19:00 → lunes 05:21", d);

        // Sábado→domingo: 576 minutos físicos efectivos repartidos sin perder ni duplicar: 120 al 25 %, 180 al 35 % (tramo hasta las 00:00,
        // 300 min) y 276 al 100 % (remanente desde las 00:00). La jornada es del sábado; el domingo no suma nada.
        (s.MinutosTrabajados, s.MinutosOrdinarios, s.MinutosExtra25, s.MinutosExtra35, Dominio100(s)).ShouldBe((576, 0, 120, 180, 276));
        (s.MinutosExtra25 + s.MinutosExtra35 + Dominio100(s)).ShouldBe(s.MinutosTrabajados);
        s.MinutosNocturnos.ShouldBe(441);
        sDom.MinutosTrabajados.ShouldBe(0, "los minutos del domingo ya están en la jornada del sábado");
        sDom.EntradaReal.ShouldBeNull();

        // Viernes→sábado: jornada regular, sin HE por cruzar a sábado (VIG-NOC-WE-01).
        (v.MinutosTrabajados, v.MinutosOrdinarios, v.MinutosExtra25 + v.MinutosExtra35).ShouldBe((576, 576, 0));
        vSab.MinutosTrabajados.ShouldBe(0);

        // Domingo→lunes: día de descanso semanal trabajado, todo al 100 %.
        (d.TipoDiaNoLaborable, d.MinutosTrabajados, d.MinutosOrdinarios).ShouldBe((TipoDiaNoLaborable.DescansoSemanal, 576, 0));
    }

    [Fact]
    public async Task K3d_la_ubicacion_del_refrigerio_en_el_cruce_depende_de_una_ventana_que_el_servicio_no_permite_configurar()
    {
        var (sab, nSab) = await PersonaAsync("NOCSABV", _noc);
        await MarcarAsync(nSab, H(11, 14, 19, 0), H(11, 15, 5, 21));
        await _arnes.RecalcularAsync(_p1);
        var sinVentana = await _arnes.DiaAsync(sab, D(11, 14));
        Linea("K3d-1", "NOC sáb→dom, refrigerio como descuento fijo (catálogo real)", sinVentana);

        // Se simula un catálogo con la ventana de refrigerio 21:30–22:15 escrita directamente en la tabla (no hay servicio que lo haga).
        await _arnes.EjecutarAsync(
            $"UPDATE version_turno SET hora_inicio_refrigerio = '21:30:00', hora_fin_refrigerio = '22:15:00' WHERE turno_id = {_noc} AND fecha_fin IS NULL");
        await _arnes.EjecutarAsync(
            $"UPDATE turno SET hora_inicio_refrigerio = '21:30:00', hora_fin_refrigerio = '22:15:00' WHERE id = {_noc}");
        await _arnes.RecalcularAsync(_p1);
        var conVentana = await _arnes.DiaAsync(sab, D(11, 14));
        Linea("K3d-2", "NOC sáb→dom, ventana de refrigerio 21:30–22:15 configurada", conVentana);

        (sinVentana.MinutosExtra25, sinVentana.MinutosExtra35, Dominio100(sinVentana)).ShouldBe((120, 180, 276));
        (conVentana.MinutosTrabajados, conVentana.MinutosExtra25, conVentana.MinutosExtra35, Dominio100(conVentana)).ShouldBe((576, 120, 135, 321));
        (conVentana.MinutosExtra25 + conVentana.MinutosExtra35 + Dominio100(conVentana)).ShouldBe(576, "ningún minuto se pierde ni se duplica");
    }

    // ═════════════════ 4. Feriado trabajado ═════════════════

    [Fact]
    public async Task K4_feriado_trabajado_se_clasifica_como_dia_no_laborable_y_los_libros_lo_llevan_integro_a_HE100()
    {
        var (completo, nC) = await PersonaAsync("FERCOMPLETO", _diu);
        var (largo, nL) = await PersonaAsync("FERLARGO", _diu);
        var (parcial, nP) = await PersonaAsync("FERPARCIAL", _diu);
        var (nocIni, nNi) = await PersonaAsync("FERNOCINI", _noc);
        var (nocPrevio, nNp) = await PersonaAsync("FERNOCPREVIO", _noc);

        await MarcarAsync(nC, H(11, 18, 7, 0), H(11, 18, 17, 21));
        await MarcarAsync(nL, H(11, 18, 7, 0), H(11, 18, 19, 51));
        await MarcarAsync(nP, H(11, 18, 7, 0), H(11, 18, 12, 0));
        await MarcarAsync(nNi, H(11, 18, 19, 0), H(11, 19, 5, 21));     // empieza en el feriado
        await MarcarAsync(nNp, H(11, 17, 19, 0), H(11, 18, 5, 21));     // empieza el día antes y cruza al feriado
        await _arnes.RecalcularAsync(_p1);

        var c = await _arnes.DiaAsync(completo, D(11, 18));
        var l = await _arnes.DiaAsync(largo, D(11, 18));
        var p = await _arnes.DiaAsync(parcial, D(11, 18));
        var ni = await _arnes.DiaAsync(nocIni, D(11, 18));
        var np = await _arnes.DiaAsync(nocPrevio, D(11, 17));
        Linea("K4a", "feriado DIU 07:00–17:21", c);
        Linea("K4b", "feriado DIU 07:00–19:51 (2 h 30 más allá del turno)", l);
        Linea("K4c", "feriado DIU parcial 07:00–12:00", p);
        Linea("K4d", "NOC que inicia el feriado 19:00 → 05:21", ni);
        Linea("K4e", "NOC que inicia el día previo (17/11) y cruza al feriado", np);

        c.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);
        (c.MinutosTrabajados, c.MinutosOrdinarios, c.MinutosExtra25 + c.MinutosExtra35).ShouldBe((576, 0, 0));
        // Con más horas que la jornada, TareoDiario conserva su reparto interno (ordinario hasta la jornada, resto 25/35)...
        (l.MinutosTrabajados, l.MinutosOrdinarios, l.MinutosExtra25, l.MinutosExtra35).ShouldBe((726, 0, 0, 0));
        // ...y el trabajo parcial no se completa a jornada.
        (p.MinutosTrabajados, p.MinutosOrdinarios).ShouldBe((255, 0));
        // F6-R3.2: la fecha de inicio sigue mandando sobre a qué fila va la jornada (FER-NAC-05/06), pero lo
        // trabajado dentro del feriado es HE100 aunque pase de medianoche: 255 min antes de las 00:00 y 321 después.
        ni.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado, "FER-NAC-06: la jornada que inicia en el feriado queda en su fila");
        (ni.MinutosTrabajados, ni.MinutosOrdinarios, ni.MinutosExtra25 + ni.MinutosExtra35).ShouldBe((576, 321, 0), "el día 19/11 es hábil: sus 321 min son ordinarios");
        np.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Ninguno, "FER-NAC-05: la jornada que inicia el día previo conserva su fila");
        (np.MinutosTrabajados, np.MinutosOrdinarios, np.MinutosExtra25 + np.MinutosExtra35).ShouldBe((576, 255, 0), "los 321 min dentro del feriado son el remanente al 100 %");

        // Los libros llevan el feriado como cantidad al 100 %: un día completo sin ordinarias ni 25/35, y un cruce con
        // los ordinarios del tramo fuera del feriado.
        var version = await _arnes.GenerarVersionAsync(_planta, _p1, "Conciliación del feriado");
        var trabajo = await _arnes.ExcelDeTrabajoAsync(_planta, _p1);
        using var libroTrabajo = ExcelLector.Abrir(trabajo.Libro);
        using var libroFinal = ExcelLector.Abrir(await _arnes.ExcelFinalAsync(version.Id));
        foreach (var (id, esperadoOrd, esperadoHe100) in new[]
                 { (completo, 0m, 9.60m), (largo, 0m, 12.10m), (parcial, 0m, 4.25m), (nocIni, 5.35m, 4.25m), (nocPrevio, 4.25m, 5.35m) })
        {
            var dni = await _arnes.LeerAsync(db => db.Trabajadores.AsNoTracking().Where(t => t.Id == id).Select(t => t.NumeroDocumento).SingleAsync());
            var filaT = ExcelLector.FilaDeDni(libroTrabajo.Worksheet("Tareo"), dni, 2, 7).ShouldNotBeNull();
            var filaF = ExcelLector.FilaDeDni(libroFinal.Worksheet(1), dni, 2, 4).ShouldNotBeNull();
            var (ordT, e25T, e35T, e100T) = (ExcelLector.Numero(libroTrabajo.Worksheet("Tareo"), filaT, 30), ExcelLector.Numero(libroTrabajo.Worksheet("Tareo"), filaT, 31),
                ExcelLector.Numero(libroTrabajo.Worksheet("Tareo"), filaT, 32), ExcelLector.Numero(libroTrabajo.Worksheet("Tareo"), filaT, 33));
            var (ordF, e25F, e35F, e100F) = (ExcelLector.Numero(libroFinal.Worksheet(1), filaF, 40), ExcelLector.Numero(libroFinal.Worksheet(1), filaF, 41),
                ExcelLector.Numero(libroFinal.Worksheet(1), filaF, 42), ExcelLector.Numero(libroFinal.Worksheet(1), filaF, 43));
            salida.WriteLine($"CONC|K4-libros|{dni}|trabajo ord={ordT} 25={e25T} 35={e35T} 100={e100T} | final ord={ordF} 25={e25F} 35={e35F} 100={e100F}");

            (ordT, e25T, e35T).ShouldBe((esperadoOrd, 0m, 0m));
            (ordF, e25F, e35F).ShouldBe((esperadoOrd, 0m, 0m));
            e100T.ShouldBe(esperadoHe100);
            e100F.ShouldBe(esperadoHe100);
        }

        var diferencias = await ComparadorDeLibros.CompararAsync(_arnes, _planta, _p1, version.Id, _trabajadores);
        diferencias.ShouldBeEmpty(string.Join(Environment.NewLine, diferencias));
    }

    // ═════════════════ 5. Ajuste de refrigerio ═════════════════

    [Fact]
    public async Task K5_el_ajuste_de_refrigerio_solo_tiene_efecto_si_se_aprueba_sobre_un_dia_ya_calculado_y_con_las_mismas_marcas()
    {
        var (antes, nA) = await PersonaAsync("AJUSTEANTES", _diu);
        var (despues, nD) = await PersonaAsync("AJUSTEDESPUES", _diu);
        var (solicitada, nS) = await PersonaAsync("AJUSTESOLIC", _diu);
        var (cambia, nM) = await PersonaAsync("AJUSTECAMBIA", _diu);

        foreach (var (n, dia) in new[] { (nA, 9), (nD, 10), (nS, 11), (nM, 12) })
        {
            await MarcarAsync(n, H(11, dia, 7, 0), H(11, dia, 17, 21));
        }

        Task<long> Registrar(long t, DateOnly fecha, bool directo) =>
            _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioAjusteRefrigerio>().RegistrarAsync(
                new RegistrarAjusteRefrigerioRequest
                {
                    TrabajadorId = t, Fecha = fecha, MinutosDescuentoCorregido = 30, MinutosDescuentoAutomatico = 45,
                    Motivo = "Refrigerio de 30 min autorizado"
                }, directo ? Usuario : "administrador-f6", directo));

        async Task<string> Estado(long ajusteId)
        {
            var lista = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioAjusteRefrigerio>().ListarPorPeriodoAsync(_p1));
            var a = lista.Single(x => x.Id == ajusteId);

            return $"{a.Estado}{(a.RequiereRevision ? " + REQUIERE REVISIÓN" : string.Empty)}";
        }

        // (a) Aprobado ANTES del primer cálculo.
        var idAntes = await Registrar(antes, D(11, 9), directo: true);
        salida.WriteLine($"CONC|K5a|aprobado antes de calcular|estado al registrar: {await Estado(idAntes)}");
        // (b) Aprobado DESPUÉS del cálculo.
        // (c) Solicitado (sin aprobar) después del cálculo, y luego aprobado por otra persona.
        // (d) Aprobado después del cálculo y, luego, llegan marcas nuevas.
        await _arnes.RecalcularAsync(_p1);
        var tareoAntes = await _arnes.DiaAsync(antes, D(11, 9));
        salida.WriteLine($"CONC|K5a|tras recalcular|estado: {await Estado(idAntes)} | tareo trab={tareoAntes.MinutosTrabajados} (sin el ajuste) | {tareoAntes.Observacion}");
        tareoAntes.MinutosTrabajados.ShouldBe(576, "el ajuste aprobado antes del cálculo no se aplica");
        (await Estado(idAntes)).ShouldContain("REQUIERE REVISIÓN");

        var idDespues = await Registrar(despues, D(11, 10), directo: true);
        salida.WriteLine($"CONC|K5b|aprobado después de calcular|estado al registrar: {await Estado(idDespues)}");
        var metaAntesRecalc = (await _arnes.MetadatosAsync(_planta, _p1)).Calculo;
        salida.WriteLine($"CONC|K5b|aviso al coordinador antes de recalcular|Desactualizado={metaAntesRecalc.Desactualizado} EstaAlDia={metaAntesRecalc.EstaAlDia}");
        // Aprobar recalcula esa jornada en el acto (RecalcularJornadaAsync): no hace falta recalcular el periodo.
        var aplicado = await _arnes.DiaAsync(despues, D(11, 10));
        salida.WriteLine($"CONC|K5b|tras aprobar (sin recalcular el periodo)|estado: {await Estado(idDespues)} | tareo trab={aplicado.MinutosTrabajados} ord={aplicado.MinutosOrdinarios} | {aplicado.Observacion}");
        (aplicado.MinutosTrabajados, aplicado.MinutosOrdinarios).ShouldBe((591, 591), "aprobado sobre el día ya calculado: se aplica en el acto");

        var idSolicitada = await Registrar(solicitada, D(11, 11), directo: false);
        salida.WriteLine($"CONC|K5c|solicitado|estado: {await Estado(idSolicitada)}");
        await _arnes.RecalcularAsync(_p1);
        (await _arnes.DiaAsync(solicitada, D(11, 11))).MinutosTrabajados.ShouldBe(576, "una solicitud sin aprobar no cambia el tareo, ni con recálculo del periodo");
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioAjusteRefrigerio>().ResolverAsync(idSolicitada, true, null, "coordinadora-f6"));
        salida.WriteLine($"CONC|K5c|aprobado por otra persona|estado: {await Estado(idSolicitada)}");
        (await _arnes.DiaAsync(solicitada, D(11, 11))).MinutosTrabajados.ShouldBe(591, "la aprobación de otra persona surte efecto al resolver");

        var idCambia = await Registrar(cambia, D(11, 12), directo: true);
        (await _arnes.DiaAsync(cambia, D(11, 12))).MinutosTrabajados.ShouldBe(591);
        var meta = (await _arnes.MetadatosAsync(_planta, _p1)).Calculo;
        salida.WriteLine($"CONC|K5|aviso de cálculo tras aprobar ajustes|Desactualizado={meta.Desactualizado} EstaAlDia={meta.EstaAlDia}");
        await _arnes.RecalcularAsync(_p1);
        (await _arnes.DiaAsync(despues, D(11, 10))).MinutosTrabajados.ShouldBe(591, "un recálculo completo del periodo conserva el ajuste aprobado");

        // (d) Llega una marca nueva en el día ajustado: el ajuste ya no corresponde a las marcas con que se aprobó.
        await Task.Delay(30);
        await MarcarAsync(nM, H(11, 12, 17, 30));
        await _arnes.RecalcularAsync(_p1);
        var tras = await _arnes.DiaAsync(cambia, D(11, 12));
        salida.WriteLine($"CONC|K5d|marca nueva tras aprobar|estado: {await Estado(idCambia)} | tareo trab={tras.MinutosTrabajados} | {tras.Observacion}");
        (await Estado(idCambia)).ShouldContain("REQUIERE REVISIÓN");
        tras.MinutosTrabajados.ShouldBe(576, "al cambiar las marcas el ajuste se suspende y vuelve el descuento automático");
    }

    // ═════════════════ 6. D-04 ═════════════════

    [Fact]
    public async Task K6_D04_la_salida_anticipada_se_mide_contra_el_fin_del_turno_aun_en_dias_sin_turno_obligatorio()
    {
        var (domingo, nDom) = await PersonaAsync("DOMTEMPRANO", _diu);
        var (domTarde, nDt) = await PersonaAsync("DOMTARDE", _diu);
        var (sabado, nSab) = await PersonaAsync("SABTEMPRANO", _diu);
        var (feriado, nFer) = await PersonaAsync("FERTEMPRANO", _diu);

        await MarcarAsync(nDom, H(11, 15, 7, 0), H(11, 15, 13, 0));
        await MarcarAsync(nDt, H(11, 15, 9, 0), H(11, 15, 13, 0));
        await MarcarAsync(nSab, H(11, 14, 9, 0), H(11, 14, 13, 0));
        await MarcarAsync(nFer, H(11, 18, 9, 0), H(11, 18, 13, 0));
        await _arnes.RecalcularAsync(_p1);

        var a = await _arnes.DiaAsync(domingo, D(11, 15));
        var b = await _arnes.DiaAsync(domTarde, D(11, 15));
        var c = await _arnes.DiaAsync(sabado, D(11, 14));
        var d = await _arnes.DiaAsync(feriado, D(11, 18));
        Linea("K6a", "domingo 07:00–13:00", a);
        Linea("K6b", "domingo 09:00–13:00 (entra 2 h después del inicio del turno)", b);
        Linea("K6c", "sábado de turno fijo 09:00–13:00 (regla F2.1 ya suprime la salida anticipada)", c);
        Linea("K6d", "feriado 09:00–13:00", d);

        // Reproducción: 261 min = 17:21 − 13:00.
        a.MinutosSalidaAnticipada.ShouldBe(0, "D-04 corregido en F6-R3: en descanso semanal no se informa salida anticipada");
        // Horas reconocidas del domingo: no dependen de ese número.
        (a.MinutosTrabajados, a.MinutosOrdinarios, a.MinutosExtra25, a.MinutosExtra35).ShouldBe((315, 0, 0, 0));
        // El sábado de turno fijo ya está exento por F2.1 (el motor lo anula explícitamente).
        c.MinutosSalidaAnticipada.ShouldBe(0);
        // Mismo patrón en la tardanza y en el feriado: se miden contra el horario del turno aunque el día no tenga turno obligatorio.
        salida.WriteLine($"CONC|K6|tardanza domingo={b.MinutosTardanza} tardanza sábado={c.MinutosTardanza} salAnt feriado={d.MinutosSalidaAnticipada} tard feriado={d.MinutosTardanza}");
    }
}
