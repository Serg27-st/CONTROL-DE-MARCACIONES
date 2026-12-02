using ControlMarcacion.Application.Marcaciones;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Infrastructure.Tests.F6A;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.Seguridad;

/// <summary>
/// F6-A1: la importación oficial de marcaciones respeta el alcance de plantas del usuario. Corrige el defecto D-03
/// (un administrador de la planta A cargaba marcaciones en el aparato de la B). Sobre SQLite temporal y migrada,
/// con el contenedor real y el alcance por operación.
/// </summary>
public sealed class AislamientoImportacionPorPlantaTests : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private DosPlantas _m = null!;

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _m = await DosPlantas.CrearAsync(_arnes);
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    private static readonly (string, DateTime)[] MarcasDelDia21 = [("14", H(11, 21, 7, 0)), ("14", H(11, 21, 17, 21))];

    private async Task<long[]> ContadoresAsync() =>
    [
        await _arnes.EscalarAsync("SELECT COUNT(*) FROM marcacion_cruda"),
        await _arnes.EscalarAsync("SELECT COUNT(*) FROM importacion_marcador"),
        await _arnes.EscalarAsync("SELECT COUNT(*) FROM error_importacion")
    ];

    // ───────────────────────── importación autorizada ─────────────────────────

    [Fact]
    public async Task Autorizada_cada_rol_importa_en_los_aparatos_de_sus_plantas()
    {
        // Administrador de la A en su aparato.
        (await _arnes.ImportarAsync(_m.PlantaA, _m.EquipoA, MarcasDelDia21, [_m.PlantaA])).FilasInsertadas.ShouldBe(2);

        // Administrador de la B en los dos aparatos de la B.
        (await _arnes.ImportarAsync(_m.PlantaB, _m.EquipoBmz, [("14", H(11, 22, 7, 30)), ("14", H(11, 22, 17, 21))], [_m.PlantaB]))
            .FilasInsertadas.ShouldBe(2);
        (await _arnes.ImportarAsync(_m.PlantaB, _m.EquipoBal, [("14", H(11, 22, 19, 0)), ("14", H(11, 23, 5, 21))], [_m.PlantaB]))
            .FilasInsertadas.ShouldBe(2);

        // Quien gestiona las dos plantas, en cualquiera de ellas.
        (await _arnes.ImportarAsync(_m.PlantaA, _m.EquipoA, [("14", H(11, 24, 7, 0)), ("14", H(11, 24, 17, 21))], [_m.PlantaA, _m.PlantaB]))
            .FilasInsertadas.ShouldBe(2);
        (await _arnes.ImportarAsync(_m.PlantaB, _m.EquipoBmz, [("14", H(11, 24, 7, 30)), ("14", H(11, 24, 17, 21))], [_m.PlantaA, _m.PlantaB]))
            .FilasInsertadas.ShouldBe(2);

        // El coordinador sin asignaciones conserva el acceso global.
        (await _arnes.ImportarAsync(_m.PlantaB, _m.EquipoBmz, [("14", H(11, 25, 7, 30)), ("14", H(11, 25, 17, 21))]))
            .FilasInsertadas.ShouldBe(2);
        (await _arnes.ImportarAsync(_m.PlantaA, _m.EquipoA, [("14", H(11, 25, 7, 0)), ("14", H(11, 25, 17, 21))]))
            .FilasInsertadas.ShouldBe(2);
    }

    // ───────────────────────── planta ajena y petición manipulada ─────────────────────────

    /// <summary>Regresión de D-03 (antes era la prueba de caracterización S1b).</summary>
    [Fact]
    public async Task D03_un_administrador_no_puede_cargar_marcaciones_en_el_aparato_de_otra_planta()
    {
        await _arnes.RecalcularAsync(_m.Periodo1);
        var antes = await ContadoresAsync();

        var rechazo = await Should.ThrowAsync<ReglaNegocioException>(() =>
            _arnes.ImportarAsync(_m.PlantaB, _m.EquipoBmz, MarcasDelDia21, [_m.PlantaA]));
        rechazo.Message.ShouldContain("No tiene acceso a la unidad");

        // Sin escrituras parciales: ni marcaciones, ni la importación, ni sus errores.
        (await ContadoresAsync()).ShouldBe(antes);

        // Y el tareo de la B no se altera: el día 21/11 sigue sin marcas.
        await _arnes.RecalcularAsync(_m.Periodo1, [_m.PlantaB]);
        (await _arnes.DiaAsync(_m.TrabajadorBmz, D(11, 21))).EntradaReal.ShouldBeNull();
    }

    [Fact]
    public async Task Manipulada_ninguna_combinacion_de_planta_y_equipo_ajenos_escribe_algo()
    {
        var antes = await ContadoresAsync();
        const long inexistente = 987654321;

        // (planta declarada, equipo) — el cliente puede mandar cualquier par.
        var combinaciones = new[]
        {
            (_m.PlantaA, _m.EquipoBmz),    // su planta, aparato de otra: el dato real del aparato manda
            (_m.PlantaB, _m.EquipoA),      // planta ajena declarada con su propio aparato
            (_m.PlantaB, _m.EquipoBmz),    // todo ajeno
            (_m.PlantaB, _m.EquipoBal),
            (_m.PlantaA, inexistente),
            (inexistente, _m.EquipoA)
        };

        var mensajes = new List<string>();
        foreach (var (planta, equipo) in combinaciones)
        {
            var error = await Should.ThrowAsync<ReglaNegocioException>(() =>
                _arnes.ImportarAsync(planta, equipo, MarcasDelDia21, [_m.PlantaA]));
            mensajes.Add(error.Message);
        }

        (await ContadoresAsync()).ShouldBe(antes);

        // «El aparato es de otra unidad» y «el aparato no existe» se responden con el mismo texto: probar
        // identificadores no revela qué aparatos hay en otras unidades.
        mensajes[0].ShouldBe(mensajes[2]);
        mensajes[4].ShouldBe(mensajes[0]);
    }

    [Fact]
    public async Task Un_administrador_sin_plantas_asignadas_no_importa_en_ningun_aparato()
    {
        var antes = await ContadoresAsync();

        await Should.ThrowAsync<ReglaNegocioException>(() =>
            _arnes.ImportarAsync(_m.PlantaA, _m.EquipoA, MarcasDelDia21, []));

        (await ContadoresAsync()).ShouldBe(antes);
    }

    [Fact]
    public async Task Un_coordinador_con_asignaciones_queda_acotado_a_ellas()
    {
        var antes = await ContadoresAsync();

        // El proveedor real acota al coordinador que tiene filas en UsuarioPlanta, igual que a un administrador.
        await Should.ThrowAsync<ReglaNegocioException>(() =>
            _arnes.ImportarAsync(_m.PlantaB, _m.EquipoBal, MarcasDelDia21, [_m.PlantaA]));

        (await ContadoresAsync()).ShouldBe(antes);
    }

    [Fact]
    public async Task El_rechazo_por_acceso_no_aprende_la_serie_del_aparato_ajeno()
    {
        var serie = "SER" + "123456789";
        (await _arnes.LeerAsync(c => c.EquiposMarcador.Where(e => e.Id == _m.EquipoBmz).Select(e => e.Serie).SingleAsync()))
            .ShouldBeNull();

        await Should.ThrowAsync<ReglaNegocioException>(() => _arnes.ImportarAsync(
            _m.PlantaB, _m.EquipoBmz, MarcasDelDia21, [_m.PlantaA], nombreArchivo: $"{serie}_attlog.dat"));

        (await _arnes.LeerAsync(c => c.EquiposMarcador.Where(e => e.Id == _m.EquipoBmz).Select(e => e.Serie).SingleAsync()))
            .ShouldBeNull("un archivo rechazado por acceso no enseña la serie de un aparato ajeno");
    }

    // ───────────────────────── mismo número en distintos aparatos ─────────────────────────

    [Fact]
    public async Task El_mismo_pin_en_aparatos_de_dos_plantas_se_atribuye_cada_uno_a_su_dueno_tras_importar_con_alcance()
    {
        await _arnes.ImportarAsync(_m.PlantaA, _m.EquipoA, MarcasDelDia21, [_m.PlantaA]);
        await _arnes.ImportarAsync(_m.PlantaB, _m.EquipoBmz, [("14", H(11, 21, 7, 40)), ("14", H(11, 21, 17, 21))], [_m.PlantaB]);
        await _arnes.RecalcularAsync(_m.Periodo1);

        (await _arnes.DiaAsync(_m.TrabajadorA1, D(11, 21))).EntradaReal.ShouldBe(H(11, 21, 7, 0));
        (await _arnes.DiaAsync(_m.TrabajadorBmz, D(11, 21))).EntradaReal.ShouldBe(H(11, 21, 7, 40));
        (await _arnes.DiaAsync(_m.TrabajadorBal, D(11, 21))).EntradaReal.ShouldBeNull();
    }

    [Fact]
    public async Task El_mismo_archivo_de_otra_planta_declarado_en_la_propia_se_rechaza_sin_nombrar_el_aparato_ajeno()
    {
        // El coordinador carga el archivo en el aparato de la B.
        await _arnes.ImportarAsync(_m.PlantaB, _m.EquipoBmz, MarcasDelDia21);
        var antes = await ContadoresAsync();

        // El administrador de la A intenta cargar esos mismos bytes en su aparato.
        var error = await Should.ThrowAsync<ReglaNegocioException>(() => _arnes.ComoAsync([_m.PlantaA], async sp =>
        {
            await using var flujo = new MemoryStream(ContenidoDe(MarcasDelDia21));

            return await sp.GetRequiredService<IServicioImportacion>()
                .ImportarAsync(flujo, "otro.txt", _m.PlantaA, _m.EquipoA, Usuario);
        }));

        error.Message.ShouldContain("ya está cargado");
        error.Message.ShouldNotContain("Apellidos M-Z");
        error.Message.ShouldNotContain("Planta 1");
        error.Message.ShouldNotContain(Usuario, Case.Insensitive);
        (await ContadoresAsync()).ShouldBe(antes);

        // El coordinador sin restricción sí ve el detalle completo.
        var completo = await Should.ThrowAsync<ReglaNegocioException>(() => _arnes.ComoCoordinadorAsync(async sp =>
        {
            await using var flujo = new MemoryStream(ContenidoDe(MarcasDelDia21));

            return await sp.GetRequiredService<IServicioImportacion>()
                .ImportarAsync(flujo, "otro.txt", _m.PlantaA, _m.EquipoA, Usuario);
        }));
        completo.Message.ShouldContain("Apellidos M-Z");
    }

    // ───────────────────────── lecturas y anulación de cargas ─────────────────────────

    [Fact]
    public async Task Historial_resultado_y_busqueda_previa_solo_muestran_las_cargas_de_las_plantas_del_usuario()
    {
        var deB = await _arnes.ImportarAsync(_m.PlantaB, _m.EquipoBmz, [("14", H(11, 22, 7, 30)), ("14", H(11, 22, 17, 21))]);
        var deA = await _arnes.ImportarAsync(_m.PlantaA, _m.EquipoA, MarcasDelDia21);

        var historial = await _arnes.ComoAsync([_m.PlantaA], sp => sp.GetRequiredService<IServicioImportacion>().HistorialAsync());
        historial.Select(h => h.Id).ShouldContain(deA.ImportacionId);
        historial.Select(h => h.Id).ShouldNotContain(deB.ImportacionId);
        var idsDeLaB = await _arnes.LeerAsync(c => c.Importaciones.AsNoTracking()
            .Where(i => i.EquipoId == _m.EquipoBal || i.EquipoId == _m.EquipoBmz).Select(i => i.Id).ToListAsync());
        idsDeLaB.ShouldNotBeEmpty();
        historial.Select(h => h.Id).Intersect(idsDeLaB).ShouldBeEmpty();

        var completo = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioImportacion>().HistorialAsync());
        completo.Select(h => h.Id).ShouldContain(deB.ImportacionId);

        (await _arnes.ComoAsync([_m.PlantaA], sp => sp.GetRequiredService<IServicioImportacion>()
            .ObtenerResultadoAsync(deB.ImportacionId))).ShouldBeNull();
        (await _arnes.ComoAsync([_m.PlantaA], sp => sp.GetRequiredService<IServicioImportacion>()
            .ObtenerResultadoAsync(deA.ImportacionId))).ShouldNotBeNull();

        var previaAjena = await _arnes.ComoAsync([_m.PlantaA], async sp =>
        {
            await using var flujo = new MemoryStream(ContenidoDe([("14", H(11, 22, 7, 30)), ("14", H(11, 22, 17, 21))]));

            return await sp.GetRequiredService<IServicioImportacion>().BuscarImportacionPreviaAsync(flujo);
        });
        previaAjena.ShouldBeNull("no se revela una carga de otra unidad");
    }

    [Fact]
    public async Task Anular_y_reactivar_una_carga_ajena_responde_como_si_no_existiera_y_no_cambia_nada()
    {
        var deB = await _arnes.ImportarAsync(_m.PlantaB, _m.EquipoBmz, MarcasDelDia21);

        await Should.ThrowAsync<RecursoNoEncontradoException>(() => _arnes.ComoAsync([_m.PlantaA], sp =>
            sp.GetRequiredService<IServicioImportacion>().AnularAsync(deB.ImportacionId, "Intento ajeno", Usuario)));
        (await _arnes.LeerAsync(c => c.Importaciones.Where(i => i.Id == deB.ImportacionId).Select(i => i.Anulada).SingleAsync()))
            .ShouldBeFalse();

        // Quien sí gestiona la planta B, o el coordinador global, conserva el acceso legítimo.
        await _arnes.ComoAsync([_m.PlantaB], sp =>
            sp.GetRequiredService<IServicioImportacion>().AnularAsync(deB.ImportacionId, "Archivo equivocado", Usuario));
        (await _arnes.LeerAsync(c => c.Importaciones.Where(i => i.Id == deB.ImportacionId).Select(i => i.Anulada).SingleAsync()))
            .ShouldBeTrue();

        await Should.ThrowAsync<RecursoNoEncontradoException>(() => _arnes.ComoAsync([_m.PlantaA], sp =>
            sp.GetRequiredService<IServicioImportacion>().ReactivarAsync(deB.ImportacionId, Usuario)));
        (await _arnes.LeerAsync(c => c.Importaciones.Where(i => i.Id == deB.ImportacionId).Select(i => i.Anulada).SingleAsync()))
            .ShouldBeTrue();

        await _arnes.ComoCoordinadorAsync(sp =>
            sp.GetRequiredService<IServicioImportacion>().ReactivarAsync(deB.ImportacionId, Usuario));
        (await _arnes.LeerAsync(c => c.Importaciones.Where(i => i.Id == deB.ImportacionId).Select(i => i.Anulada).SingleAsync()))
            .ShouldBeFalse();
    }

    [Fact]
    public async Task Los_numeros_sin_asignar_de_otra_planta_no_aparecen_en_la_lista_de_trabajo()
    {
        // Un número que nadie tiene, en cada planta.
        await _arnes.ImportarAsync(_m.PlantaA, _m.EquipoA, [("7001", H(11, 21, 7, 0)), ("7001", H(11, 21, 17, 0))]);
        await _arnes.ImportarAsync(_m.PlantaB, _m.EquipoBmz, [("7002", H(11, 21, 7, 5)), ("7002", H(11, 21, 17, 5))]);

        var propios = await _arnes.ComoAsync([_m.PlantaA], sp =>
            sp.GetRequiredService<IServicioImportacion>().NumerosSinAsignarAsync(D(11, 21), D(11, 21)));
        propios.Select(n => n.IdMarcador).ShouldContain("7001");
        propios.Select(n => n.IdMarcador).ShouldNotContain("7002");

        var todos = await _arnes.ComoCoordinadorAsync(sp =>
            sp.GetRequiredService<IServicioImportacion>().NumerosSinAsignarAsync(D(11, 21), D(11, 21)));
        todos.Select(n => n.IdMarcador).ShouldContain("7002");
    }
}
