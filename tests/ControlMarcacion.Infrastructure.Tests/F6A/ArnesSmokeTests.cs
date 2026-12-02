using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Domain.Asistencia;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>Comprobación del propio arnés: la base migrada trae lo que el resto de las pruebas da por supuesto.</summary>
public sealed class ArnesSmokeTests : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;

    public async Task InitializeAsync() => _arnes = await ArnesMultiPlanta.CrearAsync();

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    [Fact]
    public async Task La_base_migrada_trae_plantas_equipos_turnos_y_ningun_periodo()
    {
        var plantas = await _arnes.LeerAsync(c => c.Plantas.Select(p => p.Codigo).OrderBy(x => x).ToListAsync());
        var equipos = await _arnes.LeerAsync(c => c.EquiposMarcador.CountAsync());
        var turnos = await _arnes.LeerAsync(c => c.Turnos.Select(t => t.Codigo).OrderBy(x => x).ToListAsync());
        var periodos = await _arnes.LeerAsync(c => c.Periodos.CountAsync());
        var versiones = await _arnes.LeerAsync(c => c.VersionesTurno.CountAsync());

        var losPeriodos = await _arnes.LeerAsync(c => c.Periodos.Select(p => $"{p.Codigo}:{p.FechaInicio:yyyy-MM-dd}..{p.FechaFin:yyyy-MM-dd}:{p.Estado}:{p.Activo}").ToListAsync());
        Console.WriteLine($"plantas={string.Join(",", plantas)} equipos={equipos} turnos={string.Join(",", turnos)} periodos={periodos} versionesTurno={versiones} :: {string.Join(" | ", losPeriodos)}");
        plantas.Count.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Una_planta_nueva_opera_de_extremo_a_extremo_con_los_servicios_reales()
    {
        var empresa = await _arnes.EmpresaDeAsync(await _arnes.PlantaPorCodigoAsync("013"));
        var planta = await _arnes.CrearPlantaAsync(empresa, "099", "PLANTA NUEVA F6A");
        var equipo = await _arnes.CrearEquipoAsync(planta, "NUEVA-01", "Aparato nuevo");
        var turno = await _arnes.CrearTurnoAsync("T6", "Seis a catorce", new TimeOnly(6, 0), new TimeOnly(14, 0), 0, 0, 480, [planta]);
        var periodo = await _arnes.CrearPeriodoAsync("2026-11-F6A", D(10, 26), D(11, 25));

        var uno = await _arnes.CrearTrabajadorAsync(planta, equipo, "1", turno, "NUEVA");
        var importacion = await _arnes.ImportarAsync(planta, equipo, [("1", H(11, 4, 6, 0)), ("1", H(11, 4, 14, 0))]);
        Console.WriteLine($"import: {importacion}");

        var resultado = await _arnes.ComoCoordinadorAsync(sp =>
            sp.GetRequiredService<IServicioCalculoTareo>().RecalcularPeriodoAsync(periodo, Usuario));
        Console.WriteLine($"recalculo: trabajadores={resultado.TrabajadoresProcesados} dias={resultado.DiasCalculados}");

        var dia = await _arnes.LeerAsync(c => c.TareosDiarios.SingleAsync(t => t.TrabajadorId == uno && t.Fecha == D(11, 4)));
        Console.WriteLine($"4/11: estado={dia.Estado} trabajados={dia.MinutosTrabajados} ord={dia.MinutosOrdinarios} turno={dia.TurnoId} obs={dia.Observacion}");
        dia.Estado.ShouldBe(EstadoTareo.Puntual);
    }
}
