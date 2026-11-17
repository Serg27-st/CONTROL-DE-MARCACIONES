using System.ComponentModel.DataAnnotations;
using ControlMarcacion.Domain.Asistencia;

namespace ControlMarcacion.Application.Asistencia;

/// <summary>
/// Corrección autorizada del descuento de refrigerio para un trabajador y una fecha.
/// Reutiliza el ciclo de aprobación, la auditoría, la protección de periodos cerrados y el
/// recálculo del tareo que ya aplican las justificaciones.
/// </summary>
public interface IServicioAjusteRefrigerio
{
    /// <summary>
    /// Registra un ajuste. Si <paramref name="apruebaDirectamente"/> es verdadero (coordinador),
    /// queda <c>Aprobado</c> y dispara el recálculo de la jornada afectada. En caso contrario
    /// queda <c>Solicitado</c> y no modifica el tareo hasta que se apruebe.
    /// </summary>
    Task<long> RegistrarAsync(
        RegistrarAjusteRefrigerioRequest solicitud,
        string usuario,
        bool apruebaDirectamente,
        CancellationToken cancelacion = default);

    /// <summary>Aprueba o rechaza un ajuste pendiente. Solo coordinador.</summary>
    Task ResolverAsync(
        long id,
        bool aprueba,
        string? motivo,
        string usuario,
        CancellationToken cancelacion = default);

    /// <summary>Retira un ajuste propio aún no resuelto.</summary>
    Task CancelarAsync(long id, string usuario, CancellationToken cancelacion = default);

    /// <summary>Consulta el ajuste vigente (aprobado o solicitado) para un trabajador/fecha.</summary>
    Task<AjusteRefrigerio?> ObtenerVigenteAsync(
        long trabajadorId,
        DateOnly fecha,
        CancellationToken cancelacion = default);

    /// <summary>Lista los ajustes del periodo con trabajador para la pantalla de gestión.</summary>
    Task<IReadOnlyList<AjusteRefrigerioListaDto>> ListarPorPeriodoAsync(
        long periodoId,
        CancellationToken cancelacion = default);
}

public sealed record AjusteRefrigerioListaDto(
    long Id,
    long TrabajadorId,
    string Trabajador,
    DateOnly Fecha,
    int? MinutosDescuentoAutomatico,
    int MinutosDescuentoCorregido,
    EstadoAjusteRefrigerio Estado,
    bool RequiereRevision,
    string Motivo,
    string RegistradoPorUsuario,
    DateTime RegistradoEn,
    string? ResueltaPorUsuario,
    DateTime? ResueltaEn,
    string? MotivoResolucion);

public sealed record RegistrarAjusteRefrigerioRequest
{
    [Required] public long TrabajadorId { get; init; }
    [Required] public DateOnly Fecha { get; init; }

    [Range(0, 45, ErrorMessage = "El descuento corregido debe estar entre 0 y 45 minutos.")]
    public int MinutosDescuentoCorregido { get; init; }

    /// <summary>Descuento automático que habría aplicado el motor. Trazabilidad.</summary>
    public int? MinutosDescuentoAutomatico { get; init; }

    [Required]
    [StringLength(500, MinimumLength = 5)]
    public string Motivo { get; init; } = string.Empty;

    [StringLength(400)]
    public string? RutaDocumentoSustento { get; init; }
}
