using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Infrastructure.Reportes;
using Shouldly;
using Xunit;
using Xunit.Abstractions;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-R3.3 — diagnóstico: ¿lo persistido en <c>TareoDiario</c> permite reconstruir exactamente los minutos nocturnos
/// que caen en HE100 (intersección nocturnos ∩ HE100) cuando la jornada cruza medianoche con un feriado?
/// Compara tres cosas por caso: lo esperado (conteo minuto a minuto, independiente del motor), lo que entrega
/// <see cref="ProyeccionAl100"/> a partir de las columnas guardadas y lo que sale en el Excel final. No cambia código productivo:
/// fija las diferencias actuales y las imprime (líneas <c>R33|…</c>).
/// </summary>
public sealed class NocturnosHe100ExactitudR33Tests(ITestOutputHelper salida)
{
    private static readonly DateOnly Inicio = new(2026, 11, 17);   // martes; el feriado es el miércoles 18 (laborable→feriado)
                                                                  // o el martes 17 mismo (feriado→laborable)

    private static Turno Noc(TimeOnly fin, int jornada, TimeOnly refInicio, TimeOnly refFin, TimeOnly inicio = default) => new()
    {
        HoraInicio = inicio == default ? new TimeOnly(19, 0) : inicio, HoraFin = fin, MinutosRefrigerio = 45,
        MinutosJornadaOrdinaria = jornada, DiasAplicables = DiasSemana.Todos,
        HoraInicioRefrigerio = refInicio, HoraFinRefrigerio = refFin
    };

    /// <summary>Conteo minuto a minuto: minutos efectivos al 100 % y cuántos son nocturnos (22:00–06:00). Independiente del motor.</summary>
    private static (int Cien, int CienNocturnos, int NocturnosTotal) Esperado(
        DateTime entrada, DateTime salida, TimeOnly refInicio, TimeOnly refFin, bool feriadoPrimero)
    {
        var medianoche = entrada.Date.AddDays(1);
        int cien = 0, cienNoc = 0, noc = 0;

        for (var m = entrada; m < salida; m = m.AddMinutes(1))
        {
            var t = TimeOnly.FromDateTime(m);
            var enRefrigerio = t >= refInicio && t < refFin;

            if (enRefrigerio)
            {
                continue;
            }

            var esNocturno = t >= new TimeOnly(22, 0) || t < new TimeOnly(6, 0);
            var esCien = feriadoPrimero ? m < medianoche : m >= medianoche;
            noc += esNocturno ? 1 : 0;
            cien += esCien ? 1 : 0;
            cienNoc += esCien && esNocturno ? 1 : 0;
        }

        return (cien, cienNoc, noc);
    }

    private sealed record Caso(
        string Id, string Descripcion, Turno Turno, TimeOnly Salida, TimeOnly RefInicio, TimeOnly RefFin, bool FeriadoPrimero);

    private static Caso[] Casos()
    {
        var r1 = (new TimeOnly(21, 30), new TimeOnly(22, 15));
        var r2 = (new TimeOnly(2, 0), new TimeOnly(2, 45));
        var fin521 = new TimeOnly(5, 21);

        Caso Hacer(string id, string desc, (TimeOnly, TimeOnly) r, TimeOnly salida, bool feriadoPrimero, TimeOnly? finTurno = null, TimeOnly? iniTurno = null, int jornada = 576) =>
            new(id, desc, Noc(finTurno ?? fin521, jornada, r.Item1, r.Item2, iniTurno ?? new TimeOnly(19, 0)), salida, r.Item1, r.Item2, feriadoPrimero);

        return
        [
            Hacer("A", "NOC laborable→feriado, refrigerio 21:30–22:15, salida 05:21", r1, fin521, false),
            Hacer("B", "NOC laborable→feriado, refrigerio 02:00–02:45, salida 05:21", r2, fin521, false),
            Hacer("C", "NOC feriado→laborable, refrigerio 21:30–22:15, salida 05:21", r1, fin521, true),
            Hacer("D", "NOC feriado→laborable, refrigerio 02:00–02:45, salida 05:21", r2, fin521, true),
            Hacer("E", "NOC laborable→feriado, refrigerio 02:00–02:45, salida 06:30 (pasa de las 06:00)", r2, new TimeOnly(6, 30), false),
            Hacer("F", "NOC feriado→laborable, refrigerio 02:00–02:45, salida 06:30 (pasa de las 06:00)", r2, new TimeOnly(6, 30), true),
            Hacer("G", "Turno 20:00–08:00, laborable→feriado, refrigerio 02:00–02:45", r2, new TimeOnly(8, 0), false, new TimeOnly(8, 0), new TimeOnly(20, 0), 660),
            Hacer("H", "Turno 20:00–08:00, feriado→laborable, refrigerio 02:00–02:45", r2, new TimeOnly(8, 0), true, new TimeOnly(8, 0), new TimeOnly(20, 0), 660),
        ];
    }

    private static ResultadoCalculo Motor(Caso c, DateTime entrada, DateTime salida) =>
        CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = Inicio, Turno = c.Turno, EsFeriado = c.FeriadoPrimero, EsFeriadoDiaSiguiente = !c.FeriadoPrimero,
            Marcaciones = [entrada, salida]
        });

    private static (int Minutos, int Nocturnos) Proyectado(ResultadoCalculo r)
    {
        var p = ProyeccionAl100.De(
            ProyeccionAl100.Modo.PorTramoCalendario, Inicio, r.TipoDiaNoLaborable, r.SalidaReal, r.MinutosTrabajados, r.MinutosOrdinarios,
            r.MinutosExtra25, r.MinutosExtra35, r.MinutosNocturnos, r.MinutosExtra25Nocturnos, r.MinutosExtra35Nocturnos);

        return (p.Minutos, p.Nocturnos);
    }

    private static int ExcelFinalNocturnos100(ResultadoCalculo r)
    {
        var version = new VersionTareo
        {
            PlantaId = 3, PeriodoId = 1, Numero = 1, PlantaNombre = "PLANTA 1", PeriodoCodigo = "2026-11", PeriodoNombre = "Noviembre 2026",
            FechaInicio = new DateOnly(2026, 11, 1), FechaFin = new DateOnly(2026, 11, 30), RazonSocial = "CA OUTSOURCING SAC",
            NombreMes = "NOVIEMBRE", ValidadaEn = new DateTime(2026, 12, 1), ValidadaPor = "coordinador", Motivo = "prueba",
            VersionMotor = HorasExtraCienTareoFinal.VersionConTramoCalendario
        };
        version.Trabajadores.Add(new VersionTareoTrabajador
        {
            TrabajadorId = 1, Orden = 1, Documento = "10000001", ApellidosYNombres = "PRUEBA, UNO", Empresa = "CA OUTSOURCING SAC",
            Planta = "PLANTA 1", FechaIngreso = new DateOnly(2022, 1, 1)
        });
        version.Dias.Add(new VersionTareoDia
        {
            TrabajadorId = 1, Fecha = Inicio, Estado = r.Estado, TipoDiaNoLaborable = r.TipoDiaNoLaborable, EntradaReal = r.EntradaReal,
            SalidaReal = r.SalidaReal, MinutosTrabajados = r.MinutosTrabajados, MinutosOrdinarios = r.MinutosOrdinarios,
            MinutosExtra25 = r.MinutosExtra25, MinutosExtra35 = r.MinutosExtra35, MinutosNocturnos = r.MinutosNocturnos,
            MinutosExtra25Nocturnos = r.MinutosExtra25Nocturnos, MinutosExtra35Nocturnos = r.MinutosExtra35Nocturnos
        });

        return ConstructorTareoFinalHistorico.Construir(version).Tareo.Single().MinutosNoLaborableNocturnos;
    }

    [Fact]
    public void R33_los_nocturnos_al_100_reconstruidos_desde_lo_persistido_contra_el_conteo_minuto_a_minuto()
    {
        // Los valores esperados por caso (HE100 total, HE100∩nocturnos, nocturnos totales) y el desvío actual se fijan abajo.
        var esperadoDelDiagnostico = new Dictionary<string, (int Cien, int CienNoc, int Proyectado, int Diferencia)>();

        foreach (var c in Casos())
        {
            var entrada = Inicio.ToDateTime(c.Turno.HoraInicio);
            var salidaMarca = Inicio.AddDays(1).ToDateTime(c.Salida);
            var motor = Motor(c, entrada, salidaMarca);
            var esperado = Esperado(entrada, salidaMarca, c.RefInicio, c.RefFin, c.FeriadoPrimero);
            var (cienProy, nocProy) = Proyectado(motor);
            var excel = ExcelFinalNocturnos100(motor);
            var he100Motor = motor.MinutosExtra100;
            var diferencia = nocProy - esperado.CienNocturnos;

            salida.WriteLine(
                $"R33|{c.Id}|{c.Descripcion}|HE100 esperado={esperado.Cien} motor={he100Motor} proyección={cienProy}|" +
                $"nocturnos total esperado={esperado.NocturnosTotal} motor={motor.MinutosNocturnos}|" +
                $"nocturnos∩HE100 esperado={esperado.CienNocturnos} proyección={nocProy} excel final={excel} diferencia={diferencia:+#;-#;0}");

            // Lo que el motor ya hace bien: HE100 total y nocturnos totales (liquidación «trabajo nocturno» = nocturnos totales).
            he100Motor.ShouldBe(esperado.Cien, $"{c.Id}: HE100 total");
            cienProy.ShouldBe(esperado.Cien, $"{c.Id}: HE100 total proyectado");
            motor.MinutosNocturnos.ShouldBe(esperado.NocturnosTotal, $"{c.Id}: nocturnos totales");
            excel.ShouldBe(nocProy, $"{c.Id}: el Excel final entrega exactamente la proyección");

            esperadoDelDiagnostico[c.Id] = (esperado.Cien, esperado.CienNocturnos, nocProy, diferencia);
        }

        // Diferencias actuales de la intersección nocturnos∩HE100 (proyección − esperado), en minutos.
        var diferencias = esperadoDelDiagnostico.ToDictionary(k => k.Key, k => k.Value.Diferencia);
        diferencias.ShouldBe(new Dictionary<string, int>
        {
            ["A"] = 0, ["B"] = 0, ["C"] = 0, ["D"] = 0, ["E"] = 30, ["F"] = -30, ["G"] = 45, ["H"] = -45
        });
    }
}
