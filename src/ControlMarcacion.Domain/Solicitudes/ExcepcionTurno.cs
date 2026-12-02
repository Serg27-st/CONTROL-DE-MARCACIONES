using ControlMarcacion.Domain.Comun;

namespace ControlMarcacion.Domain.Solicitudes;

public enum EstadoExcepcionTurno
{
    Autorizada = 1,
    Sustituida = 2,
    Anulada = 3
}

/// <summary>Turno individual autorizado con vigencia propia y pertenencia base intacta.</summary>
public sealed class ExcepcionTurno : EntidadBase
{
    public long TrabajadorId { get; set; }
    public long PeriodoLaboralId { get; set; }
    public long PlantaId { get; set; }
    public DateOnly FechaInicio { get; set; }
    public DateOnly FechaFin { get; set; }
    public long TurnoId { get; set; }
    public long? SolicitudOrigenId { get; set; }
    public string AutorizadoPorUsuario { get; set; } = null!;
    public DateTime AutorizadoEn { get; set; }
    public string MotivoAutorizacion { get; set; } = null!;
    public EstadoExcepcionTurno Estado { get; set; } = EstadoExcepcionTurno.Autorizada;
    public int Version { get; set; }
    public long? ReemplazaExcepcionId { get; set; }

    public bool EstaVigenteEn(DateOnly fecha) => Estado == EstadoExcepcionTurno.Autorizada
        && RangoTemporal.Contiene(FechaInicio, FechaFin, fecha);
}
