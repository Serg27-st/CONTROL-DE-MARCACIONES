using ControlMarcacion.Application.MarcacionesProvisionales.Dto;

namespace ControlMarcacion.Application.MarcacionesProvisionales;

public interface IServicioConsultaMarcacionProvisional
{
    /// <summary>
    /// Modo A (por equipo): universo tomado de <c>AsignacionMarcador</c> para ese equipo
    /// y rango. Preserva IDs de marcador sin trabajador identificado. No mezcla con equipos
    /// vecinos de la misma planta.
    /// </summary>
    Task<ResultadoConsultaProvisional> ConsultarAsync(
        long equipoId,
        DateOnly fechaInicio,
        DateOnly fechaFin,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Modo B (por planta completa): universo tomado de <c>Trabajador</c>/<c>PeriodoLaboral</c>
    /// filtrado por planta y vigencia laboral de cada fecha. Incluye trabajadores con DNI
    /// aunque no tengan asignación de marcador (<c>IdMarcador</c> queda vacío). Consulta
    /// marcaciones de todos los equipos de la planta, conservando IDs desconocidos y sin
    /// mezclar IDs iguales entre equipos distintos.
    /// </summary>
    Task<ResultadoConsultaProvisional> ConsultarPorPlantaAsync(
        long plantaId,
        DateOnly fechaInicio,
        DateOnly fechaFin,
        CancellationToken cancellationToken = default);
}
