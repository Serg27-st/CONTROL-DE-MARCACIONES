using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Programacion;
using ControlMarcacion.Application.Programacion.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-A, secciones 3 y 5: sábado, domingo, feriado y horas extra resueltos por catálogo y por planta, y el control de
/// acceso sobre programación, importación y reportes de otra planta.
/// </summary>
public sealed class FlujoDiasEspecialesYSeguridadTests : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private DosPlantas _m = null!;

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _m = await DosPlantas.CrearAsync(_arnes);
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    [Fact]
    public async Task H1_sabado_domingo_feriado_y_sobretiempo_se_resuelven_por_calendario_de_cada_planta()
    {
        // Un feriado propio de la planta B (jueves 12/11) y uno nacional (viernes 20/11).
        await _arnes.ComoCoordinadorAsync(async sp =>
        {
            var feriados = sp.GetRequiredService<IServicioFeriados>();
            await feriados.GuardarAsync(new GuardarFeriadoRequest { Fecha = D(11, 12), Descripcion = "Aniversario de la planta B", PlantaId = _m.PlantaB }, Usuario);
            await feriados.GuardarAsync(new GuardarFeriadoRequest { Fecha = D(11, 20), Descripcion = "Feriado nacional de prueba" }, Usuario);
        });

        // Los mismos días, el mismo turno DIU, en las dos plantas.
        var a = _m.TrabajadorA1;
        var b = _m.TrabajadorBmz;
        var marcasA = new List<(string, DateTime)>();
        var marcasB = new List<(string, DateTime)>();
        foreach (var (d, ini, fin) in new[]
                 {
                     (D(11, 12), (7, 1), (17, 21)),   // jueves: feriado solo en B
                     (D(11, 14), (7, 1), (15, 1)),    // sábado
                     (D(11, 15), (7, 1), (13, 1)),    // domingo
                     (D(11, 20), (7, 1), (17, 21)),   // viernes: feriado nacional
                     (D(11, 17), (7, 1), (19, 21))    // martes: dos horas después del fin del turno
                 })
        {
            marcasA.Add(("14", d.ToDateTime(new TimeOnly(ini.Item1, ini.Item2))));
            marcasA.Add(("14", d.ToDateTime(new TimeOnly(fin.Item1, fin.Item2))));
            marcasB.Add(("14", d.ToDateTime(new TimeOnly(ini.Item1, ini.Item2 + 2))));
            marcasB.Add(("14", d.ToDateTime(new TimeOnly(fin.Item1, fin.Item2 + 1))));
        }

        await _arnes.ImportarAsync(_m.PlantaA, _m.EquipoA, marcasA);
        await _arnes.ImportarAsync(_m.PlantaB, _m.EquipoBmz, marcasB);
        await _arnes.RecalcularAsync(_m.Periodo1);

        // El feriado propio de B afecta solo a B ese día.
        (await _arnes.DiaAsync(b, D(11, 12))).TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);
        (await _arnes.DiaAsync(a, D(11, 12))).TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Ninguno);

        // El nacional afecta a las dos.
        (await _arnes.DiaAsync(a, D(11, 20))).TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);
        (await _arnes.DiaAsync(b, D(11, 20))).TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.Feriado);

        // Feriado y domingo trabajados: todo lo trabajado es al 100 % (cuenta como no laborable).
        var feriado = await _arnes.DiaAsync(a, D(11, 20));
        feriado.MinutosTrabajados.ShouldBeGreaterThan(0);
        var domingo = await _arnes.DiaAsync(a, D(11, 15));
        domingo.TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.DescansoSemanal);
        domingo.MinutosOrdinarios.ShouldBe(0);
        (domingo.MinutosExtra25 + domingo.MinutosExtra35).ShouldBe(0);

        // Sábado de turno fijo: todo es sobretiempo (25 % las dos primeras horas y 35 % el resto).
        var sabado = await _arnes.DiaAsync(a, D(11, 14));
        sabado.MinutosOrdinarios.ShouldBe(0);
        sabado.MinutosExtra25.ShouldBe(120);
        sabado.MinutosExtra35.ShouldBe(sabado.MinutosTrabajados - 120);

        // Martes con dos horas después del fin del turno: ordinario hasta el fin y 120 minutos de sobretiempo.
        var martes = await _arnes.DiaAsync(a, D(11, 17));
        (martes.MinutosExtra25 + martes.MinutosExtra35).ShouldBe(120);
        martes.MinutosOrdinarios.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task S1_el_acceso_a_programacion_y_reportes_de_otra_planta_esta_denegado()
    {
        await _arnes.RecalcularAsync(_m.Periodo1);
        var cuadrillaB = await _arnes.ComoAsync([_m.PlantaB], sp => sp.GetRequiredService<IServicioCuadrillas>().GuardarAsync(
            new GuardarCuadrillaRequest { Codigo = "CB-F6A", Nombre = "Cuadrilla de B", PlantaId = _m.PlantaB }, Usuario));

        // Programación: el administrador de la A no ve ni programa la cuadrilla de la B.
        (await _arnes.ComoAsync([_m.PlantaA], sp => sp.GetRequiredService<IServicioCuadrillas>().ObtenerAsync(cuadrillaB, D(11, 10))))
            .ShouldBeNull();
        await Should.ThrowAsync<RecursoNoEncontradoException>(() => _arnes.ComoAsync([_m.PlantaA], sp =>
            sp.GetRequiredService<IServicioCuadrillas>().ProgramarAsync(new ProgramarCuadrillaRequest
            {
                CuadrillaId = cuadrillaB, Desde = D(11, 1), Modalidad = ModalidadProgramacionCuadrilla.Automatica,
                Tramos = [new TramoProgramadoRequest { TurnoId = _m.Diu, Dias = 7 }]
            }, Usuario)));

        // Programación masiva sobre la planta B por quien solo gestiona la A.
        await Should.ThrowAsync<Exception>(() => _arnes.ComoAsync([_m.PlantaA], async sp =>
        {
            var servicio = sp.GetRequiredService<IServicioProgramacionMasiva>();
            var solicitud = new SolicitudProgramacionMasiva(_m.PlantaB, _m.Diu, D(11, 10), [_m.TrabajadorBmz]);
            var vista = await servicio.PrevisualizarAsync(solicitud);
            await servicio.ConfirmarAsync(solicitud, vista.Hash, Usuario);
        }));
        (await _arnes.LeerAsync(c => c.AsignacionesTurno.CountAsync(a => a.TrabajadorId == _m.TrabajadorBmz))).ShouldBe(1);

        // Reportes: el tareo final de la planta B pedido por la A no trae a nadie de la B.
        var trabajo = await _arnes.ExcelDeTrabajoAsync(_m.PlantaB, _m.Periodo1, [_m.PlantaA]);
        trabajo.Tareo.Tareo.ShouldBeEmpty("quien solo ve la planta A no recibe ni una fila de la B");
        var propio = await _arnes.ExcelDeTrabajoAsync(_m.PlantaA, _m.Periodo1, [_m.PlantaA]);
        propio.Tareo.Tareo.Count.ShouldBe(2);

        // Y el tareo diario por pantalla se acota igual.
        var visibles = await _arnes.ComoAsync([_m.PlantaA], sp =>
            sp.GetRequiredService<ControlMarcacion.Application.Asistencia.IServicioCalculoTareo>().ListarPorTrabajadorAsync(
                new ControlMarcacion.Application.Asistencia.FiltroTareo { PeriodoId = _m.Periodo1 }));
        visibles.Elementos.Select(t => t.TrabajadorId).Order().ShouldBe(new[] { _m.TrabajadorA1, _m.TrabajadorA2 }.Order());
    }

    // D-03 (importación de marcaciones en el aparato de otra planta) está corregido: la caracterización S1b pasó a ser
    // la regresión D03_… de Seguridad/AislamientoImportacionPorPlantaTests.
}
