using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Justificaciones;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia.F1;

/// <summary>
/// F2.1 — Umbral de salida que suprime el descuento de refrigerio en sábado extraordinario.
/// </summary>
/// <remarks>
/// Regla empresarial: en sábado DIU extraordinario con umbral 15:00 configurado, una salida
/// a las 15:00 o antes no descuenta refrigerio (0 min); una salida posterior a las 15:00
/// descuenta los 45 min habituales. Además, en sábado extraordinario el motor no computa
/// salida anticipada: no hay cierre oficial que se pueda contradecir.
/// </remarks>
public class F2_1_UmbralSalidaRefrigerioSabado
{
    private static readonly DateOnly Sabado = F1_FixturesTurnos.Sabado;

    private static ResultadoCalculo Calcular(DateTime entrada, DateTime salida) =>
        CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            Sabado, F1_FixturesTurnos.DiuSabadoExtraordinario(),
            marcaciones: [entrada, salida]));

    // F2.1-01 ----------------------------------------------------------

    [Fact]
    public void F2_1_01_salida_14_59_omite_refrigerio_aunque_exista_ventana()
    {
        var r = Calcular(
            new DateTime(2026, 7, 4, 7, 0, 0),
            new DateTime(2026, 7, 4, 14, 59, 0));

        r.MinutosTrabajados.ShouldBe(479);
        r.MinutosOrdinarios.ShouldBe(0);
        r.MinutosExtra25.ShouldBe(120);
        r.MinutosExtra35.ShouldBe(359);
        r.MinutosSalidaAnticipada.ShouldBe(0);
    }

    // F2.1-02 ----------------------------------------------------------

    [Fact]
    public void F2_1_02_salida_exactamente_en_el_umbral_omite_refrigerio()
    {
        var r = Calcular(
            new DateTime(2026, 7, 4, 7, 0, 0),
            new DateTime(2026, 7, 4, 15, 0, 0));

        r.MinutosTrabajados.ShouldBe(480);
        r.MinutosExtra25.ShouldBe(120);
        r.MinutosExtra35.ShouldBe(360);
        r.MinutosSalidaAnticipada.ShouldBe(0);
    }

    // F2.1-03 ----------------------------------------------------------

    [Fact]
    public void F2_1_03_salida_15_01_descuenta_refrigerio_salto_de_minutos_reconocidos()
    {
        var r = Calcular(
            new DateTime(2026, 7, 4, 7, 0, 0),
            new DateTime(2026, 7, 4, 15, 1, 0));

        // brutos=481, refrigerio=45 (salida > 15:00), trabajados=436.
        // Entre salida 15:00 (480 trabajados reconocidos) y 15:01 (436) hay un salto de
        // 44 minutos reconocidos, aprobado por GCA en F6-R1.1.
        r.MinutosTrabajados.ShouldBe(436);
        r.MinutosOrdinarios.ShouldBe(0);
        r.MinutosExtra25.ShouldBe(120);
        r.MinutosExtra35.ShouldBe(316);
        r.MinutosSalidaAnticipada.ShouldBe(0);
    }

    [Fact]
    public void F6_R1_1_salida_superior_al_fin_de_SAB_descuenta_completo_aunque_la_ventana_se_cumpla_parcialmente()
    {
        var turno = F1_FixturesTurnos.DiuSabadoExtraordinario();
        turno.HoraFin = new TimeOnly(15, 0);
        turno.MinutosGraciaSalida = 5;
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            Sabado, turno,
            marcaciones: [Sabado.ToDateTime(new(11, 30)), Sabado.ToDateTime(new(15, 1))]));

        r.MinutosTrabajados.ShouldBe(166);
        r.MinutosOrdinarios.ShouldBe(0);
        r.MinutosExtra25.ShouldBe(120);
        r.MinutosExtra35.ShouldBe(46);
    }

    [Fact]
    public void F6_R1_1_usa_el_umbral_y_descuento_del_turno_y_respeta_el_ajuste_en_salida_regularizada()
    {
        var turno = F1_FixturesTurnos.DiuSabadoExtraordinario();
        turno.UmbralSalidaRefrigerio = new TimeOnly(14, 30);
        turno.MinutosRefrigerio = 30;
        turno.HoraFinRefrigerio = new TimeOnly(11, 30);
        var entrada = new EntradaCalculo
        {
            Fecha = Sabado,
            Turno = turno,
            Marcaciones = [Sabado.ToDateTime(new(7, 0))],
            Justificacion = new JustificacionAplicable
            {
                Id = 1, Tipo = TipoJustificacion.MarcacionRegularizada,
                Motivo = "Salida verificada", SalidaRegularizada = Sabado.ToDateTime(new(14, 45))
            }
        };

        CalculadoraTareo.Calcular(entrada).MinutosTrabajados.ShouldBe(435);
        CalculadoraTareo.Calcular(entrada with { AjusteRefrigerioMinutos = 10 }).MinutosTrabajados.ShouldBe(455);
    }

    // F2.1-04 ----------------------------------------------------------

    [Fact]
    public void F2_1_04_salida_17_00_descuenta_refrigerio_y_no_genera_anticipada()
    {
        var r = Calcular(
            new DateTime(2026, 7, 4, 7, 0, 0),
            new DateTime(2026, 7, 4, 17, 0, 0));

        // brutos=600, refrigerio=45, trabajados=555.
        r.MinutosTrabajados.ShouldBe(555);
        r.MinutosOrdinarios.ShouldBe(0);
        r.MinutosExtra25.ShouldBe(120);
        r.MinutosExtra35.ShouldBe(435);
        // Aunque la salida (17:00) es anterior al fin de turno base (17:21), sábado
        // extraordinario no computa anticipada.
        r.MinutosSalidaAnticipada.ShouldBe(0);
    }

    // F2.1-05 ----------------------------------------------------------

    [Fact]
    public void F2_1_05_salida_19_00_descuenta_refrigerio_y_no_genera_anticipada()
    {
        var r = Calcular(
            new DateTime(2026, 7, 4, 7, 0, 0),
            new DateTime(2026, 7, 4, 19, 0, 0));

        // brutos=720, refrigerio=45, trabajados=675.
        r.MinutosTrabajados.ShouldBe(675);
        r.MinutosOrdinarios.ShouldBe(0);
        r.MinutosExtra25.ShouldBe(120);
        r.MinutosExtra35.ShouldBe(555);
        r.MinutosSalidaAnticipada.ShouldBe(0);
    }

    // F2.1-06 ----------------------------------------------------------

    /// <summary>
    /// Regresión del fallback: el umbral es opcional. Sin configurarlo (DIU normal), el
    /// sábado reparte igual pero descuenta el refrigerio siempre.
    /// </summary>
    [Fact]
    public void F2_1_06_sin_umbral_configurado_el_sabado_descuenta_refrigerio_incluso_si_sale_a_las_14()
    {
        var turnoSinUmbral = F1_FixturesTurnos.DiuConVentana();
        turnoSinUmbral.UmbralSalidaRefrigerio = null; // explícito

        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            Sabado, turnoSinUmbral,
            marcaciones:
            [
                new DateTime(2026, 7, 4, 7, 0, 0),
                new DateTime(2026, 7, 4, 14, 0, 0)
            ]));

        // brutos=420, refrigerio=45 (ventana 12:30-13:15 dentro de la jornada), trabajados=375.
        r.MinutosTrabajados.ShouldBe(375);
        // Sin umbral, el sábado sigue repartido como HE y la salida anticipada sigue en 0
        // por la regla general de F2.1.
        r.MinutosSalidaAnticipada.ShouldBe(0);
    }

    // F2.1-07 ----------------------------------------------------------

    /// <summary>
    /// El umbral solo aplica el día en que el motor lo consulta: en L-V normales el sábado
    /// no es relevante y el ordinario sigue siendo ordinario con su refrigerio habitual.
    /// </summary>
    [Fact]
    public void F2_1_07_umbral_configurado_no_afecta_jornada_ordinaria_entre_semana()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            F1_FixturesTurnos.Miercoles, F1_FixturesTurnos.DiuSabadoExtraordinario(),
            marcaciones:
            [
                new DateTime(2026, 7, 1, 7, 0, 0),
                new DateTime(2026, 7, 1, 17, 21, 0)
            ]));

        // Miércoles: brutos=621, refrigerio=45, trabajados=576. Jornada ordinaria L-V legacy.
        // La salida 17:21 ≤ 17:21 también cumple el umbral (15:00) ⇒ salida > umbral, refrigerio = 45.
        // Pero ojo: el umbral está configurado en 15:00, y 17:21 > 15:00, así que refrigerio sí aplica.
        r.MinutosTrabajados.ShouldBe(576);
        r.MinutosOrdinarios.ShouldBe(576);
        r.MinutosExtra25.ShouldBe(0);
    }

    // F2.1-08 ----------------------------------------------------------

    /// <summary>
    /// Idempotencia: recalcular dos veces produce el mismo resultado también con umbral.
    /// </summary>
    [Fact]
    public void F2_1_08_recalculo_con_umbral_es_idempotente()
    {
        var e = F1_FixturesTurnos.Entrada(
            Sabado, F1_FixturesTurnos.DiuSabadoExtraordinario(),
            marcaciones:
            [
                new DateTime(2026, 7, 4, 7, 0, 0),
                new DateTime(2026, 7, 4, 15, 0, 0)
            ]);

        var a = CalculadoraTareo.Calcular(e);
        var b = CalculadoraTareo.Calcular(e);
        a.ShouldBe(b);
    }

    // F2.1-09 ----------------------------------------------------------

    /// <summary>
    /// La validación del umbral rechaza valores fuera del turno y acepta los correctos.
    /// </summary>
    [Fact]
    public void F2_1_09_validacion_del_umbral_rechaza_valores_fuera_del_turno()
    {
        // Correcto: 15:00 dentro del turno 07:00–17:21.
        F1_FixturesTurnos.DiuSabadoExtraordinario().ValidarUmbralSalidaRefrigerio().ShouldBeNull();

        // Umbral antes del inicio del turno.
        var t1 = F1_FixturesTurnos.DiuNuevo();
        t1.UmbralSalidaRefrigerio = new TimeOnly(6, 0);
        t1.ValidarUmbralSalidaRefrigerio()
            .ShouldNotBeNull()
            .ShouldContain("dentro del turno");

        // Umbral más allá del fin del turno.
        var t2 = F1_FixturesTurnos.DiuNuevo();
        t2.UmbralSalidaRefrigerio = new TimeOnly(20, 0);
        t2.ValidarUmbralSalidaRefrigerio()
            .ShouldNotBeNull()
            .ShouldContain("dentro del turno");

        // Nulo: válido (no activa la regla).
        var t3 = F1_FixturesTurnos.DiuNuevo();
        t3.UmbralSalidaRefrigerio = null;
        t3.ValidarUmbralSalidaRefrigerio().ShouldBeNull();
    }

    // F2.1-10 ----------------------------------------------------------

    /// <summary>
    /// El refrigerio "programado" (declarado en el turno), "efectivamente disfrutado" y el
    /// "descuento administrativo" son tres conceptos distintos. Hoy el motor solo persiste
    /// el descuento administrativo (lo que resta a <c>MinutosTrabajados</c>). La prueba
    /// documenta el caso "salió a las 15:00 pero afirma no haber disfrutado del refrigerio":
    /// el motor no puede acreditarlo automáticamente — es decisión de Planillas, pendiente
    /// de una regularización futura. Queda como marcador explícito.
    /// </summary>
    [Fact(Skip = "Punto de validación con Planillas (F2.1): refrigerio efectivamente " +
                 "disfrutado ≠ descuento administrativo. Hoy el motor solo clasifica por " +
                 "salida ≤ 15:00; GCA debe confirmar antes de activarla en producción si " +
                 "corresponde flexibilizarla con una regularización para los casos " +
                 "excepcionales en que la pausa física sí ocurrió.")]
    public void F2_1_10_refrigerio_disfrutado_vs_descuento_administrativo_queda_pendiente()
    {
    }
}
