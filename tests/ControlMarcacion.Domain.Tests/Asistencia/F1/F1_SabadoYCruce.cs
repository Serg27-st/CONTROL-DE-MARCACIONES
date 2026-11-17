using ControlMarcacion.Domain.Asistencia;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia.F1;

/// <summary>
/// F1 — Contratos sobre el trabajo adicional del sábado y el cruce sábado→domingo.
/// </summary>
/// <remarks>
/// El sábado está incluido en <c>DiasAplicables=LunesASabado</c> para DIU y NOC. Sin
/// autorización de recuperación (pendiente F2), el reparto actual trata todo lo trabajado en
/// sábado como HE25 (primeras 120 min) + HE35 (resto), y lo que entra en domingo a partir
/// de las 00:00 como HE100. Ningún minuto físico se duplica.
/// </remarks>
public class F1_SabadoYCruce
{
    // F1-SAB-01 ---------------------------------------------------------

    [Fact]
    public void F1_SAB_01_sabado_07_a_15_con_refrigerio_45_da_435_efectivos()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            F1_FixturesTurnos.Sabado, F1_FixturesTurnos.DiuNuevo(),
            marcaciones:
            [
                new DateTime(2026, 7, 4, 7, 0, 0),
                new DateTime(2026, 7, 4, 15, 0, 0)
            ]));

        r.MinutosTrabajados.ShouldBe(435);
        r.MinutosOrdinarios.ShouldBe(0);
        r.MinutosExtra25.ShouldBe(120);
        r.MinutosExtra35.ShouldBe(315);
        r.MinutosExtra100.ShouldBe(0);
        // F2.1: sábado extraordinario reparte todo como HE desde el primer minuto. No hay
        // HoraFin oficial que la salida de 15:00 pueda contradecir, así que la salida
        // anticipada se suprime a propósito (antes de F2.1 este test afirmaba 141 min).
        r.MinutosSalidaAnticipada.ShouldBe(0);
    }

    // F1-SAB-02 ---------------------------------------------------------

    /// <summary>
    /// 07:00–15:21 = 501 brutos → 456 efectivos tras refrigerio 45. Nunca 480.
    /// </summary>
    [Fact]
    public void F1_SAB_02_sabado_07_a_15_21_da_456_efectivos_no_480()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            F1_FixturesTurnos.Sabado, F1_FixturesTurnos.DiuNuevo(),
            marcaciones:
            [
                new DateTime(2026, 7, 4, 7, 0, 0),
                new DateTime(2026, 7, 4, 15, 21, 0)
            ]));

        r.MinutosTrabajados.ShouldBe(456);
        r.MinutosExtra25.ShouldBe(120);
        r.MinutosExtra35.ShouldBe(336);
    }

    // F1-SAB-03 ---------------------------------------------------------

    /// <summary>
    /// Sábado 19:00 → domingo 05:21 con NOC. Refrigerio 45 global (sin ventana horaria
    /// todavía). El reparto físico separa en 00:00: tramo sábado 300 min → HE25/HE35; tramo
    /// domingo 276 min → HE100. MinutosNocturnos cuenta la franja 22:00–06:00 sin descontar
    /// el refrigerio (brecha F: 441 actual vs 426 esperado si el refrigerio cayera 21:30–22:15).
    /// </summary>
    [Fact]
    public void F1_SAB_03_sabado_nocturno_que_cruza_a_domingo_separa_tramos_economicos()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            F1_FixturesTurnos.Sabado, F1_FixturesTurnos.NocNuevo(),
            marcaciones:
            [
                new DateTime(2026, 7, 4, 19, 0, 0),
                new DateTime(2026, 7, 5, 5, 21, 0)
            ]));

        r.MinutosTrabajados.ShouldBe(576);
        r.MinutosOrdinarios.ShouldBe(0);
        r.MinutosExtra25.ShouldBe(120);
        r.MinutosExtra35.ShouldBe(180);
        // HE100 derivado: 576 - 0 - 120 - 180 = 276.
        r.MinutosExtra100.ShouldBe(276);

        // Nocturnos físicos: 22:00 sábado → 05:21 domingo = 441 min.
        // Brecha F: no se resta el refrigerio del tramo nocturno.
        r.MinutosNocturnos.ShouldBe(441);
    }
}
