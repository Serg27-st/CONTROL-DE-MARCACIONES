using ClosedXML.Excel;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>Lectura de los libros que entrega el sistema, para compararlos con lo guardado en la base.</summary>
internal static class ExcelLector
{
    public static XLWorkbook Abrir(byte[] contenido) => new(new MemoryStream(contenido));

    public static IReadOnlyList<string> NombresDeHojas(XLWorkbook libro) =>
        [.. libro.Worksheets.Select(h => h.Name)];

    /// <summary>La fila del trabajador (por su documento) en una columna de DNI y a partir de una fila.</summary>
    public static int? FilaDeDni(IXLWorksheet hoja, string dni, int columnaDni, int primeraFila)
    {
        var ultima = hoja.LastRowUsed()?.RowNumber() ?? primeraFila;

        for (var fila = primeraFila; fila <= ultima; fila++)
        {
            if (string.Equals(hoja.Cell(fila, columnaDni).GetString(), dni, StringComparison.Ordinal))
            {
                return fila;
            }
        }

        return null;
    }

    /// <summary>Número de una celda; una celda vacía es cero (así se escriben las columnas sin dato).</summary>
    public static decimal Numero(IXLWorksheet hoja, int fila, int columna)
    {
        var celda = hoja.Cell(fila, columna);

        return celda.IsEmpty() ? 0m : (decimal)celda.GetDouble();
    }

    public static bool Vacia(IXLWorksheet hoja, int fila, int columna) => hoja.Cell(fila, columna).IsEmpty();
}
