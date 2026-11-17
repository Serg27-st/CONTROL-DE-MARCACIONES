using ClosedXML.Excel;
using ControlMarcacion.Application.MarcacionesProvisionales.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.MarcacionesProvisionales;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.MarcacionesProvisionales;
using ControlMarcacion.Infrastructure.Persistencia;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.MarcacionesProvisionales;

/// <summary>
/// Fase 4 PMV: prueba integrada única consulta por planta → exportación XLSX.
///
/// El resto de niveles ya está cubierto:
/// <list type="bullet">
///   <item><c>ConsultaProvisionalPorPlantaTests</c> — servicio.</item>
///   <item><c>ExportadorMarcacionesProvisionalesTests</c> — exportador.</item>
///   <item><c>MarcacionesProvisionalesControllerTests</c> — controlador.</item>
/// </list>
/// Este test cierra el ciclo: SQLite real → DTO → bytes XLSX → hojas verificadas.
/// </summary>
public sealed class PmvIntegracionPlantaExcelTests : IDisposable
{
    private const long PlantaDetergentes = 1;
    private const long EmpresaConsulting = 1;
    private const long PuestoOperario = 1;
    private const long TipoDocumentoDni = 1;

    private static readonly DateOnly Dia1 = new(2026, 7, 15);
    private static readonly DateOnly Dia2 = new(2026, 7, 16);

    private readonly SqliteConnection _conexion;
    private readonly MarcacionDbContext _contexto;
    private readonly long _equipoAL;
    private readonly long _equipoMZ;
    private readonly long _importacionAL;
    private readonly long _importacionMZ;

    public PmvIntegracionPlantaExcelTests()
    {
        _conexion = new SqliteConnection("DataSource=:memory:");
        _conexion.Open();
        _contexto = new MarcacionDbContext(
            new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite(_conexion).Options);
        _contexto.Database.EnsureCreated();

        var al = new EquipoMarcador { Codigo = "DET-AL", Nombre = "Detergentes A-L", PlantaId = PlantaDetergentes, Activo = true };
        var mz = new EquipoMarcador { Codigo = "DET-MZ", Nombre = "Detergentes M-Z", PlantaId = PlantaDetergentes, Activo = true };
        _contexto.EquiposMarcador.AddRange(al, mz);
        _contexto.SaveChanges();
        _equipoAL = al.Id;
        _equipoMZ = mz.Id;

        _importacionAL = NuevaImportacion(_equipoAL);
        _importacionMZ = NuevaImportacion(_equipoMZ);
    }

    public void Dispose()
    {
        _contexto.Dispose();
        _conexion.Dispose();
    }

    [Fact]
    public async Task Consulta_por_planta_y_exportacion_XLSX_cumplen_el_contrato_integral()
    {
        // ─── Padrón ──────────────────────────────────────────────────────
        // Trabajador 1: con ID "14" en A-L, marcaciones el día 1 (jornada
        // completa) y SIN marcaciones el día 2.
        var tConId = await CrearTrabajadorAsync("DOC0001", "PRIMERO", "ANA",
            equipoId: _equipoAL, numero: "14", ingreso: new DateOnly(2020, 1, 1), cese: null);
        await MarcarAsync(_equipoAL, "14", Dia1, new TimeOnly(7, 0), _importacionAL);
        await MarcarAsync(_equipoAL, "14", Dia1, new TimeOnly(19, 0), _importacionAL);

        // Trabajador 2: con DNI pero sin asignación de marcador.
        var tSoloDni = await CrearTrabajadorAsync("DOC0002", "SEGUNDO", "LUIS",
            equipoId: null, numero: null, ingreso: new DateOnly(2020, 1, 1), cese: null);

        // Trabajador 3: con ID "14" en M-Z (mismo número, otro aparato).
        // Marca el día 1, pero una sola vez.
        var tOtroEquipo = await CrearTrabajadorAsync("DOC0003", "TERCERO", "ROSA",
            equipoId: _equipoMZ, numero: "14", ingreso: new DateOnly(2020, 1, 1), cese: null);
        await MarcarAsync(_equipoMZ, "14", Dia1, new TimeOnly(7, 0), _importacionMZ);

        // Marcación huérfana: número "99" en A-L, nadie lo tiene.
        await MarcarAsync(_equipoAL, "99", Dia1, new TimeOnly(8, 0), _importacionAL);

        // ─── Consulta por planta ─────────────────────────────────────────
        var servicio = new ServicioConsultaMarcacionProvisional(_contexto, new AlcanceSinRestriccion());
        var resultado = await servicio.ConsultarPorPlantaAsync(PlantaDetergentes, Dia1, Dia2);

        // Jornadas esperadas (TrabajadorId, Fecha, EquipoId, IdMarcador):
        //   T1 día 1: A-L "14" con 2 marcaciones.
        //   T1 día 2: A-L "14" sin marcaciones.
        //   T2 día 1: sin equipo, "" vacío, sin marcaciones.
        //   T2 día 2: sin equipo, "" vacío, sin marcaciones.
        //   T3 día 1: M-Z "14" con 1 marcación.
        //   T3 día 2: M-Z "14" sin marcaciones.
        //   Huérfano "99": TrabajadorId null, 1 marcación, día 1.
        resultado.Jornadas.Count.ShouldBe(7);
        resultado.Jornadas.Count(j => j.TrabajadorId == tConId).ShouldBe(2);
        resultado.Jornadas.Count(j => j.TrabajadorId == tSoloDni).ShouldBe(2);
        resultado.Jornadas.Count(j => j.TrabajadorId == tOtroEquipo).ShouldBe(2);
        resultado.Jornadas.Count(j => j.TrabajadorId is null).ShouldBe(1);

        // IDs iguales entre equipos distintos no se mezclan.
        var t1Dia1 = resultado.Jornadas.Single(j => j.TrabajadorId == tConId && j.Fecha == Dia1);
        var t3Dia1 = resultado.Jornadas.Single(j => j.TrabajadorId == tOtroEquipo && j.Fecha == Dia1);
        t1Dia1.IdMarcador.ShouldBe("14");
        t3Dia1.IdMarcador.ShouldBe("14");
        t1Dia1.EquipoId.ShouldNotBe(t3Dia1.EquipoId);

        // Trabajador con solo DNI: ID vacío, EquipoId 0.
        resultado.Jornadas
            .Where(j => j.TrabajadorId == tSoloDni)
            .ShouldAllBe(j => j.IdMarcador == string.Empty && j.EquipoId == 0 && j.NumeroDocumento == "DOC0002");

        // Huérfano conservado.
        var huerfano = resultado.Jornadas.Single(j => j.TrabajadorId is null);
        huerfano.IdMarcador.ShouldBe("99");
        huerfano.CantidadMarcaciones.ShouldBe(1);

        // ─── Exportación XLSX ────────────────────────────────────────────
        var exportador = new ExportadorMarcacionesProvisionales();
        var alcance = new AlcanceExportacionProvisional(
            ModalidadExportacionProvisional.Planta,
            "PLANTA DETERGENTES",
            null);
        var bytes = exportador.Exportar(resultado.Jornadas, alcance, Dia1, Dia2, "coordinador");

        using var libro = new XLWorkbook(new MemoryStream(bytes));

        // --- Hoja Marcaciones: 14 encabezados exactos, columna 14 = ID. ---
        var marc = libro.Worksheet("Marcaciones");
        string[] esperados = [
            "Fecha", "ID marcador", "DNI trabajador",
            "Apellido paterno", "Apellido materno", "Nombres",
            "Hora ingreso", "Hora salida",
            "Turno", "Unidad", "Área", "Centro de costo",
            "Observación", "ID"
        ];
        for (var i = 0; i < esperados.Length; i++)
        {
            marc.Cell(1, i + 1).GetString().ShouldBe(esperados[i]);
        }
        marc.Cell(1, 15).IsEmpty().ShouldBeTrue();

        // Columnas retiradas del Excel no deben aparecer en NINGUNA celda de encabezado.
        var encabezadosCruddos = Enumerable.Range(1, 14).Select(c => marc.Cell(1, c).GetString()).ToList();
        encabezadosCruddos.ShouldNotContain("DNI operativo pendiente");
        encabezadosCruddos.ShouldNotContain("Estado de identidad");

        // Total de filas de datos = 7 jornadas.
        var filasDatos = marc.RowsUsed().Count() - 1;
        filasDatos.ShouldBe(7);

        // Columna 14 "ID" duplica exactamente la columna 2 "ID marcador", fila a fila.
        for (var fila = 2; fila <= 1 + filasDatos; fila++)
        {
            marc.Cell(fila, 14).GetString().ShouldBe(marc.Cell(fila, 2).GetString());
        }

        // --- Hoja No marcaron: 10 encabezados, una fila por (trabajador, fecha). ---
        var sin = libro.Worksheet("No marcaron");
        string[] encabSin = [
            "Fecha", "DNI trabajador",
            "Apellido paterno", "Apellido materno", "Nombres",
            "ID marcador", "Turno", "Unidad", "Área", "Centro de costo"
        ];
        for (var i = 0; i < encabSin.Length; i++)
        {
            sin.Cell(1, i + 1).GetString().ShouldBe(encabSin[i]);
        }

        // Entradas esperadas: T1 día 2, T2 día 1, T2 día 2, T3 día 2 → 4 filas.
        var filasSin = sin.RowsUsed().Count() - 1;
        filasSin.ShouldBe(4);

        // No incluye el huérfano "99" (sin trabajador identificado).
        for (var fila = 2; fila <= 1 + filasSin; fila++)
        {
            sin.Cell(fila, 2).GetString().ShouldNotBe(string.Empty);
            sin.Cell(fila, 2).GetString().ShouldStartWith("DOC");
        }

        // T2 (solo DNI) aparece sin IdMarcador en No marcaron.
        var filaSoloDniSin = Enumerable.Range(2, filasSin)
            .FirstOrDefault(f => sin.Cell(f, 2).GetString() == "DOC0002");
        filaSoloDniSin.ShouldBeGreaterThan(0);
        sin.Cell(filaSoloDniSin, 6).GetString().ShouldBeEmpty();

        // T3 día 1 marcó UNA vez → NO está en No marcaron (una marcación no es ausencia).
        for (var fila = 2; fila <= 1 + filasSin; fila++)
        {
            var esT3Dia1 = sin.Cell(fila, 2).GetString() == "DOC0003"
                && sin.Cell(fila, 1).GetString() == "15/07/2026";
            esT3Dia1.ShouldBeFalse();
        }

        // --- Trazabilidad: modalidad Planta, planta explícita, sin equipo. ---
        var traza = libro.Worksheet("Trazabilidad");
        traza.Cell(2, 1).GetString().ShouldBe("Modalidad");
        traza.Cell(2, 2).GetString().ShouldBe("Planta completa");
        traza.Cell(3, 1).GetString().ShouldBe("Planta");
        traza.Cell(3, 2).GetString().ShouldBe("PLANTA DETERGENTES");
        traza.Cell(4, 1).GetString().ShouldBe("Rango consultado");
        traza.Cell(4, 2).GetString().ShouldBe("15/07/2026 a 16/07/2026");
        // El rótulo "Equipo" no se escribe en modo planta.
        for (var fila = 1; fila <= 10; fila++)
        {
            traza.Cell(fila, 1).GetString().ShouldNotBe("Equipo");
        }
    }

    // ------------------------------------------------------------------

    private long NuevaImportacion(long equipoId)
    {
        var importacion = new ImportacionProvisional
        {
            NombreArchivo = $"prov-{equipoId}.dat",
            EquipoId = equipoId,
            HashContenido = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            FechaCarga = new DateTime(2026, 7, 10, 9, 0, 0),
            CargadoPorUsuario = "test",
            FilasLeidas = 0,
            FilasInsertadas = 0,
            FilasRechazadas = 0
        };
        _contexto.ImportacionesProvisionales.Add(importacion);
        _contexto.SaveChanges();
        return importacion.Id;
    }

    private async Task<long> CrearTrabajadorAsync(
        string documento,
        string apellidoPaterno,
        string nombres,
        long? equipoId,
        string? numero,
        DateOnly ingreso,
        DateOnly? cese)
    {
        var trabajador = new Trabajador
        {
            TipoDocumentoId = TipoDocumentoDni,
            NumeroDocumento = documento,
            ApellidoPaterno = apellidoPaterno,
            ApellidoMaterno = "APELLIDO",
            Nombres = nombres,
            Sexo = Sexo.Masculino,
            EmpresaId = EmpresaConsulting,
            TipoPlanilla = TipoPlanilla.Obrero,
            PlantaId = PlantaDetergentes,
            PuestoId = PuestoOperario,
            FechaIngreso = ingreso,
            FechaCese = cese
        };

        if (equipoId.HasValue && numero is not null)
        {
            trabajador.AsignacionesMarcador.Add(new AsignacionMarcador
            {
                EquipoId = equipoId.Value,
                IdMarcador = numero,
                FechaInicio = ingreso,
                FechaFin = cese
            });
        }

        trabajador.AbrirVinculo("prueba");
        _contexto.Trabajadores.Add(trabajador);
        await _contexto.SaveChangesAsync(CancellationToken.None);
        return trabajador.Id;
    }

    private async Task MarcarAsync(long equipoId, string numero, DateOnly fecha, TimeOnly hora, long importacionId)
    {
        _contexto.MarcacionesProvisionales.Add(new MarcacionProvisional
        {
            EquipoId = equipoId,
            IdMarcador = numero,
            FechaHora = fecha.ToDateTime(hora),
            ImportacionProvisionalId = importacionId
        });
        await _contexto.SaveChangesAsync(CancellationToken.None);
    }
}
