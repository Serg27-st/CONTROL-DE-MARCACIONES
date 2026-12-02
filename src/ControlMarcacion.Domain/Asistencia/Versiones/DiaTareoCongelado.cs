namespace ControlMarcacion.Domain.Asistencia.Versiones;

/// <summary>
/// El resultado de tareo de un trabajador y un día, tal como quedó congelado en una versión final.
/// </summary>
/// <remarks>
/// <para>
/// Es una copia inmutable de lo que <see cref="TareoDiario"/> guarda como <b>resultado</b> del
/// cálculo: conceptos de asistencia, minutos, días e incidencias. No guarda montos económicos ni
/// diagnósticos clínicos, y no referencia asignaciones, rotaciones ni cuadrillas: se compara solo
/// lo que el cálculo produjo, no cómo se programó.
/// </para>
/// <para>
/// <see cref="Observacion"/> y <see cref="CalculadoEn"/> se conservan para trazabilidad pero
/// <b>no entran en la huella ni en la comparación</b>: la primera es la explicación en texto de
/// los demás campos y la segunda cambia en cada recálculo aunque el resultado sea idéntico.
/// </para>
/// </remarks>
public sealed record DiaTareoCongelado
{
    public required long TrabajadorId { get; init; }

    public required DateOnly Fecha { get; init; }

    public long? TurnoId { get; init; }

    /// <summary>Código del turno con que se calculó el día (<c>DIU</c>, <c>NOC</c>…), para leer la versión sin el catálogo.</summary>
    public string? CodigoTurno { get; init; }

    public required EstadoTareo Estado { get; init; }

    public TipoIncidencia? TipoIncidencia { get; init; }

    public bool RequiereValidacion { get; init; }

    public DateTime? EntradaReal { get; init; }

    public DateTime? SalidaReal { get; init; }

    public int MinutosTrabajados { get; init; }

    public int MinutosOrdinarios { get; init; }

    public int MinutosExtra25 { get; init; }

    public int MinutosExtra35 { get; init; }

    public int MinutosNocturnos { get; init; }

    public int MinutosExtra25Nocturnos { get; init; }

    public int MinutosExtra35Nocturnos { get; init; }

    /// <summary>
    /// Nocturnos ∩ HE100 exactos (F6-R3.4). Nulo = el día se congeló sin ese dato (versión anterior o sin tramo al 100 %):
    /// la proyección usa su derivación histórica y no lo reconstruye. Entra en la huella solo cuando no es nulo, para que
    /// las huellas ya selladas no cambien.
    /// </summary>
    public int? MinutosExtra100Nocturnos { get; init; }

    public int MinutosTardanza { get; init; }

    public int MinutosSalidaAnticipada { get; init; }

    public TipoDiaNoLaborable TipoDiaNoLaborable { get; init; }

    public bool EsDescansoProgramado { get; init; }

    public TipoCoincidenciaFeriadoDescanso CoincidenciaFeriadoDescanso { get; init; }

    public int MarcacionesFueraVentana { get; init; }

    /// <summary>
    /// Código del tipo de ausencia de la justificación aplicada (<c>DM</c>, <c>VACACI</c>…), que es lo que
    /// reparte los días en las columnas del tareo final. Nulo si el día no tiene justificación.
    /// </summary>
    public string? CodigoAusencia { get; init; }

    /// <summary>Explicación del día. Se conserva; no entra en la huella ni en la comparación.</summary>
    public string? Observacion { get; init; }

    /// <summary>Cuándo se calculó la fila de trabajo de la que sale. No entra en la huella ni en la comparación.</summary>
    public DateTime? CalculadoEn { get; init; }

    /// <summary>
    /// Congela una fila de trabajo. El código de turno y el de ausencia vienen aparte porque
    /// <see cref="TareoDiario"/> solo guarda sus identificadores.
    /// </summary>
    public static DiaTareoCongelado Desde(TareoDiario tareo, string? codigoTurno, string? codigoAusencia)
    {
        ArgumentNullException.ThrowIfNull(tareo);

        return new DiaTareoCongelado
        {
            TrabajadorId = tareo.TrabajadorId,
            Fecha = tareo.Fecha,
            TurnoId = tareo.TurnoId,
            CodigoTurno = tareo.TurnoId is null ? null : codigoTurno,
            Estado = tareo.Estado,
            TipoIncidencia = tareo.TipoIncidencia,
            RequiereValidacion = tareo.RequiereValidacion,
            EntradaReal = tareo.EntradaReal,
            SalidaReal = tareo.SalidaReal,
            MinutosTrabajados = tareo.MinutosTrabajados,
            MinutosOrdinarios = tareo.MinutosOrdinarios,
            MinutosExtra25 = tareo.MinutosExtra25,
            MinutosExtra35 = tareo.MinutosExtra35,
            MinutosNocturnos = tareo.MinutosNocturnos,
            MinutosExtra25Nocturnos = tareo.MinutosExtra25Nocturnos,
            MinutosExtra35Nocturnos = tareo.MinutosExtra35Nocturnos,
            MinutosExtra100Nocturnos = tareo.MinutosExtra100Nocturnos,
            MinutosTardanza = tareo.MinutosTardanza,
            MinutosSalidaAnticipada = tareo.MinutosSalidaAnticipada,
            TipoDiaNoLaborable = tareo.TipoDiaNoLaborable,
            EsDescansoProgramado = tareo.EsDescansoProgramado,
            CoincidenciaFeriadoDescanso = tareo.CoincidenciaFeriadoDescanso,
            MarcacionesFueraVentana = tareo.MarcacionesFueraVentana,
            CodigoAusencia = codigoAusencia,
            Observacion = tareo.Observacion,
            CalculadoEn = tareo.CalculadoEn
        };
    }
}
