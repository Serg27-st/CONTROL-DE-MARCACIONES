using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Personal;
using ControlMarcacion.Application.Personal.Dto;
using ControlMarcacion.Application.Seguridad;
using ControlMarcacion.Application.Solicitudes;
using ControlMarcacion.Application.Solicitudes.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Solicitudes;
using ControlMarcacion.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ControlMarcacion.Web.Controllers;

/// <summary>
/// Solicitudes de ausencia: registro y ciclo de aprobación.
/// </summary>
/// <remarks>
/// Aprobar genera justificaciones, una por día cubierto; anular las retira. El
/// controlador no decide nada de eso: solo traduce HTTP hacia <see cref="IServicioSolicitudes"/>.
///
/// El atributo cubre <b>toda</b> la clase, incluidas Aprobar, Rechazar y Anular: aprobar una
/// solicitud escribe justificaciones que cambian el tareo, así que no es una acción de
/// consulta y no puede quedar abierta a cualquier autenticado.
/// </remarks>
[Authorize(Roles = $"{RolesSistema.Coordinador},{RolesSistema.Administrador},{RolesSistema.TrabajadorSocial}")]
public sealed class SolicitudesController(
    IServicioSolicitudes servicio,
    IConsultaTrabajadores consultaTrabajadores,
    IConsultaCatalogos catalogos,
    IServicioTiposAusencia servicioTiposAusencia) : Controller
{
    [HttpGet]
    [Authorize(Roles = $"{RolesSistema.Coordinador},{RolesSistema.Administrador}")]
    public async Task<IActionResult> CambiosTurno(CancellationToken cancelacion) =>
        View(await servicio.ListarCambiosTurnoAsync(cancelacion).ConfigureAwait(false));

    [HttpGet]
    [Authorize(Roles = $"{RolesSistema.Coordinador},{RolesSistema.Administrador}")]
    public async Task<IActionResult> CrearCambioTurno(CancellationToken cancelacion) =>
        View(new CambioTurnoVm
        {
            Datos = new GuardarCambioTurnoRequest { FechaEfectiva = DateOnly.FromDateTime(DateTime.Now) },
            Trabajadores = await servicio.TrabajadoresAsync(cancelacion).ConfigureAwait(false),
            Turnos = await servicio.TurnosAsync(cancelacion).ConfigureAwait(false)
        });

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = $"{RolesSistema.Coordinador},{RolesSistema.Administrador}")]
    public async Task<IActionResult> GuardarCambioTurno(
        CambioTurnoVm modelo,
        CancellationToken cancelacion)
    {
        if (ModelState.IsValid)
        {
            try
            {
                await servicio.GuardarCambioTurnoAsync(
                    modelo.Datos, User.Identity?.Name ?? "sistema", cancelacion).ConfigureAwait(false);
                TempData["Mensaje"] = "Cambio puntual registrado; espera aprobación de otro coordinador.";
                return RedirectToAction(nameof(CambiosTurno));
            }
            catch (ReglaNegocioException excepcion) { ModelState.AddModelError(string.Empty, excepcion.Message); }
            catch (PeriodoCerradoException excepcion) { ModelState.AddModelError(string.Empty, excepcion.Message); }
            catch (RecursoNoEncontradoException) { return NotFound(); }
        }

        modelo.Trabajadores = await servicio.TrabajadoresAsync(cancelacion).ConfigureAwait(false);
        modelo.Turnos = await servicio.TurnosAsync(cancelacion).ConfigureAwait(false);
        return View("CrearCambioTurno", modelo);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = RolesSistema.Coordinador)]
    public async Task<IActionResult> ResolverCambioTurno(
        long id,
        bool aprueba,
        string? motivo,
        CancellationToken cancelacion)
    {
        if (User.Identity?.Name is not { Length: > 0 } coordinador)
        {
            return Forbid();
        }
        try
        {
            await servicio.ResolverCambioTurnoAsync(
                id, aprueba, motivo, coordinador, cancelacion).ConfigureAwait(false);
            TempData["Mensaje"] = aprueba
                ? "Cambio aprobado, historial actualizado y jornada recalculada."
                : "Cambio de turno rechazado.";
        }
        catch (ReglaNegocioException excepcion) { TempData["Error"] = excepcion.Message; }
        catch (PeriodoCerradoException excepcion) { TempData["Error"] = excepcion.Message; }
        catch (RecursoNoEncontradoException) { return NotFound(); }
        return RedirectToAction(nameof(CambiosTurno));
    }

    [HttpGet]
    [Authorize(Roles = RolesSistema.Coordinador)]
    public async Task<IActionResult> ExcepcionVigente(long trabajadorId, DateOnly fecha, CancellationToken cancelacion)
    {
        if (!ModelState.IsValid || trabajadorId <= 0)
        {
            return BadRequest();
        }
        var excepcion = await servicio.ObtenerExcepcionVigenteAsync(trabajadorId, fecha, cancelacion)
            .ConfigureAwait(false);
        return excepcion is null ? NotFound() : Ok(excepcion);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = RolesSistema.Coordinador)]
    public async Task<IActionResult> SustituirExcepcionTurno(
        SustituirExcepcionTurnoRequest solicitud, CancellationToken cancelacion)
    {
        if (!ModelState.IsValid || User.Identity?.Name is not { Length: > 0 } coordinador)
        {
            return BadRequest();
        }
        try
        {
            var id = await servicio.SustituirExcepcionTurnoAsync(solicitud, coordinador, cancelacion).ConfigureAwait(false);
            return Ok(new { id });
        }
        catch (RecursoNoEncontradoException) { return NotFound(); }
        catch (ReglaNegocioException excepcion) { return BadRequest(excepcion.Message); }
        catch (PeriodoCerradoException excepcion) { return BadRequest(excepcion.Message); }
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        long? trabajadorId,
        EstadoSolicitud? estado,
        int pagina,
        CancellationToken cancelacion) =>
        View(new ListaSolicitudesVm
        {
            TrabajadorId = trabajadorId,
            Estado = estado,
            Pagina = pagina,
            Trabajadores = await servicio.TrabajadoresAsync(cancelacion).ConfigureAwait(false),
            Resultado = await servicio
                .ListarAsync(
                    new FiltroSolicitudes
                    {
                        TrabajadorId = trabajadorId,
                        Estado = estado,
                        // Sin página en la URL llega 0, que el servicio eleva a 1.
                        Pagina = pagina
                    },
                    cancelacion)
                .ConfigureAwait(false)
        });

    [HttpGet]
    public async Task<IActionResult> Crear(CancellationToken cancelacion) =>
        View(new EditarSolicitudVm
        {
            Datos = new GuardarSolicitudRequest { FechaInicio = DateOnly.FromDateTime(DateTime.Now) },
            Trabajadores = await servicio.TrabajadoresAsync(cancelacion).ConfigureAwait(false),
            TiposAusencia = await servicio.TiposAusenciaAsync(cancelacion).ConfigureAwait(false),
            PeriodosVacacionales = IServicioSolicitudes.GenerarPeriodosVacaciones()
        });

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Guardar(EditarSolicitudVm modelo, CancellationToken cancelacion)
    {
        ArgumentNullException.ThrowIfNull(modelo);

        if (ModelState.IsValid)
        {
            try
            {
                var usuario = User.Identity?.Name ?? "sistema";

                await servicio.GuardarAsync(modelo.Datos, usuario, cancelacion).ConfigureAwait(false);

                TempData["Mensaje"] = "Solicitud registrada correctamente.";

                return RedirectToAction(nameof(Index));
            }
            catch (ReglaNegocioException excepcion)
            {
                ModelState.AddModelError(string.Empty, excepcion.Message);
            }
            catch (RecursoNoEncontradoException)
            {
                return NotFound();
            }
        }

        modelo.Trabajadores = await servicio.TrabajadoresAsync(cancelacion).ConfigureAwait(false);
        modelo.TiposAusencia = await servicio.TiposAusenciaAsync(cancelacion).ConfigureAwait(false);
        modelo.PeriodosVacacionales = IServicioSolicitudes.GenerarPeriodosVacaciones();

        return View("Crear", modelo);
    }

    /// <summary>
    /// Formulario de la justificación grupal por movilidad empresarial: filtra el padrón,
    /// permite marcar varios trabajadores y arma los datos del permiso.
    /// </summary>
    /// <remarks>
    /// No duplica el filtro de personal: reutiliza <see cref="IConsultaTrabajadores.ListarAsync"/>
    /// con el mismo <see cref="FiltroTrabajadores"/> que usa <c>/Trabajadores</c>, paginado
    /// igual que el resto del sistema. La lista de tipos de ausencia se acota a los que
    /// tienen <see cref="ComportamientoAusencia.MovilidadEmpresarial"/>: es la única que
    /// tiene sentido ofrecer en esta pantalla, y el filtro lo decide el catálogo, no una
    /// lista de códigos a mano.
    /// </remarks>
    [HttpGet]
    [Authorize(Roles = $"{RolesSistema.Coordinador},{RolesSistema.Administrador}")]
    public async Task<IActionResult> JustificarGrupal(
        [FromQuery] FiltroTrabajadores filtro,
        int pagina,
        DateOnly? fecha,
        long? tipoAusenciaId,
        TimeOnly? horaInicio,
        TimeOnly? horaFin,
        string? motivo,
        string? ids,
        CancellationToken cancelacion)
    {
        var modelo = new JustificarGrupalVm
        {
            Filtro = filtro,
            Pagina = pagina <= 0 ? 1 : pagina,
            Fecha = fecha ?? DateOnly.FromDateTime(DateTime.Now),
            TipoAusenciaId = tipoAusenciaId,
            HoraInicio = horaInicio,
            HoraFin = horaFin,
            Motivo = motivo,
            TrabajadorIds = ParsearIds(ids)
        };

        await CargarCatalogosGrupalAsync(modelo, cancelacion).ConfigureAwait(false);

        modelo.Resultado = await consultaTrabajadores
            .ListarAsync(modelo.Filtro with { Pagina = modelo.Pagina }, cancelacion)
            .ConfigureAwait(false);

        modelo.Seleccionados = await ResolverSeleccionadosAsync(modelo.TrabajadorIds, cancelacion).ConfigureAwait(false);

        return View(modelo);
    }

    private async Task<IReadOnlyList<OpcionDto>> ResolverSeleccionadosAsync(
        List<long> trabajadorIds, CancellationToken cancelacion)
    {
        if (trabajadorIds.Count == 0)
        {
            return [];
        }

        var trabajadores = await servicio.TrabajadoresAsync(cancelacion).ConfigureAwait(false);
        var nombresPorId = trabajadores.ToDictionary(t => t.Id, t => t.Nombre);

        return trabajadorIds
            .Select(id => new OpcionDto(
                id, nombresPorId.TryGetValue(id, out var nombre) ? nombre : $"Trabajador #{id}"))
            .OrderBy(o => o.Nombre, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Los enlaces de paginación («Siguiente», «Anterior») son los del parcial
    /// genérico <c>_Paginacion</c> y no se tocan: viajan por querystring, así que la
    /// selección acumulada entre páginas del padrón va ahí también, como un único
    /// parámetro <c>ids</c> separado por comas en vez de un <c>TrabajadorIds</c> repetido
    /// por cada id (que esos enlaces no saben generar).
    /// </summary>
    private static List<long> ParsearIds(string? ids) =>
        string.IsNullOrWhiteSpace(ids)
            ? []
            : ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(texto => long.TryParse(texto, out var id) ? id : (long?)null)
                .Where(id => id is not null)
                .Select(id => id!.Value)
                .Distinct()
                .ToList();

    /// <summary>
    /// Resume la selección con nombres ya resueltos y pide confirmación antes de ejecutar
    /// nada: el paso intermedio que evita justificar al grupo equivocado por un clic.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = $"{RolesSistema.Coordinador},{RolesSistema.Administrador}")]
    public async Task<IActionResult> RevisarJustificacionGrupal(
        JustificarGrupalVm modelo,
        CancellationToken cancelacion)
    {
        ArgumentNullException.ThrowIfNull(modelo);

        var idsDistintos = modelo.TrabajadorIds.Distinct().ToList();

        if (idsDistintos.Count == 0)
        {
            ModelState.AddModelError(string.Empty, "Seleccione al menos un trabajador.");
        }

        if (modelo.TipoAusenciaId is null)
        {
            ModelState.AddModelError(string.Empty, "Seleccione el motivo (tipo de ausencia).");
        }

        if (modelo.HoraInicio is null || modelo.HoraFin is null)
        {
            ModelState.AddModelError(string.Empty, "Indique la hora de inicio y la hora de fin.");
        }
        else if (modelo.HoraFin <= modelo.HoraInicio)
        {
            ModelState.AddModelError(string.Empty, "La hora de fin debe ser posterior a la hora de inicio.");
        }

        if (string.IsNullOrWhiteSpace(modelo.Motivo) || modelo.Motivo.Trim().Length < 5)
        {
            ModelState.AddModelError(string.Empty, "El motivo debe tener al menos 5 caracteres.");
        }

        if (!ModelState.IsValid)
        {
            await CargarCatalogosGrupalAsync(modelo, cancelacion).ConfigureAwait(false);
            modelo.TrabajadorIds = idsDistintos;
            modelo.Resultado = await consultaTrabajadores.ListarAsync(
                modelo.Filtro with { Pagina = modelo.Pagina <= 0 ? 1 : modelo.Pagina },
                cancelacion).ConfigureAwait(false);
            modelo.Seleccionados = await ResolverSeleccionadosAsync(idsDistintos, cancelacion).ConfigureAwait(false);
            return View(nameof(JustificarGrupal), modelo);
        }

        var tipos = await servicioTiposAusencia.ListarAsync(incluirInactivos: false, cancelacion).ConfigureAwait(false);
        var tipo = tipos.SingleOrDefault(t => t.Id == modelo.TipoAusenciaId);

        if (tipo is null)
        {
            return NotFound();
        }

        var seleccionados = await ResolverSeleccionadosAsync(idsDistintos, cancelacion).ConfigureAwait(false);

        return View("ConfirmarJustificacionGrupal", new ConfirmarJustificacionGrupalVm
        {
            Fecha = modelo.Fecha,
            TipoAusenciaId = tipo.Id,
            HoraInicio = modelo.HoraInicio!.Value,
            HoraFin = modelo.HoraFin!.Value,
            Motivo = modelo.Motivo ?? string.Empty,
            TrabajadorIds = idsDistintos,
            TipoAusenciaNombre = tipo.Nombre,
            TrabajadoresNombres = seleccionados.Select(o => o.Nombre).ToList()
        });
    }

    /// <summary>
    /// Ejecuta la justificación grupal, en una sola llamada a
    /// <see cref="IServicioSolicitudes.JustificarGrupalAsync"/>. Todo o nada: si un
    /// trabajador no puede justificarse, la excepción lo dice y no se guarda ninguno.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = $"{RolesSistema.Coordinador},{RolesSistema.Administrador}")]
    public async Task<IActionResult> ConfirmarJustificacionGrupal(
        ConfirmarJustificacionGrupalVm modelo,
        CancellationToken cancelacion)
    {
        ArgumentNullException.ThrowIfNull(modelo);

        var idsDistintos = modelo.TrabajadorIds.Distinct().ToList();
        modelo.TrabajadorIds = idsDistintos;

        if (ModelState.IsValid)
        {
            try
            {
                var usuario = User.Identity?.Name ?? "sistema";

                var resultado = await servicio.JustificarGrupalAsync(
                    new JustificarGrupalRequest
                    {
                        TrabajadorIds = idsDistintos,
                        TipoAusenciaId = modelo.TipoAusenciaId,
                        Fecha = modelo.Fecha,
                        HoraInicio = modelo.HoraInicio,
                        HoraFin = modelo.HoraFin,
                        Motivo = modelo.Motivo
                    },
                    usuario,
                    cancelacion).ConfigureAwait(false);

                TempData["Mensaje"] =
                    $"Justificación grupal registrada: {resultado.Cantidad} trabajador(es) justificado(s) " +
                    "por movilidad empresarial. Recalcule el periodo para que el tareo las refleje.";

                return RedirectToAction(nameof(Index));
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
        }

        var tipos = await servicioTiposAusencia.ListarAsync(incluirInactivos: false, cancelacion).ConfigureAwait(false);
        modelo.TipoAusenciaNombre = tipos.SingleOrDefault(t => t.Id == modelo.TipoAusenciaId)?.Nombre
            ?? $"Tipo de ausencia #{modelo.TipoAusenciaId}";

        var seleccionados = await ResolverSeleccionadosAsync(idsDistintos, cancelacion).ConfigureAwait(false);
        modelo.TrabajadoresNombres = seleccionados.Select(o => o.Nombre).ToList();

        return View("ConfirmarJustificacionGrupal", modelo);
    }

    private async Task CargarCatalogosGrupalAsync(JustificarGrupalVm modelo, CancellationToken cancelacion)
    {
        modelo.Plantas = await catalogos.PlantasAsync(null, cancelacion).ConfigureAwait(false);
        modelo.Turnos = await catalogos.TurnosAsync(modelo.Filtro.PlantaId, cancelacion).ConfigureAwait(false);

        var tipos = await servicioTiposAusencia.ListarAsync(incluirInactivos: false, cancelacion).ConfigureAwait(false);
        modelo.TiposAusencia = tipos
            .Where(t => t.Comportamiento == ComportamientoAusencia.MovilidadEmpresarial)
            .Select(t => new OpcionDto(t.Id, t.Nombre))
            .ToList();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Aprobar(long id, CancellationToken cancelacion)
    {
        try
        {
            var usuario = User.Identity?.Name ?? "sistema";

            var resultado = await servicio.AprobarAsync(id, usuario, cancelacion).ConfigureAwait(false);

            if (!resultado.HuboOmisiones)
            {
                TempData["Mensaje"] =
                    $"Solicitud aprobada: se generaron {resultado.JustificacionesCreadas} justificación(es). " +
                    "Recalcule el periodo para que el tareo las refleje.";
            }
            else
            {
                var partes = new List<string>
                {
                    $"Solicitud aprobada con {resultado.JustificacionesCreadas} justificación(es) generada(s)." +
                    " Recalcule el periodo para que el tareo las refleje."
                };

                if (resultado.DiasEnPeriodoCerrado.Count > 0)
                {
                    partes.Add(
                        $"{resultado.DiasEnPeriodoCerrado.Count} día(s) cayeron en un periodo cerrado y " +
                        "no se justificaron: reabra el periodo si corresponde.");
                }

                if (resultado.DiasSinPeriodo.Count > 0)
                {
                    partes.Add(
                        $"{resultado.DiasSinPeriodo.Count} día(s) no pertenecen a ningún periodo registrado.");
                }

                if (resultado.DiasConJustificacionExistente.Count > 0)
                {
                    partes.Add(
                        $"{resultado.DiasConJustificacionExistente.Count} día(s) ya tenían otra " +
                        "justificación registrada y no se sobrescribieron.");
                }

                TempData["Error"] = string.Join(" ", partes);
            }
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

    /// <summary>
    /// Agrega el sustento que faltaba, para poder aprobar.
    /// </summary>
    /// <remarks>
    /// No es una edición de la solicitud: solo el documento que llegó después. Ver
    /// <c>IServicioSolicitudes.RegistrarSustentoAsync</c>.
    /// </remarks>
    [HttpGet]
    public async Task<IActionResult> RegistrarSustento(long id, CancellationToken cancelacion)
    {
        var solicitud = await servicio.ObtenerAsync(id, cancelacion).ConfigureAwait(false);

        if (solicitud is null)
        {
            return NotFound();
        }

        return View(new RegistrarSustentoVm
        {
            Id = solicitud.Id,
            Trabajador = solicitud.Trabajador,
            TipoAusencia = solicitud.TipoAusencia,
            FechaInicio = solicitud.FechaInicio,
            FechaFin = solicitud.FechaFin,
            Sustento = solicitud.Sustento ?? string.Empty
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RegistrarSustento(
        RegistrarSustentoVm modelo,
        CancellationToken cancelacion)
    {
        ArgumentNullException.ThrowIfNull(modelo);

        if (ModelState.IsValid)
        {
            try
            {
                await servicio
                    .RegistrarSustentoAsync(
                        modelo.Id,
                        modelo.Sustento,
                        modelo.RutaDocumentoSustento,
                        User.Identity?.Name ?? "sistema",
                        cancelacion)
                    .ConfigureAwait(false);

                TempData["Mensaje"] =
                    "Sustento registrado. La solicitud ya se puede aprobar.";

                return RedirectToAction(nameof(Index));
            }
            catch (ReglaNegocioException excepcion)
            {
                ModelState.AddModelError(string.Empty, excepcion.Message);
            }
            catch (RecursoNoEncontradoException)
            {
                return NotFound();
            }
        }

        // Al volver por validación fallida se repuebla el encabezado: no viaja en el POST
        // porque no es dato que el usuario edite, y sin él la pantalla saldría sin decir
        // de quién es la solicitud que se está sustentando.
        var actual = await servicio.ObtenerAsync(modelo.Id, cancelacion).ConfigureAwait(false);

        if (actual is null)
        {
            return NotFound();
        }

        modelo.Trabajador = actual.Trabajador;
        modelo.TipoAusencia = actual.TipoAusencia;
        modelo.FechaInicio = actual.FechaInicio;
        modelo.FechaFin = actual.FechaFin;

        return View("RegistrarSustento", modelo);
    }

    [HttpGet]
    public async Task<IActionResult> Rechazar(long id, CancellationToken cancelacion)
    {
        var solicitud = await servicio.ObtenerAsync(id, cancelacion).ConfigureAwait(false);

        if (solicitud is null)
        {
            return NotFound();
        }

        return View(new DecisionSolicitudVm
        {
            Id = solicitud.Id,
            Trabajador = solicitud.Trabajador,
            TipoAusencia = solicitud.TipoAusencia
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Rechazar(DecisionSolicitudVm modelo, CancellationToken cancelacion)
    {
        ArgumentNullException.ThrowIfNull(modelo);

        if (ModelState.IsValid)
        {
            try
            {
                var usuario = User.Identity?.Name ?? "sistema";

                await servicio.RechazarAsync(modelo.Id, modelo.Motivo, usuario, cancelacion).ConfigureAwait(false);

                TempData["Mensaje"] = "Solicitud rechazada.";

                return RedirectToAction(nameof(Index));
            }
            catch (ReglaNegocioException excepcion)
            {
                ModelState.AddModelError(string.Empty, excepcion.Message);
            }
            catch (RecursoNoEncontradoException)
            {
                return NotFound();
            }
        }

        return View("Rechazar", modelo);
    }

    [HttpGet]
    public async Task<IActionResult> Anular(long id, CancellationToken cancelacion)
    {
        var solicitud = await servicio.ObtenerAsync(id, cancelacion).ConfigureAwait(false);

        if (solicitud is null)
        {
            return NotFound();
        }

        return View(new DecisionSolicitudVm
        {
            Id = solicitud.Id,
            Trabajador = solicitud.Trabajador,
            TipoAusencia = solicitud.TipoAusencia
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Anular(DecisionSolicitudVm modelo, CancellationToken cancelacion)
    {
        ArgumentNullException.ThrowIfNull(modelo);

        if (ModelState.IsValid)
        {
            try
            {
                var usuario = User.Identity?.Name ?? "sistema";

                await servicio.AnularAsync(modelo.Id, modelo.Motivo, usuario, cancelacion).ConfigureAwait(false);

                TempData["Mensaje"] =
                    "Solicitud anulada. Sus justificaciones quedaron canceladas y se conservan " +
                    "como evidencia; recalcule el periodo para que el tareo deje de reflejarlas.";

                return RedirectToAction(nameof(Index));
            }
            catch (ReglaNegocioException excepcion)
            {
                ModelState.AddModelError(string.Empty, excepcion.Message);
            }
            catch (RecursoNoEncontradoException)
            {
                return NotFound();
            }
        }

        return View("Anular", modelo);
    }
}
