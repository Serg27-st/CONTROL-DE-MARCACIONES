using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ControlMarcacion.Application.Seguridad;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Personal;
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

namespace ControlMarcacion.Web.Tests.M04;

public sealed class M04FlujosHttpTests
{
    private static readonly DateOnly Lunes = new(2026, 11, 23);
    private const string Correo = "coordinador.m04@gca.local";
    private const string Clave = "WebMvc2026";

    [Fact]
    public async Task M04_01_fecha_incorrecta_previa_correccion_y_tareo()
    {
        await using var app = new Aplicacion();
        using var web = app.Cliente();
        var c = await app.SembrarAsync("M04-01", Lunes, Lunes, Lunes);
        await IngresarAsync(web, Correo);
        var previo = await ProgramacionMasivaPreviaAsync(web, c.Planta, c.Diu, Lunes.AddDays(-1));
        previo.StatusCode.ShouldBe(HttpStatusCode.OK);
        var aviso = WebUtility.HtmlDecode(await previo.Content.ReadAsStringAsync());
        aviso.ShouldContain("Advertencia");
        aviso.ShouldContain("Sin cambios para confirmar");
        (await app.AsignacionesAsync(c.Trabajador)).Count.ShouldBe(0);
        (await app.TareosAsync(c.Trabajador)).Count.ShouldBe(0);
        await ProgramarMasivaAsync(web, c.Planta, c.Diu, Lunes);
        await CargarAsync(web, c, [(Lunes, false)]);
        await RecalcularAsync(web, c.Periodo);
        await app.ComprobarAsync(c.Trabajador, [(Lunes, c.Diu, EstadoTareo.Puntual, 576)]);
    }

    [Fact]
    public async Task M04_02_plantilla_cuatro_semanas_fase_invalida_y_tareo()
    {
        await using var app = new Aplicacion();
        using var web = app.Cliente();
        var c = await app.SembrarAsync("M04-02", Lunes, Lunes.AddDays(27), Lunes);
        await IngresarAsync(web, Correo);
        var campos = Plantilla("M04-02", c, Lunes);
        var invalido = await PostAsync(web, "/Cuadrillas/Guardar", [.. campos, ("Rotacion.FechaAncla", "2026-11-24")]);
        invalido.StatusCode.ShouldBe(HttpStatusCode.OK);
        WebUtility.HtmlDecode(await invalido.Content.ReadAsStringAsync()).ShouldContain("ancla", Case.Insensitive);
        (await app.CuadrillasAsync()).Count.ShouldBe(0);
        var grupo = await CrearCuadrillaAsync(web, app, campos, "M04-02");
        var programacion = await app.ProgramacionAsync(grupo);
        programacion.Tramos.Count.ShouldBe(8);
        programacion.Tramos.Sum(t => t.Dias).ShouldBe(28);
        var jornadas = Enumerable.Range(0, 28).Select(i => Lunes.AddDays(i))
            .Where(d => d.DayOfWeek != DayOfWeek.Sunday)
            .Select(d => (d, d >= Lunes.AddDays(14))).ToArray();
        await CargarAsync(web, c, jornadas);
        await RecalcularAsync(web, c.Periodo);
        var tareos = await app.TareosAsync(c.Trabajador);
        tareos.Count.ShouldBe(28);
        foreach (var dia in Enumerable.Range(0, 28).Select(i => Lunes.AddDays(i)))
        {
            var t = tareos.Single(x => x.Fecha == dia);
            var esperado = dia < Lunes.AddDays(14) ? c.Diu : c.Noc;
            if (dia.DayOfWeek == DayOfWeek.Sunday)
            {
                t.Estado.ShouldBe(EstadoTareo.Descanso);
                t.MinutosOrdinarios.ShouldBe(0);
            }
            else
            {
                t.TurnoId.ShouldBe(esperado);
                t.Estado.ShouldBe(EstadoTareo.Puntual);
                t.MinutosTrabajados.ShouldBe(621 - 45);
                t.MinutosOrdinarios.ShouldBe(dia.DayOfWeek == DayOfWeek.Saturday ? 0 : 576);
                if (dia.DayOfWeek == DayOfWeek.Saturday)
                {
                    (t.MinutosExtra25 + t.MinutosExtra35).ShouldBeGreaterThan(0);
                    (t.MinutosExtra25 + t.MinutosExtra35).ShouldBeLessThanOrEqualTo(576);
                }
            }
        }
    }

    [Fact]
    public async Task M04_03_cambio_puntual_rechazo_aprobacion_y_retorno()
    {
        await using var app = new Aplicacion();
        using var web = app.Cliente();
        var c = await app.SembrarAsync("M04-03", Lunes, Lunes.AddDays(2), Lunes);
        await IngresarAsync(web, Correo);
        await ProgramarMasivaAsync(web, c.Planta, c.Diu, Lunes);
        var errado = await PostAsync(web, "/Solicitudes/GuardarCambioTurno",
            ("Datos.TrabajadorId", Id(c.Trabajador)), ("Datos.FechaEfectiva", "2026-11-22"),
            ("Datos.TurnoId", Id(c.Noc)), ("Datos.Motivo", "Prueba vigencia errónea"));
        errado.StatusCode.ShouldBe(HttpStatusCode.OK);
        var htmlError = WebUtility.HtmlDecode(await errado.Content.ReadAsStringAsync());
        htmlError.ShouldContain("La fecha no tiene vínculo laboral y unidad históricos únicos");
        (await app.SolicitudesAsync()).ShouldBe(0);
        var correcto = await PostAsync(web, "/Solicitudes/GuardarCambioTurno",
            ("Datos.TrabajadorId", Id(c.Trabajador)), ("Datos.FechaEfectiva", "2026-11-24"),
            ("Datos.TurnoId", Id(c.Noc)), ("Datos.Motivo", "Cambio temporal auditado"));
        correcto.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var solicitud = await app.SolicitudAsync();
        await app.CrearSegundoCoordinadorAsync();
        using var aprobador = app.Cliente();
        await IngresarAsync(aprobador, "aprobador.m04@gca.local");
        var aprobado = await PostAsync(aprobador, "/Solicitudes/ResolverCambioTurno",
            ("id", Id(solicitud)), ("aprueba", "true"), ("motivo", "Cambio autorizado"));
        aprobado.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await aprobador.GetStringAsync(aprobado.Headers.Location)).ShouldContain("Cambio aprobado");
        await CargarAsync(web, c, [(Lunes, false), (Lunes.AddDays(1), true), (Lunes.AddDays(2), false)]);
        await RecalcularAsync(web, c.Periodo);
        await app.ComprobarAsync(c.Trabajador,
            [(Lunes, c.Diu, EstadoTareo.Puntual, 576),
             (Lunes.AddDays(1), c.Noc, EstadoTareo.Puntual, 576),
             (Lunes.AddDays(2), c.Diu, EstadoTareo.Puntual, 576)]);
        await app.VerificarExcepcionAsync(c.Trabajador, solicitud);
    }

    [Fact]
    public async Task M04_04_traslado_conflicto_sustitucion_retorno_y_tareo()
    {
        await using var app = new Aplicacion();
        using var web = app.Cliente();
        var c = await app.SembrarAsync("M04-04", Lunes, Lunes.AddDays(3), Lunes);
        await IngresarAsync(web, Correo);
        var origen = await CrearCuadrillaAsync(web, app, RotacionSimple("M04-O", c, c.Diu, true), "M04-O");
        var destino = await CrearCuadrillaAsync(web, app, RotacionSimple("M04-D", c, c.Noc, false), "M04-D");
        var temporal = Temporal(origen, "Temporal", "2026-11-24", "2026-11-25", c.Noc);
        await ConfirmarCuadrillaAsync(web, $"/Cuadrillas/Programar/{origen}", temporal);
        var antesConflicto = await app.ProgramacionesAsync(origen);
        var conflicto = await PostAsync(web, $"/Cuadrillas/Programar/{origen}", temporal);
        conflicto.StatusCode.ShouldBe(HttpStatusCode.OK);
        WebUtility.HtmlDecode(await conflicto.Content.ReadAsStringAsync()).ShouldContain("programación temporal o futura");
        (await app.ProgramacionesAsync(origen)).ShouldBe(antesConflicto);
        var sustitucion = Temporal(origen, "Sustitucion", "2026-11-25", "2026-11-25", c.Diu);
        await ConfirmarCuadrillaAsync(web, $"/Cuadrillas/Programar/{origen}", sustitucion);
        var traslado = new (string, string)[]
        {
            ("Operacion", "Traslado"), ("Datos.CuadrillaId", Id(origen)),
            ("Datos.Desde", "2026-11-25"), ("Datos.Hasta", "2026-11-25"),
            ("TrabajadorId", Id(c.Trabajador)), ("DestinoId", Id(destino)),
            ("Motivo", "Cobertura temporal auditada")
        };
        await ConfirmarCuadrillaAsync(web, $"/Cuadrillas/Programar/{origen}", traslado);
        var duplicado = await PostAsync(web, $"/Cuadrillas/Programar/{origen}", traslado);
        duplicado.StatusCode.ShouldBe(HttpStatusCode.OK);
        WebUtility.HtmlDecode(await duplicado.Content.ReadAsStringAsync())
            .ShouldContain("La vigencia se cruza con otro traslado temporal");
        (await app.TrasladosAsync()).ShouldBe(1);
        await CargarAsync(web, c,
            [(Lunes, false), (Lunes.AddDays(1), true), (Lunes.AddDays(2), true), (Lunes.AddDays(3), false)]);
        await RecalcularAsync(web, c.Periodo);
        await app.ComprobarAsync(c.Trabajador,
            [(Lunes, c.Diu, EstadoTareo.Puntual, 576),
             (Lunes.AddDays(1), c.Noc, EstadoTareo.Puntual, 576),
             (Lunes.AddDays(2), c.Noc, EstadoTareo.Puntual, 576),
             (Lunes.AddDays(3), c.Diu, EstadoTareo.Puntual, 576)]);
        await app.VerificarTrasladoAsync(c.Trabajador, origen, destino);
    }

    private static async Task IngresarAsync(HttpClient web, string correo)
    {
        var token = Token(await web.GetStringAsync("/Cuenta/Ingresar"));
        var r = await web.PostAsync("/Cuenta/Ingresar", new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", token), new("Correo", correo),
            new("Clave", Clave), new("Recordarme", "false")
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
    private static string Comprobante(string html) => Extraer(html, "Comprobante");
    private static string Extraer(string html, string nombre)
    {
        var m = Regex.Match(html, $"name=\"{nombre}\"[^>]*value=\"([^\"]+)\"");
        var errores = Regex.Matches(html, "<(?:div|span|li)[^>]*class=\"[^\"]*(?:error|aviso)[^\"]*\"[^>]*>.*?</(?:div|span|li)>", RegexOptions.Singleline)
            .Select(x => WebUtility.HtmlDecode(Regex.Replace(x.Value, "<[^>]+>", " "))).ToArray();
        m.Success.ShouldBeTrue($"Falta {nombre}. Errores: {string.Join(" | ", errores)}");
        return WebUtility.HtmlDecode(m.Groups[1].Value);
    }
    private static string Id(long valor) => valor.ToString(CultureInfo.InvariantCulture);
    private static string Fecha(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static async Task<HttpResponseMessage> ProgramacionMasivaPreviaAsync(HttpClient web, long planta, long turno, DateOnly fecha)
    {
        var comunes = new (string, string)[]
        { ("plantaId", Id(planta)), ("turnoId", Id(turno)), ("fechaEfectiva", Fecha(fecha)) };
        var inicio = await PostAsync(web, "/ProgramacionMasiva/IniciarSeleccion", comunes);
        inicio.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var op = Regex.Match(inicio.Headers.Location!.OriginalString, "op=([0-9a-f]{32})").Groups[1].Value;
        op.ShouldNotBeNullOrWhiteSpace();
        var datos = new[] { ("op", op) }.Concat(comunes).ToArray();
        (await PostAsync(web, "/ProgramacionMasiva/SeleccionarTodos", datos)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return await PostAsync(web, "/ProgramacionMasiva/Previsualizar", [.. datos, ("paginaOrigen", "1")]);
    }

    private static async Task ProgramarMasivaAsync(HttpClient web, long planta, long turno, DateOnly fecha)
    {
        var comunes = new (string, string)[]
        { ("plantaId", Id(planta)), ("turnoId", Id(turno)), ("fechaEfectiva", Fecha(fecha)) };
        var inicio = await PostAsync(web, "/ProgramacionMasiva/IniciarSeleccion", comunes);
        inicio.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var op = Regex.Match(inicio.Headers.Location!.OriginalString, "op=([0-9a-f]{32})").Groups[1].Value;
        op.ShouldNotBeNullOrWhiteSpace();
        var datos = new[] { ("op", op) }.Concat(comunes).ToArray();
        (await PostAsync(web, "/ProgramacionMasiva/SeleccionarTodos", datos)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var previa = await PostAsync(web, "/ProgramacionMasiva/Previsualizar", [.. datos, ("paginaOrigen", "1")]);
        previa.StatusCode.ShouldBe(HttpStatusCode.OK);
        var hash = Extraer(await previa.Content.ReadAsStringAsync(), "hash");
        var fin = await PostAsync(web, "/ProgramacionMasiva/Confirmar", [.. datos, ("hash", hash)]);
        fin.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fin.Content.ReadAsStringAsync()).ShouldContain("resultado", Case.Insensitive);
    }

    private static (string, string)[] Plantilla(string codigo, Caso c, DateOnly desde) =>
    [
        ("Flujo", "true"), ("Datos.Codigo", codigo), ("Datos.Nombre", codigo),
        ("Datos.PlantaId", Id(c.Planta)), ("Datos.Activo", "true"),
        ("Rotacion.Desde", Fecha(desde)), ("Rotacion.UsaPlantilla", "true"),
        ("Rotacion.TurnoDiurnoId", Id(c.Diu)), ("Rotacion.TurnoNocturnoId", Id(c.Noc)),
        ("Rotacion.DiaDescanso", "Sunday"), ("TrabajadorIds", Id(c.Trabajador))
    ];

    private static (string, string)[] RotacionSimple(string codigo, Caso c, long turno, bool integrante)
    {
        (string, string)[] datos =
        [
            ("Flujo", "true"), ("Datos.Codigo", codigo), ("Datos.Nombre", codigo),
            ("Datos.PlantaId", Id(c.Planta)), ("Datos.Activo", "true"),
            ("Rotacion.Desde", Fecha(Lunes)), ("Rotacion.Modalidad", "Automatica"),
            ("Rotacion.Fase", "Reiniciar"), ("Rotacion.Tramos[0].Tipo", "Trabajo"),
            ("Rotacion.Tramos[0].TurnoId", Id(turno)), ("Rotacion.Tramos[0].Dias", "7")
        ];
        return integrante ? [.. datos, ("TrabajadorIds", Id(c.Trabajador))] : datos;
    }

    private static (string, string)[] Temporal(long grupo, string operacion, string desde, string hasta, long turno) =>
    [
        ("Operacion", operacion), ("Datos.CuadrillaId", Id(grupo)), ("Datos.Desde", desde),
        ("Datos.Hasta", hasta), ("Datos.Modalidad", "Automatica"), ("Datos.Fase", "Reiniciar"),
        ("Datos.Tramos[0].Tipo", "Trabajo"), ("Datos.Tramos[0].TurnoId", Id(turno)),
        ("Datos.Tramos[0].Dias", "7")
    ];

    private static async Task<long> CrearCuadrillaAsync(HttpClient web, Aplicacion app,
        (string, string)[] campos, string codigo)
    {
        var previa = await PostAsync(web, "/Cuadrillas/Guardar", campos);
        previa.StatusCode.ShouldBe(HttpStatusCode.OK);
        var comprobante = Comprobante(await previa.Content.ReadAsStringAsync());
        var fin = await PostAsync(web, "/Cuadrillas/Guardar", [.. campos, ("Comprobante", comprobante), ("Confirma", "true")]);
        fin.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return await app.CuadrillaAsync(codigo);
    }

    private static async Task ConfirmarCuadrillaAsync(HttpClient web, string ruta, (string, string)[] campos)
    {
        var previa = await PostAsync(web, ruta, campos);
        previa.StatusCode.ShouldBe(HttpStatusCode.OK);
        var comprobante = Comprobante(await previa.Content.ReadAsStringAsync());
        var fin = await PostAsync(web, ruta, [.. campos, ("Comprobante", comprobante), ("Confirma", "true")]);
        fin.StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    private static async Task CargarAsync(HttpClient web, Caso c, (DateOnly Dia, bool Noc)[] jornadas)
    {
        var token = Token(await web.GetStringAsync("/Marcaciones"));
        var marcas = new StringBuilder();
        foreach (var (dia, noc) in jornadas)
        {
            var entrada = noc ? "19:00:00" : "07:00:00";
            var salida = noc ? "05:21:00" : "17:21:00";
            marcas.Append(CultureInfo.InvariantCulture, $"{c.Pin,6}\t{Fecha(dia)} {entrada}\t1\t0\t0\t0\r\n");
            marcas.Append(CultureInfo.InvariantCulture, $"{c.Pin,6}\t{Fecha(noc ? dia.AddDays(1) : dia)} {salida}\t1\t0\t0\t0\r\n");
        }
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(token), "__RequestVerificationToken");
        form.Add(new StringContent(Id(c.Planta)), "plantaId");
        form.Add(new StringContent(Id(c.Equipo)), "equipoId");
        form.Add(new ByteArrayContent(Encoding.ASCII.GetBytes(marcas.ToString())), "archivo", "m04.txt");
        var r = await web.PostAsync("/Marcaciones/Cargar", form);
        r.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        r.Headers.Location!.OriginalString.ShouldContain("/Marcaciones/Resultado");
    }

    private static async Task RecalcularAsync(HttpClient web, long periodo)
    {
        var r = await PostAsync(web, "/Asistencia/Recalcular", ("periodoId", Id(periodo)));
        r.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await web.GetStringAsync(r.Headers.Location)).ShouldContain("recalculado");
    }

    private sealed record Caso(long Trabajador, long Planta, long Equipo, long Diu, long Noc, long Periodo, string Pin);

    private sealed class Aplicacion : WebApplicationFactory<Program>
    {
        private string? ruta;
        public HttpClient Cliente() => CreateClient(new WebApplicationFactoryClientOptions
        { AllowAutoRedirect = false, HandleCookies = true });

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            ruta ??= Path.Combine(Path.GetTempPath(), $"control-marcacion-m04-{Guid.NewGuid():N}.db");
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:BaseDatos"] = $"Data Source={ruta}",
                ["Seguridad:AdminCorreo"] = Correo, ["Seguridad:AdminClave"] = Clave,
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

        public async Task<Caso> SembrarAsync(string codigo, DateOnly inicio, DateOnly fin, DateOnly ingreso)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var planta = await db.Plantas.SingleAsync(p => p.Codigo == "025");
            var equipo = await db.EquiposMarcador.SingleAsync(e => e.Codigo == "TUMI-01");
            var diu = await db.Turnos.SingleAsync(t => t.Codigo == "DIU");
            var noc = await db.Turnos.SingleAsync(t => t.Codigo == "NOC");
            var puesto = await db.Puestos.Where(p => p.Activo && (p.EmpresaId == null || p.EmpresaId == planta.EmpresaId))
                .OrderBy(p => p.Id).FirstAsync();
            var numero = codigo switch { "M04-01" => "49000401", "M04-02" => "49000402",
                "M04-03" => "49000403", _ => "49000404" };
            var persona = new Trabajador
            {
                TipoDocumentoId = 1, NumeroDocumento = numero, ApellidoPaterno = "FICTICIO",
                ApellidoMaterno = "M04", Nombres = codigo, Sexo = Sexo.Masculino,
                EmpresaId = planta.EmpresaId, TipoPlanilla = TipoPlanilla.Obrero,
                PlantaId = planta.Id, PuestoId = puesto.Id, FechaIngreso = ingreso
            };
            persona.AbrirVinculo("m04-fixture");
            var periodo = new Periodo { Codigo = codigo, Nombre = codigo, FechaInicio = inicio, FechaFin = fin };
            db.AddRange(persona, periodo);
            await db.SaveChangesAsync();
            var pin = codigo switch { "M04-01" => "9401", "M04-02" => "9402", "M04-03" => "9403", _ => "9404" };
            db.AsignacionesMarcador.Add(new AsignacionMarcador
            { TrabajadorId = persona.Id, EquipoId = equipo.Id, IdMarcador = pin, FechaInicio = ingreso });
            await db.SaveChangesAsync();
            return new Caso(persona.Id, planta.Id, equipo.Id, diu.Id, noc.Id, periodo.Id, pin);
        }

        public async Task CrearSegundoCoordinadorAsync()
        {
            using var scope = Services.CreateScope();
            var usuarios = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            { UserName = "aprobador.m04@gca.local", Email = "aprobador.m04@gca.local",
              EmailConfirmed = true, NombreCompleto = "Aprobador M04" };
            (await usuarios.CreateAsync(user, Clave)).Succeeded.ShouldBeTrue();
            (await usuarios.AddToRoleAsync(user, RolesSistema.Coordinador)).Succeeded.ShouldBeTrue();
        }

        public async Task<List<AsignacionTurno>> AsignacionesAsync(long trabajador)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().AsignacionesTurno
                .AsNoTracking().Where(x => x.TrabajadorId == trabajador).ToListAsync();
        }
        public async Task<List<TareoDiario>> TareosAsync(long trabajador)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().TareosDiarios
                .AsNoTracking().Where(x => x.TrabajadorId == trabajador).OrderBy(x => x.Fecha).ToListAsync();
        }
        public async Task ComprobarAsync(long trabajador, (DateOnly Dia, long Turno, EstadoTareo Estado, int Minutos)[] dias)
        {
            var tareos = await TareosAsync(trabajador);
            tareos.Count.ShouldBe(dias.Length);
            foreach (var (dia, turno, estado, minutos) in dias)
            {
                var t = tareos.Single(x => x.Fecha == dia);
                t.TurnoId.ShouldBe(turno);
                t.Estado.ShouldBe(estado);
                t.MinutosTrabajados.ShouldBe(minutos);
                t.MinutosOrdinarios.ShouldBe(minutos);
                t.EntradaReal.ShouldNotBeNull();
                t.SalidaReal.ShouldNotBeNull();
            }
        }
        public async Task<List<Cuadrilla>> CuadrillasAsync()
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().Cuadrillas.AsNoTracking().ToListAsync();
        }
        public async Task<long> CuadrillaAsync(string codigo)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().Cuadrillas
                .Where(x => x.Codigo == codigo).Select(x => x.Id).SingleAsync();
        }
        public async Task<ProgramacionCuadrilla> ProgramacionAsync(long id)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().ProgramacionesCuadrilla
                .AsNoTracking().Include(x => x.Tramos).SingleAsync(x => x.CuadrillaId == id);
        }
        public async Task<int> ProgramacionesAsync(long id)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().ProgramacionesCuadrilla
                .CountAsync(x => x.CuadrillaId == id);
        }
        public async Task<int> SolicitudesAsync()
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().SolicitudesCambioTurno.CountAsync();
        }
        public async Task<long> SolicitudAsync()
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().SolicitudesCambioTurno
                .Select(x => x.Id).SingleAsync();
        }
        public async Task VerificarExcepcionAsync(long trabajador, long solicitud)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var x = await db.ExcepcionesTurno.AsNoTracking().SingleAsync(e => e.TrabajadorId == trabajador);
            x.SolicitudOrigenId.ShouldBe(solicitud);
            x.FechaInicio.ShouldBe(Lunes.AddDays(1));
            x.FechaFin.ShouldBe(Lunes.AddDays(1));
        }
        public async Task<int> TrasladosAsync()
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().TrasladosTemporalesCuadrilla.CountAsync();
        }
        public async Task VerificarTrasladoAsync(long trabajador, long origen, long destino)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var x = await db.TrasladosTemporalesCuadrilla.AsNoTracking().SingleAsync();
            x.TrabajadorId.ShouldBe(trabajador);
            x.CuadrillaOrigenId.ShouldBe(origen);
            x.CuadrillaDestinoId.ShouldBe(destino);
            x.Desde.ShouldBe(Lunes.AddDays(2));
            x.Hasta.ShouldBe(Lunes.AddDays(2));
            x.AsignacionRetornoId.ShouldNotBeNull();
            x.Motivo.ShouldBe("Cobertura temporal auditada");
            var vuelta = await db.AsignacionesTurno.AsNoTracking().SingleAsync(a => a.Id == x.AsignacionRetornoId);
            vuelta.CuadrillaId.ShouldBe(origen);
            vuelta.FechaInicio.ShouldBe(Lunes.AddDays(3));
            var destinoVigencias = await db.ProgramacionesCuadrilla.AsNoTracking()
                .Where(p => p.CuadrillaId == destino).ToListAsync();
            destinoVigencias.Count.ShouldBe(1);
            destinoVigencias[0].FechaAncla.ShouldBe(Lunes);
            var origenVigencias = await db.ProgramacionesCuadrilla.AsNoTracking()
                .Where(p => p.CuadrillaId == origen).ToListAsync();
            origenVigencias.Any(p => p.TipoVigencia == TipoVigenciaProgramacionCuadrilla.Temporal).ShouldBeTrue();
            origenVigencias.Any(p => p.TipoVigencia == TipoVigenciaProgramacionCuadrilla.Retorno).ShouldBeTrue();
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
