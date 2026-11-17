using ControlMarcacion.Domain.Comun;

namespace ControlMarcacion.Domain.Asistencia;

/// <summary>
/// Corrección autorizada del descuento de refrigerio para un trabajador y una fecha.
/// </summary>
/// <remarks>
/// <para>
/// Es un registro propio (no una fila de <c>Justificacion</c>) para no colisionar con el
/// índice único <c>(trabajador_id, fecha)</c> de esa tabla y permitir que el ajuste
/// coexista con otras justificaciones del mismo día (tardanza perdonada, movilidad,
/// permiso parcial).
/// </para>
/// <para>
/// El <see cref="MinutosDescuentoCorregido"/> <b>reemplaza</b> el descuento automático en
/// el cálculo, nunca se suma. El <see cref="MinutosDescuentoAutomatico"/> se guarda al
/// registrarlo para dejar constancia de qué habría descontado el motor sin intervención.
/// </para>
/// </remarks>
public class AjusteRefrigerio : EntidadBase
{
    public long TrabajadorId { get; set; }
    public long PeriodoId { get; set; }
    public DateOnly Fecha { get; set; }

    /// <summary>Descuento que habría aplicado el motor sin este ajuste. Trazabilidad.</summary>
    public int? MinutosDescuentoAutomatico { get; set; }

    /// <summary>Descuento autorizado, entre 0 y 45. Reemplaza al automático.</summary>
    public int MinutosDescuentoCorregido { get; set; }

    public EstadoAjusteRefrigerio Estado { get; set; } = EstadoAjusteRefrigerio.Solicitado;

    public string Motivo { get; set; } = null!;
    public string RegistradoPorUsuario { get; set; } = null!;
    public DateTime RegistradoEn { get; set; }
    public string? ResueltaPorUsuario { get; set; }
    public DateTime? ResueltaEn { get; set; }
    public string? MotivoResolucion { get; set; }
    public string? RutaDocumentoSustento { get; set; }

    /// <summary>Concurrencia optimista.</summary>
    public int Version { get; set; }

    /// <summary>
    /// Entrada real de la jornada en el momento en que el ajuste se aprobó. Si al recalcular
    /// cambió (nuevas marcaciones, regularización posterior), el ajuste queda desactualizado
    /// y <see cref="RequiereRevision"/> pasa a verdadero.
    /// </summary>
    public DateTime? EntradaRealAlAprobar { get; set; }

    /// <summary>Salida real de la jornada al aprobar. Igual sentido que la entrada.</summary>
    public DateTime? SalidaRealAlAprobar { get; set; }

    /// <summary>
    /// Turno vigente el día que se aprobó el ajuste. Un cambio posterior (rotación,
    /// reasignación) invalida el ajuste porque la ventana y el umbral podrían ser otros.
    /// </summary>
    public long? TurnoIdAlAprobar { get; set; }

    /// <summary>
    /// El contexto del día cambió desde que se aprobó el ajuste. Mientras sea verdadero, el
    /// motor no lo aplica: un coordinador debe reaprobar explícitamente.
    /// </summary>
    public bool RequiereRevision { get; set; }
}

public enum EstadoAjusteRefrigerio
{
    Solicitado = 1,
    Aprobado = 3,
    Rechazado = 4,
    Cancelado = 5
}
