using ControlMarcacion.Application.Personal.Dto;

namespace ControlMarcacion.Application.Personal;

/// <summary>
/// Transfiere explícitamente un código biométrico de un trabajador a otro, desde la
/// Ficha de Personal.
/// </summary>
/// <remarks>
/// Es una operación propia, distinta de <c>ServicioTrabajadores</c>: esa clase gobierna la
/// línea de tiempo de <b>un solo</b> trabajador (quien guarda su propia ficha); esta
/// reasignación toca a dos a la vez —a quien se le quita el código y a quien se le da— y
/// exige una autorización explícita, no un efecto secundario de guardar un formulario.
///
/// La vinculación biométrica sigue bloqueando el mismo caso con su propio mensaje
/// (<c>ConflictoVigencia</c>); esta es la única vía para resolverlo.
/// </remarks>
public interface IServicioReasignacionMarcador
{
    /// <summary>
    /// Solo lectura: identifica al titular actual (si hay), valida las reglas y calcula la
    /// huella que <see cref="ConfirmarAsync"/> exigirá sin cambios.
    /// </summary>
    Task<PrevisualizacionReasignacionMarcador> PrevisualizarAsync(
        SolicitudReasignacionMarcador solicitud,
        CancellationToken cancelacion = default);

    /// <summary>
    /// Cierra la asignación anterior, crea la del receptor y asegura el código en el
    /// catálogo, todo en una sola transacción. Rechaza si el estado cambió desde la
    /// previsualización que produjo <paramref name="huella"/>.
    /// </summary>
    Task<ResultadoReasignacionMarcador> ConfirmarAsync(
        SolicitudReasignacionMarcador solicitud,
        string huella,
        string usuario,
        CancellationToken cancelacion = default);
}
