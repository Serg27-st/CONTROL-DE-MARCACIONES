using ControlMarcacion.Domain.Asistencia;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia.F1;

/// <summary>
/// F6-R3.2 — clasificación de los minutos de una jornada que cruza medianoche entre un día laborable y un
/// feriado (o al revés). La jornada sigue imputada a su fecha de inicio; lo trabajado DENTRO del feriado es
/// HE100 (el remanente <c>trabajados − ordinarios − 25 − 35</c>) y lo demás sigue la regla del turno.
/// NOC 19:00–05:21 con ventana de refrigerio 21:30–22:15: 255 min efectivos antes de las 00:00 y 321 después.
/// </summary>
public class F6R32_FeriadosNocturnosTests
{
    // Julio de 2026: miércoles 1, sábado 4, domingo 5, lunes 6.
    private static readonly DateOnly Martes30 = new(2026, 6, 30);
    private static readonly DateOnly Miercoles1 = new(2026, 7, 1);
    private static readonly DateOnly Viernes3 = new(2026, 7, 3);
    private static readonly DateOnly Sabado4 = new(2026, 7, 4);
    private static readonly DateOnly Domingo5 = new(2026, 7, 5);

    private static ResultadoCalculo Noc(
        DateOnly fecha, bool feriadoInicio, bool feriadoSiguiente, TimeOnly salida,
        Domain.Catalogos.Turno? turno = null, bool rotacion = false) =>
        CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = fecha,
            Turno = turno ?? F1_FixturesTurnos.NocConVentana(),
            EsFeriado = feriadoInicio,
            EsFeriadoDiaSiguiente = feriadoSiguiente,
            EsTrabajoProgramadoEnRotacion = rotacion,
            Marcaciones = [fecha.ToDateTime(new TimeOnly(19, 0)), fecha.AddDays(1).ToDateTime(salida)]
        });

    private static (int Trab, int Ord, int X25, int X35, int Cien) Min(ResultadoCalculo r) =>
        (r.MinutosTrabajados, r.MinutosOrdinarios, r.MinutosExtra25, r.MinutosExtra35, r.MinutosExtra100);

    // ───────────────────────── 1. NOC laborable → feriado ─────────────────────────

    [Fact]
    public void N1_noc_laborable_que_termina_en_feriado_parte_255_ordinarios_y_321_al_100()
    {
        var antes = Noc(Martes30, false, false, new(5, 21));
        var despues = Noc(Martes30, false, true, new(5, 21));

        Min(antes).ShouldBe((576, 576, 0, 0, 0), "sin dato del día siguiente, el cálculo es el de siempre");
        Min(despues).ShouldBe((576, 255, 0, 0, 321));
        despues.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Ninguno, "la jornada conserva su fecha de inicio");
        despues.Estado.ShouldBe(EstadoTareo.Puntual);
        despues.MinutosNocturnos.ShouldBe(antes.MinutosNocturnos, "partir la clasificación no cambia los minutos físicos");
        despues.Observacion.ShouldContain("255 min ordinarios");
        despues.Observacion.ShouldContain("321 min al 100 %");
    }

    // ───────────────────────── 2. NOC feriado → laborable ─────────────────────────

    [Fact]
    public void N2_noc_que_inicia_en_feriado_y_sigue_en_dia_habil_parte_255_al_100_y_321_ordinarios()
    {
        var r = Noc(Miercoles1, true, false, new(5, 21));

        Min(r).ShouldBe((576, 321, 0, 0, 255));
        r.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);
        r.Estado.ShouldBe(EstadoTareo.Puntual);
        r.Observacion.ShouldContain("255 min al 100 %");
        r.Observacion.ShouldContain("321 min ordinarios");
    }

    // ───────────────────────── 3. feriado → feriado ─────────────────────────

    [Fact]
    public void N3_feriado_seguido_de_feriado_es_todo_100_en_una_sola_fila()
    {
        var r = Noc(Miercoles1, true, true, new(5, 21));

        Min(r).ShouldBe((576, 0, 0, 0, 576));
        r.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);
    }

    // ───────────────────────── 4. sábado → domingo feriado ─────────────────────────

    [Fact]
    public void N4_sabado_a_domingo_feriado_conserva_el_reparto_del_sabado_y_321_al_100()
    {
        var sinFeriado = Noc(Sabado4, false, false, new(5, 21));
        var conFeriado = Noc(Sabado4, false, true, new(5, 21));

        Min(sinFeriado).ShouldBe((576, 0, 120, 135, 321));
        Min(conFeriado).ShouldBe(Min(sinFeriado), "el domingo ya iba al 100 %: el feriado no cambia nada");
    }

    // ───────────────────────── 5. domingo feriado → lunes ─────────────────────────

    [Fact]
    public void N5_domingo_feriado_que_sigue_en_lunes_parte_255_al_100_y_321_ordinarios()
    {
        var r = Noc(Domingo5, true, false, new(5, 21));

        Min(r).ShouldBe((576, 321, 0, 0, 255));
        r.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);
        r.CoincidenciaFeriadoDescanso.ShouldBe(TipoCoincidenciaFeriadoDescanso.FeriadoOrdinario);
    }

    [Fact]
    public void N5b_sabado_feriado_a_domingo_no_laborable_sigue_siendo_todo_100()
    {
        var r = Noc(Sabado4, true, false, new(5, 21));

        Min(r).ShouldBe((576, 0, 0, 0, 576), "el domingo es descanso semanal: no hay día hábil al que pasar los 321 min");
    }

    [Fact]
    public void N5c_viernes_feriado_a_sabado_clasifica_el_tramo_final_como_la_noc_del_viernes()
    {
        var r = Noc(Viernes3, true, false, new(5, 21));

        Min(r).ShouldBe((576, 321, 0, 0, 255));
    }

    // ───────────────────────── 6. refrigerio y horas adicionales ─────────────────────────

    [Fact]
    public void R1_dentro_del_feriado_el_sobretiempo_es_100_sin_umbral()
    {
        // 30 min después del fin teórico, ya dentro del feriado: todo va al 100 %.
        var cortoDespues = Noc(Martes30, false, true, new(5, 30));
        var largoDespues = Noc(Martes30, false, true, new(5, 51));

        Min(cortoDespues).ShouldBe((585, 255, 0, 0, 330), "los 9 min posteriores al fin también son feriado: no aplica el umbral");
        Min(largoDespues).ShouldBe((606, 255, 0, 0, 351));
    }

    [Fact]
    public void R2_fuera_del_feriado_el_sobretiempo_sigue_la_regla_del_turno()
    {
        var bajoUmbral = Noc(Miercoles1, true, false, new(5, 30));
        var sobreUmbral = Noc(Miercoles1, true, false, new(5, 51));

        Min(bajoUmbral).ShouldBe((576, 321, 0, 0, 255), "9 min sobre el fin no se reconocen (umbral de 15 min)");
        Min(sobreUmbral).ShouldBe((606, 321, 30, 0, 255), "30 min de sobretiempo al 25 % en el día hábil");
    }

    [Fact]
    public void R3_el_refrigerio_se_descuenta_del_tramo_donde_cae_su_ventana()
    {
        // Ventana 02:00–02:45: cae en el segundo tramo, no en el primero.
        var turno = F1_FixturesTurnos.NocNuevo();
        turno.HoraInicioRefrigerio = new TimeOnly(2, 0);
        turno.HoraFinRefrigerio = new TimeOnly(2, 45);

        var feriadoDespues = Noc(Martes30, false, true, new(5, 21), turno);
        var feriadoAntes = Noc(Miercoles1, true, false, new(5, 21), turno);

        Min(feriadoDespues).ShouldBe((576, 300, 0, 0, 276), "300 min antes de las 00:00 sin refrigerio; 321 − 45 después");
        Min(feriadoAntes).ShouldBe((576, 276, 0, 0, 300));
    }

    [Fact]
    public void R4_con_ajuste_manual_de_refrigerio_el_descuento_sale_del_primer_tramo_como_en_el_sabado()
    {
        var r = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = Martes30,
            Turno = F1_FixturesTurnos.NocConVentana(),
            EsFeriadoDiaSiguiente = true,
            AjusteRefrigerioMinutos = 30,
            Marcaciones = [new(2026, 6, 30, 19, 0, 0), new(2026, 7, 1, 5, 21, 0)]
        });

        // 621 − 30 = 591 efectivos hasta las 05:21; 300 − 30 = 270 antes de las 00:00.
        (r.MinutosTrabajados, r.MinutosOrdinarios, r.MinutosExtra100).ShouldBe((591, 270, 321));
    }

    // ───────────────────────── 7. régimen y turno efectivo ─────────────────────────

    [Fact]
    public void T1_en_rotacion_la_clasificacion_del_tramo_final_es_la_jornada_ordinaria_programada()
    {
        var turno = F1_FixturesTurnos.NocConVentana();
        turno.DiasAplicables = Domain.Catalogos.DiasSemana.Todos;

        var rotacion = Noc(Miercoles1, true, false, new(5, 21), turno, rotacion: true);
        var rotacionDomingo = Noc(Domingo5, true, false, new(5, 21), turno, rotacion: true);

        Min(rotacion).ShouldBe((576, 321, 0, 0, 255));
        Min(rotacionDomingo).ShouldBe((576, 321, 0, 0, 255));
    }

    [Fact]
    public void T3_una_regularizacion_de_la_salida_se_reparte_igual_que_la_marca_del_equipo()
    {
        var regularizacion = new JustificacionAplicable
        {
            Id = 9,
            Tipo = Domain.Justificaciones.TipoJustificacion.MarcacionRegularizada,
            ComputaComoAsistencia = true,
            SalidaRegularizada = new DateTime(2026, 7, 1, 5, 21, 0),
            Motivo = "Olvidó marcar la salida"
        };

        var r = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = Martes30,
            Turno = F1_FixturesTurnos.NocConVentana(),
            EsFeriadoDiaSiguiente = true,
            Marcaciones = [new(2026, 6, 30, 19, 0, 0)],
            Justificacion = regularizacion
        });

        Min(r).ShouldBe((576, 255, 0, 0, 321));
    }

    [Fact]
    public void T2_el_resultado_no_depende_de_cuantas_veces_se_calcule()
    {
        var a = Noc(Martes30, false, true, new(5, 21));
        var b = Noc(Martes30, false, true, new(5, 21));

        b.ShouldBe(a);
    }

    // ───────────────────────── 8. invariantes ─────────────────────────

    [Theory]
    [InlineData(false, false, 5, 21)]
    [InlineData(false, true, 5, 21)]
    [InlineData(true, false, 5, 21)]
    [InlineData(true, true, 5, 21)]
    [InlineData(false, true, 5, 51)]
    [InlineData(true, false, 5, 51)]
    [InlineData(true, false, 5, 30)]
    public void I1_ningun_minuto_se_pierde_ni_se_duplica(bool feriadoInicio, bool feriadoSiguiente, int hora, int minuto)
    {
        var r = Noc(Miercoles1, feriadoInicio, feriadoSiguiente, new(hora, minuto));

        (r.MinutosOrdinarios + r.MinutosExtra25 + r.MinutosExtra35 + r.MinutosExtra100)
            .ShouldBe(r.MinutosTrabajados);
    }

    [Fact]
    public void I2_un_dia_diurno_en_feriado_no_cambia_por_el_dato_del_dia_siguiente()
    {
        static ResultadoCalculo Diurno(bool siguiente) => CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = Miercoles1,
            Turno = F1_FixturesTurnos.DiuConVentana(),
            EsFeriado = true,
            EsFeriadoDiaSiguiente = siguiente,
            Marcaciones = [new(2026, 7, 1, 7, 0, 0), new(2026, 7, 1, 17, 21, 0)]
        });

        Min(Diurno(true)).ShouldBe(Min(Diurno(false)));
        Min(Diurno(false)).ShouldBe((576, 0, 0, 0, 576));
    }

    // ───────────────────────── 9. proyección a los libros ─────────────────────────

    [Fact]
    public void P1_la_proyeccion_devuelve_los_mismos_minutos_al_100_y_sus_nocturnos()
    {
        // N1: fila laborable con 255 ordinarios; el 100 % es la cola desde las 00:00 (321 min, todos nocturnos).
        var n1 = Noc(Martes30, false, true, new(5, 21));
        var p1 = ProyeccionAl100.De(
            ProyeccionAl100.Modo.PorTramoCalendario, Martes30, n1.TipoDiaNoLaborable, n1.SalidaReal,
            n1.MinutosTrabajados, n1.MinutosOrdinarios, n1.MinutosExtra25, n1.MinutosExtra35,
            n1.MinutosNocturnos, n1.MinutosExtra25Nocturnos, n1.MinutosExtra35Nocturnos);

        p1.ShouldBe(new ProyeccionAl100.Dia(321, 321, AportaOrdinariosYExtras: true));

        // N2: fila de feriado con 321 ordinarios; el 100 % es el tramo hasta las 00:00 (255 min, 105 nocturnos).
        var n2 = Noc(Miercoles1, true, false, new(5, 21));
        var p2 = ProyeccionAl100.De(
            ProyeccionAl100.Modo.PorTramoCalendario, Miercoles1, n2.TipoDiaNoLaborable, n2.SalidaReal,
            n2.MinutosTrabajados, n2.MinutosOrdinarios, n2.MinutosExtra25, n2.MinutosExtra35,
            n2.MinutosNocturnos, n2.MinutosExtra25Nocturnos, n2.MinutosExtra35Nocturnos);

        p2.ShouldBe(new ProyeccionAl100.Dia(255, 105, AportaOrdinariosYExtras: true));

        // Feriado completo: todo al 100 %, y sus ordinarios (0) no cuentan.
        var n3 = Noc(Miercoles1, true, true, new(5, 21));
        var p3 = ProyeccionAl100.De(
            ProyeccionAl100.Modo.PorTramoCalendario, Miercoles1, n3.TipoDiaNoLaborable, n3.SalidaReal,
            n3.MinutosTrabajados, n3.MinutosOrdinarios, n3.MinutosExtra25, n3.MinutosExtra35,
            n3.MinutosNocturnos, n3.MinutosExtra25Nocturnos, n3.MinutosExtra35Nocturnos);

        p3.ShouldBe(new ProyeccionAl100.Dia(576, 426, AportaOrdinariosYExtras: false));
    }

    [Fact]
    public void P2_una_version_anterior_no_reinterpreta_sus_dias()
    {
        // Una fila de feriado que un motor anterior guardó con ordinarios no es un cruce: se proyecta como siempre.
        var p = ProyeccionAl100.De(
            ProyeccionAl100.Modo.SoloDiaNoLaborable, Miercoles1, TipoDiaNoLaborable.Feriado,
            new DateTime(2026, 7, 2, 5, 21, 0), 576, 576, 0, 0, 426, 0, 0);

        p.ShouldBe(new ProyeccionAl100.Dia(576, 426, AportaOrdinariosYExtras: false));

        var laborable = ProyeccionAl100.De(
            ProyeccionAl100.Modo.SoloDiaNoLaborable, Martes30, TipoDiaNoLaborable.Ninguno,
            new DateTime(2026, 7, 1, 5, 21, 0), 576, 255, 0, 0, 426, 0, 0);

        laborable.ShouldBe(new ProyeccionAl100.Dia(0, 0, AportaOrdinariosYExtras: true));
    }
}
