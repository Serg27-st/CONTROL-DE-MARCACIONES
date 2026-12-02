using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Personal;

/// <summary>
/// Invariantes de la regla de intervalos de <see cref="LineaDeTiempoTurno"/>, sin base de datos.
/// </summary>
public sealed class LineaDeTiempoTurnoTests
{
    private const long Diu = 1;
    private const long Noc = 2;
    private const long Tard = 3;

    private static readonly DateOnly Ingreso = new(2026, 1, 1);

    private static DateOnly D(int mes, int dia) => new(2026, mes, dia);

    private static AsignacionTurno A(long turno, DateOnly inicio, DateOnly? fin) =>
        new() { TurnoId = turno, FechaInicio = inicio, FechaFin = fin };

    /// <summary>
    /// Enero-feb DIU, marzo-abril NOC, desde mayo DIU sin fin y, de por medio, un hueco en junio de
    /// otro trabajador no aplica: una sola línea con huecos propios (15-30 de abril sin turno).
    /// </summary>
    private static List<AsignacionTurno> Linea() =>
    [
        A(Diu, D(1, 1), D(2, 28)),
        A(Noc, D(3, 1), D(4, 14)),
        // hueco del 15 al 30 de abril
        A(Diu, D(5, 1), D(7, 31)),
        A(Tard, D(8, 1), null)
    ];

    private static long? TurnoEn(IEnumerable<AsignacionTurno> lista, DateOnly fecha) =>
        lista.SingleOrDefault(a => a.EstaVigenteEn(fecha))?.TurnoId;

    [Fact]
    public void Misma_asignacion_que_cubre_la_fecha_no_cambia_nada()
    {
        var linea = Linea();

        var plan = LineaDeTiempoTurno.Planear(linea, Noc, null, D(3, 20), Ingreso);

        plan.Accion.ShouldBe(AccionLineaDeTiempo.SinCambio);
        LineaDeTiempoTurno.Aplicar(linea, plan, Noc, null, "u").ShouldBeFalse();
        linea.Count.ShouldBe(4);
    }

    [Fact]
    public void Fecha_en_el_inicio_sustituye_en_sitio_sin_crear_filas()
    {
        var linea = Linea();
        var objetivo = linea[1];

        var plan = LineaDeTiempoTurno.Planear(linea, Tard, null, D(3, 1), Ingreso);
        plan.Accion.ShouldBe(AccionLineaDeTiempo.Sustituir);
        plan.Desde.ShouldBe(D(3, 1));
        plan.Hasta.ShouldBe(D(4, 14));
        LineaDeTiempoTurno.Aplicar(linea, plan, Tard, null, "u");

        linea.Count.ShouldBe(4);
        objetivo.TurnoId.ShouldBe(Tard);
        objetivo.FechaInicio.ShouldBe(D(3, 1));
        objetivo.FechaFin.ShouldBe(D(4, 14));
        objetivo.ModificadoPor.ShouldBe("u");
    }

    [Fact]
    public void Fecha_dentro_de_una_asignacion_la_divide_y_conserva_lo_posterior()
    {
        var linea = Linea();

        var plan = LineaDeTiempoTurno.Planear(linea, Noc, null, D(6, 10), Ingreso);
        plan.Accion.ShouldBe(AccionLineaDeTiempo.Dividir);
        plan.Hasta.ShouldBe(D(7, 31), "solo cambia el tramo que cubría la fecha");
        LineaDeTiempoTurno.Aplicar(linea, plan, Noc, null, "u");

        linea.Count.ShouldBe(5);
        TurnoEn(linea, D(6, 9)).ShouldBe(Diu);
        TurnoEn(linea, D(6, 10)).ShouldBe(Noc);
        TurnoEn(linea, D(7, 31)).ShouldBe(Noc);
        TurnoEn(linea, D(8, 1)).ShouldBe(Tard, "la asignación posterior no se toca");
        linea.Single(a => a.FechaInicio == D(8, 1)).FechaFin.ShouldBeNull();
        linea.Single(a => a.FechaInicio == D(8, 1)).ModificadoPor.ShouldBeNull();
    }

    [Fact]
    public void Si_lo_que_sigue_pegado_ya_es_del_turno_pedido_se_fusiona_en_vez_de_fragmentar()
    {
        var linea = Linea();
        var posterior = linea.Single(a => a.FechaInicio == D(8, 1));

        var plan = LineaDeTiempoTurno.Planear(linea, Tard, null, D(6, 10), Ingreso);
        plan.Accion.ShouldBe(AccionLineaDeTiempo.Fusionar);
        plan.Hasta.ShouldBe(D(7, 31));
        LineaDeTiempoTurno.Aplicar(linea, plan, Tard, null, "u");

        linea.Count.ShouldBe(4, "no se crea una fila nueva: no quedan dos tramos Tard consecutivos");
        TurnoEn(linea, D(6, 9)).ShouldBe(Diu);
        TurnoEn(linea, D(6, 10)).ShouldBe(Tard);
        posterior.FechaInicio.ShouldBe(D(6, 10));
        posterior.FechaFin.ShouldBeNull();
        posterior.ModificadoPor.ShouldBe("u", "el cambio de inicio queda marcado para la auditoría");
        linea.Single(a => a.TurnoId == Diu && a.FechaInicio == D(5, 1)).FechaFin.ShouldBe(D(6, 9));
    }

    [Fact]
    public void Fecha_en_un_hueco_antes_de_una_posterior_la_inserta_hasta_el_dia_previo()
    {
        var linea = Linea();

        var plan = LineaDeTiempoTurno.Planear(linea, Tard, null, D(4, 20), Ingreso);
        plan.Accion.ShouldBe(AccionLineaDeTiempo.Insertar);
        plan.Hasta.ShouldBe(D(4, 30));
        LineaDeTiempoTurno.Aplicar(linea, plan, Tard, null, "u");

        linea.Count.ShouldBe(5);
        TurnoEn(linea, D(4, 19)).ShouldBeNull("los días anteriores del hueco siguen sin turno");
        TurnoEn(linea, D(4, 20)).ShouldBe(Tard);
        TurnoEn(linea, D(4, 30)).ShouldBe(Tard);
        TurnoEn(linea, D(5, 1)).ShouldBe(Diu);
    }

    [Fact]
    public void Si_la_posterior_ya_es_del_mismo_turno_se_adelanta_su_inicio_en_vez_de_dejar_dos_tramos_iguales()
    {
        var linea = Linea();

        var plan = LineaDeTiempoTurno.Planear(linea, Diu, null, D(4, 20), Ingreso);
        plan.Accion.ShouldBe(AccionLineaDeTiempo.Extender);
        LineaDeTiempoTurno.Aplicar(linea, plan, Diu, null, "u");

        linea.Count.ShouldBe(4);
        linea.Single(a => a.TurnoId == Diu && a.FechaInicio == D(4, 20)).FechaFin.ShouldBe(D(7, 31));
    }

    [Fact]
    public void Fecha_despues_de_todo_abre_una_asignacion_sin_fin()
    {
        var linea = new List<AsignacionTurno> { A(Diu, D(1, 1), D(2, 28)) };

        var plan = LineaDeTiempoTurno.Planear(linea, Noc, null, D(6, 1), Ingreso);
        plan.Accion.ShouldBe(AccionLineaDeTiempo.Abrir);
        plan.Hasta.ShouldBeNull();
        LineaDeTiempoTurno.Aplicar(linea, plan, Noc, null, "u");

        linea.Count.ShouldBe(2);
        linea[1].FechaFin.ShouldBeNull();
    }

    [Fact]
    public void Fecha_anterior_al_ingreso_se_rechaza()
    {
        var ex = Should.Throw<ReglaNegocioException>(
            () => LineaDeTiempoTurno.Planear(Linea(), Noc, null, D(1, 1).AddDays(-1), Ingreso));

        ex.Message.ShouldContain("anterior al ingreso");
    }

    [Fact]
    public void Una_linea_de_tiempo_ya_solapada_se_rechaza_en_vez_de_empeorarla()
    {
        var solapada = new List<AsignacionTurno> { A(Diu, D(1, 1), null), A(Noc, D(3, 1), D(4, 30)) };

        Should.Throw<ReglaNegocioException>(
            () => LineaDeTiempoTurno.Planear(solapada, Tard, null, D(6, 1), Ingreso));
    }

    [Fact]
    public void Turno_y_cuadrilla_a_la_vez_o_ninguno_se_rechaza()
    {
        Should.Throw<ReglaNegocioException>(() => LineaDeTiempoTurno.Planear([], 1, 1, D(6, 1), Ingreso));
        Should.Throw<ReglaNegocioException>(() => LineaDeTiempoTurno.Planear([], null, null, D(6, 1), Ingreso));
    }

    [Fact]
    public void Para_cualquier_fecha_y_turno_el_resultado_es_sano_y_solo_cambia_el_tramo_del_plan()
    {
        var turnos = new long[] { Diu, Noc, Tard };

        for (var dia = D(1, 1); dia <= D(10, 31); dia = dia.AddDays(1))
        {
            foreach (var turno in turnos)
            {
                var antes = Linea();
                var linea = Linea();

                var plan = LineaDeTiempoTurno.Planear(linea, turno, null, dia, Ingreso);
                LineaDeTiempoTurno.Aplicar(linea, plan, turno, null, "u");

                // Sana: sin solapes ni intervalos vacíos o invertidos (Aplicar ya lo exige).
                ValidadorVigencias.GarantizarLineaDeTiempoSana(linea, "turno");
                linea.ShouldAllBe(a => a.FechaFin == null || a.FechaFin >= a.FechaInicio);
                linea.Count(a => a.FechaFin is null).ShouldBeLessThanOrEqualTo(1);

                for (var f = D(1, 1); f <= D(11, 30); f = f.AddDays(1))
                {
                    var tocaElPlan = plan.HayCambio && f >= plan.Desde && (plan.Hasta is null || f <= plan.Hasta);
                    if (tocaElPlan)
                    {
                        TurnoEn(linea, f).ShouldBe(turno, $"{f:yyyy-MM-dd} cae en el tramo del plan ({plan.Accion})");
                    }
                    else
                    {
                        TurnoEn(linea, f).ShouldBe(TurnoEn(antes, f),
                            $"{f:yyyy-MM-dd} está fuera del tramo del plan ({plan.Accion}) y no debía cambiar");
                    }
                }
            }
        }
    }
}
