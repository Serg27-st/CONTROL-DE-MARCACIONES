using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Reportes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Justificaciones;
using ControlMarcacion.Domain.Marcaciones;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Domain.Reportes;
using ControlMarcacion.Domain.Solicitudes;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using ControlMarcacion.Infrastructure.Reportes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Asistencia;

/// <summary>
/// F5-B4: el Excel histórico de una versión final sale solo de lo congelado. Base SQLite temporal
/// (<c>Path.GetTempPath()</c>); nunca la base canónica ni ProgramData. Se comparan celdas, no bytes del XLSX.
/// </summary>
#pragma warning disable CA1001 // xUnit libera recursos con IDisposable.
public sealed class ExportacionHistoricaTareoTests : IDisposable
{
    private const long PlantaP01 = 3;
    private const long OtraPlanta = 1;
    private const string DocumentoConCero = "01234567";
    private const string DiagnosticoConfidencial = "DIAGNOSTICO-CONFIDENCIAL-XYZ";
    private static readonly DateOnly IngresoBase = new(2020, 1, 1);
    private static readonly int[] ColumnasNoCongeladas = [.. Enumerable.Range(39, 19)];

    private readonly string _ruta = Path.Combine(
        Path.GetTempPath(), $"control-marcacion-exportacion-b4-{Guid.NewGuid():N}.db");

    private readonly MarcacionDbContext _contexto;
    private readonly ServicioCalculoTareo _calculo;
    private readonly ServicioVersionesTareo _versiones;
    private readonly ExportadorReportesExcel _exportador = new();
    private readonly long _diu;
    private readonly long _equipo;
    private readonly long _noviembre;
    private int _documento = 32000000;
    private int _marcador = 800;

    public ExportacionHistoricaTareoTests()
    {
        _contexto = NuevoContexto();
        _contexto.Database.EnsureCreated();

        _diu = _contexto.Turnos.First(t => t.Codigo == "DIU").Id;

        var equipo = new EquipoMarcador { Codigo = "P01-A", Nombre = "Planta 1", PlantaId = PlantaP01, Activo = true };
        _contexto.EquiposMarcador.Add(equipo);
        var noviembre = new Periodo
        {
            Codigo = "2026-11", Nombre = "Noviembre 2026", FechaInicio = new DateOnly(2026, 11, 1),
            FechaFin = new DateOnly(2026, 11, 30), Estado = EstadoPeriodo.Abierto
        };
        _contexto.Periodos.Add(noviembre);
        _contexto.SaveChanges();
        _equipo = equipo.Id;
        _noviembre = noviembre.Id;

        _calculo = new ServicioCalculoTareo(
            _contexto, new AlcanceSinRestriccion(), CoberturaDePrueba.TodoCargado(),
            NullLogger<ServicioCalculoTareo>.Instance);
        _versiones = new ServicioVersionesTareo(_contexto, new AlcanceSinRestriccion());
    }

    public void Dispose()
    {
        _contexto.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var ruta in new[] { _ruta, $"{_ruta}-wal", $"{_ruta}-shm" })
        {
            if (File.Exists(ruta))
            {
                File.Delete(ruta);
            }
        }
    }

    private MarcacionDbContext NuevoContexto(params IInterceptor[] interceptores) =>
        new(new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseSqlite($"Data Source={_ruta}")
            .AddInterceptors(interceptores)
            .Options);

    private ServicioExportacionTareoHistorico Servicio(
        MarcacionDbContext? contexto = null, IProveedorAlcancePlantas? alcance = null) =>
        new(contexto ?? _contexto, alcance ?? new AlcanceSinRestriccion(), _exportador);

    // ───────────── datos ─────────────

    private sealed record Escenario(Trabajador Marca, Trabajador SinMarcas, Trabajador Ausente);

    /// <summary>
    /// Tres trabajadores de la planta: uno con jornadas (documento con cero a la izquierda), uno que nunca marcó y
    /// uno con descanso médico y vacaciones justificados. Más los anexos de la hoja de solicitudes.
    /// </summary>
    private async Task<Escenario> PrepararAsync()
    {
        var marca = await TrabajadorAsync(DocumentoConCero);
        var sinMarcas = await TrabajadorAsync();
        var ausente = await TrabajadorAsync();

        await MarcarAsync(marca.Id, H(4, 7, 0), H(4, 19, 0), H(9, 7, 0), H(9, 17, 30));

        var dm = await TipoAusenciaAsync("DM");
        var vac = await TipoAusenciaAsync("VAC");
        var lcg = await TipoAusenciaAsync("LCG");

        _contexto.Justificaciones.AddRange(
            Justificar(ausente.Id, D(11, 11), dm, "Descanso médico"),
            Justificar(ausente.Id, D(11, 12), vac, "Vacaciones"));

        _contexto.SolicitudesAusencia.AddRange(
            new SolicitudAusencia
            {
                TrabajadorId = ausente.Id, TipoAusenciaId = dm, FechaInicio = D(11, 10), FechaFin = D(11, 14),
                Estado = EstadoSolicitud.Aprobada, Contingencia = Contingencia.EnfermedadComun,
                Diagnostico = DiagnosticoConfidencial, CentroAtencion = CentroAtencion.Essalud,
                Sustento = "Certificado"
            },
            new SolicitudAusencia
            {
                TrabajadorId = ausente.Id, TipoAusenciaId = vac, FechaInicio = D(11, 25), FechaFin = new DateOnly(2026, 12, 4),
                Estado = EstadoSolicitud.Aprobada, Sustento = "Vacaciones programadas"
            },
            new SolicitudAusencia
            {
                TrabajadorId = marca.Id, TipoAusenciaId = lcg, FechaInicio = D(11, 18), FechaFin = D(11, 19),
                Estado = EstadoSolicitud.Aprobada, Sustento = "Fallecimiento de un familiar"
            });
        await _contexto.SaveChangesAsync();

        await RecalcularAsync();
        return new Escenario(marca, sinMarcas, ausente);
    }

    private Justificacion Justificar(long trabajadorId, DateOnly fecha, long tipoAusencia, string motivo) => new()
    {
        TrabajadorId = trabajadorId, PeriodoId = _noviembre, Fecha = fecha, Origen = OrigenJustificacion.Manual,
        TipoAusenciaId = tipoAusencia, Tipo = TipoJustificacion.Ausencia, Motivo = motivo,
        RegistradoPorUsuario = "test", RegistradoEn = new DateTime(2026, 12, 1, 10, 0, 0)
    };

    private async Task<long> TipoAusenciaAsync(string codigo) =>
        await _contexto.TiposAusencia.Where(t => t.Codigo == codigo).Select(t => t.Id).SingleAsync();

    private async Task<Trabajador> TrabajadorAsync(string? documento = null)
    {
        documento ??= (++_documento).ToString(CultureInfo.InvariantCulture);
        var t = new Trabajador
        {
            TipoDocumentoId = 1, NumeroDocumento = documento, ApellidoPaterno = "EXPORTACION",
            ApellidoMaterno = $"B4-{documento}", Nombres = "PRUEBA", Sexo = Sexo.Masculino, EmpresaId = 2,
            TipoPlanilla = TipoPlanilla.Obrero, PlantaId = PlantaP01, PuestoId = 1, FechaIngreso = IngresoBase
        };
        t.AsignacionesTurno.Add(new AsignacionTurno { TurnoId = _diu, FechaInicio = new DateOnly(2026, 7, 1) });
        t.AbrirVinculo("test");
        _contexto.Trabajadores.Add(t);
        await _contexto.SaveChangesAsync();

        _contexto.AsignacionesMarcador.Add(new AsignacionMarcador
        {
            TrabajadorId = t.Id, EquipoId = _equipo,
            IdMarcador = (++_marcador).ToString(CultureInfo.InvariantCulture), FechaInicio = IngresoBase
        });
        await _contexto.SaveChangesAsync();
        return t;
    }

    private async Task MarcarAsync(long trabajadorId, params DateTime[] momentos)
    {
        var carga = new ImportacionMarcador
        {
            NombreArchivo = "b4.txt", EquipoId = _equipo,
            HashContenido = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            FechaCarga = new DateTime(2026, 12, 20, 9, 0, 0), CargadoPorUsuario = "test",
            FilasLeidas = momentos.Length, FilasInsertadas = momentos.Length
        };
        _contexto.Importaciones.Add(carga);
        await _contexto.SaveChangesAsync();

        var numero = await _contexto.AsignacionesMarcador
            .Where(a => a.TrabajadorId == trabajadorId).Select(a => a.IdMarcador).FirstAsync();
        foreach (var momento in momentos)
        {
            _contexto.MarcacionesCrudas.Add(new MarcacionCruda
            {
                EquipoId = _equipo, IdMarcador = numero, FechaHora = momento, ImportacionId = carga.Id
            });
        }

        await _contexto.SaveChangesAsync();
    }

    private Task<ResultadoRecalculo> RecalcularAsync() =>
        _calculo.RecalcularPeriodoAsync(_noviembre, "test", CancellationToken.None);

    private Task<VersionTareoResumen> GenerarAsync(string motivo = "Primera versión") =>
        _versiones.GenerarVersionAsync(
            new GenerarVersionTareoRequest { PlantaId = PlantaP01, PeriodoId = _noviembre, Motivo = motivo }, "coordinador");

    private static DateOnly D(int mes, int dia) => new(2026, mes, dia);

    private static DateTime H(int dia, int hora, int minuto) => new(2026, 11, dia, hora, minuto, 0);

    private async Task<VersionTareo> LeerAsync(long id) =>
        await _contexto.VersionesTareo.AsNoTracking()
            .Include(v => v.Trabajadores).Include(v => v.Dias).Include(v => v.Anexos)
            .AsSplitQuery()
            .SingleAsync(v => v.Id == id);

    private static XLWorkbook Abrir(byte[] contenido) => new(new MemoryStream(contenido));

    /// <summary>
    /// Todas las celdas con valor, por hoja y dirección, con su tipo. Excluye de la hoja de trazabilidad las filas de
    /// «Generado el/por», que cambian en cada exportación a propósito.
    /// </summary>
    private static Dictionary<string, string> Celdas(byte[] contenido)
    {
        using var libro = Abrir(contenido);
        var resultado = new Dictionary<string, string>();

        foreach (var hoja in libro.Worksheets)
        {
            var excluidas = new HashSet<int>();
            if (hoja.Name == "Trazabilidad")
            {
                foreach (var celda in hoja.Column(1).CellsUsed())
                {
                    if (celda.GetString().StartsWith("Generado", StringComparison.Ordinal))
                    {
                        excluidas.Add(celda.Address.RowNumber);
                    }
                }
            }

            foreach (var celda in hoja.CellsUsed())
            {
                if (excluidas.Contains(celda.Address.RowNumber) || celda.IsEmpty())
                {
                    continue;
                }

                resultado[$"{hoja.Name}!{celda.Address}"] = $"{celda.DataType}|{celda.Value}";
            }
        }

        return resultado;
    }

    // ═════════════════ el libro de v1 ═════════════════

    [Fact]
    public async Task Exporta_v1_con_las_cuatro_hojas_mas_trazabilidad_y_las_cifras_de_lo_congelado()
    {
        var e = await PrepararAsync();
        var v1 = await GenerarAsync();
        var version = await LeerAsync(v1.Id);

        var archivo = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");

        archivo.NombreArchivo.ShouldBe("tareo_PLANTA_1_2026-11_v1.xlsx");
        archivo.Version.Id.ShouldBe(v1.Id);

        using var libro = Abrir(archivo.Contenido);
        libro.Worksheets.Select(h => h.Name).ToArray()
            .ShouldBe(["Tareo", "Descanso Medico", "Vacaciones-Licencias", "Trazabilidad"]);

        var hoja = libro.Worksheet("Tareo");

        // Títulos del archivo de referencia, en su posición.
        hoja.Cell("A1").GetString().ShouldBe(version.RazonSocial);
        hoja.Cell("A2").GetString().ShouldBe("TAREO MENSUAL (OPERARIOS)");
        hoja.Cell("A3").GetString().ShouldBe("MES: NOVIEMBRE (PERIODO DEL 01/11/2026 AL 30/11/2026)");

        string Titulo(string direccion) => hoja.Cell(direccion).GetString();
        Titulo("A4").ShouldBe("N°");
        Titulo("B4").ShouldBe("DNI");
        Titulo("C4").ShouldBe("NOMBRE");
        Titulo("F4").ShouldBe("CENTRO DE COSTO");
        Titulo("G4").ShouldBe("DESCRIP. CECO");
        Titulo("K4").ShouldBe("OBS");
        Titulo("L6").ShouldBe("FALTAS");
        Titulo("O6").ShouldBe("TOTAL FALTAS");
        Titulo("M6").ShouldBe("SUSPENSION");
        Titulo("P6").ShouldBe("DM");
        Titulo("X6").ShouldBe("TARDANZA");
        Titulo("AD6").ShouldBe("HRS NORMALES");
        hoja.Cell("AE6").GetValue<decimal>().ShouldBe(0.25m);
        hoja.Cell("AF6").GetValue<decimal>().ShouldBe(0.35m);
        hoja.Cell("AG6").GetValue<decimal>().ShouldBe(1m);
        hoja.Cell("AE6").Style.NumberFormat.Format.ShouldBe("0%");
        Titulo("AI6").ShouldBe("B.NOCT. (HORAS)");
        Titulo("AC4").ShouldBe("Dias Trabajados");
        Titulo("AH5").ShouldBe("MOVIL S/.");
        Titulo("BE6").ShouldBe("DESC. PAGO INDEBIDO");

        // Un trabajador por fila, en el orden del padrón congelado, también el que nunca marcó.
        var padron = version.Trabajadores.OrderBy(t => t.Orden).ToList();
        padron.Count.ShouldBe(3);

        for (var i = 0; i < padron.Count; i++)
        {
            var fila = 7 + i;
            var t = padron[i];
            var suyos = version.Dias.Where(d => d.TrabajadorId == t.TrabajadorId).ToList();

            hoja.Cell(fila, 1).GetValue<int>().ShouldBe(t.Orden);
            hoja.Cell(fila, 3).GetString().ShouldBe(t.ApellidosYNombres);
            hoja.Cell(fila, 4).GetString().ShouldBe(t.Planta);
            hoja.Cell(fila, 12).GetValue<int>().ShouldBe(suyos.Count(d => d.Estado == EstadoTareo.Falta));
            hoja.Cell(fila, 14).GetValue<int>().ShouldBe(suyos.Count(d => d.Estado == EstadoTareo.AusenciaJustificada));
            hoja.Cell(fila, 15).GetValue<int>().ShouldBe(
                suyos.Count(d => d.Estado is EstadoTareo.Falta or EstadoTareo.AusenciaJustificada));
            hoja.Cell(fila, 13).IsEmpty().ShouldBeTrue("SUSPENSION: sin dato, no cero");
            hoja.Cell(fila, 16).GetValue<int>().ShouldBe(suyos.Count(d => d.CodigoAusencia == "DM"));
            hoja.Cell(fila, 17).GetValue<int>().ShouldBe(suyos.Count(d => d.CodigoAusencia == "VAC"));

            HorasEsperadas(hoja.Cell(fila, 30), suyos.Where(d => d.TipoDiaNoLaborable == TipoDiaNoLaborable.Ninguno).Sum(d => d.MinutosOrdinarios));
            HorasEsperadas(hoja.Cell(fila, 31), suyos.Where(d => d.TipoDiaNoLaborable == TipoDiaNoLaborable.Ninguno).Sum(d => d.MinutosExtra25));
            HorasEsperadas(hoja.Cell(fila, 32), suyos.Where(d => d.TipoDiaNoLaborable == TipoDiaNoLaborable.Ninguno).Sum(d => d.MinutosExtra35));
            HorasEsperadas(hoja.Cell(fila, 35), suyos.Sum(d => d.MinutosNocturnos));
            HorasEsperadas(hoja.Cell(fila, 24), suyos.Sum(d => d.MinutosTardanza));
        }

        // El trabajador con jornadas: documento como TEXTO con su cero, y las horas de las dos jornadas.
        var filaMarca = 7 + padron.FindIndex(t => t.TrabajadorId == e.Marca.Id);
        var dni = hoja.Cell(filaMarca, 2);
        dni.DataType.ShouldBe(XLDataType.Text);
        dni.GetString().ShouldBe(DocumentoConCero);
        hoja.Cell(filaMarca, 29).GetValue<int>().ShouldBe(2);

        // Fechas como fechas de Excel.
        var ingreso = hoja.Cell(filaMarca, 9);
        ingreso.DataType.ShouldBe(XLDataType.DateTime);
        ingreso.GetDateTime().ShouldBe(IngresoBase.ToDateTime(TimeOnly.MinValue));

        // El que nunca marcó consta con ceros de horas y todas sus faltas.
        var filaSin = 7 + padron.FindIndex(t => t.TrabajadorId == e.SinMarcas.Id);
        hoja.Cell(filaSin, 30).GetValue<decimal>().ShouldBe(0m);
        hoja.Cell(filaSin, 12).GetValue<int>().ShouldBeGreaterThan(0);
        hoja.Cell(filaSin, 29).GetValue<int>().ShouldBe(0);

        // Fila TOTAL: suma de días y de MINUTOS convertida una vez.
        var total = 7 + padron.Count;
        hoja.Cell(total, 1).GetString().ShouldBe("TOTAL");
        hoja.Cell(total, 12).GetValue<int>().ShouldBe(Enumerable.Range(7, 3).Sum(f => hoja.Cell(f, 12).GetValue<int>()));
        hoja.Cell(total, 29).GetValue<int>().ShouldBe(2);
        HorasEsperadas(
            hoja.Cell(total, 30),
            version.Dias.Where(d => d.TipoDiaNoLaborable == TipoDiaNoLaborable.Ninguno).Sum(d => d.MinutosOrdinarios));

        hoja.Cell(filaMarca, 34).GetValue<decimal>().ShouldBe(
            version.Trabajadores.Single(t => t.TrabajadorId == e.Marca.Id).MontoMovilidad!.Value);
        hoja.Cell(total, 34).GetValue<decimal>().ShouldBe(version.MontoMovilidadTotal!.Value);
        HorasEsperadas(
            hoja.Cell(total, 31),
            version.Dias.Where(d => d.TipoDiaNoLaborable == TipoDiaNoLaborable.Ninguno).Sum(d => d.MinutosExtra25));

        // Sin importes: ninguna celda de movilidad, reintegros ni descuentos, ni siquiera en el total.
        for (var fila = 7; fila <= total; fila++)
        {
            foreach (var columna in ColumnasNoCongeladas)
            {
                hoja.Cell(fila, columna).IsEmpty().ShouldBeTrue($"fila {fila}, columna {columna}");
            }
        }

        // Trazabilidad: lo de la versión y la integridad verificada.
        var trazabilidad = libro.Worksheet("Trazabilidad");
        var textos = trazabilidad.CellsUsed().Select(c => c.GetString()).ToList();
        textos.ShouldContain(version.HuellaContenido);
        textos.ShouldContain(version.HuellaSnapshot);
        textos.ShouldContain("coordinador");
        textos.ShouldContain(c => c.StartsWith("VERIFICADA", StringComparison.Ordinal));
    }

    private static void HorasEsperadas(IXLCell celda, int minutos)
    {
        celda.DataType.ShouldBe(XLDataType.Number);
        celda.GetValue<decimal>().ShouldBe(Math.Round(minutos / 60m, 2));
    }

    // ═════════════════ anexos ═════════════════

    [Fact]
    public async Task Los_anexos_salen_con_dias_del_periodo_sin_diagnostico_ni_sustento_y_sin_importes()
    {
        var e = await PrepararAsync();
        var v1 = await GenerarAsync();

        var archivo = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");
        using var libro = Abrir(archivo.Contenido);

        // VACACIONES: del 25/11 al 04/12 son 10 días; 6 caen en noviembre y 4 en diciembre.
        var vacaciones = libro.Worksheet("Vacaciones-Licencias");
        vacaciones.Cell("A1").GetString().ShouldBe("VACACIONES");
        vacaciones.Cell("B2").GetString().ShouldBe("DNI");
        vacaciones.Cell("E2").GetString().ShouldBe("FEC_INICIO");
        vacaciones.Cell("D2").GetString().ShouldBe("DIAS");
        vacaciones.Cell("G2").GetString().ShouldBe("DIAS EN EL PERIODO (01/11–30/11)");
        vacaciones.Cell("H2").GetString().ShouldBe("DIAS FUERA DEL PERIODO");
        vacaciones.Cell("B3").GetString().ShouldBe(e.Ausente.NumeroDocumento);
        vacaciones.Cell("E3").DataType.ShouldBe(XLDataType.DateTime);
        vacaciones.Cell("E3").GetDateTime().ShouldBe(new DateTime(2026, 11, 25));
        vacaciones.Cell("F3").GetDateTime().ShouldBe(new DateTime(2026, 12, 4));
        vacaciones.Cell("D3").GetValue<int>().ShouldBe(10);
        vacaciones.Cell("G3").GetValue<int>().ShouldBe(6);
        vacaciones.Cell("H3").GetValue<int>().ShouldBe(4);

        // DESCANSO MEDICO: contingencia y centro, nunca diagnóstico.
        var descanso = libro.Worksheet("Descanso Medico");
        string[] titulos = [.. Enumerable.Range(1, 12).Select(c => descanso.Cell(4, c).GetString())];
        titulos.ShouldBe(
        [
            "MES", "RAZÓN SOCIAL", "EMPRESA", "DNI / CE", "APELLIDOS Y NOMBRES", "FECHA INICIO",
            "FECHA FIN", "DIAS EN EL MES", "CONTINGENCIA", "DIAGNÓSTICO", "CENTRO DE ATENCIÓN", "OBSERVACION"
        ]);
        descanso.Cell("D5").GetString().ShouldBe(e.Ausente.NumeroDocumento);
        descanso.Cell("F5").GetDateTime().ShouldBe(new DateTime(2026, 11, 10));
        descanso.Cell("G5").GetDateTime().ShouldBe(new DateTime(2026, 11, 14));
        descanso.Cell("H5").GetValue<int>().ShouldBe(5);
        descanso.Cell("I5").GetString().ShouldBe("ENFERMEDAD COMUN");
        descanso.Cell("J5").IsEmpty().ShouldBeTrue("el diagnóstico no forma parte del snapshot");
        descanso.Cell("K5").GetString().ShouldBe("ESSALUD");
        descanso.Cell("L5").GetString().ShouldBe("DESCANSO MEDICO");

        // LICENCIA: comparte la hoja estándar con vacaciones; el sustento libre no viaja.
        vacaciones.Cell("A5").GetString().ShouldBe("LICENCIAS");
        vacaciones.Cell("B6").GetString().ShouldBe("DNI / CE");
        vacaciones.Cell("B7").GetString().ShouldBe(DocumentoConCero);
        vacaciones.Cell("B7").DataType.ShouldBe(XLDataType.Text);
        vacaciones.Cell("D7").GetDateTime().ShouldBe(new DateTime(2026, 11, 18));
        vacaciones.Cell("E7").GetDateTime().ShouldBe(new DateTime(2026, 11, 19));
        vacaciones.Cell("F7").GetValue<int>().ShouldBe(2);
        vacaciones.Cell("G7").GetString().ShouldBe("LICENCIA CON GOCE");
        vacaciones.Cell("H7").IsEmpty().ShouldBeTrue("el diagnóstico no forma parte del snapshot");

        // Ninguna celda de todo el libro lleva diagnóstico, sustento ni la palabra «diagnóstico» como columna.
        var todo = Celdas(archivo.Contenido).Values.ToList();
        todo.ShouldNotContain(v => v.Contains("CONFIDENCIAL", StringComparison.OrdinalIgnoreCase));
        todo.ShouldNotContain(v => v.Contains("Fallecimiento", StringComparison.OrdinalIgnoreCase));
        // El formato estándar conserva las columnas de diagnóstico, pero sus celdas históricas quedan vacías.
    }

    // ═════════════════ inmutabilidad de lo exportado ═════════════════

    [Fact]
    public async Task El_excel_de_v1_conserva_sus_celdas_aunque_los_datos_vivos_cambien_y_se_genere_v2()
    {
        var e = await PrepararAsync();
        var v1 = await GenerarAsync();

        var antes = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");
        var celdasAntes = Celdas(antes.Contenido);

        // Cambian los datos vivos: nombre, área, planta y turno, más una jornada nueva que da la v2.
        var trabajador = await _contexto.Trabajadores.SingleAsync(t => t.Id == e.Marca.Id);
        trabajador.ApellidoPaterno = "CAMBIADO-DESPUES";
        (await _contexto.Plantas.SingleAsync(p => p.Id == PlantaP01)).Nombre = "PLANTA RENOMBRADA";
        (await _contexto.Turnos.SingleAsync(t => t.Id == _diu)).MinutosTolerancia += 7;
        await _contexto.SaveChangesAsync();

        await MarcarAsync(e.Marca.Id, H(11, 7, 0), H(11, 19, 0));
        await RecalcularAsync();
        var v2 = await GenerarAsync("Se cargó una jornada que faltaba");
        v2.Numero.ShouldBe(2);

        var despues = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");
        Celdas(despues.Contenido).ShouldBe(celdasAntes);

        // v2 sí refleja lo nuevo, en su propio archivo.
        var archivoV2 = await Servicio().ExportarVersionAsync(v2.Id, "coordinador");
        archivoV2.NombreArchivo.ShouldBe("tareo_RENOMBRADA_2026-11_v2.xlsx");
        var celdasV2 = Celdas(archivoV2.Contenido);
        celdasV2.ShouldNotBe(celdasAntes);

        using var libro1 = Abrir(despues.Contenido);
        using var libro2 = Abrir(archivoV2.Contenido);
        var h1 = libro1.Worksheets.First();
        var h2 = libro2.Worksheets.First();
        var fila = 7 + (await LeerAsync(v1.Id)).Trabajadores.First(t => t.TrabajadorId == e.Marca.Id).Orden - 1;
        h1.Cell(fila, 29).GetValue<int>().ShouldBe(2);
        h2.Cell(fila, 29).GetValue<int>().ShouldBe(3);
        h1.Cell(fila, 3).GetString().ShouldNotContain("CAMBIADO-DESPUES");
        h2.Cell(fila, 3).GetString().ShouldContain("CAMBIADO-DESPUES");
    }

    [Fact]
    public async Task La_exportacion_solo_lee_las_tablas_de_la_version_y_no_modifica_nada()
    {
        await PrepararAsync();
        var v1 = await GenerarAsync();

        var captura = new CapturaDeComandos();
        await using var contextoCapturado = NuevoContexto(captura);

        var tablasAntes = await ConteosAsync();
        var archivo = await Servicio(contextoCapturado).ExportarVersionAsync(v1.Id, "coordinador");
        archivo.Contenido.Length.ShouldBeGreaterThan(0);

        captura.Sentencias.ShouldNotBeEmpty();
        var tablas = captura.Sentencias
            .SelectMany(s => Regex.Matches(s, @"(?:FROM|JOIN)\s+""(\w+)""", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value))
            .Distinct()
            .ToList();

        tablas.ShouldNotBeEmpty();
        tablas.ShouldAllBe(t => t.StartsWith("version_tareo", StringComparison.Ordinal), string.Join(",", tablas));
        captura.Sentencias.ShouldAllBe(s => !Regex.IsMatch(s, @"\b(INSERT|UPDATE|DELETE)\b", RegexOptions.IgnoreCase));

        (await ConteosAsync()).ShouldBe(tablasAntes);
    }

    private async Task<string> ConteosAsync()
    {
        var conexion = _contexto.Database.GetDbConnection();
        if (conexion.State != System.Data.ConnectionState.Open)
        {
            await conexion.OpenAsync();
        }

        var resultado = new List<string>();
        foreach (var tabla in new[]
                 {
                     "version_tareo", "version_tareo_trabajador", "version_tareo_dia", "version_tareo_anexo",
                     "tareo_diario", "trabajador", "marcacion_cruda", "solicitud_ausencia"
                 })
        {
            await using var comando = conexion.CreateCommand();
            comando.CommandText = $"SELECT COUNT(*) FROM {tabla}";
            resultado.Add($"{tabla}={Convert.ToInt64(await comando.ExecuteScalarAsync(), CultureInfo.InvariantCulture)}");
        }

        return string.Join(";", resultado);
    }

    // ═════════════════ integridad, permisos y errores ═════════════════

    [Theory]
    [InlineData("UPDATE version_tareo_dia SET minutos_ordinarios = minutos_ordinarios + 60 WHERE rowid = (SELECT MIN(rowid) FROM version_tareo_dia WHERE minutos_ordinarios > 0)")]
    [InlineData("UPDATE version_tareo_trabajador SET area = 'ADULTERADA' WHERE orden = 1")]
    [InlineData("UPDATE version_tareo_anexo SET contingencia = 'ADULTERADA' WHERE tipo = 'DescansoMedico'")]
    [InlineData("UPDATE version_tareo SET razon_social = 'ADULTERADA'")]
    public async Task No_exporta_una_version_cuya_integridad_no_se_verifica(string alteracion)
    {
        await PrepararAsync();
        var v1 = await GenerarAsync();

        // La base de pruebas se creó con EnsureCreated, sin los triggers de la migración: la alteración llega.
        var afectadas = await _contexto.Database.ExecuteSqlRawAsync(alteracion);
        afectadas.ShouldBeGreaterThan(0);
        _contexto.ChangeTracker.Clear();

        var error = await Should.ThrowAsync<ReglaNegocioException>(
            () => Servicio().ExportarVersionAsync(v1.Id, "coordinador"));
        error.Message.ShouldContain("integridad");
    }

    [Fact]
    public async Task Exige_acceso_a_la_planta_usuario_y_una_version_existente()
    {
        await PrepararAsync();
        var v1 = await GenerarAsync();

        var sinAcceso = await Should.ThrowAsync<ReglaNegocioException>(
            () => Servicio(alcance: new AlcanceDePlantas(OtraPlanta)).ExportarVersionAsync(v1.Id, "alguien"));
        sinAcceso.Message.ShouldContain("acceso");

        (await Servicio(alcance: new AlcanceDePlantas(PlantaP01)).ExportarVersionAsync(v1.Id, "alguien"))
            .Contenido.Length.ShouldBeGreaterThan(0);

        await Should.ThrowAsync<ReglaNegocioException>(() => Servicio().ExportarVersionAsync(v1.Id, "  "));
        await Should.ThrowAsync<RecursoNoEncontradoException>(() => Servicio().ExportarVersionAsync(9999, "coordinador"));
    }

    // ═════════════════ el libro ordinario no cambia ═════════════════

    [Fact]
    public async Task Las_cifras_de_la_version_coinciden_con_el_tareo_final_ordinario_del_mismo_momento()
    {
        await PrepararAsync();
        var v1 = await GenerarAsync();
        var version = await LeerAsync(v1.Id);

        var historico = ConstructorTareoFinalHistorico.Construir(version);
        var ordinario = await new ServicioReportes(_contexto, new AlcanceSinRestriccion()).TareoFinalAsync(
            new FiltroReporte { Alcance = AlcanceReporte.Periodo, PeriodoId = _noviembre, PlantaId = PlantaP01 });

        historico.Tareo.Count.ShouldBe(ordinario.Tareo.Count);
        historico.Tareo.Count.ShouldBe(3);

        foreach (var h in historico.Tareo)
        {
            var o = ordinario.Tareo.Single(f => f.Dni == h.Dni);
            h.ApellidosYNombres.ShouldBe(o.ApellidosYNombres);
            h.Numero.ShouldBe(o.Numero);
            h.Planta.ShouldBe(o.Planta);
            h.Centro.ShouldBe(o.Centro);
            h.CentroCosto.ShouldBe(o.CentroCosto);
            h.Area.ShouldBe(o.Area);
            h.FechaIngreso.ShouldBe(o.FechaIngreso);
            h.Observacion.ShouldBe(o.Observacion);
            h.DiasFalta.ShouldBe(o.DiasFalta);
            h.DiasFaltaJustificada.ShouldBe(o.DiasFaltaJustificada);
            h.DiasDescansoMedico.ShouldBe(o.DiasDescansoMedico);
            h.DiasVacaciones.ShouldBe(o.DiasVacaciones);
            h.MinutosTardanza.ShouldBe(o.MinutosTardanza);
            h.MinutosOrdinarios.ShouldBe(o.MinutosOrdinarios);
            h.MinutosExtra25.ShouldBe(o.MinutosExtra25);
            h.MinutosExtra35.ShouldBe(o.MinutosExtra35);
            h.MinutosNoLaborable.ShouldBe(o.MinutosNoLaborable);
            h.MinutosNocturnos.ShouldBe(o.MinutosNocturnos);
            h.MinutosExtra25Nocturnos.ShouldBe(o.MinutosExtra25Nocturnos);
            h.MinutosExtra35Nocturnos.ShouldBe(o.MinutosExtra35Nocturnos);
            h.MinutosNoLaborableNocturnos.ShouldBe(o.MinutosNoLaborableNocturnos);

            // El histórico reproduce movilidad congelada y no calcula los demás importes.
            h.MontoMovilidad.ShouldBe(o.MontoMovilidad);
            h.MontoAsignacionFamiliar.ShouldBe(0m);
            h.ReintegroAfecto.ShouldBe(0m);
        }

        // Los anexos: mismas filas que el libro ordinario, sin diagnóstico.
        historico.Vacaciones.Select(v => (v.Dni, v.Dias, v.DiasMesPeriodo, v.DiasMesSiguiente))
            .ShouldBe(ordinario.Vacaciones.Select(v => (v.Dni, v.Dias, v.DiasMesPeriodo, v.DiasMesSiguiente)));
        historico.DescansosMedicos.Select(d => (d.Dni, d.FechaInicio, d.FechaFin, d.DiasEnElMes, d.Contingencia, d.CentroAtencion))
            .ShouldBe(ordinario.DescansosMedicos.Select(d => (d.Dni, d.FechaInicio, d.FechaFin, d.DiasEnElMes, d.Contingencia, d.CentroAtencion)));
        ordinario.DescansosMedicos.ShouldAllBe(d => d.Diagnostico == DiagnosticoConfidencial);
        historico.DescansosMedicos.ShouldAllBe(d => d.Diagnostico == null);
    }

    [Fact]
    public async Task La_exportacion_ordinaria_sigue_con_sus_tres_hojas_y_la_trazabilidad()
    {
        await PrepararAsync();
        var filtro = new FiltroReporte { Alcance = AlcanceReporte.Periodo, PeriodoId = _noviembre, PlantaId = PlantaP01 };
        var reportes = new ServicioReportes(_contexto, new AlcanceSinRestriccion());

        var libro = _exportador.ExportarTareoFinal(
            await reportes.ObtenerMetadatosAsync(filtro, "prueba"), await reportes.TareoFinalAsync(filtro));

        using var xl = Abrir(libro);
        xl.Worksheets.Select(h => h.Name).ToArray()
            .ShouldBe(["Tareo", "Descanso Medico", "Vacaciones-Licencias", "Trazabilidad"]);
    }

    // ═════════════════ validación final: días trabajados, observaciones y presentación ═════════════════

    [Fact]
    public async Task Las_jornadas_acreditadas_por_regularizacion_autorizada_cuentan_como_dias_trabajados()
    {
        await PrepararAsync();

        // Un día con dos marcas, otro con solo la salida (entrada regularizada) y otro sin marcas (las dos regularizadas).
        var t = await TrabajadorAsync();
        await MarcarAsync(t.Id, H(4, 7, 0), H(4, 19, 0), H(10, 19, 0));
        _contexto.Justificaciones.AddRange(
            Regularizar(t.Id, D(11, 10), entrada: H(10, 7, 0)),
            Regularizar(t.Id, D(11, 11), entrada: H(11, 7, 0), salida: H(11, 19, 0)));

        // Una regularización pedida pero no autorizada no acredita nada: el 12/11 sigue siendo falta.
        var pedida = Regularizar(t.Id, D(11, 12), entrada: H(12, 7, 0), salida: H(12, 19, 0));
        pedida.Estado = EstadoJustificacion.Solicitada;
        _contexto.Justificaciones.Add(pedida);
        await _contexto.SaveChangesAsync();
        await RecalcularAsync();

        var v1 = await GenerarAsync();
        var version = await LeerAsync(v1.Id);

        // El dato congelado: las horas están acreditadas aunque la entrada o ambas marcas del aparato sean nulas.
        var dias = version.Dias.Where(d => d.TrabajadorId == t.Id).ToDictionary(d => d.Fecha);
        dias[D(11, 10)].EntradaReal.ShouldBeNull();
        dias[D(11, 10)].MinutosTrabajados.ShouldBeGreaterThan(0);
        dias[D(11, 11)].EntradaReal.ShouldBeNull();
        dias[D(11, 11)].SalidaReal.ShouldBeNull();
        dias[D(11, 11)].MinutosTrabajados.ShouldBeGreaterThan(0);
        dias[D(11, 12)].Estado.ShouldBe(EstadoTareo.Falta);

        var archivo = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");
        using var libro = Abrir(archivo.Contenido);
        var hoja = libro.Worksheets.First();
        var fila = 7 + version.Trabajadores.Single(x => x.TrabajadorId == t.Id).Orden - 1;

        hoja.Cell(fila, 29).GetValue<int>().ShouldBe(3, "4/11 con dos marcas + 10/11 y 11/11 regularizados");

        // Coherencia: si hay horas acreditadas en un día, ese día se cuenta; si no, no.
        var conHoras = dias.Values.Count(d => d.Estado is EstadoTareo.Puntual or EstadoTareo.Tardanza && d.MinutosTrabajados > 0);
        hoja.Cell(fila, 29).GetValue<int>().ShouldBe(conHoras);

        // Las ausencias justificadas llevan minutos pero no son días trabajados.
        var ausente = version.Trabajadores.Single(x => version.Dias.Any(d => d.TrabajadorId == x.TrabajadorId && d.CodigoAusencia == "DM"));
        hoja.Cell(7 + ausente.Orden - 1, 29).GetValue<int>().ShouldBe(
            version.Dias.Count(d => d.TrabajadorId == ausente.TrabajadorId && d.Estado is EstadoTareo.Puntual or EstadoTareo.Tardanza && d.MinutosTrabajados > 0));
    }

    private Justificacion Regularizar(long trabajadorId, DateOnly fecha, DateTime? entrada = null, DateTime? salida = null) => new()
    {
        TrabajadorId = trabajadorId, PeriodoId = _noviembre, Fecha = fecha, Origen = OrigenJustificacion.Manual,
        Tipo = TipoJustificacion.MarcacionRegularizada, EntradaRegularizada = entrada, SalidaRegularizada = salida,
        Motivo = "Verificado por el supervisor", RegistradoPorUsuario = "admin", RegistradoEn = new DateTime(2026, 12, 1, 10, 0, 0)
    };

    [Fact]
    public async Task La_observacion_del_trabajador_muestra_el_cese_y_nada_de_los_textos_de_los_dias()
    {
        var e = await PrepararAsync();

        // Un cese dentro del periodo y una regularización con un motivo que no debe viajar al libro.
        var cesado = await TrabajadorAsync();
        cesado.DarDeBaja(D(11, 20), MotivoCese.RenunciaVoluntaria, "observacion interna del cese", "admin");
        await _contexto.SaveChangesAsync();
        await RecalcularAsync();

        var v1 = await GenerarAsync();
        var version = await LeerAsync(v1.Id);
        var archivo = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");
        using var libro = Abrir(archivo.Contenido);
        var hoja = libro.Worksheets.First();

        var filaCesado = 7 + version.Trabajadores.Single(x => x.TrabajadorId == cesado.Id).Orden - 1;
        hoja.Cell(filaCesado, 11).GetString().ShouldBe("CESE");
        hoja.Cell(filaCesado, 10).DataType.ShouldBe(XLDataType.DateTime);
        hoja.Cell(filaCesado, 10).GetDateTime().ShouldBe(new DateTime(2026, 11, 20));

        // Quien sigue vigente no tiene observación: la celda queda vacía, sin cadena de largo cero.
        var filaVigente = 7 + version.Trabajadores.Single(x => x.TrabajadorId == e.Marca.Id).Orden - 1;
        hoja.Cell(filaVigente, 11).IsEmpty().ShouldBeTrue();
        hoja.Cell(filaVigente, 10).IsEmpty().ShouldBeTrue();

        // Las observaciones de cada día (qué marcas hubo, por qué se regularizó) están congeladas pero no se exportan.
        version.Dias.ShouldContain(d => !string.IsNullOrEmpty(d.Observacion));
        Celdas(archivo.Contenido).Values.ShouldNotContain(v => v.Contains("efectivos", StringComparison.OrdinalIgnoreCase));
        Celdas(archivo.Contenido).Values.ShouldNotContain(v => v.Contains("observacion interna", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Ninguna_celda_de_texto_de_largo_cero_y_las_columnas_son_legibles()
    {
        await PrepararAsync();
        var v1 = await GenerarAsync();
        var archivo = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");
        using var libro = Abrir(archivo.Contenido);

        foreach (var hoja in libro.Worksheets)
        {
            foreach (var celda in hoja.CellsUsed())
            {
                (celda.DataType == XLDataType.Text && celda.GetString().Length == 0)
                    .ShouldBeFalse($"{hoja.Name}!{celda.Address}: texto vacío en lugar de celda vacía");
            }
        }

        // Nombres y documentos no quedan recortados por un ancho de columna por omisión.
        var principal = libro.Worksheets.First();
        principal.Column(2).Width.ShouldBeGreaterThanOrEqualTo(8.5);
        principal.Column(3).Width.ShouldBeGreaterThanOrEqualTo(35);
        principal.Column(7).Width.ShouldBeGreaterThanOrEqualTo(26);
        libro.Worksheet("Descanso Medico").Column(5).Width.ShouldBeGreaterThanOrEqualTo(30);
        libro.Worksheet("Vacaciones-Licencias").Column(3).Width.ShouldBeGreaterThanOrEqualTo(30);

        // Títulos y las tres primeras columnas quedan fijos al desplazarse.
        principal.SheetView.SplitRow.ShouldBe(6);
        principal.SheetView.SplitColumn.ShouldBe(3);
    }

    private sealed class CapturaDeComandos : DbCommandInterceptor
    {
        public List<string> Sentencias { get; } = [];

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand comando, CommandEventData eventData, InterceptionResult<DbDataReader> resultado)
        {
            Sentencias.Add(comando.CommandText);
            return resultado;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand comando, CommandEventData eventData, InterceptionResult<DbDataReader> resultado,
            CancellationToken cancelacion = default)
        {
            Sentencias.Add(comando.CommandText);
            return ValueTask.FromResult(resultado);
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand comando, CommandEventData eventData, InterceptionResult<int> resultado)
        {
            Sentencias.Add(comando.CommandText);
            return resultado;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand comando, CommandEventData eventData, InterceptionResult<int> resultado,
            CancellationToken cancelacion = default)
        {
            Sentencias.Add(comando.CommandText);
            return ValueTask.FromResult(resultado);
        }
    }
}
