using System.Net;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Web.Tests.Cuadrillas;

public sealed partial class ProgramacionCuadrillaMvcTests
{
    [Fact]
    public async Task C4_confirmacion_C3_calcula_las_21_personas_y_fechas_fuera_de_la_muestra()
    {
        await using var escenario = await EscenarioMvc.CrearAsync();
        await escenario.IniciarSesionAsync();
        using var alcance = escenario.CrearScope();
        var db = alcance.ServiceProvider.GetRequiredService<MarcacionDbContext>();
        var servicio = alcance.ServiceProvider.GetRequiredService<IServicioCuadrillas>();
        var inicio = new DateOnly(2026, 10, 5);
        await SembrarRotacionC3(servicio, escenario.CuadrillaId, inicio, 1);
        var personas = Enumerable.Range(1, 21).Select(i => TrabajadorDePrueba(Id(74000200 + i), 1)).ToList();
        foreach (var persona in personas)
        {
            persona.AsignacionesTurno.Add(new AsignacionTurno { CuadrillaId = escenario.CuadrillaId, FechaInicio = inicio });
        }
        var periodo = new Periodo
        {
            Codigo = "C4-OCT", Nombre = "Octubre C4", FechaInicio = new DateOnly(2026, 10, 1),
            FechaFin = new DateOnly(2026, 10, 31)
        };
        db.AddRange(personas);
        db.Add(periodo);
        await db.SaveChangesAsync();
        var ruta = $"/Cuadrillas/Programar/{escenario.CuadrillaId}";
        var token = ExtraerAntiforgery(await escenario.Cliente.GetStringAsync(ruta));
        var operacion = RotacionC3(escenario.CuadrillaId, "Temporal", "2026-10-12", "2026-10-31", "2");
        using var revision = await PostC3(escenario.Cliente, ruta, token, operacion);
        var html = await HtmlC3(revision);
        html.ShouldContain("hasta 14 días y 20 personas");
        var tabla = html.IndexOf("Comparación de turnos de la propuesta", StringComparison.Ordinal);
        tabla.ShouldBeGreaterThan(0);
        html[tabla..].ShouldNotContain(personas[^1].NumeroDocumento);
        html[tabla..].ShouldNotContain("29/10/2026");
        using var aplicada = await PostC3(escenario.Cliente, ruta, token, operacion, ExtraerComprobante(html));
        aplicada.StatusCode.ShouldBe(HttpStatusCode.Redirect);

        await alcance.ServiceProvider.GetRequiredService<IServicioCalculoTareo>().RecalcularPeriodoAsync(periodo.Id, "prueba");
        var fueraDeMuestra = new DateOnly(2026, 10, 29);
        var ids = personas.Select(p => p.Id).ToArray();
        var calculados = await db.TareosDiarios.AsNoTracking().Where(t => ids.Contains(t.TrabajadorId)
            && t.Fecha == fueraDeMuestra && t.TurnoId == 2).Select(t => t.TrabajadorId).ToListAsync();
        calculados.Order().ShouldBe(ids.Order());
    }
}
