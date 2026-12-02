using System.Security.Cryptography;
using System.Text;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Programacion;
using ControlMarcacion.Application.Programacion.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Domain.Solicitudes;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Consultas;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Infrastructure.Programacion;

internal sealed class ServicioProgramacionMasiva(
    MarcacionDbContext contexto,
    IProveedorAlcancePlantas alcance,
    IServicioPeriodos periodos) : IServicioProgramacionMasiva
{
    private static readonly SemaphoreSlim Exclusividad = new(1, 1);

    public Task<PrevisualizacionMasiva> PrevisualizarAsync(
        SolicitudProgramacionMasiva solicitud, CancellationToken cancelacion = default) =>
        ResolvedorProgramacionEfectiva.EnLecturaAsync(contexto, async () =>
        {
            var datos = await CargarDatosAsync(solicitud, cancelacion).ConfigureAwait(false);
            var autorizados = (solicitud.AutorizarReemplazo ?? []).ToHashSet();
            var filas = new List<FilaPrevisualizacion>(datos.Trabajadores.Count);
            var tramos = new List<PlanAsignacionTurno>();
            foreach (var trabajador in datos.Trabajadores.OrderBy(t => t.ApellidoPaterno)
                         .ThenBy(t => t.ApellidoMaterno).ThenBy(t => t.Nombres))
            {
                PlanAsignacionTurno? plan;
                try
                {
                    plan = Planear(trabajador, solicitud, datos);
                }
                catch (ReglaNegocioException error)
                {
                    filas.Add(Fila(trabajador, datos.Turno.Nombre, solicitud.FechaEfectiva,
                        EstadoFilaProgramacionMasiva.Bloqueado, requiereAutorizacion: false, error.Message));
                    continue;
                }
                var fila = Previsualizar(
                    trabajador, datos.Turno.Nombre, solicitud.FechaEfectiva, autorizados.Contains(trabajador.Id), plan);
                filas.Add(fila);
                if (plan is not null && plan.HayCambio
                    && fila.Estado is EstadoFilaProgramacionMasiva.Nuevo or EstadoFilaProgramacionMasiva.Reemplazo)
                {
                    tramos.Add(plan);
                }
            }

            await ValidarPeriodosAfectadosAsync(tramos, cancelacion).ConfigureAwait(false);
            return new PrevisualizacionMasiva(datos.Hash, filas.Count,
                filas.Count(f => f.Estado == EstadoFilaProgramacionMasiva.Nuevo),
                filas.Count(f => f.Estado == EstadoFilaProgramacionMasiva.SinCambio),
                filas.Count(f => f.Estado == EstadoFilaProgramacionMasiva.Conservado),
                filas.Count(f => f.Estado == EstadoFilaProgramacionMasiva.Reemplazo),
                filas.Count(f => f.Estado == EstadoFilaProgramacionMasiva.Bloqueado),
                filas);
        }, cancelacion);

    public async Task<ResultadoProgramacionMasiva> ConfirmarAsync(
        SolicitudProgramacionMasiva solicitud, string hashPrevisualizado, string usuario,
        CancellationToken cancelacion = default)
    {
        await Exclusividad.WaitAsync(cancelacion).ConfigureAwait(false);
        try
        {
            return await contexto.EjecutarEscrituraSqliteAsync(async () =>
            {
                var datos = await CargarDatosAsync(solicitud, cancelacion).ConfigureAwait(false);
                if (!string.Equals(hashPrevisualizado, datos.Hash, StringComparison.Ordinal))
                {
                    throw new ReglaNegocioException(
                        "La programación, las excepciones o la autorización de reemplazo cambiaron desde la " +
                        "previsualización. Vuelva a previsualizar.");
                }

                var autorizados = (solicitud.AutorizarReemplazo ?? []).ToHashSet();
                var errores = new List<ErrorProgramacion>();
                var planesNuevos = new List<(Trabajador Trabajador, PlanAsignacionTurno Plan)>();
                var planesReemplazo = new List<(Trabajador Trabajador, PlanAsignacionTurno Plan)>();
                var sinCambio = 0;
                var conservados = 0;
                foreach (var trabajador in datos.Trabajadores)
                {
                    try
                    {
                        var plan = Planear(trabajador, solicitud, datos);
                        if (plan is null || !plan.HayCambio)
                        {
                            sinCambio++;
                            continue;
                        }

                        if (!ReemplazaProgramacionExistente(plan))
                        {
                            planesNuevos.Add((trabajador, plan));
                        }
                        else if (autorizados.Contains(trabajador.Id))
                        {
                            planesReemplazo.Add((trabajador, plan));
                        }
                        else
                        {
                            // Diferente, sin autorización individual: se conserva íntegra.
                            conservados++;
                        }
                    }
                    catch (ReglaNegocioException error)
                    {
                        errores.Add(new ErrorProgramacion(trabajador.Id, trabajador.ApellidosYNombres, error.Message));
                    }
                }

                // Un conflicto individual, o una programación distinta sin autorizar, no debe
                // impedir programar a quienes sí son válidos: solo si a nadie se le va a escribir
                // nada se evita tocar la base. Un error global (hash vencido, periodo cerrado) ya
                // se rechazó arriba o se rechaza más abajo, antes de escribir nada.
                var planes = planesNuevos.Concat(planesReemplazo).ToList();
                if (planes.Count == 0)
                {
                    return new ResultadoProgramacionMasiva(0, sinCambio, conservados, 0, errores.Count, errores);
                }

                var tramos = planes.Select(p => p.Plan).ToList();
                await ValidarPeriodosAfectadosAsync(tramos, cancelacion).ConfigureAwait(false);
                var visibles = await alcance.PlantasVisiblesAsync(cancelacion).ConfigureAwait(false);
                await ProteccionExcepcionesTurno.AfirmarBordesAsync(contexto, planes.Select(p =>
                    new ProteccionExcepcionesTurno.CambioBase(p.Trabajador.Id, p.Plan.Desde, p.Plan.Hasta)).ToList(),
                    solicitud.TurnoId, null, visibles, cancelacion).ConfigureAwait(false);
                if (tramos.Count > 0)
                {
                    var desde = tramos.Min(t => t.Desde);
                    var hasta = tramos.Max(t => t.Hasta ?? DateOnly.MaxValue);
                    var aplicables = await contexto.Periodos
                        .Where(p => p.Activo && p.FechaFin >= desde && p.FechaInicio <= hasta)
                        .ToListAsync(cancelacion).ConfigureAwait(false);
                    foreach (var periodo in aplicables.Where(p => tramos.Any(t => p.FechaFin >= t.Desde
                                 && (t.Hasta == null || p.FechaInicio <= t.Hasta))))
                    {
                        contexto.AfirmarAbierto(periodo);
                    }
                }

                foreach (var (trabajador, plan) in planes)
                {
                    LineaDeTiempoTurno.Aplicar(trabajador.AsignacionesTurno, plan, solicitud.TurnoId, null, usuario);
                }
                await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);
                return new ResultadoProgramacionMasiva(
                    planesNuevos.Count, sinCambio, conservados, planesReemplazo.Count, errores.Count, errores);
            }, "confirmaba la programación masiva", cancelacion).ConfigureAwait(false);
        }
        finally
        {
            Exclusividad.Release();
        }
    }

    private async Task<DatosProgramacion> CargarDatosAsync(
        SolicitudProgramacionMasiva solicitud, CancellationToken cancelacion)
    {
        await ValidarAlcanceAsync(solicitud.PlantaId, cancelacion).ConfigureAwait(false);
        await ValidarPeriodosAbiertosAsync(solicitud.FechaEfectiva, cancelacion).ConfigureAwait(false);
        var turno = await contexto.Turnos.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == solicitud.TurnoId && t.Activo
                && (t.PlantasHabilitadas.Count == 0 || t.PlantasHabilitadas.Any(p => p.PlantaId == solicitud.PlantaId)),
                cancelacion).ConfigureAwait(false)
            ?? throw new ReglaNegocioException("El turno seleccionado no existe o no está habilitado para la unidad.");
        var trabajadores = await CargarTrabajadoresAsync(solicitud.PlantaId, solicitud.TrabajadorIds, cancelacion)
            .ConfigureAwait(false);
        var ids = trabajadores.Select(t => t.Id).ToList();
        var historias = await new ConsultaContextoLaboral(contexto)
            .CargarRangoAsync(solicitud.FechaEfectiva, DateOnly.MaxValue, ids, cancelacion).ConfigureAwait(false);
        var borde = ProteccionExcepcionesTurno.Desplazar(solicitud.FechaEfectiva, -1);
        var excepciones = await ProteccionExcepcionesTurno.Autorizadas(contexto)
            .Where(e => ids.Contains(e.TrabajadorId) && e.FechaFin >= borde)
            .ToListAsync(cancelacion).ConfigureAwait(false);
        var versiones = await contexto.VersionesTurno.AsNoTracking()
            .Where(v => v.TurnoId == turno.Id && v.Activo && (v.FechaFin == null || v.FechaFin >= borde))
            .OrderBy(v => v.Id)
            .Select(v => new
            {
                v.Id, v.FechaInicio, v.FechaFin, v.HoraInicio, v.HoraFin, v.MinutosRefrigerio, v.HoraInicioRefrigerio,
                v.HoraFinRefrigerio, v.UmbralSalidaRefrigerio, v.MinutosTolerancia, v.MinutosAnticipacionEntrada,
                v.MinutosAnticipacionSalida, v.MinutosGraciaSalida, v.MinutosJornadaOrdinaria, v.DiasAplicables
            }).ToListAsync(cancelacion).ConfigureAwait(false);
        var hash = ContextoProgramacionTareo.Huella(new
        {
            Base = CalcularHashCompleto(solicitud, trabajadores),
            Turno = new { turno.Id, turno.ModificadoEn },
            Versiones = versiones,
            Excepciones = excepciones.OrderBy(e => e.Id).Select(e => new
                { e.Id, e.Version, e.TrabajadorId, e.PeriodoLaboralId, e.PlantaId, e.FechaInicio, e.FechaFin, e.TurnoId }),
            Historias = historias.OrderBy(h => h.Key).Select(h => new
                { TrabajadorId = h.Key, Periodos = h.Value.Periodos.Select(p => p with
                    { Plantas = p.Plantas.OrderBy(a => a.AsignacionPlantaId).ToList() }) })
        });
        return new DatosProgramacion(turno, trabajadores, historias, excepciones.ToLookup(e => e.TrabajadorId), hash);
    }

    private sealed record DatosProgramacion(Turno Turno, List<Trabajador> Trabajadores,
        IReadOnlyDictionary<long, HistoriaLaboralTrabajador> Historias, ILookup<long, ExcepcionTurno> Excepciones, string Hash);

    /// <summary>
    /// Plan de asignación para un trabajador, o nulo si no corresponde tocarlo (cesó antes de
    /// la fecha). La regla de intervalos vive en <see cref="LineaDeTiempoTurno"/>.
    /// </summary>
    private static PlanAsignacionTurno? Planear(Trabajador trabajador, SolicitudProgramacionMasiva solicitud,
        DatosProgramacion datos)
    {
        var desde = solicitud.FechaEfectiva;
        if (trabajador.FechaCese is { } cese && cese < desde)
        {
            return null;
        }

        var plan = LineaDeTiempoTurno.Planear(
            trabajador.AsignacionesTurno, solicitud.TurnoId, null, desde, trabajador.FechaIngreso);
        var historia = datos.Historias.GetValueOrDefault(trabajador.Id);
        var vinculo = historia?.Resolver(desde).ObtenerOError();
        if (vinculo?.PlantaId != solicitud.PlantaId)
        {
            throw new ReglaNegocioException("El trabajador no pertenece a la unidad seleccionada en la fecha efectiva.");
        }

        if (plan.HayCambio)
        {
            var hasta = plan.Hasta ?? DateOnly.MaxValue;
            if (historia!.EnRango(desde, hasta).SelectMany(p => p.Plantas).Any(p =>
                    p.FechaInicio <= hasta && (p.FechaFin == null || p.FechaFin >= desde) && p.PlantaId != solicitud.PlantaId)
                || plan.Existente?.Cuadrilla is { } cuadrilla && cuadrilla.PlantaId != solicitud.PlantaId)
            {
                throw new ReglaNegocioException("El cambio alcanza una asignación de otra unidad.");
            }
        }

        var hastaExcepciones = plan.HayCambio ? plan.Hasta ?? DateOnly.MaxValue : desde;
        if (datos.Excepciones[trabajador.Id].Any(e => e.FechaFin >= desde && e.FechaInicio <= hastaExcepciones
                    && (plan.HayCambio || e.TurnoId != solicitud.TurnoId)))
        {
            throw new ReglaNegocioException(ProteccionExcepcionesTurno.Conflicto);
        }
        return plan;
    }

    /// <summary>
    /// Hay una programación distinta vigente en la fecha (turno o cuadrilla) que el plan
    /// cambiaría: <see cref="AccionLineaDeTiempo.Sustituir"/>, <see cref="AccionLineaDeTiempo.Dividir"/>
    /// y <see cref="AccionLineaDeTiempo.Fusionar"/> parten de un <c>cubre</c> no nulo (la
    /// asignación que cubre la fecha, con otro turno). <see cref="AccionLineaDeTiempo.Abrir"/>,
    /// <see cref="AccionLineaDeTiempo.Insertar"/> y <see cref="AccionLineaDeTiempo.Extender"/>
    /// no tocan ninguna asignación existente: solo agregan donde no había nada o adelantan el
    /// inicio de un tramo que ya es del turno pedido.
    /// </summary>
    private static bool ReemplazaProgramacionExistente(PlanAsignacionTurno plan) =>
        plan.Accion is AccionLineaDeTiempo.Sustituir or AccionLineaDeTiempo.Dividir or AccionLineaDeTiempo.Fusionar;

    private static FilaPrevisualizacion Previsualizar(
        Trabajador trabajador, string turnoDestinoNombre, DateOnly fecha, bool autorizadoReemplazo,
        PlanAsignacionTurno? plan)
    {
        if (plan is null)
        {
            return Fila(trabajador, turnoDestinoNombre, fecha, EstadoFilaProgramacionMasiva.SinCambio,
                requiereAutorizacion: false, "Cesado");
        }

        // Turno o cuadrilla que hoy rige en la fecha (solo si hay una asignación que la cubra).
        var cubre = plan.Accion is AccionLineaDeTiempo.SinCambio or AccionLineaDeTiempo.Sustituir
            or AccionLineaDeTiempo.Dividir or AccionLineaDeTiempo.Fusionar
            ? plan.Existente
            : null;
        var turnoActual = cubre?.TurnoId is null ? null : cubre.Turno?.Nombre ?? $"Turno #{cubre.TurnoId}";
        var cuadrillaActual = cubre?.CuadrillaId is null
            ? null
            : cubre.Cuadrilla?.Nombre ?? $"Cuadrilla #{cubre.CuadrillaId}";

        if (!plan.HayCambio)
        {
            return new FilaPrevisualizacion(trabajador.Id, trabajador.NumeroDocumento, trabajador.ApellidosYNombres,
                turnoActual, cuadrillaActual, turnoDestinoNombre, fecha, EstadoFilaProgramacionMasiva.SinCambio,
                false, $"Ya tiene turno {turnoActual} desde {cubre!.FechaInicio:dd/MM/yyyy}");
        }

        var descripcionCambio = plan.Accion switch
        {
            AccionLineaDeTiempo.Abrir when trabajador.AsignacionesTurno.Count == 0 => "Primera asignación",
            AccionLineaDeTiempo.Abrir => $"Abre una asignación desde {plan.Desde:dd/MM/yyyy}",
            AccionLineaDeTiempo.Insertar =>
                $"Llena del {plan.Desde:dd/MM/yyyy} al {plan.Hasta:dd/MM/yyyy}, antes de la asignación posterior",
            AccionLineaDeTiempo.Extender =>
                $"Adelanta al {plan.Desde:dd/MM/yyyy} el inicio de la asignación posterior, que ya es de este turno",
            AccionLineaDeTiempo.Fusionar =>
                $"Recorta {cuadrillaActual ?? turnoActual} al {plan.Desde.AddDays(-1):dd/MM/yyyy} y adelanta al " +
                $"{plan.Desde:dd/MM/yyyy} el inicio de la siguiente, que ya es de este turno",
            AccionLineaDeTiempo.Sustituir =>
                $"Reemplaza {cuadrillaActual ?? turnoActual} desde el {plan.Desde:dd/MM/yyyy}",
            _ => $"Reemplaza {cuadrillaActual ?? turnoActual} del {plan.Desde:dd/MM/yyyy}" +
                 (plan.Hasta is { } hasta ? $" al {hasta:dd/MM/yyyy}" : " en adelante") +
                 "; lo posterior se conserva"
        };

        if (!ReemplazaProgramacionExistente(plan))
        {
            return new FilaPrevisualizacion(trabajador.Id, trabajador.NumeroDocumento, trabajador.ApellidosYNombres,
                turnoActual, cuadrillaActual, turnoDestinoNombre, fecha, EstadoFilaProgramacionMasiva.Nuevo,
                false, descripcionCambio);
        }

        if (autorizadoReemplazo)
        {
            return new FilaPrevisualizacion(trabajador.Id, trabajador.NumeroDocumento, trabajador.ApellidosYNombres,
                turnoActual, cuadrillaActual, turnoDestinoNombre, fecha, EstadoFilaProgramacionMasiva.Reemplazo,
                true, descripcionCambio);
        }

        var cubreDesde = cubre!.FechaInicio.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
        var conservaObservacion = cuadrillaActual is not null
            ? $"Tiene {cuadrillaActual} desde {cubreDesde}. Se conserva: autorice el reemplazo para cortarla y asignar {turnoDestinoNombre}."
            : $"Tiene {turnoActual} desde {cubreDesde}. Se conserva: autorice el reemplazo para asignar {turnoDestinoNombre}.";
        return new FilaPrevisualizacion(trabajador.Id, trabajador.NumeroDocumento, trabajador.ApellidosYNombres,
            turnoActual, cuadrillaActual, turnoDestinoNombre, fecha, EstadoFilaProgramacionMasiva.Conservado,
            true, conservaObservacion);
    }

    private static FilaPrevisualizacion Fila(
        Trabajador trabajador,
        string turnoNuevo,
        DateOnly fecha,
        EstadoFilaProgramacionMasiva estado,
        bool requiereAutorizacion,
        string? observacion) =>
        new(trabajador.Id, trabajador.NumeroDocumento, trabajador.ApellidosYNombres,
            null, null, turnoNuevo, fecha, estado, requiereAutorizacion, observacion);

    private async Task<List<Trabajador>> CargarTrabajadoresAsync(
        long plantaId,
        IReadOnlyList<long> ids,
        CancellationToken cancelacion)
    {
        var trabajadores = await contexto.Trabajadores
            .Include(t => t.AsignacionesTurno.OrderByDescending(a => a.FechaInicio))
                .ThenInclude(a => a.Turno)
            .Include(t => t.AsignacionesTurno)
                .ThenInclude(a => a.Cuadrilla)
            .Where(t => ids.Contains(t.Id) && t.PlantaId == plantaId && t.Activo)
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);

        if (trabajadores.Count != ids.Distinct().Count())
        {
            var encontrados = trabajadores.Select(t => t.Id).ToHashSet();
            var faltantes = ids.Where(id => !encontrados.Contains(id)).ToList();
            if (faltantes.Count > 0)
            {
                throw new ReglaNegocioException(
                    $"{faltantes.Count} trabajador(es) no pertenecen a la unidad seleccionada o no están activos.");
            }
        }

        return trabajadores;
    }

    private async Task ValidarAlcanceAsync(long plantaId, CancellationToken cancelacion)
    {
        if (!await alcance.PuedeVerPlantaAsync(plantaId, cancelacion).ConfigureAwait(false))
        {
            throw new ReglaNegocioException("No tiene acceso a la unidad seleccionada.");
        }
    }

    private async Task ValidarPeriodosAbiertosAsync(DateOnly fecha, CancellationToken cancelacion)
    {
        var cerrados = (await periodos.ListarAsync(incluirInactivos: false, cancelacion).ConfigureAwait(false))
            .Where(p => !p.EstaAbierto && p.FechaInicio <= fecha && p.FechaFin >= fecha)
            .ToList();

        if (cerrados.Count > 0)
        {
            throw new ReglaNegocioException(
                $"La fecha {fecha:dd/MM/yyyy} cae dentro del periodo {cerrados[0].Codigo}, " +
                "que está cerrado y no admite cambios.");
        }
    }

    /// <summary>
    /// Rechaza el cambio si alguno de los días que realmente modifica cae en un periodo
    /// cerrado. Un cambio sin fin (<c>Hasta</c> nulo) alcanza todo lo posterior a su inicio.
    /// </summary>
    private async Task ValidarPeriodosAfectadosAsync(
        IEnumerable<PlanAsignacionTurno> tramos,
        CancellationToken cancelacion)
    {
        var lista = tramos.ToList();
        if (lista.Count == 0)
        {
            return;
        }

        var cerrados = (await periodos.ListarAsync(incluirInactivos: false, cancelacion).ConfigureAwait(false))
            .Where(p => !p.EstaAbierto
                        && lista.Any(t => p.FechaFin >= t.Desde && (t.Hasta is null || p.FechaInicio <= t.Hasta.Value)))
            .OrderBy(p => p.FechaInicio)
            .ToList();

        if (cerrados.Count == 0)
        {
            return;
        }

        var cuales = cerrados.Count == 1
            ? $"del periodo {cerrados[0].Codigo}, que está cerrado"
            : $"de los periodos {string.Join(", ", cerrados.Select(p => p.Codigo))}, que están cerrados";

        throw new ReglaNegocioException(
            $"El cambio alcanzaría días {cuales} y no admite cambios. Elija una fecha posterior al " +
            $"{cerrados[^1].FechaFin:dd/MM/yyyy}.");
    }

    internal static string CalcularHash(SolicitudProgramacionMasiva solicitud)
    {
        var datos = $"{solicitud.PlantaId}|{solicitud.TurnoId}|{solicitud.FechaEfectiva:yyyy-MM-dd}|" +
                    string.Join(",", solicitud.TrabajadorIds.Order());
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(datos));
        return Convert.ToHexStringLower(bytes);
    }

    internal static string CalcularHashCompleto(
        SolicitudProgramacionMasiva solicitud,
        IReadOnlyList<Trabajador> trabajadores)
    {
        var sb = new StringBuilder();
        sb.Append(solicitud.PlantaId).Append('|');
        sb.Append(solicitud.TurnoId).Append('|');
        sb.Append(solicitud.FechaEfectiva.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).Append('|');
        sb.Append(string.Join(",", solicitud.TrabajadorIds.Order())).Append('|');
        // La autorización de reemplazo viaja en la huella a propósito: confirmar con un conjunto
        // distinto al que se previsualizó (uno agregado después, sin volver a mostrar la tabla)
        // debe rechazarse igual que cualquier otro cambio entre previsualizar y confirmar.
        sb.Append(string.Join(",", (solicitud.AutorizarReemplazo ?? []).Order()));

        foreach (var t in trabajadores.OrderBy(t => t.Id))
        {
            sb.Append('|').Append(t.Id).Append(':');
            // Toda la línea de tiempo, no solo la abierta: un tramo cerrado que cambia entre la
            // previsualización y la confirmación también cambia lo que se partiría o llenaría.
            foreach (var a in t.AsignacionesTurno.OrderBy(a => a.FechaInicio).ThenBy(a => a.Id))
            {
                sb.Append(a.TurnoId ?? 0).Append('/');
                sb.Append(a.CuadrillaId ?? 0).Append('/');
                sb.Append(a.FechaInicio.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).Append('/');
                sb.Append(a.FechaFin?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "-").Append(';');
            }

            sb.Append(t.FechaCese?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "-");
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}
