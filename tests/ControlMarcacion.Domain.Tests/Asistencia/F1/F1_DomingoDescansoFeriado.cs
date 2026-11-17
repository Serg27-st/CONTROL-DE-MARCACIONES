using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia.F1;

/// <summary>
/// F1 — Domingo, régimen rotativo semanal y feriado.
/// </summary>
/// <remarks>
/// Fija el comportamiento actual: domingo = descanso semanal por omisión, salvo en régimen
/// rotativo (cuadrilla con <c>DiasAplicables=Todos</c>). Un descanso configurado en otro día
/// sin cuadrilla no está soportado por el motor y queda en <c>F1_PendientesF2</c>.
/// </remarks>
public class F1_DomingoDescansoFeriado
{
    // F1-DOM-01 ---------------------------------------------------------

    [Fact]
    public void F1_DOM_01_domingo_trabajado_sin_rotacion_todo_100_porciento()
    {
        var r = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            F1_FixturesTurnos.Domingo, F1_FixturesTurnos.DiuNuevo(),
            marcaciones:
            [
                new DateTime(2026, 7, 5, 7, 0, 0),
                new DateTime(2026, 7, 5, 15, 0, 0)
            ]));

        r.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.DescansoSemanal);
        r.MinutosTrabajados.ShouldBe(435);
        r.MinutosOrdinarios.ShouldBe(0);
        r.MinutosExtra25.ShouldBe(0);
        r.MinutosExtra35.ShouldBe(0);
        // En día no laborable, MinutosExtra100 = MinutosTrabajados por derivación.
        r.MinutosExtra100.ShouldBe(435);
        r.Estado.ShouldBe(EstadoTareo.Puntual);
    }

    // F1-DOM-02 ---------------------------------------------------------

    /// <summary>
    /// Régimen rotativo semanal: cuadrilla con <c>DiasAplicables=Todos</c>. El domingo pasa a
    /// ser día laborable ordinario hasta <c>MinutosJornadaOrdinaria</c>. Así tiene que ser
    /// cuando la empresa opera 7×24 y la rotación programa domingo como jornada de trabajo.
    /// </summary>
    [Fact]
    public void F1_DOM_02_rotacion_7x24_trabajo_programado_el_domingo_es_ordinario()
    {
        var turnoTodos = F1_FixturesTurnos.DiuNuevo();
        turnoTodos.DiasAplicables = DiasSemana.Todos;

        var entrada = new EntradaCalculo
        {
            Fecha = F1_FixturesTurnos.Domingo,
            Turno = turnoTodos,
            Marcaciones =
            [
                new DateTime(2026, 7, 5, 7, 0, 0),
                new DateTime(2026, 7, 5, 17, 21, 0)
            ],
            EsTrabajoProgramadoEnRotacion = true
        };

        var r = CalculadoraTareo.Calcular(entrada);

        r.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Ninguno);
        r.MinutosTrabajados.ShouldBe(576);
        r.MinutosOrdinarios.ShouldBe(576);
        r.MinutosExtra25.ShouldBe(0);
        r.MinutosExtra35.ShouldBe(0);
        r.Estado.ShouldBe(EstadoTareo.Puntual);
    }

    // F1-FER-01 ---------------------------------------------------------

    /// <summary>
    /// Feriado DIU 07:00–17:21 con la nueva configuración (jornada ordinaria 576).
    /// <c>Repartir</c> en no laborable usa <c>MinutosJornadaOrdinaria</c> como cap: 576
    /// ordinarios, 0 HE. El derivado <c>MinutosExtra100</c> expone los 576 físicos bajo la
    /// vista "todo al 100 %", que no se suma con <c>MinutosOrdinarios</c>.
    /// </summary>
    [Fact]
    public void F1_FER_01_feriado_trabajado_con_nueva_configuracion_576_ordinarios()
    {
        var feriado = new DateOnly(2026, 7, 1);

        var entrada = new EntradaCalculo
        {
            Fecha = feriado,
            Turno = F1_FixturesTurnos.DiuNuevo(),
            Marcaciones =
            [
                new DateTime(2026, 7, 1, 7, 0, 0),
                new DateTime(2026, 7, 1, 17, 21, 0)
            ],
            EsFeriado = true
        };

        var r = CalculadoraTareo.Calcular(entrada);

        r.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);
        r.MinutosTrabajados.ShouldBe(576);
        r.MinutosOrdinarios.ShouldBe(576);
        r.MinutosExtra25.ShouldBe(0);
        r.MinutosExtra35.ShouldBe(0);
        r.MinutosExtra100.ShouldBe(576); // Derivado, no aditivo con MinutosOrdinarios.
    }

    // F1-FER-02 ---------------------------------------------------------

    /// <summary>
    /// 1 de mayo 2022 fue domingo. Comprueba que <c>TipoCoincidenciaFeriadoDescanso</c>
    /// quede en <c>PrimeroDeMayo</c>, que es el único dato que detiene la valorización
    /// especial duplicada en la liquidación.
    /// </summary>
    [Fact]
    public void F1_FER_02_primero_de_mayo_en_domingo_registra_la_coincidencia()
    {
        var primeroMayoDomingo = new DateOnly(2022, 5, 1);

        var entrada = new EntradaCalculo
        {
            Fecha = primeroMayoDomingo,
            Turno = F1_FixturesTurnos.DiuNuevo(),
            Marcaciones =
            [
                new DateTime(2022, 5, 1, 7, 0, 0),
                new DateTime(2022, 5, 1, 15, 0, 0)
            ],
            EsFeriado = true
        };

        var r = CalculadoraTareo.Calcular(entrada);

        r.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);
        r.CoincidenciaFeriadoDescanso.ShouldBe(TipoCoincidenciaFeriadoDescanso.PrimeroDeMayo);
    }
}
