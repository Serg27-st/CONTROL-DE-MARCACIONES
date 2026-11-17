using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Justificaciones;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia.F1;

/// <summary>
/// F1 — Vigencia de turno, idempotencia del recálculo y respeto de regularizaciones.
/// </summary>
/// <remarks>
/// La vigencia se ensaya al nivel del motor pasando dos objetos <see cref="Domain.Catalogos.Turno"/>
/// distintos: así se verifica que un día del 27/11/2026 con el turno histórico da un
/// resultado y el 01/12/2026 con el nuevo turno da otro, sin inventar ninguna versión
/// persistida (la hidratación la hace <c>ServicioCalculoTareo</c> en infraestructura).
/// </remarks>
public class F1_VigenciaIdempotenciaRegularizacion
{
    // F1-VIG-01 ---------------------------------------------------------

    /// <summary>
    /// Mismo trabajador, dos fechas laborables distintas, dos versiones de DIU activas en
    /// cada una. Las aserciones captan explícitamente cuánto ordinario produce cada versión.
    /// </summary>
    [Fact]
    public void F1_VIG_01_viernes_historico_y_martes_nuevo_divergen_por_la_version()
    {
        var historico = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            F1_FixturesTurnos.ViernesVigenciaHistorica,
            F1_FixturesTurnos.DiuHistorico(),
            marcaciones:
            [
                new DateTime(2026, 11, 27, 7, 0, 0),
                new DateTime(2026, 11, 27, 17, 22, 0)
            ]));

        // Histórico: 07:00–17:22 refrigerio 0 → 622 trabajados, todo ordinario.
        historico.MinutosTrabajados.ShouldBe(622);
        historico.MinutosOrdinarios.ShouldBe(622);

        var nuevo = CalculadoraTareo.Calcular(F1_FixturesTurnos.Entrada(
            F1_FixturesTurnos.MartesVigenciaNueva,
            F1_FixturesTurnos.DiuNuevo(),
            marcaciones:
            [
                new DateTime(2026, 12, 1, 7, 0, 0),
                new DateTime(2026, 12, 1, 17, 21, 0)
            ]));

        nuevo.MinutosTrabajados.ShouldBe(576);
        nuevo.MinutosOrdinarios.ShouldBe(576);

        // La diferencia cuantitativa entre versiones no debe desaparecer por redondeo.
        (historico.MinutosTrabajados - nuevo.MinutosTrabajados).ShouldBe(46);
    }

    // F1-RECUP-IDEM ----------------------------------------------------

    /// <summary>
    /// Idempotencia estructural del motor: la misma entrada produce la misma salida, sin
    /// efectos colaterales. No se confía en el índice único de persistencia: se comparan
    /// campo a campo dos ejecuciones consecutivas.
    /// </summary>
    [Fact]
    public void F1_RECUP_IDEM_dos_recalculos_producen_el_mismo_resultado()
    {
        var entrada = F1_FixturesTurnos.Entrada(
            F1_FixturesTurnos.Miercoles,
            F1_FixturesTurnos.DiuNuevo(),
            marcaciones: [new DateTime(2026, 7, 1, 7, 0, 0), new DateTime(2026, 7, 1, 17, 21, 0)]);

        var a = CalculadoraTareo.Calcular(entrada);
        var b = CalculadoraTareo.Calcular(entrada);

        a.ShouldBe(b);
        a.MinutosTrabajados.ShouldBe(b.MinutosTrabajados);
        a.MinutosOrdinarios.ShouldBe(b.MinutosOrdinarios);
        a.MinutosExtra25.ShouldBe(b.MinutosExtra25);
        a.MinutosExtra35.ShouldBe(b.MinutosExtra35);
        a.MinutosTardanza.ShouldBe(b.MinutosTardanza);
        a.MinutosSalidaAnticipada.ShouldBe(b.MinutosSalidaAnticipada);
        a.MinutosNocturnos.ShouldBe(b.MinutosNocturnos);
        a.Estado.ShouldBe(b.Estado);
        a.Observacion.ShouldBe(b.Observacion);
    }

    // F1-JUST-01 -------------------------------------------------------

    /// <summary>
    /// Regularización de la entrada que faltó: el marcador sólo registró la salida. La
    /// justificación aporta la hora verificada 07:00; el motor recompone la jornada
    /// completa sin tocar la marca original de la salida.
    /// </summary>
    [Fact]
    public void F1_JUST_01_regularizacion_de_entrada_completa_la_jornada_sin_tocar_marca()
    {
        var justificacion = new JustificacionAplicable
        {
            Id = 77,
            Tipo = TipoJustificacion.MarcacionRegularizada,
            ComputaComoAsistencia = true,
            EntradaRegularizada = new DateTime(2026, 7, 1, 7, 0, 0),
            SalidaRegularizada = null,
            Motivo = "Olvido de marcación de entrada verificado por supervisor"
        };

        var r = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = F1_FixturesTurnos.Miercoles,
            Turno = F1_FixturesTurnos.DiuNuevo(),
            // Única marca real: la salida.
            Marcaciones = [new DateTime(2026, 7, 1, 17, 21, 0)],
            Justificacion = justificacion
        });

        r.Estado.ShouldBe(EstadoTareo.Puntual);
        r.JustificacionId.ShouldBe(77);
        r.MinutosTrabajados.ShouldBe(576);
        r.MinutosOrdinarios.ShouldBe(576);
        // La marca de salida se conserva del marcador; la entrada entra como regularizada.
        r.SalidaReal.ShouldBe(new DateTime(2026, 7, 1, 17, 21, 0));
        r.EntradaReal.ShouldBeNull(); // El motor no reescribe EntradaReal con la regularizada.
        r.Observacion.ShouldContain("REGULARIZADO");
    }
}
