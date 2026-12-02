namespace ControlMarcacion.Application.Asistencia;

/// <summary>Qué hace falta para congelar una versión final del tareo de una planta y un periodo.</summary>
public sealed record GenerarVersionTareoRequest
{
    public required long PlantaId { get; init; }

    public required long PeriodoId { get; init; }

    /// <summary>Por qué se genera esta versión (la primera, o qué se corrigió respecto de la anterior). Obligatorio.</summary>
    public required string Motivo { get; init; }

    /// <summary>
    /// Deja constancia de que alguien <b>autorizó</b> congelar con días pendientes (por validar, incompletos o con
    /// incidencia). Ya no es una condición para generar: los pendientes se congelan como están y la versión los
    /// declara como advertencia (<see cref="AdvertenciasVersionTareo"/>). Sin autorización, la versión <b>no</b>
    /// dice que se hayan autorizado: <c>PendientesAutorizados</c> queda en cero.
    /// </summary>
    public bool AutorizarPendientes { get; init; }

    /// <summary>Quién asume congelar con pendientes. Obligatorio si se autorizan.</summary>
    public string? AutorizadoPor { get; init; }

    /// <summary>Por qué se acepta congelar con pendientes. Obligatorio si se autorizan.</summary>
    public string? MotivoAutorizacion { get; init; }
}

/// <summary>Una versión final guardada, sin sus filas. Todo sale de lo congelado, no de datos vivos.</summary>
/// <param name="Trabajadores">Trabajadores del padrón congelado.</param>
/// <param name="Dias">Días de tareo congelados.</param>
/// <param name="PendientesAutorizados">Días con algo pendiente que se autorizó congelar así.</param>
/// <param name="MotivoAutorizacion">Quién y por qué se aceptaron los pendientes; nulo si no había.</param>
/// <param name="HuellaContenido">Huella de los resultados (<c>tareo-contenido/v1</c>).</param>
/// <param name="HuellaSnapshot">Huella de todo lo congelado (<c>tareo-snapshot/v1</c>).</param>
/// <param name="Entregada">
/// Si la versión consta como entregada a Planillas. <b>Validar no es entregar</b>: la entrega es un evento
/// aparte (F5-B6) que ningún servicio registra todavía, así que hoy es siempre falso. Solo la
/// <c>ListarAsync</c> lo informa; en los demás resúmenes queda en falso.
/// </param>
/// <param name="EntregadaEn">Cuándo se entregó la última vez; nulo si no consta ninguna entrega.</param>
/// <param name="EntregadaPor">Quién la entregó; nulo si no consta ninguna entrega.</param>
public sealed record VersionTareoResumen(
    long Id,
    long PlantaId,
    long PeriodoId,
    int Numero,
    string PlantaNombre,
    string PeriodoCodigo,
    DateTime ValidadaEn,
    string ValidadaPor,
    string Motivo,
    int Trabajadores,
    int Dias,
    int PendientesAutorizados,
    string? MotivoAutorizacion,
    string HuellaContenido,
    string HuellaSnapshot,
    bool Entregada = false,
    DateTime? EntregadaEn = null,
    string? EntregadaPor = null);

/// <summary>
/// Lo que queda pendiente o dudoso en un tareo congelado, contado <b>desde los días de la versión</b> y no desde datos
/// vivos. Son advertencias, no bloqueos: el Excel final conserva la situación real de cada día.
/// </summary>
/// <param name="DiasPendientesValidacion">Días sin decidir (p. ej. sin archivo del marcador cargado). No son falta.</param>
/// <param name="DiasIncompletos">Días con una marca impar o sin salida/entrada.</param>
/// <param name="DiasConIncidencia">Días con la bandera de «requiere validación», sea cual sea su estado.</param>
/// <param name="DiasPendientes">Unión de las tres: un día cuenta una sola vez.</param>
/// <param name="DiasFalta">Días que el motor dejó como falta.</param>
/// <param name="DiasFaltaSinConfirmar">Faltas que además requieren validación: no son una falta confirmada.</param>
/// <param name="TrabajadoresSinMarcaciones">Trabajadores del padrón sin una sola marca de entrada o salida en el periodo.</param>
public sealed record AdvertenciasVersionTareo(
    int DiasPendientesValidacion,
    int DiasIncompletos,
    int DiasConIncidencia,
    int DiasPendientes,
    int DiasFalta,
    int DiasFaltaSinConfirmar,
    int TrabajadoresSinMarcaciones)
{
    /// <summary>Verdadero si hay algo que advertir.</summary>
    public bool Hay => DiasPendientes > 0 || DiasFaltaSinConfirmar > 0 || TrabajadoresSinMarcaciones > 0;

    /// <summary>Cuenta las advertencias de una versión ya congelada.</summary>
    public static AdvertenciasVersionTareo De(ControlMarcacion.Domain.Asistencia.Versiones.VersionTareo version)
    {
        ArgumentNullException.ThrowIfNull(version);

        var dias = version.Dias;
        var sinMarcaciones = dias
            .GroupBy(d => d.TrabajadorId)
            .Count(g => g.All(d => d.EntradaReal is null && d.SalidaReal is null));
        var padronSinDias = version.Trabajadores.Count(t => dias.All(d => d.TrabajadorId != t.TrabajadorId));

        return new AdvertenciasVersionTareo(
            dias.Count(d => d.Estado == ControlMarcacion.Domain.Asistencia.EstadoTareo.PendienteValidacion),
            dias.Count(d => d.Estado == ControlMarcacion.Domain.Asistencia.EstadoTareo.Incompleto),
            dias.Count(d => d.RequiereValidacion),
            dias.Count(d => d.RequiereValidacion
                || d.Estado is ControlMarcacion.Domain.Asistencia.EstadoTareo.PendienteValidacion
                    or ControlMarcacion.Domain.Asistencia.EstadoTareo.Incompleto),
            dias.Count(d => d.Estado == ControlMarcacion.Domain.Asistencia.EstadoTareo.Falta),
            dias.Count(d => d.Estado == ControlMarcacion.Domain.Asistencia.EstadoTareo.Falta && d.RequiereValidacion),
            sinMarcaciones + padronSinDias);
    }
}

/// <summary>Resultado de pedir la versión final de una planta y un periodo.</summary>
/// <param name="Version">La versión generada, o la ya existente que se reutilizó.</param>
/// <param name="Creada">
/// Verdadero si se congeló una versión nueva; falso si no había cambios materiales y se devolvió la última.
/// </param>
/// <param name="Advertencias">Lo pendiente o dudoso que contiene esa versión.</param>
public sealed record ResultadoGeneracionVersionTareo(
    VersionTareoResumen Version,
    bool Creada,
    AdvertenciasVersionTareo Advertencias);

/// <summary>Un trabajador del padrón de una versión: documento y nombre tal como se congelaron.</summary>
public sealed record TrabajadorDeVersion(long TrabajadorId, string Documento, string ApellidosYNombres);

/// <summary>
/// Dos versiones de la misma planta y periodo comparadas. Todo sale de lo congelado.
/// </summary>
/// <param name="Anterior">La de número menor, sin importar el orden en que se pidieron.</param>
/// <param name="Nueva">La de número mayor.</param>
/// <param name="Comparacion">Diferencias por trabajador, fecha y concepto, altas y bajas del padrón y acumulados.</param>
/// <param name="Trabajadores">
/// Documento y nombre de cada trabajador que aparece en la comparación (los de las dos versiones; el de una
/// baja consta en la anterior y el de una alta en la nueva).
/// </param>
public sealed record ComparacionVersionesDto(
    VersionTareoResumen Anterior,
    VersionTareoResumen Nueva,
    ControlMarcacion.Domain.Asistencia.Versiones.ComparacionVersionesTareo Comparacion,
    IReadOnlyDictionary<long, TrabajadorDeVersion> Trabajadores);

/// <summary>
/// Versiones finales inmutables del tareo, por planta y periodo.
/// </summary>
/// <remarks>
/// <para>
/// El tareo de trabajo (<c>TareoDiario</c>) se puede recalcular; una versión final es una copia
/// que no cambia nunca. Una corrección es la versión siguiente.
/// </para>
/// <para>
/// ⚠️ <b>Huella de entradas.</b> Las versiones guardan la huella de <b>contenido</b> y la de
/// <b>snapshot</b>. La huella de las <b>entradas</b> del cálculo (programación, cuadrillas, horarios,
/// marcaciones, justificaciones…) no existe todavía y por eso no se guarda ni se informa: que el
/// tareo esté «al día» lo decide hoy <c>EstadoCalculoTareo</c> (marcas de tiempo y detector de
/// turnos), no una huella.
/// </para>
/// </remarks>
public interface IServicioVersionesTareo
{
    /// <summary>
    /// Congela el tareo de trabajo de la planta y el periodo como la versión siguiente. Es todo o nada.
    /// </summary>
    /// <exception cref="ControlMarcacion.Domain.Comun.ReglaNegocioException">
    /// Sin acceso a la planta; periodo dado de baja; tareo sin calcular, desactualizado o incompleto;
    /// sin cambios materiales respecto de la versión anterior; corrección
    /// de un periodo cerrado (todavía no habilitada).
    /// </exception>
    Task<VersionTareoResumen> GenerarVersionAsync(
        GenerarVersionTareoRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default);

    /// <summary>
    /// Igual que <see cref="GenerarVersionAsync"/> pero <b>reutiliza</b> la última versión si el tareo no cambió
    /// materialmente desde ella, en vez de rechazar o duplicar. Los días pendientes no bloquean: se congelan tal
    /// como están y se devuelven como <see cref="AdvertenciasVersionTareo"/>. Sigue exigiendo tareo calculado y al
    /// día, y padrón completo.
    /// </summary>
    Task<ResultadoGeneracionVersionTareo> GenerarOReutilizarAsync(
        GenerarVersionTareoRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default);

    /// <summary>Las advertencias de una versión guardada, contadas desde sus días congelados.</summary>
    Task<AdvertenciasVersionTareo> AdvertenciasAsync(long versionId, CancellationToken cancelacion = default);

    /// <summary>Las versiones de una planta y un periodo, de la más reciente a la más antigua.</summary>
    Task<IReadOnlyList<VersionTareoResumen>> ListarAsync(
        long plantaId,
        long periodoId,
        CancellationToken cancelacion = default);

    /// <summary>Recalcula las dos huellas desde lo guardado y comprueba que coinciden con las registradas.</summary>
    Task<bool> VerificarIntegridadAsync(long versionId, CancellationToken cancelacion = default);

    /// <summary>
    /// Compara dos versiones de la misma planta y periodo con <c>ComparadorVersionesTareo</c>, sin calcular nada
    /// ni escribir nada: solo mira los resultados congelados. Antes de comparar verifica la integridad de las dos.
    /// </summary>
    /// <exception cref="ControlMarcacion.Domain.Comun.ReglaNegocioException">
    /// Sin acceso a la planta de alguna de las versiones; son la misma versión, o de distinta planta o periodo;
    /// alguna no supera la verificación de integridad.
    /// </exception>
    /// <exception cref="ControlMarcacion.Domain.Comun.RecursoNoEncontradoException">Alguna versión no existe.</exception>
    Task<ComparacionVersionesDto> CompararAsync(
        long versionAId,
        long versionBId,
        CancellationToken cancelacion = default);
}
