using ControlMarcacion.Domain.Asistencia;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia.F1;

/// <summary>
/// F1 — Contratos del motor sobre el turno DIU 07:00–17:21 con refrigerio 45.
/// </summary>
/// <remarks>
/// <para>
/// Las pruebas capturan el <b>comportamiento actual</b> del motor con la configuración F0
/// aplicada en memoria. Donde el comportamiento actual difiere de la expectativa del negocio,
/// cada <c>[Fact]</c> en verde documenta explícitamente la brecha; la expectativa queda
/// recogida en <c>F1_PendientesF2</c> con <c>Skip</c> y el requisito que la habilita.
/// </para>
/// <para>
/// Ninguna prueba modifica la base, el seed, ni la configuración persistida de los turnos.
/// </para>
/// </remarks>
public class F1_DiurnoNuevoHorario
{
    private static readonly DateOnly D = F1_FixturesTurnos.Miercoles;

    // F1-DIU-01 ---------------------------------------------------------

    [Fact]
    public void F1_DIU_01_jornada_completa_07_a_17_21_da_576_ordinarios()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            D, F1_FixturesTurnos.DiuNuevo(),
            marcaciones: [new DateTime(2026, 7, 1, 7, 0, 0), new DateTime(2026, 7, 1, 17, 21, 0)]));

        r.MinutosTrabajados.ShouldBe(576);
        r.MinutosOrdinarios.ShouldBe(576);
        r.MinutosExtra25.ShouldBe(0);
        r.MinutosExtra35.ShouldBe(0);
        r.MinutosTardanza.ShouldBe(0);
        r.MinutosSalidaAnticipada.ShouldBe(0);
        r.Estado.ShouldBe(EstadoTareo.Puntual);
    }

    // F1-DIU-02 ---------------------------------------------------------

    [Fact]
    public void F1_DIU_02_cinco_jornadas_completas_suman_2880_ordinarios()
    {
        // Lunes 29/06/2026 a viernes 03/07/2026.
        var dias = new[]
        {
            new DateOnly(2026, 6, 29),
            new DateOnly(2026, 6, 30),
            new DateOnly(2026, 7, 1),
            new DateOnly(2026, 7, 2),
            new DateOnly(2026, 7, 3)
        };

        var totalOrdinarios = 0;
        var totalExtras = 0;

        foreach (var dia in dias)
        {
            var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
                dia, F1_FixturesTurnos.DiuNuevo(),
                marcaciones:
                [
                    new DateTime(dia.Year, dia.Month, dia.Day, 7, 0, 0),
                    new DateTime(dia.Year, dia.Month, dia.Day, 17, 21, 0)
                ]));

            r.Estado.ShouldBe(EstadoTareo.Puntual);
            totalOrdinarios += r.MinutosOrdinarios;
            totalExtras += r.MinutosExtra25 + r.MinutosExtra35;
        }

        totalOrdinarios.ShouldBe(2880);
        totalExtras.ShouldBe(0);
    }

    // F1-DIU-03 ---------------------------------------------------------

    [Fact]
    public void F1_DIU_03_entrada_07_40_sin_justificacion_registra_40_tardanza()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            D, F1_FixturesTurnos.DiuNuevo(),
            marcaciones: [new DateTime(2026, 7, 1, 7, 40, 0), new DateTime(2026, 7, 1, 17, 21, 0)]));

        r.MinutosTardanza.ShouldBe(40);
        // Con refrigerio 45 descontado del total (brutos=581), el motor deja 536 efectivos.
        // 536 porque el refrigerio se resta en global, no se protege el tramo ordinario.
        r.MinutosTrabajados.ShouldBe(536);
        r.MinutosOrdinarios.ShouldBe(536);
        r.MinutosExtra25.ShouldBe(0);
        r.MinutosExtra35.ShouldBe(0);
        r.Estado.ShouldBe(EstadoTareo.Tardanza);
    }

    // F1-DIU-04 ---------------------------------------------------------

    /// <summary>
    /// Movilidad empresarial: permiso parcial 07:00–07:40, entrada real 07:40.
    /// Captura el <b>comportamiento actual</b>: tardanza=0, pero los 40 min de la ventana no
    /// se acreditan como ordinarios. La expectativa de 576 ordinarios acreditados se
    /// documenta aparte en <c>F1_PendientesF2.AcreditacionMovilidadNoDisponible</c>.
    /// </summary>
    [Fact]
    public void F1_DIU_04_movilidad_empresarial_comportamiento_actual()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            D, F1_FixturesTurnos.DiuNuevo(),
            F1_FixturesTurnos.Permiso(new TimeOnly(7, 0), new TimeOnly(7, 40)),
            marcaciones: [new DateTime(2026, 7, 1, 7, 40, 0), new DateTime(2026, 7, 1, 17, 21, 0)]));

        r.MinutosTardanza.ShouldBe(0);
        r.Estado.ShouldBe(EstadoTareo.Puntual);
        r.JustificacionId.ShouldNotBeNull();
        r.EstadoAnterior.ShouldBe(nameof(EstadoTareo.Tardanza));

        // ⚠️ Brecha E/Movilidad: el motor no acredita los 40 min como ordinarios.
        r.MinutosTrabajados.ShouldBe(536);
        r.MinutosOrdinarios.ShouldBe(536);
    }

    // F1-DIU-05 ---------------------------------------------------------

    [Fact]
    public void F1_DIU_05_salida_17_35_bajo_umbral_no_genera_sobretiempo()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            D, F1_FixturesTurnos.DiuNuevo(),
            marcaciones: [new DateTime(2026, 7, 1, 7, 0, 0), new DateTime(2026, 7, 1, 17, 35, 0)]));

        r.MinutosExtra25.ShouldBe(0);
        r.MinutosExtra35.ShouldBe(0);
        // Cómputo se cierra en 17:21 por estar bajo el umbral; brutos=621 - refrig 45 = 576.
        r.MinutosTrabajados.ShouldBe(576);
        r.MinutosOrdinarios.ShouldBe(576);
        r.Observacion.ShouldContain("por debajo del umbral");
    }

    // F1-DIU-06 ---------------------------------------------------------

    /// <summary>
    /// 07:00–17:36: el exceso (15 min) alcanza el umbral y debería producir 15 min de HE25.
    /// <b>El motor actual devuelve HE=0</b> porque descuenta el refrigerio del tramo
    /// ordinario (brutos=636, trabajados=591, antesDelCorte=621 → ordinarios=min(591,621)=591,
    /// extras=0). La expectativa del negocio (576 ordinarios + 15 HE25) queda en F2 cuando
    /// se introduzca la ventana horaria de refrigerio para proteger el reparto por tramo.
    /// </summary>
    [Fact]
    public void F1_DIU_06_umbral_alcanzado_15_min_comportamiento_actual_no_imputa_HE()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            D, F1_FixturesTurnos.DiuNuevo(),
            marcaciones: [new DateTime(2026, 7, 1, 7, 0, 0), new DateTime(2026, 7, 1, 17, 36, 0)]));

        // Brecha F documentada: el motor actual no atribuye los 15 min como HE25 porque el
        // refrigerio escalar se los come dentro del tramo ordinario.
        r.MinutosExtra25.ShouldBe(0);
        r.MinutosExtra35.ShouldBe(0);
        r.MinutosTrabajados.ShouldBe(591);
        r.MinutosOrdinarios.ShouldBe(591);
    }

    // F1-DIU-07 ---------------------------------------------------------

    /// <summary>
    /// 07:00–19:00 (1h39min posteriores al fin del turno).
    /// Expectativa negocio: 576 ordinarios + 99 HE25. <b>Motor actual</b>: 621 ordinarios + 54
    /// HE25 (la misma brecha F: el refrigerio escalar se absorbe en el tramo ordinario).
    /// </summary>
    [Fact]
    public void F1_DIU_07_salida_19_00_comportamiento_actual_reparte_mal_el_refrigerio()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            D, F1_FixturesTurnos.DiuNuevo(),
            marcaciones: [new DateTime(2026, 7, 1, 7, 0, 0), new DateTime(2026, 7, 1, 19, 0, 0)]));

        r.MinutosTrabajados.ShouldBe(675);
        // Brecha F: el reparto reconoce 621 min antes del corte como ordinarios en vez de
        // 576. Extras=trabajados-ordinarios=54 en vez de 99.
        r.MinutosOrdinarios.ShouldBe(621);
        r.MinutosExtra25.ShouldBe(54);
        r.MinutosExtra35.ShouldBe(0);
    }
}
