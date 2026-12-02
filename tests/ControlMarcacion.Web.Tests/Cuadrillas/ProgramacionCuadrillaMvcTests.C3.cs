using System.Globalization;
using System.Net;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Web.Tests.Cuadrillas;

public sealed partial class ProgramacionCuadrillaMvcTests
{
    [Fact]
    public async Task C3_creacion_guiada_revisa_plantilla_y_seleccion_y_permite_editar_y_filtrar()
    {
        await using var escenario = await EscenarioMvc.CrearAsync();
        await escenario.IniciarSesionAsync();
        using var alcance = escenario.CrearScope();
        var db = alcance.ServiceProvider.GetRequiredService<MarcacionDbContext>();
        var persona = TrabajadorDePrueba("74000141", 1);
        var ajena = TrabajadorDePrueba("74000142", 2);
        db.AddRange(persona, ajena);
        await db.SaveChangesAsync();
        var cliente = escenario.Cliente;
        var token = ExtraerAntiforgery(await cliente.GetStringAsync("/Cuadrillas/Editar"));
        var opciones = await cliente.GetStringAsync("/Cuadrillas/OpcionesEdicion?plantaId=1&fecha=2026-10-12");
        opciones.ShouldContain(persona.NumeroDocumento);
        opciones.ShouldNotContain(ajena.NumeroDocumento);
        var opcionesHistoricas = await cliente.GetStringAsync("/Cuadrillas/OpcionesEdicion?plantaId=1&fecha=2026-09-12");
        opcionesHistoricas.ShouldNotContain(persona.NumeroDocumento);
        KeyValuePair<string, string>[] datos =
        [
            new("Flujo", "true"), new("Datos.Codigo", "GUIADA"), new("Datos.Nombre", "Mañana guiada"),
            new("Datos.PlantaId", "1"), new("Datos.Activo", "true"), new("Rotacion.Desde", "2026-10-12"),
            new("Rotacion.UsaPlantilla", "true"), new("Rotacion.TurnoDiurnoId", "1"),
            new("Rotacion.TurnoNocturnoId", "2"), new("TrabajadorIds", Id(persona.Id))
        ];
        using var ajeno = await PostC3(cliente, "/Cuadrillas/Guardar", token,
            datos.Select(d => d.Key == "TrabajadorIds" ? new KeyValuePair<string, string>(d.Key, Id(ajena.Id)) : d));
        (await HtmlC3(ajeno)).ShouldContain("ya no está disponible");

        using var vista = await PostC3(cliente, "/Cuadrillas/Guardar", token, datos);
        var html = await HtmlC3(vista);
        html.ShouldContain("Posible recálculo");
        html.ShouldContain(persona.NumeroDocumento);
        html.ShouldContain("GUIADA · Habitual");
        (await db.Cuadrillas.CountAsync(c => c.Codigo == "GUIADA")).ShouldBe(0);
        using var guardado = await PostC3(cliente, "/Cuadrillas/Guardar", token, datos, ExtraerComprobante(html));
        guardado.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var grupo = await db.Cuadrillas.AsNoTracking().SingleAsync(c => c.Codigo == "GUIADA");
        (await db.ProgramacionesCuadrilla.AsNoTracking().Include(p => p.Tramos).SingleAsync(p => p.CuadrillaId == grupo.Id))
            .Tramos.Count.ShouldBe(8);
        (await db.AsignacionesTurno.AnyAsync(a => a.TrabajadorId == persona.Id && a.CuadrillaId == grupo.Id)).ShouldBeTrue();
        var filtrado = WebUtility.HtmlDecode(await cliente.GetStringAsync("/Cuadrillas?buscar=manana&plantaId=1&estado=activas"));
        filtrado.ShouldContain("Mañana guiada");
        filtrado.ShouldNotContain("MVC-ROT");

        using var editado = await PostC3(cliente, "/Cuadrillas/Guardar", token,
        [
            new("Datos.Id", Id(grupo.Id)), new("Datos.Codigo", "GUIADA"), new("Datos.Nombre", "Mañana editada"),
            new("Datos.PlantaId", "1"), new("Datos.Activo", "true")
        ]);
        editado.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await db.Cuadrillas.AsNoTracking().SingleAsync(c => c.Id == grupo.Id)).Nombre.ShouldBe("Mañana editada");
    }

    [Fact]
    public async Task C3_revisa_temporal_sustituye_y_muestra_procedencia_en_historial()
    {
        await using var escenario = await EscenarioMvc.CrearAsync();
        await escenario.IniciarSesionAsync();
        using var scope = escenario.CrearScope();
        var servicio = scope.ServiceProvider.GetRequiredService<IServicioCuadrillas>();
        var inicio = new DateOnly(2026, 10, 5);
        await SembrarRotacionC3(servicio, escenario.CuadrillaId, inicio, 1);
        var ruta = $"/Cuadrillas/Programar/{escenario.CuadrillaId}";
        var token = ExtraerAntiforgery(await escenario.Cliente.GetStringAsync(ruta));
        var temporal = RotacionC3(escenario.CuadrillaId, "Temporal", "2026-10-19", "2026-10-23", "2");
        using var pre = await PostC3(escenario.Cliente, ruta, token, temporal);
        var html = await HtmlC3(pre);
        var comprobante = ExtraerComprobante(html);
        html.ShouldContain("Posible recálculo");
        (await escenario.CantidadProgramacionesAsync()).ShouldBe(1);
        using var confirma = await PostC3(escenario.Cliente, ruta, token, temporal, comprobante);
        confirma.StatusCode.ShouldBe(HttpStatusCode.Redirect);

        var reemplazo = RotacionC3(escenario.CuadrillaId, "Sustitucion", "2026-10-21", "2026-10-24", "1");
        using var conflicto = await PostC3(escenario.Cliente, ruta, token,
            reemplazo.Select(d => d.Key == "Operacion" ? new KeyValuePair<string, string>(d.Key, "Temporal") : d));
        (await HtmlC3(conflicto)).ShouldContain("programación temporal o futura");
        using var propuesta = await PostC3(escenario.Cliente, ruta, token, reemplazo);
        var autorizacion = ExtraerComprobante(await HtmlC3(propuesta));
        using var aplicado = await PostC3(escenario.Cliente, ruta, token, reemplazo, autorizacion);
        aplicado.StatusCode.ShouldBe(HttpStatusCode.Redirect);

        var historial = WebUtility.HtmlDecode(await escenario.Cliente.GetStringAsync(
            $"/Cuadrillas/Detalle/{escenario.CuadrillaId}?seccion=historial"));
        historial.ShouldContain("Sustitución parcial");
        historial.ShouldContain("Origen desde");
        historial.ShouldContain("Retorno");
        var calendario = WebUtility.HtmlDecode(await escenario.Cliente.GetStringAsync(
            $"/Cuadrillas/Detalle/{escenario.CuadrillaId}?fecha=2026-10-19&seccion=calendario"));
        calendario.ShouldContain("Calendario efectivo");
        calendario.ShouldContain("Temporal · desde 19/10/2026");
    }

    [Fact]
    public async Task C3_traslado_revisa_retorno_revalida_cierre_y_preserva_historia()
    {
        await using var escenario = await EscenarioMvc.CrearAsync();
        await escenario.IniciarSesionAsync();
        using var scope = escenario.CrearScope();
        var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
        var servicio = scope.ServiceProvider.GetRequiredService<IServicioCuadrillas>();
        var destino = await servicio.GuardarAsync(new GuardarCuadrillaRequest
            { Codigo = "DESTINO", Nombre = "Destino prueba", PlantaId = 1 }, "prueba");
        var inicio = new DateOnly(2026, 10, 5);
        await SembrarRotacionC3(servicio, escenario.CuadrillaId, inicio, 1);
        await SembrarRotacionC3(servicio, destino, inicio, 2);
        var persona = TrabajadorDePrueba("74000143", 1);
        persona.AsignacionesTurno.Add(new AsignacionTurno { CuadrillaId = escenario.CuadrillaId, FechaInicio = inicio });
        db.Add(persona);
        await db.SaveChangesAsync();
        var ruta = $"/Cuadrillas/Programar/{escenario.CuadrillaId}";
        var token = ExtraerAntiforgery(await escenario.Cliente.GetStringAsync(ruta + "?operacion=Traslado&fecha=2026-10-12"));
        KeyValuePair<string, string>[] traslado =
        [
            new("Operacion", "Traslado"), new("Datos.CuadrillaId", Id(escenario.CuadrillaId)),
            new("Datos.Desde", "2026-10-12"), new("Datos.Hasta", "2026-10-16"), new("TrabajadorId", Id(persona.Id)),
            new("DestinoId", Id(destino)), new("Motivo", "Cobertura de otra cuadrilla")
        ];
        using var sinToken = await PostC3(escenario.Cliente, ruta, "", traslado);
        sinToken.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var revision = await PostC3(escenario.Cliente, ruta, token, traslado);
        var html = await HtmlC3(revision);
        html.ShouldContain("Retorno al origen");
        html.ShouldContain("17/10/2026");
        var comprobante = ExtraerComprobante(html);
        var periodo = new Periodo
        {
            Codigo = "C3-OCT", Nombre = "Octubre", FechaInicio = inicio, FechaFin = inicio.AddDays(21),
            Estado = EstadoPeriodo.Cerrado
        };
        db.Add(periodo);
        await db.SaveChangesAsync();
        using var bloqueado = await PostC3(escenario.Cliente, ruta, token, traslado, comprobante);
        (await HtmlC3(bloqueado)).ShouldContain("cerrado");
        (await db.TrasladosTemporalesCuadrilla.CountAsync()).ShouldBe(0);
        periodo.Estado = EstadoPeriodo.Abierto;
        await db.SaveChangesAsync();
        using var nuevaRevision = await PostC3(escenario.Cliente, ruta, token, traslado);
        using var ejecutado = await PostC3(escenario.Cliente, ruta, token, traslado, ExtraerComprobante(await HtmlC3(nuevaRevision)));
        ejecutado.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var mov = await db.TrasladosTemporalesCuadrilla.AsNoTracking().SingleAsync();
        mov.CuadrillaDestinoId.ShouldBe(destino);
        var historial = WebUtility.HtmlDecode(await escenario.Cliente.GetStringAsync(ejecutado.Headers.Location));
        historial.ShouldContain("Cobertura de otra cuadrilla");
        (await db.AsignacionesTurno.AsNoTracking().SingleAsync(a => a.Id == mov.AsignacionRetornoId))
            .CuadrillaId.ShouldBe(escenario.CuadrillaId);
    }

    private static Task SembrarRotacionC3(IServicioCuadrillas servicio, long grupo, DateOnly desde, long turno) =>
        servicio.ProgramarAsync(new ProgramarCuadrillaRequest
        {
            CuadrillaId = grupo, Desde = desde, Modalidad = ModalidadProgramacionCuadrilla.Automatica,
            Tramos = [new TramoProgramadoRequest { TurnoId = turno, Dias = 7 }]
        }, "prueba");

    private static KeyValuePair<string, string>[] RotacionC3(long id, string operacion, string desde, string hasta, string turno) =>
    [
        new("Operacion", operacion), new("Datos.CuadrillaId", Id(id)), new("Datos.Desde", desde), new("Datos.Hasta", hasta),
        new("Datos.Modalidad", "Automatica"), new("Datos.Fase", "Reiniciar"),
        new("Datos.Tramos[0].Tipo", "Trabajo"), new("Datos.Tramos[0].TurnoId", turno), new("Datos.Tramos[0].Dias", "7")
    ];

    private static Task<HttpResponseMessage> PostC3(HttpClient cliente, string ruta, string token,
        IEnumerable<KeyValuePair<string, string>> campos, string? comprobante = null)
    {
        var datos = campos.Append(new("__RequestVerificationToken", token));
        if (comprobante is not null)
        {
            datos = datos.Append(new("Comprobante", comprobante)).Append(new("Confirma", "true"));
        }
        return cliente.PostAsync(ruta, new FormUrlEncodedContent(datos));
    }

    private static async Task<string> HtmlC3(HttpResponseMessage respuesta) =>
        WebUtility.HtmlDecode(await respuesta.Content.ReadAsStringAsync());

    private static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);

}
