using ControlMarcacion.Application.MarcacionesProvisionales;
using ControlMarcacion.Application.MarcacionesProvisionales.Dto;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Consultas;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Infrastructure.MarcacionesProvisionales;

internal sealed class ServicioConsultaMarcacionProvisional(
    MarcacionDbContext contexto,
    IProveedorAlcancePlantas alcance) : IServicioConsultaMarcacionProvisional
{
    private const int DiasAdvertencia = 30;
    private const int DiasMaximoExportacion = 40;

    public async Task<ResultadoConsultaProvisional> ConsultarAsync(
        long equipoId,
        DateOnly fechaInicio,
        DateOnly fechaFin,
        CancellationToken cancellationToken = default)
    {
        if (equipoId <= 0)
        {
            throw new ReglaNegocioException("Debe indicar el equipo marcador.");
        }

        if (fechaInicio > fechaFin)
        {
            throw new ReglaNegocioException("La fecha de inicio no puede ser posterior a la fecha de fin.");
        }

        var plantasVisibles = await alcance.PlantasVisiblesAsync(cancellationToken).ConfigureAwait(false);
        var consultaEquipo = contexto.EquiposMarcador
            .AsNoTracking()
            .Where(e => e.Id == equipoId);

        if (plantasVisibles is not null)
        {
            consultaEquipo = consultaEquipo.Where(e => plantasVisibles.Contains(e.PlantaId));
        }

        var equipo = await consultaEquipo
            .Select(e => new EquipoPlano(e.Codigo, e.Nombre))
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (equipo is null)
        {
            throw new ReglaNegocioException("El equipo marcador indicado no existe.");
        }

        var totalDias = fechaFin.DayNumber - fechaInicio.DayNumber + 1;

        var dtInicio = fechaInicio.ToDateTime(TimeOnly.MinValue);
        var dtFin = fechaFin.AddDays(1).ToDateTime(TimeOnly.MinValue);

        var marcaciones = await contexto.MarcacionesProvisionales
            .AsNoTracking()
            .Where(m => m.EquipoId == equipoId
                && m.FechaHora >= dtInicio
                && m.FechaHora < dtFin)
            .OrderBy(m => m.FechaHora)
            .Select(m => new MarcacionPlana(m.EquipoId, m.IdMarcador, m.FechaHora))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var idsDistintos = marcaciones.Select(m => m.IdMarcador).Distinct().ToList();

        var asignacionesMarcador = await contexto.Set<Domain.Personal.AsignacionMarcador>()
            .AsNoTracking()
            .Where(a => a.EquipoId == equipoId
                && a.FechaInicio <= fechaFin
                && (a.FechaFin == null || a.FechaFin >= fechaInicio))
            .Select(a => new VigenciaMarcador(a.TrabajadorId, a.EquipoId, a.IdMarcador, a.FechaInicio, a.FechaFin))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var identificacionesPendientes = await contexto.IdentificacionesOperativasBiometricas
            .AsNoTracking()
            .Where(x => x.EquipoId == equipoId
                && idsDistintos.Contains(x.Pin)
                && x.Estado == Domain.Marcaciones.EstadoIdentificacionOperativaBiometrica.Pendiente
                && x.FechaInicio <= fechaFin
                && (x.FechaFin == null || x.FechaFin >= fechaInicio))
            .Select(x => new IdentificacionPendientePlana(
                x.Pin, x.NumeroDocumento, x.FechaInicio, x.FechaFin))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var trabajadorIds = asignacionesMarcador.Select(a => a.TrabajadorId).Distinct().ToList();

        var trabajadores = trabajadorIds.Count > 0
            ? await contexto.Set<Domain.Personal.Trabajador>()
                .AsNoTracking()
                .Where(t => trabajadorIds.Contains(t.Id))
                .Select(t => new TrabajadorPlano(
                    t.Id,
                    t.NumeroDocumento,
                    t.ApellidoPaterno,
                    t.ApellidoMaterno,
                    t.Nombres,
                    t.AreaId,
                    t.CentroCostoId))
                .ToDictionaryAsync(t => t.Id, cancellationToken)
                .ConfigureAwait(false)
            : [];

        var historiasLaborales = await new ConsultaContextoLaboral(contexto)
            .CargarRangoAsync(fechaInicio, fechaFin, trabajadorIds, cancellationToken)
            .ConfigureAwait(false);
        var plantaIds = historiasLaborales.Values
            .SelectMany(h => h.Periodos)
            .SelectMany(p => p.Plantas)
            .Select(p => p.PlantaId)
            .Distinct()
            .ToList();

        var plantas = plantaIds.Count > 0
            ? await contexto.Set<Domain.Organizacion.Planta>()
                .AsNoTracking()
                .Where(p => plantaIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Nombre, cancellationToken)
                .ConfigureAwait(false)
            : new Dictionary<long, string>();

        var areaIds = trabajadores.Values
            .Where(t => t.AreaId.HasValue)
            .Select(t => t.AreaId!.Value)
            .Distinct()
            .ToList();

        var areas = areaIds.Count > 0
            ? await contexto.Set<Domain.Organizacion.Area>()
                .AsNoTracking()
                .Where(a => areaIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => a.Nombre, cancellationToken)
                .ConfigureAwait(false)
            : new Dictionary<long, string>();

        var ccIds = trabajadores.Values
            .Where(t => t.CentroCostoId.HasValue)
            .Select(t => t.CentroCostoId!.Value)
            .Distinct()
            .ToList();

        var centrosCosto = ccIds.Count > 0
            ? await contexto.Set<Domain.Organizacion.CentroCosto>()
                .AsNoTracking()
                .Where(cc => ccIds.Contains(cc.Id))
                .ToDictionaryAsync(cc => cc.Id, cc => cc.Descripcion, cancellationToken)
                .ConfigureAwait(false)
            : new Dictionary<long, string>();

        var asignacionesTurno = trabajadorIds.Count > 0
            ? await contexto.Set<Domain.Personal.AsignacionTurno>()
                .AsNoTracking()
                .Where(at => trabajadorIds.Contains(at.TrabajadorId)
                    && at.FechaInicio <= fechaFin
                    && (at.FechaFin == null || at.FechaFin >= fechaInicio))
                .Select(at => new VigenciaTurno(at.TrabajadorId, at.TurnoId, at.CuadrillaId, at.FechaInicio, at.FechaFin))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false)
            : [];

        var turnoIds = asignacionesTurno
            .Where(at => at.TurnoId.HasValue)
            .Select(at => at.TurnoId!.Value)
            .Distinct()
            .ToList();

        var turnos = turnoIds.Count > 0
            ? await contexto.Set<Domain.Catalogos.Turno>()
                .AsNoTracking()
                .Where(t => turnoIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id, t => new TurnoPlano(t.Codigo, t.Nombre), cancellationToken)
                .ConfigureAwait(false)
            : [];

        var cuadrillaIds = asignacionesTurno
            .Where(at => at.CuadrillaId.HasValue)
            .Select(at => at.CuadrillaId!.Value)
            .Distinct()
            .ToList();

        var cuadrillas = cuadrillaIds.Count > 0
            ? await contexto.Set<Domain.Catalogos.Cuadrilla>()
                .AsNoTracking()
                .Where(c => cuadrillaIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.Nombre, cancellationToken)
                .ConfigureAwait(false)
            : new Dictionary<long, string>();

        var grupos = marcaciones
            .GroupBy(m => (Fecha: DateOnly.FromDateTime(m.FechaHora), m.EquipoId, m.IdMarcador))
            .OrderBy(g => g.Key.Fecha)
            .ThenBy(g => g.Key.IdMarcador);

        var jornadas = new List<JornadaProvisionalDto>();

        foreach (var grupo in grupos)
        {
            var fecha = grupo.Key.Fecha;
            var idMarcador = grupo.Key.IdMarcador;
            var horas = grupo.Select(m => TimeOnly.FromDateTime(m.FechaHora)).OrderBy(h => h).ToList();

            var trabajadorId = ResolverTrabajador(asignacionesMarcador, equipoId, idMarcador, fecha);
            var documentoOperativoPendiente = trabajadorId.HasValue
                ? null
                : ResolverDocumentoOperativo(identificacionesPendientes, idMarcador, fecha);

            string? doc = null, ap = null, am = null, nombres = null, planta = null, area = null, cc = null;
            string? turnoCodigo = null, turnoNombre = null;
            var observaciones = new List<string>();

            if (trabajadorId.HasValue && trabajadores.TryGetValue(trabajadorId.Value, out var trab))
            {
                doc = trab.NumeroDocumento;
                ap = trab.ApellidoPaterno;
                am = trab.ApellidoMaterno;
                nombres = trab.Nombres;

                var laboral = historiasLaborales[trabajadorId.Value]
                    .Resolver(fecha)
                    .ObtenerOError();
                if (laboral?.PlantaId is { } plantaId)
                {
                    plantas.TryGetValue(plantaId, out planta);
                }
                else
                {
                    observaciones.Add("Sin contexto laboral histórico para esta fecha");
                }

                if (trab.AreaId is long areaId && areas.TryGetValue(areaId, out var areaNombre))
                {
                    area = areaNombre;
                }

                if (trab.CentroCostoId is long ccId && centrosCosto.TryGetValue(ccId, out var ccDesc))
                {
                    cc = ccDesc;
                }

                ResolverTurno(asignacionesTurno, turnos, cuadrillas,
                    trabajadorId.Value, fecha,
                    out turnoCodigo, out turnoNombre);
            }
            else if (!trabajadorId.HasValue)
            {
                observaciones.Add("ID de marcador no asignado a ningún trabajador en esta fecha");
                if (documentoOperativoPendiente is not null)
                {
                    observaciones.Add("DNI operativo pendiente obtenido de user.u; no identifica a un trabajador registrado");
                }
            }

            TimeOnly? horaIngreso;
            TimeOnly? horaSalida;

            if (horas.Count == 1)
            {
                horaIngreso = horas[0];
                horaSalida = null;
                observaciones.Add("Solo una marcación registrada");
            }
            else
            {
                horaIngreso = horas[0];
                horaSalida = horas[^1];

                if (horas.Count > 2)
                {
                    observaciones.Add($"{horas.Count} marcaciones registradas");
                }
            }

            if (horas.Count != horas.Distinct().Count())
            {
                observaciones.Add("Marcaciones duplicadas detectadas");
            }

            jornadas.Add(new JornadaProvisionalDto(
                fecha,
                equipoId,
                equipo.Codigo,
                idMarcador,
                trabajadorId,
                doc,
                ap,
                am,
                nombres,
                horaIngreso,
                horaSalida,
                turnoCodigo,
                turnoNombre,
                planta,
                area,
                cc,
                observaciones.Count > 0 ? string.Join(". ", observaciones) : null,
                horas.Count,
                horas,
                documentoOperativoPendiente));
        }

        AgregarJornadasSinMarcaciones(
            jornadas, asignacionesMarcador, trabajadores, historiasLaborales,
            plantas, areas, centrosCosto, asignacionesTurno, turnos, cuadrillas,
            equipoId, equipo.Codigo, fechaInicio, fechaFin);

        return new ResultadoConsultaProvisional(
            jornadas,
            totalDias,
            totalDias > DiasAdvertencia,
            totalDias > DiasMaximoExportacion);
    }

    public async Task<ResultadoConsultaProvisional> ConsultarPorPlantaAsync(
        long plantaId,
        DateOnly fechaInicio,
        DateOnly fechaFin,
        CancellationToken cancellationToken = default)
    {
        if (plantaId <= 0)
        {
            throw new ReglaNegocioException("Debe indicar la unidad.");
        }

        if (fechaInicio > fechaFin)
        {
            throw new ReglaNegocioException("La fecha de inicio no puede ser posterior a la fecha de fin.");
        }

        if (!await alcance.PuedeVerPlantaAsync(plantaId, cancellationToken).ConfigureAwait(false))
        {
            throw new ReglaNegocioException("La unidad indicada no existe.");
        }

        var totalDias = fechaFin.DayNumber - fechaInicio.DayNumber + 1;

        // Sin filtro por Activo a propósito: un equipo dado de baja hoy pudo tener
        // marcaciones provisionales dentro del rango histórico solicitado, y esas
        // marcaciones deben seguir apareciendo. El filtro por PlantaId ya impide
        // alcanzar equipos de otras plantas; el alcance autorizado se validó arriba
        // con PuedeVerPlantaAsync.
        var equiposPlanta = await contexto.EquiposMarcador
            .AsNoTracking()
            .Where(e => e.PlantaId == plantaId)
            .Select(e => new EquipoPorPlanta(e.Id, e.Codigo, e.Nombre))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var equipoIds = equiposPlanta.Select(e => e.Id).ToList();
        var equiposPorId = equiposPlanta.ToDictionary(e => e.Id, e => e);

        var dtInicio = fechaInicio.ToDateTime(TimeOnly.MinValue);
        var dtFin = fechaFin.AddDays(1).ToDateTime(TimeOnly.MinValue);

        var marcaciones = equipoIds.Count > 0
            ? await contexto.MarcacionesProvisionales
                .AsNoTracking()
                .Where(m => equipoIds.Contains(m.EquipoId)
                    && m.FechaHora >= dtInicio
                    && m.FechaHora < dtFin)
                .OrderBy(m => m.FechaHora)
                .Select(m => new MarcacionPlana(m.EquipoId, m.IdMarcador, m.FechaHora))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false)
            : [];

        var asignacionesMarcador = equipoIds.Count > 0
            ? await contexto.Set<Domain.Personal.AsignacionMarcador>()
                .AsNoTracking()
                .Where(a => equipoIds.Contains(a.EquipoId)
                    && a.FechaInicio <= fechaFin
                    && (a.FechaFin == null || a.FechaFin >= fechaInicio))
                .Select(a => new VigenciaMarcador(a.TrabajadorId, a.EquipoId, a.IdMarcador, a.FechaInicio, a.FechaFin))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false)
            : [];

        var trabajadorIdsPlanta = await contexto.AsignacionesPlanta
            .AsNoTracking()
            .Where(a => a.PlantaId == plantaId
                && a.FechaInicio <= fechaFin
                && (a.FechaFin == null || a.FechaFin >= fechaInicio)
                && a.PeriodoLaboral!.FechaIngreso <= fechaFin
                && (a.PeriodoLaboral.FechaCese == null || a.PeriodoLaboral.FechaCese >= fechaInicio))
            .Select(a => a.PeriodoLaboral!.TrabajadorId)
            .Distinct()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var idsDistintos = marcaciones.Select(m => m.IdMarcador).Distinct().ToList();

        var identificacionesPendientes = equipoIds.Count > 0 && idsDistintos.Count > 0
            ? await contexto.IdentificacionesOperativasBiometricas
                .AsNoTracking()
                .Where(x => equipoIds.Contains(x.EquipoId)
                    && idsDistintos.Contains(x.Pin)
                    && x.Estado == Domain.Marcaciones.EstadoIdentificacionOperativaBiometrica.Pendiente
                    && x.FechaInicio <= fechaFin
                    && (x.FechaFin == null || x.FechaFin >= fechaInicio))
                .Select(x => new IdentificacionPendientePlana(
                    x.Pin, x.NumeroDocumento, x.FechaInicio, x.FechaFin))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false)
            : [];

        var trabajadorIds = asignacionesMarcador
            .Select(a => a.TrabajadorId)
            .Concat(trabajadorIdsPlanta)
            .Distinct()
            .ToList();

        var trabajadores = trabajadorIds.Count > 0
            ? await contexto.Set<Domain.Personal.Trabajador>()
                .AsNoTracking()
                .Where(t => trabajadorIds.Contains(t.Id))
                .Select(t => new TrabajadorPlano(
                    t.Id,
                    t.NumeroDocumento,
                    t.ApellidoPaterno,
                    t.ApellidoMaterno,
                    t.Nombres,
                    t.AreaId,
                    t.CentroCostoId))
                .ToDictionaryAsync(t => t.Id, cancellationToken)
                .ConfigureAwait(false)
            : [];

        var historiasLaborales = await new ConsultaContextoLaboral(contexto)
            .CargarRangoAsync(fechaInicio, fechaFin, trabajadorIds, cancellationToken)
            .ConfigureAwait(false);

        var plantaNombre = await contexto.Set<Domain.Organizacion.Planta>()
            .AsNoTracking()
            .Where(p => p.Id == plantaId)
            .Select(p => p.Nombre)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        var plantas = plantaNombre is null
            ? new Dictionary<long, string>()
            : new Dictionary<long, string> { [plantaId] = plantaNombre };

        var areaIds = trabajadores.Values
            .Where(t => t.AreaId.HasValue)
            .Select(t => t.AreaId!.Value)
            .Distinct()
            .ToList();

        var areas = areaIds.Count > 0
            ? await contexto.Set<Domain.Organizacion.Area>()
                .AsNoTracking()
                .Where(a => areaIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => a.Nombre, cancellationToken)
                .ConfigureAwait(false)
            : new Dictionary<long, string>();

        var ccIds = trabajadores.Values
            .Where(t => t.CentroCostoId.HasValue)
            .Select(t => t.CentroCostoId!.Value)
            .Distinct()
            .ToList();

        var centrosCosto = ccIds.Count > 0
            ? await contexto.Set<Domain.Organizacion.CentroCosto>()
                .AsNoTracking()
                .Where(cc => ccIds.Contains(cc.Id))
                .ToDictionaryAsync(cc => cc.Id, cc => cc.Descripcion, cancellationToken)
                .ConfigureAwait(false)
            : new Dictionary<long, string>();

        var asignacionesTurno = trabajadorIds.Count > 0
            ? await contexto.Set<Domain.Personal.AsignacionTurno>()
                .AsNoTracking()
                .Where(at => trabajadorIds.Contains(at.TrabajadorId)
                    && at.FechaInicio <= fechaFin
                    && (at.FechaFin == null || at.FechaFin >= fechaInicio))
                .Select(at => new VigenciaTurno(at.TrabajadorId, at.TurnoId, at.CuadrillaId, at.FechaInicio, at.FechaFin))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false)
            : [];

        var turnoIds = asignacionesTurno
            .Where(at => at.TurnoId.HasValue)
            .Select(at => at.TurnoId!.Value)
            .Distinct()
            .ToList();

        var turnos = turnoIds.Count > 0
            ? await contexto.Set<Domain.Catalogos.Turno>()
                .AsNoTracking()
                .Where(t => turnoIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id, t => new TurnoPlano(t.Codigo, t.Nombre), cancellationToken)
                .ConfigureAwait(false)
            : [];

        var cuadrillaIds = asignacionesTurno
            .Where(at => at.CuadrillaId.HasValue)
            .Select(at => at.CuadrillaId!.Value)
            .Distinct()
            .ToList();

        var cuadrillas = cuadrillaIds.Count > 0
            ? await contexto.Set<Domain.Catalogos.Cuadrilla>()
                .AsNoTracking()
                .Where(c => cuadrillaIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.Nombre, cancellationToken)
                .ConfigureAwait(false)
            : new Dictionary<long, string>();

        // Agrupar por (Fecha, EquipoId, IdMarcador) — nunca solo por (Fecha, IdMarcador).
        // Caso raro pero real: un trabajador que marca en dos equipos distintos el mismo
        // día (préstamo de aparato entre A-L y M-Z) produce dos grupos y, por tanto, dos
        // jornadas con el mismo TrabajadorId y Fecha pero distinto EquipoId. Las dos se
        // conservan: cada marcación salió de un aparato real y fusionarlas perdería la
        // traza. La no-duplicación aplica solo a las filas SIN marcación (yaPresente
        // dedupla por (trabajador, fecha)), no a las marcaciones reales.
        var grupos = marcaciones
            .GroupBy(m => (Fecha: DateOnly.FromDateTime(m.FechaHora), m.EquipoId, m.IdMarcador))
            .OrderBy(g => g.Key.Fecha)
            .ThenBy(g => g.Key.EquipoId)
            .ThenBy(g => g.Key.IdMarcador);

        var jornadas = new List<JornadaProvisionalDto>();

        foreach (var grupo in grupos)
        {
            var fecha = grupo.Key.Fecha;
            var equipoIdGrupo = grupo.Key.EquipoId;
            var idMarcador = grupo.Key.IdMarcador;
            var equipoCodigo = equiposPorId.TryGetValue(equipoIdGrupo, out var eqInfo) ? eqInfo.Codigo : string.Empty;
            var horas = grupo.Select(m => TimeOnly.FromDateTime(m.FechaHora)).OrderBy(h => h).ToList();

            var trabajadorId = ResolverTrabajador(asignacionesMarcador, equipoIdGrupo, idMarcador, fecha);
            var documentoOperativoPendiente = trabajadorId.HasValue
                ? null
                : ResolverDocumentoOperativo(identificacionesPendientes, idMarcador, fecha);

            string? doc = null, ap = null, am = null, nombres = null, planta = null, area = null, cc = null;
            string? turnoCodigo = null, turnoNombre = null;
            var observaciones = new List<string>();

            if (trabajadorId.HasValue && trabajadores.TryGetValue(trabajadorId.Value, out var trab))
            {
                doc = trab.NumeroDocumento;
                ap = trab.ApellidoPaterno;
                am = trab.ApellidoMaterno;
                nombres = trab.Nombres;

                var laboral = historiasLaborales[trabajadorId.Value]
                    .Resolver(fecha)
                    .ObtenerOError();
                if (laboral?.PlantaId is { } pId)
                {
                    plantas.TryGetValue(pId, out planta);
                }
                else
                {
                    observaciones.Add("Sin contexto laboral histórico para esta fecha");
                }

                if (trab.AreaId is long areaId && areas.TryGetValue(areaId, out var areaNombre))
                {
                    area = areaNombre;
                }

                if (trab.CentroCostoId is long ccId && centrosCosto.TryGetValue(ccId, out var ccDesc))
                {
                    cc = ccDesc;
                }

                ResolverTurno(asignacionesTurno, turnos, cuadrillas,
                    trabajadorId.Value, fecha,
                    out turnoCodigo, out turnoNombre);
            }
            else if (!trabajadorId.HasValue)
            {
                observaciones.Add("ID de marcador no asignado a ningún trabajador en esta fecha");
                if (documentoOperativoPendiente is not null)
                {
                    observaciones.Add("DNI operativo pendiente obtenido de user.u; no identifica a un trabajador registrado");
                }
            }

            TimeOnly? horaIngreso;
            TimeOnly? horaSalida;

            if (horas.Count == 1)
            {
                horaIngreso = horas[0];
                horaSalida = null;
                observaciones.Add("Solo una marcación registrada");
            }
            else
            {
                horaIngreso = horas[0];
                horaSalida = horas[^1];

                if (horas.Count > 2)
                {
                    observaciones.Add($"{horas.Count} marcaciones registradas");
                }
            }

            if (horas.Count != horas.Distinct().Count())
            {
                observaciones.Add("Marcaciones duplicadas detectadas");
            }

            jornadas.Add(new JornadaProvisionalDto(
                fecha,
                equipoIdGrupo,
                equipoCodigo,
                idMarcador,
                trabajadorId,
                doc,
                ap,
                am,
                nombres,
                horaIngreso,
                horaSalida,
                turnoCodigo,
                turnoNombre,
                planta,
                area,
                cc,
                observaciones.Count > 0 ? string.Join(". ", observaciones) : null,
                horas.Count,
                horas,
                documentoOperativoPendiente));
        }

        AgregarJornadasSinMarcacionesPorPlanta(
            jornadas, plantaId, trabajadores, historiasLaborales,
            asignacionesMarcador, equiposPorId, plantas, areas, centrosCosto,
            asignacionesTurno, turnos, cuadrillas, fechaInicio, fechaFin);

        return new ResultadoConsultaProvisional(
            jornadas,
            totalDias,
            totalDias > DiasAdvertencia,
            totalDias > DiasMaximoExportacion);
    }

    private static void AgregarJornadasSinMarcacionesPorPlanta(
        List<JornadaProvisionalDto> jornadas,
        long plantaId,
        Dictionary<long, TrabajadorPlano> trabajadores,
        IReadOnlyDictionary<long, HistoriaLaboralTrabajador> historiasLaborales,
        List<VigenciaMarcador> asignacionesMarcador,
        Dictionary<long, EquipoPorPlanta> equiposPorId,
        Dictionary<long, string> plantas,
        Dictionary<long, string> areas,
        Dictionary<long, string> centrosCosto,
        List<VigenciaTurno> asignacionesTurno,
        Dictionary<long, TurnoPlano> turnos,
        Dictionary<long, string> cuadrillas,
        DateOnly fechaInicio,
        DateOnly fechaFin)
    {
        if (trabajadores.Count == 0)
        {
            return;
        }

        var yaPresente = new HashSet<(long, DateOnly)>();
        foreach (var j in jornadas)
        {
            if (j.TrabajadorId.HasValue)
            {
                yaPresente.Add((j.TrabajadorId.Value, j.Fecha));
            }
        }

        foreach (var trab in trabajadores.Values)
        {
            if (!historiasLaborales.TryGetValue(trab.Id, out var hist))
            {
                continue;
            }

            for (var f = fechaInicio; f <= fechaFin; f = f.AddDays(1))
            {
                if (yaPresente.Contains((trab.Id, f)))
                {
                    continue;
                }

                var laboral = hist.Resolver(f).ObtenerOError();
                if (laboral is null || laboral.PlantaId != plantaId)
                {
                    continue;
                }

                var asignacion = AsignacionVigenteDe(asignacionesMarcador, trab.Id, f);
                var idMarcador = asignacion?.IdMarcador ?? string.Empty;
                long equipoIdFila = asignacion?.EquipoId ?? 0;
                var equipoCodigo = asignacion is not null && equiposPorId.TryGetValue(asignacion.EquipoId, out var eq)
                    ? eq.Codigo
                    : string.Empty;

                plantas.TryGetValue(plantaId, out var plantaNombre);

                string? area = null, cc = null;
                if (trab.AreaId is long areaId && areas.TryGetValue(areaId, out var areaNombre))
                {
                    area = areaNombre;
                }

                if (trab.CentroCostoId is long ccId && centrosCosto.TryGetValue(ccId, out var ccDesc))
                {
                    cc = ccDesc;
                }

                ResolverTurno(asignacionesTurno, turnos, cuadrillas, trab.Id, f,
                    out var turnoCodigo, out var turnoNombre);

                jornadas.Add(new JornadaProvisionalDto(
                    f,
                    equipoIdFila,
                    equipoCodigo,
                    idMarcador,
                    trab.Id,
                    trab.NumeroDocumento,
                    trab.ApellidoPaterno,
                    trab.ApellidoMaterno,
                    trab.Nombres,
                    null,
                    null,
                    turnoCodigo,
                    turnoNombre,
                    plantaNombre,
                    area,
                    cc,
                    "Sin marcaciones registradas",
                    0,
                    [],
                    null));

                yaPresente.Add((trab.Id, f));
            }
        }
    }

    private static VigenciaMarcador? AsignacionVigenteDe(
        List<VigenciaMarcador> asignaciones,
        long trabajadorId,
        DateOnly fecha)
    {
        foreach (var a in asignaciones)
        {
            if (a.TrabajadorId == trabajadorId
                && a.FechaInicio <= fecha
                && (a.FechaFin is null || a.FechaFin >= fecha))
            {
                return a;
            }
        }

        return null;
    }

    private sealed record EquipoPorPlanta(long Id, string Codigo, string Nombre);

    private static void AgregarJornadasSinMarcaciones(
        List<JornadaProvisionalDto> jornadas,
        List<VigenciaMarcador> asignacionesMarcador,
        Dictionary<long, TrabajadorPlano> trabajadores,
        IReadOnlyDictionary<long, HistoriaLaboralTrabajador> historiasLaborales,
        Dictionary<long, string> plantas,
        Dictionary<long, string> areas,
        Dictionary<long, string> centrosCosto,
        List<VigenciaTurno> asignacionesTurno,
        Dictionary<long, TurnoPlano> turnos,
        Dictionary<long, string> cuadrillas,
        long equipoId,
        string equipoCodigo,
        DateOnly fechaInicio,
        DateOnly fechaFin)
    {
        if (asignacionesMarcador.Count == 0)
        {
            return;
        }

        var yaPresente = new HashSet<(long, DateOnly)>();
        foreach (var j in jornadas)
        {
            if (j.TrabajadorId.HasValue)
            {
                yaPresente.Add((j.TrabajadorId.Value, j.Fecha));
            }
        }

        foreach (var a in asignacionesMarcador)
        {
            if (!trabajadores.TryGetValue(a.TrabajadorId, out var trab))
            {
                continue;
            }

            var desde = a.FechaInicio > fechaInicio ? a.FechaInicio : fechaInicio;
            var hasta = a.FechaFin.HasValue && a.FechaFin.Value < fechaFin ? a.FechaFin.Value : fechaFin;

            for (var f = desde; f <= hasta; f = f.AddDays(1))
            {
                if (!yaPresente.Add((a.TrabajadorId, f)))
                {
                    continue;
                }

                // H03: el día tiene que caer dentro de la vigencia laboral real
                // (PeriodoLaboral.FechaIngreso..FechaCese). Una AsignacionMarcador
                // que quedó sin cerrar al cesar no debe fabricar filas sin marcación
                // posteriores al cese.
                if (!historiasLaborales.TryGetValue(a.TrabajadorId, out var hist))
                {
                    continue;
                }

                var laboral = hist.Resolver(f).ObtenerOError();
                if (laboral is null)
                {
                    continue;
                }

                string? planta = null, area = null, cc = null;
                if (laboral.PlantaId is { } plantaId)
                {
                    plantas.TryGetValue(plantaId, out planta);
                }

                if (trab.AreaId is long areaId && areas.TryGetValue(areaId, out var areaNombre))
                {
                    area = areaNombre;
                }

                if (trab.CentroCostoId is long ccId && centrosCosto.TryGetValue(ccId, out var ccDesc))
                {
                    cc = ccDesc;
                }

                ResolverTurno(asignacionesTurno, turnos, cuadrillas, a.TrabajadorId, f,
                    out var turnoCodigo, out var turnoNombre);

                jornadas.Add(new JornadaProvisionalDto(
                    f,
                    equipoId,
                    equipoCodigo,
                    a.IdMarcador,
                    a.TrabajadorId,
                    trab.NumeroDocumento,
                    trab.ApellidoPaterno,
                    trab.ApellidoMaterno,
                    trab.Nombres,
                    null,
                    null,
                    turnoCodigo,
                    turnoNombre,
                    planta,
                    area,
                    cc,
                    "Sin marcaciones registradas",
                    0,
                    [],
                    null));
            }
        }
    }

    private static long? ResolverTrabajador(
        List<VigenciaMarcador> asignaciones,
        long equipoId,
        string idMarcador,
        DateOnly fecha)
    {
        foreach (var a in asignaciones)
        {
            if (a.EquipoId == equipoId
                && a.IdMarcador == idMarcador
                && a.FechaInicio <= fecha
                && (a.FechaFin is null || a.FechaFin >= fecha))
            {
                return a.TrabajadorId;
            }
        }

        return null;
    }

    private static string? ResolverDocumentoOperativo(
        List<IdentificacionPendientePlana> identificaciones,
        string pin,
        DateOnly fecha)
    {
        var documentos = identificaciones
            .Where(x => string.Equals(x.Pin, pin, StringComparison.Ordinal)
                && x.FechaInicio <= fecha
                && (x.FechaFin is null || x.FechaFin >= fecha))
            .Select(x => x.NumeroDocumento)
            .Distinct(StringComparer.Ordinal)
            .Take(2)
            .ToArray();
        return documentos.Length == 1 ? documentos[0] : null;
    }

    private static void ResolverTurno(
        List<VigenciaTurno> asignacionesTurno,
        Dictionary<long, TurnoPlano> turnos,
        Dictionary<long, string> cuadrillas,
        long trabajadorId,
        DateOnly fecha,
        out string? codigo,
        out string? nombre)
    {
        codigo = null;
        nombre = null;

        foreach (var at in asignacionesTurno)
        {
            if (at.TrabajadorId != trabajadorId)
            {
                continue;
            }

            if (at.FechaInicio <= fecha && (at.FechaFin is null || at.FechaFin >= fecha))
            {
                if (at.TurnoId is { } turnoId && turnos.TryGetValue(turnoId, out var turno))
                {
                    codigo = turno.Codigo;
                    nombre = turno.Nombre;
                }
                else if (at.CuadrillaId is { } cuadrillaId && cuadrillas.TryGetValue(cuadrillaId, out var cuadrillaNombre))
                {
                    codigo = "CUA";
                    nombre = cuadrillaNombre;
                }

                return;
            }
        }
    }

    private sealed record MarcacionPlana(long EquipoId, string IdMarcador, DateTime FechaHora);
    private sealed record EquipoPlano(string Codigo, string Nombre);
    private sealed record VigenciaMarcador(long TrabajadorId, long EquipoId, string IdMarcador, DateOnly FechaInicio, DateOnly? FechaFin);
    private sealed record IdentificacionPendientePlana(string Pin, string NumeroDocumento, DateOnly FechaInicio, DateOnly? FechaFin);
    private sealed record TrabajadorPlano(long Id, string NumeroDocumento, string ApellidoPaterno, string ApellidoMaterno, string Nombres, long? AreaId, long? CentroCostoId);
    private sealed record VigenciaTurno(long TrabajadorId, long? TurnoId, long? CuadrillaId, DateOnly FechaInicio, DateOnly? FechaFin);
    private sealed record TurnoPlano(string Codigo, string Nombre);
}
