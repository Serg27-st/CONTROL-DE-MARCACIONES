using System.Globalization;
using ClosedXML.Excel;
using ControlMarcacion.Application.Reportes.Dto;

namespace ControlMarcacion.Infrastructure.Reportes;

/// <summary>
/// Emite una versión final congelada con la misma presentación del tareo de trabajo.
/// </summary>
/// <remarks>
/// Las hojas operativas pasan por el generador común de 57 columnas. La única diferencia
/// funcional está en el origen de <see cref="TareoHistoricoDto.Tareo"/> y en la hoja de
/// trazabilidad. La movilidad se exporta desde el snapshot cuando existe. Los demás importes y
/// reintegros permanecen vacíos: nunca se reconstruyen desde información viva ni se presentan como cero.
/// </remarks>
internal sealed partial class ExportadorReportesExcel
{
    /// <summary>Normaliza el nombre de planta usado en el nombre del archivo descargado.</summary>
    internal static string NombreHojaPlanta(string planta)
    {
        var nombre = (planta ?? string.Empty).Trim().ToUpperInvariant();
        const string prefijo = "PLANTA ";

        if (nombre.StartsWith(prefijo, StringComparison.Ordinal))
        {
            var resto = nombre[prefijo.Length..].Trim();

            if (resto.Length >= 3 && resto.Any(char.IsLetter))
            {
                nombre = resto;
            }
        }

        var limpio = string.Concat(nombre.Where(c => !"[]:*?/\\".Contains(c, StringComparison.Ordinal))).Trim();
        if (limpio.Length == 0 || limpio is "VACACIONES" or "DESCANSO MEDICO" or "LICENCIA" or "TRAZABILIDAD")
        {
            limpio = "TAREO";
        }

        return limpio.Length <= 31 ? limpio : limpio[..31].TrimEnd();
    }

    public byte[] ExportarTareoHistorico(TareoHistoricoDto historico)
    {
        ArgumentNullException.ThrowIfNull(historico);

        return ExportarTareoConPresentacionComun(
            historico.Tareo,
            incluirDatosNoCongelados: false,
            hoja => EscribirHojaTrazabilidadHistorico(hoja, historico));
    }

    private static void EscribirHojaTrazabilidadHistorico(IXLWorksheet hoja, TareoHistoricoDto h)
    {
        var tareo = h.Tareo;
        var invariante = CultureInfo.InvariantCulture;

        hoja.Cell("A1").Value = "Procedencia de este tareo (versión final congelada)";
        hoja.Cell("A1").Style.Font.Bold = true;
        hoja.Cell("A1").Style.Font.FontSize = 14;

        (string Etiqueta, string Valor)[] datos =
        [
            ("Razón social", tareo.RazonSocial),
            ("Planta", h.PlantaNombre),
            ("Periodo", $"{h.PeriodoCodigo} — {h.PeriodoNombre}"),
            ("Desde", tareo.FechaInicio.ToString("dd/MM/yyyy", invariante)),
            ("Hasta", tareo.FechaFin.ToString("dd/MM/yyyy", invariante)),
            ("Versión", h.NumeroVersion.ToString(invariante)),
            ("Validada el", h.ValidadaEn.ToString("dd/MM/yyyy HH:mm", invariante)),
            ("Validada por", h.ValidadaPor),
            ("Motivo de la versión", h.Motivo),
            ("Cálculo más antiguo congelado", h.CalculoMasAntiguo?.ToString("dd/MM/yyyy HH:mm", invariante) ?? "—"),
            ("Días con pendientes autorizados", h.PendientesAutorizados.ToString(invariante)),
            ("Autorización de pendientes", h.MotivoAutorizacion ?? "—"),
            ("Versión del motor", h.VersionMotor),
            ("Trabajadores en el libro", tareo.Tareo.Count.ToString(invariante)),
            ("Huella de resultados", h.HuellaContenido),
            ("Huella de la versión", h.HuellaSnapshot),
            ("Integridad", "VERIFICADA antes de exportar: las dos huellas recalculadas coinciden con las guardadas"),
            ("Generado el", h.GeneradoEn.ToString("dd/MM/yyyy HH:mm", invariante)),
            ("Generado por", h.GeneradoPor)
        ];

        var fila = 3;

        foreach (var (etiqueta, valor) in datos)
        {
            hoja.Cell(fila, 1).Value = etiqueta;
            hoja.Cell(fila, 1).Style.Font.Bold = true;
            hoja.Cell(fila, 2).Value = Sanear(valor);
            fila++;
        }

        fila++;
        hoja.Cell(fila, 1).Value = "Alcance de los datos";
        hoja.Cell(fila, 1).Style.Font.Bold = true;

        string[] notas =
        [
            "Todo lo que muestra este libro sale de la versión congelada: el padrón, el centro de costo, el área y los " +
            "días son los de la fecha en que se validó, aunque hoy sean otros.",
            "Horas: horas decimales = minutos / 60 con dos decimales (1.50 = 1 h 30 min). No es el formato HH.MM. " +
            "La fila TOTAL convierte la suma de minutos, no la suma de las horas redondeadas de cada fila.",
            "La movilidad sale exclusivamente del snapshot. En versiones anteriores a su congelación permanece vacía. " +
            "Asignación familiar y reintegros no se congelan en esta fase y sus columnas se conservan vacías.",
            "No contiene diagnósticos clínicos ni la huella de las entradas del cálculo; esos datos no forman parte de la versión."
        ];

        foreach (var nota in notas)
        {
            fila++;
            hoja.Cell(fila, 1).Value = nota;
        }

        if (h.Advertencias is { } adv)
        {
            fila += 2;
            hoja.Cell(fila, 1).Value = "Situación de los días al validar";
            hoja.Cell(fila, 1).Style.Font.Bold = true;

            (string Etiqueta, string Valor)[] situacion =
            [
                ("Días pendientes de validar", adv.DiasPendientesValidacion.ToString(invariante)),
                ("Días incompletos", adv.DiasIncompletos.ToString(invariante)),
                ("Días con incidencia (requieren validación)", adv.DiasConIncidencia.ToString(invariante)),
                ("Días pendientes en total (sin repetir)", adv.DiasPendientes.ToString(invariante)),
                ("Días de falta calculados", adv.DiasFalta.ToString(invariante)),
                ("Faltas que aún requieren validación", adv.DiasFaltaSinConfirmar.ToString(invariante)),
                ("Trabajadores sin ninguna marcación", adv.TrabajadoresSinMarcaciones.ToString(invariante))
            ];

            foreach (var (etiqueta, valor) in situacion)
            {
                fila++;
                hoja.Cell(fila, 1).Value = etiqueta;
                hoja.Cell(fila, 1).Style.Font.Bold = true;
                hoja.Cell(fila, 2).Value = Sanear(valor);
            }

            fila++;
            hoja.Cell(fila, 1).Value = h.PendientesAutorizados > 0
                ? "Los días pendientes se conservaron como estaban; su congelación consta como autorizada en la fila «Autorización de pendientes»."
                : "Los días pendientes se conservaron como estaban y NO fueron autorizados: siguen sin resolverse. Un día pendiente no es una falta confirmada.";
        }

        hoja.Column(1).AdjustToContents(1, 20);
        hoja.Column(2).AdjustToContents(3, 21);
        hoja.Column(2).Width = Math.Min(hoja.Column(2).Width, 90);
    }
}
