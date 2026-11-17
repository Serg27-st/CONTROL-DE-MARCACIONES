using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Justificaciones;

namespace ControlMarcacion.Domain.Tests.Asistencia.F1;

/// <summary>
/// Fixtures de turnos para las pruebas de contrato F1.
/// </summary>
/// <remarks>
/// <para>
/// Las F1 fijan el comportamiento del motor <b>antes</b> de tocar código productivo. Por eso
/// los turnos se construyen en memoria con la configuración F0 (DIU 07:00–17:21, NOC
/// 19:00–05:21, refrigerio 45, jornada ordinaria 576) sin tocar <c>DatosSemilla</c> ni la
/// base real: la base conserva 17:22/05:22 y refrigerio 0 porque las F1 no autorizan todavía
/// ninguna migración.
/// </para>
/// <para>
/// Los fixtures reflejan únicamente los campos del dominio existente (<see cref="Turno"/>).
/// No se inventan campos nuevos aquí: la ventana horaria de refrigerio y el umbral
/// configurable viven en F2 y aparecen como <c>Skip</c> en <c>F1_PendientesF2.cs</c>.
/// </para>
/// </remarks>
internal static class F1_FixturesTurnos
{
    /// <summary>Miércoles 1 de julio de 2026: día laborable típico para DIU/NOC.</summary>
    public static readonly DateOnly Miercoles = new(2026, 7, 1);

    /// <summary>Viernes 27 de noviembre de 2026: último día dentro de la versión "histórica".</summary>
    public static readonly DateOnly ViernesVigenciaHistorica = new(2026, 11, 27);

    /// <summary>Martes 1 de diciembre de 2026: primer día dentro de la nueva versión.</summary>
    public static readonly DateOnly MartesVigenciaNueva = new(2026, 12, 1);

    /// <summary>Sábado 4 de julio de 2026: para el régimen sábado extraordinario.</summary>
    public static readonly DateOnly Sabado = new(2026, 7, 4);

    /// <summary>Domingo 5 de julio de 2026: descanso semanal por omisión.</summary>
    public static readonly DateOnly Domingo = new(2026, 7, 5);

    /// <summary>
    /// DIU con la configuración F0: 07:00–17:21, refrigerio 45, jornada ordinaria 576.
    /// </summary>
    public static Turno DiuNuevo() => new()
    {
        Id = 1,
        Codigo = "DIU",
        Nombre = "Diurno",
        HoraInicio = new TimeOnly(7, 0),
        HoraFin = new TimeOnly(17, 21),
        MinutosRefrigerio = 45,
        MinutosTolerancia = 5,
        MinutosAnticipacionEntrada = 15,
        MinutosAnticipacionSalida = 5,
        MinutosGraciaSalida = 0,
        MinutosJornadaOrdinaria = 576,
        DiasAplicables = DiasSemana.LunesASabado
    };

    /// <summary>
    /// DIU con la configuración <b>histórica</b>: 07:00–17:22, refrigerio 0. Es la que trae
    /// hoy la base real y la que debería seguir rigiendo los recálculos de fechas anteriores
    /// a la apertura de la nueva versión. Se mantiene para la prueba de vigencia.
    /// </summary>
    public static Turno DiuHistorico() => new()
    {
        Id = 1,
        Codigo = "DIU",
        Nombre = "Diurno",
        HoraInicio = new TimeOnly(7, 0),
        HoraFin = new TimeOnly(17, 22),
        MinutosRefrigerio = 0,
        MinutosTolerancia = 5,
        MinutosAnticipacionEntrada = 15,
        MinutosAnticipacionSalida = 5,
        MinutosGraciaSalida = 0,
        MinutosJornadaOrdinaria = 480,
        DiasAplicables = DiasSemana.LunesASabado
    };

    /// <summary>
    /// NOC con la configuración F0: 19:00–05:21 del día siguiente, refrigerio 45, jornada
    /// ordinaria 576.
    /// </summary>
    public static Turno NocNuevo() => new()
    {
        Id = 2,
        Codigo = "NOC",
        Nombre = "Nocturno",
        HoraInicio = new TimeOnly(19, 0),
        HoraFin = new TimeOnly(5, 21),
        MinutosRefrigerio = 45,
        MinutosTolerancia = 5,
        MinutosAnticipacionEntrada = 15,
        MinutosAnticipacionSalida = 5,
        MinutosGraciaSalida = 0,
        MinutosJornadaOrdinaria = 576,
        DiasAplicables = DiasSemana.LunesASabado
    };

    /// <summary>
    /// DIU con la ventana de refrigerio activa (12:30–13:15). F2.
    /// </summary>
    public static Turno DiuConVentana(TimeOnly? inicio = null, TimeOnly? fin = null)
    {
        var t = DiuNuevo();
        t.HoraInicioRefrigerio = inicio ?? new TimeOnly(12, 30);
        t.HoraFinRefrigerio = fin ?? new TimeOnly(13, 15);
        return t;
    }

    /// <summary>
    /// NOC con ventana configurable. Por omisión 21:30–22:15 (15 min en la franja nocturna).
    /// </summary>
    public static Turno NocConVentana(TimeOnly? inicio = null, TimeOnly? fin = null)
    {
        var t = NocNuevo();
        t.HoraInicioRefrigerio = inicio ?? new TimeOnly(21, 30);
        t.HoraFinRefrigerio = fin ?? new TimeOnly(22, 15);
        return t;
    }

    /// <summary>
    /// DIU sábado extraordinario con umbral 15:00. F2.1. Mantiene el mismo horario del turno
    /// base (07:00–17:21), y añade el umbral y la ventana de refrigerio habitual 11:00–11:45.
    /// </summary>
    /// <remarks>
    /// Representa la configuración que GCA activaría en producción cuando RRHH valide el
    /// salto de minutos entre 15:00 y 15:01. El escalar sigue siendo 45 porque la regla usa
    /// el campo <c>MinutosRefrigerio</c>; la ventana (11:00–11:45) solo influye si la salida
    /// cae dentro del tramo ordinario, cosa que no ocurre en sábado (todo es HE).
    /// </remarks>
    public static Turno DiuSabadoExtraordinario() => new()
    {
        Id = 1,
        Codigo = "DIU",
        Nombre = "Diurno sábado extraordinario",
        HoraInicio = new TimeOnly(7, 0),
        HoraFin = new TimeOnly(17, 21),
        MinutosRefrigerio = 45,
        HoraInicioRefrigerio = new TimeOnly(11, 0),
        HoraFinRefrigerio = new TimeOnly(11, 45),
        UmbralSalidaRefrigerio = new TimeOnly(15, 0),
        MinutosTolerancia = 5,
        MinutosAnticipacionEntrada = 15,
        MinutosAnticipacionSalida = 5,
        MinutosGraciaSalida = 0,
        MinutosJornadaOrdinaria = 576,
        DiasAplicables = DiasSemana.LunesASabado
    };

    /// <summary>Permiso parcial listo para inyectarse en <see cref="EntradaCalculo.Justificacion"/>.</summary>
    public static JustificacionAplicable Permiso(TimeOnly desde, TimeOnly hasta, long id = 100) =>
        new()
        {
            Id = id,
            Tipo = TipoJustificacion.PermisoParcial,
            ComputaComoAsistencia = true,
            Comportamiento = ComportamientoAusencia.PermisoParcial,
            MinutosJustificados = (int)(hasta.ToTimeSpan() - desde.ToTimeSpan()).TotalMinutes,
            InicioPermiso = desde,
            FinPermiso = hasta,
            Motivo = "Retraso de movilidad empresarial"
        };

    public static EntradaCalculo Entrada(
        DateOnly fecha,
        Turno? turno,
        JustificacionAplicable? justificacion = null,
        bool esFeriado = false,
        params DateTime[] marcaciones) =>
        new()
        {
            Fecha = fecha,
            Turno = turno,
            Marcaciones = marcaciones,
            EsFeriado = esFeriado,
            Justificacion = justificacion
        };
}
