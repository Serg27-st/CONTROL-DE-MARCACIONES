using System.Data.Common;
using System.Globalization;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Programacion.Dto;
using ControlMarcacion.Application.Reportes.Dto;
using ControlMarcacion.Application.Solicitudes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Marcaciones;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Domain.Reportes;
using ControlMarcacion.Domain.Solicitudes;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using ControlMarcacion.Infrastructure.Programacion;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Asistencia;

/// <summary>
/// F5-B3: generación segura de versiones finales del tareo, con el cálculo real del tareo sobre una
/// base SQLite temporal (<c>Path.GetTempPath()</c>); nunca la base canónica ni ProgramData.
/// </summary>
#pragma warning disable CA1001 // xUnit libera recursos con IDisposable.
public sealed partial class GenerarVersionTareoTests : IDisposable
{
    private const long PlantaP01 = 3;
    private const long OtraPlanta = 1;
    private static readonly DateOnly IngresoBase = new(2020, 1, 1);

    private readonly string _ruta = Path.Combine(
        Path.GetTempPath(), $"control-marcacion-versiones-b3-{Guid.NewGuid():N}.db");

    private readonly FallaAlInsertarDias _falla = new();
    private readonly MarcacionDbContext _contexto;
    private readonly ServicioCalculoTareo _calculo;
    private readonly ServicioVersionesTareo _versiones;
    private readonly long _diu;
    private readonly long _noc;
    private readonly long _equipo;
    private readonly long _octubre;
    private readonly long _noviembre;
    private int _documento = 31000000;
    private int _marcador = 700;

    public GenerarVersionTareoTests()
    {
        _contexto = NuevoContexto(_falla);
        _contexto.Database.EnsureCreated();

        _diu = _contexto.Turnos.First(t => t.Codigo == "DIU").Id;
        _noc = _contexto.Turnos.First(t => t.Codigo == "NOC").Id;

        var equipo = new EquipoMarcador { Codigo = "P01-A", Nombre = "Planta 1", PlantaId = PlantaP01, Activo = true };
        _contexto.EquiposMarcador.Add(equipo);
        var octubre = Periodo("2026-10", new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31));
        var noviembre = Periodo("2026-11", new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));
        _contexto.Periodos.AddRange(octubre, noviembre);
        _contexto.SaveChanges();
        _equipo = equipo.Id;
        _octubre = octubre.Id;
        _noviembre = noviembre.Id;

        _calculo = new ServicioCalculoTareo(
            _contexto, new AlcanceSinRestriccion(), CoberturaDePrueba.TodoCargado(),
            NullLogger<ServicioCalculoTareo>.Instance);
        _versiones = new ServicioVersionesTareo(_contexto, new AlcanceSinRestriccion());
    }

    public void Dispose()
    {
        _contexto.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var ruta in new[] { _ruta, $"{_ruta}-wal", $"{_ruta}-shm" })
        {
            if (File.Exists(ruta))
            {
                File.Delete(ruta);
            }
        }
    }

    private MarcacionDbContext NuevoContexto(params IInterceptor[] interceptores) =>
        new(new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseSqlite($"Data Source={_ruta}")
            .AddInterceptors(interceptores)
            .Options);

    private static Periodo Periodo(string codigo, DateOnly inicio, DateOnly fin) =>
        new() { Codigo = codigo, Nombre = codigo, FechaInicio = inicio, FechaFin = fin, Estado = EstadoPeriodo.Abierto };

    // ───────────── ayudas ─────────────

    private static GenerarVersionTareoRequest Pedido(long planta, long periodo, string motivo = "Primera versión") =>
        new() { PlantaId = planta, PeriodoId = periodo, Motivo = motivo };

    private Task<VersionTareoResumen> GenerarAsync(long periodo, long planta = PlantaP01, string motivo = "Primera versión") =>
        _versiones.GenerarVersionAsync(Pedido(planta, periodo, motivo), "coordinador");

    private Task<VersionTareoResumen> AutorizandoAsync(long periodo, string motivo) =>
        _versiones.GenerarVersionAsync(
            new GenerarVersionTareoRequest
            {
                PlantaId = PlantaP01, PeriodoId = periodo, Motivo = motivo,
                AutorizarPendientes = true, AutorizadoPor = "jefa de planilla", MotivoAutorizacion = "Marcas de la noche corregida"
            },
            "coordinador");

    private async Task<string> RechazoAsync(GenerarVersionTareoRequest pedido) =>
        (await Should.ThrowAsync<ReglaNegocioException>(() => _versiones.GenerarVersionAsync(pedido, "coordinador"))).Message;

    private Task<ResultadoRecalculo> RecalcularAsync(long periodo) => _calculo.RecalcularPeriodoAsync(periodo, "test", CancellationToken.None);

    private async Task<Trabajador> TrabajadorAsync(
        long planta,
        bool conMarcador,
        params (long Turno, DateOnly Inicio, DateOnly? Fin)[] asignaciones)
    {
        var documento = (++_documento).ToString(CultureInfo.InvariantCulture);
        var t = new Trabajador
        {
            TipoDocumentoId = 1, NumeroDocumento = documento, ApellidoPaterno = "VERSIONES",
            ApellidoMaterno = $"B3-{documento}", Nombres = "PRUEBA", Sexo = Sexo.Masculino, EmpresaId = 2,
            TipoPlanilla = TipoPlanilla.Obrero, PlantaId = planta, PuestoId = 1, FechaIngreso = IngresoBase
        };
        foreach (var (turno, inicio, fin) in asignaciones)
        {
            t.AsignacionesTurno.Add(new AsignacionTurno { TurnoId = turno, FechaInicio = inicio, FechaFin = fin });
        }

        t.AbrirVinculo("test");
        _contexto.Trabajadores.Add(t);
        await _contexto.SaveChangesAsync();

        if (conMarcador)
        {
            _contexto.AsignacionesMarcador.Add(new AsignacionMarcador
            {
                TrabajadorId = t.Id, EquipoId = _equipo,
                IdMarcador = (++_marcador).ToString(CultureInfo.InvariantCulture), FechaInicio = IngresoBase
            });
            await _contexto.SaveChangesAsync();
        }

        return t;
    }

    private async Task MarcarAsync(long trabajadorId, params DateTime[] momentos)
    {
        var carga = new ImportacionMarcador
        {
            NombreArchivo = "b3.txt", EquipoId = _equipo,
            HashContenido = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            FechaCarga = new DateTime(2026, 12, 20, 9, 0, 0), CargadoPorUsuario = "test",
            FilasLeidas = momentos.Length, FilasInsertadas = momentos.Length
        };
        _contexto.Importaciones.Add(carga);
        await _contexto.SaveChangesAsync();

        var numero = await _contexto.AsignacionesMarcador
            .Where(a => a.TrabajadorId == trabajadorId).Select(a => a.IdMarcador).FirstAsync();
        foreach (var momento in momentos)
        {
            _contexto.MarcacionesCrudas.Add(new MarcacionCruda
            {
                EquipoId = _equipo, IdMarcador = numero, FechaHora = momento, ImportacionId = carga.Id
            });
        }

        await _contexto.SaveChangesAsync();
    }

    private async Task<ResultadoProgramacionMasiva> ProgramarAsync(long turno, DateOnly desde, long planta, params long[] ids)
    {
        var servicio = new ServicioProgramacionMasiva(_contexto, new AlcanceSinRestriccion(), new ServicioPeriodos(_contexto));
        // Este archivo prueba la generación de versiones de tareo, no la conservación por
        // defecto (eso lo cubre ProgramacionMasivaTests): autoriza siempre el reemplazo.
        var solicitud = new SolicitudProgramacionMasiva(planta, turno, desde, ids, AutorizarReemplazo: ids);
        var previsualizacion = await servicio.PrevisualizarAsync(solicitud);
        return await servicio.ConfirmarAsync(solicitud, previsualizacion.Hash, "coord");
    }

    private static DateOnly D(int mes, int dia) => new(2026, mes, dia);

    private static DateTime H(int mes, int dia, int hora, int minuto) => new(2026, mes, dia, hora, minuto, 0);

    private async Task<long> ContarAsync(string tabla)
    {
        var conexion = _contexto.Database.GetDbConnection();
        if (conexion.State != System.Data.ConnectionState.Open)
        {
            await conexion.OpenAsync();
        }

        await using var comando = conexion.CreateCommand();
        comando.CommandText = $"SELECT COUNT(*) FROM {tabla}";
        return Convert.ToInt64(await comando.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private async Task<VersionTareo> LeerAsync(long id) =>
        await _contexto.VersionesTareo.AsNoTracking()
            .Include(v => v.Trabajadores).Include(v => v.Dias).Include(v => v.Anexos)
            .AsSplitQuery()
            .SingleAsync(v => v.Id == id);

    /// <summary>Una planta con tareo calculado y sin pendientes: un trabajador con jornadas completas y otro que nunca marcó.</summary>
    private async Task<(Trabajador Marca, Trabajador SinMarcas)> PlantaCalculadaAsync(long periodo = 0)
    {
        var marca = await TrabajadorAsync(PlantaP01, true, (_diu, D(7, 1), null));
        var sinMarcas = await TrabajadorAsync(PlantaP01, true, (_diu, D(7, 1), null));
        await MarcarAsync(marca.Id, H(11, 4, 7, 0), H(11, 4, 19, 0), H(11, 9, 7, 0), H(11, 9, 17, 30));
        await RecalcularAsync(periodo == 0 ? _noviembre : periodo);
        return (marca, sinMarcas);
    }

    // ═════════════════ numeración, huellas y recálculo posterior ═════════════════

    [Fact]
    public async Task Genera_v1_v2_y_v3_numeradas_y_ninguna_cambia_al_recalcular()
    {
        var (marca, _) = await PlantaCalculadaAsync();

        var v1 = await GenerarAsync(_noviembre);
        v1.Numero.ShouldBe(1);
        v1.PendientesAutorizados.ShouldBe(0);
        v1.MotivoAutorizacion.ShouldBeNull();
        v1.HuellaContenido.Length.ShouldBe(64);
        v1.HuellaSnapshot.Length.ShouldBe(64);
        (await _versiones.VerificarIntegridadAsync(v1.Id)).ShouldBeTrue();
        var foto1 = await LeerAsync(v1.Id);

        // Cambia la programación: el tareo queda desactualizado y no se puede congelar tal cual.
        (await ProgramarAsync(_noc, D(11, 10), PlantaP01, marca.Id)).Reemplazados.ShouldBe(1);
        (await RechazoAsync(Pedido(PlantaP01, _noviembre, "Segunda"))).ShouldContain("no está al día");

        await RecalcularAsync(_noviembre);
        var v2 = await GenerarAsync(_noviembre, motivo: "Rotación a noche desde el 10/11");
        v2.Numero.ShouldBe(2);
        v2.HuellaContenido.ShouldNotBe(v1.HuellaContenido);

        // Otro cambio material: v3.
        (await ProgramarAsync(_diu, D(11, 20), PlantaP01, marca.Id)).Reemplazados.ShouldBe(1);
        await RecalcularAsync(_noviembre);
        var v3 = await GenerarAsync(_noviembre, motivo: "Vuelve a día desde el 20/11");
        v3.Numero.ShouldBe(3);

        (await _versiones.ListarAsync(PlantaP01, _noviembre)).Select(v => v.Numero).ShouldBe([3, 2, 1]);

        // Recalcular después no toca ninguna versión: v1 sigue idéntica, fila por fila y por huella.
        await RecalcularAsync(_noviembre);
        var despues1 = await LeerAsync(v1.Id);
        despues1.HuellaSnapshot.ShouldBe(foto1.HuellaSnapshot);
        despues1.Dias.Select(d => (d.TrabajadorId, d.Fecha, d.MinutosTrabajados, d.Estado, d.TurnoId, d.CalculadoEn))
            .OrderBy(x => x.TrabajadorId).ThenBy(x => x.Fecha)
            .ShouldBe(foto1.Dias.Select(d => (d.TrabajadorId, d.Fecha, d.MinutosTrabajados, d.Estado, d.TurnoId, d.CalculadoEn))
                .OrderBy(x => x.TrabajadorId).ThenBy(x => x.Fecha));
        foreach (var version in await _versiones.ListarAsync(PlantaP01, _noviembre))
        {
            (await _versiones.VerificarIntegridadAsync(version.Id)).ShouldBeTrue($"v{version.Numero}");
        }

        // Las versiones distinguen los resultados: el 12/11 salió de día en v1 y de noche en v2 (y en v3, de nuevo de noche
        // hasta el 19/11).
        var turnoDel12 = async (long id) => (await LeerAsync(id)).Dias
            .Single(d => d.TrabajadorId == marca.Id && d.Fecha == D(11, 12)).TurnoId;
        (await turnoDel12(v1.Id)).ShouldBe(_diu);
        (await turnoDel12(v2.Id)).ShouldBe(_noc);
        (await turnoDel12(v3.Id)).ShouldBe(_noc);
    }

    [Fact]
    public async Task No_repite_una_version_sin_cambios_materiales_aunque_el_recalculo_cambie_CalculadoEn()
    {
        await PlantaCalculadaAsync();
        var v1 = await GenerarAsync(_noviembre);
        var calculadoAntes = await _contexto.TareosDiarios.AsNoTracking().MinAsync(t => t.CalculadoEn);

        // Sin tocar nada: se rechaza.
        (await RechazoAsync(Pedido(PlantaP01, _noviembre, "Otra vez"))).ShouldContain("no cambió desde la versión 1");

        // Recalcular cambia CalculadoEn de todas las filas, y con él la huella del snapshot que saldría...
        await Task.Delay(30);
        await RecalcularAsync(_noviembre);
        (await _contexto.TareosDiarios.AsNoTracking().MinAsync(t => t.CalculadoEn)).ShouldBeGreaterThan(calculadoAntes);

        // ...pero eso no es un cambio material: sigue rechazándose y no hay una v2.
        (await RechazoAsync(Pedido(PlantaP01, _noviembre, "Tras recalcular"))).ShouldContain("no cambió desde la versión 1");
        (await _versiones.ListarAsync(PlantaP01, _noviembre)).Select(v => v.Numero).ShouldBe([1]);
        (await _versiones.VerificarIntegridadAsync(v1.Id)).ShouldBeTrue();
    }

    // ═════════════════ padrón y trabajadores sin marcaciones ═════════════════

    [Fact]
    public async Task El_trabajador_sin_marcaciones_consta_con_todos_sus_dias_y_la_version_no_consulta_datos_vivos()
    {
        var (marca, sinMarcas) = await PlantaCalculadaAsync();

        var resumen = await GenerarAsync(_noviembre);

        resumen.Trabajadores.ShouldBe(2);
        resumen.Dias.ShouldBe(60, "30 días de noviembre por cada uno de los dos");
        var version = await LeerAsync(resumen.Id);
        version.Trabajadores.Select(t => t.TrabajadorId).Order().ShouldBe(new[] { marca.Id, sinMarcas.Id }.Order());
        version.Dias.Count(d => d.TrabajadorId == sinMarcas.Id).ShouldBe(30);
        version.Dias.Where(d => d.TrabajadorId == sinMarcas.Id).ShouldAllBe(d => d.EntradaReal == null && d.SalidaReal == null);
        version.Contenido().TrabajadoresSinDias.ShouldBeEmpty();
        version.Trabajadores.ShouldAllBe(t => t.Documento.Length > 0 && t.Planta.Length > 0 && t.ApellidosYNombres.Length > 0);

        // Los datos vivos cambian (nombre del trabajador, nombre de la planta); la versión sigue diciendo lo de entonces.
        var viva = await _contexto.Trabajadores.SingleAsync(t => t.Id == marca.Id);
        viva.Nombres = "NOMBRE NUEVO";
        (await _contexto.Plantas.SingleAsync(p => p.Id == PlantaP01)).Nombre = "PLANTA RENOMBRADA";
        await _contexto.SaveChangesAsync();
        _contexto.ChangeTracker.Clear();

        var releida = await LeerAsync(resumen.Id);
        releida.Trabajadores.Single(t => t.TrabajadorId == marca.Id).ApellidosYNombres.ShouldNotContain("NOMBRE NUEVO");
        releida.PlantaNombre.ShouldNotBe("PLANTA RENOMBRADA");
        releida.IntegridadVerificada().ShouldBeTrue();
        (await _versiones.ListarAsync(PlantaP01, _noviembre)).Single().PlantaNombre.ShouldNotBe("PLANTA RENOMBRADA");
    }

    // ═════════════════ compuertas ═════════════════

    [Fact]
    public async Task B3A_F5_rechaza_oficializar_tareo_con_vigencia_indeterminada()
    {
        await PlantaCalculadaAsync();
        await _contexto.TareosDiarios.Where(t => t.PeriodoId == _noviembre)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ContextoProgramacionJson, (string?)null));
        _contexto.ChangeTracker.Clear();
        var error = await Should.ThrowAsync<ReglaNegocioException>(() => AutorizandoAsync(_noviembre, "prueba"));
        error.Message.ShouldContain("indeterminada");
        (await ContarAsync("version_tareo")).ShouldBe(0);
    }

    [Fact]
    public async Task B3B_Reportes_y_F5_distinguen_excepcion_neutra_de_cambio_efectivo()
    {
        var (trabajador, _) = await PlantaCalculadaAsync();
        var fecha = D(11, 9);
        var vinculo = await _contexto.PeriodosLaborales.SingleAsync(p => p.TrabajadorId == trabajador.Id);
        var excepcion = new ExcepcionTurno
        {
            TrabajadorId = trabajador.Id, PeriodoLaboralId = vinculo.Id, PlantaId = PlantaP01,
            FechaInicio = fecha, FechaFin = fecha, TurnoId = _diu,
            AutorizadoPorUsuario = "coordinador", AutorizadoEn = DateTime.UtcNow,
            MotivoAutorizacion = "Prueba de vigencia", CreadoPor = "prueba"
        };
        _contexto.ExcepcionesTurno.Add(excepcion);
        await _contexto.SaveChangesAsync();

        var reportes = new ServicioReportes(_contexto, new AlcanceSinRestriccion());
        var filtro = new FiltroReporte { Alcance = AlcanceReporte.Periodo, PeriodoId = _noviembre, PlantaId = PlantaP01 };
        var neutro = (await reportes.ObtenerMetadatosAsync(filtro, "prueba")).Calculo;
        neutro.EstaAlDia.ShouldBeTrue();

        excepcion.TurnoId = _noc;
        await _contexto.SaveChangesAsync();
        var cambio = (await reportes.ObtenerMetadatosAsync(filtro, "prueba")).Calculo;
        cambio.Desactualizado.ShouldBeTrue();
        cambio.VigenciaIndeterminada.ShouldBeFalse();
        cambio.Afectados!.Dias.ShouldContain(d => d.TrabajadorId == trabajador.Id && d.Fecha == fecha);
        var rechazo = await Should.ThrowAsync<ReglaNegocioException>(() => AutorizandoAsync(_noviembre, "prueba"));
        rechazo.Message.ShouldContain("no está al día");
        (await ContarAsync("version_tareo")).ShouldBe(0);
    }

    [Fact]
    public async Task B5_aprobacion_colectiva_cruza_periodo_y_F5_conserva_versiones_tras_recalcular()
    {
        var trabajador = await TrabajadorAsync(PlantaP01, true);
        var ancla = D(10, 1);
        var fechaExcepcion = D(10, 31);
        var vecina = D(11, 1);
        var grupo = new Cuadrilla { Codigo = "B5", Nombre = "Cuadrilla B5", PlantaId = PlantaP01 };
        var ciclo = new ProgramacionCuadrilla
        {
            Cuadrilla = grupo, FechaInicio = ancla, FechaAncla = ancla,
            Modalidad = ModalidadProgramacionCuadrilla.Automatica,
            Tramos = [new TramoRotacion { Orden = 1, TurnoId = _diu, Dias = 7 }]
        };
        var membresia = new AsignacionTurno { TrabajadorId = trabajador.Id, Cuadrilla = grupo, FechaInicio = ancla };
        _contexto.AddRange(ciclo, membresia);
        await _contexto.SaveChangesAsync();
        await MarcarAsync(trabajador.Id, H(10, 31, 18, 55), H(11, 1, 5, 25));
        await RecalcularAsync(_octubre);
        await RecalcularAsync(_noviembre);
        var v1Oct = await GenerarAsync(_octubre);
        var v1Nov = await GenerarAsync(_noviembre);
        var huellaOct = (await LeerAsync(v1Oct.Id)).HuellaSnapshot;
        var huellaNov = (await LeerAsync(v1Nov.Id)).HuellaSnapshot;
        var alcance = new AlcanceSinRestriccion();
        var selector = new ResolvedorProgramacionEfectiva(_contexto);
        var retorno = await selector.ResolverAsync(trabajador.Id, vecina.AddDays(1), PlantaP01);

        var solicitudes = new ServicioSolicitudes(_contexto, alcance, _calculo);
        var id = await solicitudes.GuardarCambioTurnoAsync(new GuardarCambioTurnoRequest
        {
            TrabajadorId = trabajador.Id, FechaEfectiva = fechaExcepcion, TurnoId = _noc,
            Motivo = "Cobertura nocturna de cierre de mes"
        }, "solicitante");
        await solicitudes.ResolverCambioTurnoAsync(id, true, "Cobertura verificada", "coordinador");
        var efectiva = await selector.ResolverAsync(trabajador.Id, fechaExcepcion, PlantaP01);
        efectiva.Origen.ShouldBe(OrigenProgramacionEfectiva.Excepcion);
        efectiva.SolicitudOrigenId.ShouldBe(id);
        efectiva.AsignacionBase!.Id.ShouldBe(membresia.Id);
        DateOnly.FromDateTime(efectiva.SalidaPrevista!.Value).ShouldBe(vecina);
        var despues = await selector.ResolverAsync(trabajador.Id, vecina.AddDays(1), PlantaP01);
        despues.TurnoId.ShouldBe(_diu);
        despues.DiaDentroDelTramo.ShouldBe(retorno.DiaDentroDelTramo);
        (await _contexto.ProgramacionesCuadrilla.AsNoTracking().SingleAsync(p => p.Id == ciclo.Id))
            .FechaAncla.ShouldBe(ancla);

        var preparacion = new ValidadorPreparacionTareo(_contexto, alcance);
        var dias = (await preparacion.EvaluarIntervaloAsync(trabajador.Id, fechaExcepcion, vecina)).Dias;
        dias[0].TurnoId.ShouldBe(_noc);
        dias[1].EsDescansoProgramado.ShouldBeTrue();
        var conciliador = new ConciliadorProgramacion(_contexto, preparacion);
        var planta = await _contexto.Plantas.AsNoTracking().SingleAsync(p => p.Id == PlantaP01);
        var empresa = await _contexto.Empresas.AsNoTracking().SingleAsync(e => e.Id == trabajador.EmpresaId);
        var entrada = new EntradaProgramacion(1, "DNI", trabajador.NumeroDocumento, empresa.Codigo, planta.Codigo,
            null, null, fechaExcepcion, "NOC", null, null, null, null, true, TipoDiaProgramacion.Trabajo, "FIJO");
        var vista = await conciliador.PrevisualizarAsync([entrada], "B5", [PlantaP01]);
        vista.PuedeConfirmar.ShouldBeTrue();
        vista.Filas.Single().Accion.ShouldContain("idempotente");
        (await conciliador.ConfirmarAsync([entrada], "B5", vista.Huella, "coordinador", [PlantaP01]))
            .FechasProgramadas.ShouldBe(0);
        var conflicto = await conciliador.PrevisualizarAsync([entrada with { CodigoTurno = "DIU", Nocturno = false }], "B5", [PlantaP01]);
        conflicto.Conflictos.ShouldBe(1);
        (await _contexto.AsignacionesTurno.CountAsync(a => a.TrabajadorId == trabajador.Id)).ShouldBe(1);

        var afectados = await _calculo.DetectarAfectadosAsync(_noviembre);
        afectados.Dias.ShouldContain(d => d.Fecha == vecina && d.TrabajadorId == trabajador.Id && d.PorContinuidadNocturna);
        var reportes = new ServicioReportes(_contexto, alcance);
        var filtro = new FiltroReporte { Alcance = AlcanceReporte.Periodo, PeriodoId = _noviembre, PlantaId = PlantaP01 };
        (await reportes.ObtenerMetadatosAsync(filtro, "coordinador")).Calculo.Desactualizado.ShouldBeTrue();
        (await RechazoAsync(Pedido(PlantaP01, _noviembre))).ShouldContain("no está al día");
        (await ContarAsync("version_tareo")).ShouldBe(2);

        await RecalcularAsync(_octubre);
        await RecalcularAsync(_noviembre);
        (await _calculo.DetectarAfectadosAsync(_noviembre)).Hay.ShouldBeFalse();
        (await reportes.ObtenerMetadatosAsync(filtro, "coordinador")).Calculo.EstaAlDia.ShouldBeTrue();
        var v2Oct = await GenerarAsync(_octubre);
        var v2Nov = await GenerarAsync(_noviembre);
        v2Oct.Numero.ShouldBe(2);
        v2Nov.Numero.ShouldBe(2);
        var nocturna = (await LeerAsync(v2Oct.Id)).Dias.Single(d => d.TrabajadorId == trabajador.Id && d.Fecha == fechaExcepcion);
        nocturna.SalidaReal.ShouldBe(H(11, 1, 5, 25));
        (await LeerAsync(v1Oct.Id)).HuellaSnapshot.ShouldBe(huellaOct);
        (await LeerAsync(v1Nov.Id)).HuellaSnapshot.ShouldBe(huellaNov);
        (await _versiones.VerificarIntegridadAsync(v1Oct.Id)).ShouldBeTrue();
        (await _versiones.VerificarIntegridadAsync(v1Nov.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task B5_excepcion_del_primer_dia_invalida_la_noche_anterior()
    {
        var nocheAnterior = D(10, 31);
        var primero = D(11, 1);
        var trabajador = await TrabajadorAsync(PlantaP01, true,
            (_diu, D(7, 1), D(10, 30)), (_noc, nocheAnterior, nocheAnterior), (_diu, primero, null));
        await RecalcularAsync(_octubre);
        var solicitudes = new ServicioSolicitudes(_contexto, new AlcanceSinRestriccion(), _calculo);
        var id = await solicitudes.GuardarCambioTurnoAsync(new GuardarCambioTurnoRequest
        {
            TrabajadorId = trabajador.Id, FechaEfectiva = primero, TurnoId = _noc,
            Motivo = "Cobertura nocturna del primer día"
        }, "solicitante");
        await solicitudes.ResolverCambioTurnoAsync(id, true, null, "coordinador");

        var afectado = (await _calculo.DetectarAfectadosAsync(_octubre)).Dias.ShouldHaveSingleItem();
        afectado.TrabajadorId.ShouldBe(trabajador.Id);
        afectado.Fecha.ShouldBe(nocheAnterior);
        afectado.PorContinuidadNocturna.ShouldBeTrue();
        afectado.TurnoVigente.ShouldBe(_noc);
        await RecalcularAsync(_octubre);
        (await _calculo.DetectarAfectadosAsync(_octubre)).Hay.ShouldBeFalse();
    }

    [Fact]
    public async Task Rechaza_un_tareo_sin_calcular()
    {
        await TrabajadorAsync(PlantaP01, true, (_diu, D(7, 1), null));

        (await RechazoAsync(Pedido(PlantaP01, _noviembre))).ShouldContain("no tiene tareo calculado");
        (await ContarAsync("version_tareo")).ShouldBe(0);
    }

    [Fact]
    public async Task Rechaza_un_tareo_desactualizado_aunque_se_pida_autorizar_pendientes()
    {
        var (marca, _) = await PlantaCalculadaAsync();
        await ProgramarAsync(_noc, D(11, 10), PlantaP01, marca.Id);

        var pedido = new GenerarVersionTareoRequest
        {
            PlantaId = PlantaP01, PeriodoId = _noviembre, Motivo = "m",
            AutorizarPendientes = true, AutorizadoPor = "jefe", MotivoAutorizacion = "urgente"
        };

        (await RechazoAsync(pedido)).ShouldContain("no está al día");
        (await ContarAsync("version_tareo")).ShouldBe(0);
    }

    [Fact]
    public async Task Rechaza_un_tareo_incompleto_con_trabajadores_sin_todos_sus_dias()
    {
        var (marca, _) = await PlantaCalculadaAsync();
        var fila = await _contexto.TareosDiarios.FirstAsync(t => t.TrabajadorId == marca.Id && t.Fecha == D(11, 12));
        _contexto.TareosDiarios.Remove(fila);
        await _contexto.SaveChangesAsync();

        (await RechazoAsync(Pedido(PlantaP01, _noviembre))).ShouldContain("tareo está incompleto");
        (await ContarAsync("version_tareo")).ShouldBe(0);
    }

    [Fact]
    public async Task Los_pendientes_no_bloquean_y_sin_autorizacion_la_version_no_finge_que_se_autorizaron()
    {
        var (_, _) = await PlantaCalculadaAsync();
        // Un trabajador con una sola marcación (la salida): día Incompleto que espera decisión.
        var pendiente = await TrabajadorAsync(PlantaP01, true, (_diu, D(7, 1), null));
        await MarcarAsync(pendiente.Id, H(11, 5, 17, 30));
        await RecalcularAsync(_noviembre);
        (await _contexto.TareosDiarios.AsNoTracking().CountAsync(t => t.RequiereValidacion)).ShouldBeGreaterThan(0);

        // F5-C1: el pendiente ya no impide generar; se congela tal como está.
        var resumen = await GenerarAsync(_noviembre);

        resumen.Numero.ShouldBe(1);
        resumen.PendientesAutorizados.ShouldBe(0, "nadie lo autorizó: la versión no debe decir que sí");
        resumen.MotivoAutorizacion.ShouldBeNull();
        var version = await LeerAsync(resumen.Id);
        version.IntegridadVerificada().ShouldBeTrue();
        version.Dias.Count(d => d.RequiereValidacion || d.Estado is EstadoTareo.Incompleto or EstadoTareo.PendienteValidacion)
            .ShouldBeGreaterThan(0, "el día pendiente se conserva con su situación real");

        var advertencias = await _versiones.AdvertenciasAsync(resumen.Id);
        advertencias.Hay.ShouldBeTrue();
        advertencias.DiasPendientes.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Autorizar_pendientes_exige_responsable_y_motivo_y_deja_constancia()
    {
        var (_, _) = await PlantaCalculadaAsync();
        var pendiente = await TrabajadorAsync(PlantaP01, true, (_diu, D(7, 1), null));
        await MarcarAsync(pendiente.Id, H(11, 5, 17, 30));
        await RecalcularAsync(_noviembre);

        // Autorizar sin responsable o sin motivo no se admite.
        (await RechazoAsync(new GenerarVersionTareoRequest
        {
            PlantaId = PlantaP01, PeriodoId = _noviembre, Motivo = "m", AutorizarPendientes = true, MotivoAutorizacion = "x"
        })).ShouldContain("quién los autoriza y por qué");
        (await RechazoAsync(new GenerarVersionTareoRequest
        {
            PlantaId = PlantaP01, PeriodoId = _noviembre, Motivo = "m", AutorizarPendientes = true, AutorizadoPor = "jefe", MotivoAutorizacion = " "
        })).ShouldContain("quién los autoriza y por qué");
        (await ContarAsync("version_tareo")).ShouldBe(0);

        // Con las dos cosas, queda constancia en la cabecera.
        var resumen = await _versiones.GenerarVersionAsync(
            new GenerarVersionTareoRequest
            {
                PlantaId = PlantaP01, PeriodoId = _noviembre, Motivo = "Cierre con pendientes",
                AutorizarPendientes = true, AutorizadoPor = "jefa de planilla", MotivoAutorizacion = "El certificado llega el lunes"
            },
            "coordinador");

        resumen.PendientesAutorizados.ShouldBeGreaterThan(0);
        resumen.MotivoAutorizacion.ShouldBe("Autorizado por jefa de planilla: El certificado llega el lunes");
        var version = await LeerAsync(resumen.Id);
        version.Dias.Count(d => d.RequiereValidacion || d.Estado is EstadoTareo.Incompleto or EstadoTareo.PendienteValidacion)
            .ShouldBe(resumen.PendientesAutorizados);
        version.IntegridadVerificada().ShouldBeTrue();
    }

    [Fact]
    public async Task Autorizar_cuando_no_hay_pendientes_no_deja_constancia_de_una_autorizacion_que_no_ocurrio()
    {
        await PlantaCalculadaAsync();

        var resumen = await _versiones.GenerarVersionAsync(
            new GenerarVersionTareoRequest
            {
                PlantaId = PlantaP01, PeriodoId = _noviembre, Motivo = "m",
                AutorizarPendientes = true, AutorizadoPor = "jefe", MotivoAutorizacion = "por si acaso"
            },
            "coordinador");

        resumen.PendientesAutorizados.ShouldBe(0);
        resumen.MotivoAutorizacion.ShouldBeNull();
    }

    [Fact]
    public async Task Exige_motivo_usuario_y_acceso_a_la_planta()
    {
        await PlantaCalculadaAsync();

        (await RechazoAsync(Pedido(PlantaP01, _noviembre, "  "))).ShouldContain("motivo de la versión");
        (await Should.ThrowAsync<ReglaNegocioException>(() => _versiones.GenerarVersionAsync(Pedido(PlantaP01, _noviembre), " ")))
            .Message.ShouldContain("usuario");

        var sinAcceso = new ServicioVersionesTareo(_contexto, new AlcanceDePlantas(999));
        (await Should.ThrowAsync<ReglaNegocioException>(() => sinAcceso.GenerarVersionAsync(Pedido(PlantaP01, _noviembre), "x")))
            .Message.ShouldContain("acceso");
        await Should.ThrowAsync<RecursoNoEncontradoException>(() => GenerarAsync(periodo: 9999));
        (await ContarAsync("version_tareo")).ShouldBe(0);
    }

    // ═════════════════ otra planta, periodos cerrados, nocturno entre periodos ═════════════════

    [Fact]
    public async Task Los_cambios_de_otra_planta_no_bloquean_ni_entran_en_la_version()
    {
        var (marca, _) = await PlantaCalculadaAsync();
        var otra = await TrabajadorAsync(OtraPlanta, true, (_diu, D(7, 1), null));
        await RecalcularAsync(_noviembre);

        // Se cambia el turno de alguien de la OTRA planta sin recalcular: la suya queda desactualizada.
        await ProgramarAsync(_noc, D(11, 10), OtraPlanta, otra.Id);

        var v1 = await GenerarAsync(_noviembre);
        var version = await LeerAsync(v1.Id);
        version.Trabajadores.Select(t => t.TrabajadorId).ShouldNotContain(otra.Id);
        version.Dias.ShouldNotContain(d => d.TrabajadorId == otra.Id);
        version.Trabajadores.Select(t => t.TrabajadorId).ShouldContain(marca.Id);

        // La otra planta sí está bloqueada hasta recalcular, y su numeración es independiente.
        (await RechazoAsync(Pedido(OtraPlanta, _noviembre))).ShouldContain("no está al día");
        await RecalcularAsync(_noviembre);
        (await GenerarAsync(_noviembre, OtraPlanta)).Numero.ShouldBe(1);
        (await _versiones.ListarAsync(PlantaP01, _noviembre)).Select(v => v.Numero).ShouldBe([1]);
    }

    [Fact]
    public async Task Un_periodo_cerrado_admite_su_primera_version_pero_no_su_correccion()
    {
        await PlantaCalculadaAsync();
        var periodo = await _contexto.Periodos.SingleAsync(p => p.Id == _noviembre);
        periodo.Estado = EstadoPeriodo.Cerrado;
        periodo.CerradoEn = DateTime.Now;
        periodo.CerradoPor = "coordinador";
        await _contexto.SaveChangesAsync();

        // Congelar lo que ya está congelado no corrige nada.
        var v1 = await GenerarAsync(_noviembre);
        v1.Numero.ShouldBe(1);

        // Una segunda versión de un periodo cerrado sería una corrección: todavía no está habilitada.
        (await RechazoAsync(Pedido(PlantaP01, _noviembre, "Corrección"))).ShouldContain("corregir un periodo cerrado todavía no está habilitado");
        (await ContarAsync("version_tareo")).ShouldBe(1);
    }

    [Fact]
    public async Task Un_turno_nocturno_entre_periodos_bloquea_a_los_dos_hasta_recalcularlos()
    {
        // DIU, una noche aislada el 31/10 y DIU desde el 1/11.
        var t = await TrabajadorAsync(PlantaP01, true,
            (_diu, D(7, 1), D(10, 30)), (_noc, D(10, 31), D(10, 31)), (_diu, D(11, 1), null));
        await MarcarAsync(t.Id, H(10, 31, 18, 55), H(11, 1, 5, 25));
        await RecalcularAsync(_octubre);
        await RecalcularAsync(_noviembre);
        (await _contexto.TareosDiarios.AsNoTracking().Where(x => x.RequiereValidacion || x.Estado == EstadoTareo.Incompleto)
            .Select(x => x.Fecha.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " + x.Estado + " " + x.Observacion).ToListAsync()).ShouldBeEmpty();
        var octV1 = await GenerarAsync(_octubre);
        var novV1 = await GenerarAsync(_noviembre);
        octV1.Numero.ShouldBe(1);
        novV1.Numero.ShouldBe(1);

        // La noche del 31/10 se corrige a DIU: octubre cambia y la madrugada del 1/11 se repartía con esa noche.
        await ProgramarAsync(_diu, D(10, 31), PlantaP01, t.Id);
        (await RechazoAsync(Pedido(PlantaP01, _octubre, "Corrección 31/10"))).ShouldContain("no está al día");
        (await RechazoAsync(Pedido(PlantaP01, _noviembre, "Corrección 1/11"))).ShouldContain("no está al día");

        await RecalcularAsync(_octubre);
        await RecalcularAsync(_noviembre);

        // Con el 31/10 de día, la noche marcada y la madrugada del 1/11 quedan como marcas fuera de turno: son pendientes
        // reales. Ya no bloquean (F5-C1); aquí se congelan con autorización explícita para fijar que consta.

        var octV2 = await AutorizandoAsync(_octubre, "Corrección 31/10");
        var novV2 = await AutorizandoAsync(_noviembre, "Corrección 1/11");
        octV2.Numero.ShouldBe(2);
        novV2.Numero.ShouldBe(2);
        octV2.PendientesAutorizados.ShouldBeGreaterThan(0);

        // Las versiones anteriores quedaron como estaban.
        (await _versiones.VerificarIntegridadAsync(octV1.Id)).ShouldBeTrue();
        (await _versiones.VerificarIntegridadAsync(novV1.Id)).ShouldBeTrue();
        var primerDiaNov = async (long id) => (await LeerAsync(id)).Dias.Single(d => d.TrabajadorId == t.Id && d.Fecha == D(11, 1));
        var diaV1 = await primerDiaNov(novV1.Id);
        var diaV2 = await primerDiaNov(novV2.Id);
        diaV1.MarcacionesFueraVentana.ShouldBe(0, "en v1 la madrugada del 1/11 era la salida de la noche del 31/10");
        diaV2.MarcacionesFueraVentana.ShouldBe(1, "en v2 esa marca ya no es de ninguna jornada y el 1/11 la declara");
    }

    [Fact]
    public async Task Recalcular_solo_el_periodo_corregido_no_deja_pasar_al_vecino_y_nada_congelado_cambia()
    {
        // Antes de F5-B3.1 esto era un límite conocido: recalcular solo octubre hacía olvidar que el 1/11 se calculó con
        // la noche vieja del 31/10, y noviembre se congelaba con ese día. Ahora cada fila recuerda los turnos vecinos
        // con que se calculó.
        var t = await TrabajadorAsync(PlantaP01, true,
            (_diu, D(7, 1), D(10, 30)), (_noc, D(10, 31), D(10, 31)), (_diu, D(11, 1), null));
        await MarcarAsync(t.Id, H(10, 31, 18, 55), H(11, 1, 5, 25));
        await RecalcularAsync(_octubre);
        await RecalcularAsync(_noviembre);
        var octV1 = await GenerarAsync(_octubre);
        var novV1 = await GenerarAsync(_noviembre);
        var fotoOct = await LeerAsync(octV1.Id);
        var fotoNov = await LeerAsync(novV1.Id);
        var crudasAntes = await _contexto.MarcacionesCrudas.AsNoTracking().OrderBy(m => m.Id)
            .Select(m => new { m.Id, m.FechaHora, m.IdMarcador }).ToListAsync();

        await ProgramarAsync(_diu, D(10, 31), PlantaP01, t.Id);

        // Se recalcula SOLO octubre.
        await RecalcularAsync(_octubre);
        (await AutorizandoAsync(_octubre, "Corrección 31/10")).Numero.ShouldBe(2);

        // Noviembre sigue desactualizado aunque octubre ya esté al día: no se puede congelar.
        (await RechazoAsync(Pedido(PlantaP01, _noviembre, "Corrección 1/11"))).ShouldContain("no está al día");
        (await ContarAsync("version_tareo")).ShouldBe(3);

        // Recalcular noviembre lo actualiza y entonces sí se congela, con los datos nuevos del 1/11.
        await RecalcularAsync(_noviembre);
        var novV2 = await AutorizandoAsync(_noviembre, "Corrección 1/11");
        novV2.Numero.ShouldBe(2);

        // Las versiones anteriores y las marcaciones originales no cambiaron.
        (await _versiones.VerificarIntegridadAsync(octV1.Id)).ShouldBeTrue();
        (await _versiones.VerificarIntegridadAsync(novV1.Id)).ShouldBeTrue();
        (await LeerAsync(octV1.Id)).HuellaSnapshot.ShouldBe(fotoOct.HuellaSnapshot);
        (await LeerAsync(novV1.Id)).HuellaSnapshot.ShouldBe(fotoNov.HuellaSnapshot);
        (await _contexto.MarcacionesCrudas.AsNoTracking().OrderBy(m => m.Id)
            .Select(m => new { m.Id, m.FechaHora, m.IdMarcador }).ToListAsync()).ShouldBe(crudasAntes);
    }

    // ═════════════════ F5-C1: generar o reutilizar la versión final ═════════════════

    private Task<ResultadoGeneracionVersionTareo> GenerarOReutilizarAsync(
        long periodo,
        string motivo = "Primera versión",
        long planta = PlantaP01,
        ServicioVersionesTareo? servicio = null) =>
        (servicio ?? _versiones).GenerarOReutilizarAsync(Pedido(planta, periodo, motivo), "coordinador");

    private ServicioExportacionTareoHistorico Exportacion() =>
        new(_contexto, new AlcanceSinRestriccion(), new ControlMarcacion.Infrastructure.Reportes.ExportadorReportesExcel());

    private static Dictionary<string, string> Trazabilidad(byte[] contenido)
    {
        using var libro = new ClosedXML.Excel.XLWorkbook(new MemoryStream(contenido));
        var hoja = libro.Worksheet("Trazabilidad");
        var resultado = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var fila in hoja.RowsUsed())
        {
            var etiqueta = fila.Cell(1).GetString();
            if (!string.IsNullOrWhiteSpace(etiqueta))
            {
                resultado[etiqueta] = fila.Cell(2).GetString();
            }
        }

        return resultado;
    }

    private async Task<string> FotoDeTareoAsync() =>
        string.Join(
            "\n",
            (await _contexto.TareosDiarios.AsNoTracking().OrderBy(t => t.Id)
                .Select(t => new
                {
                    t.Id, t.TrabajadorId, t.Fecha, t.Estado, t.CalculadoEn, t.MinutosTrabajados, t.MinutosOrdinarios,
                    t.MinutosExtra25, t.MinutosExtra35, t.MinutosTardanza, t.RequiereValidacion, t.Observacion
                }).ToListAsync()).Select(x => x.ToString()));

    [Fact]
    public async Task C1_genera_la_v1_con_el_tareo_actualizado_y_el_resultado_dice_que_es_nueva()
    {
        await PlantaCalculadaAsync();

        var resultado = await GenerarOReutilizarAsync(_noviembre);

        resultado.Creada.ShouldBeTrue();
        resultado.Version.Numero.ShouldBe(1);
        resultado.Version.PeriodoCodigo.ShouldBe("2026-11");
        resultado.Version.PlantaId.ShouldBe(PlantaP01);
        resultado.Advertencias.DiasPendientes.ShouldBe(0);
        resultado.Advertencias.DiasPendientesValidacion.ShouldBe(0);
        (await _versiones.VerificarIntegridadAsync(resultado.Version.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task C1_con_incidencias_pendientes_genera_igual_las_declara_y_no_las_da_por_autorizadas()
    {
        await PlantaCalculadaAsync();
        var pendiente = await TrabajadorAsync(PlantaP01, true, (_diu, D(7, 1), null));
        await MarcarAsync(pendiente.Id, H(11, 5, 17, 30));
        await RecalcularAsync(_noviembre);

        var resultado = await GenerarOReutilizarAsync(_noviembre);

        resultado.Creada.ShouldBeTrue();
        resultado.Advertencias.Hay.ShouldBeTrue();
        resultado.Advertencias.DiasPendientes.ShouldBeGreaterThan(0);
        resultado.Version.PendientesAutorizados.ShouldBe(0);
        resultado.Version.MotivoAutorizacion.ShouldBeNull();

        // El día conserva su situación real: sigue pendiente en la versión, no se volvió falta ni presencia.
        var version = await LeerAsync(resultado.Version.Id);
        var dia = version.Dias.Single(d => d.TrabajadorId == pendiente.Id && d.Fecha == D(11, 5));
        (dia.RequiereValidacion || dia.Estado is EstadoTareo.Incompleto or EstadoTareo.PendienteValidacion).ShouldBeTrue();

        // El Excel lo declara y aclara que no fue autorizado.
        var archivo = await Exportacion().ExportarVersionAsync(resultado.Version.Id, "coordinador");
        var traza = Trazabilidad(archivo.Contenido);
        traza["Días pendientes en total (sin repetir)"].ShouldBe(resultado.Advertencias.DiasPendientes.ToString(CultureInfo.InvariantCulture));
        traza["Días con pendientes autorizados"].ShouldBe("0");
        traza.Keys.ShouldContain(k => k.Contains("NO fueron autorizados", StringComparison.Ordinal));
    }

    [Fact]
    public async Task C1_un_trabajador_sin_marcaciones_se_conserva_como_calculado_y_se_advierte_sin_inventar_resultados()
    {
        var (_, sinMarcas) = await PlantaCalculadaAsync();

        var resultado = await GenerarOReutilizarAsync(_noviembre);

        resultado.Advertencias.TrabajadoresSinMarcaciones.ShouldBe(1);

        // Sus días en la versión son exactamente los que calculó el motor: ni más, ni menos, ni otro estado.
        var version = await LeerAsync(resultado.Version.Id);
        var enVersion = version.Dias.Where(d => d.TrabajadorId == sinMarcas.Id)
            .OrderBy(d => d.Fecha).Select(d => (d.Fecha, d.Estado, d.MinutosTrabajados, d.RequiereValidacion)).ToList();
        var enTareo = (await _contexto.TareosDiarios.AsNoTracking().Where(t => t.TrabajadorId == sinMarcas.Id).ToListAsync())
            .OrderBy(t => t.Fecha).Select(t => (t.Fecha, t.Estado, t.MinutosTrabajados, t.RequiereValidacion)).ToList();
        enVersion.Count.ShouldBe(30);
        enVersion.ShouldBe(enTareo);
        enVersion.ShouldAllBe(d => d.MinutosTrabajados == 0);
    }

    [Fact]
    public async Task C1_rechaza_generar_con_resultados_desactualizados_y_no_toca_nada()
    {
        var (marca, _) = await PlantaCalculadaAsync();

        // Cambia la programación del turno sin recalcular: el tareo guardado ya no refleja las entradas.
        await ProgramarAsync(_noc, D(11, 10), PlantaP01, marca.Id);
        var antes = await FotoDeTareoAsync();

        var mensaje = (await Should.ThrowAsync<ReglaNegocioException>(() => GenerarOReutilizarAsync(_noviembre))).Message;

        mensaje.ShouldContain("no está al día");
        (await ContarAsync("version_tareo")).ShouldBe(0);
        (await FotoDeTareoAsync()).ShouldBe(antes);

        // Recalcular es lo que lo destraba.
        await RecalcularAsync(_noviembre);
        (await GenerarOReutilizarAsync(_noviembre)).Creada.ShouldBeTrue();
    }

    [Fact]
    public async Task C1_sin_cambios_reutiliza_la_version_existente_aunque_se_recalcule()
    {
        await PlantaCalculadaAsync();
        var primera = await GenerarOReutilizarAsync(_noviembre);

        var segunda = await GenerarOReutilizarAsync(_noviembre, "otra vez");
        await RecalcularAsync(_noviembre); // cambia CalculadoEn, no los resultados
        var tercera = await GenerarOReutilizarAsync(_noviembre, "y otra");

        primera.Creada.ShouldBeTrue();
        segunda.Creada.ShouldBeFalse();
        tercera.Creada.ShouldBeFalse();
        segunda.Version.Id.ShouldBe(primera.Version.Id);
        tercera.Version.Id.ShouldBe(primera.Version.Id);
        tercera.Version.Motivo.ShouldBe("Primera versión", "se reutiliza tal cual: el motivo nuevo no la reescribe");
        (await ContarAsync("version_tareo")).ShouldBe(1);
        (await _versiones.ListarAsync(PlantaP01, _noviembre)).Select(v => v.Numero).ShouldBe([1]);
    }

    [Fact]
    public async Task C1_crea_la_v2_tras_corregir_y_recalcular_y_conserva_la_v1()
    {
        var (_, sinMarcas) = await PlantaCalculadaAsync();
        var v1 = await GenerarOReutilizarAsync(_noviembre);
        var fotoV1 = await LeerAsync(v1.Version.Id);

        // La corrección: alguien sí marcó. Cambia el resultado, así que nace la v2.
        await MarcarAsync(sinMarcas.Id, H(11, 5, 7, 0), H(11, 5, 19, 0));
        await RecalcularAsync(_noviembre);
        var v2 = await GenerarOReutilizarAsync(_noviembre, "Se cargó el archivo que faltaba");

        v2.Creada.ShouldBeTrue();
        v2.Version.Numero.ShouldBe(2);
        v2.Version.Id.ShouldNotBe(v1.Version.Id);
        v2.Advertencias.TrabajadoresSinMarcaciones.ShouldBe(0);
        (await _versiones.ListarAsync(PlantaP01, _noviembre)).Select(v => v.Numero).ShouldBe([2, 1]);

        (await _versiones.VerificarIntegridadAsync(v1.Version.Id)).ShouldBeTrue();
        (await LeerAsync(v1.Version.Id)).HuellaSnapshot.ShouldBe(fotoV1.HuellaSnapshot);
    }

    [Fact]
    public async Task C1_la_descarga_de_la_v1_sigue_siendo_la_v1_despues_de_existir_la_v2()
    {
        var (_, sinMarcas) = await PlantaCalculadaAsync();
        var v1 = await GenerarOReutilizarAsync(_noviembre);
        var antes = await Exportacion().ExportarVersionAsync(v1.Version.Id, "coordinador");

        await MarcarAsync(sinMarcas.Id, H(11, 5, 7, 0), H(11, 5, 19, 0));
        await RecalcularAsync(_noviembre);
        var v2 = await GenerarOReutilizarAsync(_noviembre, "corrección");

        var despues = await Exportacion().ExportarVersionAsync(v1.Version.Id, "coordinador");
        var archivoV2 = await Exportacion().ExportarVersionAsync(v2.Version.Id, "coordinador");

        despues.NombreArchivo.ShouldEndWith("_v1.xlsx");
        archivoV2.NombreArchivo.ShouldEndWith("_v2.xlsx");
        var trazaV1 = Trazabilidad(despues.Contenido);
        trazaV1["Versión"].ShouldBe("1");
        trazaV1["Huella de la versión"].ShouldBe(v1.Version.HuellaSnapshot);
        trazaV1["Huella de resultados"].ShouldBe(Trazabilidad(antes.Contenido)["Huella de resultados"]);
        Trazabilidad(archivoV2.Contenido)["Huella de resultados"].ShouldNotBe(trazaV1["Huella de resultados"]);
    }

    [Fact]
    public async Task C1_otra_planta_no_puede_generar_ni_ver_las_advertencias_y_no_se_escribe_nada()
    {
        await PlantaCalculadaAsync();
        var propia = await GenerarOReutilizarAsync(_noviembre);
        var versionesAntes = await ContarAsync("version_tareo");

        var ajeno = new ServicioVersionesTareo(_contexto, new AlcanceDePlantas(999));
        (await Should.ThrowAsync<ReglaNegocioException>(() => GenerarOReutilizarAsync(_noviembre, "x", servicio: ajeno)))
            .Message.ShouldContain("acceso");
        (await Should.ThrowAsync<ReglaNegocioException>(() => ajeno.AdvertenciasAsync(propia.Version.Id)))
            .Message.ShouldContain("acceso");
        await Should.ThrowAsync<RecursoNoEncontradoException>(() => _versiones.AdvertenciasAsync(9999));

        (await ContarAsync("version_tareo")).ShouldBe(versionesAntes);

        // Con acceso a su planta sí funciona.
        var propio = new ServicioVersionesTareo(_contexto, new AlcanceDePlantas(PlantaP01));
        (await propio.AdvertenciasAsync(propia.Version.Id)).ShouldBe(propia.Advertencias);
    }

    [Fact]
    public async Task C1_generar_o_reutilizar_no_modifica_ninguna_fila_del_tareo_de_trabajo()
    {
        await PlantaCalculadaAsync();
        var pendiente = await TrabajadorAsync(PlantaP01, true, (_diu, D(7, 1), null));
        await MarcarAsync(pendiente.Id, H(11, 5, 17, 30));
        await RecalcularAsync(_noviembre);
        var antes = await FotoDeTareoAsync();

        await GenerarOReutilizarAsync(_noviembre);
        await GenerarOReutilizarAsync(_noviembre, "repetida");
        await Should.ThrowAsync<ReglaNegocioException>(
            () => new ServicioVersionesTareo(_contexto, new AlcanceDePlantas(999)).GenerarOReutilizarAsync(Pedido(PlantaP01, _noviembre), "x"));

        (await FotoDeTareoAsync()).ShouldBe(antes);
    }

    [Fact]
    public async Task C1_las_cifras_de_la_version_final_coinciden_con_las_del_tareo_de_trabajo_del_mismo_calculo()
    {
        await PlantaCalculadaAsync();
        var pendiente = await TrabajadorAsync(PlantaP01, true, (_diu, D(7, 1), null));
        await MarcarAsync(pendiente.Id, H(11, 5, 17, 30));
        await RecalcularAsync(_noviembre);

        var resultado = await GenerarOReutilizarAsync(_noviembre);

        var version = await LeerAsync(resultado.Version.Id);
        var ids = version.Trabajadores.Select(t => t.TrabajadorId).ToList();
        var tareo = await _contexto.TareosDiarios.AsNoTracking()
            .Where(t => ids.Contains(t.TrabajadorId) && t.Fecha >= D(11, 1) && t.Fecha <= D(11, 30)).ToListAsync();

        version.Dias.Count.ShouldBe(tareo.Count);
        version.Dias.Sum(d => d.MinutosTrabajados).ShouldBe(tareo.Sum(t => t.MinutosTrabajados));
        version.Dias.Sum(d => d.MinutosOrdinarios).ShouldBe(tareo.Sum(t => t.MinutosOrdinarios));
        version.Dias.Sum(d => d.MinutosExtra25).ShouldBe(tareo.Sum(t => t.MinutosExtra25));
        version.Dias.Sum(d => d.MinutosExtra35).ShouldBe(tareo.Sum(t => t.MinutosExtra35));
        version.Dias.Sum(d => d.MinutosNocturnos).ShouldBe(tareo.Sum(t => t.MinutosNocturnos));
        version.Dias.Sum(d => d.MinutosTardanza).ShouldBe(tareo.Sum(t => t.MinutosTardanza));
        version.Dias.Sum(d => d.MinutosSalidaAnticipada).ShouldBe(tareo.Sum(t => t.MinutosSalidaAnticipada));
        version.Dias.GroupBy(d => d.Estado).ToDictionary(g => g.Key, g => g.Count())
            .ShouldBe(tareo.GroupBy(t => t.Estado).ToDictionary(g => g.Key, g => g.Count()));
        tareo.Count(t => t.RequiereValidacion).ShouldBe(version.Dias.Count(d => d.RequiereValidacion));

        // Fila por fila: ningún día cambió de resultado al congelarse.
        foreach (var dia in version.Dias)
        {
            var origen = tareo.Single(t => t.TrabajadorId == dia.TrabajadorId && t.Fecha == dia.Fecha);
            (dia.Estado, dia.MinutosTrabajados, dia.MinutosOrdinarios, dia.MinutosExtra25, dia.MinutosExtra35, dia.MinutosTardanza)
                .ShouldBe((origen.Estado, origen.MinutosTrabajados, origen.MinutosOrdinarios, origen.MinutosExtra25, origen.MinutosExtra35, origen.MinutosTardanza));
        }
    }

    [Fact]
    public async Task C1_un_periodo_cerrado_devuelve_su_version_sin_cambios_pero_no_admite_una_correccion()
    {
        await PlantaCalculadaAsync();
        var v1 = await GenerarOReutilizarAsync(_noviembre);
        var periodo = await _contexto.Periodos.SingleAsync(p => p.Id == _noviembre);
        periodo.Estado = EstadoPeriodo.Cerrado;
        periodo.CerradoEn = DateTime.Now;
        periodo.CerradoPor = "coordinador";
        await _contexto.SaveChangesAsync();

        var otra = await GenerarOReutilizarAsync(_noviembre, "consulta");

        otra.Creada.ShouldBeFalse();
        otra.Version.Id.ShouldBe(v1.Version.Id);
        (await ContarAsync("version_tareo")).ShouldBe(1);
    }

    // ═════════════════ concurrencia y transacción ═════════════════

    [Fact]
    public async Task Dos_generaciones_simultaneas_de_lo_mismo_dejan_una_sola_version()
    {
        await PlantaCalculadaAsync();
        await using var otro = NuevoContexto();
        var otroServicio = new ServicioVersionesTareo(otro, new AlcanceSinRestriccion());

        var resultados = await Task.WhenAll(
            Intentar(() => _versiones.GenerarVersionAsync(Pedido(PlantaP01, _noviembre), "ana")),
            Intentar(() => otroServicio.GenerarVersionAsync(Pedido(PlantaP01, _noviembre), "beto")));

        resultados.Count(r => r.Version is not null).ShouldBe(1);
        resultados.Single(r => r.Error is not null).Error!.Message.ShouldContain("no cambió desde la versión 1");
        (await ContarAsync("version_tareo")).ShouldBe(1);
        (await _versiones.ListarAsync(PlantaP01, _noviembre)).Single().Numero.ShouldBe(1);
    }

    [Fact]
    public async Task Dos_plantas_simultaneas_se_numeran_por_separado()
    {
        await PlantaCalculadaAsync();
        await TrabajadorAsync(OtraPlanta, true, (_diu, D(7, 1), null));
        await RecalcularAsync(_noviembre);
        await using var otro = NuevoContexto();
        var otroServicio = new ServicioVersionesTareo(otro, new AlcanceSinRestriccion());

        var resultados = await Task.WhenAll(
            _versiones.GenerarVersionAsync(Pedido(PlantaP01, _noviembre), "ana"),
            otroServicio.GenerarVersionAsync(Pedido(OtraPlanta, _noviembre), "beto"));

        resultados.ShouldAllBe(r => r.Numero == 1);
        (await ContarAsync("version_tareo")).ShouldBe(2);
    }

    [Fact]
    public async Task Si_algo_falla_a_mitad_de_la_escritura_no_queda_nada_a_medias()
    {
        await PlantaCalculadaAsync();

        // La cabecera y el padrón se insertan antes que los días: la falla llega con la transacción abierta.
        _falla.Activa = true;
        var falla = await Should.ThrowAsync<DbUpdateException>(() => GenerarAsync(_noviembre));
        falla.GetBaseException().Message.ShouldContain("Falla simulada");
        _falla.Activa = false;

        foreach (var tabla in new[] { "version_tareo", "version_tareo_trabajador", "version_tareo_dia", "version_tareo_anexo" })
        {
            (await ContarAsync(tabla)).ShouldBe(0, $"{tabla} debe quedar vacía tras el rollback");
        }

        // La numeración no se consumió y el periodo sigue como estaba: el reintento da la v1.
        var v1 = await GenerarAsync(_noviembre);
        v1.Numero.ShouldBe(1);
        (await _versiones.VerificarIntegridadAsync(v1.Id)).ShouldBeTrue();
        (await _contexto.Periodos.AsNoTracking().SingleAsync(p => p.Id == _noviembre)).Estado.ShouldBe(EstadoPeriodo.Abierto);
    }

    private static async Task<(VersionTareoResumen? Version, ReglaNegocioException? Error)> Intentar(
        Func<Task<VersionTareoResumen>> accion)
    {
        try
        {
            return (await accion(), null);
        }
        catch (ReglaNegocioException error)
        {
            return (null, error);
        }
    }

    // ═════════════════ datos sensibles ═════════════════

    [Fact]
    public async Task Los_anexos_se_congelan_sin_diagnostico_y_nada_sensible_nuevo_llega_a_las_tablas()
    {
        var (marca, _) = await PlantaCalculadaAsync();
        _contexto.SolicitudesAusencia.Add(new SolicitudAusencia
        {
            TrabajadorId = marca.Id, TipoAusenciaId = 2, FechaInicio = D(11, 10), FechaFin = D(11, 14),
            Estado = EstadoSolicitud.Aprobada, Contingencia = Contingencia.EnfermedadComun,
            Diagnostico = "DIAGNOSTICO-CONFIDENCIAL-XYZ", CentroAtencion = CentroAtencion.Essalud
        });
        await _contexto.SaveChangesAsync();

        var resumen = await GenerarAsync(_noviembre);
        var version = await LeerAsync(resumen.Id);

        var anexo = version.Anexos.ShouldHaveSingleItem();
        anexo.Tipo.ShouldBe(TipoAnexoTareo.DescansoMedico);
        anexo.TrabajadorId.ShouldBe(marca.Id);
        anexo.DiasEnElMes.ShouldBe(5);
        anexo.Contingencia.ShouldBe("ENFERMEDAD COMUN");
        anexo.CentroAtencion.ShouldBe("ESSALUD");

        // El diagnóstico no está en ninguna columna de texto de las cinco tablas.
        var conexion = _contexto.Database.GetDbConnection();
        if (conexion.State != System.Data.ConnectionState.Open)
        {
            await conexion.OpenAsync();
        }

        foreach (var tabla in new[] { "version_tareo", "version_tareo_trabajador", "version_tareo_dia", "version_tareo_anexo", "entrega_version_tareo" })
        {
            await using var columnas = conexion.CreateCommand();
            columnas.CommandText = $"SELECT name FROM pragma_table_info('{tabla}') WHERE type = 'TEXT'";
            var nombres = new List<string>();
            await using (var lector = await columnas.ExecuteReaderAsync())
            {
                while (await lector.ReadAsync())
                {
                    nombres.Add(lector.GetString(0));
                }
            }

            foreach (var columna in nombres)
            {
                await using var buscar = conexion.CreateCommand();
                buscar.CommandText = $"SELECT COUNT(*) FROM {tabla} WHERE {columna} LIKE '%CONFIDENCIAL%'";
                Convert.ToInt64(await buscar.ExecuteScalarAsync(), CultureInfo.InvariantCulture)
                    .ShouldBe(0L, $"{tabla}.{columna}");
            }
        }
    }

    // ═════════════════ esquema migrado ═════════════════

    [Fact]
    public async Task Sobre_el_esquema_migrado_con_triggers_la_generacion_y_el_recalculo_posterior_funcionan()
    {
        var ruta = Path.Combine(Path.GetTempPath(), $"control-marcacion-versiones-b3-migrada-{Guid.NewGuid():N}.db");
        try
        {
            await using (var migrada = new MarcacionDbContext(new DbContextOptionsBuilder<MarcacionDbContext>()
                             .UseSqlite($"Data Source={ruta}").Options))
            {
                await Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions
                    .GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(migrada).MigrateAsync();
                migrada.Periodos.Add(Periodo("2026-11", D(11, 1), D(11, 30)));
                migrada.EquiposMarcador.Add(new EquipoMarcador { Codigo = "P01-A", Nombre = "Planta 1", PlantaId = PlantaP01, Activo = true });
                await migrada.SaveChangesAsync();
                var periodo = await migrada.Periodos.AsNoTracking().SingleAsync(p => p.Codigo == "2026-11");
                var diu = await migrada.Turnos.AsNoTracking().FirstAsync(t => t.Codigo == "DIU");
                var trabajador = new Trabajador
                {
                    TipoDocumentoId = 1, NumeroDocumento = "39999999", ApellidoPaterno = "MIGRADA", ApellidoMaterno = "B3",
                    Nombres = "PRUEBA", Sexo = Sexo.Masculino, EmpresaId = 2, TipoPlanilla = TipoPlanilla.Obrero,
                    PlantaId = PlantaP01, PuestoId = 1, FechaIngreso = IngresoBase
                };
                trabajador.AsignacionesTurno.Add(new AsignacionTurno { TurnoId = diu.Id, FechaInicio = D(7, 1) });
                trabajador.AbrirVinculo("test");
                migrada.Trabajadores.Add(trabajador);
                await migrada.SaveChangesAsync();

                var calculo = new ServicioCalculoTareo(migrada, new AlcanceSinRestriccion(), CoberturaDePrueba.TodoCargado(),
                    NullLogger<ServicioCalculoTareo>.Instance);
                await calculo.RecalcularPeriodoAsync(periodo.Id, "test", CancellationToken.None);

                var servicio = new ServicioVersionesTareo(migrada, new AlcanceSinRestriccion());
                var v1 = await servicio.GenerarVersionAsync(Pedido(PlantaP01, periodo.Id), "coordinador");
                v1.Numero.ShouldBe(1);

                // Los triggers (INSERT libre, UPDATE/DELETE no) no estorban al recálculo del tareo de trabajo.
                await calculo.RecalcularPeriodoAsync(periodo.Id, "test", CancellationToken.None);
                (await servicio.VerificarIntegridadAsync(v1.Id)).ShouldBeTrue();
                await Should.ThrowAsync<SqliteException>(() =>
                    migrada.Database.ExecuteSqlRawAsync("UPDATE version_tareo SET motivo = 'x'"));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var archivo in new[] { ruta, $"{ruta}-wal", $"{ruta}-shm" })
            {
                if (File.Exists(archivo))
                {
                    File.Delete(archivo);
                }
            }
        }
    }

    // ───────────── falla simulada ─────────────

    /// <summary>Hace fallar el INSERT de los días de la versión para probar el rollback íntegro.</summary>
    private sealed class FallaAlInsertarDias : DbCommandInterceptor
    {
        public bool Activa { get; set; }

        private void Revisar(DbCommand comando)
        {
            if (Activa && comando.CommandText.Contains("INSERT INTO \"version_tareo_dia\"", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Falla simulada al insertar los días de la versión.");
            }
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand comando, CommandEventData datos, InterceptionResult<int> resultado)
        {
            Revisar(comando);
            return resultado;
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand comando, CommandEventData datos, InterceptionResult<DbDataReader> resultado)
        {
            Revisar(comando);
            return resultado;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand comando, CommandEventData datos, InterceptionResult<int> resultado, CancellationToken cancelacion = default)
        {
            Revisar(comando);
            return ValueTask.FromResult(resultado);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand comando, CommandEventData datos, InterceptionResult<DbDataReader> resultado, CancellationToken cancelacion = default)
        {
            Revisar(comando);
            return ValueTask.FromResult(resultado);
        }
    }
}
#pragma warning restore CA1001
