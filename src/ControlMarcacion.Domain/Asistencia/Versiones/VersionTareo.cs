using ControlMarcacion.Domain.Comun;

namespace ControlMarcacion.Domain.Asistencia.Versiones;

/// <summary>
/// Una versión final del tareo de una planta y un periodo: una fotografía que no se modifica.
/// </summary>
/// <remarks>
/// <para>
/// No hereda de <c>EntidadBase</c> a propósito, igual que la bitácora de auditoría: no tiene
/// <c>Activo</c>, <c>ModificadoEn</c> ni baja lógica porque no se edita ni se retira. Una corrección
/// es <b>otra versión</b> (el número siguiente), nunca un cambio a esta. La inmutabilidad se
/// defiende en tres capas: las propiedades son de solo inicialización y no hay métodos que las
/// cambien; <c>MarcacionDbContext</c> rechaza guardar una fila modificada o eliminada de estas
/// tablas; y la base tiene triggers que abortan cualquier UPDATE o DELETE.
/// </para>
/// <para>
/// Guarda todo lo necesario para reconstruir el Excel sin consultar datos vivos: el alcance
/// (planta y periodo con sus nombres de entonces), el padrón con sus datos de entonces, los días
/// calculados y los anexos. Solo conceptos de asistencia —minutos, días, incidencias—: ningún
/// monto económico salvo la movilidad expresamente congelada, y ningún diagnóstico clínico.
/// </para>
/// <para>
/// Lleva dos huellas distintas. <see cref="HuellaContenido"/> es la de <b>resultados</b> (contrato
/// <c>tareo-contenido/v1</c>, el que compara <see cref="ComparadorVersionesTareo"/>).
/// <see cref="HuellaSnapshot"/> cubre <b>todo lo congelado</b>, incluidos observaciones, datos del
/// padrón, anexos y la cabecera. Ninguna es la huella de las <b>entradas</b> del cálculo, que no
/// existe todavía.
/// </para>
/// </remarks>
public class VersionTareo
{
    public long Id { get; private set; }

    public required long PlantaId { get; init; }

    public required long PeriodoId { get; init; }

    /// <summary>1 para la primera versión de la planta y el periodo; la siguiente suma uno.</summary>
    public required int Numero { get; init; }

    // ---------- Alcance, tal como era al validar ----------

    public required string PlantaNombre { get; init; }

    public required string PeriodoCodigo { get; init; }

    public required string PeriodoNombre { get; init; }

    public required DateOnly FechaInicio { get; init; }

    public required DateOnly FechaFin { get; init; }

    public required string RazonSocial { get; init; }

    /// <summary>Mes del periodo en mayúsculas, como lo escribe el encabezado del Excel.</summary>
    public required string NombreMes { get; init; }

    // ---------- Quién, cuándo y por qué ----------

    public required DateTime ValidadaEn { get; init; }

    public required string ValidadaPor { get; init; }

    public required string Motivo { get; init; }

    /// <summary>El <c>CalculadoEn</c> más antiguo entre los días que se congelaron.</summary>
    public DateTime? CalculoMasAntiguo { get; init; }

    /// <summary>Días con algo pendiente (incidencias sin resolver) que se autorizó congelar así.</summary>
    public int PendientesAutorizados { get; init; }

    /// <summary>Por qué se autorizó congelar con pendientes. Obligatorio si hay pendientes autorizados.</summary>
    public string? MotivoAutorizacion { get; init; }

    /// <summary>Identifica las reglas del motor con que se calculó (el mismo contenido pudo salir distinto con otras reglas).</summary>
    public required string VersionMotor { get; init; }

    /// <summary>Total de movilidad congelado. Nulo en versiones anteriores: no se reconstruye.</summary>
    public decimal? MontoMovilidadTotal { get; init; }

    // ---------- Huellas (se fijan una sola vez, con Sellar) ----------

    /// <summary>Huella de los resultados (ver <see cref="Versiones.HuellaContenido"/>). Vacía hasta sellar.</summary>
    public string HuellaContenido { get; private set; } = "";

    /// <summary>Huella de todo lo congelado (ver <see cref="HuellaSnapshotVersion"/>). Vacía hasta sellar.</summary>
    public string HuellaSnapshot { get; private set; } = "";

    public ICollection<VersionTareoTrabajador> Trabajadores { get; init; } = [];

    public ICollection<VersionTareoDia> Dias { get; init; } = [];

    public ICollection<VersionTareoAnexo> Anexos { get; init; } = [];

    public bool Sellada => HuellaContenido.Length > 0 && HuellaSnapshot.Length > 0;

    /// <summary>El contenido de resultados de esta versión, como lo compara el comparador.</summary>
    public ContenidoVersionTareo Contenido() =>
        ContenidoVersionTareo.Crear(
            Trabajadores.Select(t => t.TrabajadorId),
            Dias.Select(d => d.ADiaCongelado()),
            Trabajadores.All(t => t.MontoMovilidad is null)
                ? null
                : Trabajadores.Select(t => new MovilidadTareoCongelada(
                    t.TrabajadorId,
                    t.MontoMovilidad ?? throw new ReglaNegocioException(
                        "La movilidad congelada debe existir para todos los trabajadores o para ninguno."))),
            MontoMovilidadTotal);

    /// <summary>
    /// Calcula y fija las dos huellas. Se hace una sola vez, antes de guardar; una versión sellada no
    /// se vuelve a sellar.
    /// </summary>
    /// <exception cref="ReglaNegocioException">Ya estaba sellada, o su contenido es inconsistente.</exception>
    public void Sellar()
    {
        if (Sellada)
        {
            throw new ReglaNegocioException("La versión ya está sellada: una versión final no se modifica.");
        }

        if (PendientesAutorizados > 0 && string.IsNullOrWhiteSpace(MotivoAutorizacion))
        {
            throw new ReglaNegocioException(
                "Congelar con pendientes autorizados exige indicar el motivo de la autorización.");
        }

        HuellaContenido = Contenido().Huella.Valor;
        HuellaSnapshot = HuellaSnapshotVersion.De(this).Valor;
    }

    /// <summary>
    /// Recalcula las dos huellas a partir de lo que tiene cargado y las compara con las guardadas.
    /// Verdadero solo si ninguna fila congelada se alteró. Requiere las colecciones cargadas.
    /// </summary>
    public bool IntegridadVerificada() =>
        Sellada
        && HuellaContenido == Contenido().Huella.Valor
        && HuellaSnapshot == HuellaSnapshotVersion.De(this).Valor;
}

/// <summary>
/// Un trabajador del padrón de la versión, con los datos que el Excel muestra, tal como eran al validar.
/// </summary>
/// <remarks>
/// No guarda si tiene hijos ni la tarifa usada. Solo conserva el resultado final de movilidad.
/// </remarks>
public class VersionTareoTrabajador
{
    public long VersionTareoId { get; private set; }

    public required long TrabajadorId { get; init; }

    /// <summary>Posición del trabajador en la hoja del Excel (la columna «N°»).</summary>
    public required int Orden { get; init; }

    public required string Documento { get; init; }

    public required string ApellidosYNombres { get; init; }

    public required string Empresa { get; init; }

    public required string Planta { get; init; }

    public string? Centro { get; init; }

    public string? CentroCosto { get; init; }

    public string? DescripcionCeco { get; init; }

    public string? Area { get; init; }

    public required DateOnly FechaIngreso { get; init; }

    public DateOnly? FechaCese { get; init; }

    /// <summary>Movilidad congelada. Nula únicamente en versiones históricas legadas.</summary>
    public decimal? MontoMovilidad { get; init; }
}

/// <summary>
/// El resultado de un día de un trabajador, congelado. Los mismos conceptos que
/// <see cref="DiaTareoCongelado"/>, más la observación y el instante de cálculo originales.
/// </summary>
public class VersionTareoDia
{
    public long VersionTareoId { get; private set; }

    public required long TrabajadorId { get; init; }

    public required DateOnly Fecha { get; init; }

    public long? TurnoId { get; init; }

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

    /// <summary>Nocturnos ∩ HE100 exactos (F6-R3.4). Nulo en versiones selladas antes: no se reconstruye.</summary>
    public int? MinutosExtra100Nocturnos { get; init; }

    public int MinutosTardanza { get; init; }

    public int MinutosSalidaAnticipada { get; init; }

    public TipoDiaNoLaborable TipoDiaNoLaborable { get; init; }

    public bool EsDescansoProgramado { get; init; }

    public TipoCoincidenciaFeriadoDescanso CoincidenciaFeriadoDescanso { get; init; }

    public int MarcacionesFueraVentana { get; init; }

    public string? CodigoAusencia { get; init; }

    public string? Observacion { get; init; }

    public DateTime? CalculadoEn { get; init; }

    public DiaTareoCongelado ADiaCongelado() => new()
    {
        TrabajadorId = TrabajadorId,
        Fecha = Fecha,
        TurnoId = TurnoId,
        CodigoTurno = CodigoTurno,
        Estado = Estado,
        TipoIncidencia = TipoIncidencia,
        RequiereValidacion = RequiereValidacion,
        EntradaReal = EntradaReal,
        SalidaReal = SalidaReal,
        MinutosTrabajados = MinutosTrabajados,
        MinutosOrdinarios = MinutosOrdinarios,
        MinutosExtra25 = MinutosExtra25,
        MinutosExtra35 = MinutosExtra35,
        MinutosNocturnos = MinutosNocturnos,
        MinutosExtra25Nocturnos = MinutosExtra25Nocturnos,
        MinutosExtra35Nocturnos = MinutosExtra35Nocturnos,
        MinutosExtra100Nocturnos = MinutosExtra100Nocturnos,
        MinutosTardanza = MinutosTardanza,
        MinutosSalidaAnticipada = MinutosSalidaAnticipada,
        TipoDiaNoLaborable = TipoDiaNoLaborable,
        EsDescansoProgramado = EsDescansoProgramado,
        CoincidenciaFeriadoDescanso = CoincidenciaFeriadoDescanso,
        MarcacionesFueraVentana = MarcacionesFueraVentana,
        CodigoAusencia = CodigoAusencia,
        Observacion = Observacion,
        CalculadoEn = CalculadoEn
    };

    public static VersionTareoDia Desde(DiaTareoCongelado dia)
    {
        ArgumentNullException.ThrowIfNull(dia);

        return new VersionTareoDia
        {
            TrabajadorId = dia.TrabajadorId,
            Fecha = dia.Fecha,
            TurnoId = dia.TurnoId,
            CodigoTurno = dia.CodigoTurno,
            Estado = dia.Estado,
            TipoIncidencia = dia.TipoIncidencia,
            RequiereValidacion = dia.RequiereValidacion,
            EntradaReal = dia.EntradaReal,
            SalidaReal = dia.SalidaReal,
            MinutosTrabajados = dia.MinutosTrabajados,
            MinutosOrdinarios = dia.MinutosOrdinarios,
            MinutosExtra25 = dia.MinutosExtra25,
            MinutosExtra35 = dia.MinutosExtra35,
            MinutosNocturnos = dia.MinutosNocturnos,
            MinutosExtra25Nocturnos = dia.MinutosExtra25Nocturnos,
            MinutosExtra35Nocturnos = dia.MinutosExtra35Nocturnos,
            MinutosExtra100Nocturnos = dia.MinutosExtra100Nocturnos,
            MinutosTardanza = dia.MinutosTardanza,
            MinutosSalidaAnticipada = dia.MinutosSalidaAnticipada,
            TipoDiaNoLaborable = dia.TipoDiaNoLaborable,
            EsDescansoProgramado = dia.EsDescansoProgramado,
            CoincidenciaFeriadoDescanso = dia.CoincidenciaFeriadoDescanso,
            MarcacionesFueraVentana = dia.MarcacionesFueraVentana,
            CodigoAusencia = dia.CodigoAusencia,
            Observacion = dia.Observacion,
            CalculadoEn = dia.CalculadoEn
        };
    }
}

public enum TipoAnexoTareo
{
    DescansoMedico = 1,
    Vacaciones = 2,
    Licencia = 3
}

/// <summary>
/// Una fila de las hojas de anexos del Excel (descansos médicos, vacaciones, licencias), congelada.
/// </summary>
/// <remarks>
/// <para>
/// Es una sola tabla con las columnas de los tres anexos: cada tipo usa las suyas y deja el resto
/// vacío. El documento y el nombre no se repiten: salen del padrón de la misma versión.
/// </para>
/// <para>
/// ⚠️ <b>No guarda el diagnóstico.</b> La solicitud lo exige en los tipos subsidiados y es dato de
/// salud (Ley 29733); la versión final conserva la contingencia y el centro de atención, que son
/// clasificaciones, pero no el diagnóstico. El Excel histórico deja esa columna vacía.
/// </para>
/// </remarks>
public class VersionTareoAnexo
{
    public long Id { get; private set; }

    public long VersionTareoId { get; private set; }

    public required TipoAnexoTareo Tipo { get; init; }

    /// <summary>Posición de la fila dentro de su anexo, para reproducir el orden del Excel.</summary>
    public required int Orden { get; init; }

    public required long TrabajadorId { get; init; }

    public string? Mes { get; init; }

    public string? Empresa { get; init; }

    public required DateOnly FechaInicio { get; init; }

    public required DateOnly FechaFin { get; init; }

    public int DiasEnElMes { get; init; }

    public int Dias { get; init; }

    public int DiasMesPeriodo { get; init; }

    public int DiasMesSiguiente { get; init; }

    public DateOnly? FechaRetorno { get; init; }

    /// <summary>Clasificación de la contingencia (por ejemplo <c>ENFERMEDAD COMUN</c>). No es el diagnóstico.</summary>
    public string? Contingencia { get; init; }

    public string? CentroAtencion { get; init; }

    public string? Observacion { get; init; }
}

/// <summary>
/// Entrega de una versión a Planillas. <b>Reservada para F5-B6</b>: existe la tabla, todavía no hay
/// ningún servicio que la use.
/// </summary>
/// <remarks>
/// Es un evento de solo alta (como el resto de la versión): se entrega una vez, no se corrige ni se retira.
/// </remarks>
public class EntregaVersionTareo
{
    public long Id { get; private set; }

    public required long VersionTareoId { get; init; }

    public required DateTime EntregadaEn { get; init; }

    public required string EntregadaPor { get; init; }

    public string? Observacion { get; init; }
}
