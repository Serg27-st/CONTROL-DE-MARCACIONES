using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Programacion.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Domain.Solicitudes;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Programacion;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Programacion;

public sealed class ProgramacionMasivaTests : IDisposable
{
    private static readonly DateOnly FechaBase = new(2026, 8, 1);
    private readonly SqliteConnection _conexion = new("DataSource=:memory:");
    private readonly MarcacionDbContext _contexto;
    private readonly IProveedorAlcancePlantas _alcance = new AlcanceSinRestriccion();
    private readonly Application.Catalogos.IServicioPeriodos _periodos;
    private readonly long _turnoIdDiu;
    private readonly long _turnoIdNoc;

    public ProgramacionMasivaTests()
    {
        _conexion.Open();
        _contexto = new MarcacionDbContext(new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseSqlite(_conexion).Options);
        _contexto.Database.EnsureCreated();

        _turnoIdDiu = _contexto.Turnos.First(t => t.Codigo == "DIU").Id;
        _turnoIdNoc = _contexto.Turnos.First(t => t.Codigo == "NOC").Id;

        _periodos = Substitute.For<Application.Catalogos.IServicioPeriodos>();
        _periodos.ListarAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PeriodoListaDto>>([]));
    }

    public void Dispose()
    {
        _contexto.Dispose();
        _conexion.Dispose();
    }

    private ServicioProgramacionMasiva CrearServicio(IProveedorAlcancePlantas? alcance = null) =>
        new(_contexto, alcance ?? _alcance, _periodos);

    // ─────────────── Helpers ───────────────

    private static async Task<string> ObtenerHashAsync(ServicioProgramacionMasiva svc, SolicitudProgramacionMasiva sol) =>
        (await svc.PrevisualizarAsync(sol)).Hash;

    private async Task<Trabajador> CrearTrabajadorAsync(
        string documento,
        long? turnoId = null,
        long? cuadrillaId = null,
        DateOnly? fechaInicio = null,
        DateOnly? fechaCese = null)
    {
        var t = new Trabajador
        {
            TipoDocumentoId = 1,
            NumeroDocumento = documento,
            ApellidoPaterno = "PM",
            ApellidoMaterno = $"TEST{documento}",
            Nombres = "MASIVO",
            Sexo = Sexo.Masculino,
            EmpresaId = 2,
            TipoPlanilla = TipoPlanilla.Obrero,
            PlantaId = 3,
            PuestoId = 1,
            FechaIngreso = fechaInicio ?? new DateOnly(2020, 1, 1),
            FechaCese = fechaCese
        };

        if (turnoId is not null || cuadrillaId is not null)
        {
            t.AsignacionesTurno.Add(new AsignacionTurno
            {
                TurnoId = turnoId,
                CuadrillaId = cuadrillaId,
                FechaInicio = fechaInicio ?? new DateOnly(2020, 1, 1)
            });
        }

        t.AbrirVinculo("test");
        _contexto.Trabajadores.Add(t);
        await _contexto.SaveChangesAsync();
        return t;
    }

    private static SolicitudProgramacionMasiva Solicitud(long turnoId, DateOnly fecha, params long[] ids) =>
        new(PlantaId: 3, TurnoId: turnoId, FechaEfectiva: fecha, TrabajadorIds: ids);

    // ═══════════════ PREVISUALIZACIÓN (PREV_01 a PREV_06) ═══════════════

    [Fact]
    public async Task PREV_01_trabajador_sin_turno_muestra_nuevo_primera_asignacion()
    {
        var t = await CrearTrabajadorAsync("70000001");
        var svc = CrearServicio();

        var prev = await svc.PrevisualizarAsync(Solicitud(_turnoIdDiu, FechaBase, t.Id));

        prev.Nuevos.ShouldBe(1);
        prev.Filas.ShouldHaveSingleItem();
        var fila = prev.Filas[0];
        fila.Estado.ShouldBe(EstadoFilaProgramacionMasiva.Nuevo);
        fila.RequiereAutorizacion.ShouldBeFalse();
        fila.Observacion.ShouldNotBeNull();
        fila.Observacion.ShouldContain("Primera asignación");
    }

    [Fact]
    public async Task PREV_02_trabajador_con_mismo_turno_muestra_sin_cambio()
    {
        var t = await CrearTrabajadorAsync("70000002", turnoId: _turnoIdDiu);
        var svc = CrearServicio();

        var prev = await svc.PrevisualizarAsync(Solicitud(_turnoIdDiu, FechaBase, t.Id));

        prev.SinCambio.ShouldBe(1);
        prev.Nuevos.ShouldBe(0);
        prev.Filas[0].Estado.ShouldBe(EstadoFilaProgramacionMasiva.SinCambio);
    }

    [Fact]
    public async Task PREV_03_trabajador_con_turno_distinto_se_conserva_por_defecto()
    {
        var t = await CrearTrabajadorAsync("70000003", turnoId: _turnoIdDiu);
        var svc = CrearServicio();

        var prev = await svc.PrevisualizarAsync(Solicitud(_turnoIdNoc, FechaBase, t.Id));

        prev.Conservados.ShouldBe(1);
        prev.Nuevos.ShouldBe(0);
        prev.Filas[0].Estado.ShouldBe(EstadoFilaProgramacionMasiva.Conservado);
        prev.Filas[0].RequiereAutorizacion.ShouldBeTrue();
        prev.Filas[0].TurnoActual.ShouldNotBeNull();
    }

    [Fact]
    public async Task PREV_03B_trabajador_con_turno_distinto_y_autorizacion_muestra_reemplazo()
    {
        var t = await CrearTrabajadorAsync("70000031", turnoId: _turnoIdDiu);
        var svc = CrearServicio();

        var prev = await svc.PrevisualizarAsync(
            new SolicitudProgramacionMasiva(3, _turnoIdNoc, FechaBase, [t.Id], AutorizarReemplazo: [t.Id]));

        prev.Reemplazos.ShouldBe(1);
        prev.Conservados.ShouldBe(0);
        prev.Filas[0].Estado.ShouldBe(EstadoFilaProgramacionMasiva.Reemplazo);
        prev.Filas[0].RequiereAutorizacion.ShouldBeTrue();
    }

    [Fact]
    public async Task PREV_04_trabajador_cesado_muestra_sin_cambio()
    {
        var t = await CrearTrabajadorAsync("70000004", turnoId: _turnoIdDiu, fechaCese: FechaBase.AddDays(-10));
        var svc = CrearServicio();

        var prev = await svc.PrevisualizarAsync(Solicitud(_turnoIdNoc, FechaBase, t.Id));

        prev.SinCambio.ShouldBe(1);
        prev.Filas[0].Estado.ShouldBe(EstadoFilaProgramacionMasiva.SinCambio);
        prev.Filas[0].Observacion.ShouldNotBeNull();
        prev.Filas[0].Observacion!.ShouldContain("Cesado");
    }

    [Fact]
    public async Task PREV_05_trabajador_con_cuadrilla_se_conserva_por_defecto()
    {
        var cuadrilla = new Cuadrilla
        {
            Codigo = "CUA-T",
            Nombre = "CUADRILLA TEST",
            PlantaId = 3,
            Activo = true
        };
        _contexto.Cuadrillas.Add(cuadrilla);
        await _contexto.SaveChangesAsync();

        var t = await CrearTrabajadorAsync("70000005", cuadrillaId: cuadrilla.Id);
        var svc = CrearServicio();

        var prev = await svc.PrevisualizarAsync(Solicitud(_turnoIdDiu, FechaBase, t.Id));

        prev.Conservados.ShouldBe(1);
        prev.Filas[0].Estado.ShouldBe(EstadoFilaProgramacionMasiva.Conservado);
        prev.Filas[0].CuadrillaActual.ShouldNotBeNull();
    }

    [Fact]
    public async Task PREV_06_hash_es_deterministico()
    {
        var t1 = await CrearTrabajadorAsync("70000061");
        var t2 = await CrearTrabajadorAsync("70000062");

        var sol = Solicitud(_turnoIdDiu, FechaBase, t1.Id, t2.Id);
        var hash1 = ServicioProgramacionMasiva.CalcularHash(sol);
        var hash2 = ServicioProgramacionMasiva.CalcularHash(sol);
        hash1.ShouldBe(hash2);

        var solInvertida = Solicitud(_turnoIdDiu, FechaBase, t2.Id, t1.Id);
        var hashInv = ServicioProgramacionMasiva.CalcularHash(solInvertida);
        hashInv.ShouldBe(hash1);
    }

    [Fact]
    public async Task B5_rechaza_previsualizacion_del_formato_anterior_y_admite_regenerarla()
    {
        var trabajador = await CrearTrabajadorAsync("70000063", turnoId: _turnoIdDiu);
        // DIU -> NOC con una asignación abierta previa es "programación diferente": autorizar
        // el reemplazo para que la regeneración del hash sea lo único bajo prueba aquí.
        var solicitud = new SolicitudProgramacionMasiva(
            3, _turnoIdNoc, FechaBase, [trabajador.Id], AutorizarReemplazo: [trabajador.Id]);
        var huellaAnterior = ServicioProgramacionMasiva.CalcularHashCompleto(solicitud, [trabajador]);
        var servicio = CrearServicio();
        var original = trabajador.AsignacionesTurno.Single().Id;

        var rechazo = await Should.ThrowAsync<ReglaNegocioException>(() =>
            servicio.ConfirmarAsync(solicitud, huellaAnterior, "coord"));
        rechazo.Message.ShouldContain("Vuelva a previsualizar");
        var intacta = await _contexto.AsignacionesTurno.AsNoTracking().SingleAsync(a => a.TrabajadorId == trabajador.Id);
        intacta.Id.ShouldBe(original);
        intacta.FechaFin.ShouldBeNull();
        intacta.TurnoId.ShouldBe(_turnoIdDiu);

        var vigente = await servicio.PrevisualizarAsync(solicitud);
        vigente.Hash.ShouldNotBe(huellaAnterior);
        (await servicio.ConfirmarAsync(solicitud, vigente.Hash, "coord")).Reemplazados.ShouldBe(1);
    }

    // ═══════════════ CONFIRMACIÓN (CONF_01 a CONF_06) ═══════════════

    [Fact]
    public async Task CONF_01_asigna_turno_a_varios_trabajadores()
    {
        var t1 = await CrearTrabajadorAsync("70000101", turnoId: _turnoIdDiu);
        var t2 = await CrearTrabajadorAsync("70000102", turnoId: _turnoIdDiu);
        // Los dos ya están en DIU: pasarlos a NOC es "programación diferente" y exige autorizar
        // el reemplazo de cada uno; sin eso se conservarían.
        var sol = new SolicitudProgramacionMasiva(
            3, _turnoIdNoc, FechaBase, [t1.Id, t2.Id], AutorizarReemplazo: [t1.Id, t2.Id]);
        var svc = CrearServicio();
        var hash = await ObtenerHashAsync(svc, sol);

        var res = await svc.ConfirmarAsync(sol, hash, "coord", CancellationToken.None);

        res.Reemplazados.ShouldBe(2);
        res.Bloqueados.ShouldBe(0);

        var a1 = await _contexto.AsignacionesTurno.AsNoTracking()
            .Where(a => a.TrabajadorId == t1.Id && a.FechaFin == null).SingleAsync();
        a1.TurnoId.ShouldBe(_turnoIdNoc);
        a1.CuadrillaId.ShouldBeNull();
    }

    [Fact]
    public async Task CONF_02_hash_distinto_rechaza_confirmacion()
    {
        var t = await CrearTrabajadorAsync("70000201", turnoId: _turnoIdDiu);
        var sol = Solicitud(_turnoIdNoc, FechaBase, t.Id);
        var svc = CrearServicio();

        var ex = await Should.ThrowAsync<ReglaNegocioException>(
            () => svc.ConfirmarAsync(sol, "hash-falso", "coord", CancellationToken.None));

        ex.Message.ShouldContain("previsualización");
    }

    [Fact]
    public async Task CONF_03_mismo_turno_no_genera_cambio()
    {
        var t = await CrearTrabajadorAsync("70000301", turnoId: _turnoIdDiu);
        var sol = Solicitud(_turnoIdDiu, FechaBase, t.Id);
        var svc = CrearServicio();
        var hash = await ObtenerHashAsync(svc, sol);

        var res = await svc.ConfirmarAsync(sol, hash, "coord", CancellationToken.None);

        res.SinCambio.ShouldBe(1);
        res.Programados.ShouldBe(0);
    }

    [Fact]
    public async Task CONF_04_periodo_cerrado_rechaza_confirmacion()
    {
        var t = await CrearTrabajadorAsync("70000401", turnoId: _turnoIdDiu);
        var sol = Solicitud(_turnoIdNoc, FechaBase, t.Id);
        var svc = CrearServicio();
        var hash = await ObtenerHashAsync(svc, sol);

        _periodos.ListarAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PeriodoListaDto>>(
            [
                new PeriodoListaDto(1, "JUL-2026", "Julio 2026",
                    new DateOnly(2026, 7, 1), new DateOnly(2026, 8, 15),
                    EstadoPeriodo.Cerrado, DateTime.Now, "admin", null, null, null, true, 0)
            ]));

        var svc2 = CrearServicio();

        var ex = await Should.ThrowAsync<ReglaNegocioException>(
            () => svc2.ConfirmarAsync(sol, hash, "coord", CancellationToken.None));

        ex.Message.ShouldContain("cerrado");
    }

    [Fact]
    public async Task CONF_05_trabajador_de_otra_planta_rechaza()
    {
        var t = await CrearTrabajadorAsync("70000501", turnoId: _turnoIdDiu);
        var sol = new SolicitudProgramacionMasiva(
            PlantaId: 999, TurnoId: _turnoIdNoc, FechaEfectiva: FechaBase, TrabajadorIds: [t.Id]);
        var svc = CrearServicio();

        var ex = await Should.ThrowAsync<ReglaNegocioException>(
            () => svc.ConfirmarAsync(sol, "irrelevante", "coord", CancellationToken.None));

        ex.Message.ShouldContain("unidad");
    }

    [Fact]
    public async Task CONF_06_alcance_sin_acceso_a_planta_rechaza()
    {
        var t = await CrearTrabajadorAsync("70000601", turnoId: _turnoIdDiu);
        var sol = Solicitud(_turnoIdNoc, FechaBase, t.Id);
        var svc = CrearServicio(alcance: new AlcanceDePlantas(999));

        var ex = await Should.ThrowAsync<ReglaNegocioException>(
            () => svc.ConfirmarAsync(sol, "irrelevante", "coord", CancellationToken.None));

        ex.Message.ShouldContain("acceso");
    }

    // ═══════════════ REEMPLAZO INDIVIDUAL (CONF_07 a CONF_12) ═══════════════

    [Fact]
    public async Task CONF_07_sin_programacion_previa_se_programa_sin_autorizar()
    {
        var t = await CrearTrabajadorAsync("70000701A");
        var sol = Solicitud(_turnoIdDiu, FechaBase, t.Id);
        var svc = CrearServicio();
        var hash = await ObtenerHashAsync(svc, sol);

        var res = await svc.ConfirmarAsync(sol, hash, "coord", CancellationToken.None);

        res.Programados.ShouldBe(1);
        res.Reemplazados.ShouldBe(0);
        res.Conservados.ShouldBe(0);
        (await _contexto.AsignacionesTurno.AsNoTracking().SingleAsync(a => a.TrabajadorId == t.Id)).TurnoId
            .ShouldBe(_turnoIdDiu);
    }

    [Fact]
    public async Task CONF_08_programacion_identica_no_necesita_autorizacion()
    {
        var t = await CrearTrabajadorAsync("70000702A", turnoId: _turnoIdDiu);
        var sol = Solicitud(_turnoIdDiu, FechaBase, t.Id);
        var svc = CrearServicio();
        var hash = await ObtenerHashAsync(svc, sol);

        var res = await svc.ConfirmarAsync(sol, hash, "coord", CancellationToken.None);

        res.SinCambio.ShouldBe(1);
        res.Programados.ShouldBe(0);
        res.Conservados.ShouldBe(0);
        res.Reemplazados.ShouldBe(0);
    }

    [Fact]
    public async Task CONF_09_programacion_diferente_sin_autorizacion_se_conserva_integra()
    {
        var t = await CrearTrabajadorAsync("70000703A", turnoId: _turnoIdDiu);
        var sol = Solicitud(_turnoIdNoc, FechaBase, t.Id); // sin AutorizarReemplazo
        var svc = CrearServicio();
        var hash = await ObtenerHashAsync(svc, sol);

        var res = await svc.ConfirmarAsync(sol, hash, "coord", CancellationToken.None);

        res.Conservados.ShouldBe(1);
        res.Programados.ShouldBe(0);
        res.Reemplazados.ShouldBe(0);
        res.Bloqueados.ShouldBe(0);

        var intacta = await _contexto.AsignacionesTurno.AsNoTracking()
            .SingleAsync(a => a.TrabajadorId == t.Id);
        intacta.TurnoId.ShouldBe(_turnoIdDiu);
        intacta.FechaFin.ShouldBeNull();
    }

    [Fact]
    public async Task CONF_10_programacion_diferente_autorizada_se_reemplaza()
    {
        var t = await CrearTrabajadorAsync("70000704A", turnoId: _turnoIdDiu);
        var sol = new SolicitudProgramacionMasiva(3, _turnoIdNoc, FechaBase, [t.Id], AutorizarReemplazo: [t.Id]);
        var svc = CrearServicio();
        var hash = await ObtenerHashAsync(svc, sol);

        var res = await svc.ConfirmarAsync(sol, hash, "coord", CancellationToken.None);

        res.Reemplazados.ShouldBe(1);
        res.Conservados.ShouldBe(0);

        var reemplazada = await _contexto.AsignacionesTurno.AsNoTracking()
            .SingleAsync(a => a.TrabajadorId == t.Id && a.FechaFin == null);
        reemplazada.TurnoId.ShouldBe(_turnoIdNoc);
    }

    [Fact]
    public async Task CONF_11_varios_trabajadores_con_decisiones_distintas()
    {
        var tNuevo = await CrearTrabajadorAsync("70000711A");
        var tIdentico = await CrearTrabajadorAsync("70000712A", turnoId: _turnoIdNoc);
        var tConservado = await CrearTrabajadorAsync("70000713A", turnoId: _turnoIdDiu);
        var tReemplazado = await CrearTrabajadorAsync("70000714A", turnoId: _turnoIdDiu);
        // Conflicto irresoluble de la misma unidad: una excepción de turno vigente (igual que
        // MOT_04), que ninguna autorización de reemplazo puede resolver.
        var tBloqueado = await CrearTrabajadorAsync("70000715A", turnoId: _turnoIdDiu);
        _contexto.ExcepcionesTurno.Add(new ExcepcionTurno
        {
            TrabajadorId = tBloqueado.Id,
            PeriodoLaboralId = tBloqueado.PeriodosLaborales.Single().Id,
            PlantaId = 3,
            TurnoId = _turnoIdDiu,
            FechaInicio = FechaBase,
            FechaFin = FechaBase.AddDays(10),
            AutorizadoPorUsuario = "coordinador",
            AutorizadoEn = DateTime.Now,
            MotivoAutorizacion = "Prueba de decisiones distintas"
        });
        await _contexto.SaveChangesAsync();

        // Un solo turno de destino (NOC) para todo el lote: tIdentico ya está en NOC.
        var ids = new[] { tNuevo.Id, tIdentico.Id, tConservado.Id, tReemplazado.Id, tBloqueado.Id };
        var sol = new SolicitudProgramacionMasiva(3, _turnoIdNoc, FechaBase, ids, AutorizarReemplazo: [tReemplazado.Id]);
        var svc = CrearServicio();
        var hash = await ObtenerHashAsync(svc, sol);

        var res = await svc.ConfirmarAsync(sol, hash, "coord", CancellationToken.None);

        res.Programados.ShouldBe(1, "tNuevo: sin programación previa");
        res.SinCambio.ShouldBe(1, "tIdentico: ya está en el turno pedido");
        res.Reemplazados.ShouldBe(1, "tReemplazado: diferente y autorizado");
        res.Conservados.ShouldBe(1, "tConservado: diferente y NO autorizado");
        res.Bloqueados.ShouldBe(1, "tBloqueado: conflicto irresoluble (otra unidad)");

        (await _contexto.AsignacionesTurno.AsNoTracking().SingleAsync(a => a.TrabajadorId == tNuevo.Id)).TurnoId
            .ShouldBe(_turnoIdNoc);
        (await _contexto.AsignacionesTurno.AsNoTracking()
                .SingleAsync(a => a.TrabajadorId == tReemplazado.Id && a.FechaFin == null)).TurnoId
            .ShouldBe(_turnoIdNoc);
        (await _contexto.AsignacionesTurno.AsNoTracking()
                .SingleAsync(a => a.TrabajadorId == tConservado.Id && a.FechaFin == null)).TurnoId
            .ShouldBe(_turnoIdDiu, "se conservó íntegra, sin autorización");
        (await _contexto.AsignacionesTurno.AsNoTracking()
                .SingleAsync(a => a.TrabajadorId == tBloqueado.Id)).TurnoId
            .ShouldBe(_turnoIdDiu, "bloqueado: no se tocó");
    }

    [Fact]
    public async Task CONF_12_autorizacion_agregada_despues_de_previsualizar_se_rechaza()
    {
        var t = await CrearTrabajadorAsync("70000716A", turnoId: _turnoIdDiu);
        var sinAutorizar = Solicitud(_turnoIdNoc, FechaBase, t.Id);
        var svc = CrearServicio();
        var huellaSinAutorizar = (await svc.PrevisualizarAsync(sinAutorizar)).Hash;

        // El formulario llega manipulado: la misma huella mostrada, pero con el id agregado a
        // la autorización sin haber vuelto a previsualizar con ella.
        var conAutorizacionAgregada = new SolicitudProgramacionMasiva(
            3, _turnoIdNoc, FechaBase, [t.Id], AutorizarReemplazo: [t.Id]);

        var ex = await Should.ThrowAsync<ReglaNegocioException>(
            () => svc.ConfirmarAsync(conAutorizacionAgregada, huellaSinAutorizar, "coord", CancellationToken.None));
        ex.Message.ShouldContain("previsualización");

        var intacta = await _contexto.AsignacionesTurno.AsNoTracking().SingleAsync(a => a.TrabajadorId == t.Id);
        intacta.TurnoId.ShouldBe(_turnoIdDiu);
        intacta.FechaFin.ShouldBeNull();
    }

    [Fact]
    public async Task CONF_13_error_global_revierte_todo_aunque_algunos_fueran_validos()
    {
        var tNuevo = await CrearTrabajadorAsync("70000717A");
        var tReemplazo = await CrearTrabajadorAsync("70000718A", turnoId: _turnoIdDiu);
        var sol = new SolicitudProgramacionMasiva(
            3, _turnoIdNoc, FechaBase, [tNuevo.Id, tReemplazo.Id], AutorizarReemplazo: [tReemplazo.Id]);
        var svc = CrearServicio();
        var hash = await ObtenerHashAsync(svc, sol); // los dos son válidos: la previsualización no rechaza nada.

        // Mientras tanto, otro coordinador edita a tReemplazo desde la ficha: la huella ya no
        // corresponde al estado real. Es el mismo mecanismo de CONC_01, con dos trabajadores.
        var vigente = await _contexto.AsignacionesTurno.SingleAsync(a => a.TrabajadorId == tReemplazo.Id);
        vigente.FechaInicio = new DateOnly(2024, 6, 1);
        vigente.ModificadoPor = "ficha";
        await _contexto.SaveChangesAsync();

        var ex = await Should.ThrowAsync<ReglaNegocioException>(
            () => svc.ConfirmarAsync(sol, hash, "coord", CancellationToken.None));
        ex.Message.ShouldContain("previsualización");

        // Nada se escribió para NINGUNO de los dos: ni tNuevo (perfectamente válido, sin
        // conflicto alguno) ni tReemplazo, que es el único que en verdad cambió.
        (await _contexto.AsignacionesTurno.AsNoTracking().CountAsync(a => a.TrabajadorId == tNuevo.Id)).ShouldBe(0);
        var sigue = await _contexto.AsignacionesTurno.AsNoTracking().SingleAsync(a => a.TrabajadorId == tReemplazo.Id);
        sigue.TurnoId.ShouldBe(_turnoIdDiu);
        sigue.FechaInicio.ShouldBe(new DateOnly(2024, 6, 1), "el cambio externo se conserva: nada lo revirtió ni lo completó");
    }

    [Fact]
    public async Task CONF_14_el_reemplazo_conserva_la_asignacion_anterior_como_historia()
    {
        var t = await CrearTrabajadorAsync("70000719A");
        t.AsignacionesTurno.Add(new AsignacionTurno
        {
            TrabajadorId = t.Id, TurnoId = _turnoIdDiu,
            FechaInicio = new DateOnly(2026, 1, 1), FechaFin = new DateOnly(2026, 12, 31)
        });
        t.AsignacionesTurno.Add(new AsignacionTurno
        {
            TrabajadorId = t.Id, TurnoId = _turnoIdDiu, FechaInicio = new DateOnly(2027, 1, 1)
        });
        await _contexto.SaveChangesAsync();
        var idOriginal = t.AsignacionesTurno.Single(a => a.FechaFin == null).Id;

        // La fecha efectiva cae DENTRO del tramo abierto (2027 en adelante): Dividir.
        var fecha = new DateOnly(2027, 6, 1);
        var sol = new SolicitudProgramacionMasiva(3, _turnoIdNoc, fecha, [t.Id], AutorizarReemplazo: [t.Id]);
        var svc = CrearServicio();
        var hash = await ObtenerHashAsync(svc, sol);

        var res = await svc.ConfirmarAsync(sol, hash, "coord", CancellationToken.None);
        res.Reemplazados.ShouldBe(1);

        var linea = await _contexto.AsignacionesTurno.AsNoTracking()
            .Where(a => a.TrabajadorId == t.Id).OrderBy(a => a.FechaInicio).ToListAsync();
        linea.Count.ShouldBe(3, "nada se borró: la fila original sigue, solo se acortó, y hay una nueva");

        var historicoCerrado = linea.Single(a => a.FechaInicio == new DateOnly(2026, 1, 1));
        historicoCerrado.FechaFin.ShouldBe(new DateOnly(2026, 12, 31), "intacto: no es el tramo que se dividió");

        var recortada = linea.Single(a => a.Id == idOriginal);
        recortada.TurnoId.ShouldBe(_turnoIdDiu, "conserva su turno original; solo se acortó su vigencia");
        recortada.FechaInicio.ShouldBe(new DateOnly(2027, 1, 1));
        recortada.FechaFin.ShouldBe(fecha.AddDays(-1), "se acorta al día previo, no se elimina");

        var nueva = linea.Single(a => a.Id != idOriginal && a.FechaInicio == fecha);
        nueva.TurnoId.ShouldBe(_turnoIdNoc);
        nueva.FechaFin.ShouldBeNull();
    }

    // ═══════════════ MOTORES / COEXISTENCIA (MOT_01 a MOT_02) ═══════════════

    [Fact]
    public async Task MOT_01_masiva_cierra_vigente_y_abre_nueva_sin_perder_historial()
    {
        var t = await CrearTrabajadorAsync("70000701", turnoId: _turnoIdDiu);
        // DIU -> NOC con una asignación abierta previa es "programación diferente": autorizar.
        var sol = new SolicitudProgramacionMasiva(3, _turnoIdNoc, FechaBase, [t.Id], AutorizarReemplazo: [t.Id]);
        var svc = CrearServicio();
        var hash = await ObtenerHashAsync(svc, sol);

        await svc.ConfirmarAsync(sol, hash, "coord", CancellationToken.None);

        var asignaciones = await _contexto.AsignacionesTurno.AsNoTracking()
            .Where(a => a.TrabajadorId == t.Id)
            .OrderBy(a => a.FechaInicio)
            .ToListAsync();

        asignaciones.Count.ShouldBe(2);

        var cerrada = asignaciones[0];
        cerrada.TurnoId.ShouldBe(_turnoIdDiu);
        cerrada.FechaFin.ShouldBe(FechaBase.AddDays(-1));

        var nueva = asignaciones[1];
        nueva.TurnoId.ShouldBe(_turnoIdNoc);
        nueva.FechaFin.ShouldBeNull();
        nueva.FechaInicio.ShouldBe(FechaBase);
    }

    [Fact]
    public async Task MOT_02_sin_ningun_cambio_valido_no_se_escribe_nada()
    {
        var t1 = await CrearTrabajadorAsync("70000801", turnoId: _turnoIdDiu);

        // t2 ingresó el mismo día de la fecha base: programarlo cinco días antes es imposible.
        var t2 = new Trabajador
        {
            TipoDocumentoId = 1,
            NumeroDocumento = "70000802",
            ApellidoPaterno = "PM",
            ApellidoMaterno = "TEST802",
            Nombres = "MASIVO",
            Sexo = Sexo.Masculino,
            EmpresaId = 2,
            TipoPlanilla = TipoPlanilla.Obrero,
            PlantaId = 3,
            PuestoId = 1,
            FechaIngreso = FechaBase
        };
        t2.AbrirVinculo("test");
        _contexto.Trabajadores.Add(t2);
        await _contexto.SaveChangesAsync();

        var fechaAnterior = FechaBase.AddDays(-5);
        // t1 ya está en DIU: pedir DIU de nuevo no genera cambio (SinCambio), y t2 es el único
        // "conflicto" (error). Con ningún plan válido para escribir, no debe tocarse la base.
        var sol = Solicitud(_turnoIdDiu, fechaAnterior, t1.Id, t2.Id);
        var svc = CrearServicio();
        var hash = await ObtenerHashAsync(svc, sol);

        var res = await svc.ConfirmarAsync(sol, hash, "coord", CancellationToken.None);

        res.Bloqueados.ShouldBeGreaterThan(0);
        res.Programados.ShouldBe(0);
        res.SinCambio.ShouldBe(1);

        var a1 = await _contexto.AsignacionesTurno.AsNoTracking()
            .Where(a => a.TrabajadorId == t1.Id && a.FechaFin == null).SingleAsync();
        a1.TurnoId.ShouldBe(_turnoIdDiu);
    }

    [Fact]
    public async Task MOT_03_un_conflicto_individual_no_impide_programar_a_los_demas()
    {
        var t1 = await CrearTrabajadorAsync("70000810", turnoId: _turnoIdDiu);

        // t2 ingresó el mismo día de la fecha base: programarlo cinco días antes es imposible.
        var t2 = new Trabajador
        {
            TipoDocumentoId = 1,
            NumeroDocumento = "70000811",
            ApellidoPaterno = "PM",
            ApellidoMaterno = "TEST811",
            Nombres = "MASIVO",
            Sexo = Sexo.Masculino,
            EmpresaId = 2,
            TipoPlanilla = TipoPlanilla.Obrero,
            PlantaId = 3,
            PuestoId = 1,
            FechaIngreso = FechaBase
        };
        t2.AbrirVinculo("test");
        _contexto.Trabajadores.Add(t2);
        await _contexto.SaveChangesAsync();

        var fechaAnterior = FechaBase.AddDays(-5);
        // t1 pasa de DIU a NOC: es un cambio real y válido, autorizado como reemplazo.
        // t2 sigue siendo el único conflicto.
        var sol = new SolicitudProgramacionMasiva(
            3, _turnoIdNoc, fechaAnterior, [t1.Id, t2.Id], AutorizarReemplazo: [t1.Id]);
        var svc = CrearServicio();
        var hash = await ObtenerHashAsync(svc, sol);

        var res = await svc.ConfirmarAsync(sol, hash, "coord", CancellationToken.None);

        res.Reemplazados.ShouldBe(1);
        res.Bloqueados.ShouldBe(1);
        res.Detalle.Single().TrabajadorId.ShouldBe(t2.Id);

        var a1 = await _contexto.AsignacionesTurno.AsNoTracking()
            .Where(a => a.TrabajadorId == t1.Id && a.FechaFin == null).SingleAsync();
        a1.TurnoId.ShouldBe(_turnoIdNoc);
        a1.FechaInicio.ShouldBe(fechaAnterior);

        // t2 no tenía ninguna asignación: el conflicto no debe haber creado una a medias.
        var asignacionesT2 = await _contexto.AsignacionesTurno.AsNoTracking()
            .Where(a => a.TrabajadorId == t2.Id).CountAsync();
        asignacionesT2.ShouldBe(0);
    }

    [Fact]
    public async Task MOT_04_tres_trabajadores_uno_con_excepcion_vigente_procesa_a_los_otros_dos()
    {
        var t1 = await CrearTrabajadorAsync("70000820", turnoId: _turnoIdDiu);
        var t2 = await CrearTrabajadorAsync("70000821", turnoId: _turnoIdDiu);
        var t3 = await CrearTrabajadorAsync("70000822", turnoId: _turnoIdDiu);

        // t2 tiene una excepción de turno autorizada que cubre la fecha efectiva:
        // ProteccionExcepcionesTurno la rechaza como conflicto individual.
        _contexto.ExcepcionesTurno.Add(new ExcepcionTurno
        {
            TrabajadorId = t2.Id,
            PeriodoLaboralId = t2.PeriodosLaborales.Single().Id,
            PlantaId = 3,
            TurnoId = _turnoIdDiu,
            FechaInicio = FechaBase,
            FechaFin = FechaBase.AddDays(10),
            AutorizadoPorUsuario = "coordinador",
            AutorizadoEn = DateTime.Now,
            MotivoAutorizacion = "Prueba de conflicto individual"
        });
        await _contexto.SaveChangesAsync();

        // t1 y t3 pasan de DIU a NOC (programación diferente): autorizados ambos.
        var sol = new SolicitudProgramacionMasiva(
            3, _turnoIdNoc, FechaBase, [t1.Id, t2.Id, t3.Id], AutorizarReemplazo: [t1.Id, t3.Id]);
        var svc = CrearServicio();
        var hash = await ObtenerHashAsync(svc, sol);

        var res = await svc.ConfirmarAsync(sol, hash, "coord", CancellationToken.None);

        res.Reemplazados.ShouldBe(2);
        res.Bloqueados.ShouldBe(1);
        res.Detalle.Single().TrabajadorId.ShouldBe(t2.Id);

        var turnoVigenteT1 = await _contexto.AsignacionesTurno.AsNoTracking()
            .Where(a => a.TrabajadorId == t1.Id && a.FechaFin == null).SingleAsync();
        turnoVigenteT1.TurnoId.ShouldBe(_turnoIdNoc);

        var turnoVigenteT3 = await _contexto.AsignacionesTurno.AsNoTracking()
            .Where(a => a.TrabajadorId == t3.Id && a.FechaFin == null).SingleAsync();
        turnoVigenteT3.TurnoId.ShouldBe(_turnoIdNoc);

        // t2 no se tocó: sigue con el turno original.
        var turnoVigenteT2 = await _contexto.AsignacionesTurno.AsNoTracking()
            .Where(a => a.TrabajadorId == t2.Id && a.FechaFin == null).SingleAsync();
        turnoVigenteT2.TurnoId.ShouldBe(_turnoIdDiu);
    }

    // ═══════════════ CONCURRENCIA (CONC_01) ═══════════════

    [Fact]
    public async Task CONC_01_cambio_externo_entre_preview_y_confirm_rechaza()
    {
        var t = await CrearTrabajadorAsync("70000901", turnoId: _turnoIdDiu);
        var sol = Solicitud(_turnoIdNoc, FechaBase, t.Id);
        var svc = CrearServicio();

        var hash = await ObtenerHashAsync(svc, sol);

        var vigente = await _contexto.AsignacionesTurno
            .SingleAsync(a => a.TrabajadorId == t.Id && a.FechaFin == null);
        vigente.FechaFin = FechaBase.AddDays(-1);
        _contexto.AsignacionesTurno.Add(new AsignacionTurno
        {
            TrabajadorId = t.Id,
            TurnoId = _turnoIdNoc,
            FechaInicio = FechaBase
        });
        await _contexto.SaveChangesAsync();

        var ex = await Should.ThrowAsync<ReglaNegocioException>(
            () => svc.ConfirmarAsync(sol, hash, "coord", CancellationToken.None));

        ex.Message.ShouldContain("previsualización");
    }

    [Fact]
    public async Task CONC_02_asignacion_futura_cerrada_no_produce_solapamiento()
    {
        var t = await CrearTrabajadorAsync("70000902", turnoId: _turnoIdDiu);

        // La abierta de la fixture arrancaba en 2020 y solapaba con la cerrada de 2025: una línea
        // de tiempo dañada que antes nadie miraba. Se corrige la fixture, no la regla.
        var abierta = await _contexto.AsignacionesTurno.SingleAsync(a => a.TrabajadorId == t.Id);
        abierta.FechaInicio = new DateOnly(2025, 7, 1);
        _contexto.AsignacionesTurno.Add(new AsignacionTurno
        {
            TrabajadorId = t.Id,
            TurnoId = _turnoIdNoc,
            FechaInicio = new DateOnly(2025, 1, 1),
            FechaFin = new DateOnly(2025, 6, 30)
        });
        await _contexto.SaveChangesAsync();

        // DIU -> NOC con una asignación abierta previa es "programación diferente": autorizar.
        var sol = new SolicitudProgramacionMasiva(3, _turnoIdNoc, FechaBase, [t.Id], AutorizarReemplazo: [t.Id]);
        var svc = CrearServicio();
        var hash = await ObtenerHashAsync(svc, sol);

        var res = await svc.ConfirmarAsync(sol, hash, "coord", CancellationToken.None);

        res.Reemplazados.ShouldBe(1);
        res.Bloqueados.ShouldBe(0);
        var abiertas = await _contexto.AsignacionesTurno
            .Where(a => a.TrabajadorId == t.Id && a.FechaFin == null)
            .CountAsync();
        abiertas.ShouldBe(1);
    }

    [Fact]
    public async Task CONC_03_cambio_desde_ficha_invalida_hash_masivo()
    {
        var t = await CrearTrabajadorAsync("70000903", turnoId: _turnoIdDiu);
        var sol = Solicitud(_turnoIdNoc, FechaBase, t.Id);
        var svc = CrearServicio();

        var hash = await ObtenerHashAsync(svc, sol);

        var vigente = await _contexto.AsignacionesTurno
            .SingleAsync(a => a.TrabajadorId == t.Id && a.FechaFin == null);
        vigente.FechaInicio = new DateOnly(2024, 6, 1);
        vigente.ModificadoPor = "ficha";
        await _contexto.SaveChangesAsync();

        var ex = await Should.ThrowAsync<ReglaNegocioException>(
            () => svc.ConfirmarAsync(sol, hash, "coord", CancellationToken.None));

        ex.Message.ShouldContain("previsualización");
    }
}
