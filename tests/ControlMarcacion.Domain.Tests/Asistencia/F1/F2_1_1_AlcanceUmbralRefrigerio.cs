using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia.F1;

/// <summary>
/// F2.1.1 — La supresión del descuento de refrigerio por <c>UmbralSalidaRefrigerio</c> solo
/// aplica a sábado laborable extraordinario.
/// </summary>
/// <remarks>
/// Estas pruebas tapan el hallazgo P0-B de la auditoría: antes, un turno con el campo
/// configurado también suprimía refrigerio en L–V, en sábado rotativo y en los cruces
/// nocturno viernes→sábado y sábado→domingo.
/// </remarks>
public class F2_1_1_AlcanceUmbralRefrigerio
{
    // F2.1.1-A1 — L-V ordinario con umbral configurado: umbral desactivado en F2.1.2 ----

    [Fact]
    public void A1_LunesAViernes_con_umbral_sin_efecto_automatico_descuenta_refrigerio()
    {
        // F2.1.2-cierre: UmbralSalidaRefrigerio ya no suprime automáticamente. El ajuste
        // directo autorizado vive en AjusteRefrigerio (edición desde /Asistencia).
        var turno = F1_FixturesTurnos.DiuSabadoExtraordinario();

        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            F1_FixturesTurnos.Miercoles, turno,
            marcaciones:
            [
                new DateTime(2026, 7, 1, 7, 0, 0),
                new DateTime(2026, 7, 1, 14, 0, 0)
            ]));

        r.MinutosTrabajados.ShouldBe(375);
        r.MinutosOrdinarios.ShouldBe(375);
    }

    // F2.1.1-A2 — Sábado rotativo: descuenta refrigerio normal ------------------------

    [Fact]
    public void A2_sabado_rotativo_con_umbral_sin_efecto_descuenta_refrigerio()
    {
        var turno = F1_FixturesTurnos.DiuSabadoExtraordinario();
        turno.DiasAplicables = DiasSemana.Todos;

        var entrada = new EntradaCalculo
        {
            Fecha = F1_FixturesTurnos.Sabado,
            Turno = turno,
            Marcaciones =
            [
                new DateTime(2026, 7, 4, 7, 0, 0),
                new DateTime(2026, 7, 4, 14, 0, 0)
            ],
            EsTrabajoProgramadoEnRotacion = true
        };

        var r = CalculadoraTareo.Calcular(entrada);

        r.MinutosTrabajados.ShouldBe(375);
        r.MinutosOrdinarios.ShouldBe(375);
    }

    // F2.1.1-A3 — Feriado trabajado: descuenta refrigerio normal ----------------------

    [Fact]
    public void A3_feriado_trabajado_con_umbral_sin_efecto_descuenta_refrigerio()
    {
        var entrada = new EntradaCalculo
        {
            Fecha = F1_FixturesTurnos.Sabado,
            Turno = F1_FixturesTurnos.DiuSabadoExtraordinario(),
            EsFeriado = true,
            Marcaciones =
            [
                new DateTime(2026, 7, 4, 7, 0, 0),
                new DateTime(2026, 7, 4, 14, 0, 0)
            ]
        };

        var r = CalculadoraTareo.Calcular(entrada);

        r.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);
        r.MinutosTrabajados.ShouldBe(375);
    }

    // F2.1.1-A3b — Mismo feriado pero salida > 15:00: SÍ descuenta refrigerio ---------

    [Fact]
    public void A3b_feriado_trabajado_con_umbral_y_salida_1600_descuenta_refrigerio()
    {
        var entrada = new EntradaCalculo
        {
            Fecha = F1_FixturesTurnos.Sabado,
            Turno = F1_FixturesTurnos.DiuSabadoExtraordinario(),
            EsFeriado = true,
            Marcaciones =
            [
                new DateTime(2026, 7, 4, 7, 0, 0),
                new DateTime(2026, 7, 4, 16, 0, 0)
            ]
        };

        var r = CalculadoraTareo.Calcular(entrada);

        r.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);
        // brutos=540, refrigerio 45, trabajados=495.
        r.MinutosTrabajados.ShouldBe(495);
    }

    // F2.1.1-A4 — Viernes NOC → sábado 07:00: NO se activa la supresión --------------

    [Fact]
    public void A4_viernes_nocturno_termina_sabado_no_activa_la_supresion()
    {
        // Configuración "trampa": NOC con umbral 15:00 (no debería aplicar porque el turno
        // cruza medianoche y la fecha de la jornada es viernes).
        var nocConUmbral = F1_FixturesTurnos.NocConVentana();
        nocConUmbral.UmbralSalidaRefrigerio = new TimeOnly(15, 0);

        var viernes = new DateOnly(2026, 7, 3);

        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            viernes, nocConUmbral,
            marcaciones:
            [
                new DateTime(2026, 7, 3, 19, 0, 0),
                new DateTime(2026, 7, 4, 7, 0, 0)  // sábado 07:00 ≤ sábado 15:00 (anclado)
            ]));

        // Sin supresión: brutos=720, refrigerio ventana 45, trabajados=675.
        r.MinutosTrabajados.ShouldBe(675);
        // L-V viernes legacy: corte=05:21 sáb, ordinario=576, extras=99.
        r.MinutosOrdinarios.ShouldBe(576);
        r.MinutosExtra25.ShouldBe(99);
    }

    // F2.1.1-A5 — Sábado NOC → domingo 05:21: NO se activa la supresión --------------

    [Fact]
    public void A5_sabado_nocturno_termina_domingo_no_activa_la_supresion()
    {
        var nocConUmbral = F1_FixturesTurnos.NocConVentana();
        nocConUmbral.UmbralSalidaRefrigerio = new TimeOnly(15, 0);

        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            F1_FixturesTurnos.Sabado, nocConUmbral,
            marcaciones:
            [
                new DateTime(2026, 7, 4, 19, 0, 0),
                new DateTime(2026, 7, 5, 5, 21, 0)  // dom 05:21 ≤ dom 15:00 (anclado)
            ]));

        // Sin supresión: trabajados=576, reparto sábado→domingo con refrigerio aplicado.
        r.MinutosTrabajados.ShouldBe(576);
        r.MinutosExtra25.ShouldBe(120);
        r.MinutosExtra35.ShouldBe(135);
        r.MinutosExtra100.ShouldBe(321);
    }

    // F2.1.1-A6 — Sábado extraordinario con umbral desactivado en F2.1.2 --------------

    [Fact]
    public void A6_sabado_extraordinario_salida_1500_descuenta_refrigerio_por_ventana()
    {
        // La supresión automática del umbral se desactivó en F2.1.2. La corrección a 0 min
        // en un sábado adicional se hace ahora con AjusteRefrigerio directo.
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            F1_FixturesTurnos.Sabado, F1_FixturesTurnos.DiuSabadoExtraordinario(),
            marcaciones:
            [
                new DateTime(2026, 7, 4, 7, 0, 0),
                new DateTime(2026, 7, 4, 15, 0, 0)
            ]));

        r.MinutosTrabajados.ShouldBe(435);
        r.MinutosExtra25.ShouldBe(120);
        r.MinutosExtra35.ShouldBe(315);
        r.MinutosSalidaAnticipada.ShouldBe(0);
    }
}
