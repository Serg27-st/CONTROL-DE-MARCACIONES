using ClosedXML.Excel;
using ControlMarcacion.Application.Reportes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Infrastructure.Reportes;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Reportes;

/// <summary>
/// El Excel histórico reutiliza el formato estándar del tareo de trabajo. Con un DTO armado a mano se fija la
/// conversión de minutos a horas, los totales, los anexos, la movilidad congelada y que los demás
/// datos económicos no congelados queden vacíos.
/// </summary>
public sealed class ExportadorTareoHistoricoTests
{
    private static readonly string[] NombresDeMes = ["OCTUBRE", "NOVIEMBRE", "DICIEMBRE"];
    private static readonly int[] ColumnasNoCongeladas = [.. Enumerable.Range(39, 19)];

    private readonly ExportadorReportesExcel _exportador = new();

    private static MetadatosReporte Metadatos() => new(
        "Periodo 2026-07", new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 31),
        "2026-07", "Julio 2026", false, "Planta detergentes",
        new DateTime(2026, 8, 1, 10, 0, 0), "gerencia",
        new EstadoCalculoTareo(new DateTime(2026, 8, 1, 8, 0, 0), null, null));

    private static FilaTareoFinalDto Fila(int numero, string dni, string nombre, int ordinarios, int tardanza = 0) => new()
    {
        Numero = numero, Dni = dni, ApellidosYNombres = nombre, Planta = "PLANTA DETERGENTES LURÍN",
        Centro = "066G", CentroCosto = "PE21400303", DescripcionCeco = "Manufactura Detergentes Lurín", Area = "PROCESOS",
        FechaIngreso = new DateOnly(2022, 7, 4), Empresa = "CONSULTING ADVISERS SAC", DiasTrabajados = 5,
        MinutosOrdinarios = ordinarios, MinutosTardanza = tardanza,
        // Movilidad sí está congelada; los demás importes no se exportan en el histórico.
        MontoMovilidad = 78m, MontoAsignacionFamiliar = 113m, ReintegroAfecto = 99m, ReintegroDescuentoPagoIndebido = 5m
    };

    private static TareoHistoricoDto Historico(params FilaTareoFinalDto[] filas) => new(
        new TareoFinalDto(
            "CONSULTING ADVISERS SAC", "JULIO", new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 31),
            filas, [], [], [])
        {
            MontoMovilidadTotal = filas.Sum(f => f.MontoMovilidad ?? 0m)
        },
        "PLANTA DETERGENTES LURÍN", 3, "2026-07", "Julio 2026", new DateTime(2026, 8, 3, 9, 30, 0), "coordinador",
        "Corrección", 0, null, "motor-no-versionado", new DateTime(2026, 8, 1, 8, 0, 0),
        new string('a', 64), new string('b', 64), new DateTime(2026, 9, 1, 10, 0, 0), "gerencia");

    [Theory]
    [InlineData(90, 1.50)]   // 1 h 30 min es 1.50, no «1.30»
    [InlineData(100, 1.67)]
    [InlineData(45, 0.75)]
    [InlineData(1, 0.02)]
    [InlineData(0, 0.0)]
    [InlineData(480, 8.0)]
    public void Los_minutos_se_convierten_a_horas_decimales_con_dos_decimales(int minutos, double esperado)
    {
        using var libro = new XLWorkbook(new MemoryStream(
            _exportador.ExportarTareoHistorico(Historico(Fila(1, "40754352", "ACUÑA GALINDO ALEXANDER", minutos, minutos)))));

        var hoja = libro.Worksheet("Tareo");
        hoja.Cell("AD7").DataType.ShouldBe(XLDataType.Number);
        hoja.Cell("AD7").GetValue<double>().ShouldBe(esperado, 0.0001);
        hoja.Cell("X7").GetValue<double>().ShouldBe(esperado, 0.0001);
        hoja.Cell("AD7").Style.NumberFormat.Format.ShouldBe("#,##0.00;;\"-\"");
    }

    [Fact]
    public void El_total_convierte_la_suma_de_minutos_y_no_la_suma_de_las_horas_redondeadas()
    {
        // Tres filas de 1 minuto: cada una 0.02 h (suma de filas 0.06), pero 3 minutos son 0.05 h.
        using var libro = new XLWorkbook(new MemoryStream(_exportador.ExportarTareoHistorico(Historico(
            Fila(1, "10000001", "A UNO", 1), Fila(2, "10000002", "B DOS", 1), Fila(3, "10000003", "C TRES", 1)))));

        var hoja = libro.Worksheet(1);
        hoja.Cell("AD7").GetValue<decimal>().ShouldBe(0.02m);
        hoja.Cell("A10").GetString().ShouldBe("TOTAL");
        hoja.Cell("AD10").GetValue<decimal>().ShouldBe(0.05m);
        hoja.Cell("AC10").GetValue<int>().ShouldBe(15);
    }

    [Fact]
    public void Escribe_documento_fechas_y_movilidad_congelada_pero_ningun_otro_importe()
    {
        using var libro = new XLWorkbook(new MemoryStream(
            _exportador.ExportarTareoHistorico(Historico(Fila(1, "00765432", "ACUÑA GALINDO ALEXANDER", 480)))));

        libro.Worksheets.Select(h => h.Name).ToArray()
            .ShouldBe(["Tareo", "Descanso Medico", "Vacaciones-Licencias", "Trazabilidad"]);

        var hoja = libro.Worksheet("Tareo");
        hoja.Cell("A1").GetString().ShouldBe("CONSULTING ADVISERS SAC");
        hoja.Cell("A2").GetString().ShouldBe("TAREO MENSUAL (OPERARIOS)");
        hoja.Cell("A3").GetString().ShouldBe("MES: JULIO (PERIODO DEL 01/07/2026 AL 31/07/2026)");

        hoja.Cell("B7").DataType.ShouldBe(XLDataType.Text);
        hoja.Cell("B7").GetString().ShouldBe("00765432");
        hoja.Cell("I7").DataType.ShouldBe(XLDataType.DateTime);
        hoja.Cell("I7").GetDateTime().ShouldBe(new DateTime(2022, 7, 4));
        hoja.Cell("I7").Style.DateFormat.Format.ShouldBe("dd/MM/yyyy");
        hoja.Cell("J7").IsEmpty().ShouldBeTrue("sin cese, sin fecha");

        // Movilidad congelada presente; asignación familiar y reintegros permanecen vacíos.
        hoja.Cell("AH5").GetString().ShouldBe("MOVIL S/.");
        hoja.Cell("AH7").GetValue<decimal>().ShouldBe(78m);
        hoja.Cell("AH8").GetValue<decimal>().ShouldBe(78m);
        hoja.Cell("AM4").GetString().ShouldBe("ASIG. FAMILIAR");
        foreach (var columna in ColumnasNoCongeladas)
        {
            hoja.Cell(7, columna).IsEmpty().ShouldBeTrue($"columna {columna}");
            hoja.Cell(8, columna).IsEmpty().ShouldBeTrue($"total, columna {columna}");
        }
    }

    [Fact]
    public void Trabajo_e_historico_comparten_hojas_57_columnas_encabezados_y_estilos()
    {
        var historico = Historico(Fila(1, "00765432", "ACUÑA GALINDO ALEXANDER", 480));

        using var trabajo = new XLWorkbook(new MemoryStream(
            _exportador.ExportarTareoFinal(Metadatos(), historico.Tareo)));
        using var version = new XLWorkbook(new MemoryStream(
            _exportador.ExportarTareoHistorico(historico)));

        trabajo.Worksheets.Select(h => h.Name).ShouldBe(version.Worksheets.Select(h => h.Name));

        foreach (var nombre in new[] { "Tareo", "Descanso Medico", "Vacaciones-Licencias" })
        {
            var esperado = trabajo.Worksheet(nombre);
            var actual = version.Worksheet(nombre);

            actual.RangeUsed()!.RangeAddress.ToString().ShouldBe(esperado.RangeUsed()!.RangeAddress.ToString());
            actual.MergedRanges.Select(r => r.RangeAddress.ToString())
                .ShouldBe(esperado.MergedRanges.Select(r => r.RangeAddress.ToString()));
            actual.SheetView.SplitRow.ShouldBe(esperado.SheetView.SplitRow);
            actual.SheetView.SplitColumn.ShouldBe(esperado.SheetView.SplitColumn);

            var ultimaColumna = esperado.LastColumnUsed()!.ColumnNumber();
            var ultimaFila = esperado.LastRowUsed()!.RowNumber();
            for (var columna = 1; columna <= ultimaColumna; columna++)
            {
                actual.Column(columna).Width.ShouldBe(
                    esperado.Column(columna).Width, 0.001, $"{nombre}, columna {columna}");
            }

            for (var fila = 1; fila <= ultimaFila; fila++)
            {
                for (var columna = 1; columna <= ultimaColumna; columna++)
                {
                    actual.Cell(fila, columna).Style.Equals(esperado.Cell(fila, columna).Style)
                        .ShouldBeTrue($"{nombre}!{actual.Cell(fila, columna).Address}");
                }
            }
        }

        var tareoTrabajo = trabajo.Worksheet("Tareo");
        var tareoVersion = version.Worksheet("Tareo");
        tareoVersion.LastColumnUsed()!.ColumnNumber().ShouldBe(57);
        tareoVersion.Cell("C7").GetString().ShouldBe(tareoTrabajo.Cell("C7").GetString());
        tareoVersion.Cell("AD7").GetValue<decimal>().ShouldBe(tareoTrabajo.Cell("AD7").GetValue<decimal>());
        tareoVersion.Cell("AD8").GetValue<decimal>().ShouldBe(tareoTrabajo.Cell("AD8").GetValue<decimal>());

        // Ambos usan el mismo contrato de exportación y reciben la misma movilidad.
        tareoTrabajo.Cell("AH7").GetValue<decimal>().ShouldBe(78m);
        tareoVersion.Cell("AH7").GetValue<decimal>().ShouldBe(78m);
        tareoVersion.Cell("AH8").GetValue<decimal>().ShouldBe(78m);
    }

    [Fact]
    public void Version_legada_sin_movilidad_conserva_fila_y_total_vacios()
    {
        var fila = Fila(1, "00765432", "ACUÑA GALINDO ALEXANDER", 480) with { MontoMovilidad = null };
        var historico = Historico(fila) with
        {
            Tareo = Historico(fila).Tareo with { MontoMovilidadTotal = null }
        };

        using var libro = new XLWorkbook(new MemoryStream(_exportador.ExportarTareoHistorico(historico)));
        var hoja = libro.Worksheet("Tareo");
        hoja.Cell("AH7").IsEmpty().ShouldBeTrue();
        hoja.Cell("AH8").IsEmpty().ShouldBeTrue();
    }

    [Fact]
    public void Neutraliza_las_formulas_en_los_textos_libres()
    {
        using var libro = new XLWorkbook(new MemoryStream(
            _exportador.ExportarTareoHistorico(Historico(Fila(1, "11111111", "=HYPERLINK(\"http://x\")", 480)))));

        var celda = libro.Worksheet("Tareo").Cell("C7");
        celda.HasFormula.ShouldBeFalse();
        celda.DataType.ShouldBe(XLDataType.Text);

        // El apóstrofo de SanitizadorExcel queda como prefijo de texto de Excel: se muestra literal y no se evalúa.
        celda.Style.IncludeQuotePrefix.ShouldBeTrue();
    }

    /// <summary>
    /// F5-C3.2: con un periodo configurable 26/10–25/11, «OCTUBRE» (mes de la fecha de inicio) no dice qué días cubre:
    /// el título y las dos columnas de reparto de VACACIONES expresan días dentro y fuera del periodo, con sus fechas.
    /// Estructura, posiciones y cifras no cambian: G = fuera del periodo, H = dentro.
    /// </summary>
    [Fact]
    public void Las_vacaciones_del_excel_final_expresan_dias_dentro_y_fuera_del_periodo_sin_nombres_de_mes()
    {
        // 20/11 a 30/11: 11 días; 6 dentro de 26/10–25/11 y 5 fuera.
        var vacacion = new FilaVacacionesDto(
            1, "71518991", "HURTADO GUERRERO, ELCIRA", 11,
            new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 30), DiasMesPeriodo: 6, DiasMesSiguiente: 5,
            new DateOnly(2026, 12, 1));
        var tareo = new TareoFinalDto(
            "CONSULTING ADVISERS SAC", "OCTUBRE", new DateOnly(2026, 10, 26), new DateOnly(2026, 11, 25),
            [Fila(1, "40754352", "ACUÑA GALINDO ALEXANDER", 480)], [], [vacacion], []);
        var historico = Historico() with { Tareo = tareo };

        using var libro = new XLWorkbook(new MemoryStream(_exportador.ExportarTareoHistorico(historico)));
        var hoja = libro.Worksheet("Vacaciones-Licencias");

        hoja.Cell("A1").GetString().ShouldBe("VACACIONES");
        hoja.Cell("D2").GetString().ShouldBe("DIAS");
        hoja.Cell("G2").GetString().ShouldBe("DIAS EN EL PERIODO (26/10–25/11)");
        hoja.Cell("H2").GetString().ShouldBe("DIAS FUERA DEL PERIODO");

        hoja.Cell("D3").GetValue<int>().ShouldBe(11);
        hoja.Cell("G3").GetValue<int>().ShouldBe(6);
        hoja.Cell("H3").GetValue<int>().ShouldBe(5);
        (hoja.Cell("G3").GetValue<int>() + hoja.Cell("H3").GetValue<int>()).ShouldBe(hoja.Cell("D3").GetValue<int>());

        // Ningún rótulo de las columnas de reparto es un nombre de mes.
        new[] { hoja.Cell("G2").GetString(), hoja.Cell("H2").GetString() }
            .ShouldAllBe(t => !NombresDeMes.Any(m => t.Contains(m, StringComparison.OrdinalIgnoreCase)));
    }

    [Theory]
    [InlineData("PLANTA DETERGENTES LURÍN", "DETERGENTES LURÍN")]
    [InlineData("PLANTA 1", "PLANTA 1")]
    [InlineData("PLANTA INTRACAN/FEM", "INTRACANFEM")]
    [InlineData("Planta [Sulfonación]: norte?", "SULFONACIÓN NORTE")]
    [InlineData("PLANTA ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789", "ABCDEFGHIJKLMNOPQRSTUVWXYZ01234")]
    [InlineData("VACACIONES", "TAREO")]
    [InlineData("", "TAREO")]
    public void El_nombre_de_la_hoja_principal_es_valido_para_Excel(string planta, string esperado) =>
        ExportadorReportesExcel.NombreHojaPlanta(planta).ShouldBe(esperado);

    [Fact]
    public void Sin_trabajadores_el_libro_se_genera_con_sus_cuatro_hojas_y_sin_fila_de_total()
    {
        using var libro = new XLWorkbook(new MemoryStream(_exportador.ExportarTareoHistorico(Historico())));

        libro.Worksheets.Count.ShouldBe(4);
        libro.Worksheet("Tareo").Cell("A7").IsEmpty().ShouldBeTrue();
    }

    // ───────────── días trabajados (validación final de B4) ─────────────

    private static VersionTareoDia Dia(int dia, EstadoTareo estado, int minutos, bool entrada, bool salida, string? ausencia = null) => new()
    {
        TrabajadorId = 1, Fecha = new DateOnly(2026, 11, dia), Estado = estado, MinutosTrabajados = minutos,
        EntradaReal = entrada ? new DateTime(2026, 11, dia, 7, 0, 0) : null,
        SalidaReal = salida ? new DateTime(2026, 11, dia, 19, 0, 0) : null,
        CodigoAusencia = ausencia
    };

    private static int DiasTrabajados(params VersionTareoDia[] dias)
    {
        var version = new VersionTareo
        {
            PlantaId = 3, PeriodoId = 1, Numero = 1, PlantaNombre = "PLANTA 1", PeriodoCodigo = "2026-11",
            PeriodoNombre = "Noviembre 2026", FechaInicio = new DateOnly(2026, 11, 1), FechaFin = new DateOnly(2026, 11, 30),
            RazonSocial = "CA OUTSOURCING SAC", NombreMes = "NOVIEMBRE", ValidadaEn = new DateTime(2026, 12, 1),
            ValidadaPor = "coordinador", Motivo = "prueba", VersionMotor = "motor-no-versionado"
        };
        version.Trabajadores.Add(new VersionTareoTrabajador
        {
            TrabajadorId = 1, Orden = 1, Documento = "10000001", ApellidosYNombres = "PRUEBA, UNO", Empresa = "CA OUTSOURCING SAC",
            Planta = "PLANTA 1", FechaIngreso = new DateOnly(2022, 1, 1)
        });
        foreach (var d in dias)
        {
            version.Dias.Add(d);
        }

        return ConstructorTareoFinalHistorico.Construir(version).Tareo.Single().DiasTrabajados!.Value;
    }

    [Fact]
    public void Una_jornada_acreditada_cuenta_con_dos_marcas_con_una_o_con_ninguna_si_el_motor_le_dio_horas()
    {
        DiasTrabajados(Dia(4, EstadoTareo.Puntual, 720, entrada: true, salida: true)).ShouldBe(1);
        DiasTrabajados(Dia(4, EstadoTareo.Tardanza, 650, entrada: true, salida: true)).ShouldBe(1);

        // Regularización autorizada: entrada olvidada, solo la salida del aparato.
        DiasTrabajados(Dia(10, EstadoTareo.Puntual, 675, entrada: false, salida: true)).ShouldBe(1);

        // Regularización autorizada de las dos horas: ninguna marca del aparato.
        DiasTrabajados(Dia(11, EstadoTareo.Puntual, 675, entrada: false, salida: false)).ShouldBe(1);
    }

    [Fact]
    public void Lo_que_no_es_una_jornada_acreditada_no_cuenta_como_dia_trabajado()
    {
        // Puntual sin minutos: una regularización «incompleta» o una marcación impar sin completar.
        DiasTrabajados(Dia(4, EstadoTareo.Puntual, 0, entrada: true, salida: false)).ShouldBe(0);

        // Vacaciones y licencias llevan minutos (se pagan) pero la persona no trabajó.
        DiasTrabajados(Dia(5, EstadoTareo.AusenciaJustificada, 576, entrada: false, salida: false, ausencia: "VAC")).ShouldBe(0);
        DiasTrabajados(Dia(6, EstadoTareo.AusenciaJustificada, 576, entrada: false, salida: false, ausencia: "DM")).ShouldBe(0);

        DiasTrabajados(Dia(7, EstadoTareo.Falta, 0, entrada: false, salida: false)).ShouldBe(0);
        DiasTrabajados(Dia(8, EstadoTareo.Incompleto, 0, entrada: true, salida: false)).ShouldBe(0);
        DiasTrabajados(Dia(9, EstadoTareo.PendienteValidacion, 0, entrada: false, salida: false)).ShouldBe(0);
        DiasTrabajados(Dia(10, EstadoTareo.Descanso, 0, entrada: false, salida: false)).ShouldBe(0);
    }

    [Fact]
    public void Los_dias_se_suman_sin_contar_dos_veces_y_sin_mezclar_trabajadores()
    {
        DiasTrabajados(
            Dia(4, EstadoTareo.Puntual, 720, true, true),
            Dia(5, EstadoTareo.Tardanza, 650, true, true),
            Dia(10, EstadoTareo.Puntual, 675, false, true),
            Dia(11, EstadoTareo.AusenciaJustificada, 576, false, false, "VAC"),
            Dia(12, EstadoTareo.Falta, 0, false, false)).ShouldBe(3);
    }
}
