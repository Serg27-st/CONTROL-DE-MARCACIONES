using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Infrastructure.Persistencia.Servicios;

internal sealed partial class ServicioCuadrillas
{
    private async Task<ResultadoSustitucionTemporalDto> SustituirTemporalInternoAsync(
        IReadOnlyList<ProgramacionCuadrilla> existentes,
        ProgramacionCuadrilla? anterior,
        ProgramacionCuadrilla nueva,
        string usuario,
        CancellationToken cancelacion,
        Func<IReadOnlyList<ProgramacionCuadrilla>, ProgramacionCuadrilla, DateOnly?, Task>? revisar = null)
    {
        var desde = nueva.FechaInicio;
        var hasta = nueva.FechaFin!.Value;
        if (nueva.ErrorDeConfiguracion() is { } error)
        {
            throw new ReglaNegocioException(error);
        }

        var cruzadas = existentes.Where(p => p.FechaInicio <= hasta
            && (FinEfectivo(p) is not { } fin || fin >= desde)).ToList();
        var temporales = cruzadas.Where(p => p.TipoVigencia == TipoVigenciaProgramacionCuadrilla.Temporal).ToList();
        if (temporales.Count == 0 || anterior?.ResolverEn(desde).Estado is not
            (EstadoProgramacionDiaria.Trabajo or EstadoProgramacionDiaria.DescansoProgramado))
        {
            throw new ReglaNegocioException("La sustitución debe comenzar con cobertura y alcanzar un temporal vigente.");
        }

        var primero = temporales[0];
        var ultimo = temporales[^1];
        var idsTemporales = temporales.Select(p => p.Id).ToHashSet();
        var origenes = await contexto.ProgramacionesCuadrilla.AsNoTracking()
            .Where(p => p.CuadrillaId == nueva.CuadrillaId)
            .ToDictionaryAsync(p => p.Id, p => p.ProgramacionOrigenId, cancelacion).ConfigureAwait(false);
        var habitual = RaizHabitual(primero.Id, origenes);
        var prefijoHabitual = anterior.Id == primero.ProgramacionOrigenId
            || (anterior.TipoVigencia == TipoVigenciaProgramacionCuadrilla.Retorno
                && RaizHabitual(anterior.Id, origenes) == habitual
                && FinEfectivo(anterior)?.DayNumber + 1 == primero.FechaInicio.DayNumber);
        if (temporales.Any(t => RaizHabitual(t.Id, origenes) != habitual)
            || cruzadas.Any(p => p.TipoVigencia != TipoVigenciaProgramacionCuadrilla.Temporal
                && !(p == anterior && prefijoHabitual)
                && !(p.TipoVigencia == TipoVigenciaProgramacionCuadrilla.Retorno
                    && p.ProgramacionOrigenId is { } origen && idsTemporales.Contains(origen))))
        {
            throw new ReglaNegocioException("El intervalo alcanza otra programación independiente de la cuadrilla.");
        }

        nueva.ProgramacionOrigenId = primero.ProgramacionOrigenId;
        var operacion = new SustitucionTemporalCuadrilla
        {
            CuadrillaId = nueva.CuadrillaId, Desde = desde, Hasta = hasta, CreadoPor = usuario
        };
        var retiradas = new HashSet<ProgramacionCuadrilla>(cruzadas);
        var conservadas = new List<ProgramacionCuadrilla>();
        ProgramacionCuadrilla? prefijoExistente = null;
        ProgramacionCuadrilla? ultimoTemporal = null;
        foreach (var fuente in cruzadas)
        {
            Vincular(operacion, fuente, nueva, TipoDerivacionCuadrilla.Sustituye);
            if (fuente.FechaInicio < desde)
            {
                var prefijo = CopiarIntervalo(fuente, fuente.FechaInicio, desde.AddDays(-1), usuario);
                conservadas.Add(prefijo);
                if (fuente.TipoVigencia == TipoVigenciaProgramacionCuadrilla.Temporal)
                {
                    Vincular(operacion, fuente, prefijo, TipoDerivacionCuadrilla.PorcionConservada);
                }
                else
                {
                    // Conserva el ID de la base habitual que todavía rige antes de la sustitución.
                    prefijo.Id = fuente.Id;
                    prefijoExistente = fuente;
                }
            }

            if (fuente.TipoVigencia == TipoVigenciaProgramacionCuadrilla.Temporal && fuente.FechaFin > hasta)
            {
                var sufijo = CopiarIntervalo(fuente, hasta.AddDays(1), fuente.FechaFin, usuario);
                conservadas.Add(sufijo);
                Vincular(operacion, fuente, sufijo, TipoDerivacionCuadrilla.PorcionConservada);
                ultimoTemporal = sufijo;
            }
        }

        ultimoTemporal ??= nueva;
        var retornoAnterior = existentes.SingleOrDefault(p => p.TipoVigencia == TipoVigenciaProgramacionCuadrilla.Retorno
            && p.ProgramacionOrigenId == ultimo.Id);
        ProgramacionCuadrilla? retorno = null;
        if (retornoAnterior is not null)
        {
            retiradas.Add(retornoAnterior);
            var ultimoDiaTemporal = ultimoTemporal.FechaFin!.Value;
            var finRetorno = FinEfectivo(retornoAnterior);
            if (ultimoDiaTemporal < DateOnly.MaxValue && (finRetorno is null || finRetorno > ultimoDiaTemporal))
            {
                retorno = CopiarIntervalo(retornoAnterior, ultimoDiaTemporal.AddDays(1), finRetorno, usuario);
                retorno.ProgramacionOrigenId = null;
                retorno.ProgramacionOrigen = ultimoTemporal;
                Vincular(operacion, retornoAnterior, retorno, TipoDerivacionCuadrilla.RetornoReconstruido);
            }
        }

        var propuestas = existentes.Where(p => !retiradas.Contains(p)).Concat(conservadas).Append(nueva).ToList();
        if (retorno is not null)
        {
            propuestas.Add(retorno);
        }

        propuestas.Sort((a, b) => a.FechaInicio.CompareTo(b.FechaInicio));
        for (var i = 1; i < propuestas.Count; i++)
        {
            if (propuestas[i - 1].FechaFin is not { } fin || fin >= propuestas[i].FechaInicio)
            {
                throw new ReglaNegocioException("La sustitución dejaría vigencias solapadas en la cuadrilla.");
            }
        }

        // El rango incluye filas históricas cuya vigencia física cambia y días vecinos afectados.
        var fechasFisicas = retiradas.Select(p => (Inicio: p == prefijoExistente ? desde : p.FechaInicio, Fin: FinEfectivo(p)))
            .Append((Inicio: desde, Fin: (DateOnly?)hasta)).ToList();
        operacion.Impactos = await CambiosEfectivosCuadrilla.CompararAsync(contexto, nueva.CuadrillaId,
            desde, hasta, existentes, propuestas, cancelacion).ConfigureAwait(false);
        fechasFisicas.AddRange(operacion.Impactos.Select(i => (i.Desde, (DateOnly?)i.Hasta)));
        await AfirmarPeriodosAbiertosAsync(fechasFisicas.Min(f => f.Inicio),
            fechasFisicas.Any(f => f.Fin is null) ? null : fechasFisicas.Max(f => f.Fin), cancelacion, revisar is null).ConfigureAwait(false);
        if (revisar is not null)
        {
            await revisar(propuestas, nueva, hasta).ConfigureAwait(false);
            return new ResultadoSustitucionTemporalDto(0, Intervalo(nueva), [], [], []);
        }

        var marcas = await CambiosEfectivosCuadrilla.CambiosOrdinarios(contexto)
            .Where(p => p.Programacion.CuadrillaId == nueva.CuadrillaId)
            .ToDictionaryAsync(p => p.Programacion.Id, p => p.Momento, cancelacion).ConfigureAwait(false);
        foreach (var derivacion in operacion.Derivaciones)
        {
            derivacion.UltimoCambioOrdinarioFuente = marcas[derivacion.Fuente.Id];
        }

        var desplazadas = retiradas.OrderBy(p => p.FechaInicio).Select(Intervalo).ToList();
        foreach (var fuente in retiradas)
        {
            if (fuente == prefijoExistente)
            {
                AcortarAnterior(fuente, desde, usuario);
            }
            else
            {
                fuente.Activo = false;
                fuente.ModificadoPor = usuario;
            }
        }

        contexto.SustitucionesTemporalesCuadrilla.Add(operacion);
        await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);
        return new ResultadoSustitucionTemporalDto(operacion.Id, Intervalo(nueva),
            conservadas.OrderBy(p => p.FechaInicio).Select(Intervalo).ToList(), desplazadas,
            retorno is null ? [] : [Intervalo(retorno)]);
    }

    private static long RaizHabitual(long id, Dictionary<long, long?> origenes)
    {
        var visitadas = new HashSet<long>();
        while (visitadas.Add(id) && origenes.TryGetValue(id, out var origen))
        {
            if (origen is null)
            {
                return id;
            }

            id = origen.Value;
        }

        throw new ReglaNegocioException("La procedencia de la programación no es válida.");
    }

    private static ProgramacionCuadrilla CopiarIntervalo(
        ProgramacionCuadrilla fuente, DateOnly desde, DateOnly? hasta, string usuario) => new()
        {
            CuadrillaId = fuente.CuadrillaId,
            Modalidad = fuente.Modalidad,
            TipoVigencia = fuente.TipoVigencia,
            ProgramacionOrigenId = fuente.ProgramacionOrigenId,
            FechaInicio = desde,
            FechaFin = hasta,
            FechaAncla = fuente.FechaAncla,
            CreadoPor = usuario,
            Tramos = fuente.Tramos.Select(t => new TramoRotacion
            {
                Orden = t.Orden, Tipo = t.Tipo, TurnoId = t.TurnoId, Dias = t.Dias, Activo = t.Activo, CreadoPor = usuario
            }).ToList()
        };

    private static void Vincular(SustitucionTemporalCuadrilla operacion, ProgramacionCuadrilla fuente,
        ProgramacionCuadrilla resultante, TipoDerivacionCuadrilla tipo) => operacion.Derivaciones.Add(new()
        {
            Fuente = fuente, Resultante = resultante, Tipo = tipo
        });

    private static IntervaloSustitucionDto Intervalo(ProgramacionCuadrilla p) => new(p.Id, p.FechaInicio, p.FechaFin);
}
