using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Personal;
using ControlMarcacion.Application.Personal.Dto;
using ControlMarcacion.Application.Programacion;
using ControlMarcacion.Application.Programacion.Dto;
using ControlMarcacion.Application.Seguridad;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;

namespace ControlMarcacion.Web.Controllers;

[Authorize(Roles = $"{RolesSistema.Coordinador},{RolesSistema.Administrador}")]
public sealed class ProgramacionMasivaController(
    IServicioProgramacionMasiva servicio,
    IServicioTurnos turnos,
    IConsultaTrabajadores consultaTrabajadores,
    IProveedorAlcancePlantas alcance,
    IMemoryCache cache) : Controller
{
    private const int TamanioPagina = 50;
    private static readonly TimeSpan VigenciaSeleccion = TimeSpan.FromMinutes(30);
    private static readonly MemoryCacheEntryOptions OpcionesCache = new() { SlidingExpiration = VigenciaSeleccion };

    /// <summary>
    /// Una operación de programación masiva. Su identificador viaja en cada paso y es lo que
    /// liga la selección al usuario, la unidad, el turno y la fecha con que se inició. Dos
    /// pestañas —aun con el mismo alcance— son dos operaciones y no comparten nada.
    /// </summary>
    private sealed class OperacionProgramacion(long plantaId, long turnoId, DateOnly fechaEfectiva)
    {
        public const int Abierta = 0;
        public const int Confirmando = 1;
        public const int Confirmada = 2;

        public long PlantaId { get; } = plantaId;
        public long TurnoId { get; } = turnoId;
        public DateOnly FechaEfectiva { get; } = fechaEfectiva;
        public HashSet<long> Seleccionados { get; } = [];

        // Campo y no propiedad: se maneja con Interlocked/Volatile.
        public int Estado;
    }

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancelacion)
    {
        var turnosDisponibles = await turnos.ListarAsync(incluirInactivos: false, cancelacion)
            .ConfigureAwait(false);
        var modelo = new ProgramacionMasivaAlcanceVm
        {
            Plantas = await ObtenerPlantasAsync(cancelacion).ConfigureAwait(false),
            Turnos = turnosDisponibles.Select(t => new OpcionDto(t.Id, t.Nombre)).ToList(),
            TurnosDetalle = turnosDisponibles.Select(MapearResumenTurno).ToList()
        };
        return View(modelo);
    }

    /// <summary>
    /// Paso 2: listado de trabajadores paginados para seleccionar. Es una vista de lectura
    /// —no guarda nada—, así que acepta <b>GET</b>: eso es lo que permite que un
    /// <c>RedirectToAction</c> desde las acciones POST caiga aquí sin devolver HTTP 405.
    /// Las operaciones que mutan la selección siguen siendo POST con token antifalsificación.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Seleccion(
        long plantaId,
        long turnoId,
        DateOnly fechaEfectiva,
        int pagina,
        string? op,
        CancellationToken cancelacion)
    {
        if (plantaId <= 0 || turnoId <= 0)
        {
            TempData["Error"] = "Seleccione una unidad y un turno.";
            return RedirectToAction(nameof(Index));
        }

        if (!await alcance.PuedeVerPlantaAsync(plantaId, cancelacion).ConfigureAwait(false))
        {
            return Forbid();
        }

        var operacion = ObtenerOperacion(op, plantaId, turnoId, fechaEfectiva, out var rechazo);
        if (operacion is null)
        {
            return Rechazar(rechazo!);
        }

        if (pagina < 1)
        {
            pagina = 1;
        }

        var resultado = await ListarPaginaAsync(plantaId, pagina, cancelacion).ConfigureAwait(false);

        var turnoInfo = await turnos.ObtenerAsync(turnoId, cancelacion).ConfigureAwait(false);
        var plantasDisponibles = await ObtenerPlantasAsync(cancelacion).ConfigureAwait(false);
        var plantaNombre = plantasDisponibles.FirstOrDefault(p => p.Id == plantaId)?.Nombre ?? "";

        var modelo = new ProgramacionMasivaSeleccionVm
        {
            Operacion = op!,
            PlantaId = plantaId,
            TurnoId = turnoId,
            FechaEfectiva = fechaEfectiva,
            PlantaNombre = plantaNombre,
            TurnoNombre = turnoInfo?.Nombre ?? "",
            Turno = turnoInfo is null ? null : MapearResumenTurno(turnoInfo),
            Trabajadores = resultado.Elementos.Select(t => new TrabajadorSeleccionDto(
                t.Id,
                t.NumeroDocumento,
                t.ApellidosYNombres,
                t.TurnoVigente,
                null)).ToList(),
            Seleccionados = Copia(operacion),
            TotalTrabajadores = resultado.TotalElementos,
            Pagina = pagina,
            TamanioPagina = TamanioPagina
        };

        return View(modelo);
    }

    /// <summary>
    /// Transición del paso 1 al paso 2. Abre una operación nueva —con su propio identificador y
    /// cero trabajadores marcados— y redirige al listado. Cada paso por aquí crea una operación
    /// distinta: nada de una ejecución anterior (ni de otra pestaña) se arrastra.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> IniciarSeleccion(
        long plantaId,
        long turnoId,
        DateOnly fechaEfectiva,
        CancellationToken cancelacion)
    {
        if (plantaId <= 0 || turnoId <= 0)
        {
            TempData["Error"] = "Seleccione una unidad y un turno.";
            return RedirectToAction(nameof(Index));
        }

        if (!await alcance.PuedeVerPlantaAsync(plantaId, cancelacion).ConfigureAwait(false))
        {
            return Forbid();
        }

        var id = Guid.NewGuid().ToString("N");
        cache.Set(ClaveOperacion(id), new OperacionProgramacion(plantaId, turnoId, fechaEfectiva), OpcionesCache);

        return RedirectToAction(nameof(Seleccion), RutaSeleccion(id, plantaId, turnoId, fechaEfectiva, 1));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ActualizarSeleccion(
        string? op,
        long plantaId,
        long turnoId,
        DateOnly fechaEfectiva,
        int pagina,
        int paginaOrigen,
        long[]? agregar,
        long[]? quitar,
        long[]? idsPagina,
        bool seleccionarTodos,
        CancellationToken cancelacion)
    {
        var operacion = ObtenerOperacion(op, plantaId, turnoId, fechaEfectiva, out var rechazo);
        if (operacion is null)
        {
            return Rechazar(rechazo!);
        }

        if (!await alcance.PuedeVerPlantaAsync(plantaId, cancelacion).ConfigureAwait(false))
        {
            return Forbid();
        }

        var error = await AplicarCambiosDePaginaAsync(operacion, paginaOrigen, agregar, quitar, idsPagina, cancelacion)
            .ConfigureAwait(false);
        if (error is not null)
        {
            TempData["Error"] = error;
            return RedirectToAction(
                nameof(Seleccion), RutaSeleccion(op!, plantaId, turnoId, fechaEfectiva, paginaOrigen));
        }

        return RedirectToAction(nameof(Seleccion), RutaSeleccion(op!, plantaId, turnoId, fechaEfectiva, pagina));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SeleccionarTodos(
        string? op,
        long plantaId,
        long turnoId,
        DateOnly fechaEfectiva,
        CancellationToken cancelacion)
    {
        var operacion = ObtenerOperacion(op, plantaId, turnoId, fechaEfectiva, out var rechazo);
        if (operacion is null)
        {
            return Rechazar(rechazo!);
        }

        if (!await alcance.PuedeVerPlantaAsync(plantaId, cancelacion).ConfigureAwait(false))
        {
            return Forbid();
        }

        var todos = await ElegiblesAsync(plantaId, cancelacion).ConfigureAwait(false);
        lock (operacion.Seleccionados)
        {
            operacion.Seleccionados.Clear();
            operacion.Seleccionados.UnionWith(todos);
        }

        return RedirectToAction(nameof(Seleccion), RutaSeleccion(op!, plantaId, turnoId, fechaEfectiva, 1));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult LimpiarSeleccion(
        string? op,
        long plantaId,
        long turnoId,
        DateOnly fechaEfectiva)
    {
        var operacion = ObtenerOperacion(op, plantaId, turnoId, fechaEfectiva, out var rechazo);
        if (operacion is null)
        {
            return Rechazar(rechazo!);
        }

        lock (operacion.Seleccionados)
        {
            operacion.Seleccionados.Clear();
        }

        return RedirectToAction(nameof(Seleccion), RutaSeleccion(op!, plantaId, turnoId, fechaEfectiva, 1));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Previsualizar(
        string? op,
        long plantaId,
        long turnoId,
        DateOnly fechaEfectiva,
        int paginaOrigen,
        long[]? agregar,
        long[]? idsPagina,
        long[]? autorizarReemplazo,
        CancellationToken cancelacion)
    {
        var operacion = ObtenerOperacion(op, plantaId, turnoId, fechaEfectiva, out var rechazo);
        if (operacion is null)
        {
            return Rechazar(rechazo!);
        }

        if (!await alcance.PuedeVerPlantaAsync(plantaId, cancelacion).ConfigureAwait(false))
        {
            return Forbid();
        }

        // El botón vive dentro del formulario de la página: lo marcado y aún no guardado entra.
        var error = await AplicarCambiosDePaginaAsync(operacion, paginaOrigen, agregar, null, idsPagina, cancelacion)
            .ConfigureAwait(false);
        error ??= await DepurarNoElegiblesAsync(operacion, cancelacion).ConfigureAwait(false);

        var seleccionados = Copia(operacion);
        error ??= ValidarAutorizacionReemplazo(seleccionados, autorizarReemplazo);
        if (error is null && seleccionados.Count == 0)
        {
            error = "No hay trabajadores seleccionados.";
        }

        if (error is not null)
        {
            TempData["Error"] = error;
            return RedirectToAction(nameof(Seleccion), RutaSeleccion(op!, plantaId, turnoId, fechaEfectiva, 1));
        }

        try
        {
            var solicitud = new SolicitudProgramacionMasiva(
                plantaId, turnoId, fechaEfectiva, seleccionados.ToList(), autorizarReemplazo);

            var previsualizacion = await servicio.PrevisualizarAsync(solicitud, cancelacion)
                .ConfigureAwait(false);

            var plantasDisponibles = await ObtenerPlantasAsync(cancelacion).ConfigureAwait(false);
            var turnoInfo = await turnos.ObtenerAsync(turnoId, cancelacion).ConfigureAwait(false);

            return View(new ProgramacionMasivaPrevisualizarVm
            {
                Operacion = op!,
                Previsualizacion = previsualizacion,
                PlantaId = plantaId,
                TurnoId = turnoId,
                FechaEfectiva = fechaEfectiva,
                PlantaNombre = plantasDisponibles.FirstOrDefault(p => p.Id == plantaId)?.Nombre ?? "",
                TurnoNombre = turnoInfo?.Nombre ?? "",
                Turno = turnoInfo is null ? null : MapearResumenTurno(turnoInfo),
                TotalSeleccionados = seleccionados.Count
            });
        }
        catch (ReglaNegocioException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction(nameof(Seleccion), RutaSeleccion(op!, plantaId, turnoId, fechaEfectiva, 1));
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirmar(
        string? op,
        long plantaId,
        long turnoId,
        DateOnly fechaEfectiva,
        string hash,
        long[]? autorizarReemplazo,
        CancellationToken cancelacion)
    {
        var operacion = ObtenerOperacion(op, plantaId, turnoId, fechaEfectiva, out var rechazo);
        if (operacion is null)
        {
            return Rechazar(rechazo!);
        }

        if (!await alcance.PuedeVerPlantaAsync(plantaId, cancelacion).ConfigureAwait(false))
        {
            return Forbid();
        }

        // Una sola confirmación a la vez y una sola en total: la segunda (doble clic, reenvío
        // del formulario, otra pestaña con la misma operación) se rechaza sin tocar la base.
        var anterior = Interlocked.CompareExchange(
            ref operacion.Estado, OperacionProgramacion.Confirmando, OperacionProgramacion.Abierta);
        if (anterior != OperacionProgramacion.Abierta)
        {
            return Rechazar(MensajeDeEstado(anterior));
        }

        var confirmada = false;
        try
        {
            var error = await DepurarNoElegiblesAsync(operacion, cancelacion).ConfigureAwait(false);
            var seleccionados = Copia(operacion);
            error ??= ValidarAutorizacionReemplazo(seleccionados, autorizarReemplazo);
            if (error is null && seleccionados.Count == 0)
            {
                error = "No hay trabajadores seleccionados.";
            }

            if (error is not null)
            {
                TempData["Error"] = error;
                return RedirectToAction(nameof(Seleccion), RutaSeleccion(op!, plantaId, turnoId, fechaEfectiva, 1));
            }

            // El servidor no confía en estos ids porque vengan marcados en el formulario: solo
            // producen efecto si, al recalcular, ServicioProgramacionMasiva determina para ese
            // trabajador que hay una programación distinta que reemplazar, y además el hash de
            // la solicitud (que incluye esta misma lista) coincide con el de la previsualización
            // vigente — si alguien agregó un id sin volver a previsualizar, ConfirmarAsync lo
            // rechaza por huella distinta antes de tocar la base.
            var solicitud = new SolicitudProgramacionMasiva(
                plantaId, turnoId, fechaEfectiva, seleccionados.ToList(), autorizarReemplazo);
            var usuario = User.Identity?.Name ?? "sistema";

            var resultado = await servicio.ConfirmarAsync(solicitud, hash, usuario, cancelacion)
                .ConfigureAwait(false);

            confirmada = true;
            lock (operacion.Seleccionados)
            {
                operacion.Seleccionados.Clear();
            }

            var plantasDisponibles = await ObtenerPlantasAsync(cancelacion).ConfigureAwait(false);
            var turnoInfo = await turnos.ObtenerAsync(turnoId, cancelacion).ConfigureAwait(false);

            return View("Resultado", new ProgramacionMasivaResultadoVm
            {
                Resultado = resultado,
                PlantaNombre = plantasDisponibles.FirstOrDefault(p => p.Id == plantaId)?.Nombre ?? "",
                TurnoNombre = turnoInfo?.Nombre ?? "",
                FechaEfectiva = fechaEfectiva,
                Turno = turnoInfo is null ? null : MapearResumenTurno(turnoInfo)
            });
        }
        catch (ReglaNegocioException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction(nameof(Seleccion), RutaSeleccion(op!, plantaId, turnoId, fechaEfectiva, 1));
        }
        finally
        {
            // «Confirmada» queda cerrada para siempre; cualquier fallo reabre la operación.
            Volatile.Write(
                ref operacion.Estado,
                confirmada ? OperacionProgramacion.Confirmada : OperacionProgramacion.Abierta);
        }
    }

    private string ClaveOperacion(string op) =>
        $"prog-masiva:{User.Identity?.Name ?? "anon"}:{op}";

    /// <summary>
    /// Localiza la operación de este usuario y comprueba que el alcance de la URL o del
    /// formulario sea el de la operación. Identificador ausente, mal formado, vencido, de otro
    /// usuario, con unidad, turno o fecha distintos a los de su inicio, o ya confirmada: se rechaza.
    /// </summary>
    private OperacionProgramacion? ObtenerOperacion(
        string? op, long plantaId, long turnoId, DateOnly fechaEfectiva, out string? rechazo)
    {
        rechazo = null;

        if (string.IsNullOrWhiteSpace(op) || !Guid.TryParseExact(op, "N", out _))
        {
            rechazo = "La operación no es válida. Inicie la programación de nuevo.";
            return null;
        }

        if (!cache.TryGetValue<OperacionProgramacion>(ClaveOperacion(op), out var operacion) || operacion is null)
        {
            rechazo = "La operación venció o no existe. Inicie la programación de nuevo.";
            return null;
        }

        if (operacion.PlantaId != plantaId || operacion.TurnoId != turnoId || operacion.FechaEfectiva != fechaEfectiva)
        {
            rechazo = "Los datos enviados no coinciden con la operación iniciada (unidad, turno o fecha). " +
                      "Inicie la programación de nuevo.";
            return null;
        }

        var estado = Volatile.Read(ref operacion.Estado);
        if (estado != OperacionProgramacion.Abierta)
        {
            rechazo = MensajeDeEstado(estado);
            return null;
        }

        return operacion;
    }

    private static string MensajeDeEstado(int estado) =>
        estado == OperacionProgramacion.Confirmada
            ? "Esta operación ya fue confirmada; no se repite. Inicie una programación nueva si hace falta."
            : "Esta operación se está confirmando en este momento.";

    private RedirectToActionResult Rechazar(string mensaje)
    {
        TempData["Error"] = mensaje;
        return RedirectToAction(nameof(Index));
    }

    private static HashSet<long> Copia(OperacionProgramacion operacion)
    {
        lock (operacion.Seleccionados)
        {
            return [.. operacion.Seleccionados];
        }
    }

    private Task<ResultadoPaginado<TrabajadorListaDto>> ListarPaginaAsync(
        long plantaId, int pagina, CancellationToken cancelacion) =>
        consultaTrabajadores.ListarAsync(
            new FiltroTrabajadores
            {
                PlantaId = plantaId,
                SoloActivos = true,
                Pagina = pagina,
                TamanioPagina = TamanioPagina
            },
            cancelacion);

    /// <summary>
    /// Todos los trabajadores elegibles de la unidad: activos y de esa planta. La consulta
    /// limita el tamaño de página a 200, así que se recorre por páginas.
    /// </summary>
    private async Task<HashSet<long>> ElegiblesAsync(long plantaId, CancellationToken cancelacion)
    {
        var ids = new HashSet<long>();
        for (var pagina = 1; ; pagina++)
        {
            var resultado = await consultaTrabajadores.ListarAsync(
                new FiltroTrabajadores
                {
                    PlantaId = plantaId,
                    SoloActivos = true,
                    Pagina = pagina,
                    TamanioPagina = 200
                },
                cancelacion).ConfigureAwait(false);

            ids.UnionWith(resultado.Elementos.Select(t => t.Id));
            if (resultado.Elementos.Count == 0 || ids.Count >= resultado.TotalElementos)
            {
                return ids;
            }
        }
    }

    /// <summary>
    /// Vuelca en la selección de la operación lo que el usuario dejó marcado en la página que
    /// estaba viendo. <paramref name="idsPagina"/> son las filas mostradas y
    /// <paramref name="agregar"/> las casillas marcadas: lo que está en la página y no viene
    /// marcado se quita. Los identificadores recibidos no se aceptan por fe: deben ser filas de
    /// la página <paramref name="paginaOrigen"/> de la unidad de la operación. Devuelve el
    /// motivo si algo no cuadra, sin haber cambiado nada.
    /// </summary>
    private async Task<string?> AplicarCambiosDePaginaAsync(
        OperacionProgramacion operacion,
        int paginaOrigen,
        long[]? agregar,
        long[]? quitar,
        long[]? idsPagina,
        CancellationToken cancelacion)
    {
        var marcados = agregar ?? [];
        var enviados = idsPagina ?? [];
        var quitados = quitar ?? [];

        if (marcados.Length == 0 && enviados.Length == 0 && quitados.Length == 0)
        {
            return null;
        }

        var pagina = await ListarPaginaAsync(operacion.PlantaId, Math.Max(paginaOrigen, 1), cancelacion)
            .ConfigureAwait(false);
        var autorizados = pagina.Elementos.Select(t => t.Id).ToHashSet();

        if (!marcados.All(autorizados.Contains)
            || !enviados.All(autorizados.Contains)
            || !quitados.All(autorizados.Contains))
        {
            return "La selección enviada no corresponde a la página mostrada de esta unidad. " +
                   "Recargue la página e inténtelo de nuevo; no se guardó ningún cambio.";
        }

        lock (operacion.Seleccionados)
        {
            var marcadosSet = marcados.ToHashSet();
            foreach (var id in enviados.Where(id => !marcadosSet.Contains(id)))
            {
                operacion.Seleccionados.Remove(id);
            }

            foreach (var id in quitados)
            {
                operacion.Seleccionados.Remove(id);
            }

            foreach (var id in marcados)
            {
                operacion.Seleccionados.Add(id);
            }
        }

        return null;
    }

    /// <summary>
    /// Los ids que el formulario marcó para "autorizar reemplazo" tienen que ser trabajadores
    /// de esta misma selección: igual que <see cref="AplicarCambiosDePaginaAsync"/> con las
    /// casillas de selección, no se acepta ningún id por fe.
    /// </summary>
    private static string? ValidarAutorizacionReemplazo(HashSet<long> seleccionados, long[]? autorizarReemplazo) =>
        autorizarReemplazo is { Length: > 0 } && !autorizarReemplazo.All(seleccionados.Contains)
            ? "La autorización de reemplazo enviada no corresponde a la selección de esta operación. " +
              "Recargue la previsualización e inténtelo de nuevo; no se guardó ningún cambio."
            : null;

    /// <summary>
    /// Revalida que cada seleccionado siga siendo de la unidad autorizada y activo. Si alguno
    /// ya no lo es (cese, cambio de unidad, id ajeno colado) se saca de la selección y se
    /// rechaza el paso con un mensaje, para que la persona vea qué cambió antes de seguir.
    /// </summary>
    private async Task<string?> DepurarNoElegiblesAsync(OperacionProgramacion operacion, CancellationToken cancelacion)
    {
        var elegibles = await ElegiblesAsync(operacion.PlantaId, cancelacion).ConfigureAwait(false);
        int quitados;
        lock (operacion.Seleccionados)
        {
            quitados = operacion.Seleccionados.RemoveWhere(id => !elegibles.Contains(id));
        }

        return quitados == 0
            ? null
            : $"{quitados} trabajador(es) seleccionado(s) ya no pertenecen a la unidad o no están activos; " +
              "se quitaron de la selección. Revise y vuelva a previsualizar.";
    }

    /// <summary>
    /// Arma los valores de ruta para redirigir al paso 2. <c>fechaEfectiva</c> viaja como
    /// cadena en formato ISO (<c>yyyy-MM-dd</c>) a propósito: <c>DateOnly</c> se serializa
    /// a URL con cultura invariante (<c>MM/dd/yyyy</c>) y es idéntico a <c>dd/MM/yyyy</c>
    /// visto desde es-PE, lo que convertía <c>10/01/2026</c> (01-oct) en <c>01/10/2026</c>
    /// (10-ene) al enlazar de vuelta.
    /// </summary>
    private static object RutaSeleccion(string op, long plantaId, long turnoId, DateOnly fechaEfectiva, int pagina) =>
        new
        {
            op,
            plantaId,
            turnoId,
            fechaEfectiva = fechaEfectiva.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            pagina
        };

    private async Task<IReadOnlyList<OpcionDto>> ObtenerPlantasAsync(CancellationToken cancelacion)
    {
        return await turnos.PlantasAsync(cancelacion).ConfigureAwait(false);
    }

    private static ProgramacionMasivaTurnoResumenVm MapearResumenTurno(TurnoListaDto turno) =>
        new(
            turno.Id,
            turno.Codigo,
            turno.Nombre,
            turno.HoraInicio,
            turno.HoraFin,
            turno.CruzaMedianoche,
            turno.MinutosRefrigerio,
            turno.MinutosTolerancia,
            turno.LimiteTolerancia,
            turno.HoraInicioRefrigerio,
            turno.HoraFinRefrigerio);
}
