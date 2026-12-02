using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Programacion.Dto;
using ControlMarcacion.Domain.Auditoria;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Auditoria;
using ControlMarcacion.Infrastructure.Programacion;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Programacion;

/// <summary>
/// Integridad histórica de <c>AsignacionTurno</c> en la programación masiva: la fecha efectiva
/// resuelve por intervalos, no pisa lo posterior, no solapa, valida todos los periodos que toca
/// y deja evidencia de auditoría. Sobre una base SQLite temporal con ruta explícita (archivo en
/// <c>Path.GetTempPath()</c>), con el interceptor de auditoría real.
/// </summary>
public sealed class IntegridadHistoricaAsignacionTurnoTests : IDisposable
{
    private static readonly DateOnly Fecha = new(2026, 11, 6);

    private readonly string _ruta = Path.Combine(
        Path.GetTempPath(), $"control-marcacion-integridad-turnos-{Guid.NewGuid():N}.db");

    private readonly MarcacionDbContext _contexto;
    private readonly Application.Catalogos.IServicioPeriodos _periodos =
        Substitute.For<Application.Catalogos.IServicioPeriodos>();
    private readonly long _diu;
    private readonly long _noc;
    private readonly long _tercero;
    private int _documento = 80000000;

    public IntegridadHistoricaAsignacionTurnoTests()
    {
        var proveedor = Substitute.For<IProveedorUsuarioActual>();
        proveedor.Usuario.Returns("coord");

        _contexto = new MarcacionDbContext(new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseSqlite($"Data Source={_ruta}")
            .AddInterceptors(new InterceptorAuditoria(proveedor))
            .Options);
        _contexto.Database.EnsureCreated();

        _diu = _contexto.Turnos.First(t => t.Codigo == "DIU").Id;
        _noc = _contexto.Turnos.First(t => t.Codigo == "NOC").Id;

        // Un tercer turno activo, distinto de DIU y NOC.
        var tarde = new Turno
        {
            Codigo = "TRD", Nombre = "Tarde de prueba", HoraInicio = new TimeOnly(13, 0), HoraFin = new TimeOnly(21, 0),
            MinutosRefrigerio = 0, MinutosTolerancia = 0, MinutosAnticipacionEntrada = 15,
            MinutosAnticipacionSalida = 5, MinutosGraciaSalida = 0, MinutosJornadaOrdinaria = 480,
            DiasAplicables = DiasSemana.Todos, CreadoPor = "test"
        };
        tarde.Versiones.Add(VersionTurno.De(tarde, VersionTurno.VigenciaOriginal, "test"));
        _contexto.Turnos.Add(tarde);
        _contexto.SaveChanges();
        _tercero = tarde.Id;

        SinPeriodosCerrados();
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

    // ───────────── helpers ─────────────

    private void SinPeriodosCerrados() =>
        _periodos.ListarAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PeriodoListaDto>>([]));

    private void PeriodoCerrado(string codigo, DateOnly inicio, DateOnly fin) =>
        _periodos.ListarAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PeriodoListaDto>>(
            [
                new PeriodoListaDto(1, codigo, codigo, inicio, fin, EstadoPeriodo.Cerrado,
                    DateTime.Now, "admin", null, null, null, true, 0)
            ]));

    private ServicioProgramacionMasiva Servicio() => new(_contexto, new AlcanceSinRestriccion(), _periodos);

    private async Task<Trabajador> TrabajadorAsync(
        DateOnly? ingreso = null,
        params (long? Turno, DateOnly Inicio, DateOnly? Fin)[] asignaciones)
    {
        var documento = (++_documento).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var t = new Trabajador
        {
            TipoDocumentoId = 1,
            NumeroDocumento = documento,
            ApellidoPaterno = "INTEGRIDAD",
            ApellidoMaterno = $"T{documento}",
            Nombres = "PRUEBA",
            Sexo = Sexo.Masculino,
            EmpresaId = 2,
            TipoPlanilla = TipoPlanilla.Obrero,
            PlantaId = 3,
            PuestoId = 1,
            FechaIngreso = ingreso ?? new DateOnly(2020, 1, 1)
        };
        foreach (var (turno, inicio, fin) in asignaciones)
        {
            t.AsignacionesTurno.Add(new AsignacionTurno { TurnoId = turno, FechaInicio = inicio, FechaFin = fin });
        }

        t.AbrirVinculo("test");
        _contexto.Trabajadores.Add(t);
        await _contexto.SaveChangesAsync();
        return t;
    }

    private static SolicitudProgramacionMasiva Solicitud(long turno, DateOnly fecha, params long[] ids) =>
        // Estos escenarios prueban la integridad de la línea de tiempo, no la conservación por
        // defecto (eso lo cubre ProgramacionMasivaTests): autoriza siempre el reemplazo.
        new(PlantaId: 3, TurnoId: turno, FechaEfectiva: fecha, TrabajadorIds: ids, AutorizarReemplazo: ids);

    private async Task<ResultadoProgramacionMasiva> ProgramarAsync(long turno, DateOnly fecha, params long[] ids)
    {
        var servicio = Servicio();
        var solicitud = Solicitud(turno, fecha, ids);
        var previsualizacion = await servicio.PrevisualizarAsync(solicitud);
        return await servicio.ConfirmarAsync(solicitud, previsualizacion.Hash, "coord");
    }

    private async Task<List<AsignacionTurno>> LineaAsync(long trabajadorId) =>
        await _contexto.AsignacionesTurno.AsNoTracking()
            .Where(a => a.TrabajadorId == trabajadorId)
            .OrderBy(a => a.FechaInicio)
            .ToListAsync();

    /// <summary>Mismo predicado que usa ResolverTurno del cálculo del tareo: la asignación que cubre la fecha.</summary>
    private static long? TurnoEn(IEnumerable<AsignacionTurno> linea, DateOnly fecha) =>
        linea.SingleOrDefault(a => a.EstaVigenteEn(fecha))?.TurnoId;

    private static void DebeSerSana(IReadOnlyList<AsignacionTurno> linea)
    {
        ValidadorVigencias.GarantizarLineaDeTiempoSana(linea, "turno");
        linea.ShouldAllBe(a => a.FechaFin == null || a.FechaFin >= a.FechaInicio, "ningún intervalo vacío ni invertido");
        linea.Count(a => a.FechaFin is null).ShouldBeLessThanOrEqualTo(1);
    }

    private static DateOnly D(int anio, int mes, int dia) => new(anio, mes, dia);

    // ───────────── pruebas ─────────────

    [Fact]
    public async Task Crea_la_asignacion_inicial_cuando_no_tiene_ninguna()
    {
        var t = await TrabajadorAsync();

        var resultado = await ProgramarAsync(_noc, Fecha, t.Id);

        resultado.Programados.ShouldBe(1);
        var linea = await LineaAsync(t.Id);
        linea.ShouldHaveSingleItem();
        linea[0].TurnoId.ShouldBe(_noc);
        linea[0].FechaInicio.ShouldBe(Fecha);
        linea[0].FechaFin.ShouldBeNull();
    }

    [Fact]
    public async Task Divide_una_asignacion_existente_y_resuelve_el_turno_por_fecha()
    {
        var t = await TrabajadorAsync(null, (_diu, D(2026, 7, 1), null));

        await ProgramarAsync(_noc, Fecha, t.Id);

        var linea = await LineaAsync(t.Id);
        linea.Count.ShouldBe(2);
        DebeSerSana(linea);
        TurnoEn(linea, D(2026, 11, 5)).ShouldBe(_diu, "el día previo conserva el turno de entonces");
        TurnoEn(linea, Fecha).ShouldBe(_noc);
        TurnoEn(linea, D(2026, 12, 31)).ShouldBe(_noc);
        TurnoEn(linea, D(2026, 7, 1)).ShouldBe(_diu, "el pasado no se reescribe");
    }

    [Fact]
    public async Task Dividir_preserva_las_asignaciones_posteriores_sin_modificarlas()
    {
        // DIU julio-diciembre, luego una asignación futura ya programada con otro turno.
        var t = await TrabajadorAsync(null,
            (_diu, D(2026, 7, 1), D(2026, 12, 31)),
            (_noc, D(2027, 1, 1), null));
        var posterior = (await LineaAsync(t.Id)).Single(a => a.FechaInicio == D(2027, 1, 1));

        await ProgramarAsync(_tercero, Fecha, t.Id);

        var linea = await LineaAsync(t.Id);
        linea.Count.ShouldBe(3);
        DebeSerSana(linea);
        TurnoEn(linea, D(2026, 11, 5)).ShouldBe(_diu);
        TurnoEn(linea, Fecha).ShouldBe(_tercero);
        TurnoEn(linea, D(2026, 12, 31)).ShouldBe(_tercero, "el cambio solo alcanza el tramo que cubría la fecha");

        var intacta = linea.Single(a => a.FechaInicio == D(2027, 1, 1));
        intacta.Id.ShouldBe(posterior.Id);
        intacta.TurnoId.ShouldBe(_noc);
        intacta.FechaFin.ShouldBeNull();
        intacta.ModificadoPor.ShouldBeNull("la programación posterior no se toca ni se marca como modificada");
    }

    [Fact]
    public async Task Si_lo_posterior_ya_es_del_turno_pedido_se_adelanta_su_inicio_y_queda_auditado()
    {
        var t = await TrabajadorAsync(null,
            (_diu, D(2026, 7, 1), D(2026, 12, 31)),
            (_noc, D(2027, 1, 1), null));
        var posterior = (await LineaAsync(t.Id)).Single(a => a.FechaInicio == D(2027, 1, 1));
        var antes = _contexto.RegistrosAuditoria.Count();

        await ProgramarAsync(_noc, Fecha, t.Id);

        var linea = await LineaAsync(t.Id);
        linea.Count.ShouldBe(2, "sin fragmentar: no hay dos tramos NOC consecutivos");
        DebeSerSana(linea);
        TurnoEn(linea, D(2026, 11, 5)).ShouldBe(_diu);
        TurnoEn(linea, Fecha).ShouldBe(_noc);
        TurnoEn(linea, D(2027, 6, 1)).ShouldBe(_noc);
        linea.Single(a => a.Id == posterior.Id).FechaInicio.ShouldBe(Fecha);

        var evidencia = await _contexto.RegistrosAuditoria.AsNoTracking()
            .Where(r => r.Id > antes && r.Tabla == "asignacion_turno" && r.Operacion == OperacionAuditada.Modificacion)
            .ToListAsync();
        evidencia.Count.ShouldBe(2, "se audita el recorte de la original y el adelanto de la posterior");
        evidencia.ShouldAllBe(r => r.Usuario == "coord");
    }

    [Fact]
    public async Task Sustituye_desde_su_misma_fecha_de_inicio_sin_crear_intervalos_vacios()
    {
        var t = await TrabajadorAsync(null,
            (_diu, D(2026, 10, 1), D(2026, 11, 5)),
            (_diu, Fecha, D(2026, 11, 30)),
            (_diu, D(2026, 12, 1), null));
        var objetivo = (await LineaAsync(t.Id)).Single(a => a.FechaInicio == Fecha);

        await ProgramarAsync(_noc, Fecha, t.Id);

        var linea = await LineaAsync(t.Id);
        linea.Count.ShouldBe(3, "se sustituye en sitio: ni filas nuevas ni intervalos de cero días");
        DebeSerSana(linea);
        var sustituida = linea.Single(a => a.Id == objetivo.Id);
        sustituida.TurnoId.ShouldBe(_noc);
        sustituida.FechaInicio.ShouldBe(Fecha);
        sustituida.FechaFin.ShouldBe(D(2026, 11, 30));
        TurnoEn(linea, D(2026, 12, 1)).ShouldBe(_diu);
    }

    [Fact]
    public async Task Inserta_antes_de_una_asignacion_futura_sin_tocarla()
    {
        // Ingresó en 2026; su primera asignación empieza el 1/12.
        var t = await TrabajadorAsync(D(2026, 1, 1), (_diu, D(2026, 12, 1), null));

        await ProgramarAsync(_noc, Fecha, t.Id);

        var linea = await LineaAsync(t.Id);
        linea.Count.ShouldBe(2);
        DebeSerSana(linea);
        TurnoEn(linea, D(2026, 11, 5)).ShouldBeNull("antes de la fecha efectiva sigue sin turno");
        TurnoEn(linea, Fecha).ShouldBe(_noc);
        TurnoEn(linea, D(2026, 11, 30)).ShouldBe(_noc);
        TurnoEn(linea, D(2026, 12, 1)).ShouldBe(_diu);
        linea.Single(a => a.FechaInicio == D(2026, 12, 1)).ModificadoPor.ShouldBeNull();
    }

    [Fact]
    public async Task Repetir_el_mismo_turno_no_duplica_ni_modifica()
    {
        var t = await TrabajadorAsync(null, (_diu, D(2026, 7, 1), null));

        (await ProgramarAsync(_noc, Fecha, t.Id)).Reemplazados.ShouldBe(1);
        var despuesDeLaPrimera = await LineaAsync(t.Id);

        var segunda = await ProgramarAsync(_noc, Fecha, t.Id);
        var tercera = await ProgramarAsync(_noc, Fecha.AddDays(10), t.Id); // dentro del mismo tramo NOC

        segunda.Programados.ShouldBe(0);
        segunda.Reemplazados.ShouldBe(0);
        segunda.SinCambio.ShouldBe(1);
        tercera.Programados.ShouldBe(0);
        tercera.Reemplazados.ShouldBe(0);
        var despues = await LineaAsync(t.Id);
        despues.Count.ShouldBe(despuesDeLaPrimera.Count);
        despues.Select(a => (a.Id, a.TurnoId, a.FechaInicio, a.FechaFin))
            .ShouldBe(despuesDeLaPrimera.Select(a => (a.Id, a.TurnoId, a.FechaInicio, a.FechaFin)));
    }

    [Fact]
    public async Task Rechaza_la_fecha_anterior_al_ingreso_sin_impedir_al_resto()
    {
        var sano = await TrabajadorAsync(null, (_diu, D(2026, 7, 1), null));
        var reciente = await TrabajadorAsync(D(2026, 11, 20));

        var resultado = await ProgramarAsync(_noc, Fecha, sano.Id, reciente.Id);

        resultado.Bloqueados.ShouldBe(1);
        resultado.Reemplazados.ShouldBe(1, "sano es válido y está autorizado: un conflicto ajeno no lo bloquea");
        resultado.Detalle.Single().Motivo.ShouldContain("anterior al ingreso");
        (await LineaAsync(sano.Id)).Single(a => a.FechaFin == null).TurnoId.ShouldBe(_noc);
        (await LineaAsync(reciente.Id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Rechaza_una_linea_de_tiempo_con_solapamiento_sin_impedir_al_resto()
    {
        var sano = await TrabajadorAsync(null, (_diu, D(2026, 7, 1), null));
        // Dañado: abierta desde 2020 y otra cerrada dentro de ese rango.
        var danado = await TrabajadorAsync(null,
            (_diu, D(2020, 1, 1), null),
            (_noc, D(2025, 1, 1), D(2025, 6, 30)));

        var servicio = Servicio();
        var solicitud = Solicitud(_noc, Fecha, sano.Id, danado.Id); // autoriza el reemplazo de los dos
        var previsualizacion = await servicio.PrevisualizarAsync(solicitud);
        previsualizacion.Filas.Single(f => f.TrabajadorId == danado.Id).Estado
            .ShouldBe(EstadoFilaProgramacionMasiva.Bloqueado);
        previsualizacion.Filas.Single(f => f.TrabajadorId == sano.Id).Estado
            .ShouldBe(EstadoFilaProgramacionMasiva.Reemplazo);

        var resultado = await servicio.ConfirmarAsync(solicitud, previsualizacion.Hash, "coord");

        resultado.Bloqueados.ShouldBe(1);
        resultado.Reemplazados.ShouldBe(1, "sano es válido: la línea dañada de danado no lo bloquea");
        resultado.Detalle.Single().Motivo.ShouldContain("a la vez");
        (await LineaAsync(sano.Id)).Single(a => a.FechaFin == null).TurnoId.ShouldBe(_noc);
        (await LineaAsync(danado.Id)).Count.ShouldBe(2, "danado no se tocó: ni se arregló ni se dañó más");
    }

    [Fact]
    public async Task Rechaza_un_cambio_que_alcanza_un_periodo_cerrado_aunque_la_fecha_efectiva_este_abierta()
    {
        // Periodo cerrado: septiembre. La fecha pedida (6/11) está en periodo abierto, pero el
        // tramo que se cambiaría (6/11 → 15/9 del año siguiente) no.
        PeriodoCerrado("2027-09", D(2027, 9, 1), D(2027, 9, 30));
        var t = await TrabajadorAsync(null, (_diu, D(2026, 7, 1), D(2027, 9, 15)), (_noc, D(2027, 9, 16), null));

        var servicio = Servicio();
        var solicitud = Solicitud(_noc, Fecha, t.Id);

        var ex = await Should.ThrowAsync<ReglaNegocioException>(() => servicio.PrevisualizarAsync(solicitud));
        ex.Message.ShouldContain("2027-09");
        ex.Message.ShouldContain("cerrado");

        // También en la confirmación (hash arbitrario: la validación de periodos va antes de aplicar
        // y la previsualización ya la rechazó con el mismo criterio).
        var linea = await LineaAsync(t.Id);
        linea.Count.ShouldBe(2);
        linea[0].FechaFin.ShouldBe(D(2027, 9, 15));
    }

    [Fact]
    public async Task Un_cambio_que_no_llega_al_periodo_cerrado_se_permite_incluso_hacia_atras()
    {
        // Julio cerrado; corrección retroactiva en periodo abierto (octubre) sobre un tramo cerrado en agosto.
        PeriodoCerrado("2026-07", D(2026, 7, 1), D(2026, 7, 31));
        var t = await TrabajadorAsync(null,
            (_diu, D(2026, 7, 1), D(2026, 10, 31)),
            (_noc, D(2026, 11, 1), null));

        var resultado = await ProgramarAsync(_noc, D(2026, 10, 10), t.Id);

        resultado.Reemplazados.ShouldBe(1);
        var linea = await LineaAsync(t.Id);
        DebeSerSana(linea);
        TurnoEn(linea, D(2026, 7, 31)).ShouldBe(_diu, "julio cerrado no se tocó");
        TurnoEn(linea, D(2026, 10, 9)).ShouldBe(_diu);
        TurnoEn(linea, D(2026, 10, 10)).ShouldBe(_noc);
        TurnoEn(linea, D(2026, 11, 1)).ShouldBe(_noc);
    }

    [Fact]
    public async Task Deja_evidencia_de_auditoria_del_valor_anterior_el_nuevo_y_el_operador()
    {
        var t = await TrabajadorAsync(null,
            (_diu, D(2026, 10, 1), D(2026, 11, 5)),
            (_diu, Fecha, null));
        var objetivo = (await LineaAsync(t.Id)).Single(a => a.FechaInicio == Fecha);
        var antes = _contexto.RegistrosAuditoria.Count();

        await ProgramarAsync(_noc, Fecha, t.Id);

        var registros = await _contexto.RegistrosAuditoria.AsNoTracking()
            .Where(r => r.Id > antes && r.ClaveRegistro == objetivo.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .ToListAsync();
        var cambio = registros.Single(r => r.Operacion == OperacionAuditada.Modificacion);
        cambio.Usuario.ShouldBe("coord");
        cambio.FechaHora.ShouldNotBe(default);
        cambio.Detalle.ShouldContain("TurnoId");
        cambio.Detalle.ShouldContain($"\"anterior\":\"{_diu}\"");
        cambio.Detalle.ShouldContain($"\"nuevo\":\"{_noc}\"");
    }

    [Fact]
    public async Task La_division_deja_auditado_el_cierre_de_la_original_y_el_alta_de_la_nueva()
    {
        var t = await TrabajadorAsync(null, (_diu, D(2026, 7, 1), null));
        var original = (await LineaAsync(t.Id)).Single();

        await ProgramarAsync(_noc, Fecha, t.Id);

        var registros = await _contexto.RegistrosAuditoria.AsNoTracking()
            .Where(r => r.Tabla == "asignacion_turno" && r.Usuario == "coord")
            .ToListAsync();
        var cierre = registros.Single(r =>
            r.Operacion == OperacionAuditada.Modificacion
            && r.ClaveRegistro == original.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        cierre.Detalle.ShouldContain("FechaFin");
        cierre.Detalle.ShouldContain("11/05/2026"); // la bitácora escribe fechas en cultura invariante (MM/dd/yyyy)
        // Además del alta de la fixture (la original), hay exactamente un alta: la del tramo nuevo.
        registros.Count(r => r.Operacion == OperacionAuditada.Insercion
                             && r.ClaveRegistro != original.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .ShouldBe(1);
    }

    [Fact]
    public async Task Cinco_trabajadores_se_asignan_sin_afectar_a_otros_ni_a_otras_fechas()
    {
        var elegidos = new List<Trabajador>
        {
            await TrabajadorAsync(),                                                  // sin turno
            await TrabajadorAsync(null, (_diu, D(2026, 7, 1), null)),                 // vigente: se divide
            await TrabajadorAsync(null, (_diu, D(2026, 7, 1), D(2026, 12, 31)), (_noc, D(2027, 1, 1), null)),
            await TrabajadorAsync(null, (_noc, D(2026, 7, 1), null)),                 // ya tiene NOC: sin cambio
            await TrabajadorAsync(null, (_diu, Fecha, null))                          // empieza justo ese día
        };
        var ajenos = new List<Trabajador>
        {
            await TrabajadorAsync(null, (_diu, D(2026, 7, 1), null)),
            await TrabajadorAsync(null, (_diu, D(2026, 7, 1), D(2026, 12, 31)), (_noc, D(2027, 1, 1), null)),
            await TrabajadorAsync()
        };
        var fotoAjenos = new Dictionary<long, List<(long Id, long? Turno, DateOnly Inicio, DateOnly? Fin, string? Mod)>>();
        foreach (var a in ajenos)
        {
            fotoAjenos[a.Id] = (await LineaAsync(a.Id))
                .Select(x => (x.Id, x.TurnoId, x.FechaInicio, x.FechaFin, x.ModificadoPor)).ToList();
        }

        var resultado = await ProgramarAsync(_noc, Fecha, elegidos.Select(e => e.Id).ToArray());

        resultado.Bloqueados.ShouldBe(0);
        resultado.Programados.ShouldBe(1, "el que no tenía ningún turno previo");
        resultado.Reemplazados.ShouldBe(3, "los tres que tenían una programación distinta, autorizada");
        resultado.SinCambio.ShouldBe(1);

        foreach (var e in elegidos)
        {
            var linea = await LineaAsync(e.Id);
            DebeSerSana(linea);
            TurnoEn(linea, Fecha).ShouldBe(_noc, $"{e.NumeroDocumento} rige NOC el 06/11/2026");
        }

        // Antes de la fecha efectiva, lo histórico no cambió.
        TurnoEn(await LineaAsync(elegidos[1].Id), D(2026, 11, 5)).ShouldBe(_diu);
        TurnoEn(await LineaAsync(elegidos[0].Id), D(2026, 11, 5)).ShouldBeNull();
        TurnoEn(await LineaAsync(elegidos[2].Id), D(2027, 1, 1)).ShouldBe(_noc, "lo posterior se conserva");

        // Los demás trabajadores, intactos fila por fila.
        foreach (var a in ajenos)
        {
            (await LineaAsync(a.Id))
                .Select(x => (x.Id, x.TurnoId, x.FechaInicio, x.FechaFin, x.ModificadoPor))
                .ShouldBe(fotoAjenos[a.Id]);
        }
    }
}
