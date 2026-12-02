using System.Globalization;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Normativa;
using ControlMarcacion.Infrastructure.Reportes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using Xunit.Abstractions;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-R3.2 — los minutos trabajados dentro de un feriado son HE100 aunque la jornada cruce medianoche; los de fuera
/// siguen la regla del turno. La jornada se imputa a su fecha de inicio y no se duplica ni un minuto entre días ni
/// entre periodos. SQLite temporal, servicios reales; líneas <c>R32|…</c> para la matriz de la sección 19 del informe.
/// </summary>
/// <remarks>
/// Calendario: feriados mié 18, jue 19 y dom 22 de noviembre. Dos periodos: PA = 26/10–17/11 y PB = 18/11–25/12, de modo
/// que el feriado del 18 es el primer día de PB y la jornada que cruza hacia él nace en PA.
/// NOC 19:00–05:21 con ventana de refrigerio 21:30–22:15 (255 min efectivos antes de las 00:00 y 321 después).
/// </remarks>
public sealed class FeriadosNocturnosTramoCalendarioR32Tests(ITestOutputHelper salida) : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private long _planta;
    private long _equipo;
    private long _diu;
    private long _noc;
    private long _pa;
    private long _pb;
    private int _numero = 1700;

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _planta = await _arnes.PlantaPorCodigoAsync("013");
        _equipo = await _arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        _diu = await _arnes.TurnoPorCodigoAsync("DIU");
        _noc = await _arnes.TurnoPorCodigoAsync("NOC");
        _pa = await _arnes.CrearPeriodoAsync("R32-PA", D(10, 26), D(11, 17));
        _pb = await _arnes.CrearPeriodoAsync("R32-PB", D(11, 18), D(12, 25));
        await _arnes.CoberturaAsync(_planta, _equipo, D(10, 26), D(12, 25), 0);
        await ConfigurarVentanaAsync(_noc, new(21, 30), new(22, 15));
        await ConfigurarVentanaAsync(_diu, new(12, 30), new(13, 15));
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    private async Task FeriadoAsync(int dia) =>
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioFeriados>().GuardarAsync(
            new GuardarFeriadoRequest { Fecha = D(11, dia), Descripcion = $"Feriado {dia}/11" }, Usuario));

    private async Task<(long Id, string Numero, string Dni)> PersonaAsync(string apellido, long turno)
    {
        var numero = (++_numero).ToString(CultureInfo.InvariantCulture);
        var id = await _arnes.CrearTrabajadorAsync(_planta, _equipo, numero, turno, apellido, D(10, 26));
        var dni = await _arnes.LeerAsync(c => c.Trabajadores.AsNoTracking().Where(t => t.Id == id).Select(t => t.NumeroDocumento).SingleAsync());

        return (id, numero, dni);
    }

    private async Task<(long Id, string Numero, string Dni)> NocAsync(string apellido, int mes, int dia, int horaSalida = 5, int minutoSalida = 21)
    {
        var p = await PersonaAsync(apellido, _noc);
        var inicio = new DateOnly(2026, mes, dia);
        await _arnes.ImportarAsync(_planta, _equipo, [(p.Numero, inicio.ToDateTime(new TimeOnly(19, 0))),
            (p.Numero, inicio.AddDays(1).ToDateTime(new TimeOnly(horaSalida, minutoSalida)))]);

        return p;
    }

    private async Task ConfigurarVentanaAsync(long turno, TimeOnly inicio, TimeOnly fin)
    {
        var actual = await _arnes.VersionDeTurnoAsync(turno, D(11, 6));
        var catalogo = (await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTurnos>().ObtenerAsync(turno))).ShouldNotBeNull();
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTurnos>().GuardarAsync(
            new GuardarTurnoRequest
            {
                Id = turno, Codigo = catalogo.Codigo, Nombre = catalogo.Nombre, HoraInicio = actual.HoraInicio, HoraFin = actual.HoraFin,
                MinutosRefrigerio = actual.MinutosRefrigerio, MinutosTolerancia = actual.MinutosTolerancia,
                MinutosAnticipacionEntrada = actual.MinutosAnticipacionEntrada, MinutosAnticipacionSalida = actual.MinutosAnticipacionSalida,
                MinutosGraciaSalida = actual.MinutosGraciaSalida, MinutosJornadaOrdinaria = actual.MinutosJornadaOrdinaria,
                DiasAplicables = actual.DiasAplicables, PlantasHabilitadas = [.. catalogo.PlantasHabilitadasIds],
                HoraInicioRefrigerio = inicio, HoraFinRefrigerio = fin, ActualizarConfiguracionRefrigerio = true, RigeDesde = D(11, 6)
            }, Usuario));
    }

    private static int He100(TareoDiario d) =>
        Math.Max(0, d.MinutosTrabajados - d.MinutosOrdinarios - d.MinutosExtra25 - d.MinutosExtra35);

    private static (int Trab, int Ord, int X25, int X35, int Cien) Min(TareoDiario d) =>
        (d.MinutosTrabajados, d.MinutosOrdinarios, d.MinutosExtra25, d.MinutosExtra35, He100(d));

    private async Task<(int Trab, int Ord, int X25, int X35, int Cien)> SumaAsync(long trabajador)
    {
        var dias = await _arnes.DiasAsync(trabajador);

        return (dias.Sum(d => d.MinutosTrabajados), dias.Sum(d => d.MinutosOrdinarios), dias.Sum(d => d.MinutosExtra25),
            dias.Sum(d => d.MinutosExtra35), dias.Sum(He100));
    }

    private static decimal Horas(int minutos) => Math.Round(minutos / 60m, 2, MidpointRounding.AwayFromZero);

    // ═════════ A. Matriz de cruces, periodos, recálculo, versiones y los dos Excel ═════════

    [Fact]
    public async Task R32_los_cruces_con_feriado_se_clasifican_por_tramo_calendario_en_los_dos_periodos_las_versiones_y_los_dos_Excel()
    {
        foreach (var dia in new[] { 18, 19, 22 })
        {
            await FeriadoAsync(dia);
        }

        var w1 = await NocAsync("N1LABFER", 11, 17);                  // mar 17 (PA) → mié 18 feriado (primer día de PB)
        var w2 = await NocAsync("N2FERFER", 11, 18);                  // mié 18 feriado → jue 19 feriado
        var w3 = await NocAsync("N3FERLAB", 11, 19);                  // jue 19 feriado → vie 20 laborable
        var w4 = await NocAsync("N4SABDOM", 11, 21);                  // sáb 21 → dom 22 feriado
        var w5 = await NocAsync("N5DOMLUN", 11, 22);                  // dom 22 feriado → lun 23
        var w6 = await PersonaAsync("D6DIUFER", _diu);                // DIU feriado 18 con horas adicionales
        await _arnes.ImportarAsync(_planta, _equipo, [(w6.Numero, H(11, 18, 7, 0)), (w6.Numero, H(11, 18, 19, 51))]);
        var w7 = await NocAsync("N7LABFERADIC", 11, 17, 5, 51);       // mar 17 → mié 18 feriado, 30 min después del fin
        var w8 = await NocAsync("N8FERLABADIC", 11, 19, 5, 51);       // jue 19 feriado → vie 20, 30 min después del fin

        foreach (var periodo in new[] { _pa, _pb, _pa, _pb })           // el recálculo es idempotente
        {
            await _arnes.RecalcularAsync(periodo);
        }

        var esperado = new (string Caso, (long Id, string Numero, string Dni) P, DateOnly Inicio, (int, int, int, int, int) Fila)[]
        {
            ("N1 laborable→feriado", w1, D(11, 17), (576, 255, 0, 0, 321)),
            ("N2 feriado→feriado", w2, D(11, 18), (576, 0, 0, 0, 576)),
            ("N3 feriado→laborable", w3, D(11, 19), (576, 321, 0, 0, 255)),
            ("N4 sábado→domingo feriado", w4, D(11, 21), (576, 0, 120, 135, 321)),
            ("N5 domingo feriado→lunes", w5, D(11, 22), (576, 321, 0, 0, 255)),
            ("D6 DIU feriado con horas adicionales", w6, D(11, 18), (726, 0, 0, 0, 726)),
            ("N7 laborable→feriado con 30 min extra", w7, D(11, 17), (606, 255, 0, 0, 351)),
            ("N8 feriado→laborable con 30 min extra", w8, D(11, 19), (606, 321, 30, 0, 255)),
        };

        foreach (var (caso, p, inicio, fila) in esperado)
        {
            var dia = await _arnes.DiaAsync(p.Id, inicio);
            salida.WriteLine($"R32|{caso}|{dia.Fecha:dd/MM} {dia.TipoDiaNoLaborable} trab={dia.MinutosTrabajados} ord={dia.MinutosOrdinarios} " +
                             $"x25={dia.MinutosExtra25} x35={dia.MinutosExtra35} he100={He100(dia)} noc={dia.MinutosNocturnos} | {dia.Observacion}");
            Min(dia).ShouldBe(fila, caso);

            // Ningún minuto se duplica ni se pierde: la jornada vive entera en su fecha de inicio y la fila siguiente no suma.
            var suma = await SumaAsync(p.Id);
            suma.Trab.ShouldBe(fila.Item1, $"{caso}: suma entre días y periodos");
            (await _arnes.DiaAsync(p.Id, inicio.AddDays(1))).MinutosTrabajados.ShouldBe(0, $"{caso}: la fila siguiente no suma minutos");
            suma.Ord.ShouldBe(fila.Item2, caso);
            suma.Cien.ShouldBe(fila.Item5, caso);
        }

        // La jornada que nace en PA con destino al primer día de PB vive en PA, y PB no la vuelve a contar.
        (await _arnes.DiaAsync(w1.Id, D(11, 17))).PeriodoId.ShouldBe(_pa);
        (await _arnes.DiaAsync(w1.Id, D(11, 18))).PeriodoId.ShouldBe(_pb);
        (await _arnes.DiaAsync(w1.Id, D(11, 18))).MinutosTrabajados.ShouldBe(0);
        (await _arnes.DiaAsync(w1.Id, D(11, 18))).Estado.ShouldBe(EstadoTareo.Feriado, "el feriado sin jornada propia sigue siendo feriado no trabajado");

        // La nocturnidad física no cambia por partir la clasificación: 22:00–05:21 menos 15 min de refrigerio.
        (await _arnes.DiaAsync(w1.Id, D(11, 17))).MinutosNocturnos.ShouldBe(426);
        (await _arnes.DiaAsync(w3.Id, D(11, 19))).MinutosNocturnos.ShouldBe(426);

        // Liquidación por concepto (minutos, sin dinero): PA y PB.
        async Task<(int Ordinarios, Dictionary<ConceptoSobretasa, int> Conceptos)> LiquidacionAsync(long periodo)
        {
            var l = (await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCalculoTareo>().LiquidarPeriodoAsync(periodo))).ShouldNotBeNull();
            salida.WriteLine($"R32|liquidación {periodo}|ord={l.MinutosOrdinarios} " +
                             string.Join(" ", l.Conceptos.Select(c => $"{c.Concepto}={c.Minutos}")));

            return (l.MinutosOrdinarios, l.Conceptos.ToDictionary(c => c.Concepto, c => c.Minutos));
        }

        var (ordA, liqA) = await LiquidacionAsync(_pa);
        var (ordB, liqB) = await LiquidacionAsync(_pb);
        ordA.ShouldBe(255 + 255, "PA: ordinarios de N1 y N7");
        liqA[ConceptoSobretasa.FeriadoTrabajado].ShouldBe(321 + 351, "PA: el tramo dentro del feriado de N1 y N7");
        liqA[ConceptoSobretasa.DescansoSemanalTrabajado].ShouldBe(0);
        ordB.ShouldBe(321 + 321 + 321, "PB: ordinarios fuera del feriado de N3, N5 y N8");
        liqB[ConceptoSobretasa.HoraExtraPrimerasDos].ShouldBe(120 + 30);
        liqB[ConceptoSobretasa.HoraExtraAdicionales].ShouldBe(135);
        liqB[ConceptoSobretasa.DescansoSemanalTrabajado].ShouldBe(321, "el sábado que entra al domingo conserva su concepto");
        liqB[ConceptoSobretasa.FeriadoTrabajado].ShouldBe(576 + 255 + 255 + 726 + 255, "PB: N2 + N3 + N5 + D6 + N8");

        // Versiones: v1 de cada periodo, con integridad y con el marcador del motor del reparto por tramo calendario.
        var vA = await _arnes.GenerarVersionAsync(_planta, _pa, "R3.2 PA");
        var vB1 = await _arnes.GenerarVersionAsync(_planta, _pb, "R3.2 PB v1");
        (await _arnes.IntegridadAsync(vA.Id)).ShouldBeTrue();
        (await _arnes.IntegridadAsync(vB1.Id)).ShouldBeTrue();
        (await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking().Where(v => v.Id == vB1.Id).Select(v => v.VersionMotor).SingleAsync()))
            .ShouldBe(HorasExtraCienTareoFinal.VersionConNocturnosExactos);

        void ComprobarLibros(byte[] trabajoLibro, byte[] finalLibro, (long Id, string Numero, string Dni) p, decimal ord, decimal x25, decimal x35, decimal cien, string quien)
        {
            using var lt = ExcelLector.Abrir(trabajoLibro);
            using var lf = ExcelLector.Abrir(finalLibro);
            var ht = lt.Worksheet("Tareo");
            var hf = lf.Worksheet(1);
            var ft = ExcelLector.FilaDeDni(ht, p.Dni, 2, 7).ShouldNotBeNull();
            var ff = ExcelLector.FilaDeDni(hf, p.Dni, 2, 4).ShouldNotBeNull();
            (ExcelLector.Numero(ht, ft, 30), ExcelLector.Numero(ht, ft, 31), ExcelLector.Numero(ht, ft, 32), ExcelLector.Numero(ht, ft, 33))
                .ShouldBe((ord, x25, x35, cien), $"{quien}: Excel de trabajo");
            (ExcelLector.Numero(hf, ff, 40), ExcelLector.Numero(hf, ff, 41), ExcelLector.Numero(hf, ff, 42), ExcelLector.Numero(hf, ff, 43))
                .ShouldBe((ord, x25, x35, cien), $"{quien}: Excel final");
        }

        var trabajoA = await _arnes.ExcelDeTrabajoAsync(_planta, _pa);
        var trabajoB = await _arnes.ExcelDeTrabajoAsync(_planta, _pb);
        var finalA = await _arnes.ExcelFinalAsync(vA.Id);
        var finalB1 = await _arnes.ExcelFinalAsync(vB1.Id);

        ComprobarLibros(trabajoA.Libro, finalA, w1, Horas(255), 0m, 0m, Horas(321), "N1");
        ComprobarLibros(trabajoA.Libro, finalA, w7, Horas(255), 0m, 0m, Horas(351), "N7");
        ComprobarLibros(trabajoB.Libro, finalB1, w2, 0m, 0m, 0m, Horas(576), "N2");
        ComprobarLibros(trabajoB.Libro, finalB1, w3, Horas(321), 0m, 0m, Horas(255), "N3");
        ComprobarLibros(trabajoB.Libro, finalB1, w4, 0m, Horas(120), Horas(135), Horas(321), "N4");
        ComprobarLibros(trabajoB.Libro, finalB1, w5, Horas(321), 0m, 0m, Horas(255), "N5");
        ComprobarLibros(trabajoB.Libro, finalB1, w6, 0m, 0m, 0m, Horas(726), "D6");
        ComprobarLibros(trabajoB.Libro, finalB1, w8, Horas(321), Horas(30), 0m, Horas(255), "N8");

        (await ComparadorDeLibros.CompararAsync(_arnes, _planta, _pa, vA.Id, [w1.Id, w7.Id])).ShouldBeEmpty();
        (await ComparadorDeLibros.CompararAsync(_arnes, _planta, _pb, vB1.Id, [w2.Id, w3.Id, w4.Id, w5.Id, w6.Id, w8.Id])).ShouldBeEmpty();

        // Nocturnidad al 100 % en el Excel final: N3 trabaja de 22:00 a 00:00 dentro del feriado (120 − 15 de refrigerio).
        using (var libro = ExcelLector.Abrir(finalB1))
        {
            var hoja = libro.Worksheet(1);
            var fila = ExcelLector.FilaDeDni(hoja, w3.Dni, 2, 4).ShouldNotBeNull();
            var nocturno100 = ExcelLector.Numero(hoja, fila, 47);
            salida.WriteLine($"R32|Excel final N3 nocturnas al 100 % = {nocturno100}");
            nocturno100.ShouldBe(Horas(105));

            // N5 igual: domingo feriado 19:00–00:00 con el mismo refrigerio.
            ExcelLector.Numero(hoja, ExcelLector.FilaDeDni(hoja, w5.Dni, 2, 4).ShouldNotBeNull(), 47).ShouldBe(Horas(105));
        }

        // v2: un cambio posterior (otra jornada en el periodo) genera la versión 2 sin tocar la 1; los dos Excel conservan sus cifras.
        var w9 = await NocAsync("N9FERLABEXTRA", 11, 19);
        await _arnes.RecalcularAsync(_pb);
        var vB2 = await _arnes.GenerarVersionAsync(_planta, _pb, "R3.2 PB v2");
        vB2.Numero.ShouldBe(vB1.Numero + 1);
        (await _arnes.IntegridadAsync(vB1.Id)).ShouldBeTrue("la v1 no se reescribe");
        (await _arnes.VersionesAsync(_planta, _pb)).Single(v => v.Id == vB1.Id).HuellaContenido.ShouldBe(vB1.HuellaContenido);
        vB2.HuellaContenido.ShouldNotBe(vB1.HuellaContenido);

        var finalB2 = await _arnes.ExcelFinalAsync(vB2.Id);
        var trabajoB2 = await _arnes.ExcelDeTrabajoAsync(_planta, _pb);
        ComprobarLibros(trabajoB2.Libro, finalB2, w3, Horas(321), 0m, 0m, Horas(255), "N3 v2");
        ComprobarLibros(trabajoB2.Libro, finalB2, w9, Horas(321), 0m, 0m, Horas(255), "N9 v2");
        ComprobarLibros(trabajoB2.Libro, await _arnes.ExcelFinalAsync(vB1.Id), w3, Horas(321), 0m, 0m, Horas(255), "N3 v1 tras generar la v2");
        (await ComparadorDeLibros.CompararAsync(_arnes, _planta, _pb, vB2.Id, [w2.Id, w3.Id, w4.Id, w5.Id, w6.Id, w8.Id, w9.Id])).ShouldBeEmpty();
    }

    // ═════════ B. Un feriado agregado después: el periodo anterior pasa a desactualizado ═════════

    [Fact]
    public async Task R32_un_feriado_agregado_despues_obliga_a_recalcular_el_periodo_que_termina_el_dia_anterior()
    {
        var w = await NocAsync("TARDIAFER", 11, 17);       // mar 17 → mié 18, último día de PA
        await _arnes.RecalcularAsync(_pa);
        var antes = await _arnes.DiaAsync(w.Id, D(11, 17));
        Min(antes).ShouldBe((576, 576, 0, 0, 0), "sin feriado el día siguiente, la NOC es ordinaria completa");

        await Task.Delay(1100);   // CreadoEn del feriado tiene que ser posterior a CalculadoEn del tareo
        await FeriadoAsync(18);

        var metadatos = await _arnes.MetadatosAsync(_planta, _pa);
        metadatos.Calculo.Desactualizado.ShouldBeTrue("un feriado el día siguiente al rango cambia la última jornada nocturna");

        await _arnes.RecalcularAsync(_pa);
        var despues = await _arnes.DiaAsync(w.Id, D(11, 17));
        Min(despues).ShouldBe((576, 255, 0, 0, 321));
        (await _arnes.MetadatosAsync(_planta, _pa)).Calculo.Desactualizado.ShouldBeFalse();
    }

    // ═════════ C. Versiones anteriores: no se reinterpretan ═════════

    [Fact]
    public void R32_una_version_sellada_con_el_motor_anterior_se_proyecta_como_siempre()
    {
        static VersionTareo Version(string motor, params VersionTareoDia[] dias)
        {
            var v = new VersionTareo
            {
                PlantaId = 3, PeriodoId = 1, Numero = 1, PlantaNombre = "PLANTA 1", PeriodoCodigo = "2026-11",
                PeriodoNombre = "Noviembre 2026", FechaInicio = new DateOnly(2026, 11, 1), FechaFin = new DateOnly(2026, 11, 30),
                RazonSocial = "CA OUTSOURCING SAC", NombreMes = "NOVIEMBRE", ValidadaEn = new DateTime(2026, 12, 1),
                ValidadaPor = "coordinador", Motivo = "prueba", VersionMotor = motor
            };
            v.Trabajadores.Add(new VersionTareoTrabajador
            {
                TrabajadorId = 1, Orden = 1, Documento = "10000001", ApellidosYNombres = "PRUEBA, UNO", Empresa = "CA OUTSOURCING SAC",
                Planta = "PLANTA 1", FechaIngreso = new DateOnly(2022, 1, 1)
            });
            foreach (var d in dias)
            {
                v.Dias.Add(d);
            }

            return v;
        }

        // Feriado 18/11 que un motor anterior guardó con 576 ordinarios y la salida al día siguiente.
        var viejoFeriado = new VersionTareoDia
        {
            TrabajadorId = 1, Fecha = new DateOnly(2026, 11, 18), Estado = EstadoTareo.Puntual, TipoDiaNoLaborable = TipoDiaNoLaborable.Feriado,
            EntradaReal = new DateTime(2026, 11, 18, 19, 0, 0), SalidaReal = new DateTime(2026, 11, 19, 5, 21, 0),
            MinutosTrabajados = 576, MinutosOrdinarios = 576, MinutosNocturnos = 426
        };
        // El mismo feriado como lo guarda el motor del reparto por tramo calendario.
        var nuevoFeriado = new VersionTareoDia
        {
            TrabajadorId = 1, Fecha = new DateOnly(2026, 11, 18), Estado = EstadoTareo.Puntual, TipoDiaNoLaborable = TipoDiaNoLaborable.Feriado,
            EntradaReal = new DateTime(2026, 11, 18, 19, 0, 0), SalidaReal = new DateTime(2026, 11, 19, 5, 21, 0),
            MinutosTrabajados = 576, MinutosOrdinarios = 321, MinutosNocturnos = 426
        };

        var sinMarcador = ConstructorTareoFinalHistorico.Construir(Version("motor-no-versionado", viejoFeriado)).Tareo.Single();
        var v1 = ConstructorTareoFinalHistorico.Construir(Version(HorasExtraCienTareoFinal.VersionConProyeccion, viejoFeriado)).Tareo.Single();
        var v2Viejo = ConstructorTareoFinalHistorico.Construir(Version(HorasExtraCienTareoFinal.VersionConTramoCalendario, viejoFeriado)).Tareo.Single();
        var v2Nuevo = ConstructorTareoFinalHistorico.Construir(Version(HorasExtraCienTareoFinal.VersionConTramoCalendario, nuevoFeriado)).Tareo.Single();

        // Las versiones selladas antes de F6-R3.2 llevan el feriado completo al 100 %, como siempre; no se reinterpretan sus ordinarios.
        foreach (var fila in new[] { sinMarcador, v1 })
        {
            (fila.MinutosOrdinarios, fila.MinutosNoLaborable).ShouldBe((0, 576));
        }

        // Una fila vieja sin cruce de medianoche con ordinarios (motor anterior a R3) tampoco se reparte, aunque la versión sea nueva.
        var diurnoViejo = new VersionTareoDia
        {
            TrabajadorId = 1, Fecha = new DateOnly(2026, 11, 18), Estado = EstadoTareo.Puntual, TipoDiaNoLaborable = TipoDiaNoLaborable.Feriado,
            EntradaReal = new DateTime(2026, 11, 18, 7, 0, 0), SalidaReal = new DateTime(2026, 11, 18, 17, 21, 0),
            MinutosTrabajados = 576, MinutosOrdinarios = 576
        };
        var diurno = ConstructorTareoFinalHistorico.Construir(Version(HorasExtraCienTareoFinal.VersionConTramoCalendario, diurnoViejo)).Tareo.Single();
        (diurno.MinutosOrdinarios, diurno.MinutosNoLaborable).ShouldBe((0, 576));

        // Lo cruzado de una fila v2 se reparte: 321 ordinarios fuera del feriado y 255 al 100 %.
        (v2Nuevo.MinutosOrdinarios, v2Nuevo.MinutosNoLaborable, v2Nuevo.MinutosNoLaborableNocturnos).ShouldBe((321, 255, 105));

        // Una fila de feriado de un motor anterior (todo clasificado como ordinario, sin remanente) no se reinterpreta
        // como cruce aunque la versión se selle con el motor nuevo: todo lo trabajado sigue yendo al 100 %.
        (v2Viejo.MinutosOrdinarios, v2Viejo.MinutosNoLaborable).ShouldBe((0, 576));
    }
}
