using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Auditoria;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Web.Tests.Programacion;

/// <summary>
/// Programación masiva por HTTP contra la aplicación completa: regresión del HTTP 405 (Fase 0),
/// selección que sobrevive a la paginación (Fase 1) y aislamiento por operación (Fase 2).
/// </summary>
/// <remarks>
/// Va con <see cref="WebApplicationFactory{T}"/> sobre una base SQLite temporal con ruta explícita
/// (<c>Path.GetTempPath()</c>), nunca la base canónica ni ProgramData. Ejercita rutas, atributos
/// <c>[HttpGet]</c>/<c>[HttpPost]</c>, antiforgery, binding de <c>DateOnly</c> y el patrón
/// post/redirect/get. Seleccionar, paginar y previsualizar no escriben asignaciones; las pruebas
/// lo comprueban contra la base.
/// </remarks>
public sealed partial class ProgramacionMasivaMvcTests
{
    private const string Fecha = "2026-11-10";

    // ---------------------------------------------------------------- Fase 0 / Fase 1

    [Fact]
    public async Task GET_Seleccion_responde_200_tras_el_fix_del_HTTP_405()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(3).ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);
        var op = await escenario.IniciarAsync().ConfigureAwait(true);

        var respuesta = await escenario.Cliente.GetAsync(EscenarioMvc.UrlSeleccion(op, 1)).ConfigureAwait(true);

        respuesta.StatusCode.ShouldBe(HttpStatusCode.OK,
            "antes del fix, `[HttpPost]` en Seleccion devolvía 405 ante el GET que el 302 provoca");
    }

    [Fact]
    public async Task POST_IniciarSeleccion_abre_una_operacion_y_redirige_al_paso_2_con_cero_marcados()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(3).ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);

        var respuesta = await escenario.PostAsync("IniciarSeleccion",
            [new("plantaId", "1"), new("turnoId", "1"), new("fechaEfectiva", Fecha)]).ConfigureAwait(true);

        respuesta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var destino = respuesta.Headers.Location!.OriginalString;
        destino.ShouldStartWith("/ProgramacionMasiva/Seleccion");
        destino.ShouldContain($"fechaEfectiva={Fecha}");
        OpRegex().IsMatch(destino).ShouldBeTrue("la URL lleva el identificador de la operación");

        var pasoDos = await escenario.Cliente.GetAsync(respuesta.Headers.Location).ConfigureAwait(true);
        pasoDos.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await pasoDos.Content.ReadAsStringAsync().ConfigureAwait(true))
            .ShouldContain("<strong>0</strong> seleccionado(s)");
    }

    [Fact]
    public async Task POST_SeleccionarTodos_redirige_y_el_GET_siguiente_cuenta_todos_los_trabajadores_de_la_planta()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(7).ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);
        var op = await escenario.IniciarAsync().ConfigureAwait(true);

        var respuesta = await escenario.PostOperacionAsync("SeleccionarTodos", op).ConfigureAwait(true);

        respuesta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        respuesta.Headers.Location!.OriginalString.ShouldContain($"fechaEfectiva={Fecha}");

        // El POST→302→GET no debe devolver 405: ésta es la reproducción exacta del bug.
        var html = await escenario.SeguirAsync(respuesta).ConfigureAwait(true);
        html.ShouldContain("<strong>7</strong> seleccionado(s)");

        (await escenario.AsignacionesCreadasAsync().ConfigureAwait(true)).ShouldBe(0);
    }

    [Fact]
    public async Task POST_LimpiarSeleccion_deja_cero_marcados_y_no_guarda_asignaciones()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(5).ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);
        var op = await escenario.IniciarAsync().ConfigureAwait(true);

        await escenario.PostOperacionAsync("SeleccionarTodos", op).ConfigureAwait(true);
        var respuesta = await escenario.PostOperacionAsync("LimpiarSeleccion", op).ConfigureAwait(true);

        respuesta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await escenario.SeguirAsync(respuesta).ConfigureAwait(true))
            .ShouldContain("<strong>0</strong> seleccionado(s)");
        (await escenario.AsignacionesCreadasAsync().ConfigureAwait(true)).ShouldBe(0);
    }

    [Fact]
    public async Task GET_Confirmar_devuelve_405_porque_sigue_siendo_POST_con_CSRF()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(1).ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);

        var respuesta = await escenario.Cliente
            .GetAsync($"/ProgramacionMasiva/Confirmar?plantaId=1&turnoId=1&fechaEfectiva={Fecha}")
            .ConfigureAwait(true);

        respuesta.StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed,
            "Confirmar guarda asignaciones: nunca debe aceptar GET sin CSRF");
    }

    [Fact]
    public async Task FechaEfectiva_viaja_como_ISO_y_no_se_interpreta_como_MM_dd_al_redirigir()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(1).ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);

        // Fecha ambigua entre formatos: 10 de enero vs 1 de octubre.
        var op = await escenario.IniciarAsync(fecha: "2026-01-10").ConfigureAwait(true);
        var respuesta = await escenario.PostOperacionAsync("SeleccionarTodos", op, fecha: "2026-01-10")
            .ConfigureAwait(true);

        respuesta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        respuesta.Headers.Location!.OriginalString.ShouldContain("fechaEfectiva=2026-01-10");

        (await escenario.SeguirAsync(respuesta).ConfigureAwait(true)).ShouldContain("10/01/2026");
    }

    [Fact]
    public async Task Marcar_paginar_volver_desmarcar_y_previsualizar_conserva_exactamente_lo_elegido()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(55).ConfigureAwait(true); // 2 páginas de 50
        await escenario.IniciarSesionAsync().ConfigureAwait(true);
        var op = await escenario.IniciarAsync().ConfigureAwait(true);

        var ids1 = IdsDePagina(await escenario.LeerSeleccionAsync(op, 1).ConfigureAwait(true));
        var ids2 = IdsDePagina(await escenario.LeerSeleccionAsync(op, 2).ConfigureAwait(true));
        ids1.Count.ShouldBe(50);
        ids2.Count.ShouldBe(5);

        // Pág. 1: marca 3 casillas y pulsa «2» SIN «Guardar»: es el botón de paginar el que envía.
        var marcadosP1 = ids1.Take(3).ToList();
        var r1 = await escenario.EnviarPaginaAsync("ActualizarSeleccion", op, ids1, marcadosP1, destino: 2, origen: 1)
            .ConfigureAwait(true);
        r1.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        r1.Headers.Location!.OriginalString.ShouldContain("pagina=2");

        var vistaP2 = await escenario.LeerSeleccionAsync(op, 2).ConfigureAwait(true);
        vistaP2.ShouldContain("<strong>3</strong> seleccionado(s)");
        MarcadosEnVista(vistaP2).ShouldBeEmpty("en la pág. 2 no se marcó nada todavía");

        // Pág. 2: marca 2 y vuelve a la 1.
        var marcadosP2 = ids2.Take(2).ToList();
        await escenario.EnviarPaginaAsync("ActualizarSeleccion", op, ids2, marcadosP2, destino: 1, origen: 2)
            .ConfigureAwait(true);

        var vistaP1 = await escenario.LeerSeleccionAsync(op, 1).ConfigureAwait(true);
        vistaP1.ShouldContain("<strong>5</strong> seleccionado(s)");
        MarcadosEnVista(vistaP1).OrderBy(i => i).ShouldBe(marcadosP1.OrderBy(i => i),
            "al volver, la pág. 1 muestra marcadas las mismas casillas");

        // Pág. 1: desmarca una (la envía sin ella) y pasa a la 2.
        var quedanP1 = marcadosP1.Skip(1).ToList();
        await escenario.EnviarPaginaAsync("ActualizarSeleccion", op, ids1, quedanP1, destino: 2, origen: 1)
            .ConfigureAwait(true);

        var vistaP2b = await escenario.LeerSeleccionAsync(op, 2).ConfigureAwait(true);
        vistaP2b.ShouldContain("<strong>4</strong> seleccionado(s)");
        MarcadosEnVista(vistaP2b).OrderBy(i => i).ShouldBe(marcadosP2.OrderBy(i => i));

        // Pág. 2: marca una más SIN guardar y pulsa Previsualizar directamente.
        var marcadosP2Final = ids2.Take(3).ToList();
        var esperados = quedanP1.Concat(marcadosP2Final).ToList();
        var previsualizacion = await escenario
            .EnviarPaginaAsync("Previsualizar", op, ids2, marcadosP2Final, destino: null, origen: 2)
            .ConfigureAwait(true);
        previsualizacion.StatusCode.ShouldBe(HttpStatusCode.OK);

        var html = await previsualizacion.Content.ReadAsStringAsync().ConfigureAwait(true);
        html.ShouldContain($"<strong>{esperados.Count}</strong> seleccionados");

        var documentos = await escenario.DocumentosAsync(esperados).ConfigureAwait(true);
        var todos = await escenario.DocumentosAsync(ids1.Concat(ids2)).ConfigureAwait(true);
        foreach (var documento in documentos)
        {
            html.ShouldContain($"<td>{documento}</td>");
        }

        foreach (var documento in todos.Except(documentos))
        {
            html.ShouldNotContain($"<td>{documento}</td>");
        }

        // Navegar, marcar y previsualizar no escribe asignaciones.
        (await escenario.AsignacionesCreadasAsync().ConfigureAwait(true)).ShouldBe(0);
    }

    [Fact]
    public async Task Seleccionar_todos_y_limpiar_funcionan_con_varias_paginas_y_luego_se_puede_ajustar()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(55).ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);
        var op = await escenario.IniciarAsync().ConfigureAwait(true);

        await escenario.PostOperacionAsync("SeleccionarTodos", op).ConfigureAwait(true);

        var pagina2 = await escenario.LeerSeleccionAsync(op, 2).ConfigureAwait(true);
        pagina2.ShouldContain("<strong>55</strong> seleccionado(s)");
        MarcadosEnVista(pagina2).Count.ShouldBe(5, "la pág. 2 llega con sus 5 filas marcadas");

        // Desmarca todo en la pág. 2 y vuelve a la 1: quedan 50.
        await escenario.EnviarPaginaAsync("ActualizarSeleccion", op, IdsDePagina(pagina2), [], destino: 1, origen: 2)
            .ConfigureAwait(true);
        (await escenario.LeerSeleccionAsync(op, 1).ConfigureAwait(true))
            .ShouldContain("<strong>50</strong> seleccionado(s)");

        await escenario.PostOperacionAsync("LimpiarSeleccion", op).ConfigureAwait(true);
        (await escenario.LeerSeleccionAsync(op, 2).ConfigureAwait(true))
            .ShouldContain("<strong>0</strong> seleccionado(s)");
    }

    [Fact]
    public async Task La_pagina_dibuja_la_paginacion_y_previsualizar_como_botones_POST_del_formulario_con_token()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(55).ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);
        var op = await escenario.IniciarAsync().ConfigureAwait(true);

        var html = await escenario.LeerSeleccionAsync(op, 1).ConfigureAwait(true);

        // Ya no hay enlaces GET de paginación que descarten las casillas sin guardar.
        html.ShouldNotContain("&amp;pagina=2\"");
        html.ShouldContain("name=\"pagina\" value=\"2\"");
        html.ShouldContain("formaction=\"/ProgramacionMasiva/Previsualizar\"");
        html.ShouldContain($"name=\"op\" value=\"{op}\"");

        // Mutar sin token sigue rechazado.
        var sinToken = await escenario.Cliente.PostAsync(
                "/ProgramacionMasiva/ActualizarSeleccion",
                new FormUrlEncodedContent([new("op", op), new("plantaId", "1"), new("turnoId", "1"), new("pagina", "2")]))
            .ConfigureAwait(true);
        sinToken.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ---------------------------------------------------------------- Fase 2

    [Fact]
    public async Task Dos_pestanas_con_distintos_alcances_no_comparten_seleccion()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(6).ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);

        var pestanaA = await escenario.IniciarAsync(turno: 1, fecha: "2026-11-10").ConfigureAwait(true);
        var pestanaB = await escenario.IniciarAsync(turno: 2, fecha: "2026-12-01").ConfigureAwait(true);

        await escenario.PostOperacionAsync("SeleccionarTodos", pestanaA).ConfigureAwait(true);

        (await escenario.LeerSeleccionAsync(pestanaA, 1).ConfigureAwait(true))
            .ShouldContain("<strong>6</strong> seleccionado(s)");
        (await escenario.LeerSeleccionAsync(pestanaB, 1, turno: 2, fecha: "2026-12-01").ConfigureAwait(true))
            .ShouldContain("<strong>0</strong> seleccionado(s)");

        // Y limpiar en B no toca A.
        await escenario.PostOperacionAsync("LimpiarSeleccion", pestanaB, turno: 2, fecha: "2026-12-01")
            .ConfigureAwait(true);
        (await escenario.LeerSeleccionAsync(pestanaA, 1).ConfigureAwait(true))
            .ShouldContain("<strong>6</strong> seleccionado(s)");
    }

    [Fact]
    public async Task Dos_pestanas_con_el_mismo_alcance_son_independientes()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(6).ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);

        var pestanaA = await escenario.IniciarAsync().ConfigureAwait(true);
        var pestanaB = await escenario.IniciarAsync().ConfigureAwait(true);
        pestanaB.ShouldNotBe(pestanaA, "cada inicio abre una operación distinta, aunque el alcance sea el mismo");

        var ids = IdsDePagina(await escenario.LeerSeleccionAsync(pestanaA, 1).ConfigureAwait(true));
        await escenario.EnviarPaginaAsync("ActualizarSeleccion", pestanaA, ids, ids.Take(2), destino: 1, origen: 1)
            .ConfigureAwait(true);

        (await escenario.LeerSeleccionAsync(pestanaA, 1).ConfigureAwait(true))
            .ShouldContain("<strong>2</strong> seleccionado(s)");
        var vistaB = await escenario.LeerSeleccionAsync(pestanaB, 1).ConfigureAwait(true);
        vistaB.ShouldContain("<strong>0</strong> seleccionado(s)");

        // B marca otras tres: A sigue con sus dos.
        await escenario.EnviarPaginaAsync("ActualizarSeleccion", pestanaB, ids, ids.Skip(3).Take(3), destino: 1, origen: 1)
            .ConfigureAwait(true);
        var vistaA = await escenario.LeerSeleccionAsync(pestanaA, 1).ConfigureAwait(true);
        vistaA.ShouldContain("<strong>2</strong> seleccionado(s)");
        MarcadosEnVista(vistaA).OrderBy(i => i).ShouldBe(ids.Take(2).OrderBy(i => i));
        (await escenario.LeerSeleccionAsync(pestanaB, 1).ConfigureAwait(true))
            .ShouldContain("<strong>3</strong> seleccionado(s)");

        (await escenario.AsignacionesCreadasAsync().ConfigureAwait(true)).ShouldBe(0);
    }

    [Fact]
    public async Task Cambiar_los_parametros_de_la_URL_o_del_formulario_rechaza_la_operacion()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(4).ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);
        var op = await escenario.IniciarAsync().ConfigureAwait(true);
        await escenario.PostOperacionAsync("SeleccionarTodos", op).ConfigureAwait(true);

        // GET con otro turno, otra unidad u otra fecha: no abre la operación de otro alcance.
        foreach (var url in new[]
                 {
                     $"/ProgramacionMasiva/Seleccion?op={op}&plantaId=1&turnoId=2&fechaEfectiva={Fecha}&pagina=1",
                     $"/ProgramacionMasiva/Seleccion?op={op}&plantaId=2&turnoId=1&fechaEfectiva={Fecha}&pagina=1",
                     $"/ProgramacionMasiva/Seleccion?op={op}&plantaId=1&turnoId=1&fechaEfectiva=2026-12-01&pagina=1"
                 })
        {
            var respuesta = await escenario.Cliente.GetAsync(url).ConfigureAwait(true);
            respuesta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            (await escenario.SeguirAsync(respuesta).ConfigureAwait(true)).ShouldContain("no coinciden con la operación");
        }

        // POST de confirmación con el alcance cambiado: rechazado y sin asignaciones.
        var confirmacion = await escenario.PostAsync("Confirmar",
            [new("op", op), new("plantaId", "1"), new("turnoId", "2"), new("fechaEfectiva", Fecha), new("hash", "x")])
            .ConfigureAwait(true);
        confirmacion.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await escenario.SeguirAsync(confirmacion).ConfigureAwait(true)).ShouldContain("no coinciden con la operación");

        // Identificador ausente, mal formado o inexistente.
        foreach (var falso in new[] { "", "no-es-un-guid", "../../etc", Guid.NewGuid().ToString("N") })
        {
            var respuesta = await escenario.PostOperacionAsync("SeleccionarTodos", falso).ConfigureAwait(true);
            respuesta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            respuesta.Headers.Location!.OriginalString.ShouldBe("/ProgramacionMasiva");
            var html = await escenario.SeguirAsync(respuesta).ConfigureAwait(true);
            (html.Contains("La operación no es válida", StringComparison.Ordinal)
             || html.Contains("La operación venció", StringComparison.Ordinal)).ShouldBeTrue();
        }

        // La operación original quedó intacta.
        (await escenario.LeerSeleccionAsync(op, 1).ConfigureAwait(true))
            .ShouldContain("<strong>4</strong> seleccionado(s)");
        (await escenario.AsignacionesCreadasAsync().ConfigureAwait(true)).ShouldBe(0);
    }

    [Fact]
    public async Task Enviar_ids_de_otra_unidad_o_de_otra_pagina_se_rechaza_sin_cambiar_la_seleccion()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(55).ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(2, planta: 2).ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);
        var op = await escenario.IniciarAsync().ConfigureAwait(true);

        var ids1 = IdsDePagina(await escenario.LeerSeleccionAsync(op, 1).ConfigureAwait(true));
        var ids2 = IdsDePagina(await escenario.LeerSeleccionAsync(op, 2).ConfigureAwait(true));
        var ajenos = await escenario.IdsAsync(planta: 2).ConfigureAwait(true);

        var intentos = new (string Caso, List<long> Ids, List<long> Marcados)[]
        {
            ("id de otra unidad marcado", [.. ids1, .. ajenos], [ajenos[0]]),
            ("id de otra unidad solo en la lista", [ajenos[0]], []),
            ("id de la pág. 2 enviado como si fuera de la 1", ids1, [ids2[0]]),
            ("id inexistente", ids1, [999_999_999]),
        };

        foreach (var (caso, ids, marcados) in intentos)
        {
            var respuesta = await escenario
                .EnviarPaginaAsync("ActualizarSeleccion", op, ids, marcados, destino: 1, origen: 1)
                .ConfigureAwait(true);
            respuesta.StatusCode.ShouldBe(HttpStatusCode.Redirect, caso);
            var html = await escenario.SeguirAsync(respuesta).ConfigureAwait(true);
            html.ShouldContain("no corresponde a la página mostrada", customMessage: caso);
            html.ShouldContain("<strong>0</strong> seleccionado(s)", customMessage: caso);
        }

        // Tampoco puede colarse por Previsualizar.
        var previsualizacion = await escenario
            .EnviarPaginaAsync("Previsualizar", op, ids1, [ajenos[0]], destino: null, origen: 1)
            .ConfigureAwait(true);
        previsualizacion.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await escenario.SeguirAsync(previsualizacion).ConfigureAwait(true))
            .ShouldContain("<strong>0</strong> seleccionado(s)");

        (await escenario.AsignacionesCreadasAsync().ConfigureAwait(true)).ShouldBe(0);
    }

    [Fact]
    public async Task Un_seleccionado_que_deja_de_ser_elegible_se_rechaza_en_previsualizar_y_en_confirmar()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(3).ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);
        var op = await escenario.IniciarAsync().ConfigureAwait(true);
        await escenario.PostOperacionAsync("SeleccionarTodos", op).ConfigureAwait(true);

        // Mientras la pantalla está abierta, uno de los tres cesa.
        var ids = await escenario.IdsAsync(planta: 1).ConfigureAwait(true);
        await escenario.CesarAsync(ids[0]).ConfigureAwait(true);

        var previsualizacion = await escenario
            .EnviarPaginaAsync("Previsualizar", op, [], [], destino: null, origen: 1)
            .ConfigureAwait(true);
        previsualizacion.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var html = await escenario.SeguirAsync(previsualizacion).ConfigureAwait(true);
        html.ShouldContain("1 trabajador(es) seleccionado(s) ya no pertenecen a la unidad o no están activos");
        html.ShouldContain("<strong>2</strong> seleccionado(s)");

        // Lo mismo si el cese ocurre entre la previsualización y la confirmación.
        var segunda = await escenario
            .EnviarPaginaAsync("Previsualizar", op, [], [], destino: null, origen: 1)
            .ConfigureAwait(true);
        segunda.StatusCode.ShouldBe(HttpStatusCode.OK);
        var hash = HashRegex().Match(await segunda.Content.ReadAsStringAsync().ConfigureAwait(true)).Groups[1].Value;
        await escenario.CesarAsync(ids[1]).ConfigureAwait(true);

        var confirmacion = await escenario.PostOperacionAsync("Confirmar", op, hash: hash).ConfigureAwait(true);
        confirmacion.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await escenario.SeguirAsync(confirmacion).ConfigureAwait(true))
            .ShouldContain("1 trabajador(es) seleccionado(s) ya no pertenecen");

        (await escenario.AsignacionesCreadasAsync().ConfigureAwait(true)).ShouldBe(0);
    }

    [Fact]
    public async Task Operacion_vencida_se_rechaza_con_un_mensaje_claro()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(3).ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);
        var op = await escenario.IniciarAsync().ConfigureAwait(true);
        await escenario.PostOperacionAsync("SeleccionarTodos", op).ConfigureAwait(true);

        escenario.VencerOperaciones();

        var get = await escenario.Cliente.GetAsync(EscenarioMvc.UrlSeleccion(op, 1)).ConfigureAwait(true);
        get.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await escenario.SeguirAsync(get).ConfigureAwait(true)).ShouldContain("La operación venció o no existe");

        foreach (var accion in new[] { "ActualizarSeleccion", "SeleccionarTodos", "LimpiarSeleccion", "Previsualizar", "Confirmar" })
        {
            var respuesta = await escenario.PostOperacionAsync(accion, op, hash: "x").ConfigureAwait(true);
            respuesta.StatusCode.ShouldBe(HttpStatusCode.Redirect, accion);
            (await escenario.SeguirAsync(respuesta).ConfigureAwait(true))
                .ShouldContain("La operación venció o no existe", customMessage: accion);
        }

        (await escenario.AsignacionesCreadasAsync().ConfigureAwait(true)).ShouldBe(0);
    }

    [Fact]
    public async Task Confirmar_crea_las_asignaciones_una_sola_vez_y_rechaza_el_reenvio()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(3).ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);
        var op = await escenario.IniciarAsync().ConfigureAwait(true);

        var ids = IdsDePagina(await escenario.LeerSeleccionAsync(op, 1).ConfigureAwait(true));
        var previsualizacion = await escenario
            .EnviarPaginaAsync("Previsualizar", op, ids, ids.Take(2), destino: null, origen: 1)
            .ConfigureAwait(true);
        previsualizacion.StatusCode.ShouldBe(HttpStatusCode.OK);
        var hash = HashRegex().Match(await previsualizacion.Content.ReadAsStringAsync().ConfigureAwait(true)).Groups[1].Value;
        (await escenario.AsignacionesCreadasAsync().ConfigureAwait(true)).ShouldBe(0, "previsualizar no escribe");

        // Hash manipulado: rechazado, nada escrito y la operación sigue abierta para reintentar.
        var manipulada = await escenario.PostOperacionAsync("Confirmar", op, hash: "manipulado").ConfigureAwait(true);
        manipulada.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await escenario.AsignacionesCreadasAsync().ConfigureAwait(true)).ShouldBe(0);

        var buena = await escenario.PostOperacionAsync("Confirmar", op, hash: hash).ConfigureAwait(true);
        buena.StatusCode.ShouldBe(HttpStatusCode.OK, await buena.Content.ReadAsStringAsync().ConfigureAwait(true));
        (await escenario.AsignacionesCreadasAsync().ConfigureAwait(true)).ShouldBe(2);

        // Reenvío del mismo formulario (F5, doble clic, otra pestaña): rechazado con motivo claro.
        var repetida = await escenario.PostOperacionAsync("Confirmar", op, hash: hash).ConfigureAwait(true);
        repetida.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await escenario.SeguirAsync(repetida).ConfigureAwait(true)).ShouldContain("ya fue confirmada");

        // La operación confirmada tampoco admite más pasos.
        var get = await escenario.Cliente.GetAsync(EscenarioMvc.UrlSeleccion(op, 1)).ConfigureAwait(true);
        get.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await escenario.AsignacionesCreadasAsync().ConfigureAwait(true)).ShouldBe(2);
    }

    [Fact]
    public async Task Dos_confirmaciones_simultaneas_de_la_misma_operacion_crean_las_asignaciones_una_vez()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.SembrarTrabajadoresAsync(3).ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);
        var op = await escenario.IniciarAsync().ConfigureAwait(true);

        var ids = IdsDePagina(await escenario.LeerSeleccionAsync(op, 1).ConfigureAwait(true));
        var previsualizacion = await escenario
            .EnviarPaginaAsync("Previsualizar", op, ids, ids, destino: null, origen: 1).ConfigureAwait(true);
        var hash = HashRegex().Match(await previsualizacion.Content.ReadAsStringAsync().ConfigureAwait(true)).Groups[1].Value;

        var respuestas = await Task.WhenAll(
            escenario.PostOperacionAsync("Confirmar", op, hash: hash),
            escenario.PostOperacionAsync("Confirmar", op, hash: hash)).ConfigureAwait(true);

        respuestas.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        respuestas.Count(r => r.StatusCode == HttpStatusCode.Redirect).ShouldBe(1);
        (await escenario.AsignacionesCreadasAsync().ConfigureAwait(true)).ShouldBe(3);
    }

    // ------------------------------------------------------------------

    private static List<long> IdsDePagina(string html) =>
        Regex.Matches(html, "name=\"idsPagina\" value=\"(\\d+)\"")
            .Select(m => long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
            .ToList();

    private static List<long> MarcadosEnVista(string html) =>
        Regex.Matches(html, "<input type=\"checkbox\" name=\"agregar\" value=\"(\\d+)\"\\s+checked")
            .Select(m => long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
            .ToList();

    private static string ExtraerAntiforgery(string html)
    {
        var match = AntiforgeryRegex().Match(html);
        match.Success.ShouldBeTrue("El formulario debe emitir un token antiforgery.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryRegex();

    [GeneratedRegex("op=([0-9a-f]{32})")]
    private static partial Regex OpRegex();

    [GeneratedRegex("name=\"hash\" value=\"([^\"]*)\"")]
    private static partial Regex HashRegex();

    private sealed class EscenarioMvc : IAsyncDisposable
    {
        private const string Correo = "coordinador.mvc@gca.local";
        private const string Clave = "WebMvc2026";

        private readonly AplicacionWebFactory factory;

        private EscenarioMvc(AplicacionWebFactory factory, HttpClient cliente)
        {
            this.factory = factory;
            Cliente = cliente;
        }

        public HttpClient Cliente { get; }

        public static async Task<EscenarioMvc> CrearAsync()
        {
            var factory = new AplicacionWebFactory();
            var cliente = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });
            await Task.CompletedTask.ConfigureAwait(true);
            return new EscenarioMvc(factory, cliente);
        }

        public async Task SembrarTrabajadoresAsync(int cuantos, long planta = 1)
        {
            using var alcance = factory.Services.CreateScope();
            var contexto = alcance.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            for (var i = 0; i < cuantos; i++)
            {
                var trabajador = new Trabajador
                {
                    TipoDocumentoId = 1,
                    NumeroDocumento = $"4{planta}00000{i:00}",
                    ApellidoPaterno = "PRUEBA",
                    ApellidoMaterno = "MASIVA",
                    Nombres = $"OBRERO{i:00}",
                    Sexo = Sexo.Masculino,
                    EmpresaId = 1,
                    TipoPlanilla = TipoPlanilla.Obrero,
                    PlantaId = planta,
                    PuestoId = 1,
                    FechaIngreso = new DateOnly(2020, 1, 1)
                };
                trabajador.AbrirVinculo("prueba");
                contexto.Trabajadores.Add(trabajador);
            }

            await contexto.SaveChangesAsync(CancellationToken.None).ConfigureAwait(true);
        }

        public async Task<List<long>> IdsAsync(long planta)
        {
            using var alcance = factory.Services.CreateScope();
            var contexto = alcance.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            return await contexto.Trabajadores
                .Where(t => t.PlantaId == planta)
                .OrderBy(t => t.Id)
                .Select(t => t.Id)
                .ToListAsync()
                .ConfigureAwait(true);
        }

        public async Task CesarAsync(long trabajadorId)
        {
            using var alcance = factory.Services.CreateScope();
            var contexto = alcance.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            await contexto.Database
                .ExecuteSqlInterpolatedAsync($"UPDATE trabajador SET fecha_cese = '2026-11-01' WHERE id = {trabajadorId}")
                .ConfigureAwait(true);
        }

        /// <summary>Equivale a que pasen los 30 minutos de vigencia: vacía toda la caché de operaciones.</summary>
        public void VencerOperaciones() =>
            ((MemoryCache)factory.Services.GetRequiredService<IMemoryCache>()).Compact(1.0);

        public async Task<int> AsignacionesCreadasAsync()
        {
            using var alcance = factory.Services.CreateScope();
            var contexto = alcance.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            return await contexto.AsignacionesTurno
                .CountAsync(a => a.Trabajador!.ApellidoPaterno == "PRUEBA"
                                 && a.Trabajador!.ApellidoMaterno == "MASIVA")
                .ConfigureAwait(true);
        }

        public async Task IniciarSesionAsync()
        {
            var formulario = await Cliente.GetAsync("/Cuenta/Ingresar").ConfigureAwait(true);
            var token = ExtraerAntiforgery(await formulario.Content.ReadAsStringAsync().ConfigureAwait(true));

            var respuesta = await Cliente.PostAsync(
                    "/Cuenta/Ingresar",
                    new FormUrlEncodedContent(
                    [
                        new("__RequestVerificationToken", token),
                        new("Correo", Correo),
                        new("Clave", Clave),
                        new("Recordarme", "false"),
                        new("ReturnUrl", string.Empty)
                    ]))
                .ConfigureAwait(true);

            respuesta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        }

        /// <summary>Token antifalsificación de la sesión (el mismo vale para todos los formularios).</summary>
        public async Task<string> TokenAsync()
        {
            var pagina = await Cliente.GetAsync("/ProgramacionMasiva").ConfigureAwait(true);
            pagina.StatusCode.ShouldBe(HttpStatusCode.OK);
            return ExtraerAntiforgery(await pagina.Content.ReadAsStringAsync().ConfigureAwait(true));
        }

        /// <summary>Pasos 1→2 del navegador: abre una operación y devuelve su identificador.</summary>
        public async Task<string> IniciarAsync(long planta = 1, long turno = 1, string fecha = Fecha)
        {
            var respuesta = await PostAsync("IniciarSeleccion",
                [
                    new("plantaId", planta.ToString(CultureInfo.InvariantCulture)),
                    new("turnoId", turno.ToString(CultureInfo.InvariantCulture)),
                    new("fechaEfectiva", fecha)
                ]).ConfigureAwait(true);
            respuesta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            var coincidencia = OpRegex().Match(respuesta.Headers.Location!.OriginalString);
            coincidencia.Success.ShouldBeTrue();
            return coincidencia.Groups[1].Value;
        }

        public static string UrlSeleccion(string op, int pagina, long planta = 1, long turno = 1, string fecha = Fecha) =>
            $"/ProgramacionMasiva/Seleccion?op={op}&plantaId={planta}&turnoId={turno}&fechaEfectiva={fecha}&pagina={pagina}";

        public async Task<string> LeerSeleccionAsync(
            string op, int pagina, long planta = 1, long turno = 1, string fecha = Fecha)
        {
            var respuesta = await Cliente.GetAsync(UrlSeleccion(op, pagina, planta, turno, fecha)).ConfigureAwait(true);
            respuesta.StatusCode.ShouldBe(HttpStatusCode.OK);
            return await respuesta.Content.ReadAsStringAsync().ConfigureAwait(true);
        }

        /// <summary>Sigue un 302 como el navegador y devuelve el HTML ya decodificado.</summary>
        public async Task<string> SeguirAsync(HttpResponseMessage redireccion)
        {
            var respuesta = await Cliente.GetAsync(redireccion.Headers.Location).ConfigureAwait(true);
            respuesta.StatusCode.ShouldBe(HttpStatusCode.OK);
            return WebUtility.HtmlDecode(await respuesta.Content.ReadAsStringAsync().ConfigureAwait(true));
        }

        public async Task<HttpResponseMessage> PostAsync(string accion, IEnumerable<KeyValuePair<string, string>> campos)
        {
            var token = await TokenAsync().ConfigureAwait(true);
            var todos = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", token) };
            todos.AddRange(campos);
            return await Cliente.PostAsync($"/ProgramacionMasiva/{accion}", new FormUrlEncodedContent(todos))
                .ConfigureAwait(true);
        }

        public Task<HttpResponseMessage> PostOperacionAsync(
            string accion, string op, long planta = 1, long turno = 1, string fecha = Fecha, string? hash = null)
        {
            var campos = new List<KeyValuePair<string, string>>
            {
                new("op", op),
                new("plantaId", planta.ToString(CultureInfo.InvariantCulture)),
                new("turnoId", turno.ToString(CultureInfo.InvariantCulture)),
                new("fechaEfectiva", fecha)
            };
            if (hash is not null)
            {
                campos.Add(new("hash", hash));
            }

            return PostAsync(accion, campos);
        }

        /// <summary>
        /// Reproduce lo que el navegador envía al pulsar un botón del formulario de la página:
        /// todas las filas como <c>idsPagina</c>, las casillas marcadas como <c>agregar</c>, la
        /// página de origen y, si es un botón de página, el destino en <c>pagina</c>.
        /// </summary>
        public Task<HttpResponseMessage> EnviarPaginaAsync(
            string accion,
            string op,
            IEnumerable<long> idsPagina,
            IEnumerable<long> marcados,
            int? destino,
            int origen)
        {
            var campos = new List<KeyValuePair<string, string>>
            {
                new("op", op),
                new("plantaId", "1"),
                new("turnoId", "1"),
                new("fechaEfectiva", Fecha),
                new("paginaOrigen", origen.ToString(CultureInfo.InvariantCulture)),
                new("seleccionarTodos", "false")
            };
            campos.AddRange(idsPagina.Select(i => new KeyValuePair<string, string>(
                "idsPagina", i.ToString(CultureInfo.InvariantCulture))));
            campos.AddRange(marcados.Select(i => new KeyValuePair<string, string>(
                "agregar", i.ToString(CultureInfo.InvariantCulture))));
            if (destino is { } pagina)
            {
                campos.Add(new("pagina", pagina.ToString(CultureInfo.InvariantCulture)));
            }

            return PostAsync(accion, campos);
        }

        public async Task<List<string>> DocumentosAsync(IEnumerable<long> ids)
        {
            var lista = ids.ToList();
            using var alcance = factory.Services.CreateScope();
            var contexto = alcance.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            return await contexto.Trabajadores
                .Where(t => lista.Contains(t.Id))
                .Select(t => t.NumeroDocumento)
                .ToListAsync()
                .ConfigureAwait(true);
        }

        public async ValueTask DisposeAsync()
        {
            Cliente.Dispose();
            await factory.DisposeAsync().ConfigureAwait(true);
        }
    }

    private sealed class AplicacionWebFactory : WebApplicationFactory<Program>
    {
        private string? rutaBase;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Ruta explícita y temporal: nunca la base canónica ni ProgramData.
            rutaBase ??= Path.Combine(
                Path.GetTempPath(),
                $"control-marcacion-prog-masiva-{Guid.NewGuid():N}.db");

            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuracion) =>
            {
                configuracion.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:BaseDatos"] = $"Data Source={rutaBase}",
                    ["Seguridad:AdminCorreo"] = "coordinador.mvc@gca.local",
                    ["Seguridad:AdminClave"] = "WebMvc2026",
                    ["Despliegue:HostingLocal"] = "false",
                    ["Despliegue:AbrirNavegador"] = "false",
                    ["Operaciones:AplicarMigracionesAlArranque"] = "true",
                    ["Urls"] = "http://127.0.0.1:0",
                    ["Logging:LogLevel:Default"] = "Warning",
                    ["Logging:LogLevel:Microsoft.EntityFrameworkCore"] = "Warning"
                });
            });
            builder.ConfigureServices(servicios =>
            {
                servicios.RemoveAll<DbContextOptions<MarcacionDbContext>>();
                servicios.AddDbContext<MarcacionDbContext>((proveedor, opciones) =>
                    opciones
                        .UseSqlite($"Data Source={rutaBase}")
                        .AddInterceptors(proveedor.GetRequiredService<InterceptorAuditoria>()));
            });
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync().ConfigureAwait(true);
            SqliteConnection.ClearAllPools();

            if (rutaBase is null)
            {
                return;
            }

            foreach (var ruta in new[] { rutaBase, $"{rutaBase}-wal", $"{rutaBase}-shm" })
            {
                if (File.Exists(ruta))
                {
                    File.Delete(ruta);
                }
            }
        }
    }
}
