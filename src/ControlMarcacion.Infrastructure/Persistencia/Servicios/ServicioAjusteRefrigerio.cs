using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Comun;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Infrastructure.Persistencia.Servicios;

internal sealed class ServicioAjusteRefrigerio(
    MarcacionDbContext contexto,
    IProveedorAlcancePlantas alcance,
    IServicioCalculoTareo? calculo = null) : IServicioAjusteRefrigerio
{
    public async Task<long> RegistrarAsync(
        RegistrarAjusteRefrigerioRequest solicitud,
        string usuario,
        bool apruebaDirectamente,
        CancellationToken cancelacion = default)
    {
        ArgumentNullException.ThrowIfNull(solicitud);

        if (solicitud.MinutosDescuentoCorregido is < 0 or > 45)
        {
            throw new ReglaNegocioException(
                "El descuento corregido debe estar entre 0 y 45 minutos.");
        }

        var trabajador = await contexto.Trabajadores.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == solicitud.TrabajadorId, cancelacion)
            .ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("el trabajador", solicitud.TrabajadorId);

        if (!await alcance.PuedeVerPlantaAsync(trabajador.PlantaId, cancelacion).ConfigureAwait(false))
        {
            throw new RecursoNoEncontradoException("el trabajador", solicitud.TrabajadorId);
        }

        var periodo = await contexto.Periodos
            .FirstOrDefaultAsync(p => p.Activo
                && p.FechaInicio <= solicitud.Fecha && p.FechaFin >= solicitud.Fecha, cancelacion)
            .ConfigureAwait(false)
            ?? throw new ReglaNegocioException(
                $"La fecha {solicitud.Fecha:dd/MM/yyyy} no pertenece a ningún periodo registrado.");

        if (!periodo.EstaAbierto)
        {
            throw new PeriodoCerradoException(periodo.Codigo);
        }

        // F2.1.2-final: edición directa con UPSERT. Si ya existe un ajuste activo para la
        // misma jornada, se actualiza en sitio (conserva Id y RegistradoPorUsuario para
        // trazabilidad del primer autor; la auditoría por interceptor registra el cambio).
        // Si no existe, se inserta nuevo.
        var existente = await contexto.AjustesRefrigerio
            .FirstOrDefaultAsync(a => a.TrabajadorId == solicitud.TrabajadorId
                && a.Fecha == solicitud.Fecha
                && a.Estado != EstadoAjusteRefrigerio.Rechazado
                && a.Estado != EstadoAjusteRefrigerio.Cancelado, cancelacion)
            .ConfigureAwait(false);

        // Si todavía no hay tareo, calcular primero la jornada sin este nuevo ajuste.
        // El motor resuelve la versión histórica del turno y las marcas efectivas;
        // así el snapshot automático y el contexto de aprobación son verificables.
        if (apruebaDirectamente && calculo is not null
            && existente?.Estado != EstadoAjusteRefrigerio.Aprobado
            && !await contexto.TareosDiarios.AsNoTracking().AnyAsync(t =>
                t.TrabajadorId == solicitud.TrabajadorId && t.PeriodoId == periodo.Id
                && t.Fecha == solicitud.Fecha, cancelacion).ConfigureAwait(false))
        {
            await calculo.RecalcularJornadaAsync(
                periodo.Id, solicitud.TrabajadorId, solicitud.Fecha, usuario, cancelacion)
                .ConfigureAwait(false);
        }

        // Snapshot del tareo base para detectar cambios posteriores en el contexto.
        var tareoActual = await contexto.TareosDiarios.AsNoTracking()
            .FirstOrDefaultAsync(t => t.TrabajadorId == solicitud.TrabajadorId
                && t.PeriodoId == periodo.Id && t.Fecha == solicitud.Fecha, cancelacion)
            .ConfigureAwait(false);

        // En una edición, el tareo actual ya refleja el ajuste anterior; su diferencia
        // entre horas brutas y trabajadas no representa el descuento automático base.
        var descuentoAutomatico = existente?.Estado == EstadoAjusteRefrigerio.Aprobado
            ? existente.MinutosDescuentoAutomatico
            : solicitud.MinutosDescuentoAutomatico
                ?? (tareoActual is not null
                    ? CalcularDescuentoAutomatico(tareoActual)
                    : null);

        var minutosCorregidos = solicitud.MinutosDescuentoCorregido;

        AjusteRefrigerio ajuste;
        if (existente is not null)
        {
            // UPSERT: actualiza en sitio, conserva Id y primer autor para auditoría.
            existente.MinutosDescuentoCorregido = minutosCorregidos;
            existente.MinutosDescuentoAutomatico = descuentoAutomatico;
            existente.Motivo = solicitud.Motivo.Trim();
            existente.RutaDocumentoSustento = solicitud.RutaDocumentoSustento?.Trim();
            existente.Estado = apruebaDirectamente
                ? EstadoAjusteRefrigerio.Aprobado
                : EstadoAjusteRefrigerio.Solicitado;
            if (apruebaDirectamente)
            {
                existente.ResueltaPorUsuario = usuario;
                existente.ResueltaEn = DateTime.Now;
                existente.EntradaRealAlAprobar = tareoActual?.EntradaReal;
                existente.SalidaRealAlAprobar = tareoActual?.SalidaReal;
                existente.TurnoIdAlAprobar = tareoActual?.TurnoId;
                existente.RequiereRevision = false;
            }
            existente.ModificadoPor = usuario;
            existente.Version++;
            ajuste = existente;
        }
        else
        {
            ajuste = new AjusteRefrigerio
            {
                TrabajadorId = solicitud.TrabajadorId,
                PeriodoId = periodo.Id,
                Fecha = solicitud.Fecha,
                MinutosDescuentoAutomatico = descuentoAutomatico,
                MinutosDescuentoCorregido = minutosCorregidos,
                Estado = apruebaDirectamente
                    ? EstadoAjusteRefrigerio.Aprobado
                    : EstadoAjusteRefrigerio.Solicitado,
                Motivo = solicitud.Motivo.Trim(),
                RutaDocumentoSustento = solicitud.RutaDocumentoSustento?.Trim(),
                RegistradoPorUsuario = usuario,
                RegistradoEn = DateTime.Now,
                ResueltaPorUsuario = apruebaDirectamente ? usuario : null,
                ResueltaEn = apruebaDirectamente ? DateTime.Now : null,
                EntradaRealAlAprobar = apruebaDirectamente ? tareoActual?.EntradaReal : null,
                SalidaRealAlAprobar = apruebaDirectamente ? tareoActual?.SalidaReal : null,
                TurnoIdAlAprobar = apruebaDirectamente ? tareoActual?.TurnoId : null,
                CreadoPor = usuario
            };
            await contexto.AjustesRefrigerio.AddAsync(ajuste, cancelacion).ConfigureAwait(false);
        }

        contexto.AfirmarAbierto(periodo);
        await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);

        if (apruebaDirectamente && calculo is not null)
        {
            await calculo.RecalcularJornadaAsync(
                periodo.Id, solicitud.TrabajadorId, solicitud.Fecha, usuario, cancelacion)
                .ConfigureAwait(false);
        }

        return ajuste.Id;
    }

    public async Task ResolverAsync(long id, bool aprueba, string? motivo, string usuario,
        CancellationToken cancelacion = default)
    {
        if (!aprueba && string.IsNullOrWhiteSpace(motivo))
        {
            throw new ReglaNegocioException(
                "Indique por qué se rechaza: sin motivo el trabajador no sabe qué corregir.");
        }

        var ajuste = await contexto.AjustesRefrigerio
            .FirstOrDefaultAsync(a => a.Id == id, cancelacion).ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("el ajuste", id);

        var trabajador = await contexto.Trabajadores.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == ajuste.TrabajadorId, cancelacion).ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("el ajuste", id);

        if (!await alcance.PuedeVerPlantaAsync(trabajador.PlantaId, cancelacion).ConfigureAwait(false))
        {
            throw new RecursoNoEncontradoException("el ajuste", id);
        }

        if (ajuste.Estado != EstadoAjusteRefrigerio.Solicitado)
        {
            throw new ReglaNegocioException(
                $"Este ajuste ya está {ajuste.Estado.ToString().ToLowerInvariant()}.");
        }

        if (string.Equals(ajuste.RegistradoPorUsuario, usuario, StringComparison.OrdinalIgnoreCase))
        {
            throw new ReglaNegocioException(
                "Quien registró el ajuste no puede aprobarlo ni rechazarlo.");
        }

        var periodo = await contexto.Periodos
            .FirstAsync(p => p.Id == ajuste.PeriodoId, cancelacion).ConfigureAwait(false);

        if (!periodo.EstaAbierto)
        {
            throw new PeriodoCerradoException(periodo.Codigo);
        }

        if (aprueba && calculo is not null
            && !await contexto.TareosDiarios.AsNoTracking().AnyAsync(t =>
                t.TrabajadorId == ajuste.TrabajadorId && t.PeriodoId == ajuste.PeriodoId
                && t.Fecha == ajuste.Fecha, cancelacion).ConfigureAwait(false))
        {
            await calculo.RecalcularJornadaAsync(
                ajuste.PeriodoId, ajuste.TrabajadorId, ajuste.Fecha, usuario, cancelacion)
                .ConfigureAwait(false);
        }

        ajuste.Estado = aprueba
            ? EstadoAjusteRefrigerio.Aprobado
            : EstadoAjusteRefrigerio.Rechazado;
        ajuste.ResueltaPorUsuario = usuario;
        ajuste.ResueltaEn = DateTime.Now;
        ajuste.MotivoResolucion = motivo?.Trim();
        ajuste.ModificadoPor = usuario;
        ajuste.Version++;

        if (aprueba)
        {
            var tareoActual = await contexto.TareosDiarios.AsNoTracking()
                .FirstOrDefaultAsync(t => t.TrabajadorId == ajuste.TrabajadorId
                    && t.PeriodoId == ajuste.PeriodoId && t.Fecha == ajuste.Fecha, cancelacion)
                .ConfigureAwait(false);

            ajuste.EntradaRealAlAprobar = tareoActual?.EntradaReal;
            ajuste.SalidaRealAlAprobar = tareoActual?.SalidaReal;
            ajuste.TurnoIdAlAprobar = tareoActual?.TurnoId;
            ajuste.MinutosDescuentoAutomatico ??=
                tareoActual is not null ? CalcularDescuentoAutomatico(tareoActual) : null;
            ajuste.RequiereRevision = false;
        }

        contexto.AfirmarAbierto(periodo);
        await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);

        if (aprueba && calculo is not null)
        {
            await calculo.RecalcularJornadaAsync(
                ajuste.PeriodoId, ajuste.TrabajadorId, ajuste.Fecha, usuario, cancelacion)
                .ConfigureAwait(false);
        }
    }

    public async Task CancelarAsync(long id, string usuario, CancellationToken cancelacion = default)
    {
        var ajuste = await contexto.AjustesRefrigerio
            .FirstOrDefaultAsync(a => a.Id == id, cancelacion).ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("el ajuste", id);

        if (ajuste.Estado != EstadoAjusteRefrigerio.Solicitado)
        {
            throw new ReglaNegocioException(
                $"Este ajuste ya está {ajuste.Estado.ToString().ToLowerInvariant()}.");
        }

        if (!string.Equals(ajuste.RegistradoPorUsuario, usuario, StringComparison.OrdinalIgnoreCase))
        {
            throw new ReglaNegocioException(
                $"Este ajuste lo registró {ajuste.RegistradoPorUsuario}; solo esa persona puede retirarlo.");
        }

        ajuste.Estado = EstadoAjusteRefrigerio.Cancelado;
        ajuste.ResueltaPorUsuario = usuario;
        ajuste.ResueltaEn = DateTime.Now;
        ajuste.MotivoResolucion = "Retirado por quien lo registró.";
        ajuste.ModificadoPor = usuario;
        ajuste.Version++;

        await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);
    }

    /// <summary>
    /// Descuento de refrigerio que ya aplicó el motor en el día dado = brutos − trabajados.
    /// Nulo si el tareo no tiene jornada (incompleto, feriado sin trabajar, sin marcas).
    /// </summary>
    private static int? CalcularDescuentoAutomatico(TareoDiario tareo)
    {
        if (tareo.EntradaReal is not { } entrada || tareo.SalidaReal is not { } salida)
        {
            return null;
        }

        var brutos = (int)(salida - entrada).TotalMinutes;
        return Math.Max(0, brutos - tareo.MinutosTrabajados);
    }

    public async Task<AjusteRefrigerio?> ObtenerVigenteAsync(
        long trabajadorId, DateOnly fecha, CancellationToken cancelacion = default)
    {
        return await contexto.AjustesRefrigerio.AsNoTracking()
            .FirstOrDefaultAsync(a => a.TrabajadorId == trabajadorId
                && a.Fecha == fecha
                && a.Estado != EstadoAjusteRefrigerio.Rechazado
                && a.Estado != EstadoAjusteRefrigerio.Cancelado, cancelacion)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AjusteRefrigerioListaDto>> ListarPorPeriodoAsync(
        long periodoId, CancellationToken cancelacion = default)
    {
        var plantas = await alcance.PlantasVisiblesAsync(cancelacion).ConfigureAwait(false);

        var query = contexto.AjustesRefrigerio.AsNoTracking()
            .Where(a => a.PeriodoId == periodoId);

        if (plantas is not null)
        {
            query = query.Where(a => contexto.Trabajadores
                .Where(t => plantas.Contains(t.PlantaId))
                .Select(t => t.Id)
                .Contains(a.TrabajadorId));
        }

        return await query
            .OrderByDescending(a => a.Fecha)
            .ThenByDescending(a => a.Id)
            .Select(a => new AjusteRefrigerioListaDto(
                a.Id,
                a.TrabajadorId,
                contexto.Trabajadores
                    .Where(t => t.Id == a.TrabajadorId)
                    .Select(t => t.ApellidoPaterno + " " + t.ApellidoMaterno + ", " + t.Nombres)
                    .FirstOrDefault() ?? "-",
                a.Fecha,
                a.MinutosDescuentoAutomatico,
                a.MinutosDescuentoCorregido,
                a.Estado,
                a.RequiereRevision,
                a.Motivo,
                a.RegistradoPorUsuario,
                a.RegistradoEn,
                a.ResueltaPorUsuario,
                a.ResueltaEn,
                a.MotivoResolucion))
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);
    }
}
