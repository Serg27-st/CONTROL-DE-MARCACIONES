using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ControlMarcacion.Application.Seguridad;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Justificaciones;
using ControlMarcacion.Domain.Marcaciones;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Domain.Solicitudes;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Auditoria;
using ControlMarcacion.Infrastructure.Seguridad;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Web.Tests.M06;

public sealed class M06FlujosHttpTests
{
    private static readonly DateOnly Dia = new(2026, 11, 23);
    private const string Correo = "coordinador.m06@gca.local";
    private const string AdministradorCorreo = "administrador.m06@gca.local";

    [Fact]
    public async Task M06_01_tardanza_pendiente_rechazo_aprobacion()
    {
        await using var app = new Aplicacion();
        using var admin = app.Cliente();
        var c = await app.SembrarAsync("M06-01", Dia);
        await IngresarAsync(admin, AdministradorCorreo);
        await ProgramarAsync(admin, c, c.Diu);
        await CargarAsync(admin, c, Linea(c.Pin, Dia, "07:10:00") + Linea(c.Pin, Dia, "17:21:00"));
        await RecalcularAsync(admin, c.Periodo);
        var t = (await app.TareosAsync()).Single();
        t.Estado.ShouldBe(EstadoTareo.Tardanza);
        t.MinutosTrabajados.ShouldBe(611 - 45);
        t.MinutosTardanza.ShouldBe(10);

        var primera = await CrearJustificacionAsync(admin, c, Dia, TipoJustificacion.Tardanza, null, 10);
        primera.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var idRechazada = (await app.JustificacionesAsync()).Single().Id;
        var prohibida = await PostAsync(admin, "/Justificaciones/Resolver",
            ("id", Id(idRechazada)), ("aprueba", "true"));
        prohibida.StatusCode.ShouldNotBe(HttpStatusCode.OK);
        await RecalcularAsync(admin, c.Periodo);
        t = (await app.TareosAsync()).Single();
        t.Estado.ShouldBe(EstadoTareo.Tardanza);
        t.MinutosTrabajados.ShouldBe(566);
        t.MinutosTardanza.ShouldBe(10);

        using var coordinador = app.Cliente();
        await IngresarAsync(coordinador, Correo);
        var rechazo = await PostAsync(coordinador, "/Justificaciones/Resolver",
            ("id", Id(idRechazada)), ("aprueba", "false"), ("motivo", "Sustento insuficiente"));
        rechazo.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await coordinador.GetStringAsync(rechazo.Headers.Location)).ShouldContain("rechazada");
        await RecalcularAsync(admin, c.Periodo);
        t = (await app.TareosAsync()).Single();
        t.Estado.ShouldBe(EstadoTareo.Tardanza);
        t.MinutosTardanza.ShouldBe(10);

        (await CrearJustificacionAsync(admin, c, Dia, TipoJustificacion.Tardanza, null, 10))
            .StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var segunda = (await app.JustificacionesAsync()).Single(x => x.Estado == EstadoJustificacion.Solicitada);
        var aprobacion = await PostAsync(coordinador, "/Justificaciones/Resolver",
            ("id", Id(segunda.Id)), ("aprueba", "true"));
        aprobacion.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await coordinador.GetStringAsync(aprobacion.Headers.Location)).ShouldContain("aprobada");
        await RecalcularAsync(admin, c.Periodo);
        t = (await app.TareosAsync()).Single();
        t.Estado.ShouldBe(EstadoTareo.Puntual);
        t.MinutosTardanza.ShouldBe(0);
        t.MinutosTrabajados.ShouldBe(566);
        t.JustificacionId.ShouldBe(segunda.Id);
        (await app.JustificacionesAsync()).Select(x => x.Estado)
            .Order().ShouldBe([EstadoJustificacion.Aprobada, EstadoJustificacion.Rechazada]);
        await app.ComprobarMarcasAsync(c, 2);
    }

    [Fact]
    public async Task M06_02_ausencia_remunerada_y_sin_goce()
    {
        await using var app = new Aplicacion();
        using var admin = app.Cliente();
        var c = await app.SembrarAsync("M06-02", Dia.AddDays(1));
        await IngresarAsync(admin, AdministradorCorreo);
        await ProgramarAsync(admin, c, c.Diu);
        await RecalcularAsync(admin, c.Periodo);
        (await app.TareosAsync()).All(x => x.Estado == EstadoTareo.PendienteValidacion && x.MinutosTrabajados == 0)
            .ShouldBeTrue();
        var lcg = await app.TipoAusenciaAsync("LCG");
        var lsg = await app.TipoAusenciaAsync("LSG");
        lcg.ComputaComoAsistencia.ShouldBeTrue();
        lsg.ComputaComoAsistencia.ShouldBeFalse();
        var sol1 = await CrearSolicitudAsync(admin, c, Dia, lcg.Id);
        sol1.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var id1 = (await app.SolicitudesAsync()).Single().Id;
        var sol2 = await CrearSolicitudAsync(admin, c, Dia.AddDays(1), lsg.Id);
        sol2.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var id2 = (await app.SolicitudesAsync()).Single(x => x.Id != id1).Id;
        await RecalcularAsync(admin, c.Periodo);
        (await app.TareosAsync()).All(x => x.Estado == EstadoTareo.PendienteValidacion && x.MinutosTrabajados == 0)
            .ShouldBeTrue();
        (await app.JustificacionesAsync()).Count.ShouldBe(0);

        using var coordinador = app.Cliente();
        await IngresarAsync(coordinador, Correo);
        await AprobarSolicitudAsync(coordinador, id1);
        await AprobarSolicitudAsync(coordinador, id2);
        await RecalcularAsync(admin, c.Periodo);
        var tareos = await app.TareosAsync();
        tareos.Count.ShouldBe(2);
        var pagado = tareos.Single(x => x.Fecha == Dia);
        pagado.Estado.ShouldBe(EstadoTareo.AusenciaJustificada);
        pagado.MinutosTrabajados.ShouldBe(576);
        pagado.MinutosOrdinarios.ShouldBe(576);
        pagado.EntradaReal.ShouldBeNull();
        pagado.SalidaReal.ShouldBeNull();
        var sinGoce = tareos.Single(x => x.Fecha == Dia.AddDays(1));
        sinGoce.Estado.ShouldBe(EstadoTareo.AusenciaJustificada);
        sinGoce.MinutosTrabajados.ShouldBe(0);
        sinGoce.MinutosOrdinarios.ShouldBe(0);
        (await app.MarcasAsync()).Count.ShouldBe(0);
        (await app.JustificacionesAsync()).Count(x => x.Estado == EstadoJustificacion.Aprobada).ShouldBe(2);
    }

    [Fact]
    public async Task M06_03_movilidad_autorizada_acredita_480_sin_tardanza()
    {
        await using var app = new Aplicacion();
        using var admin = app.Cliente();
        var c = await app.SembrarAsync("M06-03", Dia);
        await IngresarAsync(admin, AdministradorCorreo);
        await ProgramarAsync(admin, c, c.Diu);
        await CargarAsync(admin, c, Linea(c.Pin, Dia, "07:40:00") + Linea(c.Pin, Dia, "15:45:00"));
        await RecalcularAsync(admin, c.Periodo);
        var t = (await app.TareosAsync()).Single();
        t.Estado.ShouldBe(EstadoTareo.Tardanza);
        t.MinutosTrabajados.ShouldBe(485 - 45);
        t.MinutosTardanza.ShouldBe(40);
        (await app.TiposMovilidadAsync()).ShouldBe(0);

        var tipo = await PostAsync(admin, "/TiposAusencia/Guardar",
            ("Datos.Codigo", "MOBM06"), ("Datos.Nombre", "Movilidad empresarial M06"),
            ("Datos.Comportamiento", "5"), ("Datos.ComputaComoAsistencia", "true"),
            ("Datos.EsPorHoras", "true"), ("Datos.Activo", "true"));
        tipo.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var movilidad = await app.TipoAusenciaAsync("MOBM06");
        movilidad.Comportamiento.ShouldBe(ComportamientoAusencia.MovilidadEmpresarial);
        movilidad.EsPorHoras.ShouldBeTrue();
        var solicitud = await CrearSolicitudAsync(admin, c, Dia, movilidad.Id, "07:00", "07:40");
        solicitud.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await RecalcularAsync(admin, c.Periodo);
        t = (await app.TareosAsync()).Single();
        t.Estado.ShouldBe(EstadoTareo.Tardanza);
        t.MinutosTrabajados.ShouldBe(440);

        using var coordinador = app.Cliente();
        await IngresarAsync(coordinador, Correo);
        var id = (await app.SolicitudesAsync()).Single().Id;
        await AprobarSolicitudAsync(coordinador, id);
        await RecalcularAsync(admin, c.Periodo);
        t = (await app.TareosAsync()).Single();
        t.Estado.ShouldBe(EstadoTareo.Puntual);
        t.MinutosTardanza.ShouldBe(0);
        t.MinutosTrabajados.ShouldBe(440 + 40);
        t.MinutosOrdinarios.ShouldBe(480);
        t.EntradaReal.ShouldBe(new DateTime(2026, 11, 23, 7, 40, 0));
        t.SalidaReal.ShouldBe(new DateTime(2026, 11, 23, 15, 45, 0));
        t.Observacion.ShouldNotBeNull();
        t.Observacion.ShouldContain("MOVILIDAD EMPRESARIAL");
        await app.ComprobarMarcasAsync(c, 2);
        (await app.JustificacionesAsync()).Count(x => x.Estado == EstadoJustificacion.Aprobada).ShouldBe(1);
    }

    [Fact]
    public async Task M06_04_refrigerio_invalido_aprobacion_directa_y_recalculo()
    {
        await using var app = new Aplicacion();
        using var admin = app.Cliente();
        var c = await app.SembrarAsync("M06-04", Dia);
        await IngresarAsync(admin, AdministradorCorreo);
        await ProgramarAsync(admin, c, c.Diu);
        await CargarAsync(admin, c, Linea(c.Pin, Dia, "07:00:00") + Linea(c.Pin, Dia, "17:21:00"));
        await RecalcularAsync(admin, c.Periodo);
        (await app.TareosAsync()).Single().MinutosTrabajados.ShouldBe(576);

        using var sinSesion = app.Cliente();
        var sinPermiso = await sinSesion.PostAsync("/AjustesRefrigerio/Registrar",
            new FormUrlEncodedContent([new("TrabajadorId", Id(c.Trabajador))]));
        sinPermiso.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        sinPermiso.Headers.Location!.OriginalString.ShouldContain("Ingresar");
        var sinToken = await admin.PostAsync("/AjustesRefrigerio/Registrar",
            new FormUrlEncodedContent([new("TrabajadorId", Id(c.Trabajador))]));
        sinToken.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await app.AjustesAsync()).ShouldBeEmpty();

        var invalido = await RegistrarRefrigerioAsync(admin, c, 46, "Fuera de rango M06");
        invalido.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        WebUtility.HtmlDecode(await admin.GetStringAsync(invalido.Headers.Location))
            .ShouldContain("entre 0 y 45 minutos");
        (await app.AjustesAsync()).ShouldBeEmpty();
        (await app.AuditoriasAjusteAsync()).ShouldBe(0);
        (await app.TareosAsync()).Single().MinutosTrabajados.ShouldBe(576);

        var cero = await RegistrarRefrigerioAsync(admin, c, 0, "Refrigerio no tomado verificado");
        cero.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await RecalcularAsync(admin, c.Periodo);
        var ajuste = (await app.AjustesAsync()).Single();
        ajuste.MinutosDescuentoAutomatico.ShouldBe(45);
        ajuste.Estado.ShouldBe(EstadoAjusteRefrigerio.Aprobado);
        var t = (await app.TareosAsync()).Single();
        t.MinutosTrabajados.ShouldBe(621);
        t.MinutosOrdinarios.ShouldBe(621);
        var restaurar = await RegistrarRefrigerioAsync(admin, c, 45, "Refrigerio regular restituido");
        restaurar.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await RecalcularAsync(admin, c.Periodo);
        t = (await app.TareosAsync()).Single();
        t.MinutosTrabajados.ShouldBe(576);
        ajuste = (await app.AjustesAsync()).Single();
        ajuste.MinutosDescuentoCorregido.ShouldBe(45);
        ajuste.MinutosDescuentoAutomatico.ShouldBe(45);
        ajuste.Version.ShouldBe(1);
        ajuste.ResueltaPorUsuario.ShouldBe(AdministradorCorreo);
        (await app.AuditoriasAjusteAsync()).ShouldBeGreaterThanOrEqualTo(2);
        using var coordinador = app.Cliente();
        await IngresarAsync(coordinador, Correo);
        var versionFinal = ajuste.Version;
        var resolverAprobado = await PostAsync(coordinador, "/AjustesRefrigerio/Resolver",
            ("id", Id(ajuste.Id)), ("aprueba", "false"),
            ("motivo", "No corresponde resolver de nuevo"), ("periodoId", Id(c.Periodo)));
        resolverAprobado.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var respuestaResolver = await coordinador.GetStringAsync(resolverAprobado.Headers.Location);
        WebUtility.HtmlDecode(respuestaResolver).ShouldContain("ya está aprobado", Case.Insensitive);
        (await app.AjustesAsync()).Single().Version.ShouldBe(versionFinal);
        (await app.TareosAsync()).Single().MinutosTrabajados.ShouldBe(576);
        await app.ComprobarMarcasAsync(c, 2);
    }

    [Fact]
    public async Task M06_CAP_capacitacion_ingreso_sin_marcas_primer_dia()
    {
        await using var app = new Aplicacion();
        using var admin = app.Cliente();
        var c = await app.SembrarAsync("M06-CAP", Dia.AddDays(1));
        await IngresarAsync(admin, AdministradorCorreo);
        await ProgramarAsync(admin, c, c.Diu);
        var carga = await CargarAsync(admin, c,
            Linea(c.Pin, Dia.AddDays(1), "07:00:00") + Linea(c.Pin, Dia.AddDays(1), "17:21:00"));
        carga.FilasInsertadas.ShouldBe(2);
        await RecalcularAsync(admin, c.Periodo);
        var inicial = await app.TareosAsync();
        inicial.Count.ShouldBe(2);
        inicial.Single(x => x.Fecha == Dia).Estado.ShouldBe(EstadoTareo.Falta);
        inicial.Single(x => x.Fecha == Dia).MinutosOrdinarios.ShouldBe(0);
        inicial.Single(x => x.Fecha == Dia.AddDays(1)).MinutosOrdinarios.ShouldBe(576);

        var catalogo = await PostAsync(admin, "/TiposAusencia/Guardar",
            ("Datos.Codigo", "CAPING"), ("Datos.Nombre", "Capacitación de ingreso"),
            ("Datos.Comportamiento", "1"), ("Datos.ComputaComoAsistencia", "true"),
            ("Datos.RequiereSustento", "true"), ("Datos.EsPorHoras", "false"),
            ("Datos.Activo", "true"));
        catalogo.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var tipo = await app.TipoAusenciaAsync("CAPING");
        tipo.Comportamiento.ShouldBe(ComportamientoAusencia.JustificadaRemunerada);
        tipo.ComputaComoAsistencia.ShouldBeTrue();
        tipo.RequiereSustento.ShouldBeTrue();
        tipo.EsPorHoras.ShouldBeFalse();

        (await CrearSolicitudAsync(admin, c, Dia, tipo.Id)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var primera = (await app.SolicitudesAsync()).Single();
        primera.Estado.ShouldBe(EstadoSolicitud.Pendiente);
        await RecalcularAsync(admin, c.Periodo);
        (await app.TareosAsync()).Single(x => x.Fecha == Dia).Estado.ShouldBe(EstadoTareo.Falta);
        (await app.TareosAsync()).Single(x => x.Fecha == Dia).MinutosOrdinarios.ShouldBe(0);
        (await app.JustificacionesAsync()).Count.ShouldBe(0);

        using var coordinador = app.Cliente();
        await IngresarAsync(coordinador, Correo);
        var rechazo = await PostAsync(coordinador, "/Solicitudes/Rechazar",
            ("Id", Id(primera.Id)), ("Motivo", "Sustento inicial insuficiente"));
        rechazo.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await coordinador.GetStringAsync(rechazo.Headers.Location)).ShouldContain("Solicitud rechazada");
        await RecalcularAsync(admin, c.Periodo);
        (await app.TareosAsync()).Single(x => x.Fecha == Dia).Estado.ShouldBe(EstadoTareo.Falta);
        (await app.TareosAsync()).Single(x => x.Fecha == Dia).MinutosOrdinarios.ShouldBe(0);
        (await app.JustificacionesAsync()).Count.ShouldBe(0);

        (await CrearSolicitudAsync(admin, c, Dia, tipo.Id)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var segunda = (await app.SolicitudesAsync()).Single(x => x.Estado == EstadoSolicitud.Pendiente);
        await AprobarSolicitudAsync(coordinador, segunda.Id);
        await RecalcularAsync(admin, c.Periodo);
        var tareos = await app.TareosAsync();
        tareos.Count.ShouldBe(2);
        var lunes = tareos.Single(x => x.Fecha == Dia);
        lunes.Estado.ShouldBe(EstadoTareo.AusenciaJustificada);
        lunes.MinutosTrabajados.ShouldBe(576);
        lunes.MinutosOrdinarios.ShouldBe(576);
        lunes.EntradaReal.ShouldBeNull();
        lunes.SalidaReal.ShouldBeNull();
        var martes = tareos.Single(x => x.Fecha == Dia.AddDays(1));
        martes.Estado.ShouldBe(EstadoTareo.Puntual);
        martes.MinutosTrabajados.ShouldBe(576);
        martes.MinutosOrdinarios.ShouldBe(576);
        (lunes.MinutosOrdinarios + martes.MinutosOrdinarios).ShouldBe(1152);
        tareos.All(x => x.MinutosExtra25 == 0 && x.MinutosExtra35 == 0
            && x.MinutosTrabajados - x.MinutosOrdinarios == 0).ShouldBeTrue();
        (await app.MarcasAsync()).All(x => DateOnly.FromDateTime(x.FechaHora) == Dia.AddDays(1)).ShouldBeTrue();
        await app.ComprobarMarcasAsync(c, 2);
        var solicitudes = await app.SolicitudesAsync();
        solicitudes.Count.ShouldBe(2);
        solicitudes.Single(x => x.Id == primera.Id).Estado.ShouldBe(EstadoSolicitud.Rechazada);
        solicitudes.Single(x => x.Id == segunda.Id).Estado.ShouldBe(EstadoSolicitud.Aprobada);
        var justificacion = (await app.JustificacionesAsync()).Single();
        justificacion.Estado.ShouldBe(EstadoJustificacion.Aprobada);
        justificacion.Origen.ShouldBe(OrigenJustificacion.Solicitud);
        justificacion.SolicitudAusenciaId.ShouldBe(segunda.Id);
        justificacion.TipoAusenciaId.ShouldBe(tipo.Id);
        lunes.JustificacionId.ShouldBe(justificacion.Id);
    }

    private static Task<HttpResponseMessage> CrearJustificacionAsync(HttpClient web, Caso c,
        DateOnly dia, TipoJustificacion tipo, long? ausencia, int? minutos) =>
        PostAsync(web, "/Justificaciones/Guardar",
            ("Datos.TrabajadorId", Id(c.Trabajador)), ("Datos.Fecha", Fecha(dia)),
            ("Datos.Tipo", ((int)tipo).ToString(CultureInfo.InvariantCulture)),
            ("Datos.TipoAusenciaId", ausencia is null ? "" : Id(ausencia.Value)),
            ("Datos.MinutosJustificados", minutos?.ToString(CultureInfo.InvariantCulture) ?? ""),
            ("Datos.Motivo", "Sustento funcional M06 verificado"));

    private static Task<HttpResponseMessage> CrearSolicitudAsync(HttpClient web, Caso c,
        DateOnly dia, long tipoAusencia, string? inicio = null, string? fin = null) =>
        PostAsync(web, "/Solicitudes/Guardar",
            ("Datos.TrabajadorId", Id(c.Trabajador)), ("Datos.TipoAusenciaId", Id(tipoAusencia)),
            ("Datos.FechaInicio", Fecha(dia)), ("Datos.FechaFin", Fecha(dia)),
            ("Datos.HoraInicio", inicio ?? ""), ("Datos.HoraFin", fin ?? ""),
            ("Datos.Sustento", "Autorización operativa documentada M06"),
            ("Datos.Observacion", "Caso temporal aislado M06"));

    private static async Task AprobarSolicitudAsync(HttpClient web, long id)
    {
        var r = await PostAsync(web, "/Solicitudes/Aprobar", ("id", Id(id)));
        r.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await web.GetStringAsync(r.Headers.Location)).ShouldContain("aprobada", Case.Insensitive);
    }

    private static Task<HttpResponseMessage> RegistrarRefrigerioAsync(HttpClient web, Caso c,
        int minutos, string motivo) =>
        PostAsync(web, "/AjustesRefrigerio/Registrar",
            ("TrabajadorId", Id(c.Trabajador)), ("Fecha", Fecha(Dia)),
            ("MinutosDescuentoCorregido", minutos.ToString(CultureInfo.InvariantCulture)),
            ("Motivo", motivo), ("periodoId", Id(c.Periodo)));

    private static string Id(long x) => x.ToString(CultureInfo.InvariantCulture);
    private static string Fecha(DateOnly x) => x.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Linea(string pin, DateOnly dia, string hora) =>
        $"{pin,6}\t{Fecha(dia)} {hora}\t1\t0\t0\t0\r\n";

    private static async Task IngresarAsync(HttpClient web, string correo)
    {
        var token = Token(await web.GetStringAsync("/Cuenta/Ingresar"));
        var r = await web.PostAsync("/Cuenta/Ingresar", new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", token), new("Correo", correo),
            new("Clave", "WebMvc2026"), new("Recordarme", "false")
        ]));
        r.StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient web, string ruta,
        params (string, string)[] campos)
    {
        var token = Token(await web.GetStringAsync("/ProgramacionMasiva"));
        return await web.PostAsync(ruta, new FormUrlEncodedContent(
            new[] { new KeyValuePair<string, string>("__RequestVerificationToken", token) }
                .Concat(campos.Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2)))));
    }
    private static string Token(string html) => Extraer(html, "__RequestVerificationToken");
    private static string Extraer(string html, string nombre)
    {
        var m = Regex.Match(html, $"name=\"{nombre}\"[^>]*value=\"([^\"]+)\"");
        m.Success.ShouldBeTrue($"Falta {nombre}");
        return WebUtility.HtmlDecode(m.Groups[1].Value);
    }

    private static async Task ProgramarAsync(HttpClient web, Caso c, long turno, DateOnly? efectiva = null)
    {
        var datos = new (string, string)[]
        { ("plantaId", Id(c.Planta)), ("turnoId", Id(turno)), ("fechaEfectiva", Fecha(efectiva ?? Dia)) };
        var inicio = await PostAsync(web, "/ProgramacionMasiva/IniciarSeleccion", datos);
        inicio.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var op = Regex.Match(inicio.Headers.Location!.OriginalString, "op=([0-9a-f]{32})").Groups[1].Value;
        op.ShouldNotBeNullOrWhiteSpace();
        var comunes = new[] { ("op", op) }.Concat(datos).ToArray();
        (await PostAsync(web, "/ProgramacionMasiva/SeleccionarTodos", comunes))
            .StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var previa = await PostAsync(web, "/ProgramacionMasiva/Previsualizar", [.. comunes, ("paginaOrigen", "1")]);
        previa.StatusCode.ShouldBe(HttpStatusCode.OK);
        var hash = Extraer(await previa.Content.ReadAsStringAsync(), "hash");
        var fin = await PostAsync(web, "/ProgramacionMasiva/Confirmar", [.. comunes, ("hash", hash)]);
        fin.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fin.Content.ReadAsStringAsync()).ShouldContain("resultado", Case.Insensitive);
    }

    private static async Task<HttpResponseMessage> EnviarArchivoAsync(HttpClient web, Caso c, string contenido, bool confirmar)
    {
        var token = Token(await web.GetStringAsync("/Marcaciones"));
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(token), "__RequestVerificationToken");
        form.Add(new StringContent(Id(c.Planta)), "plantaId");
        form.Add(new StringContent(Id(c.Equipo)), "equipoId");
        if (confirmar) form.Add(new StringContent("true"), "confirmarRecarga");
        form.Add(new ByteArrayContent(Encoding.ASCII.GetBytes(contenido)), "archivo", "m05.txt");
        return await web.PostAsync("/Marcaciones/Cargar", form);
    }

    private static async Task<ImportacionMarcador> CargarAsync(HttpClient web, Caso c, string contenido, bool confirmar = false)
    {
        var r = await EnviarArchivoAsync(web, c, contenido, confirmar);
        r.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        r.Headers.Location!.OriginalString.ShouldContain("/Marcaciones/Resultado");
        var ruta = r.Headers.Location.OriginalString;
        var id = long.Parse(Regex.Match(ruta, @"(?:/|id=)(\d+)(?:\D|$)").Groups[1].Value, CultureInfo.InvariantCulture);
        (await web.GetAsync(r.Headers.Location)).StatusCode.ShouldBe(HttpStatusCode.OK);
        using var scope = c.App.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().Importaciones
            .AsNoTracking().SingleAsync(x => x.Id == id);
    }

    private static async Task RecalcularAsync(HttpClient web, long periodo)
    {
        var r = await PostAsync(web, "/Asistencia/Recalcular", ("periodoId", Id(periodo)));
        r.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await web.GetStringAsync(r.Headers.Location)).ShouldContain("recalculado");
    }

    private sealed record Caso(Aplicacion App, long Trabajador, long Planta, long Equipo, long Diu,
        long Noc, long Periodo, string Pin);

    private sealed class Aplicacion : WebApplicationFactory<Program>
    {
        private string? ruta;
        public HttpClient Cliente() => CreateClient(new WebApplicationFactoryClientOptions
        { AllowAutoRedirect = false, HandleCookies = true });

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            ruta ??= Path.Combine(Path.GetTempPath(), $"control-marcacion-m06-{Guid.NewGuid():N}.db");
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:BaseDatos"] = $"Data Source={ruta}",
                ["Seguridad:AdminCorreo"] = Correo, ["Seguridad:AdminClave"] = "WebMvc2026",
                ["Despliegue:HostingLocal"] = "false", ["Despliegue:AbrirNavegador"] = "false",
                ["Operaciones:AplicarMigracionesAlArranque"] = "true", ["Logging:LogLevel:Default"] = "Warning"
            }));
            builder.ConfigureServices(s =>
            {
                s.RemoveAll<DbContextOptions<MarcacionDbContext>>();
                s.AddDbContext<MarcacionDbContext>((p, o) => o.UseSqlite($"Data Source={ruta}")
                    .AddInterceptors(p.GetRequiredService<InterceptorAuditoria>()));
            });
        }

        public async Task<Caso> SembrarAsync(string codigo, DateOnly fin)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var planta = await db.Plantas.SingleAsync(p => p.Codigo == "025");
            var equipo = await db.EquiposMarcador.SingleAsync(e => e.Codigo == "TUMI-01");
            var diu = await db.Turnos.SingleAsync(t => t.Codigo == "DIU");
            var noc = await db.Turnos.SingleAsync(t => t.Codigo == "NOC");
            var puesto = await db.Puestos.Where(p => p.Activo && (p.EmpresaId == null || p.EmpresaId == planta.EmpresaId))
                .OrderBy(p => p.Id).FirstAsync();
            var numero = codigo switch { "M06-01" => "49000601", "M06-02" => "49000602",
                "M06-03" => "49000603", "M06-CAP" => "49000605", _ => "49000604" };
            var persona = new Trabajador
            {
                TipoDocumentoId = 1, NumeroDocumento = numero, ApellidoPaterno = "FICTICIO",
                ApellidoMaterno = "M06", Nombres = codigo, Sexo = Sexo.Masculino,
                EmpresaId = planta.EmpresaId, TipoPlanilla = TipoPlanilla.Obrero,
                PlantaId = planta.Id, PuestoId = puesto.Id, FechaIngreso = new DateOnly(2026, 1, 1)
            };
            persona.AbrirVinculo("m06-fixture");
            var periodo = new Periodo { Codigo = codigo, Nombre = codigo, FechaInicio = Dia, FechaFin = fin };
            db.AddRange(persona, periodo);
            await db.SaveChangesAsync();
            var pin = codigo switch { "M06-01" => "9601", "M06-02" => "9602",
                "M06-03" => "9603", "M06-CAP" => "9605", _ => "9604" };
            db.AsignacionesMarcador.Add(new AsignacionMarcador
            { TrabajadorId = persona.Id, EquipoId = equipo.Id, IdMarcador = pin, FechaInicio = new DateOnly(2026, 1, 1) });
            await db.SaveChangesAsync();
            var usuarios = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var admin = new ApplicationUser
            { UserName = AdministradorCorreo, Email = AdministradorCorreo, EmailConfirmed = true,
              NombreCompleto = "Administrador M06" };
            (await usuarios.CreateAsync(admin, "WebMvc2026")).Succeeded.ShouldBeTrue();
            (await usuarios.AddToRoleAsync(admin, RolesSistema.Administrador)).Succeeded.ShouldBeTrue();
            db.UsuariosPlanta.Add(new UsuarioPlanta { UsuarioId = admin.Id, PlantaId = planta.Id });
            await db.SaveChangesAsync();
            return new Caso(this, persona.Id, planta.Id, equipo.Id, diu.Id, noc.Id, periodo.Id, pin);
        }

        public async Task<long> AgregarPeriodoAsync(string codigo, DateOnly dia)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var periodo = new Periodo { Codigo = codigo, Nombre = codigo, FechaInicio = dia, FechaFin = dia };
            db.Periodos.Add(periodo);
            await db.SaveChangesAsync();
            return periodo.Id;
        }

        public async Task<List<MarcacionCruda>> MarcasAsync()
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().MarcacionesCrudas
                .AsNoTracking().OrderBy(x => x.FechaHora).ToListAsync();
        }
        public async Task<List<ImportacionMarcador>> ImportacionesAsync()
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().Importaciones
                .AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        }
        public async Task<List<TareoDiario>> TareosAsync()
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().TareosDiarios
                .AsNoTracking().OrderBy(x => x.Fecha).ToListAsync();
        }
        public async Task<List<Justificacion>> JustificacionesAsync()
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().Justificaciones
                .AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        }
        public async Task<List<SolicitudAusencia>> SolicitudesAsync()
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().SolicitudesAusencia
                .AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        }
        public async Task<TipoAusencia> TipoAusenciaAsync(string codigo)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().TiposAusencia
                .AsNoTracking().SingleAsync(x => x.Codigo == codigo);
        }
        public async Task<int> TiposMovilidadAsync()
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().TiposAusencia
                .CountAsync(x => x.Comportamiento == ComportamientoAusencia.MovilidadEmpresarial);
        }
        public async Task<List<AjusteRefrigerio>> AjustesAsync()
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().AjustesRefrigerio
                .AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        }
        public async Task<int> AuditoriasAjusteAsync()
        {
            using var scope = Services.CreateScope();
            var filas = await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().RegistrosAuditoria
                .AsNoTracking().Select(x => x.Tabla).ToListAsync();
            return filas.Count(x => x.Contains("ajuste", StringComparison.OrdinalIgnoreCase));
        }
        public async Task ComprobarAsync(Caso c, DateOnly dia, EstadoTareo estado, int minutos, long turno)
        {
            var t = (await TareosAsync()).Single(x => x.TrabajadorId == c.Trabajador && x.Fecha == dia);
            t.Estado.ShouldBe(estado);
            t.TurnoId.ShouldBe(turno);
            t.MinutosTrabajados.ShouldBe(minutos);
            t.MinutosOrdinarios.ShouldBe(minutos);
            if (minutos == 0) (t.EntradaReal is null || t.SalidaReal is null).ShouldBeTrue();
        }
        public async Task ComprobarMarcasAsync(Caso c, int total)
        {
            var marcas = await MarcasAsync();
            marcas.Count.ShouldBe(total);
            marcas.All(x => x.EquipoId == c.Equipo && x.IdMarcador == c.Pin).ShouldBeTrue();
            marcas.Select(x => (x.EquipoId, x.IdMarcador, x.FechaHora)).Distinct().Count().ShouldBe(total);
            var cargas = await ImportacionesAsync();
            marcas.All(x => cargas.Any(i => i.Id == x.ImportacionId && !i.Anulada)).ShouldBeTrue();
        }
        public async Task<int> RegularizacionesAsync()
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().Justificaciones.CountAsync();
        }
        public async Task<long> RegularizacionIdAsync()
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().Justificaciones
                .Select(x => x.Id).SingleAsync();
        }
        public async Task ComprobarRegularizacionAsync(Caso c)
        {
            using var scope = Services.CreateScope();
            var j = await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().Justificaciones
                .AsNoTracking().SingleAsync();
            j.TrabajadorId.ShouldBe(c.Trabajador);
            j.Fecha.ShouldBe(Dia);
            j.EntradaRegularizada.ShouldBe(new DateTime(2026, 11, 23, 7, 0, 0));
            j.SalidaRegularizada.ShouldBeNull();
            j.Tipo.ShouldBe(TipoJustificacion.MarcacionRegularizada);
            j.Estado.ShouldBe(EstadoJustificacion.Aprobada);
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            SqliteConnection.ClearAllPools();
            if (ruta is null) return;
            foreach (var file in new[] { ruta, $"{ruta}-wal", $"{ruta}-shm" })
                if (File.Exists(file)) File.Delete(file);
        }
    }
}
