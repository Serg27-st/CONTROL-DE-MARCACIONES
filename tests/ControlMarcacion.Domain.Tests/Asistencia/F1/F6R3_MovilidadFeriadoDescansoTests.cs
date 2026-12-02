using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Justificaciones;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia.F1;

/// <summary>
/// F6-R3 — movilidad empresarial autorizada, feriado trabajado y D-04, en el motor puro.
/// </summary>
public class F6R3_MovilidadFeriadoDescansoTests
{
    private static readonly DateOnly Lunes = new(2026, 7, 6);
    private static readonly DateOnly Domingo = new(2026, 7, 5);
    private static readonly DateOnly Feriado = new(2026, 7, 1);

    private static JustificacionAplicable Permiso(ComportamientoAusencia comportamiento, TimeOnly inicio, TimeOnly fin) => new()
    {
        Id = 77,
        Tipo = TipoJustificacion.PermisoParcial,
        ComputaComoAsistencia = true,
        Comportamiento = comportamiento,
        MinutosJustificados = (int)(fin - inicio).TotalMinutes,
        InicioPermiso = inicio,
        FinPermiso = fin,
        Motivo = "Movilidad de la empresa llegó tarde"
    };

    private static ResultadoCalculo Dia(DateOnly fecha, Turno turno, DateTime entrada, DateTime salida, JustificacionAplicable? justificacion = null) =>
        CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = fecha, Turno = turno, Marcaciones = [entrada, salida], Justificacion = justificacion
        });

    // ───────────────────────── A. Movilidad empresarial ─────────────────────────

    [Fact]
    public void A1_movilidad_autorizada_por_los_40_minutos_acredita_576_ordinarios_sin_tardanza()
    {
        var entrada = new DateTime(2026, 7, 6, 7, 40, 0);
        var salida = new DateTime(2026, 7, 6, 17, 21, 0);

        var sinAutorizar = Dia(Lunes, F1_FixturesTurnos.DiuNuevo(), entrada, salida);
        var autorizada = Dia(Lunes, F1_FixturesTurnos.DiuNuevo(), entrada, salida,
            Permiso(ComportamientoAusencia.MovilidadEmpresarial, new(7, 0), new(7, 40)));

        (sinAutorizar.MinutosTardanza, sinAutorizar.MinutosTrabajados, sinAutorizar.MinutosOrdinarios).ShouldBe((40, 536, 536));
        (autorizada.MinutosTardanza, autorizada.MinutosTrabajados, autorizada.MinutosOrdinarios).ShouldBe((0, 576, 576));
        autorizada.Estado.ShouldBe(EstadoTareo.Puntual);
        autorizada.EntradaReal.ShouldBe(entrada, "la entrada biométrica real se conserva");
        autorizada.SalidaReal.ShouldBe(salida);
        autorizada.JustificacionId.ShouldBe(77);
        autorizada.Observacion.ShouldContain("MOVILIDAD EMPRESARIAL");
        autorizada.Observacion.ShouldContain("07:40");
    }

    [Fact]
    public void A2_movilidad_autorizada_parcialmente_acredita_solo_lo_autorizado()
    {
        var r = Dia(Lunes, F1_FixturesTurnos.DiuNuevo(), new(2026, 7, 6, 7, 40, 0), new(2026, 7, 6, 17, 21, 0),
            Permiso(ComportamientoAusencia.MovilidadEmpresarial, new(7, 0), new(7, 30)));

        (r.MinutosTardanza, r.MinutosTrabajados, r.MinutosOrdinarios).ShouldBe((10, 566, 566));
        r.Estado.ShouldBe(EstadoTareo.Tardanza);
    }

    [Fact]
    public void A3_un_permiso_comun_sigue_sin_acreditar_minutos()
    {
        var r = Dia(Lunes, F1_FixturesTurnos.DiuNuevo(), new(2026, 7, 6, 7, 40, 0), new(2026, 7, 6, 17, 21, 0),
            Permiso(ComportamientoAusencia.PermisoParcial, new(7, 0), new(7, 40)));

        (r.MinutosTardanza, r.MinutosTrabajados, r.MinutosOrdinarios).ShouldBe((0, 536, 536));
    }

    [Fact]
    public void A4_la_acreditacion_es_idempotente_y_no_se_suma_dos_veces()
    {
        var justificacion = Permiso(ComportamientoAusencia.MovilidadEmpresarial, new(7, 0), new(7, 40));
        var entrada = new EntradaCalculo
        {
            Fecha = Lunes, Turno = F1_FixturesTurnos.DiuNuevo(), Justificacion = justificacion,
            Marcaciones = [new(2026, 7, 6, 7, 40, 0), new(2026, 7, 6, 17, 21, 0)]
        };

        var primera = CalculadoraTareo.Calcular(entrada);
        var segunda = CalculadoraTareo.Calcular(entrada);

        (segunda.MinutosTrabajados, segunda.MinutosOrdinarios, segunda.MinutosTardanza)
            .ShouldBe((primera.MinutosTrabajados, primera.MinutosOrdinarios, primera.MinutosTardanza));
        segunda.MinutosOrdinarios.ShouldBe(576);
    }

    [Fact]
    public void A5_una_ventana_mayor_que_el_retraso_no_acredita_mas_que_el_retraso()
    {
        // Autorización 07:00–08:30 con entrada 07:40: solo hay 40 min de retraso que cubrir.
        var r = Dia(Lunes, F1_FixturesTurnos.DiuNuevo(), new(2026, 7, 6, 7, 40, 0), new(2026, 7, 6, 17, 21, 0),
            Permiso(ComportamientoAusencia.MovilidadEmpresarial, new(7, 0), new(8, 30)));

        (r.MinutosTardanza, r.MinutosTrabajados, r.MinutosOrdinarios).ShouldBe((0, 576, 576));
    }

    [Fact]
    public void A6_con_sobretiempo_la_acreditacion_completa_la_jornada_y_no_toca_las_horas_extra()
    {
        var entrada = new DateTime(2026, 7, 6, 7, 40, 0);
        var salida = new DateTime(2026, 7, 6, 18, 0, 0);

        var sin = Dia(Lunes, F1_FixturesTurnos.DiuNuevo(), entrada, salida);
        var con = Dia(Lunes, F1_FixturesTurnos.DiuNuevo(), entrada, salida,
            Permiso(ComportamientoAusencia.MovilidadEmpresarial, new(7, 0), new(7, 40)));

        (sin.MinutosOrdinarios, sin.MinutosExtra25 + sin.MinutosExtra35).ShouldBe((536, 39));
        (con.MinutosOrdinarios, con.MinutosExtra25 + con.MinutosExtra35, con.MinutosTrabajados).ShouldBe((576, 39, 615));
    }

    // ───────────────────────── B. Feriado trabajado ─────────────────────────

    [Fact]
    public void B1_feriado_completo_parcial_y_con_horas_adicionales_es_todo_HE100()
    {
        var turno = F1_FixturesTurnos.DiuNuevo();

        foreach (var (salida, esperado) in new[] { (new DateTime(2026, 7, 1, 17, 21, 0), 576), (new DateTime(2026, 7, 1, 12, 0, 0), 255), (new DateTime(2026, 7, 1, 19, 51, 0), 726) })
        {
            var r = CalculadoraTareo.Calcular(new EntradaCalculo
            {
                Fecha = Feriado, Turno = turno, EsFeriado = true, Marcaciones = [new(2026, 7, 1, 7, 0, 0), salida]
            });

            r.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);
            (r.MinutosTrabajados, r.MinutosOrdinarios, r.MinutosExtra25, r.MinutosExtra35, r.MinutosExtra100)
                .ShouldBe((esperado, 0, 0, 0, esperado), $"salida {salida:HH:mm}");
        }
    }

    [Fact]
    public void B2_noc_que_cruza_un_feriado_conserva_su_fecha_y_parte_los_minutos_a_las_00()
    {
        // F6-R3.2 (antes de esta fase: 576/0/576 y 576/576/0, por la fecha de inicio).
        var enFeriado = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = Feriado, Turno = F1_FixturesTurnos.NocNuevo(), EsFeriado = true,
            Marcaciones = [new(2026, 7, 1, 19, 0, 0), new(2026, 7, 2, 5, 21, 0)]
        });
        var previa = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = new DateOnly(2026, 6, 30), Turno = F1_FixturesTurnos.NocNuevo(), EsFeriado = false,
            EsFeriadoDiaSiguiente = true,
            Marcaciones = [new(2026, 6, 30, 19, 0, 0), new(2026, 7, 1, 5, 21, 0)]
        });

        // 19:00–00:00 con 45 min de refrigerio = 255 min; 00:00–05:21 = 321 min.
        (enFeriado.TipoDiaNoLaborable, enFeriado.MinutosTrabajados, enFeriado.MinutosOrdinarios, enFeriado.MinutosExtra100)
            .ShouldBe((TipoDiaNoLaborable.Feriado, 576, 321, 255));
        (previa.TipoDiaNoLaborable, previa.MinutosTrabajados, previa.MinutosOrdinarios, previa.MinutosExtra100)
            .ShouldBe((TipoDiaNoLaborable.Ninguno, 576, 255, 321));
    }

    // ───────────────────────── C. D-04 ─────────────────────────

    [Fact]
    public void C1_domingo_trabajado_no_informa_salida_anticipada_y_no_cambia_las_horas()
    {
        var r = Dia(Domingo, F1_FixturesTurnos.DiuNuevo(), new(2026, 7, 5, 7, 0, 0), new(2026, 7, 5, 13, 0, 0));

        r.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.DescansoSemanal);
        r.MinutosSalidaAnticipada.ShouldBe(0, "no hay jornada ordinaria que completar en descanso semanal");
        (r.MinutosTrabajados, r.MinutosOrdinarios, r.MinutosExtra25, r.MinutosExtra35, r.MinutosExtra100).ShouldBe((315, 0, 0, 0, 315));
    }

    [Fact]
    public void C2_feriado_y_tardanza_del_domingo_conservan_sus_indicadores()
    {
        var feriado = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = Feriado, Turno = F1_FixturesTurnos.DiuNuevo(), EsFeriado = true,
            Marcaciones = [new(2026, 7, 1, 9, 0, 0), new(2026, 7, 1, 13, 0, 0)]
        });
        var domingo = Dia(Domingo, F1_FixturesTurnos.DiuNuevo(), new(2026, 7, 5, 9, 0, 0), new(2026, 7, 5, 13, 0, 0));

        // Pendiente de decisión de GCA: no se eliminan indicadores sin verificar su contexto.
        feriado.MinutosSalidaAnticipada.ShouldBeGreaterThan(0);
        feriado.MinutosTardanza.ShouldBeGreaterThan(0);
        domingo.MinutosTardanza.ShouldBeGreaterThan(0);
        domingo.MinutosSalidaAnticipada.ShouldBe(0);
    }

    [Fact]
    public void C3_un_dia_laborable_sigue_informando_la_salida_anticipada()
    {
        var r = Dia(Lunes, F1_FixturesTurnos.DiuNuevo(), new(2026, 7, 6, 7, 0, 0), new(2026, 7, 6, 13, 0, 0));

        r.MinutosSalidaAnticipada.ShouldBe(261);
    }
}
