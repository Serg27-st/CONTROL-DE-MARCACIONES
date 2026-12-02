using System.Globalization;
using ClosedXML.Excel;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Catalogos.Dto;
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
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using ControlMarcacion.Infrastructure.Programacion;
using ControlMarcacion.Infrastructure.Reportes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Programacion;

/// <summary>
/// F5-C3: los periodos son configurables (<c>FechaInicio</c>/<c>FechaFin</c> del catálogo), no meses calendario.
/// Todas las pruebas usan cortes del 26 al 25 (P1 = 26/10–25/11, P2 = 26/11–25/12, P3 = 26/12–25/01) sobre una base
/// SQLite temporal con ruta explícita, el cálculo real y los exportadores reales. Ninguna toca la base canónica,
/// ProgramData, migraciones ni dinero: el tareo son minutos, días y estados.
/// </summary>
/// <remarks>
/// Las pruebas de F4/F5 ya cubren estos escenarios con periodos 1–30/31. Aquí se repiten con un corte que
/// <b>no coincide con el mes</b>, que es lo que el catálogo permite y lo que cualquier suposición de calendario
/// implícita rompería.
/// </remarks>
public sealed class PeriodosConfigurablesF5C3Tests : IDisposable
{
    private const long PlantaP01 = 3;
    private static readonly DateOnly IngresoBase = new(2020, 1, 1);

    private readonly string _ruta = Path.Combine(
        Path.GetTempPath(), $"control-marcacion-f5c3-{Guid.NewGuid():N}.db");

    private readonly MarcacionDbContext _contexto;
    private readonly ServicioCalculoTareo _calculo;
    private readonly long _diu;
    private readonly long _noc;
    private readonly long _equipo;
    private readonly long _p1;
    private readonly long _p2;
    private readonly long _p3;
    private int _documento = 55000000;
    private int _marcador = 900;

    public PeriodosConfigurablesF5C3Tests()
    {
        _contexto = new MarcacionDbContext(new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseSqlite($"Data Source={_ruta}").Options);
        _contexto.Database.EnsureCreated();

        _diu = _contexto.Turnos.First(t => t.Codigo == "DIU").Id;
        _noc = _contexto.Turnos.First(t => t.Codigo == "NOC").Id;

        var equipo = new EquipoMarcador { Codigo = "P01-A", Nombre = "Planta 1", PlantaId = PlantaP01, Activo = true };
        _contexto.EquiposMarcador.Add(equipo);

        var p1 = Periodo("C-2026-11", D(10, 26), D(11, 25));
        var p2 = Periodo("C-2026-12", D(11, 26), D(12, 25));
        var p3 = Periodo("C-2027-01", D(12, 26), new DateOnly(2027, 1, 25));
        _contexto.Periodos.AddRange(p1, p2, p3);
        _contexto.SaveChanges();

        _equipo = equipo.Id;
        _p1 = p1.Id;
        _p2 = p2.Id;
        _p3 = p3.Id;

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

    // ───────────── ayudantes ─────────────

    private static Periodo Periodo(string codigo, DateOnly inicio, DateOnly fin) =>
        new() { Codigo = codigo, Nombre = codigo, FechaInicio = inicio, FechaFin = fin, Estado = EstadoPeriodo.Abierto };

    private static DateOnly D(int mes, int dia) => new(2026, mes, dia);

    private static DateTime H(int mes, int dia, int hora, int minuto) => new(2026, mes, dia, hora, minuto, 0);

    private static List<DateOnly> Rango(DateOnly desde, DateOnly hasta) =>
        [.. Enumerable.Range(0, hasta.DayNumber - desde.DayNumber + 1).Select(i => desde.AddDays(i))];

    private static List<DateOnly> Fechas(TareosAfectados a, long trabajadorId) =>
        [.. a.Dias.Where(d => d.TrabajadorId == trabajadorId).Select(d => d.Fecha).Order()];

    private Task<ResultadoRecalculo> RecalcularAsync(long periodoId) =>
        _calculo.RecalcularPeriodoAsync(periodoId, "test", CancellationToken.None);

    private async Task RecalcularTodoAsync()
    {
        await RecalcularAsync(_p1);
        await RecalcularAsync(_p2);
        await RecalcularAsync(_p3);
    }

    private Task<TareosAfectados> AfectadosAsync(long periodoId) => _calculo.DetectarAfectadosAsync(periodoId);

    private async Task<EstadoCalculoTareo> EstadoAsync(long periodoId)
    {
        var metadatos = await new ServicioReportes(_contexto, new AlcanceSinRestriccion())
            .ObtenerMetadatosAsync(
                new FiltroReporte { Alcance = AlcanceReporte.Periodo, PeriodoId = periodoId }, "prueba", CancellationToken.None);
        return metadatos.Calculo;
    }

    private async Task<List<TareoDiario>> FilasAsync(long trabajadorId, long periodoId) =>
        await _contexto.TareosDiarios.AsNoTracking()
            .Where(t => t.TrabajadorId == trabajadorId && t.PeriodoId == periodoId)
            .OrderBy(t => t.Fecha).ToListAsync();

    private async Task<TareoDiario> FilaAsync(long trabajadorId, DateOnly fecha) =>
        await _contexto.TareosDiarios.AsNoTracking()
            .SingleAsync(t => t.TrabajadorId == trabajadorId && t.Fecha == fecha);

    private ServicioProgramacionMasiva Masiva() =>
        new(_contexto, new AlcanceSinRestriccion(), new ServicioPeriodos(_contexto));

    private async Task<ResultadoProgramacionMasiva> MasivaAsync(long turno, DateOnly fecha, params long[] ids)
    {
        var servicio = Masiva();
        // Este archivo prueba periodos configurables, no la conservación por defecto (eso lo
        // cubre ProgramacionMasivaTests): autoriza siempre el reemplazo.
        var solicitud = new SolicitudProgramacionMasiva(PlantaP01, turno, fecha, ids, AutorizarReemplazo: ids);
        var previsualizacion = await servicio.PrevisualizarAsync(solicitud);
        return await servicio.ConfirmarAsync(solicitud, previsualizacion.Hash, "coord");
    }

    private async Task<Trabajador> TrabajadorAsync(
        params (long? Turno, long? Cuadrilla, DateOnly Inicio, DateOnly? Fin)[] asignaciones)
    {
        var documento = (++_documento).ToString(CultureInfo.InvariantCulture);
        var t = new Trabajador
        {
            TipoDocumentoId = 1, NumeroDocumento = documento, ApellidoPaterno = "PERIODOS",
            ApellidoMaterno = $"F5C3-{documento}", Nombres = "PRUEBA", Sexo = Sexo.Masculino, EmpresaId = 2,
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

        _contexto.AsignacionesMarcador.Add(new AsignacionMarcador
        {
            TrabajadorId = t.Id, EquipoId = _equipo,
            IdMarcador = (++_marcador).ToString(CultureInfo.InvariantCulture), FechaInicio = IngresoBase
        });
        await _contexto.SaveChangesAsync();
        return t;
    }

    private async Task MarcarAsync(long trabajadorId, params DateTime[] momentos)
    {
        var carga = new ImportacionMarcador
        {
            NombreArchivo = "f5c3.txt", EquipoId = _equipo,
            HashContenido = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            FechaCarga = new DateTime(2027, 2, 1, 9, 0, 0), CargadoPorUsuario = "test",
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
                // Sin el interceptor de auditoría la base no sella «cuándo entró»: es el dato que mira EstadoCalculoTareo.
                EquipoId = _equipo, IdMarcador = numero, FechaHora = momento, ImportacionId = carga.Id,
                CreadoEn = DateTime.Now
            });
        }

        await _contexto.SaveChangesAsync();
    }

    // ═════════════════ S1 — validación de periodos superpuestos ═════════════════

    [Fact]
    public async Task S1_periodos_adyacentes_se_aceptan_y_cualquier_solape_se_rechaza()
    {
        var servicio = new ServicioPeriodos(_contexto);
        static GuardarPeriodoRequest P(string codigo, DateOnly inicio, DateOnly fin, bool activo = true, long? id = null) =>
            new() { Id = id, Codigo = codigo, Nombre = codigo, FechaInicio = inicio, FechaFin = fin, Activo = activo };

        // Años 2030-31: no chocan con los tres periodos de la base de la prueba.
        var a = await servicio.GuardarAsync(P("S1-A", new(2030, 10, 26), new(2030, 11, 25)), "t");
        var b = await servicio.GuardarAsync(P("S1-B", new(2030, 11, 26), new(2030, 12, 25)), "t");
        await servicio.GuardarAsync(P("S1-C", new(2030, 12, 26), new(2031, 1, 25)), "t");

        // Un día de solape por cualquiera de los dos extremos, contenido, y que contiene a otro.
        var rechazados = new[]
        {
            P("X1", new(2030, 11, 25), new(2030, 11, 30)),   // toca el último día de A y el primero de B
            P("X2", new(2030, 12, 25), new(2030, 12, 31)),   // último día de B
            P("X3", new(2030, 11, 1), new(2030, 11, 10)),    // contenido en A
            P("X4", new(2030, 10, 1), new(2031, 3, 1)),      // contiene a los tres
            P("X5", new(2030, 10, 20), new(2030, 10, 26)),   // termina el primer día de A
            P("X6", new(2030, 11, 26), new(2030, 11, 26)),   // un solo día, el primero de B
        };
        foreach (var solicitud in rechazados)
        {
            var error = await Should.ThrowAsync<ReglaNegocioException>(() => servicio.GuardarAsync(solicitud, "t"));
            error.Message.ShouldContain("se solapa", Case.Insensitive, $"{solicitud.Codigo} debía rechazarse");
        }

        // Editar un periodo existente hacia el vecino también se rechaza (estirar B hacia atrás, A hacia delante).
        await Should.ThrowAsync<ReglaNegocioException>(() =>
            servicio.GuardarAsync(P("S1-B", new(2030, 11, 25), new(2030, 12, 25), id: b), "t"));
        await Should.ThrowAsync<ReglaNegocioException>(() =>
            servicio.GuardarAsync(P("S1-A", new(2030, 10, 26), new(2030, 11, 26), id: a), "t"));

        // Un periodo puede conservar sus propias fechas al guardarse (no se solapa consigo mismo).
        await servicio.GuardarAsync(P("S1-B", new(2030, 11, 26), new(2030, 12, 25), id: b), "t");

        (await _contexto.Periodos.CountAsync(p => p.Codigo.StartsWith('X'))).ShouldBe(0, "nada de lo rechazado se guardó");
    }

    [Fact]
    public async Task S1_la_baja_libera_el_rango_pero_reactivar_vuelve_a_validar_y_el_cerrado_cuenta()
    {
        var servicio = new ServicioPeriodos(_contexto);
        static GuardarPeriodoRequest P(string codigo, DateOnly inicio, DateOnly fin, bool activo = true, long? id = null) =>
            new() { Id = id, Codigo = codigo, Nombre = codigo, FechaInicio = inicio, FechaFin = fin, Activo = activo };

        var b = await servicio.GuardarAsync(P("S1B-B", new(2031, 11, 26), new(2031, 12, 25)), "t");

        // Dado de baja, ya no bloquea: se puede crear el correcto sobre el mismo rango.
        await servicio.GuardarAsync(P("S1B-B", new(2031, 11, 26), new(2031, 12, 25), activo: false, id: b), "t");
        var b2 = await servicio.GuardarAsync(P("S1B-B2", new(2031, 11, 26), new(2031, 12, 25)), "t");

        // Reactivar el antiguo sobre un rango ya ocupado se rechaza: la reactivación pasa por la misma validación.
        await Should.ThrowAsync<ReglaNegocioException>(() =>
            servicio.GuardarAsync(P("S1B-B", new(2031, 11, 26), new(2031, 12, 25), activo: true, id: b), "t"));

        // Un periodo cerrado sigue ocupando su rango.
        await servicio.CerrarAsync(b2, "t");
        await Should.ThrowAsync<ReglaNegocioException>(() =>
            servicio.GuardarAsync(P("S1B-X", new(2031, 12, 1), new(2031, 12, 10)), "t"));

        // Y no admite modificar sus fechas.
        await Should.ThrowAsync<ReglaNegocioException>(() =>
            servicio.GuardarAsync(P("S1B-B2", new(2031, 11, 27), new(2031, 12, 25), id: b2), "t"));
    }

    [Fact]
    public async Task S1_un_hueco_entre_periodos_se_acepta_y_sus_marcaciones_se_reportan_como_dias_sin_periodo()
    {
        var servicio = new ServicioPeriodos(_contexto);
        await servicio.GuardarAsync(new GuardarPeriodoRequest
        {
            Codigo = "S1H-A", Nombre = "A", FechaInicio = new(2032, 1, 26), FechaFin = new(2032, 2, 25)
        }, "t");
        await servicio.GuardarAsync(new GuardarPeriodoRequest
        {
            Codigo = "S1H-B", Nombre = "B", FechaInicio = new(2032, 3, 1), FechaFin = new(2032, 3, 25)
        }, "t");

        var t = await TrabajadorAsync((_diu, null, D(7, 1), null));
        // 28/02/2032 cae en el hueco entre A (hasta el 25/02) y B (desde el 01/03).
        await MarcarAsync(t.Id, new DateTime(2032, 2, 28, 7, 0, 0));

        var huecos = await servicio.DetectarDiasSinPeriodoAsync();
        huecos.ShouldContain(d => d.Fecha == new DateOnly(2032, 2, 28));
    }

    /// <summary>
    /// D1 (F5-C3, corregido en F5-C3.1): <c>ServicioDescansosSustitutorios.CargarPeriodosAbiertosAsync</c> no filtraba
    /// <c>Activo</c> y usaba <c>SingleOrDefault</c>. La baja de un periodo libera su rango (S1), así que un periodo
    /// inactivo solapado con el activo es un estado normal del catálogo: otorgar o anular un descanso en ese solape
    /// fallaba con «Sequence contains more than one matching element».
    /// </summary>
    [Fact]
    public async Task D1_otorgar_y_anular_un_descanso_sustitutorio_funciona_con_un_periodo_inactivo_solapado()
    {
        var periodos = new ServicioPeriodos(_contexto);
        var viejo = await periodos.GuardarAsync(new GuardarPeriodoRequest
        {
            Codigo = "D1-VIEJO", Nombre = "Mal cargado", FechaInicio = new(2033, 11, 26), FechaFin = new(2033, 12, 25)
        }, "t");
        await periodos.GuardarAsync(new GuardarPeriodoRequest
        {
            Id = viejo, Codigo = "D1-VIEJO", Nombre = "Mal cargado", FechaInicio = new(2033, 11, 26),
            FechaFin = new(2033, 12, 25), Activo = false
        }, "t");
        var bueno = await periodos.GuardarAsync(new GuardarPeriodoRequest
        {
            Codigo = "D1-BUENO", Nombre = "Correcto", FechaInicio = new(2033, 11, 26), FechaFin = new(2033, 12, 25)
        }, "t");

        var t = await TrabajadorAsync((_diu, null, D(7, 1), null));
        var feriado = new DateOnly(2033, 11, 28);
        var descanso = new DateOnly(2033, 12, 3);
        _contexto.TareosDiarios.Add(new TareoDiario
        {
            PeriodoId = bueno, TrabajadorId = t.Id, Fecha = feriado, MinutosTrabajados = 480,
            TipoDiaNoLaborable = TipoDiaNoLaborable.Feriado, Estado = EstadoTareo.Feriado, CalculadoEn = DateTime.Now
        });
        await _contexto.SaveChangesAsync();

        var servicio = new ServicioDescansosSustitutorios(_contexto, new AlcanceSinRestriccion());
        var solicitud = new RegistrarDescansoSustitutorioRequest
        {
            TrabajadorId = t.Id, FechaFeriadoOrigen = feriado, FechaDescanso = descanso
        };

        // Registro: antes lanzaba InvalidOperationException (dos periodos cubren las fechas, uno inactivo).
        var id = await servicio.OtorgarAsync(solicitud, "coordinador");
        var version = (await servicio.ListarAsync()).Single(d => d.Id == id).Version;

        // Anulación: pasa por la misma búsqueda.
        await servicio.AnularAsync(new AnularDescansoSustitutorioRequest { Id = id, Version = version, Motivo = "Por error" }, "coordinador");
        (await _contexto.DescansosSustitutorios.AsNoTracking().SingleAsync(d => d.Id == id)).Activo.ShouldBeFalse();

        // El estado que cuenta es el del periodo ACTIVO: el inactivo (abierto) no deja pasar un cierre.
        var activo = await _contexto.Periodos.SingleAsync(p => p.Id == bueno);
        activo.Estado = EstadoPeriodo.Cerrado;
        activo.Version++;
        await _contexto.SaveChangesAsync();
        _contexto.ChangeTracker.Clear();

        var error = await Should.ThrowAsync<PeriodoCerradoException>(() => servicio.OtorgarAsync(solicitud, "coordinador"));
        error.Message.ShouldContain("D1-BUENO");
    }

    [Fact]
    public async Task D1_una_fecha_cubierta_solo_por_un_periodo_inactivo_se_rechaza_como_sin_periodo()
    {
        var periodos = new ServicioPeriodos(_contexto);
        var unico = await periodos.GuardarAsync(new GuardarPeriodoRequest
        {
            Codigo = "D1-SOLO", Nombre = "Dado de baja", FechaInicio = new(2034, 11, 26), FechaFin = new(2034, 12, 25)
        }, "t");

        var t = await TrabajadorAsync((_diu, null, D(7, 1), null));
        var feriado = new DateOnly(2034, 11, 28);
        _contexto.TareosDiarios.Add(new TareoDiario
        {
            PeriodoId = unico, TrabajadorId = t.Id, Fecha = feriado, MinutosTrabajados = 480,
            TipoDiaNoLaborable = TipoDiaNoLaborable.Feriado, Estado = EstadoTareo.Feriado, CalculadoEn = DateTime.Now
        });
        await _contexto.SaveChangesAsync();

        await periodos.GuardarAsync(new GuardarPeriodoRequest
        {
            Id = unico, Codigo = "D1-SOLO", Nombre = "Dado de baja", FechaInicio = new(2034, 11, 26),
            FechaFin = new(2034, 12, 25), Activo = false
        }, "t");

        var error = await Should.ThrowAsync<ReglaNegocioException>(() =>
            new ServicioDescansosSustitutorios(_contexto, new AlcanceSinRestriccion()).OtorgarAsync(
                new RegistrarDescansoSustitutorioRequest
                {
                    TrabajadorId = t.Id, FechaFeriadoOrigen = feriado, FechaDescanso = new DateOnly(2034, 12, 3)
                }, "coordinador"));
        error.Message.ShouldContain("No existe un periodo de tareo");
    }

    // ═════════════════ S2 — cálculo con intervalos configurados ═════════════════

    [Fact]
    public async Task S2_el_calculo_genera_exactamente_los_dias_del_periodo_y_no_los_del_mes_calendario()
    {
        var t = await TrabajadorAsync((_diu, null, D(7, 1), null));
        // 25/10 (anterior a P1), 26/10 (primero), 31/10 y 1/11 (límites del mes calendario), 25/11 (último), 26/11 (primero de P2).
        await MarcarAsync(t.Id,
            H(10, 25, 7, 0), H(10, 25, 19, 0), H(10, 26, 7, 0), H(10, 26, 19, 0),
            H(10, 31, 7, 0), H(10, 31, 19, 0), H(11, 1, 7, 0), H(11, 1, 19, 0),
            H(11, 25, 7, 0), H(11, 25, 19, 0), H(11, 26, 7, 0), H(11, 26, 19, 0));

        var r1 = await RecalcularAsync(_p1);
        var filas1 = await FilasAsync(t.Id, _p1);

        filas1.Select(f => f.Fecha).ShouldBe(Rango(D(10, 26), D(11, 25)), "31 días: del 26/10 al 25/11");
        filas1.Count.ShouldBe(31);
        r1.DiasCalculados.ShouldBe(31);
        (await _contexto.TareosDiarios.AnyAsync(f => f.TrabajadorId == t.Id && f.Fecha == D(10, 25)))
            .ShouldBeFalse("el 25/10 no pertenece a ningún periodo cargado");
        (await _contexto.TareosDiarios.AnyAsync(f => f.TrabajadorId == t.Id && f.Fecha == D(11, 26)))
            .ShouldBeFalse("el 26/11 es de P2: P1 no lo calcula");

        // Los límites del mes calendario no cortan nada: 31/10 y 1/11 son días ordinarios de P1.
        (await FilaAsync(t.Id, D(10, 31))).Estado.ShouldBe(EstadoTareo.Puntual);
        (await FilaAsync(t.Id, D(11, 1))).Estado.ShouldBe(EstadoTareo.Puntual);
        (await FilaAsync(t.Id, D(10, 26))).Estado.ShouldBe(EstadoTareo.Puntual);
        (await FilaAsync(t.Id, D(11, 25))).Estado.ShouldBe(EstadoTareo.Puntual);

        await RecalcularAsync(_p2);
        var filas2 = await FilasAsync(t.Id, _p2);
        filas2.Select(f => f.Fecha).ShouldBe(Rango(D(11, 26), D(12, 25)), "30 días: del 26/11 al 25/12");
        (await FilaAsync(t.Id, D(11, 26))).Estado.ShouldBe(EstadoTareo.Puntual);

        // Sin duplicados entre periodos y recálculo idempotente.
        var todas = await _contexto.TareosDiarios.AsNoTracking().Where(f => f.TrabajadorId == t.Id).ToListAsync();
        todas.Select(f => f.Fecha).Distinct().Count().ShouldBe(todas.Count);
        await RecalcularAsync(_p1);
        (await _contexto.TareosDiarios.CountAsync(f => f.TrabajadorId == t.Id)).ShouldBe(todas.Count);
    }

    // ═════════════════ S3 — NOC que empieza el último día de P1 y termina el primero de P2 ═════════════════

    [Fact]
    public async Task S3_la_noche_del_ultimo_dia_de_P1_pertenece_a_P1_y_su_salida_no_es_entrada_de_P2()
    {
        var t = await TrabajadorAsync((_noc, null, D(7, 1), null));
        await MarcarAsync(t.Id,
            H(11, 24, 18, 55), H(11, 25, 7, 0),     // noche del 24 → 25 (dentro de P1)
            H(11, 25, 18, 55), H(11, 26, 7, 0),     // noche del 25 (último día de P1) → 26 (primero de P2)
            H(11, 26, 18, 55), H(11, 27, 7, 0));    // noche del 26 (primer día de P2)

        // Primero P2 y después P1: el orden del recálculo no puede cambiar ninguna fila.
        await RecalcularAsync(_p2);
        var p2Antes = await FilaAsync(t.Id, D(11, 26));
        await RecalcularAsync(_p1);

        var ultimaDeP1 = await FilaAsync(t.Id, D(11, 25));
        ultimaDeP1.PeriodoId.ShouldBe(_p1, "la jornada pertenece a la fecha en que comienza");
        ultimaDeP1.TurnoId.ShouldBe(_noc);
        ultimaDeP1.Estado.ShouldBe(EstadoTareo.Puntual);
        ultimaDeP1.EntradaReal.ShouldBe(H(11, 25, 18, 55));
        ultimaDeP1.SalidaReal.ShouldBe(H(11, 26, 7, 0), "la salida cae en el primer día de P2 y se consulta como día vecino");
        ultimaDeP1.MinutosTrabajados.ShouldBeGreaterThan(0);

        var primeraDeP2 = await FilaAsync(t.Id, D(11, 26));
        primeraDeP2.PeriodoId.ShouldBe(_p2);
        primeraDeP2.Estado.ShouldBe(EstadoTareo.Puntual);
        primeraDeP2.EntradaReal.ShouldBe(H(11, 26, 18, 55), "la marca de las 07:00 del 26/11 es la salida del 25/11, no una entrada");
        primeraDeP2.SalidaReal.ShouldBe(H(11, 27, 7, 0));
        primeraDeP2.MinutosTrabajados.ShouldBe(p2Antes.MinutosTrabajados, "recalcular P1 no altera P2");
        primeraDeP2.Estado.ShouldBe(p2Antes.Estado);

        // Cada marca se usó una sola vez: tres jornadas, seis marcas, ninguna repetida entre filas.
        var usadas = new[] { ultimaDeP1, primeraDeP2, await FilaAsync(t.Id, D(11, 24)) }
            .SelectMany(f => new[] { f.EntradaReal, f.SalidaReal }).Where(m => m.HasValue).Select(m => m!.Value).ToList();
        usadas.Count.ShouldBe(6);
        usadas.Distinct().Count().ShouldBe(6);

        // Ni P1 ni P2 quedan marcados por el detector.
        (await AfectadosAsync(_p1)).Hay.ShouldBeFalse();
        (await AfectadosAsync(_p2)).Hay.ShouldBeFalse();
    }

    [Fact]
    public async Task S3_la_salida_del_primer_dia_de_P2_no_inventa_una_entrada_ni_una_incidencia_ese_dia()
    {
        // NOC hasta el 25/11 y DIU desde el 27/11; el 26/11 no hay programación: es el día de descanso tras la última noche.
        var t = await TrabajadorAsync((_noc, null, D(7, 1), D(11, 25)), (_diu, null, D(11, 27), null));
        await MarcarAsync(t.Id, H(11, 24, 18, 55), H(11, 25, 7, 0), H(11, 25, 18, 55), H(11, 26, 7, 0));

        await RecalcularAsync(_p1);
        await RecalcularAsync(_p2);

        var ultima = await FilaAsync(t.Id, D(11, 25));
        ultima.Estado.ShouldBe(EstadoTareo.Puntual);
        ultima.SalidaReal.ShouldBe(H(11, 26, 7, 0));

        var descanso = await FilaAsync(t.Id, D(11, 26));
        descanso.EntradaReal.ShouldBeNull("las 07:00 del 26/11 son la salida de la noche del 25/11");
        descanso.Estado.ShouldNotBe(EstadoTareo.Puntual);
        descanso.Estado.ShouldNotBe(EstadoTareo.Tardanza);
        descanso.Estado.ShouldNotBe(EstadoTareo.Incompleto);
        descanso.MinutosTrabajados.ShouldBe(0);
        descanso.TipoIncidencia.ShouldBeNull("la marca es la salida de la jornada de P1; declararla huérfana en P2 sería ruido");
    }

    // ═════════════════ S4 — DIU → NOC dentro del periodo ═════════════════

    [Fact]
    public async Task S4_el_cambio_DIU_a_NOC_dentro_de_P1_rige_desde_su_fecha_y_conserva_lo_anterior()
    {
        var t = await TrabajadorAsync((_diu, null, D(7, 1), D(11, 4)), (_noc, null, D(11, 5), null));
        await MarcarAsync(t.Id,
            H(10, 27, 7, 0), H(10, 27, 19, 0),
            H(11, 4, 7, 0), H(11, 4, 19, 0),        // último día DIU
            H(11, 5, 18, 55), H(11, 6, 7, 0));      // primera noche

        await RecalcularAsync(_p1);

        (await FilaAsync(t.Id, D(10, 27))).TurnoId.ShouldBe(_diu);
        var ultimoDiu = await FilaAsync(t.Id, D(11, 4));
        ultimoDiu.TurnoId.ShouldBe(_diu);
        ultimoDiu.Estado.ShouldBe(EstadoTareo.Puntual);

        var primeraNoche = await FilaAsync(t.Id, D(11, 5));
        primeraNoche.TurnoId.ShouldBe(_noc);
        primeraNoche.Estado.ShouldBe(EstadoTareo.Puntual);
        primeraNoche.EntradaReal.ShouldBe(H(11, 5, 18, 55));
        primeraNoche.SalidaReal.ShouldBe(H(11, 6, 7, 0));

        var sigueNoc = await FilaAsync(t.Id, D(11, 6));
        sigueNoc.TurnoId.ShouldBe(_noc);
        sigueNoc.EntradaReal.ShouldBeNull("las 07:00 del 6/11 son la salida de la noche del 5/11");
    }

    // ═════════════════ S5 — cambio con vigencia posterior al periodo ═════════════════

    [Fact]
    public async Task S5_un_cambio_que_rige_desde_el_primer_dia_de_P2_no_invalida_P1_cuando_los_dos_turnos_son_diurnos()
    {
        var t = await TrabajadorAsync((_diu, null, D(7, 1), null));
        await RecalcularTodoAsync();
        (await EstadoAsync(_p1)).EstaAlDia.ShouldBeTrue();

        // DIU → turno de tarde desde el 26/11. La asignación DIU se cierra el 25/11 = último día de P1.
        var tarde = await TurnoTardeAsync();
        (await MasivaAsync(tarde, D(11, 26), t.Id)).Reemplazados.ShouldBe(1);

        (await AfectadosAsync(_p1)).Hay.ShouldBeFalse("ningún día de P1 cambió de turno ni depende del 26/11");
        var estadoP1 = await EstadoAsync(_p1);
        estadoP1.RequiereRecalculo.ShouldBeFalse();
        estadoP1.EstaAlDia.ShouldBeTrue("cerrar la asignación el 25/11 no cambia ningún día de P1");

        Fechas(await AfectadosAsync(_p2), t.Id).ShouldBe(Rango(D(11, 26), D(12, 25)));
        Fechas(await AfectadosAsync(_p3), t.Id).ShouldBe(Rango(D(12, 26), new DateOnly(2027, 1, 25)));
        (await EstadoAsync(_p2)).RequiereRecalculo.ShouldBeTrue();
    }

    [Fact]
    public async Task S5_la_dependencia_nocturna_entre_el_ultimo_dia_de_P1_y_el_primero_de_P2_marca_solo_ese_dia()
    {
        // NOC hasta el 25/11 (la noche del 25 termina a las 07:00 del 26). Después se programa DIU desde el 26/11.
        var t = await TrabajadorAsync((_noc, null, D(7, 1), null));
        await MarcarAsync(t.Id, H(11, 25, 18, 55), H(11, 26, 7, 0));
        await RecalcularTodoAsync();
        (await AfectadosAsync(_p1)).Hay.ShouldBeFalse();

        (await MasivaAsync(_diu, D(11, 26), t.Id)).Reemplazados.ShouldBe(1);

        // P1: solo el 25/11, por continuidad (su salida de las 07:00 comparte ventana con la entrada del DIU del 26/11).
        var p1 = await AfectadosAsync(_p1);
        Fechas(p1, t.Id).ShouldBe([D(11, 25)]);
        p1.Dias.Single().PorContinuidadNocturna.ShouldBeTrue();
        (await EstadoAsync(_p1)).RequiereRecalculo.ShouldBeTrue();

        // P2: cambió el turno propio de todos sus días.
        Fechas(await AfectadosAsync(_p2), t.Id).ShouldBe(Rango(D(11, 26), D(12, 25)));

        // Recalcular solo P1 lo deja al día; P2 sigue pendiente (la vigencia es por periodo).
        await RecalcularAsync(_p1);
        (await AfectadosAsync(_p1)).Hay.ShouldBeFalse();
        (await EstadoAsync(_p1)).EstaAlDia.ShouldBeTrue();
        (await AfectadosAsync(_p2)).Hay.ShouldBeTrue();

        await RecalcularAsync(_p2);
        await RecalcularAsync(_p3);
        foreach (var periodo in new[] { _p1, _p2, _p3 })
        {
            (await AfectadosAsync(periodo)).Hay.ShouldBeFalse();
        }
    }

    // ═════════════════ S6 — sustitución temporal de cuadrilla: cálculo y detector con la misma programación ═════════════════

    [Fact]
    public async Task S6_la_sustitucion_que_cruza_el_corte_se_calcula_y_se_detecta_con_la_misma_programacion_efectiva()
    {
        var cuadrillas = new ServicioCuadrillas(_contexto, new AlcanceSinRestriccion());
        var cuadrilla = await cuadrillas.GuardarAsync(
            new GuardarCuadrillaRequest { Codigo = "F5C3", Nombre = "Sustituciones F5-C3", PlantaId = PlantaP01 }, "test", CancellationToken.None);

        ProgramarCuadrillaRequest Solicitud(int mesDesde, int diaDesde, (int Mes, int Dia)? hasta, long turno) => new()
        {
            CuadrillaId = cuadrilla, Desde = D(mesDesde, diaDesde),
            Hasta = hasta is { } h ? D(h.Mes, h.Dia) : null,
            TipoVigencia = hasta is null ? TipoVigenciaProgramacionCuadrilla.Habitual : TipoVigenciaProgramacionCuadrilla.Temporal,
            Modalidad = ModalidadProgramacionCuadrilla.Automatica,
            Tramos = [new TramoProgramadoRequest { TurnoId = turno, Dias = 14 }]
        };

        // Ciclo habitual NOC; el temporal DIU del 23/11 al 28/11 cruza el corte (25/11 | 26/11).
        await cuadrillas.ProgramarAsync(Solicitud(10, 16, null, _noc), "habitual", CancellationToken.None);
        await cuadrillas.ProgramarAsync(Solicitud(11, 23, (11, 28), _diu), "temporal", CancellationToken.None);
        var t = await TrabajadorAsync(((long?)null, (long?)cuadrilla, D(7, 1), (DateOnly?)null));

        await RecalcularAsync(_p1);
        await RecalcularAsync(_p2);

        async Task VerificarTurnoPorDiaAsync(Func<int, int, long> esperado)
        {
            var resolvedor = new ResolvedorProgramacionEfectiva(_contexto);
            foreach (var fecha in Rango(D(11, 18), D(12, 3)))
            {
                var fila = await FilaAsync(t.Id, fecha);
                var efectiva = await resolvedor.ResolverAsync(t.Id, fecha, PlantaP01);
                fila.TurnoId.ShouldBe(efectiva.TurnoId, $"{fecha}: el cálculo guarda lo que resuelve la programación efectiva");
                fila.TurnoId.ShouldBe(esperado(fecha.Month, fecha.Day), $"{fecha}: turno esperado");
            }
        }

        await VerificarTurnoPorDiaAsync((mes, dia) => mes == 11 && dia is >= 23 and <= 28 ? _diu : _noc);
        (await AfectadosAsync(_p1)).Hay.ShouldBeFalse();
        (await AfectadosAsync(_p2)).Hay.ShouldBeFalse();

        // Una sustitución nueva (NOC del 24 al 27/11) cruza el corte: toca 24 y 25 en P1, 26 y 27 en P2.
        await cuadrillas.SustituirTemporalAsync(Solicitud(11, 24, (11, 27), _noc), true, "sustitución", CancellationToken.None);

        var p1 = await AfectadosAsync(_p1);
        var p2 = await AfectadosAsync(_p2);
        Fechas(p1, t.Id).ShouldContain(D(11, 24));
        Fechas(p1, t.Id).ShouldContain(D(11, 25));
        Fechas(p1, t.Id).ShouldAllBe(f => f >= D(11, 23) && f <= D(11, 25), "P1 solo ve sus propios días (más la continuidad)");
        Fechas(p2, t.Id).ShouldContain(D(11, 26));
        Fechas(p2, t.Id).ShouldContain(D(11, 27));
        Fechas(p2, t.Id).ShouldAllBe(f => f >= D(11, 26) && f <= D(11, 28), "P2 solo ve los suyos, no los de P1");
        (await EstadoAsync(_p1)).RequiereRecalculo.ShouldBeTrue();
        (await EstadoAsync(_p2)).RequiereRecalculo.ShouldBeTrue();

        // Cada periodo se limpia al recalcularse a sí mismo.
        await RecalcularAsync(_p1);
        (await AfectadosAsync(_p1)).Hay.ShouldBeFalse();
        (await AfectadosAsync(_p2)).Hay.ShouldBeTrue("P2 sigue pendiente hasta que se recalcule");
        await RecalcularAsync(_p2);
        (await AfectadosAsync(_p2)).Hay.ShouldBeFalse();

        await VerificarTurnoPorDiaAsync((mes, dia) =>
            mes == 11 && dia is (>= 24 and <= 27) ? _noc
            : mes == 11 && dia is 23 or 28 ? _diu
            : _noc);
    }

    // ═════════════════ S7 — detector y EstadoCalculoTareo con fechas reales ═════════════════

    [Fact]
    public async Task S7_el_estado_del_calculo_mira_las_fechas_del_periodo_y_no_el_mes()
    {
        var t = await TrabajadorAsync((_diu, null, D(7, 1), null));
        await MarcarAsync(t.Id, H(10, 27, 7, 0), H(10, 27, 19, 0));
        await RecalcularTodoAsync();
        (await EstadoAsync(_p1)).EstaAlDia.ShouldBeTrue();
        (await EstadoAsync(_p2)).EstaAlDia.ShouldBeTrue();

        // Una marcación nueva del 25/11 (último día de P1) invalida P1, no P2; una del 26/11 invalida P2, no P1.
        await Task.Delay(20);
        await MarcarAsync(t.Id, H(11, 25, 7, 0), H(11, 25, 19, 0));
        (await EstadoAsync(_p1)).Desactualizado.ShouldBeTrue();
        (await EstadoAsync(_p2)).Desactualizado.ShouldBeFalse();

        await RecalcularAsync(_p1);
        (await EstadoAsync(_p1)).EstaAlDia.ShouldBeTrue();

        await Task.Delay(20);
        await MarcarAsync(t.Id, H(11, 26, 7, 0), H(11, 26, 19, 0));
        (await EstadoAsync(_p2)).Desactualizado.ShouldBeTrue();
        (await EstadoAsync(_p1)).Desactualizado.ShouldBeFalse("una marca del 26/11 no es de P1");
    }

    // ═════════════════ S8 — Excel de trabajo y final: atribución sin duplicación ═════════════════

    [Fact]
    public async Task S8_los_excel_atribuyen_cada_jornada_a_su_periodo_sin_duplicar_ni_perder_la_noche_del_corte()
    {
        var noche = await TrabajadorAsync((_noc, null, D(7, 1), null));
        var dia = await TrabajadorAsync((_diu, null, D(7, 1), null));
        await MarcarAsync(noche.Id,
            H(11, 24, 18, 55), H(11, 25, 7, 0),
            H(11, 25, 18, 55), H(11, 26, 7, 0),     // la noche del corte: pertenece a P1
            H(11, 26, 18, 55), H(11, 27, 7, 0));
        await MarcarAsync(dia.Id, H(11, 25, 7, 0), H(11, 25, 19, 0), H(11, 26, 7, 0), H(11, 26, 19, 0));
        await RecalcularAsync(_p1);
        await RecalcularAsync(_p2);

        var fuenteNoche = new Dictionary<long, int>
        {
            [_p1] = await _contexto.TareosDiarios.CountAsync(f => f.TrabajadorId == noche.Id && f.PeriodoId == _p1
                && (f.Estado == EstadoTareo.Puntual || f.Estado == EstadoTareo.Tardanza) && f.MinutosTrabajados > 0),
            [_p2] = await _contexto.TareosDiarios.CountAsync(f => f.TrabajadorId == noche.Id && f.PeriodoId == _p2
                && (f.Estado == EstadoTareo.Puntual || f.Estado == EstadoTareo.Tardanza) && f.MinutosTrabajados > 0)
        };
        fuenteNoche[_p1].ShouldBe(2, "noches del 24 y 25/11");
        fuenteNoche[_p2].ShouldBe(1, "noche del 26/11");

        var exportador = new ExportadorReportesExcel();
        var reportes = new ServicioReportes(_contexto, new AlcanceSinRestriccion());
        var versiones = new ServicioVersionesTareo(_contexto, new AlcanceSinRestriccion());
        var historico = new ServicioExportacionTareoHistorico(_contexto, new AlcanceSinRestriccion(), exportador);

        foreach (var (periodo, codigo, diasNoche, diasDia) in new[] { (_p1, "P1", 2, 1), (_p2, "P2", 1, 1) })
        {
            var filtro = new FiltroReporte { Alcance = AlcanceReporte.Periodo, PeriodoId = periodo, PlantaId = PlantaP01 };
            var dto = await reportes.TareoFinalAsync(filtro);
            var excelTrabajo = exportador.ExportarTareoFinal(await reportes.ObtenerMetadatosAsync(filtro, "prueba"), dto);

            dto.Tareo.Single(f => f.Dni == noche.NumeroDocumento).DiasTrabajados.ShouldBe(diasNoche, $"{codigo}: noches");
            dto.Tareo.Single(f => f.Dni == dia.NumeroDocumento).DiasTrabajados.ShouldBe(diasDia, $"{codigo}: días");

            var version = await versiones.GenerarVersionAsync(
                new GenerarVersionTareoRequest { PlantaId = PlantaP01, PeriodoId = periodo, Motivo = $"Versión {codigo}" }, "coordinador");
            var final = await historico.ExportarVersionAsync(version.Id, "coordinador");

            using var libroTrabajo = new XLWorkbook(new MemoryStream(excelTrabajo));
            using var libroFinal = new XLWorkbook(new MemoryStream(final.Contenido));
            var hojaTrabajo = libroTrabajo.Worksheet("Tareo");
            var hojaFinal = libroFinal.Worksheets.First();

            for (var i = 0; i < dto.Tareo.Count; i++)
            {
                var dni = hojaTrabajo.Cell(7 + i, 2).GetString();
                var filaFinal = Enumerable.Range(4, dto.Tareo.Count).Single(r => hojaFinal.Cell(r, 2).GetString() == dni);
                hojaFinal.Cell(filaFinal, 48).GetDouble().ShouldBe(hojaTrabajo.Cell(7 + i, 29).GetDouble(),
                    $"{codigo}: días trabajados de {dni} iguales en los dos libros");
            }
        }

        // Entre los dos periodos no se pierde ni se repite ninguna noche: 3 en total.
        (fuenteNoche[_p1] + fuenteNoche[_p2]).ShouldBe(3);
    }

    [Fact]
    public async Task S8_las_vacaciones_que_cruzan_el_corte_se_reparten_sin_perder_ni_repetir_dias()
    {
        var t = await TrabajadorAsync((_diu, null, D(7, 1), null));
        var vac = await _contexto.TiposAusencia.Where(x => x.Codigo == "VAC").Select(x => x.Id).SingleAsync();
        // 20/11 a 30/11: 11 días; 6 de ellos en P1 (20–25/11) y 5 en P2 (26–30/11).
        _contexto.SolicitudesAusencia.Add(new SolicitudAusencia
        {
            TrabajadorId = t.Id, TipoAusenciaId = vac, FechaInicio = D(11, 20), FechaFin = D(11, 30),
            Estado = EstadoSolicitud.Aprobada, Sustento = "Rol de vacaciones"
        });
        await _contexto.SaveChangesAsync();

        var reportes = new ServicioReportes(_contexto, new AlcanceSinRestriccion());
        var enP1 = 0;
        var fuera1 = 0;
        var enP2 = 0;
        var fuera2 = 0;
        foreach (var (periodo, esP1) in new[] { (_p1, true), (_p2, false) })
        {
            var dto = await reportes.TareoFinalAsync(
                new FiltroReporte { Alcance = AlcanceReporte.Periodo, PeriodoId = periodo, PlantaId = PlantaP01 });
            var fila = dto.Vacaciones.Single(v => v.Dni == t.NumeroDocumento);
            (fila.DiasMesPeriodo + fila.DiasMesSiguiente).ShouldBe(11, "ningún día se pierde ni se repite dentro de una fila");
            if (esP1)
            {
                (enP1, fuera1) = (fila.DiasMesPeriodo, fila.DiasMesSiguiente);
            }
            else
            {
                (enP2, fuera2) = (fila.DiasMesPeriodo, fila.DiasMesSiguiente);
            }
        }

        enP1.ShouldBe(6, "20–25/11 están en P1");
        fuera1.ShouldBe(5);
        enP2.ShouldBe(5, "26–30/11 están en P2");
        fuera2.ShouldBe(6);
        (enP1 + enP2).ShouldBe(11, "la suma de los días EN el periodo de cada libro es la duración real");
    }

    // ───────────── turno auxiliar ─────────────

    private async Task<long> TurnoTardeAsync()
    {
        var existente = await _contexto.Turnos.FirstOrDefaultAsync(t => t.Codigo == "TRD");
        if (existente is not null)
        {
            return existente.Id;
        }

        var tarde = new Turno
        {
            Codigo = "TRD", Nombre = "Tarde de prueba", HoraInicio = new TimeOnly(13, 0), HoraFin = new TimeOnly(21, 0),
            MinutosRefrigerio = 0, MinutosTolerancia = 0, MinutosAnticipacionEntrada = 15,
            MinutosAnticipacionSalida = 5, MinutosGraciaSalida = 0, MinutosJornadaOrdinaria = 480,
            DiasAplicables = DiasSemana.Todos, CreadoPor = "test"
        };
        tarde.Versiones.Add(VersionTurno.De(tarde, VersionTurno.VigenciaOriginal, "test"));
        _contexto.Turnos.Add(tarde);
        await _contexto.SaveChangesAsync();
        return tarde.Id;
    }
}
