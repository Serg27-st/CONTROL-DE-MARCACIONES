using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia.F1;

/// <summary>
/// F2 — El motor atribuye el refrigerio al tramo real donde cae cuando el turno declara una
/// ventana horaria.
/// </summary>
/// <remarks>
/// <para>
/// Las F1-DIU-06, F1-DIU-07 y las variantes "sin ventana" siguen capturando el
/// comportamiento histórico con fallback escalar; las F2-xx aquí fijan el nuevo
/// comportamiento con <c>HoraInicioRefrigerio</c>/<c>HoraFinRefrigerio</c>. Los dos conjuntos
/// coexisten a propósito.
/// </para>
/// </remarks>
public class F2_VentanaRefrigerio
{
    private static readonly DateOnly Miercoles = F1_FixturesTurnos.Miercoles;
    private static readonly DateOnly Sabado = F1_FixturesTurnos.Sabado;

    // F2-01 ------------------------------------------------------------

    [Fact]
    public void F2_01_DIU_completo_sin_HE_576_ordinarios()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            Miercoles, F1_FixturesTurnos.DiuConVentana(),
            marcaciones:
            [
                new DateTime(2026, 7, 1, 7, 0, 0),
                new DateTime(2026, 7, 1, 17, 21, 0)
            ]));

        r.MinutosTrabajados.ShouldBe(576);
        r.MinutosOrdinarios.ShouldBe(576);
        r.MinutosExtra25.ShouldBe(0);
        r.MinutosExtra35.ShouldBe(0);
    }

    // F2-02 ------------------------------------------------------------

    [Fact]
    public void F2_02_DIU_hasta_17_36_produce_576_ordinarios_y_15_HE25()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            Miercoles, F1_FixturesTurnos.DiuConVentana(),
            marcaciones:
            [
                new DateTime(2026, 7, 1, 7, 0, 0),
                new DateTime(2026, 7, 1, 17, 36, 0)
            ]));

        r.MinutosTrabajados.ShouldBe(591);
        r.MinutosOrdinarios.ShouldBe(576);
        r.MinutosExtra25.ShouldBe(15);
        r.MinutosExtra35.ShouldBe(0);
    }

    // F2-03 ------------------------------------------------------------

    [Fact]
    public void F2_03_DIU_hasta_19_00_produce_576_ordinarios_y_99_HE25()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            Miercoles, F1_FixturesTurnos.DiuConVentana(),
            marcaciones:
            [
                new DateTime(2026, 7, 1, 7, 0, 0),
                new DateTime(2026, 7, 1, 19, 0, 0)
            ]));

        r.MinutosTrabajados.ShouldBe(675);
        r.MinutosOrdinarios.ShouldBe(576);
        r.MinutosExtra25.ShouldBe(99);
        r.MinutosExtra35.ShouldBe(0);
    }

    // F2-04 ------------------------------------------------------------

    [Fact]
    public void F2_04_NOC_con_ventana_21_30_22_15_descuenta_15_min_de_nocturnos()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            Miercoles, F1_FixturesTurnos.NocConVentana(),
            marcaciones:
            [
                new DateTime(2026, 7, 1, 19, 0, 0),
                new DateTime(2026, 7, 2, 5, 21, 0)
            ]));

        r.MinutosTrabajados.ShouldBe(576);
        r.MinutosOrdinarios.ShouldBe(576);
        r.MinutosNocturnos.ShouldBe(426);
    }

    // F2-05 ------------------------------------------------------------

    [Fact]
    public void F2_05_NOC_con_ventana_21_00_21_45_no_descuenta_nada_de_nocturnos()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            Miercoles,
            F1_FixturesTurnos.NocConVentana(new TimeOnly(21, 0), new TimeOnly(21, 45)),
            marcaciones:
            [
                new DateTime(2026, 7, 1, 19, 0, 0),
                new DateTime(2026, 7, 2, 5, 21, 0)
            ]));

        r.MinutosTrabajados.ShouldBe(576);
        r.MinutosOrdinarios.ShouldBe(576);
        r.MinutosNocturnos.ShouldBe(441);
    }

    // F2-06 ------------------------------------------------------------

    [Fact]
    public void F2_06_sabado_19_a_domingo_05_21_refrigerio_21_30_22_15_reparte_correcto()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            Sabado, F1_FixturesTurnos.NocConVentana(),
            marcaciones:
            [
                new DateTime(2026, 7, 4, 19, 0, 0),
                new DateTime(2026, 7, 5, 5, 21, 0)
            ]));

        r.MinutosTrabajados.ShouldBe(576);
        r.MinutosOrdinarios.ShouldBe(0);
        r.MinutosExtra25.ShouldBe(120);
        r.MinutosExtra35.ShouldBe(135);
        r.MinutosExtra100.ShouldBe(321);
        r.MinutosNocturnos.ShouldBe(426);
    }

    // F2-07 ------------------------------------------------------------

    /// <summary>
    /// Mismo escenario pero el refrigerio cae antes de medianoche sin tocar la franja
    /// nocturna: el reparto de HE y HE100 queda idéntico a F2-06 pero los nocturnos no
    /// pierden 15 minutos.
    /// </summary>
    [Fact]
    public void F2_07_sabado_cruzado_con_refrigerio_19_30_20_15_mismo_reparto_otros_nocturnos()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            Sabado, F1_FixturesTurnos.NocConVentana(new TimeOnly(19, 30), new TimeOnly(20, 15)),
            marcaciones:
            [
                new DateTime(2026, 7, 4, 19, 0, 0),
                new DateTime(2026, 7, 5, 5, 21, 0)
            ]));

        r.MinutosTrabajados.ShouldBe(576);
        r.MinutosOrdinarios.ShouldBe(0);
        r.MinutosExtra25.ShouldBe(120);
        r.MinutosExtra35.ShouldBe(135);
        r.MinutosExtra100.ShouldBe(321);
        r.MinutosNocturnos.ShouldBe(441);
    }

    // F2-08 ------------------------------------------------------------

    /// <summary>
    /// Refrigerio parcialmente fuera de la jornada: entrada 13:00, ventana 12:30–13:15. Solo
    /// 15 minutos caen dentro de [13:00, 17:21]; el motor descuenta esos 15 y no los 45.
    /// </summary>
    [Fact]
    public void F2_08_refrigerio_parcialmente_fuera_de_la_jornada_descuenta_solo_la_interseccion()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            Miercoles, F1_FixturesTurnos.DiuConVentana(),
            marcaciones:
            [
                new DateTime(2026, 7, 1, 13, 0, 0),
                new DateTime(2026, 7, 1, 17, 21, 0)
            ]));

        // brutos = 261; refrigerio solapado = 15; trabajados = 246.
        r.MinutosTrabajados.ShouldBe(246);
        // antesDelCorte físico = 261; refrigerio en ordinario = 15; efectivo = 246.
        r.MinutosOrdinarios.ShouldBe(246);
        r.MinutosExtra25.ShouldBe(0);
    }

    // F2-09 ------------------------------------------------------------

    /// <summary>
    /// Con refrigerio escalar sin ventana el motor también separa limpiamente 576 ordinarios
    /// y 99 HE25: el escalar se resta del tramo ordinario primero, convención conservadora.
    /// </summary>
    [Fact]
    public void F2_09_turno_sin_ventana_separa_ordinarios_de_HE()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            Miercoles, F1_FixturesTurnos.DiuNuevo(),
            marcaciones:
            [
                new DateTime(2026, 7, 1, 7, 0, 0),
                new DateTime(2026, 7, 1, 19, 0, 0)
            ]));

        r.MinutosTrabajados.ShouldBe(675);
        r.MinutosOrdinarios.ShouldBe(576);
        r.MinutosExtra25.ShouldBe(99);
        r.MinutosExtra35.ShouldBe(0);
    }

    // F2-10 ------------------------------------------------------------

    /// <summary>
    /// Escalar y ventana dan el mismo reparto para una jornada que entra y sale dentro de
    /// los extremos físicos del turno: la diferencia está en la observación y en cómo se
    /// atribuye el refrigerio a los tramos nocturno/sábado cuando el día los cruza (ver F2-04,
    /// F2-07 para esos casos). Para una jornada lineal L–V, el resultado numérico coincide.
    /// </summary>
    [Fact]
    public void F2_10_sin_ventana_y_con_ventana_coinciden_en_jornada_lineal()
    {
        var sinVentana = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            F1_FixturesTurnos.ViernesVigenciaHistorica,
            F1_FixturesTurnos.DiuNuevo(),
            marcaciones:
            [
                new DateTime(2026, 11, 27, 7, 0, 0),
                new DateTime(2026, 11, 27, 19, 0, 0)
            ]));

        var conVentana = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            F1_FixturesTurnos.MartesVigenciaNueva,
            F1_FixturesTurnos.DiuConVentana(),
            marcaciones:
            [
                new DateTime(2026, 12, 1, 7, 0, 0),
                new DateTime(2026, 12, 1, 19, 0, 0)
            ]));

        sinVentana.MinutosOrdinarios.ShouldBe(576);
        sinVentana.MinutosExtra25.ShouldBe(99);
        conVentana.MinutosOrdinarios.ShouldBe(576);
        conVentana.MinutosExtra25.ShouldBe(99);
    }

    // F2-11 ------------------------------------------------------------

    [Fact]
    public void F2_11_recalculo_repetido_con_ventana_es_idempotente()
    {
        var e = F1_FixturesTurnos.Entrada(
            Miercoles, F1_FixturesTurnos.DiuConVentana(),
            marcaciones:
            [
                new DateTime(2026, 7, 1, 7, 0, 0),
                new DateTime(2026, 7, 1, 19, 0, 0)
            ]);

        var a = CalculadoraTareo.Calcular(e);
        var b = CalculadoraTareo.Calcular(e);

        a.ShouldBe(b);
        a.MinutosOrdinarios.ShouldBe(b.MinutosOrdinarios);
        a.MinutosExtra25.ShouldBe(b.MinutosExtra25);
        a.MinutosNocturnos.ShouldBe(b.MinutosNocturnos);
        a.Observacion.ShouldBe(b.Observacion);
    }

    // F2-12 ------------------------------------------------------------

    /// <summary>
    /// Regresión: un feriado trabajado con turno que lleva ventana sigue aplicando el cap
    /// <c>MinutosJornadaOrdinaria</c> y no inventa HE porque el refrigerio esté ubicado.
    /// </summary>
    [Fact]
    public void F2_12_feriado_trabajado_con_ventana_conserva_reparto_no_laborable()
    {
        var feriado = new DateOnly(2026, 7, 1);

        var r = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = feriado,
            Turno = F1_FixturesTurnos.DiuConVentana(),
            EsFeriado = true,
            Marcaciones =
            [
                new DateTime(2026, 7, 1, 7, 0, 0),
                new DateTime(2026, 7, 1, 17, 21, 0)
            ]
        });

        r.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);
        r.MinutosTrabajados.ShouldBe(576);
        r.MinutosOrdinarios.ShouldBe(0); // GCA: feriado trabajado = todo HE100
        r.MinutosExtra25.ShouldBe(0);
        r.MinutosExtra35.ShouldBe(0);
    }

    // F2-13 ------------------------------------------------------------

    [Fact]
    public void F2_13_validacion_rechaza_combinaciones_invalidas_de_ventana()
    {
        // Solo una hora informada.
        var t1 = F1_FixturesTurnos.DiuNuevo();
        t1.HoraInicioRefrigerio = new TimeOnly(12, 30);
        t1.HoraFinRefrigerio = null;
        t1.ValidarVentanaRefrigerio().ShouldNotBeNull().ShouldContain("debe llevar inicio y fin");

        // Fin antes de inicio.
        var t2 = F1_FixturesTurnos.DiuNuevo();
        t2.HoraInicioRefrigerio = new TimeOnly(13, 30);
        t2.HoraFinRefrigerio = new TimeOnly(13, 0);
        t2.ValidarVentanaRefrigerio().ShouldNotBeNull().ShouldContain("debe ser posterior al inicio");

        // Duración distinta de MinutosRefrigerio.
        var t3 = F1_FixturesTurnos.DiuNuevo();
        t3.HoraInicioRefrigerio = new TimeOnly(12, 30);
        t3.HoraFinRefrigerio = new TimeOnly(13, 0); // 30 min; MinutosRefrigerio = 45.
        t3.ValidarVentanaRefrigerio().ShouldNotBeNull().ShouldContain("no coincide");

        // Fuera del turno.
        var t4 = F1_FixturesTurnos.DiuNuevo();
        t4.HoraInicioRefrigerio = new TimeOnly(18, 0);
        t4.HoraFinRefrigerio = new TimeOnly(18, 45);
        t4.ValidarVentanaRefrigerio().ShouldNotBeNull().ShouldContain("dentro del turno");

        // Caso válido: no devuelve mensaje.
        var t5 = F1_FixturesTurnos.DiuConVentana();
        t5.ValidarVentanaRefrigerio().ShouldBeNull();

        // Turno nocturno con ventana al otro lado de medianoche también se valida.
        var t6 = F1_FixturesTurnos.NocConVentana(new TimeOnly(2, 0), new TimeOnly(2, 45));
        t6.ValidarVentanaRefrigerio().ShouldBeNull();
    }

    // F2-14 ------------------------------------------------------------

    /// <summary>
    /// Sábado con DIU (horario 07:00–17:21) y ventana de refrigerio. Se protege el reparto
    /// contra el defecto de inventar salida anticipada cuando la empresa opera el sábado con
    /// un horario adicional distinto del ordinario: el motor sigue atribuyendo todo como HE
    /// y conserva la observación del tramo.
    /// </summary>
    [Fact]
    public void F2_14_sabado_adicional_con_ventana_no_altera_el_reparto_HE()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            Sabado, F1_FixturesTurnos.DiuConVentana(),
            marcaciones:
            [
                new DateTime(2026, 7, 4, 7, 0, 0),
                new DateTime(2026, 7, 4, 15, 0, 0)
            ]));

        // brutos=480, refrigerio intersecta en 12:30-13:15 → 45. Trabajados=435.
        // En sábado: minutosSabadoFisico=480; refSabado=45; extrasSabado=435; minutosDomingo=0.
        r.MinutosTrabajados.ShouldBe(435);
        r.MinutosOrdinarios.ShouldBe(0);
        r.MinutosExtra25.ShouldBe(120);
        r.MinutosExtra35.ShouldBe(315);
        // F2.1: sábado extraordinario no computa salida anticipada (antes de F2.1 este test
        // afirmaba 141 min; la consecuencia quedó explícitamente corregida en F2.1).
        r.MinutosSalidaAnticipada.ShouldBe(0);
    }

    // F2-15 ------------------------------------------------------------

    /// <summary>
    /// Regresión PMV: ningún test F2 toca entidades de MarcacionesProvisionales. Se deja
    /// como recordatorio ejecutable (vacío) para que la convención salte a la vista.
    /// </summary>
    [Fact]
    public void F2_15_PMV_aislado_sin_modificaciones_desde_el_motor_de_tareo()
    {
        // No se construye ninguna entidad de MarcacionesProvisionales. La convención la
        // protege AislamientoPmvAcceptanceTests en Infrastructure.Tests.
    }
}
