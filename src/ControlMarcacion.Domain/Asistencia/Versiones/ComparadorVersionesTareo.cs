using System.Globalization;

namespace ControlMarcacion.Domain.Asistencia.Versiones;

/// <summary>Un concepto del resultado de un día que se compara entre versiones.</summary>
public enum ConceptoTareo
{
    // ---------- Minutos ----------
    MinutosTrabajados = 1,
    MinutosOrdinarios = 2,
    MinutosExtra25 = 3,
    MinutosExtra35 = 4,
    MinutosNocturnos = 5,
    MinutosExtra25Nocturnos = 6,
    MinutosExtra35Nocturnos = 7,
    MinutosTardanza = 8,
    MinutosSalidaAnticipada = 9,

    /// <summary>Marcaciones del día que cayeron fuera de la ventana del turno (conteo).</summary>
    MarcacionesFueraVentana = 10,

    /// <summary>Nocturnos ∩ HE100 exactos (F6-R3.4). Un día sin el dato cuenta como 0.</summary>
    MinutosExtra100Nocturnos = 11,

    // ---------- Categorías: no tienen magnitud, solo «antes» y «después» ----------
    Estado = 20,
    Turno = 21,
    TipoIncidencia = 22,
    RequiereValidacion = 23,
    EntradaReal = 24,
    SalidaReal = 25,
    TipoDiaNoLaborable = 26,
    EsDescansoProgramado = 27,
    CoincidenciaFeriadoDescanso = 28,
    CodigoAusencia = 29
}

/// <summary>Unidad en que se expresa una diferencia. Nunca dinero.</summary>
public enum UnidadTareo
{
    Minutos = 1,
    Dias = 2,
    Marcaciones = 3
}

/// <summary>Un día de un trabajador, para señalar que existe solo en una de las dos versiones.</summary>
public readonly record struct DiaDeTrabajador(long TrabajadorId, DateOnly Fecha);

/// <summary>
/// Una diferencia exacta en un día: qué concepto, qué decía antes y qué dice ahora.
/// </summary>
/// <param name="Antes">Valor en la versión anterior, en texto legible.</param>
/// <param name="Despues">Valor en la versión nueva, en texto legible.</param>
/// <param name="Delta">
/// Después menos antes, solo para los conceptos con magnitud (minutos y conteos); nulo en las categorías.
/// </param>
/// <param name="Unidad">Unidad del <paramref name="Delta"/>; nula cuando <paramref name="Delta"/> es nulo.</param>
public sealed record DiferenciaDiaTareo(
    long TrabajadorId,
    DateOnly Fecha,
    ConceptoTareo Concepto,
    string? Antes,
    string? Despues,
    int? Delta,
    UnidadTareo? Unidad);

/// <summary>
/// La diferencia de un trabajador en todo el periodo para un concepto sumable: minutos totales, o
/// días con un estado o con un tipo de ausencia.
/// </summary>
/// <param name="Concepto">
/// Nombre estable: el del <see cref="ConceptoTareo"/> de minutos (<c>MinutosOrdinarios</c>…),
/// <c>Dias:{estado}</c> (<c>Dias:Falta</c>) o <c>DiasAusencia:{código}</c> (<c>DiasAusencia:DM</c>).
/// </param>
public sealed record DiferenciaAcumuladaTareo(
    long TrabajadorId,
    string Concepto,
    UnidadTareo Unidad,
    int Antes,
    int Despues)
{
    public int Delta => Despues - Antes;
}

/// <summary>Resultado de comparar dos versiones del tareo.</summary>
/// <param name="Altas">Trabajadores que están en la versión nueva y no estaban en la anterior.</param>
/// <param name="Bajas">Trabajadores que estaban en la anterior y ya no están en la nueva.</param>
/// <param name="DiasAgregados">Días nuevos de trabajadores que están en las dos versiones.</param>
/// <param name="DiasRetirados">Días de la versión anterior que ya no existen, de trabajadores que están en las dos.</param>
/// <param name="Diferencias">Diferencias por trabajador, fecha y concepto, en los días que están en las dos versiones.</param>
/// <param name="Acumuladas">Diferencias por trabajador en el total del periodo, incluidas altas y bajas.</param>
public sealed record ComparacionVersionesTareo(
    IReadOnlyList<long> Altas,
    IReadOnlyList<long> Bajas,
    IReadOnlyList<DiaDeTrabajador> DiasAgregados,
    IReadOnlyList<DiaDeTrabajador> DiasRetirados,
    IReadOnlyList<DiferenciaDiaTareo> Diferencias,
    IReadOnlyList<DiferenciaAcumuladaTareo> Acumuladas)
{
    /// <summary>Las dos versiones dicen exactamente lo mismo (equivale a tener la misma huella).</summary>
    public bool SinDiferencias =>
        Altas.Count == 0 && Bajas.Count == 0 && DiasAgregados.Count == 0
        && DiasRetirados.Count == 0 && Diferencias.Count == 0;
}

/// <summary>
/// Compara dos versiones del tareo por trabajador, fecha y concepto. Puro: solo mira los resultados
/// congelados que recibe.
/// </summary>
/// <remarks>
/// Compara los mismos conceptos que cubre <see cref="HuellaContenido"/>, de modo que
/// <see cref="ComparacionVersionesTareo.SinDiferencias"/> es verdadero exactamente cuando las huellas
/// coinciden. Las diferencias se expresan en minutos, conteos y días; no existe ningún monto.
/// </remarks>
public static class ComparadorVersionesTareo
{
    private static readonly (ConceptoTareo Concepto, Func<DiaTareoCongelado, int> Valor)[] ConceptosConMagnitud =
    [
        (ConceptoTareo.MinutosTrabajados, d => d.MinutosTrabajados),
        (ConceptoTareo.MinutosOrdinarios, d => d.MinutosOrdinarios),
        (ConceptoTareo.MinutosExtra25, d => d.MinutosExtra25),
        (ConceptoTareo.MinutosExtra35, d => d.MinutosExtra35),
        (ConceptoTareo.MinutosNocturnos, d => d.MinutosNocturnos),
        (ConceptoTareo.MinutosExtra25Nocturnos, d => d.MinutosExtra25Nocturnos),
        (ConceptoTareo.MinutosExtra35Nocturnos, d => d.MinutosExtra35Nocturnos),
        (ConceptoTareo.MinutosTardanza, d => d.MinutosTardanza),
        (ConceptoTareo.MinutosSalidaAnticipada, d => d.MinutosSalidaAnticipada),
        (ConceptoTareo.MarcacionesFueraVentana, d => d.MarcacionesFueraVentana),
        (ConceptoTareo.MinutosExtra100Nocturnos, d => d.MinutosExtra100Nocturnos ?? 0)
    ];

    private static readonly (ConceptoTareo Concepto, Func<DiaTareoCongelado, string?> Texto, Func<DiaTareoCongelado, object?> Clave)[] Categorias =
    [
        (ConceptoTareo.Estado, d => d.Estado.ToString(), d => d.Estado),
        // El turno se identifica por id: el código es un rótulo para leer la versión.
        (ConceptoTareo.Turno, d => d.CodigoTurno ?? d.TurnoId?.ToString(CultureInfo.InvariantCulture), d => (d.TurnoId, d.CodigoTurno)),
        (ConceptoTareo.TipoIncidencia, d => d.TipoIncidencia?.ToString(), d => d.TipoIncidencia),
        (ConceptoTareo.RequiereValidacion, d => d.RequiereValidacion ? "Sí" : "No", d => d.RequiereValidacion),
        (ConceptoTareo.EntradaReal, d => Instante(d.EntradaReal), d => d.EntradaReal),
        (ConceptoTareo.SalidaReal, d => Instante(d.SalidaReal), d => d.SalidaReal),
        (ConceptoTareo.TipoDiaNoLaborable, d => d.TipoDiaNoLaborable.ToString(), d => d.TipoDiaNoLaborable),
        (ConceptoTareo.EsDescansoProgramado, d => d.EsDescansoProgramado ? "Sí" : "No", d => d.EsDescansoProgramado),
        (ConceptoTareo.CoincidenciaFeriadoDescanso, d => d.CoincidenciaFeriadoDescanso.ToString(), d => d.CoincidenciaFeriadoDescanso),
        (ConceptoTareo.CodigoAusencia, d => d.CodigoAusencia, d => d.CodigoAusencia)
    ];

    /// <summary>Los conceptos que se comparan, en el orden en que se informan.</summary>
    public static IReadOnlyList<ConceptoTareo> Conceptos { get; } =
    [
        .. ConceptosConMagnitud.Select(c => c.Concepto),
        .. Categorias.Select(c => c.Concepto)
    ];

    public static ComparacionVersionesTareo Comparar(
        ContenidoVersionTareo anterior,
        ContenidoVersionTareo nueva)
    {
        ArgumentNullException.ThrowIfNull(anterior);
        ArgumentNullException.ThrowIfNull(nueva);

        var padronAnterior = anterior.Trabajadores.ToHashSet();
        var padronNuevo = nueva.Trabajadores.ToHashSet();

        var altas = nueva.Trabajadores.Where(t => !padronAnterior.Contains(t)).ToArray();
        var bajas = anterior.Trabajadores.Where(t => !padronNuevo.Contains(t)).ToArray();

        var diasAnteriores = anterior.Dias.ToDictionary(d => (d.TrabajadorId, d.Fecha));
        var diasNuevos = nueva.Dias.ToDictionary(d => (d.TrabajadorId, d.Fecha));

        var agregados = nueva.Dias
            .Where(d => padronAnterior.Contains(d.TrabajadorId) && !diasAnteriores.ContainsKey((d.TrabajadorId, d.Fecha)))
            .Select(d => new DiaDeTrabajador(d.TrabajadorId, d.Fecha))
            .ToArray();

        var retirados = anterior.Dias
            .Where(d => padronNuevo.Contains(d.TrabajadorId) && !diasNuevos.ContainsKey((d.TrabajadorId, d.Fecha)))
            .Select(d => new DiaDeTrabajador(d.TrabajadorId, d.Fecha))
            .ToArray();

        var diferencias = new List<DiferenciaDiaTareo>();

        // Ambas listas vienen ordenadas por trabajador y fecha: el resultado también lo está.
        foreach (var antes in anterior.Dias)
        {
            if (!diasNuevos.TryGetValue((antes.TrabajadorId, antes.Fecha), out var despues))
            {
                continue;
            }

            foreach (var (concepto, valor) in ConceptosConMagnitud)
            {
                var a = valor(antes);
                var d = valor(despues);
                if (a != d)
                {
                    diferencias.Add(new DiferenciaDiaTareo(
                        antes.TrabajadorId, antes.Fecha, concepto,
                        a.ToString(CultureInfo.InvariantCulture),
                        d.ToString(CultureInfo.InvariantCulture),
                        d - a,
                        concepto == ConceptoTareo.MarcacionesFueraVentana ? UnidadTareo.Marcaciones : UnidadTareo.Minutos));
                }
            }

            foreach (var (concepto, texto, clave) in Categorias)
            {
                if (!Equals(clave(antes), clave(despues)))
                {
                    diferencias.Add(new DiferenciaDiaTareo(
                        antes.TrabajadorId, antes.Fecha, concepto, texto(antes), texto(despues), null, null));
                }
            }
        }

        return new ComparacionVersionesTareo(
            altas, bajas, agregados, retirados, diferencias, Acumular(anterior, nueva));
    }

    private static List<DiferenciaAcumuladaTareo> Acumular(ContenidoVersionTareo anterior, ContenidoVersionTareo nueva)
    {
        var antes = Totales(anterior);
        var despues = Totales(nueva);
        var resultado = new List<DiferenciaAcumuladaTareo>();

        foreach (var trabajador in anterior.Trabajadores.Union(nueva.Trabajadores).Order())
        {
            var a = antes.GetValueOrDefault(trabajador) ?? [];
            var d = despues.GetValueOrDefault(trabajador) ?? [];

            foreach (var concepto in a.Keys.Union(d.Keys).Order(StringComparer.Ordinal))
            {
                var valorAntes = a.GetValueOrDefault(concepto);
                var valorDespues = d.GetValueOrDefault(concepto);

                if (valorAntes != valorDespues)
                {
                    resultado.Add(new DiferenciaAcumuladaTareo(
                        trabajador, concepto, UnidadDe(concepto), valorAntes, valorDespues));
                }
            }
        }

        return resultado;
    }

    private static Dictionary<long, Dictionary<string, int>> Totales(ContenidoVersionTareo contenido)
    {
        var resultado = new Dictionary<long, Dictionary<string, int>>();

        foreach (var dia in contenido.Dias)
        {
            if (!resultado.TryGetValue(dia.TrabajadorId, out var totales))
            {
                totales = [];
                resultado[dia.TrabajadorId] = totales;
            }

            foreach (var (concepto, valor) in ConceptosConMagnitud)
            {
                var minutos = valor(dia);
                if (minutos != 0)
                {
                    totales[concepto.ToString()] = totales.GetValueOrDefault(concepto.ToString()) + minutos;
                }
            }

            var porEstado = $"Dias:{dia.Estado}";
            totales[porEstado] = totales.GetValueOrDefault(porEstado) + 1;

            if (dia.CodigoAusencia is { } codigo)
            {
                var porAusencia = $"DiasAusencia:{codigo}";
                totales[porAusencia] = totales.GetValueOrDefault(porAusencia) + 1;
            }
        }

        return resultado;
    }

    private static UnidadTareo UnidadDe(string concepto) =>
        concepto.StartsWith("Dias", StringComparison.Ordinal) ? UnidadTareo.Dias
        : concepto == nameof(ConceptoTareo.MarcacionesFueraVentana) ? UnidadTareo.Marcaciones
        : UnidadTareo.Minutos;

    private static string? Instante(DateTime? instante) =>
        instante?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
