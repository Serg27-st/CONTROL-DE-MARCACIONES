namespace ControlMarcacion.Application.Personal.Dto;

/// <summary>
/// Pide transferir un código biométrico, vigente o no, de su titular actual (si tiene) a
/// otro trabajador.
/// </summary>
public sealed record SolicitudReasignacionMarcador(
    long EquipoId,
    string Codigo,
    long TrabajadorReceptorId,
    DateOnly FechaEfectiva);

/// <summary>
/// Lo que el usuario ve antes de autorizar la reasignación: quién pierde el código, quién
/// lo recibe, y si la operación puede confirmarse tal como está.
/// </summary>
public sealed record PrevisualizacionReasignacionMarcador(
    string Huella,
    long EquipoId,
    string EquipoNombre,
    string Codigo,
    long? TitularActualId,
    string? TitularActualNombre,
    DateOnly? FechaFinAsignacionAnterior,
    long TrabajadorReceptorId,
    string ReceptorNombre,
    DateOnly FechaEfectiva,
    bool PermiteConfirmar,
    string? MotivoBloqueo,
    IReadOnlyList<string> Advertencias);

/// <summary>
/// Lo que quedó escrito tras confirmar: los dos extremos del cambio de titularidad y si
/// el código tuvo que registrarse en el catálogo porque todavía no existía.
/// </summary>
public sealed record ResultadoReasignacionMarcador(
    long? AsignacionAnteriorId,
    long AsignacionNuevaId,
    bool CodigoRegistradoEnCatalogo);
