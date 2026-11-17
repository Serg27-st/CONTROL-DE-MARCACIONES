using System.Globalization;
using ClosedXML.Excel;
using ControlMarcacion.Application.MarcacionesProvisionales;
using ControlMarcacion.Application.MarcacionesProvisionales.Dto;
using ControlMarcacion.Infrastructure.Reportes;

namespace ControlMarcacion.Infrastructure.MarcacionesProvisionales;

internal sealed class ExportadorMarcacionesProvisionales : IExportadorMarcacionesProvisionales
{
    // Columnas 4 ("DNI operativo pendiente") y 5 ("Estado de identidad") se retiraron
    // solo del Excel: el DTO JornadaProvisionalDto.DocumentoOperativoPendiente y la
    // vista HTML siguen mostrando esa información para la conciliación biométrica.
    // Columna 14 "ID": duplicado exacto del "ID marcador" de la columna 2 (mismo
    // string, mismo Sanear → ceros a la izquierda preservados).
    private static readonly string[] Columnas =
    [
        "Fecha",
        "ID marcador",
        "DNI trabajador",
        "Apellido paterno",
        "Apellido materno",
        "Nombres",
        "Hora ingreso",
        "Hora salida",
        "Turno",
        "Unidad",
        "Área",
        "Centro de costo",
        "Observación",
        "ID"
    ];

    private static readonly string[] ColumnasNoMarcaron =
    [
        "Fecha",
        "DNI trabajador",
        "Apellido paterno",
        "Apellido materno",
        "Nombres",
        "ID marcador",
        "Turno",
        "Unidad",
        "Área",
        "Centro de costo"
    ];

    public byte[] Exportar(
        IReadOnlyList<JornadaProvisionalDto> jornadas,
        AlcanceExportacionProvisional alcance,
        DateOnly fechaInicio,
        DateOnly fechaFin,
        string? usuario,
        IReadOnlyList<string>? advertencias = null)
    {
        ArgumentNullException.ThrowIfNull(alcance);

        using var libro = new XLWorkbook();

        var ordenadas = jornadas
            .OrderBy(j => j.Fecha)
            .ThenBy(j => j.Planta)
            .ThenBy(j => j.Area)
            .ThenBy(j => j.ApellidoPaterno)
            .ThenBy(j => j.ApellidoMaterno)
            .ThenBy(j => j.Nombres)
            .ToList();

        EscribirHojaDatos(libro, ordenadas);
        EscribirHojaNoMarcaron(libro, ordenadas);
        EscribirHojaTrazabilidad(libro, alcance, fechaInicio, fechaFin,
            jornadas.Count, usuario, advertencias);

        using var flujo = new MemoryStream();
        libro.SaveAs(flujo);
        return flujo.ToArray();
    }

    private static void EscribirHojaDatos(XLWorkbook libro, List<JornadaProvisionalDto> jornadas)
    {
        var hoja = libro.Worksheets.Add("Marcaciones");

        for (var i = 0; i < Columnas.Length; i++)
        {
            var celda = hoja.Cell(1, i + 1);
            celda.Value = Columnas[i];
            celda.Style.Font.Bold = true;
            celda.Style.Fill.BackgroundColor = XLColor.FromHtml("#f8fafc");
            celda.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        }

        var fila = 2;
        foreach (var j in jornadas)
        {
            var col = 1;
            hoja.Cell(fila, col).Value = j.Fecha.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            col++;
            hoja.Cell(fila, col++).Value = Sanear(j.IdMarcador);
            hoja.Cell(fila, col++).Value = Sanear(j.TrabajadorId.HasValue ? j.NumeroDocumento : null);
            hoja.Cell(fila, col++).Value = Sanear(j.TrabajadorId.HasValue ? j.ApellidoPaterno : "Sin asignar");
            hoja.Cell(fila, col++).Value = Sanear(j.TrabajadorId.HasValue ? j.ApellidoMaterno : "Sin asignar");
            hoja.Cell(fila, col++).Value = Sanear(j.TrabajadorId.HasValue ? j.Nombres : "Sin asignar");

            if (j.HoraIngreso.HasValue)
            {
                hoja.Cell(fila, col).Value = j.HoraIngreso.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
            }
            col++;

            if (j.HoraSalida.HasValue)
            {
                hoja.Cell(fila, col).Value = j.HoraSalida.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
            }
            col++;

            hoja.Cell(fila, col++).Value = Sanear(j.TurnoNombre);
            hoja.Cell(fila, col++).Value = Sanear(j.Planta);
            hoja.Cell(fila, col++).Value = Sanear(j.Area);
            hoja.Cell(fila, col++).Value = Sanear(j.CentroCosto);
            hoja.Cell(fila, col++).Value = Sanear(j.Observacion);
            hoja.Cell(fila, col).Value = Sanear(j.IdMarcador);
            fila++;
        }

        hoja.RangeUsed()?.SetAutoFilter();
        hoja.SheetView.FreezeRows(1);
        hoja.Columns().AdjustToContents(1, Math.Min(fila, 100));
    }

    private static void EscribirHojaNoMarcaron(XLWorkbook libro, List<JornadaProvisionalDto> jornadas)
    {
        var hoja = libro.Worksheets.Add("No marcaron");

        for (var i = 0; i < ColumnasNoMarcaron.Length; i++)
        {
            var celda = hoja.Cell(1, i + 1);
            celda.Value = ColumnasNoMarcaron[i];
            celda.Style.Font.Bold = true;
            celda.Style.Fill.BackgroundColor = XLColor.FromHtml("#f8fafc");
            celda.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        }

        var fila = 2;
        foreach (var j in jornadas)
        {
            if (j.CantidadMarcaciones > 0 || !j.TrabajadorId.HasValue)
            {
                continue;
            }

            var col = 1;
            hoja.Cell(fila, col++).Value = j.Fecha.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            hoja.Cell(fila, col++).Value = Sanear(j.NumeroDocumento);
            hoja.Cell(fila, col++).Value = Sanear(j.ApellidoPaterno);
            hoja.Cell(fila, col++).Value = Sanear(j.ApellidoMaterno);
            hoja.Cell(fila, col++).Value = Sanear(j.Nombres);
            hoja.Cell(fila, col++).Value = Sanear(j.IdMarcador);
            hoja.Cell(fila, col++).Value = Sanear(j.TurnoNombre);
            hoja.Cell(fila, col++).Value = Sanear(j.Planta);
            hoja.Cell(fila, col++).Value = Sanear(j.Area);
            hoja.Cell(fila, col).Value = Sanear(j.CentroCosto);
            fila++;
        }

        hoja.RangeUsed()?.SetAutoFilter();
        hoja.SheetView.FreezeRows(1);
        hoja.Columns().AdjustToContents(1, Math.Min(fila, 100));
    }

    private static void EscribirHojaTrazabilidad(
        XLWorkbook libro,
        AlcanceExportacionProvisional alcance,
        DateOnly fechaInicio,
        DateOnly fechaFin,
        int totalJornadas,
        string? usuario,
        IReadOnlyList<string>? advertencias)
    {
        var hoja = libro.Worksheets.Add("Trazabilidad");
        var fila = 1;

        Rotulo(hoja, fila, "Fecha de generación", DateTime.Now.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture));
        fila++;
        Rotulo(hoja, fila, "Modalidad",
            alcance.Modalidad == ModalidadExportacionProvisional.Planta ? "Planta completa" : "Equipo");
        fila++;
        Rotulo(hoja, fila, "Planta", alcance.Planta);
        fila++;
        if (alcance.Modalidad == ModalidadExportacionProvisional.Equipo && !string.IsNullOrWhiteSpace(alcance.Equipo))
        {
            Rotulo(hoja, fila, "Equipo", alcance.Equipo!);
            fila++;
        }
        Rotulo(hoja, fila, "Rango consultado",
            string.Format(CultureInfo.InvariantCulture, "{0:dd/MM/yyyy} a {1:dd/MM/yyyy}", fechaInicio, fechaFin));
        fila++;
        Rotulo(hoja, fila, "Total de jornadas exportadas", totalJornadas.ToString(CultureInfo.InvariantCulture));
        fila++;

        if (!string.IsNullOrWhiteSpace(usuario))
        {
            Rotulo(hoja, fila, "Generado por", usuario);
            fila++;
        }

        if (advertencias is { Count: > 0 })
        {
            fila++;
            hoja.Cell(fila, 1).Value = "Advertencias";
            hoja.Cell(fila, 1).Style.Font.Bold = true;
            fila++;

            foreach (var adv in advertencias)
            {
                hoja.Cell(fila, 1).Value = Sanear(adv);
                fila++;
            }
        }

        hoja.Columns().AdjustToContents();
    }

    private static void Rotulo(IXLWorksheet hoja, int fila, string etiqueta, string valor)
    {
        hoja.Cell(fila, 1).Value = etiqueta;
        hoja.Cell(fila, 1).Style.Font.Bold = true;
        hoja.Cell(fila, 2).Value = valor;
    }

    private static string? Sanear(string? valor) => SanitizadorExcel.Neutralizar(valor);
}
