using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Seguridad;
using ControlMarcacion.Domain.Comun;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ControlMarcacion.Web.Controllers;

/// <summary>
/// Ajuste manual del descuento de refrigerio por trabajador y fecha.
/// </summary>
/// <remarks>
/// Pantalla simple dentro del flujo de asistencia. Reutiliza los roles del tareo:
/// <c>ADMINISTRADOR</c> registra el ajuste (queda <i>Solicitado</i>); <c>COORDINADOR</c>
/// aprueba, rechaza o registra directo (queda <i>Aprobado</i>). No hay vista propia de
/// listado — los ajustes aparecen en el día del tareo.
/// </remarks>
[Authorize(Roles = $"{RolesSistema.Coordinador},{RolesSistema.Administrador}")]
public sealed class AjustesRefrigerioController(
    IServicioAjusteRefrigerio servicio,
    ControlMarcacion.Application.Catalogos.IServicioPeriodos periodos) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(long? periodoId, CancellationToken cancelacion)
    {
        var lista = await periodos.ListarAsync(incluirInactivos: false, cancelacion)
            .ConfigureAwait(false);
        var periodo = periodoId
            ?? (lista.Count > 0 ? lista[0].Id : 0L);

        var ajustes = periodo > 0
            ? await servicio.ListarPorPeriodoAsync(periodo, cancelacion).ConfigureAwait(false)
            : [];

        ViewBag.Periodos = lista;
        ViewBag.PeriodoId = periodo;
        ViewBag.PuedeResolver = User.IsInRole(RolesSistema.Coordinador);
        return View(ajustes);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Registrar(
        RegistrarAjusteRefrigerioRequest datos,
        long? periodoId,
        CancellationToken cancelacion)
    {
        ArgumentNullException.ThrowIfNull(datos);

        if (!ModelState.IsValid)
        {
            TempData["Error"] = ModelState.Values
                .SelectMany(estado => estado.Errors)
                .Select(error => error.ErrorMessage)
                .FirstOrDefault(mensaje => !string.IsNullOrWhiteSpace(mensaje))
                ?? "Revise los datos del ajuste de refrigerio.";
            return RedirectToAction("Index", "Asistencia", new { periodoId });
        }

        var usuario = User.Identity?.Name ?? "sistema";

        try
        {
            // F2.1.2-cierre: edición directa. Coordinador y administrador aprueban en el
            // mismo paso; no hay segunda firma. La auditoría captura quién hizo el cambio.
            await servicio.RegistrarAsync(datos, usuario, apruebaDirectamente: true, cancelacion)
                .ConfigureAwait(false);

            TempData["Mensaje"] =
                "Refrigerio corregido. Recalcule el periodo para que el tareo lo refleje.";
        }
        catch (ReglaNegocioException ex) { TempData["Error"] = ex.Message; }
        catch (PeriodoCerradoException ex) { TempData["Error"] = ex.Message; }
        catch (RecursoNoEncontradoException) { return NotFound(); }

        return RedirectToAction("Index", "Asistencia", new { periodoId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = RolesSistema.Coordinador)]
    public async Task<IActionResult> Resolver(
        long id, bool aprueba, string? motivo, long? periodoId, CancellationToken cancelacion)
    {
        var usuario = User.Identity?.Name ?? "sistema";

        try
        {
            await servicio.ResolverAsync(id, aprueba, motivo, usuario, cancelacion)
                .ConfigureAwait(false);
            TempData["Mensaje"] = aprueba
                ? "Ajuste aprobado. Recalcule el periodo."
                : "Ajuste rechazado.";
        }
        catch (ReglaNegocioException ex) { TempData["Error"] = ex.Message; }
        catch (PeriodoCerradoException ex) { TempData["Error"] = ex.Message; }
        catch (RecursoNoEncontradoException) { return NotFound(); }

        return RedirectToAction("Index", "Asistencia", new { periodoId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancelar(long id, long? periodoId, CancellationToken cancelacion)
    {
        var usuario = User.Identity?.Name ?? "sistema";

        try
        {
            await servicio.CancelarAsync(id, usuario, cancelacion).ConfigureAwait(false);
            TempData["Mensaje"] = "Ajuste retirado.";
        }
        catch (ReglaNegocioException ex) { TempData["Error"] = ex.Message; }
        catch (RecursoNoEncontradoException) { return NotFound(); }

        return RedirectToAction("Index", "Asistencia", new { periodoId });
    }
}
