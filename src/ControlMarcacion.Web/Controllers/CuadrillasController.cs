using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ControlMarcacion.Domain.Catalogos;
using Microsoft.AspNetCore.DataProtection;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Personal;
using ControlMarcacion.Application.Personal.Dto;
using ControlMarcacion.Application.Seguridad;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace ControlMarcacion.Web.Controllers;

/// <summary>
/// Cuadrillas que rotan de turno: su ciclo y quiénes las integran.
/// </summary>
/// <remarks>
/// Reemplaza el trámite de cada quincena —editar ficha por ficha el turno de cada obrero que
/// rota— por programar una vez el ciclo de la cuadrilla. El turno de cada día sale de ahí,
/// sin que nadie tenga que aplicarlo.
/// </remarks>
[Authorize(Roles = $"{RolesSistema.Coordinador},{RolesSistema.Administrador}")]
public sealed class CuadrillasController(
    IServicioCuadrillas servicio,
    ServicioTrabajadores personal,
    IConsultaCatalogos catalogos,
    ILogger<CuadrillasController> logger,
    IDataProtectionProvider proteccion) : Controller
{
    private static readonly Action<ILogger, string, Exception?> RegistrarModelStateInvalido =
        LoggerMessage.Define<string>(
            LogLevel.Warning,
            new EventId(1, nameof(RegistrarModelStateInvalido)),
            "Programación de cuadrilla rechazada por ModelState: {Errores}");

    private readonly IDataProtector comprobantes = proteccion.CreateProtector("Cuadrillas.Revision.C3");

    private static DateOnly Hoy => DateOnly.FromDateTime(DateTime.Now);

    [HttpGet]
    public async Task<IActionResult> Index(bool incluirInactivas, string? buscar, long? plantaId, string? estado,
        CancellationToken cancelacion)
    {
        var estadoElegido = estado is "bajas" or "todas" ? estado : incluirInactivas ? "todas" : "activas";
        var filas = await servicio.ListarAsync(Hoy, estadoElegido != "activas", cancelacion).ConfigureAwait(false);
        var texto = buscar?.Trim();
        var busqueda = NormalizarBusqueda(texto ?? "");
        return View(new ListaCuadrillasVm
        {
            Cuadrillas = filas.Where(c => (plantaId == null || c.PlantaId == plantaId)
                && (estadoElegido != "bajas" || !c.Activo)
                && (busqueda.Length == 0 || Coincide(c.Codigo, busqueda) || Coincide(c.Nombre, busqueda))).ToList(),
            Buscar = texto, PlantaId = plantaId, Estado = estadoElegido, Hoy = Hoy,
            Plantas = await servicio.PlantasAsync(cancelacion).ConfigureAwait(false)
        });
    }

    private static bool Coincide(string valor, string texto) =>
        NormalizarBusqueda(valor).Contains(texto, StringComparison.OrdinalIgnoreCase);

    private static string NormalizarBusqueda(string valor) => new(valor.Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());

    [HttpGet]
    public async Task<IActionResult> Editar(long? id, bool flujo, CancellationToken cancelacion)
    {
        var datos = new GuardarCuadrillaRequest { Activo = true };

        if (id is { } identificador)
        {
            var actual = await servicio.ObtenerAsync(identificador, Hoy, cancelacion).ConfigureAwait(false);

            if (actual is null)
            {
                return NotFound();
            }

            datos = new GuardarCuadrillaRequest
            {
                Id = actual.Id,
                Codigo = actual.Codigo,
                Nombre = actual.Nombre,
                PlantaId = actual.PlantaId,
                Activo = actual.Activo
            };
        }

        var modelo = new EditarCuadrillaVm
        {
            Datos = datos, Flujo = id is null || flujo,
            Rotacion = new ProgramarCuadrillaDatosVm { Desde = ProximoLunes(Hoy) }
        };
        if (id is { } grupo && flujo)
        {
            var actual = await servicio.ObtenerAsync(grupo, Hoy, cancelacion).ConfigureAwait(false);
            modelo.Rotacion = DatosRotacion(actual!);
        }
        await PrepararEditarAsync(modelo, cancelacion).ConfigureAwait(false);
        return View(modelo);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Guardar(EditarCuadrillaVm modelo, string? paso, CancellationToken cancelacion)
    {
        ArgumentNullException.ThrowIfNull(modelo);
        var actual = modelo.Datos.Id is { } idActual
            ? await servicio.ObtenerAsync(idActual, Hoy, cancelacion).ConfigureAwait(false) : null;
        if ((modelo.Datos.PlantaId > 0 && !(await servicio.PlantasAsync(cancelacion).ConfigureAwait(false))
                .Any(p => p.Id == modelo.Datos.PlantaId)) || (modelo.Datos.Id.HasValue && actual is null))
        {
            return NotFound();
        }
        if (actual is not null && modelo.Datos.Activo != actual.Activo)
        {
            ModelState.AddModelError(string.Empty, "Confirme las altas y bajas desde el listado de cuadrillas.");
            modelo.Datos = modelo.Datos with { Activo = actual.Activo };
        }
        if (modelo.EsNuevo)
        {
            modelo.Flujo = true;
        }
        if (paso == "opciones")
        {
            modelo.Comprobante = null;
            await PrepararEditarAsync(modelo, cancelacion).ConfigureAwait(false);
            return View("Editar", modelo);
        }
        if (paso == "revisar")
        {
            modelo.Comprobante = null;
        }
        if (modelo.Flujo)
        {
            TryValidateModel(modelo.Rotacion, nameof(modelo.Rotacion));
        }

        if (ModelState.IsValid)
        {
            try
            {
                if (!modelo.Flujo)
                {
                    var existente = await servicio.GuardarAsync(modelo.Datos, Usuario, cancelacion).ConfigureAwait(false);
                    TempData["Mensaje"] = "Datos de la cuadrilla guardados.";
                    return RedirectToAction(nameof(Detalle), new { id = existente });
                }

                var rotacion = MapearSolicitud(modelo.Rotacion, OperacionCuadrilla.Permanente) with
                    { CuadrillaId = modelo.Datos.Id ?? 0 };
                var orden = new { modelo.Datos, Rotacion = rotacion, Seleccion = modelo.TrabajadorIds.Order().Distinct().ToArray() };
                Task<RevisionCuadrillaDto> Revisar() => servicio.RevisarRotacionAsync(
                    rotacion, false, modelo.Datos, orden.Seleccion, cancelacion);
                if (string.IsNullOrEmpty(modelo.Comprobante))
                {
                    modelo.Revision = await Revisar().ConfigureAwait(false);
                    modelo.Comprobante = Emitir(orden, modelo.Revision);
                }
                else
                {
                    var id = await servicio.ConfirmarFlujoAsync(async () =>
                    {
                        Verificar(modelo.Confirma, modelo.Comprobante, orden, await Revisar().ConfigureAwait(false));
                        var grupo = await servicio.GuardarAsync(modelo.Datos, Usuario, cancelacion).ConfigureAwait(false);
                        await servicio.ProgramarAsync(rotacion with { CuadrillaId = grupo }, Usuario, cancelacion).ConfigureAwait(false);
                        if (orden.Seleccion.Length > 0)
                        {
                            await personal.AsignarCuadrillaAsync(new AsignarCuadrillaRequest
                            {
                                CuadrillaId = grupo, Desde = rotacion.Desde, TrabajadorIds = orden.Seleccion
                            }, Usuario, cancelacion).ConfigureAwait(false);
                        }
                        return grupo;
                    }, cancelacion).ConfigureAwait(false);
                    TempData["Mensaje"] = "Cuadrilla, rotación e integrantes guardados.";
                    return RedirectToAction(nameof(Detalle), new { id });
                }
            }
            catch (ReglaNegocioException excepcion) { ModelState.AddModelError(string.Empty, excepcion.Message); }
            catch (PeriodoCerradoException excepcion) { ModelState.AddModelError(string.Empty, excepcion.Message); }
            catch (RecursoNoEncontradoException) { return NotFound(); }
        }

        if (modelo.Revision is null)
        {
            modelo.Comprobante = null;
        }
        await PrepararEditarAsync(modelo, cancelacion).ConfigureAwait(false);
        return View("Editar", modelo);
    }

    private async Task PrepararEditarAsync(EditarCuadrillaVm modelo, CancellationToken cancelacion)
    {
        modelo.Plantas = await servicio.PlantasAsync(cancelacion).ConfigureAwait(false);
        modelo.Rotacion.Tramos = Completar(modelo.Rotacion.Tramos);
        if (modelo.Flujo && modelo.Plantas.Any(p => p.Id == modelo.Datos.PlantaId))
        {
            modelo.Turnos = await catalogos.TurnosAsync(modelo.Datos.PlantaId, cancelacion).ConfigureAwait(false);
            modelo.Candidatos = await personal.CandidatosParaCuadrillaAsync(modelo.Datos.Id, modelo.Datos.PlantaId,
                modelo.Rotacion.Desde ?? Hoy, cancelacion).ConfigureAwait(false);
        }
        modelo.Rotacion.Turnos = modelo.Turnos;
    }

    [HttpGet]
    public async Task<IActionResult> OpcionesEdicion(long? id, long plantaId, DateOnly fecha, CancellationToken cancelacion)
    {
        var plantas = await servicio.PlantasAsync(cancelacion).ConfigureAwait(false);
        if (!ModelState.IsValid || !plantas.Any(p => p.Id == plantaId)
            || (id is { } grupo && await servicio.ObtenerAsync(grupo, fecha, cancelacion).ConfigureAwait(false) is null))
        {
            return NotFound();
        }
        var turnos = await catalogos.TurnosAsync(plantaId, cancelacion).ConfigureAwait(false);
        var candidatos = await personal.CandidatosParaCuadrillaAsync(id, plantaId, fecha, cancelacion).ConfigureAwait(false);
        return Json(new { turnos, candidatos });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CambiarEstado(long id, bool activo, bool confirmar, CancellationToken cancelacion)
    {
        if (await servicio.ObtenerAsync(id, Hoy, cancelacion).ConfigureAwait(false) is null)
        {
            return NotFound();
        }
        if (!confirmar)
        {
            TempData["Error"] = "Confirme el cambio de estado.";
            return RedirectToAction(nameof(Index));
        }
        try
        {
            await servicio.CambiarEstadoAsync(id, activo, Usuario, cancelacion).ConfigureAwait(false);

            TempData["Mensaje"] = activo ? "Se reactivó la cuadrilla." : "Se dio de baja la cuadrilla.";
        }
        catch (ReglaNegocioException excepcion)
        {
            TempData["Error"] = excepcion.Message;
        }
        catch (RecursoNoEncontradoException)
        {
            return NotFound();
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Detalle(long id, DateOnly? fecha, string? seccion, CancellationToken cancelacion)
    {
        var modelo = await CargarDetalleAsync(id, fecha ?? Hoy, seccion, cancelacion).ConfigureAwait(false);
        return modelo is null ? NotFound() : View(modelo);
    }

    private async Task<DetalleCuadrillaVm?> CargarDetalleAsync(long id, DateOnly dias, string? seccion, CancellationToken cancelacion)
    {
        var cuadrilla = await servicio.ObtenerAsync(id, dias, cancelacion).ConfigureAwait(false);
        if (cuadrilla is null)
        {
            return null;
        }
        var panel = seccion is "rotacion" or "calendario" or "historial" ? seccion : "integrantes";
        return new DetalleCuadrillaVm
        {
            Cuadrilla = cuadrilla, Seccion = panel, FechaIntegrantes = dias, Hoy = Hoy,
            Programaciones = panel == "historial" ? await servicio.ProgramacionesAsync(id, cancelacion).ConfigureAwait(false) : [],
            Movimientos = panel == "historial" ? await servicio.MovimientosAsync(id, cancelacion).ConfigureAwait(false) : [],
            Jornadas = panel == "calendario" ? await servicio.CalendarioAsync(id, dias, cancelacion).ConfigureAwait(false) : [],
            Integrantes = panel == "integrantes" ? await personal.IntegrantesDeCuadrillaAsync(id, dias, cancelacion).ConfigureAwait(false) : [],
            Candidatos = panel == "integrantes" && cuadrilla.Activo
                ? await personal.CandidatosParaCuadrillaAsync(id, cuadrilla.PlantaId, dias, cancelacion).ConfigureAwait(false) : []
        };
    }

    [HttpGet]
    public async Task<IActionResult> Programar(long id, OperacionCuadrilla operacion, DateOnly? fecha, CancellationToken cancelacion)
    {
        var efectiva = fecha ?? ProximoLunes(Hoy);
        var cuadrilla = await servicio.ObtenerAsync(id, efectiva, cancelacion).ConfigureAwait(false);
        if (cuadrilla is null)
        {
            return NotFound();
        }
        var modelo = new ProgramarCuadrillaVm { Cuadrilla = cuadrilla, Datos = DatosRotacion(cuadrilla),
            Operacion = Enum.IsDefined(operacion) ? operacion : OperacionCuadrilla.Permanente };
        modelo.Datos.Desde = efectiva;
        await PrepararProgramarAsync(modelo, cancelacion).ConfigureAwait(false);
        return View(modelo);
    }

    [HttpGet]
    public async Task<IActionResult> OpcionesTraslado(long id, DateOnly fecha, CancellationToken cancelacion)
    {
        var cuadrilla = await servicio.ObtenerAsync(id, fecha, cancelacion).ConfigureAwait(false);
        if (!ModelState.IsValid || cuadrilla is not { Activo: true })
        {
            return NotFound();
        }
        return Json(await personal.IntegrantesDeCuadrillaAsync(id, fecha, cancelacion).ConfigureAwait(false));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Programar(ProgramarCuadrillaVm modelo, string? paso, CancellationToken cancelacion)
    {
        ArgumentNullException.ThrowIfNull(modelo);
        var id = modelo.Datos.CuadrillaId;
        var cuadrilla = await servicio.ObtenerAsync(id, Hoy, cancelacion).ConfigureAwait(false);
        if (cuadrilla is null)
        {
            return NotFound();
        }
        modelo.Cuadrilla = cuadrilla;
        if (paso is "opciones" or "revisar")
        {
            modelo.Comprobante = null;
        }
        if (!Enum.IsDefined(modelo.Operacion))
        {
            ModelState.AddModelError(nameof(modelo.Operacion), "Seleccione una operación válida.");
            modelo.Operacion = OperacionCuadrilla.Permanente;
        }
        if (paso == "opciones")
        {
            await PrepararProgramarAsync(modelo, cancelacion).ConfigureAwait(false);
            return View(modelo);
        }

        if (!ModelState.IsValid)
        {
            RegistrarModelStateInvalido(logger, string.Join(" | ", ModelState.Values.SelectMany(v => v.Errors)
                .Select(MensajeModelState)), null);
        }
        else
        {
            try
            {
                if (modelo.Operacion == OperacionCuadrilla.Traslado)
                {
                    if (modelo.Datos.Desde is not { } desde || modelo.Datos.Hasta is not { } hasta
                        || modelo.TrabajadorId <= 0 || modelo.DestinoId <= 0)
                    {
                        throw new ReglaNegocioException("Indique trabajador, destino y fechas inclusivas.");
                    }
                    var orden = new TrasladarTemporalmenteCuadrillaRequest(
                        modelo.TrabajadorId, id, modelo.DestinoId, desde, hasta, true, modelo.Motivo ?? "");
                    Task<RevisionCuadrillaDto> Revisar() => servicio.RevisarTrasladoAsync(orden, cancelacion);
                    if (await RevisarOConfirmarAsync(modelo, orden, Revisar, async () =>
                    {
                        var aplicado = await servicio.TrasladarTemporalmenteAsync(orden, Usuario, cancelacion).ConfigureAwait(false);
                        return $"Traslado registrado. {aplicado.DiasAfectados.Count} jornada(s) con diferencia efectiva en la programación.";
                    }, cancelacion).ConfigureAwait(false))
                    {
                        return RedirectToAction(nameof(Detalle), new { id, seccion = "historial" });
                    }
                }
                else
                {
                    var orden = MapearSolicitud(modelo.Datos, modelo.Operacion);
                    var sustituir = modelo.Operacion == OperacionCuadrilla.Sustitucion;
                    Task<RevisionCuadrillaDto> Revisar() => servicio.RevisarRotacionAsync(orden, sustituir, null, [], cancelacion);
                    if (await RevisarOConfirmarAsync(modelo, new { orden, sustituir }, Revisar, async () =>
                    {
                        if (sustituir)
                        {
                            var aplicado = await servicio.SustituirTemporalAsync(orden, true, Usuario, cancelacion).ConfigureAwait(false);
                            return $"Sustitución registrada. {aplicado.Conservados.Count} tramo(s) conservado(s).";
                        }
                        await servicio.ProgramarAsync(orden, Usuario, cancelacion).ConfigureAwait(false);
                        return "Rotación programada. Consulte la vigencia de los tareos del intervalo.";
                    }, cancelacion).ConfigureAwait(false))
                    {
                        return RedirectToAction(nameof(Detalle), new { id });
                    }
                }
            }
            catch (ReglaNegocioException excepcion) { ModelState.AddModelError(string.Empty, excepcion.Message); }
            catch (PeriodoCerradoException excepcion) { ModelState.AddModelError(string.Empty, excepcion.Message); }
            catch (RecursoNoEncontradoException) { return NotFound(); }
        }

        if (modelo.Revision is null)
        {
            modelo.Comprobante = null;
        }
        await PrepararProgramarAsync(modelo, cancelacion).ConfigureAwait(false);
        return View(modelo);
    }

    private async Task<bool> RevisarOConfirmarAsync(ProgramarCuadrillaVm modelo, object orden,
        Func<Task<RevisionCuadrillaDto>> revisar, Func<Task<string>> aplicar, CancellationToken cancelacion)
    {
        if (string.IsNullOrEmpty(modelo.Comprobante))
        {
            modelo.Revision = await revisar().ConfigureAwait(false);
            modelo.Comprobante = Emitir(orden, modelo.Revision);
            return false;
        }
        TempData["Mensaje"] = await servicio.ConfirmarFlujoAsync(async () =>
        {
            Verificar(modelo.Confirma, modelo.Comprobante, orden, await revisar().ConfigureAwait(false));
            return await aplicar().ConfigureAwait(false);
        }, cancelacion).ConfigureAwait(false);
        return true;
    }

    private async Task PrepararProgramarAsync(ProgramarCuadrillaVm modelo, CancellationToken cancelacion)
    {
        var cuadrilla = modelo.Cuadrilla;
        if (modelo.Operacion == OperacionCuadrilla.Traslado)
        {
            var fecha = modelo.Datos.Desde ?? Hoy;
            modelo.Destinos = (await servicio.ListarAsync(fecha, false, cancelacion).ConfigureAwait(false))
                .Where(c => c.Id != cuadrilla.Id && c.PlantaId == cuadrilla.PlantaId).ToList();
            modelo.Integrantes = await personal.IntegrantesDeCuadrillaAsync(cuadrilla.Id, fecha, cancelacion).ConfigureAwait(false);
        }
        else
        {
            modelo.Datos.Tramos = Completar(modelo.Datos.Tramos);
            modelo.Turnos = await catalogos.TurnosAsync(cuadrilla.PlantaId, cancelacion).ConfigureAwait(false);
            modelo.Datos.Turnos = modelo.Turnos;
        }
    }

    private static ProgramarCuadrillaDatosVm DatosRotacion(CuadrillaListaDto cuadrilla) => new()
    {
        CuadrillaId = cuadrilla.Id,
        Desde = ProximoLunes(Hoy),
        Modalidad = cuadrilla.ProgramacionVigente?.Modalidad,
        Tramos = Completar(cuadrilla.ProgramacionVigente?.Tramos.Select(t => new TramoProgramadoVm
            { Tipo = t.Tipo, TurnoId = t.TurnoId, Dias = t.Dias }).ToList() ?? [])
    };

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CorrerRotacion(CorrerRotacionRequest solicitud, bool confirmar, string? comprobante,
        string? paso, CancellationToken cancelacion)
    {
        ArgumentNullException.ThrowIfNull(solicitud);
        var modelo = await CargarDetalleAsync(solicitud.CuadrillaId, solicitud.Desde ?? Hoy, "rotacion", cancelacion)
            .ConfigureAwait(false);
        if (modelo is null)
        {
            return NotFound();
        }
        modelo.Desplazamiento = solicitud;
        if (!ModelState.IsValid)
        {
            return View(nameof(Detalle), modelo);
        }

        try
        {
            Task<RevisionCuadrillaDto> Revisar() => servicio.RevisarDesplazamientoAsync(solicitud, cancelacion);
            if (string.IsNullOrEmpty(comprobante) || paso == "revisar")
            {
                modelo.RevisionDesplazamiento = await Revisar().ConfigureAwait(false);
                modelo.ComprobanteDesplazamiento = Emitir(solicitud, modelo.RevisionDesplazamiento);
                return View(nameof(Detalle), modelo);
            }
            await servicio.ConfirmarFlujoAsync(async () =>
            {
                Verificar(confirmar, comprobante, solicitud, await Revisar().ConfigureAwait(false));
                await servicio.CorrerRotacionAsync(solicitud, Usuario, cancelacion).ConfigureAwait(false);
                return true;
            }, cancelacion).ConfigureAwait(false);

            var sentido = solicitud.Dias < 0 ? "adelantó" : "atrasó";

            TempData["Mensaje"] =
                $"Se {sentido} la rotación {Math.Abs(solicitud.Dias)} día(s) desde el " +
                $"{solicitud.Desde:dd/MM/yyyy}. Consulte la vigencia de los tareos del intervalo.";
            return RedirectToAction(nameof(Detalle), new { id = solicitud.CuadrillaId, seccion = "rotacion" });
        }
        catch (ReglaNegocioException excepcion)
        {
            ModelState.AddModelError(string.Empty, excepcion.Message);
        }
        catch (PeriodoCerradoException excepcion)
        {
            ModelState.AddModelError(string.Empty, excepcion.Message);
        }
        catch (RecursoNoEncontradoException)
        {
            return NotFound();
        }

        return View(nameof(Detalle), modelo);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SumarIntegrantes(
        [FromForm] long cuadrillaId,
        [FromForm] DateOnly? desde,
        [FromForm] long[] trabajadorIds,
        [FromForm] bool confirmar,
        [FromForm] string? comprobante,
        [FromForm] string? paso,
        CancellationToken cancelacion)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }

        var modelo = await CargarDetalleAsync(cuadrillaId, desde ?? Hoy, "integrantes", cancelacion).ConfigureAwait(false);
        if (modelo is null)
        {
            return NotFound();
        }
        modelo.SeleccionIntegrantes = trabajadorIds.Distinct().Order().ToList();
        var solicitud = new AsignarCuadrillaRequest
        {
            CuadrillaId = cuadrillaId,
            Desde = desde,
            TrabajadorIds = modelo.SeleccionIntegrantes.ToList()
        };

        try
        {
            if (desde is not { } fechaEfectiva)
            {
                throw new ReglaNegocioException("Indique desde qué fecha integran la cuadrilla.");
            }
            Task<RevisionCuadrillaDto> Revisar() => servicio.RevisarIntegrantesAsync(cuadrillaId, fechaEfectiva,
                solicitud.TrabajadorIds, cancelacion);
            if (string.IsNullOrEmpty(comprobante) || paso == "revisar")
            {
                modelo.RevisionIntegrantes = await Revisar().ConfigureAwait(false);
                modelo.ComprobanteIntegrantes = Emitir(solicitud, modelo.RevisionIntegrantes);
                return View(nameof(Detalle), modelo);
            }
            var sumados = await servicio.ConfirmarFlujoAsync(async () =>
            {
                Verificar(confirmar, comprobante, solicitud, await Revisar().ConfigureAwait(false));
                return await personal.AsignarCuadrillaAsync(solicitud, Usuario, cancelacion).ConfigureAwait(false);
            }, cancelacion).ConfigureAwait(false);

            TempData["Mensaje"] = sumados == 0
                ? "No hubo cambios: esas personas ya integraban la cuadrilla desde esa fecha."
                : $"Se sumaron {sumados} persona(s) a la cuadrilla desde el {solicitud.Desde:dd/MM/yyyy}. Consulte la vigencia de los tareos del intervalo.";
            return RedirectToAction(nameof(Detalle), new { id = solicitud.CuadrillaId, fecha = fechaEfectiva.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }
        catch (ReglaNegocioException excepcion)
        {
            ModelState.AddModelError(string.Empty, excepcion.Message);
        }
        catch (PeriodoCerradoException excepcion)
        {
            ModelState.AddModelError(string.Empty, excepcion.Message);
        }
        catch (RecursoNoEncontradoException)
        {
            return NotFound();
        }

        return View(nameof(Detalle), modelo);
    }

    // ------------------------------------------------------------------

    private string Usuario => User.Identity?.Name ?? "sistema";

    private static DateOnly ProximoLunes(DateOnly fecha) =>
        fecha.AddDays(((int)DayOfWeek.Monday - (int)fecha.DayOfWeek + 7) % 7);

    /// <summary>Rellena con filas vacías hasta las que ofrece el formulario.</summary>
    private static List<TramoProgramadoVm> Completar(List<TramoProgramadoVm> tramos)
    {
        while (tramos.Count < ProgramarCuadrillaVm.FilasDeTramo)
        {
            tramos.Add(new TramoProgramadoVm());
        }

        return tramos;
    }

    private static ProgramarCuadrillaRequest MapearSolicitud(ProgramarCuadrillaDatosVm datos, OperacionCuadrilla operacion)
    {
        PlantillaSemanalCuadrillaRequest? plantilla = null;
        if (datos.UsaPlantilla)
        {
            if (datos.TurnoDiurnoId is not { } dia || datos.TurnoNocturnoId is not { } noche)
            {
                throw new ReglaNegocioException("Seleccione los dos turnos de la plantilla semanal.");
            }
            plantilla = new PlantillaSemanalCuadrillaRequest(dia, noche, datos.DiaDescanso);
        }
        return new ProgramarCuadrillaRequest
        {
            CuadrillaId = datos.CuadrillaId, Desde = datos.Desde, Hasta = datos.Hasta, FechaAncla = datos.FechaAncla,
            Modalidad = plantilla is null ? datos.Modalidad : ModalidadProgramacionCuadrilla.Automatica,
            Fase = datos.Fase, PlantillaSemanal = plantilla,
            TipoVigencia = operacion is OperacionCuadrilla.Temporal or OperacionCuadrilla.Sustitucion
                ? TipoVigenciaProgramacionCuadrilla.Temporal : TipoVigenciaProgramacionCuadrilla.Habitual,
            Tramos = plantilla is null
                ? datos.Tramos.Where(t => t.Tipo == TipoTramoRotacion.Descanso || t.Dias.HasValue || t.TurnoId.HasValue)
                    .Select(t => new TramoProgramadoRequest { Tipo = t.Tipo, TurnoId = t.TurnoId, Dias = t.Dias }).ToList()
                : []
        };
    }

    private string Emitir(object orden, RevisionCuadrillaDto revision) =>
        comprobantes.Protect(Firma(orden, revision));

    private string Firma(object orden, RevisionCuadrillaDto revision) => Convert.ToHexString(
        SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Usuario, orden, revision.Huella })));

    private void Verificar(bool confirma, string comprobante, object orden, RevisionCuadrillaDto revision)
    {
        if (!confirma)
        {
            throw new ReglaNegocioException("Marque la confirmación explícita antes de guardar.");
        }
        try
        {
            if (comprobantes.Unprotect(comprobante) == Firma(orden, revision))
            {
                return;
            }
        }
        catch (CryptographicException) { }
        throw new ReglaNegocioException("La propuesta cambió desde la revisión. Vuelva a revisarla antes de confirmar.");
    }

    private static string MensajeModelState(ModelError error) =>
        !string.IsNullOrWhiteSpace(error.ErrorMessage)
            ? error.ErrorMessage
            : error.Exception?.GetBaseException().Message ?? "Error de validación sin detalle.";
}
