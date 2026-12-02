using System.Text.Json;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Solicitudes;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Infrastructure.Persistencia.Servicios;

/// <summary>Compara la programación actual con el contexto que utilizó el tareo de trabajo.</summary>
internal sealed class DetectorTareosAfectados(MarcacionDbContext contexto)
{
    public Task<TareosAfectados> DetectarAsync(DateOnly desde, DateOnly hasta,
        IReadOnlyCollection<long>? trabajadorIds, CancellationToken cancelacion,
        IReadOnlyCollection<long>? plantas = null) =>
        ResolvedorProgramacionEfectiva.EnLecturaAsync(contexto,
            () => DetectarEnInstantaneaAsync(desde, hasta, trabajadorIds, plantas, cancelacion), cancelacion);

    private async Task<TareosAfectados> DetectarEnInstantaneaAsync(DateOnly desde, DateOnly hasta,
        IReadOnlyCollection<long>? trabajadorIds, IReadOnlyCollection<long>? plantas, CancellationToken cancelacion)
    {
        // Una fecha de más por lado: un cambio en el último día de un periodo alcanza al
        // primero del siguiente, y viceversa, si el turno cruza la medianoche.
        var ventanaDesde = desde.AddDays(-1);
        var ventanaHasta = hasta.AddDays(1);

        var consultaFilas = contexto.TareosDiarios
            .AsNoTracking()
            .Where(t => t.Fecha >= ventanaDesde && t.Fecha <= ventanaHasta);

        if (trabajadorIds is not null)
        {
            consultaFilas = consultaFilas.Where(t => trabajadorIds.Contains(t.TrabajadorId));
        }

        var filas = await consultaFilas
            .Select(t => new
            {
                t.TrabajadorId, t.Fecha, t.TurnoId, t.CalculadoEn,
                t.ContextoVecinosCapturado, t.TurnoDiaAnteriorId, t.TurnoDiaSiguienteId, t.ContextoProgramacionJson
            })
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);

        if (filas.Count == 0)
        {
            return TareosAfectados.Ninguno;
        }

        var ids = filas.Select(f => f.TrabajadorId).Distinct().ToList();

        var lote = await new ResolvedorProgramacionEfectiva(contexto)
            .CargarAsync(ids, ventanaDesde, ventanaHasta, cancelacion).ConfigureAwait(false);
        var resultados = new Dictionary<(long, DateOnly), ProgramacionEfectiva>();
        ProgramacionEfectiva Programacion(long id, DateOnly fecha)
        {
            if (!resultados.TryGetValue((id, fecha), out var programa))
            {
                programa = lote.Resolver(id, fecha);
                resultados.Add((id, fecha), programa);
            }

            return programa;
        }

        if (plantas is not null)
        {
            filas = filas.Where(f => plantas.Contains(Programacion(f.TrabajadorId, f.Fecha).PlantaId)).ToList();
            if (filas.Count == 0)
            {
                return TareosAfectados.Ninguno;
            }
        }

        var exactos = new List<TareoAfectado>();
        var legados = filas.Where(f => ContextoProgramacionTareo.Leer(f.ContextoProgramacionJson) is null).ToList();
        var programacionInvalida = false;
        foreach (var fila in filas.Where(f => f.Fecha >= desde && f.Fecha <= hasta))
        {
            var vigente = Programacion(fila.TrabajadorId, fila.Fecha);
            // Recalcular un solape puede dejar la misma firma de error. Eso no acredita el horario.
            programacionInvalida |= vigente.Estado == EstadoProgramacionDiaria.ErrorConfiguracion;
            if (ContextoProgramacionTareo.Leer(fila.ContextoProgramacionJson) is not { } calculada)
            {
                continue;
            }

            var actual = ContextoProgramacionTareo.Capturar(vigente,
                Programacion(fila.TrabajadorId, fila.Fecha.AddDays(-1)),
                Programacion(fila.TrabajadorId, fila.Fecha.AddDays(1)));
            var propio = calculada.CambioPropio(actual);
            if (propio || calculada.CambioVecino(actual))
            {
                exactos.Add(new TareoAfectado(fila.TrabajadorId, fila.Fecha, fila.TurnoId,
                    actual.Propio.Parametros is null ? null : actual.Propio.TurnoId, PorContinuidadNocturna: !propio));
            }
        }

        if (legados.Count == 0)
        {
            return new TareosAfectados(exactos.OrderBy(a => a.TrabajadorId).ThenBy(a => a.Fecha).ToList())
            {
                VigenciaIndeterminada = programacionInvalida
            };
        }

        // Una fila anterior a la captura mantiene los avisos legados de turno y continuidad.
        // Las filas acreditadas de los bordes siguen aportando información a esos avisos.
        var clavesLegadas = legados.Select(f => (f.TrabajadorId, f.Fecha)).ToHashSet();
        var asignaciones = lote.Asignaciones.ToList();
        var cuadrillaIds = asignaciones.Where(a => a.CuadrillaId.HasValue)
            .Select(a => a.CuadrillaId!.Value).Distinct().ToList();
        // Cuándo cambió por última vez la programación de cada trabajador (sus asignaciones y, si
        // integra una cuadrilla, el ciclo de esta: programaciones —también las de baja— y tramos).
        // Sirve solo para los días vecinos: un día cuyo turno no cambió se marca por continuidad
        // únicamente si se calculó antes de ese cambio; si se recalculó después, el recálculo ya
        // resolvió el día contiguo con la programación nueva.
        var cambiosAsignacion = await contexto.AsignacionesTurno
            .AsNoTracking()
            .Where(a => ids.Contains(a.TrabajadorId))
            .Select(a => new { a.TrabajadorId, Momento = a.ModificadoEn ?? a.CreadoEn })
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);

        var cambiosCiclo = cuadrillaIds.Count == 0
            ? []
            : await CambiosEfectivosCuadrilla.CambiosOrdinarios(contexto)
                .Where(p => cuadrillaIds.Contains(p.Programacion.CuadrillaId))
                .Select(p => new
                {
                    p.Programacion.CuadrillaId,
                    p.Momento
                })
                .ToListAsync(cancelacion)
                .ConfigureAwait(false);

        var cambiosTramos = await contexto.TramosRotacion.AsNoTracking()
            .Where(t => cuadrillaIds.Contains(t.Programacion!.CuadrillaId)
                && (t.ModificadoEn != null || !contexto.DerivacionesProgramacionCuadrilla.Any(d => d.ResultanteId == t.ProgramacionId)))
            .Select(t => new { t.Programacion!.CuadrillaId, Momento = t.ModificadoEn ?? (DateTime?)t.CreadoEn })
            .ToListAsync(cancelacion).ConfigureAwait(false);
        var momentoPorCuadrilla = cambiosCiclo.Concat(cambiosTramos)
            .Where(c => c.Momento.HasValue).GroupBy(c => c.CuadrillaId)
            .ToDictionary(g => g.Key, g => g.Max(c => c.Momento!.Value));

        var calculoMasAntiguo = filas.Min(f => f.CalculadoEn);
        var impactos = await contexto.ImpactosSustitucionCuadrilla.AsNoTracking()
            .Where(i => ids.Contains(i.TrabajadorId) && i.Desde <= hasta && i.Hasta >= desde
                && i.Sustitucion.CreadoEn > calculoMasAntiguo)
            .Select(i => new { Impacto = i, Momento = i.Sustitucion.CreadoEn })
            .OrderBy(i => i.Momento).ThenBy(i => i.Impacto.SustitucionId)
            .ToListAsync(cancelacion).ConfigureAwait(false);
        var impactosPorTrabajador = impactos.ToLookup(i => i.Impacto.TrabajadorId);
        var idsLegados = legados.Select(f => f.TrabajadorId).Distinct().ToList();
        var traslados = await contexto.TrasladosTemporalesCuadrilla.AsNoTracking()
            .Where(t => idsLegados.Contains(t.TrabajadorId) && t.Desde <= ventanaHasta && t.Hasta >= ventanaDesde
                && t.CreadoEn > calculoMasAntiguo)
            .Select(t => new { t.TrabajadorId, t.CreadoEn, t.ImpactoJson })
            .ToListAsync(cancelacion).ConfigureAwait(false);
        var impactosTraslado = traslados.SelectMany(t =>
                (JsonSerializer.Deserialize<List<ImpactoTrasladoTemporal>>(t.ImpactoJson) ?? [])
                .Select(i => (t.TrabajadorId, t.CreadoEn, Impacto: i)))
            .ToLookup(t => (t.TrabajadorId, t.Impacto.Fecha));
        var cambiosExcepcion = await contexto.ExcepcionesTurno.AsNoTracking()
            .Where(e => idsLegados.Contains(e.TrabajadorId) && e.FechaInicio <= ventanaHasta && e.FechaFin >= ventanaDesde
                && (e.AutorizadoEn > calculoMasAntiguo || (e.Estado != EstadoExcepcionTurno.Autorizada
                    && e.ModificadoEn > calculoMasAntiguo)))
            .ToListAsync(cancelacion).ConfigureAwait(false);
        var excepcionesPorTrabajador = cambiosExcepcion.ToLookup(e => e.TrabajadorId);

        var ultimoCambioPorTrabajador = cambiosAsignacion
            .GroupBy(c => c.TrabajadorId)
            .ToDictionary(g => g.Key, g => g.Max(c => c.Momento));

        foreach (var asignacion in asignaciones.Where(a => a.CuadrillaId is { } c && momentoPorCuadrilla.ContainsKey(c)))
        {
            var momento = momentoPorCuadrilla[asignacion.CuadrillaId!.Value];
            if (!ultimoCambioPorTrabajador.TryGetValue(asignacion.TrabajadorId, out var actual) || momento > actual)
            {
                ultimoCambioPorTrabajador[asignacion.TrabajadorId] = momento;
            }
        }

        Turno? Resolver(long trabajadorId, DateOnly fecha) => Programacion(trabajadorId, fecha).Turno;
        Turno? Horario(long? turnoId, DateOnly fecha) => lote.Catalogo.HorarioParaLegado(turnoId, fecha);

        var existentes = filas.ToDictionary(f => (f.TrabajadorId, f.Fecha), f => (f.TurnoId, f.CalculadoEn, f.ContextoVecinosCapturado));
        var cambiados = new Dictionary<(long, DateOnly), TareoAfectado>();
        var porContinuidad = new Dictionary<(long, DateOnly), TareoAfectado>();

        bool CalculadoAntesDelCambio(DateTime calculadoEn, long trabajadorId) =>
            !ultimoCambioPorTrabajador.TryGetValue(trabajadorId, out var cambio) || calculadoEn < cambio;

        foreach (var fila in filas)
        {
            var vigente = Resolver(fila.TrabajadorId, fila.Fecha);
            if (vigente?.Id == fila.TurnoId)
            {
                continue;
            }

            cambiados[(fila.TrabajadorId, fila.Fecha)] = new TareoAfectado(
                fila.TrabajadorId, fila.Fecha, fila.TurnoId, vigente?.Id, PorContinuidadNocturna: false);

            var anterior = Horario(fila.TurnoId, fila.Fecha);

            // Vecino del día previo: su salida (hasta el margen) contra la entrada de este día.
            // Vecino del día siguiente: la salida de este día contra su entrada.
            var previo = fila.Fecha.AddDays(-1);
            if (existentes.TryGetValue((fila.TrabajadorId, previo), out var previoCalculado) && !previoCalculado.ContextoVecinosCapturado
                && CalculadoAntesDelCambio(previoCalculado.CalculadoEn, fila.TrabajadorId))
            {
                var turnoDelPrevio = Resolver(fila.TrabajadorId, previo);
                if (Solapan(turnoDelPrevio, previo, anterior, fila.Fecha)
                    || Solapan(turnoDelPrevio, previo, vigente, fila.Fecha))
                {
                    porContinuidad.TryAdd(
                        (fila.TrabajadorId, previo),
                        new TareoAfectado(fila.TrabajadorId, previo, previoCalculado.TurnoId, turnoDelPrevio?.Id, true));
                }
            }

            var siguiente = fila.Fecha.AddDays(1);
            if (existentes.TryGetValue((fila.TrabajadorId, siguiente), out var siguienteCalculado) && !siguienteCalculado.ContextoVecinosCapturado
                && CalculadoAntesDelCambio(siguienteCalculado.CalculadoEn, fila.TrabajadorId))
            {
                var turnoDelSiguiente = Resolver(fila.TrabajadorId, siguiente);
                if (Solapan(anterior, fila.Fecha, turnoDelSiguiente, siguiente)
                    || Solapan(vigente, fila.Fecha, turnoDelSiguiente, siguiente))
                {
                    porContinuidad.TryAdd(
                        (fila.TrabajadorId, siguiente),
                        new TareoAfectado(fila.TrabajadorId, siguiente, siguienteCalculado.TurnoId, turnoDelSiguiente?.Id, true));
                }
            }
        }

        // Contexto guardado frente a programación vigente. Cada fila recuerda con qué turnos vecinos se calculó;
        // si hoy el vecino resuelve otro y las ventanas de los dos se solapan, el día quedó viejo aunque su propio
        // turno no haya cambiado y aunque el periodo del vecino ya se haya recalculado.
        var candidatos = lote.Catalogo.Turnos.Values.Where(t => t.Activo).ToList();

        foreach (var fila in legados.Where(f => f.Fecha >= desde && f.Fecha <= hasta))
        {
            var clave = (fila.TrabajadorId, fila.Fecha);
            if (!cambiados.ContainsKey(clave))
            {
                var desdeVecino = fila.Fecha.AddDays(-1);
                var hastaVecino = fila.Fecha.AddDays(1);
                var cambiosRelevantes = excepcionesPorTrabajador[fila.TrabajadorId]
                    .Where(e => e.FechaInicio <= hastaVecino && e.FechaFin >= desdeVecino
                        && (e.AutorizadoEn > fila.CalculadoEn || (e.Estado != EstadoExcepcionTurno.Autorizada
                            && e.ModificadoEn > fila.CalculadoEn))).ToList();
                if (cambiosRelevantes.Count > 0)
                {
                    var actuales = lote.Excepciones(fila.TrabajadorId).ToList();
                    // Solo reconstruimos la capa de excepciones conocida tras el cálculo legado.
                    // La asignación base y el catálogo histórico siguen siendo los del selector.
                    var anteriores = actuales.Where(e => e.AutorizadoEn <= fila.CalculadoEn)
                        .Concat(cambiosRelevantes.Where(e => e.Estado != EstadoExcepcionTurno.Autorizada
                            && e.AutorizadoEn <= fila.CalculadoEn && e.ModificadoEn > fila.CalculadoEn)).ToList();
                    var antes = ProteccionExcepcionesTurno.Capturar(lote, fila.TrabajadorId, fila.Fecha, anteriores);
                    var despues = ProteccionExcepcionesTurno.Capturar(lote, fila.TrabajadorId, fila.Fecha, actuales);
                    var cambioPropio = antes.CambioPropio(despues);
                    if (cambioPropio || antes.CambioVecino(despues))
                    {
                        var impacto = new TareoAfectado(fila.TrabajadorId, fila.Fecha, fila.TurnoId,
                            Resolver(fila.TrabajadorId, fila.Fecha)?.Id, PorContinuidadNocturna: !cambioPropio);
                        if (cambioPropio)
                        {
                            cambiados[clave] = impacto;
                        }
                        else
                        {
                            porContinuidad[clave] = impacto;
                        }
                        continue;
                    }
                }

                var posteriores = impactosPorTrabajador[fila.TrabajadorId]
                    .Where(i => i.Momento > fila.CalculadoEn && i.Impacto.Desde <= fila.Fecha && i.Impacto.Hasta >= fila.Fecha)
                    .Select(i => (i.Momento, i.Impacto.Antes, i.Impacto.Despues, i.Impacto.PorContinuidad))
                    .Concat(impactosTraslado[clave].Where(i => i.CreadoEn > fila.CalculadoEn)
                        .Select(i => (Momento: i.CreadoEn, i.Impacto.Antes, i.Impacto.Despues, i.Impacto.PorContinuidad)))
                    .OrderBy(i => i.Momento).ToList();
                if (HayImpactoPendiente(posteriores))
                {
                    var esContinuidad = posteriores.All(i => i.PorContinuidad);
                    var impacto = new TareoAfectado(fila.TrabajadorId, fila.Fecha, fila.TurnoId,
                        Resolver(fila.TrabajadorId, fila.Fecha)?.Id, PorContinuidadNocturna: esContinuidad);
                    if (esContinuidad)
                    {
                        porContinuidad[clave] = impacto;
                    }
                    else
                    {
                        cambiados[clave] = impacto;
                    }
                }
            }

            if (cambiados.ContainsKey(clave) || porContinuidad.ContainsKey(clave))
            {
                continue;
            }

            var propio = Horario(fila.TurnoId, fila.Fecha);
            var previo = fila.Fecha.AddDays(-1);
            var siguiente = fila.Fecha.AddDays(1);
            var vigentePrevio = Resolver(fila.TrabajadorId, previo);
            var vigenteSiguiente = Resolver(fila.TrabajadorId, siguiente);

            if (fila.ContextoVecinosCapturado)
            {
                var afectaPrevio = vigentePrevio?.Id != fila.TurnoDiaAnteriorId
                    && DependeDelPrevio(Horario(fila.TurnoDiaAnteriorId, previo), vigentePrevio, propio, previo);
                var afectaSiguiente = vigenteSiguiente?.Id != fila.TurnoDiaSiguienteId
                    && DependeDelSiguiente(propio, Horario(fila.TurnoDiaSiguienteId, siguiente), vigenteSiguiente, siguiente);

                if (afectaPrevio || afectaSiguiente)
                {
                    porContinuidad[clave] = new TareoAfectado(
                        fila.TrabajadorId, fila.Fecha, fila.TurnoId, fila.TurnoId, PorContinuidadNocturna: true);
                }

                continue;
            }

            // Fila anterior a la captura: no se inventa el turno que tenía el vecino. Solo importa en el límite
            // del periodo, donde el vecino se calcula aparte, y solo si algún turno del catálogo podría haber
            // solapado con el de esta fila. En el interior del periodo el vecino se recalcula junto con ella.
            var enBordeInicial = fila.Fecha == desde
                && DependeDelPrevio(null, vigentePrevio, propio, previo, candidatos, probarCandidatos: true);
            var enBordeFinal = fila.Fecha == hasta
                && DependeDelSiguiente(propio, null, vigenteSiguiente, siguiente, candidatos, probarCandidatos: true);

            if (enBordeInicial || enBordeFinal)
            {
                porContinuidad[clave] = new TareoAfectado(
                    fila.TrabajadorId, fila.Fecha, fila.TurnoId, fila.TurnoId,
                    PorContinuidadNocturna: true, SinContextoCapturado: true);
            }
        }

        var resultado = cambiados.Values
            .Concat(porContinuidad.Where(p => !cambiados.ContainsKey(p.Key)).Select(p => p.Value))
            .Where(a => a.Fecha >= desde && a.Fecha <= hasta && clavesLegadas.Contains((a.TrabajadorId, a.Fecha)))
            .Concat(exactos)
            .OrderBy(a => a.TrabajadorId)
            .ThenBy(a => a.Fecha)
            .ToList();

        return new TareosAfectados(resultado)
        {
            VigenciaIndeterminada = programacionInvalida || legados.Any(f => f.Fecha >= desde && f.Fecha <= hasta)
        };
    }

    /// <summary>
    /// La ventana de salida del turno previo (su fin más el margen) alcanza la apertura de la
    /// ventana de entrada del siguiente: marcas de la madrugada que pueden ser de cualquiera de los dos.
    /// </summary>
    private static bool Solapan(Turno? previo, DateOnly fechaPrevio, Turno? siguiente, DateOnly fechaSiguiente)
    {
        if (previo is null || siguiente is null)
        {
            return false;
        }

        var fin = fechaPrevio.ToDateTime(previo.HoraFin).AddDays(previo.CruzaMedianoche ? 1 : 0);
        var apertura = fechaSiguiente.ToDateTime(siguiente.HoraInicio)
            .AddMinutes(-siguiente.MinutosAnticipacionEntrada);

        return fin + ServicioCalculoTareo.MargenSalida > apertura;
    }

    private static bool HayImpactoPendiente(List<(DateTime Momento, string Antes, string Despues, bool PorContinuidad)> posteriores)
    {
        if (posteriores.Count == 0)
        {
            return false;
        }

        if (posteriores[0].Antes != posteriores[^1].Despues)
        {
            return true;
        }

        // Un retorno exacto cancela el impacto solo si la cadena coincide entre operaciones.
        return posteriores.Zip(posteriores.Skip(1), (a, b) => a.Despues != b.Antes).Any(distintos => distintos);
    }

    /// <summary>
    /// El día previo pudo repartir marcaciones con este día: la ventana de salida de cualquiera de sus dos
    /// turnos (el que se usó y el vigente) alcanza la entrada de este. Si este día no tiene turno (descanso),
    /// las marcaciones sobrantes de la madrugada son suyas solo si el turno previo cruzaba la medianoche.
    /// Con <paramref name="probarCandidatos"/> se prueba además cada turno activo del catálogo.
    /// </summary>
    internal static bool DependeDelPrevio(
        Turno? usado,
        Turno? vigente,
        Turno? propio,
        DateOnly fechaPrevio,
        IReadOnlyList<Turno>? candidatos = null,
        bool probarCandidatos = false)
    {
        var posibles = new List<Turno?> { usado, vigente };
        if (probarCandidatos && candidatos is not null)
        {
            posibles.AddRange(candidatos);
        }

        return posibles.Any(previo => propio is null
            ? previo?.CruzaMedianoche == true
            : Solapan(previo, fechaPrevio, propio, fechaPrevio.AddDays(1)));
    }

    /// <summary>La salida de este día alcanza la entrada del día siguiente con alguno de sus turnos posibles.</summary>
    internal static bool DependeDelSiguiente(
        Turno? propio,
        Turno? usado,
        Turno? vigente,
        DateOnly fechaSiguiente,
        IReadOnlyList<Turno>? candidatos = null,
        bool probarCandidatos = false)
    {
        if (propio is null)
        {
            return false;
        }

        var posibles = new List<Turno?> { usado, vigente };
        if (probarCandidatos && candidatos is not null)
        {
            posibles.AddRange(candidatos);
        }

        return posibles.Any(siguiente => Solapan(propio, fechaSiguiente.AddDays(-1), siguiente, fechaSiguiente));
    }
}
