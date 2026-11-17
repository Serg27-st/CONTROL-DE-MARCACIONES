using System.Globalization;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.MarcacionesProvisionales;
using ControlMarcacion.Application.MarcacionesProvisionales.Dto;
using ControlMarcacion.Application.Seguridad;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ControlMarcacion.Web.Controllers;

[Authorize(Roles = $"{RolesSistema.Coordinador},{RolesSistema.Administrador}")]
public sealed class MarcacionesProvisionalesController(
    IServicioImportacionProvisional importacion,
    IServicioConsultaMarcacionProvisional consulta,
    IExportadorMarcacionesProvisionales exportador,
    IConsultaCatalogos catalogos) : Controller
{
    private const long TamanioMaximoBytes = 20 * 1024 * 1024;

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var vm = new MarcacionesProvisionalesVm
        {
            Equipos = await catalogos.EquiposActivosAsync(ct).ConfigureAwait(false),
            Plantas = await catalogos.PlantasAsync(null, ct).ConfigureAwait(false),
            Historial = await importacion.ListarImportacionesAsync().ConfigureAwait(false)
        };
        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(TamanioMaximoBytes)]
    public async Task<IActionResult> Importar(long equipoId, IFormFile? archivo)
    {
        if (archivo is null || archivo.Length == 0)
        {
            TempData["Error"] = "Seleccione un archivo.";
            return RedirectToAction(nameof(Index));
        }

        if (equipoId <= 0)
        {
            TempData["Error"] = "Seleccione el equipo marcador.";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            using var flujo = archivo.OpenReadStream();
            var resultado = await importacion.ImportarAsync(
                flujo,
                archivo.FileName,
                equipoId,
                User.Identity?.Name ?? "sistema").ConfigureAwait(false);

            TempData["Mensaje"] =
                $"Carga provisional completada: {resultado.FilasInsertadas} marcaciones insertadas" +
                (resultado.FilasRechazadas > 0 ? $", {resultado.FilasRechazadas} rechazadas" : "") + ".";
        }
        catch (ReglaNegocioException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Consulta(
        long equipoId,
        DateOnly fechaInicio,
        DateOnly fechaFin,
        CancellationToken ct)
    {
        if (equipoId <= 0)
        {
            TempData["Error"] = "Seleccione el equipo marcador.";
            return RedirectToAction(nameof(Index));
        }

        if (fechaInicio == default || fechaFin == default)
        {
            TempData["Error"] = "Debe indicar las fechas de inicio y fin.";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            var resultado = await consulta.ConsultarAsync(equipoId, fechaInicio, fechaFin, ct)
                .ConfigureAwait(false);

            var vm = new MarcacionesProvisionalesVm
            {
                Equipos = await catalogos.EquiposActivosAsync(ct).ConfigureAwait(false),
                Plantas = await catalogos.PlantasAsync(null, ct).ConfigureAwait(false),
                Historial = await importacion.ListarImportacionesAsync().ConfigureAwait(false),
                Modo = ModoConsultaPmv.Equipo,
                EquipoId = equipoId,
                FechaInicio = fechaInicio,
                FechaFin = fechaFin,
                Resultado = resultado
            };
            return View("Index", vm);
        }
        catch (ReglaNegocioException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction(nameof(Index));
        }
    }

    [HttpGet]
    public async Task<IActionResult> ConsultaPorPlanta(
        long plantaId,
        DateOnly fechaInicio,
        DateOnly fechaFin,
        CancellationToken ct)
    {
        if (plantaId <= 0)
        {
            TempData["Error"] = "Seleccione la unidad.";
            return RedirectToAction(nameof(Index));
        }

        if (fechaInicio == default || fechaFin == default)
        {
            TempData["Error"] = "Debe indicar las fechas de inicio y fin.";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            var resultado = await consulta.ConsultarPorPlantaAsync(plantaId, fechaInicio, fechaFin, ct)
                .ConfigureAwait(false);

            var vm = new MarcacionesProvisionalesVm
            {
                Equipos = await catalogos.EquiposActivosAsync(ct).ConfigureAwait(false),
                Plantas = await catalogos.PlantasAsync(null, ct).ConfigureAwait(false),
                Historial = await importacion.ListarImportacionesAsync().ConfigureAwait(false),
                Modo = ModoConsultaPmv.Planta,
                PlantaId = plantaId,
                FechaInicio = fechaInicio,
                FechaFin = fechaFin,
                Resultado = resultado
            };
            return View("Index", vm);
        }
        catch (ReglaNegocioException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction(nameof(Index));
        }
    }

    [HttpGet]
    public async Task<IActionResult> Exportar(
        long equipoId,
        DateOnly fechaInicio,
        DateOnly fechaFin,
        CancellationToken ct)
    {
        if (equipoId <= 0)
        {
            TempData["Error"] = "Seleccione el equipo marcador.";
            return RedirectToAction(nameof(Index));
        }

        if (fechaInicio == default || fechaFin == default)
        {
            TempData["Error"] = "Debe indicar las fechas de inicio y fin.";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            var resultado = await consulta.ConsultarAsync(equipoId, fechaInicio, fechaFin, ct)
                .ConfigureAwait(false);

            if (resultado.RangoExcedeMaximoExportacion)
            {
                TempData["Error"] = "El rango excede el máximo permitido para exportación (40 días).";
                return RedirectToAction(nameof(Index));
            }

            var equipos = await catalogos.EquiposActivosAsync(ct).ConfigureAwait(false);
            var equipo = equipos.FirstOrDefault(e => e.Id == equipoId);
            var plantaNombre = equipo?.Planta ?? string.Empty;
            var equipoDesc = equipo is not null
                ? $"{equipo.Codigo} - {equipo.Nombre}"
                : equipoId.ToString(CultureInfo.InvariantCulture);
            var alcance = new AlcanceExportacionProvisional(
                ModalidadExportacionProvisional.Equipo,
                plantaNombre,
                equipoDesc);

            var advertencias = ArmarAdvertencias(resultado);

            var contenido = exportador.Exportar(
                resultado.Jornadas,
                alcance,
                fechaInicio,
                fechaFin,
                User.Identity?.Name,
                advertencias);

            var codigoEquipo = equipo?.Codigo ?? "EQ";
            var nombreArchivo = $"Marcaciones_{codigoEquipo}_{fechaInicio:yyyyMMdd}_{fechaFin:yyyyMMdd}.xlsx";

            return File(
                contenido,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                nombreArchivo);
        }
        catch (ReglaNegocioException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction(nameof(Index));
        }
    }

    [HttpGet]
    public async Task<IActionResult> ExportarPorPlanta(
        long plantaId,
        DateOnly fechaInicio,
        DateOnly fechaFin,
        CancellationToken ct)
    {
        if (plantaId <= 0)
        {
            TempData["Error"] = "Seleccione la unidad.";
            return RedirectToAction(nameof(Index));
        }

        if (fechaInicio == default || fechaFin == default)
        {
            TempData["Error"] = "Debe indicar las fechas de inicio y fin.";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            var resultado = await consulta.ConsultarPorPlantaAsync(plantaId, fechaInicio, fechaFin, ct)
                .ConfigureAwait(false);

            if (resultado.RangoExcedeMaximoExportacion)
            {
                TempData["Error"] = "El rango excede el máximo permitido para exportación (40 días).";
                return RedirectToAction(nameof(Index));
            }

            var plantas = await catalogos.PlantasAsync(null, ct).ConfigureAwait(false);
            var planta = plantas.FirstOrDefault(p => p.Id == plantaId);
            var plantaNombre = planta?.Nombre ?? plantaId.ToString(CultureInfo.InvariantCulture);

            var alcance = new AlcanceExportacionProvisional(
                ModalidadExportacionProvisional.Planta,
                plantaNombre,
                null);

            var advertencias = ArmarAdvertencias(resultado);

            // El exportador recibe TODAS las jornadas del servicio (incluidas las
            // de trabajadores sin marcación), sin reutilizar el filtro de la vista.
            var contenido = exportador.Exportar(
                resultado.Jornadas,
                alcance,
                fechaInicio,
                fechaFin,
                User.Identity?.Name,
                advertencias);

            var codigoPlanta = SanearNombreArchivo(plantaNombre);
            var nombreArchivo = $"Marcaciones_Unidad_{codigoPlanta}_{fechaInicio:yyyyMMdd}_{fechaFin:yyyyMMdd}.xlsx";

            return File(
                contenido,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                nombreArchivo);
        }
        catch (ReglaNegocioException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction(nameof(Index));
        }
    }

    private static List<string>? ArmarAdvertencias(ResultadoConsultaProvisional resultado)
    {
        if (!resultado.AdvertenciaRangoExcesivo)
        {
            return null;
        }

        return ["El rango consultado supera los 30 días recomendados."];
    }

    private static string SanearNombreArchivo(string valor)
    {
        if (string.IsNullOrWhiteSpace(valor))
        {
            return "PLANTA";
        }

        var invalidos = Path.GetInvalidFileNameChars();
        var buffer = new char[valor.Length];
        for (var i = 0; i < valor.Length; i++)
        {
            buffer[i] = Array.IndexOf(invalidos, valor[i]) >= 0 || char.IsWhiteSpace(valor[i])
                ? '_'
                : valor[i];
        }
        return new string(buffer);
    }
}
