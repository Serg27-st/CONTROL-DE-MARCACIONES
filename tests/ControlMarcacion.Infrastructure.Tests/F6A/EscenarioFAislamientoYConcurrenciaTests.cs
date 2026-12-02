using System.Diagnostics;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Comun;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-A, escenario F: recalcular y versionar una planta sin tocar indebidamente otra, el alcance efectivo de
/// <c>RecalcularPeriodoAsync</c> y la ejecución simultánea de operaciones sobre plantas distintas.
/// </summary>
public sealed class EscenarioFAislamientoYConcurrenciaTests : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private DosPlantas _m = null!;

    public async Task InitializeAsync()
    {
        // Espera de SQLite reducida a 3 s (producción usa los 30 s por omisión): el comportamiento es el mismo y la prueba no
        // espera medio minuto por cada carrera perdida.
        _arnes = await ArnesMultiPlanta.CrearAsync(esperaSegundos: 3);
        _m = await DosPlantas.CrearAsync(_arnes);
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    private async Task<string> FotoAsync(long versionId)
    {
        var v = await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking()
            .Include(x => x.Trabajadores).Include(x => x.Dias).AsSplitQuery().SingleAsync(x => x.Id == versionId));

        return $"{v.Numero}|{v.HuellaContenido}|{v.HuellaSnapshot}|{v.Trabajadores.Count}|{v.Dias.Count}|" +
               string.Join(",", v.Dias.OrderBy(d => d.TrabajadorId).ThenBy(d => d.Fecha)
                   .Select(d => $"{d.TrabajadorId}:{d.Fecha:MMdd}:{d.Estado}:{d.MinutosTrabajados}"));
    }

    /// <summary>
    /// Alcance efectivo de <c>RecalcularPeriodoAsync</c>: no recibe planta. Sin restricción (COORDINADOR sin asignaciones)
    /// abarca todas las plantas; con restricción, solo las visibles. Un cambio pendiente de la otra planta se aplica.
    /// </summary>
    [Fact]
    public async Task F1_riesgo_R1_sin_restriccion_RecalcularPeriodo_abarca_todas_las_plantas_incluidos_los_cambios_pendientes_de_la_otra()
    {
        var todos = await _arnes.RecalcularAsync(_m.Periodo1);
        todos.TrabajadoresProcesados.ShouldBe(4, "sin restricción se procesan las dos plantas");
        todos.DiasCalculados.ShouldBe(4 * 31);

        // La planta B recibe un archivo nuevo (una marca del 12/11) que todavía no se recalculó.
        await _arnes.ImportarAsync(_m.PlantaB, _m.EquipoBmz, [("14", H(11, 12, 7, 0)), ("14", H(11, 12, 17, 21))]);
        (await _arnes.DiaAsync(_m.TrabajadorBmz, D(11, 12))).EntradaReal.ShouldBeNull("todavía pendiente de recalcular");
        (await _arnes.MetadatosAsync(_m.PlantaB, _m.Periodo1)).Calculo.Desactualizado.ShouldBeTrue();

        // Quien quería «recalcular la planta A» solo puede recalcular el periodo: la B se aplica también.
        await Task.Delay(30);
        await _arnes.RecalcularAsync(_m.Periodo1);

        (await _arnes.DiaAsync(_m.TrabajadorBmz, D(11, 12))).EntradaReal.ShouldBe(H(11, 12, 7, 0));
        (await _arnes.MetadatosAsync(_m.PlantaB, _m.Periodo1)).Calculo.EstaAlDia.ShouldBeTrue();
    }

    [Fact]
    public async Task F2_con_restriccion_RecalcularPeriodo_solo_abarca_las_plantas_del_usuario_y_deja_pendiente_lo_de_la_otra()
    {
        await _arnes.RecalcularAsync(_m.Periodo1);
        await _arnes.ImportarAsync(_m.PlantaB, _m.EquipoBmz, [("14", H(11, 12, 7, 0)), ("14", H(11, 12, 17, 21))]);
        await _arnes.ImportarAsync(_m.PlantaA, _m.EquipoA, [("14", H(11, 12, 7, 5)), ("14", H(11, 12, 17, 22))]);
        await Task.Delay(30);

        // El administrador de la planta A: su marca nueva se aplica; la de la B queda pendiente, y se sigue diciendo.
        var resultado = await _arnes.RecalcularAsync(_m.Periodo1, [_m.PlantaA]);
        resultado.TrabajadoresProcesados.ShouldBe(2);

        (await _arnes.DiaAsync(_m.TrabajadorA1, D(11, 12))).EntradaReal.ShouldBe(H(11, 12, 7, 5));
        (await _arnes.DiaAsync(_m.TrabajadorBmz, D(11, 12))).EntradaReal.ShouldBeNull();
        (await _arnes.MetadatosAsync(_m.PlantaA, _m.Periodo1)).Calculo.EstaAlDia.ShouldBeTrue();
        (await _arnes.MetadatosAsync(_m.PlantaB, _m.Periodo1)).Calculo.Desactualizado.ShouldBeTrue(
            "lo que la otra planta tiene pendiente sigue declarado como pendiente, no se oculta");
    }

    [Fact]
    public async Task F3_las_versiones_son_independientes_por_planta_y_nada_de_la_otra_planta_cambia()
    {
        await _arnes.RecalcularAsync(_m.Periodo1);
        var a1 = await _arnes.GenerarVersionAsync(_m.PlantaA, _m.Periodo1, "A primera");
        var b1 = await _arnes.GenerarVersionAsync(_m.PlantaB, _m.Periodo1, "B primera");
        a1.Numero.ShouldBe(1);
        b1.Numero.ShouldBe(1);
        a1.Trabajadores.ShouldBe(2);
        b1.Trabajadores.ShouldBe(2);
        var fotoA1 = await FotoAsync(a1.Id);
        var fotoB1 = await FotoAsync(b1.Id);

        // Cambia solo la planta A y se versiona solo la A.
        await _arnes.ImportarAsync(_m.PlantaA, _m.EquipoA, [("14", H(11, 12, 7, 0)), ("14", H(11, 12, 17, 21))]);
        await _arnes.RecalcularAsync(_m.Periodo1, [_m.PlantaA]);
        var a2 = await _arnes.GenerarVersionAsync(_m.PlantaA, _m.Periodo1, "A segunda", [_m.PlantaA]);

        a2.Numero.ShouldBe(2);
        (await _arnes.VersionesAsync(_m.PlantaA, _m.Periodo1)).Select(v => v.Numero).ShouldBe([2, 1]);
        (await _arnes.VersionesAsync(_m.PlantaB, _m.Periodo1)).Select(v => v.Numero).ShouldBe([1], "la B no gana una versión");
        (await FotoAsync(a1.Id)).ShouldBe(fotoA1, "la v1 de la A tampoco cambia");
        (await FotoAsync(b1.Id)).ShouldBe(fotoB1);
        (await _arnes.IntegridadAsync(a1.Id)).ShouldBeTrue();
        (await _arnes.IntegridadAsync(a2.Id)).ShouldBeTrue();
        (await _arnes.IntegridadAsync(b1.Id)).ShouldBeTrue();

        // La versión de una planta solo contiene a su padrón.
        var trabajadoresA2 = await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking().Where(v => v.Id == a2.Id)
            .SelectMany(v => v.Trabajadores).Select(t => t.TrabajadorId).ToListAsync());
        trabajadoresA2.Order().ShouldBe(new[] { _m.TrabajadorA1, _m.TrabajadorA2 }.Order());
    }

    [Fact]
    public async Task F4_recalcular_sin_restriccion_no_cambia_ni_invalida_la_version_ya_congelada_de_ninguna_planta()
    {
        await _arnes.RecalcularAsync(_m.Periodo1);
        var a1 = await _arnes.GenerarVersionAsync(_m.PlantaA, _m.Periodo1, "A primera");
        var b1 = await _arnes.GenerarVersionAsync(_m.PlantaB, _m.Periodo1, "B primera");
        var fotoA = await FotoAsync(a1.Id);
        var fotoB = await FotoAsync(b1.Id);

        await Task.Delay(30);
        await _arnes.RecalcularAsync(_m.Periodo1);

        (await FotoAsync(a1.Id)).ShouldBe(fotoA);
        (await FotoAsync(b1.Id)).ShouldBe(fotoB);
        (await _arnes.VersionesAsync(_m.PlantaA, _m.Periodo1)).Count.ShouldBe(1);
        (await _arnes.VersionesAsync(_m.PlantaB, _m.Periodo1)).Count.ShouldBe(1);

        // Recalcular no es un cambio material: no se repite la versión.
        var repetida = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioVersionesTareo>()
            .GenerarOReutilizarAsync(new GenerarVersionTareoRequest
            { PlantaId = _m.PlantaB, PeriodoId = _m.Periodo1, Motivo = "Otra vez" }, Usuario));
        repetida.Creada.ShouldBeFalse();
        (await _arnes.VersionesAsync(_m.PlantaB, _m.Periodo1)).Count.ShouldBe(1);
    }


    // ───────────────────────── concurrencia ─────────────────────────

    private sealed record Intento(bool Ok, string? Error, TimeSpan Tiempo);

    /// <summary>
    /// Una operación que puede perder la carrera: solo se acepta como fallo el mensaje controlado del sistema
    /// (<c>ReglaNegocioException</c>); cualquier otra excepción es un defecto y se propaga.
    /// </summary>
    private static async Task<Intento> IntentarAsync(Func<Task> operacion)
    {
        var reloj = Stopwatch.StartNew();

        try
        {
            await operacion();

            return new Intento(true, null, reloj.Elapsed);
        }
        catch (ReglaNegocioException error)
        {
            return new Intento(false, error.Message, reloj.Elapsed);
        }
    }

    private const string MensajeDeCarrera = "Otra operación modificó la base durante el cambio. No se guardó nada.";

    /// <summary>
    /// Dos recálculos simultáneos del mismo periodo (aunque sean de plantas distintas) se serializan: como mucho uno
    /// gana y el otro aborta <b>sin escribir nada</b> con un mensaje que dice que se repita. Es la regla de
    /// <c>GuardiaDePeriodo</c> («abandonar la orden completa»); aquí se caracteriza su efecto sobre dos plantas.
    /// </summary>
    [Fact]
    public async Task F5_riesgo_R2_recalculos_simultaneos_de_dos_plantas_no_corrompen_nada_y_el_perdedor_aborta_con_mensaje_controlado()
    {
        var modo = await _arnes.TextoAsync("PRAGMA journal_mode");

        var resultados = await Task.WhenAll(
            Task.Run(() => IntentarAsync(() => _arnes.RecalcularAsync(_m.Periodo1, [_m.PlantaA]))),
            Task.Run(() => IntentarAsync(() => _arnes.RecalcularAsync(_m.Periodo1, [_m.PlantaB]))));

        Console.WriteLine($"F5 journal_mode={modo} A: ok={resultados[0].Ok} {resultados[0].Tiempo.TotalSeconds:F1}s | " +
                          $"B: ok={resultados[1].Ok} {resultados[1].Tiempo.TotalSeconds:F1}s | {resultados.FirstOrDefault(r => !r.Ok)?.Error}");

        resultados.Count(r => r.Ok).ShouldBeGreaterThanOrEqualTo(1, "al menos una de las dos operaciones termina");
        resultados.Where(r => !r.Ok).ShouldAllBe(r => r.Error!.Contains(MensajeDeCarrera, StringComparison.Ordinal));

        // «No se guardó nada»: solo hay filas de las operaciones que ganaron (dos trabajadores × 31 días cada una).
        (await _arnes.EscalarAsync("SELECT COUNT(*) FROM tareo_diario")).ShouldBe(resultados.Count(r => r.Ok) * 2 * 31);
        (await _arnes.EscalarAsync(
            "SELECT COUNT(*) FROM (SELECT trabajador_id, fecha FROM tareo_diario GROUP BY trabajador_id, fecha HAVING COUNT(*) > 1)"))
            .ShouldBe(0);

        // Repetir lo que perdió lo completa, y el resultado es el mismo que haciéndolo una planta tras otra.
        if (!resultados[0].Ok)
        {
            await _arnes.RecalcularAsync(_m.Periodo1, [_m.PlantaA]);
        }

        if (!resultados[1].Ok)
        {
            await _arnes.RecalcularAsync(_m.Periodo1, [_m.PlantaB]);
        }

        (await _arnes.EscalarAsync("SELECT COUNT(*) FROM tareo_diario")).ShouldBe(4 * 31);
        var concurrente = await ResumenPorTrabajadorAsync();
        await _arnes.RecalcularAsync(_m.Periodo1);
        (await ResumenPorTrabajadorAsync()).ShouldBe(concurrente);
    }

    private async Task<string> ResumenPorTrabajadorAsync() =>
        string.Join(";", (await _arnes.LeerAsync(c => c.TareosDiarios.AsNoTracking()
                .OrderBy(t => t.TrabajadorId).ThenBy(t => t.Fecha)
                .Select(t => new { t.TrabajadorId, t.Fecha, t.Estado, t.MinutosTrabajados, t.MinutosTardanza })
                .ToListAsync()))
            .Select(t => $"{t.TrabajadorId}:{t.Fecha:MMdd}:{t.Estado}:{t.MinutosTrabajados}:{t.MinutosTardanza}"));

    [Fact]
    public async Task F6_generar_la_version_de_una_planta_mientras_se_recalcula_la_otra_no_mezcla_datos_ni_deja_versiones_a_medias()
    {
        await _arnes.RecalcularAsync(_m.Periodo1);

        var resultados = await Task.WhenAll(
            Task.Run(() => IntentarAsync(() => _arnes.GenerarVersionAsync(_m.PlantaA, _m.Periodo1, "A concurrente"))),
            Task.Run(() => IntentarAsync(() => _arnes.RecalcularAsync(_m.Periodo1, [_m.PlantaB]))));

        Console.WriteLine($"F6 versión: ok={resultados[0].Ok} {resultados[0].Tiempo.TotalSeconds:F1}s | " +
                          $"recálculo B: ok={resultados[1].Ok} {resultados[1].Tiempo.TotalSeconds:F1}s | {resultados.FirstOrDefault(r => !r.Ok)?.Error}");

        resultados.Where(r => !r.Ok).ShouldAllBe(r => r.Error!.Contains(MensajeDeCarrera, StringComparison.Ordinal)
            || r.Error.Contains("no está al día", StringComparison.Ordinal));

        // Si la versión perdió, no quedó nada; se repite y sale completa y solo con el padrón de su planta.
        if (!resultados[0].Ok)
        {
            (await _arnes.VersionesAsync(_m.PlantaA, _m.Periodo1)).ShouldBeEmpty();
            await _arnes.GenerarVersionAsync(_m.PlantaA, _m.Periodo1, "A reintento");
        }

        var version = (await _arnes.VersionesAsync(_m.PlantaA, _m.Periodo1)).Single();
        version.Trabajadores.ShouldBe(2);
        (await _arnes.IntegridadAsync(version.Id)).ShouldBeTrue();
        (await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking().Where(v => v.Id == version.Id)
            .SelectMany(v => v.Trabajadores).Select(t => t.TrabajadorId).ToListAsync()))
            .Order().ShouldBe(new[] { _m.TrabajadorA1, _m.TrabajadorA2 }.Order());
        (await _arnes.EscalarAsync("SELECT COUNT(*) FROM version_tareo")).ShouldBe(1);
        (await _arnes.EscalarAsync("SELECT COUNT(*) FROM tareo_diario")).ShouldBe(4 * 31);
    }
}
