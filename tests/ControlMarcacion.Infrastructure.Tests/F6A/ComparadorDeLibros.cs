using ControlMarcacion.Domain.Asistencia;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// Compara, en minutos, lo guardado en <c>TareoDiario</c> con el Excel de trabajo (hoja <c>Tareo</c>) y con el Excel final de
/// una versión congelada, por trabajador y concepto.
/// </summary>
internal static class ComparadorDeLibros
{
    /// <summary>Concepto → columna en el Excel de trabajo y en el final (los dos formatos no coinciden en el orden).</summary>
    private static readonly (string Concepto, int Trabajo, int Final)[] Columnas =
    [
        ("faltas", 12, 12), ("tardanza", 24, 24), ("diasTrabajados", 29, 48),
        ("ordinarias", 30, 40), ("extra25", 31, 41), ("extra35", 32, 42), ("extra100", 33, 43), ("nocturnas", 35, 44)
    ];

    private static decimal Horas(int minutos) => Application.Reportes.Dto.FilaTareoFinalDto.MinutosAHoras(minutos);

    /// <summary>Lo que dice el tareo diario de la persona en el periodo, en las unidades de los libros (horas o días).</summary>
    private static async Task<Dictionary<string, decimal>> EsperadoAsync(ArnesMultiPlanta arnes, long trabajador, long periodo)
    {
        var dias = await arnes.DiasAsync(trabajador, periodo);
        // F6-R3.2: el 100 % es siempre el remanente de cada fila (un feriado completo guarda 0/0/0 y un cruce guarda
        // los ordinarios/25/35 del tramo que cae fuera del feriado), así que ordinarias/25/35 son la suma de todas las filas.
        return new Dictionary<string, decimal>
        {
            ["faltas"] = dias.Count(d => d.Estado == EstadoTareo.Falta),
            ["tardanza"] = Horas(dias.Sum(d => d.MinutosTardanza)),
            ["diasTrabajados"] = dias.Count(d => DiaTrabajado.Cuenta(d.Estado, d.MinutosTrabajados)),
            ["ordinarias"] = Horas(dias.Sum(d => d.MinutosOrdinarios)),
            ["extra25"] = Horas(dias.Sum(d => d.MinutosExtra25)),
            ["extra35"] = Horas(dias.Sum(d => d.MinutosExtra35)),
            ["extra100"] = Horas(
                dias.Sum(d => Math.Max(0, d.MinutosTrabajados - d.MinutosOrdinarios - d.MinutosExtra25 - d.MinutosExtra35))),
            ["nocturnas"] = Horas(dias.Sum(d => d.MinutosNocturnos))
        };
    }

    /// <summary>Devuelve las diferencias (vacío si todo coincide).</summary>
    public static async Task<List<string>> CompararAsync(
        ArnesMultiPlanta arnes, long planta, long periodo, long versionId, IEnumerable<long> trabajadores)
    {
        var trabajo = await arnes.ExcelDeTrabajoAsync(planta, periodo);
        using var libroTrabajo = ExcelLector.Abrir(trabajo.Libro);
        using var libroFinal = ExcelLector.Abrir(await arnes.ExcelFinalAsync(versionId));
        var hojaTrabajo = libroTrabajo.Worksheet("Tareo");
        var hojaFinal = libroFinal.Worksheet(1);
        var diferencias = new List<string>();

        foreach (var id in trabajadores)
        {
            var dni = await arnes.LeerAsync(c => c.Trabajadores.AsNoTracking().Where(t => t.Id == id).Select(t => t.NumeroDocumento).SingleAsync());
            var esperado = await EsperadoAsync(arnes, id, periodo);
            var filaTrabajo = ExcelLector.FilaDeDni(hojaTrabajo, dni, 2, 7);
            var filaFinal = ExcelLector.FilaDeDni(hojaFinal, dni, 2, 4);

            if (filaTrabajo is null || filaFinal is null)
            {
                diferencias.Add($"{dni}: falta en el Excel de {(filaTrabajo is null ? "trabajo" : "final")}");
                continue;
            }

            foreach (var (concepto, colTrabajo, colFinal) in Columnas)
            {
                var enTrabajo = ExcelLector.Numero(hojaTrabajo, filaTrabajo.Value, colTrabajo);
                var enFinal = ExcelLector.Numero(hojaFinal, filaFinal.Value, colFinal);

                if (Math.Abs(enTrabajo - esperado[concepto]) > 0.005m)
                {
                    diferencias.Add($"{dni} {concepto}: Excel de trabajo {enTrabajo} ≠ tareo {esperado[concepto]}");
                }

                if (Math.Abs(enFinal - esperado[concepto]) > 0.005m)
                {
                    diferencias.Add($"{dni} {concepto}: Excel final {enFinal} ≠ tareo {esperado[concepto]}");
                }
            }
        }

        return diferencias;
    }
}
