using System.Globalization;

namespace ControlMarcacion.Domain.Asistencia.Versiones;

/// <summary>
/// Cómo se escribe cada tipo de valor en el texto canónico que se resume con SHA-256.
/// Compartido por <see cref="HuellaContenido"/> y <see cref="HuellaSnapshotVersion"/> para que las
/// dos escriban los mismos valores igual: independiente de la cultura, con fechas ISO y los textos
/// escapados. Cambiar cualquiera de estas reglas cambia las huellas y obliga a subir su formato.
/// </summary>
internal static class FormatoCanonico
{
    public static string Numero(long valor) => valor.ToString(CultureInfo.InvariantCulture);

    public static string Importe(decimal valor) => valor.ToString("0.00", CultureInfo.InvariantCulture);

    public static string Fecha(DateOnly fecha) => fecha.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Fecha(DateOnly? fecha) => fecha is { } valor ? Fecha(valor) : "~";

    public static string Instante(DateTime? instante) =>
        instante is { } valor
            ? valor.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture)
            : "~";

    /// <summary>Nulo como <c>~</c>; un texto como <c>=</c> más el texto con <c>\</c>, <c>|</c> y saltos de línea escapados.</summary>
    public static string Texto(string? texto) =>
        texto is null
            ? "~"
            : "=" + texto
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("|", "\\|", StringComparison.Ordinal)
                .Replace("\r", "\\r", StringComparison.Ordinal)
                .Replace("\n", "\\n", StringComparison.Ordinal);
}
