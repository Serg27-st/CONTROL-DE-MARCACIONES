using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Domain.Solicitudes;
using ControlMarcacion.Infrastructure.Persistencia.Consultas;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Infrastructure.Persistencia.Servicios;

internal enum OrigenProgramacionEfectiva
{
    SinOrigen,
    Excepcion,
    TurnoFijo,
    Cuadrilla
}

internal sealed record VigenciaProgramacionEfectiva(DateOnly Desde, DateOnly? Hasta)
{
    internal VigenciaProgramacionEfectiva Intersectar(DateOnly desde, DateOnly? hasta) => new(
        desde > Desde ? desde : Desde,
        Hasta is null || hasta < Hasta ? hasta : Hasta);
}

internal sealed record AsignacionBaseProgramacion(
    long Id, long? TurnoId, long? CuadrillaId, DateOnly Desde, DateOnly? Hasta);

internal sealed record ProgramacionEfectiva(long TrabajadorId, DateOnly FechaJornada, long PlantaId)
{
    public long? PeriodoLaboralId { get; init; }
    public EstadoProgramacionDiaria Estado { get; init; } = EstadoProgramacionDiaria.SinProgramacion;
    public bool EsDescanso { get; init; }
    public OrigenProgramacionEfectiva Origen { get; init; }
    public AsignacionBaseProgramacion? AsignacionBase { get; init; }
    public long? ExcepcionId { get; init; }
    public long? SolicitudOrigenId { get; init; }
    public long? ProgramacionCuadrillaId { get; init; }
    public string? CodigoCuadrilla { get; init; }
    public long? TramoId { get; init; }
    public int? DiaDentroDelTramo { get; init; }
    public TipoVigenciaProgramacionCuadrilla? TipoVigenciaCuadrilla { get; init; }
    public long? TurnoId { get; init; }
    public long? VersionTurnoId { get; init; }
    public Turno? Turno { get; init; }
    public VigenciaProgramacionEfectiva? Vigencia { get; init; }
    public DateTime? EntradaPrevista { get; init; }
    public DateTime? SalidaPrevista { get; init; }
    public string? Diagnostico { get; init; }
}

/// <summary>Resuelve una fecha dentro de la planta histórica indicada por un consumidor autorizado.</summary>
internal sealed class ResolvedorProgramacionEfectiva(MarcacionDbContext contexto)
{
    public Task<ProgramacionEfectiva> ResolverAsync(
        long trabajadorId, DateOnly fecha, long plantaEfectivaId, CancellationToken cancelacion = default) =>
        EnLecturaAsync(contexto, async () =>
        {
            var lote = await CargarAsync([trabajadorId], fecha, fecha, cancelacion).ConfigureAwait(false);
            return lote.Resolver(trabajadorId, fecha, plantaEfectivaId);
        }, cancelacion);

    internal static async Task<T> EnLecturaAsync<T>(MarcacionDbContext contexto, Func<Task<T>> leer, CancellationToken cancelacion)
    {
        if (!contexto.Database.IsRelational() || contexto.Database.CurrentTransaction is not null)
        {
            return await leer().ConfigureAwait(false);
        }

        await contexto.Database.OpenConnectionAsync(cancelacion).ConfigureAwait(false);
        try
        {
            var conexion = (SqliteConnection)contexto.Database.GetDbConnection();
            await using var lectura = conexion.BeginTransaction(deferred: true);
            await using var transaccion = await contexto.Database.UseTransactionAsync(lectura, cancelacion).ConfigureAwait(false);
            return await leer().ConfigureAwait(false);
        }
        finally
        {
            await contexto.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    internal async Task<LoteProgramacionEfectiva> CargarAsync(
        IReadOnlyCollection<long> ids, DateOnly desde, DateOnly hasta, CancellationToken cancelacion,
        IReadOnlyCollection<long>? cuadrillasAdicionales = null)
    {
        var historias = await new ConsultaContextoLaboral(contexto)
            .CargarRangoAsync(desde, hasta, ids, cancelacion).ConfigureAwait(false);
        var bases = await contexto.AsignacionesTurno.AsNoTracking().Include(a => a.Cuadrilla)
            .Where(a => ids.Contains(a.TrabajadorId) && a.FechaInicio <= hasta
                && (a.FechaFin == null || a.FechaFin >= desde)).ToListAsync(cancelacion).ConfigureAwait(false);
        // Conserva también las autorizadas que limitan la vigencia inmediatamente anterior o posterior.
        var excepciones = await contexto.ExcepcionesTurno.AsNoTracking()
            .Where(e => ids.Contains(e.TrabajadorId) && e.Estado == EstadoExcepcionTurno.Autorizada)
            .ToListAsync(cancelacion).ConfigureAwait(false);
        var grupos = bases.Where(a => a.CuadrillaId.HasValue).Select(a => a.CuadrillaId!.Value)
            .Concat(cuadrillasAdicionales ?? []).Distinct().ToList();
        var colectivas = grupos.Count == 0 ? [] : await contexto.ProgramacionesCuadrilla.AsNoTracking()
            .Include(p => p.Tramos).Where(p => grupos.Contains(p.CuadrillaId) && p.Activo
                && p.FechaInicio <= hasta && (p.FechaFin == null || p.FechaFin >= desde))
            .ToListAsync(cancelacion).ConfigureAwait(false);
        var turnos = await contexto.Turnos.AsNoTracking().Include(t => t.PlantasHabilitadas)
            .ToDictionaryAsync(t => t.Id, cancelacion).ConfigureAwait(false);
        var versiones = await contexto.VersionesTurno.AsNoTracking()
            .Where(v => v.Activo && v.FechaInicio <= hasta && (v.FechaFin == null || v.FechaFin >= desde))
            .ToListAsync(cancelacion).ConfigureAwait(false);
        return new LoteProgramacionEfectiva(historias, bases.ToLookup(a => a.TrabajadorId),
            excepciones.ToLookup(e => e.TrabajadorId), colectivas.GroupBy(p => p.CuadrillaId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<ProgramacionCuadrilla>)g.ToList()),
            new CatalogoProgramacionEfectiva(turnos, versiones.ToLookup(v => v.TurnoId)));
    }
}

internal sealed class CatalogoProgramacionEfectiva(Dictionary<long, Turno> turnos, ILookup<long, VersionTurno> versiones)
{
    private readonly Dictionary<long, Turno> hidratados = [];
    internal IReadOnlyDictionary<long, Turno> Turnos => turnos;

    internal List<VersionTurno> VersionesVigentes(long turnoId, DateOnly fecha) =>
        versiones[turnoId].Where(v => v.EstaVigenteEn(fecha)).Take(2).ToList();

    internal Turno Hidratar(VersionTurno version)
    {
        if (!hidratados.TryGetValue(version.Id, out var horario))
        {
            horario = version.AplicarA(turnos[version.TurnoId]);
            hidratados.Add(version.Id, horario);
        }

        return horario;
    }

    internal Turno? HorarioParaLegado(long? turnoId, DateOnly fecha)
    {
        if (turnoId is not { } id)
        {
            return null;
        }

        var version = VersionesVigentes(id, fecha).FirstOrDefault();
        return version is null ? turnos.GetValueOrDefault(id) : Hidratar(version);
    }
}

internal sealed class LoteProgramacionEfectiva(
    IReadOnlyDictionary<long, HistoriaLaboralTrabajador> historias,
    ILookup<long, AsignacionTurno> asignaciones,
    ILookup<long, ExcepcionTurno> excepcionesPorTrabajador,
    Dictionary<long, IReadOnlyList<ProgramacionCuadrilla>> programaciones,
    CatalogoProgramacionEfectiva catalogo)
{
    internal CatalogoProgramacionEfectiva Catalogo => catalogo;
    internal IEnumerable<AsignacionTurno> Asignaciones => asignaciones.SelectMany(g => g);
    internal IEnumerable<ExcepcionTurno> Excepciones(long trabajadorId) => excepcionesPorTrabajador[trabajadorId];

    internal LoteProgramacionEfectiva ConCiclo(long cuadrillaId, IReadOnlyList<ProgramacionCuadrilla> ciclo) =>
        new(historias, asignaciones, excepcionesPorTrabajador,
            new Dictionary<long, IReadOnlyList<ProgramacionCuadrilla>>(programaciones) { [cuadrillaId] = ciclo }, catalogo);

    internal ProgramacionEfectiva Resolver(long trabajadorId, DateOnly fecha, long? plantaEfectivaId = null) =>
        ResolverConExcepciones(trabajadorId, fecha, Excepciones(trabajadorId), plantaEfectivaId);

    internal ProgramacionEfectiva ResolverConExcepciones(long trabajadorId, DateOnly fecha,
        IEnumerable<ExcepcionTurno> excepcionesDelTrabajador, long? plantaEfectivaId = null,
        AsignacionTurno? basePropuesta = null)
    {
        var resultado = new ProgramacionEfectiva(trabajadorId, fecha, plantaEfectivaId ?? 0);
        if (!historias.TryGetValue(trabajadorId, out var historia))
        {
            return resultado with { Diagnostico = "No existe vínculo laboral vigente para esa fecha." };
        }

        var laboral = historia.Resolver(fecha);
        if (laboral.Estado == EstadoResolucionContextoLaboral.ErrorConfiguracion)
        {
            return Error(resultado, "La historia de vínculo laboral o planta es ambigua.");
        }

        if (laboral.Contexto is not { PlantaId: { } planta } vinculo || (plantaEfectivaId.HasValue && planta != plantaEfectivaId))
        {
            return resultado with { Diagnostico = "La planta indicada no corresponde a la historia laboral de esa fecha." };
        }

        var tramoPlanta = historia.Periodos.Single(p => p.PeriodoLaboralId == vinculo.PeriodoLaboralId)
            .Plantas.Single(p => p.Contiene(fecha));
        var vigenciaLaboral = new VigenciaProgramacionEfectiva(vinculo.FechaInicio, vinculo.FechaFin)
            .Intersectar(tramoPlanta.FechaInicio, tramoPlanta.FechaFin);
        resultado = resultado with { PeriodoLaboralId = vinculo.PeriodoLaboralId, PlantaId = planta };
        var bases = basePropuesta is null
            ? asignaciones[trabajadorId].Where(a => a.EstaVigenteEn(fecha)).Take(2).ToList()
            : [basePropuesta];
        if (bases.Count > 1)
        {
            return Error(resultado, "Existen asignaciones base solapadas en la fecha.");
        }

        var asignacion = bases.SingleOrDefault();
        if (asignacion is not null)
        {
            if (asignacion.CuadrillaId is not null && asignacion.Cuadrilla?.PlantaId != planta)
            {
                return Error(resultado, "La cuadrilla de la asignación base no coincide con la planta histórica.");
            }

            resultado = resultado with { AsignacionBase = new(asignacion.Id, asignacion.TurnoId, asignacion.CuadrillaId,
                asignacion.FechaInicio, asignacion.FechaFin) };
        }

        var autorizadas = excepcionesDelTrabajador
            .Where(e => e.PeriodoLaboralId == vinculo.PeriodoLaboralId && e.PlantaId == planta).ToList();
        var excepciones = autorizadas.Where(e => e.FechaInicio <= fecha && fecha <= e.FechaFin).Take(2).ToList();
        if (excepciones.Count > 1)
        {
            return Error(resultado, "Existen excepciones autorizadas solapadas en la fecha.");
        }

        if (excepciones.SingleOrDefault() is { } excepcion)
        {
            return ResolverTurno(resultado with
            {
                Origen = OrigenProgramacionEfectiva.Excepcion,
                ExcepcionId = excepcion.Id,
                SolicitudOrigenId = excepcion.SolicitudOrigenId,
                Vigencia = vigenciaLaboral.Intersectar(excepcion.FechaInicio, excepcion.FechaFin)
            }, excepcion.TurnoId);
        }

        if (asignacion is null)
        {
            return resultado with { Diagnostico = "No existe programación base vigente para esa fecha." };
        }

        var finAnterior = autorizadas.Where(e => e.FechaFin < fecha).Max(e => (DateOnly?)e.FechaFin);
        var inicioPosterior = autorizadas.Where(e => e.FechaInicio > fecha).Min(e => (DateOnly?)e.FechaInicio);
        var vigenciaBase = vigenciaLaboral.Intersectar(asignacion.FechaInicio, asignacion.FechaFin)
            .Intersectar(finAnterior?.AddDays(1) ?? DateOnly.MinValue, inicioPosterior?.AddDays(-1));
        return ResolverBase(resultado with { Vigencia = vigenciaBase }, asignacion);
    }

    private ProgramacionEfectiva ResolverBase(ProgramacionEfectiva resultado, AsignacionTurno asignacion)
    {
        if (asignacion.TurnoId is { } fijo)
        {
            return ResolverTurno(resultado with { Origen = OrigenProgramacionEfectiva.TurnoFijo }, fijo);
        }

        if (asignacion.CuadrillaId is not { } cuadrillaId)
        {
            return Error(resultado, "La asignación base no identifica un turno ni una cuadrilla.");
        }

        var fecha = resultado.FechaJornada;
        resultado = resultado with { Origen = OrigenProgramacionEfectiva.Cuadrilla, CodigoCuadrilla = asignacion.Cuadrilla?.Codigo };
        var colectivas = (programaciones.GetValueOrDefault(cuadrillaId) ?? [])
            .Where(p => p.EstaVigenteEn(fecha)).Take(2).ToList();
        if (colectivas.Count > 1)
        {
            return Error(resultado, "Existen programaciones de cuadrilla solapadas en la fecha.");
        }

        if (colectivas.SingleOrDefault() is not { } colectiva)
        {
            return resultado with { Vigencia = null, Diagnostico = "La cuadrilla no tiene un ciclo vigente en esa fecha." };
        }

        var resuelto = colectiva.ResolverEn(fecha);
        resultado = resultado with { ProgramacionCuadrillaId = colectiva.Id, TipoVigenciaCuadrilla = colectiva.TipoVigencia };
        if (resuelto.Estado == EstadoProgramacionDiaria.ErrorConfiguracion)
        {
            return Error(resultado, resuelto.Error ?? "El ciclo de la cuadrilla es inválido.");
        }

        if (resuelto.TramoId is not { } tramoId || resuelto.DiaDentroDelTramo is not { } fase)
        {
            return resultado with { Vigencia = null, Diagnostico = "El ciclo finito no cubre esa fecha." };
        }

        var tramo = colectiva.TramoEn(fecha).Tramo;
        var inicioTramo = fecha.AddDays(-fase);
        var finTramo = DateOnly.FromDayNumber((int)Math.Min(DateOnly.MaxValue.DayNumber,
            inicioTramo.DayNumber + (long)tramo.Dias - 1));
        resultado = resultado with
        {
            TramoId = tramoId, DiaDentroDelTramo = fase,
            Vigencia = resultado.Vigencia!.Intersectar(colectiva.FechaInicio, colectiva.FechaFin)
                .Intersectar(inicioTramo, finTramo)
        };
        return resuelto.TurnoId is { } turnoId
            ? ResolverTurno(resultado, turnoId)
            : resultado with { Estado = EstadoProgramacionDiaria.DescansoProgramado, EsDescanso = true };
    }

    private ProgramacionEfectiva ResolverTurno(ProgramacionEfectiva resultado, long turnoId)
    {
        var fecha = resultado.FechaJornada;
        resultado = resultado with { TurnoId = turnoId };
        var versiones = catalogo.VersionesVigentes(turnoId, fecha);
        if (versiones.Count != 1)
        {
            return Error(resultado, versiones.Count == 0 ? "El turno no tiene versión vigente para esa fecha."
                : "El turno tiene versiones solapadas en esa fecha.");
        }

        var version = versiones[0];
        var turno = catalogo.Hidratar(version);
        if (turno.CruzaMedianoche && fecha == DateOnly.MaxValue)
        {
            return Error(resultado, "La salida nocturna supera el límite de fechas admitido.");
        }

        var diaDelCalendario = (DiasSemana)(1 << (((int)fecha.DayOfWeek + 6) % 7));
        // Se conserva el horario para un descanso del calendario de un turno; solo el tramo
        // colectivo de descanso explícito carece de turno y semana económica propia.
        return resultado with
        {
            Estado = EstadoProgramacionDiaria.Trabajo,
            EsDescanso = !turno.DiasAplicables.HasFlag(diaDelCalendario),
            Turno = turno,
            VersionTurnoId = version.Id,
            Vigencia = resultado.Vigencia!.Intersectar(version.FechaInicio, version.FechaFin),
            EntradaPrevista = fecha.ToDateTime(turno.HoraInicio),
            SalidaPrevista = (turno.CruzaMedianoche ? fecha.AddDays(1) : fecha).ToDateTime(turno.HoraFin)
        };
    }

    private static ProgramacionEfectiva Error(ProgramacionEfectiva resultado, string diagnostico) =>
        resultado with { Estado = EstadoProgramacionDiaria.ErrorConfiguracion, Vigencia = null, Diagnostico = diagnostico };
}
