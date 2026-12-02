using ControlMarcacion.Domain.Comun;

namespace ControlMarcacion.Domain.Personal;

/// <summary>Procedencia de un traslado materializado en la línea de tiempo de membresía.</summary>
public sealed class TrasladoTemporalCuadrilla : EntidadBase
{
    public long TrabajadorId { get; set; }
    public long PlantaId { get; set; }
    public long PeriodoLaboralId { get; set; }
    public long CuadrillaOrigenId { get; set; }
    public long CuadrillaDestinoId { get; set; }
    public DateOnly Desde { get; set; }
    public DateOnly Hasta { get; set; }
    public DateOnly InicioOrigen { get; set; }
    public DateOnly? FinOrigen { get; set; }
    public long AsignacionOrigenId { get; set; }
    public long AsignacionDestinoId { get; set; }
    public long? AsignacionRetornoId { get; set; }
    public string AutorizadoPorUsuario { get; set; } = null!;
    public DateTime AutorizadoEn { get; set; }
    public string Motivo { get; set; } = null!;
    public string ImpactoJson { get; set; } = "[]";
}
