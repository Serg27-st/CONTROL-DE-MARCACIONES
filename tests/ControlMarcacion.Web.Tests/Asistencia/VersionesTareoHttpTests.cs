using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using ClosedXML.Excel;
using ControlMarcacion.Application.Seguridad;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Marcaciones;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Auditoria;
using ControlMarcacion.Infrastructure.Seguridad;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Web.Tests.Asistencia;

/// <summary>
/// F5-B5: consulta, comparación y descarga de versiones finales desde la Web, de punta a punta sobre una base SQLite
/// temporal con el esquema migrado (con los triggers de inmutabilidad). Nunca la base canónica ni ProgramData.
/// </summary>
public sealed partial class VersionesTareoHttpTests
{
    private const string UsuarioId = "admin-versiones-b5";
    private const long Periodo = 9902;
    private const long PlantaPropia = 1;
    private const long PlantaAjena = 2;

    private static async Task<string> Html(HttpResponseMessage respuesta) =>
        WebUtility.HtmlDecode(await respuesta.Content.ReadAsStringAsync());

    // ───────────── lista ─────────────

    [Fact]
    public async Task La_lista_muestra_numero_fecha_usuario_motivo_y_la_ultima_validada_sin_estado_de_entrega()
    {
        await using var app = new AplicacionWeb();
        using var cliente = app.Cliente();
        var ids = await app.SembrarAsync();

        var respuesta = await cliente.GetAsync($"/Asistencia/Versiones?periodoId={Periodo}&plantaId={PlantaPropia}");
        var html = await Html(respuesta);

        respuesta.StatusCode.ShouldBe(HttpStatusCode.OK);
        html.ShouldContain("PRIMERA-P1");
        html.ShouldContain("SEGUNDA-P1");
        html.ShouldContain("TERCERA-P1");
        html.ShouldContain("coordinador.b5");
        html.ShouldContain("v3");
        html.ShouldContain("Última validada");
        // La entrega a Planillas no se gestiona aquí (B6 descartado): ni «Entregada» ni «No entregada» en la pantalla.
        html.Contains("ntregada", StringComparison.Ordinal).ShouldBeFalse("la pantalla no muestra estado de entrega");
        html.ShouldContain($"versionId={ids.P1V1}");
        html.ShouldNotContain("SECRETO-P2");
    }

    [Fact]
    public async Task La_planta_ajena_no_se_consulta_y_no_revela_sus_versiones()
    {
        await using var app = new AplicacionWeb();
        using var cliente = app.Cliente();
        await app.SembrarAsync();

        var respuesta = await cliente.GetAsync($"/Asistencia/Versiones?periodoId={Periodo}&plantaId={PlantaAjena}");
        var html = await Html(respuesta);

        respuesta.StatusCode.ShouldBe(HttpStatusCode.OK);
        html.ShouldContain("No tiene acceso");
        html.ShouldNotContain("SECRETO-P2");
        html.ShouldNotContain("DescargarVersion");
    }

    [Fact]
    public async Task La_pantalla_de_tareo_enlaza_a_las_versiones_del_periodo()
    {
        await using var app = new AplicacionWeb();
        using var cliente = app.Cliente();
        await app.SembrarAsync();

        var respuesta = await cliente.GetAsync($"/Asistencia?periodoId={Periodo}");
        var html = await Html(respuesta);

        respuesta.StatusCode.ShouldBe(HttpStatusCode.OK);
        html.ShouldContain($"/Asistencia/Versiones?periodoId={Periodo}");
        html.ShouldContain("Generar Excel final");
    }

    // ───────────── comparación ─────────────

    [Fact]
    public async Task Compara_dos_versiones_y_muestra_las_diferencias_en_minutos_u_horas()
    {
        await using var app = new AplicacionWeb();
        using var cliente = app.Cliente();
        var ids = await app.SembrarAsync();

        var minutos = await Html(await cliente.GetAsync(
            $"/Asistencia/Versiones?periodoId={Periodo}&plantaId={PlantaPropia}&anterior={ids.P1V1}&nueva={ids.P1V2}&unidad=0"));

        minutos.ShouldContain("Minutos trabajados");
        minutos.ShouldContain("Estado del día");
        minutos.ShouldContain("Falta");
        minutos.ShouldContain("Puntual");
        minutos.ShouldContain("+720 min");
        minutos.ShouldContain("ACOSTA");
        minutos.ShouldContain("Detalle por trabajador, fecha y concepto");
        minutos.ShouldContain("Días en estado Falta");
        minutos.ShouldNotContain("SECRETO-P2");

        var horas = await Html(await cliente.GetAsync(
            $"/Asistencia/Versiones?periodoId={Periodo}&plantaId={PlantaPropia}&anterior={ids.P1V2}&nueva={ids.P1V1}&unidad=1"));

        // Pedidas al revés, la de número menor sigue siendo la anterior.
        horas.ShouldContain("v1 → v2");
        horas.ShouldContain("+12");
        horas.ShouldContain(" h");
    }

    [Fact]
    public async Task Comparar_versiones_que_dicen_lo_mismo_lo_declara_sin_listar_diferencias()
    {
        await using var app = new AplicacionWeb();
        using var cliente = app.Cliente();
        var ids = await app.SembrarAsync();

        var html = await Html(await cliente.GetAsync(
            $"/Asistencia/Versiones?periodoId={Periodo}&plantaId={PlantaPropia}&anterior={ids.P1V2}&nueva={ids.P1V3}"));

        html.ShouldContain("exactamente lo mismo");
        html.ShouldNotContain("Detalle por trabajador, fecha y concepto");
    }

    [Fact]
    public async Task No_compara_versiones_de_distinta_planta_ni_mezcladas_con_la_planta_elegida()
    {
        await using var app = new AplicacionWeb();
        using var cliente = app.Cliente();
        var ids = await app.SembrarAsync();

        var mezcla = await Html(await cliente.GetAsync(
            $"/Asistencia/Versiones?periodoId={Periodo}&plantaId={PlantaPropia}&anterior={ids.P1V1}&nueva={ids.P2V1}"));
        mezcla.ShouldNotContain("SECRETO-P2");
        mezcla.ShouldNotContain("Detalle por trabajador, fecha y concepto");
        mezcla.ShouldContain("No tiene acceso");

        // Comparar versiones de la otra planta eligiéndola a ella tampoco se puede.
        var ajena = await Html(await cliente.GetAsync(
            $"/Asistencia/Versiones?periodoId={Periodo}&plantaId={PlantaAjena}&anterior={ids.P2V1}&nueva={ids.P2V1}"));
        ajena.ShouldNotContain("SECRETO-P2");
    }

    // ───────────── descarga ─────────────

    [Fact]
    public async Task Descarga_el_excel_de_cualquier_version_propia_verificando_su_integridad()
    {
        await using var app = new AplicacionWeb();
        using var cliente = app.Cliente();
        var ids = await app.SembrarAsync();

        foreach (var (id, numero) in new[] { (ids.P1V1, 1), (ids.P1V2, 2), (ids.P1V3, 3) })
        {
            var respuesta = await cliente.GetAsync($"/Asistencia/DescargarVersion?versionId={id}");

            respuesta.StatusCode.ShouldBe(HttpStatusCode.OK);
            respuesta.Content.Headers.ContentType!.MediaType
                .ShouldBe("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            (respuesta.Content.Headers.ContentDisposition!.FileNameStar ?? respuesta.Content.Headers.ContentDisposition.FileName).ShouldBe($"tareo_{NombreHojaDe("PLANTA DETERGENTES LURÍN")}_B5-JUL_v{numero}.xlsx");

            using var libro = new XLWorkbook(await respuesta.Content.ReadAsStreamAsync());
            libro.Worksheets.Select(h => h.Name).ToArray()
                .ShouldBe(["Tareo", "Descanso Medico", "Vacaciones-Licencias", "Trazabilidad"]);
            libro.Worksheets.First().Cell("C7").GetString().ShouldContain(numero == 3 ? "ACOSTA CORREGIDO" : "ACOSTA");
        }
    }

    private static string NombreHojaDe(string planta) =>
        planta.Replace("PLANTA ", string.Empty, StringComparison.Ordinal).Replace(' ', '_');

    [Fact]
    public async Task No_descarga_versiones_de_otra_planta_ni_inexistentes()
    {
        await using var app = new AplicacionWeb();
        using var cliente = app.Cliente();
        var ids = await app.SembrarAsync();

        var ajena = await cliente.GetAsync($"/Asistencia/DescargarVersion?versionId={ids.P2V1}&periodoId={Periodo}&plantaId={PlantaAjena}");
        ajena.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        ajena.Content.Headers.ContentType?.MediaType.ShouldNotBe("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");

        var inexistente = await cliente.GetAsync("/Asistencia/DescargarVersion?versionId=987654");
        inexistente.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Una_version_con_integridad_invalida_no_se_descarga_ni_se_compara()
    {
        await using var app = new AplicacionWeb();
        using var cliente = app.Cliente();
        var ids = await app.SembrarAsync();

        await app.AlterarVersionAsync(ids.P1V1);

        var descarga = await cliente.GetAsync($"/Asistencia/DescargarVersion?versionId={ids.P1V1}&periodoId={Periodo}&plantaId={PlantaPropia}");
        descarga.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        descarga.Content.Headers.ContentType?.MediaType.ShouldNotBe("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");

        var comparacion = await Html(await cliente.GetAsync(
            $"/Asistencia/Versiones?periodoId={Periodo}&plantaId={PlantaPropia}&anterior={ids.P1V1}&nueva={ids.P1V2}"));
        comparacion.ShouldContain("integridad");
        comparacion.ShouldNotContain("Detalle por trabajador, fecha y concepto");

        // Las otras versiones siguen bien.
        (await cliente.GetAsync($"/Asistencia/DescargarVersion?versionId={ids.P1V2}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ───────────── roles y solo lectura ─────────────

    [Fact]
    public async Task Gerencia_no_accede_a_las_versiones()
    {
        await using var app = new AplicacionWeb(RolesSistema.Gerencia);
        using var cliente = app.Cliente();
        var ids = await app.SembrarAsync();

        (await cliente.GetAsync($"/Asistencia/Versiones?periodoId={Periodo}&plantaId={PlantaPropia}"))
            .StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await cliente.GetAsync($"/Asistencia/DescargarVersion?versionId={ids.P1V1}"))
            .StatusCode.ShouldNotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Consultar_comparar_y_descargar_no_escriben_en_la_base()
    {
        await using var app = new AplicacionWeb();
        using var cliente = app.Cliente();
        var ids = await app.SembrarAsync();
        var antes = await app.HuellaDeTablasAsync();

        await cliente.GetAsync($"/Asistencia/Versiones?periodoId={Periodo}&plantaId={PlantaPropia}");
        await cliente.GetAsync($"/Asistencia/Versiones?periodoId={Periodo}&plantaId={PlantaPropia}&anterior={ids.P1V1}&nueva={ids.P1V2}");
        await cliente.GetAsync($"/Asistencia/DescargarVersion?versionId={ids.P1V1}");
        await cliente.GetAsync($"/Asistencia/DescargarVersion?versionId={ids.P2V1}");

        (await app.HuellaDeTablasAsync()).ShouldBe(antes);
    }

    // ───────────── F5-C1: «Generar Excel final» ─────────────

    private static readonly System.Text.RegularExpressions.Regex TokenAntifalsificacion = new(
        "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"",
        System.Text.RegularExpressions.RegexOptions.Compiled,
        TimeSpan.FromSeconds(5));

    private static async Task<string> TokenAsync(HttpClient cliente, long periodo, long planta)
    {
        var html = await (await cliente.GetAsync($"/Asistencia/Versiones?periodoId={periodo}&plantaId={planta}"))
            .Content.ReadAsStringAsync();
        var coincidencia = TokenAntifalsificacion.Match(html);
        coincidencia.Success.ShouldBeTrue("la pantalla debe traer el formulario con su token antifalsificación");
        return coincidencia.Groups[1].Value;
    }

    private static async Task<HttpResponseMessage> GenerarAsync(
        HttpClient cliente,
        long periodo,
        long planta,
        string? motivo = null,
        string? token = null)
    {
        var campos = new Dictionary<string, string>
        {
            ["periodoId"] = periodo.ToString(CultureInfo.InvariantCulture),
            ["plantaId"] = planta.ToString(CultureInfo.InvariantCulture),
            ["motivo"] = motivo ?? string.Empty,
            ["__RequestVerificationToken"] = token ?? await TokenAsync(cliente, periodo, planta)
        };

        return await cliente.PostAsync("/Asistencia/GenerarExcelFinal", new FormUrlEncodedContent(campos));
    }

    private static async Task<string> SeguirAsync(HttpClient cliente, HttpResponseMessage redireccion)
    {
        redireccion.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return await Html(await cliente.GetAsync(redireccion.Headers.Location));
    }

    [Fact]
    public async Task Generar_exige_token_antifalsificacion_y_no_escribe_sin_el()
    {
        await using var app = new AplicacionWeb();
        using var cliente = app.Cliente();
        var real = await app.SembrarTareoRealAsync();
        var antes = await app.HuellaDeTablasAsync();

        var sinToken = await cliente.PostAsync(
            "/Asistencia/GenerarExcelFinal",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["periodoId"] = real.Periodo.ToString(CultureInfo.InvariantCulture),
                ["plantaId"] = PlantaPropia.ToString(CultureInfo.InvariantCulture)
            }));

        sinToken.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Por GET la acción ni existe.
        (await cliente.GetAsync($"/Asistencia/GenerarExcelFinal?periodoId={real.Periodo}&plantaId={PlantaPropia}"))
            .StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await app.HuellaDeTablasAsync()).ShouldBe(antes);
    }

    [Fact]
    public async Task Generar_crea_la_v1_muestra_periodo_planta_version_y_advertencias_y_permite_descargar_el_excel()
    {
        await using var app = new AplicacionWeb();
        using var cliente = app.Cliente();
        var real = await app.SembrarTareoRealAsync();
        var tareoAntes = await app.HuellaDeTareoAsync();

        var respuesta = await GenerarAsync(cliente, real.Periodo, PlantaPropia);
        var html = await SeguirAsync(cliente, respuesta);

        html.ShouldContain("Se generó la versión v1 del tareo final");
        html.ShouldContain("Periodo C1-NOV");
        html.ShouldContain("PLANTA DETERGENTES LURÍN");
        html.ShouldContain("Descargar Excel v1");

        // Las marcaciones de unos días y la falta de archivo en los demás quedan advertidas, no ocultas ni bloqueantes.
        html.ShouldContain("Advertencias");
        html.ShouldContain("Un día pendiente no es una falta confirmada");
        html.ShouldContain("sin ninguna marcación");
        html.Contains("ntregada", StringComparison.Ordinal).ShouldBeFalse("la pantalla no muestra estado de entrega");

        // «Sin autorizar» no se lee como «sin incidencias»: la etiqueta lo aclara y ya no dice «Ninguno».
        html.ShouldContain("Autorización de pendientes");
        html.ShouldContain("Sin autorizar");
        html.ShouldContain("No significa que no haya incidencias");
        html.Contains(">Ninguno<", StringComparison.Ordinal).ShouldBeFalse();

        var ids = await app.VersionesAsync(real.Periodo, PlantaPropia);
        ids.Count.ShouldBe(1);

        var descarga = await cliente.GetAsync($"/Asistencia/DescargarVersion?versionId={ids[0]}&periodoId={real.Periodo}&plantaId={PlantaPropia}");
        descarga.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var libro = new XLWorkbook(await descarga.Content.ReadAsStreamAsync());
        libro.Worksheets.Select(h => h.Name).ToArray()
            .ShouldBe(["Tareo", "Descanso Medico", "Vacaciones-Licencias", "Trazabilidad"]);
        var traza = libro.Worksheet("Trazabilidad");
        traza.CellsUsed().Select(c => c.GetString()).ShouldContain("Situación de los días al validar");
        traza.CellsUsed().Select(c => c.GetString()).ShouldContain("Días con pendientes autorizados");

        // El tareo de trabajo no se tocó.
        (await app.HuellaDeTareoAsync()).ShouldBe(tareoAntes);
    }

    [Fact]
    public async Task Generar_de_nuevo_sin_cambios_reutiliza_la_version_y_no_duplica()
    {
        await using var app = new AplicacionWeb();
        using var cliente = app.Cliente();
        var real = await app.SembrarTareoRealAsync();

        await SeguirAsync(cliente, await GenerarAsync(cliente, real.Periodo, PlantaPropia));
        var html = await SeguirAsync(cliente, await GenerarAsync(cliente, real.Periodo, PlantaPropia, "otra vez"));

        html.ShouldContain("El tareo no cambió desde la versión v1");
        html.ShouldContain("se reutiliza");
        (await app.VersionesAsync(real.Periodo, PlantaPropia)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Tras_corregir_y_recalcular_genera_la_v2_y_la_descarga_de_la_v1_sigue_siendo_la_v1()
    {
        await using var app = new AplicacionWeb();
        using var cliente = app.Cliente();
        var real = await app.SembrarTareoRealAsync();

        await SeguirAsync(cliente, await GenerarAsync(cliente, real.Periodo, PlantaPropia));
        var v1 = (await app.VersionesAsync(real.Periodo, PlantaPropia)).Single();

        // Con una versión previa el motivo es obligatorio: dice qué cambió.
        var sinMotivo = await SeguirAsync(cliente, await GenerarAsync(cliente, real.Periodo, PlantaPropia));
        sinMotivo.ShouldContain("Indique qué cambió");

        // Corrección: el trabajador sin marcas sí tenía su jornada. Se recalcula y entonces nace la v2.
        await app.CorregirYRecalcularAsync(real);
        var html = await SeguirAsync(cliente, await GenerarAsync(cliente, real.Periodo, PlantaPropia, "Se cargó la jornada del 6/11"));
        html.ShouldContain("Se generó la versión v2 del tareo final");

        var todas = await app.VersionesAsync(real.Periodo, PlantaPropia);
        todas.Count.ShouldBe(2);

        var descargaV1 = await cliente.GetAsync($"/Asistencia/DescargarVersion?versionId={v1}&periodoId={real.Periodo}&plantaId={PlantaPropia}");
        descargaV1.StatusCode.ShouldBe(HttpStatusCode.OK);
        (descargaV1.Content.Headers.ContentDisposition!.FileNameStar ?? descargaV1.Content.Headers.ContentDisposition.FileName)
            .ShouldEndWith("_v1.xlsx");
        using var libro = new XLWorkbook(await descargaV1.Content.ReadAsStreamAsync());
        var celdas = libro.Worksheet("Trazabilidad").CellsUsed().Select(c => c.GetString()).ToList();
        celdas.ShouldContain("Primera versión final del periodo");
        celdas.ShouldNotContain("Se cargó la jornada del 6/11");
    }

    [Fact]
    public async Task Generar_con_el_tareo_desactualizado_se_rechaza_pidiendo_recalcular_y_no_se_guarda_nada()
    {
        await using var app = new AplicacionWeb();
        using var cliente = app.Cliente();
        var real = await app.SembrarTareoRealAsync();

        await app.AgregarMarcaSinRecalcularAsync(real);
        var antes = await app.HuellaDeTablasAsync();

        var html = await SeguirAsync(cliente, await GenerarAsync(cliente, real.Periodo, PlantaPropia));

        html.ShouldContain("no está al día");
        html.ShouldNotContain("Se generó la versión");
        (await app.HuellaDeTablasAsync()).ShouldBe(antes);
        (await app.VersionesAsync(real.Periodo, PlantaPropia)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Generar_para_la_planta_ajena_se_deniega_y_no_se_guarda_nada()
    {
        await using var app = new AplicacionWeb();
        using var cliente = app.Cliente();
        var real = await app.SembrarTareoRealAsync();
        var token = await TokenAsync(cliente, real.Periodo, PlantaPropia);
        var antes = await app.HuellaDeTablasAsync();

        var html = await SeguirAsync(cliente, await GenerarAsync(cliente, real.Periodo, PlantaAjena, token: token));

        html.ShouldContain("No tiene acceso");
        html.ShouldNotContain("Se generó la versión");
        (await app.HuellaDeTablasAsync()).ShouldBe(antes);
        (await app.VersionesAsync(real.Periodo, PlantaAjena)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Gerencia_no_puede_generar_el_excel_final()
    {
        await using var app = new AplicacionWeb(RolesSistema.Gerencia);
        using var cliente = app.Cliente();
        var real = await app.SembrarTareoRealAsync();

        var respuesta = await cliente.PostAsync(
            "/Asistencia/GenerarExcelFinal",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["periodoId"] = real.Periodo.ToString(CultureInfo.InvariantCulture),
                ["plantaId"] = PlantaPropia.ToString(CultureInfo.InvariantCulture)
            }));

        respuesta.StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await app.VersionesAsync(real.Periodo, PlantaPropia)).ShouldBeEmpty();
    }

    // ───────────── aplicación de prueba ─────────────

    private sealed record Ids(long P1V1, long P1V2, long P1V3, long P2V1);

    private sealed record TareoReal(long Periodo, long Equipo, long Marca, long SinMarcas);

    private sealed partial class AplicacionWeb(string rol = RolesSistema.Administrador) : WebApplicationFactory<Program>
    {
        private string? _ruta;

        public HttpClient Cliente() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            _ruta ??= Path.Combine(Path.GetTempPath(), $"control-marcacion-versiones-b5-{Guid.NewGuid():N}.db");

            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuracion) =>
            {
                configuracion.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:BaseDatos"] = $"Data Source={_ruta}",
                    ["Seguridad:AdminCorreo"] = "bootstrap.b5@prueba.local",
                    ["Seguridad:AdminClave"] = "Bootstrap2026",
                    ["Despliegue:HostingLocal"] = "false",
                    ["Despliegue:AbrirNavegador"] = "false",
                    ["Operaciones:AplicarMigracionesAlArranque"] = "true",
                    ["Urls"] = "http://127.0.0.1:0",
                    ["Logging:LogLevel:Default"] = "Warning"
                });
            });
            builder.ConfigureServices(servicios =>
            {
                servicios.RemoveAll<DbContextOptions<MarcacionDbContext>>();
                servicios.AddDbContext<MarcacionDbContext>((proveedor, opciones) =>
                    opciones
                        .UseSqlite($"Data Source={_ruta}")
                        .AddInterceptors(proveedor.GetRequiredService<InterceptorAuditoria>()));
            });
            builder.ConfigureTestServices(servicios =>
            {
                servicios.AddSingleton(new RolDePrueba(rol));
                servicios.AddAuthentication(opciones =>
                    {
                        opciones.DefaultAuthenticateScheme = AutenticacionPruebaHandler.Esquema;
                        opciones.DefaultChallengeScheme = AutenticacionPruebaHandler.Esquema;
                        opciones.DefaultForbidScheme = AutenticacionPruebaHandler.Esquema;
                    })
                    .AddScheme<AuthenticationSchemeOptions, AutenticacionPruebaHandler>(AutenticacionPruebaHandler.Esquema, _ => { });
            });
        }

        public async Task<Ids> SembrarAsync()
        {
            using var scope = Services.CreateScope();
            var c = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();

            c.Users.Add(new ApplicationUser
            {
                Id = UsuarioId, UserName = "admin.b5@prueba.local", NormalizedUserName = "ADMIN.B5@PRUEBA.LOCAL",
                Email = "admin.b5@prueba.local", NormalizedEmail = "ADMIN.B5@PRUEBA.LOCAL",
                NombreCompleto = "ADMIN VERSIONES", Activo = true
            });
            c.UsuariosPlanta.Add(new UsuarioPlanta { UsuarioId = UsuarioId, PlantaId = PlantaPropia });
            c.Periodos.Add(new Periodo
            {
                Id = Periodo, Codigo = "B5-JUL", Nombre = "Versiones julio 2026",
                FechaInicio = new DateOnly(2026, 7, 1), FechaFin = new DateOnly(2026, 7, 31)
            });

            var acosta = NuevoTrabajador(PlantaPropia, "90000001", "ACOSTA");
            var ajeno = NuevoTrabajador(PlantaAjena, "90000002", "AJENO");
            c.Trabajadores.AddRange(acosta, ajeno);
            await c.SaveChangesAsync();

            // v1: el 2 de julio fue falta. v2: se cargó la jornada. v3: mismo resultado, nombre corregido en el padrón.
            var v1 = Version(PlantaPropia, "PLANTA DETERGENTES LURÍN", 1, "PRIMERA-P1", acosta, "ACOSTA, ANA", falta: true);
            var v2 = Version(PlantaPropia, "PLANTA DETERGENTES LURÍN", 2, "SEGUNDA-P1", acosta, "ACOSTA, ANA", falta: false);
            var v3 = Version(PlantaPropia, "PLANTA DETERGENTES LURÍN", 3, "TERCERA-P1", acosta, "ACOSTA CORREGIDO, ANA", falta: false);
            var p2 = Version(PlantaAjena, "PLANTA INTRACAN/FEM", 1, "SECRETO-P2", ajeno, "AJENO, ALEX", falta: false);
            c.VersionesTareo.AddRange(v1, v2, v3, p2);
            await c.SaveChangesAsync();

            return new Ids(v1.Id, v2.Id, v3.Id, p2.Id);
        }

        public async Task AlterarVersionAsync(long versionId)
        {
            using var scope = Services.CreateScope();
            var c = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();

            // Con los triggers de inmutabilidad puestos ningún UPDATE llega a la tabla: se quitan solo para simular
            // una alteración fuera del sistema.
            var triggers = new List<string>();
            var conexion = c.Database.GetDbConnection();
            await conexion.OpenAsync();
            await using (var lectura = conexion.CreateCommand())
            {
                lectura.CommandText = "SELECT name FROM sqlite_master WHERE type = 'trigger' AND tbl_name LIKE 'version_tareo%'";
                await using var lector = await lectura.ExecuteReaderAsync();
                while (await lector.ReadAsync())
                {
                    triggers.Add(lector.GetString(0));
                }
            }

            triggers.ShouldNotBeEmpty("el esquema migrado debe traer los triggers de inmutabilidad");

            foreach (var trigger in triggers)
            {
                await using var quitar = conexion.CreateCommand();
                quitar.CommandText = $"DROP TRIGGER \"{trigger}\"";
                await quitar.ExecuteNonQueryAsync();
            }

            await using var alterar = conexion.CreateCommand();
            alterar.CommandText =
                $"UPDATE version_tareo_dia SET minutos_trabajados = minutos_trabajados + 17 WHERE version_tareo_id = {versionId.ToString(CultureInfo.InvariantCulture)}";
            (await alterar.ExecuteNonQueryAsync()).ShouldBeGreaterThan(0);
        }

        // ───────────── F5-C1: tareo real calculado por el motor ─────────────

        public const long PeriodoReal = 9903;

        public async Task<TareoReal> SembrarTareoRealAsync()
        {
            using var scope = Services.CreateScope();
            var c = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();

            c.Users.Add(new ApplicationUser
            {
                Id = UsuarioId, UserName = "admin.b5@prueba.local", NormalizedUserName = "ADMIN.B5@PRUEBA.LOCAL",
                Email = "admin.b5@prueba.local", NormalizedEmail = "ADMIN.B5@PRUEBA.LOCAL",
                NombreCompleto = "ADMIN VERSIONES", Activo = true
            });
            c.UsuariosPlanta.Add(new UsuarioPlanta { UsuarioId = UsuarioId, PlantaId = PlantaPropia });
            c.Periodos.Add(new Periodo
            {
                Id = PeriodoReal, Codigo = "C1-NOV", Nombre = "Tareo final noviembre 2026",
                FechaInicio = new DateOnly(2026, 11, 1), FechaFin = new DateOnly(2026, 11, 30)
            });

            var diu = c.Turnos.First(t => t.Codigo == "DIU").Id;
            var equipo = new EquipoMarcador { Codigo = "C1-A", Nombre = "Equipo C1", PlantaId = PlantaPropia, Activo = true };
            c.EquiposMarcador.Add(equipo);
            await c.SaveChangesAsync();

            var marca = NuevoTrabajadorConTurno(PlantaPropia, "91000001", "MARCA", diu);
            var sinMarcas = NuevoTrabajadorConTurno(PlantaPropia, "91000002", "SINMARCAS", diu);
            c.Trabajadores.AddRange(marca, sinMarcas);
            await c.SaveChangesAsync();

            c.AsignacionesMarcador.AddRange(
                new AsignacionMarcador { TrabajadorId = marca.Id, EquipoId = equipo.Id, IdMarcador = "801", FechaInicio = new DateOnly(2020, 1, 1) },
                new AsignacionMarcador { TrabajadorId = sinMarcas.Id, EquipoId = equipo.Id, IdMarcador = "802", FechaInicio = new DateOnly(2020, 1, 1) });
            await c.SaveChangesAsync();

            var real = new TareoReal(PeriodoReal, equipo.Id, marca.Id, sinMarcas.Id);
            await AgregarMarcasAsync(c, real, "801", H(4, 7, 0), H(4, 19, 0), H(9, 7, 0), H(9, 17, 30));
            await RecalcularAsync(scope);
            return real;
        }

        private static DateTime H(int dia, int hora, int minuto) => new(2026, 11, dia, hora, minuto, 0);

        private static Trabajador NuevoTrabajadorConTurno(long planta, string documento, string apellido, long turno)
        {
            var t = new Trabajador
            {
                TipoDocumentoId = 1, NumeroDocumento = documento, ApellidoPaterno = apellido, ApellidoMaterno = "C1",
                Nombres = "PRUEBA", Sexo = Sexo.Masculino, EmpresaId = 2, PlantaId = planta,
                TipoPlanilla = TipoPlanilla.Obrero, PuestoId = 1, FechaIngreso = new DateOnly(2020, 1, 1)
            };
            t.AsignacionesTurno.Add(new AsignacionTurno { TurnoId = turno, FechaInicio = new DateOnly(2026, 7, 1) });
            t.AbrirVinculo("test");
            return t;
        }

        private static async Task AgregarMarcasAsync(MarcacionDbContext c, TareoReal real, string numero, params DateTime[] momentos)
        {
            var carga = new ImportacionMarcador
            {
                NombreArchivo = "c1.txt", EquipoId = real.Equipo,
                HashContenido = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
                FechaCarga = DateTime.Now, CargadoPorUsuario = "test",
                FilasLeidas = momentos.Length, FilasInsertadas = momentos.Length
            };
            c.Importaciones.Add(carga);
            await c.SaveChangesAsync();

            foreach (var momento in momentos)
            {
                c.MarcacionesCrudas.Add(new MarcacionCruda
                {
                    EquipoId = real.Equipo, IdMarcador = numero, FechaHora = momento, ImportacionId = carga.Id
                });
            }

            await c.SaveChangesAsync();
        }

        private static async Task RecalcularAsync(IServiceScope scope) =>
            await scope.ServiceProvider.GetRequiredService<ControlMarcacion.Application.Asistencia.IServicioCalculoTareo>()
                .RecalcularPeriodoAsync(PeriodoReal, "test", CancellationToken.None);

        /// <summary>Una marcación más, sin recalcular: deja el tareo de trabajo desactualizado.</summary>
        public async Task AgregarMarcaSinRecalcularAsync(TareoReal real)
        {
            using var scope = Services.CreateScope();
            var c = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            await Task.Delay(50);
            await AgregarMarcasAsync(c, real, "801", H(10, 7, 0), H(10, 19, 0));
        }

        /// <summary>La corrección: el trabajador sin marcas sí tenía su jornada. Se recalcula el periodo.</summary>
        public async Task CorregirYRecalcularAsync(TareoReal real)
        {
            using var scope = Services.CreateScope();
            var c = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            await Task.Delay(50);
            await AgregarMarcasAsync(c, real, "802", H(6, 7, 0), H(6, 19, 0));
            await RecalcularAsync(scope);
        }

        public async Task<List<long>> VersionesAsync(long periodo, long planta)
        {
            using var scope = Services.CreateScope();
            var c = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            return await c.VersionesTareo.AsNoTracking()
                .Where(v => v.PeriodoId == periodo && v.PlantaId == planta)
                .OrderBy(v => v.Numero).Select(v => v.Id).ToListAsync();
        }

        /// <summary>Todo el contenido del tareo de trabajo, para comprobar que generar no lo toca.</summary>
        public async Task<string> HuellaDeTareoAsync()
        {
            using var scope = Services.CreateScope();
            var c = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var filas = await c.TareosDiarios.AsNoTracking().OrderBy(t => t.Id)
                .Select(t => new
                {
                    t.Id, t.TrabajadorId, t.Fecha, t.Estado, t.CalculadoEn, t.MinutosTrabajados, t.MinutosOrdinarios,
                    t.MinutosExtra25, t.MinutosExtra35, t.MinutosTardanza, t.RequiereValidacion, t.Observacion
                }).ToListAsync();
            filas.ShouldNotBeEmpty();
            return string.Join("\n", filas.Select(f => f.ToString()));
        }

        public async Task<string> HuellaDeTablasAsync()
        {
            using var scope = Services.CreateScope();
            var c = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var conexion = c.Database.GetDbConnection();
            if (conexion.State != System.Data.ConnectionState.Open)
            {
                await conexion.OpenAsync();
            }

            var partes = new List<string>();
            foreach (var tabla in new[]
                     {
                         "version_tareo", "version_tareo_trabajador", "version_tareo_dia", "version_tareo_anexo",
                         "entrega_version_tareo", "tareo_diario", "registro_auditoria", "trabajador"
                     })
            {
                await using var comando = conexion.CreateCommand();
                comando.CommandText = $"SELECT COUNT(*) FROM {tabla}";
                partes.Add($"{tabla}={Convert.ToInt64(await comando.ExecuteScalarAsync(), CultureInfo.InvariantCulture)}");
            }

            await using var contenido = conexion.CreateCommand();
            contenido.CommandText = "SELECT COALESCE(SUM(minutos_trabajados), 0) FROM version_tareo_dia";
            partes.Add($"min={Convert.ToInt64(await contenido.ExecuteScalarAsync(), CultureInfo.InvariantCulture)}");

            return string.Join(";", partes);
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            SqliteConnection.ClearAllPools();

            if (_ruta is null)
            {
                return;
            }

            foreach (var ruta in new[] { _ruta, $"{_ruta}-wal", $"{_ruta}-shm" })
            {
                if (File.Exists(ruta))
                {
                    File.Delete(ruta);
                }
            }
        }

        private static Trabajador NuevoTrabajador(long planta, string documento, string apellido)
        {
            var t = new Trabajador
            {
                TipoDocumentoId = 1, NumeroDocumento = documento, ApellidoPaterno = apellido, ApellidoMaterno = "B5",
                Nombres = "PRUEBA", Sexo = Sexo.Femenino, EmpresaId = 1, PlantaId = planta,
                TipoPlanilla = TipoPlanilla.Empleado, PuestoId = 1, FechaIngreso = new DateOnly(2026, 1, 1)
            };
            var laboral = new PeriodoLaboral { EmpresaId = 1, FechaIngreso = new DateOnly(2026, 1, 1) };
            laboral.AsignacionesPlanta.Add(new AsignacionPlanta { PlantaId = planta, FechaInicio = new DateOnly(2026, 1, 1) });
            t.PeriodosLaborales.Add(laboral);
            return t;
        }

        private static VersionTareo Version(
            long planta, string nombrePlanta, int numero, string motivo, Trabajador trabajador, string nombre, bool falta)
        {
            var v = new VersionTareo
            {
                PlantaId = planta, PeriodoId = Periodo, Numero = numero, PlantaNombre = nombrePlanta, PeriodoCodigo = "B5-JUL",
                PeriodoNombre = "Versiones julio 2026", FechaInicio = new DateOnly(2026, 7, 1), FechaFin = new DateOnly(2026, 7, 31),
                RazonSocial = "CONSULTING ADVISERS SAC", NombreMes = "JULIO", ValidadaEn = new DateTime(2026, 8, 3, 9, 0, 0).AddDays(numero),
                ValidadaPor = "coordinador.b5", Motivo = motivo, VersionMotor = "motor-no-versionado"
            };
            v.Trabajadores.Add(new VersionTareoTrabajador
            {
                TrabajadorId = trabajador.Id, Orden = 1, Documento = trabajador.NumeroDocumento, ApellidosYNombres = nombre,
                Empresa = "CONSULTING ADVISERS SAC", Planta = nombrePlanta, FechaIngreso = new DateOnly(2026, 1, 1)
            });
            v.Dias.Add(new VersionTareoDia
            {
                TrabajadorId = trabajador.Id, Fecha = new DateOnly(2026, 7, 1), Estado = EstadoTareo.Puntual,
                MinutosTrabajados = 720, MinutosOrdinarios = 480, MinutosExtra25 = 120, MinutosExtra35 = 120,
                EntradaReal = new DateTime(2026, 7, 1, 7, 0, 0), SalidaReal = new DateTime(2026, 7, 1, 19, 0, 0),
                Observacion = "Entrada 07:00, salida 19:00."
            });
            v.Dias.Add(falta
                ? new VersionTareoDia
                {
                    TrabajadorId = trabajador.Id, Fecha = new DateOnly(2026, 7, 2), Estado = EstadoTareo.Falta,
                    Observacion = "No registró ninguna marcación."
                }
                : new VersionTareoDia
                {
                    TrabajadorId = trabajador.Id, Fecha = new DateOnly(2026, 7, 2), Estado = EstadoTareo.Puntual,
                    MinutosTrabajados = 720, MinutosOrdinarios = 480, MinutosExtra25 = 120, MinutosExtra35 = 120,
                    EntradaReal = new DateTime(2026, 7, 2, 7, 0, 0), SalidaReal = new DateTime(2026, 7, 2, 19, 0, 0),
                    Observacion = "Entrada 07:00, salida 19:00."
                });
            v.Sellar();
            return v;
        }
    }

    private sealed record RolDePrueba(string Rol);

    private sealed class AutenticacionPruebaHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> opciones,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(opciones, logger, encoder)
    {
        public const string Esquema = "VERSIONES-B5-PRUEBA";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var rol = Context.RequestServices.GetRequiredService<RolDePrueba>().Rol;
            var identidad = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, UsuarioId),
                new Claim(ClaimTypes.Name, "admin.b5@prueba.local"),
                new Claim(ClaimTypes.Role, rol)
            ], Esquema);

            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identidad), Esquema)));
        }
    }
}
