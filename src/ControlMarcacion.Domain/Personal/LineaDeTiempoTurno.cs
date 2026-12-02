using ControlMarcacion.Domain.Comun;

namespace ControlMarcacion.Domain.Personal;

/// <summary>Qué hay que hacer en la línea de tiempo de turnos para que rija un turno desde una fecha.</summary>
public enum AccionLineaDeTiempo
{
    /// <summary>La fecha ya tiene ese turno: no se toca nada.</summary>
    SinCambio = 0,

    /// <summary>No hay nada posterior: se abre una asignación desde la fecha, sin fin.</summary>
    Abrir = 1,

    /// <summary>La fecha cae en un hueco anterior a otra asignación: se llena hasta el día previo a esa.</summary>
    Insertar = 2,

    /// <summary>
    /// Como <see cref="Insertar"/>, pero la asignación posterior ya es del mismo turno: se
    /// adelanta su inicio en vez de dejar dos tramos contiguos iguales.
    /// </summary>
    Extender = 3,

    /// <summary>La fecha es el inicio de una asignación con otro turno: se sustituye el turno de ese tramo.</summary>
    Sustituir = 4,

    /// <summary>La fecha cae dentro de una asignación con otro turno: se parte en dos.</summary>
    Dividir = 5,

    /// <summary>
    /// Como <see cref="Dividir"/>, pero la asignación que empieza justo después del tramo ya es
    /// del turno pedido: se recorta la que cubría la fecha y se adelanta el inicio de la
    /// siguiente, en vez de dejar dos tramos consecutivos del mismo turno.
    /// </summary>
    Fusionar = 6
}

/// <summary>
/// Resultado de <see cref="LineaDeTiempoTurno.Planear"/>: qué se haría y qué días cambian de turno.
/// </summary>
/// <param name="Accion">La operación sobre la línea de tiempo.</param>
/// <param name="Desde">Primer día cuyo turno cambia.</param>
/// <param name="Hasta">Último día cuyo turno cambia; nulo si el cambio rige sin fin.</param>
/// <param name="Contigua">
/// Solo en <see cref="AccionLineaDeTiempo.Fusionar"/>: la asignación posterior inmediata que se adelanta.
/// </param>
/// <param name="Existente">
/// La asignación sobre la que se opera: la que cubre la fecha (<see cref="AccionLineaDeTiempo.SinCambio"/>,
/// <see cref="AccionLineaDeTiempo.Sustituir"/>, <see cref="AccionLineaDeTiempo.Dividir"/>) o la
/// posterior que se adelanta (<see cref="AccionLineaDeTiempo.Extender"/>) o delimita
/// (<see cref="AccionLineaDeTiempo.Insertar"/>).
/// </param>
public sealed record PlanAsignacionTurno(
    AccionLineaDeTiempo Accion,
    DateOnly Desde,
    DateOnly? Hasta,
    AsignacionTurno? Existente,
    AsignacionTurno? Contigua = null)
{
    public bool HayCambio => Accion != AccionLineaDeTiempo.SinCambio;
}

/// <summary>
/// La regla única para asignar un turno a un trabajador «desde una fecha», sobre sus
/// asignaciones por intervalos <c>FechaInicio</c>/<c>FechaFin</c>.
/// </summary>
/// <remarks>
/// <para>
/// El cambio afecta <b>solo al tramo que cubre la fecha</b> y nunca pisa programación
/// posterior: si la fecha cae dentro de una asignación se parte en dos —la primera termina el
/// día previo y la segunda conserva el fin original—, de modo que lo que venga después queda
/// como estaba. Que una asignación termine donde empieza la siguiente evita huecos y solapes;
/// que cada tramo tenga al menos un día evita intervalos vacíos.
/// </para>
/// <list type="bullet">
/// <item>La fecha cae dentro de una asignación con el mismo turno: <see cref="AccionLineaDeTiempo.SinCambio"/>.</item>
/// <item>Coincide con su inicio y es otro turno: <see cref="AccionLineaDeTiempo.Sustituir"/> en sitio
/// (la bitácora de auditoría conserva el valor anterior).</item>
/// <item>Cae dentro y es otro turno: <see cref="AccionLineaDeTiempo.Dividir"/>, o
/// <see cref="AccionLineaDeTiempo.Fusionar"/> si la que empieza justo después ya es de ese turno.</item>
/// <item>Cae en un hueco con asignación posterior: <see cref="AccionLineaDeTiempo.Insertar"/> hasta
/// el día previo, o <see cref="AccionLineaDeTiempo.Extender"/> si esa ya es del mismo turno.</item>
/// <item>Cae después de todo: <see cref="AccionLineaDeTiempo.Abrir"/>.</item>
/// </list>
/// <para>
/// No conoce periodos cerrados ni permisos: quien la usa valida los días de
/// <see cref="PlanAsignacionTurno.Desde"/> a <see cref="PlanAsignacionTurno.Hasta"/> antes de aplicar.
/// </para>
/// </remarks>
public static class LineaDeTiempoTurno
{
    /// <summary>
    /// Calcula, sin modificar nada, qué pasaría al asignar el turno (o cuadrilla) desde la fecha.
    /// </summary>
    /// <param name="existentes">Todas las asignaciones de turno del trabajador.</param>
    /// <param name="desde">Fecha desde la que rige.</param>
    /// <param name="ingreso">Primer día permitido: la fecha no puede ser anterior.</param>
    /// <exception cref="ReglaNegocioException">
    /// Elige turno y cuadrilla a la vez o ninguno, la fecha es anterior al ingreso, o las
    /// asignaciones existentes ya están solapadas o con rangos imposibles.
    /// </exception>
    public static PlanAsignacionTurno Planear(
        IEnumerable<AsignacionTurno> existentes,
        long? turnoId,
        long? cuadrillaId,
        DateOnly desde,
        DateOnly ingreso)
    {
        ArgumentNullException.ThrowIfNull(existentes);
        var lista = existentes.ToList();

        if ((turnoId is null) == (cuadrillaId is null))
        {
            throw new ReglaNegocioException("Una asignación lleva un turno o una cuadrilla, no ambos ni ninguno.");
        }

        if (desde < ingreso)
        {
            throw new ReglaNegocioException(
                $"La fecha {desde:dd/MM/yyyy} es anterior al ingreso ({ingreso:dd/MM/yyyy}).");
        }

        // No se opera sobre una línea de tiempo ya dañada: partir una asignación solapada
        // empeoraría el problema en silencio.
        ValidadorVigencias.GarantizarLineaDeTiempoSana(lista, "turno");

        var cubre = lista.FirstOrDefault(a => a.EstaVigenteEn(desde));
        if (cubre is not null)
        {
            if (cubre.Asigna(turnoId, cuadrillaId))
            {
                return new PlanAsignacionTurno(AccionLineaDeTiempo.SinCambio, desde, null, cubre);
            }

            if (cubre.FechaInicio == desde)
            {
                return new PlanAsignacionTurno(AccionLineaDeTiempo.Sustituir, desde, cubre.FechaFin, cubre);
            }

            // Si lo que sigue pegado ya es del turno pedido, se adelanta su inicio: así la
            // corrección no fragmenta el mismo turno en dos filas consecutivas.
            var contigua = cubre.FechaFin is { } fin
                ? lista.FirstOrDefault(a => a.FechaInicio == fin.AddDays(1) && a.Asigna(turnoId, cuadrillaId))
                : null;

            return contigua is null
                ? new PlanAsignacionTurno(AccionLineaDeTiempo.Dividir, desde, cubre.FechaFin, cubre)
                : new PlanAsignacionTurno(AccionLineaDeTiempo.Fusionar, desde, cubre.FechaFin, cubre, contigua);
        }

        var siguiente = lista
            .Where(a => a.FechaInicio > desde)
            .OrderBy(a => a.FechaInicio)
            .FirstOrDefault();

        if (siguiente is null)
        {
            return new PlanAsignacionTurno(AccionLineaDeTiempo.Abrir, desde, null, null);
        }

        return new PlanAsignacionTurno(
            siguiente.Asigna(turnoId, cuadrillaId) ? AccionLineaDeTiempo.Extender : AccionLineaDeTiempo.Insertar,
            desde,
            siguiente.FechaInicio.AddDays(-1),
            siguiente);
    }

    /// <summary>
    /// Aplica un plan sobre la colección de asignaciones del trabajador y devuelve si cambió algo.
    /// Después comprueba que la línea de tiempo quedó sana.
    /// </summary>
    public static bool Aplicar(
        ICollection<AsignacionTurno> asignaciones,
        PlanAsignacionTurno plan,
        long? turnoId,
        long? cuadrillaId,
        string usuario)
    {
        ArgumentNullException.ThrowIfNull(asignaciones);
        ArgumentNullException.ThrowIfNull(plan);

        switch (plan.Accion)
        {
            case AccionLineaDeTiempo.SinCambio:
                return false;

            case AccionLineaDeTiempo.Sustituir:
                plan.Existente!.TurnoId = turnoId;
                plan.Existente.CuadrillaId = cuadrillaId;
                plan.Existente.ModificadoPor = usuario;
                break;

            case AccionLineaDeTiempo.Dividir:
            {
                var original = plan.Existente!;
                var finOriginal = original.FechaFin;
                original.FechaFin = plan.Desde.AddDays(-1);
                original.ModificadoPor = usuario;
                asignaciones.Add(Nueva(original.TrabajadorId, turnoId, cuadrillaId, plan.Desde, finOriginal, usuario));
                break;
            }

            case AccionLineaDeTiempo.Fusionar:
                plan.Existente!.FechaFin = plan.Desde.AddDays(-1);
                plan.Existente.ModificadoPor = usuario;
                plan.Contigua!.FechaInicio = plan.Desde;
                plan.Contigua.ModificadoPor = usuario;
                break;

            case AccionLineaDeTiempo.Extender:
                plan.Existente!.FechaInicio = plan.Desde;
                plan.Existente.ModificadoPor = usuario;
                break;

            case AccionLineaDeTiempo.Abrir:
            case AccionLineaDeTiempo.Insertar:
                asignaciones.Add(Nueva(
                    plan.Existente?.TrabajadorId ?? 0, turnoId, cuadrillaId, plan.Desde, plan.Hasta, usuario));
                break;
        }

        ValidadorVigencias.GarantizarLineaDeTiempoSana(asignaciones, "turno");
        return true;
    }

    private static AsignacionTurno Nueva(
        long trabajadorId, long? turnoId, long? cuadrillaId, DateOnly inicio, DateOnly? fin, string usuario) =>
        new()
        {
            TrabajadorId = trabajadorId,
            TurnoId = turnoId,
            CuadrillaId = cuadrillaId,
            FechaInicio = inicio,
            FechaFin = fin,
            CreadoPor = usuario
        };
}
