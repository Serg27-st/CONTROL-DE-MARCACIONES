using System.Globalization;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Solicitudes;
using ControlMarcacion.Application.Solicitudes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using Xunit.Abstractions;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-R1.1 — el umbral de salida del sábado se aplica igual venga el turno de una asignación individual, de una cuadrilla
/// automática, de una finita o de una excepción autorizada; y no altera lunes a viernes ni domingo de un turno «todos los días»
/// en cuadrilla (la regla no se impone a configuraciones sin umbral).
/// </summary>
public sealed class SabadoUmbralPorFuenteR11Tests(ITestOutputHelper salida) : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private long _planta;
    private long _equipo;
    private long _diu;
    private long _p1;
    private int _numero = 900;
    private readonly List<long> _trabajadores = [];

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _planta = await _arnes.PlantaPorCodigoAsync("013");
        _equipo = await _arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        _diu = await _arnes.TurnoPorCodigoAsync("DIU");
        _p1 = await _arnes.CrearPeriodoAsync("R11-P1", D(10, 26), D(11, 25));
        await _arnes.CoberturaAsync(_planta, _equipo, D(10, 26), D(11, 25), 0);
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    private async Task<(long Id, string Numero)> PersonaAsync(string apellido, long? turno, long? cuadrilla = null)
    {
        var numero = (++_numero).ToString(CultureInfo.InvariantCulture);
        var id = await _arnes.CrearTrabajadorAsync(_planta, _equipo, numero, turno, apellido, D(10, 26), cuadrillaId: cuadrilla);
        _trabajadores.Add(id);

        return (id, numero);
    }

    private async Task MarcarAsync(string numero, params DateTime[] marcas) =>
        await _arnes.ImportarAsync(_planta, _equipo, marcas.Select(m => (numero, m)));

    private async Task<long> CuadrillaAsync(string codigo, long turno, ModalidadProgramacionCuadrilla modalidad)
    {
        var id = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>().GuardarAsync(
            new GuardarCuadrillaRequest { Codigo = codigo, Nombre = $"Cuadrilla {codigo}", PlantaId = _planta }, Usuario));
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>().ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = id, Desde = D(10, 26), Modalidad = modalidad,
                Tramos = [new TramoProgramadoRequest { TurnoId = turno, Dias = 28 }]
            }, Usuario));

        return id;
    }

    private async Task ExcepcionAsync(long trabajador, DateOnly fecha, long turno)
    {
        var solicitud = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioSolicitudes>().GuardarCambioTurnoAsync(
            new GuardarCambioTurnoRequest { TrabajadorId = trabajador, FechaEfectiva = fecha, TurnoId = turno, Motivo = "Sábado de refuerzo R1.1" }, Usuario));
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioSolicitudes>()
            .ResolverCambioTurnoAsync(solicitud, true, "Aprobada para la prueba", "coordinadora-r11"));
    }

    private static int Brutos(TareoDiario d) =>
        d.EntradaReal is { } e && d.SalidaReal is { } s ? (int)(s - e).TotalMinutes : 0;

    private static (int Trab, int Ord, int X25, int X35, int Desc) Huella(TareoDiario d) =>
        (d.MinutosTrabajados, d.MinutosOrdinarios, d.MinutosExtra25, d.MinutosExtra35, Brutos(d) - d.MinutosTrabajados);

    [Fact]
    public async Task R11_las_salidas_de_las_15_horas_dan_479_y_480_en_las_cuatro_fuentes_y_el_resto_de_la_semana_no_cambia()
    {
        // Turno GCA: «todos los días», 07:00–15:45, refrigerio 45, umbral 15:00. Turno testigo: idéntico, sin umbral.
        var gca = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTurnos>().GuardarAsync(
            new GuardarTurnoRequest
            {
                Codigo = "R11GCA", Nombre = "R1.1 con umbral", HoraInicio = new(7, 0), HoraFin = new(15, 45), MinutosRefrigerio = 45,
                MinutosJornadaOrdinaria = 480, DiasAplicables = DiasSemana.Todos, UmbralSalidaRefrigerio = new(15, 0), PlantasHabilitadas = [_planta]
            }, Usuario));
        var testigo = await _arnes.CrearTurnoAsync("R11TST", "R1.1 sin umbral", new TimeOnly(7, 0), new TimeOnly(15, 45), 45, 0, 480, dias: DiasSemana.Todos);

        var cuadrillaAuto = await CuadrillaAsync("R11A", gca, ModalidadProgramacionCuadrilla.Automatica);
        var cuadrillaFinita = await CuadrillaAsync("R11F", gca, ModalidadProgramacionCuadrilla.Finita);
        var cuadrillaTestigo = await CuadrillaAsync("R11T", testigo, ModalidadProgramacionCuadrilla.Automatica);

        var casos = new List<(string Fuente, int Hora, int Minuto, long Id)>();
        foreach (var (hora, minuto) in new[] { (14, 59), (15, 0) })
        {
            var sufijo = $"{hora}{minuto:00}";
            var individual = await PersonaAsync($"IND{sufijo}", gca);
            var auto = await PersonaAsync($"AUT{sufijo}", null, cuadrillaAuto);
            var finita = await PersonaAsync($"FIN{sufijo}", null, cuadrillaFinita);
            var excepcion = await PersonaAsync($"EXC{sufijo}", _diu);

            foreach (var p in new[] { individual, auto, finita, excepcion })
            {
                await MarcarAsync(p.Numero, H(11, 14, 7, 0), H(11, 14, hora, minuto));
            }

            await ExcepcionAsync(excepcion.Id, D(11, 14), gca);
            casos.Add(("individual", hora, minuto, individual.Id));
            casos.Add(("cuadrilla automática", hora, minuto, auto.Id));
            casos.Add(("cuadrilla finita", hora, minuto, finita.Id));
            casos.Add(("excepción autorizada", hora, minuto, excepcion.Id));
        }

        // Domingo y lunes: el turno con umbral y el testigo (en cuadrilla) deben dar lo mismo → el umbral solo toca el sábado.
        var conUmbral = await PersonaAsync("SEMANAGCA", null, cuadrillaAuto);
        var sinUmbral = await PersonaAsync("SEMANATST", null, cuadrillaTestigo);
        foreach (var p in new[] { conUmbral, sinUmbral })
        {
            await MarcarAsync(p.Numero, H(11, 15, 7, 0), H(11, 15, 16, 0), H(11, 16, 7, 0), H(11, 16, 16, 0));
        }

        await _arnes.RecalcularAsync(_p1);

        foreach (var (fuente, hora, minuto, id) in casos)
        {
            var dia = await _arnes.DiaAsync(id, D(11, 14));
            salida.WriteLine($"R11|{fuente}|salida {hora}:{minuto:00}|brutos={Brutos(dia)} trab={dia.MinutosTrabajados} ord={dia.MinutosOrdinarios} x25={dia.MinutosExtra25} x35={dia.MinutosExtra35} desc={Brutos(dia) - dia.MinutosTrabajados}");
            var esperado = (hora, minuto) == (14, 59) ? (479, 0, 120, 359, 0) : (480, 0, 120, 360, 0);
            Huella(dia).ShouldBe(esperado, $"{fuente} {hora}:{minuto:00}");
        }

        foreach (var fecha in new[] { D(11, 15), D(11, 16) })
        {
            var a = Huella(await _arnes.DiaAsync(conUmbral.Id, fecha));
            var b = Huella(await _arnes.DiaAsync(sinUmbral.Id, fecha));
            salida.WriteLine($"R11|semana|{fecha:dd/MM}|con umbral={a} sin umbral={b}");
            a.ShouldBe(b, $"el umbral no cambia el {fecha:dd/MM}");
        }

        // Lunes de turno rotativo semanal: jornada ordinaria completa, sin sobretiempo, igual con y sin umbral.
        (await _arnes.DiaAsync(conUmbral.Id, D(11, 16))).MinutosOrdinarios.ShouldBe(480);

        var version = await _arnes.GenerarVersionAsync(_planta, _p1, "R1.1 por fuente");
        var diferencias = await ComparadorDeLibros.CompararAsync(_arnes, _planta, _p1, version.Id, _trabajadores);
        diferencias.ShouldBeEmpty(string.Join(Environment.NewLine, diferencias));
    }
}
