using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Personal;
using ControlMarcacion.Application.Personal.Dto;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Infrastructure.Personal;

/// <summary>
/// Implementación de <see cref="IServicioReasignacionMarcador"/>.
/// </summary>
/// <remarks>
/// Vive en <c>Infrastructure</c>, no en <c>Application</c> junto a <c>ServicioTrabajadores</c>,
/// porque necesita llamar directamente a <c>EjecutarEscrituraSqliteAsync</c> (interno de este
/// proyecto) sobre el mismo <see cref="MarcacionDbContext"/> que usa dos trabajadores a la
/// vez — el mismo motivo por el que <c>ServicioProgramacionMasiva</c> tampoco vive colgado de
/// la ficha de una sola persona.
/// </remarks>
internal sealed class ServicioReasignacionMarcador(
    MarcacionDbContext contexto,
    IServicioMarcadores marcadores,
    IProveedorAlcancePlantas alcance) : IServicioReasignacionMarcador
{
    public async Task<PrevisualizacionReasignacionMarcador> PrevisualizarAsync(
        SolicitudReasignacionMarcador solicitud,
        CancellationToken cancelacion = default)
    {
        ArgumentNullException.ThrowIfNull(solicitud);

        var estado = await EvaluarAsync(solicitud, cancelacion).ConfigureAwait(false);

        return new PrevisualizacionReasignacionMarcador(
            estado.Huella,
            estado.EquipoId,
            estado.EquipoNombre,
            estado.Codigo,
            estado.Titular?.TrabajadorId,
            estado.Titular?.Nombre,
            estado.Titular is null ? null : estado.FechaEfectiva.AddDays(-1),
            estado.Receptor.Id,
            estado.Receptor.Nombre,
            estado.FechaEfectiva,
            estado.PermiteConfirmar,
            estado.MotivoBloqueo,
            estado.Advertencias);
    }

    public async Task<ResultadoReasignacionMarcador> ConfirmarAsync(
        SolicitudReasignacionMarcador solicitud,
        string huella,
        string usuario,
        CancellationToken cancelacion = default)
    {
        ArgumentNullException.ThrowIfNull(solicitud);
        ArgumentException.ThrowIfNullOrWhiteSpace(usuario);

        try
        {
            return await contexto.EjecutarEscrituraSqliteAsync(async () =>
            {
                var estado = await EvaluarAsync(solicitud, cancelacion).ConfigureAwait(false);

                if (!string.Equals(estado.Huella, huella, StringComparison.Ordinal))
                {
                    throw new ReglaNegocioException(
                        "La información de la reasignación cambió desde la previsualización. " +
                        "Vuelva a previsualizar antes de confirmar.");
                }

                if (!estado.PermiteConfirmar)
                {
                    throw new ReglaNegocioException(estado.MotivoBloqueo
                        ?? "La reasignación ya no es válida. Vuelva a previsualizar.");
                }

                // Se asegura el catálogo antes de tocar las asignaciones, igual que en la
                // ficha de Personal: si el código nunca existió, se registra ahora, dentro
                // de la misma transacción que las dos escrituras siguientes.
                var catalogo = await marcadores
                    .AsegurarRegistradoAsync(
                        estado.EquipoId, estado.Codigo,
                        "Registrado desde la reasignación de marcador", usuario, cancelacion)
                    .ConfigureAwait(false);

                long? asignacionAnteriorId = null;

                if (estado.Titular is { } titular)
                {
                    var filaAnterior = await contexto.AsignacionesMarcador
                        .SingleAsync(a => a.Id == titular.AsignacionId, cancelacion)
                        .ConfigureAwait(false);

                    filaAnterior.FechaFin = estado.FechaEfectiva.AddDays(-1);
                    filaAnterior.ModificadoPor = usuario;
                    asignacionAnteriorId = filaAnterior.Id;

                    var lineaTitular = await contexto.AsignacionesMarcador
                        .Where(a => a.TrabajadorId == titular.TrabajadorId)
                        .ToListAsync(cancelacion)
                        .ConfigureAwait(false);
                    ValidadorVigencias.GarantizarLineaDeTiempoSana(lineaTitular, "ID de marcador");
                }

                var nueva = new AsignacionMarcador
                {
                    TrabajadorId = estado.Receptor.Id,
                    EquipoId = estado.EquipoId,
                    IdMarcador = estado.Codigo,
                    FechaInicio = estado.FechaEfectiva,
                    CreadoPor = usuario
                };
                contexto.AsignacionesMarcador.Add(nueva);

                var lineaReceptor = await contexto.AsignacionesMarcador
                    .Where(a => a.TrabajadorId == estado.Receptor.Id)
                    .ToListAsync(cancelacion)
                    .ConfigureAwait(false);
                ValidadorVigencias.GarantizarLineaDeTiempoSana(
                    lineaReceptor.Append(nueva), "ID de marcador");

                await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);

                return new ResultadoReasignacionMarcador(
                    asignacionAnteriorId, nueva.Id, catalogo.Registrado);
            }, "reasignaba el marcador biométrico", cancelacion).ConfigureAwait(false);
        }
        catch (DbUpdateException excepcion) when (excepcion.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            throw new ReglaNegocioException(
                "El código biométrico ya fue reasignado o quedó ocupado por otra operación. " +
                "Vuelva a previsualizar antes de confirmar.");
        }
    }

    /// <summary>
    /// Núcleo compartido por previsualización y confirmación: identifica al titular, valida
    /// todas las reglas y calcula la huella sobre el estado real leído en ese momento.
    /// </summary>
    private async Task<EstadoReasignacion> EvaluarAsync(
        SolicitudReasignacionMarcador solicitud,
        CancellationToken cancelacion)
    {
        var codigo = solicitud.Codigo?.Trim() ?? string.Empty;
        if (codigo.Length == 0)
        {
            throw new ReglaNegocioException("El código biométrico es obligatorio.");
        }

        var hoy = DateOnly.FromDateTime(DateTime.Now);
        if (solicitud.FechaEfectiva < hoy)
        {
            throw new ReglaNegocioException(
                "La fecha efectiva no puede ser anterior a hoy. Elija hoy o una fecha futura.");
        }

        var equipo = await contexto.EquiposMarcador.AsNoTracking()
            .Where(e => e.Id == solicitud.EquipoId && e.Activo)
            .Select(e => new { e.Id, e.Nombre, e.PlantaId })
            .SingleOrDefaultAsync(cancelacion)
            .ConfigureAwait(false)
            ?? throw new ReglaNegocioException(
                "El equipo indicado no existe o está de baja.");

        var receptor = await contexto.Trabajadores.AsNoTracking()
            .Where(t => t.Id == solicitud.TrabajadorReceptorId)
            .Select(t => new
            {
                t.Id,
                t.PlantaId,
                t.FechaCese,
                Nombre = t.ApellidoPaterno + " " + t.ApellidoMaterno + ", " + t.Nombres
            })
            .SingleOrDefaultAsync(cancelacion)
            .ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("el trabajador receptor", solicitud.TrabajadorReceptorId);

        if (!await alcance.PuedeVerPlantaAsync(receptor.PlantaId, cancelacion).ConfigureAwait(false))
        {
            throw new ReglaNegocioException(
                "No puede reasignar un marcador hacia una unidad que no gestiona.");
        }

        if (receptor.FechaCese is not null)
        {
            throw new ReglaNegocioException(
                "El receptor está cesado. Un trabajador cesado no puede recibir un marcador.");
        }

        if (equipo.PlantaId != receptor.PlantaId)
        {
            throw new ReglaNegocioException(
                "El equipo pertenece a otra unidad: no puede reasignar su código a un " +
                "trabajador de una planta distinta.");
        }

        // Todas las filas de este (equipo, código), de cualquier trabajador: es la base
        // tanto para identificar al titular como para calcular la huella.
        var filas = await contexto.AsignacionesMarcador.AsNoTracking()
            .Where(a => a.EquipoId == solicitud.EquipoId && a.IdMarcador == codigo)
            .OrderBy(a => a.FechaInicio)
            .Select(a => new FilaAsignacion(a.Id, a.TrabajadorId, a.FechaInicio, a.FechaFin))
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);

        // El titular es quien cubre, con su vigencia, la fecha efectiva pedida.
        var cubren = filas
            .Where(f => f.FechaInicio <= solicitud.FechaEfectiva
                && (f.FechaFin is null || f.FechaFin >= solicitud.FechaEfectiva))
            .ToList();

        if (cubren.Count > 1)
        {
            throw new ReglaNegocioException(
                "Hay más de una asignación de este código vigente en la fecha efectiva. " +
                "Es una inconsistencia que debe revisarse antes de reasignar.");
        }

        var filaTitular = cubren.SingleOrDefault();

        // Cualquier OTRA fila del mismo código que siga vigente en o después de la fecha
        // efectiva (sin importar de quién sea) bloquea: es el único cruce permitido el de
        // la fila del titular que se va a cerrar.
        var otrosCruces = filas
            .Where(f => f.Id != filaTitular?.Id
                && (f.FechaFin is null || f.FechaFin >= solicitud.FechaEfectiva))
            .ToList();

        string? titularNombre = null;
        long? titularPlantaId = null;
        if (filaTitular is { } fila)
        {
            var titular = await contexto.Trabajadores.AsNoTracking()
                .Where(t => t.Id == fila.TrabajadorId)
                .Select(t => new { t.PlantaId, Nombre = t.ApellidoPaterno + " " + t.ApellidoMaterno + ", " + t.Nombres })
                .SingleAsync(cancelacion)
                .ConfigureAwait(false);
            titularNombre = titular.Nombre;
            titularPlantaId = titular.PlantaId;

            if (!await alcance.PuedeVerPlantaAsync(titular.PlantaId, cancelacion).ConfigureAwait(false))
            {
                throw new ReglaNegocioException(
                    "No puede reasignar un marcador de una unidad que no gestiona.");
            }
        }

        // La asignación abierta del receptor, si tiene una, de CUALQUIER código. Si es la
        // misma fila que ya cubre esta fecha efectiva con este código, no es "otro código".
        var receptorAbierta = await contexto.AsignacionesMarcador.AsNoTracking()
            .Where(a => a.TrabajadorId == solicitud.TrabajadorReceptorId && a.FechaFin == null)
            .Select(a => new FilaAsignacion(a.Id, a.TrabajadorId, a.FechaInicio, a.FechaFin))
            .SingleOrDefaultAsync(cancelacion)
            .ConfigureAwait(false);

        var advertencias = new List<string>();
        bool permiteConfirmar;
        string? motivoBloqueo = null;

        if (filaTitular is not null && filaTitular.TrabajadorId == solicitud.TrabajadorReceptorId)
        {
            permiteConfirmar = false;
            motivoBloqueo = "Este código ya está asignado a este mismo trabajador.";
        }
        else if (otrosCruces.Count > 0)
        {
            permiteConfirmar = false;
            motivoBloqueo = "Existe otra asignación de este código que se superpone con la " +
                "fecha efectiva. Revísela antes de continuar.";
        }
        else if (receptorAbierta is not null)
        {
            // Si el receptor ya fuera titular de este mismo código, ese caso se bloqueó
            // arriba (primera rama); llegar aquí significa que su asignación abierta es
            // siempre de un código distinto al que se está reasignando.
            permiteConfirmar = false;
            motivoBloqueo = "El receptor ya tiene otra asignación de marcador vigente. " +
                "No se cierra automáticamente: resuélvala primero si corresponde.";
        }
        else
        {
            permiteConfirmar = true;
            if (filaTitular is null)
            {
                advertencias.Add("Este código no tiene titular vigente; se asignará directamente al receptor.");
            }
            else
            {
                advertencias.Add($"«{titularNombre}» perderá este código desde el " +
                    $"{solicitud.FechaEfectiva.AddDays(-1):dd/MM/yyyy}.");
            }
        }

        var huella = CalcularHuella(
            solicitud, codigo, filas, receptorAbierta,
            equipo.PlantaId, receptor.PlantaId, titularPlantaId);

        return new EstadoReasignacion(
            solicitud.EquipoId,
            equipo.Nombre,
            codigo,
            solicitud.FechaEfectiva,
            filaTitular is null ? null : new TitularActual(filaTitular.TrabajadorId, titularNombre!, filaTitular.Id),
            new ReceptorActual(receptor.Id, receptor.Nombre),
            permiteConfirmar,
            motivoBloqueo,
            advertencias,
            huella);
    }

    private static string CalcularHuella(
        SolicitudReasignacionMarcador solicitud,
        string codigo,
        IReadOnlyList<FilaAsignacion> filas,
        FilaAsignacion? receptorAbierta,
        long equipoPlantaId,
        long receptorPlantaId,
        long? titularPlantaId)
    {
        var texto = new StringBuilder();
        texto.Append(solicitud.EquipoId).Append('|');
        texto.Append(codigo).Append('|');
        texto.Append(solicitud.TrabajadorReceptorId).Append('|');
        texto.Append(solicitud.FechaEfectiva.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append('|');
        // Las tres plantas entran en la huella para que un cambio de alcance (p. ej. el
        // administrador gana o pierde la planta del titular o del receptor) entre la
        // previsualización y la confirmación invalide la huella, igual que cualquier otro
        // cambio relevante.
        texto.Append(equipoPlantaId).Append('|');
        texto.Append(receptorPlantaId).Append('|');
        texto.Append(titularPlantaId?.ToString(CultureInfo.InvariantCulture) ?? "-").Append('|');

        // Orden determinista explícito (por Id): la consulta ya viene ordenada por fecha,
        // pero la huella no debe depender de un orden que un cambio de consulta futuro
        // podría alterar sin que nadie lo note.
        foreach (var fila in filas.OrderBy(f => f.Id))
        {
            texto.Append(fila.Id).Append(':').Append(fila.TrabajadorId).Append(':')
                .Append(fila.FechaInicio.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append(':')
                .Append(fila.FechaFin?.ToString("yyyyMMdd", CultureInfo.InvariantCulture) ?? "-").Append(';');
        }

        texto.Append('|');
        if (receptorAbierta is { } abierta)
        {
            texto.Append(abierta.Id).Append(':').Append(abierta.TrabajadorId).Append(':')
                .Append(abierta.FechaInicio.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append(':')
                .Append(abierta.FechaFin?.ToString("yyyyMMdd", CultureInfo.InvariantCulture) ?? "-");
        }
        else
        {
            texto.Append("NINGUNA");
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(texto.ToString())));
    }

    private sealed record FilaAsignacion(long Id, long TrabajadorId, DateOnly FechaInicio, DateOnly? FechaFin);

    private sealed record TitularActual(long TrabajadorId, string Nombre, long AsignacionId);

    private sealed record ReceptorActual(long Id, string Nombre);

    private sealed record EstadoReasignacion(
        long EquipoId,
        string EquipoNombre,
        string Codigo,
        DateOnly FechaEfectiva,
        TitularActual? Titular,
        ReceptorActual Receptor,
        bool PermiteConfirmar,
        string? MotivoBloqueo,
        IReadOnlyList<string> Advertencias,
        string Huella);
}
