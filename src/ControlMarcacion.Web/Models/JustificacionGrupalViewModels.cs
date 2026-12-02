using System.ComponentModel.DataAnnotations;
using System.Globalization;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Personal.Dto;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace ControlMarcacion.Web.Models;

/// <summary>
/// Modelo de la pantalla que arma y revisa una justificación grupal por movilidad
/// empresarial, antes de llamar a <see cref="Application.Solicitudes.IServicioSolicitudes.JustificarGrupalAsync"/>.
/// </summary>
/// <remarks>
/// El filtro del padrón (planta, turno, búsqueda) es el mismo <see cref="FiltroTrabajadores"/>
/// que usa <c>/Trabajadores</c>: no hay un segundo criterio de búsqueda de personal que
/// mantener sincronizado con el primero.
/// </remarks>
public sealed class JustificarGrupalVm
{
    public FiltroTrabajadores Filtro { get; set; } = new();

    public int Pagina { get; set; } = 1;

    public DateOnly Fecha { get; set; } = DateOnly.FromDateTime(DateTime.Now);

    public long? TipoAusenciaId { get; set; }

    public TimeOnly? HoraInicio { get; set; }

    public TimeOnly? HoraFin { get; set; }

    /// <summary>
    /// Motivo del grupo (p. ej. el problema de movilidad). Es el mismo campo obligatorio
    /// que exige <see cref="Application.Solicitudes.Dto.JustificarGrupalRequest.Motivo"/>:
    /// no hay un campo "observación" separado en el servicio.
    /// </summary>
    [StringLength(500, MinimumLength = 5, ErrorMessage = "El motivo debe tener entre 5 y 500 caracteres.")]
    public string? Motivo { get; set; }

    /// <summary>
    /// Ids de los trabajadores marcados hasta ahora, aunque no estén en la página que se
    /// está mostrando: el filtro y la paginación son del padrón, no de la selección.
    /// </summary>
    public List<long> TrabajadorIds { get; set; } = [];

    [BindNever]
    [ValidateNever]
    public IReadOnlyList<OpcionDto> Plantas { get; set; } = [];

    [BindNever]
    [ValidateNever]
    public IReadOnlyList<OpcionDto> Turnos { get; set; } = [];

    [BindNever]
    [ValidateNever]
    public IReadOnlyList<OpcionDto> TiposAusencia { get; set; } = [];

    [BindNever]
    [ValidateNever]
    public ResultadoPaginado<TrabajadorListaDto> Resultado { get; set; } =
        ResultadoPaginado.Vacio<TrabajadorListaDto>(20);

    /// <summary>
    /// Nombres de <see cref="TrabajadorIds"/>, para mostrar quién está seleccionado aunque
    /// alguno no esté en la página actual del padrón (quedó marcado en otra página).
    /// </summary>
    [BindNever]
    [ValidateNever]
    public IReadOnlyList<OpcionDto> Seleccionados { get; set; } = [];

    /// <summary>Filtros a conservar al cambiar de página del padrón (sin la selección).</summary>
    public Dictionary<string, string?> RutaFiltros() => new()
    {
        ["Filtro.Busqueda"] = Filtro.Busqueda,
        ["Filtro.PlantaId"] = Filtro.PlantaId?.ToString(CultureInfo.InvariantCulture),
        ["Filtro.TurnoId"] = Filtro.TurnoId?.ToString(CultureInfo.InvariantCulture),
        ["Fecha"] = Fecha.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["TipoAusenciaId"] = TipoAusenciaId?.ToString(CultureInfo.InvariantCulture),
        ["HoraInicio"] = HoraInicio?.ToString("HH:mm", CultureInfo.InvariantCulture),
        ["HoraFin"] = HoraFin?.ToString("HH:mm", CultureInfo.InvariantCulture),
        ["Motivo"] = Motivo,
        ["ids"] = TrabajadorIds.Count == 0
            ? null
            : string.Join(",", TrabajadorIds.Select(id => id.ToString(CultureInfo.InvariantCulture)))
    };

    /// <summary>Los mismos filtros, pero sin <paramref name="idAQuitar"/> de la selección.</summary>
    public Dictionary<string, string?> RutaFiltrosSinSeleccionado(long idAQuitar)
    {
        var restantes = TrabajadorIds.Where(id => id != idAQuitar).ToList();
        var ruta = RutaFiltros();
        ruta["ids"] = restantes.Count == 0
            ? null
            : string.Join(",", restantes.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        return ruta;
    }
}

/// <summary>
/// Resumen de confirmación: los nombres ya resueltos, para que la pantalla de revisión
/// no vuelva a mostrar solo números de ID antes de ejecutar algo irreversible.
/// </summary>
public sealed class ConfirmarJustificacionGrupalVm
{
    [Required(ErrorMessage = "Seleccione la fecha.")]
    public DateOnly Fecha { get; set; }

    [Required(ErrorMessage = "Seleccione el tipo de ausencia.")]
    public long TipoAusenciaId { get; set; }

    [Required(ErrorMessage = "Indique la hora de inicio.")]
    public TimeOnly HoraInicio { get; set; }

    [Required(ErrorMessage = "Indique la hora de fin.")]
    public TimeOnly HoraFin { get; set; }

    [Required(ErrorMessage = "Indique el motivo del grupo.")]
    [StringLength(500, MinimumLength = 5, ErrorMessage = "El motivo debe tener entre 5 y 500 caracteres.")]
    public string Motivo { get; set; } = string.Empty;

    [MinLength(1, ErrorMessage = "Seleccione al menos un trabajador.")]
    public List<long> TrabajadorIds { get; set; } = [];

    [BindNever]
    [ValidateNever]
    public string TipoAusenciaNombre { get; set; } = string.Empty;

    [BindNever]
    [ValidateNever]
    public IReadOnlyList<string> TrabajadoresNombres { get; set; } = [];
}
