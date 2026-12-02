using ControlMarcacion.Domain.Catalogos;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Infrastructure.Persistencia.Servicios;

internal static class CambiosEfectivosCuadrilla
{
    internal sealed class CambioOrdinario
    {
        public required ProgramacionCuadrilla Programacion { get; init; }
        public DateTime? Momento { get; init; }
    }

    // Una sustitución tiene su propia señal de impacto. Se conserva la marca previa de las
    // fuentes y cualquier edición ordinaria posterior de una fila generada por C2-D.
    internal static IQueryable<CambioOrdinario> CambiosOrdinarios(MarcacionDbContext contexto) =>
        contexto.ProgramacionesCuadrilla.AsNoTracking().Select(p => new CambioOrdinario
        {
            Programacion = p,
            Momento = contexto.DerivacionesProgramacionCuadrilla.Any(d => d.FuenteId == p.Id
                    && d.Sustitucion.CreadoEn == p.ModificadoEn)
                ? contexto.DerivacionesProgramacionCuadrilla.Where(d => d.FuenteId == p.Id
                        && d.Sustitucion.CreadoEn == p.ModificadoEn)
                    .Select(d => d.UltimoCambioOrdinarioFuente).FirstOrDefault()
                : p.ModificadoEn ?? (contexto.DerivacionesProgramacionCuadrilla.Any(d => d.ResultanteId == p.Id)
                    ? null : (DateTime?)p.CreadoEn)
        });

    internal static async Task<List<ImpactoSustitucionCuadrilla>> CompararAsync(
        MarcacionDbContext contexto, long cuadrillaId, DateOnly desde, DateOnly hasta,
        IReadOnlyList<ProgramacionCuadrilla> antes, List<ProgramacionCuadrilla> despues, CancellationToken cancelacion)
    {
        var primerDia = desde == DateOnly.MinValue ? desde : desde.AddDays(-1);
        var ultimoDia = hasta == DateOnly.MaxValue ? hasta : hasta.AddDays(1);
        var primerVecino = primerDia == DateOnly.MinValue ? primerDia : primerDia.AddDays(-1);
        var ultimoVecino = ultimoDia == DateOnly.MaxValue ? ultimoDia : ultimoDia.AddDays(1);
        var trabajadores = await contexto.AsignacionesTurno.AsNoTracking()
            .Where(a => a.CuadrillaId == cuadrillaId && a.FechaInicio <= hasta
                && (a.FechaFin == null || a.FechaFin >= desde))
            .Select(a => a.TrabajadorId).Distinct().ToListAsync(cancelacion).ConfigureAwait(false);
        if (trabajadores.Count == 0)
        {
            return [];
        }

        var lote = await new ResolvedorProgramacionEfectiva(contexto)
            .CargarAsync(trabajadores, primerVecino, ultimoVecino, cancelacion).ConfigureAwait(false);
        var loteAntes = lote.ConCiclo(cuadrillaId, antes);
        var loteDespues = lote.ConCiclo(cuadrillaId, despues);
        var impactos = new List<ImpactoSustitucionCuadrilla>();
        foreach (var trabajadorId in trabajadores)
        {
            ProgramacionEfectiva Resolver(LoteProgramacionEfectiva programacion, int dia) =>
                dia < primerVecino.DayNumber || dia > ultimoVecino.DayNumber
                    ? new ProgramacionEfectiva(trabajadorId, dia < primerVecino.DayNumber ? primerVecino : ultimoVecino, 0)
                    : programacion.Resolver(trabajadorId, DateOnly.FromDayNumber(dia));

            var previoAntes = Resolver(loteAntes, primerDia.DayNumber - 1);
            var previoDespues = Resolver(loteDespues, primerDia.DayNumber - 1);
            var actualAntes = Resolver(loteAntes, primerDia.DayNumber);
            var actualDespues = Resolver(loteDespues, primerDia.DayNumber);
            ImpactoSustitucionCuadrilla? ultimoImpacto = null;
            for (var dia = primerDia.DayNumber; dia <= ultimoDia.DayNumber; dia++)
            {
                cancelacion.ThrowIfCancellationRequested();
                var fecha = DateOnly.FromDayNumber(dia);
                var siguienteAntes = Resolver(loteAntes, dia + 1);
                var siguienteDespues = Resolver(loteDespues, dia + 1);
                var anterior = ContextoProgramacionTareo.Capturar(actualAntes, previoAntes, siguienteAntes);
                var nueva = ContextoProgramacionTareo.Capturar(actualDespues, previoDespues, siguienteDespues);
                var cambioPropio = anterior.CambioPropio(nueva);
                if (cambioPropio || anterior.CambioVecino(nueva))
                {
                    var firmaAntes = anterior.FirmaEfectiva();
                    var firmaDespues = nueva.FirmaEfectiva();
                    var continuidad = !cambioPropio;
                    if (ultimoImpacto is not null && ultimoImpacto.Hasta.DayNumber + 1 == dia
                        && ultimoImpacto.Antes == firmaAntes && ultimoImpacto.Despues == firmaDespues
                        && ultimoImpacto.PorContinuidad == continuidad)
                    {
                        ultimoImpacto.Hasta = fecha;
                    }
                    else
                    {
                        ultimoImpacto = new ImpactoSustitucionCuadrilla
                        {
                            TrabajadorId = trabajadorId, Desde = fecha, Hasta = fecha,
                            Antes = firmaAntes, Despues = firmaDespues, PorContinuidad = continuidad
                        };
                        impactos.Add(ultimoImpacto);
                    }
                }

                previoAntes = actualAntes;
                previoDespues = actualDespues;
                actualAntes = siguienteAntes;
                actualDespues = siguienteDespues;
            }
        }

        return impactos;
    }

}
