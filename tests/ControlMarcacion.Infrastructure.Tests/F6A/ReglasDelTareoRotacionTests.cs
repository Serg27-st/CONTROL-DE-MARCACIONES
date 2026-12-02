using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Solicitudes;
using ControlMarcacion.Application.Solicitudes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using Xunit.Abstractions;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6 — rotaciones: la semilla 14 DIU / 14 NOC y una rotación personalizada (5 DIU, 2 descanso, 5 NOC, 2 descanso), más una
/// excepción autorizada y un día sin archivo del aparato. El cálculo debe consumir <c>ResolvedorProgramacionEfectiva</c>: la
/// prueba compara cada día del tareo contra lo que el resolvedor responde y contra una fórmula independiente del ciclo.
/// </summary>
/// <remarks>
/// Los traslados temporales, las sustituciones y las excepciones en profundidad ya los cubren las pruebas de Cuadrillas C4
/// (<c>TrasladosTemporalesCuadrillaTests</c>, <c>SustitucionesTemporalesCuadrillaTests</c>, <c>ExcepcionesTurnoB4Tests</c>,
/// <c>ResolvedorProgramacionEfectivaTests</c>) y las de F6-A (<c>D3</c>, <c>D3b</c>); aquí no se duplican.
/// </remarks>
public sealed class ReglasDelTareoRotacionTests(ITestOutputHelper salida) : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private long _planta;
    private long _equipo;
    private long _diu;
    private long _noc;
    private long _p1;

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _planta = await _arnes.PlantaPorCodigoAsync("013");
        _equipo = await _arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        _diu = await _arnes.TurnoPorCodigoAsync("DIU");
        _noc = await _arnes.TurnoPorCodigoAsync("NOC");
        _p1 = await _arnes.CrearPeriodoAsync("F6R-P1", D(10, 26), D(11, 25));
        await _arnes.CoberturaAsync(_planta, _equipo, D(10, 26), D(12, 25), 0);
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    private async Task<long> CuadrillaAsync(string codigo, params TramoProgramadoRequest[] tramos)
    {
        var id = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>().GuardarAsync(
            new GuardarCuadrillaRequest { Codigo = codigo, Nombre = $"Cuadrilla {codigo}", PlantaId = _planta }, Usuario));
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>().ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = id, Desde = D(10, 26), Modalidad = ModalidadProgramacionCuadrilla.Automatica, Tramos = tramos
            }, Usuario));

        return id;
    }

    /// <summary>Lo que el ciclo manda cada día, calculado con la fórmula (fecha − ancla) mod ciclo, sin el resolvedor.</summary>
    private static (long? Turno, bool Descanso) SegunElCiclo(DateOnly fecha, (long? Turno, int Dias)[] ciclo)
    {
        var largo = ciclo.Sum(t => t.Dias);
        var indice = ((fecha.DayNumber - D(10, 26).DayNumber) % largo + largo) % largo;
        var acumulado = 0;

        foreach (var (turno, dias) in ciclo)
        {
            acumulado += dias;
            if (indice < acumulado)
            {
                return turno is null ? (null, true) : (turno, false);
            }
        }

        throw new InvalidOperationException("Ciclo vacío.");
    }

    private async Task VerificarContraElResolvedorAsync(long trabajador, (long? Turno, int Dias)[] ciclo, string etiqueta)
    {
        var dias = await _arnes.DiasAsync(trabajador, _p1);
        dias.Count.ShouldBe(31);
        var fallos = new List<string>();

        foreach (var dia in dias)
        {
            var esperado = SegunElCiclo(dia.Fecha, ciclo);
            var resuelto = await _arnes.LeerAsync(async c =>
                await new ResolvedorProgramacionEfectiva(c).ResolverAsync(trabajador, dia.Fecha, _planta));

            var delResolvedor = resuelto.Estado == EstadoProgramacionDiaria.DescansoProgramado ? "descanso" : resuelto.TurnoId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "sin turno";
            var delTareo = dia.EsDescansoProgramado ? "descanso" : dia.TurnoId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "sin turno";
            var dePorFormula = esperado.Descanso ? "descanso" : esperado.Turno?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "sin turno";

            if (delTareo != delResolvedor || delTareo != dePorFormula)
            {
                fallos.Add($"{dia.Fecha:dd/MM ddd}: tareo={delTareo} resolvedor={delResolvedor} fórmula={dePorFormula}");
            }
        }

        salida.WriteLine($"ROT|{etiqueta}|31 días comparados con el resolvedor y con la fórmula del ciclo|{(fallos.Count == 0 ? "PASS" : "FAIL")}");
        fallos.ForEach(f => salida.WriteLine($"ROT|{etiqueta}|FAIL|{f}"));
        fallos.ShouldBeEmpty(string.Join(Environment.NewLine, fallos));
    }

    [Fact]
    public async Task R1_rotacion_semilla_14_DIU_14_NOC_sigue_el_ciclo_y_calcula_con_el_horario_vigente_de_cada_dia()
    {
        var cuadrilla = await CuadrillaAsync("SEMILLA",
            new TramoProgramadoRequest { TurnoId = _diu, Dias = 14 }, new TramoProgramadoRequest { TurnoId = _noc, Dias = 14 });
        var trabajador = await _arnes.CrearTrabajadorAsync(_planta, _equipo, "301", null, "SEMILLA", D(10, 26), cuadrillaId: cuadrilla);

        // Marcas en tres días de la rotación: DIU (28/10, horario histórico), NOC (10/11) y DIU (24/11).
        await _arnes.ImportarAsync(_planta, _equipo,
        [
            ("301", H(10, 28, 7, 0)), ("301", H(10, 28, 17, 22)),
            ("301", H(11, 10, 19, 0)), ("301", H(11, 11, 5, 21)),
            ("301", H(11, 24, 7, 0)), ("301", H(11, 24, 17, 21))
        ]);
        await _arnes.RecalcularAsync(_p1);

        await VerificarContraElResolvedorAsync(trabajador, [(_diu, 14), (_noc, 14)], "semilla 14/14");

        // Un turno DIU de lunes a sábado en cuadrilla se calcula igual que en turno fijo: el ordinario llega al fin teórico del turno
        // vigente ese día (17:22 con el horario histórico). La jornada ordinaria del catálogo solo manda en el régimen rotativo
        // de turnos «todos los días» (CalculadoraTareo: esRegimenRotativoSemanal).
        var historico = await _arnes.DiaAsync(trabajador, D(10, 28));
        salida.WriteLine($"ROT|semilla|28/10 DIU rotación histórico|esp trab=622 ord=622 x25=0 x35=0|calc trab={historico.MinutosTrabajados} ord={historico.MinutosOrdinarios} x25={historico.MinutosExtra25} x35={historico.MinutosExtra35}");
        (historico.MinutosTrabajados, historico.MinutosOrdinarios, historico.MinutosExtra25, historico.MinutosExtra35).ShouldBe((622, 622, 0, 0));

        var noche = await _arnes.DiaAsync(trabajador, D(11, 10));
        noche.TurnoId.ShouldBe(_noc);
        (noche.MinutosTrabajados, noche.MinutosOrdinarios, noche.MinutosNocturnos).ShouldBe((576, 576, 441));

        var corregido = await _arnes.DiaAsync(trabajador, D(11, 24));
        (corregido.TurnoId, corregido.MinutosTrabajados, corregido.MinutosOrdinarios, corregido.MinutosExtra25).ShouldBe((_diu, 576, 576, 0));

        // Y en los días del ciclo en que no marcó, el tareo lo dice con el turno que le tocaba.
        (await _arnes.DiaAsync(trabajador, D(10, 27))).Estado.ShouldBe(EstadoTareo.Falta);
        // El domingo dentro de un tramo DIU (turno de lunes a sábado) sale Descanso: lo decide el turno, no el ciclo.
        var domingo = await _arnes.DiaAsync(trabajador, D(11, 1));
        salida.WriteLine($"ROT|semilla|01/11 domingo dentro del tramo DIU|esp Descanso (el turno DIU aplica de lunes a sábado)|calc {domingo.Estado} descanso={domingo.EsDescansoProgramado}");
        domingo.Estado.ShouldBe(EstadoTareo.Descanso);
        domingo.TurnoId.ShouldBe(_diu);
    }

    [Fact]
    public async Task R2_rotacion_personalizada_5_DIU_2_descanso_5_NOC_2_descanso_y_excepcion_autorizada_consumen_el_resolvedor()
    {
        var cuadrilla = await CuadrillaAsync("CUSTOM",
            new TramoProgramadoRequest { TurnoId = _diu, Dias = 5 },
            new TramoProgramadoRequest { Tipo = TipoTramoRotacion.Descanso, Dias = 1 },
            new TramoProgramadoRequest { Tipo = TipoTramoRotacion.Descanso, Dias = 1 },
            new TramoProgramadoRequest { TurnoId = _noc, Dias = 5 },
            new TramoProgramadoRequest { Tipo = TipoTramoRotacion.Descanso, Dias = 1 },
            new TramoProgramadoRequest { Tipo = TipoTramoRotacion.Descanso, Dias = 1 });
        var trabajador = await _arnes.CrearTrabajadorAsync(_planta, _equipo, "302", null, "CUSTOM", D(10, 26), cuadrillaId: cuadrilla);

        // 26/10 lun–30/10 vie DIU; 31/10–1/11 descanso; 2/11 lun–6/11 vie NOC; 7/11–8/11 descanso; 9/11 DIU…
        await _arnes.ImportarAsync(_planta, _equipo,
        [
            ("302", H(11, 3, 19, 0)), ("302", H(11, 4, 5, 21)),    // NOC del 3/11
            ("302", H(11, 10, 7, 0)), ("302", H(11, 10, 17, 21))   // DIU del 10/11
        ]);
        await _arnes.RecalcularAsync(_p1);

        await VerificarContraElResolvedorAsync(
            trabajador, [(_diu, 5), (null, 2), (_noc, 5), (null, 2)], "personalizada 5/2/5/2");

        (await _arnes.DiaAsync(trabajador, D(10, 31))).EsDescansoProgramado.ShouldBeTrue();
        var noc = await _arnes.DiaAsync(trabajador, D(11, 3));
        salida.WriteLine($"ROT|personalizada|3/11 NOC rotación|esp Puntual 621/621/441 (NOC histórico 19:00–05:22 sin refrigerio, vigente hasta el 05/11)|calc {noc.Estado} {noc.MinutosTrabajados}/{noc.MinutosOrdinarios}/{noc.MinutosNocturnos} turno={noc.TurnoId} obs={noc.Observacion}");
        (noc.TurnoId, noc.Estado, noc.MinutosTrabajados, noc.MinutosOrdinarios, noc.MinutosNocturnos)
            .ShouldBe((_noc, EstadoTareo.Puntual, 621, 621, 441));

        // Excepción autorizada de un día: el 12/11 (que el ciclo manda DIU) trabaja de noche. El tareo la toma del resolvedor.
        var solicitud = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioSolicitudes>().GuardarCambioTurnoAsync(
            new GuardarCambioTurnoRequest { TrabajadorId = trabajador, FechaEfectiva = D(11, 12), TurnoId = _noc, Motivo = "Cobertura nocturna F6" }, Usuario));
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioSolicitudes>()
            .ResolverCambioTurnoAsync(solicitud, true, "Aprobada para la prueba", "coordinadora-f6"));

        (await _arnes.MetadatosAsync(_planta, _p1)).Calculo.Desactualizado.ShouldBeTrue("una excepción efectiva cambia el turno del 12/11");
        await _arnes.RecalcularAsync(_p1);

        var excepcion = await _arnes.DiaAsync(trabajador, D(11, 12));
        var resuelto = await _arnes.LeerAsync(async c => await new ResolvedorProgramacionEfectiva(c).ResolverAsync(trabajador, D(11, 12), _planta));
        resuelto.Origen.ShouldBe(OrigenProgramacionEfectiva.Excepcion);
        excepcion.TurnoId.ShouldBe(_noc);
        excepcion.TurnoId.ShouldBe(resuelto.TurnoId);
        salida.WriteLine("ROT|personalizada|excepción 12/11 DIU→NOC tomada del resolvedor (origen Excepción)|PASS");
    }

    [Fact]
    public async Task R3_un_dia_sin_archivo_de_su_aparato_queda_pendiente_y_no_en_falta_aunque_otro_aparato_si_lo_entrego()
    {
        var planta1 = await _arnes.PlantaPorCodigoAsync("027");
        var equipoMz = await _arnes.EquipoPorCodigoAsync("PLANTA1-MZ");
        var sinArchivo = await _arnes.CrearTrabajadorAsync(planta1, equipoMz, "401", _diu, "SINARCHIVO");

        // El aparato M-Z entregó el 10/11 y el 13/11, no el 12/11 (días ya transcurridos). El A-L (planta A) sí tiene todos los días.
        await _arnes.ImportarAsync(planta1, equipoMz,
            [("9999", H(11, 10, 4, 5)), ("9999", H(11, 10, 23, 5)), ("9999", H(11, 13, 4, 5)), ("9999", H(11, 13, 23, 5)),
             ("401", H(11, 13, 7, 0)), ("401", H(11, 13, 17, 21))]);
        await _arnes.RecalcularAsync(_p1);

        var dia = await _arnes.DiaAsync(sinArchivo, D(11, 12));
        salida.WriteLine($"SIN-ARCHIVO|12/11 aparato M-Z sin archivo|esp PendienteValidacion/SinCoberturaDeCarga|calc {dia.Estado}/{dia.TipoIncidencia}|{(dia.Estado == EstadoTareo.PendienteValidacion ? "PASS" : "FAIL")}");
        dia.Estado.ShouldBe(EstadoTareo.PendienteValidacion);
        dia.TipoIncidencia.ShouldBe(TipoIncidencia.SinCoberturaDeCarga);
        dia.RequiereValidacion.ShouldBeTrue();

        (await _arnes.DiaAsync(sinArchivo, D(11, 13))).Estado.ShouldBe(EstadoTareo.Puntual);
    }
}
