namespace ControlMarcacion.Application.Catalogos.Dto;

public sealed record TrasladarTemporalmenteCuadrillaRequest(
    long TrabajadorId, long CuadrillaOrigenId, long CuadrillaDestinoId,
    DateOnly Desde, DateOnly Hasta, bool AutorizaTraslado, string Motivo);

public sealed record ImpactoTrasladoTemporalCuadrillaDto(DateOnly Fecha, bool PorContinuidadNocturna);

public sealed record ResultadoTrasladoTemporalCuadrilla(
    long Id, long TrabajadorId, long AsignacionDestinoId, long? AsignacionRetornoId,
    IReadOnlyList<ImpactoTrasladoTemporalCuadrillaDto> DiasAfectados);
