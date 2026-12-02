using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Infrastructure.Persistencia.Servicios;

/// <summary>
/// Cuadrillas y su ciclo de rotación. Ver <see cref="IServicioCuadrillas"/>.
/// </summary>
internal sealed partial class ServicioCuadrillas(
    MarcacionDbContext contexto,
    IProveedorAlcancePlantas alcance) : IServicioCuadrillas
{
    /// <summary>Cuántos días hacia adelante se buscan las próximas rotaciones del listado.</summary>
    private const int HorizonteProximosCambios = 120;

    private const int CantidadProximosCambios = 3;

    public async Task<IReadOnlyList<CuadrillaListaDto>> ListarAsync(
        DateOnly fecha,
        bool incluirInactivas,
        CancellationToken cancelacion = default)
    {
        var consulta = (await CuadrillasVisiblesAsync(cancelacion).ConfigureAwait(false)).AsNoTracking();

        if (!incluirInactivas)
        {
            consulta = consulta.Where(c => c.Activo);
        }

        var cuadrillas = await consulta
            .OrderBy(c => c.Planta!.Nombre)
            .ThenBy(c => c.Codigo)
            .Select(c => new { c.Id, c.Codigo, c.Nombre, c.PlantaId, Planta = c.Planta!.Nombre, c.Activo })
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);

        var ids = cuadrillas.ConvertAll(c => c.Id);

        var integrantes = await contexto.AsignacionesTurno
            .AsNoTracking()
            .Where(a => a.CuadrillaId != null
                        && ids.Contains(a.CuadrillaId.Value)
                        && a.FechaInicio <= fecha
                        && (a.FechaFin == null || a.FechaFin >= fecha)
                        && a.Trabajador!.PeriodosLaborales.Any(v =>
                            v.FechaIngreso <= fecha && (v.FechaCese == null || v.FechaCese >= fecha)
                            && v.AsignacionesPlanta.Any(p => p.PlantaId == a.Cuadrilla!.PlantaId
                                && p.FechaInicio <= fecha && (p.FechaFin == null || p.FechaFin >= fecha))))
            .GroupBy(a => a.CuadrillaId!.Value)
            .Select(g => new { CuadrillaId = g.Key, Cantidad = g.Count() })
            .ToDictionaryAsync(g => g.CuadrillaId, g => g.Cantidad, cancelacion)
            .ConfigureAwait(false);

        var programaciones = await ProgramacionesActivasAsync(ids, cancelacion).ConfigureAwait(false);

        return cuadrillas.ConvertAll(c =>
        {
            var propias = programaciones.GetValueOrDefault(c.Id, []);

            // La que rige hoy o, si todavía no rige ninguna, la próxima: una cuadrilla recién
            // programada para el lunes tiene que verse programada desde el viernes.
            var vigente = propias.FirstOrDefault(p => p.EstaVigenteEn(fecha))
                          ?? propias.Where(p => p.FechaInicio > fecha).MinBy(p => p.FechaInicio);

            var turnoHoy = propias.FirstOrDefault(p => p.EstaVigenteEn(fecha)) is { } hoy
                ? DescribirResultado(hoy, fecha)
                : null;

            return new CuadrillaListaDto(
                c.Id,
                c.Codigo,
                c.Nombre,
                c.PlantaId,
                c.Planta,
                c.Activo,
                integrantes.GetValueOrDefault(c.Id),
                vigente is null ? null : ADto(vigente),
                turnoHoy,
                ProximosCambios(propias, fecha));
        });
    }

    public async Task<CuadrillaListaDto?> ObtenerAsync(long id, DateOnly fecha, CancellationToken cancelacion = default) =>
        (await ListarAsync(fecha, incluirInactivas: true, cancelacion).ConfigureAwait(false))
            .FirstOrDefault(c => c.Id == id);

    public async Task<IReadOnlyList<ProgramacionCuadrillaDto>> ProgramacionesAsync(
        long id,
        CancellationToken cancelacion = default)
    {
        var cuadrillas = await CuadrillasVisiblesAsync(cancelacion).ConfigureAwait(false);
        var programaciones = await contexto.ProgramacionesCuadrilla
            .AsNoTracking()
            .Include(p => p.Tramos)
            .ThenInclude(t => t.Turno)
            .Where(p => p.CuadrillaId == id && cuadrillas.Any(c => c.Id == p.CuadrillaId))
            .OrderByDescending(p => p.FechaInicio)
            .ThenByDescending(p => p.Id)
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);

        return programaciones.ConvertAll(ADto);
    }

    public Task<long> GuardarAsync(
        GuardarCuadrillaRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default) =>
        EscribirAsync(() => GuardarDatosAsync(solicitud, usuario, false, cancelacion), cancelacion);

    private async Task<long> GuardarDatosAsync(
        GuardarCuadrillaRequest solicitud,
        string usuario,
        bool soloValidar,
        CancellationToken cancelacion)
    {
        ArgumentNullException.ThrowIfNull(solicitud);

        var actual = solicitud.Id is { } id
            ? await BuscarVisibleAsync(id, cancelacion).ConfigureAwait(false)
            : null;
        if (!await alcance.PuedeVerPlantaAsync(solicitud.PlantaId, cancelacion).ConfigureAwait(false))
        {
            throw new RecursoNoEncontradoException("la unidad", solicitud.PlantaId);
        }

        var codigo = solicitud.Codigo.Trim().ToUpperInvariant();
        var nombre = solicitud.Nombre.Trim();

        var plantaExiste = await contexto.Plantas
            .AnyAsync(p => p.Id == solicitud.PlantaId && p.Activo, cancelacion)
            .ConfigureAwait(false);

        if (!plantaExiste)
        {
            throw new ReglaNegocioException("La unidad indicada no existe o está inactiva.");
        }

        var repetido = await contexto.Cuadrillas
            .AnyAsync(c => c.PlantaId == solicitud.PlantaId && c.Codigo == codigo && c.Id != solicitud.Id, cancelacion)
            .ConfigureAwait(false);

        if (repetido)
        {
            throw new ReglaNegocioException($"Ya existe una cuadrilla con el código '{codigo}' en esa unidad.");
        }

        Cuadrilla cuadrilla;

        if (actual is not null)
        {
            cuadrilla = actual;

            // Mudar de planta una cuadrilla con historia la llevaría con todos sus
            // integrantes, que son de la planta de origen.
            if (cuadrilla.PlantaId != solicitud.PlantaId)
            {
                var tuvoIntegrantes = await contexto.AsignacionesTurno
                    .AnyAsync(a => a.CuadrillaId == cuadrilla.Id, cancelacion)
                    .ConfigureAwait(false);

                if (tuvoIntegrantes)
                {
                    throw new ReglaNegocioException(
                        "No se puede cambiar de unidad una cuadrilla que ya tuvo integrantes. Cree " +
                        "una cuadrilla nueva en la otra unidad.");
                }
            }

            // Desmarcar «Activa» en el formulario es la misma baja que el botón del listado
            // y pasa por la misma regla. Sin esto, la cuadrilla quedaba invisible en el
            // listado y sin poder reprogramarse —CuadrillaActivaAsync la rechaza—, pero su
            // ciclo seguía decidiendo el turno de sus integrantes en cada recálculo, que es
            // justo lo que CambiarEstadoAsync existe para impedir.
            if (cuadrilla.Activo && !solicitud.Activo)
            {
                await GarantizarSinIntegrantesVigentesAsync(cuadrilla.Id, cancelacion).ConfigureAwait(false);
            }

            if (soloValidar)
            {
                return cuadrilla.Id;
            }
            cuadrilla.ModificadoPor = usuario;
        }
        else
        {
            if (soloValidar)
            {
                return 0;
            }
            cuadrilla = new Cuadrilla { CreadoPor = usuario };
            await contexto.Cuadrillas.AddAsync(cuadrilla, cancelacion).ConfigureAwait(false);
        }

        cuadrilla.Codigo = codigo;
        cuadrilla.Nombre = nombre;
        cuadrilla.PlantaId = solicitud.PlantaId;
        cuadrilla.Activo = solicitud.Activo;

        await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);

        return cuadrilla.Id;
    }

    public Task CambiarEstadoAsync(
        long id,
        bool activo,
        string usuario,
        CancellationToken cancelacion = default) =>
        EscribirAsync(() => CambiarEstadoInternoAsync(id, activo, usuario, cancelacion), cancelacion);

    private async Task CambiarEstadoInternoAsync(
        long id,
        bool activo,
        string usuario,
        CancellationToken cancelacion = default)
    {
        var cuadrilla = await BuscarVisibleAsync(id, cancelacion).ConfigureAwait(false);

        if (!activo)
        {
            await GarantizarSinIntegrantesVigentesAsync(id, cancelacion).ConfigureAwait(false);
        }

        cuadrilla.Activo = activo;
        cuadrilla.ModificadoPor = usuario;

        await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);
    }

    public Task ProgramarAsync(
        ProgramarCuadrillaRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default) =>
        EscribirAsync(() => ProgramarInternoAsync(solicitud, false, usuario, cancelacion: cancelacion), cancelacion);

    public Task<ResultadoSustitucionTemporalDto> SustituirTemporalAsync(
        ProgramarCuadrillaRequest solicitud,
        bool autorizarSustitucion,
        string usuario,
        CancellationToken cancelacion = default)
    {
        ArgumentNullException.ThrowIfNull(solicitud);
        if (!autorizarSustitucion || solicitud.TipoVigencia != TipoVigenciaProgramacionCuadrilla.Temporal)
        {
            throw new ReglaNegocioException("Confirme explícitamente la sustitución de la programación temporal.");
        }

        return EscribirAsync(async () =>
            (await ProgramarInternoAsync(solicitud, true, usuario, cancelacion: cancelacion).ConfigureAwait(false))!, cancelacion);
    }

    private async Task<ResultadoSustitucionTemporalDto?> ProgramarInternoAsync(
        ProgramarCuadrillaRequest solicitud,
        bool sustituir,
        string usuario,
        Func<IReadOnlyList<ProgramacionCuadrilla>, ProgramacionCuadrilla, DateOnly?, Task>? revisar = null,
        Cuadrilla? borrador = null, CancellationToken cancelacion = default)
    {
        ArgumentNullException.ThrowIfNull(solicitud);

        var cuadrilla = borrador ?? await CuadrillaActivaAsync(solicitud.CuadrillaId, cancelacion).ConfigureAwait(false);

        if (solicitud.Desde is not { } desde)
        {
            throw new ReglaNegocioException("Indique desde qué fecha rige el ciclo.");
        }

        var modalidad = solicitud.Modalidad ?? ModalidadProgramacionCuadrilla.Finita;
        if (modalidad is not (ModalidadProgramacionCuadrilla.Finita or ModalidadProgramacionCuadrilla.Automatica))
        {
            throw new ReglaNegocioException("Indique una modalidad de programación válida.");
        }

        var temporal = solicitud.TipoVigencia == TipoVigenciaProgramacionCuadrilla.Temporal;
        if (!temporal && solicitud.TipoVigencia != TipoVigenciaProgramacionCuadrilla.Habitual)
        {
            throw new ReglaNegocioException("Un retorno solo puede generarse a partir de un cambio temporal.");
        }

        if (temporal && (solicitud.Hasta is null || solicitud.Hasta < desde))
        {
            throw new ReglaNegocioException("Indique un fin del temporal igual o posterior a su inicio.");
        }

        if (modalidad == ModalidadProgramacionCuadrilla.Finita
            && ((!temporal && solicitud.Hasta.HasValue) || solicitud.PlantillaSemanal is not null))
        {
            throw new ReglaNegocioException(
                "La plantilla exige modalidad automática. Una secuencia finita permanente calcula su propio fin.");
        }

        if (solicitud.Fase is not (DecisionFaseRotacion.Conservar or DecisionFaseRotacion.Reiniciar))
        {
            throw new ReglaNegocioException("Indique si desea conservar o reiniciar la fase.");
        }

        var ancla = solicitud.FechaAncla ?? desde;
        var patron = solicitud.Tramos;
        if (solicitud.PlantillaSemanal is { } plantilla)
        {
            if (patron.Count > 0)
            {
                throw new ReglaNegocioException("Use la plantilla semanal o los tramos explícitos.");
            }

            ancla = solicitud.FechaAncla ?? desde.AddDays(-(((int)desde.DayOfWeek + 6) % 7));
            patron = TramosDePlantilla(plantilla);
        }

        var tramos = patron
            .Where(t => t.Tipo == TipoTramoRotacion.Descanso
                        || t.TurnoId is not null
                        || t.Dias is not null)
            .ToList();

        if (tramos.Count == 0)
        {
            throw new ReglaNegocioException("La secuencia necesita al menos un tramo de trabajo o descanso.");
        }

        if (tramos.Any(t => t.Dias is null))
        {
            throw new ReglaNegocioException("Cada tramo de la secuencia necesita su duración.");
        }

        if (tramos.Any(t => t.Dias is < 1 or > 366))
        {
            throw new ReglaNegocioException("Cada tramo debe durar entre 1 y 366 días.");
        }

        var ordenValidacion = 1;
        foreach (var tramo in tramos)
        {
            new TramoRotacion
            {
                Orden = ordenValidacion++,
                Tipo = tramo.Tipo,
                TurnoId = tramo.TurnoId,
                Dias = tramo.Dias!.Value
            }.Validar();
        }

        var turnoIds = tramos
            .Where(t => t.Tipo == TipoTramoRotacion.Trabajo)
            .Select(t => t.TurnoId!.Value)
            .Distinct()
            .ToList();

        var turnos = await contexto.Turnos
            .AsNoTracking()
            .Include(t => t.PlantasHabilitadas)
            .Where(t => turnoIds.Contains(t.Id))
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);

        foreach (var turnoId in turnoIds)
        {
            var turno = turnos.FirstOrDefault(t => t.Id == turnoId);

            // Vacío significa que el turno aplica a todas las plantas.
            if (turno is null || !turno.Activo
                || (turno.PlantasHabilitadas.Count > 0
                    && turno.PlantasHabilitadas.All(tp => tp.PlantaId != cuadrilla.PlantaId)))
            {
                throw new ReglaNegocioException(
                    "Uno de los turnos del ciclo no existe, está dado de baja o no está habilitado en la unidad.");
            }
        }

        var existentes = await CargarVigenciasParaEscrituraAsync(cuadrilla.Id, cancelacion).ConfigureAwait(false);
        var anterior = existentes.FirstOrDefault(p => p.EstaVigenteEn(desde));
        if (temporal && !sustituir)
        {
            GarantizarSinConflictos(existentes, anterior, desde, solicitud.Hasta);
        }

        if (solicitud.Modalidad is null && anterior?.Modalidad == ModalidadProgramacionCuadrilla.Automatica)
        {
            throw new ReglaNegocioException("Indique la modalidad expresamente para reemplazar una rotación automática.");
        }

        var nueva = new ProgramacionCuadrilla
        {
            CuadrillaId = cuadrilla.Id,
            Modalidad = modalidad,
            TipoVigencia = solicitud.TipoVigencia,
            FechaInicio = desde,
            FechaFin = solicitud.Hasta,
            FechaAncla = ancla,
            CreadoPor = usuario,
            Tramos = tramos.Select((t, i) => new TramoRotacion
            {
                Orden = i + 1, Tipo = t.Tipo, TurnoId = t.TurnoId, Dias = t.Dias!.Value, CreadoPor = usuario
            }).ToList()
        };

        ResolverFase(solicitud, nueva, anterior);
        if (sustituir)
        {
            return await SustituirTemporalInternoAsync(existentes, anterior, nueva, usuario, cancelacion, revisar)
                .ConfigureAwait(false);
        }

        if (temporal)
        {
            await AplicarTemporalAsync(existentes, anterior, nueva, usuario, cancelacion, revisar).ConfigureAwait(false);
        }
        else
        {
            await ReemplazarDesdeAsync(existentes, nueva, usuario, cancelacion, revisar).ConfigureAwait(false);
        }

        return null;
    }

    private static void ResolverFase(
        ProgramarCuadrillaRequest solicitud,
        ProgramacionCuadrilla nueva,
        ProgramacionCuadrilla? anterior)
    {
        var desde = nueva.FechaInicio;
        if (anterior is not null && solicitud.Fase == DecisionFaseRotacion.Conservar)
        {
            var estado = anterior.ResolverEn(desde).Estado;
            // Una finita de fin nulo puede conservar su vigencia registrada después de agotarse.
            var agotada = estado == EstadoProgramacionDiaria.SinProgramacion && desde >= anterior.FechaAncla;
            if (!agotada)
            {
                if (estado is not (EstadoProgramacionDiaria.Trabajo or EstadoProgramacionDiaria.DescansoProgramado)
                    || !anterior.TieneMismaEstructura(nueva))
                {
                    throw new ReglaNegocioException(
                        "La fase inicial no se puede determinar para este cambio. Elija Reiniciar y, si corresponde, indique el ancla.");
                }

                if (solicitud.FechaAncla is { } ancla && ancla != anterior.FechaAncla)
                {
                    throw new ReglaNegocioException("Para cambiar el ancla debe elegir Reiniciar.");
                }

                nueva.FechaAncla = anterior.FechaAncla;
                nueva.FechaFin ??= anterior.FechaFin;
            }
        }

        if (nueva.FechaAncla > desde)
        {
            throw new ReglaNegocioException("El ancla no puede ser posterior al inicio de la programación.");
        }

        if (solicitud.PlantillaSemanal is not null && nueva.FechaAncla.DayOfWeek != DayOfWeek.Monday)
        {
            throw new ReglaNegocioException("La plantilla semanal requiere un lunes como ancla. Elija Reiniciar.");
        }
    }

    private static List<TramoProgramadoRequest> TramosDePlantilla(PlantillaSemanalCuadrillaRequest plantilla)
    {
        if (!Enum.IsDefined(plantilla.DiaDescanso))
        {
            throw new ReglaNegocioException("Indique un día de descanso semanal válido.");
        }

        var tramos = new List<TramoProgramadoRequest>();
        var diasAntesDelDescanso = ((int)plantilla.DiaDescanso + 6) % 7;
        foreach (var turno in new[] { plantilla.TurnoDiurnoId, plantilla.TurnoDiurnoId,
                     plantilla.TurnoNocturnoId, plantilla.TurnoNocturnoId })
        {
            if (diasAntesDelDescanso > 0)
            {
                tramos.Add(new TramoProgramadoRequest { TurnoId = turno, Dias = diasAntesDelDescanso });
            }

            tramos.Add(new TramoProgramadoRequest { Tipo = TipoTramoRotacion.Descanso, Dias = 1 });
            if (diasAntesDelDescanso < 6)
            {
                tramos.Add(new TramoProgramadoRequest { TurnoId = turno, Dias = 6 - diasAntesDelDescanso });
            }
        }

        return tramos;
    }

    public Task CorrerRotacionAsync(
        CorrerRotacionRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default) =>
        EscribirAsync(() => CorrerRotacionInternoAsync(solicitud, usuario, cancelacion: cancelacion), cancelacion);

    private async Task CorrerRotacionInternoAsync(
        CorrerRotacionRequest solicitud,
        string usuario,
        Func<IReadOnlyList<ProgramacionCuadrilla>, ProgramacionCuadrilla, DateOnly?, Task>? revisar = null,
        CancellationToken cancelacion = default)
    {
        ArgumentNullException.ThrowIfNull(solicitud);

        var cuadrilla = await CuadrillaActivaAsync(solicitud.CuadrillaId, cancelacion).ConfigureAwait(false);

        if (solicitud.Desde is not { } desde)
        {
            throw new ReglaNegocioException("Indique desde qué fecha se corre la rotación.");
        }

        if (solicitud.Dias == 0)
        {
            throw new ReglaNegocioException(
                "Indique cuántos días se corre la rotación: negativo si rotaron antes de lo " +
                "programado, positivo si rotaron después.");
        }

        var existentes = await CargarVigenciasParaEscrituraAsync(cuadrilla.Id, cancelacion).ConfigureAwait(false);
        var vigente = existentes
            .FirstOrDefault(p => p.EstaVigenteEn(desde))
            ?? throw new ReglaNegocioException(
                $"La cuadrilla no tiene ciclo programado el {desde:dd/MM/yyyy}: no hay rotación que correr. " +
                "Prográmela primero.");

        if (vigente.Modalidad == ModalidadProgramacionCuadrilla.Automatica)
        {
            throw new ReglaNegocioException("El desplazamiento solo está disponible para una secuencia finita.");
        }

        var desplazamiento = Math.Abs((long)solicitud.Dias);
        if (desplazamiento >= vigente.DiasDelCiclo)
        {
            throw new ReglaNegocioException(
                $"No se puede desplazar {desplazamiento} día(s) una secuencia finita " +
                $"de {vigente.DiasDelCiclo}. Reprograme una secuencia nueva con sus tramos explícitos.");
        }

        // Mismo contenido finito, nueva vigencia y ancla desplazada. No se usa módulo: si
        // el desplazamiento deja días fuera de la secuencia, esos días quedan expresamente
        // sin programación hasta que se registre otra secuencia.
        var nueva = new ProgramacionCuadrilla
        {
            CuadrillaId = cuadrilla.Id,
            FechaInicio = desde,
            FechaAncla = FechaDeSecuencia((long)vigente.FechaAncla.DayNumber + solicitud.Dias),
            CreadoPor = usuario,
            Tramos = vigente.TramosOrdenados().Select(t => new TramoRotacion
            {
                Orden = t.Orden, Tipo = t.Tipo, TurnoId = t.TurnoId, Dias = t.Dias, CreadoPor = usuario
            }).ToList()
        };
        await ReemplazarDesdeAsync(existentes, nueva, usuario, cancelacion, revisar)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OpcionDto>> PlantasAsync(CancellationToken cancelacion = default)
    {
        var plantas = await alcance.PlantasVisiblesAsync(cancelacion).ConfigureAwait(false);
        var consulta = contexto.Plantas.AsNoTracking().Where(p => p.Activo);
        if (plantas is not null)
        {
            consulta = consulta.Where(p => plantas.Contains(p.Id));
        }

        return await consulta
            .OrderBy(p => p.Empresa!.RazonSocial).ThenBy(p => p.Nombre)
            .Select(p => new OpcionDto(p.Id, p.Empresa!.RazonSocial + " · " + p.Nombre))
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);
    }

    private async Task<IQueryable<Cuadrilla>> CuadrillasVisiblesAsync(CancellationToken cancelacion)
    {
        var plantas = await alcance.PlantasVisiblesAsync(cancelacion).ConfigureAwait(false);
        return plantas is null
            ? contexto.Cuadrillas
            : contexto.Cuadrillas.Where(c => plantas.Contains(c.PlantaId));
    }

    private async Task<Cuadrilla> BuscarVisibleAsync(long id, CancellationToken cancelacion)
    {
        var consulta = await CuadrillasVisiblesAsync(cancelacion).ConfigureAwait(false);
        return await consulta.FirstOrDefaultAsync(c => c.Id == id, cancelacion).ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("la cuadrilla", id);
    }

    // ------------------------------------------------------------------

    /// <summary>
    /// Reemplaza la vigencia efectiva en la fecha inicial y conserva programaciones posteriores.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Si la programación anterior empezaba en la misma fecha, queda de baja lógica
    /// y conserva su historial.
    /// </para>
    /// <para>
    /// Se rechaza el reemplazo si su rango afectado intersecta un periodo cerrado.
    /// </para>
    /// </remarks>
    private async Task ReemplazarDesdeAsync(
        IReadOnlyList<ProgramacionCuadrilla> existentes,
        ProgramacionCuadrilla nueva,
        string usuario,
        CancellationToken cancelacion,
        Func<IReadOnlyList<ProgramacionCuadrilla>, ProgramacionCuadrilla, DateOnly?, Task>? revisar = null)
    {
        if (nueva.Modalidad == ModalidadProgramacionCuadrilla.Finita)
        {
            nueva.FechaFin ??= FechaDeSecuencia(
                nueva.FechaAncla.DayNumber + nueva.Tramos.Sum(t => (long)t.Dias) - 1);
        }

        var desde = nueva.FechaInicio;
        if (nueva.FechaFin < desde)
        {
            throw new ReglaNegocioException(
                "El fin de la secuencia quedaría antes de su inicio. Cambie la fecha o el desplazamiento.");
        }

        var anterior = existentes.FirstOrDefault(p => p.EstaVigenteEn(desde));
        GarantizarSinConflictos(existentes, anterior, desde, nueva.FechaFin);
        var finAfectado = nueva.FechaFin;
        if (anterior is not null)
        {
            var finAnterior = FinEfectivo(anterior);
            finAfectado = finAnterior is null || finAfectado is null
                ? null
                : finAnterior > finAfectado ? finAnterior : finAfectado;
        }

        await AfirmarPeriodosAbiertosAsync(desde, finAfectado, cancelacion, revisar is null).ConfigureAwait(false);
        if (revisar is not null)
        {
            await revisar(ProponerRotacion(existentes, anterior, nueva, null, usuario), nueva, finAfectado).ConfigureAwait(false);
            return;
        }
        if (anterior is not null)
        {
            AcortarAnterior(anterior, desde, usuario);
        }

        await contexto.ProgramacionesCuadrilla.AddAsync(nueva, cancelacion).ConfigureAwait(false);
        await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);
    }

    private async Task AplicarTemporalAsync(
        IReadOnlyList<ProgramacionCuadrilla> existentes,
        ProgramacionCuadrilla? anterior,
        ProgramacionCuadrilla temporal,
        string usuario,
        CancellationToken cancelacion,
        Func<IReadOnlyList<ProgramacionCuadrilla>, ProgramacionCuadrilla, DateOnly?, Task>? revisar = null)
    {
        var desde = temporal.FechaInicio;
        var hasta = temporal.FechaFin!.Value;
        if (anterior is null || anterior.ResolverEn(desde).Estado is not
            (EstadoProgramacionDiaria.Trabajo or EstadoProgramacionDiaria.DescansoProgramado))
        {
            throw new ReglaNegocioException("El temporal debe comenzar en una programación habitual vigente.");
        }

        if (temporal.ErrorDeConfiguracion() is { } error)
        {
            throw new ReglaNegocioException(error);
        }

        var finAnterior = FinEfectivo(anterior);
        ProgramacionCuadrilla? retorno = null;
        temporal.ProgramacionOrigenId = anterior.Id;
        if (hasta < DateOnly.MaxValue && (finAnterior is null || hasta < finAnterior))
        {
            retorno = new ProgramacionCuadrilla
            {
                CuadrillaId = anterior.CuadrillaId,
                TipoVigencia = TipoVigenciaProgramacionCuadrilla.Retorno,
                ProgramacionOrigen = temporal,
                Modalidad = anterior.Modalidad,
                FechaInicio = hasta.AddDays(1),
                FechaFin = finAnterior,
                FechaAncla = anterior.FechaAncla,
                CreadoPor = usuario,
                Tramos = anterior.Tramos.Select(t => new TramoRotacion
                {
                    Orden = t.Orden, Tipo = t.Tipo, TurnoId = t.TurnoId, Dias = t.Dias,
                    Activo = t.Activo, CreadoPor = usuario
                }).ToList()
            };
        }

        await AfirmarPeriodosAbiertosAsync(desde, retorno is null ? hasta : retorno.FechaFin, cancelacion, revisar is null)
            .ConfigureAwait(false);
        if (revisar is not null)
        {
            await revisar(ProponerRotacion(existentes, anterior, temporal, retorno, usuario), temporal, hasta).ConfigureAwait(false);
            return;
        }
        AcortarAnterior(anterior, desde, usuario);
        await contexto.ProgramacionesCuadrilla.AddAsync(retorno ?? temporal, cancelacion).ConfigureAwait(false);
        await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);
    }

    private static void GarantizarSinConflictos(
        IReadOnlyList<ProgramacionCuadrilla> existentes,
        ProgramacionCuadrilla? anterior,
        DateOnly desde,
        DateOnly? hasta)
    {
        if (anterior?.TipoVigencia == TipoVigenciaProgramacionCuadrilla.Temporal
            || existentes.Any(p => p != anterior && p.FechaInicio >= desde
                && (hasta is null || p.FechaInicio <= hasta)))
        {
            throw new ReglaNegocioException(
                "El cambio coincide con una programación temporal o futura. No se reemplazó ninguna vigencia.");
        }
    }

    private static DateOnly? FinEfectivo(ProgramacionCuadrilla programacion)
    {
        if (programacion.Modalidad == ModalidadProgramacionCuadrilla.Finita && programacion.FechaFin is null)
        {
            var fin = (long)programacion.FechaAncla.DayNumber + programacion.DiasDelCiclo - 1;
            return FechaDeSecuencia(Math.Min(DateOnly.MaxValue.DayNumber, fin));
        }

        return programacion.FechaFin;
    }

    private static void AcortarAnterior(ProgramacionCuadrilla anterior, DateOnly desde, string usuario)
    {
        if (anterior.FechaInicio == desde)
        {
            anterior.Activo = false;
        }
        else
        {
            if (anterior.ErrorDeConfiguracion() is not null)
            {
                throw new ReglaNegocioException("La programación anterior es inválida. Revise el historial antes de acortarla.");
            }

            var hasta = desde.AddDays(-1);
            if (FinEfectivo(anterior) is { } fin && fin < hasta)
            {
                hasta = fin;
            }

            if (hasta < anterior.FechaInicio)
            {
                throw new ReglaNegocioException("El reemplazo dejaría una vigencia anterior invertida. Revise el historial.");
            }

            anterior.FechaFin = hasta;
        }

        anterior.ModificadoPor = usuario;
    }

    private static DateOnly FechaDeSecuencia(long dia) =>
        dia >= DateOnly.MinValue.DayNumber && dia <= DateOnly.MaxValue.DayNumber
            ? DateOnly.FromDayNumber((int)dia)
            : throw new ReglaNegocioException("La secuencia excede el rango de fechas admitido.");

    private async Task<List<ProgramacionCuadrilla>> CargarVigenciasParaEscrituraAsync(
        long cuadrillaId,
        CancellationToken cancelacion)
    {
        var existentes = await contexto.ProgramacionesCuadrilla
            .Include(p => p.Tramos)
            .Where(p => p.CuadrillaId == cuadrillaId && p.Activo)
            .OrderBy(p => p.FechaInicio)
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);

        ProgramacionCuadrilla? anterior = null;
        foreach (var vigente in existentes)
        {
            if (vigente.FechaFin < vigente.FechaInicio
                || (anterior is not null && (anterior.FechaFin is null || anterior.FechaFin >= vigente.FechaInicio)))
            {
                throw new ReglaNegocioException(
                    "La cuadrilla tiene vigencias inválidas o solapadas. Revise el historial antes de reprogramar.");
            }

            anterior = vigente;
        }

        return existentes;
    }

    private async Task AfirmarPeriodosAbiertosAsync(DateOnly desde, DateOnly? hasta, CancellationToken cancelacion, bool afirmar = true)
    {
        var periodos = await contexto.Periodos
            .Where(p => p.Activo && p.FechaFin >= desde && (hasta == null || p.FechaInicio <= hasta))
            .OrderBy(p => p.FechaInicio)
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);

        var cerrados = periodos.Where(p => !p.EstaAbierto).ToList();
        if (cerrados.Count == 0)
        {
            foreach (var periodo in periodos.Where(_ => afirmar))
            {
                contexto.AfirmarAbierto(periodo);
            }

            return;
        }

        var cuales = cerrados.Count == 1
            ? $"del periodo {cerrados[0].Codigo}, que está cerrado y no admite cambios"
            : $"de los periodos {string.Join(", ", cerrados.Select(p => p.Codigo))}, que están " +
              "cerrados y no admiten cambios";

        throw new ReglaNegocioException(
            $"El cambio de programación alcanzaría días {cuales}. Elija una fecha posterior al " +
            $"{cerrados[^1].FechaFin:dd/MM/yyyy}, o reabra el periodo indicando el motivo.");
    }

    private Task<bool> EscribirAsync(Func<Task> operacion, CancellationToken cancelacion) =>
        EscribirAsync(async () =>
        {
            await operacion().ConfigureAwait(false);
            return true;
        }, cancelacion);

    private Task<T> EscribirAsync<T>(Func<Task<T>> operacion, CancellationToken cancelacion) =>
        contexto.EjecutarEscrituraSqliteAsync(operacion, "modificaba la cuadrilla", cancelacion);

    /// <summary>
    /// Nadie sigue rotando con esta cuadrilla. Es la condición para darla de baja, venga la
    /// baja del botón del listado o de la casilla del formulario de edición.
    /// </summary>
    private async Task GarantizarSinIntegrantesVigentesAsync(long id, CancellationToken cancelacion)
    {
        var hoy = DateOnly.FromDateTime(DateTime.Today);
        var integrantes = await contexto.AsignacionesTurno
            .CountAsync(a => a.CuadrillaId == id && (a.FechaFin == null || a.FechaFin >= hoy), cancelacion)
            .ConfigureAwait(false);

        if (integrantes > 0)
        {
            throw new ReglaNegocioException(
                $"No se puede dar de baja la cuadrilla: tiene {integrantes} integrante(s) vigente(s). " +
                "Páselos a otra cuadrilla o a un turno fijo primero.");
        }
    }

    private async Task<Cuadrilla> CuadrillaActivaAsync(long id, CancellationToken cancelacion)
    {
        var cuadrilla = await BuscarVisibleAsync(id, cancelacion).ConfigureAwait(false);

        return cuadrilla.Activo
            ? cuadrilla
            : throw new ReglaNegocioException("La cuadrilla está dada de baja: reactívela antes de programarla.");
    }

    /// <summary>Programaciones activas de esas cuadrillas, con sus tramos y turnos.</summary>
    private async Task<Dictionary<long, List<ProgramacionCuadrilla>>> ProgramacionesActivasAsync(
        List<long> cuadrillaIds,
        CancellationToken cancelacion)
    {
        var programaciones = await contexto.ProgramacionesCuadrilla
            .AsNoTracking()
            .Include(p => p.Tramos)
            .ThenInclude(t => t.Turno)
            .Where(p => p.Activo && cuadrillaIds.Contains(p.CuadrillaId))
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);

        return programaciones
            .GroupBy(p => p.CuadrillaId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.FechaInicio).ToList());
    }

    /// <summary>
    /// Las próximas rotaciones, recorriendo los días y resolviendo en cada uno la
    /// programación que rige: así aparece también la que empieza una programación nueva.
    /// </summary>
    private static List<CambioProgramadoDto> ProximosCambios(List<ProgramacionCuadrilla> programaciones, DateOnly fecha)
    {
        var cambios = new List<CambioProgramadoDto>(CantidadProximosCambios);
        TramoRotacion? anterior = Tramo(programaciones, fecha);

        var fin = Math.Min(DateOnly.MaxValue.DayNumber, fecha.DayNumber + HorizonteProximosCambios);
        for (var dia = fecha.DayNumber + 1; dia <= fin && cambios.Count < CantidadProximosCambios; dia++)
        {
            var fechaCambio = DateOnly.FromDayNumber(dia);
            var tramo = Tramo(programaciones, fechaCambio);

            if (tramo is not null
                && (tramo.Tipo != anterior?.Tipo || tramo.TurnoId != anterior?.TurnoId))
            {
                cambios.Add(tramo.Tipo == TipoTramoRotacion.Descanso
                    ? new CambioProgramadoDto(fechaCambio, "DESCANSO", "DESCANSO PROGRAMADO")
                    : new CambioProgramadoDto(
                        fechaCambio,
                        tramo.Turno?.Codigo ?? "?",
                        tramo.Turno?.Nombre ?? "?"));
            }

            anterior = tramo;
        }

        return cambios;

        static TramoRotacion? Tramo(List<ProgramacionCuadrilla> programaciones, DateOnly dia)
        {
            var programacion = programaciones.FirstOrDefault(p => p.EstaVigenteEn(dia));
            if (programacion is null)
            {
                return null;
            }

            var resultado = programacion.ResolverEn(dia);
            return resultado.Estado is EstadoProgramacionDiaria.Trabajo
                or EstadoProgramacionDiaria.DescansoProgramado
                ? programacion.TramosOrdenados().FirstOrDefault(t => t.Id == resultado.TramoId)
                : null;
        }
    }

    private static string DescribirTurno(TramoRotacion tramo) =>
        tramo.Tipo == TipoTramoRotacion.Descanso
            ? "DESCANSO PROGRAMADO"
            : tramo.Turno is { } turno ? $"{turno.Codigo} - {turno.Nombre}" : "?";

    private static string DescribirResultado(ProgramacionCuadrilla programacion, DateOnly fecha)
    {
        var resultado = programacion.ResolverEn(fecha);
        if (resultado.Estado == EstadoProgramacionDiaria.DescansoProgramado)
        {
            return "DESCANSO PROGRAMADO";
        }

        if (resultado.Estado != EstadoProgramacionDiaria.Trabajo)
        {
            return resultado.Estado == EstadoProgramacionDiaria.ErrorConfiguracion
                ? "ERROR DE CONFIGURACIÓN"
                : "SIN PROGRAMACIÓN";
        }

        var tramo = programacion.TramosOrdenados().First(t => t.Id == resultado.TramoId);
        return DescribirTurno(tramo);
    }

    private static ProgramacionCuadrillaDto ADto(ProgramacionCuadrilla programacion) =>
        new(
            programacion.Id,
            programacion.FechaInicio,
            programacion.FechaFin,
            programacion.FechaAncla,
            programacion.Activo,
            [.. programacion.TramosOrdenados().Select(t => new TramoRotacionDto(
                t.Orden,
                t.Tipo,
                t.TurnoId,
                t.Turno?.Codigo,
                t.Turno?.Nombre,
                t.Dias))],
            programacion.ModificadoPor ?? programacion.CreadoPor,
            programacion.ModificadoEn ?? programacion.CreadoEn)
        {
            Modalidad = programacion.Modalidad,
            TipoVigencia = programacion.TipoVigencia,
            ProgramacionOrigenId = programacion.ProgramacionOrigenId
        };
}
