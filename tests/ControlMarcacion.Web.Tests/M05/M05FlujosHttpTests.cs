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

namespace ControlMarcacion.Web.Tests.M05;

public sealed class M05FlujosHttpTests
{
    private static readonly DateOnly Dia = new(2026, 11, 23);
    private const string Correo = "coordinador.m05@gca.local";
    private const string AdministradorCorreo = "administrador.m05@gca.local";

    [Fact]
    public async Task M05_01_archivo_parcial_error_por_linea_correccion_y_tareo()
    {
        await using var app = new Aplicacion();
        using var web = app.Cliente();
        var c = await app.SembrarAsync("M05-01", Dia);
        await IngresarAsync(web, AdministradorCorreo);
        await ProgramarAsync(web, c, c.Diu);
        var primera = await CargarAsync(web, c,
            Linea(c.Pin, Dia, "07:00:00") + $"{c.Pin,6}\t2026-13-23 17:21:00\t1\t0\t0\t0\r\n");
        primera.FilasLeidas.ShouldBe(2);
        primera.FilasInsertadas.ShouldBe(1);
        primera.FilasRechazadas.ShouldBe(1);
        var html = await web.GetStringAsync($"/Marcaciones/Resultado/{primera.Id}");
        html.ShouldContain("Registros con errores");
        html.ShouldContain("No se pudo interpretar la fecha y hora");
        (await app.MarcasAsync()).Count.ShouldBe(1);
        await RecalcularAsync(web, c.Periodo);
        await app.ComprobarAsync(c, Dia, EstadoTareo.Incompleto, 0, c.Diu);

        var corregida = await CargarAsync(web, c, Linea(c.Pin, Dia, "17:21:00"));
        corregida.FilasInsertadas.ShouldBe(1);
        corregida.FilasRechazadas.ShouldBe(0);
        await RecalcularAsync(web, c.Periodo);
        await app.ComprobarAsync(c, Dia, EstadoTareo.Puntual, 576, c.Diu);
        await app.ComprobarMarcasAsync(c, 2);
    }

    [Fact]
    public async Task M05_02_recarga_idempotente_y_tareo()
    {
        await using var app = new Aplicacion();
        using var web = app.Cliente();
        var c = await app.SembrarAsync("M05-02", Dia);
        await IngresarAsync(web, AdministradorCorreo);
        await ProgramarAsync(web, c, c.Diu);
        var archivo = Linea(c.Pin, Dia, "07:00:00") + Linea(c.Pin, Dia, "17:21:00");
        var primera = await CargarAsync(web, c, archivo);
        primera.FilasInsertadas.ShouldBe(2);
        var previa = await EnviarArchivoAsync(web, c, archivo, confirmar: false);
        previa.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await previa.Content.ReadAsStringAsync()).ShouldContain("Este archivo ya se cargó antes");
        (await app.ImportacionesAsync()).Count.ShouldBe(1);
        (await app.MarcasAsync()).Count.ShouldBe(2);
        var segunda = await CargarAsync(web, c, archivo, confirmar: true);
        segunda.FilasInsertadas.ShouldBe(0);
        segunda.FilasDuplicadas.ShouldBe(2);
        (await web.GetStringAsync($"/Marcaciones/Resultado/{segunda.Id}")).ShouldContain("Duplicadas");
        await RecalcularAsync(web, c.Periodo);
        await app.ComprobarAsync(c, Dia, EstadoTareo.Puntual, 576, c.Diu);
        await app.ComprobarMarcasAsync(c, 2);
    }

    [Fact]
    public async Task M05_03_noc_salida_dia_siguiente_fuera_del_periodo_sin_cruce()
    {
        await using var app = new Aplicacion();
        using var web = app.Cliente();
        var c = await app.SembrarAsync("M05-03", Dia);
        await IngresarAsync(web, AdministradorCorreo);
        await ProgramarAsync(web, c, c.Noc);
        var periodoSiguiente = await app.AgregarPeriodoAsync("M05-03B", Dia.AddDays(1));
        await ProgramarAsync(web, c, c.Diu, Dia.AddDays(1));
        var carga = await CargarAsync(web, c,
            Linea(c.Pin, Dia, "19:00:00") + Linea(c.Pin, Dia.AddDays(1), "05:21:00")
            + Linea(c.Pin, Dia.AddDays(1), "07:00:00") + Linea(c.Pin, Dia.AddDays(1), "17:21:00"));
        carga.FilasInsertadas.ShouldBe(4);
        carga.FilasRechazadas.ShouldBe(0);
        await RecalcularAsync(web, c.Periodo);
        await app.ComprobarAsync(c, Dia, EstadoTareo.Puntual, 576, c.Noc);
        var tareos = await app.TareosAsync();
        tareos.Count.ShouldBe(1);
        tareos[0].EntradaReal.ShouldBe(new DateTime(2026, 11, 23, 19, 0, 0));
        tareos[0].SalidaReal.ShouldBe(new DateTime(2026, 11, 24, 5, 21, 0));
        tareos[0].MinutosNocturnos.ShouldBe(441);
        await RecalcularAsync(web, periodoSiguiente);
        await app.ComprobarAsync(c, Dia.AddDays(1), EstadoTareo.Puntual, 576, c.Diu);
        tareos = await app.TareosAsync();
        tareos.Count.ShouldBe(2);
        tareos[1].EntradaReal.ShouldBe(new DateTime(2026, 11, 24, 7, 0, 0));
        tareos[1].SalidaReal.ShouldBe(new DateTime(2026, 11, 24, 17, 21, 0));
        await app.ComprobarMarcasAsync(c, 4);
    }

    [Fact]
    public async Task M05_04_desorden_incompleto_regularizacion_y_recalculo()
    {
        await using var app = new Aplicacion();
        using var web = app.Cliente();
        var c = await app.SembrarAsync("M05-04", Dia.AddDays(1));
        await IngresarAsync(web, AdministradorCorreo);
        await ProgramarAsync(web, c, c.Diu);
        var siguiente = Dia.AddDays(1);
        var archivo = Linea(c.Pin, siguiente, "17:21:00") + Linea(c.Pin, Dia, "17:21:00")
            + Linea(c.Pin, siguiente, "07:00:00");
        var carga = await CargarAsync(web, c, archivo);
        carga.FilasInsertadas.ShouldBe(3);
        await RecalcularAsync(web, c.Periodo);
        await app.ComprobarAsync(c, Dia, EstadoTareo.Incompleto, 0, c.Diu);
        await app.ComprobarAsync(c, siguiente, EstadoTareo.Puntual, 576, c.Diu);
        var bandeja = await web.GetStringAsync($"/Incidencias?periodoId={c.Periodo}");
        bandeja.ShouldContain("Ingreso no registrado", Case.Insensitive);

        var vacia = await PostAsync(web, "/Incidencias/Regularizar",
            ("TrabajadorId", Id(c.Trabajador)), ("Fecha", Fecha(Dia)),
            ("TipoIncidencia", "1"), ("Motivo", "Verificación documental de ingreso"),
            ("periodoId", Id(c.Periodo)));
        vacia.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await web.GetStringAsync(vacia.Headers.Location)).ShouldContain("Indique al menos una hora");
        (await app.RegularizacionesAsync()).ShouldBe(0);
        await app.ComprobarAsync(c, Dia, EstadoTareo.Incompleto, 0, c.Diu);

        var corregida = await PostAsync(web, "/Incidencias/Regularizar",
            ("TrabajadorId", Id(c.Trabajador)), ("Fecha", Fecha(Dia)),
            ("TipoIncidencia", "1"), ("EntradaRegularizada", "2026-11-23T07:00"),
            ("Motivo", "Verificación documental de ingreso"), ("periodoId", Id(c.Periodo)));
        corregida.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await web.GetStringAsync(corregida.Headers.Location)).ShouldContain("pendiente");
        (await app.RegularizacionesAsync()).ShouldBe(1);
        await app.ComprobarAsync(c, Dia, EstadoTareo.Incompleto, 0, c.Diu);
        var justificacion = await app.RegularizacionIdAsync();
        using var coordinador = app.Cliente();
        await IngresarAsync(coordinador, Correo);
        var resuelta = await PostAsync(coordinador, "/Incidencias/Resolver",
            ("id", Id(justificacion)), ("aprueba", "true"), ("periodoId", Id(c.Periodo)));
        resuelta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await coordinador.GetStringAsync(resuelta.Headers.Location)).ShouldContain("aprobada");
        await RecalcularAsync(coordinador, c.Periodo);
        await app.ComprobarAsync(c, Dia, EstadoTareo.Puntual, 576, c.Diu);
        await app.ComprobarAsync(c, siguiente, EstadoTareo.Puntual, 576, c.Diu);
        await app.ComprobarMarcasAsync(c, 3);
        await app.ComprobarRegularizacionAsync(c);
    }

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
            ruta ??= Path.Combine(Path.GetTempPath(), $"control-marcacion-m05-{Guid.NewGuid():N}.db");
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
            var numero = codigo switch { "M05-01" => "49000501", "M05-02" => "49000502",
                "M05-03" => "49000503", _ => "49000504" };
            var persona = new Trabajador
            {
                TipoDocumentoId = 1, NumeroDocumento = numero, ApellidoPaterno = "FICTICIO",
                ApellidoMaterno = "M05", Nombres = codigo, Sexo = Sexo.Masculino,
                EmpresaId = planta.EmpresaId, TipoPlanilla = TipoPlanilla.Obrero,
                PlantaId = planta.Id, PuestoId = puesto.Id, FechaIngreso = new DateOnly(2026, 1, 1)
            };
            persona.AbrirVinculo("m05-fixture");
            var periodo = new Periodo { Codigo = codigo, Nombre = codigo, FechaInicio = Dia, FechaFin = fin };
            db.AddRange(persona, periodo);
            await db.SaveChangesAsync();
            var pin = codigo switch { "M05-01" => "9501", "M05-02" => "9502",
                "M05-03" => "9503", _ => "9504" };
            db.AsignacionesMarcador.Add(new AsignacionMarcador
            { TrabajadorId = persona.Id, EquipoId = equipo.Id, IdMarcador = pin, FechaInicio = new DateOnly(2026, 1, 1) });
            await db.SaveChangesAsync();
            var usuarios = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var admin = new ApplicationUser
            { UserName = AdministradorCorreo, Email = AdministradorCorreo, EmailConfirmed = true,
              NombreCompleto = "Administrador M05" };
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
