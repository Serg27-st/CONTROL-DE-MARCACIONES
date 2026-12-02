using System.Security.Cryptography;
using System.Text;

namespace ControlMarcacion.Domain.Asistencia.Versiones;

/// <summary>
/// Huella SHA-256 del <b>contenido</b> de una versión de tareo: el padrón y el resultado de cada día.
/// </summary>
/// <remarks>
/// <para>
/// <b>Qué es.</b> Responde «¿estos dos tareos dicen exactamente lo mismo?», y sirve para comprobar
/// que una versión guardada no se alteró. Es determinista: no depende del orden de las filas, de la
/// cultura del equipo ni de la zona horaria. Cubre exactamente los conceptos que compara
/// <see cref="ComparadorVersionesTareo"/>; dos contenidos con la misma huella no tienen diferencias.
/// Queda fuera lo que no es resultado: <see cref="DiaTareoCongelado.Observacion"/> y
/// <see cref="DiaTareoCongelado.CalculadoEn"/>.
/// </para>
/// <para>
/// <b>Qué NO es.</b> No es una huella de las <b>entradas</b> del cálculo (programación, versiones
/// de horario, marcaciones, justificaciones, feriados…). Esa huella responde otra pregunta —«¿el
/// tareo de trabajo sigue reflejando lo que hoy entra al cálculo?»— y <b>no existe todavía</b>: no
/// se declarará completa mientras no se verifique, contra el recálculo real, cada una de sus
/// dependencias. Con el mismo contenido pueden haber entradas distintas (y al revés si el motor
/// cambia), por eso son dos huellas y dos tipos.
/// </para>
/// <para>
/// <b>Formato.</b> Texto canónico en UTF-8, una línea por elemento, campos separados por <c>|</c>:
/// enteros y enumerados como números con cultura invariante, fechas <c>yyyy-MM-dd</c>, instantes
/// <c>yyyy-MM-ddTHH:mm:ss.fffffff</c> sin conversión de zona, nulos como <c>~</c> y textos como
/// <c>=</c> más el texto con <c>\</c>, <c>|</c> y saltos de línea escapados. La primera línea es
/// <see cref="Formato"/>: cambiar la fórmula obliga a cambiar la versión del formato.
/// </para>
/// </remarks>
public readonly record struct HuellaContenido
{
    /// <summary>Identificador de la fórmula. Va como primera línea del texto canónico.</summary>
    public const string Formato = "tareo-contenido/v1";
    public const string FormatoConMovilidad = "tareo-contenido/v2";

    private HuellaContenido(string valor) => Valor = valor;

    /// <summary>SHA-256 en hexadecimal minúscula (64 caracteres).</summary>
    public string Valor { get; }

    public static HuellaContenido De(ContenidoVersionTareo contenido)
    {
        ArgumentNullException.ThrowIfNull(contenido);

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(TextoCanonico(contenido)));
        return new HuellaContenido(Convert.ToHexStringLower(bytes));
    }

    /// <summary>
    /// El texto que se resume. Público para poder auditar o depurar una diferencia de huella sin
    /// adivinar qué se estaba hasheando.
    /// </summary>
    public static string TextoCanonico(ContenidoVersionTareo contenido)
    {
        ArgumentNullException.ThrowIfNull(contenido);

        var formato = contenido.TieneMovilidadCongelada ? FormatoConMovilidad : Formato;
        var texto = new StringBuilder(formato);
        var movilidad = contenido.Movilidad.ToDictionary(m => m.TrabajadorId);

        foreach (var trabajador in contenido.Trabajadores)
        {
            texto.Append("\nP|").Append(FormatoCanonico.Numero(trabajador));
            if (movilidad.TryGetValue(trabajador, out var importe))
            {
                texto.Append("|M|").Append(FormatoCanonico.Importe(importe.Monto));
            }
        }

        if (contenido.MontoMovilidadTotal is { } total)
        {
            texto.Append("\nM|").Append(FormatoCanonico.Importe(total));
        }

        foreach (var d in contenido.Dias)
        {
            texto.Append("\nD|")
                .Append(FormatoCanonico.Numero(d.TrabajadorId)).Append('|')
                .Append(FormatoCanonico.Fecha(d.Fecha)).Append('|')
                .Append(d.TurnoId is { } turno ? FormatoCanonico.Numero(turno) : "~").Append('|')
                .Append(FormatoCanonico.Texto(d.CodigoTurno)).Append('|')
                .Append(FormatoCanonico.Numero((int)d.Estado)).Append('|')
                .Append(d.TipoIncidencia is { } incidencia ? FormatoCanonico.Numero((int)incidencia) : "~").Append('|')
                .Append(d.RequiereValidacion ? '1' : '0').Append('|')
                .Append(FormatoCanonico.Instante(d.EntradaReal)).Append('|')
                .Append(FormatoCanonico.Instante(d.SalidaReal)).Append('|')
                .Append(FormatoCanonico.Numero(d.MinutosTrabajados)).Append('|')
                .Append(FormatoCanonico.Numero(d.MinutosOrdinarios)).Append('|')
                .Append(FormatoCanonico.Numero(d.MinutosExtra25)).Append('|')
                .Append(FormatoCanonico.Numero(d.MinutosExtra35)).Append('|')
                .Append(FormatoCanonico.Numero(d.MinutosNocturnos)).Append('|')
                .Append(FormatoCanonico.Numero(d.MinutosExtra25Nocturnos)).Append('|')
                .Append(FormatoCanonico.Numero(d.MinutosExtra35Nocturnos)).Append('|')
                .Append(FormatoCanonico.Numero(d.MinutosTardanza)).Append('|')
                .Append(FormatoCanonico.Numero(d.MinutosSalidaAnticipada)).Append('|')
                .Append(FormatoCanonico.Numero((int)d.TipoDiaNoLaborable)).Append('|')
                .Append(d.EsDescansoProgramado ? '1' : '0').Append('|')
                .Append(FormatoCanonico.Numero((int)d.CoincidenciaFeriadoDescanso)).Append('|')
                .Append(FormatoCanonico.Numero(d.MarcacionesFueraVentana)).Append('|')
                .Append(FormatoCanonico.Texto(d.CodigoAusencia));

            // F6-R3.4: solo cuando existe. Un día sin el dato produce el mismo texto de siempre, así que las huellas de las
            // versiones selladas antes de este cambio no varían.
            if (d.MinutosExtra100Nocturnos is { } cienNocturnos)
            {
                texto.Append("|N100:").Append(FormatoCanonico.Numero(cienNocturnos));
            }
        }

        return texto.ToString();
    }

    public override string ToString() => Valor;
}
