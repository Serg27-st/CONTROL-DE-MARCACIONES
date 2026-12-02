using System.Globalization;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;

namespace ControlMarcacion.Web.Models;

/// <summary>En qué se muestran las diferencias que son tiempo. Nunca dinero.</summary>
public enum UnidadTiempoComparacion
{
    Minutos = 0,
    Horas = 1
}

/// <summary>
/// Versiones finales de una planta y un periodo, y la comparación de dos de ellas (F5-B5).
/// </summary>
/// <remarks>
/// Todo sale de las versiones congeladas: la pantalla no consulta el tareo de trabajo ni el padrón vivo, y no
/// escribe nada.
/// </remarks>
public sealed class VersionesTareoVm
{
    public const int DiferenciasPorPagina = 50;

    public IReadOnlyList<PeriodoListaDto> Periodos { get; init; } = [];

    public IReadOnlyList<OpcionDto> Plantas { get; init; } = [];

    public long? PeriodoId { get; init; }

    public long? PlantaId { get; init; }

    /// <summary>De la más reciente a la más antigua.</summary>
    public IReadOnlyList<VersionTareoResumen> Versiones { get; init; } = [];

    /// <summary>Id de la versión que se eligió como anterior (la de número menor).</summary>
    public long? Anterior { get; init; }

    /// <summary>Id de la versión que se eligió como nueva (la de número mayor).</summary>
    public long? Nueva { get; init; }

    public UnidadTiempoComparacion Unidad { get; init; }

    public ComparacionVersionesDto? Comparacion { get; init; }

    /// <summary>Una página de las diferencias por día y concepto.</summary>
    public ResultadoPaginado<DiferenciaDiaTareo> Detalle { get; init; } =
        ResultadoPaginado.Vacio<DiferenciaDiaTareo>(DiferenciasPorPagina);

    /// <summary>La versión que acaba de generarse (o reutilizarse) con «Generar Excel final».</summary>
    public VersionTareoResumen? Generada { get; init; }

    /// <summary>Verdadero si <see cref="Generada"/> se congeló ahora; falso si se reutilizó una existente.</summary>
    public bool GeneradaEsNueva { get; init; }

    /// <summary>Lo pendiente o dudoso que contiene la versión generada.</summary>
    public AdvertenciasVersionTareo? Advertencias { get; init; }

    public bool HayPlantaYPeriodo => PlantaId is not null && PeriodoId is not null;

    /// <summary>Número de la última versión validada, o cero si todavía no hay ninguna.</summary>
    public int UltimoNumero => Versiones.Count == 0 ? 0 : Versiones.Max(v => v.Numero);

    public Dictionary<string, string?> RutaFiltros() => new()
    {
        ["periodoId"] = PeriodoId?.ToString(CultureInfo.InvariantCulture),
        ["plantaId"] = PlantaId?.ToString(CultureInfo.InvariantCulture),
        ["anterior"] = Anterior?.ToString(CultureInfo.InvariantCulture),
        ["nueva"] = Nueva?.ToString(CultureInfo.InvariantCulture),
        ["unidad"] = ((int)Unidad).ToString(CultureInfo.InvariantCulture)
    };

    public string NombreTrabajador(long trabajadorId) =>
        Comparacion is not null && Comparacion.Trabajadores.TryGetValue(trabajadorId, out var t)
            ? $"{t.ApellidosYNombres} ({t.Documento})"
            : $"Trabajador {trabajadorId.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>
/// Textos y cifras de la comparación: presentación pura sobre los valores congelados (minutos enteros, conteos).
/// </summary>
public static class EtiquetasComparacionTareo
{
    public static string Concepto(ConceptoTareo concepto) => concepto switch
    {
        ConceptoTareo.MinutosTrabajados => "Minutos trabajados",
        ConceptoTareo.MinutosOrdinarios => "Minutos ordinarios",
        ConceptoTareo.MinutosExtra25 => "Minutos extra 25 %",
        ConceptoTareo.MinutosExtra35 => "Minutos extra 35 %",
        ConceptoTareo.MinutosNocturnos => "Minutos nocturnos",
        ConceptoTareo.MinutosExtra25Nocturnos => "Minutos extra 25 % nocturnos",
        ConceptoTareo.MinutosExtra35Nocturnos => "Minutos extra 35 % nocturnos",
        ConceptoTareo.MinutosExtra100Nocturnos => "Minutos nocturnos al 100 %",
        ConceptoTareo.MinutosTardanza => "Minutos de tardanza",
        ConceptoTareo.MinutosSalidaAnticipada => "Minutos de salida anticipada",
        ConceptoTareo.MarcacionesFueraVentana => "Marcaciones fuera de ventana",
        ConceptoTareo.Estado => "Estado del día",
        ConceptoTareo.Turno => "Turno",
        ConceptoTareo.TipoIncidencia => "Incidencia",
        ConceptoTareo.RequiereValidacion => "Requiere validación",
        ConceptoTareo.EntradaReal => "Entrada real",
        ConceptoTareo.SalidaReal => "Salida real",
        ConceptoTareo.TipoDiaNoLaborable => "Tipo de día no laborable",
        ConceptoTareo.EsDescansoProgramado => "Descanso programado",
        ConceptoTareo.CoincidenciaFeriadoDescanso => "Coincidencia feriado/descanso",
        ConceptoTareo.CodigoAusencia => "Tipo de ausencia",
        _ => concepto.ToString()
    };

    /// <summary>El nombre de un concepto acumulado (<c>MinutosOrdinarios</c>, <c>Dias:Falta</c>, <c>DiasAusencia:DM</c>).</summary>
    public static string ConceptoAcumulado(string concepto)
    {
        if (concepto.StartsWith("DiasAusencia:", StringComparison.Ordinal))
        {
            return $"Días con ausencia {concepto["DiasAusencia:".Length..]}";
        }

        if (concepto.StartsWith("Dias:", StringComparison.Ordinal))
        {
            var estado = concepto["Dias:".Length..];
            return Enum.TryParse<EstadoTareo>(estado, out var e) ? $"Días en estado {NombreEstado(e)}" : $"Días en estado {estado}";
        }

        return Enum.TryParse<ConceptoTareo>(concepto, out var c) ? Concepto(c) : concepto;
    }

    public static string NombreEstado(EstadoTareo estado) => estado switch
    {
        EstadoTareo.AusenciaJustificada => "Justificada",
        EstadoTareo.PendienteValidacion => "Pendiente de validar",
        EstadoTareo.SinHorario => "Sin horario",
        EstadoTareo.SinVinculo => "Sin vínculo",
        EstadoTareo.DescansoSustitutorio => "Descanso sustitutorio",
        _ => estado.ToString()
    };

    /// <summary>
    /// Una cantidad con su unidad. Los minutos se pueden ver como horas decimales (minutos / 60, dos decimales);
    /// los días y las marcaciones son conteos y no cambian.
    /// </summary>
    public static string Cantidad(int valor, UnidadTareo unidad, UnidadTiempoComparacion presentacion, bool conSigno = false)
    {
        var cultura = CultureInfo.CurrentCulture;
        var signo = conSigno && valor > 0 ? "+" : string.Empty;

        return unidad switch
        {
            UnidadTareo.Minutos when presentacion == UnidadTiempoComparacion.Horas =>
                $"{signo}{(valor / 60m).ToString("0.00", cultura)} h",
            UnidadTareo.Minutos => $"{signo}{valor.ToString("N0", cultura)} min",
            UnidadTareo.Dias => $"{signo}{valor.ToString("N0", cultura)} día(s)",
            _ => $"{signo}{valor.ToString("N0", cultura)} marc."
        };
    }

    /// <summary>
    /// El valor «antes» o «después» de un día: un número con su unidad si el concepto tiene magnitud, o el texto de
    /// la categoría. Un valor ausente se muestra como «—».
    /// </summary>
    public static string ValorDia(DiferenciaDiaTareo d, string? valor, UnidadTiempoComparacion presentacion)
    {
        if (string.IsNullOrEmpty(valor))
        {
            return "—";
        }

        return d.Unidad is { } unidad && int.TryParse(valor, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numero)
            ? Cantidad(numero, unidad, presentacion)
            : valor;
    }
}
