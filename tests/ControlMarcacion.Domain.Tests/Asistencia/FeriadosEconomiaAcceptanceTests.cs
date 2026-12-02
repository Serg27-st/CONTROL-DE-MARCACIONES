using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia;

/// <summary>Contratos físicos FER-NAC-02/03/05/06 y FER-007.</summary>
public sealed class FeriadosEconomiaAcceptanceTests
{
    [Fact]
    public void FER_007_1_de_mayo_en_descanso_semanal_sin_trabajo_conserva_la_coincidencia()
    {
        var fecha = new DateOnly(2026, 5, 1);

        var resultado = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = fecha,
            Turno = Diurno(DiasSemana.Lunes | DiasSemana.Martes
                           | DiasSemana.Miercoles | DiasSemana.Jueves),
            EsFeriado = true
        });

        resultado.Estado.ShouldBe(EstadoTareo.Feriado);
        resultado.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);
        resultado.CoincidenciaFeriadoDescanso
            .ShouldBe(TipoCoincidenciaFeriadoDescanso.PrimeroDeMayo);
        resultado.MinutosTrabajados.ShouldBe(0);
    }

    [Fact]
    public void FER_007_1_de_mayo_domingo_es_coincidencia_aunque_el_turno_incluya_domingo()
    {
        var fecha = new DateOnly(2022, 5, 1);

        var resultado = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = fecha,
            Turno = Diurno(DiasSemana.Todos),
            EsFeriado = true,
            Marcaciones = [fecha.ToDateTime(new TimeOnly(7, 0)), fecha.ToDateTime(new TimeOnly(15, 0))]
        });

        resultado.CoincidenciaFeriadoDescanso
            .ShouldBe(TipoCoincidenciaFeriadoDescanso.PrimeroDeMayo);
        resultado.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);
        resultado.MinutosTrabajados.ShouldBe(480);
    }

    [Fact]
    public void FER_002_trabajo_parcial_conserva_solo_los_minutos_fisicos_reales()
    {
        var fecha = new DateOnly(2026, 7, 28);

        var resultado = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = fecha,
            Turno = Diurno(DiasSemana.Todos),
            EsFeriado = true,
            Marcaciones = [fecha.ToDateTime(new TimeOnly(7, 0)), fecha.ToDateTime(new TimeOnly(9, 0))]
        });

        resultado.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);
        resultado.MinutosTrabajados.ShouldBe(120);
        resultado.MinutosExtra100.ShouldBe(120);
    }

    // F6-R3.2: FER-NAC-05/06 siguen fijando a QUÉ DÍA se imputa la jornada (la fecha de inicio, sin
    // duplicar minutos), pero ya no fijan cómo se clasifican los minutos de después de las 00:00: lo
    // trabajado dentro del feriado es HE100 y lo demás sigue la regla del turno. Ver sección 19 del
    // informe F6-A.

    [Fact]
    public void FER_NAC_05_turno_iniciado_antes_del_feriado_conserva_el_dia_de_inicio_y_parte_los_minutos_a_las_00()
    {
        var fechaInicio = new DateOnly(2026, 4, 30);

        var resultado = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = fechaInicio,
            Turno = Nocturno(),
            EsFeriado = false,
            EsFeriadoDiaSiguiente = true,
            Marcaciones =
            [
                fechaInicio.ToDateTime(new TimeOnly(19, 0)),
                fechaInicio.AddDays(1).ToDateTime(new TimeOnly(5, 22))
            ]
        });

        // La jornada sigue en su fecha de inicio (laborable), con todos los minutos en una sola fila.
        resultado.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Ninguno);
        resultado.MinutosTrabajados.ShouldBe(622);

        // 19:00–00:00 = 300 min como día laborable; 00:00–05:22 = 322 min dentro del feriado, al 100 %.
        resultado.MinutosOrdinarios.ShouldBe(300);
        resultado.MinutosExtra25.ShouldBe(0);
        resultado.MinutosExtra35.ShouldBe(0);
        resultado.MinutosExtra100.ShouldBe(322);
    }

    [Fact]
    public void FER_NAC_06_turno_iniciado_en_feriado_conserva_su_fecha_y_solo_lo_trabajado_en_el_feriado_es_100()
    {
        var fechaInicio = new DateOnly(2026, 5, 1);

        var resultado = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = fechaInicio,
            Turno = Nocturno(),
            EsFeriado = true,
            Marcaciones =
            [
                fechaInicio.ToDateTime(new TimeOnly(19, 0)),
                fechaInicio.AddDays(1).ToDateTime(new TimeOnly(5, 22))
            ]
        });

        resultado.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);
        resultado.MinutosTrabajados.ShouldBe(622);

        // 19:00–00:00 = 300 min dentro del feriado, al 100 %; 00:00–05:22 = 322 min del día siguiente
        // (no feriado) que siguen la regla del turno: ordinarios hasta el fin teórico.
        resultado.MinutosExtra100.ShouldBe(300);
        resultado.MinutosOrdinarios.ShouldBe(322);
        resultado.MinutosExtra25.ShouldBe(0);
        resultado.MinutosExtra35.ShouldBe(0);
    }

    [Fact]
    public void FER_NAC_06_feriado_seguido_de_feriado_es_todo_100_sin_partir_la_fila()
    {
        var fechaInicio = new DateOnly(2026, 5, 1);

        var resultado = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = fechaInicio,
            Turno = Nocturno(),
            EsFeriado = true,
            EsFeriadoDiaSiguiente = true,
            Marcaciones =
            [
                fechaInicio.ToDateTime(new TimeOnly(19, 0)),
                fechaInicio.AddDays(1).ToDateTime(new TimeOnly(5, 22))
            ]
        });

        (resultado.MinutosOrdinarios, resultado.MinutosExtra25, resultado.MinutosExtra35, resultado.MinutosExtra100)
            .ShouldBe((0, 0, 0, 622));
    }

    private static Turno Diurno(DiasSemana dias) => new()
    {
        HoraInicio = new TimeOnly(7, 0),
        HoraFin = new TimeOnly(15, 0),
        MinutosJornadaOrdinaria = 480,
        DiasAplicables = dias
    };

    private static Turno Nocturno() => new()
    {
        HoraInicio = new TimeOnly(19, 0),
        HoraFin = new TimeOnly(5, 22),
        MinutosJornadaOrdinaria = 622,
        DiasAplicables = DiasSemana.Todos
    };
}
