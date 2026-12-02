using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Seguridad;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ControlMarcacion.Web.Controllers;

/// <summary>
/// Tareo diario: ejecución del motor de cálculo y consulta del resultado.
/// </summary>
[Authorize(Roles = $"{RolesSistema.Coordinador},{RolesSistema.Administrador}")]
public sealed class AsistenciaController(
    IServicioCalculoTareo servicio,
    IServicioPeriodos periodos,
    IServicioAjusteRefrigerio ajustesRefrigerio,
    IServicioVersionesTareo versiones,
    IServicioExportacionTareoHistorico exportacionHistorica,
    IConsultaCatalogos catalogos) : Controller
{
    /// <summary>Trabajadores por página del listado del tareo.</summary>
    /// <remarks>
    /// Un periodo mensual son decenas de miles de filas (trabajadores × días), así que la
    /// pantalla tiene que paginar: con 200 trabajadores son 6 000 filas de un HTML que el
    /// equipo de planta no termina de pintar.
    ///
    /// La unidad es el <b>trabajador</b> y no la fila: diez personas de un mes son unas
    /// 310 filas, un tamaño de página razonable, y sobre todo ninguna aparece con el mes
    /// partido entre dos páginas. Ver <c>FiltroTareo.TamanioPagina</c>.
    /// </remarks>
    private const int TrabajadoresPorPagina = 10;

    [HttpGet]
    public async Task<IActionResult> Index(
        long? periodoId,
        EstadoTareo? estado,
        string? busqueda,
        int pagina,
        CancellationToken cancelacion)
    {
        var lista = await periodos.ListarAsync(incluirInactivos: false, cancelacion).ConfigureAwait(false);

        // Sin periodo elegido se toma el más reciente: es lo que el usuario quiere ver
        // el 99 % de las veces, y evita una pantalla vacía en el primer ingreso.
        // La lista viene ordenada por fecha de inicio descendente.
        var seleccionado = periodoId ?? (lista.Count > 0 ? lista[0].Id : null);

        if (seleccionado is null)
        {
            return View(new TareoVm { Periodos = lista, Estado = estado, Busqueda = busqueda });
        }

        var filtro = new FiltroTareo
        {
            PeriodoId = seleccionado,
            Estado = estado,
            Busqueda = busqueda,
            Pagina = Math.Max(pagina, 1),
            TamanioPagina = TrabajadoresPorPagina
        };

        var modelo = new TareoVm
        {
            Periodos = lista,
            PeriodoId = seleccionado,
            Estado = estado,
            Busqueda = busqueda,
            Resultado = await servicio.ListarPorTrabajadorAsync(filtro, cancelacion).ConfigureAwait(false),
            Resumen = await servicio.ResumirAsync(filtro, cancelacion).ConfigureAwait(false),
            // Solo en un periodo abierto: uno cerrado no se recalcula, y avisar de algo que no se
            // puede hacer sería ruido. Es una consulta, no escribe nada.
            Afectados = lista.Any(p => p.Id == seleccionado && p.EstaAbierto)
                ? await servicio.DetectarAfectadosAsync(seleccionado.Value, cancelacion).ConfigureAwait(false)
                : TareosAfectados.Ninguno,
            Liquidacion = await servicio
                .LiquidarPeriodoAsync(seleccionado.Value, cancelacion)
                .ConfigureAwait(false)
        };

        // F2.1.2-cierre: ajustes de refrigerio vigentes del periodo, indexados por
        // (trabajador, fecha), para que la vista pueda mostrar el valor actual y permitir
        // edición directa desde el detalle del día.
        var ajustes = await ajustesRefrigerio
            .ListarPorPeriodoAsync(seleccionado.Value, cancelacion)
            .ConfigureAwait(false);

        ViewBag.AjustesRefrigerio = ajustes
            .Where(a => a.Estado == EstadoAjusteRefrigerio.Aprobado && !a.RequiereRevision)
            .ToDictionary(a => (a.TrabajadorId, a.Fecha), a => a);

        return View(modelo);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Recalcular(long periodoId, CancellationToken cancelacion)
    {
        try
        {
            var usuario = User.Identity?.Name ?? "sistema";

            var resultado = await servicio
                .RecalcularPeriodoAsync(periodoId, usuario, cancelacion)
                .ConfigureAwait(false);

            TempData["Mensaje"] =
                $"Periodo {resultado.PeriodoCodigo} recalculado: {resultado.DiasCalculados} día(s) " +
                $"de {resultado.TrabajadoresProcesados} trabajador(es). " +
                $"{resultado.DiasCreados} creado(s), {resultado.DiasActualizados} actualizado(s).";
        }
        catch (PeriodoCerradoException excepcion)
        {
            TempData["Error"] = excepcion.Message;
        }
        catch (RecursoNoEncontradoException)
        {
            return NotFound();
        }

        return RedirectToAction(nameof(Index), new { periodoId });
    }

    // ------------------------------------------------------------------
    // Versiones finales (F5-B5): consulta, comparación y descarga
    // ------------------------------------------------------------------

    /// <summary>
    /// Versiones finales congeladas de una planta y un periodo, y la comparación de dos de ellas.
    /// </summary>
    /// <remarks>
    /// Solo lee las versiones congeladas: no recalcula el tareo ni consulta el padrón vivo, y no escribe. Cada
    /// consulta valida el acceso a la planta en el servicio; aquí además se descarta una comparación cuyas
    /// versiones no correspondan a la planta y el periodo elegidos.
    /// </remarks>
    [HttpGet]
    public async Task<IActionResult> Versiones(
        long? periodoId,
        long? plantaId,
        long? anterior,
        long? nueva,
        UnidadTiempoComparacion unidad,
        int pagina,
        CancellationToken cancelacion,
        long? generada = null,
        bool creada = false)
    {
        var listaPeriodos = await periodos.ListarAsync(incluirInactivos: false, cancelacion).ConfigureAwait(false);
        var plantas = await catalogos.PlantasAsync(null, cancelacion).ConfigureAwait(false);

        var periodo = periodoId ?? (listaPeriodos.Count > 0 ? listaPeriodos[0].Id : null);

        // Con una sola planta visible no hay nada que elegir.
        var planta = plantaId ?? (plantas.Count == 1 ? plantas[0].Id : null);

        IReadOnlyList<VersionTareoResumen> lista = [];
        ComparacionVersionesDto? comparacion = null;
        VersionTareoResumen? versionGenerada = null;
        AdvertenciasVersionTareo? advertencias = null;
        var detalle = ResultadoPaginado.Vacio<ControlMarcacion.Domain.Asistencia.Versiones.DiferenciaDiaTareo>(
            VersionesTareoVm.DiferenciasPorPagina);

        if (planta is { } p && periodo is { } per)
        {
            try
            {
                lista = await versiones.ListarAsync(p, per, cancelacion).ConfigureAwait(false);

                // Resultado de «Generar Excel final»: solo si la versión pertenece a la planta y el periodo elegidos.
                if (generada is { } g && lista.FirstOrDefault(v => v.Id == g) is { } encontrada)
                {
                    versionGenerada = encontrada;
                    advertencias = await versiones.AdvertenciasAsync(g, cancelacion).ConfigureAwait(false);
                }

                if (anterior is { } a && nueva is { } n)
                {
                    var resultado = await versiones.CompararAsync(a, n, cancelacion).ConfigureAwait(false);

                    if (resultado.Anterior.PlantaId != p || resultado.Anterior.PeriodoId != per)
                    {
                        throw new ReglaNegocioException(
                            "Las versiones elegidas no corresponden a la planta y el periodo seleccionados.");
                    }

                    comparacion = resultado;
                    var diferencias = resultado.Comparacion.Diferencias;
                    var paginaActual = Math.Max(pagina, 1);
                    detalle = new ResultadoPaginado<ControlMarcacion.Domain.Asistencia.Versiones.DiferenciaDiaTareo>(
                        [.. diferencias.Skip((paginaActual - 1) * VersionesTareoVm.DiferenciasPorPagina)
                            .Take(VersionesTareoVm.DiferenciasPorPagina)],
                        diferencias.Count,
                        paginaActual,
                        VersionesTareoVm.DiferenciasPorPagina);
                }
            }
            catch (ReglaNegocioException excepcion)
            {
                TempData["Error"] = excepcion.Message;
            }
            catch (RecursoNoEncontradoException)
            {
                TempData["Error"] = "Una de las versiones elegidas no existe.";
            }
        }

        return View(new VersionesTareoVm
        {
            Periodos = listaPeriodos,
            Plantas = plantas,
            PeriodoId = periodo,
            PlantaId = planta,
            Versiones = lista,
            Anterior = comparacion?.Anterior.Id ?? anterior,
            Nueva = comparacion?.Nueva.Id ?? nueva,
            Unidad = unidad,
            Comparacion = comparacion,
            Detalle = detalle,
            Generada = versionGenerada,
            GeneradaEsNueva = creada,
            Advertencias = advertencias
        });
    }

    /// <summary>
    /// Descarga el Excel histórico de una versión. El servicio valida el acceso a la planta, verifica la integridad
    /// de lo guardado y arma el libro solo con datos congelados; aquí no se recalcula ni se escribe nada.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> DescargarVersion(
        long versionId,
        long? periodoId,
        long? plantaId,
        CancellationToken cancelacion)
    {
        try
        {
            var archivo = await exportacionHistorica
                .ExportarVersionAsync(versionId, User.Identity?.Name ?? "sistema", cancelacion)
                .ConfigureAwait(false);

            return File(
                archivo.Contenido,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                archivo.NombreArchivo);
        }
        catch (RecursoNoEncontradoException)
        {
            return NotFound();
        }
        catch (ReglaNegocioException excepcion)
        {
            TempData["Error"] = excepcion.Message;
            return RedirectToAction(nameof(Versiones), new { periodoId, plantaId });
        }
    }

    /// <summary>
    /// «Generar Excel final»: congela el tareo ya calculado de una planta y un periodo como la versión siguiente
    /// —o devuelve la última si no hubo cambios materiales— y lleva a la pantalla desde donde se descarga su Excel.
    /// </summary>
    /// <remarks>
    /// No recalcula: si el tareo no está al día el servicio lo rechaza y se pide recalcular. Los días pendientes no
    /// bloquean; se congelan como están y se informan. El acceso por planta lo valida el servicio.
    /// </remarks>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GenerarExcelFinal(
        long periodoId,
        long plantaId,
        string? motivo,
        CancellationToken cancelacion)
    {
        try
        {
            var existentes = await versiones.ListarAsync(plantaId, periodoId, cancelacion).ConfigureAwait(false);
            var motivoLimpio = motivo?.Trim();

            if (string.IsNullOrEmpty(motivoLimpio))
            {
                if (existentes.Count > 0)
                {
                    throw new ReglaNegocioException(
                        "Indique qué cambió respecto de la versión anterior: queda como motivo de la nueva versión.");
                }

                motivoLimpio = "Primera versión final del periodo";
            }

            var resultado = await versiones.GenerarOReutilizarAsync(
                    new GenerarVersionTareoRequest { PlantaId = plantaId, PeriodoId = periodoId, Motivo = motivoLimpio },
                    User.Identity?.Name ?? "sistema",
                    cancelacion)
                .ConfigureAwait(false);

            return RedirectToAction(
                nameof(Versiones),
                new { periodoId, plantaId, generada = resultado.Version.Id, creada = resultado.Creada });
        }
        catch (RecursoNoEncontradoException)
        {
            return NotFound();
        }
        catch (ReglaNegocioException excepcion)
        {
            TempData["Error"] = excepcion.Message;
            return RedirectToAction(nameof(Versiones), new { periodoId, plantaId });
        }
    }
}
