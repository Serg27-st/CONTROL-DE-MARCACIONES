using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ControlMarcacion.Application.Seguridad;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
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

namespace ControlMarcacion.Web.Tests.M07;

public sealed class M07FlujosHttpTests
{
    private const string Correo = "coordinador.m07@gca.local";
    private const string AdministradorCorreo = "administrador.m07@gca.local";

    [Theory]
    [InlineData("M07-01", 2026, 11, 28, false, 0, 120, 456, 0, 0)]
    [InlineData("M07-02", 2026, 11, 28, true, 0, 120, 135, 321, 441)]
    [InlineData("M07-03", 2026, 11, 27, true, 576, 0, 0, 0, 441)]
    [InlineData("M07-04", 2026, 11, 29, false, 0, 0, 0, 576, 0)]
    public async Task M07_calculo_por_dia_y_turno(string codigo, int anio, int mes, int dia,
        bool nocturno, int ordinario, int he25, int he35, int he100, int minutosNocturnos)
    {
        var fecha = new DateOnly(anio, mes, dia);
        await using var app = new Aplicacion();
        using var web = app.Cliente();
        var c = await app.SembrarAsync(codigo, fecha);
        if (codigo == "M07-02")
            (await app.VentanaRefrigerioNocAsync()).ShouldBeNull();
        await IngresarAsync(web, AdministradorCorreo);
        await ProgramarAsync(web, c, nocturno ? c.Noc : c.Diu);
        var sinToken = await web.PostAsync("/Asistencia/Recalcular",
            new FormUrlEncodedContent([new("periodoId", Id(c.Periodo))]));
        sinToken.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await app.TareosAsync()).ShouldBeEmpty();
        var entrada = nocturno ? "19:00:00" : "07:00:00";
        var salida = nocturno ? "05:21:00" : "17:21:00";
        var fechaSalida = nocturno ? fecha.AddDays(1) : fecha;
        var carga = await CargarAsync(web, c,
            Linea(c.Pin, fecha, entrada) + Linea(c.Pin, fechaSalida, salida));
        carga.FilasInsertadas.ShouldBe(2);
        carga.FilasRechazadas.ShouldBe(0);
        await RecalcularAsync(web, c.Periodo);
        var consulta = await web.GetAsync($"/Asistencia?periodoId={Id(c.Periodo)}");
        consulta.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await consulta.Content.ReadAsStringAsync()).ShouldContain(codigo);
        var t = (await app.TareosAsync()).Single(x => x.TrabajadorId == c.Trabajador && x.Fecha == fecha);
        t.EntradaReal.ShouldBe(fecha.ToDateTime(new TimeOnly(nocturno ? 19 : 7, 0)));
        t.SalidaReal.ShouldBe(fechaSalida.ToDateTime(new TimeOnly(nocturno ? 5 : 17, nocturno ? 21 : 21)));
        t.MinutosTrabajados.ShouldBe(576);
        t.MinutosOrdinarios.ShouldBe(ordinario);
        t.MinutosExtra25.ShouldBe(he25);
        t.MinutosExtra35.ShouldBe(he35);
        (t.MinutosTrabajados - t.MinutosOrdinarios - t.MinutosExtra25 - t.MinutosExtra35).ShouldBe(he100);
        t.MinutosNocturnos.ShouldBe(minutosNocturnos);
        var entradaReal = t.EntradaReal ?? throw new InvalidOperationException("Falta entrada calculada");
        var salidaReal = t.SalidaReal ?? throw new InvalidOperationException("Falta salida calculada");
        ((int)(salidaReal - entradaReal).TotalMinutes - t.MinutosTrabajados).ShouldBe(45);
        (await app.TareosAsync()).Count.ShouldBe(1);
        await app.ComprobarMarcasAsync(c, 2);
        if (codigo is "M07-02" or "M07-04")
        {
            await RecalcularAsync(web, c.Periodo);
            var repetido = (await app.TareosAsync()).Single();
            repetido.MinutosTrabajados.ShouldBe(576);
            repetido.MinutosOrdinarios.ShouldBe(0);
            repetido.MinutosExtra25.ShouldBe(he25);
            repetido.MinutosExtra35.ShouldBe(he35);
            (repetido.MinutosTrabajados - repetido.MinutosExtra25 - repetido.MinutosExtra35)
                .ShouldBe(he100);
            await app.ComprobarMarcasAsync(c, 2);
        }
        await app.ComprobarIntegridadAsync();
    }

    [Fact]
    public async Task M07_02_ventana_en_version_efectiva_sin_reescribir_historia()
    {
        var fecha = new DateOnly(2026, 11, 28);
        await using var app = new Aplicacion();
        using var web = app.Cliente();
        var c = await app.SembrarAsync("M07-V", fecha);
        await app.AbrirVersionNocConVentanaAsync(fecha);
        await IngresarAsync(web, AdministradorCorreo);
        await ProgramarAsync(web, c, c.Noc);
        await CargarAsync(web, c,
            Linea(c.Pin, fecha, "19:00:00") + Linea(c.Pin, fecha.AddDays(1), "05:21:00"));
        await RecalcularAsync(web, c.Periodo);
        (await web.GetAsync($"/Asistencia?periodoId={Id(c.Periodo)}"))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var t = (await app.TareosAsync()).Single();
        t.MinutosTrabajados.ShouldBe(576);
        t.MinutosOrdinarios.ShouldBe(0);
        t.MinutosExtra25.ShouldBe(120);
        t.MinutosExtra35.ShouldBe(135);
        (t.MinutosTrabajados - t.MinutosExtra25 - t.MinutosExtra35).ShouldBe(321);
        t.MinutosNocturnos.ShouldBe(426);
        t.Fecha.ShouldBe(fecha);
        await app.ComprobarMarcasAsync(c, 2);
        await app.ComprobarIntegridadAsync();
    }

    [Fact]
    public async Task M07_M06_pendiente_y_rechazado_no_acreditan_refrigerio()
    {
        var fecha = new DateOnly(2026, 11, 23);
        await using var app = new Aplicacion();
        using var admin = app.Cliente();
        var c = await app.SembrarAsync("M07-P", fecha);
        await IngresarAsync(admin, AdministradorCorreo);
        await ProgramarAsync(admin, c, c.Diu);
        await CargarAsync(admin, c, Linea(c.Pin, fecha, "07:00:00")
            + Linea(c.Pin, fecha, "17:21:00"));
        var ajusteId = await app.SembrarPendienteAsync(c);
        await RecalcularAsync(admin, c.Periodo);
        (await app.TareosAsync()).Single().MinutosTrabajados.ShouldBe(576);
        using var coordinador = app.Cliente();
        await IngresarAsync(coordinador, Correo);
        var rechazo = await PostAsync(coordinador, "/AjustesRefrigerio/Resolver",
            ("id", Id(ajusteId)), ("aprueba", "false"),
            ("motivo", "No acreditado"), ("periodoId", Id(c.Periodo)));
        rechazo.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await RecalcularAsync(admin, c.Periodo);
        (await app.TareosAsync()).Single().MinutosTrabajados.ShouldBe(576);
        await app.ComprobarMarcasAsync(c, 2);
        await app.ComprobarIntegridadAsync();
    }

    [Fact]
    public async Task M07_M06_snapshot_antes_del_primer_calculo()
    {
        var fecha = new DateOnly(2026, 11, 23);
        await using var app = new Aplicacion();
        using var web = app.Cliente();
        var c = await app.SembrarAsync("M07-M06", fecha);
        await IngresarAsync(web, AdministradorCorreo);
        await ProgramarAsync(web, c, c.Diu);
        await CargarAsync(web, c, Linea(c.Pin, fecha, "07:00:00") + Linea(c.Pin, fecha, "17:21:00"));
        var r = await PostAsync(web, "/AjustesRefrigerio/Registrar",
            ("TrabajadorId", Id(c.Trabajador)), ("Fecha", Fecha(fecha)),
            ("MinutosDescuentoCorregido", "0"), ("Motivo", "Refrigerio no tomado"),
            ("periodoId", Id(c.Periodo)));
        r.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await RecalcularAsync(web, c.Periodo);
        var t = (await app.TareosAsync()).Single();
        t.MinutosTrabajados.ShouldBe(621);
        var snapshot = await app.SnapshotAsync();
        snapshot.ShouldBe(45);
        (await app.RequiereRevisionAsync()).ShouldBeFalse();
        var ajuste = await app.AjusteAsync();
        ajuste.Estado.ShouldBe(EstadoAjusteRefrigerio.Aprobado);
        ajuste.ResueltaPorUsuario.ShouldBe(AdministradorCorreo);
        ajuste.TurnoIdAlAprobar.ShouldBe(c.Diu);
        ajuste.EntradaRealAlAprobar.ShouldBe(fecha.ToDateTime(new TimeOnly(7, 0)));
        ajuste.SalidaRealAlAprobar.ShouldBe(fecha.ToDateTime(new TimeOnly(17, 21)));
        (await app.AuditoriasAjusteAsync()).ShouldBeGreaterThan(0);
        await RecalcularAsync(web, c.Periodo);
        (await app.TareosAsync()).Single().MinutosTrabajados.ShouldBe(621);
        await app.ComprobarMarcasAsync(c, 2);
        await app.ComprobarIntegridadAsync();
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
        { ("plantaId", Id(c.Planta)), ("turnoId", Id(turno)), ("fechaEfectiva", Fecha(efectiva ?? c.Dia)) };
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

    private sealed record Caso(Aplicacion App, DateOnly Dia, long Trabajador, long Planta, long Equipo, long Diu,
        long Noc, long Periodo, string Pin);

    private sealed class Aplicacion : WebApplicationFactory<Program>
    {
        private string? ruta;
        public HttpClient Cliente() => CreateClient(new WebApplicationFactoryClientOptions
        { AllowAutoRedirect = false, HandleCookies = true });

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            ruta ??= Path.Combine(Path.GetTempPath(), $"control-marcacion-m07-{Guid.NewGuid():N}.db");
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

        public async Task<Caso> SembrarAsync(string codigo, DateOnly dia)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var planta = await db.Plantas.SingleAsync(p => p.Codigo == "025");
            var equipo = await db.EquiposMarcador.SingleAsync(e => e.Codigo == "TUMI-01");
            var diu = await db.Turnos.SingleAsync(t => t.Codigo == "DIU");
            var noc = await db.Turnos.SingleAsync(t => t.Codigo == "NOC");
            var puesto = await db.Puestos.Where(p => p.Activo && (p.EmpresaId == null || p.EmpresaId == planta.EmpresaId))
                .OrderBy(p => p.Id).FirstAsync();
            var numero = codigo switch { "M07-01" => "49000701", "M07-02" => "49000702",
                "M07-03" => "49000703", _ => "49000704" };
            var persona = new Trabajador
            {
                TipoDocumentoId = 1, NumeroDocumento = numero, ApellidoPaterno = "FICTICIO",
                ApellidoMaterno = "M07", Nombres = codigo, Sexo = Sexo.Masculino,
                EmpresaId = planta.EmpresaId, TipoPlanilla = TipoPlanilla.Obrero,
                PlantaId = planta.Id, PuestoId = puesto.Id, FechaIngreso = new DateOnly(2026, 1, 1)
            };
            persona.AbrirVinculo("m07-fixture");
            var periodo = new Periodo { Codigo = codigo, Nombre = codigo, FechaInicio = dia, FechaFin = dia };
            db.AddRange(persona, periodo);
            await db.SaveChangesAsync();
            var pin = codigo switch { "M07-01" => "9701", "M07-02" => "9702",
                "M07-03" => "9703", _ => "9704" };
            db.AsignacionesMarcador.Add(new AsignacionMarcador
            { TrabajadorId = persona.Id, EquipoId = equipo.Id, IdMarcador = pin, FechaInicio = new DateOnly(2026, 1, 1) });
            await db.SaveChangesAsync();
            var usuarios = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var admin = new ApplicationUser
            { UserName = AdministradorCorreo, Email = AdministradorCorreo, EmailConfirmed = true,
              NombreCompleto = "Administrador M07" };
            (await usuarios.CreateAsync(admin, "WebMvc2026")).Succeeded.ShouldBeTrue();
            (await usuarios.AddToRoleAsync(admin, RolesSistema.Administrador)).Succeeded.ShouldBeTrue();
            db.UsuariosPlanta.Add(new UsuarioPlanta { UsuarioId = admin.Id, PlantaId = planta.Id });
            await db.SaveChangesAsync();
            return new Caso(this, dia, persona.Id, planta.Id, equipo.Id, diu.Id, noc.Id, periodo.Id, pin);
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
        public async Task<int?> SnapshotAsync() { using var scope = Services.CreateScope(); return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().AjustesRefrigerio.AsNoTracking().Select(x => x.MinutosDescuentoAutomatico).SingleAsync(); }
        public async Task<TimeOnly?> VentanaRefrigerioNocAsync() { using var scope = Services.CreateScope(); return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().Turnos.AsNoTracking().Where(x => x.Codigo == "NOC").Select(x => x.HoraInicioRefrigerio).SingleAsync(); }
        public async Task AbrirVersionNocConVentanaAsync(DateOnly fecha)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var turno = await db.Turnos.SingleAsync(x => x.Codigo == "NOC");
            var previa = await db.VersionesTurno.SingleAsync(x => x.TurnoId == turno.Id
                && x.FechaInicio <= fecha && (x.FechaFin == null || x.FechaFin >= fecha));
            previa.FechaFin = fecha.AddDays(-1);
            var nueva = VersionTurno.De(turno, fecha, "m07-fixture");
            nueva.HoraInicioRefrigerio = new TimeOnly(21, 30);
            nueva.HoraFinRefrigerio = new TimeOnly(22, 15);
            db.VersionesTurno.Add(nueva);
            await db.SaveChangesAsync();
            (await db.VersionesTurno.AsNoTracking().SingleAsync(x => x.Id == previa.Id))
                .FechaFin.ShouldBe(fecha.AddDays(-1));
        }
        public async Task<bool> RequiereRevisionAsync() { using var scope = Services.CreateScope(); return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().AjustesRefrigerio.AsNoTracking().Select(x => x.RequiereRevision).SingleAsync(); }
        public async Task<AjusteRefrigerio> AjusteAsync() { using var scope = Services.CreateScope(); return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().AjustesRefrigerio.AsNoTracking().SingleAsync(); }
        public async Task<int> AuditoriasAjusteAsync() { using var scope = Services.CreateScope(); var filas = await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().RegistrosAuditoria.AsNoTracking().Select(x => x.Tabla).ToListAsync(); return filas.Count(x => x.Contains("ajuste", StringComparison.OrdinalIgnoreCase)); }
        public async Task ComprobarIntegridadAsync()
        {
            await using var conexion = new SqliteConnection($"Data Source={ruta}");
            await conexion.OpenAsync();
            await using var comando = conexion.CreateCommand();
            comando.CommandText = "PRAGMA quick_check";
            (await comando.ExecuteScalarAsync()).ShouldBe("ok");
            comando.CommandText = "PRAGMA foreign_key_check";
            await using var filas = await comando.ExecuteReaderAsync();
            (await filas.ReadAsync()).ShouldBeFalse();
        }
        public async Task<long> SembrarPendienteAsync(Caso c)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var ajuste = new AjusteRefrigerio
            {
                TrabajadorId = c.Trabajador, PeriodoId = c.Periodo, Fecha = c.Dia,
                MinutosDescuentoCorregido = 0, Estado = EstadoAjusteRefrigerio.Solicitado,
                Motivo = "Refrigerio no tomado", RegistradoPorUsuario = AdministradorCorreo,
                RegistradoEn = DateTime.Now, CreadoPor = AdministradorCorreo
            };
            db.AjustesRefrigerio.Add(ajuste);
            await db.SaveChangesAsync();
            return ajuste.Id;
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

