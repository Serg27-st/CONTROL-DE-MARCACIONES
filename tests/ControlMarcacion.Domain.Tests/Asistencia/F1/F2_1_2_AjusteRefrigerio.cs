using ControlMarcacion.Domain.Asistencia;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia.F1;

/// <summary>
/// F2.1.2 — El motor respeta el ajuste manual del refrigerio (0–45) y reemplaza el
/// descuento automático sin duplicarlo.
/// </summary>
public class F2_1_2_AjusteRefrigerio
{
    private static readonly DateOnly D = F1_FixturesTurnos.Miercoles;

    // F2.1.2-01 ----------------------------------------------------------

    [Fact]
    public void A01_automatico_45_corregido_0_acredita_621_trabajados()
    {
        var r = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = D,
            Turno = F1_FixturesTurnos.DiuConVentana(),
            Marcaciones = [new DateTime(2026, 7, 1, 7, 0, 0), new DateTime(2026, 7, 1, 17, 21, 0)],
            AjusteRefrigerioMinutos = 0
        });

        r.MinutosTrabajados.ShouldBe(621);
        r.MinutosOrdinarios.ShouldBe(621);
    }

    // F2.1.2-02 ----------------------------------------------------------

    [Fact]
    public void A02_automatico_0_corregido_45_descuenta_45()
    {
        var turno = F1_FixturesTurnos.DiuSabadoExtraordinario();
        var r = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = D,
            Turno = turno,
            // Entrada 07:00, salida 14:00: automático sería 0 (umbral ≤ 15:00).
            Marcaciones = [new DateTime(2026, 7, 1, 7, 0, 0), new DateTime(2026, 7, 1, 14, 0, 0)],
            AjusteRefrigerioMinutos = 45
        });

        // brutos 420, ajuste 45, trabajados 375.
        r.MinutosTrabajados.ShouldBe(375);
    }

    // F2.1.2-03 ----------------------------------------------------------

    [Fact]
    public void A03_jornada_ordinaria_con_ajuste_a_30_descuenta_30_y_reparte_correcto()
    {
        var r = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = D,
            Turno = F1_FixturesTurnos.DiuConVentana(),
            Marcaciones = [new DateTime(2026, 7, 1, 7, 0, 0), new DateTime(2026, 7, 1, 17, 21, 0)],
            AjusteRefrigerioMinutos = 30
        });

        // brutos 621, ajuste 30, trabajados 591. Todos ordinarios (hasta finTurno).
        r.MinutosTrabajados.ShouldBe(591);
        r.MinutosOrdinarios.ShouldBe(591);
        r.MinutosExtra25.ShouldBe(0);
    }

    // F2.1.2-04 ----------------------------------------------------------

    [Fact]
    public void A04_jornada_extraordinaria_sabado_con_ajuste_distribuye_HE_sobre_minutos_efectivos()
    {
        var r = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = F1_FixturesTurnos.Sabado,
            Turno = F1_FixturesTurnos.DiuConVentana(),
            Marcaciones = [new DateTime(2026, 7, 4, 7, 0, 0), new DateTime(2026, 7, 4, 15, 1, 0)],
            AjusteRefrigerioMinutos = 20
        });

        // brutos 481, ajuste 20, trabajados 461. Sábado: HE25=120, HE35=341.
        r.MinutosTrabajados.ShouldBe(461);
        r.MinutosExtra25.ShouldBe(120);
        r.MinutosExtra35.ShouldBe(341);
        r.MinutosSalidaAnticipada.ShouldBe(0);
    }

    // F2.1.2-05 ----------------------------------------------------------

    [Fact]
    public void A05_ajuste_coexiste_con_permiso_parcial_de_tardanza()
    {
        var r = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = D,
            Turno = F1_FixturesTurnos.DiuConVentana(),
            Marcaciones = [new DateTime(2026, 7, 1, 7, 40, 0), new DateTime(2026, 7, 1, 17, 21, 0)],
            Justificacion = F1_FixturesTurnos.Permiso(new TimeOnly(7, 0), new TimeOnly(7, 40)),
            AjusteRefrigerioMinutos = 0
        });

        // Tardanza perdonada por permiso + refrigerio 0.
        r.MinutosTardanza.ShouldBe(0);
        // brutos 581, ajuste 0, trabajados 581.
        r.MinutosTrabajados.ShouldBe(581);
        r.Estado.ShouldBe(EstadoTareo.Puntual);
    }

    // F2.1.2-06 ----------------------------------------------------------

    [Fact]
    public void A06_sin_ajuste_comportamiento_historico_intacto()
    {
        var r = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = D,
            Turno = F1_FixturesTurnos.DiuConVentana(),
            Marcaciones = [new DateTime(2026, 7, 1, 7, 0, 0), new DateTime(2026, 7, 1, 17, 36, 0)]
            // Sin AjusteRefrigerioMinutos
        });

        // Ventana F2 aplica: 576 ordinarios + 15 HE25.
        r.MinutosOrdinarios.ShouldBe(576);
        r.MinutosExtra25.ShouldBe(15);
    }

    // F2.1.2-07 ----------------------------------------------------------

    [Fact]
    public void A07_recalculo_con_ajuste_es_idempotente()
    {
        var e = new EntradaCalculo
        {
            Fecha = D,
            Turno = F1_FixturesTurnos.DiuConVentana(),
            Marcaciones = [new DateTime(2026, 7, 1, 7, 0, 0), new DateTime(2026, 7, 1, 17, 21, 0)],
            AjusteRefrigerioMinutos = 15
        };

        var a = CalculadoraTareo.Calcular(e);
        var b = CalculadoraTareo.Calcular(e);
        a.ShouldBe(b);
    }
}
