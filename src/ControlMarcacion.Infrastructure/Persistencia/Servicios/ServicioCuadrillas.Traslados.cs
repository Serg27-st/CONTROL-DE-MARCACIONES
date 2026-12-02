using System.Text.Json;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia.Consultas;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Infrastructure.Persistencia.Servicios;

internal sealed partial class ServicioCuadrillas
{
    public Task<ResultadoTrasladoTemporalCuadrilla> TrasladarTemporalmenteAsync(
        TrasladarTemporalmenteCuadrillaRequest solicitud, string usuario, CancellationToken cancelacion = default) =>
        contexto.EjecutarEscrituraSqliteAsync(
            () => TrasladarTemporalmenteEnTransaccionAsync(solicitud, usuario, cancelacion),
            "confirmaba el traslado temporal de cuadrilla", cancelacion);

    private async Task<ResultadoTrasladoTemporalCuadrilla> TrasladarTemporalmenteEnTransaccionAsync(
        TrasladarTemporalmenteCuadrillaRequest solicitud, string usuario, CancellationToken cancelacion,
        Func<LoteProgramacionEfectiva, AsignacionTurno, IReadOnlyList<ImpactoTrasladoTemporal>, DateOnly?, Task>? revisar = null)
    {
        ArgumentNullException.ThrowIfNull(solicitud);
        if (!solicitud.AutorizaTraslado || string.IsNullOrWhiteSpace(solicitud.Motivo) || string.IsNullOrWhiteSpace(usuario))
        {
            throw new ReglaNegocioException("Confirme el traslado temporal e indique el responsable y el motivo.");
        }

        var (id, origenId, destinoId, desde, hasta, _, motivo) = solicitud;
        if (hasta < desde || hasta == DateOnly.MaxValue || origenId == destinoId)
        {
            throw new ReglaNegocioException("Indique cuadrillas distintas y un intervalo válido con fecha de retorno representable.");
        }

        var origen = await CuadrillaActivaAsync(origenId, cancelacion).ConfigureAwait(false);
        var destino = await CuadrillaActivaAsync(destinoId, cancelacion).ConfigureAwait(false);
        if (origen.PlantaId != destino.PlantaId)
        {
            throw new ReglaNegocioException("Las cuadrillas deben pertenecer a la misma planta.");
        }

        var lote = await new ResolvedorProgramacionEfectiva(contexto)
            .CargarAsync([id], ProteccionExcepcionesTurno.Desplazar(desde, -2),
                ProteccionExcepcionesTurno.Desplazar(hasta, 2), cancelacion, [destinoId]).ConfigureAwait(false);
        var primero = lote.Resolver(id, desde, origen.PlantaId);
        if (primero.PeriodoLaboralId is not { } vinculo)
        {
            throw new RecursoNoEncontradoException("el trabajador con vínculo en la planta", id);
        }

        if (await contexto.TrasladosTemporalesCuadrilla.AsNoTracking().AnyAsync(
                t => t.TrabajadorId == id && t.Desde <= hasta && t.Hasta >= desde, cancelacion).ConfigureAwait(false))
        {
            throw new ReglaNegocioException("La vigencia se cruza con otro traslado temporal.");
        }

        var asignaciones = await contexto.AsignacionesTurno.Where(a => a.TrabajadorId == id)
            .ToListAsync(cancelacion).ConfigureAwait(false);
        ValidadorVigencias.GarantizarLineaDeTiempoSana(asignaciones, "turno");
        var fuente = asignaciones.SingleOrDefault(a => a.EstaVigenteEn(desde));
        if (fuente is null || fuente.CuadrillaId != origenId || !fuente.EstaVigenteEn(hasta))
        {
            throw new ReglaNegocioException("El intervalo debe estar cubierto por una sola membresía en la cuadrilla de origen.");
        }

        var inicioOrigen = fuente.FechaInicio;
        var finOrigen = fuente.FechaFin;
        var retornoDesde = hasta.AddDays(1);
        var trasladada = new AsignacionTurno
        {
            TrabajadorId = id, CuadrillaId = destinoId, Cuadrilla = destino,
            FechaInicio = desde, FechaFin = hasta, CreadoPor = usuario
        };
        var retorno = fuente.EstaVigenteEn(retornoDesde) ? new AsignacionTurno
        {
            TrabajadorId = id, CuadrillaId = origenId, FechaInicio = retornoDesde, FechaFin = finOrigen, CreadoPor = usuario
        } : null;
        if (retorno is not null)
        {
            await ValidarRetornoAsync(retorno, vinculo, origen.PlantaId, cancelacion).ConfigureAwait(false);
        }

        var plantas = await alcance.PlantasVisiblesAsync(cancelacion).ConfigureAwait(false);
        var impactos = CompararTraslado(lote, trasladada, vinculo, plantas, cancelacion);
        var porFecha = impactos.Select(i => i.Fecha).ToHashSet();
        var bordeInicial = ProteccionExcepcionesTurno.Desplazar(desde, -1);
        var periodos = await contexto.Periodos
            .Where(p => p.Activo && p.FechaInicio <= retornoDesde && p.FechaFin >= bordeInicial)
            .ToListAsync(cancelacion).ConfigureAwait(false);
        foreach (var periodo in periodos.Where(p => (p.FechaInicio <= hasta && p.FechaFin >= desde)
                     || porFecha.Any(p.Contiene)))
        {
            if (revisar is null)
            {
                contexto.AfirmarAbierto(periodo);
            }
            else if (!periodo.EstaAbierto)
            {
                throw new PeriodoCerradoException(periodo.Codigo);
            }
        }

        if (revisar is not null)
        {
            await revisar(lote, trasladada, impactos, retorno?.FechaInicio).ConfigureAwait(false);
            return new ResultadoTrasladoTemporalCuadrilla(0, id, 0, null, []);
        }

        if (inicioOrigen < desde)
        {
            fuente.FechaFin = desde.AddDays(-1);
        }
        else
        {
            fuente.CuadrillaId = destinoId;
            fuente.FechaFin = hasta;
            trasladada = fuente;
        }
        fuente.ModificadoPor = usuario;
        // Libera primero la asignación abierta para insertar un eventual retorno abierto.
        await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);
        if (trasladada.Id == 0)
        {
            contexto.AsignacionesTurno.Add(trasladada);
        }
        if (retorno is not null)
        {
            contexto.AsignacionesTurno.Add(retorno);
        }
        await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);

        var movimiento = new TrasladoTemporalCuadrilla
        {
            TrabajadorId = id, PeriodoLaboralId = vinculo, PlantaId = origen.PlantaId,
            CuadrillaOrigenId = origenId, CuadrillaDestinoId = destinoId, Desde = desde, Hasta = hasta,
            InicioOrigen = inicioOrigen, FinOrigen = finOrigen, AsignacionOrigenId = fuente.Id,
            AsignacionDestinoId = trasladada.Id, AsignacionRetornoId = retorno?.Id,
            AutorizadoPorUsuario = usuario, AutorizadoEn = DateTime.Now, Motivo = motivo.Trim(), CreadoPor = usuario,
            ImpactoJson = JsonSerializer.Serialize(impactos)
        };
        contexto.TrasladosTemporalesCuadrilla.Add(movimiento);
        await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);
        return new ResultadoTrasladoTemporalCuadrilla(movimiento.Id, id, trasladada.Id, retorno?.Id,
            impactos.Select(i => new ImpactoTrasladoTemporalCuadrillaDto(i.Fecha, i.PorContinuidad)).ToList());
    }

    private async Task ValidarRetornoAsync(AsignacionTurno retorno, long vinculo, long planta, CancellationToken cancelacion)
    {
        const string error = "El retorno previsto no queda íntegramente dentro del vínculo y planta de la membresía original.";
        var fin = retorno.FechaFin ?? DateOnly.MaxValue;
        var historias = await new ConsultaContextoLaboral(contexto)
            .CargarRangoAsync(retorno.FechaInicio, fin, [retorno.TrabajadorId], cancelacion).ConfigureAwait(false);
        if (!historias.TryGetValue(retorno.TrabajadorId, out var historia) || historia.Periodos.Count != 1
            || historia.Periodos[0] is not { } laboral || laboral.PeriodoLaboralId != vinculo
            || !laboral.Contiene(retorno.FechaInicio) || !laboral.Contiene(fin))
        {
            throw new ReglaNegocioException(error);
        }

        var siguiente = retorno.FechaInicio.DayNumber;
        foreach (var tramo in laboral.Plantas.Where(p => RangoTemporal.SeSolapan(
                     p.FechaInicio, p.FechaFin, retorno.FechaInicio, fin)).OrderBy(p => p.FechaInicio))
        {
            var inicio = Math.Max(tramo.FechaInicio.DayNumber, retorno.FechaInicio.DayNumber);
            if (tramo.PlantaId != planta || inicio != siguiente)
            {
                throw new ReglaNegocioException(error);
            }
            siguiente = (tramo.FechaFin ?? DateOnly.MaxValue).DayNumber + 1;
        }
        if (siguiente <= fin.DayNumber)
        {
            throw new ReglaNegocioException(error);
        }
    }

    private static List<ImpactoTrasladoTemporal> CompararTraslado(LoteProgramacionEfectiva lote, AsignacionTurno destino,
        long vinculo, IReadOnlyCollection<long>? plantas, CancellationToken cancelacion)
    {
        var id = destino.TrabajadorId;
        var inicio = ProteccionExcepcionesTurno.Desplazar(destino.FechaInicio, -1);
        var fin = destino.FechaFin!.Value.AddDays(1);
        var impactos = new List<ImpactoTrasladoTemporal>();
        (ProgramacionEfectiva Antes, ProgramacionEfectiva Despues) Resolver(int dia)
        {
            if (dia < DateOnly.MinValue.DayNumber || dia > DateOnly.MaxValue.DayNumber)
            {
                var limite = new ProgramacionEfectiva(id, dia < inicio.DayNumber ? inicio : fin, 0);
                return (limite, limite);
            }

            var fecha = DateOnly.FromDayNumber(dia);
            var actual = lote.Resolver(id, fecha);
            if (!destino.EstaVigenteEn(fecha))
            {
                return (actual, actual);
            }

            // Se verifica la cobertura del destino incluso cuando una excepción la enmascara.
            var cobertura = lote.ResolverConExcepciones(id, fecha, [], basePropuesta: destino);
            if (actual.PeriodoLaboralId != vinculo || actual.PlantaId != destino.Cuadrilla!.PlantaId
                || actual.Estado == EstadoProgramacionDiaria.ErrorConfiguracion
                || cobertura.Estado is not (EstadoProgramacionDiaria.Trabajo or EstadoProgramacionDiaria.DescansoProgramado))
            {
                throw new ReglaNegocioException(
                    $"El {fecha:dd/MM/yyyy} queda fuera del vínculo o de la planta, o la programación no es válida y completa.");
            }

            var despues = lote.ResolverConExcepciones(id, fecha, lote.Excepciones(id), basePropuesta: destino);
            return (actual, despues);
        }

        var previo = Resolver(inicio.DayNumber - 1);
        var propio = Resolver(inicio.DayNumber);
        for (var dia = inicio.DayNumber; dia <= fin.DayNumber; dia++)
        {
            cancelacion.ThrowIfCancellationRequested();
            var siguiente = Resolver(dia + 1);
            var antes = ContextoProgramacionTareo.Capturar(propio.Antes, previo.Antes, siguiente.Antes);
            var despues = ContextoProgramacionTareo.Capturar(propio.Despues, previo.Despues, siguiente.Despues);
            var propioCambio = antes.CambioPropio(despues);
            if (propioCambio || antes.CambioVecino(despues))
            {
                if (plantas is not null && propio.Antes.PlantaId != 0 && !plantas.Contains(propio.Antes.PlantaId))
                {
                    throw new ReglaNegocioException("El traslado afecta una jornada fuera de las plantas autorizadas.");
                }
                impactos.Add(new ImpactoTrasladoTemporal(propio.Antes.FechaJornada,
                    !propioCambio, antes.FirmaEfectiva(), despues.FirmaEfectiva()));
            }
            previo = propio;
            propio = siguiente;
        }
        return impactos;
    }
}

internal sealed record ImpactoTrasladoTemporal(DateOnly Fecha, bool PorContinuidad, string Antes, string Despues);
