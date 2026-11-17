using ControlMarcacion.Domain.Asistencia;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia.F1;

/// <summary>
/// F1 — Contratos del motor sobre el turno NOC 19:00–05:21 con refrigerio 45.
/// </summary>
/// <remarks>
/// La jornada se imputa al día de inicio aunque cierre al siguiente. Las fechas son literales
/// (lunes 29/06/2026 → sábado 04/07/2026 para cinco jornadas de L–V). Los nocturnos en
/// franja 22:00–06:00 se calculan sin descontar el refrigerio, que es la brecha F que F2
/// resolverá (ver <c>F1_PendientesF2</c>).
/// </remarks>
public class F1_NocturnoNuevoHorario
{
    // F1-NOC-01 ---------------------------------------------------------

    [Fact]
    public void F1_NOC_01_jornada_completa_19_a_05_21_del_dia_siguiente_576_ordinarios()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            F1_FixturesTurnos.Miercoles, F1_FixturesTurnos.NocNuevo(),
            marcaciones:
            [
                new DateTime(2026, 7, 1, 19, 0, 0),
                new DateTime(2026, 7, 2, 5, 21, 0)
            ]));

        r.MinutosTrabajados.ShouldBe(576);
        r.MinutosOrdinarios.ShouldBe(576);
        r.MinutosExtra25.ShouldBe(0);
        r.MinutosExtra35.ShouldBe(0);
        r.MinutosTardanza.ShouldBe(0);
        r.Estado.ShouldBe(EstadoTareo.Puntual);

        // Nocturnos físicos: 22:00 → 05:21 = 441 min. El motor no descuenta el refrigerio
        // del tramo nocturno (brecha F documentada en F1_PendientesF2).
        r.MinutosNocturnos.ShouldBe(441);
    }

    // F1-NOC-02 ---------------------------------------------------------

    [Fact]
    public void F1_NOC_02_cinco_jornadas_nocturnas_L_a_V_suman_2880_ordinarios()
    {
        // Entrada lunes 29/06 19:00 → salida martes 30/06 05:21, y así hasta viernes.
        var inicios = new[]
        {
            new DateOnly(2026, 6, 29),
            new DateOnly(2026, 6, 30),
            new DateOnly(2026, 7, 1),
            new DateOnly(2026, 7, 2),
            new DateOnly(2026, 7, 3)
        };

        var totalOrdinarios = 0;

        foreach (var dia in inicios)
        {
            var finDia = dia.AddDays(1);
            var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
                dia, F1_FixturesTurnos.NocNuevo(),
                marcaciones:
                [
                    new DateTime(dia.Year, dia.Month, dia.Day, 19, 0, 0),
                    new DateTime(finDia.Year, finDia.Month, finDia.Day, 5, 21, 0)
                ]));

            r.Estado.ShouldBe(EstadoTareo.Puntual);
            totalOrdinarios += r.MinutosOrdinarios;
        }

        totalOrdinarios.ShouldBe(2880);
    }
}
