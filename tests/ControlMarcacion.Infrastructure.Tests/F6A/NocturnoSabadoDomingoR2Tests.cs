using System.Globalization;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Solicitudes;
using ControlMarcacion.Application.Solicitudes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using Xunit.Abstractions;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-R2 — jornada nocturna de sábado a domingo: reparto del refrigerio y de las horas extraordinarias (solo diagnóstico y pruebas;
/// SQLite temporal, servicios reales). El turno, la ventana y los periodos salen de la configuración: nada se fija en el motor.
/// Líneas <c>R2|…</c> por la salida estándar. Matriz y conclusiones: sección 16 de <c>docs/10-validacion-integral-multiplanta-f6a.md</c>.
/// </summary>
public sealed class NocturnoSabadoDomingoR2Tests(ITestOutputHelper salida) : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private long _planta;
    private long _equipo;
    private long _diu;
    private long _noc;
    private long _p1;
    private long _p2;
    private int _numero = 1100;
    private readonly List<long> _trabajadores = [];

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _planta = await _arnes.PlantaPorCodigoAsync("013");
        _equipo = await _arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        _diu = await _arnes.TurnoPorCodigoAsync("DIU");
        _noc = await _arnes.TurnoPorCodigoAsync("NOC");
        // Periodos configurables: el primero termina el sábado 14/11, así que el sábado→domingo 14→15 cruza de periodo.
        _p1 = await _arnes.CrearPeriodoAsync("R2-P1", D(10, 26), D(11, 14));
        _p2 = await _arnes.CrearPeriodoAsync("R2-P2", D(11, 15), D(12, 25));
        await _arnes.CoberturaAsync(_planta, _equipo, D(10, 26), D(12, 25), 0);
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    // ───────────────────────────── ayudas ─────────────────────────────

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
            new GuardarCambioTurnoRequest { TrabajadorId = trabajador, FechaEfectiva = fecha, TurnoId = turno, Motivo = "Noche de refuerzo R2" }, Usuario));
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioSolicitudes>()
            .ResolverCambioTurnoAsync(solicitud, true, "Aprobada para la prueba", "coordinadora-r2"));
    }

    /// <summary>Guarda el turno NOC desde el servicio de catálogo (la misma puerta que la pantalla), copiando el resto del horario vigente.</summary>
    private async Task<long> ConfigurarVentanaAsync(TimeOnly? inicio, TimeOnly? fin, DateOnly desde, int refrigerio = 45)
    {
        var actual = await _arnes.VersionDeTurnoAsync(_noc, desde);
        var catalogo = (await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTurnos>().ObtenerAsync(_noc))).ShouldNotBeNull();

        return await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTurnos>().GuardarAsync(
            new GuardarTurnoRequest
            {
                Id = _noc, Codigo = catalogo.Codigo, Nombre = catalogo.Nombre, HoraInicio = actual.HoraInicio, HoraFin = actual.HoraFin,
                MinutosRefrigerio = refrigerio, MinutosTolerancia = actual.MinutosTolerancia,
                MinutosAnticipacionEntrada = actual.MinutosAnticipacionEntrada, MinutosAnticipacionSalida = actual.MinutosAnticipacionSalida,
                MinutosGraciaSalida = actual.MinutosGraciaSalida, MinutosJornadaOrdinaria = actual.MinutosJornadaOrdinaria,
                DiasAplicables = actual.DiasAplicables, PlantasHabilitadas = [.. catalogo.PlantasHabilitadasIds],
                HoraInicioRefrigerio = inicio, HoraFinRefrigerio = fin, UmbralSalidaRefrigerio = null,
                ActualizarConfiguracionRefrigerio = true, RigeDesde = desde
            }, Usuario));
    }

    private static int Brutos(TareoDiario d) =>
        d.EntradaReal is { } e && d.SalidaReal is { } s ? (int)(s - e).TotalMinutes : 0;

    // F6-R3.2: el 100 % es siempre el remanente (un feriado completo guarda 0/0/0, un cruce guarda los ordinarios fuera del feriado).
    private static int He100(TareoDiario d) =>
        Math.Max(0, d.MinutosTrabajados - d.MinutosOrdinarios - d.MinutosExtra25 - d.MinutosExtra35);

    /// <summary>(trabajados, ordinarios, HE25, HE35, HE100, nocturnos).</summary>
    private static (int Trab, int Ord, int X25, int X35, int X100, int Noct) Huella(TareoDiario d) =>
        (d.MinutosTrabajados, d.MinutosOrdinarios, d.MinutosExtra25, d.MinutosExtra35, He100(d), d.MinutosNocturnos);

    private string Linea(string id, string etiqueta, TareoDiario d)
    {
        var l = $"R2|{id}|{etiqueta}|{d.Fecha:dd/MM}|{d.Estado} turno={d.TurnoId} brutos={Brutos(d)} trab={d.MinutosTrabajados} ord={d.MinutosOrdinarios} " +
                $"x25={d.MinutosExtra25} x35={d.MinutosExtra35} he100={He100(d)} noct={d.MinutosNocturnos} tard={d.MinutosTardanza} salAnt={d.MinutosSalidaAnticipada} " +
                $"inc={d.TipoIncidencia} tipoDia={d.TipoDiaNoLaborable}";
        salida.WriteLine(l);

        return l;
    }

    // ═════════ 1–5. Reparto del refrigerio: legado, 21:00–21:45, 21:30–22:15 y 22:00–22:45; cuatro orígenes de programación ═════════

    [Fact]
    public async Task R2_el_reparto_usa_la_ventana_configurada_y_las_cuatro_fuentes_coinciden()
    {
        var individual = await PersonaAsync("NOCIND", _noc);
        var automatica = await PersonaAsync("NOCAUT", null, await CuadrillaAsync("R2A", _noc, ModalidadProgramacionCuadrilla.Automatica));
        var finita = await PersonaAsync("NOCFIN", null, await CuadrillaAsync("R2F", _noc, ModalidadProgramacionCuadrilla.Finita));
        var excepcion = await PersonaAsync("NOCEXC", _diu);

        // Sábado 07/11 19:00 → domingo 08/11 05:21 (los dos días dentro del mismo periodo).
        foreach (var p in new[] { individual, automatica, finita, excepcion })
        {
            await MarcarAsync(p.Numero, H(11, 7, 19, 0), H(11, 8, 5, 21));
        }

        await ExcepcionAsync(excepcion.Id, D(11, 7), _noc);
        var fuentes = new[] { ("individual", individual.Id), ("cuadrilla automática", automatica.Id), ("cuadrilla finita", finita.Id), ("excepción autorizada", excepcion.Id) };

        // (ventana, nocturnos esperados): legado = descuento fijo, sin ventana. Con ventana, los 45 min salen del tramo del sábado
        // y los nocturnos descuentan solo lo que la pausa cae dentro de 22:00–06:00.
        var variantes = new (string Nombre, TimeOnly? Ini, TimeOnly? Fin, (int, int, int, int, int, int) Esperado)[]
        {
            ("sin ventana (descuento fijo)", null, null, (576, 0, 120, 180, 276, 441)),
            ("ventana 21:00–21:45", new(21, 0), new(21, 45), (576, 0, 120, 135, 321, 441)),
            ("ventana 21:30–22:15", new(21, 30), new(22, 15), (576, 0, 120, 135, 321, 426)),
            ("ventana 22:00–22:45", new(22, 0), new(22, 45), (576, 0, 120, 135, 321, 396)),
        };

        foreach (var (nombre, ini, fin, esperado) in variantes)
        {
            await ConfigurarVentanaAsync(ini, fin, D(11, 6));
            await _arnes.RecalcularAsync(_p1);

            foreach (var (fuente, id) in fuentes)
            {
                var dia = await _arnes.DiaAsync(id, D(11, 7));
                Linea("R2a", $"{nombre} · {fuente}", dia);
                Huella(dia).ShouldBe(esperado, $"{nombre} · {fuente}");
                // El domingo no suma ni duplica nada: la jornada vive en la fila del sábado.
                (await _arnes.DiaAsync(id, D(11, 8))).MinutosTrabajados.ShouldBe(0, $"{nombre} · {fuente}: fila del domingo");
            }
        }

        // Excel de trabajo y final del último estado (ventana 22:00–22:45): HE100 = 5,35 h para los cuatro, sin diferencias.
        var version = await _arnes.GenerarVersionAsync(_planta, _p1, "R2 reparto");
        var diferencias = await ComparadorDeLibros.CompararAsync(_arnes, _planta, _p1, version.Id, _trabajadores);
        diferencias.ShouldBeEmpty(string.Join(Environment.NewLine, diferencias));
    }

    // ═════════ 6. Salida anticipada, salida tardía y marcaciones incompletas (ventana 21:30–22:15) ═════════

    [Fact]
    public async Task R2_salidas_distintas_e_incompletas_conservan_los_minutos_y_se_atribuyen_al_sabado()
    {
        await ConfigurarVentanaAsync(new(21, 30), new(22, 15), D(11, 6));

        var casos = new (string Etiqueta, DateTime[] Marcas, (int, int, int, int, int, int)? Esperado)[]
        {
            ("salida anticipada 03:00", [H(11, 7, 19, 0), H(11, 8, 3, 0)], (435, 0, 120, 135, 180, 285)),
            ("salida 05:15 (6 min antes del fin)", [H(11, 7, 19, 0), H(11, 8, 5, 15)], (570, 0, 120, 135, 315, 420)),
            ("salida 05:30 (9 min después)", [H(11, 7, 19, 0), H(11, 8, 5, 30)], (585, 0, 120, 135, 330, 435)),
            ("salida 05:45 (24 min después)", [H(11, 7, 19, 0), H(11, 8, 5, 45)], (600, 0, 120, 135, 345, 450)),
            ("entrada tardía 21:50", [H(11, 7, 21, 50), H(11, 8, 5, 21)], (426, 0, 105, 0, 321, 426)),
            ("salida 21:45 (dentro de la pausa)", [H(11, 7, 19, 0), H(11, 7, 21, 45)], (150, 0, 120, 30, 0, 0)),
            ("solo entrada", [H(11, 7, 19, 0)], (0, 0, 0, 0, 0, 0)),
            ("solo salida 05:21", [H(11, 8, 5, 21)], (0, 0, 0, 0, 0, 0)),
        };

        var personas = new List<(string Etiqueta, long Id, (int, int, int, int, int, int)? Esperado)>();
        foreach (var (etiqueta, marcas, esperado) in casos)
        {
            var p = await PersonaAsync($"CASO{personas.Count}", _noc);
            await MarcarAsync(p.Numero, marcas);
            personas.Add((etiqueta, p.Id, esperado));
        }

        await _arnes.RecalcularAsync(_p1);
        foreach (var (etiqueta, id, esperado) in personas)
        {
            var sab = await _arnes.DiaAsync(id, D(11, 7));
            var dom = await _arnes.DiaAsync(id, D(11, 8));
            Linea("R2b", etiqueta, sab);
            Linea("R2b", $"{etiqueta} (fila domingo)", dom);

            if (esperado is { } e)
            {
                Huella(sab).ShouldBe(e, etiqueta);
            }

            if (etiqueta.StartsWith("solo", StringComparison.Ordinal))
            {
                sab.Estado.ShouldBe(EstadoTareo.Incompleto, etiqueta);
                sab.TipoIncidencia.ShouldBe(etiqueta.Contains("entrada", StringComparison.Ordinal)
                    ? TipoIncidencia.SalidaNoRegistrada
                    : TipoIncidencia.IngresoNoRegistrado);
            }

            // Nunca se duplica: lo trabajado entre las dos filas equivale a lo de la fila del sábado.
            (sab.MinutosTrabajados + dom.MinutosTrabajados).ShouldBe(sab.MinutosTrabajados);
            if (sab.MinutosOrdinarios == 0 && sab.MinutosTrabajados > 0)
            {
                (sab.MinutosExtra25 + sab.MinutosExtra35 + He100(sab)).ShouldBe(sab.MinutosTrabajados, $"{etiqueta}: HE25+HE35+HE100 = trabajados");
            }
        }
    }

    // ═════════ 7–8. Cruce entre dos periodos configurables, sin duplicar la jornada; TareoDiario = Excel trabajo = Excel final ═════════

    [Fact]
    public async Task R2_el_cruce_de_periodo_no_duplica_la_jornada_y_los_libros_llevan_el_HE100_una_sola_vez()
    {
        await ConfigurarVentanaAsync(new(21, 30), new(22, 15), D(11, 6));
        var p = await PersonaAsync("CRUCE", _noc);
        // Sábado 14/11 (último día de P1) → domingo 15/11 (primero de P2).
        await MarcarAsync(p.Numero, H(11, 14, 19, 0), H(11, 15, 5, 21));

        await _arnes.RecalcularAsync(_p1);
        await _arnes.RecalcularAsync(_p2);

        var sab = await _arnes.DiaAsync(p.Id, D(11, 14));
        var dom = await _arnes.DiaAsync(p.Id, D(11, 15));
        Linea("R2c", "cruce P1→P2 (fila del sábado, P1)", sab);
        Linea("R2c", "cruce P1→P2 (fila del domingo, P2)", dom);
        Huella(sab).ShouldBe((576, 0, 120, 135, 321, 426));
        dom.MinutosTrabajados.ShouldBe(0);
        dom.EntradaReal.ShouldBeNull("la marca del domingo ya se consumió en la jornada del sábado");

        // Un recálculo repetido de los dos periodos da lo mismo (idempotente) y la suma de ambos sigue siendo una sola jornada.
        await _arnes.RecalcularAsync(_p2);
        await _arnes.RecalcularAsync(_p1);
        var total = (await _arnes.DiasAsync(p.Id, _p1)).Concat(await _arnes.DiasAsync(p.Id, _p2)).Sum(d => d.MinutosTrabajados);
        total.ShouldBe(576);

        var v1 = await _arnes.GenerarVersionAsync(_planta, _p1, "R2 P1");
        var v2 = await _arnes.GenerarVersionAsync(_planta, _p2, "R2 P2");
        (await ComparadorDeLibros.CompararAsync(_arnes, _planta, _p1, v1.Id, [p.Id])).ShouldBeEmpty();
        (await ComparadorDeLibros.CompararAsync(_arnes, _planta, _p2, v2.Id, [p.Id])).ShouldBeEmpty();

        // HE100 explícito en los dos Excel de P1 (5,35 h = 321 min) y cero en P2: no se duplica.
        var dni = await _arnes.LeerAsync(c => c.Trabajadores.AsNoTracking().Where(t => t.Id == p.Id).Select(t => t.NumeroDocumento).SingleAsync());
        foreach (var (periodo, version, esperado) in new[] { (_p1, v1.Id, 5.35m), (_p2, v2.Id, 0m) })
        {
            var trabajo = await _arnes.ExcelDeTrabajoAsync(_planta, periodo);
            using var libroTrabajo = ExcelLector.Abrir(trabajo.Libro);
            using var libroFinal = ExcelLector.Abrir(await _arnes.ExcelFinalAsync(version));
            var filaT = ExcelLector.FilaDeDni(libroTrabajo.Worksheet("Tareo"), dni, 2, 7).ShouldNotBeNull();
            var filaF = ExcelLector.FilaDeDni(libroFinal.Worksheet(1), dni, 2, 4).ShouldNotBeNull();
            var t100 = ExcelLector.Numero(libroTrabajo.Worksheet("Tareo"), filaT, 33);
            var f100 = ExcelLector.Numero(libroFinal.Worksheet(1), filaF, 43);
            salida.WriteLine($"R2|R2c|libros periodo {periodo}|HE100 trabajo={t100} final={f100}");
            t100.ShouldBe(esperado);
            f100.ShouldBe(esperado);
        }
    }

    // ═════════ 9–10. La ventana se configura desde el catálogo, rige por fecha y una versión final nueva no toca la anterior ═════════

    [Fact]
    public async Task R2_la_ventana_se_configura_por_servicio_con_vigencia_y_no_altera_versiones_finales_anteriores()
    {
        var historico = await PersonaAsync("HISTORICO", _noc);   // sábado 31/10 → domingo 01/11 (versión histórica del turno)
        var anterior = await PersonaAsync("ANTERIOR", _noc);     // sábado 07/11 (versión corregida, antes de la nueva vigencia)
        var posterior = await PersonaAsync("POSTERIOR", _noc);   // sábado 14/11 (después de la nueva vigencia)
        await MarcarAsync(historico.Numero, H(10, 31, 19, 0), H(11, 1, 5, 22));
        await MarcarAsync(anterior.Numero, H(11, 7, 19, 0), H(11, 8, 5, 21));
        await MarcarAsync(posterior.Numero, H(11, 14, 19, 0), H(11, 15, 5, 21));
        await _arnes.RecalcularAsync(_p1);
        await _arnes.RecalcularAsync(_p2);

        var antesHist = Huella(await _arnes.DiaAsync(historico.Id, D(10, 31)));
        var antesAnt = Huella(await _arnes.DiaAsync(anterior.Id, D(11, 7)));
        var antesPost = Huella(await _arnes.DiaAsync(posterior.Id, D(11, 14)));
        salida.WriteLine($"R2|R2d|antes de configurar|histórico={antesHist} anterior={antesAnt} posterior={antesPost}");
        var sellada = await _arnes.GenerarVersionAsync(_planta, _p1, "R2 antes de la ventana");

        // El catálogo no admite una ventana mayor que el refrigerio (p. ej. «45 min en algún momento entre 21:00 y 23:00»).
        await Should.ThrowAsync<ReglaNegocioException>(() => ConfigurarVentanaAsync(new(21, 0), new(23, 0), D(11, 14)));

        // Ventana exacta 21:30–22:15 con vigencia desde el 14/11.
        await ConfigurarVentanaAsync(new(21, 30), new(22, 15), D(11, 14));
        var catalogo = (await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTurnos>().ObtenerAsync(_noc))).ShouldNotBeNull();
        salida.WriteLine($"R2|R2d|catálogo hoy|ventana {catalogo.HoraInicioRefrigerio}–{catalogo.HoraFinRefrigerio}");
        (await _arnes.VersionDeTurnoAsync(_noc, D(11, 7))).HoraInicioRefrigerio.ShouldBeNull("la versión anterior conserva su configuración");
        (await _arnes.VersionDeTurnoAsync(_noc, D(11, 14))).HoraInicioRefrigerio.ShouldBe(new TimeOnly(21, 30));

        // Mientras no se recalcule, una versión final nueva se rechaza (el tareo está desactualizado).
        (await _arnes.MetadatosAsync(_planta, _p1)).Calculo.RequiereRecalculo.ShouldBeTrue();
        await Should.ThrowAsync<ReglaNegocioException>(() => _arnes.GenerarVersionAsync(_planta, _p1, "R2 sin recalcular"));

        await _arnes.RecalcularAsync(_p1);
        await _arnes.RecalcularAsync(_p2);
        Huella(await _arnes.DiaAsync(historico.Id, D(10, 31))).ShouldBe(antesHist, "la jornada histórica no cambia");
        Huella(await _arnes.DiaAsync(anterior.Id, D(11, 7))).ShouldBe(antesAnt, "la jornada previa a la vigencia no cambia");
        var despuesPost = Huella(await _arnes.DiaAsync(posterior.Id, D(11, 14)));
        salida.WriteLine($"R2|R2d|después de configurar|posterior={despuesPost}");
        despuesPost.ShouldNotBe(antesPost);
        despuesPost.ShouldBe((576, 0, 120, 135, 321, 426));

        // La versión final anterior permanece intacta y la nueva queda aparte.
        (await _arnes.IntegridadAsync(sellada.Id)).ShouldBeTrue();
        var nueva = await _arnes.GenerarVersionAsync(_planta, _p1, "R2 con la ventana");
        var previa = (await _arnes.VersionesAsync(_planta, _p1)).Single(v => v.Id == sellada.Id);
        previa.HuellaContenido.ShouldBe(sellada.HuellaContenido);
        previa.HuellaSnapshot.ShouldBe(sellada.HuellaSnapshot);
        nueva.HuellaContenido.ShouldNotBe(sellada.HuellaContenido);
        (await _arnes.IntegridadAsync(nueva.Id)).ShouldBeTrue();
        (await ComparadorDeLibros.CompararAsync(_arnes, _planta, _p1, nueva.Id, _trabajadores)).ShouldBeEmpty();
    }
}
