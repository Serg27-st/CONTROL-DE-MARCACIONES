using ControlMarcacion.Domain.Comun;

namespace ControlMarcacion.Domain.Catalogos;

/// <summary>
/// Turno de trabajo. Los cinco turnos iniciales son datos semilla, no código:
/// DIU (07:00–19:00), NOC (19:00–07:00), SAB (07:00–15:00, solo Planta 01),
/// DOM1 (07:00–15:00) y DOM2 (07:00–19:00).
/// </summary>
public class Turno : EntidadBase
{
    public string Codigo { get; set; } = null!;

    public string Nombre { get; set; } = null!;

    public TimeOnly HoraInicio { get; set; }

    public TimeOnly HoraFin { get; set; }

    /// <summary>
    /// Minutos de refrigerio que se <b>descuentan</b> de la jornada. Cero si el refrigerio
    /// es tiempo pagado.
    /// </summary>
    /// <remarks>
    /// <b>En GCA vale cero en los cinco turnos.</b> El refrigerio se computa como hora de
    /// labor —es tiempo pagado— y por eso no se descuenta de nada. Es el pacto en contrario
    /// que admite el D.S. 007-2002-TR: la ley solo exige que el refrigerio no forme parte
    /// de la jornada <i>salvo convenio</i>, y aquí lo hay.
    ///
    /// Ojo con lo que mide este campo: <b>no</b> es cuánto dura el refrigerio, sino cuánto
    /// hay que restarle a la jornada por él. Escribir 60 aquí pensando en "una hora de
    /// almuerzo" le quita al trabajador una hora pagada.
    ///
    /// El campo se conserva y sigue siendo editable por turno porque la regla es una
    /// política de GCA, no una ley: si mañana un turno pasara a tener refrigerio no
    /// remunerado, debe resolverse con un UPDATE y no con un despliegue. El refrigerio
    /// tampoco se marca —el equipo solo registra entrada y salida—, así que de descontarse
    /// solo puede hacerse como valor fijo.
    /// </remarks>
    public int MinutosRefrigerio { get; set; }

    /// <summary>
    /// Hora en que empieza el refrigerio dentro del turno, cuando hay una ventana definida.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Si está presente, el motor descuenta el refrigerio <b>del tramo real donde cae</b>
    /// —ordinario, sobretiempo, nocturno, trabajo en descanso—, no como escalar global. Con
    /// ventana 12:30–13:15 en un turno 07:00–17:21 el refrigerio no "come" los primeros 15
    /// minutos de HE cuando la salida pasa de 17:21; con ventana 21:30–22:15 en un turno
    /// 19:00–05:21, la intersección con la franja 22:00–06:00 determina qué 15 minutos se
    /// restan de los nocturnos.
    /// </para>
    /// <para>
    /// Debe ir siempre pareada con <see cref="HoraFinRefrigerio"/> y respetar
    /// <see cref="MinutosRefrigerio"/>: la duración del intervalo tiene que coincidir con el
    /// escalar. Es un dato redundante a propósito: el escalar sigue siendo la fuente de
    /// verdad numérica y el intervalo decide la ubicación.
    /// </para>
    /// <para>
    /// Nulo: el motor cae al comportamiento previo a F2 (descuento escalar sobre la jornada
    /// total). Es la vía de retrocompatibilidad para los turnos históricos.
    /// </para>
    /// </remarks>
    public TimeOnly? HoraInicioRefrigerio { get; set; }

    /// <summary>
    /// Hora en que termina el refrigerio. Debe ir pareada con <see cref="HoraInicioRefrigerio"/>.
    /// En un turno que cruza medianoche, una hora menor que <see cref="HoraInicio"/> se ancla
    /// al día siguiente al calcular.
    /// </summary>
    public TimeOnly? HoraFinRefrigerio { get; set; }

    /// <summary>
    /// Umbral de salida por debajo del cual el refrigerio no se descuenta.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Modela la regla del sábado extraordinario diurno: si la salida es menor o igual al
    /// umbral (15:00 para GCA), no se descuenta refrigerio porque es física y
    /// administrativamente implausible que el trabajador lo haya tomado en una jornada de
    /// 8 horas sin interrupción formal. Si la salida es estrictamente mayor que el umbral,
    /// se descuentan los minutos completos configurados.
    /// </para>
    /// <para>
    /// Nulo: el refrigerio se descuenta siempre, como en F2. Es el valor por omisión y la
    /// vía de retrocompatibilidad para el DIU histórico L-V.
    /// </para>
    /// <para>
    /// GCA acepta la discontinuidad del umbral inclusivo (≤), de 480 a 436 minutos
    /// reconocidos entre las 15:00 y las 15:01 con 45 minutos de refrigerio.
    /// </para>
    /// </remarks>
    public TimeOnly? UmbralSalidaRefrigerio { get; set; }

    /// <summary>
    /// Tolerancia de llegada antes de considerar la marcación como tardanza.
    /// La tolerancia es <b>inclusiva</b>: llegar exactamente en el minuto límite es puntual.
    /// </summary>
    /// <remarks>
    /// Mide minutos <b>después</b> de <see cref="HoraInicio"/> y solo decide si hubo tardanza.
    /// No confundir con <see cref="MinutosAnticipacionEntrada"/>, que mide minutos
    /// <b>antes</b> y decide si la marcación pertenece a este turno.
    /// </remarks>
    public int MinutosTolerancia { get; set; }

    /// <summary>
    /// Cuántos minutos antes de <see cref="HoraInicio"/> una marcación todavía cuenta como
    /// la <b>entrada</b> de este turno.
    /// </summary>
    /// <remarks>
    /// Resuelve una pregunta distinta de la tolerancia: la tolerancia pregunta
    /// "¿llegó tarde?", esta ventana pregunta "¿esta marca es la entrada de este turno?".
    /// El equipo no distingue entrada de salida, así que el motor tiene que decidirlo por
    /// cercanía a los extremos del turno, y necesita saber cuánta anticipación es normal.
    ///
    /// Es configurable por turno desde el catálogo, no una constante: cada planta tiene su
    /// propia costumbre de a qué hora empieza a llegar la gente.
    /// </remarks>
    public int MinutosAnticipacionEntrada { get; set; } = 15;

    /// <summary>
    /// Cuántos minutos antes de <see cref="HoraFin"/> una marcación todavía cuenta como
    /// la <b>salida</b> de este turno.
    /// </summary>
    /// <remarks>
    /// Es deliberadamente más estrecha que la de entrada: llegar temprano es normal, pero
    /// irse temprano es una salida anticipada que debe quedar registrada como tal y no
    /// absorberse en silencio dentro de la ventana.
    /// </remarks>
    public int MinutosAnticipacionSalida { get; set; } = 5;

    /// <summary>
    /// Cuántos minutos después de <see cref="HoraFin"/> una salida todavía se computa como si
    /// hubiera ocurrido a la hora del turno: sin sobretiempo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Es el simétrico de la entrada. Llegar antes nunca generó sobretiempo —la jornada se
    /// computa desde la hora del turno—, pero salir diez minutos después, que es lo que
    /// tarda la cola frente al lector, sí lo generaba. La gracia es <b>inclusiva</b>, como la
    /// tolerancia, y pasada la gracia se computa todo desde <see cref="HoraFin"/>: es un
    /// margen, no un corrimiento del horario.
    /// </para>
    /// <para>
    /// ⚠️ <b>Arranca en 0 y lo decide GCA, no el sistema.</b> El art. 9 del TUO del
    /// D.S. 007-2002-TR considera autorizado tácitamente el sobretiempo que se acredita
    /// aunque no se haya ordenado, así que la gracia tiene que ser corta y responder a una
    /// política aprobada, nunca a "limpiar" sobretiempo incómodo. Las marcas reales se
    /// conservan y la observación del día declara los minutos que no se computaron.
    /// </para>
    /// </remarks>
    public int MinutosGraciaSalida { get; set; }

    /// <summary>
    /// Jornada ordinaria en minutos. Por defecto 480 (8 horas), que es el máximo legal
    /// diario en Perú. Todo lo trabajado por encima es hora extra.
    /// </summary>
    public int MinutosJornadaOrdinaria { get; set; } = 480;

    /// <summary>Días de la semana en que aplica este turno.</summary>
    public DiasSemana DiasAplicables { get; set; }

    /// <summary>
    /// Plantas donde este turno está habilitado. Vacío significa que aplica a todas.
    /// Es lo que modela que el turno especial de sábado exista solo en Planta 01,
    /// sin condiciones cableadas en el código.
    /// </summary>
    public ICollection<TurnoPlanta> PlantasHabilitadas { get; set; } = [];

    /// <summary>
    /// El horario que rigió en cada rango de fechas. Los campos de arriba son los de la
    /// versión <b>abierta</b>: lo que se edita en el catálogo y lo que rige hoy.
    /// </summary>
    /// <remarks>
    /// El cálculo nunca lee el horario de aquí arriba directamente: lo resuelve por la
    /// versión vigente a la fecha que calcula. Ver <see cref="VersionTurno"/>.
    /// </remarks>
    public ICollection<VersionTurno> Versiones { get; set; } = [];

    /// <summary>
    /// El turno termina al día siguiente (por ejemplo 19:00 → 07:00).
    /// </summary>
    /// <remarks>
    /// Cuando esto es verdadero, <b>la jornada se imputa al día en que inicia el turno</b>.
    /// Es la principal fuente de errores en los sistemas de asistencia.
    /// </remarks>
    public bool CruzaMedianoche => HoraFin <= HoraInicio;

    /// <summary>La configuración diurna habilita el refrigerio condicional para el sábado extraordinario.</summary>
    public bool AplicaUmbralRefrigerioSabado() => !CruzaMedianoche
        && (DiasAplicables & DiasSemana.Sabado) != 0
        && UmbralSalidaRefrigerio is { } umbral && umbral > HoraInicio && umbral <= HoraFin;

    /// <summary>Duración bruta del turno en minutos, sin descontar el refrigerio.</summary>
    public int DuracionBrutaMinutos => CruzaMedianoche
        ? (int)(TimeSpan.FromDays(1) - HoraInicio.ToTimeSpan() + HoraFin.ToTimeSpan()).TotalMinutes
        : (int)(HoraFin.ToTimeSpan() - HoraInicio.ToTimeSpan()).TotalMinutes;

    /// <summary>Duración efectiva del turno, ya descontado el refrigerio.</summary>
    public int DuracionEfectivaMinutos => DuracionBrutaMinutos - MinutosRefrigerio;

    /// <summary>
    /// Hora a partir de la cual una marcación se considera la entrada de este turno.
    /// </summary>
    public TimeOnly InicioVentanaEntrada => HoraInicio.AddMinutes(-MinutosAnticipacionEntrada);

    /// <summary>
    /// Hora a partir de la cual una marcación se considera la salida de este turno.
    /// </summary>
    public TimeOnly InicioVentanaSalida => HoraFin.AddMinutes(-MinutosAnticipacionSalida);

    /// <summary>
    /// Hora límite para llegar sin que se considere tardanza.
    /// </summary>
    public TimeOnly LimiteTolerancia => HoraInicio.AddMinutes(MinutosTolerancia);

    /// <summary>
    /// Hora límite para salir sin que los minutos posteriores al fin cuenten como sobretiempo.
    /// </summary>
    public TimeOnly LimiteGraciaSalida => HoraFin.AddMinutes(MinutosGraciaSalida);

    /// <summary>
    /// Verifica la coherencia de la ventana horaria del refrigerio con el resto del turno.
    /// </summary>
    /// <remarks>
    /// Devuelve <c>null</c> cuando la configuración es válida, o el mensaje de la primera
    /// inconsistencia encontrada. Es una función pura: no toca base ni servicios, para que
    /// pueda llamarse tanto desde el servicio al guardar como desde un test.
    /// <list type="bullet">
    ///   <item>Las dos horas deben estar informadas o ambas nulas.</item>
    ///   <item>La duración debe coincidir con <see cref="MinutosRefrigerio"/>.</item>
    ///   <item>El intervalo debe caer dentro del turno (anclado al cruce de medianoche).</item>
    /// </list>
    /// </remarks>
    public string? ValidarVentanaRefrigerio()
    {
        var tieneInicio = HoraInicioRefrigerio.HasValue;
        var tieneFin = HoraFinRefrigerio.HasValue;

        if (tieneInicio != tieneFin)
        {
            return "La ventana de refrigerio debe llevar inicio y fin, o dejar ambas vacías.";
        }

        if (!tieneInicio)
        {
            return null;
        }

        var hi = HoraInicioRefrigerio!.Value;
        var hf = HoraFinRefrigerio!.Value;

        // Para turnos que cruzan medianoche, las horas menores que HoraInicio corresponden al
        // día siguiente: se desplazan 1440 min al medir la duración y la contención.
        var minutosInicio = hi.ToTimeSpan().TotalMinutes
                            + (CruzaMedianoche && hi < HoraInicio ? 1440 : 0);
        var minutosFin = hf.ToTimeSpan().TotalMinutes
                         + (CruzaMedianoche && hf < HoraInicio ? 1440 : 0);
        var duracion = (int)(minutosFin - minutosInicio);

        if (duracion <= 0)
        {
            return "El fin del refrigerio debe ser posterior al inicio.";
        }

        if (duracion != MinutosRefrigerio)
        {
            return $"La duración del refrigerio ({duracion} min) no coincide con " +
                   $"MinutosRefrigerio ({MinutosRefrigerio}).";
        }

        var minutosInicioTurno = HoraInicio.ToTimeSpan().TotalMinutes;
        var minutosFinTurno = HoraFin.ToTimeSpan().TotalMinutes
                              + (CruzaMedianoche ? 1440 : 0);

        if (minutosInicio < minutosInicioTurno || minutosFin > minutosFinTurno)
        {
            return "La ventana de refrigerio debe caer dentro del turno.";
        }

        return null;
    }

    /// <summary>
    /// Verifica la coherencia del umbral de salida que suprime el descuento de refrigerio.
    /// Devuelve <c>null</c> si es válido o no está informado.
    /// </summary>
    /// <remarks>
    /// El umbral debe caer dentro del turno —entre <see cref="HoraInicio"/> y
    /// <see cref="HoraFin"/>, anclado al cruce de medianoche—, y no debe coincidir con el
    /// inicio del turno (sería imposible salir antes de empezar). Un umbral igual a
    /// <see cref="HoraFin"/> es válido: significa "si sale a la hora del turno o antes".
    /// </remarks>
    public string? ValidarUmbralSalidaRefrigerio()
    {
        if (UmbralSalidaRefrigerio is not { } umbral)
        {
            return null;
        }

        var minutosUmbral = umbral.ToTimeSpan().TotalMinutes
                            + (CruzaMedianoche && umbral < HoraInicio ? 1440 : 0);
        var minutosInicioTurno = HoraInicio.ToTimeSpan().TotalMinutes;
        var minutosFinTurno = HoraFin.ToTimeSpan().TotalMinutes
                              + (CruzaMedianoche ? 1440 : 0);

        if (minutosUmbral <= minutosInicioTurno || minutosUmbral > minutosFinTurno)
        {
            return "El umbral de salida debe caer dentro del turno, estrictamente después " +
                   "del inicio y no más allá del fin.";
        }

        return null;
    }
}

[Flags]
public enum DiasSemana
{
    Ninguno = 0,
    Lunes = 1,
    Martes = 2,
    Miercoles = 4,
    Jueves = 8,
    Viernes = 16,
    Sabado = 32,
    Domingo = 64,

    LunesASabado = Lunes | Martes | Miercoles | Jueves | Viernes | Sabado,
    Todos = LunesASabado | Domingo
}
