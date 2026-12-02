using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Marcaciones;
using ControlMarcacion.Domain.Personal;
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
/// F5-B5: consulta y comparación de versiones finales. Base SQLite temporal (<c>Path.GetTempPath()</c>); nunca la
/// base canónica ni ProgramData. Solo lee snapshots: ni recalcula ni escribe.
/// </summary>
#pragma warning disable CA1001 // xUnit libera recursos con IDisposable.
public sealed class ConsultaVersionesTareoTests : IDisposable
{
    private const long PlantaP01 = 3;
    private const long OtraPlanta = 1;

    private readonly string _ruta = Path.Combine(
        Path.GetTempPath(), $"control-marcacion-consulta-b5-{Guid.NewGuid():N}.db");

    private readonly MarcacionDbContext _contexto;
    private readonly ServicioCalculoTareo _calculo;
    private readonly ServicioVersionesTareo _versiones;
    private readonly long _diu;
    private readonly long _equipo;
    private readonly long _noviembre;
    private int _documento = 33000000;
    private int _marcador = 1000;

    public ConsultaVersionesTareoTests()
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

    private ServicioVersionesTareo Servicio(MarcacionDbContext? contexto = null, IProveedorAlcancePlantas? alcance = null) =>
        new(contexto ?? _contexto, alcance ?? new AlcanceSinRestriccion());

    private ServicioExportacionTareoHistorico Exportacion(IProveedorAlcancePlantas? alcance = null) =>
        new(_contexto, alcance ?? new AlcanceSinRestriccion(), new ExportadorReportesExcel());

    // ───────────── datos ─────────────

    private async Task<Trabajador> TrabajadorAsync(long planta, bool conMarcador)
    {
        var documento = (++_documento).ToString(CultureInfo.InvariantCulture);
        var t = new Trabajador
        {
            TipoDocumentoId = 1, NumeroDocumento = documento, ApellidoPaterno = "CONSULTA", ApellidoMaterno = $"B5-{documento}",
            Nombres = "PRUEBA", Sexo = Sexo.Masculino, EmpresaId = 2, TipoPlanilla = TipoPlanilla.Obrero, PlantaId = planta,
            PuestoId = 1, FechaIngreso = new DateOnly(2020, 1, 1)
        };
        t.AsignacionesTurno.Add(new AsignacionTurno { TurnoId = _diu, FechaInicio = new DateOnly(2026, 7, 1) });
        t.AbrirVinculo("test");
        _contexto.Trabajadores.Add(t);
        await _contexto.SaveChangesAsync();

        if (conMarcador)
        {
            _contexto.AsignacionesMarcador.Add(new AsignacionMarcador
            {
                TrabajadorId = t.Id, EquipoId = _equipo,
                IdMarcador = (++_marcador).ToString(CultureInfo.InvariantCulture), FechaInicio = new DateOnly(2020, 1, 1)
            });
            await _contexto.SaveChangesAsync();
        }

        return t;
    }

    private async Task MarcarAsync(long trabajadorId, params DateTime[] momentos)
    {
        var carga = new ImportacionMarcador
        {
            NombreArchivo = "b5.txt", EquipoId = _equipo,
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

    private static DateTime H(int dia, int hora, int minuto) => new(2026, 11, dia, hora, minuto, 0);

    private Task<ResultadoRecalculo> RecalcularAsync() => _calculo.RecalcularPeriodoAsync(_noviembre, "test", CancellationToken.None);

    private Task<VersionTareoResumen> GenerarAsync(long planta, string motivo) =>
        _versiones.GenerarVersionAsync(
            new GenerarVersionTareoRequest { PlantaId = planta, PeriodoId = _noviembre, Motivo = motivo }, "coordinador");

    /// <summary>Dos plantas calculadas: P01 con dos trabajadores (uno con jornadas) y otra con uno.</summary>
    private async Task<(Trabajador Marca, Trabajador SinMarcas, Trabajador DeOtraPlanta)> EscenarioAsync()
    {
        var marca = await TrabajadorAsync(PlantaP01, conMarcador: true);
        var sin = await TrabajadorAsync(PlantaP01, conMarcador: true);
        var ajeno = await TrabajadorAsync(OtraPlanta, conMarcador: false);
        await MarcarAsync(marca.Id, H(4, 7, 0), H(4, 19, 0));
        await RecalcularAsync();
        return (marca, sin, ajeno);
    }

    /// <summary>Un cambio real: se carga una jornada que faltaba y se genera la versión siguiente.</summary>
    private async Task<VersionTareoResumen> SegundaVersionConCambioAsync(Trabajador marca)
    {
        await MarcarAsync(marca.Id, H(5, 7, 0), H(5, 19, 0));
        await RecalcularAsync();
        return await GenerarAsync(PlantaP01, "Se cargó la jornada del 5");
    }

    private async Task<string> ConteosAsync()
    {
        var conexion = _contexto.Database.GetDbConnection();
        if (conexion.State != System.Data.ConnectionState.Open)
        {
            await conexion.OpenAsync();
        }

        var partes = new List<string>();
        foreach (var tabla in new[]
                 {
                     "version_tareo", "version_tareo_trabajador", "version_tareo_dia", "version_tareo_anexo",
                     "entrega_version_tareo", "tareo_diario", "trabajador"
                 })
        {
            await using var comando = conexion.CreateCommand();
            comando.CommandText = $"SELECT COUNT(*) FROM {tabla}";
            partes.Add($"{tabla}={Convert.ToInt64(await comando.ExecuteScalarAsync(), CultureInfo.InvariantCulture)}");
        }

        return string.Join(";", partes);
    }

    // ═════════════════ lista ═════════════════

    [Fact]
    public async Task La_lista_trae_numero_fecha_usuario_y_motivo_de_la_planta_y_el_periodo_sin_mezclar_plantas()
    {
        var (marca, _, _) = await EscenarioAsync();
        var v1 = await GenerarAsync(PlantaP01, "Primera versión");
        var v2 = await SegundaVersionConCambioAsync(marca);
        var ajena = await GenerarAsync(OtraPlanta, "Versión de otra planta");

        var lista = await Servicio().ListarAsync(PlantaP01, _noviembre);

        lista.Select(v => v.Numero).ToArray().ShouldBe([2, 1]);
        lista.Select(v => v.Id).ToArray().ShouldBe([v2.Id, v1.Id]);
        lista[1].Motivo.ShouldBe("Primera versión");
        lista[1].ValidadaPor.ShouldBe("coordinador");
        lista[1].ValidadaEn.ShouldBeGreaterThan(DateTime.Now.AddMinutes(-10));
        lista[1].Trabajadores.ShouldBe(2);
        lista.ShouldAllBe(v => v.PlantaId == PlantaP01);
        lista.ShouldNotContain(v => v.Id == ajena.Id);

        (await Servicio().ListarAsync(OtraPlanta, _noviembre)).ShouldHaveSingleItem().Motivo.ShouldBe("Versión de otra planta");
        (await Servicio().ListarAsync(PlantaP01, _noviembre + 99)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Validada_y_entregada_son_hechos_distintos_y_hoy_ninguna_consta_como_entregada()
    {
        var (marca, _, _) = await EscenarioAsync();
        var v1 = await GenerarAsync(PlantaP01, "Primera versión");
        await SegundaVersionConCambioAsync(marca);

        var lista = await Servicio().ListarAsync(PlantaP01, _noviembre);
        lista.ShouldAllBe(v => !v.Entregada && v.EntregadaEn == null && v.EntregadaPor == null);
        lista.Max(v => v.Numero).ShouldBe(2);

        // Cuando B6 registre una entrega, la lista la distingue de la última validada: aquí se inserta a mano.
        _contexto.EntregasVersionTareo.Add(new EntregaVersionTareo
        {
            VersionTareoId = v1.Id, EntregadaEn = new DateTime(2026, 12, 2, 9, 0, 0), EntregadaPor = "planillas"
        });
        await _contexto.SaveChangesAsync();

        var despues = await Servicio().ListarAsync(PlantaP01, _noviembre);
        var primera = despues.Single(v => v.Numero == 1);
        primera.Entregada.ShouldBeTrue();
        primera.EntregadaPor.ShouldBe("planillas");
        primera.EntregadaEn.ShouldBe(new DateTime(2026, 12, 2, 9, 0, 0));
        despues.Single(v => v.Numero == 2).Entregada.ShouldBeFalse();
    }

    // ═════════════════ comparación ═════════════════

    [Fact]
    public async Task Compara_con_cambios_por_trabajador_fecha_y_concepto_sin_importar_el_orden_pedido()
    {
        var (marca, _, _) = await EscenarioAsync();
        var v1 = await GenerarAsync(PlantaP01, "Primera versión");
        var v2 = await SegundaVersionConCambioAsync(marca);

        var comparacion = await Servicio().CompararAsync(v2.Id, v1.Id); // pedidas al revés

        comparacion.Anterior.Numero.ShouldBe(1);
        comparacion.Nueva.Numero.ShouldBe(2);
        comparacion.Comparacion.SinDiferencias.ShouldBeFalse();
        comparacion.Comparacion.Altas.ShouldBeEmpty();
        comparacion.Comparacion.Bajas.ShouldBeEmpty();

        var dia5 = new DateOnly(2026, 11, 5);
        var delTrabajador = comparacion.Comparacion.Diferencias.Where(d => d.TrabajadorId == marca.Id && d.Fecha == dia5).ToList();
        delTrabajador.ShouldContain(d => d.Concepto == ConceptoTareo.Estado && d.Antes == "Falta" && d.Despues == "Puntual");
        var trabajados = delTrabajador.Single(d => d.Concepto == ConceptoTareo.MinutosTrabajados);
        trabajados.Antes.ShouldBe("0");
        trabajados.Delta.ShouldBe(720);
        trabajados.Unidad.ShouldBe(UnidadTareo.Minutos);

        // Acumulado por trabajador: minutos y días por estado.
        var acumuladas = comparacion.Comparacion.Acumuladas.Where(a => a.TrabajadorId == marca.Id).ToList();
        acumuladas.Single(a => a.Concepto == nameof(ConceptoTareo.MinutosTrabajados)).Delta.ShouldBe(720);
        var faltas = acumuladas.Single(a => a.Concepto == "Dias:Falta");
        faltas.Unidad.ShouldBe(UnidadTareo.Dias);
        faltas.Delta.ShouldBe(-1);

        // Nadie más cambió, y los nombres de los dos están disponibles.
        comparacion.Comparacion.Diferencias.ShouldAllBe(d => d.TrabajadorId == marca.Id);
        comparacion.Trabajadores[marca.Id].Documento.ShouldBe(marca.NumeroDocumento);
        comparacion.Trabajadores.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Compara_sin_diferencias_cuando_solo_cambian_datos_del_padron_que_no_son_resultados()
    {
        var (marca, _, _) = await EscenarioAsync();
        var v1 = await GenerarAsync(PlantaP01, "Primera versión");

        // El nombre del trabajador es un dato congelado del padrón: una versión nueva lo recoge, pero los resultados
        // son los mismos.
        (await _contexto.Trabajadores.SingleAsync(t => t.Id == marca.Id)).Nombres = "NOMBRE CORREGIDO";
        await _contexto.SaveChangesAsync();
        var v2 = await GenerarAsync(PlantaP01, "Se corrigió un nombre");

        var comparacion = await Servicio().CompararAsync(v1.Id, v2.Id);

        comparacion.Comparacion.SinDiferencias.ShouldBeTrue();
        comparacion.Comparacion.Diferencias.ShouldBeEmpty();
        comparacion.Comparacion.Acumuladas.ShouldBeEmpty();
        comparacion.Anterior.HuellaContenido.ShouldBe(comparacion.Nueva.HuellaContenido);
        comparacion.Anterior.HuellaSnapshot.ShouldNotBe(comparacion.Nueva.HuellaSnapshot);
        comparacion.Trabajadores[marca.Id].ApellidosYNombres.ShouldContain("NOMBRE CORREGIDO");
    }

    [Fact]
    public async Task Informa_altas_y_bajas_del_padron_con_el_nombre_congelado_de_cada_uno()
    {
        var (marca, sin, _) = await EscenarioAsync();
        var v1 = await GenerarAsync(PlantaP01, "Primera versión");

        // Un trabajador nuevo entra al padrón y otro cesa antes del periodo.
        var nuevo = await TrabajadorAsync(PlantaP01, conMarcador: true);
        await MarcarAsync(nuevo.Id, H(4, 7, 0), H(4, 19, 0));
        // La generación de la versión limpia el rastreador: el trabajador se vuelve a leer, con su vínculo.
        (await _contexto.Trabajadores
                .Include(t => t.PeriodosLaborales).ThenInclude(p => p.AsignacionesPlanta)
                .SingleAsync(t => t.Id == sin.Id))
            .DarDeBaja(new DateOnly(2026, 10, 15), MotivoCese.RenunciaVoluntaria, null, "admin");
        await _contexto.SaveChangesAsync();
        await RecalcularAsync();
        var v2 = await GenerarAsync(PlantaP01, "Alta y baja del padrón");

        var comparacion = await Servicio().CompararAsync(v1.Id, v2.Id);

        comparacion.Comparacion.Altas.ShouldBe([nuevo.Id]);
        comparacion.Comparacion.Bajas.ShouldBe([sin.Id]);
        comparacion.Trabajadores[nuevo.Id].Documento.ShouldBe(nuevo.NumeroDocumento);
        comparacion.Trabajadores[sin.Id].Documento.ShouldBe(sin.NumeroDocumento); // la baja consta en la versión anterior
        comparacion.Comparacion.Acumuladas.ShouldContain(a => a.TrabajadorId == nuevo.Id && a.Concepto == "Dias:Puntual");
        comparacion.Comparacion.Acumuladas.ShouldContain(a => a.TrabajadorId == sin.Id && a.Delta < 0);
        marca.Id.ShouldNotBe(nuevo.Id);
    }

    // ═════════════════ errores y permisos ═════════════════

    [Fact]
    public async Task Rechaza_comparar_la_misma_version_versiones_de_distinta_planta_e_inexistentes()
    {
        var (marca, _, _) = await EscenarioAsync();
        var v1 = await GenerarAsync(PlantaP01, "Primera versión");
        var ajena = await GenerarAsync(OtraPlanta, "Versión de otra planta");
        await SegundaVersionConCambioAsync(marca);

        (await Should.ThrowAsync<ReglaNegocioException>(() => Servicio().CompararAsync(v1.Id, v1.Id)))
            .Message.ShouldContain("distintas");

        (await Should.ThrowAsync<ReglaNegocioException>(() => Servicio().CompararAsync(v1.Id, ajena.Id)))
            .Message.ShouldContain("misma planta");

        await Should.ThrowAsync<RecursoNoEncontradoException>(() => Servicio().CompararAsync(v1.Id, 99999));
    }

    [Fact]
    public async Task Valida_el_acceso_a_la_planta_en_la_lista_la_comparacion_y_la_descarga()
    {
        var (marca, _, _) = await EscenarioAsync();
        var v1 = await GenerarAsync(PlantaP01, "Primera versión");
        var v2 = await SegundaVersionConCambioAsync(marca);
        var ajena = await GenerarAsync(OtraPlanta, "Versión de otra planta");

        var soloOtra = new AlcanceDePlantas(OtraPlanta);
        var soloP01 = new AlcanceDePlantas(PlantaP01);

        // Sin acceso a P01.
        await Should.ThrowAsync<ReglaNegocioException>(() => Servicio(alcance: soloOtra).ListarAsync(PlantaP01, _noviembre));
        await Should.ThrowAsync<ReglaNegocioException>(() => Servicio(alcance: soloOtra).CompararAsync(v1.Id, v2.Id));
        await Should.ThrowAsync<ReglaNegocioException>(() => Exportacion(soloOtra).ExportarVersionAsync(v1.Id, "alguien"));

        // Con acceso solo a P01: lo suyo sí, lo de la otra planta no.
        (await Servicio(alcance: soloP01).ListarAsync(PlantaP01, _noviembre)).Count.ShouldBe(2);
        (await Servicio(alcance: soloP01).CompararAsync(v1.Id, v2.Id)).Nueva.Numero.ShouldBe(2);
        (await Exportacion(soloP01).ExportarVersionAsync(v1.Id, "alguien")).Contenido.Length.ShouldBeGreaterThan(0);
        await Should.ThrowAsync<ReglaNegocioException>(() => Servicio(alcance: soloP01).ListarAsync(OtraPlanta, _noviembre));
        await Should.ThrowAsync<ReglaNegocioException>(() => Servicio(alcance: soloP01).CompararAsync(v1.Id, ajena.Id));
        await Should.ThrowAsync<ReglaNegocioException>(() => Exportacion(soloP01).ExportarVersionAsync(ajena.Id, "alguien"));
    }

    [Theory]
    [InlineData("UPDATE version_tareo_dia SET minutos_trabajados = minutos_trabajados + 30 WHERE rowid = (SELECT MAX(rowid) FROM version_tareo_dia)")]
    [InlineData("UPDATE version_tareo_trabajador SET apellidos_y_nombres = 'ADULTERADO' WHERE orden = 1")]
    public async Task Una_version_con_integridad_invalida_no_se_compara_ni_se_descarga(string alteracion)
    {
        var (marca, _, _) = await EscenarioAsync();
        var v1 = await GenerarAsync(PlantaP01, "Primera versión");
        var v2 = await SegundaVersionConCambioAsync(marca);

        // La base de pruebas se creó con EnsureCreated, sin los triggers de la migración: la alteración llega.
        (await _contexto.Database.ExecuteSqlRawAsync(alteracion)).ShouldBeGreaterThan(0);
        _contexto.ChangeTracker.Clear();

        (await Should.ThrowAsync<ReglaNegocioException>(() => Servicio().CompararAsync(v1.Id, v2.Id)))
            .Message.ShouldContain("integridad");

        // La de menor rowid (v1) o la de mayor (v2) quedó alterada: la descarga de esa versión falla.
        var fallos = 0;
        foreach (var id in new[] { v1.Id, v2.Id })
        {
            try
            {
                await Exportacion().ExportarVersionAsync(id, "alguien");
            }
            catch (ReglaNegocioException excepcion)
            {
                excepcion.Message.ShouldContain("integridad");
                fallos++;
            }
        }

        fallos.ShouldBeGreaterThan(0);
    }

    // ═════════════════ solo lectura ═════════════════

    [Fact]
    public async Task Listar_comparar_y_descargar_no_escriben_nada_ni_recalculan()
    {
        var (marca, _, _) = await EscenarioAsync();
        var v1 = await GenerarAsync(PlantaP01, "Primera versión");
        var v2 = await SegundaVersionConCambioAsync(marca);

        var captura = new CapturaDeSentencias();
        await using var capturado = NuevoContexto(captura);
        var antes = await ConteosAsync();
        var calculadoAntes = await _contexto.TareosDiarios.AsNoTracking().MaxAsync(t => t.CalculadoEn);

        await Servicio(capturado).ListarAsync(PlantaP01, _noviembre);
        await Servicio(capturado).CompararAsync(v1.Id, v2.Id);
        await new ServicioExportacionTareoHistorico(capturado, new AlcanceSinRestriccion(), new ExportadorReportesExcel())
            .ExportarVersionAsync(v2.Id, "coordinador");

        captura.Sentencias.ShouldNotBeEmpty();
        captura.Sentencias.ShouldAllBe(s => !Regex.IsMatch(s, @"\b(INSERT|UPDATE|DELETE)\b", RegexOptions.IgnoreCase));

        // Solo las tablas de la versión (y su entrega): nada del tareo de trabajo ni del padrón vivo.
        var tablas = captura.Sentencias
            .SelectMany(s => Regex.Matches(s, @"(?:FROM|JOIN)\s+""(\w+)""", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value))
            .Distinct().ToList();
        tablas.ShouldAllBe(
            t => t.StartsWith("version_tareo", StringComparison.Ordinal) || t == "entrega_version_tareo",
            string.Join(",", tablas));

        (await ConteosAsync()).ShouldBe(antes);
        (await _contexto.TareosDiarios.AsNoTracking().MaxAsync(t => t.CalculadoEn)).ShouldBe(calculadoAntes);
    }

    private sealed class CapturaDeSentencias : DbCommandInterceptor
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
