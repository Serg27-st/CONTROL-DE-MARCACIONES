using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Personal;
using ControlMarcacion.Application.Personal.Dto;
using ControlMarcacion.Application.Programacion.Dto;
using ControlMarcacion.Application.Reportes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Marcaciones;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Domain.Reportes;
using ControlMarcacion.Domain.Solicitudes;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Consultas;
using ControlMarcacion.Infrastructure.Persistencia.Repositorios;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using ControlMarcacion.Infrastructure.Programacion;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;
using Xunit.Abstractions;

namespace ControlMarcacion.Infrastructure.Tests.Programacion;

/// <summary>
/// Fase 4: qué días del tareo de trabajo requieren recálculo tras un cambio efectivo de
/// programación (individual, masiva o de cuadrilla). Todo con el cálculo real del tareo sobre una
/// base SQLite temporal con ruta explícita; no se toca ninguna base real.
/// </summary>
/// <remarks>
/// El mecanismo compara, por trabajador y fecha, el turno con que quedó calculada cada fila con
/// el que la programación de hoy resuelve para esa fecha. Estas pruebas fijan lo que debe y lo
/// que no debe marcar. Nada de esto calcula dinero: el tareo son minutos y estados.
/// </remarks>
public sealed class DeteccionTareosAfectadosTests : IDisposable
{
    private const long PlantaP01 = 3;
    private static readonly DateOnly IngresoBase = new(2020, 1, 1);

    private readonly string _ruta = Path.Combine(
        Path.GetTempPath(), $"control-marcacion-fase4-{Guid.NewGuid():N}.db");

    private readonly MarcacionDbContext _contexto;
    private readonly ServicioCalculoTareo _calculo;
    private readonly long _diu;
    private readonly long _noc;
    private readonly long _tarde;
    private readonly long _equipo;
    private readonly long _octubre;
    private readonly long _noviembre;
    private readonly long _diciembre;
    private int _documento = 70000000;
    private int _marcador = 900;
    private readonly ContadorSelect _sql = new();
    private readonly ITestOutputHelper _salida;

    public DeteccionTareosAfectadosTests(ITestOutputHelper salida)
    {
        _salida = salida;
        _contexto = new MarcacionDbContext(new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseSqlite($"Data Source={_ruta}").AddInterceptors(_sql).Options);
        _contexto.Database.EnsureCreated();

        _diu = _contexto.Turnos.First(t => t.Codigo == "DIU").Id;
        _noc = _contexto.Turnos.First(t => t.Codigo == "NOC").Id;

        // Un tercer turno diurno de tarde (13:00-21:00): su ventana de salida no alcanza a ningún otro.
        var tarde = new Turno
        {
            Codigo = "TRD", Nombre = "Tarde de prueba", HoraInicio = new TimeOnly(13, 0), HoraFin = new TimeOnly(21, 0),
            MinutosRefrigerio = 0, MinutosTolerancia = 0, MinutosAnticipacionEntrada = 15,
            MinutosAnticipacionSalida = 5, MinutosGraciaSalida = 0, MinutosJornadaOrdinaria = 480,
            DiasAplicables = DiasSemana.Todos, CreadoPor = "test"
        };
        tarde.Versiones.Add(VersionTurno.De(tarde, VersionTurno.VigenciaOriginal, "test"));
        _contexto.Turnos.Add(tarde);

        var equipo = new EquipoMarcador { Codigo = "P01-A", Nombre = "Planta 1", PlantaId = PlantaP01, Activo = true };
        _contexto.EquiposMarcador.Add(equipo);

        var octubre = Periodo("2026-10", new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31));
        var noviembre = Periodo("2026-11", new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));
        var diciembre = Periodo("2026-12", new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));
        _contexto.Periodos.AddRange(octubre, noviembre, diciembre);
        _contexto.SaveChanges();

        _tarde = tarde.Id;
        _equipo = equipo.Id;
        _octubre = octubre.Id;
        _noviembre = noviembre.Id;
        _diciembre = diciembre.Id;

        _calculo = new ServicioCalculoTareo(
            _contexto, new AlcanceSinRestriccion(), CoberturaDePrueba.TodoCargado(),
            NullLogger<ServicioCalculoTareo>.Instance);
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

    [Fact]
    public async Task B3A_detecta_configuracion_y_version_con_el_mismo_turno_y_acepta_reversion_exacta()
    {
        var fecha = D(11, 20);
        var trabajador = await TrabajadorAsync(false, (_diu, null, D(11, 1), null));
        await RecalcularAsync(_noviembre);
        var fila = await _contexto.TareosDiarios.AsNoTracking().SingleAsync(t => t.TrabajadorId == trabajador.Id && t.Fecha == fecha);
        var capturado = ContextoProgramacionTareo.Leer(fila.ContextoProgramacionJson)!;
        capturado.Propio.Parametros!.HoraFin.ShouldBe(new TimeOnly(17, 21));
        capturado.CalculadoEn.ShouldBe(fila.CalculadoEn);
        var version = await _contexto.VersionesTurno.SingleAsync(v => v.Id == capturado.Propio.VersionId);
        version.ModificadoPor = "administrativo";
        await _contexto.SaveChangesAsync();
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse();
        (await EstadoAsync(_noviembre)).EstaAlDia.ShouldBeTrue();

        version.HoraFin = new TimeOnly(17, 31);
        await _contexto.SaveChangesAsync();
        (await AfectadosAsync(_noviembre)).Dias.Single(d => d.Fecha == fecha).TurnoVigente.ShouldBe(_diu);
        version.HoraFin = new TimeOnly(17, 21);
        version.FechaFin = fecha.AddDays(-1);
        await _contexto.SaveChangesAsync();
        var turno = await _contexto.Turnos.SingleAsync(t => t.Id == _diu);
        var nueva = VersionTurno.De(turno, fecha, "prueba");
        nueva.HoraFin = new TimeOnly(17, 36);
        _contexto.VersionesTurno.Add(nueva);
        await _contexto.SaveChangesAsync();
        nueva.Id.ShouldNotBe(capturado.Propio.VersionId!.Value);
        (await AfectadosAsync(_noviembre)).Dias.Single(d => d.Fecha == fecha).TurnoVigente.ShouldBe(_diu);

        nueva.HoraFin = new TimeOnly(17, 21);
        await _contexto.SaveChangesAsync();
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse();
        (await EstadoAsync(_noviembre)).EstaAlDia.ShouldBeTrue();
    }

    [Fact]
    public async Task B3A_calculo_y_C2D_respetan_excepcion_y_membresia_en_temporal()
    {
        var cuadrillas = new ServicioCuadrillas(_contexto, new AlcanceSinRestriccion());
        var id = await cuadrillas.GuardarAsync(new GuardarCuadrillaRequest { Codigo = "B3A", Nombre = "B3A", PlantaId = PlantaP01 }, "test");
        var ciclo = new ProgramarCuadrillaRequest
        {
            CuadrillaId = id, Desde = D(11, 2), Modalidad = ModalidadProgramacionCuadrilla.Automatica,
            Tramos = [new TramoProgramadoRequest { TurnoId = _noc, Dias = 14 }]
        };
        await cuadrillas.ProgramarAsync(ciclo, "test");
        var temporal = ciclo with { Desde = D(11, 17), Hasta = D(11, 25), TipoVigencia = TipoVigenciaProgramacionCuadrilla.Temporal };
        await cuadrillas.ProgramarAsync(temporal, "test");
        var trabajador = await TrabajadorAsync(false, (null, id, D(11, 1), null));
        var fijo = await TrabajadorAsync(false, (_diu, null, D(11, 1), null));
        var baseId = trabajador.AsignacionesTurno.Single().Id;
        var excepcion = AutorizarFixture(trabajador, D(11, 19), D(11, 21), _diu);
        await _contexto.SaveChangesAsync();
        await RecalcularAsync(_noviembre);
        var dia = await _contexto.TareosDiarios.AsNoTracking().SingleAsync(t => t.TrabajadorId == trabajador.Id && t.Fecha == D(11, 20));
        var capturado = ContextoProgramacionTareo.Leer(dia.ContextoProgramacionJson)!.Propio;
        capturado.ExcepcionId.ShouldBe(excepcion.Id);
        capturado.AsignacionId.ShouldBe(baseId);
        dia.TurnoId.ShouldBe(_diu);
        var vuelta = await _contexto.TareosDiarios.AsNoTracking().SingleAsync(t => t.TrabajadorId == trabajador.Id && t.Fecha == D(11, 22));
        vuelta.TurnoId.ShouldBe(_noc);

        AutorizarFixture(fijo, D(11, 20), D(11, 20), _diu);
        await _contexto.SaveChangesAsync();
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse();

        var reemplazo = await cuadrillas.SustituirTemporalAsync(temporal with
        {
            Desde = D(11, 19), Hasta = D(11, 22), Tramos = [new TramoProgramadoRequest { TurnoId = _diu, Dias = 14 }]
        }, true, "test");
        var afectados = await AfectadosAsync(_noviembre);
        afectados.TrabajadorIds.ShouldContain(trabajador.Id);
        Fechas(afectados, trabajador.Id).ShouldContain(D(11, 22));
        Fechas(afectados, trabajador.Id).ShouldNotContain(D(11, 20));
        (await _contexto.ImpactosSustitucionCuadrilla.AsNoTracking().AnyAsync(i => i.SustitucionId == reemplazo.SustitucionId
            && i.TrabajadorId == trabajador.Id && i.Desde <= D(11, 20) && i.Hasta >= D(11, 20))).ShouldBeFalse();
        (await _contexto.AsignacionesTurno.AsNoTracking().SingleAsync(a => a.TrabajadorId == trabajador.Id)).Id.ShouldBe(baseId);
    }

    [Fact]
    public async Task B3A_lote_mantiene_cinco_SELECT_al_ampliar_trabajadores_y_fechas()
    {
        var ids = new List<long>();
        for (var i = 0; i < 12; i++)
        {
            ids.Add((await TrabajadorAsync(false, (_diu, null, D(11, 1), null))).Id);
        }

        var selector = new ResolvedorProgramacionEfectiva(_contexto);
        async Task<int> MedirAsync(long[] alcance, DateOnly fin)
        {
            _sql.Select = 0;
            return await ResolvedorProgramacionEfectiva.EnLecturaAsync(_contexto, async () =>
            {
                var lote = await selector.CargarAsync(alcance, D(11, 1), fin, default);
                foreach (var id in alcance)
                {
                    foreach (var fecha in Rango(D(11, 1), fin))
                    {
                        lote.Resolver(id, fecha, PlantaP01).TurnoId.ShouldBe(_diu);
                    }
                }

                return _sql.Select;
            }, default);
        }

        (await MedirAsync([ids[0]], D(11, 1))).ShouldBe(5);
        (await MedirAsync([.. ids], D(11, 30))).ShouldBe(5);
    }

    [Fact]
    public async Task B5_recalculo_completo_con_excepciones_mantiene_lecturas_por_lotes()
    {
        async Task SembrarAsync()
        {
            var trabajador = await TrabajadorAsync(false, (_diu, null, D(11, 1), null));
            AutorizarFixture(trabajador, D(11, 20), D(11, 20), _tarde);
            await _contexto.SaveChangesAsync();
        }

        async Task<(int Lecturas, int Dias, long Milisegundos)> MedirAsync(int trabajadores)
        {
            _contexto.ChangeTracker.Clear();
            _sql.Select = 0;
            var inicio = Stopwatch.GetTimestamp();
            var resultado = await RecalcularAsync(_noviembre);
            var duracion = (long)Stopwatch.GetElapsedTime(inicio).TotalMilliseconds;
            resultado.TrabajadoresProcesados.ShouldBe(trabajadores);
            resultado.DiasCalculados.ShouldBe(trabajadores * 30);
            return (_sql.Select, resultado.DiasCalculados, duracion);
        }

        await SembrarAsync();
        await RecalcularAsync(_noviembre);
        var uno = await MedirAsync(1);
        for (var i = 1; i < 12; i++)
        {
            await SembrarAsync();
        }
        await RecalcularAsync(_noviembre);
        var doce = await MedirAsync(12);

        _salida.WriteLine($"B5 SQLite · 1 trabajador, {uno.Dias} días: {uno.Lecturas} SELECT, {uno.Milisegundos} ms");
        _salida.WriteLine($"B5 SQLite · 12 trabajadores, {doce.Dias} días: {doce.Lecturas} SELECT, {doce.Milisegundos} ms");
        uno.Lecturas.ShouldBeGreaterThan(0);
        doce.Lecturas.ShouldBe(uno.Lecturas);
    }

    [Fact]
    public async Task B5_cambio_de_refrigerio_del_turno_excepcional_invalida_solo_su_fecha()
    {
        var fecha = D(11, 20);
        var trabajador = await TrabajadorAsync(false, (_diu, null, D(11, 1), null));
        var excepcion = AutorizarFixture(trabajador, fecha, fecha, _tarde);
        await _contexto.SaveChangesAsync();
        await RecalcularAsync(_noviembre);
        var version = await _contexto.VersionesTurno.SingleAsync(v => v.TurnoId == _tarde && v.Activo);
        var minutos = version.MinutosRefrigerio;
        version.MinutosRefrigerio = minutos + 15;
        await _contexto.SaveChangesAsync();

        var cambio = (await AfectadosAsync(_noviembre)).Dias.ShouldHaveSingleItem();
        cambio.TrabajadorId.ShouldBe(trabajador.Id);
        cambio.Fecha.ShouldBe(fecha);
        cambio.TurnoVigente.ShouldBe(excepcion.TurnoId);
        cambio.PorContinuidadNocturna.ShouldBeFalse();
        version.MinutosRefrigerio = minutos;
        await _contexto.SaveChangesAsync();
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse();
        (await EstadoAsync(_noviembre)).EstaAlDia.ShouldBeTrue();
    }

    [Fact]
    public async Task B3A_indeterminado_no_habilita_cierre_y_recalculo_acredita_en_abierto()
    {
        await TrabajadorAsync(false, (_diu, null, D(11, 1), null));
        await RecalcularAsync(_noviembre);
        await _contexto.TareosDiarios.Where(t => t.PeriodoId == _noviembre)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ContextoProgramacionJson, (string?)null));
        _contexto.ChangeTracker.Clear();
        var indeterminado = await EstadoAsync(_noviembre);
        indeterminado.VigenciaIndeterminada.ShouldBeTrue();
        indeterminado.Vigencia.ShouldBe(VigenciaCalculoTareo.Indeterminada);
        indeterminado.EstaAlDia.ShouldBeFalse();
        var error = await Should.ThrowAsync<ReglaNegocioException>(() => new ServicioPeriodos(_contexto).CerrarAsync(_noviembre, "test"));
        error.Message.ShouldContain("indeterminada");
        await RecalcularAsync(_noviembre);
        await new ServicioPeriodos(_contexto).CerrarAsync(_noviembre, "test");
        await Should.ThrowAsync<PeriodoCerradoException>(() => RecalcularAsync(_noviembre));
    }

    [Fact]
    public async Task B3A_cambio_de_ventana_nocturna_detecta_el_vecino_sin_cambiar_su_turno()
    {
        var trabajador = await NocheDel31Async();
        var version = await _contexto.VersionesTurno.SingleAsync(v => v.TurnoId == _noc && v.Activo
            && v.FechaInicio <= D(10, 31) && (v.FechaFin == null || v.FechaFin >= D(10, 31)));
        version.HoraFin = new TimeOnly(0, 1);
        version.MinutosJornadaOrdinaria = 300;
        await _contexto.SaveChangesAsync();
        var vecino = (await AfectadosAsync(_noviembre)).Dias.Single(d => d.TrabajadorId == trabajador.Id);
        vecino.Fecha.ShouldBe(D(11, 1));
        vecino.PorContinuidadNocturna.ShouldBeTrue();
        vecino.TurnoCalculado.ShouldBe(vecino.TurnoVigente);
    }

    [Fact]
    public async Task B3A_cambio_concurrente_no_guarda_resultado_ni_contexto_de_otra_instantanea()
    {
        var trabajador = await TrabajadorAsync(false, (_diu, null, D(11, 1), null));
        await _contexto.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL");
        var pausa = new PausaDeCalculo();
        var conexion = new SqliteConnectionStringBuilder { DataSource = _ruta, DefaultTimeout = 1, Pooling = false };
        await using var otro = new MarcacionDbContext(new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseSqlite(conexion.ToString()).AddInterceptors(pausa).Options);
        var calculo = new ServicioCalculoTareo(otro, new AlcanceSinRestriccion(),
            CoberturaDePrueba.TodoCargado(), NullLogger<ServicioCalculoTareo>.Instance);
        var pendiente = calculo.RecalcularPeriodoAsync(_noviembre, "prueba");
        try
        {
            await pausa.AntesDeGuardar.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var version = await _contexto.VersionesTurno.SingleAsync(v => v.TurnoId == _diu && v.FechaFin == null);
            version.HoraFin = new TimeOnly(17, 31);
            await _contexto.SaveChangesAsync();
        }
        finally
        {
            pausa.Continuar.TrySetResult();
        }

        var error = await Should.ThrowAsync<ReglaNegocioException>(() => pendiente);
        error.Message.ShouldContain("No se guardó nada");
        (await _contexto.TareosDiarios.AnyAsync()).ShouldBeFalse();
        await RecalcularAsync(_noviembre);
        var fila = await _contexto.TareosDiarios.AsNoTracking().SingleAsync(t => t.TrabajadorId == trabajador.Id && t.Fecha == D(11, 20));
        ContextoProgramacionTareo.Leer(fila.ContextoProgramacionJson)!.Propio.Parametros!.HoraFin.ShouldBe(new TimeOnly(17, 31));
    }

    private sealed class PausaDeCalculo : SaveChangesInterceptor
    {
        internal TaskCompletionSource AntesDeGuardar { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Continuar { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            AntesDeGuardar.TrySetResult();
            await Continuar.Task.WaitAsync(cancellationToken);
            return result;
        }
    }

    private ExcepcionTurno AutorizarFixture(Trabajador trabajador, DateOnly desde, DateOnly hasta, long turno)
    {
        var excepcion = new ExcepcionTurno
        {
            TrabajadorId = trabajador.Id, PeriodoLaboralId = trabajador.PeriodosLaborales.Single().Id,
            PlantaId = PlantaP01, FechaInicio = desde, FechaFin = hasta, TurnoId = turno,
            AutorizadoPorUsuario = "coordinador", AutorizadoEn = DateTime.Now, MotivoAutorizacion = "SQLite temporal"
        };
        _contexto.ExcepcionesTurno.Add(excepcion);
        return excepcion;
    }

    private sealed class ContadorSelect : DbCommandInterceptor
    {
        internal int Select { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                Select++;
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private static Periodo Periodo(string codigo, DateOnly inicio, DateOnly fin) =>
        new() { Codigo = codigo, Nombre = codigo, FechaInicio = inicio, FechaFin = fin, Estado = EstadoPeriodo.Abierto };

    // ───────────── servicios ─────────────

    private ServicioProgramacionMasiva Masiva() =>
        new(_contexto, new AlcanceSinRestriccion(), new ServicioPeriodos(_contexto));

    private ServicioTrabajadores Fichas()
    {
        var alcance = new AlcanceSinRestriccion();
        return new ServicioTrabajadores(
            new TrabajadorRepository(_contexto),
            new ConsultaTrabajadores(_contexto, alcance),
            new ConsultaCatalogos(_contexto, new AlcanceSinRestriccion()),
            alcance,
            new ServicioMarcadores(_contexto),
            new ServicioPeriodos(_contexto));
    }

    private async Task<ResultadoProgramacionMasiva> MasivaAsync(long turno, DateOnly fecha, params long[] ids)
    {
        var servicio = Masiva();
        // Este archivo prueba qué tareos quedan desactualizados, no la conservación por defecto
        // (eso lo cubre ProgramacionMasivaTests): autoriza siempre el reemplazo.
        var solicitud = new SolicitudProgramacionMasiva(PlantaP01, turno, fecha, ids, AutorizarReemplazo: ids);
        var previsualizacion = await servicio.PrevisualizarAsync(solicitud);
        return await servicio.ConfirmarAsync(solicitud, previsualizacion.Hash, "coord");
    }

    private async Task IndividualAsync(long trabajadorId, long turno, DateOnly desde)
    {
        var fichas = Fichas();
        var ficha = await fichas.ObtenerAsync(trabajadorId, CancellationToken.None);
        await fichas.ActualizarAsync(
            new GuardarTrabajadorRequest
            {
                Id = trabajadorId,
                TipoDocumentoId = ficha.TipoDocumentoId,
                NumeroDocumento = ficha.NumeroDocumento,
                ApellidoPaterno = ficha.ApellidoPaterno,
                ApellidoMaterno = ficha.ApellidoMaterno,
                Nombres = ficha.Nombres,
                Sexo = ficha.Sexo,
                EmpresaId = ficha.EmpresaId,
                TipoPlanilla = ficha.TipoPlanilla,
                PlantaId = ficha.PlantaId,
                PuestoId = ficha.PuestoId,
                FechaIngreso = ficha.FechaIngreso,
                TurnoId = turno,
                TurnoVigenteDesde = desde
            },
            "coordinador",
            CancellationToken.None);
    }

    private Task<ResultadoRecalculo> RecalcularAsync(long periodoId) =>
        _calculo.RecalcularPeriodoAsync(periodoId, "test", CancellationToken.None);

    private async Task RecalcularTodoAsync()
    {
        await RecalcularAsync(_octubre);
        await RecalcularAsync(_noviembre);
        await RecalcularAsync(_diciembre);
    }

    private Task<TareosAfectados> AfectadosAsync(long periodoId) => _calculo.DetectarAfectadosAsync(periodoId);

    private async Task<EstadoCalculoTareo> EstadoAsync(long periodoId)
    {
        var periodo = await _contexto.Periodos.AsNoTracking().SingleAsync(p => p.Id == periodoId);
        var metadatos = await new ServicioReportes(_contexto, new AlcanceSinRestriccion())
            .ObtenerMetadatosAsync(
                new FiltroReporte { Alcance = AlcanceReporte.Periodo, PeriodoId = periodo.Id }, "prueba", CancellationToken.None);
        return metadatos.Calculo;
    }

    // ───────────── datos ─────────────

    private async Task<Trabajador> TrabajadorAsync(
        bool conMarcador = false,
        params (long? Turno, long? Cuadrilla, DateOnly Inicio, DateOnly? Fin)[] asignaciones)
    {
        var documento = (++_documento).ToString(CultureInfo.InvariantCulture);
        var t = new Trabajador
        {
            TipoDocumentoId = 1, NumeroDocumento = documento, ApellidoPaterno = "DETECCION",
            ApellidoMaterno = $"F4-{documento}", Nombres = "PRUEBA", Sexo = Sexo.Masculino, EmpresaId = 2,
            TipoPlanilla = TipoPlanilla.Obrero, PlantaId = PlantaP01, PuestoId = 1, FechaIngreso = IngresoBase
        };
        foreach (var (turno, cuadrilla, inicio, fin) in asignaciones)
        {
            t.AsignacionesTurno.Add(new AsignacionTurno
            {
                TurnoId = turno, CuadrillaId = cuadrilla, FechaInicio = inicio, FechaFin = fin
            });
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
            NombreArchivo = "f4.txt", EquipoId = _equipo,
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

    private static DateOnly D(int mes, int dia) => new(2026, mes, dia);

    private static DateTime H(int mes, int dia, int hora, int minuto) => new(2026, mes, dia, hora, minuto, 0);

    private static List<DateOnly> Fechas(TareosAfectados a, long trabajadorId) =>
        [.. a.Dias.Where(d => d.TrabajadorId == trabajadorId).Select(d => d.Fecha).Order()];

    private static List<DateOnly> Rango(DateOnly desde, DateOnly hasta) =>
        [.. Enumerable.Range(0, hasta.DayNumber - desde.DayNumber + 1).Select(i => desde.AddDays(i))];

    // ═════════════════ pruebas ═════════════════

    [Fact]
    public async Task Sin_tareo_calculado_no_hay_nada_que_recalcular()
    {
        await TrabajadorAsync(false, (_diu, null, D(7, 1), null));

        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse();
    }

    [Fact]
    public async Task Un_tareo_recien_calculado_esta_al_dia()
    {
        await TrabajadorAsync(false, (_diu, null, D(7, 1), null));
        await RecalcularTodoAsync();

        foreach (var periodo in new[] { _octubre, _noviembre, _diciembre })
        {
            (await AfectadosAsync(periodo)).Hay.ShouldBeFalse();
        }

        var estado = await EstadoAsync(_noviembre);
        estado.RequiereRecalculo.ShouldBeFalse();
        estado.EstaAlDia.ShouldBeTrue();
    }

    [Fact]
    public async Task DIU_a_NOC_marca_solo_al_trabajador_y_a_los_dias_cambiados_y_recalcular_lo_restablece()
    {
        var cambiado = await TrabajadorAsync(true, (_diu, null, D(7, 1), null));
        var ajeno = await TrabajadorAsync(true, (_diu, null, D(7, 1), null));

        // Noches desde el 6/11: antes del cambio se calculan como DIU y salen «Incompleto».
        await MarcarAsync(cambiado.Id,
            H(11, 4, 7, 0), H(11, 4, 19, 0), H(11, 9, 18, 55), H(11, 10, 5, 25));
        await RecalcularTodoAsync();
        var antes = await _contexto.TareosDiarios.AsNoTracking()
            .SingleAsync(t => t.TrabajadorId == cambiado.Id && t.Fecha == D(11, 9));
        antes.Estado.ShouldBe(EstadoTareo.Incompleto);
        antes.TurnoId.ShouldBe(_diu);

        (await MasivaAsync(_noc, D(11, 6), cambiado.Id)).Reemplazados.ShouldBe(1);

        var afectados = await AfectadosAsync(_noviembre);
        afectados.TrabajadorIds.ToList().ShouldBe([cambiado.Id], "el otro trabajador no cambió y no se invalida");
        Fechas(afectados, cambiado.Id).ShouldBe(Rango(D(11, 6), D(11, 30)),
            "desde la fecha efectiva hasta el fin del periodo; antes no se toca");
        afectados.Dias.ShouldAllBe(d => !d.PorContinuidadNocturna && d.TurnoCalculado == _diu && d.TurnoVigente == _noc);

        // El mismo cambio no afecta a los periodos anterior ni posterior sin días propios cambiados...
        (await AfectadosAsync(_octubre)).Hay.ShouldBeFalse();
        // ...pero sí a diciembre, porque la asignación NOC no termina.
        Fechas(await AfectadosAsync(_diciembre), cambiado.Id).ShouldBe(Rango(D(12, 1), D(12, 31)));

        // Lo ven los reportes (el flujo existente) y la portada.
        var estado = await EstadoAsync(_noviembre);
        estado.RequiereRecalculo.ShouldBeTrue();
        estado.Desactualizado.ShouldBeTrue();
        estado.EstaAlDia.ShouldBeFalse();
        estado.Advertencia.ShouldNotBeNull().ShouldStartWith("⚠️ Requiere recálculo");

        // Recalcular actualiza el resultado de trabajo y restablece la vigencia.
        await RecalcularTodoAsync();
        var despues = await _contexto.TareosDiarios.AsNoTracking()
            .SingleAsync(t => t.TrabajadorId == cambiado.Id && t.Fecha == D(11, 9));
        despues.TurnoId.ShouldBe(_noc);
        despues.Estado.ShouldBe(EstadoTareo.Puntual);
        despues.CalculadoEn.ShouldBeGreaterThan(antes.CalculadoEn);

        foreach (var periodo in new[] { _octubre, _noviembre, _diciembre })
        {
            (await AfectadosAsync(periodo)).Hay.ShouldBeFalse();
        }

        (await EstadoAsync(_noviembre)).RequiereRecalculo.ShouldBeFalse();
        _ = ajeno;
    }

    [Fact]
    public async Task Una_operacion_sin_efecto_o_fuera_de_lo_calculado_no_marca_nada()
    {
        var t = await TrabajadorAsync(false, (_diu, null, D(7, 1), null));
        await RecalcularAsync(_noviembre);

        // Mismo turno que ya rige: no cambia nada.
        (await MasivaAsync(_diu, D(11, 10), t.Id)).Programados.ShouldBe(0);
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse();
        (await EstadoAsync(_noviembre)).EstaAlDia.ShouldBeTrue();

        // Un cambio que rige desde diciembre toca la asignación abierta (que se solapa con
        // noviembre) pero no cambia el turno de ningún día de noviembre: noviembre sigue al día.
        (await MasivaAsync(_noc, D(12, 15), t.Id)).Reemplazados.ShouldBe(1);
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse();
        (await EstadoAsync(_noviembre)).EstaAlDia.ShouldBeTrue("no hay día de noviembre con otro turno");

        // Guardar la ficha con el mismo turno y fecha tampoco.
        await IndividualAsync(t.Id, _noc, D(12, 15));
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse();
    }

    [Fact]
    public async Task Una_correccion_retroactiva_sin_fin_afecta_a_los_dos_periodos_que_alcanza()
    {
        var t = await TrabajadorAsync(false, (_diu, null, D(7, 1), null));
        await RecalcularTodoAsync();

        (await MasivaAsync(_noc, D(10, 20), t.Id)).Reemplazados.ShouldBe(1);

        Fechas(await AfectadosAsync(_octubre), t.Id).ShouldBe(Rango(D(10, 20), D(10, 31)));
        Fechas(await AfectadosAsync(_noviembre), t.Id).ShouldBe(Rango(D(11, 1), D(11, 30)));

        // Recalcular solo octubre deja a noviembre pendiente: la vigencia es por periodo.
        await RecalcularAsync(_octubre);
        (await AfectadosAsync(_octubre)).Hay.ShouldBeFalse();
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeTrue();
        await RecalcularAsync(_noviembre);
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse();
    }

    [Fact]
    public async Task Una_correccion_retroactiva_acotada_solo_afecta_el_periodo_de_su_tramo()
    {
        // DIU hasta el 31/10 y NOC desde el 1/11. Se corrige el 10-31/10 a un turno de tarde.
        var t = await TrabajadorAsync(false, (_diu, null, D(7, 1), D(10, 31)), (_noc, null, D(11, 1), null));
        await RecalcularTodoAsync();

        (await MasivaAsync(_tarde, D(10, 10), t.Id)).Reemplazados.ShouldBe(1);

        Fechas(await AfectadosAsync(_octubre), t.Id).ShouldBe(Rango(D(10, 10), D(10, 31)));
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse(
            "el turno de tarde (sale a las 21:00) no alcanza la entrada del NOC del 1/11: no es continuidad");
        (await AfectadosAsync(_diciembre)).Hay.ShouldBeFalse();
    }

    [Fact]
    public async Task Un_cambio_individual_por_la_ficha_se_detecta_igual_que_uno_masivo()
    {
        var t = await TrabajadorAsync(false, (_diu, null, D(7, 1), null));
        await RecalcularAsync(_noviembre);

        await IndividualAsync(t.Id, _noc, D(11, 10));

        Fechas(await AfectadosAsync(_noviembre), t.Id).ShouldBe(Rango(D(11, 10), D(11, 30)));
    }

    [Fact]
    public async Task Un_cambio_de_cuadrilla_marca_solo_a_sus_integrantes()
    {
        var servicioCuadrillas = new ServicioCuadrillas(_contexto, new AlcanceSinRestriccion());
        var cuadrilla = await servicioCuadrillas.GuardarAsync(
            new GuardarCuadrillaRequest { Codigo = "A", Nombre = "Cuadrilla A", PlantaId = PlantaP01 },
            "test", CancellationToken.None);
        await servicioCuadrillas.ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = cuadrilla, Desde = D(11, 2),
                Tramos =
                [
                    new TramoProgramadoRequest { TurnoId = _diu, Dias = 7 },
                    new TramoProgramadoRequest { TurnoId = _noc, Dias = 7 }
                ]
            },
            "test", CancellationToken.None);

        var integrante = await TrabajadorAsync(false, ((long?)null, (long?)cuadrilla, D(7, 1), (DateOnly?)null));
        var fijo = await TrabajadorAsync(false, (_diu, null, D(7, 1), null));
        await RecalcularAsync(_noviembre);
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse();

        // Al reiniciar el ciclo el 9/11, los días 9-15 pasan de NOC a DIU.
        await servicioCuadrillas.ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = cuadrilla, Desde = D(11, 9),
                Fase = DecisionFaseRotacion.Reiniciar,
                Tramos =
                [
                    new TramoProgramadoRequest { TurnoId = _diu, Dias = 7 },
                    new TramoProgramadoRequest { TurnoId = _noc, Dias = 7 }
                ]
            },
            "test", CancellationToken.None);

        var afectados = await AfectadosAsync(_noviembre);
        afectados.TrabajadorIds.ToList().ShouldBe([integrante.Id], "quien tiene turno fijo no depende del ciclo");
        Fechas(afectados, integrante.Id).ShouldNotBeEmpty();
        Fechas(afectados, integrante.Id).ShouldAllBe(f => f >= D(11, 9));
        _ = fijo;

        await RecalcularAsync(_noviembre);
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse();
    }

    [Fact]
    public async Task Un_turno_nocturno_marca_al_dia_vecino_cuando_las_marcaciones_de_la_madrugada_se_reparten_distinto()
    {
        // NOC del 1 al 10/11 y DIU desde el 11/11. Se corrige el 10/11 (última noche) a DIU.
        var t = await TrabajadorAsync(false, (_noc, null, D(7, 1), D(11, 10)), (_diu, null, D(11, 11), null));
        await RecalcularAsync(_noviembre);

        (await MasivaAsync(_diu, D(11, 10), t.Id)).Reemplazados.ShouldBe(1);

        var afectados = await AfectadosAsync(_noviembre);
        var fechas = Fechas(afectados, t.Id);
        fechas.ShouldBe([D(11, 9), D(11, 10), D(11, 11)]);

        // El 10 cambió de turno (NOC→DIU). El 9 y el 11 conservan el suyo, pero su ventana de
        // madrugada se cruza con la del 10: sus marcaciones se reparten distinto.
        afectados.Dias.Single(d => d.Fecha == D(11, 10)).PorContinuidadNocturna.ShouldBeFalse();
        afectados.Dias.Single(d => d.Fecha == D(11, 9)).PorContinuidadNocturna.ShouldBeTrue();
        afectados.Dias.Single(d => d.Fecha == D(11, 11)).PorContinuidadNocturna.ShouldBeTrue();
        afectados.Dias.Single(d => d.Fecha == D(11, 9)).TurnoCalculado.ShouldBe(_noc);
        afectados.Dias.Single(d => d.Fecha == D(11, 9)).TurnoVigente.ShouldBe(_noc);

        await RecalcularAsync(_noviembre);
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse();
    }

    [Fact]
    public async Task Un_turno_nocturno_en_el_ultimo_dia_de_un_periodo_marca_el_primero_del_siguiente()
    {
        // DIU, una noche aislada el 31/10 y DIU desde el 1/11. Se corrige el 31/10 a DIU.
        var t = await TrabajadorAsync(false,
            (_diu, null, D(7, 1), D(10, 30)), (_noc, null, D(10, 31), D(10, 31)), (_diu, null, D(11, 1), null));
        await RecalcularTodoAsync();

        (await MasivaAsync(_diu, D(10, 31), t.Id)).Reemplazados.ShouldBe(1);

        Fechas(await AfectadosAsync(_octubre), t.Id).ShouldBe([D(10, 31)]);
        var noviembre = await AfectadosAsync(_noviembre);
        Fechas(noviembre, t.Id).ShouldBe([D(11, 1)], "su turno no cambió, pero la madrugada del 1/11 se repartía con la noche del 31/10");
        noviembre.Dias.Single().PorContinuidadNocturna.ShouldBeTrue();
        // El 30/10 no se toca: DIU de un día y NOC del siguiente no comparten madrugada con DIU.
        Fechas(await AfectadosAsync(_octubre), t.Id).ShouldNotContain(D(10, 30));

        await RecalcularTodoAsync();
        foreach (var periodo in new[] { _octubre, _noviembre })
        {
            (await AfectadosAsync(periodo)).Hay.ShouldBeFalse();
        }
    }


    // ═════════════════ F5-B3.1: contexto de turnos vecinos ═════════════════

    private async Task<List<(long Id, long Equipo, string Numero, DateTime Hora)>> CrudasAsync() =>
        (await _contexto.MarcacionesCrudas.AsNoTracking().OrderBy(m => m.Id).ToListAsync())
        .Select(m => (m.Id, m.EquipoId, m.IdMarcador, m.FechaHora)).ToList();

    /// <summary>DIU, una noche aislada el 31/10 con sus marcas, y DIU desde el 1/11.</summary>
    private async Task<Trabajador> NocheDel31Async()
    {
        var t = await TrabajadorAsync(true,
            (_diu, null, D(7, 1), D(10, 30)), (_noc, null, D(10, 31), D(10, 31)), (_diu, null, D(11, 1), null));
        await MarcarAsync(t.Id, H(10, 31, 18, 55), H(11, 1, 5, 25));
        await RecalcularTodoAsync();
        return t;
    }

    [Fact]
    public async Task Recalcular_octubre_deja_noviembre_pendiente_porque_su_1_de_noviembre_se_calculo_con_la_noche_vieja()
    {
        var t = await NocheDel31Async();
        var crudasAntes = await CrudasAsync();
        foreach (var periodo in new[] { _octubre, _noviembre })
        {
            (await AfectadosAsync(periodo)).Hay.ShouldBeFalse();
        }

        // La noche del 31/10 resulta ser de día: cambio histórico.
        (await MasivaAsync(_diu, D(10, 31), t.Id)).Reemplazados.ShouldBe(1);
        Fechas(await AfectadosAsync(_octubre), t.Id).ShouldBe([D(10, 31)]);
        var noviembre = await AfectadosAsync(_noviembre);
        Fechas(noviembre, t.Id).ShouldBe([D(11, 1)]);
        noviembre.Dias.Single().PorContinuidadNocturna.ShouldBeTrue();

        // Se recalcula SOLO octubre: antes, el 1/11 dejaba de marcarse porque ya no había un día vecino «cambiado».
        await RecalcularAsync(_octubre);
        (await AfectadosAsync(_octubre)).Hay.ShouldBeFalse();
        Fechas(await AfectadosAsync(_noviembre), t.Id).ShouldBe([D(11, 1)], "el 1/11 sigue calculado con la noche vieja");
        (await EstadoAsync(_noviembre)).RequiereRecalculo.ShouldBeTrue();

        // Recalcular noviembre lo actualiza.
        await RecalcularAsync(_noviembre);
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse();
        (await EstadoAsync(_noviembre)).RequiereRecalculo.ShouldBeFalse();

        (await CrudasAsync()).ShouldBe(crudasAntes, "las marcaciones originales no se tocan");
    }

    [Fact]
    public async Task El_orden_inverso_de_recalculo_tambien_deja_los_dos_periodos_al_dia()
    {
        var t = await NocheDel31Async();
        await MasivaAsync(_diu, D(10, 31), t.Id);

        // Noviembre primero: su 1/11 ya se calcula con el 31/10 vigente. Octubre sigue pendiente por su propio día.
        await RecalcularAsync(_noviembre);
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse();
        Fechas(await AfectadosAsync(_octubre), t.Id).ShouldBe([D(10, 31)]);

        await RecalcularAsync(_octubre);
        foreach (var periodo in new[] { _octubre, _noviembre })
        {
            (await AfectadosAsync(periodo)).Hay.ShouldBeFalse();
        }
    }

    [Fact]
    public async Task Un_cambio_diurno_en_el_borde_no_marca_al_periodo_vecino()
    {
        // Tres tramos DIU; el del 31/10 pasa a un turno de tarde (13:00-21:00). Con marcas de día.
        var t = await TrabajadorAsync(true,
            (_diu, null, D(7, 1), D(10, 30)), (_diu, null, D(10, 31), D(10, 31)), (_diu, null, D(11, 1), null));
        await MarcarAsync(t.Id, H(10, 31, 7, 0), H(10, 31, 17, 30), H(11, 2, 7, 0), H(11, 2, 17, 30));
        await RecalcularTodoAsync();

        await MasivaAsync(_tarde, D(10, 31), t.Id);

        Fechas(await AfectadosAsync(_octubre), t.Id).ShouldBe([D(10, 31)]);
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse("ni la salida de la tarde ni la de un DIU alcanzan la entrada del DIU del 1/11");

        await RecalcularAsync(_octubre);
        foreach (var periodo in new[] { _octubre, _noviembre, _diciembre })
        {
            (await AfectadosAsync(periodo)).Hay.ShouldBeFalse();
        }
    }

    [Fact]
    public async Task Un_vecino_sin_turno_que_pasa_a_noche_se_distingue_de_un_vecino_sin_turno_que_sigue_igual()
    {
        // El 31/10 no tiene turno asignado (hueco); el 1/11 es DIU.
        var t = await TrabajadorAsync(false, (_diu, null, D(7, 1), D(10, 30)), (_diu, null, D(11, 1), null));
        await RecalcularTodoAsync();

        // Vecino sin turno que sigue sin turno: contexto capturado, nulo y vigente nulo → nada.
        var capturada = await _contexto.TareosDiarios.AsNoTracking().SingleAsync(x => x.TrabajadorId == t.Id && x.Fecha == D(11, 1));
        capturada.ContextoVecinosCapturado.ShouldBeTrue();
        capturada.TurnoDiaAnteriorId.ShouldBeNull();
        foreach (var periodo in new[] { _octubre, _noviembre })
        {
            (await AfectadosAsync(periodo)).Hay.ShouldBeFalse();
        }

        // Ahora el 31/10 pasa a noche: el vecino de noviembre cambió de «sin turno» a NOC.
        // Ese día es un hueco (nada lo cubre): se llena, no se reemplaza nada existente.
        (await MasivaAsync(_noc, D(10, 31), t.Id)).Programados.ShouldBe(1);
        await RecalcularAsync(_octubre);

        Fechas(await AfectadosAsync(_noviembre), t.Id).ShouldBe([D(11, 1)]);
        await RecalcularAsync(_noviembre);
        (await AfectadosAsync(_noviembre)).Hay.ShouldBeFalse();
    }

    [Fact]
    public async Task Las_filas_anteriores_a_la_captura_piden_recalculo_solo_en_el_limite_y_no_se_inventa_el_vecino()
    {
        var t = await TrabajadorAsync(false, (_diu, null, D(7, 1), null));
        await RecalcularTodoAsync();
        foreach (var periodo in new[] { _octubre, _noviembre })
        {
            (await AfectadosAsync(periodo)).Hay.ShouldBeFalse();
        }

        // Se simula una fila de antes de la captura: sin marca, y sin turnos vecinos (que no se conocen).
        await _contexto.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE tareo_diario SET contexto_programacion_json = NULL, contexto_vecinos_capturado = 0, turno_dia_anterior_id = NULL, turno_dia_siguiente_id = NULL WHERE periodo_id = {_noviembre}");
        // El UPDATE directo se salta el rastreador: se descartan las filas que el contexto ya tenía en memoria.
        _contexto.ChangeTracker.Clear();

        var noviembre = await AfectadosAsync(_noviembre);
        // Solo el primer día: el último (30/11) no puede depender del 1/12 porque su salida del DIU no la alcanza,
        // y en el interior el vecino se recalcula junto con la fila.
        Fechas(noviembre, t.Id).ShouldBe([D(11, 1)]);
        noviembre.Dias.Single().SinContextoCapturado.ShouldBeTrue();
        noviembre.Resumen!.ShouldContain("antes de registrar los turnos vecinos");
        (await AfectadosAsync(_octubre)).Hay.ShouldBeFalse("octubre sí capturó su contexto");
        (await EstadoAsync(_noviembre)).RequiereRecalculo.ShouldBeTrue();

        // Un recálculo basta: captura el contexto y el límite queda al día.
        await RecalcularAsync(_noviembre);
        var trasRecalcular = await AfectadosAsync(_noviembre);
        trasRecalcular.Hay.ShouldBeFalse(string.Join(" ; ", trasRecalcular.Dias.Select(d => $"{d.Fecha:MM-dd} {d.TurnoCalculado}->{d.TurnoVigente} cont={d.PorContinuidadNocturna} sinctx={d.SinContextoCapturado}")));
        (await _contexto.TareosDiarios.AsNoTracking().Where(x => x.PeriodoId == _noviembre).AllAsync(x => x.ContextoVecinosCapturado))
            .ShouldBeTrue();
    }

    [Fact]
    public async Task El_recalculo_guarda_los_turnos_vecinos_que_uso()
    {
        var t = await NocheDel31Async();

        var primerDia = await _contexto.TareosDiarios.AsNoTracking().SingleAsync(x => x.TrabajadorId == t.Id && x.Fecha == D(11, 1));
        primerDia.ContextoVecinosCapturado.ShouldBeTrue();
        primerDia.TurnoDiaAnteriorId.ShouldBe(_noc, "el 31/10 era la noche");
        primerDia.TurnoDiaSiguienteId.ShouldBe(_diu);

        var ultimoOctubre = await _contexto.TareosDiarios.AsNoTracking().SingleAsync(x => x.TrabajadorId == t.Id && x.Fecha == D(10, 31));
        ultimoOctubre.TurnoId.ShouldBe(_noc);
        ultimoOctubre.TurnoDiaSiguienteId.ShouldBe(_diu);
    }

    [Fact]
    public async Task Detectar_no_escribe_nada_ni_calcula_importes()
    {
        var t = await TrabajadorAsync(false, (_diu, null, D(7, 1), null));
        await RecalcularAsync(_noviembre);
        await MasivaAsync(_noc, D(11, 10), t.Id);

        var filasAntes = await _contexto.TareosDiarios.AsNoTracking()
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.CalculadoEn, x.TurnoId, x.MinutosTrabajados }).ToListAsync();

        await AfectadosAsync(_noviembre);
        await EstadoAsync(_noviembre);

        (await _contexto.TareosDiarios.AsNoTracking()
                .OrderBy(x => x.Id).Select(x => new { x.Id, x.CalculadoEn, x.TurnoId, x.MinutosTrabajados }).ToListAsync())
            .ShouldBe(filasAntes, "consultar la vigencia no modifica el tareo");

        typeof(TareosAfectados).GetProperties()
            .Where(p => p.PropertyType == typeof(decimal) || p.PropertyType == typeof(double))
            .ShouldBeEmpty();
    }
}
