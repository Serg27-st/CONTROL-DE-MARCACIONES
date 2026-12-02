using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Reportes.Dto;
using ControlMarcacion.Application.Solicitudes.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Domain.Reportes;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Consultas;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Catalogos;

public sealed class TrasladosTemporalesCuadrillaTests : IAsyncLifetime
{
    private static readonly DateOnly Inicio = new(2026, 11, 16);
    private static readonly DateOnly Desde = new(2026, 11, 23);
    private static readonly DateOnly Hasta = new(2026, 11, 27);
    private readonly string ruta = Path.Combine(Path.GetTempPath(), $"traslados-e2-{Guid.NewGuid():N}.db");

    public async Task InitializeAsync()
    {
        await using var contexto = CrearContexto();
        await contexto.Database.MigrateAsync();
        await contexto.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL");
    }

    public Task DisposeAsync()
    {
        File.Delete(ruta);
        File.Delete(ruta + "-wal");
        File.Delete(ruta + "-shm");
        return Task.CompletedTask;
    }

    [Fact]
    public async Task A_B_23_27_retorna_el_28_con_su_fase_y_conserva_excepcion_F5_y_lectores()
    {
        await using var contexto = CrearContexto();
        var (trabajador, origen, destino, periodo) = await SembrarAsync(contexto);
        var alcance = new AlcanceSinRestriccion();
        var selector = new ResolvedorProgramacionEfectiva(contexto);
        var vuelta = Hasta.AddDays(1);
        var retornoOriginal = await selector.ResolverAsync(trabajador.Id, vuelta, 1);
        var fechaExcepcion = Desde.AddDays(2);
        var solicitudes = new ServicioSolicitudes(contexto, alcance);
        var solicitud = await solicitudes.GuardarCambioTurnoAsync(new GuardarCambioTurnoRequest
        {
            TrabajadorId = trabajador.Id, FechaEfectiva = fechaExcepcion, TurnoId = 2, Motivo = "Cobertura individual"
        }, "solicitante");
        await solicitudes.ResolverCambioTurnoAsync(solicitud, true, null, "coordinadora");

        var calculo = Calculo(contexto);
        await calculo.RecalcularPeriodoAsync(periodo.Id, "prueba");
        var f5 = new ServicioVersionesTareo(contexto, alcance);
        var v1 = await f5.GenerarVersionAsync(new GenerarVersionTareoRequest
            { PeriodoId = periodo.Id, PlantaId = 1, Motivo = "Base anterior" }, "coord");
        var resultado = await new ServicioCuadrillas(contexto, alcance).TrasladarTemporalmenteAsync(
            Orden(trabajador, origen, destino), "coordinadora");

        var vigente = await selector.ResolverAsync(trabajador.Id, Desde, 1);
        vigente.AsignacionBase!.CuadrillaId.ShouldBe(destino.Id);
        vigente.DiaDentroDelTramo.ShouldBe(3);
        vigente.TurnoId.ShouldBe(2);
        var excepcion = await selector.ResolverAsync(trabajador.Id, fechaExcepcion, 1);
        excepcion.SolicitudOrigenId.ShouldBe(solicitud);
        excepcion.AsignacionBase!.Id.ShouldBe(resultado.AsignacionDestinoId);
        resultado.DiasAfectados.ShouldNotContain(i => i.Fecha == fechaExcepcion && !i.PorContinuidadNocturna);
        var retorno = await selector.ResolverAsync(trabajador.Id, vuelta, 1);
        resultado.AsignacionRetornoId.ShouldBe(retorno.AsignacionBase!.Id);
        retorno.AsignacionBase.CuadrillaId.ShouldBe(origen.Id);
        retorno.TurnoId.ShouldBe(1);
        retorno.DiaDentroDelTramo.ShouldBe(retornoOriginal.DiaDentroDelTramo);
        retorno.ProgramacionCuadrillaId.ShouldBe(retornoOriginal.ProgramacionCuadrillaId);
        var asignaciones = await contexto.AsignacionesTurno.AsNoTracking().Where(a => a.TrabajadorId == trabajador.Id)
            .OrderBy(a => a.FechaInicio).ToListAsync();
        asignaciones.Count.ShouldBe(3);
        asignaciones[0].FechaFin.ShouldBe(Desde.AddDays(-1));
        asignaciones[1].FechaFin.ShouldBe(Hasta);
        asignaciones[2].FechaFin.ShouldBeNull();
        var evento = await contexto.TrasladosTemporalesCuadrilla.AsNoTracking().SingleAsync();
        evento.Id.ShouldBe(resultado.Id);
        evento.AsignacionOrigenId.ShouldBe(asignaciones[0].Id);
        evento.Motivo.ShouldBe("Cobertura de cuadrilla");
        evento.AutorizadoPorUsuario.ShouldBe("coordinadora");

        var personal = new ConsultaTrabajadores(contexto, alcance);
        (await personal.IntegrantesDeCuadrillaAsync(destino.Id, fechaExcepcion)).ShouldHaveSingleItem().TrabajadorId.ShouldBe(trabajador.Id);
        (await personal.IntegrantesDeCuadrillaAsync(origen.Id, vuelta)).ShouldHaveSingleItem().TrabajadorId.ShouldBe(trabajador.Id);
        var preparacion = new ValidadorPreparacionTareo(contexto, alcance);
        (await preparacion.EvaluarFechaAsync(trabajador.Id, Desde)).Dias.ShouldHaveSingleItem().TurnoId.ShouldBe(2);
        (await preparacion.EvaluarFechaAsync(trabajador.Id, vuelta)).Dias.ShouldHaveSingleItem().TurnoId.ShouldBe(1);
        var reportes = new ServicioReportes(contexto, alcance);
        var filtro = new FiltroReporte { PeriodoId = periodo.Id, Alcance = AlcanceReporte.Periodo, PlantaId = 1 };
        (await reportes.ObtenerMetadatosAsync(filtro, "coord")).Calculo.Desactualizado.ShouldBeTrue();
        (await calculo.DetectarAfectadosAsync(periodo.Id)).Dias.ShouldContain(d => d.Fecha == Desde && d.TurnoVigente == 2);
        var pedido = new GenerarVersionTareoRequest { PeriodoId = periodo.Id, PlantaId = 1, Motivo = "Traslado confirmado" };
        (await Should.ThrowAsync<ReglaNegocioException>(() =>
            f5.GenerarVersionAsync(pedido, "coord"))).Message.ShouldContain("no está al día");
        await calculo.RecalcularPeriodoAsync(periodo.Id, "prueba");
        (await reportes.ObtenerMetadatosAsync(filtro, "coord")).Calculo.EstaAlDia.ShouldBeTrue();
        (await f5.GenerarVersionAsync(pedido, "coord")).Numero.ShouldBe(2);
        (await f5.VerificarIntegridadAsync(v1.Id)).ShouldBeTrue();
        await Should.ThrowAsync<ReglaNegocioException>(() => new ServicioCuadrillas(contexto, alcance)
            .TrasladarTemporalmenteAsync(Orden(trabajador, destino, origen) with { Desde = fechaExcepcion }, "coord"));
    }

    [Fact]
    public async Task Finita_limita_la_cobertura_y_conserva_la_asignacion_futura_independiente()
    {
        await using var contexto = CrearContexto();
        var (trabajador, origen, destino, _) = await SembrarAsync(contexto, destinoFinito: true);
        var baseOriginal = trabajador.AsignacionesTurno.Single();
        baseOriginal.FechaFin = Hasta;
        await contexto.SaveChangesAsync();
        var futura = new AsignacionTurno { TurnoId = 1, TrabajadorId = trabajador.Id, FechaInicio = Hasta.AddDays(1) };
        contexto.AsignacionesTurno.Add(futura);
        await contexto.SaveChangesAsync();
        var servicio = Servicio(contexto);
        await Should.ThrowAsync<ReglaNegocioException>(() =>
            servicio.TrasladarTemporalmenteAsync(Orden(trabajador, origen, destino) with { Desde = Desde.AddDays(-1) }, "coord"));
        (await contexto.TrasladosTemporalesCuadrilla.CountAsync()).ShouldBe(0);
        var resultado = await servicio.TrasladarTemporalmenteAsync(Orden(trabajador, origen, destino), "coord");
        resultado.AsignacionRetornoId.ShouldBeNull();
        var efectiva = await new ResolvedorProgramacionEfectiva(contexto).ResolverAsync(trabajador.Id, Hasta.AddDays(1), 1);
        efectiva.AsignacionBase!.Id.ShouldBe(futura.Id);
        efectiva.Origen.ShouldBe(OrigenProgramacionEfectiva.TurnoFijo);
    }

    [Fact]
    public async Task Inicio_coincidente_con_la_membresia_se_registra_sin_falsa_invalidacion()
    {
        await using var contexto = CrearContexto();
        var (trabajador, origen, destino, periodo) = await SembrarAsync(contexto);
        var asignacion = trabajador.AsignacionesTurno.Single();
        asignacion.FechaInicio = Desde;
        var tramo = await contexto.TramosRotacion.SingleAsync(t => t.Programacion!.CuadrillaId == destino.Id);
        tramo.TurnoId = 1;
        await contexto.SaveChangesAsync();
        var calculo = Calculo(contexto);
        await calculo.RecalcularPeriodoAsync(periodo.Id, "prueba");

        var resultado = await Servicio(contexto).TrasladarTemporalmenteAsync(Orden(trabajador, origen, destino), "coord");
        resultado.AsignacionDestinoId.ShouldBe(asignacion.Id);
        var evento = await contexto.TrasladosTemporalesCuadrilla.AsNoTracking().SingleAsync();
        evento.CuadrillaOrigenId.ShouldBe(origen.Id);
        evento.InicioOrigen.ShouldBe(Desde);
        resultado.DiasAfectados.ShouldBeEmpty();
        (await calculo.DetectarAfectadosAsync(periodo.Id)).Hay.ShouldBeFalse();
    }

    [Fact]
    public async Task Rechaza_falta_de_autorizacion_planta_ajena_y_cambio_de_vinculo()
    {
        await using var contexto = CrearContexto();
        var (trabajador, origen, destino, _) = await SembrarAsync(contexto);
        var otra = new Cuadrilla { Codigo = "OTRA", Nombre = "Otra", PlantaId = 2 };
        contexto.Cuadrillas.Add(otra);
        await contexto.SaveChangesAsync();
        var orden = Orden(trabajador, origen, destino);
        var limitado = new ServicioCuadrillas(contexto, new SoloPlantaUno());
        await Should.ThrowAsync<ReglaNegocioException>(() => limitado.TrasladarTemporalmenteAsync(orden with { AutorizaTraslado = false }, "coord"));
        await Should.ThrowAsync<RecursoNoEncontradoException>(() => limitado.TrasladarTemporalmenteAsync(orden with { CuadrillaDestinoId = otra.Id }, "coord"));
        await Should.ThrowAsync<ReglaNegocioException>(() => Servicio(contexto).TrasladarTemporalmenteAsync(orden with { CuadrillaDestinoId = otra.Id }, "coord"));
        var vinculo = await contexto.PeriodosLaborales.SingleAsync(p => p.TrabajadorId == trabajador.Id);
        vinculo.FechaCese = Desde.AddDays(1);
        await contexto.SaveChangesAsync();
        await Should.ThrowAsync<ReglaNegocioException>(() => limitado.TrasladarTemporalmenteAsync(orden, "coord"));
        (await contexto.AsignacionesTurno.AsNoTracking().SingleAsync()).CuadrillaId.ShouldBe(origen.Id);
        (await contexto.TrasladosTemporalesCuadrilla.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Retorno_abierto_no_se_reconstruye_por_encima_de_un_traslado_de_planta_futuro()
    {
        await using var contexto = CrearContexto();
        var (trabajador, origen, destino, _) = await SembrarAsync(contexto);
        var vinculo = trabajador.PeriodosLaborales.Single();
        var plantaFutura = new DateOnly(2026, 12, 3);
        vinculo.AsignacionesPlanta.Single().FechaFin = plantaFutura.AddDays(-1);
        await contexto.SaveChangesAsync();
        vinculo.AsignacionesPlanta.Add(new AsignacionPlanta { FechaInicio = plantaFutura, PlantaId = 2 });
        await contexto.SaveChangesAsync();
        var error = await Should.ThrowAsync<ReglaNegocioException>(() =>
            Servicio(contexto).TrasladarTemporalmenteAsync(Orden(trabajador, origen, destino), "coord"));
        error.Message.ShouldContain("El retorno previsto");
        (await contexto.AsignacionesTurno.AsNoTracking().SingleAsync()).FechaFin.ShouldBeNull();
        (await contexto.TrasladosTemporalesCuadrilla.CountAsync()).ShouldBe(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Jornada_nocturna_bloquea_D_mas_uno_cerrado_y_detecta_en_abierto(bool legado)
    {
        await using var contexto = CrearContexto();
        var (trabajador, origen, destino, _) = await SembrarAsync(contexto);
        var noche = new DateOnly(2026, 11, 30);
        var vecino = noche.AddDays(1);
        var diciembre = new Periodo { Codigo = "E2-DIC", Nombre = "Diciembre", FechaInicio = vecino, FechaFin = vecino.AddDays(30) };
        contexto.Add(diciembre);
        await contexto.SaveChangesAsync();
        var periodos = new ServicioPeriodos(contexto);
        await periodos.CerrarAsync(diciembre.Id, "cierre");
        var orden = Orden(trabajador, origen, destino) with { Desde = noche, Hasta = noche };
        var servicio = Servicio(contexto);
        await Should.ThrowAsync<PeriodoCerradoException>(() => servicio.TrasladarTemporalmenteAsync(orden, "coord"));
        (await contexto.TrasladosTemporalesCuadrilla.CountAsync()).ShouldBe(0);
        await periodos.ReabrirAsync(diciembre.Id, "Revisión de traslado", "coord");
        var calculo = Calculo(contexto);
        await calculo.RecalcularPeriodoAsync(diciembre.Id, "prueba");
        if (legado)
        {
            await contexto.TareosDiarios.Where(t => t.Fecha == vecino)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.ContextoProgramacionJson, (string?)null));
        }
        var resultado = await servicio.TrasladarTemporalmenteAsync(orden, "coord");
        resultado.DiasAfectados.ShouldContain(i => i.Fecha == vecino && i.PorContinuidadNocturna);
        var afectados = await calculo.DetectarAfectadosAsync(diciembre.Id);
        afectados.Dias.ShouldHaveSingleItem().Fecha.ShouldBe(vecino);
        afectados.Dias.Single().PorContinuidadNocturna.ShouldBeTrue();
        afectados.VigenciaIndeterminada.ShouldBe(legado);
    }

    [Fact]
    public async Task Cambio_de_entrada_del_primer_dia_protege_la_noche_D_menos_uno()
    {
        await using var contexto = CrearContexto();
        var (trabajador, origen, destino, anterior) = await SembrarAsync(contexto);
        var diciembre = new DateOnly(2026, 12, 1);
        var laborable = await contexto.TramosRotacion.SingleAsync(t =>
            t.Programacion!.CuadrillaId == origen.Id && t.TurnoId == 1);
        laborable.TurnoId = 2;
        (await contexto.TramosRotacion.SingleAsync(t => t.Programacion!.CuadrillaId == destino.Id)).TurnoId = 1;
        contexto.Add(new Periodo { Codigo = "E2-DIC", Nombre = "Diciembre", FechaInicio = diciembre, FechaFin = diciembre.AddDays(30) });
        await contexto.SaveChangesAsync();
        var periodos = new ServicioPeriodos(contexto);
        await periodos.CerrarAsync(anterior.Id, "cierre");
        var servicio = Servicio(contexto);
        var orden = Orden(trabajador, origen, destino) with { Desde = diciembre, Hasta = diciembre };
        await Should.ThrowAsync<PeriodoCerradoException>(() => servicio.TrasladarTemporalmenteAsync(orden, "coord"));
        await periodos.ReabrirAsync(anterior.Id, "Revisión de traslado", "coord");
        var calculo = Calculo(contexto);
        await calculo.RecalcularPeriodoAsync(anterior.Id, "prueba");
        var resultado = await servicio.TrasladarTemporalmenteAsync(orden, "coord");
        resultado.DiasAfectados.ShouldContain(i => i.Fecha == diciembre.AddDays(-1) && i.PorContinuidadNocturna);
        (await calculo.DetectarAfectadosAsync(anterior.Id)).Dias.ShouldHaveSingleItem().Fecha.ShouldBe(diciembre.AddDays(-1));
    }

    [Fact]
    public async Task Falla_final_revierte_membresias_y_la_base_protege_el_tramo_confirmado()
    {
        await using var contexto = CrearContexto();
        var (trabajador, origen, destino, _) = await SembrarAsync(contexto);
        var orden = Orden(trabajador, origen, destino);
        await contexto.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER qa_falla_traslado BEFORE INSERT ON traslado_temporal_cuadrilla
            BEGIN SELECT RAISE(ABORT, 'traslado_temporal_cuadrilla: rollback QA'); END;
            """);
        await Should.ThrowAsync<ReglaNegocioException>(() => Servicio(contexto).TrasladarTemporalmenteAsync(orden, "coord"));
        (await contexto.AsignacionesTurno.AsNoTracking().SingleAsync()).FechaFin.ShouldBeNull();
        await contexto.Database.ExecuteSqlRawAsync("DROP TRIGGER qa_falla_traslado");
        var resultado = await Servicio(contexto).TrasladarTemporalmenteAsync(orden, "coord");
        await Should.ThrowAsync<SqliteException>(() => contexto.AsignacionesTurno.Where(a => a.Id == resultado.AsignacionDestinoId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.FechaFin, Hasta.AddDays(-1))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dos_conexiones_serializan_traslado_y_cierre_o_dos_movimientos(bool cierra)
    {
        await using var contexto = CrearContexto();
        var (trabajador, origen, destino, periodo) = await SembrarAsync(contexto);
        var pausa = new PausaAlGuardar();
        await using var pausado = CrearContexto(pausa);
        var orden = Orden(trabajador, origen, destino);
        var pendiente = Servicio(pausado).TrasladarTemporalmenteAsync(orden, "segunda");
        try
        {
            await pausa.Leyo.Task.WaitAsync(TimeSpan.FromSeconds(15));
            if (cierra)
            {
                await new ServicioPeriodos(contexto).CerrarAsync(periodo.Id, "cierre");
            }
            else
            {
                await Servicio(contexto).TrasladarTemporalmenteAsync(orden, "primera");
            }
        }
        finally
        {
            pausa.Continuar.TrySetResult();
        }
        await Should.ThrowAsync<ReglaNegocioException>(() => pendiente);
        (await contexto.TrasladosTemporalesCuadrilla.CountAsync()).ShouldBe(cierra ? 0 : 1);
        (await contexto.AsignacionesTurno.CountAsync()).ShouldBe(cierra ? 1 : 3);
    }

    private MarcacionDbContext CrearContexto(params IInterceptor[] interceptores) => new(
        new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite($"Data Source={ruta};Pooling=False;Default Timeout=2")
            .AddInterceptors(interceptores).Options);

    private static ServicioCuadrillas Servicio(MarcacionDbContext contexto) => new(contexto, new AlcanceSinRestriccion());

    private static ServicioCalculoTareo Calculo(MarcacionDbContext contexto) =>
        new(contexto, new AlcanceSinRestriccion(), CoberturaDePrueba.TodoCargado(), NullLogger<ServicioCalculoTareo>.Instance);

    private static TrasladarTemporalmenteCuadrillaRequest Orden(Trabajador t, Cuadrilla a, Cuadrilla b) =>
        new(t.Id, a.Id, b.Id, Desde, Hasta, true, "Cobertura de cuadrilla");

    private static async Task<(Trabajador Trabajador, Cuadrilla A, Cuadrilla B, Periodo Periodo)> SembrarAsync(
        MarcacionDbContext contexto, bool destinoFinito = false)
    {
        var origen = new Cuadrilla { Codigo = "E2-A", Nombre = "Origen", PlantaId = 1 };
        var destino = new Cuadrilla { Codigo = "E2-B", Nombre = "Destino", PlantaId = 1 };
        var periodo = new Periodo
        {
            Codigo = "E2-NOV", Nombre = "Noviembre", FechaInicio = new DateOnly(2026, 11, 1),
            FechaFin = new DateOnly(2026, 11, 30)
        };
        var baseA = new ProgramacionCuadrilla
        {
            Cuadrilla = origen, FechaInicio = Inicio, FechaAncla = Inicio,
            Modalidad = ModalidadProgramacionCuadrilla.Automatica,
            Tramos = [new TramoRotacion { Orden = 1, TurnoId = 1, Dias = 6 },
                new TramoRotacion { Orden = 2, Tipo = TipoTramoRotacion.Descanso, Dias = 1 }]
        };
        var anclaB = destinoFinito ? Desde : Desde.AddDays(-3);
        var cicloB = new ProgramacionCuadrilla
        {
            Cuadrilla = destino, FechaInicio = anclaB, FechaAncla = anclaB,
            Modalidad = destinoFinito ? ModalidadProgramacionCuadrilla.Finita : ModalidadProgramacionCuadrilla.Automatica,
            Tramos = [new TramoRotacion { Orden = 1, TurnoId = 2, Dias = destinoFinito ? 5 : 21 }]
        };
        var trabajador = new Trabajador
        {
            TipoDocumentoId = 1, NumeroDocumento = "74000091", ApellidoPaterno = "Traslado", ApellidoMaterno = "E2",
            Nombres = "Prueba", Sexo = Sexo.Femenino, EmpresaId = 1, PlantaId = 1, PuestoId = 1,
            TipoPlanilla = TipoPlanilla.Obrero, FechaIngreso = Inicio,
            AsignacionesTurno = [new AsignacionTurno { Cuadrilla = origen, FechaInicio = Inicio }]
        };
        trabajador.AbrirVinculo("prueba");
        contexto.AddRange(trabajador, baseA, cicloB, periodo);
        await contexto.SaveChangesAsync();
        return (trabajador, origen, destino, periodo);
    }

    private sealed class SoloPlantaUno : IProveedorAlcancePlantas
    {
        public Task<IReadOnlyCollection<long>?> PlantasVisiblesAsync(CancellationToken cancelacion = default) =>
            Task.FromResult<IReadOnlyCollection<long>?>([1]);
    }

    private sealed class PausaAlGuardar : SaveChangesInterceptor
    {
        public TaskCompletionSource Leyo { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continuar { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Leyo.TrySetResult();
            await Continuar.Task.WaitAsync(cancellationToken);
            return result;
        }
    }
}
