using System.Globalization;
using System.Net;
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

namespace ControlMarcacion.Web.Tests.Solicitudes;

/// <summary>
/// Prueba funcional de extremo a extremo, por HTTP, de la interfaz de justificación
/// grupal por movilidad empresarial (FASE 2): reproduce el escenario de los cinco
/// trabajadores a través de las pantallas reales (<c>/Solicitudes/JustificarGrupal</c> →
/// <c>RevisarJustificacionGrupal</c> → <c>ConfirmarJustificacionGrupal</c>), no llamando al
/// servicio de aplicación directamente. Base de datos SQLite temporal y aislada, borrada al
/// terminar — nunca la del sistema real.
/// </summary>
public sealed class JustificacionGrupalMovilidadMvcTests
{
    private static readonly DateOnly Dia = new(2026, 11, 23);
    private const string Correo = "coordinador.jgm@gca.local";
    private const string AdministradorCorreo = "administrador.jgm@gca.local";

    [Fact]
    public async Task Cinco_trabajadores_se_justifican_por_movilidad_desde_la_interfaz_web_sin_afectar_al_sexto()
    {
        await using var app = new Aplicacion();
        using var admin = app.Cliente();
        var c = await app.SembrarAsync("JGM-01", Dia, cantidadGrupo: 5, conAjeno: true);
        await IngresarAsync(admin, AdministradorCorreo);

        var contenido = string.Concat(c.Trabajadores
            .Select(t => Linea(t.Pin, Dia, "07:40:00") + Linea(t.Pin, Dia, "17:21:00")));
        await CargarAsync(admin, c, contenido);
        await RecalcularAsync(admin, c.Periodo);

        // Antes de justificar: los seis llegaron tarde por igual.
        var antes = await app.TareosAsync();
        antes.Count.ShouldBe(6);
        antes.All(t => t.Estado == EstadoTareo.Tardanza && t.MinutosTardanza == 40).ShouldBeTrue();
        antes.All(t => t.MinutosTrabajados == 621 - 40 - 45).ShouldBeTrue();

        var tipo = await PostAsync(admin, "/TiposAusencia/Guardar",
            ("Datos.Codigo", "MOVJGM"), ("Datos.Nombre", "Movilidad empresarial JGM"),
            ("Datos.Comportamiento", "5"), ("Datos.ComputaComoAsistencia", "true"),
            ("Datos.EsPorHoras", "true"), ("Datos.Activo", "true"));
        tipo.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var movilidad = await app.TipoAusenciaAsync("MOVJGM");

        using var coordinador = app.Cliente();
        await IngresarAsync(coordinador, Correo);

        var grupo = c.Trabajadores.Take(5).ToList();
        var ajeno = c.Trabajadores[5];

        // 1) GET del formulario: la pantalla real, no el servicio.
        var formulario = await coordinador.GetStringAsync("/Solicitudes/JustificarGrupal");
        formulario.ShouldContain("Justificación grupal por movilidad empresarial");

        // 2) Revisar: arma el resumen con los nombres ya resueltos y pide confirmación.
        var camposRevisar = new List<(string, string)>
        {
            ("Fecha", Fecha(Dia)), ("TipoAusenciaId", Id(movilidad.Id)),
            ("HoraInicio", "07:00"), ("HoraFin", "07:40"),
            ("Motivo", "La movilidad contratada llegó 40 minutos tarde.")
        };
        camposRevisar.AddRange(grupo.Select(t => ("TrabajadorIds", Id(t.TrabajadorId))));

        var revision = await PostAsync(coordinador, "/Solicitudes/RevisarJustificacionGrupal",
            camposRevisar.ToArray());
        revision.StatusCode.ShouldBe(HttpStatusCode.OK);
        var paginaRevision = await revision.Content.ReadAsStringAsync();
        paginaRevision.ShouldContain("Trabajadores afectados (5)");
        foreach (var t in grupo)
        {
            paginaRevision.ShouldContain(t.Nombre);
        }
        paginaRevision.ShouldNotContain(ajeno.Nombre);

        // 3) Confirmar: una sola operación, todo o nada, vía JustificarGrupalAsync.
        var token = Extraer(paginaRevision, "__RequestVerificationToken");
        var camposConfirmar = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", token),
            new("Fecha", Fecha(Dia)), new("TipoAusenciaId", Id(movilidad.Id)),
            new("HoraInicio", "07:00"), new("HoraFin", "07:40"),
            new("Motivo", "La movilidad contratada llegó 40 minutos tarde.")
        };
        camposConfirmar.AddRange(grupo.Select(t => new KeyValuePair<string, string>("TrabajadorIds", Id(t.TrabajadorId))));
        var confirmacion = await coordinador.PostAsync(
            "/Solicitudes/ConfirmarJustificacionGrupal", new FormUrlEncodedContent(camposConfirmar));
        confirmacion.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await coordinador.GetStringAsync(confirmacion.Headers.Location))
            .ShouldContain("5 trabajador(es) justificado(s)");

        await RecalcularAsync(admin, c.Periodo);

        // Verificaciones de negocio, sobre la base real:
        var despues = await app.TareosAsync();
        foreach (var t in grupo)
        {
            var dia = despues.Single(x => x.TrabajadorId == t.TrabajadorId);
            dia.Estado.ShouldBe(EstadoTareo.Puntual);
            dia.MinutosTardanza.ShouldBe(0);
            dia.MinutosTrabajados.ShouldBe(621 - 45); // los 40 min recuperados, ni uno más.
            dia.EntradaReal.ShouldBe(new DateTime(2026, 11, 23, 7, 40, 0)); // la marca real, intacta.
            dia.SalidaReal.ShouldBe(new DateTime(2026, 11, 23, 17, 21, 0));
            dia.Observacion.ShouldNotBeNull();
            dia.Observacion.ShouldContain("MOVILIDAD", Case.Insensitive);
        }

        // El sexto, ajeno al grupo, sigue exactamente como estaba.
        var diaAjeno = despues.Single(x => x.TrabajadorId == ajeno.TrabajadorId);
        diaAjeno.Estado.ShouldBe(EstadoTareo.Tardanza);
        diaAjeno.MinutosTardanza.ShouldBe(40);
        diaAjeno.MinutosTrabajados.ShouldBe(621 - 40 - 45);

        // Quién autorizó queda registrado.
        var justificaciones = await app.JustificacionesAsync();
        justificaciones.Count.ShouldBe(5);
        justificaciones.All(j => j.Estado == EstadoJustificacion.Aprobada).ShouldBeTrue();
        justificaciones.All(j => j.RegistradoPorUsuario == Correo || j.ResueltaPorUsuario == Correo)
            .ShouldBeTrue();
        justificaciones.Select(j => j.TrabajadorId).OrderBy(x => x)
            .ShouldBe(grupo.Select(t => t.TrabajadorId).OrderBy(x => x));

        await app.ComprobarMarcasAsync(c, 12);
    }

    [Fact]
    public async Task Un_trabajador_con_justificacion_incompatible_bloquea_a_todo_el_grupo()
    {
        await using var app = new Aplicacion();
        using var admin = app.Cliente();
        var c = await app.SembrarAsync("JGM-02", Dia, cantidadGrupo: 3, conAjeno: false);
        await IngresarAsync(admin, AdministradorCorreo);

        var contenido = string.Concat(c.Trabajadores
            .Select(t => Linea(t.Pin, Dia, "07:40:00") + Linea(t.Pin, Dia, "17:21:00")));
        await CargarAsync(admin, c, contenido);
        await RecalcularAsync(admin, c.Periodo);

        var tipo = await PostAsync(admin, "/TiposAusencia/Guardar",
            ("Datos.Codigo", "MOVJGM2"), ("Datos.Nombre", "Movilidad empresarial JGM2"),
            ("Datos.Comportamiento", "5"), ("Datos.ComputaComoAsistencia", "true"),
            ("Datos.EsPorHoras", "true"), ("Datos.Activo", "true"));
        tipo.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var movilidad = await app.TipoAusenciaAsync("MOVJGM2");

        // El tercer trabajador ya tiene una justificación manual ese mismo día: bloquea el
        // índice único (trabajador, fecha) y por lo tanto a todo el grupo.
        var conflictivo = c.Trabajadores[2];
        await app.InsertarJustificacionManualAsync(conflictivo.TrabajadorId, Dia);

        using var coordinador = app.Cliente();
        await IngresarAsync(coordinador, Correo);

        var campos = new List<(string, string)>
        {
            ("Fecha", Fecha(Dia)), ("TipoAusenciaId", Id(movilidad.Id)),
            ("HoraInicio", "07:00"), ("HoraFin", "07:40"),
            ("Motivo", "Movilidad tardía, caso con conflicto.")
        };
        campos.AddRange(c.Trabajadores.Select(t => ("TrabajadorIds", Id(t.TrabajadorId))));

        var revision = await PostAsync(coordinador, "/Solicitudes/RevisarJustificacionGrupal", campos.ToArray());
        revision.StatusCode.ShouldBe(HttpStatusCode.OK);
        var paginaRevision = await revision.Content.ReadAsStringAsync();

        var token = Extraer(paginaRevision, "__RequestVerificationToken");
        var camposConfirmar = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", token),
            new("Fecha", Fecha(Dia)), new("TipoAusenciaId", Id(movilidad.Id)),
            new("HoraInicio", "07:00"), new("HoraFin", "07:40"),
            new("Motivo", "Movilidad tardía, caso con conflicto.")
        };
        camposConfirmar.AddRange(c.Trabajadores.Select(t => new KeyValuePair<string, string>("TrabajadorIds", Id(t.TrabajadorId))));

        var confirmacion = await coordinador.PostAsync(
            "/Solicitudes/ConfirmarJustificacionGrupal", new FormUrlEncodedContent(camposConfirmar));

        // No redirige: se queda en la misma pantalla con el motivo del rechazo.
        confirmacion.StatusCode.ShouldBe(HttpStatusCode.OK);
        var cuerpo = await confirmacion.Content.ReadAsStringAsync();
        cuerpo.ShouldContain(conflictivo.Nombre);

        // Todo o nada: ninguno del grupo quedó justificado, incluidos los dos sin conflicto.
        var justificaciones = await app.JustificacionesAsync();
        justificaciones.Count.ShouldBe(1); // solo la manual preexistente del tercero.
        justificaciones.Single().TrabajadorId.ShouldBe(conflictivo.TrabajadorId);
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
        var token = Token(await web.GetStringAsync("/Solicitudes/JustificarGrupal"));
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

    private static async Task<ImportacionMarcador> CargarAsync(HttpClient web, Caso c, string contenido)
    {
        var token = Token(await web.GetStringAsync("/Marcaciones"));
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(token), "__RequestVerificationToken");
        form.Add(new StringContent(Id(c.Planta)), "plantaId");
        form.Add(new StringContent(Id(c.Equipo)), "equipoId");
        form.Add(new ByteArrayContent(System.Text.Encoding.ASCII.GetBytes(contenido)), "archivo", "jgm.txt");
        var r = await web.PostAsync("/Marcaciones/Cargar", form);
        r.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        r.Headers.Location!.OriginalString.ShouldContain("/Marcaciones/Resultado");
        var id = long.Parse(
            Regex.Match(r.Headers.Location.OriginalString, @"(?:/|id=)(\d+)(?:\D|$)").Groups[1].Value,
            CultureInfo.InvariantCulture);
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

    private sealed record TrabajadorCaso(long TrabajadorId, string Pin, string Nombre);

    private sealed record Caso(Aplicacion App, List<TrabajadorCaso> Trabajadores, long Planta, long Equipo, long Periodo);

    private sealed class Aplicacion : WebApplicationFactory<Program>
    {
        private string? ruta;

        public HttpClient Cliente() => CreateClient(new WebApplicationFactoryClientOptions
        { AllowAutoRedirect = false, HandleCookies = true });

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            ruta ??= Path.Combine(Path.GetTempPath(), $"control-marcacion-jgm-{Guid.NewGuid():N}.db");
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

        public async Task<Caso> SembrarAsync(string codigo, DateOnly fin, int cantidadGrupo, bool conAjeno)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var planta = await db.Plantas.SingleAsync(p => p.Codigo == "025");
            var equipo = await db.EquiposMarcador.SingleAsync(e => e.Codigo == "TUMI-01");
            var diu = await db.Turnos.SingleAsync(t => t.Codigo == "DIU");
            var puesto = await db.Puestos
                .Where(p => p.Activo && (p.EmpresaId == null || p.EmpresaId == planta.EmpresaId))
                .OrderBy(p => p.Id).FirstAsync();

            var periodo = new Periodo
            { Codigo = codigo, Nombre = codigo, FechaInicio = Dia, FechaFin = fin };
            db.Periodos.Add(periodo);

            var total = cantidadGrupo + (conAjeno ? 1 : 0);
            var trabajadores = new List<TrabajadorCaso>();

            for (var i = 1; i <= total; i++)
            {
                var numero = $"{codigo.Replace("-", "", StringComparison.Ordinal)}{i:00}";
                var persona = new Trabajador
                {
                    TipoDocumentoId = 1, NumeroDocumento = numero, ApellidoPaterno = $"GRUPO{i}",
                    ApellidoMaterno = codigo.Replace("-", "", StringComparison.Ordinal),
                    Nombres = $"Trabajador {i}", Sexo = Sexo.Masculino,
                    EmpresaId = planta.EmpresaId, TipoPlanilla = TipoPlanilla.Obrero,
                    PlantaId = planta.Id, PuestoId = puesto.Id, FechaIngreso = new DateOnly(2026, 1, 1)
                };
                persona.AbrirVinculo($"{codigo}-fixture");
                db.Add(persona);
                await db.SaveChangesAsync();

                var pin = $"{codigo.Replace("-", "", StringComparison.Ordinal)}{i:00}";
                db.AsignacionesMarcador.Add(new AsignacionMarcador
                {
                    TrabajadorId = persona.Id, EquipoId = equipo.Id, IdMarcador = pin,
                    FechaInicio = new DateOnly(2026, 1, 1)
                });
                db.AsignacionesTurno.Add(new AsignacionTurno
                {
                    TrabajadorId = persona.Id, TurnoId = diu.Id, FechaInicio = new DateOnly(2026, 1, 1)
                });
                await db.SaveChangesAsync();

                // Mismo formato que ServicioSolicitudes.TrabajadoresAsync: "Apellidos, Nombres".
                trabajadores.Add(new TrabajadorCaso(
                    persona.Id, pin,
                    $"{persona.ApellidoPaterno} {persona.ApellidoMaterno}, {persona.Nombres}"));
            }

            var usuarios = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var admin = new ApplicationUser
            {
                UserName = AdministradorCorreo, Email = AdministradorCorreo, EmailConfirmed = true,
                NombreCompleto = "Administrador JGM"
            };
            (await usuarios.CreateAsync(admin, "WebMvc2026")).Succeeded.ShouldBeTrue();
            (await usuarios.AddToRoleAsync(admin, RolesSistema.Administrador)).Succeeded.ShouldBeTrue();
            db.UsuariosPlanta.Add(new UsuarioPlanta { UsuarioId = admin.Id, PlantaId = planta.Id });

            // El coordinador ya existe: lo crea la propia aplicación al arrancar, a partir
            // de "Seguridad:AdminCorreo"/"Seguridad:AdminClave" (ver Aplicacion.ConfigureWebHost).
            await db.SaveChangesAsync();

            return new Caso(this, trabajadores, planta.Id, equipo.Id, periodo.Id);
        }

        public async Task InsertarJustificacionManualAsync(long trabajadorId, DateOnly fecha)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            db.Justificaciones.Add(new Justificacion
            {
                TrabajadorId = trabajadorId, Fecha = fecha, Tipo = TipoJustificacion.Tardanza,
                Origen = OrigenJustificacion.Manual, Estado = EstadoJustificacion.Aprobada,
                Motivo = "Justificación preexistente del conflicto", RegistradoPorUsuario = "fixture-jgm",
                MinutosJustificados = 10
            });
            await db.SaveChangesAsync();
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

        public async Task<TipoAusencia> TipoAusenciaAsync(string codigo)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().TiposAusencia
                .AsNoTracking().SingleAsync(x => x.Codigo == codigo);
        }

        public async Task ComprobarMarcasAsync(Caso c, int total)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var marcas = await db.MarcacionesCrudas.AsNoTracking().ToListAsync();
            marcas.Count.ShouldBe(total);
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            SqliteConnection.ClearAllPools();
            if (ruta is null)
            {
                return;
            }

            foreach (var file in new[] { ruta, $"{ruta}-wal", $"{ruta}-shm" })
            {
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }
        }
    }
}
