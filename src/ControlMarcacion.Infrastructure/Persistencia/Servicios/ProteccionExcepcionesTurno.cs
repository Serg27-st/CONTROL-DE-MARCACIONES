using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Domain.Solicitudes;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Infrastructure.Persistencia.Servicios;

internal static class ProteccionExcepcionesTurno
{
    internal const string Conflicto =
        "El cambio alcanza una excepción de turno autorizada. Use la operación específica de sustitución de excepciones.";

    internal static IQueryable<ExcepcionTurno> Autorizadas(MarcacionDbContext contexto) =>
        contexto.ExcepcionesTurno.AsNoTracking().Where(e => e.Estado == EstadoExcepcionTurno.Autorizada);

    internal static DateOnly Desplazar(DateOnly fecha, int dias) => DateOnly.FromDayNumber(
        Math.Clamp(fecha.DayNumber + dias, DateOnly.MinValue.DayNumber, DateOnly.MaxValue.DayNumber));

    internal static ContextoProgramacionTareo Capturar(LoteProgramacionEfectiva lote, long trabajadorId,
        DateOnly fecha, IEnumerable<ExcepcionTurno> excepciones)
    {
        ProgramacionEfectiva Resolver(int dia) => dia < DateOnly.MinValue.DayNumber || dia > DateOnly.MaxValue.DayNumber
            ? new ProgramacionEfectiva(trabajadorId, fecha, 0)
            : lote.ResolverConExcepciones(trabajadorId, DateOnly.FromDayNumber(dia), excepciones);

        return ContextoProgramacionTareo.Capturar(Resolver(fecha.DayNumber), Resolver(fecha.DayNumber - 1),
            Resolver(fecha.DayNumber + 1));
    }

    internal sealed record CambioBase(long TrabajadorId, DateOnly Desde, DateOnly? Hasta);

    internal static async Task AfirmarBordesAsync(MarcacionDbContext contexto, IReadOnlyCollection<CambioBase> cambios,
        long? turnoId, long? cuadrillaId, IReadOnlyCollection<long>? plantasVisibles, CancellationToken cancelacion)
    {
        if (cambios.Count == 0)
        {
            return;
        }

        var bordes = new List<(CambioBase Cambio, DateOnly FechaPropuesta, DateOnly FechaVecina)>();
        foreach (var cambio in cambios)
        {
            if (cambio.Desde > DateOnly.MinValue)
            {
                bordes.Add((cambio, cambio.Desde, cambio.Desde.AddDays(-1)));
            }
            if (cambio.Hasta is { } hasta && hasta < DateOnly.MaxValue)
            {
                bordes.Add((cambio, hasta, hasta.AddDays(1)));
            }
        }
        if (bordes.Count == 0)
        {
            return;
        }

        var ids = cambios.Select(c => c.TrabajadorId).Distinct().ToList();
        var desde = bordes.Min(b => b.FechaVecina);
        var fin = bordes.Max(b => b.FechaVecina);
        var excepciones = (await Autorizadas(contexto).Where(e => ids.Contains(e.TrabajadorId)
                && e.FechaInicio <= fin && e.FechaFin >= desde)
            .ToListAsync(cancelacion).ConfigureAwait(false)).ToLookup(e => e.TrabajadorId);
        var candidatos = bordes.Where(b => excepciones[b.Cambio.TrabajadorId].Any(e => e.EstaVigenteEn(b.FechaVecina))).ToList();
        if (candidatos.Count == 0)
        {
            return;
        }

        var grupo = cuadrillaId is { } grupoId
            ? await contexto.Cuadrillas.AsNoTracking().SingleAsync(c => c.Id == grupoId, cancelacion).ConfigureAwait(false)
            : null;
        var lote = await new ResolvedorProgramacionEfectiva(contexto).CargarAsync(
            candidatos.Select(b => b.Cambio.TrabajadorId).Distinct().ToList(),
            Desplazar(candidatos.Min(b => b.FechaVecina), -1), Desplazar(candidatos.Max(b => b.FechaVecina), 1),
            cancelacion, grupo is null ? null : [grupo.Id]).ConfigureAwait(false);
        var afectadas = new HashSet<DateOnly>();
        foreach (var (cambio, propuesta, vecina) in candidatos)
        {
            var id = cambio.TrabajadorId;
            var vigente = lote.Resolver(id, vecina);
            if (vigente.ExcepcionId is null)
            {
                continue;
            }

            var antes = Capturar(lote, id, vecina, lote.Excepciones(id));
            var asignacion = new AsignacionTurno
            {
                TrabajadorId = id, FechaInicio = cambio.Desde, FechaFin = cambio.Hasta,
                TurnoId = turnoId, CuadrillaId = cuadrillaId, Cuadrilla = grupo
            };
            var nueva = lote.ResolverConExcepciones(id, propuesta, lote.Excepciones(id), basePropuesta: asignacion);
            var despues = propuesta < vecina ? antes with { Anterior = ContextoJornadaTareo.Capturar(nueva) }
                : antes with { Siguiente = ContextoJornadaTareo.Capturar(nueva) };
            if (antes.CambioVecino(despues))
            {
                if (plantasVisibles is not null && !plantasVisibles.Contains(vigente.PlantaId))
                {
                    throw new ReglaNegocioException("El cambio de turno afecta una jornada fuera del alcance autorizado.");
                }
                afectadas.Add(vecina);
            }
        }
        if (afectadas.Count > 0)
        {
            var minimo = afectadas.Min();
            var maximo = afectadas.Max();
            var periodos = await contexto.Periodos.Where(p => p.Activo && p.FechaInicio <= maximo && p.FechaFin >= minimo)
                .ToListAsync(cancelacion).ConfigureAwait(false);
            foreach (var periodo in periodos.Where(p => afectadas.Any(p.Contiene)))
            {
                contexto.AfirmarAbierto(periodo);
            }
        }
    }
}
