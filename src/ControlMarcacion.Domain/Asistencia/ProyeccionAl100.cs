namespace ControlMarcacion.Domain.Asistencia;

/// <summary>
/// Cuánto de un día de tareo ya calculado va al 100 %, para los libros y la liquidación.
/// </summary>
/// <remarks>
/// <para>
/// <c>TareoDiario</c> no guarda una columna de HE100: guarda el total físico y ordinario/25/35, y el
/// 100 % es el remanente (<see cref="ResultadoCalculo.MinutosExtra100"/>). Un día no laborable
/// completo guarda 0/0/0 y todo va al 100 %. Desde F6-R3.2, una jornada que cruza medianoche entre
/// un día laborable y un feriado guarda en ordinario/25/35 solo lo que cae fuera del feriado, y el
/// remanente es lo trabajado dentro de él.
/// </para>
/// <para>
/// Esta clase es la única regla de ese remanente: los dos Excel (trabajo y final) y la liquidación
/// la usan, para que no puedan decir cosas distintas.
/// </para>
/// </remarks>
public static class ProyeccionAl100
{
    /// <summary>Cómo se proyecta el 100 % de un día según el motor que lo calculó.</summary>
    public enum Modo
    {
        /// <summary>Versiones anteriores: solo lo trabajado en día no laborable.</summary>
        SoloDiaNoLaborable,

        /// <summary>Más el remanente del sábado que entra al domingo.</summary>
        ConRemanenteDeSabado,

        /// <summary>Más el remanente de cualquier cruce de medianoche con un feriado (F6-R3.2).</summary>
        PorTramoCalendario,

        /// <summary>
        /// Como <see cref="PorTramoCalendario"/>, pero los nocturnos al 100 % salen del dato exacto que persiste el
        /// motor cuando existe (F6-R3.4). Sin el dato (<c>null</c>) se conserva la derivación histórica: nunca se
        /// reconstruye con el catálogo de turnos de hoy.
        /// </summary>
        NocturnosExactos
    }

    /// <summary>Reparto de un día: minutos y minutos nocturnos al 100 %, y si sus 25/35/ordinarios cuentan.</summary>
    /// <param name="Minutos">Minutos al 100 %.</param>
    /// <param name="Nocturnos">Minutos nocturnos al 100 %.</param>
    /// <param name="AportaOrdinariosYExtras">
    /// Los ordinarios, HE25 y HE35 del día entran a sus columnas. Falso en un día no laborable
    /// completo: ahí todo es 100 % y lo guardado por motores anteriores no se suma.
    /// </param>
    public readonly record struct Dia(int Minutos, int Nocturnos, bool AportaOrdinariosYExtras);

    public static Dia De(
        Modo modo,
        DateOnly fecha,
        TipoDiaNoLaborable tipo,
        DateTime? salidaReal,
        int trabajados,
        int ordinarios,
        int extra25,
        int extra35,
        int nocturnos,
        int extra25Nocturnos,
        int extra35Nocturnos,
        int? extra100Nocturnos = null)
    {
        var dia = Derivado(
            modo, fecha, tipo, salidaReal, trabajados, ordinarios, extra25, extra35, nocturnos,
            extra25Nocturnos, extra35Nocturnos);

        // F6-R3.4: el dato exacto manda cuando existe y el modo lo admite; acotado a su tramo para que un dato corrupto
        // no pueda exceder el 100 % ni los nocturnos totales.
        return modo == Modo.NocturnosExactos && extra100Nocturnos is { } exacto
            ? dia with { Nocturnos = Math.Clamp(exacto, 0, Math.Min(dia.Minutos, nocturnos)) }
            : dia;
    }

    private static Dia Derivado(
        Modo modo,
        DateOnly fecha,
        TipoDiaNoLaborable tipo,
        DateTime? salidaReal,
        int trabajados,
        int ordinarios,
        int extra25,
        int extra35,
        int nocturnos,
        int extra25Nocturnos,
        int extra35Nocturnos)
    {
        var resto = Math.Max(0, trabajados - ordinarios - extra25 - extra35);
        var cruzaMedianoche = salidaReal is { } s && DateOnly.FromDateTime(s) > fecha;
        var medianoche = fecha.AddDays(1).ToDateTime(TimeOnly.MinValue);

        if (tipo != TipoDiaNoLaborable.Ninguno)
        {
            // Un feriado que inicia aquí y sigue en un día hábil: lo que se guardó en ordinario/25/35
            // es el tramo posterior a las 00:00; el 100 % es el remanente (el tramo del feriado).
            // Un cruce genuino siempre deja un remanente (el tramo del feriado). Una fila de un motor anterior que
            // clasificó todo como ordinario/25/35 (resto 0) no es un cruce: su 100 % sigue siendo todo lo trabajado.
            var mixto = modo >= Modo.PorTramoCalendario
                        && cruzaMedianoche
                        && ordinarios + extra25 + extra35 > 0
                        && resto > 0;

            if (!mixto)
            {
                return new Dia(trabajados, nocturnos, AportaOrdinariosYExtras: false);
            }

            // El tramo posterior no lleva refrigerio en la fila: son (ord+25+35) minutos desde las 00:00.
            var nocturnosDelTramoFinal = CalculadoraTareo.MinutosEnFranjaNocturna(
                medianoche, medianoche.AddMinutes(ordinarios + extra25 + extra35));

            return new Dia(
                resto,
                Math.Clamp(nocturnos - nocturnosDelTramoFinal, 0, resto),
                AportaOrdinariosYExtras: true);
        }

        if (modo == Modo.SoloDiaNoLaborable)
        {
            return new Dia(0, 0, AportaOrdinariosYExtras: true);
        }

        // Sábado extraordinario: ya venía proyectado (sin ordinarios, todo es sobretiempo y el remanente
        // pasa al domingo).
        if (fecha.DayOfWeek == DayOfWeek.Saturday && ordinarios == 0)
        {
            return new Dia(
                resto,
                Math.Clamp(nocturnos - extra25Nocturnos - extra35Nocturnos, 0, resto),
                AportaOrdinariosYExtras: true);
        }

        // Jornada laborable que termina dentro de un feriado: su remanente es lo trabajado desde las 00:00.
        if (modo >= Modo.PorTramoCalendario && cruzaMedianoche && resto > 0)
        {
            var nocturnosDelTramoFinal = CalculadoraTareo.MinutosEnFranjaNocturna(
                medianoche, medianoche.AddMinutes(resto));

            return new Dia(
                resto,
                Math.Clamp(nocturnosDelTramoFinal, 0, Math.Max(0, nocturnos - extra25Nocturnos - extra35Nocturnos)),
                AportaOrdinariosYExtras: true);
        }

        return new Dia(0, 0, AportaOrdinariosYExtras: true);
    }
}
