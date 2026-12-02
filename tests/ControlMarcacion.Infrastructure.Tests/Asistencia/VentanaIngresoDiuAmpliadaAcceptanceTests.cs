using Microsoft.Extensions.Logging.Abstractions;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Marcaciones;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Marcaciones;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Asistencia;

/// <summary>
/// Validación de integración de la ampliación de la ventana de ingreso DIU (06:15–07:00),
/// contra el <b>ServicioCalculoTareo real</b> con SQLite en memoria. Cubre atribución,
/// <c>EntradaReal</c>, estado del día, tardanza y ordinarios para las marcas 06:14:59,
/// 06:15:00, 06:24:25 y 06:33:38.
/// </summary>
/// <remarks>
/// Fuera de la ventana (06:14:59) la marca no debe producir una jornada completa; dentro
/// (06:15, 06:24, 06:33) la marca es atribuida al DIU, su hora original se conserva
/// —incluidos los segundos— y el cómputo arranca en 07:00 sin generar HE ni tardanza.
/// </remarks>
public sealed class VentanaIngresoDiuAmpliadaAcceptanceTests : IDisposable
{
    private const long PlantaDetergentes = 1;
    private const long EmpresaConsulting = 1;
    private const long PuestoOperario = 1;
    private const long TipoDocumentoDni = 1;
    private const long TurnoDiurno = 1;

    private static readonly DateOnly ViernesVigencia = new(2026, 11, 6);

    private readonly SqliteConnection conexion;
    private readonly MarcacionDbContext contexto;
    private readonly ServicioCalculoTareo calculo;
    private readonly long aparato;
    private readonly long periodoNov;

    public VentanaIngresoDiuAmpliadaAcceptanceTests()
    {
        conexion = new SqliteConnection("DataSource=:memory:");
        conexion.Open();
        contexto = new MarcacionDbContext(
            new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite(conexion).Options);
        contexto.Database.EnsureCreated();

        var equipo = new EquipoMarcador
        {
            Codigo = "DET-VENT", Nombre = "Detergentes (test ventana)",
            PlantaId = PlantaDetergentes, Activo = true
        };
        contexto.EquiposMarcador.Add(equipo);

        var periodo = new Periodo
        {
            Codigo = "2026-11",
            Nombre = "Noviembre 2026",
            FechaInicio = new DateOnly(2026, 11, 1),
            FechaFin = new DateOnly(2026, 11, 30),
            Estado = EstadoPeriodo.Abierto,
            Activo = true
        };
        contexto.Periodos.Add(periodo);
        contexto.SaveChanges();

        aparato = equipo.Id;
        periodoNov = periodo.Id;

        var opciones = Options.Create(new OpcionesMarcador { DiasAntiguedadMaxima = 100_000 });
        var importacion = new ServicioImportacion(
            contexto,
            new LectorMarcadorAutomatico(
                new LectorTxtZkteco(opciones), new LectorRespaldoZkteco(opciones)),
            opciones,
            new ServicioEquipos(contexto),
            new AlcanceSinRestriccion());

        calculo = new ServicioCalculoTareo(
            contexto, new AlcanceSinRestriccion(), importacion,
            NullLogger<ServicioCalculoTareo>.Instance);
    }

    public void Dispose()
    {
        contexto.Dispose();
        conexion.Dispose();
    }

    /// <summary>
    /// 06:14:59 cae <b>fuera</b> de la ventana (&lt; 06:15). Sin salida que la acompañe,
    /// la marca no puede sostener una jornada: el día no debe quedar como Puntual con
    /// jornada completa. El motor debe declararla fuera de turno o pendiente de validación,
    /// nunca inventar una jornada.
    /// </summary>
    [Fact]
    public async Task M_06_14_59_fuera_de_ventana_no_genera_jornada_completa_sin_otra_evidencia()
    {
        var id = await CrearTrabajadorAsync("29000001", "501");

        // UNA sola marca a las 06:14:59: por debajo del inicio de ventana (06:15:00). No hay
        // salida que la acompañe — lo que probamos es que una marca fuera de ventana no
        // "fabrique" una jornada completa.
        await MarcarAsync("501", ViernesVigencia.ToDateTime(new TimeOnly(6, 14, 59)));

        await calculo.RecalcularPeriodoAsync(periodoNov, "test", CancellationToken.None);

        var dia = await DiaAsync(id, ViernesVigencia);

        // Lo que el requisito prohíbe: declarar jornada completa a partir de una marca
        // excluida sin otra evidencia válida.
        dia.MinutosTrabajados.ShouldBe(0);
        dia.MinutosOrdinarios.ShouldBe(0);
        dia.MinutosExtra25.ShouldBe(0);
        dia.Estado.ShouldNotBe(EstadoTareo.Puntual);
        dia.Estado.ShouldNotBe(EstadoTareo.Tardanza);

        // El motor marca la incidencia correspondiente: la marca está fuera de la ventana
        // del turno, o el día queda sin marcaciones usables. En ambos casos requiere
        // validación: no es una falta silenciosa ni una jornada fabricada.
        (dia.Estado is EstadoTareo.Falta or EstadoTareo.Incompleto or EstadoTareo.PendienteValidacion)
            .ShouldBeTrue($"estado inesperado: {dia.Estado}");
    }

    /// <summary>
    /// 06:15:00 es el primer segundo <b>dentro</b> de la ventana. Con salida a 17:21 arma
    /// jornada ordinaria 576, HE 0, tardanza 0 y la EntradaReal conserva la hora exacta.
    /// </summary>
    [Fact]
    public async Task M_06_15_00_dentro_de_ventana_atribuye_y_computa_desde_las_07_00()
    {
        var id = await CrearTrabajadorAsync("29000002", "502");

        var entrada = ViernesVigencia.ToDateTime(new TimeOnly(6, 15, 0));
        var salida = ViernesVigencia.ToDateTime(new TimeOnly(17, 21, 0));

        await MarcarAsync("502", entrada, salida);

        await calculo.RecalcularPeriodoAsync(periodoNov, "test", CancellationToken.None);

        var dia = await DiaAsync(id, ViernesVigencia);

        dia.EntradaReal.ShouldBe(entrada);
        dia.MinutosTardanza.ShouldBe(0);
        dia.MinutosOrdinarios.ShouldBe(576);
        dia.MinutosExtra25.ShouldBe(0);
        dia.Estado.ShouldBe(EstadoTareo.Puntual);
    }

    /// <summary>
    /// 06:24:25 (minuto y segundos arbitrarios dentro de la ventana): la marca entra al
    /// cálculo, se preserva la precisión y la jornada rinde los 576 ordinarios.
    /// </summary>
    [Fact]
    public async Task M_06_24_25_dentro_de_ventana_preserva_segundos_y_jornada_completa()
    {
        var id = await CrearTrabajadorAsync("29000003", "503");

        var entrada = ViernesVigencia.ToDateTime(new TimeOnly(6, 24, 25));
        await MarcarAsync("503", entrada, ViernesVigencia.ToDateTime(new TimeOnly(17, 21)));

        await calculo.RecalcularPeriodoAsync(periodoNov, "test", CancellationToken.None);

        var dia = await DiaAsync(id, ViernesVigencia);

        dia.EntradaReal.ShouldBe(entrada);
        dia.EntradaReal!.Value.Second.ShouldBe(25);
        dia.MinutosTardanza.ShouldBe(0);
        dia.MinutosOrdinarios.ShouldBe(576);
        dia.MinutosExtra25.ShouldBe(0);
        dia.Estado.ShouldBe(EstadoTareo.Puntual);
    }

    /// <summary>
    /// 06:33:38 (sin la antigua ventana de 15 min estaría fuera; con 45 min es intermedia).
    /// El día es puntual, los segundos se preservan y la EntradaReal apunta al 06:33:38.
    /// </summary>
    [Fact]
    public async Task M_06_33_38_dentro_de_ventana_ampliada_genera_dia_puntual()
    {
        var id = await CrearTrabajadorAsync("29000004", "504");

        var entrada = ViernesVigencia.ToDateTime(new TimeOnly(6, 33, 38));
        await MarcarAsync("504", entrada, ViernesVigencia.ToDateTime(new TimeOnly(17, 21)));

        await calculo.RecalcularPeriodoAsync(periodoNov, "test", CancellationToken.None);

        var dia = await DiaAsync(id, ViernesVigencia);

        dia.EntradaReal.ShouldBe(entrada);
        dia.EntradaReal!.Value.Minute.ShouldBe(33);
        dia.EntradaReal!.Value.Second.ShouldBe(38);
        dia.MinutosTardanza.ShouldBe(0);
        dia.MinutosOrdinarios.ShouldBe(576);
        dia.MinutosExtra25.ShouldBe(0);
        dia.Estado.ShouldBe(EstadoTareo.Puntual);
    }

    // ------------------------------------------------------------------

    private async Task<TareoDiario> DiaAsync(long trabajadorId, DateOnly fecha) =>
        await contexto.TareosDiarios
            .AsNoTracking()
            .FirstAsync(t => t.TrabajadorId == trabajadorId && t.Fecha == fecha);

    private async Task<long> CrearTrabajadorAsync(string documento, string numero)
    {
        var trabajador = new Trabajador
        {
            TipoDocumentoId = TipoDocumentoDni,
            NumeroDocumento = documento,
            ApellidoPaterno = "VENTANA",
            ApellidoMaterno = "DIU",
            Nombres = "OBRERO",
            Sexo = Sexo.Masculino,
            EmpresaId = EmpresaConsulting,
            TipoPlanilla = TipoPlanilla.Obrero,
            PlantaId = PlantaDetergentes,
            PuestoId = PuestoOperario,
            FechaIngreso = new DateOnly(2020, 1, 1)
        };

        trabajador.AsignacionesTurno.Add(new AsignacionTurno
        {
            TurnoId = TurnoDiurno,
            FechaInicio = new DateOnly(2020, 1, 1)
        });

        trabajador.AsignacionesMarcador.Add(new AsignacionMarcador
        {
            EquipoId = aparato,
            IdMarcador = numero,
            FechaInicio = new DateOnly(2020, 1, 1)
        });

        trabajador.AbrirVinculo("prueba");
        contexto.Trabajadores.Add(trabajador);
        await contexto.SaveChangesAsync(CancellationToken.None);
        return trabajador.Id;
    }

    private async Task MarcarAsync(string numero, params DateTime[] momentos)
    {
        var carga = new ImportacionMarcador
        {
            NombreArchivo = $"ventana-{Guid.NewGuid():N}.txt",
            EquipoId = aparato,
            HashContenido = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            FechaCarga = new DateTime(2026, 11, 7, 9, 0, 0),
            CargadoPorUsuario = "test",
            FilasLeidas = momentos.Length,
            FilasInsertadas = momentos.Length
        };
        contexto.Importaciones.Add(carga);
        await contexto.SaveChangesAsync(CancellationToken.None);

        foreach (var m in momentos)
        {
            contexto.MarcacionesCrudas.Add(new MarcacionCruda
            {
                EquipoId = aparato,
                IdMarcador = numero,
                FechaHora = m,
                ImportacionId = carga.Id
            });
        }
        await contexto.SaveChangesAsync(CancellationToken.None);
    }
}
