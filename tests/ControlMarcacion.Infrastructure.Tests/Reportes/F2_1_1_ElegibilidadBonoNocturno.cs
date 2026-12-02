using ControlMarcacion.Application.Reportes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Reportes;

/// <summary>
/// Regresión temporal del resumen: nocturnidad sin valorización salarial.
/// </summary>
/// <remarks>
/// La clasificación de la jornada puede cambiar, pero el resumen siempre conserva los
/// minutos nocturnos físicos y no requiere sueldo para informarlos.
/// </remarks>
public sealed class F2_1_1_ElegibilidadBonoNocturno : IDisposable
{
    private const long PlantaP01 = 3;
    private const long AreaProduccion = 3;
    private const long SeccionGeneral = 3;
    private const long PuestoOperario = 1;
    private const long EmpresaOutsourcing = 2;
    private const long TipoDocumentoDni = 1;
    private const long PeriodoJulio2026 = 1;

    private readonly MarcacionDbContext contexto;
    private readonly ServicioReportes servicio;

    public F2_1_1_ElegibilidadBonoNocturno()
    {
        var opciones = new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        contexto = new MarcacionDbContext(opciones);
        contexto.Database.EnsureCreated();
        servicio = new ServicioReportes(contexto, new AlcanceSinRestriccion());
    }

    public void Dispose()
    {
        contexto.Dispose();
    }

    // F2.1.1-B1 ----------------------------------------------------------

    [Fact]
    public async Task B1_jornada_ordinaria_nocturna_conserva_minutos()
    {
        var t = await CrearTrabajadorAsync("71111111", "ORD", "NOCTURNO");
        await AgregarTareoAsync(t, new DateOnly(2026, 7, 15),
            minutosOrdinarios: 480, minutosNocturnos: 300,
            tipoDiaNoLaborable: TipoDiaNoLaborable.Ninguno);

        var resumen = await servicio.ResumenTareoAsync(Filtro(), CancellationToken.None);
        resumen.Single(r => r.TrabajadorId == t).MinutosNocturnos.ShouldBe(300);
    }

    // F2.1.1-B2 ----------------------------------------------------------

    [Fact]
    public async Task B2_sabado_extraordinario_conserva_nocturnos_sin_sueldo()
    {
        var t = await CrearTrabajadorAsync("72222222", "EXT", "SABADO");
        // Un sábado extraordinario con nocturnos pero ordinarios=0: todo es HE/HE100.
        await AgregarTareoAsync(t, new DateOnly(2026, 7, 4),
            minutosOrdinarios: 0, minutosNocturnos: 300,
            tipoDiaNoLaborable: TipoDiaNoLaborable.Ninguno);

        var resumen = await servicio.ResumenTareoAsync(Filtro(), CancellationToken.None);
        resumen.Single(r => r.TrabajadorId == t).MinutosNocturnos.ShouldBe(300);
    }

    // F2.1.1-B3 ----------------------------------------------------------

    [Fact]
    public async Task B3_feriado_trabajado_conserva_nocturnos_sin_sueldo()
    {
        var t = await CrearTrabajadorAsync("73333333", "FER", "TRABAJADO");
        await AgregarTareoAsync(t, new DateOnly(2026, 7, 28),
            minutosOrdinarios: 480, minutosNocturnos: 120,
            tipoDiaNoLaborable: TipoDiaNoLaborable.Feriado);

        var resumen = await servicio.ResumenTareoAsync(Filtro(), CancellationToken.None);
        resumen.Single(r => r.TrabajadorId == t).MinutosNocturnos.ShouldBe(120);
    }

    // F2.1.1-B4 ----------------------------------------------------------

    [Fact]
    public async Task B4_descanso_dominical_conserva_nocturnos_sin_sueldo()
    {
        var t = await CrearTrabajadorAsync("74444444", "DOM", "TRABAJADO");
        await AgregarTareoAsync(t, new DateOnly(2026, 7, 26),
            minutosOrdinarios: 0, minutosNocturnos: 200,
            tipoDiaNoLaborable: TipoDiaNoLaborable.DescansoSemanal);

        var resumen = await servicio.ResumenTareoAsync(Filtro(), CancellationToken.None);
        resumen.Single(r => r.TrabajadorId == t).MinutosNocturnos.ShouldBe(200);
    }

    // F2.1.1-B5 ----------------------------------------------------------

    [Fact]
    public async Task B5_jornada_incompleta_conserva_nocturnos_sin_sueldo()
    {
        var t = await CrearTrabajadorAsync("75555555", "INCOMP", "LETA");
        // Jornada incompleta: hubo marca pero no armó jornada. Ordinarios=0, nocturnos=60.
        // Es el caso rector del hallazgo: el motor registra nocturnos físicos pero el día
        // no es elegible para el piso empresarial porque no hubo jornada ordinaria.
        await AgregarTareoAsync(t, new DateOnly(2026, 7, 17),
            minutosOrdinarios: 0, minutosNocturnos: 60,
            tipoDiaNoLaborable: TipoDiaNoLaborable.Ninguno);

        var resumen = await servicio.ResumenTareoAsync(Filtro(), CancellationToken.None);
        resumen.Single(r => r.TrabajadorId == t).MinutosNocturnos.ShouldBe(60);
    }

    // ------------------------------------------------------------------

    private static FiltroReporte Filtro() => new()
    {
        PeriodoId = PeriodoJulio2026
    };

    private async Task<long> CrearTrabajadorAsync(string documento, string apellido, string nombre)
    {
        var t = new Trabajador
        {
            TipoDocumentoId = TipoDocumentoDni,
            NumeroDocumento = documento,
            ApellidoPaterno = apellido,
            ApellidoMaterno = "F2.1.1",
            Nombres = nombre,
            EmpresaId = EmpresaOutsourcing,
            PlantaId = PlantaP01,
            AreaId = AreaProduccion,
            SeccionId = SeccionGeneral,
            PuestoId = PuestoOperario,
            FechaIngreso = new DateOnly(2026, 1, 1),
            Activo = true
        };
        t.AbrirVinculo("f2.1.1");
        await contexto.Trabajadores.AddAsync(t);
        await contexto.SaveChangesAsync();
        return t.Id;
    }

    private async Task AgregarTareoAsync(
        long trabajadorId, DateOnly fecha,
        int minutosOrdinarios, int minutosNocturnos,
        TipoDiaNoLaborable tipoDiaNoLaborable)
    {
        await contexto.TareosDiarios.AddAsync(new TareoDiario
        {
            PeriodoId = PeriodoJulio2026,
            TrabajadorId = trabajadorId,
            Fecha = fecha,
            EntradaReal = fecha.ToDateTime(new TimeOnly(19, 0)),
            SalidaReal = fecha.AddDays(1).ToDateTime(new TimeOnly(5, 21)),
            MinutosTrabajados = minutosOrdinarios + minutosNocturnos,
            MinutosOrdinarios = minutosOrdinarios,
            MinutosNocturnos = minutosNocturnos,
            TipoDiaNoLaborable = tipoDiaNoLaborable,
            Estado = minutosOrdinarios > 0 ? EstadoTareo.Puntual : EstadoTareo.Incompleto,
            CalculadoEn = DateTime.Now
        });
        await contexto.SaveChangesAsync();
    }
}
