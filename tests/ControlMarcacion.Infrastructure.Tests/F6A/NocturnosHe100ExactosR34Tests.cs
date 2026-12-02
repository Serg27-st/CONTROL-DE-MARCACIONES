using System.Globalization;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Reportes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using Xunit.Abstractions;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-R3.4 — los nocturnos que caen en HE100 se guardan exactos (<c>MinutosExtra100Nocturnos</c>) y los dos Excel los leen. Se
/// valida contra un conteo minuto a minuto independiente del motor: los ocho escenarios de R3.3, un barrido de ventanas de
/// refrigerio y horas de salida, las invariantes y el flujo completo (recálculo, periodos, v1/v2/v3 y ambos Excel).
/// </summary>
public sealed class NocturnosHe100ExactosR34Tests(ITestOutputHelper salida)
{
    private static readonly DateOnly Inicio = new(2026, 11, 17);

    // ───────────── conteo independiente ─────────────

    /// <summary>Minuto a minuto: HE100 efectivo y su parte nocturna (22:00–06:00), sin motor ni proyección.</summary>
    private static (int Cien, int CienNocturnos, int Nocturnos) Conteo(
        DateTime entrada, DateTime salidaMarca, TimeOnly refInicio, TimeOnly refFin, bool feriadoPrimero)
    {
        var medianoche = entrada.Date.AddDays(1);
        int cien = 0, cienNoc = 0, noc = 0;

        for (var m = entrada; m < salidaMarca; m = m.AddMinutes(1))
        {
            var t = TimeOnly.FromDateTime(m);

            var enVentana = refInicio < refFin ? t >= refInicio && t < refFin : t >= refInicio || t < refFin;

            if (enVentana)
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

    private static Turno TurnoDe(TimeOnly inicio, TimeOnly fin, TimeOnly refInicio, TimeOnly refFin, int jornada) => new()
    {
        HoraInicio = inicio, HoraFin = fin, MinutosRefrigerio = 45, MinutosJornadaOrdinaria = jornada,
        DiasAplicables = DiasSemana.Todos, HoraInicioRefrigerio = refInicio, HoraFinRefrigerio = refFin
    };

    private static ResultadoCalculo Motor(Turno turno, DateTime entrada, DateTime salidaMarca, bool feriadoPrimero) =>
        CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = Inicio, Turno = turno, EsFeriado = feriadoPrimero, EsFeriadoDiaSiguiente = !feriadoPrimero,
            Marcaciones = [entrada, salidaMarca]
        });

    private static (int Minutos, int Nocturnos) Proyectar(ProyeccionAl100.Modo modo, ResultadoCalculo r, int? persistido)
    {
        var p = ProyeccionAl100.De(
            modo, Inicio, r.TipoDiaNoLaborable, r.SalidaReal, r.MinutosTrabajados, r.MinutosOrdinarios, r.MinutosExtra25,
            r.MinutosExtra35, r.MinutosNocturnos, r.MinutosExtra25Nocturnos, r.MinutosExtra35Nocturnos, persistido);

        return (p.Minutos, p.Nocturnos);
    }

    private static int ExcelFinal(string motor, ResultadoCalculo r, int? persistido)
    {
        var version = new VersionTareo
        {
            PlantaId = 3, PeriodoId = 1, Numero = 1, PlantaNombre = "PLANTA 1", PeriodoCodigo = "2026-11", PeriodoNombre = "Noviembre 2026",
            FechaInicio = new DateOnly(2026, 11, 1), FechaFin = new DateOnly(2026, 11, 30), RazonSocial = "CA OUTSOURCING SAC",
            NombreMes = "NOVIEMBRE", ValidadaEn = new DateTime(2026, 12, 1), ValidadaPor = "coordinador", Motivo = "prueba", VersionMotor = motor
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
            MinutosExtra25Nocturnos = r.MinutosExtra25Nocturnos, MinutosExtra35Nocturnos = r.MinutosExtra35Nocturnos,
            MinutosExtra100Nocturnos = persistido
        });

        return ConstructorTareoFinalHistorico.Construir(version).Tareo.Single().MinutosNoLaborableNocturnos;
    }

    private sealed record Caso(string Id, string Descripcion, Turno Turno, TimeOnly Salida, TimeOnly RefInicio, TimeOnly RefFin, bool FeriadoPrimero);

    private static Caso[] OchoEscenarios()
    {
        var r1 = (I: new TimeOnly(21, 30), F: new TimeOnly(22, 15));
        var r2 = (I: new TimeOnly(2, 0), F: new TimeOnly(2, 45));
        TimeOnly noc19 = new(19, 0), fin521 = new(5, 21), t20 = new(20, 0), h8 = new(8, 0), h630 = new(6, 30);

        Caso Hacer(string id, string desc, (TimeOnly I, TimeOnly F) r, TimeOnly salidaHora, bool primero, TimeOnly ini, TimeOnly fin, int jornada) =>
            new(id, desc, TurnoDe(ini, fin, r.I, r.F, jornada), salidaHora, r.I, r.F, primero);

        return
        [
            Hacer("A", "laborable→feriado, refrig. 21:30, salida 05:21", r1, fin521, false, noc19, fin521, 576),
            Hacer("B", "laborable→feriado, refrig. 02:00, salida 05:21", r2, fin521, false, noc19, fin521, 576),
            Hacer("C", "feriado→laborable, refrig. 21:30, salida 05:21", r1, fin521, true, noc19, fin521, 576),
            Hacer("D", "feriado→laborable, refrig. 02:00, salida 05:21", r2, fin521, true, noc19, fin521, 576),
            Hacer("E", "laborable→feriado, refrig. 02:00, salida 06:30", r2, h630, false, noc19, fin521, 576),
            Hacer("F", "feriado→laborable, refrig. 02:00, salida 06:30", r2, h630, true, noc19, fin521, 576),
            Hacer("G", "turno 20–08 laborable→feriado, refrig. 02:00", r2, h8, false, t20, h8, 660),
            Hacer("H", "turno 20–08 feriado→laborable, refrig. 02:00", r2, h8, true, t20, h8, 660),
        ];
    }

    // ───────────── 1. los ocho escenarios de R3.3 ─────────────

    [Fact]
    public void R34_los_ocho_escenarios_de_R33_son_exactos_con_el_dato_persistido_y_el_modo_anterior_no_cambia()
    {
        var diferenciasDerivadas = new Dictionary<string, int>();

        foreach (var c in OchoEscenarios())
        {
            var entrada = Inicio.ToDateTime(c.Turno.HoraInicio);
            var salidaMarca = Inicio.AddDays(1).ToDateTime(c.Salida);
            var r = Motor(c.Turno, entrada, salidaMarca, c.FeriadoPrimero);
            var esperado = Conteo(entrada, salidaMarca, c.RefInicio, c.RefFin, c.FeriadoPrimero);

            // Lo que persiste el motor.
            r.MinutosExtra100Nocturnos.ShouldBe(esperado.CienNocturnos, $"{c.Id}: dato persistido");
            r.MinutosExtra100.ShouldBe(esperado.Cien, $"{c.Id}: HE100 total");
            r.MinutosNocturnos.ShouldBe(esperado.Nocturnos, $"{c.Id}: nocturnos totales");

            // v3: proyección y Excel final leen el dato persistido.
            Proyectar(ProyeccionAl100.Modo.NocturnosExactos, r, r.MinutosExtra100Nocturnos).ShouldBe((esperado.Cien, esperado.CienNocturnos), c.Id);
            ExcelFinal(HorasExtraCienTareoFinal.VersionConNocturnosExactos, r, r.MinutosExtra100Nocturnos).ShouldBe(esperado.CienNocturnos, $"{c.Id}: Excel final v3");

            // v2 sellada (sin dato): conserva la interpretación histórica, con su desvío conocido; v1 igual.
            var derivado = Proyectar(ProyeccionAl100.Modo.PorTramoCalendario, r, null).Nocturnos;
            ExcelFinal(HorasExtraCienTareoFinal.VersionConTramoCalendario, r, null).ShouldBe(derivado, $"{c.Id}: Excel final v2 sin dato");
            // Una v2 que por error llevara el dato no lo lee: la interpretación depende del marcador, no de la fila.
            ExcelFinal(HorasExtraCienTareoFinal.VersionConTramoCalendario, r, r.MinutosExtra100Nocturnos).ShouldBe(derivado, $"{c.Id}: v2 ignora el dato");
            // v3 con el dato nulo (fila calculada antes): misma derivación.
            ExcelFinal(HorasExtraCienTareoFinal.VersionConNocturnosExactos, r, null).ShouldBe(derivado, $"{c.Id}: v3 sin dato");
            diferenciasDerivadas[c.Id] = derivado - esperado.CienNocturnos;

            salida.WriteLine(
                $"R34|{c.Id}|{c.Descripcion}|HE100 total={esperado.Cien}|nocturnos∩HE100 esperado={esperado.CienNocturnos} persistido={r.MinutosExtra100Nocturnos} " +
                $"excel v3={esperado.CienNocturnos} derivado(v2)={derivado} dif. v2={derivado - esperado.CienNocturnos:+#;-#;0}");
        }

        diferenciasDerivadas.ShouldBe(new Dictionary<string, int>
        {
            ["A"] = 0, ["B"] = 0, ["C"] = 0, ["D"] = 0, ["E"] = 30, ["F"] = -30, ["G"] = 45, ["H"] = -45
        }, "la interpretación histórica no cambió");
    }

    // ───────────── 2. barrido de ventanas y salidas + invariantes ─────────────

    public static IEnumerable<object[]> Barrido()
    {
        foreach (var (ini, fin, jornada, salidas) in new[]
                 {
                     (19 * 60, 5 * 60 + 21, 576, new[] { 5 * 60 + 21, 6 * 60 + 30, 8 * 60 }),
                     (20 * 60, 8 * 60, 660, new[] { 8 * 60, 8 * 60 + 40 })
                 })
        {
            foreach (var salidaMin in salidas)
            {
                foreach (var primero in new[] { false, true })
                {
                    // Ventanas de 45 min, cada 15 min, que caen enteras dentro de la jornada; cruzan 22:00, 00:00 y 06:00.
                    var entradaAbs = Inicio.ToDateTime(TimeOnly.MinValue).AddMinutes(ini);
                    var salidaAbs = Inicio.AddDays(1).ToDateTime(TimeOnly.MinValue).AddMinutes(salidaMin);

                    for (var s = entradaAbs.AddMinutes(90); s.AddMinutes(45) <= salidaAbs; s = s.AddMinutes(15))
                    {
                        var refInicio = s.Hour * 60 + s.Minute;
                        var refFin = s.AddMinutes(45).Hour * 60 + s.AddMinutes(45).Minute;

                        yield return [ini, fin, jornada, salidaMin, primero, refInicio, refFin];
                    }
                }
            }
        }
    }

    private static TimeOnly Hora(int minutos) => new(minutos / 60, minutos % 60);

    [Theory]
    [MemberData(nameof(Barrido))]
    public void R34_el_dato_persistido_es_exacto_para_cualquier_ventana_y_salida_y_cumple_las_invariantes(
        int iniMin, int finMin, int jornada, int salidaMin, bool feriadoPrimero, int refInicioMin, int refFinMin)
    {
        var (ini, fin, salidaHora, refInicio, refFin) = (Hora(iniMin), Hora(finMin), Hora(salidaMin), Hora(refInicioMin), Hora(refFinMin));
        var turno = TurnoDe(ini, fin, refInicio, refFin, jornada);
        var entrada = Inicio.ToDateTime(ini);
        var salidaMarca = Inicio.AddDays(1).ToDateTime(salidaHora);
        var r = Motor(turno, entrada, salidaMarca, feriadoPrimero);
        var esperado = Conteo(entrada, salidaMarca, refInicio, refFin, feriadoPrimero);
        var contexto = $"{ini:HH:mm}-{fin:HH:mm} salida {salidaHora:HH:mm} refrigerio {refInicio:HH:mm}-{refFin:HH:mm} {(feriadoPrimero ? "feriado→hábil" : "hábil→feriado")}";

        // Exactitud contra el conteo independiente.
        r.MinutosExtra100Nocturnos.ShouldBe(esperado.CienNocturnos, contexto);

        // Invariantes: 0 ≤ nocturnos∩HE100 ≤ HE100 total y ≤ nocturnos totales; y el reparto no se movió.
        r.MinutosExtra100.ShouldBe(esperado.Cien, contexto);
        r.MinutosExtra100Nocturnos!.Value.ShouldBeGreaterThanOrEqualTo(0, contexto);
        r.MinutosExtra100Nocturnos!.Value.ShouldBeLessThanOrEqualTo(r.MinutosExtra100, contexto);
        r.MinutosExtra100Nocturnos!.Value.ShouldBeLessThanOrEqualTo(r.MinutosNocturnos, contexto);
        (r.MinutosOrdinarios + r.MinutosExtra25 + r.MinutosExtra35 + r.MinutosExtra100).ShouldBe(r.MinutosTrabajados, contexto);
        r.MinutosNocturnos.ShouldBe(esperado.Nocturnos, contexto);
    }

    [Fact]
    public void R34_sabado_que_entra_al_domingo_y_dia_no_laborable_completo_tambien_son_exactos()
    {
        // Sábado 21/11 → domingo 22/11: el domingo (desde las 00:00) es el 100 %; el refrigerio 21:30 cae en el sábado.
        var sabado = new DateOnly(2026, 11, 21);
        var turno = TurnoDe(new(19, 0), new(5, 21), new(21, 30), new(22, 15), 576);
        var r = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = sabado, Turno = turno, EsFeriadoDiaSiguiente = true,
            Marcaciones = [sabado.ToDateTime(new(19, 0)), sabado.AddDays(1).ToDateTime(new(5, 21))]
        });
        var esperado = Conteo(sabado.ToDateTime(new(19, 0)), sabado.AddDays(1).ToDateTime(new(5, 21)), new(21, 30), new(22, 15), feriadoPrimero: false);
        r.MinutosExtra100.ShouldBe(esperado.Cien);
        r.MinutosExtra100Nocturnos.ShouldBe(esperado.CienNocturnos);

        // Feriado completo con refrigerio nocturno: todo es 100 %, también lo nocturno.
        var feriado = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = Inicio, Turno = turno, EsFeriado = true, EsFeriadoDiaSiguiente = true,
            Marcaciones = [Inicio.ToDateTime(new(19, 0)), Inicio.AddDays(1).ToDateTime(new(5, 21))]
        });
        feriado.MinutosExtra100Nocturnos.ShouldBe(feriado.MinutosNocturnos);
        feriado.MinutosExtra100Nocturnos.ShouldBe(426);

        // Un día laborable normal no tiene tramo al 100 %: el dato es nulo y nada cambia.
        var normal = CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = Inicio, Turno = turno,
            Marcaciones = [Inicio.ToDateTime(new(19, 0)), Inicio.AddDays(1).ToDateTime(new(5, 21))]
        });
        normal.MinutosExtra100Nocturnos.ShouldBeNull();
        normal.MinutosOrdinarios.ShouldBe(576);
    }

    // ───────────── 3. flujo completo: recálculo, periodos, v1/v2/v3 y los dos Excel ─────────────

    [Fact]
    public async Task R34_recalculo_periodos_versiones_y_ambos_Excel_leen_el_dato_exacto_y_las_historicas_no_cambian()
    {
        await using var arnes = await ArnesMultiPlanta.CrearAsync();
        var planta = await arnes.PlantaPorCodigoAsync("013");
        var equipo = await arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        var pa = await arnes.CrearPeriodoAsync("R34-PA", D(10, 26), D(11, 17));
        var pb = await arnes.CrearPeriodoAsync("R34-PB", D(11, 18), D(12, 25));
        await arnes.CoberturaAsync(planta, equipo, D(10, 26), D(12, 25), 0);
        await arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioFeriados>().GuardarAsync(
            new GuardarFeriadoRequest { Fecha = D(11, 18), Descripcion = "Feriado 18/11" }, Usuario));

        // Turnos propios con la salida admitida hasta 3 h después del fin, para que las marcas de las 06:30 y 08:40 cuenten.
        var n19 = await arnes.CrearTurnoAsync("R34N", "R34 noche 19-05:21", new(19, 0), new(5, 21), 45, 0, 576, null, 15, 180);
        var n20 = await arnes.CrearTurnoAsync("R34G", "R34 noche 20-08", new(20, 0), new(8, 0), 45, 0, 660, null, 15, 180);

        async Task VentanaAsync(long turno, TimeOnly inicio, TimeOnly fin)
        {
            var actual = await arnes.VersionDeTurnoAsync(turno, D(11, 6));
            var catalogo = (await arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTurnos>().ObtenerAsync(turno))).ShouldNotBeNull();
            await arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTurnos>().GuardarAsync(new GuardarTurnoRequest
            {
                Id = turno, Codigo = catalogo.Codigo, Nombre = catalogo.Nombre, HoraInicio = actual.HoraInicio, HoraFin = actual.HoraFin,
                MinutosRefrigerio = actual.MinutosRefrigerio, MinutosTolerancia = actual.MinutosTolerancia,
                MinutosAnticipacionEntrada = actual.MinutosAnticipacionEntrada, MinutosAnticipacionSalida = actual.MinutosAnticipacionSalida,
                MinutosGraciaSalida = actual.MinutosGraciaSalida, MinutosJornadaOrdinaria = actual.MinutosJornadaOrdinaria,
                DiasAplicables = actual.DiasAplicables, PlantasHabilitadas = [.. catalogo.PlantasHabilitadasIds],
                HoraInicioRefrigerio = inicio, HoraFinRefrigerio = fin, ActualizarConfiguracionRefrigerio = true, RigeDesde = D(11, 6)
            }, Usuario));
        }

        await VentanaAsync(n19, new(2, 0), new(2, 45));
        await VentanaAsync(n20, new(2, 0), new(2, 45));

        var numero = 1900;
        async Task<(long Id, string Numero, string Dni)> PersonaAsync(string apellido, long turno)
        {
            var n = (++numero).ToString(CultureInfo.InvariantCulture);
            var id = await arnes.CrearTrabajadorAsync(planta, equipo, n, turno, apellido, D(10, 26));
            var dni = await arnes.LeerAsync(c => c.Trabajadores.AsNoTracking().Where(t => t.Id == id).Select(t => t.NumeroDocumento).SingleAsync());
            return (id, n, dni);
        }

        // (id, turno, día de inicio, salida, ¿el feriado va primero?, ventana)
        var jornadas = new (string Id, long Turno, DateOnly Dia, DateTime Salida, bool Primero)[]
        {
            ("E", n19, D(11, 17), H(11, 18, 6, 30), false),   // PA → feriado 18: exposición del caso E
            ("F", n19, D(11, 18), H(11, 19, 6, 30), true),    // feriado 18 → laborable 19: caso F
            ("G", n20, D(11, 17), H(11, 18, 8, 0), false),
            ("H", n20, D(11, 18), H(11, 19, 8, 0), true),
        };
        var personas = new Dictionary<string, (long Id, string Numero, string Dni)>();

        foreach (var j in jornadas)
        {
            var p = await PersonaAsync($"R34{j.Id}", j.Turno);
            personas[j.Id] = p;
            await arnes.ImportarAsync(planta, equipo, [(p.Numero, j.Dia.ToDateTime(j.Turno == n19 ? new TimeOnly(19, 0) : new TimeOnly(20, 0))), (p.Numero, j.Salida)]);
        }

        foreach (var periodo in new[] { pa, pb, pa, pb })    // idempotente
        {
            await arnes.RecalcularAsync(periodo);
        }

        // 3.1 TareoDiario: dato persistido exacto, subconjunto de HE100 y de los nocturnos, y reparto intacto.
        var esperado = new Dictionary<string, (int Cien, int CienNoc)>();
        foreach (var j in jornadas)
        {
            var turno = j.Turno == n19 ? TurnoDe(new(19, 0), new(5, 21), new(2, 0), new(2, 45), 576) : TurnoDe(new(20, 0), new(8, 0), new(2, 0), new(2, 45), 660);
            var c = Conteo(j.Dia.ToDateTime(turno.HoraInicio), j.Salida, new(2, 0), new(2, 45), j.Primero);
            esperado[j.Id] = (c.Cien, c.CienNocturnos);
            var dia = await arnes.DiaAsync(personas[j.Id].Id, j.Dia);
            salida.WriteLine($"R34|E2E {j.Id}|trab={dia.MinutosTrabajados} ord={dia.MinutosOrdinarios} he100={dia.MinutosTrabajados - dia.MinutosOrdinarios - dia.MinutosExtra25 - dia.MinutosExtra35} " +
                             $"noc={dia.MinutosNocturnos} noc∩100={dia.MinutosExtra100Nocturnos} esperado={c.CienNocturnos}");

            dia.MinutosExtra100Nocturnos.ShouldBe(c.CienNocturnos, $"{j.Id}: TareoDiario");
            (dia.MinutosTrabajados - dia.MinutosOrdinarios - dia.MinutosExtra25 - dia.MinutosExtra35).ShouldBe(c.Cien, $"{j.Id}: HE100 total");
            dia.MinutosExtra100Nocturnos!.Value.ShouldBeLessThanOrEqualTo(dia.MinutosNocturnos);
            dia.PeriodoId.ShouldBe(j.Dia == D(11, 17) ? pa : pb, $"{j.Id}: el periodo es el del día de inicio");
            (await arnes.DiaAsync(personas[j.Id].Id, j.Dia.AddDays(1))).MinutosTrabajados.ShouldBe(0, $"{j.Id}: sin duplicar minutos al día siguiente");
        }

        // 3.2 Excel de trabajo = TareoDiario (columna 38) y Excel final v3 = TareoDiario (columna 47).
        decimal Horas(int minutos) => Math.Round(minutos / 60m, 2, MidpointRounding.AwayFromZero);

        void Comparar(byte[] trabajoLibro, byte[] finalLibro, string quien, int cienNoc)
        {
            using var lt = ExcelLector.Abrir(trabajoLibro);
            using var lf = ExcelLector.Abrir(finalLibro);
            var p = personas[quien];
            var ft = ExcelLector.FilaDeDni(lt.Worksheet("Tareo"), p.Dni, 2, 7).ShouldNotBeNull();
            var ff = ExcelLector.FilaDeDni(lf.Worksheet(1), p.Dni, 2, 4).ShouldNotBeNull();
            ExcelLector.Numero(lt.Worksheet("Tareo"), ft, 38).ShouldBe(Horas(cienNoc), $"{quien}: Excel de trabajo");
            ExcelLector.Numero(lf.Worksheet(1), ff, 47).ShouldBe(Horas(cienNoc), $"{quien}: Excel final");
        }

        var trabajoA = await arnes.ExcelDeTrabajoAsync(planta, pa);
        var trabajoB = await arnes.ExcelDeTrabajoAsync(planta, pb);
        var vA = await arnes.GenerarVersionAsync(planta, pa, "R3.4 PA v3");
        var vB = await arnes.GenerarVersionAsync(planta, pb, "R3.4 PB v3");
        (await arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking().Where(v => v.Id == vB.Id).Select(v => v.VersionMotor).SingleAsync()))
            .ShouldBe(HorasExtraCienTareoFinal.VersionConNocturnosExactos);
        (await arnes.IntegridadAsync(vA.Id)).ShouldBeTrue();
        (await arnes.IntegridadAsync(vB.Id)).ShouldBeTrue();
        var finalA = await arnes.ExcelFinalAsync(vA.Id);
        var finalB = await arnes.ExcelFinalAsync(vB.Id);

        foreach (var (quien, periodoTrabajo, periodoFinal) in new[] { ("E", trabajoA, finalA), ("G", trabajoA, finalA), ("F", trabajoB, finalB), ("H", trabajoB, finalB) })
        {
            Comparar(periodoTrabajo.Libro, periodoFinal, quien, esperado[quien].CienNoc);
        }

        (await ComparadorDeLibros.CompararAsync(arnes, planta, pa, vA.Id, [personas["E"].Id, personas["G"].Id])).ShouldBeEmpty();
        (await ComparadorDeLibros.CompararAsync(arnes, planta, pb, vB.Id, [personas["F"].Id, personas["H"].Id])).ShouldBeEmpty();

        // 3.3 Versiones históricas v1/v2 emuladas con el motor anterior (sin el dato): se persisten, conservan su huella e
        // integridad y su Excel final sigue con la interpretación histórica, aunque la fila viva ya traiga el dato.
        var plantaNombre = await arnes.LeerAsync(c => c.Plantas.AsNoTracking().Where(p => p.Id == planta).Select(p => p.Nombre).SingleAsync());
        var dniF = personas["F"].Dni;
        var idF = personas["F"].Id;
        var diaF = await arnes.DiaAsync(idF, D(11, 18));
        var trabajadorF = await arnes.LeerAsync(c => c.Trabajadores.AsNoTracking().SingleAsync(t => t.Id == idF));

        async Task<(long Id, string Huella)> SellarHistoricaAsync(string marcador, int numeroVersion)
        {
            var version = new VersionTareo
            {
                PlantaId = planta, PeriodoId = pb, Numero = numeroVersion, PlantaNombre = plantaNombre, PeriodoCodigo = "R34-PB",
                PeriodoNombre = "R34-PB", FechaInicio = D(11, 18), FechaFin = D(12, 25), RazonSocial = "TODAS LAS EMPRESAS", NombreMes = "NOVIEMBRE",
                ValidadaEn = new DateTime(2026, 11, 20, 9, 0, 0), ValidadaPor = "historico", Motivo = "versión previa a F6-R3.4", VersionMotor = marcador
            };
            version.Trabajadores.Add(new VersionTareoTrabajador
            {
                TrabajadorId = idF, Orden = 1, Documento = dniF, ApellidosYNombres = "R34F", Empresa = "TODAS LAS EMPRESAS", Planta = plantaNombre,
                FechaIngreso = D(10, 26)
            });
            // La fila tal como la guardaba el motor de R3.2: sin el dato nuevo.
            version.Dias.Add(VersionTareoDia.Desde(DiaTareoCongelado.Desde(diaF, "R34N", null) with { MinutosExtra100Nocturnos = null }));
            version.Sellar();

            return await arnes.ComoCoordinadorAsync(async sp =>
            {
                var db = sp.GetRequiredService<MarcacionDbContext>();
                db.VersionesTareo.Add(version);
                await db.SaveChangesAsync();
                return (version.Id, version.HuellaContenido);
            });
        }

        var (idV1, huellaV1) = await SellarHistoricaAsync(HorasExtraCienTareoFinal.VersionConProyeccion, 90);
        var (idV2, huellaV2) = await SellarHistoricaAsync(HorasExtraCienTareoFinal.VersionConTramoCalendario, 91);
        (await arnes.IntegridadAsync(idV1)).ShouldBeTrue("v1 histórica: la huella recalculada coincide");
        (await arnes.IntegridadAsync(idV2)).ShouldBeTrue("v2 histórica: la huella recalculada coincide");
        (await arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking().Where(v => v.Id == idV1 || v.Id == idV2).Select(v => v.HuellaContenido).ToListAsync()))
            .ShouldBe([huellaV1, huellaV2], ignoreOrder: true);

        // La v2 histórica de F se lee con la interpretación derivada (desvío −30 conocido); la v3 con el dato exacto (120).
        (await arnes.LeerAsync(c => c.VersionesTareoDias.AsNoTracking().Where(d => d.VersionTareoId == idV2).Select(d => d.MinutosExtra100Nocturnos).SingleAsync()))
            .ShouldBeNull("el dato no se reconstruye en versiones anteriores");
        var derivadoV2 = ProyeccionAl100.De(ProyeccionAl100.Modo.PorTramoCalendario, D(11, 18), diaF.TipoDiaNoLaborable, diaF.SalidaReal,
            diaF.MinutosTrabajados, diaF.MinutosOrdinarios, diaF.MinutosExtra25, diaF.MinutosExtra35, diaF.MinutosNocturnos,
            diaF.MinutosExtra25Nocturnos, diaF.MinutosExtra35Nocturnos).Nocturnos;

        using (var libro = ExcelLector.Abrir(await arnes.ExcelFinalAsync(idV2)))
        {
            ExcelLector.Numero(libro.Worksheet(1), ExcelLector.FilaDeDni(libro.Worksheet(1), dniF, 2, 4).ShouldNotBeNull(), 47)
                .ShouldBe(Horas(derivadoV2), "Excel final de la v2: interpretación histórica");
        }

        derivadoV2.ShouldBe(esperado["F"].CienNoc - 30);
        (await arnes.IntegridadAsync(vB.Id)).ShouldBeTrue("la v3 vigente también");

        // 3.4 Recalcular de nuevo no cambia nada de lo persistido ni de las históricas.
        await arnes.RecalcularAsync(pb);
        (await arnes.DiaAsync(idF, D(11, 18))).MinutosExtra100Nocturnos.ShouldBe(esperado["F"].CienNoc);
        (await arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking().Where(v => v.Id == idV1 || v.Id == idV2).Select(v => v.HuellaContenido).ToListAsync()))
            .ShouldBe([huellaV1, huellaV2], ignoreOrder: true);
    }

    // ───────────── 4. la migración es aditiva ─────────────

    [Fact]
    public async Task R34_la_migracion_solo_agrega_dos_columnas_nulables_y_conserva_los_triggers_de_las_versiones()
    {
        await using var arnes = await ArnesMultiPlanta.CrearAsync();

        // El script entre la migración anterior y la nueva: solo ALTER TABLE ... ADD COLUMN.
        var script = await arnes.LeerAsync(db =>
        {
            var migrador = db.GetService<IMigrator>();
            var migraciones = db.Database.GetMigrations().ToList();
            var nueva = migraciones.Single(m => m.EndsWith("ExactitudNocturnosHe100", StringComparison.Ordinal));
            var anterior = migraciones[migraciones.IndexOf(nueva) - 1];
            migraciones.Last().ShouldBe(nueva, "la migración es la última de la cadena");

            return Task.FromResult(migrador.GenerateScript(anterior, nueva));
        });
        salida.WriteLine("R34|SQL de la migración:" + Environment.NewLine + script);

        var sentencias = script.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => !s.StartsWith("--", StringComparison.Ordinal) && s.Length > 0)
            .Select(s => string.Join(' ', s.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Where(l => !l.TrimStart().StartsWith("--", StringComparison.Ordinal))).Trim())
            .Where(s => s.Length > 0)
            .ToList();
        var ddl = sentencias
            .Where(s => !s.StartsWith("INSERT INTO \"__EFMigrationsHistory\"", StringComparison.Ordinal)
                        && s is not ("BEGIN TRANSACTION" or "COMMIT"))
            .ToList();

        ddl.ShouldBe(
        [
            "ALTER TABLE \"version_tareo_dia\" ADD \"minutos_extra100_nocturnos\" INTEGER NULL",
            "ALTER TABLE \"tareo_diario\" ADD \"minutos_extra100_nocturnos\" INTEGER NULL"
        ]);

        // Las columnas existen, son nulables y sin valor por omisión; los triggers de inmutabilidad siguen.
        foreach (var tabla in new[] { "tareo_diario", "version_tareo_dia" })
        {
            var info = await arnes.FilasAsync($"SELECT name, \"notnull\", dflt_value FROM pragma_table_info('{tabla}') WHERE name = 'minutos_extra100_nocturnos'");
            info.Count.ShouldBe(1, tabla);
            info[0][1].ShouldBe("0", $"{tabla}: nulable");
        }

        var triggers = await arnes.FilasAsync("SELECT name FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'version_tareo_dia' ORDER BY name");
        triggers.Select(t => t[0]).ShouldBe(["trg_version_tareo_dia_sin_delete", "trg_version_tareo_dia_sin_update"]);
    }
}
