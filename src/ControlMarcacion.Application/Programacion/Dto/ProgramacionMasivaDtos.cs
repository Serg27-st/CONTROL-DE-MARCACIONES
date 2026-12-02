namespace ControlMarcacion.Application.Programacion.Dto;

/// <param name="AutorizarReemplazo">
/// Ids con el reemplazo de su programación existente autorizado expresamente para esta
/// solicitud. Vacío por defecto: toda "programación diferente" se conserva sin tocar. Viaja
/// dentro de la huella de <see cref="PrevisualizacionMasiva.Hash"/>, así que confirmar con un
/// conjunto distinto al que se previsualizó se rechaza, en vez de confiar en lo que mande el
/// formulario.
/// </param>
public sealed record SolicitudProgramacionMasiva(
    long PlantaId,
    long TurnoId,
    DateOnly FechaEfectiva,
    IReadOnlyList<long> TrabajadorIds,
    IReadOnlyList<long>? AutorizarReemplazo = null);

public sealed record PrevisualizacionMasiva(
    string Hash,
    int TotalSeleccionados,
    int Nuevos,
    int SinCambio,
    int Conservados,
    int Reemplazos,
    int Bloqueados,
    IReadOnlyList<FilaPrevisualizacion> Filas);

public sealed record FilaPrevisualizacion(
    long TrabajadorId,
    string Documento,
    string ApellidosNombres,
    string? TurnoActual,
    string? CuadrillaActual,
    string TurnoNuevo,
    DateOnly FechaEfectiva,
    EstadoFilaProgramacionMasiva Estado,
    bool RequiereAutorizacion,
    string? Observacion);

/// <summary>
/// Qué pasaría con la fila al confirmar.
/// </summary>
public enum EstadoFilaProgramacionMasiva
{
    /// <summary>No hay programación previa que tocar: se escribe sin pedir autorización.</summary>
    Nuevo,

    /// <summary>Ya tiene exactamente ese turno (o esa fecha quedó cesada): no se escribe nada.</summary>
    SinCambio,

    /// <summary>
    /// Hay una programación distinta (turno o cuadrilla) vigente en la fecha y no se autorizó
    /// su reemplazo: se conserva íntegra.
    /// </summary>
    Conservado,

    /// <summary>Programación distinta con reemplazo autorizado para este trabajador: se aplicará.</summary>
    Reemplazo,

    /// <summary>Conflicto que el reemplazo no resuelve (otra unidad, excepción vigente, fecha anterior al ingreso, línea de tiempo dañada): bloqueado.</summary>
    Bloqueado
}

public sealed record ResultadoProgramacionMasiva(
    int Programados,
    int SinCambio,
    int Conservados,
    int Reemplazados,
    int Bloqueados,
    IReadOnlyList<ErrorProgramacion> Detalle);

public sealed record ErrorProgramacion(
    long TrabajadorId,
    string ApellidosNombres,
    string Motivo);
