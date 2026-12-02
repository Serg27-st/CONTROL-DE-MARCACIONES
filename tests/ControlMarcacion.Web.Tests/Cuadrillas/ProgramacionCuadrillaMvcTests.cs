using System.Net;
using System.Text.RegularExpressions;
using System.Text.Json;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Seguridad;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Auditoria;
using ControlMarcacion.Infrastructure.Seguridad;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Web.Tests.Cuadrillas;

public sealed partial class ProgramacionCuadrillaMvcTests
{
    [Fact]
    public void Appsettings_distribuido_no_contiene_credenciales_de_bootstrap()
    {
        var ruta = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        using var documento = JsonDocument.Parse(File.ReadAllText(ruta));
        var seguridad = documento.RootElement.GetProperty("Seguridad");

        seguridad.GetProperty("AdminCorreo").GetString().ShouldBe(string.Empty);
        seguridad.GetProperty("AdminClave").GetString().ShouldBe(string.Empty);
    }

    [Theory]
    [InlineData("1", "1", "Un descanso no puede tener turno.")]
    [InlineData(null, "2", "Un descanso debe durar exactamente un día.")]
    public async Task Post_rechaza_descanso_invalido_sin_persistir(
        string? turnoId,
        string dias,
        string mensajeEsperado)
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);

        var antes = await escenario.CantidadProgramacionesAsync().ConfigureAwait(true);
        var formulario = await escenario.Cliente
            .GetAsync($"/Cuadrillas/Programar/{escenario.CuadrillaId}")
            .ConfigureAwait(true);
        var token = ExtraerAntiforgery(await formulario.Content.ReadAsStringAsync().ConfigureAwait(true));

        var respuesta = await escenario.Cliente.PostAsync(
                $"/Cuadrillas/Programar/{escenario.CuadrillaId}",
                ContenidoProgramacion(
                    token,
                    escenario.CuadrillaId,
                    [("Descanso", turnoId, dias)]))
            .ConfigureAwait(true);

        respuesta.StatusCode.ShouldBe(HttpStatusCode.OK);
        var html = await respuesta.Content.ReadAsStringAsync().ConfigureAwait(true);
        WebUtility.HtmlDecode(html).ShouldContain(mensajeEsperado);
        (await escenario.CantidadProgramacionesAsync().ConfigureAwait(true)).ShouldBe(antes);
    }

    [Fact]
    public async Task Post_valido_persiste_ciclo_exacto_y_redirige_al_detalle()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);

        var formulario = await escenario.Cliente
            .GetAsync($"/Cuadrillas/Programar/{escenario.CuadrillaId}")
            .ConfigureAwait(true);
        var token = ExtraerAntiforgery(await formulario.Content.ReadAsStringAsync().ConfigureAwait(true));

        (string Tipo, string? Turno, string? Dias)[] tramosNuevos =
            [("Trabajo", "1", "2"), ("Descanso", null, "1"), ("Trabajo", "2", "2")];
        var ruta = $"/Cuadrillas/Programar/{escenario.CuadrillaId}";
        using var revision = await escenario.Cliente.PostAsync(ruta,
            ContenidoProgramacion(token, escenario.CuadrillaId, tramosNuevos)).ConfigureAwait(true);
        revision.StatusCode.ShouldBe(HttpStatusCode.OK);
        var comprobante = ExtraerComprobante(await revision.Content.ReadAsStringAsync().ConfigureAwait(true));
        (await escenario.CantidadProgramacionesAsync().ConfigureAwait(true)).ShouldBe(0);
        using var sinConfirmar = await escenario.Cliente.PostAsync(ruta,
            ContenidoProgramacion(token, escenario.CuadrillaId, tramosNuevos, comprobante, false)).ConfigureAwait(true);
        WebUtility.HtmlDecode(await sinConfirmar.Content.ReadAsStringAsync().ConfigureAwait(true))
            .ShouldContain("confirmación explícita");
        (await escenario.CantidadProgramacionesAsync().ConfigureAwait(true)).ShouldBe(0);
        using var alterado = await escenario.Cliente.PostAsync(ruta,
            ContenidoProgramacion(token, escenario.CuadrillaId, [("Trabajo", "2", "2")], comprobante, true)).ConfigureAwait(true);
        WebUtility.HtmlDecode(await alterado.Content.ReadAsStringAsync().ConfigureAwait(true))
            .ShouldContain("La propuesta cambió desde la revisión");
        (await escenario.CantidadProgramacionesAsync().ConfigureAwait(true)).ShouldBe(0);
        using var respuesta = await escenario.Cliente.PostAsync(ruta,
            ContenidoProgramacion(token, escenario.CuadrillaId, tramosNuevos, comprobante, true)).ConfigureAwait(true);

        respuesta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        respuesta.Headers.Location.ShouldNotBeNull();
        respuesta.Headers.Location!.OriginalString.ShouldBe($"/Cuadrillas/Detalle/{escenario.CuadrillaId}");

        var tramos = await escenario.TramosPersistidosAsync().ConfigureAwait(true);
        tramos.Count.ShouldBe(3);
        tramos[0].ShouldBe((1, TipoTramoRotacion.Trabajo, 1L, 2));
        tramos[1].ShouldBe((2, TipoTramoRotacion.Descanso, null, 1));
        tramos[2].ShouldBe((3, TipoTramoRotacion.Trabajo, 2L, 2));

        var detalle = await escenario.Cliente.GetAsync(respuesta.Headers.Location.OriginalString + "?seccion=historial").ConfigureAwait(true);
        detalle.StatusCode.ShouldBe(HttpStatusCode.OK);
        var html = WebUtility.HtmlDecode(await detalle.Content.ReadAsStringAsync().ConfigureAwait(true));
        html.ShouldContain("DIU 2 d → DESCANSO PROGRAMADO → NOC 2 d");

        const string correr = "/Cuadrillas/CorrerRotacion";
        KeyValuePair<string, string>[] datosCorrer =
        [new("CuadrillaId", Id(escenario.CuadrillaId)), new("Desde", "2026-10-13"), new("Dias", "1")];
        using var preCorrer = await PostC3(escenario.Cliente, correr, token, datosCorrer).ConfigureAwait(true);
        var preCorrerHtml = await HtmlC3(preCorrer).ConfigureAwait(true);
        preCorrerHtml.ShouldContain("Posible recálculo");
        (await escenario.CantidadProgramacionesAsync().ConfigureAwait(true)).ShouldBe(1);
        using var corrido = await PostC3(escenario.Cliente, correr, token, datosCorrer.Append(new("confirmar", "true")),
            ExtraerComprobante(preCorrerHtml)).ConfigureAwait(true);
        corrido.StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    [Fact]
    public async Task Get_programar_conserva_csp_estricta_y_carga_script_externo()
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        await escenario.IniciarSesionAsync().ConfigureAwait(true);

        var respuesta = await escenario.Cliente
            .GetAsync($"/Cuadrillas/Programar/{escenario.CuadrillaId}")
            .ConfigureAwait(true);

        respuesta.StatusCode.ShouldBe(HttpStatusCode.OK);
        var csp = respuesta.Headers.GetValues("Content-Security-Policy").Single();
        var directivaScript = csp.Split(';', StringSplitOptions.TrimEntries)
            .Single(directiva => directiva.StartsWith("script-src", StringComparison.Ordinal));
        directivaScript.ShouldBe("script-src 'self'");

        var html = await respuesta.Content.ReadAsStringAsync().ConfigureAwait(true);
        html.ShouldContain("/js/programacion-cuadrilla.js?v=");
        html.ShouldNotContain("function actualizar(tipo)");
    }

    [Theory]
    [InlineData(RolesSistema.Coordinador, true)]
    [InlineData(RolesSistema.Administrador, true)]
    [InlineData(RolesSistema.Administrador, false)]
    public async Task Alcance_por_planta_protege_consultas_y_operaciones(string rol, bool accesoLocal)
    {
        await using var escenario = await EscenarioMvc.CrearAsync().ConfigureAwait(true);
        using var scope = escenario.CrearScope();
        var contexto = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
        var usuarios = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var usuario = await usuarios.FindByEmailAsync(EscenarioMvc.Correo).ConfigureAwait(true);
        usuario.ShouldNotBeNull();
        if (rol == RolesSistema.Administrador)
        {
            (await usuarios.RemoveFromRoleAsync(usuario, RolesSistema.Coordinador).ConfigureAwait(true))
                .Succeeded.ShouldBeTrue();
            (await usuarios.AddToRoleAsync(usuario, rol).ConfigureAwait(true)).Succeeded.ShouldBeTrue();
        }

        if (accesoLocal)
        {
            contexto.UsuariosPlanta.Add(new UsuarioPlanta { UsuarioId = usuario.Id, PlantaId = 1 });
        }

        var ajena = new Cuadrilla { Codigo = "SECRETA-P2", Nombre = "Cuadrilla de planta 2", PlantaId = 2 };
        var local = TrabajadorDePrueba("93999981", 1);
        var externo = TrabajadorDePrueba("93999982", 2);
        var conOrigenAjeno = TrabajadorDePrueba("93999983", 1);
        var fecha = new DateOnly(2026, 10, 12);
        conOrigenAjeno.AsignacionesTurno.Add(new AsignacionTurno { Cuadrilla = ajena, FechaInicio = fecha });
        contexto.Cuadrillas.Add(ajena);
        contexto.Trabajadores.AddRange(local, externo, conOrigenAjeno);
        await contexto.SaveChangesAsync().ConfigureAwait(true);

        await escenario.IniciarSesionAsync().ConfigureAwait(true);
        var cliente = escenario.Cliente;
        using var listado = await cliente.GetAsync("/Cuadrillas?incluirInactivas=true").ConfigureAwait(true);
        listado.StatusCode.ShouldBe(HttpStatusCode.OK);
        var html = await listado.Content.ReadAsStringAsync().ConfigureAwait(true);
        html.ShouldNotContain(ajena.Codigo);
        html.Contains("MVC-ROT", StringComparison.Ordinal).ShouldBe(accesoLocal);

        using var alta = await cliente.GetAsync("/Cuadrillas/Editar").ConfigureAwait(true);
        var formulario = await alta.Content.ReadAsStringAsync().ConfigureAwait(true);
        formulario.ShouldNotContain("PLANTA INTRACAN/FEM");
        var token = ExtraerAntiforgery(formulario);
        Task<HttpResponseMessage> Post(string accion, params KeyValuePair<string, string>[] campos) =>
            cliente.PostAsync($"/Cuadrillas/{accion}",
                new FormUrlEncodedContent([new("__RequestVerificationToken", token), .. campos]));

        var idAjena = FormattableString.Invariant($"{ajena.Id}");
        var idLocal = FormattableString.Invariant($"{escenario.CuadrillaId}");
        var inaccesible = accesoLocal ? idAjena : idLocal;
        foreach (var accion in new[] { "Detalle", "Editar", "Programar" })
        {
            using var respuesta = await cliente.GetAsync($"/Cuadrillas/{accion}/{inaccesible}").ConfigureAwait(true);
            respuesta.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        using var crearAjena = await Post("Guardar", new("Datos.Codigo", "NUEVA"), new("Datos.Nombre", "Nueva"),
            new("Datos.PlantaId", "2"), new("Datos.Activo", "true")).ConfigureAwait(true);
        crearAjena.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        foreach (var (id, destino) in new[] { (inaccesible, "1"), (idLocal, "2") })
        {
            using var editar = await Post("Guardar", new("Datos.Id", id), new("Datos.Codigo", "CAMBIO"),
                new("Datos.Nombre", "Cambio"), new("Datos.PlantaId", destino), new("Datos.Activo", "true"))
                .ConfigureAwait(true);
            editar.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        using var baja = await Post("CambiarEstado", new("id", inaccesible), new("activo", "false")).ConfigureAwait(true);
        baja.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using var correr = await Post("CorrerRotacion", new("CuadrillaId", inaccesible),
            new("Desde", "2026-10-12"), new("Dias", "-1")).ConfigureAwait(true);
        correr.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using var programar = await cliente.PostAsync($"/Cuadrillas/Programar/{escenario.CuadrillaId}",
            ContenidoProgramacion(token, accesoLocal ? ajena.Id : escenario.CuadrillaId, [("Trabajo", "1", "2")]))
            .ConfigureAwait(true);
        programar.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        Task<HttpResponseMessage> Sumar(string destino, long trabajadorId) => Post("SumarIntegrantes",
            new("CuadrillaId", destino), new("Desde", "2026-10-12"),
            new("confirmar", "true"),
            new("TrabajadorIds", FormattableString.Invariant($"{local.Id}")),
            new("TrabajadorIds", FormattableString.Invariant($"{trabajadorId}")));
        foreach (var (caso, destino, trabajador) in new[]
        {
            ("destino", inaccesible, local), ("trabajador", idLocal, externo), ("origen", idLocal, conOrigenAjeno)
        })
        {
            using var respuesta = await Sumar(destino, trabajador.Id).ConfigureAwait(true);
            respuesta.StatusCode.ShouldBe(HttpStatusCode.NotFound, caso);
        }

        (await contexto.Cuadrillas.AsNoTracking().CountAsync().ConfigureAwait(true)).ShouldBe(2);
        (await contexto.Cuadrillas.AsNoTracking().AllAsync(c => c.Activo && c.Codigo != "CAMBIO")
            .ConfigureAwait(true)).ShouldBeTrue();
        (await contexto.ProgramacionesCuadrilla.CountAsync().ConfigureAwait(true)).ShouldBe(0);
        var asignaciones = await contexto.AsignacionesTurno.AsNoTracking().ToListAsync().ConfigureAwait(true);
        asignaciones.Single().CuadrillaId.ShouldBe(ajena.Id);
        asignaciones.Single().FechaFin.ShouldBeNull();

        if (accesoLocal)
        {
            using var detalle = await cliente.GetAsync($"/Cuadrillas/Detalle/{idLocal}?fecha=2026-10-12")
                .ConfigureAwait(true);
            detalle.StatusCode.ShouldBe(HttpStatusCode.OK);
            var contenido = WebUtility.HtmlDecode(await detalle.Content.ReadAsStringAsync().ConfigureAwait(true));
            contenido.ShouldContain("Asignación restringida");
            contenido.ShouldNotContain(ajena.Codigo);
            var antesDelIngreso = await cliente.GetStringAsync($"/Cuadrillas/Detalle/{idLocal}?fecha=2026-09-01")
                .ConfigureAwait(true);
            antesDelIngreso.ShouldNotContain(local.NumeroDocumento);

            using var revisionIntegrantes = await Sumar(idLocal, local.Id).ConfigureAwait(true);
            revisionIntegrantes.StatusCode.ShouldBe(HttpStatusCode.OK);
            var revisionIntegrantesHtml = await revisionIntegrantes.Content.ReadAsStringAsync().ConfigureAwait(true);
            revisionIntegrantesHtml.ShouldContain(local.NumeroDocumento);
            (await contexto.AsignacionesTurno.AsNoTracking().CountAsync().ConfigureAwait(true)).ShouldBe(1);
            using var permitido = await Post("SumarIntegrantes", new("CuadrillaId", idLocal), new("Desde", "2026-10-12"),
                new("confirmar", "true"), new("Comprobante", ExtraerComprobante(revisionIntegrantesHtml)),
                new("TrabajadorIds", FormattableString.Invariant($"{local.Id}"))).ConfigureAwait(true);
            permitido.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            using var vistaCiclo = await cliente.PostAsync($"/Cuadrillas/Programar/{idLocal}",
                ContenidoProgramacion(token, escenario.CuadrillaId, [("Trabajo", "1", "2")])).ConfigureAwait(true);
            var comprobante = ExtraerComprobante(await vistaCiclo.Content.ReadAsStringAsync().ConfigureAwait(true));
            using var ciclo = await cliente.PostAsync($"/Cuadrillas/Programar/{idLocal}",
                ContenidoProgramacion(token, escenario.CuadrillaId, [("Trabajo", "1", "2")], comprobante, true)).ConfigureAwait(true);
            ciclo.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            (await contexto.AsignacionesTurno.AnyAsync(a => a.TrabajadorId == local.Id
                && a.CuadrillaId == escenario.CuadrillaId).ConfigureAwait(true)).ShouldBeTrue();
            (await escenario.CantidadProgramacionesAsync().ConfigureAwait(true)).ShouldBe(1);
        }
    }

    private static Trabajador TrabajadorDePrueba(string documento, long plantaId)
    {
        var ingreso = new DateOnly(2026, 10, 1);
        var vinculo = new PeriodoLaboral { EmpresaId = 1, FechaIngreso = ingreso };
        vinculo.AsignacionesPlanta.Add(new AsignacionPlanta { PlantaId = plantaId, FechaInicio = ingreso });
        var trabajador = new Trabajador
        {
            TipoDocumentoId = 1, NumeroDocumento = documento, ApellidoPaterno = "CUADRILLAS",
            ApellidoMaterno = "PRUEBA", Nombres = documento, Sexo = Sexo.Femenino, EmpresaId = 1,
            PlantaId = plantaId, TipoPlanilla = TipoPlanilla.Empleado, PuestoId = 1, FechaIngreso = ingreso
        };
        trabajador.PeriodosLaborales.Add(vinculo);
        return trabajador;
    }

    private static FormUrlEncodedContent ContenidoProgramacion(
        string token,
        long cuadrillaId,
        (string Tipo, string? TurnoId, string? Dias)[] tramos,
        string? comprobante = null,
        bool confirma = false)
    {
        var valores = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", token),
            new("Datos.CuadrillaId", cuadrillaId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("Datos.Desde", "2026-10-12")
        };
        if (comprobante is not null)
        {
            valores.Add(new("Comprobante", comprobante));
            valores.Add(new("Confirma", confirma ? "true" : "false"));
        }

        for (var indice = 0; indice < 6; indice++)
        {
            var tramo = indice < tramos.Length ? tramos[indice] : ("Trabajo", null, null);
            valores.Add(new($"Datos.Tramos[{indice}].Tipo", tramo.Tipo));

            if (tramo.TurnoId is not null)
            {
                valores.Add(new($"Datos.Tramos[{indice}].TurnoId", tramo.TurnoId));
            }

            if (tramo.Dias is not null)
            {
                valores.Add(new($"Datos.Tramos[{indice}].Dias", tramo.Dias));
            }
        }

        return new FormUrlEncodedContent(valores);
    }

    private static string ExtraerAntiforgery(string html)
    {
        var coincidencia = AntiforgeryRegex().Match(html);
        coincidencia.Success.ShouldBeTrue("El formulario real debe emitir un token antiforgery.");
        return WebUtility.HtmlDecode(coincidencia.Groups[1].Value);
    }

    private static string ExtraerComprobante(string html)
    {
        var coincidencia = ComprobanteRegex().Match(html);
        coincidencia.Success.ShouldBeTrue(WebUtility.HtmlDecode(html).Contains("Revise la propuesta", StringComparison.Ordinal)
            ? "La revisión devolvió errores." : "La revisión debe emitir un comprobante.");
        return WebUtility.HtmlDecode(coincidencia.Groups[1].Value);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryRegex();

    [GeneratedRegex("name=\"Comprobante\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex ComprobanteRegex();

    private sealed class EscenarioMvc : IAsyncDisposable
    {
        public const string Correo = "coordinador.mvc@gca.local";
        private const string Clave = "WebMvc2026";

        private readonly AplicacionWebFactory factory;

        private EscenarioMvc(AplicacionWebFactory factory, HttpClient cliente, long cuadrillaId)
        {
            this.factory = factory;
            Cliente = cliente;
            CuadrillaId = cuadrillaId;
        }

        public HttpClient Cliente { get; }

        public long CuadrillaId { get; }

        public IServiceScope CrearScope() => factory.Services.CreateScope();

        public static async Task<EscenarioMvc> CrearAsync()
        {
            var factory = new AplicacionWebFactory();
            var cliente = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });

            using var alcance = factory.Services.CreateScope();
            var contexto = alcance.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            Path.GetFullPath(contexto.Database.GetDbConnection().DataSource)
                .ShouldBe(Path.GetFullPath(factory.RutaBase));
            var servicio = alcance.ServiceProvider.GetRequiredService<IServicioCuadrillas>();
            var id = await servicio.GuardarAsync(
                    new GuardarCuadrillaRequest
                    {
                        Codigo = "MVC-ROT",
                        Nombre = "Prueba MVC descanso rotativo",
                        PlantaId = 1,
                        Activo = true
                    },
                    Correo)
                .ConfigureAwait(true);

            return new EscenarioMvc(factory, cliente, id);
        }

        public async Task IniciarSesionAsync()
        {
            var formulario = await Cliente.GetAsync("/Cuenta/Ingresar").ConfigureAwait(true);
            formulario.StatusCode.ShouldBe(HttpStatusCode.OK);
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

        public async Task<int> CantidadProgramacionesAsync()
        {
            using var alcance = factory.Services.CreateScope();
            var contexto = alcance.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            return await contexto.ProgramacionesCuadrilla
                .CountAsync(p => p.CuadrillaId == CuadrillaId)
                .ConfigureAwait(true);
        }

        public async Task<List<(int Orden, TipoTramoRotacion Tipo, long? TurnoId, int Dias)>>
            TramosPersistidosAsync()
        {
            using var alcance = factory.Services.CreateScope();
            var contexto = alcance.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            return await contexto.TramosRotacion
                .AsNoTracking()
                .Where(t => t.Programacion!.CuadrillaId == CuadrillaId)
                .OrderBy(t => t.Orden)
                .Select(t => new ValueTuple<int, TipoTramoRotacion, long?, int>(
                    t.Orden,
                    t.Tipo,
                    t.TurnoId,
                    t.Dias))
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

        public string RutaBase => rutaBase
            ?? throw new InvalidOperationException("La base temporal todavía no fue configurada.");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            rutaBase ??= Path.Combine(
                Path.GetTempPath(),
                $"control-marcacion-web-{Guid.NewGuid():N}.db");

            using (var contexto = new MarcacionDbContext(
                new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite($"Data Source={rutaBase}").Options))
            {
                contexto.Database.EnsureCreated();
            }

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
                    ["Operaciones:AplicarMigracionesAlArranque"] = "false",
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
