using ControlMarcacion.Application.Personal;
using ControlMarcacion.Application.Personal.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Comun;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-A, escenario B: una segunda planta con otro padrón, otros aparatos (dos, con la misma numeración que la primera)
/// y otro turno, y el aislamiento de datos y permisos entre las dos.
/// </summary>
public sealed class EscenarioBSegundaPlantaTests : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private long _plantaA;
    private long _plantaB;
    private long _equipoA;
    private long _equipoBal;
    private long _equipoBmz;
    private long _diu;
    private long _noc;
    private long _p1;
    private long _wa;
    private long _wBal;
    private long _wBmz;

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _plantaA = await _arnes.PlantaPorCodigoAsync("013");
        _plantaB = await _arnes.PlantaPorCodigoAsync("027");
        _equipoA = await _arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        _equipoBal = await _arnes.EquipoPorCodigoAsync("PLANTA1-AL");
        _equipoBmz = await _arnes.EquipoPorCodigoAsync("PLANTA1-MZ");
        _diu = await _arnes.TurnoPorCodigoAsync("DIU");
        _noc = await _arnes.TurnoPorCodigoAsync("NOC");
        _p1 = await _arnes.CrearPeriodoAsync("F6A-P1", D(10, 26), D(11, 25));

        // El mismo número «14» en tres aparatos de dos plantas: personas distintas.
        _wa = await _arnes.CrearTrabajadorAsync(_plantaA, _equipoA, "14", _diu, "PLANTAUNO");
        _wBal = await _arnes.CrearTrabajadorAsync(_plantaB, _equipoBal, "14", _noc, "PLANTADOS-AL");
        _wBmz = await _arnes.CrearTrabajadorAsync(_plantaB, _equipoBmz, "14", _diu, "PLANTADOS-MZ");

        await _arnes.CoberturaAsync(_plantaA, _equipoA, D(10, 26), D(11, 25), 0);
        await _arnes.CoberturaAsync(_plantaB, _equipoBal, D(10, 26), D(11, 25), 1);
        await _arnes.CoberturaAsync(_plantaB, _equipoBmz, D(10, 26), D(11, 25), 2);

        // Mismo número, instantes distintos en cada aparato.
        await _arnes.ImportarAsync(_plantaA, _equipoA, [("14", H(11, 10, 7, 0)), ("14", H(11, 10, 17, 21))]);
        await _arnes.ImportarAsync(_plantaB, _equipoBmz, [("14", H(11, 10, 7, 30)), ("14", H(11, 10, 17, 21))]);
        await _arnes.ImportarAsync(_plantaB, _equipoBal, [("14", H(11, 10, 19, 0)), ("14", H(11, 11, 5, 21))]);
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    [Fact]
    public async Task B1_el_mismo_numero_de_marcador_en_aparatos_de_dos_plantas_se_atribuye_solo_a_su_dueno()
    {
        await _arnes.RecalcularAsync(_p1);

        var a = await _arnes.DiaAsync(_wa, D(11, 10));
        var al = await _arnes.DiaAsync(_wBal, D(11, 10));
        var mz = await _arnes.DiaAsync(_wBmz, D(11, 10));

        a.EntradaReal.ShouldBe(H(11, 10, 7, 0));
        a.SalidaReal.ShouldBe(H(11, 10, 17, 21));
        mz.EntradaReal.ShouldBe(H(11, 10, 7, 30));
        mz.Estado.ShouldBe(EstadoTareo.Tardanza);
        al.EntradaReal.ShouldBe(H(11, 10, 19, 0));
        al.SalidaReal.ShouldBe(H(11, 11, 5, 21));
        al.TurnoId.ShouldBe(_noc);
        mz.TurnoId.ShouldBe(_diu);

        // Ningún trabajador tiene marcas que no sean suyas: el día 11/11 del nocturno de la planta B no aparece en la A.
        (await _arnes.DiaAsync(_wa, D(11, 11))).EntradaReal.ShouldBeNull();
        (await _arnes.DiaAsync(_wBmz, D(11, 11))).EntradaReal.ShouldBeNull();
    }

    [Fact]
    public async Task B2_cada_planta_tiene_su_propio_padron_de_tareo_sin_filas_cruzadas()
    {
        await _arnes.RecalcularAsync(_p1);

        var filas = await _arnes.LeerAsync(c => c.TareosDiarios.AsNoTracking()
            .Join(c.Trabajadores.AsNoTracking(), t => t.TrabajadorId, w => w.Id, (t, w) => new { w.PlantaId, t.TrabajadorId })
            .GroupBy(x => new { x.PlantaId, x.TrabajadorId }).Select(g => new { g.Key.PlantaId, g.Key.TrabajadorId, N = g.Count() })
            .ToListAsync());

        filas.Where(f => f.PlantaId == _plantaA).Select(f => f.TrabajadorId).ShouldBe([_wa]);
        filas.Where(f => f.PlantaId == _plantaB).Select(f => f.TrabajadorId).Order().ShouldBe(new[] { _wBal, _wBmz }.Order());
        filas.ShouldAllBe(f => f.N == 31, "una fila por día del periodo y trabajador: sin duplicados ni huecos");
    }

    [Fact]
    public async Task B3_un_administrador_solo_recalcula_su_planta_y_no_toca_las_filas_de_la_otra()
    {
        // Primero el coordinador calcula todo; luego el administrador de la planta A recalcula.
        await _arnes.RecalcularAsync(_p1);
        var calculadoB = await _arnes.LeerAsync(c => c.TareosDiarios.AsNoTracking()
            .Where(t => t.TrabajadorId == _wBal || t.TrabajadorId == _wBmz)
            .Select(t => new { t.Id, t.CalculadoEn, t.ModificadoEn }).ToListAsync());
        await Task.Delay(40);

        var resultado = await _arnes.RecalcularAsync(_p1, [_plantaA]);

        resultado.TrabajadoresProcesados.ShouldBe(1, "solo el trabajador de la planta A");
        var despuesB = await _arnes.LeerAsync(c => c.TareosDiarios.AsNoTracking()
            .Where(t => t.TrabajadorId == _wBal || t.TrabajadorId == _wBmz)
            .Select(t => new { t.Id, t.CalculadoEn, t.ModificadoEn }).ToListAsync());
        despuesB.OrderBy(x => x.Id).ShouldBe(calculadoB.OrderBy(x => x.Id), "ninguna fila de la planta B se reescribe");

        // Y a la inversa: el administrador de la B no toca la A.
        var calculadoA = await _arnes.LeerAsync(c => c.TareosDiarios.AsNoTracking()
            .Where(t => t.TrabajadorId == _wa).Select(t => new { t.Id, t.CalculadoEn, t.ModificadoEn }).ToListAsync());
        await Task.Delay(40);
        (await _arnes.RecalcularAsync(_p1, [_plantaB])).TrabajadoresProcesados.ShouldBe(2);
        (await _arnes.LeerAsync(c => c.TareosDiarios.AsNoTracking().Where(t => t.TrabajadorId == _wa)
            .Select(t => new { t.Id, t.CalculadoEn, t.ModificadoEn }).ToListAsync()))
            .OrderBy(x => x.Id).ShouldBe(calculadoA.OrderBy(x => x.Id));
    }

    [Fact]
    public async Task B4_un_administrador_sin_plantas_no_procesa_nada_y_uno_de_la_planta_A_no_crea_tareo_en_la_B()
    {
        // Nada calculado todavía: el administrador de la A crea solo lo suyo.
        (await _arnes.RecalcularAsync(_p1, [_plantaA])).TrabajadoresProcesados.ShouldBe(1);
        (await _arnes.LeerAsync(c => c.TareosDiarios.CountAsync(t => t.TrabajadorId == _wBal || t.TrabajadorId == _wBmz)))
            .ShouldBe(0);

        // Fail-closed: un administrador sin plantas asignadas no ve ni procesa a nadie.
        var vacio = await _arnes.RecalcularAsync(_p1, []);
        vacio.TrabajadoresProcesados.ShouldBe(0);
        vacio.DiasCalculados.ShouldBe(0);
    }

    [Fact]
    public async Task B5_el_acceso_denegado_a_otra_planta_cubre_ficha_listado_version_y_exportacion()
    {
        await _arnes.RecalcularAsync(_p1);
        var versionB = await _arnes.GenerarVersionAsync(_plantaB, _p1, "Primera versión de la planta B");

        // Listado de personal: solo la planta propia.
        var listado = await _arnes.ComoAsync([_plantaA], sp =>
            sp.GetRequiredService<ServicioTrabajadores>().ListarAsync(new FiltroTrabajadores()));
        listado.Elementos.Select(w => w.Id).ShouldBe([_wa]);

        // Ficha por id de un trabajador de otra planta: no existe para este usuario (404, no se confirma que exista).
        await Should.ThrowAsync<RecursoNoEncontradoException>(() => _arnes.ComoAsync([_plantaA], sp =>
            sp.GetRequiredService<ServicioTrabajadores>().ObtenerAsync(_wBal)));

        // Versión final de la planta B: ni generar, ni listar, ni exportar, ni verificar con acceso solo a la A.
        await Should.ThrowAsync<ReglaNegocioException>(() =>
            _arnes.GenerarVersionAsync(_plantaB, _p1, "Intento ajeno", [_plantaA]));
        await Should.ThrowAsync<ReglaNegocioException>(() => _arnes.ExcelFinalAsync(versionB.Id, [_plantaA]));
        (await _arnes.ExcelFinalAsync(versionB.Id, [_plantaB])).Length.ShouldBeGreaterThan(0);
        await Should.ThrowAsync<ReglaNegocioException>(() =>
            _arnes.VersionesAsync(_plantaB, _p1, [_plantaA]));

        // Y la planta B no recibe versión por el intento denegado.
        (await _arnes.VersionesAsync(_plantaB, _p1)).Count.ShouldBe(1);
    }
}
