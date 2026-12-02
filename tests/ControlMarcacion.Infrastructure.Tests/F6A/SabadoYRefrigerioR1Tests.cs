using System.Globalization;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Solicitudes;
using ControlMarcacion.Application.Solicitudes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using Xunit.Abstractions;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-R1.1 — sábado extraordinario, refrigerio y conciliación de exportaciones en SQLite temporal.
/// </summary>
public sealed class SabadoYRefrigerioR1Tests(ITestOutputHelper salida) : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private long _planta;
    private long _equipo;
    private long _diu;
    private long _p1;
    private int _numero = 700;
    private readonly List<long> _trabajadores = [];

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _planta = await _arnes.PlantaPorCodigoAsync("013");
        _equipo = await _arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        _diu = await _arnes.TurnoPorCodigoAsync("DIU");
        _p1 = await _arnes.CrearPeriodoAsync("R1-P1", D(10, 26), D(11, 25));
        await _arnes.CoberturaAsync(_planta, _equipo, D(10, 26), D(11, 25), 0);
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
            new GuardarCambioTurnoRequest { TrabajadorId = trabajador, FechaEfectiva = fecha, TurnoId = turno, Motivo = "Sábado de refuerzo R1" }, Usuario));
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioSolicitudes>()
            .ResolverCambioTurnoAsync(solicitud, true, "Aprobada para la prueba", "coordinadora-r1"));
    }

    private static int Brutos(TareoDiario d) =>
        d.EntradaReal is { } e && d.SalidaReal is { } s ? (int)(s - e).TotalMinutes : 0;

    // F6-R3.2: el 100 % es siempre el remanente (un feriado completo guarda 0/0/0, un cruce guarda los ordinarios fuera del feriado).
    private static int He100(TareoDiario d) =>
        Math.Max(0, d.MinutosTrabajados - d.MinutosOrdinarios - d.MinutosExtra25 - d.MinutosExtra35);

    private static (int Trab, int Ord, int X25, int X35, int Desc) Huella(TareoDiario d) =>
        (d.MinutosTrabajados, d.MinutosOrdinarios, d.MinutosExtra25, d.MinutosExtra35, Brutos(d) - d.MinutosTrabajados);

    private async Task<(TareoDiario Dia, OrigenProgramacionEfectiva Origen)> LeerAsync(string id, string etiqueta, long trabajador, DateOnly fecha)
    {
        var dia = await _arnes.DiaAsync(trabajador, fecha);
        var resuelto = await _arnes.LeerAsync(async c =>
            await new ResolvedorProgramacionEfectiva(c).ResolverAsync(trabajador, fecha, _planta));
        salida.WriteLine(
            $"R1|{id}|{etiqueta}|{fecha:dd/MM}|origen={resuelto.Origen} turno={dia.TurnoId} {dia.Estado} brutos={Brutos(dia)} trab={dia.MinutosTrabajados} " +
            $"ord={dia.MinutosOrdinarios} x25={dia.MinutosExtra25} x35={dia.MinutosExtra35} he100={He100(dia)} descRefrig={Brutos(dia) - dia.MinutosTrabajados} " +
            $"tard={dia.MinutosTardanza} salAnt={dia.MinutosSalidaAnticipada} obs={dia.Observacion}");

        return (dia, resuelto.Origen);
    }

    // ═════════════ 1 y 2. Mismo sábado por cuatro orígenes; «lunes a sábado» frente a «todos los días» ═════════════

    [Fact]
    public async Task R1_sabado_con_umbral_es_extraordinario_en_las_cuatro_fuentes_y_coincide_con_los_excels()
    {
        // Dos turnos IDÉNTICOS (07:00–15:45, refrigerio 45, jornada 480 = duración efectiva; el catálogo rechaza una jornada mayor que la duración menos el refrigerio, por eso no 07:00–15:00): lo único distinto es DiasAplicables.
        var sabLs = await _arnes.CrearTurnoAsync("R1LS", "R1 lunes a sábado", new TimeOnly(7, 0), new TimeOnly(15, 45), 45, 0, 480, dias: DiasSemana.LunesASabado);
        var sabTd = await _arnes.CrearTurnoAsync("R1TD", "R1 todos los días", new TimeOnly(7, 0), new TimeOnly(15, 45), 45, 0, 480, dias: DiasSemana.Todos);
        var sabGca = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTurnos>().GuardarAsync(
            new GuardarTurnoRequest
            {
                Codigo = "R1GCA", Nombre = "Sábado GCA todos los días", HoraInicio = new(7, 0), HoraFin = new(15, 45),
                MinutosRefrigerio = 45, MinutosJornadaOrdinaria = 480, DiasAplicables = DiasSemana.Todos,
                UmbralSalidaRefrigerio = new(15, 0), PlantasHabilitadas = [_planta]
            }, Usuario));

        var filas = new List<(string Etiqueta, long Trabajador, bool Todos)>();

        foreach (var (turno, todos, sufijo) in new[] { (sabLs, false, "LS"), (sabTd, true, "TD"), (sabGca, true, "GCA") })
        {
            var individual = await PersonaAsync($"IND{sufijo}", turno);
            var automatica = await PersonaAsync($"AUT{sufijo}", null, await CuadrillaAsync($"A{sufijo}", turno, ModalidadProgramacionCuadrilla.Automatica));
            var finita = await PersonaAsync($"FIN{sufijo}", null, await CuadrillaAsync($"F{sufijo}", turno, ModalidadProgramacionCuadrilla.Finita));
            var excepcion = await PersonaAsync($"EXC{sufijo}", _diu);

            // Mismo trabajo: sábado 14/11 de 07:00 a 16:30.
            foreach (var persona in new[] { individual, automatica, finita, excepcion })
            {
                await MarcarAsync(persona.Numero, H(11, 14, 7, 0), H(11, 14, 16, 30));
            }

            await ExcepcionAsync(excepcion.Id, D(11, 14), turno);
            filas.Add(($"individual {sufijo}", individual.Id, todos));
            filas.Add(($"cuadrilla automática {sufijo}", automatica.Id, todos));
            filas.Add(($"cuadrilla finita {sufijo}", finita.Id, todos));
            filas.Add(($"excepción autorizada {sufijo}", excepcion.Id, todos));
        }

        await _arnes.RecalcularAsync(_p1);

        var resultados = new List<(string Etiqueta, bool Todos, TareoDiario Dia, OrigenProgramacionEfectiva Origen)>();
        foreach (var (etiqueta, trabajador, todos) in filas)
        {
            var (dia, origen) = await LeerAsync("R1", etiqueta, trabajador, D(11, 14));
            resultados.Add((etiqueta, todos, dia, origen));
        }

        // Orígenes: el resolvedor distingue la fuente en las cuatro.
        resultados.Where(r => r.Etiqueta.StartsWith("individual", StringComparison.Ordinal)).ShouldAllBe(r => r.Origen == OrigenProgramacionEfectiva.TurnoFijo);
        resultados.Where(r => r.Etiqueta.StartsWith("excepción", StringComparison.Ordinal)).ShouldAllBe(r => r.Origen == OrigenProgramacionEfectiva.Excepcion);

        // Turno de lunes a sábado: las cuatro fuentes dan el MISMO resultado (todo sobretiempo, 120 al 25 %, resto al 35 %).
        var ls = resultados.Where(r => !r.Todos).Select(r => Huella(r.Dia)).Distinct().ToList();
        ls.Count.ShouldBe(1, "lunes a sábado: la fuente no cambia nada");
        ls[0].ShouldBe((525, 0, 120, 405, 45));

        // Turno de todos los días: manda la fuente. Fijo/excepción = sobretiempo; cuadrilla = jornada ordinaria.
        foreach (var r in resultados.Where(r => r.Todos))
        {
            var esperado = r.Etiqueta.EndsWith("TD", StringComparison.Ordinal)
                && r.Origen == OrigenProgramacionEfectiva.Cuadrilla
                ? (525, 480, 45, 0, 45)
                : (525, 0, 120, 405, 45);
            Huella(r.Dia).ShouldBe(esperado, r.Etiqueta);
        }

        // 5. TareoDiario = Excel de trabajo = Excel final, por trabajador.
        var version = await _arnes.GenerarVersionAsync(_planta, _p1, "R1 sábados");
        var diferencias = await ComparadorDeLibros.CompararAsync(_arnes, _planta, _p1, version.Id, _trabajadores);
        diferencias.ShouldBeEmpty(string.Join(Environment.NewLine, diferencias));
    }

    // ═════════════ 3. Salidas 14:59 / 15:00 / 15:01 con y sin umbral ═════════════

    [Fact]
    public async Task R1_umbral_inclusivo_conserva_historico_e_invalida_hasta_recalcular()
    {
        var p1459 = await PersonaAsync("SAL1459", _diu);
        var p1500 = await PersonaAsync("SAL1500", _diu);
        var p1501 = await PersonaAsync("SAL1501", _diu);
        var p1630 = await PersonaAsync("SAL1630", _diu);
        await MarcarAsync(p1459.Numero, H(11, 7, 7, 0), H(11, 7, 14, 59));
        await MarcarAsync(p1459.Numero, H(11, 14, 7, 0), H(11, 14, 14, 59));
        await MarcarAsync(p1500.Numero, H(11, 14, 7, 0), H(11, 14, 15, 0));
        await MarcarAsync(p1501.Numero, H(11, 14, 7, 0), H(11, 14, 15, 1));
        await MarcarAsync(p1630.Numero, H(11, 14, 7, 0), H(11, 14, 16, 30));

        async Task<List<(int Trab, int Ord, int X25, int X35, int Desc)>> MedirAsync(string configuracion)
        {
            await _arnes.RecalcularAsync(_p1);
            var lista = new List<(int, int, int, int, int)>();
            foreach (var (etiqueta, p) in new[] { ("14:59", p1459), ("15:00", p1500), ("15:01", p1501), ("16:30", p1630) })
            {
                var (dia, _) = await LeerAsync("UMBRAL", $"{configuracion} salida {etiqueta}", p.Id, D(11, 14));
                lista.Add(Huella(dia));
            }

            return lista;
        }

        var sinConfigurar = await MedirAsync("sin umbral");
        var sellada = await _arnes.GenerarVersionAsync(_planta, _p1, "Antes de configurar el umbral");

        var pedido = await PedidoDiuAsync(D(11, 14));
        await GuardarAsync(pedido with { UmbralSalidaRefrigerio = new(15, 0) });
        Huella(await _arnes.DiaAsync(p1459.Id, D(11, 14))).ShouldBe(sinConfigurar[0]);
        (await _arnes.MetadatosAsync(_planta, _p1)).Calculo.RequiereRecalculo.ShouldBeTrue();
        await Should.ThrowAsync<ReglaNegocioException>(
            () => _arnes.GenerarVersionAsync(_planta, _p1, "Sin recalcular el umbral"));
        var conUmbral = await MedirAsync("umbral 15:00");

        await GuardarAsync(pedido with
        {
            UmbralSalidaRefrigerio = new(15, 0), HoraInicioRefrigerio = new(12, 30), HoraFinRefrigerio = new(13, 15)
        });
        var conVentana = await MedirAsync("umbral 15:00 + ventana 12:30–13:15");

        sinConfigurar.ShouldBe([(434, 0, 120, 314, 45), (435, 0, 120, 315, 45), (436, 0, 120, 316, 45), (525, 0, 120, 405, 45)]);
        var aprobado = new List<(int, int, int, int, int)> { (479, 0, 120, 359, 0), (480, 0, 120, 360, 0), (436, 0, 120, 316, 45), (525, 0, 120, 405, 45) };
        conUmbral.ShouldBe(aprobado);
        conVentana.ShouldBe(aprobado);
        (await _arnes.VersionDeTurnoAsync(_diu, D(11, 7))).UmbralSalidaRefrigerio.ShouldBeNull();
        Huella(await _arnes.DiaAsync(p1459.Id, D(11, 7))).ShouldBe(sinConfigurar[0]);
        (await _arnes.IntegridadAsync(sellada.Id)).ShouldBeTrue();
        var nueva = await _arnes.GenerarVersionAsync(_planta, _p1, "Con el umbral vigente");
        var anterior = (await _arnes.VersionesAsync(_planta, _p1)).Single(v => v.Id == sellada.Id);
        anterior.HuellaContenido.ShouldBe(sellada.HuellaContenido);
        anterior.HuellaSnapshot.ShouldBe(sellada.HuellaSnapshot);
        nueva.HuellaContenido.ShouldNotBe(sellada.HuellaContenido);
        (await _arnes.MetadatosAsync(_planta, _p1)).Calculo.RequiereRecalculo.ShouldBeFalse();
        var diferencias = await ComparadorDeLibros.CompararAsync(_arnes, _planta, _p1, nueva.Id, _trabajadores);
        diferencias.ShouldBeEmpty(string.Join(Environment.NewLine, diferencias));
    }

    [Fact]
    public async Task R1_ajuste_manual_autorizado_prevalece_sobre_umbral_y_ventana()
    {
        await GuardarAsync((await PedidoDiuAsync(D(11, 14))) with
        {
            UmbralSalidaRefrigerio = new(15, 0), HoraInicioRefrigerio = new(12, 30), HoraFinRefrigerio = new(13, 15)
        });
        var p = await PersonaAsync("SALAJUSTE", _diu);
        await MarcarAsync(p.Numero, H(11, 14, 7, 0), H(11, 14, 15, 1));
        await _arnes.RecalcularAsync(_p1);
        var (antes, _) = await LeerAsync("AJUSTE", "sábado 15:01 sin ajuste", p.Id, D(11, 14));

        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioAjusteRefrigerio>().RegistrarAsync(
            new RegistrarAjusteRefrigerioRequest
            {
                TrabajadorId = p.Id, Fecha = D(11, 14), MinutosDescuentoCorregido = 0, MinutosDescuentoAutomatico = 45,
                Motivo = "Refrigerio no disfrutado, verificado por coordinación"
            }, Usuario, true));
        var (despues, _) = await LeerAsync("AJUSTE", "sábado 15:01 con ajuste aprobado a 0", p.Id, D(11, 14));

        Huella(antes).ShouldBe((436, 0, 120, 316, 45));
        Huella(despues).ShouldBe((481, 0, 120, 361, 0));
    }

    // ═════════════ 4. ¿Se configura el umbral y la ventana desde Turnos? ═════════════

    [Fact]
    public async Task R1_catalogo_valida_sab_y_guarda_configuracion_por_vigencia()
    {
        var sab = new GuardarTurnoRequest
        {
            Codigo = "SABR1", Nombre = "Sábado extraordinario", HoraInicio = new(7, 0), HoraFin = new(15, 0),
            DiasAplicables = DiasSemana.Sabado, MinutosJornadaOrdinaria = 480, MinutosRefrigerio = 45,
            UmbralSalidaRefrigerio = new(15, 0), HoraInicioRefrigerio = new(12, 30), HoraFinRefrigerio = new(13, 15),
            PlantasHabilitadas = [_planta]
        };
        await Should.ThrowAsync<ReglaNegocioException>(() => GuardarAsync(sab with { DiasAplicables = DiasSemana.LunesASabado }));
        await Should.ThrowAsync<ReglaNegocioException>(() => GuardarAsync(sab with { HoraFinRefrigerio = null }));
        await Should.ThrowAsync<ReglaNegocioException>(() => GuardarAsync(sab with { UmbralSalidaRefrigerio = new(15, 1) }));
        var id = await GuardarAsync(sab);
        var actual = (await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTurnos>().ObtenerAsync(id))).ShouldNotBeNull();
        actual.UmbralSalidaRefrigerio.ShouldBe(sab.UmbralSalidaRefrigerio);
        actual.HoraInicioRefrigerio.ShouldBe(sab.HoraInicioRefrigerio);
        actual.HoraFinRefrigerio.ShouldBe(sab.HoraFinRefrigerio);

        await GuardarAsync(sab with
        {
            Id = id, RigeDesde = D(12, 1), UmbralSalidaRefrigerio = null, HoraInicioRefrigerio = null,
            HoraFinRefrigerio = null, MinutosTolerancia = 3
        });
        var conservada = await _arnes.VersionDeTurnoAsync(id, D(12, 1));
        conservada.UmbralSalidaRefrigerio.ShouldBe(sab.UmbralSalidaRefrigerio);
        conservada.HoraFinRefrigerio.ShouldBe(sab.HoraFinRefrigerio);
        conservada.MinutosTolerancia.ShouldBe(3);

        await GuardarAsync(sab with
        {
            Id = id, RigeDesde = D(12, 2), UmbralSalidaRefrigerio = null, HoraInicioRefrigerio = null,
            HoraFinRefrigerio = null, MinutosJornadaOrdinaria = 435, ActualizarConfiguracionRefrigerio = true
        });
        (await _arnes.VersionDeTurnoAsync(id, D(12, 2))).UmbralSalidaRefrigerio.ShouldBeNull();
        (await _arnes.VersionDeTurnoAsync(id, D(12, 1))).Id.ShouldBe(conservada.Id);
    }

    private Task<long> GuardarAsync(GuardarTurnoRequest solicitud) =>
        _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTurnos>().GuardarAsync(solicitud, Usuario));

    private async Task<GuardarTurnoRequest> PedidoDiuAsync(DateOnly desde)
    {
        var actual = await _arnes.VersionDeTurnoAsync(_diu, desde);
        var catalogo = (await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTurnos>().ObtenerAsync(_diu))).ShouldNotBeNull();
        return new GuardarTurnoRequest
        {
            Id = _diu, Codigo = catalogo.Codigo, Nombre = catalogo.Nombre, HoraInicio = actual.HoraInicio, HoraFin = actual.HoraFin,
            MinutosRefrigerio = actual.MinutosRefrigerio, MinutosTolerancia = actual.MinutosTolerancia,
            MinutosAnticipacionEntrada = actual.MinutosAnticipacionEntrada, MinutosAnticipacionSalida = actual.MinutosAnticipacionSalida,
            MinutosGraciaSalida = actual.MinutosGraciaSalida, MinutosJornadaOrdinaria = actual.MinutosJornadaOrdinaria,
            DiasAplicables = actual.DiasAplicables, PlantasHabilitadas = [.. catalogo.PlantasHabilitadasIds], RigeDesde = desde
        };
    }
}
