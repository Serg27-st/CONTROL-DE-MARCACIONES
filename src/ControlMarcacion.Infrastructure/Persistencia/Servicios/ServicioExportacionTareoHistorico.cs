using System.Globalization;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Reportes;
using ControlMarcacion.Application.Reportes.Dto;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Infrastructure.Reportes;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Infrastructure.Persistencia.Servicios;

/// <summary>
/// Exporta a Excel una versión final del tareo leyendo únicamente lo congelado (F5-B4).
/// </summary>
/// <remarks>
/// <para>
/// <b>Qué lee.</b> Una consulta sobre <c>version_tareo</c> con sus tres tablas hijas (padrón, días y
/// anexos), sin seguimiento de cambios. Ninguna otra tabla: ni padrón, ni CECO, ni turnos, ni cuadrillas,
/// ni incidencias, ni solicitudes, ni parámetros legales. Lo único «vivo» que consulta es el permiso de
/// acceso a la planta, que no es un dato del libro.
/// </para>
/// <para>
/// <b>Qué verifica.</b> Antes de armar el libro recalcula las dos huellas (<see cref="VersionTareo.IntegridadVerificada"/>)
/// y las compara con las guardadas: si una fila congelada cambió, no se entrega nada. El orden es: acceso,
/// integridad, armado del DTO y escritura.
/// </para>
/// <para>
/// <b>Qué no hace.</b> No modifica nada (solo lectura), no recalcula el tareo, no calcula importes, no
/// expone el diagnóstico (la versión no lo guarda) y no sustituye a la huella de las entradas del cálculo.
/// </para>
/// </remarks>
internal sealed class ServicioExportacionTareoHistorico(
    MarcacionDbContext contexto,
    IProveedorAlcancePlantas alcance,
    IExportadorReportesExcel exportador) : IServicioExportacionTareoHistorico
{
    public async Task<ArchivoTareoHistorico> ExportarVersionAsync(
        long versionId,
        string usuario,
        CancellationToken cancelacion = default)
    {
        if (string.IsNullOrWhiteSpace(usuario))
        {
            throw new ReglaNegocioException("Falta el usuario que exporta la versión.");
        }

        var version = await contexto.VersionesTareo
            .AsNoTracking()
            .Include(v => v.Trabajadores).Include(v => v.Dias).Include(v => v.Anexos)
            .AsSplitQuery()
            .SingleOrDefaultAsync(v => v.Id == versionId, cancelacion)
            .ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("la versión de tareo", versionId);

        if (!await alcance.PuedeVerPlantaAsync(version.PlantaId, cancelacion).ConfigureAwait(false))
        {
            throw new ReglaNegocioException("No tiene acceso a la unidad de esta versión.");
        }

        if (!version.IntegridadVerificada())
        {
            throw new ReglaNegocioException(
                $"La versión {version.Numero} no supera la verificación de integridad: lo guardado no coincide con sus " +
                "huellas y no se exporta.");
        }

        var tareo = ConstructorTareoFinalHistorico.Construir(version);

        var historico = new TareoHistoricoDto(
            tareo,
            version.PlantaNombre,
            version.Numero,
            version.PeriodoCodigo,
            version.PeriodoNombre,
            version.ValidadaEn,
            version.ValidadaPor,
            version.Motivo,
            version.PendientesAutorizados,
            version.MotivoAutorizacion,
            version.VersionMotor,
            version.CalculoMasAntiguo,
            version.HuellaContenido,
            version.HuellaSnapshot,
            DateTime.Now,
            usuario.Trim(),
            AdvertenciasVersionTareo.De(version));

        var contenido = exportador.ExportarTareoHistorico(historico);

        var resumen = new VersionTareoResumen(
            version.Id, version.PlantaId, version.PeriodoId, version.Numero, version.PlantaNombre,
            version.PeriodoCodigo, version.ValidadaEn, version.ValidadaPor, version.Motivo,
            version.Trabajadores.Count, version.Dias.Count, version.PendientesAutorizados,
            version.MotivoAutorizacion, version.HuellaContenido, version.HuellaSnapshot);

        return new ArchivoTareoHistorico(contenido, NombreArchivo(version), resumen);
    }

    private static string NombreArchivo(VersionTareo version)
    {
        var planta = ExportadorReportesExcel.NombreHojaPlanta(version.PlantaNombre).Replace(' ', '_');
        var invalidos = Path.GetInvalidFileNameChars();
        var limpio = string.Concat(planta.Where(c => !invalidos.Contains(c)));

        return string.Create(
            CultureInfo.InvariantCulture,
            $"tareo_{limpio}_{version.PeriodoCodigo}_v{version.Numero}.xlsx");
    }
}
