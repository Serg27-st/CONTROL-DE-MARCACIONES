using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Personal;
using ControlMarcacion.Application.Personal.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Marcaciones;
using ControlMarcacion.Domain.Personal;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-A, escenario D: una persona que cambia de planta (pertenencia histórica por fecha), y cuadrillas con traslado y
/// sustitución temporal. Verifica vigencias y que ningún día se duplique ni se pierda entre plantas.
/// </summary>
public sealed class EscenarioDCambiosEntrePlantasTests : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private DosPlantas _m = null!;

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _m = await DosPlantas.CrearAsync(_arnes);
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    /// <summary>
    /// El trabajador que se muda de la planta A a la B el 10/11: su vínculo laboral abre una asignación de planta nueva y
    /// su número de marcador pasa al aparato de la B. Se hace sobre la entidad con una fecha literal: la ficha de
    /// Personal solo sabe trasladar «desde hoy» (ver D4).
    /// </summary>
    private async Task<long> TrabajadorQueSeMudaAsync()
    {
        var id = await _arnes.CrearTrabajadorAsync(_m.PlantaA, _m.EquipoA, "31", _m.Diu, "VIAJERO");

        await _arnes.ComoCoordinadorAsync(async sp =>
        {
            var repositorio = sp.GetRequiredService<ITrabajadorRepository>();
            var trabajador = (await repositorio.ObtenerPorIdAsync(id)).ShouldNotBeNull();
            trabajador.CambiarPlanta(_m.PlantaB, D(11, 10), "f6a");

            var anterior = trabajador.AsignacionesMarcador.Single(a => a.FechaFin is null);
            anterior.FechaFin = D(11, 9);
            trabajador.AsignacionesMarcador.Add(new AsignacionMarcador
            {
                EquipoId = _m.EquipoBmz, IdMarcador = "41", FechaInicio = D(11, 10)
            });

            repositorio.Actualizar(trabajador);
            await repositorio.GuardarCambiosAsync();
        });

        // Marcas de cada tramo en el aparato de la planta en la que estaba ese día.
        await _arnes.ImportarAsync(_m.PlantaA, _m.EquipoA, [("31", H(11, 4, 7, 0)), ("31", H(11, 4, 17, 21))]);
        await _arnes.ImportarAsync(_m.PlantaB, _m.EquipoBmz, [("41", H(11, 12, 7, 0)), ("41", H(11, 12, 17, 21))]);

        return id;
    }

    [Fact]
    public async Task D1_la_pertenencia_historica_asigna_cada_dia_a_una_sola_planta_sin_duplicar_ni_perder_jornadas()
    {
        var id = await TrabajadorQueSeMudaAsync();

        // Vigencias de planta del vínculo: una cerrada el 9/11 y otra abierta desde el 10/11, sin solaparse.
        var vigencias = await _arnes.LeerAsync(c => c.AsignacionesPlanta.AsNoTracking()
            .Where(a => a.PeriodoLaboral!.TrabajadorId == id).OrderBy(a => a.FechaInicio)
            .Select(a => new { a.PlantaId, a.FechaInicio, a.FechaFin }).ToListAsync());
        vigencias.Count.ShouldBe(2);
        vigencias[0].PlantaId.ShouldBe(_m.PlantaA);
        vigencias[0].FechaFin.ShouldBe(D(11, 9));
        vigencias[1].PlantaId.ShouldBe(_m.PlantaB);
        vigencias[1].FechaInicio.ShouldBe(D(11, 10));
        vigencias[1].FechaFin.ShouldBeNull();

        // Cada administrador calcula solo lo suyo: la A, los días de la A; la B, los de la B.
        await _arnes.RecalcularAsync(_m.Periodo1, [_m.PlantaA]);
        var soloA = await _arnes.DiasAsync(id, _m.Periodo1);
        soloA.Select(d => d.Fecha).ShouldBe(Enumerable.Range(0, 15).Select(i => D(10, 26).AddDays(i)),
            "la planta A escribe del 26/10 al 9/11 y nada después");

        await _arnes.RecalcularAsync(_m.Periodo1, [_m.PlantaB]);
        var ambas = await _arnes.DiasAsync(id, _m.Periodo1);
        ambas.Count.ShouldBe(31, "los 31 días del periodo, una sola vez cada uno");
        ambas.Select(d => d.Fecha).Distinct().Count().ShouldBe(31);

        // Y las marcas se atribuyen por el aparato que tenía cada día.
        (await _arnes.DiaAsync(id, D(11, 4))).EntradaReal.ShouldBe(H(11, 4, 7, 0));
        (await _arnes.DiaAsync(id, D(11, 12))).EntradaReal.ShouldBe(H(11, 12, 7, 0));
        (await _arnes.DiaAsync(id, D(11, 12))).Estado.ShouldBe(EstadoTareo.Puntual);

        // El resultado coincide con el de calcular todo junto sin restricción.
        var porPlantas = string.Join(";", ambas.Select(d => $"{d.Fecha:MMdd}:{d.Estado}:{d.MinutosTrabajados}"));
        await _arnes.RecalcularAsync(_m.Periodo1);
        string.Join(";", (await _arnes.DiasAsync(id, _m.Periodo1)).Select(d => $"{d.Fecha:MMdd}:{d.Estado}:{d.MinutosTrabajados}"))
            .ShouldBe(porPlantas);
    }

    [Fact]
    public async Task D2_la_version_de_cada_planta_solo_trae_los_dias_en_que_la_persona_estuvo_en_ella()
    {
        var id = await TrabajadorQueSeMudaAsync();
        await _arnes.RecalcularAsync(_m.Periodo1);

        var versionA = await _arnes.GenerarVersionAsync(_m.PlantaA, _m.Periodo1, "A con la persona que se mudó");
        var versionB = await _arnes.GenerarVersionAsync(_m.PlantaB, _m.Periodo1, "B con la persona que llegó");

        var diasEnA = await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking().Where(v => v.Id == versionA.Id)
            .SelectMany(v => v.Dias).Where(d => d.TrabajadorId == id).Select(d => d.Fecha).OrderBy(f => f).ToListAsync());
        var diasEnB = await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking().Where(v => v.Id == versionB.Id)
            .SelectMany(v => v.Dias).Where(d => d.TrabajadorId == id).Select(d => d.Fecha).OrderBy(f => f).ToListAsync());

        Console.WriteLine($"D2: en A {diasEnA.Count} días ({diasEnA.FirstOrDefault():dd/MM}–{diasEnA.LastOrDefault():dd/MM}); " +
                          $"en B {diasEnB.Count} días ({diasEnB.FirstOrDefault():dd/MM}–{diasEnB.LastOrDefault():dd/MM})");

        diasEnA.Intersect(diasEnB).ShouldBeEmpty("ningún día consta en las dos versiones");
        (diasEnA.Count + diasEnB.Count).ShouldBe(31, "entre las dos versiones están los 31 días, ni uno más ni uno menos");
        diasEnA.ShouldAllBe(f => f <= D(11, 9));
        diasEnB.ShouldAllBe(f => f >= D(11, 10));
    }

    [Fact]
    public async Task D3_traslado_temporal_y_sustitucion_de_cuadrilla_se_resuelven_por_su_vigencia_sin_tocar_la_otra_planta()
    {
        // Una cuadrilla de la planta A con dos ciclos opuestos: C1 día-noche y C2 noche-día, de 7 días, automáticos.
        var c1 = await CuadrillaAsync("C1F6A", _m.Diu, _m.Noc);
        var c2 = await CuadrillaAsync("C2F6A", _m.Noc, _m.Diu);
        var rotativo = await _arnes.CrearTrabajadorAsync(
            _m.PlantaA, _m.EquipoA, "51", null, "ROTATIVO", D(10, 26), cuadrillaId: c1);

        await _arnes.RecalcularAsync(_m.Periodo1);
        var antes = (await _arnes.DiasAsync(rotativo, _m.Periodo1)).ToDictionary(d => d.Fecha, d => d.TurnoId);
        antes[D(11, 9)].ShouldBe(_m.Diu, "C1: del 9/11 al 15/11 de día");
        antes[D(11, 2)].ShouldBe(_m.Noc);
        var otraPlantaAntes = await _arnes.DiasAsync(_m.TrabajadorBmz, _m.Periodo1);

        // Traslado temporal del 9/11 al 13/11 a la cuadrilla opuesta.
        var resultado = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>()
            .TrasladarTemporalmenteAsync(new TrasladarTemporalmenteCuadrillaRequest(
                rotativo, c1, c2, D(11, 9), D(11, 13), true, "Cobertura de cuadrilla"), Usuario));
        resultado.AsignacionDestinoId.ShouldBeGreaterThan(0);

        // Mientras no se recalcula, el tareo de la planta A lo dice; el de la B sigue al día.
        (await _arnes.MetadatosAsync(_m.PlantaA, _m.Periodo1)).Calculo.Desactualizado.ShouldBeTrue();

        await _arnes.RecalcularAsync(_m.Periodo1);
        var despues = (await _arnes.DiasAsync(rotativo, _m.Periodo1)).ToDictionary(d => d.Fecha, d => d.TurnoId);
        foreach (var dia in Enumerable.Range(0, 5).Select(i => D(11, 9).AddDays(i)))
        {
            despues[dia].ShouldBe(_m.Noc, $"{dia:dd/MM}: durante el traslado manda la cuadrilla destino (noche)");
        }

        despues[D(11, 14)].ShouldBe(antes[D(11, 14)], "al terminar el traslado vuelve su ciclo de siempre");
        despues[D(11, 16)].ShouldBe(antes[D(11, 16)]);
        despues[D(11, 8)].ShouldBe(antes[D(11, 8)], "los días anteriores no cambian");

        (await _arnes.DiasAsync(_m.TrabajadorBmz, _m.Periodo1)).Select(d => (d.Fecha, d.Estado, d.MinutosTrabajados, d.TurnoId))
            .ShouldBe(otraPlantaAntes.Select(d => (d.Fecha, d.Estado, d.MinutosTrabajados, d.TurnoId)),
                "la otra planta no se entera de un traslado de cuadrilla ajeno");
    }

    [Fact]
    public async Task D3b_la_programacion_temporal_y_su_sustitucion_solo_rigen_en_su_rango_y_la_otra_cuadrilla_no_cambia()
    {
        var tarde = await _arnes.CrearTurnoAsync(
            "TARDE", "Tarde planta A", new TimeOnly(14, 0), new TimeOnly(22, 0), 0, 0, 480, [_m.PlantaA]);
        var c1 = await CuadrillaAsync("C1F6A", _m.Diu, _m.Noc);
        var c2 = await CuadrillaAsync("C2F6A", _m.Noc, _m.Diu);
        var w1 = await _arnes.CrearTrabajadorAsync(_m.PlantaA, _m.EquipoA, "52", null, "SUSTITUIDA", D(10, 26), cuadrillaId: c1);
        var w2 = await _arnes.CrearTrabajadorAsync(_m.PlantaA, _m.EquipoA, "53", null, "VECINA", D(10, 26), cuadrillaId: c2);

        await _arnes.RecalcularAsync(_m.Periodo1);
        var antes1 = (await _arnes.DiasAsync(w1, _m.Periodo1)).ToDictionary(d => d.Fecha, d => d.TurnoId);
        var antes2 = (await _arnes.DiasAsync(w2, _m.Periodo1)).ToDictionary(d => d.Fecha, d => d.TurnoId);
        antes1[D(11, 17)].ShouldBe(_m.Noc, "C1 rota de noche del 16/11 al 22/11");

        static ProgramarCuadrillaRequest Temporal(long cuadrilla, DateOnly desde, DateOnly hasta, long turno) => new()
        {
            CuadrillaId = cuadrilla, Desde = desde, Hasta = hasta,
            TipoVigencia = TipoVigenciaProgramacionCuadrilla.Temporal, Fase = DecisionFaseRotacion.Reiniciar,
            Modalidad = ModalidadProgramacionCuadrilla.Automatica,
            Tramos = [new TramoProgramadoRequest { TurnoId = turno, Dias = 14 }]
        };

        // 16/11–20/11 de tarde (programación temporal) y, encima, 19/11–21/11 de día (sustitución autorizada).
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>()
            .ProgramarAsync(Temporal(c1, D(11, 16), D(11, 20), tarde), Usuario));
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>()
            .SustituirTemporalAsync(Temporal(c1, D(11, 19), D(11, 21), _m.Diu), autorizarSustitucion: true, Usuario));

        (await _arnes.MetadatosAsync(_m.PlantaA, _m.Periodo1)).Calculo.Desactualizado.ShouldBeTrue();
        await _arnes.RecalcularAsync(_m.Periodo1);

        var despues1 = (await _arnes.DiasAsync(w1, _m.Periodo1)).ToDictionary(d => d.Fecha, d => d.TurnoId);
        var despues2 = (await _arnes.DiasAsync(w2, _m.Periodo1)).ToDictionary(d => d.Fecha, d => d.TurnoId);
        Console.WriteLine("D3b: " + string.Join(" ", Enumerable.Range(0, 9).Select(i => D(11, 15).AddDays(i))
            .Select(d => $"{d:dd}={(despues1[d] == tarde ? "T" : despues1[d] == _m.Diu ? "D" : "N")}")));

        foreach (var dia in new[] { D(11, 16), D(11, 17), D(11, 18) })
        {
            despues1[dia].ShouldBe(tarde, $"{dia:dd/MM}: dentro de la programación temporal");
        }

        foreach (var dia in new[] { D(11, 19), D(11, 20) })
        {
            despues1[dia].ShouldBe(_m.Diu, $"{dia:dd/MM}: la sustitución manda sobre la temporal");
        }

        foreach (var dia in despues1.Keys.Where(d => d < D(11, 16) || d > D(11, 21)))
        {
            despues1[dia].ShouldBe(antes1[dia], $"{dia:dd/MM}: fuera de lo temporal retorna el ciclo habitual, con su fase");
        }

        despues2.ShouldBe(antes2, "la otra cuadrilla no cambia en ningún día");
    }

    [Fact]
    public async Task D4_riesgo_R3_el_traslado_de_planta_desde_la_ficha_rige_siempre_desde_hoy_y_no_admite_fecha_retroactiva()
    {
        var id = await _arnes.CrearTrabajadorAsync(_m.PlantaA, _m.EquipoA, "61", _m.Diu, "TRASLADOHOY");
        var hoy = DateOnly.FromDateTime(DateTime.Now);

        // La misma ficha que usa la pantalla de Personal: solo trae la planta nueva, el número y «desde cuándo rige el número».
        var detalle = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<ServicioTrabajadores>().ObtenerAsync(id));
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<ServicioTrabajadores>().ActualizarAsync(
            new GuardarTrabajadorRequest
            {
                Id = id, TipoDocumentoId = detalle.TipoDocumentoId, NumeroDocumento = detalle.NumeroDocumento,
                ApellidoPaterno = detalle.ApellidoPaterno, ApellidoMaterno = detalle.ApellidoMaterno, Nombres = detalle.Nombres,
                Sexo = detalle.Sexo, EmpresaId = detalle.EmpresaId, TipoPlanilla = detalle.TipoPlanilla,
                PlantaId = _m.PlantaB, PuestoId = detalle.PuestoId, FechaIngreso = detalle.FechaIngreso,
                IdMarcador = "62", EquipoId = _m.EquipoBmz, MarcadorVigenteDesde = D(11, 10), RegistrarMarcadorSiFalta = true,
                TurnoId = _m.Diu
            },
            Usuario));

        var vigencias = await _arnes.LeerAsync(c => c.AsignacionesPlanta.AsNoTracking()
            .Where(a => a.PeriodoLaboral!.TrabajadorId == id).OrderBy(a => a.FechaInicio)
            .Select(a => new { a.PlantaId, a.FechaInicio, a.FechaFin }).ToListAsync());

        // El número sí admite fecha (10/11); la planta no: abre «hoy», y cierra la anterior el día previo.
        vigencias.Count.ShouldBe(2);
        vigencias[1].PlantaId.ShouldBe(_m.PlantaB);
        vigencias[1].FechaInicio.ShouldBe(hoy, "la ficha no tiene «planta rige desde»: el traslado nace hoy");
        vigencias[0].FechaFin.ShouldBe(hoy.AddDays(-1));
    }

    // ───────────────────────── ayudas ─────────────────────────

    private async Task<long> CuadrillaAsync(string codigo, long primero, long segundo)
    {
        var id = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>().GuardarAsync(
            new GuardarCuadrillaRequest { Codigo = codigo, Nombre = $"Cuadrilla {codigo}", PlantaId = _m.PlantaA }, Usuario));

        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>().ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = id, Desde = D(10, 26), Modalidad = ModalidadProgramacionCuadrilla.Automatica,
                Tramos =
                [
                    new TramoProgramadoRequest { TurnoId = primero, Dias = 7 },
                    new TramoProgramadoRequest { TurnoId = segundo, Dias = 7 }
                ]
            },
            Usuario));

        return id;
    }
}
