using System.Globalization;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Solicitudes;
using ControlMarcacion.Application.Solicitudes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Justificaciones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using Xunit.Abstractions;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-R3.1 — cierre de regresión: jornadas nocturnas que atraviesan un feriado, movilidad (trazabilidad, versiones y libros).
/// Nació como diagnóstico (sección 18 del informe) y desde F6-R3.2 fija el reparto por día calendario: las líneas
/// <c>R31|…</c> y <c>CAL|…</c> siguen imprimiendo lo obtenido junto al esperado por calendario.
/// </summary>
public sealed class FeriadosNocturnosYMovilidadR31Tests(ITestOutputHelper salida) : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private long _planta;
    private long _equipo;
    private long _diu;
    private long _noc;
    private long _p1;
    private int _numero = 1500;
    private readonly List<long> _trabajadores = [];

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _planta = await _arnes.PlantaPorCodigoAsync("013");
        _equipo = await _arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        _diu = await _arnes.TurnoPorCodigoAsync("DIU");
        _noc = await _arnes.TurnoPorCodigoAsync("NOC");
        _p1 = await _arnes.CrearPeriodoAsync("R31-P1", D(10, 26), D(11, 25));
        await _arnes.CoberturaAsync(_planta, _equipo, D(10, 26), D(11, 25), 0);
        // Feriados: miércoles 18 y jueves 19 (seguidos) y domingo 22 (coincide con el descanso semanal).
        foreach (var (dia, nombre) in new[] { (18, "Feriado A"), (19, "Feriado B (seguido)"), (22, "Feriado en domingo") })
        {
            await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioFeriados>().GuardarAsync(
                new GuardarFeriadoRequest { Fecha = D(11, dia), Descripcion = nombre }, Usuario));
        }
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    private async Task<(long Id, string Numero)> PersonaAsync(string apellido, long? turno)
    {
        var numero = (++_numero).ToString(CultureInfo.InvariantCulture);
        var id = await _arnes.CrearTrabajadorAsync(_planta, _equipo, numero, turno, apellido, D(10, 26));
        _trabajadores.Add(id);

        return (id, numero);
    }

    private async Task MarcarAsync(string numero, params DateTime[] marcas) =>
        await _arnes.ImportarAsync(_planta, _equipo, marcas.Select(m => (numero, m)));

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

    // F6-R3.2: el 100 % es siempre el remanente (un feriado completo guarda 0/0/0, un cruce guarda los ordinarios fuera del feriado).
    private static int He100(TareoDiario d) =>
        Math.Max(0, d.MinutosTrabajados - d.MinutosOrdinarios - d.MinutosExtra25 - d.MinutosExtra35);

    private static string Fila(TareoDiario d) =>
        $"{d.Fecha:dd/MM} {d.TipoDiaNoLaborable} {d.Estado} trab={d.MinutosTrabajados} ord={d.MinutosOrdinarios} x25={d.MinutosExtra25} x35={d.MinutosExtra35} he100={He100(d)}";

    /// <summary>Fecha → es día no laborable (feriado o domingo): calendario fijo de estas pruebas.</summary>
    private static bool EsNoLaborable(DateOnly f) => f.DayOfWeek == DayOfWeek.Sunday || f.Day is 18 or 19 or 22;

    /// <summary>
    /// Partición por día calendario de una jornada con refrigerio dentro del tramo del día de inicio (ventana 21:30–22:15 para NOC):
    /// minutos efectivos del día de inicio y del día siguiente, y si cada uno cae en día no laborable.
    /// </summary>
    private string Calendario(string caso, DateOnly inicio, int refrigerioEnPrimerTramo)
    {
        var fin = inicio.AddDays(1);
        var primer = 300 - refrigerioEnPrimerTramo;   // 19:00–24:00
        const int segundo = 321;                        // 00:00–05:21
        var linea = $"CAL|{caso}|{inicio:dd/MM} {(EsNoLaborable(inicio) ? "NO LABORABLE→HE100" : "laborable")} {primer} min | {fin:dd/MM} {(EsNoLaborable(fin) ? "NO LABORABLE→HE100" : "laborable")} {segundo} min";
        salida.WriteLine(linea);

        return linea;
    }

    private async Task<(long Id, string Numero)> NocAsync(string apellido, int dia)
    {
        var p = await PersonaAsync(apellido, _noc);
        await MarcarAsync(p.Numero, H(11, dia, 19, 0), H(11, dia + 1, 5, 21));

        return p;
    }

    // ═════════ 1. Feriados nocturnos, feriados seguidos, feriado en domingo, refrigerio y horas adicionales ═════════

    [Fact]
    public async Task R31_las_jornadas_nocturnas_que_cruzan_un_feriado_se_atribuyen_al_dia_de_inicio_sin_duplicar_ni_perder_minutos()
    {
        await ConfigurarVentanaAsync(_noc, new(21, 30), new(22, 15));
        await ConfigurarVentanaAsync(_diu, new(12, 30), new(13, 15));

        var n1 = await NocAsync("N1TERMINAFER", 17);    // mar 17 (laborable) → mié 18 (feriado)
        var n2 = await NocAsync("N2FERFER", 18);        // mié 18 (feriado) → jue 19 (feriado)
        var n3 = await NocAsync("N3FERLAB", 19);        // jue 19 (feriado) → vie 20 (laborable)
        var n4 = await NocAsync("N4SABDOMFER", 21);     // sáb 21 → dom 22 (feriado + descanso)
        var n5 = await NocAsync("N5DOMFERLUN", 22);     // dom 22 (feriado + descanso) → lun 23 (laborable)
        var d1 = await PersonaAsync("D1DOMFER", _diu);  // DIU en feriado domingo
        var d2 = await PersonaAsync("D2FERADIC", _diu); // DIU en feriado con horas adicionales
        await MarcarAsync(d1.Numero, H(11, 22, 7, 0), H(11, 22, 17, 21));
        await MarcarAsync(d2.Numero, H(11, 18, 7, 0), H(11, 18, 19, 51));

        await _arnes.RecalcularAsync(_p1);
        await _arnes.RecalcularAsync(_p1);   // idempotente

        var casos = new (string Caso, long Id, DateOnly Inicio, (int Trab, int Ord, int X25, int X35, int He100) Actual)[]
        {
            // F6-R3.2: antes N1 daba (576, 576, 0, 0, 0), N3 y N5 daban (576, 0, 0, 0, 576) por la fecha de inicio.
            ("N1 NOC 17→18(feriado)", n1.Id, D(11, 17), (576, 255, 0, 0, 321)),
            ("N2 NOC 18(fer)→19(fer)", n2.Id, D(11, 18), (576, 0, 0, 0, 576)),
            ("N3 NOC 19(fer)→20(lab)", n3.Id, D(11, 19), (576, 321, 0, 0, 255)),
            ("N4 NOC sáb 21→dom 22(feriado)", n4.Id, D(11, 21), (576, 0, 120, 135, 321)),
            ("N5 NOC dom 22(feriado)→lun 23", n5.Id, D(11, 22), (576, 321, 0, 0, 255)),
        };

        foreach (var (caso, id, inicio, actual) in casos)
        {
            var d1fila = await _arnes.DiaAsync(id, inicio);
            var d2fila = await _arnes.DiaAsync(id, inicio.AddDays(1));
            salida.WriteLine($"R31|{caso}|fila inicio: {Fila(d1fila)}");
            salida.WriteLine($"R31|{caso}|fila siguiente: {Fila(d2fila)}");
            Calendario(caso, inicio, refrigerioEnPrimerTramo: 45);

            (d1fila.MinutosTrabajados, d1fila.MinutosOrdinarios, d1fila.MinutosExtra25, d1fila.MinutosExtra35, He100(d1fila)).ShouldBe(actual, caso);
            // Ni se duplica ni se pierde: la jornada completa vive en la fila del día de inicio.
            (d1fila.MinutosTrabajados + d2fila.MinutosTrabajados).ShouldBe(576, caso);
            d2fila.MinutosTrabajados.ShouldBe(0, $"{caso}: la fila siguiente no suma minutos");
        }

        var dd1 = await _arnes.DiaAsync(d1.Id, D(11, 22));
        var dd2 = await _arnes.DiaAsync(d2.Id, D(11, 18));
        salida.WriteLine($"R31|D1 DIU feriado en domingo|{Fila(dd1)} coincidencia={dd1.CoincidenciaFeriadoDescanso}");
        salida.WriteLine($"R31|D2 DIU feriado 07:00–19:51 con ventana 12:30–13:15|{Fila(dd2)}");
        (dd1.MinutosTrabajados, dd1.MinutosOrdinarios, He100(dd1)).ShouldBe((576, 0, 576));
        (dd2.MinutosTrabajados, dd2.MinutosOrdinarios, dd2.MinutosExtra25, dd2.MinutosExtra35, He100(dd2)).ShouldBe((726, 0, 0, 0, 726));

        // Libros: TareoDiario = Excel de trabajo = Excel final para las siete personas.
        var version = await _arnes.GenerarVersionAsync(_planta, _p1, "R3.1 feriados nocturnos");
        var diferencias = await ComparadorDeLibros.CompararAsync(_arnes, _planta, _p1, version.Id, _trabajadores);
        diferencias.ShouldBeEmpty(string.Join(Environment.NewLine, diferencias));
    }

    // ═════════ 2 y 3. Movilidad: trazabilidad, biométrica intacta, versiones y libros ═════════

    [Fact]
    public async Task R31_movilidad_se_acredita_una_vez_conserva_la_marca_real_y_las_versiones_historicas_y_libros_coinciden()
    {
        var tipo = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTiposAusencia>().GuardarAsync(
            new GuardarTipoAusenciaRequest
            {
                Codigo = "MOV", Nombre = "Movilidad empresarial", Comportamiento = ComportamientoAusencia.MovilidadEmpresarial,
                ComputaComoAsistencia = true, EsPorHoras = true
            }, Usuario));
        var total = await PersonaAsync("MOV40", _diu);
        var parcial = await PersonaAsync("MOV30", _diu);
        foreach (var p in new[] { total, parcial })
        {
            await MarcarAsync(p.Numero, H(11, 23, 7, 40), H(11, 23, 17, 21));
        }

        await _arnes.RecalcularAsync(_p1);
        var v1 = await _arnes.GenerarVersionAsync(_planta, _p1, "R3.1 antes de la movilidad");
        var marcasAntes = await _arnes.LeerAsync(c => c.MarcacionesCrudas.AsNoTracking()
            .Where(m => m.IdMarcador == total.Numero || m.IdMarcador == parcial.Numero)
            .OrderBy(m => m.IdMarcador).ThenBy(m => m.FechaHora).Select(m => m.IdMarcador + "|" + m.FechaHora.ToString("O")).ToListAsync());

        foreach (var (p, fin) in new[] { (total, new TimeOnly(7, 40)), (parcial, new TimeOnly(7, 30)) })
        {
            await _arnes.ComoCoordinadorAsync(async sp =>
            {
                var solicitudes = sp.GetRequiredService<IServicioSolicitudes>();
                var id = await solicitudes.GuardarAsync(new GuardarSolicitudRequest
                {
                    TrabajadorId = p.Id, TipoAusenciaId = tipo, FechaInicio = D(11, 23), FechaFin = D(11, 23),
                    HoraInicio = new(7, 0), HoraFin = fin, Observacion = "Movilidad de la empresa llegó tarde"
                }, Usuario);
                await solicitudes.AprobarAsync(id, Usuario);
            });
        }

        await _arnes.RecalcularAsync(_p1);
        await _arnes.RecalcularAsync(_p1);

        var dTotal = await _arnes.DiaAsync(total.Id, D(11, 23));
        var dParcial = await _arnes.DiaAsync(parcial.Id, D(11, 23));
        salida.WriteLine($"R31|MOV 40/40|{Fila(dTotal)} tard={dTotal.MinutosTardanza} entrada={dTotal.EntradaReal:HH:mm} just={dTotal.JustificacionId}");
        salida.WriteLine($"R31|MOV 30/40|{Fila(dParcial)} tard={dParcial.MinutosTardanza} entrada={dParcial.EntradaReal:HH:mm} just={dParcial.JustificacionId}");
        (dTotal.MinutosTardanza, dTotal.MinutosTrabajados, dTotal.MinutosOrdinarios).ShouldBe((0, 576, 576));
        (dParcial.MinutosTardanza, dParcial.MinutosTrabajados, dParcial.MinutosOrdinarios).ShouldBe((10, 566, 566));
        dTotal.EntradaReal.ShouldBe(H(11, 23, 7, 40));

        // Biométrica intacta: las mismas marcas crudas, sin ninguna nueva.
        var marcasDespues = await _arnes.LeerAsync(c => c.MarcacionesCrudas.AsNoTracking()
            .Where(m => m.IdMarcador == total.Numero || m.IdMarcador == parcial.Numero)
            .OrderBy(m => m.IdMarcador).ThenBy(m => m.FechaHora).Select(m => m.IdMarcador + "|" + m.FechaHora.ToString("O")).ToListAsync());
        marcasDespues.ShouldBe(marcasAntes);

        // Trazable: la justificación guarda quién, cuándo, cuántos minutos y la solicitud que la originó; el tareo la referencia.
        var just = await _arnes.LeerAsync(c => c.Justificaciones.AsNoTracking().Where(j => j.TrabajadorId == total.Id).ToListAsync());
        just.Count.ShouldBe(1);
        (just[0].Tipo, just[0].Estado, just[0].MinutosJustificados, just[0].TipoAusenciaId).ShouldBe((TipoJustificacion.PermisoParcial, EstadoJustificacion.Aprobada, 40, tipo));
        just[0].SolicitudAusenciaId.ShouldNotBeNull();
        just[0].RegistradoPorUsuario.ShouldNotBeNullOrWhiteSpace();
        just[0].Motivo.ShouldNotBeNullOrWhiteSpace();
        dTotal.JustificacionId.ShouldBe(just[0].Id);
        dTotal.Observacion.ShouldNotBeNull().ShouldContain("MOVILIDAD EMPRESARIAL");

        // v1 histórica intacta, v2 nueva; Excel de v1 conserva las 8,93 h antiguas y el de v2 lleva 9,60 h acreditadas.
        (await _arnes.IntegridadAsync(v1.Id)).ShouldBeTrue();
        var v2 = await _arnes.GenerarVersionAsync(_planta, _p1, "R3.1 con la movilidad");
        var previa = (await _arnes.VersionesAsync(_planta, _p1)).Single(v => v.Id == v1.Id);
        previa.HuellaContenido.ShouldBe(v1.HuellaContenido);
        v2.HuellaContenido.ShouldNotBe(v1.HuellaContenido);

        var dni = await _arnes.LeerAsync(c => c.Trabajadores.AsNoTracking().Where(t => t.Id == total.Id).Select(t => t.NumeroDocumento).SingleAsync());
        decimal OrdinariasFinal(byte[] libro)
        {
            using var l = ExcelLector.Abrir(libro);
            var fila = ExcelLector.FilaDeDni(l.Worksheet(1), dni, 2, 4).ShouldNotBeNull();
            return ExcelLector.Numero(l.Worksheet(1), fila, 40);
        }

        var ordV1 = OrdinariasFinal(await _arnes.ExcelFinalAsync(v1.Id));
        var ordV2 = OrdinariasFinal(await _arnes.ExcelFinalAsync(v2.Id));
        salida.WriteLine($"R31|Excel final ordinarias del trabajador 40/40|v1={ordV1} v2={ordV2}");
        ordV1.ShouldBe(8.93m);
        ordV2.ShouldBe(9.60m);

        var diferencias = await ComparadorDeLibros.CompararAsync(_arnes, _planta, _p1, v2.Id, _trabajadores);
        diferencias.ShouldBeEmpty(string.Join(Environment.NewLine, diferencias));
    }
}
