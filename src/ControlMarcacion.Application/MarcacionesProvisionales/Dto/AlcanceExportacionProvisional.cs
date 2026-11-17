namespace ControlMarcacion.Application.MarcacionesProvisionales.Dto;

/// <summary>
/// Alcance explícito de una exportación PMV. Reemplaza al <c>equipoDescripcion</c>
/// plano, que no podía distinguir «planta + equipo» de «planta completa» sin ocultar
/// información. Se escribe tal cual en la hoja Trazabilidad.
/// </summary>
public sealed record AlcanceExportacionProvisional(
    ModalidadExportacionProvisional Modalidad,
    string Planta,
    string? Equipo);

public enum ModalidadExportacionProvisional
{
    Equipo,
    Planta
}
