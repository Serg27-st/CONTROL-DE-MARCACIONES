using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Personal;
using ControlMarcacion.Application.Personal.Dto;
using ControlMarcacion.Application.Programacion.Dto;
using ControlMarcacion.Application.Solicitudes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Domain.Solicitudes;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Consultas;
using ControlMarcacion.Infrastructure.Persistencia.Repositorios;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using ControlMarcacion.Infrastructure.Programacion;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Programacion;

public sealed class ExcepcionesTurnoB4Tests : IAsyncLifetime
{
    private static readonly DateOnly Dia = new(2026, 7, 20);
    private readonly string ruta = Path.Combine(Path.GetTempPath(), $"excepciones-b4-{Guid.NewGuid():N}.db");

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
    public async Task Aprobacion_persiste_con_trigger_y_recalcula_sin_partir_membresia()
    {
        await using var contexto = CrearContexto();
        var trabajador = TrabajadorNuevo("77341001");
        var cuadrilla = new Cuadrilla { Codigo = "B4", Nombre = "Cuadrilla B4", PlantaId = 1 };
        var membresia = trabajador.AsignacionesTurno.Single();
        membresia.TurnoId = null;
        membresia.Cuadrilla = cuadrilla;
        contexto.Add(new ProgramacionCuadrilla
        {
            Cuadrilla = cuadrilla, FechaInicio = Dia, FechaAncla = Dia,
            Modalidad = ModalidadProgramacionCuadrilla.Automatica,
            Tramos = [new TramoRotacion { Orden = 1, TurnoId = 2, Dias = 6 },
                new TramoRotacion { Orden = 2, Tipo = TipoTramoRotacion.Descanso, Dias = 1 }]
        });
        contexto.Add(trabajador);
        await contexto.SaveChangesAsync();
        var servicio = new ServicioSolicitudes(contexto, new AlcanceSinRestriccion(), Calculo(contexto));
        var id = await SolicitarAsync(servicio, trabajador, Dia.AddDays(1), 1);

        await servicio.ResolverCambioTurnoAsync(id, true, null, "coordinadora");
        contexto.ChangeTracker.Clear();
        var aprobada = await contexto.ExcepcionesTurno.AsNoTracking().SingleAsync(e => e.SolicitudOrigenId == id);
        aprobada.AutorizadoPorUsuario.ShouldBe("coordinadora");
        aprobada.MotivoAutorizacion.ShouldBe("Cobertura puntual");
        var intacta = await contexto.AsignacionesTurno.AsNoTracking().SingleAsync(a => a.TrabajadorId == trabajador.Id);
        intacta.Id.ShouldBe(membresia.Id);
        intacta.CuadrillaId.ShouldBe(cuadrilla.Id);
        intacta.FechaFin.ShouldBeNull();
        var selector = new ResolvedorProgramacionEfectiva(contexto);
        var despues = await selector.ResolverAsync(trabajador.Id, Dia.AddDays(2), 1);
        despues.TurnoId.ShouldBe(2);
        despues.DiaDentroDelTramo.ShouldBe(2);
        (await contexto.TareosDiarios.AsNoTracking().SingleAsync(t => t.TrabajadorId == trabajador.Id)).TurnoId.ShouldBe(1);

        var rechazo = await SolicitarAsync(servicio, trabajador, Dia.AddDays(3), 1);
        await servicio.ResolverCambioTurnoAsync(rechazo, false, "Sin cobertura disponible", "coordinadora");
        (await contexto.SolicitudesCambioTurno.AsNoTracking().SingleAsync(s => s.Id == rechazo))
            .Estado.ShouldBe(EstadoSolicitud.Rechazada);
        (await contexto.ExcepcionesTurno.CountAsync(e => e.TrabajadorId == trabajador.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task Sustitucion_total_exige_version_y_conserva_origen_incluso_si_falla_el_insert()
    {
        await using var contexto = CrearContexto();
        var trabajador = await AgregarTrabajadorAsync(contexto, "77341002");
        var origen = ResolvedorProgramacionEfectivaTests.CrearExcepcion(trabajador, Dia, Dia.AddDays(1), 2);
        contexto.Add(origen);
        await contexto.SaveChangesAsync();
        var servicio = new ServicioSolicitudes(contexto, new AlcanceSinRestriccion());
        var operacion = new SustituirExcepcionTurnoRequest(origen.Id, origen.Version, 1, "Autoriza cobertura definitiva");
        var otroAlcance = new ServicioSolicitudes(contexto, new AlcanceDePrueba());
        (await otroAlcance.ObtenerExcepcionVigenteAsync(trabajador.Id, Dia)).ShouldBeNull();
        await Should.ThrowAsync<RecursoNoEncontradoException>(() => otroAlcance.SustituirExcepcionTurnoAsync(operacion, "coord"));
        await Should.ThrowAsync<ReglaNegocioException>(() =>
            servicio.SustituirExcepcionTurnoAsync(operacion with { Version = 7 }, "coord"));
        await Should.ThrowAsync<ReglaNegocioException>(() =>
            servicio.SustituirExcepcionTurnoAsync(operacion with { Version = null }, "coord"));
        await contexto.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER qa_falla_reemplazo BEFORE INSERT ON excepcion_turno
            WHEN NEW.reemplaza_excepcion_id IS NOT NULL
            BEGIN SELECT RAISE(ABORT, 'rollback de prueba'); END;
            """);
        await Should.ThrowAsync<ReglaNegocioException>(() => servicio.SustituirExcepcionTurnoAsync(operacion, "coord"));
        (await contexto.ExcepcionesTurno.AsNoTracking().SingleAsync(e => e.Id == origen.Id))
            .Estado.ShouldBe(EstadoExcepcionTurno.Autorizada);
        await contexto.Database.ExecuteSqlRawAsync("DROP TRIGGER qa_falla_reemplazo");

        var nuevaId = await servicio.SustituirExcepcionTurnoAsync(operacion, "coord");
        var filas = await contexto.ExcepcionesTurno.AsNoTracking().Where(e => e.TrabajadorId == trabajador.Id).ToListAsync();
        filas.Count.ShouldBe(2);
        var desplazada = filas.Single(e => e.Id == origen.Id);
        desplazada.Estado.ShouldBe(EstadoExcepcionTurno.Sustituida);
        desplazada.Version.ShouldBe(operacion.Version!.Value + 1);
        var nueva = filas.Single(e => e.Id == nuevaId);
        nueva.ReemplazaExcepcionId.ShouldBe(origen.Id);
        nueva.MotivoAutorizacion.ShouldBe(operacion.Motivo);
        nueva.AutorizadoPorUsuario.ShouldBe("coord");
        nueva.FechaInicio.ShouldBe(origen.FechaInicio);
        nueva.FechaFin.ShouldBe(origen.FechaFin);
        (await servicio.ObtenerExcepcionVigenteAsync(trabajador.Id, Dia.AddDays(1)))!.Id.ShouldBe(nuevaId);
        (await contexto.AsignacionesTurno.CountAsync(a => a.TrabajadorId == trabajador.Id)).ShouldBe(1);
        await Should.ThrowAsync<ReglaNegocioException>(() => servicio.SustituirExcepcionTurnoAsync(operacion, "coord"));
    }

    [Fact]
    public async Task Individual_y_masiva_rechazan_conflicto_y_masiva_invalida_huella_sin_aplicar_el_lote()
    {
        await using var contexto = CrearContexto();
        var trabajador = await AgregarTrabajadorAsync(contexto, "77341003");
        var segundo = await AgregarTrabajadorAsync(contexto, "77341004");
        var alcance = new AlcanceSinRestriccion();
        var periodos = new ServicioPeriodos(contexto);
        var masiva = new ServicioProgramacionMasiva(contexto, alcance, periodos);
        // Este caso prueba el conflicto con excepciones de turno, no la conservación por
        // defecto (eso lo cubre ProgramacionMasivaTests): autoriza siempre el reemplazo.
        var solicitud = new SolicitudProgramacionMasiva(
            1, 2, Dia, [trabajador.Id, segundo.Id], AutorizarReemplazo: [trabajador.Id, segundo.Id]);
        var antes = await masiva.PrevisualizarAsync(solicitud);
        antes.Reemplazos.ShouldBe(2);

        var servicio = new ServicioSolicitudes(contexto, alcance);
        var id = await SolicitarAsync(servicio, trabajador, Dia.AddDays(1), 2);
        await servicio.ResolverCambioTurnoAsync(id, true, null, "coord");
        var error = await Should.ThrowAsync<ReglaNegocioException>(() => masiva.ConfirmarAsync(solicitud, antes.Hash, "coord"));
        error.Message.ShouldContain("previsualizar");
        var actual = await masiva.PrevisualizarAsync(solicitud);
        actual.Filas.Single(f => f.TrabajadorId == trabajador.Id).Observacion.ShouldBe(ProteccionExcepcionesTurno.Conflicto);
        var resultado = await masiva.ConfirmarAsync(solicitud, actual.Hash, "coord");
        // trabajador queda bloqueado por el conflicto; segundo, sin conflicto y autorizado, sí se reemplaza.
        resultado.Reemplazados.ShouldBe(1);
        resultado.Bloqueados.ShouldBe(1);

        var individual = new ServicioTrabajadores(new TrabajadorRepository(contexto),
            new ConsultaTrabajadores(contexto, alcance), new ConsultaCatalogos(contexto, alcance), alcance,
            new ServicioMarcadores(contexto), periodos);
        var cambio = new GuardarTrabajadorRequest
        {
            Id = trabajador.Id, TipoDocumentoId = trabajador.TipoDocumentoId, NumeroDocumento = trabajador.NumeroDocumento,
            ApellidoPaterno = trabajador.ApellidoPaterno, ApellidoMaterno = trabajador.ApellidoMaterno,
            Nombres = trabajador.Nombres, Sexo = trabajador.Sexo, EmpresaId = trabajador.EmpresaId, PlantaId = 1,
            PuestoId = trabajador.PuestoId, TipoPlanilla = trabajador.TipoPlanilla, FechaIngreso = trabajador.FechaIngreso,
            TurnoId = 2, TurnoVigenteDesde = Dia
        };
        (await Should.ThrowAsync<ReglaNegocioException>(() => individual.ActualizarAsync(cambio, "coord")))
            .Message.ShouldBe(ProteccionExcepcionesTurno.Conflicto);
        // trabajador (con el conflicto) nunca se tocó; segundo (sin conflicto, autorizado) sí se reemplazó.
        (await contexto.AsignacionesTurno.AsNoTracking().SingleAsync(a => a.TrabajadorId == trabajador.Id))
            .TurnoId.ShouldBe(1);
        (await contexto.AsignacionesTurno.AsNoTracking().SingleAsync(a => a.TrabajadorId == segundo.Id && a.FechaFin == null))
            .TurnoId.ShouldBe(2);

        var sinConflicto = solicitud with { FechaEfectiva = Dia.AddDays(2) };
        var vistaPermitida = await masiva.PrevisualizarAsync(sinConflicto);
        var resultadoFinal = await masiva.ConfirmarAsync(sinConflicto, vistaPermitida.Hash, "coord");
        // trabajador (turno 1 todavía) pasa a turno 2 desde el día 2; segundo ya estaba en turno 2: sin cambio.
        resultadoFinal.Reemplazados.ShouldBe(1);
        resultadoFinal.SinCambio.ShouldBe(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Aprobacion_nocturna_bloquea_vecino_cerrado_y_detecta_vecino_abierto(bool legado)
    {
        await using var contexto = CrearContexto();
        var trabajador = await AgregarTrabajadorAsync(contexto, "77341005");
        var viernes = new DateOnly(2026, 7, 31);
        var sabado = viernes.AddDays(1);
        var agosto = new Periodo { Codigo = "B4-AGO", Nombre = "Agosto B4", FechaInicio = sabado, FechaFin = sabado.AddDays(30) };
        contexto.Add(agosto);
        await contexto.SaveChangesAsync();
        var guardia = new ServicioPeriodos(contexto);
        await guardia.CerrarAsync(agosto.Id, "cierre");
        var servicio = new ServicioSolicitudes(contexto, new AlcanceSinRestriccion(), Calculo(contexto));
        var id = await SolicitarAsync(servicio, trabajador, viernes, 2);
        await Should.ThrowAsync<PeriodoCerradoException>(() => servicio.ResolverCambioTurnoAsync(id, true, null, "coord"));
        (await contexto.SolicitudesCambioTurno.AsNoTracking().SingleAsync(s => s.Id == id)).Estado.ShouldBe(EstadoSolicitud.Pendiente);
        (await contexto.ExcepcionesTurno.CountAsync(e => e.TrabajadorId == trabajador.Id)).ShouldBe(0);

        await guardia.ReabrirAsync(agosto.Id, "Revisión B4", "coord");
        var lote = await new ResolvedorProgramacionEfectiva(contexto)
            .CargarAsync([trabajador.Id], viernes, sabado.AddDays(1), CancellationToken.None);
        var capturado = ProteccionExcepcionesTurno.Capturar(lote, trabajador.Id, sabado, []);
        contexto.Add(new TareoDiario
        {
            TrabajadorId = trabajador.Id, PeriodoId = agosto.Id, Fecha = sabado, TurnoId = 1,
            Estado = EstadoTareo.Puntual, CalculadoEn = DateTime.Now.AddHours(-1),
            ContextoProgramacionJson = legado ? null : capturado.Serializar()
        });
        await contexto.SaveChangesAsync();
        await servicio.ResolverCambioTurnoAsync(id, true, null, "coord");
        var afectados = await Calculo(contexto).DetectarAfectadosAsync(agosto.Id);
        afectados.Dias.Single().PorContinuidadNocturna.ShouldBeTrue();
        afectados.Dias.Single().Fecha.ShouldBe(sabado);
        afectados.VigenciaIndeterminada.ShouldBe(legado);
        var f5 = new ServicioVersionesTareo(contexto, new AlcanceSinRestriccion());
        var bloqueo = await Should.ThrowAsync<ReglaNegocioException>(() => f5.GenerarVersionAsync(
            new GenerarVersionTareoRequest { PlantaId = 1, PeriodoId = agosto.Id, Motivo = "Verificación B4" }, "coord"));
        bloqueo.Message.ShouldContain("no está al día");
    }

    [Fact]
    public async Task Planificadores_no_cambian_la_continuidad_de_una_excepcion_cerrada()
    {
        await using var contexto = CrearContexto();
        var trabajador = await AgregarTrabajadorAsync(contexto, "77341007");
        var viernes = new DateOnly(2026, 7, 31);
        var sabado = viernes.AddDays(1);
        contexto.Add(ResolvedorProgramacionEfectivaTests.CrearExcepcion(trabajador, viernes, viernes, 2));
        await contexto.SaveChangesAsync();
        var julio = await contexto.Periodos.AsNoTracking().SingleAsync(p => p.FechaFin == viernes);
        var periodos = new ServicioPeriodos(contexto);
        await periodos.CerrarAsync(julio.Id, "cierre");
        var alcance = new AlcanceSinRestriccion();
        var masiva = new ServicioProgramacionMasiva(contexto, alcance, periodos);
        var solicitud = new SolicitudProgramacionMasiva(1, 2, sabado, [trabajador.Id]);
        var vista = await masiva.PrevisualizarAsync(solicitud);
        await Should.ThrowAsync<PeriodoCerradoException>(() => masiva.ConfirmarAsync(solicitud, vista.Hash, "coord"));

        var individual = new ServicioTrabajadores(new TrabajadorRepository(contexto), new ConsultaTrabajadores(contexto, alcance),
            new ConsultaCatalogos(contexto, alcance), alcance, new ServicioMarcadores(contexto), periodos);
        await Should.ThrowAsync<PeriodoCerradoException>(() => individual.ActualizarAsync(new GuardarTrabajadorRequest
        {
            Id = trabajador.Id, TipoDocumentoId = trabajador.TipoDocumentoId, NumeroDocumento = trabajador.NumeroDocumento,
            ApellidoPaterno = trabajador.ApellidoPaterno, ApellidoMaterno = trabajador.ApellidoMaterno,
            Nombres = trabajador.Nombres, Sexo = trabajador.Sexo, EmpresaId = trabajador.EmpresaId, PlantaId = 1,
            PuestoId = trabajador.PuestoId, TipoPlanilla = trabajador.TipoPlanilla, FechaIngreso = trabajador.FechaIngreso,
            TurnoId = 2, TurnoVigenteDesde = sabado
        }, "coord"));
        (await contexto.AsignacionesTurno.AsNoTracking().SingleAsync(a => a.TrabajadorId == trabajador.Id)).TurnoId.ShouldBe(1);
    }

    [Fact]
    public async Task Dos_coordinadores_no_pueden_sustituir_la_misma_version()
    {
        await using var contexto = CrearContexto();
        var trabajador = await AgregarTrabajadorAsync(contexto, "77341008");
        var origen = ResolvedorProgramacionEfectivaTests.CrearExcepcion(trabajador, Dia, Dia, 2);
        contexto.Add(origen);
        await contexto.SaveChangesAsync();
        var solicitud = new SustituirExcepcionTurnoRequest(origen.Id, origen.Version, 1, "Autorización concurrente");
        var pausa = new PausaAntesDeGuardar();
        await using var otro = CrearContexto(pausa);
        var alcance = new AlcanceSinRestriccion();
        var segunda = new ServicioSolicitudes(otro, alcance).SustituirExcepcionTurnoAsync(solicitud, "segundo");
        long ganadora;
        try
        {
            await pausa.Leyo.Task.WaitAsync(TimeSpan.FromSeconds(15));
            ganadora = await new ServicioSolicitudes(contexto, alcance).SustituirExcepcionTurnoAsync(solicitud, "primero");
        }
        finally
        {
            pausa.Continuar.TrySetResult();
        }
        await Should.ThrowAsync<ReglaNegocioException>(() => segunda);
        (await contexto.ExcepcionesTurno.AsNoTracking().SingleAsync(e => e.Estado == EstadoExcepcionTurno.Autorizada))
            .Id.ShouldBe(ganadora);
        (await contexto.ExcepcionesTurno.CountAsync(e => e.TrabajadorId == trabajador.Id)).ShouldBe(2);
    }

    [Fact]
    public async Task Cierre_concurrente_gana_a_la_aprobacion_sin_dejar_solicitud_resuelta()
    {
        await using var contexto = CrearContexto();
        var trabajador = await AgregarTrabajadorAsync(contexto, "77341006");
        var periodo = await contexto.Periodos.AsNoTracking().SingleAsync(p => p.FechaInicio <= Dia && p.FechaFin >= Dia);
        var id = await SolicitarAsync(new ServicioSolicitudes(contexto, new AlcanceSinRestriccion()), trabajador, Dia, 2);
        var pausa = new PausaAntesDeGuardar();
        await using var otro = CrearContexto(pausa);
        var aprobacion = new ServicioSolicitudes(otro, new AlcanceSinRestriccion()).ResolverCambioTurnoAsync(id, true, null, "coord");
        try
        {
            await pausa.Leyo.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await new ServicioPeriodos(contexto).CerrarAsync(periodo.Id, "cierre");
        }
        finally
        {
            pausa.Continuar.TrySetResult();
        }
        await Should.ThrowAsync<ReglaNegocioException>(() => aprobacion);
        (await contexto.SolicitudesCambioTurno.AsNoTracking().SingleAsync(s => s.Id == id)).Estado.ShouldBe(EstadoSolicitud.Pendiente);
        (await contexto.ExcepcionesTurno.CountAsync()).ShouldBe(0);
    }

    private MarcacionDbContext CrearContexto(params IInterceptor[] interceptores) => new(
        new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite($"Data Source={ruta};Pooling=False;Default Timeout=2")
            .AddInterceptors(interceptores).Options);

    private static ServicioCalculoTareo Calculo(MarcacionDbContext contexto) =>
        new(contexto, new AlcanceSinRestriccion(), CoberturaDePrueba.TodoCargado(), NullLogger<ServicioCalculoTareo>.Instance);

    private static Task<long> SolicitarAsync(ServicioSolicitudes servicio, Trabajador trabajador, DateOnly fecha, long turnoId) =>
        servicio.GuardarCambioTurnoAsync(new GuardarCambioTurnoRequest
        {
            TrabajadorId = trabajador.Id, FechaEfectiva = fecha, TurnoId = turnoId, Motivo = "Cobertura puntual"
        }, "solicitante");

    private static async Task<Trabajador> AgregarTrabajadorAsync(MarcacionDbContext contexto, string documento)
    {
        var trabajador = TrabajadorNuevo(documento);
        contexto.Add(trabajador);
        await contexto.SaveChangesAsync();
        return trabajador;
    }

    private static Trabajador TrabajadorNuevo(string documento)
    {
        var trabajador = new Trabajador
        {
            TipoDocumentoId = 1, NumeroDocumento = documento, ApellidoPaterno = "Prueba", ApellidoMaterno = "B4",
            Nombres = documento, Sexo = Sexo.Femenino, EmpresaId = 1, PlantaId = 1, PuestoId = 1,
            TipoPlanilla = TipoPlanilla.Obrero, FechaIngreso = Dia,
            AsignacionesTurno = [new AsignacionTurno { TurnoId = 1, FechaInicio = Dia }]
        };
        trabajador.AbrirVinculo("prueba");
        return trabajador;
    }

    private sealed class AlcanceDePrueba : IProveedorAlcancePlantas
    {
        public Task<IReadOnlyCollection<long>?> PlantasVisiblesAsync(CancellationToken cancelacion = default) =>
            Task.FromResult<IReadOnlyCollection<long>?>([2]);
    }

    private sealed class PausaAntesDeGuardar : SaveChangesInterceptor
    {
        public TaskCompletionSource Leyo { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continuar { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Leyo.TrySetResult();
            await Continuar.Task.WaitAsync(cancellationToken);
            return result;
        }
    }
}
