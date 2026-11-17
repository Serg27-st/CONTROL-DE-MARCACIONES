using ClosedXML.Excel;
using ControlMarcacion.Application.MarcacionesProvisionales.Dto;
using ControlMarcacion.Infrastructure.MarcacionesProvisionales;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.MarcacionesProvisionales;

public sealed class ExportadorMarcacionesProvisionalesTests
{
    private static readonly DateOnly Dia = new(2026, 7, 15);

    private static readonly AlcanceExportacionProvisional AlcanceEquipo = new(
        ModalidadExportacionProvisional.Equipo,
        "PLANTA 1",
        "DET-AL - Detergentes A-L");

    private static readonly AlcanceExportacionProvisional AlcancePlanta = new(
        ModalidadExportacionProvisional.Planta,
        "PLANTA 1",
        null);

    private readonly ExportadorMarcacionesProvisionales _exportador = new();

    [Fact]
    public void Genera_libro_con_tres_hojas()
    {
        var jornadas = CrearJornadas(1);

        var bytes = _exportador.Exportar(jornadas, AlcanceEquipo, Dia, Dia, "admin");

        using var libro = new XLWorkbook(new MemoryStream(bytes));
        libro.Worksheets.Count.ShouldBe(3);
        libro.Worksheet(1).Name.ShouldBe("Marcaciones");
        libro.Worksheet(2).Name.ShouldBe("No marcaron");
        libro.Worksheet(3).Name.ShouldBe("Trazabilidad");
    }

    [Fact]
    public void Hoja_marcaciones_tiene_14_columnas_exactas_con_ID_duplicado_al_final()
    {
        var jornada = new JornadaProvisionalDto(
            Dia, 1, "DET-AL", "0014",
            100, "41300001", "GARCIA", "LOPEZ", "JUAN",
            new TimeOnly(7, 0), new TimeOnly(19, 0),
            "DIU", "Diurno 12h",
            "PLANTA 1", "AREA", "CC",
            null, 2, [new TimeOnly(7, 0), new TimeOnly(19, 0)]);

        var bytes = _exportador.Exportar([jornada], AlcanceEquipo, Dia, Dia, "admin");

        using var libro = new XLWorkbook(new MemoryStream(bytes));
        var hoja = libro.Worksheet("Marcaciones");
        string[] esperados = [
            "Fecha", "ID marcador", "DNI trabajador",
            "Apellido paterno", "Apellido materno", "Nombres",
            "Hora ingreso", "Hora salida",
            "Turno", "Unidad", "Área", "Centro de costo",
            "Observación", "ID"
        ];
        for (var i = 0; i < esperados.Length; i++)
        {
            hoja.Cell(1, i + 1).GetString().ShouldBe(esperados[i]);
        }
        hoja.Cell(1, 15).IsEmpty().ShouldBeTrue();

        // Columna 14 "ID" duplica col 2 "ID marcador" preservando ceros iniciales.
        hoja.Cell(2, 2).GetString().ShouldBe("0014");
        hoja.Cell(2, 14).GetString().ShouldBe("0014");
    }

    [Fact]
    public void Hoja_no_marcaron_lista_solo_trabajadores_sin_marcaciones()
    {
        var conMarcas = new JornadaProvisionalDto(
            Dia, 1, "DET-AL", "14",
            100, "41300001", "GARCIA", "LOPEZ", "JUAN",
            new TimeOnly(7, 0), new TimeOnly(19, 0),
            "DIU", "Diurno 12h",
            "PLANTA 1", "AEROSOLES", "PE21430001",
            null, 2, [new TimeOnly(7, 0), new TimeOnly(19, 0)]);

        var sinMarcas = new JornadaProvisionalDto(
            Dia, 1, "DET-AL", "27",
            101, "41300002", "RAMOS", "DIAZ", "ANA",
            null, null, "DIU", "Diurno 12h",
            "PLANTA 1", "AEROSOLES", "PE21430001",
            "Sin marcaciones registradas", 0, []);

        var sinIdentificar = new JornadaProvisionalDto(
            Dia, 1, "DET-AL", "99",
            null, null, null, null, null,
            new TimeOnly(7, 0), null, null, null, null, null, null,
            "ID sin asignar", 1, [new TimeOnly(7, 0)]);

        var bytes = _exportador.Exportar([conMarcas, sinMarcas, sinIdentificar],
            AlcanceEquipo, Dia, Dia, "admin");

        using var libro = new XLWorkbook(new MemoryStream(bytes));
        var hoja = libro.Worksheet("No marcaron");
        hoja.Cell(1, 1).GetString().ShouldBe("Fecha");
        hoja.Cell(1, 2).GetString().ShouldBe("DNI trabajador");
        hoja.Cell(1, 6).GetString().ShouldBe("ID marcador");

        hoja.Cell(2, 1).GetString().ShouldBe("15/07/2026");
        hoja.Cell(2, 2).GetString().ShouldBe("41300002");
        hoja.Cell(2, 3).GetString().ShouldBe("RAMOS");
        hoja.Cell(2, 6).GetString().ShouldBe("27");
        hoja.Cell(3, 1).IsEmpty().ShouldBeTrue();
    }

    [Fact]
    public void Escribe_datos_de_jornada_en_fila()
    {
        var jornada = new JornadaProvisionalDto(
            Dia, 1, "DET-AL", "14",
            100, "41300001", "GARCIA", "LOPEZ", "JUAN",
            new TimeOnly(7, 0), new TimeOnly(19, 0),
            "DIU", "Diurno 12h",
            "PLANTA DETERGENTES", "AEROSOLES", "PE21430001",
            null, 2, [new TimeOnly(7, 0), new TimeOnly(19, 0)]);

        var bytes = _exportador.Exportar([jornada], AlcanceEquipo, Dia, Dia, "admin");

        using var libro = new XLWorkbook(new MemoryStream(bytes));
        var hoja = libro.Worksheet("Marcaciones");
        hoja.Cell(2, 1).GetString().ShouldBe("15/07/2026");
        hoja.Cell(2, 2).GetString().ShouldBe("14");
        hoja.Cell(2, 3).GetString().ShouldBe("41300001");
        hoja.Cell(2, 4).GetString().ShouldBe("GARCIA");
        hoja.Cell(2, 7).GetString().ShouldBe("07:00");
        hoja.Cell(2, 8).GetString().ShouldBe("19:00");
        hoja.Cell(2, 9).GetString().ShouldBe("Diurno 12h");
        hoja.Cell(2, 10).GetString().ShouldBe("PLANTA DETERGENTES");
    }

    [Fact]
    public void Trabajador_sin_asignar_muestra_texto()
    {
        var jornada = new JornadaProvisionalDto(
            Dia, 1, "DET-AL", "99",
            null, null, null, null, null,
            new TimeOnly(7, 0), null,
            null, null, null, null, null,
            "ID de marcador no asignado", 1, [new TimeOnly(7, 0)]);

        var bytes = _exportador.Exportar([jornada], AlcanceEquipo, Dia, Dia, "admin");

        using var libro = new XLWorkbook(new MemoryStream(bytes));
        var hoja = libro.Worksheet("Marcaciones");
        hoja.Cell(2, 3).GetString().ShouldBeEmpty();
        hoja.Cell(2, 4).GetString().ShouldBe("Sin asignar");
    }

    [Fact]
    public void Dni_operativo_pendiente_y_estado_de_identidad_no_salen_al_Excel()
    {
        // La propiedad sigue en el DTO para HTML/conciliación, pero el Excel ya no
        // la expone. Tampoco existe columna "Estado de identidad".
        var jornada = new JornadaProvisionalDto(
            Dia, 1, "DET-AL", "0015",
            null, null, null, null, null,
            new TimeOnly(7, 0), null,
            null, null, null, null, null,
            "Identificación operativa pendiente", 1, [new TimeOnly(7, 0)], "00123456");

        var bytes = _exportador.Exportar([jornada], AlcanceEquipo, Dia, Dia, "admin");

        using var libro = new XLWorkbook(new MemoryStream(bytes));
        var hoja = libro.Worksheet("Marcaciones");

        var encabezados = Enumerable.Range(1, 14)
            .Select(c => hoja.Cell(1, c).GetString())
            .ToList();
        encabezados.ShouldNotContain("DNI operativo pendiente");
        encabezados.ShouldNotContain("Estado de identidad");

        // El DNI operativo ("00123456") no aparece en ninguna celda del Excel.
        for (var c = 1; c <= 14; c++)
        {
            hoja.Cell(2, c).GetString().ShouldNotBe("00123456");
        }
    }

    [Fact]
    public void Trazabilidad_modo_equipo_distingue_planta_y_equipo()
    {
        var bytes = _exportador.Exportar([], AlcanceEquipo,
            new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 31), "coordinador");

        using var libro = new XLWorkbook(new MemoryStream(bytes));
        var hoja = libro.Worksheet("Trazabilidad");
        // fila 1: fecha de generación; fila 2: modalidad; fila 3: planta;
        // fila 4: equipo; fila 5: rango; fila 6: total; fila 7: generado por.
        hoja.Cell(2, 1).GetString().ShouldBe("Modalidad");
        hoja.Cell(2, 2).GetString().ShouldBe("Equipo");
        hoja.Cell(3, 1).GetString().ShouldBe("Planta");
        hoja.Cell(3, 2).GetString().ShouldBe("PLANTA 1");
        hoja.Cell(4, 1).GetString().ShouldBe("Equipo");
        hoja.Cell(4, 2).GetString().ShouldBe("DET-AL - Detergentes A-L");
        hoja.Cell(5, 2).GetString().ShouldBe("01/07/2026 a 31/07/2026");
        hoja.Cell(7, 2).GetString().ShouldBe("coordinador");
    }

    [Fact]
    public void Trazabilidad_modo_planta_omite_equipo()
    {
        var bytes = _exportador.Exportar([], AlcancePlanta,
            new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 31), "coordinador");

        using var libro = new XLWorkbook(new MemoryStream(bytes));
        var hoja = libro.Worksheet("Trazabilidad");
        hoja.Cell(2, 2).GetString().ShouldBe("Planta completa");
        hoja.Cell(3, 2).GetString().ShouldBe("PLANTA 1");
        // No se escribe la fila "Equipo" en modo planta; el rango queda en la fila 4.
        hoja.Cell(4, 1).GetString().ShouldBe("Rango consultado");
        hoja.Cell(4, 2).GetString().ShouldBe("01/07/2026 a 31/07/2026");
    }

    [Fact]
    public void Trazabilidad_incluye_advertencias()
    {
        var advertencias = new List<string> { "El rango supera los 30 días." };

        var bytes = _exportador.Exportar([], AlcanceEquipo, Dia, Dia, "admin", advertencias);

        using var libro = new XLWorkbook(new MemoryStream(bytes));
        var hoja = libro.Worksheet("Trazabilidad");
        var encontrado = false;
        for (var fila = 1; fila <= 10; fila++)
        {
            if (hoja.Cell(fila, 1).GetString() == "El rango supera los 30 días.")
            {
                encontrado = true;
                break;
            }
        }
        encontrado.ShouldBeTrue();
    }

    [Fact]
    public void Ordena_por_fecha_planta_area_apellidos()
    {
        var j1 = Jornada("ZUNIGA", "RIOS", new DateOnly(2026, 7, 16), "PLANTA 1");
        var j2 = Jornada("ALVAREZ", "DIAZ", new DateOnly(2026, 7, 15), "PLANTA 1");
        var j3 = Jornada("BAUTISTA", "RUIZ", new DateOnly(2026, 7, 15), "PLANTA DETERGENTES");

        var bytes = _exportador.Exportar([j1, j2, j3], AlcanceEquipo, new DateOnly(2026, 7, 15),
            new DateOnly(2026, 7, 16), "admin");

        using var libro = new XLWorkbook(new MemoryStream(bytes));
        var hoja = libro.Worksheet("Marcaciones");
        hoja.Cell(2, 4).GetString().ShouldBe("ALVAREZ");
        hoja.Cell(3, 4).GetString().ShouldBe("BAUTISTA");
        hoja.Cell(4, 4).GetString().ShouldBe("ZUNIGA");
    }

    [Fact]
    public void Lista_vacia_genera_libro_valido()
    {
        var bytes = _exportador.Exportar([], AlcanceEquipo, Dia, Dia, "admin");

        using var libro = new XLWorkbook(new MemoryStream(bytes));
        libro.Worksheets.Count.ShouldBe(3);
        libro.Worksheet("Marcaciones").Cell(2, 1).IsEmpty().ShouldBeTrue();
    }

    [Fact]
    public void Texto_con_formula_queda_neutralizado()
    {
        var jornada = new JornadaProvisionalDto(
            Dia, 1, "DET-AL", "14",
            100, "41300001", "=HYPERLINK(\"http://malo\")", "LOPEZ", "JUAN",
            new TimeOnly(7, 0), new TimeOnly(19, 0),
            "DIU", "Diurno 12h",
            "PLANTA DETERGENTES", "+AREA", "CC",
            null, 2, [new TimeOnly(7, 0), new TimeOnly(19, 0)]);

        var bytes = _exportador.Exportar([jornada], AlcanceEquipo, Dia, Dia, "admin");

        using var libro = new XLWorkbook(new MemoryStream(bytes));
        var hoja = libro.Worksheet("Marcaciones");
        var celdaAp = hoja.Cell(2, 4);
        celdaAp.DataType.ShouldBe(ClosedXML.Excel.XLDataType.Text);
        celdaAp.GetString().ShouldContain("HYPERLINK");

        var celdaArea = hoja.Cell(2, 11);
        celdaArea.DataType.ShouldBe(ClosedXML.Excel.XLDataType.Text);
        celdaArea.GetString().ShouldContain("AREA");
    }

    [Fact]
    public void Area_y_centro_costo_en_columnas_correctas()
    {
        var jornada = new JornadaProvisionalDto(
            Dia, 1, "DET-AL", "14",
            100, "41300001", "GARCIA", "LOPEZ", "JUAN",
            new TimeOnly(7, 0), new TimeOnly(19, 0),
            "DIU", "Diurno 12h",
            "PLANTA DETERGENTES", "AEROSOLES", "PE21430001",
            null, 2, [new TimeOnly(7, 0), new TimeOnly(19, 0)]);

        var bytes = _exportador.Exportar([jornada], AlcanceEquipo, Dia, Dia, "admin");

        using var libro = new XLWorkbook(new MemoryStream(bytes));
        var hoja = libro.Worksheet("Marcaciones");
        hoja.Cell(1, 11).GetString().ShouldBe("Área");
        hoja.Cell(2, 11).GetString().ShouldBe("AEROSOLES");
        hoja.Cell(1, 12).GetString().ShouldBe("Centro de costo");
        hoja.Cell(2, 12).GetString().ShouldBe("PE21430001");
    }

    private static List<JornadaProvisionalDto> CrearJornadas(int cantidad)
    {
        var lista = new List<JornadaProvisionalDto>();
        for (var i = 0; i < cantidad; i++)
        {
            lista.Add(Jornada($"AP{i}", $"AM{i}", Dia, "PLANTA 1"));
        }
        return lista;
    }

    private static JornadaProvisionalDto Jornada(string ap, string am, DateOnly fecha, string planta) =>
        new(fecha, 1, "DET-AL", "14",
            100, "41300001", ap, am, "NOMBRES",
            new TimeOnly(7, 0), new TimeOnly(19, 0),
            "DIU", "Diurno 12h",
            planta, "AREA", "CC",
            null, 2, [new TimeOnly(7, 0), new TimeOnly(19, 0)]);
}
