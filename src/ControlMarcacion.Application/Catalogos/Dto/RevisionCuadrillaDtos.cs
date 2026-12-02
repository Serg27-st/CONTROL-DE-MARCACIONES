namespace ControlMarcacion.Application.Catalogos.Dto;

public sealed record JornadaCuadrillaDto(DateOnly Fecha, string Turno, string? Procedencia,
    long? TrabajadorId = null, string? Nombre = null, string? Antes = null);

public sealed record PersonaRevisionCuadrillaDto(long Id, string Nombre, string Documento);

public sealed record RevisionCuadrillaDto(DateOnly Desde, DateOnly? Hasta, DateOnly? Ancla,
    IReadOnlyList<PersonaRevisionCuadrillaDto> Personas, IReadOnlyList<JornadaCuadrillaDto> Jornadas,
    int TareosEnRango, bool MuestraParcial, string Huella,
    DateOnly? RetornoDesde = null, int? DiferenciasDetectadas = null);

public sealed record EventoCuadrillaDto(DateOnly Desde, DateOnly Hasta, string Tipo, string Descripcion,
    string? Responsable, DateTime RegistradoEn);
