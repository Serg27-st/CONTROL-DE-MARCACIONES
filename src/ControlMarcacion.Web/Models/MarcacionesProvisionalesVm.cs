using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.MarcacionesProvisionales.Dto;

namespace ControlMarcacion.Web.Models;

public enum ModoConsultaPmv
{
    Equipo,
    Planta
}

public sealed class MarcacionesProvisionalesVm
{
    public IReadOnlyList<EquipoOpcionDto> Equipos { get; init; } = [];
    public IReadOnlyList<OpcionDto> Plantas { get; init; } = [];

    public ModoConsultaPmv Modo { get; init; } = ModoConsultaPmv.Equipo;
    public long? EquipoId { get; init; }
    public long? PlantaId { get; init; }
    public DateOnly? FechaInicio { get; init; }
    public DateOnly? FechaFin { get; init; }

    public ResultadoConsultaProvisional? Resultado { get; init; }

    public IReadOnlyList<ImportacionProvisionalListaDto> Historial { get; init; } = [];
}
