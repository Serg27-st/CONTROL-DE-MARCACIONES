using Microsoft.Extensions.Logging.Abstractions;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Marcaciones;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Marcaciones;

/// <summary>
/// Una carga anulada conserva sus marcaciones pero el motor deja de contarlas.
/// </summary>
/// <remarks>
/// Es la prueba que de verdad importa de la anulación: marcar el flag no sirve de nada si
/// el cálculo sigue leyendo esas filas. Se comprueba sobre la base, no sobre el dominio,
/// porque el filtro vive en la consulta.
/// </remarks>
public sealed class CargaAnuladaNoCuentaTests : IDisposable
{
    private const long PlantaP01 = 3;
    private const long PuestoOperario = 1;
    private const long EmpresaOutsourcing = 2;
    private const long TipoDocumentoDni = 1;
    private const long PeriodoJulio2026 = 1;
    private const long TurnoDiurno = 1;

    // Sobre SQLite en memoria y no InMemory: RecalcularPeriodoAsync escribe dentro de una transacción SQLite
    // (EjecutarEscrituraSqliteAsync) y el proveedor InMemory no admite los métodos relacionales (F5-C3.2).
    private readonly SqliteConnection conexion = new("Data Source=:memory:");
    private readonly MarcacionDbContext contexto;
    private readonly ServicioCalculoTareo servicio;

    /// <summary>Aparato de las marcaciones de prueba: se crea aquí porque sobre SQLite la clave foránea se exige.</summary>
    private readonly long equipoDePrueba;

    public CargaAnuladaNoCuentaTests()
    {
        conexion.Open();
        var opciones = new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseSqlite(conexion)
            .Options;

        contexto = new MarcacionDbContext(opciones);
        contexto.Database.EnsureCreated();

        var equipo = new EquipoMarcador { Codigo = "P01-AN", Nombre = "Planta 1 anulaciones", PlantaId = PlantaP01, Activo = true };
        contexto.EquiposMarcador.Add(equipo);
        contexto.SaveChanges();
        equipoDePrueba = equipo.Id;

        servicio = new ServicioCalculoTareo(contexto, new AlcanceSinRestriccion(), CoberturaDePrueba.TodoCargado(), NullLogger<ServicioCalculoTareo>.Instance);
    }

    public void Dispose()
    {
        contexto.Dispose();
        conexion.Dispose();
    }

    [Fact]
    public async Task Las_marcaciones_de_una_carga_anulada_no_producen_jornada()
    {
        var trabajadorId = await CrearTrabajadorAsync();
        var cargaId = await CrearCargaAsync(anulada: false);

        // Miércoles 1 de julio, jornada de 07:00 a 19:00.
        await CrearMarcacionesAsync(trabajadorId, cargaId,
            new DateTime(2026, 7, 1, 7, 0, 0), new DateTime(2026, 7, 1, 19, 0, 0));

        var conCarga = await servicio.RecalcularPeriodoAsync(PeriodoJulio2026, "test", CancellationToken.None);
        conCarga.ShouldNotBeNull();

        var diaCalculado = await contexto.TareosDiarios
            .AsNoTracking()
            .FirstAsync(t => t.TrabajadorId == trabajadorId && t.Fecha == new DateOnly(2026, 7, 1));

        diaCalculado.MinutosTrabajados.ShouldBe(720);

        // Se anula la carga y se recalcula: la marcación sigue en la base, pero el día
        // deja de tener jornada.
        var carga = await contexto.Importaciones.FirstAsync(i => i.Id == cargaId);
        carga.Anular("Archivo equivocado", "coordinador", new DateTime(2026, 8, 11, 12, 0, 0));
        await contexto.SaveChangesAsync(CancellationToken.None);

        await servicio.RecalcularPeriodoAsync(PeriodoJulio2026, "test", CancellationToken.None);

        var trasAnular = await contexto.TareosDiarios
            .AsNoTracking()
            .FirstAsync(t => t.TrabajadorId == trabajadorId && t.Fecha == new DateOnly(2026, 7, 1));

        trasAnular.MinutosTrabajados.ShouldBe(0);

        // Y lo esencial: NO se borró nada.
        (await contexto.MarcacionesCrudas.CountAsync()).ShouldBe(2);
    }

    [Fact]
    public async Task Reactivar_la_carga_devuelve_la_jornada()
    {
        var trabajadorId = await CrearTrabajadorAsync();
        var cargaId = await CrearCargaAsync(anulada: true);

        await CrearMarcacionesAsync(trabajadorId, cargaId,
            new DateTime(2026, 7, 1, 7, 0, 0), new DateTime(2026, 7, 1, 19, 0, 0));

        await servicio.RecalcularPeriodoAsync(PeriodoJulio2026, "test", CancellationToken.None);

        var anulada = await contexto.TareosDiarios
            .AsNoTracking()
            .FirstAsync(t => t.TrabajadorId == trabajadorId && t.Fecha == new DateOnly(2026, 7, 1));

        anulada.MinutosTrabajados.ShouldBe(0);

        var carga = await contexto.Importaciones.FirstAsync(i => i.Id == cargaId);
        carga.Reactivar("coordinador");
        await contexto.SaveChangesAsync(CancellationToken.None);

        await servicio.RecalcularPeriodoAsync(PeriodoJulio2026, "test", CancellationToken.None);

        var reactivada = await contexto.TareosDiarios
            .AsNoTracking()
            .FirstAsync(t => t.TrabajadorId == trabajadorId && t.Fecha == new DateOnly(2026, 7, 1));

        reactivada.MinutosTrabajados.ShouldBe(720);
    }

    // ------------------------------------------------------------------

    private async Task<long> CrearTrabajadorAsync()
    {
        var trabajador = new Trabajador
        {
            TipoDocumentoId = TipoDocumentoDni,
            NumeroDocumento = "44444441",
            ApellidoPaterno = "PRUEBA",
            ApellidoMaterno = "TEST",
            Nombres = "ANULACION",
            Sexo = Sexo.Masculino,
            EmpresaId = EmpresaOutsourcing,
            TipoPlanilla = TipoPlanilla.Obrero,
            PlantaId = PlantaP01,
            PuestoId = PuestoOperario,
            FechaIngreso = new DateOnly(2020, 1, 1)
        };

        trabajador.AsignacionesTurno.Add(new AsignacionTurno
        {
            TurnoId = TurnoDiurno,
            FechaInicio = new DateOnly(2020, 1, 1)
        });

        trabajador.AbrirVinculo("prueba");
        await contexto.Trabajadores.AddAsync(trabajador, CancellationToken.None);
        await contexto.SaveChangesAsync(CancellationToken.None);

        return trabajador.Id;
    }

    private async Task<long> CrearCargaAsync(bool anulada)
    {
        var carga = new ImportacionMarcador
        {
            // Sobre SQLite la clave foránea al aparato se exige de verdad (InMemory no lo hacía).
            EquipoId = equipoDePrueba,
            NombreArchivo = "prueba.txt",
            HashContenido = new string('b', 64),
            FechaCarga = new DateTime(2026, 8, 1, 9, 0, 0),
            CargadoPorUsuario = "test",
            FilasLeidas = 2,
            FilasInsertadas = 2,
            Anulada = anulada,
            MotivoAnulacion = anulada ? "Carga de prueba" : null
        };

        await contexto.Importaciones.AddAsync(carga, CancellationToken.None);
        await contexto.SaveChangesAsync(CancellationToken.None);

        return carga.Id;
    }

    private async Task CrearMarcacionesAsync(long trabajadorId, long cargaId, params DateTime[] momentos)
    {
        await AsegurarNumeroAsignadoAsync(trabajadorId);

        foreach (var momento in momentos)
        {
            await contexto.MarcacionesCrudas.AddAsync(new MarcacionCruda
            {
                EquipoId = equipoDePrueba,
                IdMarcador = NumeroDe(trabajadorId),
                FechaHora = momento,
                ImportacionId = cargaId
            }, CancellationToken.None);
        }

        await contexto.SaveChangesAsync(CancellationToken.None);
    }

    /// <summary>Número de cada trabajador en el aparato de prueba: uno distinto por persona.</summary>
    private static string NumeroDe(long trabajadorId) => trabajadorId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// La marcación se atribuye al calcular, por el número que el trabajador tiene en el
    /// aparato: sin esta asignación sus marcaciones no serían de nadie.
    /// </summary>
    private async Task AsegurarNumeroAsignadoAsync(long trabajadorId)
    {
        if (await contexto.AsignacionesMarcador.AnyAsync(a => a.TrabajadorId == trabajadorId, CancellationToken.None))
        {
            return;
        }

        await contexto.AsignacionesMarcador.AddAsync(new AsignacionMarcador
        {
            TrabajadorId = trabajadorId,
            EquipoId = equipoDePrueba,
            IdMarcador = NumeroDe(trabajadorId),
            FechaInicio = new DateOnly(2020, 1, 1)
        }, CancellationToken.None);

        await contexto.SaveChangesAsync(CancellationToken.None);
    }
}
