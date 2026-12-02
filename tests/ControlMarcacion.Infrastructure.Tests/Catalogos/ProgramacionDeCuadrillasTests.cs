using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Catalogos;

/// <summary>
/// Programar el ciclo de una cuadrilla, reemplazarlo y correr su rotación.
/// </summary>
/// <remarks>
/// Sobre SQLite y no sobre InMemory: la baja lógica y el cierre de programaciones tienen que
/// convivir con los índices y las claves reales del esquema. Turnos sembrados: DIU (1),
/// NOC (2) y SAB (3, habilitado solo en Planta 1). El periodo 1 es julio de 2026.
/// </remarks>
public sealed class ProgramacionDeCuadrillasTests : IDisposable
{
    private const long Diurno = 1;
    private const long Nocturno = 2;
    private const long Sabatino = 3;
    private const long PlantaDetergentes = 1;
    private const long Planta1 = 3;

    private static readonly DateOnly Lunes6 = new(2026, 7, 6);
    private static readonly DateOnly Lunes20 = new(2026, 7, 20);

    private readonly SqliteConnection conexion;
    private readonly MarcacionDbContext contexto;
    private readonly ServicioCuadrillas servicio;

    public ProgramacionDeCuadrillasTests()
    {
        conexion = new SqliteConnection("DataSource=:memory:");
        conexion.Open();

        contexto = new MarcacionDbContext(
            new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite(conexion).Options);
        contexto.Database.EnsureCreated();

        servicio = new ServicioCuadrillas(contexto, new AlcanceSinRestriccion());
    }

    public void Dispose()
    {
        contexto.Dispose();
        conexion.Dispose();
    }

    [Fact]
    public async Task Programar_deja_el_ciclo_vigente_y_anuncia_las_proximas_rotaciones()
    {
        var id = await CrearCuadrillaAsync();

        await ProgramarAsync(id, Lunes6, (Diurno, 14), (Nocturno, 14));

        var cuadrilla = await servicio.ObtenerAsync(id, Lunes20, CancellationToken.None);

        cuadrilla.ShouldNotBeNull();
        cuadrilla.ProgramacionVigente!.Ciclo.ShouldBe("DIU 14 d → NOC 14 d");
        cuadrilla.TurnoHoy.ShouldStartWith("NOC");
        cuadrilla.ProximosCambios.ShouldBeEmpty();
    }

    [Fact]
    public async Task Programar_desde_una_fecha_posterior_cierra_la_anterior_el_dia_previo()
    {
        var id = await CrearCuadrillaAsync();

        await ProgramarAsync(id, Lunes6, (Diurno, 14), (Nocturno, 14));
        await ProgramarAsync(id, new DateOnly(2026, 8, 3), (Nocturno, 7), (Diurno, 7));

        var programaciones = await servicio.ProgramacionesAsync(id, CancellationToken.None);

        programaciones.Count.ShouldBe(2);
        programaciones[1].FechaFin.ShouldBe(new DateOnly(2026, 8, 2));
        programaciones[1].Activo.ShouldBeTrue();
        programaciones[0].FechaFin.ShouldBe(new DateOnly(2026, 8, 16));
        programaciones[0].Ciclo.ShouldBe("NOC 7 d → DIU 7 d");
    }

    /// <summary>
    /// Reprogramar desde la misma fecha reemplaza entera a la anterior: queda de baja, en el
    /// historial, y deja de contar. Nada se borra.
    /// </summary>
    [Fact]
    public async Task Programar_desde_la_misma_fecha_da_de_baja_a_la_anterior()
    {
        var id = await CrearCuadrillaAsync();

        await ProgramarAsync(id, Lunes6, (Diurno, 14), (Nocturno, 14));
        await ProgramarAsync(id, Lunes6, (Nocturno, 14), (Diurno, 14));

        var programaciones = await servicio.ProgramacionesAsync(id, CancellationToken.None);

        programaciones.Count.ShouldBe(2);
        programaciones.Count(p => p.Activo).ShouldBe(1);

        var cuadrilla = await servicio.ObtenerAsync(id, Lunes6, CancellationToken.None);
        cuadrilla!.TurnoHoy.ShouldStartWith("NOC");
    }

    /// <summary>
    /// La cuadrilla rotó un día antes: desde ese día el ciclo se corre, y lo anterior no cambia.
    /// </summary>
    [Fact]
    public async Task Correr_la_rotacion_un_dia_antes_adelanta_el_cambio_y_respeta_lo_anterior()
    {
        var id = await CrearCuadrillaAsync();
        await ProgramarAsync(id, Lunes6, (Diurno, 14), (Nocturno, 14));

        await servicio.CorrerRotacionAsync(
            new CorrerRotacionRequest { CuadrillaId = id, Desde = new DateOnly(2026, 7, 18), Dias = -1 },
            "coordinador",
            CancellationToken.None);

        (await TurnoHoyAsync(id, new DateOnly(2026, 7, 17))).ShouldStartWith("DIU");
        (await TurnoHoyAsync(id, new DateOnly(2026, 7, 18))).ShouldStartWith("DIU");
        (await TurnoHoyAsync(id, new DateOnly(2026, 7, 19))).ShouldStartWith("NOC");

        var programaciones = await servicio.ProgramacionesAsync(id, CancellationToken.None);
        programaciones[0].FechaAncla.ShouldBe(new DateOnly(2026, 7, 5));
        programaciones[1].FechaFin.ShouldBe(new DateOnly(2026, 7, 17));
    }

    [Fact]
    public async Task Correr_una_rotacion_sin_ciclo_programado_se_rechaza()
    {
        var id = await CrearCuadrillaAsync();

        var error = await Should.ThrowAsync<ReglaNegocioException>(() => servicio.CorrerRotacionAsync(
            new CorrerRotacionRequest { CuadrillaId = id, Desde = Lunes20, Dias = 1 },
            "coordinador",
            CancellationToken.None));

        error.Message.ShouldContain("no tiene ciclo programado");
    }

    [Fact]
    public async Task Un_periodo_cerrado_impide_programar_sobre_sus_dias()
    {
        var id = await CrearCuadrillaAsync();

        var julio = await contexto.Periodos.SingleAsync(p => p.Codigo == "2026-07");
        julio.Estado = EstadoPeriodo.Cerrado;
        await contexto.SaveChangesAsync();

        var error = await Should.ThrowAsync<ReglaNegocioException>(() =>
            ProgramarAsync(id, Lunes20, (Diurno, 14), (Nocturno, 14)));

        error.Message.ShouldContain("2026-07");
        error.Message.ShouldContain("posterior al 31/07/2026");

        // Agosto sí se puede.
        await ProgramarAsync(id, new DateOnly(2026, 8, 3), (Diurno, 14), (Nocturno, 14));
        (await servicio.ProgramacionesAsync(id, CancellationToken.None)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Un_turno_inactivo_se_rechaza()
    {
        var id = await CrearCuadrillaAsync(PlantaDetergentes);

        var error = await Should.ThrowAsync<ReglaNegocioException>(() =>
            ProgramarAsync(id, Lunes6, (Diurno, 5), (Sabatino, 1)));

        error.Message.ShouldContain("dado de baja");
    }

    [Fact]
    public async Task Un_tramo_a_medio_llenar_se_rechaza_y_las_filas_vacias_se_ignoran()
    {
        var id = await CrearCuadrillaAsync();

        await Should.ThrowAsync<ReglaNegocioException>(() => servicio.ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = id,
                Desde = Lunes6,
                Tramos = [new TramoProgramadoRequest { TurnoId = Diurno }]
            },
            "coordinador",
            CancellationToken.None));

        await servicio.ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = id,
                Desde = Lunes6,
                Tramos =
                [
                    new TramoProgramadoRequest { TurnoId = Diurno, Dias = 7 },
                    new TramoProgramadoRequest(),
                    new TramoProgramadoRequest { TurnoId = Nocturno, Dias = 7 }
                ]
            },
            "coordinador",
            CancellationToken.None);

        (await servicio.ProgramacionesAsync(id, CancellationToken.None))[0].Ciclo.ShouldBe("DIU 7 d → NOC 7 d");
    }

    [Fact]
    public async Task ROT_DESC_01_la_aplicacion_valida_tipo_turno_y_un_dia()
    {
        var id = await CrearCuadrillaAsync();

        await Should.ThrowAsync<ReglaNegocioException>(() => servicio.ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = id,
                Desde = Lunes6,
                Tramos = [new TramoProgramadoRequest
                    { Tipo = TipoTramoRotacion.Trabajo, Dias = 1 }]
            }, "test", CancellationToken.None));

        await Should.ThrowAsync<ReglaNegocioException>(() => servicio.ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = id,
                Desde = Lunes6,
                Tramos = [new TramoProgramadoRequest
                    { Tipo = TipoTramoRotacion.Descanso, TurnoId = Diurno, Dias = 1 }]
            }, "test", CancellationToken.None));

        await Should.ThrowAsync<ReglaNegocioException>(() => servicio.ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = id,
                Desde = Lunes6,
                Tramos = [new TramoProgramadoRequest
                    { Tipo = TipoTramoRotacion.Descanso, Dias = 2 }]
            }, "test", CancellationToken.None));

        await servicio.ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = id,
                Desde = Lunes6,
                Tramos =
                [
                    new TramoProgramadoRequest
                        { Tipo = TipoTramoRotacion.Trabajo, TurnoId = Diurno, Dias = 1 },
                    new TramoProgramadoRequest
                        { Tipo = TipoTramoRotacion.Descanso, Dias = 1 },
                    new TramoProgramadoRequest
                        { Tipo = TipoTramoRotacion.Trabajo, TurnoId = Nocturno, Dias = 1 }
                ]
            }, "test", CancellationToken.None);

        var programacion = (await servicio.ProgramacionesAsync(id, CancellationToken.None))[0];
        programacion.FechaFin.ShouldBe(Lunes6.AddDays(2));
        programacion.Ciclo.ShouldBe("DIU 1 d → DESCANSO PROGRAMADO → NOC 1 d");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task No_se_da_de_baja_una_cuadrilla_con_integrantes_vigentes(bool conFinFuturo)
    {
        var id = await CrearCuadrillaAsync();
        await SumarIntegranteAsync(id, hasta: conFinFuturo
            ? DateOnly.FromDateTime(DateTime.Today).AddDays(1)
            : null);

        var error = await Should.ThrowAsync<ReglaNegocioException>(() =>
            servicio.CambiarEstadoAsync(id, activo: false, "coordinador", CancellationToken.None));

        error.Message.ShouldContain("1 integrante");
    }

    /// <summary>
    /// La casilla «Activa» del formulario de edición es la misma baja que el botón del
    /// listado, y pasa por la misma regla.
    /// </summary>
    /// <remarks>
    /// Desmarcarla la saltaba: la cuadrilla quedaba fuera del listado y sin poder
    /// reprogramarse —<c>CuadrillaActivaAsync</c> la rechaza— mientras su ciclo seguía
    /// decidiendo el turno de sus integrantes en cada recálculo.
    /// </remarks>
    [Fact]
    public async Task Editar_con_la_casilla_desmarcada_tampoco_da_de_baja_una_cuadrilla_con_integrantes()
    {
        var id = await CrearCuadrillaAsync();
        await SumarIntegranteAsync(id);

        var error = await Should.ThrowAsync<ReglaNegocioException>(() =>
            servicio.GuardarAsync(
                new GuardarCuadrillaRequest
                {
                    Id = id,
                    Codigo = "A",
                    Nombre = "Cuadrilla A",
                    PlantaId = Planta1,
                    Activo = false
                },
                "coordinador",
                CancellationToken.None));

        error.Message.ShouldContain("1 integrante");

        var cuadrilla = await contexto.Cuadrillas.AsNoTracking().FirstAsync(c => c.Id == id);
        cuadrilla.Activo.ShouldBeTrue();
    }

    /// <summary>
    /// Correr el ancla un ciclo entero la deja donde estaba: ni un día cambia de turno.
    /// Antes se aceptaba, dejaba una programación más en el historial y el tareo salía igual.
    /// </summary>
    [Fact]
    public async Task Correr_la_rotacion_un_ciclo_entero_se_rechaza_porque_no_cambiaria_nada()
    {
        var id = await CrearCuadrillaAsync();
        await ProgramarAsync(id, Lunes6, (Diurno, 14), (Nocturno, 14));

        var error = await Should.ThrowAsync<ReglaNegocioException>(() =>
            servicio.CorrerRotacionAsync(
                new CorrerRotacionRequest { CuadrillaId = id, Desde = Lunes20, Dias = 28 },
                "coordinador",
                CancellationToken.None));

        error.Message.ShouldContain("secuencia finita");

        // Y el historial queda como estaba: una sola programación.
        (await servicio.ProgramacionesAsync(id, CancellationToken.None)).Count.ShouldBe(1);
    }

    /// <summary>Medio ciclo sí rota: es el caso legítimo que no debe quedar bloqueado.</summary>
    [Fact]
    public async Task Correr_la_rotacion_medio_ciclo_intercambia_los_turnos()
    {
        var id = await CrearCuadrillaAsync();
        await ProgramarAsync(id, Lunes6, (Diurno, 14), (Nocturno, 14));

        (await TurnoHoyAsync(id, Lunes20)).ShouldStartWith("NOC");

        await servicio.CorrerRotacionAsync(
            new CorrerRotacionRequest { CuadrillaId = id, Desde = Lunes20, Dias = 14 },
            "coordinador",
            CancellationToken.None);

        (await TurnoHoyAsync(id, Lunes20)).ShouldStartWith("DIU");
    }

    /// <summary>La restricción de la base: turno fijo o cuadrilla, nunca los dos ni ninguno.</summary>
    [Fact]
    public async Task La_base_rechaza_una_asignacion_con_turno_y_cuadrilla_a_la_vez()
    {
        var id = await CrearCuadrillaAsync();

        await Should.ThrowAsync<DbUpdateException>(() => SumarIntegranteAsync(id, turnoId: Diurno));
    }

    [Fact]
    public async Task ROT_03_una_programacion_futura_distinta_no_cambia_la_resolucion_historica()
    {
        var id = await CrearCuadrillaAsync();
        await ProgramarAsync(id, Lunes6, (Diurno, 7), (Nocturno, 7));

        var fechaHistorica = new DateOnly(2026, 7, 13);
        (await TurnoHoyAsync(id, fechaHistorica)).ShouldStartWith("NOC");

        await ProgramarAsync(id, new DateOnly(2026, 8, 3), (Diurno, 10), (Nocturno, 5));

        (await TurnoHoyAsync(id, fechaHistorica)).ShouldStartWith("NOC");
        (await TurnoHoyAsync(id, new DateOnly(2026, 8, 12))).ShouldStartWith("DIU");
        (await TurnoHoyAsync(id, new DateOnly(2026, 8, 13))).ShouldStartWith("NOC");
    }

    // ------------------------------------------------------------------

    [Fact]
    public async Task Plantilla_automatica_repite_28_dias_y_conserva_el_descanso_al_cruzar_el_anio()
    {
        var id = await CrearCuadrillaAsync();
        var ancla = new DateOnly(2026, 12, 7);
        await servicio.ProgramarAsync(Plantilla(id, ancla), "coordinador");

        var programa = await contexto.ProgramacionesCuadrilla.AsNoTracking()
            .Include(p => p.Tramos).SingleAsync(p => p.CuadrillaId == id);
        programa.Modalidad.ShouldBe(ModalidadProgramacionCuadrilla.Automatica);
        programa.FechaFin.ShouldBeNull();
        programa.Tramos.Count.ShouldBe(8);
        programa.DiasDelCiclo.ShouldBe(28);
        for (var dia = 0; dia < 28; dia++)
        {
            var resultado = programa.ResolverEn(ancla.AddDays(dia));
            if (dia % 7 == 6)
            {
                resultado.Estado.ShouldBe(EstadoProgramacionDiaria.DescansoProgramado);
                resultado.TurnoId.ShouldBeNull();
            }
            else
            {
                resultado.TurnoId.ShouldBe(dia < 14 ? Diurno : Nocturno);
            }
        }

        programa.TurnoEn(new DateOnly(2026, 12, 26)).ShouldBe(Nocturno);
        programa.TurnoEn(new DateOnly(2027, 1, 4)).ShouldBe(Diurno);
        programa.ResolverEn(new DateOnly(2027, 1, 31)).Estado
            .ShouldBe(EstadoProgramacionDiaria.DescansoProgramado);
        programa.TurnoEn(new DateOnly(2027, 2, 1)).ShouldBe(Diurno);

        var resumen = await servicio.ObtenerAsync(id, new DateOnly(2027, 1, 2));
        resumen!.ProgramacionVigente!.Modalidad.ShouldBe(ModalidadProgramacionCuadrilla.Automatica);
        resumen.ProximosCambios.Select(c => (c.Fecha, c.TurnoCodigo)).ShouldBe(
            [(new DateOnly(2027, 1, 3), "DESCANSO"), (new DateOnly(2027, 1, 4), "DIU"),
             (new DateOnly(2027, 1, 10), "DESCANSO")]);
    }

    [Fact]
    public async Task Inicio_en_miercoles_respeta_el_ancla_del_lunes_y_el_fin_inclusivo()
    {
        var id = await CrearCuadrillaAsync();
        var desde = new DateOnly(2026, 12, 9);
        var hasta = new DateOnly(2027, 1, 6);
        await servicio.ProgramarAsync(Plantilla(id, desde) with { Hasta = hasta }, "coordinador");

        var programa = await contexto.ProgramacionesCuadrilla.AsNoTracking().Include(p => p.Tramos)
            .SingleAsync(p => p.CuadrillaId == id);
        programa.FechaAncla.ShouldBe(new DateOnly(2026, 12, 7));
        programa.TurnoEn(desde.AddDays(-1)).ShouldBeNull();
        programa.TramoEn(desde).DiaDentroDelTramo.ShouldBe(2);
        programa.ResolverEn(new DateOnly(2026, 12, 13)).Estado.ShouldBe(EstadoProgramacionDiaria.DescansoProgramado);
        programa.TurnoEn(hasta).ShouldBe(Diurno);
        programa.TurnoEn(hasta.AddDays(1)).ShouldBeNull();
        (await servicio.ObtenerAsync(id, hasta))!.ProximosCambios.ShouldBeEmpty();
    }

    [Fact]
    public async Task Plantilla_permite_configurar_otro_dia_de_descanso_sin_mover_la_fase_semanal()
    {
        var id = await CrearCuadrillaAsync();
        var ancla = new DateOnly(2026, 12, 7);
        await servicio.ProgramarAsync(Plantilla(id, ancla) with
        {
            PlantillaSemanal = new PlantillaSemanalCuadrillaRequest(Diurno, Nocturno, DayOfWeek.Monday)
        }, "coordinador");

        var programa = await contexto.ProgramacionesCuadrilla.AsNoTracking().Include(p => p.Tramos)
            .SingleAsync(p => p.CuadrillaId == id);
        programa.DiasDelCiclo.ShouldBe(28);
        programa.ResolverEn(ancla).Estado.ShouldBe(EstadoProgramacionDiaria.DescansoProgramado);
        programa.TurnoEn(ancla.AddDays(6)).ShouldBe(Diurno);
        programa.ResolverEn(ancla.AddDays(14)).Estado.ShouldBe(EstadoProgramacionDiaria.DescansoProgramado);
        programa.TurnoEn(ancla.AddDays(20)).ShouldBe(Nocturno);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(99999)]
    [InlineData(Sabatino)]
    public async Task Plantilla_rechaza_turnos_desconocidos_o_de_otra_planta_sin_persistir(long turno)
    {
        var id = await CrearCuadrillaAsync(PlantaDetergentes);
        var sabatino = await contexto.Turnos.SingleAsync(t => t.Id == Sabatino);
        sabatino.Activo = true;
        await contexto.SaveChangesAsync();

        var error = await Should.ThrowAsync<ReglaNegocioException>(() =>
            servicio.ProgramarAsync(Plantilla(id, new DateOnly(2026, 12, 7)) with
            {
                PlantillaSemanal = new PlantillaSemanalCuadrillaRequest(Diurno, turno)
            }, "coordinador"));
        error.Message.ShouldContain("no está habilitado");
        (await contexto.ProgramacionesCuadrilla.AnyAsync(p => p.CuadrillaId == id)).ShouldBeFalse();
    }

    [Fact]
    public async Task Reemplazo_explicito_cierra_el_ciclo_automatico_sin_reiniciar_su_fase_pasada()
    {
        var id = await CrearCuadrillaAsync();
        var ancla = new DateOnly(2026, 12, 7);
        var cambio = new DateOnly(2027, 1, 6);
        await servicio.ProgramarAsync(Plantilla(id, ancla), "coordinador");
        var solicitud = new ProgramarCuadrillaRequest
        {
            CuadrillaId = id, Desde = cambio, Tramos = [new TramoProgramadoRequest { TurnoId = Nocturno, Dias = 2 }]
        };
        await Should.ThrowAsync<ReglaNegocioException>(() => servicio.ProgramarAsync(solicitud, "coordinador"));
        await Should.ThrowAsync<ReglaNegocioException>(() => servicio.CorrerRotacionAsync(
            new CorrerRotacionRequest { CuadrillaId = id, Desde = cambio, Dias = 1 }, "coordinador"));
        await servicio.ProgramarAsync(solicitud with
        {
            Modalidad = ModalidadProgramacionCuadrilla.Finita,
            Fase = DecisionFaseRotacion.Reiniciar
        }, "coordinador");

        (await TurnoHoyAsync(id, cambio.AddDays(-1))).ShouldStartWith("DIU");
        (await TurnoHoyAsync(id, cambio)).ShouldStartWith("NOC");
        (await TurnoHoyAsync(id, cambio.AddDays(2))).ShouldBeNull();
        var original = await contexto.ProgramacionesCuadrilla.AsNoTracking()
            .SingleAsync(p => p.CuadrillaId == id && p.Modalidad == ModalidadProgramacionCuadrilla.Automatica);
        original.FechaFin.ShouldBe(cambio.AddDays(-1));
        original.FechaAncla.ShouldBe(ancla);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cambio_de_semana_nocturna_en_miercoles_conserva_fase_salvo_reinicio_explicito(bool reiniciar)
    {
        var id = await CrearCuadrillaAsync();
        var ancla = new DateOnly(2026, 12, 7);
        var cambio = new DateOnly(2026, 12, 23);
        await servicio.ProgramarAsync(Plantilla(id, ancla), "coordinador");

        var solicitud = new ProgramarCuadrillaRequest
        {
            CuadrillaId = id, Desde = cambio, Modalidad = ModalidadProgramacionCuadrilla.Automatica,
            Tramos = [.. new[] { Diurno, Diurno, Diurno, Nocturno }.SelectMany(turno =>
                new[] { new TramoProgramadoRequest { TurnoId = turno, Dias = 6 },
                    new TramoProgramadoRequest { Tipo = TipoTramoRotacion.Descanso, Dias = 1 } })]
        };
        await servicio.ProgramarAsync(reiniciar ? solicitud with { Fase = DecisionFaseRotacion.Reiniciar } : solicitud,
            "coordinador");

        var programaciones = await contexto.ProgramacionesCuadrilla.AsNoTracking().Include(p => p.Tramos)
            .Where(p => p.CuadrillaId == id).OrderBy(p => p.FechaInicio).ToListAsync();
        programaciones.Count.ShouldBe(2);
        var anterior = programaciones[0];
        var nueva = programaciones[1];
        anterior.FechaAncla.ShouldBe(ancla);
        anterior.FechaFin.ShouldBe(cambio.AddDays(-1));
        anterior.TurnoEn(cambio.AddDays(-1)).ShouldBe(Nocturno);
        nueva.FechaInicio.ShouldBe(cambio);
        nueva.FechaAncla.ShouldBe(reiniciar ? cambio : ancla);
        nueva.TurnoEn(cambio).ShouldBe(Diurno);
        nueva.TurnoEn(new DateOnly(2026, 12, 28)).ShouldBe(reiniciar ? Diurno : Nocturno);
        nueva.ResolverEn(new DateOnly(2026, 12, reiniciar ? 29 : 27)).Estado
            .ShouldBe(EstadoProgramacionDiaria.DescansoProgramado);
        for (var fecha = cambio.AddDays(-1); fecha <= cambio.AddDays(6); fecha = fecha.AddDays(1))
        {
            programaciones.Count(p => p.EstaVigenteEn(fecha)).ShouldBe(1);
        }
    }

    [Theory]
    [InlineData(14)]
    [InlineData(28)]
    public async Task Cambio_de_duracion_o_estructura_requiere_fase_explicita_y_no_guarda(int dias)
    {
        var id = await CrearCuadrillaAsync();
        var ancla = new DateOnly(2026, 12, 7);
        await servicio.ProgramarAsync(Plantilla(id, ancla), "coordinador");
        var solicitud = new ProgramarCuadrillaRequest
        {
            CuadrillaId = id, Desde = ancla.AddDays(15), Modalidad = ModalidadProgramacionCuadrilla.Automatica,
            Tramos = [new TramoProgramadoRequest { TurnoId = Diurno, Dias = dias }]
        };

        var error = await Should.ThrowAsync<ReglaNegocioException>(
            () => servicio.ProgramarAsync(solicitud, "coordinador"));
        error.Message.ShouldContain("fase inicial");
        (await contexto.SaveChangesAsync()).ShouldBe(0);
        var original = await contexto.ProgramacionesCuadrilla.AsNoTracking().Include(p => p.Tramos)
            .SingleAsync(p => p.CuadrillaId == id);
        original.FechaFin.ShouldBeNull();
        original.Activo.ShouldBeTrue();
        original.TurnoEn(ancla.AddDays(15)).ShouldBe(Nocturno);
    }

    [Fact]
    public async Task Reinicio_con_ancla_elegida_aplica_el_nuevo_patron_desde_la_fecha_efectiva()
    {
        var id = await CrearCuadrillaAsync();
        var ancla = new DateOnly(2026, 12, 7);
        var cambio = ancla.AddDays(16);
        await servicio.ProgramarAsync(Plantilla(id, ancla), "coordinador");

        await servicio.ProgramarAsync(new ProgramarCuadrillaRequest
        {
            CuadrillaId = id, Desde = cambio, Modalidad = ModalidadProgramacionCuadrilla.Automatica,
            Fase = DecisionFaseRotacion.Reiniciar, FechaAncla = cambio.AddDays(-2),
            Tramos = [new TramoProgramadoRequest { TurnoId = Diurno, Dias = 2 },
                new TramoProgramadoRequest { Tipo = TipoTramoRotacion.Descanso, Dias = 1 }]
        }, "coordinador");

        (await TurnoHoyAsync(id, cambio.AddDays(-1))).ShouldStartWith("NOC");
        (await TurnoHoyAsync(id, cambio)).ShouldBe("DESCANSO PROGRAMADO");
        (await TurnoHoyAsync(id, cambio.AddDays(1))).ShouldStartWith("DIU");
    }

    [Fact]
    public async Task Finita_conserva_el_ancla_y_no_extiende_su_ultimo_dia()
    {
        var id = await CrearCuadrillaAsync();
        await ProgramarAsync(id, Lunes6, (Diurno, 7), (Nocturno, 7));
        var cambio = Lunes6.AddDays(9);
        await ProgramarAsync(id, cambio, (Nocturno, 7), (Diurno, 7));

        var nueva = (await servicio.ProgramacionesAsync(id)).Single(p => p.FechaInicio == cambio);
        nueva.FechaAncla.ShouldBe(Lunes6);
        nueva.FechaFin.ShouldBe(Lunes6.AddDays(13));
        (await TurnoHoyAsync(id, cambio.AddDays(-1))).ShouldStartWith("NOC");
        (await TurnoHoyAsync(id, cambio)).ShouldStartWith("DIU");
        (await TurnoHoyAsync(id, Lunes6.AddDays(14))).ShouldBeNull();
    }

    [Fact]
    public async Task Continuar_una_automatica_acotada_conserva_el_fin_si_no_se_indica_otro()
    {
        var id = await CrearCuadrillaAsync();
        var ancla = new DateOnly(2026, 12, 7);
        var fin = ancla.AddDays(35);
        var solicitud = Plantilla(id, ancla);
        await servicio.ProgramarAsync(solicitud with { Hasta = fin }, "coordinador");
        await servicio.ProgramarAsync(solicitud with
        {
            Desde = ancla.AddDays(16), PlantillaSemanal = new PlantillaSemanalCuadrillaRequest(Diurno, Diurno)
        }, "coordinador");

        (await servicio.ProgramacionesAsync(id))[0].FechaFin.ShouldBe(fin);
        (await TurnoHoyAsync(id, fin)).ShouldStartWith("DIU");
        (await TurnoHoyAsync(id, fin.AddDays(1))).ShouldBeNull();
    }

    [Fact]
    public async Task Alta_despues_de_una_finita_legada_agotada_conserva_su_historia_y_su_hueco()
    {
        var id = await CrearCuadrillaAsync();
        contexto.ProgramacionesCuadrilla.Add(new ProgramacionCuadrilla
        {
            CuadrillaId = id, FechaInicio = Lunes6, FechaAncla = Lunes6,
            Tramos = [new TramoRotacion { Orden = 1, TurnoId = Diurno, Dias = 2 }]
        });
        await contexto.SaveChangesAsync();

        await ProgramarAsync(id, Lunes6.AddDays(7), (Nocturno, 3));

        (await TurnoHoyAsync(id, Lunes6.AddDays(1))).ShouldStartWith("DIU");
        (await TurnoHoyAsync(id, Lunes6.AddDays(2))).ShouldBeNull();
        (await TurnoHoyAsync(id, Lunes6.AddDays(7))).ShouldStartWith("NOC");
        (await servicio.ProgramacionesAsync(id)).Single(p => p.FechaInicio == Lunes6)
            .FechaFin.ShouldBe(Lunes6.AddDays(1));
    }

    [Theory]
    [InlineData(23, 11, 25, 11, 26, 11)]
    [InlineData(29, 11, 1, 12, 2, 12)]
    public async Task Temporal_retorna_con_el_ancla_original_y_sin_doble_vigencia(
        int diaDesde, int mesDesde, int diaHasta, int mesHasta, int diaRetorno, int mesRetorno)
    {
        var id = await CrearCuadrillaAsync();
        var ancla = new DateOnly(2026, 11, 16);
        var desde = new DateOnly(2026, mesDesde, diaDesde);
        var hasta = new DateOnly(2026, mesHasta, diaHasta);
        var fechaRetorno = new DateOnly(2026, mesRetorno, diaRetorno);
        var habitual = new ProgramarCuadrillaRequest
        {
            CuadrillaId = id, Desde = ancla, Modalidad = ModalidadProgramacionCuadrilla.Automatica,
            Tramos = [new TramoProgramadoRequest { TurnoId = Nocturno, Dias = 6 },
                new TramoProgramadoRequest { Tipo = TipoTramoRotacion.Descanso, Dias = 1 }]
        };
        await servicio.ProgramarAsync(habitual, "origen");
        var original = (await VigenciasAsync(id)).Single();
        var fase = original.TramoEn(fechaRetorno).DiaDentroDelTramo;
        await SumarIntegranteAsync(id);
        var asociacion = await contexto.AsignacionesTurno.SingleAsync();
        asociacion.FechaFin = desde.AddDays(-1);
        contexto.AsignacionesTurno.AddRange(
            new AsignacionTurno { TrabajadorId = asociacion.TrabajadorId, TurnoId = Nocturno, FechaInicio = desde, FechaFin = desde },
            new AsignacionTurno { TrabajadorId = asociacion.TrabajadorId, CuadrillaId = id, FechaInicio = desde.AddDays(1) });
        await contexto.SaveChangesAsync();
        var asignaciones = await FotografiarAsignacionesAsync();

        await servicio.ProgramarAsync(habitual with
        {
            Desde = desde,
            TipoVigencia = TipoVigenciaProgramacionCuadrilla.Temporal,
            Hasta = hasta,
            Tramos = [habitual.Tramos[0] with { TurnoId = Diurno }, habitual.Tramos[1]]
        }, "temporal");

        var vigencias = await VigenciasAsync(id);
        vigencias.Count.ShouldBe(3);
        var (prefijo, temporal, retorno) = (vigencias[0], vigencias[1], vigencias[2]);
        prefijo.Id.ShouldBe(original.Id);
        prefijo.FechaFin.ShouldBe(desde.AddDays(-1));
        temporal.TipoVigencia.ShouldBe(TipoVigenciaProgramacionCuadrilla.Temporal);
        temporal.ProgramacionOrigenId.ShouldBe(prefijo.Id);
        temporal.FechaInicio.ShouldBe(desde);
        temporal.FechaFin.ShouldBe(hasta);
        temporal.FechaAncla.ShouldBe(ancla);
        temporal.TurnoEn(hasta).ShouldBe(Diurno);
        retorno.TipoVigencia.ShouldBe(TipoVigenciaProgramacionCuadrilla.Retorno);
        retorno.ProgramacionOrigenId.ShouldBe(temporal.Id);
        retorno.FechaInicio.ShouldBe(fechaRetorno);
        retorno.FechaAncla.ShouldBe(ancla);
        retorno.FechaFin.ShouldBeNull();
        retorno.TramoEn(fechaRetorno).DiaDentroDelTramo.ShouldBe(fase);
        retorno.TurnoEn(fechaRetorno).ShouldBe(Nocturno);
        (await FotografiarAsignacionesAsync()).ShouldBe(asignaciones);
        for (var fecha = desde.AddDays(-1); fecha <= fechaRetorno.AddDays(1); fecha = fecha.AddDays(1))
        {
            vigencias.Count(p => p.EstaVigenteEn(fecha)).ShouldBe(1);
        }
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(8, false)]
    public async Task Temporal_sobre_finita_legada_respeta_el_fin_real_del_retorno(int diasHasta, bool retorna)
    {
        var id = await CrearCuadrillaAsync();
        var ancla = new DateOnly(2026, 11, 20);
        contexto.ProgramacionesCuadrilla.Add(new ProgramacionCuadrilla
        {
            CuadrillaId = id, FechaInicio = ancla, FechaAncla = ancla,
            Tramos = [new TramoRotacion { Orden = 1, TurnoId = Nocturno, Dias = 6 }]
        });
        await contexto.SaveChangesAsync();
        var desde = ancla.AddDays(2);
        var hasta = ancla.AddDays(diasHasta);
        await servicio.ProgramarAsync(new ProgramarCuadrillaRequest
        {
            CuadrillaId = id, Desde = desde, Hasta = hasta, TipoVigencia = TipoVigenciaProgramacionCuadrilla.Temporal,
            Fase = DecisionFaseRotacion.Reiniciar,
            Tramos = [new TramoProgramadoRequest { TurnoId = Diurno, Dias = 10 }]
        }, "tester");

        var vigencias = await VigenciasAsync(id);
        vigencias[1].FechaFin.ShouldBe(hasta);
        vigencias.Count.ShouldBe(retorna ? 3 : 2);
        if (retorna)
        {
            vigencias[2].FechaAncla.ShouldBe(ancla);
            vigencias[2].FechaFin.ShouldBe(ancla.AddDays(5));
            vigencias[2].TurnoEn(hasta.AddDays(1)).ShouldBe(Nocturno);
        }

        (await TurnoHoyAsync(id, (retorna ? ancla.AddDays(5) : hasta).AddDays(1))).ShouldBeNull();
    }

    [Fact]
    public async Task Temporal_conserva_el_futuro_y_rechaza_solapes_y_permanentes_que_lo_alcanzan()
    {
        var id = await CrearCuadrillaAsync();
        var inicio = new DateOnly(2026, 11, 16);
        var fin = new DateOnly(2026, 11, 30);
        await servicio.ProgramarAsync(Plantilla(id, inicio) with { Hasta = fin }, "origen");
        await ProgramarAsync(id, fin.AddDays(1), (Nocturno, 10));
        var futuro = (await VigenciasAsync(id))[1].Id;
        var temporal = Plantilla(id, new DateOnly(2026, 11, 23)) with
        {
            TipoVigencia = TipoVigenciaProgramacionCuadrilla.Temporal, Hasta = new DateOnly(2026, 11, 25)
        };
        await servicio.ProgramarAsync(temporal, "tester");
        var vigencias = await VigenciasAsync(id);
        vigencias[2].FechaFin.ShouldBe(fin);
        vigencias[3].Id.ShouldBe(futuro);
        vigencias[3].Activo.ShouldBeTrue();
        foreach (var conflicto in new[]
        {
            temporal with { Desde = temporal.Desde!.Value.AddDays(1) },
            temporal with { Desde = fin, Hasta = fin.AddDays(1) },
            Plantilla(id, fin) with { Fase = DecisionFaseRotacion.Reiniciar }
        })
        {
            var error = await Should.ThrowAsync<ReglaNegocioException>(() => servicio.ProgramarAsync(conflicto, "tester"));
            error.Message.ShouldContain("temporal o futura");
            (await contexto.SaveChangesAsync()).ShouldBe(0);
        }

        (await VigenciasAsync(id)).Select(p => (p.Id, p.FechaInicio, p.FechaFin, p.FechaAncla, p.Activo))
            .ShouldBe(vigencias.Select(p => (p.Id, p.FechaInicio, p.FechaFin, p.FechaAncla, p.Activo)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(22)]
    public async Task Temporal_exige_fin_inclusivo_valido_sin_mutar_el_origen(int? diaHasta)
    {
        var id = await CrearCuadrillaAsync();
        await servicio.ProgramarAsync(Plantilla(id, new DateOnly(2026, 11, 16)), "origen");
        await Should.ThrowAsync<ReglaNegocioException>(() => servicio.ProgramarAsync(
            Plantilla(id, new DateOnly(2026, 11, 23)) with
            {
                TipoVigencia = TipoVigenciaProgramacionCuadrilla.Temporal,
                Hasta = diaHasta.HasValue ? new DateOnly(2026, 11, diaHasta.Value) : null
            }, "tester"));
        (await VigenciasAsync(id)).Single().FechaFin.ShouldBeNull();
    }

    [Fact]
    public async Task Permanente_acotada_preserva_historia_y_la_secuencia_independiente_posterior()
    {
        var id = await CrearCuadrillaAsync();
        var inicio = new DateOnly(2026, 11, 16);
        var cambio = inicio.AddDays(5);
        var inicioFuturo = new DateOnly(2026, 12, 1);
        await ProgramarAsync(id, inicio, (Nocturno, 12));
        await ProgramarAsync(id, inicioFuturo, (Nocturno, 10));
        var futuro = (await VigenciasAsync(id))[1];
        await servicio.ProgramarAsync(new ProgramarCuadrillaRequest
        {
            CuadrillaId = id, Desde = cambio, Fase = DecisionFaseRotacion.Reiniciar,
            Tramos = [new TramoProgramadoRequest { TurnoId = Diurno, Dias = 10 }]
        }, "coordinador");

        var vigencias = await VigenciasAsync(id);
        vigencias.Count.ShouldBe(3);
        vigencias[0].FechaFin.ShouldBe(cambio.AddDays(-1));
        vigencias[0].TurnoEn(cambio.AddDays(-1)).ShouldBe(Nocturno);
        vigencias[1].FechaFin.ShouldBe(inicioFuturo.AddDays(-1));
        vigencias[1].TipoVigencia.ShouldBe(TipoVigenciaProgramacionCuadrilla.Habitual);
        vigencias[2].Id.ShouldBe(futuro.Id);
        vigencias[2].FechaAncla.ShouldBe(futuro.FechaAncla);
        vigencias[2].Activo.ShouldBeTrue();
    }

    private Task<List<ProgramacionCuadrilla>> VigenciasAsync(long id) =>
        contexto.ProgramacionesCuadrilla.AsNoTracking().Include(p => p.Tramos)
            .Where(p => p.CuadrillaId == id).OrderBy(p => p.FechaInicio).ToListAsync();

    private Task<List<(long Id, long? Turno, long? Cuadrilla, DateOnly Desde, DateOnly? Hasta)>> FotografiarAsignacionesAsync() =>
        contexto.AsignacionesTurno.AsNoTracking().OrderBy(a => a.Id)
            .Select(a => new ValueTuple<long, long?, long?, DateOnly, DateOnly?>(
                a.Id, a.TurnoId, a.CuadrillaId, a.FechaInicio, a.FechaFin)).ToListAsync();

    private static ProgramarCuadrillaRequest Plantilla(long cuadrillaId, DateOnly desde) => new()
    {
        CuadrillaId = cuadrillaId,
        Desde = desde,
        Modalidad = ModalidadProgramacionCuadrilla.Automatica,
        PlantillaSemanal = new PlantillaSemanalCuadrillaRequest(Diurno, Nocturno)
    };

    private async Task<long> CrearCuadrillaAsync(long plantaId = Planta1) =>
        await servicio.GuardarAsync(
            new GuardarCuadrillaRequest { Codigo = "A", Nombre = "Cuadrilla A", PlantaId = plantaId },
            "coordinador",
            CancellationToken.None);

    private Task ProgramarAsync(long cuadrillaId, DateOnly desde, params (long Turno, int Dias)[] tramos) =>
        servicio.ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = cuadrillaId,
                Desde = desde,
                Tramos = [.. tramos.Select(t => new TramoProgramadoRequest { TurnoId = t.Turno, Dias = t.Dias })]
            },
            "coordinador",
            CancellationToken.None);

    private async Task<string?> TurnoHoyAsync(long cuadrillaId, DateOnly fecha) =>
        (await servicio.ObtenerAsync(cuadrillaId, fecha, CancellationToken.None))!.TurnoHoy;

    private async Task SumarIntegranteAsync(long cuadrillaId, long? turnoId = null, DateOnly? hasta = null)
    {
        var trabajador = new Trabajador
        {
            TipoDocumentoId = 1,
            NumeroDocumento = "45678901",
            ApellidoPaterno = "CUADRILLA",
            ApellidoMaterno = "PRUEBA",
            Nombres = "OBRERO",
            Sexo = Sexo.Masculino,
            EmpresaId = 2,
            TipoPlanilla = TipoPlanilla.Obrero,
            PlantaId = Planta1,
            PuestoId = 1,
            FechaIngreso = new DateOnly(2020, 1, 1)
        };

        trabajador.AsignacionesTurno.Add(new AsignacionTurno
        {
            CuadrillaId = cuadrillaId,
            TurnoId = turnoId,
            FechaInicio = Lunes6,
            FechaFin = hasta
        });

        await contexto.Trabajadores.AddAsync(trabajador);
        await contexto.SaveChangesAsync();
    }
}
