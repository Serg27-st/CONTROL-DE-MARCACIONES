namespace ControlMarcacion.Application.Asistencia;

/// <summary>
/// Un día de tareo ya calculado cuyo resultado dejó de reflejar la programación vigente.
/// </summary>
/// <param name="TrabajadorId">A quién pertenece el día.</param>
/// <param name="Fecha">La fecha del tareo.</param>
/// <param name="TurnoCalculado">El turno con que se calculó la fila guardada (nulo: sin turno o descanso).</param>
/// <param name="TurnoVigente">El turno que la programación de hoy da a ese día (nulo: sin turno o descanso).</param>
/// <param name="PorContinuidadNocturna">
/// El turno de este día no cambió: se marca porque el turno de un día vecino es otro del que se usó al
/// calcular y las ventanas de los dos se solapan (un turno que cruza la medianoche reparte sus
/// marcaciones entre los dos días).
/// </param>
/// <param name="SinContextoCapturado">
/// La fila se calculó antes de que el cálculo guardara los turnos vecinos y está en el límite del
/// periodo, donde ese dato decide. No se inventa un valor anterior: se pide recalcular una vez.
/// </param>
public sealed record TareoAfectado(
    long TrabajadorId,
    DateOnly Fecha,
    long? TurnoCalculado,
    long? TurnoVigente,
    bool PorContinuidadNocturna,
    bool SinContextoCapturado = false);

/// <summary>
/// Los días de tareo de trabajo (el que produce <c>RecalcularPeriodoAsync</c>) que hay que
/// recalcular porque la programación efectiva de su turno cambió después de calcularlos.
/// </summary>
/// <remarks>
/// <para>
/// Se detecta comparando, día por día y trabajador por trabajador, el turno con que quedó
/// calculada cada fila con el que la programación de hoy resuelve para esa fecha —con la misma
/// resolución del recálculo—. Por eso no hay falsos positivos por una operación sin efecto
/// (repetir el turno, partir una asignación sin cambiar el turno de ningún día), ni se
/// invalida a quien no cambió, y recalcular lo restablece por construcción: tras recalcular, las dos
/// cosas coinciden.
/// </para>
/// <para>
/// Es un estado derivado del tareo de <b>trabajo</b>. Una versión final inmutable (Fase 5) no se
/// invalida: lo que cambie después se corrige con una versión nueva.
/// </para>
/// </remarks>
public sealed record TareosAfectados(IReadOnlyList<TareoAfectado> Dias)
{
    public static TareosAfectados Ninguno { get; } = new([]);

    /// <summary>Existen filas cuyo contexto de programación calculado no se puede acreditar.</summary>
    public bool VigenciaIndeterminada { get; init; }

    public bool Hay => Dias.Count > 0;

    public int Trabajadores => Dias.Select(d => d.TrabajadorId).Distinct().Count();

    public IReadOnlySet<long> TrabajadorIds => Dias.Select(d => d.TrabajadorId).ToHashSet();

    public DateOnly? Desde => Hay ? Dias.Min(d => d.Fecha) : null;

    public DateOnly? Hasta => Hay ? Dias.Max(d => d.Fecha) : null;

    /// <summary>Texto corto para pantalla y reportes, o <c>null</c> si no hay nada que recalcular.</summary>
    public string? Resumen => Hay
        ? $"{Trabajadores} trabajador(es) y {Dias.Count} día(s) con la programación cambiada, " +
          $"del {Desde:dd/MM/yyyy} al {Hasta:dd/MM/yyyy}" +
          (Dias.Any(d => d.SinContextoCapturado)
              ? $" ({Dias.Count(d => d.SinContextoCapturado)} calculado(s) antes de registrar los turnos vecinos: " +
                "basta un recálculo)"
              : "")
        : null;
}
