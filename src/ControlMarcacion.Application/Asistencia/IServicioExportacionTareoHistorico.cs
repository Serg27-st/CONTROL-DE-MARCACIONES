namespace ControlMarcacion.Application.Asistencia;

/// <summary>Un libro de Excel histórico ya generado, con el nombre sugerido y la versión de la que sale.</summary>
public sealed record ArchivoTareoHistorico(byte[] Contenido, string NombreArchivo, VersionTareoResumen Version);

/// <summary>
/// Exporta a Excel una versión final del tareo a partir de lo congelado (F5-B4).
/// </summary>
/// <remarks>
/// <para>
/// Lee solo <c>version_tareo</c> y sus tablas hijas. No consulta el padrón, el CECO, los turnos, las
/// cuadrillas, las incidencias, las solicitudes ni los parámetros vigentes: lo que el libro muestra es
/// lo que se congeló, aunque hoy esos datos sean otros.
/// </para>
/// <para>
/// Antes de exportar recalcula las dos huellas de la versión y comprueba que coinciden con las
/// guardadas. Si no coinciden, no se entrega ningún archivo.
/// </para>
/// </remarks>
public interface IServicioExportacionTareoHistorico
{
    /// <exception cref="ControlMarcacion.Domain.Comun.ReglaNegocioException">
    /// Sin acceso a la planta de la versión, falta el usuario, o la versión no pasa la verificación de integridad.
    /// </exception>
    /// <exception cref="ControlMarcacion.Domain.Comun.RecursoNoEncontradoException">La versión no existe.</exception>
    Task<ArchivoTareoHistorico> ExportarVersionAsync(
        long versionId,
        string usuario,
        CancellationToken cancelacion = default);
}
