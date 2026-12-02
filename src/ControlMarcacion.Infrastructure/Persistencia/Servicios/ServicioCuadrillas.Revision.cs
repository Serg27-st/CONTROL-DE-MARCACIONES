using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia.Consultas;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Infrastructure.Persistencia.Servicios;

internal sealed partial class ServicioCuadrillas
{
    private const int DiasMuestra = 14;
    private const int PersonasMuestra = 20;

    public Task<T> ConfirmarFlujoAsync<T>(Func<Task<T>> confirmar, CancellationToken cancelacion = default) =>
        EscribirAsync(confirmar, cancelacion);

    public Task<RevisionCuadrillaDto> RevisarDesplazamientoAsync(CorrerRotacionRequest solicitud,
        CancellationToken cancelacion = default) =>
        ResolvedorProgramacionEfectiva.EnLecturaAsync(contexto, async () =>
        {
            var cuadrilla = await CuadrillaActivaAsync(solicitud.CuadrillaId, cancelacion).ConfigureAwait(false);
            RevisionCuadrillaDto? revision = null;
            await CorrerRotacionInternoAsync(solicitud, "", async (propuestas, nueva, alcanceFin) =>
            {
                revision = await ConstruirRevisionRotacionAsync(cuadrilla, propuestas, nueva, alcanceFin, [], cancelacion)
                    .ConfigureAwait(false);
            }, cancelacion).ConfigureAwait(false);
            return revision!;
        }, cancelacion);

    public Task<RevisionCuadrillaDto> RevisarRotacionAsync(ProgramarCuadrillaRequest solicitud, bool sustituir,
        GuardarCuadrillaRequest? datos, IReadOnlyList<long> integrantes, CancellationToken cancelacion = default) =>
        ResolvedorProgramacionEfectiva.EnLecturaAsync(contexto, async () =>
        {
            Cuadrilla cuadrilla;
            if (datos is not null)
            {
                var id = await GuardarDatosAsync(datos, "", true, cancelacion).ConfigureAwait(false);
                if (!datos.Activo || id != solicitud.CuadrillaId)
                {
                    throw new ReglaNegocioException("Seleccione una cuadrilla activa para programar la rotación.");
                }
                cuadrilla = new Cuadrilla { Id = id, PlantaId = datos.PlantaId, Nombre = datos.Nombre, Codigo = datos.Codigo };
            }
            else
            {
                cuadrilla = await CuadrillaActivaAsync(solicitud.CuadrillaId, cancelacion).ConfigureAwait(false);
            }
            if (sustituir && solicitud.TipoVigencia != TipoVigenciaProgramacionCuadrilla.Temporal)
            {
                throw new ReglaNegocioException("Solo se pueden sustituir intervalos temporales.");
            }

            RevisionCuadrillaDto? revision = null;
            await ProgramarInternoAsync(solicitud, sustituir, "", async (propuestas, nueva, alcanceFin) =>
            {
                revision = await ConstruirRevisionRotacionAsync(
                    cuadrilla, propuestas, nueva, alcanceFin, integrantes, cancelacion).ConfigureAwait(false);
            }, cuadrilla, cancelacion).ConfigureAwait(false);
            return revision!;
        }, cancelacion);

    public Task<RevisionCuadrillaDto> RevisarTrasladoAsync(TrasladarTemporalmenteCuadrillaRequest solicitud,
        CancellationToken cancelacion = default) =>
        ResolvedorProgramacionEfectiva.EnLecturaAsync(contexto, async () =>
        {
            RevisionCuadrillaDto? revision = null;
            await TrasladarTemporalmenteEnTransaccionAsync(solicitud with { AutorizaTraslado = true }, "revisión",
                cancelacion, async (lote, destino, impactos, retorno) =>
                {
                    var id = solicitud.TrabajadorId;
                    var personas = await PersonasAsync([id], cancelacion).ConfigureAwait(false);
                    var persona = personas.Single();
                    var fin = FinDeMuestra(solicitud.Desde, solicitud.Hasta);
                    var jornadas = Fechas(solicitud.Desde, fin).Select(fecha => DescribirJornada(
                        lote.ResolverConExcepciones(id, fecha, lote.Excepciones(id), basePropuesta: destino),
                        persona, Describir(lote.Resolver(id, fecha)))).ToList();
                    if (retorno is { } fechaRetorno)
                    {
                        jornadas.Add(DescribirJornada(lote.Resolver(id, fechaRetorno), persona));
                    }
                    var fechasAfectadas = impactos.Select(i => i.Fecha).ToList();
                    var tareos = await TareosDePlanta(destino.Cuadrilla!.PlantaId)
                        .CountAsync(t => t.TrabajadorId == id && fechasAfectadas.Contains(t.Fecha), cancelacion).ConfigureAwait(false);
                    var huella = ContextoProgramacionTareo.Huella(new { personas, jornadas, impactos, retorno, tareos });
                    revision = new RevisionCuadrillaDto(solicitud.Desde, solicitud.Hasta, null, personas,
                        jornadas, tareos, fin < solicitud.Hasta, huella, retorno, impactos.Count);
                }).ConfigureAwait(false);
            return revision!;
        }, cancelacion);

    public Task<RevisionCuadrillaDto> RevisarIntegrantesAsync(long id, DateOnly desde, IReadOnlyList<long> integrantes,
        CancellationToken cancelacion = default) =>
        ResolvedorProgramacionEfectiva.EnLecturaAsync(contexto, async () =>
        {
            var cuadrilla = await CuadrillaActivaAsync(id, cancelacion).ConfigureAwait(false);
            if (integrantes.Count == 0)
            {
                throw new ReglaNegocioException("Marque al menos un trabajador para sumar a la cuadrilla.");
            }
            var ciclos = (await ProgramacionesActivasAsync([id], cancelacion).ConfigureAwait(false)).GetValueOrDefault(id, []);
            return await ConstruirRevisionRotacionAsync(cuadrilla, ciclos,
                new ProgramacionCuadrilla { FechaInicio = desde, FechaAncla = ciclos.FirstOrDefault(p => p.EstaVigenteEn(desde))?.FechaAncla ?? desde },
                null, integrantes, cancelacion, soloSeleccion: true).ConfigureAwait(false);
        }, cancelacion);

    public Task<IReadOnlyList<JornadaCuadrillaDto>> CalendarioAsync(long id, DateOnly fecha, CancellationToken cancelacion = default) =>
        ResolvedorProgramacionEfectiva.EnLecturaAsync<IReadOnlyList<JornadaCuadrillaDto>>(contexto, async () =>
        {
            var cuadrilla = await BuscarVisibleAsync(id, cancelacion).ConfigureAwait(false);
            var ciclos = (await ProgramacionesActivasAsync([id], cancelacion).ConfigureAwait(false)).GetValueOrDefault(id, []);
            var ids = await contexto.AsignacionesTurno.AsNoTracking()
                .Where(a => a.CuadrillaId == id && a.FechaInicio <= fecha && (a.FechaFin == null || a.FechaFin >= fecha))
                .Select(a => a.TrabajadorId).Distinct().ToListAsync(cancelacion).ConfigureAwait(false);
            var lote = await new ResolvedorProgramacionEfectiva(contexto).CargarAsync(ids, fecha, fecha, cancelacion)
                .ConfigureAwait(false);
            var jornadas = Fechas(fecha, FinDeMuestra(fecha, null)).Select(dia => JornadaColectiva(ciclos, dia)).ToList();
            var personas = await PersonasAsync(ids, cancelacion).ConfigureAwait(false);
            foreach (var persona in personas)
            {
                var efectiva = lote.Resolver(persona.Id, fecha, cuadrilla.PlantaId);
                if (efectiva.AsignacionBase?.CuadrillaId == id)
                {
                    jornadas.Add(DescribirJornada(efectiva, persona));
                }
            }
            return jornadas;
        }, cancelacion);

    public Task<IReadOnlyList<EventoCuadrillaDto>> MovimientosAsync(long id, CancellationToken cancelacion = default) =>
        ResolvedorProgramacionEfectiva.EnLecturaAsync<IReadOnlyList<EventoCuadrillaDto>>(contexto, async () =>
        {
            var grupo = await BuscarVisibleAsync(id, cancelacion).ConfigureAwait(false);
            var movimientos = await contexto.TrasladosTemporalesCuadrilla.AsNoTracking()
                .Where(t => t.PlantaId == grupo.PlantaId && (t.CuadrillaOrigenId == id || t.CuadrillaDestinoId == id))
                .Select(t => new EventoCuadrillaDto(t.Desde, t.Hasta, "Traslado temporal",
                    contexto.Trabajadores.Where(p => p.Id == t.TrabajadorId)
                        .Select(p => p.ApellidoPaterno + " " + p.ApellidoMaterno + ", " + p.Nombres).First() + " · " +
                    contexto.Cuadrillas.Where(c => c.Id == t.CuadrillaOrigenId && c.PlantaId == grupo.PlantaId)
                        .Select(c => c.Nombre).FirstOrDefault() + " → " +
                    contexto.Cuadrillas.Where(c => c.Id == t.CuadrillaDestinoId && c.PlantaId == grupo.PlantaId)
                        .Select(c => c.Nombre).FirstOrDefault() + " · " + t.Motivo,
                    t.AutorizadoPorUsuario, t.AutorizadoEn)).ToListAsync(cancelacion).ConfigureAwait(false);
            var sustituciones = await contexto.SustitucionesTemporalesCuadrilla.AsNoTracking().Where(s => s.CuadrillaId == id)
                .Select(s => new EventoCuadrillaDto(s.Desde, s.Hasta, "Sustitución parcial",
                    "Reemplazo autorizado de programación temporal", s.CreadoPor, s.CreadoEn))
                .ToListAsync(cancelacion).ConfigureAwait(false);
            return movimientos.Concat(sustituciones).OrderByDescending(m => m.RegistradoEn).ToList();
        }, cancelacion);

    private async Task<RevisionCuadrillaDto> ConstruirRevisionRotacionAsync(Cuadrilla cuadrilla,
        IReadOnlyList<ProgramacionCuadrilla> propuestas, ProgramacionCuadrilla nueva, DateOnly? alcanceFin,
        IReadOnlyList<long> seleccion, CancellationToken cancelacion, bool soloSeleccion = false)
    {
        var desde = nueva.FechaInicio;
        var hasta = nueva.FechaFin;
        var fin = FinDeMuestra(desde, alcanceFin);
        List<long> ids = soloSeleccion ? [] : await contexto.AsignacionesTurno.AsNoTracking()
            .Where(a => a.CuadrillaId == cuadrilla.Id && (a.FechaFin == null || a.FechaFin >= desde))
            .Where(a => alcanceFin == null || a.FechaInicio <= alcanceFin)
            .Select(a => a.TrabajadorId).Distinct().ToListAsync(cancelacion).ConfigureAwait(false);
        var candidatos = ids.Concat(seleccion).Distinct().ToList();
        var historias = await new ConsultaContextoLaboral(contexto).CargarRangoAsync(desde, alcanceFin ?? DateOnly.MaxValue,
            candidatos, cancelacion).ConfigureAwait(false);
        var seleccionados = seleccion.ToHashSet();
        if (seleccionados.Count > 0)
        {
            var visibles = await alcance.PlantasVisiblesAsync(cancelacion).ConfigureAwait(false);
            if (visibles is not null && await contexto.AsignacionesTurno.AsNoTracking().AnyAsync(a =>
                seleccionados.Contains(a.TrabajadorId) && a.Cuadrilla != null && !visibles.Contains(a.Cuadrilla.PlantaId)
                && a.FechaInicio <= desde && (a.FechaFin == null || a.FechaFin >= desde), cancelacion).ConfigureAwait(false))
            {
                throw new RecursoNoEncontradoException("la cuadrilla", cuadrilla.Id);
            }
        }
        if (seleccionados.Any(id => !historias.TryGetValue(id, out var h)
            || h.Resolver(desde).ObtenerOError()?.PlantaId != cuadrilla.PlantaId))
        {
            if (soloSeleccion)
            {
                throw new RecursoNoEncontradoException("la cuadrilla", cuadrilla.Id);
            }
            throw new ReglaNegocioException("Algún trabajador seleccionado ya no está disponible en la planta y fecha indicadas.");
        }
        var autorizados = candidatos.Where(id => historias.TryGetValue(id, out var h) && h.Periodos.Any(p => p.Plantas.Any(a =>
            a.PlantaId == cuadrilla.PlantaId && RangoTemporal.SeSolapan(a.FechaInicio, a.FechaFin, desde, alcanceFin)))).ToList();
        var personas = await PersonasAsync(autorizados, cancelacion).ConfigureAwait(false);
        var muestra = personas.Take(PersonasMuestra).Select(p => p.Id).ToList();
        var lote = await new ResolvedorProgramacionEfectiva(contexto)
            .CargarAsync(muestra, desde, fin, cancelacion).ConfigureAwait(false);
        var propuesta = lote.ConCiclo(cuadrilla.Id, propuestas);
        var turnos = lote.Catalogo.Turnos;
        List<ProgramacionCuadrilla> vigentes = cuadrilla.Id == 0 ? []
            : (await ProgramacionesActivasAsync([cuadrilla.Id], cancelacion).ConfigureAwait(false)).GetValueOrDefault(cuadrilla.Id, []);
        var jornadas = new List<JornadaCuadrillaDto>();
        var comparaciones = new List<string>();
        foreach (var fecha in Fechas(desde, fin))
        {
            jornadas.Add(JornadaColectiva(propuestas, fecha, turnos) with
            {
                Antes = JornadaColectiva(vigentes, fecha, turnos).Turno
            });
            foreach (var persona in personas.Take(PersonasMuestra))
            {
                var antes = lote.Resolver(persona.Id, fecha, cuadrilla.PlantaId);
                if (antes.PlantaId != cuadrilla.PlantaId || antes.PeriodoLaboralId is null
                    || (antes.AsignacionBase?.CuadrillaId != cuadrilla.Id && !seleccionados.Contains(persona.Id)))
                {
                    continue;
                }
                var simulada = seleccionados.Contains(persona.Id)
                    && antes.PeriodoLaboralId == historias[persona.Id].Resolver(desde).ObtenerOError()?.PeriodoLaboralId
                    && (antes.AsignacionBase is null || antes.AsignacionBase.Desde <= desde) ? new AsignacionTurno
                {
                    FechaInicio = desde, Cuadrilla = cuadrilla, CuadrillaId = cuadrilla.Id
                } : null;
                var despues = propuesta.ResolverConExcepciones(persona.Id, fecha, propuesta.Excepciones(persona.Id),
                    cuadrilla.PlantaId, simulada);
                jornadas.Add(DescribirJornada(despues, persona, Describir(antes)));
                comparaciones.Add(ContextoProgramacionTareo.Huella(new
                {
                    antes.AsignacionBase, antes.ExcepcionId, antes.VersionTurnoId,
                    Actual = ContextoJornadaTareo.Capturar(antes).Firma,
                    Propuesta = ContextoJornadaTareo.Capturar(despues).Firma
                }));
            }
        }
        var primeraPosible = ProteccionExcepcionesTurno.Desplazar(desde, -1);
        var ultimaPosible = alcanceFin is { } finAlcance ? ProteccionExcepcionesTurno.Desplazar(finAlcance, 1) : (DateOnly?)null;
        var tareos = await TareosDePlanta(cuadrilla.PlantaId).CountAsync(t => autorizados.Contains(t.TrabajadorId)
            && t.Fecha >= primeraPosible && (ultimaPosible == null || t.Fecha <= ultimaPosible), cancelacion).ConfigureAwait(false);
        var vigencias = await contexto.ProgramacionesCuadrilla.AsNoTracking().Where(p => p.CuadrillaId == cuadrilla.Id && p.Activo)
            .OrderBy(p => p.Id).Select(p => new { p.Id, p.FechaInicio, p.FechaFin, p.FechaAncla, p.ModificadoEn })
            .ToListAsync(cancelacion).ConfigureAwait(false);
        var huella = ContextoProgramacionTareo.Huella(new
        {
            personas, jornadas, comparaciones, tareos, vigencias,
            ciclos = propuestas.Select(p => new { p.Id, p.FechaInicio, p.FechaFin, p.FechaAncla, p.TipoVigencia, p.Modalidad,
                tramos = p.Tramos.Select(t => new { t.Id, t.Tipo, t.Orden, t.TurnoId, t.Dias }) })
        });
        var retorno = nueva.TipoVigencia == TipoVigenciaProgramacionCuadrilla.Temporal
            ? propuestas.FirstOrDefault(p => p.Id == 0 && p.TipoVigencia == TipoVigenciaProgramacionCuadrilla.Retorno)
            : null;
        return new RevisionCuadrillaDto(desde, hasta, nueva.FechaAncla, personas, jornadas,
            tareos, alcanceFin == null || fin < alcanceFin || personas.Count > PersonasMuestra, huella, retorno?.FechaInicio);
    }

    private IQueryable<Domain.Asistencia.TareoDiario> TareosDePlanta(long plantaId) =>
        new ConsultaContextoLaboral(contexto).AplicarAlcancePlantas(contexto.TareosDiarios.AsNoTracking(), [plantaId]);

    private Task<List<PersonaRevisionCuadrillaDto>> PersonasAsync(IReadOnlyCollection<long> ids, CancellationToken cancelacion) =>
        contexto.Trabajadores.AsNoTracking().Where(t => ids.Contains(t.Id))
            .OrderBy(t => t.ApellidoPaterno).ThenBy(t => t.ApellidoMaterno).ThenBy(t => t.Nombres).ThenBy(t => t.Id)
            .Select(t => new PersonaRevisionCuadrillaDto(t.Id,
                t.ApellidoPaterno + " " + t.ApellidoMaterno + ", " + t.Nombres, t.NumeroDocumento))
            .ToListAsync(cancelacion);

    private static List<ProgramacionCuadrilla> ProponerRotacion(IReadOnlyList<ProgramacionCuadrilla> existentes,
        ProgramacionCuadrilla? anterior, ProgramacionCuadrilla nueva, ProgramacionCuadrilla? retorno, string usuario)
    {
        var resultado = existentes.Where(p => p != anterior).Append(nueva).ToList();
        if (anterior is not null && anterior.FechaInicio < nueva.FechaInicio)
        {
            var prefijo = CopiarIntervalo(anterior, anterior.FechaInicio, anterior.FechaFin, usuario);
            prefijo.Id = anterior.Id;
            AcortarAnterior(prefijo, nueva.FechaInicio, usuario);
            resultado.Add(prefijo);
        }
        if (retorno is not null)
        {
            resultado.Add(retorno);
        }
        return resultado.OrderBy(p => p.FechaInicio).ToList();
    }

    private static JornadaCuadrillaDto JornadaColectiva(IReadOnlyList<ProgramacionCuadrilla> ciclos, DateOnly fecha,
        IReadOnlyDictionary<long, Turno>? turnos = null)
    {
        var vigentes = ciclos.Where(p => p.EstaVigenteEn(fecha)).Take(2).ToList();
        if (vigentes.Count > 1)
        {
            return new(fecha, "Conflicto de configuración", "Existen programaciones colectivas superpuestas.");
        }
        var ciclo = vigentes.SingleOrDefault();
        var turnoId = ciclo?.ResolverEn(fecha).TurnoId;
        var turno = turnoId is { } id ? turnos?.GetValueOrDefault(id) : null;
        return new(fecha, turno?.Codigo ?? (ciclo is null ? "Sin programación" : DescribirResultado(ciclo, fecha)),
            ciclo is null ? null : $"{ciclo.TipoVigencia} · desde {ciclo.FechaInicio:dd/MM/yyyy}");
    }

    private static JornadaCuadrillaDto DescribirJornada(ProgramacionEfectiva efectiva,
        PersonaRevisionCuadrillaDto persona, string? antes = null) =>
        new(efectiva.FechaJornada, Describir(efectiva), efectiva.Origen switch
        {
            OrigenProgramacionEfectiva.Excepcion => "Excepción individual",
            OrigenProgramacionEfectiva.TurnoFijo => "Turno fijo",
            OrigenProgramacionEfectiva.Cuadrilla => $"{efectiva.CodigoCuadrilla} · {efectiva.TipoVigenciaCuadrilla}",
            _ => efectiva.Diagnostico
        }, persona.Id, persona.Nombre, antes);

    private static string Describir(ProgramacionEfectiva efectiva) => efectiva.EsDescanso ? "Descanso"
        : efectiva.Turno is { } turno ? $"{turno.Codigo} · {turno.HoraInicio:HH:mm}–{turno.HoraFin:HH:mm}"
        : efectiva.Estado == EstadoProgramacionDiaria.ErrorConfiguracion ? "Conflicto de configuración" : "Sin programación";

    private static DateOnly FinDeMuestra(DateOnly desde, DateOnly? hasta) =>
        DateOnly.FromDayNumber(Math.Min(hasta?.DayNumber ?? DateOnly.MaxValue.DayNumber,
            Math.Min(DateOnly.MaxValue.DayNumber, desde.DayNumber + DiasMuestra - 1)));

    private static IEnumerable<DateOnly> Fechas(DateOnly desde, DateOnly hasta) =>
        Enumerable.Range(desde.DayNumber, hasta.DayNumber - desde.DayNumber + 1).Select(DateOnly.FromDayNumber);
}
