using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ClosedXML.Excel;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Marcaciones;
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
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Asistencia;

/// <summary>
/// F5-C2: validación funcional del Excel de trabajo (tareo final ordinario) frente al Excel final (versión
/// congelada, formato Detergentes). Una sola base SQLite temporal (<c>Path.GetTempPath()</c>), el motor de
/// cálculo real y los dos exportadores reales. Nunca la base canónica ni ProgramData.
/// </summary>
/// <remarks>
/// La «fuente» de cada cifra es <c>tareo_diario</c> sumado aparte, sin pasar por ningún exportador: así una
/// diferencia entre el Excel de trabajo y el final se atribuye al lado que se aparta de la fuente.
/// Con la variable de entorno <c>F5C2_SALIDA</c> apuntando a una carpeta, la prueba de la matriz conserva allí
/// los dos XLSX y la matriz en Markdown para revisión visual.
/// </remarks>
#pragma warning disable CA1001 // xUnit libera recursos con IDisposable.
public sealed class ValidacionTrabajoVsFinalTests : IDisposable
{
    private const long PlantaP01 = 3;
    private const long OtraPlanta = 1;
    private static readonly DateOnly IngresoBase = new(2020, 1, 1);
    private static readonly DateOnly DiaSinArchivo = new(2026, 11, 16);

    private readonly string _ruta = Path.Combine(
        Path.GetTempPath(), $"control-marcacion-validacion-c2-{Guid.NewGuid():N}.db");

    private readonly MarcacionDbContext _contexto;
    private readonly ServicioCalculoTareo _calculo;
    private readonly ServicioVersionesTareo _versiones;
    private readonly ExportadorReportesExcel _exportador = new();
    private readonly long _diu;
    private readonly long _noc;
    private readonly long _equipo;
    private readonly long _noviembre;
    private int _documento = 33000000;
    private int _marcador = 900;

    public ValidacionTrabajoVsFinalTests()
    {
        _contexto = NuevoContexto();
        _contexto.Database.EnsureCreated();

        _diu = _contexto.Turnos.First(t => t.Codigo == "DIU").Id;
        _noc = _contexto.Turnos.First(t => t.Codigo == "NOC").Id;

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

        // El aparato no entregó su archivo del 16/11: ese día nadie puede decir si faltó.
        var cobertura = Substitute.For<IServicioImportacion>();
        cobertura.AparatosSinCargaAsync(default, default, default)
            .ReturnsForAnyArgs(Task.FromResult<IReadOnlyDictionary<DateOnly, IReadOnlyList<long>>>(
                new Dictionary<DateOnly, IReadOnlyList<long>> { [DiaSinArchivo] = new[] { _equipo } }));

        _calculo = new ServicioCalculoTareo(_contexto, new AlcanceSinRestriccion(), cobertura,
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

    private MarcacionDbContext NuevoContexto() =>
        new(new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite($"Data Source={_ruta}").Options);

    // ───────────── escenario ─────────────

    private sealed record Escenario(
        Trabajador DiuExtras, Trabajador Noche, Trabajador SabadoDomingo, Trabajador Ausencias,
        Trabajador Incompleto, Trabajador Regularizado, Trabajador SinMarcas);

    private static DateOnly D(int dia) => new(2026, 11, dia);

    private static DateTime H(int dia, int hora, int minuto) => new(2026, 11, dia, hora, minuto, 0);

    private async Task<Escenario> PrepararAsync()
    {
        var diuExtras = await TrabajadorAsync("DIU-EXTRAS", _diu);
        var noche = await TrabajadorAsync("NOCHE", _noc);
        var sabDom = await TrabajadorAsync("SAB-DOM", _diu);
        var ausencias = await TrabajadorAsync("AUSENCIAS", _diu);
        var incompleto = await TrabajadorAsync("INCOMPLETO", _diu);
        var regularizado = await TrabajadorAsync("REGULARIZADO", _diu);
        var sinMarcas = await TrabajadorAsync("SIN-MARCAS", _diu);

        // DIU con sobretiempo (2/11), tardanza de 10 min (3/11) y jornada normal (4/11). El resto de lunes a sábado: falta.
        await MarcarAsync(diuExtras.Id, H(2, 7, 0), H(2, 19, 0), H(3, 7, 10), H(3, 17, 30), H(4, 7, 0), H(4, 17, 30));

        // NOC: dos noches completas que cruzan medianoche, la segunda con sobretiempo.
        await MarcarAsync(noche.Id, H(2, 19, 0), H(3, 5, 30), H(3, 19, 0), H(4, 7, 0));

        // Sábado trabajado (con tardanza de 10 min) y domingo trabajado (al 100 %).
        await MarcarAsync(sabDom.Id, H(7, 7, 10), H(7, 15, 0), H(8, 7, 0), H(8, 15, 0));

        // Una marca suelta: día incompleto, no falta.
        await MarcarAsync(incompleto.Id, H(2, 7, 0));

        // Solo la salida, con la entrada regularizada y autorizada (2/11); y otra regularización solo solicitada (3/11).
        await MarcarAsync(regularizado.Id, H(2, 19, 0), H(3, 19, 0));
        _contexto.Justificaciones.AddRange(
            Regularizar(regularizado.Id, D(2), EstadoJustificacion.Aprobada, entrada: H(2, 7, 0)),
            Regularizar(regularizado.Id, D(3), EstadoJustificacion.Solicitada, entrada: H(3, 7, 0)));

        // Ausencias justificadas, cada una con su solicitud aprobada (el anexo sale de la solicitud).
        var dm = await TipoAusenciaAsync("DM");
        var vac = await TipoAusenciaAsync("VAC");
        var lcg = await TipoAusenciaAsync("LCG");
        var lsg = await TipoAusenciaAsync("LSG");
        var lpat = await TipoAusenciaAsync("LPAT");
        var per = await TipoAusenciaAsync("PER");

        _contexto.Justificaciones.AddRange(
            Justificar(ausencias.Id, D(9), dm), Justificar(ausencias.Id, D(10), dm),
            Justificar(ausencias.Id, D(11), vac), Justificar(ausencias.Id, D(12), vac),
            Justificar(ausencias.Id, D(13), lcg), Justificar(ausencias.Id, D(14), lsg),
            Justificar(ausencias.Id, D(5), lpat), Justificar(ausencias.Id, D(6), per));

        _contexto.SolicitudesAusencia.AddRange(
            Solicitud(ausencias.Id, dm, D(9), D(10), contingencia: Contingencia.EnfermedadComun, centro: CentroAtencion.Essalud),
            Solicitud(ausencias.Id, vac, D(11), D(12)),
            Solicitud(ausencias.Id, lcg, D(13), D(13)),
            Solicitud(ausencias.Id, lsg, D(14), D(14)),
            Solicitud(ausencias.Id, lpat, D(5), D(5)),
            Solicitud(ausencias.Id, per, D(6), D(6)));

        await _contexto.SaveChangesAsync();
        await RecalcularAsync();

        return new Escenario(diuExtras, noche, sabDom, ausencias, incompleto, regularizado, sinMarcas);
    }

    private Justificacion Regularizar(long trabajadorId, DateOnly fecha, EstadoJustificacion estado, DateTime? entrada = null, DateTime? salida = null) => new()
    {
        TrabajadorId = trabajadorId, PeriodoId = _noviembre, Fecha = fecha, Origen = OrigenJustificacion.Manual,
        Tipo = TipoJustificacion.MarcacionRegularizada, EntradaRegularizada = entrada, SalidaRegularizada = salida,
        Estado = estado, Motivo = "Verificado por el supervisor", RegistradoPorUsuario = "admin",
        RegistradoEn = new DateTime(2026, 12, 1, 10, 0, 0)
    };

    private Justificacion Justificar(long trabajadorId, DateOnly fecha, long tipoAusencia) => new()
    {
        TrabajadorId = trabajadorId, PeriodoId = _noviembre, Fecha = fecha, Origen = OrigenJustificacion.Manual,
        TipoAusenciaId = tipoAusencia, Tipo = TipoJustificacion.Ausencia, Motivo = "Ausencia documentada",
        RegistradoPorUsuario = "test", RegistradoEn = new DateTime(2026, 12, 1, 10, 0, 0)
    };

    private static SolicitudAusencia Solicitud(
        long trabajadorId, long tipo, DateOnly inicio, DateOnly fin,
        Contingencia? contingencia = null, CentroAtencion? centro = null) => new()
    {
        TrabajadorId = trabajadorId, TipoAusenciaId = tipo, FechaInicio = inicio, FechaFin = fin,
        Estado = EstadoSolicitud.Aprobada, Sustento = "Documento de sustento",
        Contingencia = contingencia, CentroAtencion = centro, Diagnostico = contingencia is null ? null : "DIAGNOSTICO-CONFIDENCIAL"
    };

    private async Task<long> TipoAusenciaAsync(string codigo) =>
        await _contexto.TiposAusencia.Where(t => t.Codigo == codigo).Select(t => t.Id).SingleAsync();

    private async Task<Trabajador> TrabajadorAsync(string rol, long turno)
    {
        var documento = (++_documento).ToString(CultureInfo.InvariantCulture);
        var t = new Trabajador
        {
            TipoDocumentoId = 1, NumeroDocumento = documento, ApellidoPaterno = $"C2 {rol}",
            ApellidoMaterno = "VALIDACION", Nombres = "PRUEBA", Sexo = Sexo.Masculino, EmpresaId = 2,
            TipoPlanilla = TipoPlanilla.Obrero, PlantaId = PlantaP01, PuestoId = 1, FechaIngreso = IngresoBase
        };
        t.AsignacionesTurno.Add(new AsignacionTurno { TurnoId = turno, FechaInicio = new DateOnly(2026, 7, 1) });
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
            NombreArchivo = "c2.txt", EquipoId = _equipo,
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

    private ServicioExportacionTareoHistorico Servicio(IProveedorAlcancePlantas? alcance = null) =>
        new(_contexto, alcance ?? new AlcanceSinRestriccion(), _exportador);

    private async Task<(TareoFinalDto Dto, byte[] Excel)> ExcelDeTrabajoAsync()
    {
        var filtro = new FiltroReporte { Alcance = AlcanceReporte.Periodo, PeriodoId = _noviembre, PlantaId = PlantaP01 };
        var reportes = new ServicioReportes(_contexto, new AlcanceSinRestriccion());
        var dto = await reportes.TareoFinalAsync(filtro);
        var excel = _exportador.ExportarTareoFinal(await reportes.ObtenerMetadatosAsync(filtro, "prueba"), dto);
        return (dto, excel);
    }

    private async Task<VersionTareo> LeerAsync(long id) =>
        await _contexto.VersionesTareo.AsNoTracking()
            .Include(v => v.Trabajadores).Include(v => v.Dias).Include(v => v.Anexos)
            .AsSplitQuery()
            .SingleAsync(v => v.Id == id);

    private static XLWorkbook Abrir(byte[] contenido) => new(new MemoryStream(contenido));

    // ───────────── la fuente: tareo_diario sumado aparte ─────────────

    private sealed record Fuente(
        int Faltas, int FaltasJus, int Dm, int Vac, int Lsg, int Lcg, int Lpat, int Submat, int Subenf, int Per,
        int MinTardanza, int MinOrdinarios, int Min25, int Min35, int MinNoLaborable,
        int MinNocturnos, int MinNoct25, int MinNoct35, int MinNoLaborableNoct, int DiasTrabajados,
        int DiasPendientes, int DiasIncompletos, int DiasSinMarcas, int DiasAsistidosConMarcaReal);

    private async Task<Fuente> FuenteAsync(long trabajadorId)
    {
        var dias = await (
            from t in _contexto.TareosDiarios.AsNoTracking()
            where t.TrabajadorId == trabajadorId && t.PeriodoId == _noviembre
            join j in _contexto.Justificaciones.AsNoTracking() on t.JustificacionId equals (long?)j.Id into js
            from j in js.DefaultIfEmpty()
            join ta in _contexto.TiposAusencia.AsNoTracking() on (j == null ? null : j.TipoAusenciaId) equals (long?)ta.Id into tas
            from ta in tas.DefaultIfEmpty()
            select new { Dia = t, Codigo = ta == null ? null : ta.Codigo })
            .ToListAsync();

        var laborables = dias.Where(d => d.Dia.TipoDiaNoLaborable == TipoDiaNoLaborable.Ninguno).ToList();
        var noLaborables = dias.Where(d => d.Dia.TipoDiaNoLaborable != TipoDiaNoLaborable.Ninguno && d.Dia.MinutosTrabajados > 0).ToList();

        int Con(string codigo) => dias.Count(d => d.Codigo == codigo);

        return new Fuente(
            dias.Count(d => d.Dia.Estado == EstadoTareo.Falta),
            dias.Count(d => d.Dia.Estado == EstadoTareo.AusenciaJustificada),
            Con("DM"), Con("VAC"), Con("LSG"), Con("LCG"), Con("LPAT"), Con("LMAT"), Con("SUBE"), Con("PER"),
            dias.Sum(d => d.Dia.MinutosTardanza),
            laborables.Sum(d => d.Dia.MinutosOrdinarios),
            laborables.Sum(d => d.Dia.MinutosExtra25),
            laborables.Sum(d => d.Dia.MinutosExtra35),
            noLaborables.Sum(d => d.Dia.MinutosTrabajados),
            dias.Sum(d => d.Dia.MinutosNocturnos),
            laborables.Sum(d => d.Dia.MinutosExtra25Nocturnos),
            laborables.Sum(d => d.Dia.MinutosExtra35Nocturnos),
            noLaborables.Sum(d => d.Dia.MinutosNocturnos),
            dias.Count(d => d.Dia.Estado is EstadoTareo.Puntual or EstadoTareo.Tardanza && d.Dia.MinutosTrabajados > 0),
            dias.Count(d => d.Dia.Estado == EstadoTareo.PendienteValidacion),
            dias.Count(d => d.Dia.Estado == EstadoTareo.Incompleto),
            dias.Count(d => d.Dia.EntradaReal == null && d.Dia.SalidaReal == null),
            dias.Count(d => d.Dia.EntradaReal != null && d.Dia.SalidaReal != null
                            && d.Dia.Estado is EstadoTareo.Puntual or EstadoTareo.Tardanza));
    }

    private static decimal Horas(int minutos) => Math.Round(minutos / 60m, 2);

    private sealed record Concepto(string Nombre, Func<Fuente, decimal> Valor, int ColumnaTrabajo, int ColumnaFinal);

    /// <summary>Concepto, de dónde sale en la fuente y en qué columna cae en cada libro.</summary>
    private static readonly Concepto[] Conceptos =
    [
        new("Faltas (días)", f => f.Faltas, 12, 12),
        new("Faltas justificadas (días)", f => f.FaltasJus, 14, 14),
        new("Total faltas (días)", f => f.Faltas + f.FaltasJus, 15, 15),
        new("Descanso médico (días)", f => f.Dm, 16, 16),
        new("Vacaciones (días)", f => f.Vac, 17, 17),
        new("Licencia sin goce (días)", f => f.Lsg, 18, 18),
        new("Licencia con goce (días)", f => f.Lcg, 19, 19),
        new("Licencia paternidad (días)", f => f.Lpat, 20, 20),
        new("Subsidio maternidad (días)", f => f.Submat, 21, 21),
        new("Subsidio enfermedad (días)", f => f.Subenf, 22, 22),
        new("Permisos (días)", f => f.Per, 23, 23),
        new("Tardanza (horas)", f => Horas(f.MinTardanza), 24, 24),
        new("Horas ordinarias", f => Horas(f.MinOrdinarios), 30, 30),
        new("HE 25 %", f => Horas(f.Min25), 31, 31),
        new("HE 35 %", f => Horas(f.Min35), 32, 32),
        new("HE 100 % (no laborable)", f => Horas(f.MinNoLaborable), 33, 33),
        new("Horas nocturnas", f => Horas(f.MinNocturnos), 35, 35),
        new("HE 25 % nocturnas", f => Horas(f.MinNoct25), 36, 36),
        new("HE 35 % nocturnas", f => Horas(f.MinNoct35), 37, 37),
        new("HE 100 % nocturnas", f => Horas(f.MinNoLaborableNoct), 38, 38),
        new("Días trabajados", f => f.DiasTrabajados, 29, 29)
    ];

    private static bool EsHoras(string nombre) =>
        nombre.Contains("hora", StringComparison.OrdinalIgnoreCase) || nombre.StartsWith("HE", StringComparison.Ordinal);

    /// <summary>Valor numérico de una celda; una celda vacía es «sin dato» (nulo).</summary>
    private static decimal? Valor(IXLWorksheet hoja, int fila, int columna)
    {
        var celda = hoja.Cell(fila, columna);
        if (celda.IsEmpty())
        {
            return null;
        }

        celda.DataType.ShouldBe(XLDataType.Number, $"la celda {celda.Address} debe ser un número, no un texto");
        return (decimal)celda.GetDouble();
    }

    // ═════════════════ la matriz Trabajo vs Final ═════════════════

    [Fact]
    public async Task Matriz_trabajo_vs_final_cada_concepto_por_trabajador_coincide_con_la_fuente()
    {
        var e = await PrepararAsync();
        var v1 = await GenerarAsync();

        var (dtoTrabajo, excelTrabajo) = await ExcelDeTrabajoAsync();
        var final = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");
        var dtoFinal = ConstructorTareoFinalHistorico.Construir(await LeerAsync(v1.Id));

        using var libroTrabajo = Abrir(excelTrabajo);
        using var libroFinal = Abrir(final.Contenido);
        var hojaTrabajo = libroTrabajo.Worksheet("Tareo");
        var hojaFinal = libroFinal.Worksheets.First();

        var diferencias = new List<string>();
        var matriz = new StringBuilder();
        matriz.AppendLine("| Trabajador | Concepto | Fuente (tareo_diario) | Excel trabajo | Excel final | Estado |");
        matriz.AppendLine("|---|---|---|---|---|---|");

        var roles = new (string Rol, Trabajador T)[]
        {
            ("DIU con extras", e.DiuExtras), ("NOC", e.Noche), ("Sábado/Domingo", e.SabadoDomingo),
            ("Ausencias justificadas", e.Ausencias), ("Incompleto", e.Incompleto),
            ("Regularizado", e.Regularizado), ("Sin marcaciones", e.SinMarcas)
        };

        foreach (var (rol, t) in roles)
        {
            var dni = t.NumeroDocumento;
            var fuente = await FuenteAsync(t.Id);
            var filaTrabajo = Enumerable.Range(7, dtoTrabajo.Tareo.Count).Single(r => hojaTrabajo.Cell(r, 2).GetString() == dni);
            var filaFinal = Enumerable.Range(7, dtoFinal.Tareo.Count).Single(r => hojaFinal.Cell(r, 2).GetString() == dni);

            foreach (var c in Conceptos)
            {
                var esperado = c.Valor(fuente);
                var enTrabajo = Valor(hojaTrabajo, filaTrabajo, c.ColumnaTrabajo);
                var enFinal = Valor(hojaFinal, filaFinal, c.ColumnaFinal);

                // La celda de trabajo con cero se pinta «-» pero guarda el 0: ambas deben traer el número.
                var ok = enTrabajo == esperado && enFinal == esperado;
                matriz.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"| {rol} | {c.Nombre} | {esperado} | {enTrabajo} | {enFinal} | {(ok ? "OK" : "DIFERENCIA")} |"));

                if (!ok)
                {
                    diferencias.Add(string.Create(CultureInfo.InvariantCulture,
                        $"{rol} / {c.Nombre}: fuente={esperado}, trabajo={enTrabajo}, final={enFinal}"));
                }
            }

            // Días trabajados: los dos DTO traen la misma cifra, la de la fuente.
            dtoTrabajo.Tareo.Single(f => f.Dni == dni).DiasTrabajados.ShouldBe(fuente.DiasTrabajados);
            dtoFinal.Tareo.Single(f => f.Dni == dni).DiasTrabajados.ShouldBe(fuente.DiasTrabajados);

            // Pendientes e incompletos: no son falta en ninguno de los dos.
            fuente.Faltas.ShouldBe(dtoTrabajo.Tareo.Single(f => f.Dni == dni).DiasFalta);
            fuente.Faltas.ShouldBe(dtoFinal.Tareo.Single(f => f.Dni == dni).DiasFalta);
        }

        // Ausencia de marcaciones, día con incidencia y ausencia real: tres cosas distintas de tareo_diario.
        matriz.AppendLine();
        matriz.AppendLine("| Trabajador | Días sin ninguna marca | …de ellos Falta (real) | …de ellos Pendiente de validar | …Descanso/otro | Días con 1 sola marca (Incompleto) | Días con incidencia (RequiereValidacion) |");
        matriz.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var (rol, t) in roles)
        {
            var d = await _contexto.TareosDiarios.AsNoTracking().Where(x => x.TrabajadorId == t.Id && x.PeriodoId == _noviembre).ToListAsync();
            var sinMarca = d.Where(x => x.EntradaReal == null && x.SalidaReal == null).ToList();
            matriz.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| {rol} | {sinMarca.Count} | {sinMarca.Count(x => x.Estado == EstadoTareo.Falta)} | {sinMarca.Count(x => x.Estado == EstadoTareo.PendienteValidacion)} | {sinMarca.Count(x => x.Estado is not EstadoTareo.Falta and not EstadoTareo.PendienteValidacion)} | {d.Count(x => x.Estado == EstadoTareo.Incompleto)} | {d.Count(x => x.RequiereValidacion)} |"));
        }

        // Los dos DTO coinciden fila por fila en todo lo laboral (el final no calcula dinero).
        dtoFinal.Tareo.Count.ShouldBe(dtoTrabajo.Tareo.Count);
        dtoFinal.Tareo.Count.ShouldBe(7);

        if (Environment.GetEnvironmentVariable("F5C2_SALIDA") is { Length: > 0 } carpeta)
        {
            Directory.CreateDirectory(carpeta);
            await File.WriteAllBytesAsync(Path.Combine(carpeta, "tareo-de-trabajo_PLANTA_1_2026-11.xlsx"), excelTrabajo);
            await File.WriteAllBytesAsync(Path.Combine(carpeta, final.NombreArchivo), final.Contenido);
            await File.WriteAllTextAsync(Path.Combine(carpeta, "matriz-trabajo-vs-final.md"), matriz.ToString(), Encoding.UTF8);
        }

        diferencias.ShouldBeEmpty(string.Join(Environment.NewLine, diferencias));
    }

    // ═════════════════ representación decimal en las celdas ═════════════════

    [Fact]
    public async Task Las_horas_son_numeros_con_dos_decimales_y_los_dias_enteros_en_los_dos_libros()
    {
        await PrepararAsync();
        var v1 = await GenerarAsync();
        var (dto, excelTrabajo) = await ExcelDeTrabajoAsync();
        var final = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");

        using var libroTrabajo = Abrir(excelTrabajo);
        using var libroFinal = Abrir(final.Contenido);
        var hojaTrabajo = libroTrabajo.Worksheet("Tareo");
        var hojaFinal = libroFinal.Worksheets.First();

        // Con la fila TOTAL incluida.
        for (var i = 0; i <= dto.Tareo.Count; i++)
        {
            foreach (var c in Conceptos)
            {
                var celdaTrabajo = hojaTrabajo.Cell(7 + i, c.ColumnaTrabajo);
                var celdaFinal = hojaFinal.Cell(7 + i, c.ColumnaFinal);

                foreach (var celda in new[] { celdaTrabajo, celdaFinal })
                {
                    celda.DataType.ShouldBe(XLDataType.Number, $"{c.Nombre} en {celda.Address}: número, nunca texto");
                    var valor = (decimal)celda.GetDouble();
                    valor.ShouldBe(Math.Round(valor, 2), $"{c.Nombre} en {celda.Address}: a lo sumo dos decimales");
                    (valor >= 0).ShouldBeTrue();
                }

                celdaFinal.Style.NumberFormat.Format.ShouldBe(celdaTrabajo.Style.NumberFormat.Format);
                if (!EsHoras(c.Nombre))
                {
                    ((decimal)celdaFinal.GetDouble()).ShouldBe(
                        Math.Round((decimal)celdaFinal.GetDouble()), "los días son enteros en el libro final");
                }
            }
        }

        // 90 minutos son 1.50 horas, no «1.30»: la conversión es minutos / 60 en ambos.
        FilaTareoFinalDto.MinutosAHoras(90).ShouldBe(1.50m);
        FilaTareoFinalDto.MinutosAHoras(10).ShouldBe(0.17m);
    }

    // ═════════════════ F5-C2.1: días trabajados compartidos y datos clínicos ═════════════════

    [Fact]
    public async Task Dias_trabajados_total_y_columnas_manuales_del_libro_de_trabajo()
    {
        var e = await PrepararAsync();
        var v1 = await GenerarAsync();
        var (dto, excelTrabajo) = await ExcelDeTrabajoAsync();
        var final = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");

        using var libroTrabajo = Abrir(excelTrabajo);
        using var libroFinal = Abrir(final.Contenido);
        var hojaTrabajo = libroTrabajo.Worksheet("Tareo");
        var hojaFinal = libroFinal.Worksheets.First();

        // Cifras esperadas de la fuente, por caso.
        (await FuenteAsync(e.DiuExtras.Id)).DiasTrabajados.ShouldBe(3, "2/11, 3/11 (tardanza) y 4/11");
        (await FuenteAsync(e.Noche.Id)).DiasTrabajados.ShouldBe(2, "dos noches que cruzan medianoche");
        (await FuenteAsync(e.SabadoDomingo.Id)).DiasTrabajados.ShouldBe(2, "sábado y domingo trabajados");
        (await FuenteAsync(e.Regularizado.Id)).DiasTrabajados.ShouldBe(1, "solo la regularización autorizada del 2/11");
        (await FuenteAsync(e.Incompleto.Id)).DiasTrabajados.ShouldBe(0);
        (await FuenteAsync(e.Ausencias.Id)).DiasTrabajados.ShouldBe(0, "vacaciones, licencias y descanso médico no son días trabajados");
        (await FuenteAsync(e.SinMarcas.Id)).DiasTrabajados.ShouldBe(0, "faltas y pendientes tampoco");

        // La misma cifra en las dos celdas, por trabajador y en el TOTAL.
        var total = 0;
        for (var i = 0; i < dto.Tareo.Count; i++)
        {
            var dni = hojaTrabajo.Cell(7 + i, 2).GetString();
            var filaFinal = Enumerable.Range(7, dto.Tareo.Count).Single(r => hojaFinal.Cell(r, 2).GetString() == dni);
            var enTrabajo = Valor(hojaTrabajo, 7 + i, 29);
            enTrabajo.ShouldBe(Valor(hojaFinal, filaFinal, 29));
            total += (int)enTrabajo!.Value;
        }

        Valor(hojaTrabajo, 7 + dto.Tareo.Count, 29).ShouldBe(total);
        Valor(hojaFinal, 7 + dto.Tareo.Count, 29).ShouldBe(total);
        total.ShouldBe(8);

        // Las otras columnas del bloque de llenado manual siguen vacías y presentes (Y:AB).
        for (var i = 0; i < dto.Tareo.Count; i++)
        {
            for (var columna = 25; columna <= 28; columna++)
            {
                hojaTrabajo.Cell(7 + i, columna).IsEmpty().ShouldBeTrue($"columna {columna} sigue de llenado manual");
            }
        }

        hojaTrabajo.Cell(4, 29).GetString().ShouldBe("Dias Trabajados");
        hojaTrabajo.Cell(4, 25).GetString().ShouldBe("Ausencias");
    }

    [Fact]
    public async Task El_diagnostico_solo_aparece_en_su_columna_del_libro_de_trabajo_y_nunca_en_el_final()
    {
        await PrepararAsync();
        var v1 = await GenerarAsync();
        var (_, excelTrabajo) = await ExcelDeTrabajoAsync();
        var final = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");

        const string diagnostico = "DIAGNOSTICO-CONFIDENCIAL";

        using (var libro = Abrir(excelTrabajo))
        {
            var apariciones = libro.Worksheets
                .SelectMany(h => h.CellsUsed().Where(c => c.GetString().Contains(diagnostico, StringComparison.Ordinal))
                    .Select(c => (Hoja: h.Name, Titulo: h.Cell(4, c.Address.ColumnNumber).GetString())))
                .ToList();

            // Único destino: la columna DIAGNÓSTICO de la hoja Descanso Medico (requisito existente del tareo final).
            apariciones.ShouldBe([("Descanso Medico", "DIAGNÓSTICO")]);

            // Licencias: las columnas clínicas existen pero van vacías; el sustento de una licencia no es clínico aquí.
            var licencias = libro.Worksheet("Vacaciones-Licencias");
            licencias.CellsUsed().ShouldNotContain(c => c.GetString().Contains("ENFERMEDAD", StringComparison.OrdinalIgnoreCase));
            libro.Worksheet("Trazabilidad").CellsUsed()
                .ShouldNotContain(c => c.GetString().Contains(diagnostico, StringComparison.Ordinal));
        }

        using (var libro = Abrir(final.Contenido))
        {
            libro.Worksheets.SelectMany(h => h.CellsUsed())
                .ShouldNotContain(c => c.GetString().Contains(diagnostico, StringComparison.Ordinal));
            libro.Worksheet("Descanso Medico").Cell("J5").IsEmpty()
                .ShouldBeTrue("el formato conserva la columna, pero la versión no congela diagnósticos");
        }
    }

    // ═════════════════ la fila TOTAL ═════════════════

    [Fact]
    public async Task La_fila_total_de_horas_coincide_entre_el_libro_de_trabajo_y_el_final()
    {
        await PrepararAsync();
        var v1 = await GenerarAsync();
        var (dtoTrabajo, excelTrabajo) = await ExcelDeTrabajoAsync();
        var final = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");

        using var libroTrabajo = Abrir(excelTrabajo);
        using var libroFinal = Abrir(final.Contenido);
        var hojaTrabajo = libroTrabajo.Worksheet("Tareo");
        var hojaFinal = libroFinal.Worksheets.First();

        var filaTotalTrabajo = 7 + dtoTrabajo.Tareo.Count;
        var filaTotalFinal = 7 + dtoTrabajo.Tareo.Count;
        hojaTrabajo.Cell(filaTotalTrabajo, 1).GetString().ShouldBe("TOTAL");
        hojaFinal.Cell(filaTotalFinal, 1).GetString().ShouldBe("TOTAL");

        var diferencias = new List<string>();
        foreach (var c in Conceptos.Where(c => EsHoras(c.Nombre) || c.Nombre == "Días trabajados"))
        {
            var total = Valor(hojaTrabajo, filaTotalTrabajo, c.ColumnaTrabajo);
            var totalFinal = Valor(hojaFinal, filaTotalFinal, c.ColumnaFinal);

            // Las dos formas legítimas de totalizar: sumar las horas ya redondeadas de cada fila, o convertir
            // la suma de minutos. Se informa cuál usa cada libro; deben ser la misma.
            if (total != totalFinal)
            {
                diferencias.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{c.Nombre}: total del libro de trabajo={total}, total del libro final={totalFinal}"));
            }
        }

        diferencias.ShouldBeEmpty(string.Join(Environment.NewLine, diferencias));
    }

    // ═════════════════ pendientes, incidencias y ausencias: sin inventar nada ═════════════════

    [Fact]
    public async Task Faltas_e_incidencias_pendientes_no_impiden_el_excel_final_y_cada_situacion_se_distingue()
    {
        var e = await PrepararAsync();

        // Hay faltas reales, días incompletos, días sin archivo y trabajadores sin ninguna marca: nada de eso bloquea.
        var v1 = await GenerarAsync();
        v1.PendientesAutorizados.ShouldBe(0, "nadie autorizó los pendientes: la versión no finge que lo estén");
        v1.MotivoAutorizacion.ShouldBeNull();

        var version = await LeerAsync(v1.Id);
        var dias = version.Dias.ToLookup(d => d.TrabajadorId);

        // Un trabajador del padrón sin ninguna marcación: todos sus días están, y se distinguen tres cosas.
        var padron = version.Trabajadores.Select(t => t.TrabajadorId).ToHashSet();
        padron.ShouldContain(e.SinMarcas.Id);
        var suyos = dias[e.SinMarcas.Id].ToList();
        suyos.Count.ShouldBe(30);
        suyos.ShouldAllBe(d => d.EntradaReal == null && d.SalidaReal == null);

        // (1) Ausencia real: el aparato sí entregó su archivo y no marcó. Es falta.
        var faltas = suyos.Where(d => d.Estado == EstadoTareo.Falta).ToList();
        faltas.ShouldNotBeEmpty();
        faltas.ShouldNotContain(d => d.Fecha == DiaSinArchivo);

        // (2) Ausencia de datos: el 16/11 el aparato no entregó su archivo. NO es falta confirmada.
        var sinArchivo = suyos.Single(d => d.Fecha == DiaSinArchivo);
        sinArchivo.Estado.ShouldBe(EstadoTareo.PendienteValidacion);
        sinArchivo.RequiereValidacion.ShouldBeTrue();

        // (3) El resto son descansos programados (domingos), que no son falta ni pendiente.
        suyos.Count(d => d.Estado == EstadoTareo.Falta).ShouldBe(24);
        suyos.Count(d => d.Estado == EstadoTareo.Descanso).ShouldBe(5);

        // Las cifras del libro final coinciden con eso: el pendiente no se cuenta como falta.
        var archivo = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");
        using var libro = Abrir(archivo.Contenido);
        var hoja = libro.Worksheets.First();
        var fila = 7 + version.Trabajadores.Single(t => t.TrabajadorId == e.SinMarcas.Id).Orden - 1;
        hoja.Cell(fila, 12).GetValue<int>().ShouldBe(24);
        hoja.Cell(fila, 29).GetValue<int>().ShouldBe(0, "sin marcas no hay días trabajados");

        // Incompleto: ni falta ni día trabajado.
        var incompleto = dias[e.Incompleto.Id].Single(d => d.Fecha == D(2));
        incompleto.Estado.ShouldBe(EstadoTareo.Incompleto);
        incompleto.RequiereValidacion.ShouldBeTrue();

        // Regularización autorizada: día trabajado con sus horas, sin tocar la marca del aparato.
        var regularizado = dias[e.Regularizado.Id].ToDictionary(d => d.Fecha);
        regularizado[D(2)].EntradaReal.ShouldBeNull("la regularización no reemplaza la marca del aparato");
        regularizado[D(2)].MinutosTrabajados.ShouldBeGreaterThan(0);
        regularizado[D(2)].Estado.ShouldBeOneOf(EstadoTareo.Puntual, EstadoTareo.Tardanza);

        // Regularización solo solicitada: no acredita nada, el día sigue pendiente de decisión.
        regularizado[D(3)].MinutosTrabajados.ShouldBe(0);
        regularizado[D(3)].Estado.ShouldBe(EstadoTareo.Incompleto);

        var filaReg = 7 + version.Trabajadores.Single(t => t.TrabajadorId == e.Regularizado.Id).Orden - 1;
        hoja.Cell(filaReg, 29).GetValue<int>().ShouldBe(1, "solo el 2/11 (regularización autorizada)");

        // La trazabilidad lo declara con todas las letras: los pendientes NO fueron autorizados.
        var trazabilidad = string.Join("|", libro.Worksheet("Trazabilidad").CellsUsed().Select(c => c.GetString()));
        trazabilidad.ShouldContain("NO fueron autorizados");

        // Las advertencias cuentan lo mismo que la fuente.
        var advertencias = AdvertenciasVersionTareo.De(version);
        advertencias.DiasPendientesValidacion.ShouldBe(version.Dias.Count(d => d.Estado == EstadoTareo.PendienteValidacion));
        advertencias.DiasIncompletos.ShouldBe(version.Dias.Count(d => d.Estado == EstadoTareo.Incompleto));
        advertencias.TrabajadoresSinMarcaciones.ShouldBeGreaterThanOrEqualTo(1);
        advertencias.Hay.ShouldBeTrue();
    }

    [Fact]
    public async Task Los_anexos_de_ausencias_son_los_mismos_en_el_libro_de_trabajo_y_en_el_final()
    {
        await PrepararAsync();
        var v1 = await GenerarAsync();
        var (dtoTrabajo, _) = await ExcelDeTrabajoAsync();
        var dtoFinal = ConstructorTareoFinalHistorico.Construir(await LeerAsync(v1.Id));

        dtoFinal.Vacaciones.Select(v => (v.Dni, v.Dias, v.FechaInicio, v.FechaTermino, v.DiasMesPeriodo, v.DiasMesSiguiente))
            .ShouldBe(dtoTrabajo.Vacaciones.Select(v => (v.Dni, v.Dias, v.FechaInicio, v.FechaTermino, v.DiasMesPeriodo, v.DiasMesSiguiente)));
        dtoFinal.DescansosMedicos.Select(d => (d.Dni, d.FechaInicio, d.FechaFin, d.DiasEnElMes, d.Contingencia, d.CentroAtencion, d.Observacion))
            .ShouldBe(dtoTrabajo.DescansosMedicos.Select(d => (d.Dni, d.FechaInicio, d.FechaFin, d.DiasEnElMes, d.Contingencia, d.CentroAtencion, d.Observacion)));
        dtoFinal.Licencias.Select(l => (l.Dni, l.FechaInicio, l.FechaFin, l.DiasEnElMes, l.Contingencia))
            .ShouldBe(dtoTrabajo.Licencias.Select(l => (l.Dni, l.FechaInicio, l.FechaFin, l.DiasEnElMes, l.Contingencia)));

        dtoFinal.Vacaciones.Count.ShouldBe(1);
        dtoFinal.DescansosMedicos.Count.ShouldBe(1);
        dtoFinal.Licencias.Count.ShouldBeGreaterThanOrEqualTo(3);

        // El diagnóstico sale en el libro de trabajo y nunca llega al final.
        dtoTrabajo.DescansosMedicos.ShouldAllBe(d => d.Diagnostico == "DIAGNOSTICO-CONFIDENCIAL");
        dtoFinal.DescansosMedicos.ShouldAllBe(d => d.Diagnostico == null);
    }

    // ═════════════════ la v1 no cambia aunque cambie el tareo de trabajo ═════════════════

    [Fact]
    public async Task La_v1_sigue_identica_en_datos_aunque_el_tareo_de_trabajo_cambie_despues()
    {
        var e = await PrepararAsync();
        var v1 = await GenerarAsync();
        var v1Antes = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");
        var (_, trabajoAntes) = await ExcelDeTrabajoAsync();

        // El tareo de trabajo cambia: una jornada más y un recálculo.
        await Task.Delay(50);
        await MarcarAsync(e.DiuExtras.Id, H(5, 7, 0), H(5, 19, 0));
        await RecalcularAsync();

        var (_, trabajoDespues) = await ExcelDeTrabajoAsync();
        Celdas(trabajoDespues).ShouldNotBe(Celdas(trabajoAntes), "el libro de trabajo sí refleja el cambio");

        var v1Despues = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");
        Celdas(v1Despues.Contenido).ShouldBe(Celdas(v1Antes.Contenido), "la v1 conserva cada celda");
        (await _versiones.VerificarIntegridadAsync(v1.Id)).ShouldBeTrue();

        // Y la v2 sí trae el cambio, sin alterar la v1.
        var v2 = await GenerarAsync("Se cargó la jornada del 5/11");
        v2.Numero.ShouldBe(2);
        var v2Libro = await Servicio().ExportarVersionAsync(v2.Id, "coordinador");
        Celdas(v2Libro.Contenido).ShouldNotBe(Celdas(v1Antes.Contenido));
        Celdas((await Servicio().ExportarVersionAsync(v1.Id, "coordinador")).Contenido).ShouldBe(Celdas(v1Antes.Contenido));
    }

    // ═════════════════ integridad, permisos y ninguna escritura al exportar ═════════════════

    [Fact]
    public async Task Exportar_no_escribe_nada_respeta_la_planta_y_detecta_la_alteracion()
    {
        await PrepararAsync();
        var v1 = await GenerarAsync();

        var antes = await HuellaDeTodasLasTablasAsync();
        _ = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");
        _ = await Servicio().ExportarVersionAsync(v1.Id, "otro");
        (await ExcelDeTrabajoAsync()).Excel.Length.ShouldBeGreaterThan(0);
        (await HuellaDeTodasLasTablasAsync()).ShouldBe(antes, "exportar (trabajo o final) no modifica ninguna tabla");

        var sinAcceso = await Should.ThrowAsync<ReglaNegocioException>(
            () => Servicio(new AlcanceDePlantas(OtraPlanta)).ExportarVersionAsync(v1.Id, "alguien"));
        sinAcceso.Message.ShouldContain("acceso");
        (await HuellaDeTodasLasTablasAsync()).ShouldBe(antes);

        // La base de pruebas se creó con EnsureCreated, sin los triggers de la migración: la alteración llega.
        (await _contexto.Database.ExecuteSqlRawAsync(
            "UPDATE version_tareo_dia SET minutos_ordinarios = minutos_ordinarios + 60 WHERE rowid = (SELECT MIN(rowid) FROM version_tareo_dia WHERE minutos_ordinarios > 0)"))
            .ShouldBeGreaterThan(0);
        _contexto.ChangeTracker.Clear();

        (await Should.ThrowAsync<ReglaNegocioException>(() => Servicio().ExportarVersionAsync(v1.Id, "coordinador")))
            .Message.ShouldContain("integridad");
    }

    private async Task<string> HuellaDeTodasLasTablasAsync()
    {
        var conexion = _contexto.Database.GetDbConnection();
        if (conexion.State != System.Data.ConnectionState.Open)
        {
            await conexion.OpenAsync();
        }

        var tablas = new List<string>();
        await using (var comando = conexion.CreateCommand())
        {
            comando.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
            await using var lector = await comando.ExecuteReaderAsync();
            while (await lector.ReadAsync())
            {
                tablas.Add(lector.GetString(0));
            }
        }

        var texto = new StringBuilder();
        foreach (var tabla in tablas)
        {
            await using var comando = conexion.CreateCommand();
            comando.CommandText = $"SELECT * FROM \"{tabla}\"";
            await using var lector = await comando.ExecuteReaderAsync();
            texto.Append(tabla).Append(':');
            while (await lector.ReadAsync())
            {
                for (var i = 0; i < lector.FieldCount; i++)
                {
                    texto.Append(Convert.ToString(lector.GetValue(i), CultureInfo.InvariantCulture)).Append('\u001f');
                }

                texto.Append('\n');
            }
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(texto.ToString())));
    }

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

    // ═════════════════ control de desactualización: positivos y falsos positivos ═════════════════

    private async Task<EstadoCalculoTareo> CalculoAsync()
    {
        var filtro = new FiltroReporte { Alcance = AlcanceReporte.Periodo, PeriodoId = _noviembre, PlantaId = PlantaP01 };
        return (await new ServicioReportes(_contexto, new AlcanceSinRestriccion()).ObtenerMetadatosAsync(filtro, "prueba")).Calculo;
    }

    [Fact]
    public async Task Desactualizacion_positivo_una_marcacion_cargada_despues_exige_recalcular_y_recalcular_lo_resuelve()
    {
        var e = await PrepararAsync();
        (await CalculoAsync()).EstaAlDia.ShouldBeTrue();

        await Task.Delay(50);
        await MarcarAsync(e.DiuExtras.Id, H(5, 7, 0), H(5, 17, 30));
        (await CalculoAsync()).Desactualizado.ShouldBeTrue();
        (await Should.ThrowAsync<ReglaNegocioException>(() => GenerarAsync())).Message.ShouldContain("no está al día");

        await RecalcularAsync();
        (await CalculoAsync()).EstaAlDia.ShouldBeTrue();
        (await GenerarAsync()).Numero.ShouldBe(1);
    }

    [Fact]
    public async Task Desactualizacion_positivo_una_justificacion_aprobada_despues_y_su_regularizacion_exigen_recalcular()
    {
        var e = await PrepararAsync();

        await Task.Delay(50);
        var vac = await TipoAusenciaAsync("VAC");
        _contexto.Justificaciones.Add(Justificar(e.Incompleto.Id, D(17), vac));
        await _contexto.SaveChangesAsync();
        (await CalculoAsync()).Desactualizado.ShouldBeTrue();
        await RecalcularAsync();
        (await CalculoAsync()).EstaAlDia.ShouldBeTrue();

        // La regularización solicitada que se aprueba después también cambia el día.
        await Task.Delay(50);
        var pedida = await _contexto.Justificaciones.SingleAsync(j => j.TrabajadorId == e.Regularizado.Id && j.Fecha == D(3));
        pedida.Estado = EstadoJustificacion.Aprobada;
        await _contexto.SaveChangesAsync();
        (await CalculoAsync()).Desactualizado.ShouldBeTrue();
    }

    [Fact]
    public async Task Desactualizacion_negativos_lo_que_no_cambia_ningun_dia_no_desactualiza()
    {
        var e = await PrepararAsync();
        (await CalculoAsync()).EstaAlDia.ShouldBeTrue();

        // Una justificación solo solicitada (no aprobada) no modifica ningún día.
        await Task.Delay(50);
        var dm = await TipoAusenciaAsync("DM");
        var solicitada = Justificar(e.Incompleto.Id, D(18), dm);
        solicitada.Estado = EstadoJustificacion.Solicitada;
        _contexto.Justificaciones.Add(solicitada);
        await _contexto.SaveChangesAsync();
        (await CalculoAsync()).EstaAlDia.ShouldBeTrue("una justificación solicitada no se aplica");

        // Generar la versión y exportar los dos libros no desactualiza el tareo.
        var v1 = await GenerarAsync();
        _ = await Servicio().ExportarVersionAsync(v1.Id, "coordinador");
        _ = await ExcelDeTrabajoAsync();
        (await CalculoAsync()).EstaAlDia.ShouldBeTrue("congelar y exportar no tocan el tareo de trabajo");

        // Reutilizar sin cambios tampoco.
        var reutilizada = await _versiones.GenerarOReutilizarAsync(
            new GenerarVersionTareoRequest { PlantaId = PlantaP01, PeriodoId = _noviembre, Motivo = "otra vez" }, "coordinador");
        reutilizada.Creada.ShouldBeFalse();
        (await CalculoAsync()).EstaAlDia.ShouldBeTrue();
    }

    /// <summary>
    /// F5-C3.1: antes documentado como falso positivo. Renombrar un turno sobre-avisaba porque el control miraba
    /// <c>Turno.ModificadoEn</c>. Con el contexto de programación guardado en cada fila, el control compara los
    /// parámetros que el cálculo realmente usó; el nombre no es uno de ellos.
    /// </summary>
    [Fact]
    public async Task Desactualizacion_renombrar_un_turno_en_uso_ya_no_avisa_y_recalcular_no_cambia_ninguna_cifra()
    {
        await PrepararAsync();
        (await CalculoAsync()).EstaAlDia.ShouldBeTrue();

        // Todas las filas se calcularon con el contexto de programación: es lo que permite distinguir un cambio real.
        (await _contexto.TareosDiarios.CountAsync(t => t.ContextoProgramacionJson == null)).ShouldBe(0);

        await Task.Delay(50);
        var turno = await _contexto.Turnos.SingleAsync(t => t.Id == _diu);
        turno.Nombre = "Diurno (renombrado)";
        await _contexto.SaveChangesAsync();
        (await _contexto.Turnos.AsNoTracking().SingleAsync(t => t.Id == _diu)).ModificadoEn.ShouldNotBeNull();

        var calculo = await CalculoAsync();
        calculo.Desactualizado.ShouldBeFalse("el nombre no entra en ningún cálculo: no hay nada que recalcular");
        calculo.RequiereRecalculo.ShouldBeFalse();
        calculo.EstaAlDia.ShouldBeTrue();

        // Y el control no se salta nada: recalcular igual deja exactamente las mismas cifras.
        var antes = await HuellaSinFechasDeTareoAsync();
        await RecalcularAsync();
        (await HuellaSinFechasDeTareoAsync()).ShouldBe(antes);
        (await GenerarAsync()).Numero.ShouldBe(1);
    }

    [Fact]
    public async Task Desactualizacion_el_cese_posterior_al_periodo_no_cambia_ningun_dia_del_periodo()
    {
        var e = await PrepararAsync();
        (await CalculoAsync()).EstaAlDia.ShouldBeTrue();

        // Cese el 5/12: ningún día de noviembre cambia.
        await Task.Delay(50);
        var t = await _contexto.Trabajadores.Include(x => x.PeriodosLaborales).SingleAsync(x => x.Id == e.DiuExtras.Id);
        t.DarDeBaja(new DateOnly(2026, 12, 5), MotivoCese.RenunciaVoluntaria, null, "admin");
        await _contexto.SaveChangesAsync();

        var calculo = await CalculoAsync();
        var antes = await HuellaSinFechasDeTareoAsync();
        await RecalcularAsync();
        (await HuellaSinFechasDeTareoAsync()).ShouldBe(antes, "recalcular no cambia ningún día de noviembre");

        // Resultado observado (ver el informe): un cese posterior al periodo marca el tareo como desactualizado.
        calculo.Desactualizado.ShouldBeTrue("documentado: un cese posterior sobre-avisa (cambia la vigencia laboral que alcanza el rango)");
    }

    /// <summary>
    /// F5-C3.1: en un periodo cerrado, un cambio irrelevante (renombrar un turno) ya no deja la v1 sin salida: el
    /// tareo sigue al día, se puede generar la v1 y reutilizarla, y el cierre no se toca.
    /// </summary>
    [Fact]
    public async Task Desactualizacion_en_un_periodo_cerrado_un_cambio_irrelevante_ya_no_bloquea_la_v1()
    {
        await PrepararAsync();

        // Se cierra el periodo con el tareo al día.
        await new ServicioPeriodos(_contexto).CerrarAsync(_noviembre, "coordinador");
        (await CalculoAsync()).EstaAlDia.ShouldBeTrue();

        // Después se renombra un turno: recalcular sigue prohibido (cierre intacto), pero ya no hace falta.
        await Task.Delay(50);
        var turno = await _contexto.Turnos.SingleAsync(t => t.Id == _diu);
        turno.Nombre = "Diurno (renombrado tras el cierre)";
        await _contexto.SaveChangesAsync();

        (await CalculoAsync()).EstaAlDia.ShouldBeTrue();
        await Should.ThrowAsync<PeriodoCerradoException>(() => RecalcularAsync());

        var v1 = await GenerarAsync();
        v1.Numero.ShouldBe(1);

        // Un segundo cambio irrelevante tampoco impide reutilizar la v1 existente (no se crea una v2 sin cambios).
        await Task.Delay(50);
        (await _contexto.Turnos.SingleAsync(t => t.Id == _diu)).Nombre = "Diurno (otra vez)";
        await _contexto.SaveChangesAsync();
        var reutilizada = await _versiones.GenerarOReutilizarAsync(
            new GenerarVersionTareoRequest { PlantaId = PlantaP01, PeriodoId = _noviembre, Motivo = "otra vez" }, "coordinador");
        reutilizada.Creada.ShouldBeFalse();
    }

    // ═════════════════ F5-C3.1: lo que SÍ invalida sigue invalidando ═════════════════

    private static GuardarTurnoRequest IgualQue(TurnoListaDto turno) => new()
    {
        Id = turno.Id, Codigo = turno.Codigo, Nombre = turno.Nombre, HoraInicio = turno.HoraInicio, HoraFin = turno.HoraFin,
        MinutosRefrigerio = turno.MinutosRefrigerio, MinutosTolerancia = turno.MinutosTolerancia,
        MinutosAnticipacionEntrada = turno.MinutosAnticipacionEntrada, MinutosAnticipacionSalida = turno.MinutosAnticipacionSalida,
        MinutosGraciaSalida = turno.MinutosGraciaSalida, MinutosJornadaOrdinaria = turno.MinutosJornadaOrdinaria,
        DiasAplicables = turno.DiasAplicables, Activo = turno.Activo
    };

    private async Task EditarTurnoDiuAsync(Func<GuardarTurnoRequest, GuardarTurnoRequest> cambio)
    {
        var turnos = new ServicioTurnos(_contexto);
        var actual = (await turnos.ObtenerAsync(_diu, CancellationToken.None)).ShouldNotBeNull();
        await turnos.GuardarAsync(cambio(IgualQue(actual)), "coordinador", CancellationToken.None);
    }

    [Fact]
    public async Task Desactualizacion_positivo_un_cambio_efectivo_de_horario_invalida_solo_desde_su_fecha_y_recalcular_lo_resuelve()
    {
        var e = await PrepararAsync();
        (await CalculoAsync()).EstaAlDia.ShouldBeTrue();
        var dos = await _contexto.TareosDiarios.AsNoTracking()
            .SingleAsync(t => t.TrabajadorId == e.DiuExtras.Id && t.Fecha == D(2));
        var tres = await _contexto.TareosDiarios.AsNoTracking()
            .SingleAsync(t => t.TrabajadorId == e.DiuExtras.Id && t.Fecha == D(3));
        tres.MinutosTardanza.ShouldBe(10, "entró 07:10 con turno 07:00");

        // El horario DIU pasa a 07:30–19:30 desde el 3/11: la entrada de las 07:10 deja de ser tardanza.
        await Task.Delay(50);
        await EditarTurnoDiuAsync(r => r with { HoraInicio = new TimeOnly(7, 30), HoraFin = new TimeOnly(19, 30), RigeDesde = D(3) });

        var calculo = await CalculoAsync();
        calculo.Desactualizado.ShouldBeTrue("el horario efectivo de días ya calculados cambió");
        calculo.RequiereRecalculo.ShouldBeTrue();
        var afectados = calculo.Afectados.ShouldNotBeNull();
        afectados.Dias.ShouldAllBe(d => d.Fecha >= D(3), "los días anteriores a «rige desde» conservan su horario: no se invalidan");
        afectados.Dias.ShouldNotContain(d => d.Fecha == D(2));
        (await Should.ThrowAsync<ReglaNegocioException>(() => GenerarAsync())).Message.ShouldContain("no está al día");

        await RecalcularAsync();
        (await CalculoAsync()).EstaAlDia.ShouldBeTrue();

        var dosDespues = await _contexto.TareosDiarios.AsNoTracking()
            .SingleAsync(t => t.TrabajadorId == e.DiuExtras.Id && t.Fecha == D(2));
        dosDespues.MinutosTrabajados.ShouldBe(dos.MinutosTrabajados);
        dosDespues.MinutosTardanza.ShouldBe(dos.MinutosTardanza);
        dosDespues.MinutosExtra25.ShouldBe(dos.MinutosExtra25);

        var tresDespues = await _contexto.TareosDiarios.AsNoTracking()
            .SingleAsync(t => t.TrabajadorId == e.DiuExtras.Id && t.Fecha == D(3));
        tresDespues.MinutosTardanza.ShouldBe(0, "con el horario nuevo ya no es tardanza");
        (await GenerarAsync()).Numero.ShouldBe(1);
    }

    /// <summary>
    /// Cada parámetro que el motor consume invalida aunque el inicio y el fin del turno no se muevan; solo el nombre
    /// y demás datos de catálogo quedan fuera.
    /// </summary>
    [Theory]
    [InlineData("tolerancia")]
    [InlineData("gracia de salida")]
    [InlineData("anticipación de entrada")]
    [InlineData("anticipación de salida")]
    [InlineData("jornada ordinaria")]
    public async Task Desactualizacion_positivo_un_cambio_efectivo_de_cada_parametro_del_calculo_invalida(string parametro)
    {
        await PrepararAsync();
        (await CalculoAsync()).EstaAlDia.ShouldBeTrue();

        await Task.Delay(50);
        await EditarTurnoDiuAsync(r => parametro switch
        {
            "tolerancia" => r with { MinutosTolerancia = r.MinutosTolerancia + 15, RigeDesde = D(3) },
            "gracia de salida" => r with { MinutosGraciaSalida = r.MinutosGraciaSalida + 10, RigeDesde = D(3) },
            "anticipación de entrada" => r with { MinutosAnticipacionEntrada = r.MinutosAnticipacionEntrada + 5, RigeDesde = D(3) },
            "anticipación de salida" => r with { MinutosAnticipacionSalida = r.MinutosAnticipacionSalida + 5, RigeDesde = D(3) },
            _ => r with { MinutosJornadaOrdinaria = r.MinutosJornadaOrdinaria - 30, RigeDesde = D(3) }
        });

        (await CalculoAsync()).Desactualizado.ShouldBeTrue($"un cambio de {parametro} es un cambio efectivo");
        await RecalcularAsync();
        (await CalculoAsync()).EstaAlDia.ShouldBeTrue();
    }

    [Fact]
    public async Task Desactualizacion_positivo_en_un_periodo_cerrado_una_marcacion_tardia_sigue_bloqueando_la_v1()
    {
        var e = await PrepararAsync();
        await new ServicioPeriodos(_contexto).CerrarAsync(_noviembre, "coordinador");
        (await CalculoAsync()).EstaAlDia.ShouldBeTrue();

        // La carga de marcaciones no está protegida por el cierre: es la entrada legítima de una corrección.
        await Task.Delay(50);
        await MarcarAsync(e.DiuExtras.Id, H(5, 7, 0), H(5, 17, 30));

        (await CalculoAsync()).Desactualizado.ShouldBeTrue("una marca nueva dentro del rango cambia el tareo");
        (await Should.ThrowAsync<ReglaNegocioException>(() => GenerarAsync())).Message.ShouldContain("no está al día");
        await Should.ThrowAsync<PeriodoCerradoException>(() => RecalcularAsync());
    }

    /// <summary>Todos los resultados de los días, sin la marca de cuándo se calcularon.</summary>
    private async Task<string> HuellaSinFechasDeTareoAsync() =>
        string.Join(
            "\n",
            (await _contexto.TareosDiarios.AsNoTracking().OrderBy(t => t.TrabajadorId).ThenBy(t => t.Fecha)
                .Select(t => new
                {
                    t.TrabajadorId, t.Fecha, t.Estado, t.MinutosTrabajados, t.MinutosOrdinarios, t.MinutosExtra25,
                    t.MinutosExtra35, t.MinutosNocturnos, t.MinutosTardanza, t.RequiereValidacion, t.Observacion
                }).ToListAsync()).Select(f => f.ToString()));
}
