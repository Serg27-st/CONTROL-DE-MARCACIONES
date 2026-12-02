namespace ControlMarcacion.Application.Reportes.Dto;

/// <summary>
/// Todo lo que necesita el Excel histórico de una versión final del tareo (F5-B4), tomado de la
/// versión congelada y de nada más.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Tareo"/> reutiliza el contrato del tareo final (<see cref="TareoFinalDto"/>), pero armado
/// desde <c>version_tareo</c> y sus tablas hijas: el padrón con sus datos de entonces, los días
/// congelados y los anexos sin diagnóstico. El snapshot vigente no conserva movilidad, asignación
/// familiar ni reintegros; el generador común conserva esas columnas vacías en vez de reconstruirlas
/// desde datos vivos o presentarlas como cero.
/// </para>
/// <para>
/// ⚠️ No lleva el estado de cálculo ni si el periodo está abierto: son datos vivos. La procedencia que
/// declara el libro es la de la versión (quién y cuándo la validó, sus huellas) más quién y cuándo se
/// exportó.
/// </para>
/// </remarks>
public sealed record TareoHistoricoDto(
    TareoFinalDto Tareo,
    string PlantaNombre,
    int NumeroVersion,
    string PeriodoCodigo,
    string PeriodoNombre,
    DateTime ValidadaEn,
    string ValidadaPor,
    string Motivo,
    int PendientesAutorizados,
    string? MotivoAutorizacion,
    string VersionMotor,
    DateTime? CalculoMasAntiguo,
    string HuellaContenido,
    string HuellaSnapshot,
    DateTime GeneradoEn,
    string GeneradoPor,
    ControlMarcacion.Application.Asistencia.AdvertenciasVersionTareo? Advertencias = null);
