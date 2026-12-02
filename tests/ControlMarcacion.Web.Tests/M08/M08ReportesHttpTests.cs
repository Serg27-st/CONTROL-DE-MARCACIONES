using System.Globalization;
using System.Net;
using System.Net.Mime;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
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

namespace ControlMarcacion.Web.Tests.M08;

public sealed class M08ReportesHttpTests
{
    private const string Coordinador = "coordinador.m08@gca.local";
    private const string Restringido = "restringido.m08@gca.local";

    [Fact]
    public async Task M08_01_resumen_concilia_horas_y_xlsx()
    {
        await using var app = new Aplicacion();
        using var web = app.Cliente();
        var c = await app.SembrarAsync(sueldoNocturno: true);
        await IngresarAsync(web, Coordinador);
        var html = await web.GetStringAsync(Ruta("Resumen", c));
        html.ShouldContain("RESUMEN", Case.Insensitive);
        html.ShouldNotContain("No hay tareo calculado");
        html.ShouldContain("Extra 100%");
        html.ShouldContain("Trabajadas");
        var libro = await ExcelAsync(web, Ruta("ExportarResumen", c));
        using (libro)
        {
            var hoja = libro.Worksheets.Single();
            hoja.Name.ShouldBe("Resumen de tareo");
            var tareos = await app.TareosAsync();
            var datos = Enumerable.Range(9, 4).Select(f => new
            {
                Normal = hoja.Cell(f, 14).GetDouble(),
                He25 = hoja.Cell(f, 15).GetDouble(),
                He35 = hoja.Cell(f, 16).GetDouble(),
                Noc = hoja.Cell(f, 17).GetDouble(),
                He100 = hoja.Cell(f, 21).GetDouble(),
                Trabajadas = hoja.Cell(f, 22).GetDouble()
            }).ToList();
            datos.Sum(x => x.Normal).ShouldBe(tareos.Sum(x => x.MinutosOrdinarios) / 60d);
            datos.Sum(x => x.He25).ShouldBe(tareos.Sum(x => x.MinutosExtra25) / 60d);
            datos.Sum(x => x.He35).ShouldBe(tareos.Sum(x => x.MinutosExtra35) / 60d);
            datos.Sum(x => x.Noc).ShouldBe(tareos.Sum(x => x.MinutosNocturnos) / 60d);
            datos.Sum(x => x.He100).ShouldBe(tareos.Sum(x =>
                x.MinutosTrabajados - x.MinutosOrdinarios - x.MinutosExtra25 - x.MinutosExtra35) / 60d);
            datos.Count(x => x.He100 == 9.6d).ShouldBe(1);
            datos.Count(x => x.He100 == 0d).ShouldBe(3);
            var horasTrabajadas = tareos.Sum(x => x.MinutosTrabajados) / 60d;
            datos.Sum(x => x.Trabajadas).ShouldBe(horasTrabajadas);
            hoja.Cell(8, 21).GetString().ShouldContain("100%");
            hoja.Cell(8, 22).GetString().ShouldContain("trabajadas", Case.Insensitive);
            hoja.Cell(13, 21).GetDouble().ShouldBe(9.6d);
            hoja.Cell(13, 22).GetDouble().ShouldBe(38.4d);
            Enumerable.Range(9, 4).All(f => hoja.Cell(f, 19).IsEmpty()
                && hoja.Cell(f, 20).IsEmpty()).ShouldBeTrue();
        }
    }

    [Fact]
    public async Task M08_02_tareo_final_cuatro_hojas_movilidades()
    {
        await using var app = new Aplicacion();
        using var web = app.Cliente();
        var c = await app.SembrarAsync(sueldoNocturno: true);
        await IngresarAsync(web, Coordinador);
        var libro = await ExcelAsync(web, Ruta("ExportarTareoFinal", c));
        using (libro)
        {
            libro.Worksheets.Count.ShouldBe(4);
            var hoja = libro.Worksheet("Tareo");
            hoja.Cell(6, 57).IsEmpty().ShouldBeFalse();
            hoja.Cell(4, 58).IsEmpty().ShouldBeTrue();
            var tareos = await app.TareosAsync();
            Enumerable.Range(7, 4).Sum(f => hoja.Cell(f, 30).GetDouble())
                .ShouldBe(tareos.Sum(x => x.MinutosOrdinarios) / 60d);
            Enumerable.Range(7, 4).Sum(f => hoja.Cell(f, 31).GetDouble())
                .ShouldBe(tareos.Sum(x => x.MinutosExtra25) / 60d);
            Enumerable.Range(7, 4).Sum(f => hoja.Cell(f, 32).GetDouble())
                .ShouldBe(tareos.Sum(x => x.MinutosExtra35) / 60d);
            Enumerable.Range(7, 4).Sum(f => hoja.Cell(f, 33).GetDouble())
                .ShouldBe(tareos.Sum(x => x.MinutosTrabajados - x.MinutosOrdinarios
                    - x.MinutosExtra25 - x.MinutosExtra35) / 60d);
            Enumerable.Range(7, 4).Sum(f => hoja.Cell(f, 34).GetDouble()).ShouldBe(12d);
            Enumerable.Range(7, 4).All(f => hoja.Cell(f, 39).IsEmpty()
                || hoja.Cell(f, 39).GetDouble() == 0d).ShouldBeTrue();
        }
    }

    [Fact]
    public async Task M08_03_nocturno_sin_sueldo_resumen_y_exportacion()
    {
        await using var app = new Aplicacion();
        using var web = app.Cliente();
        var c = await app.SembrarAsync(sueldoNocturno: false);
        await IngresarAsync(web, Coordinador);
        var html = await web.GetStringAsync(Ruta("Resumen", c));
        html.ShouldNotContain("No hay tareo calculado");
        html.ShouldContain("NOCTURNO");
        using var resumen = await ExcelAsync(web, Ruta("ExportarResumen", c));
        resumen.Worksheets.Single().Cell(9, 19).IsEmpty().ShouldBeTrue();
        using var final = await ExcelAsync(web, Ruta("ExportarTareoFinal", c));
        final.Worksheets.Count.ShouldBe(4);
        final.Worksheet("Tareo").Cell(7, 2).GetString().ShouldNotBeNullOrWhiteSpace();
        (await app.TareosAsync()).Count.ShouldBe(4);
    }

    [Fact]
    public async Task M08_04_filtros_acceso_y_tareo_desactualizado()
    {
        await using var app = new Aplicacion();
        using var anonimo = app.Cliente();
        var c = await app.SembrarAsync(sueldoNocturno: true);
        (await anonimo.GetAsync(Ruta("Resumen", c))).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        using var web = app.Cliente();
        await IngresarAsync(web, Restringido);
        var html = await web.GetStringAsync(Ruta("Resumen", c, c.Planta));
        html.ShouldContain("Tumi", Case.Insensitive);
        html.ShouldContain("TRABAJADOR");
        using var otro = await ExcelAsync(web, Ruta("ExportarResumen", c, c.OtraPlanta));
        var datos = otro.Worksheets.Single();
        Enumerable.Range(9, 4).All(f => datos.Cell(f, 1).IsEmpty()).ShouldBeTrue();
        await app.DesactualizarAsync();
        using var global = app.Cliente();
        await IngresarAsync(global, Coordinador);
        var viejo = await global.GetStringAsync(Ruta("Resumen", c, c.Planta));
        System.Net.WebUtility.HtmlDecode(viejo).ShouldContain("Requiere recálculo");
        (await app.TareosAsync()).Count.ShouldBe(4);
    }

    private static string Ruta(string accion, Caso c, long? planta = null) =>
        $"/Reportes/{accion}?Alcance=Periodo&PeriodoId={c.Periodo}" +
        (planta is null ? "" : $"&PlantaId={planta}");

    private static async Task<XLWorkbook> ExcelAsync(HttpClient web, string ruta)
    {
        var r = await web.GetAsync(ruta);
        r.StatusCode.ShouldBe(HttpStatusCode.OK);
        r.Content.Headers.ContentType!.MediaType.ShouldBe("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        return new XLWorkbook(new MemoryStream(await r.Content.ReadAsByteArrayAsync()));
    }

    private static async Task IngresarAsync(HttpClient web, string correo)
    {
        var html = await web.GetStringAsync("/Cuenta/Ingresar");
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        token.ShouldNotBeNullOrWhiteSpace();
        var r = await web.PostAsync("/Cuenta/Ingresar", new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", System.Net.WebUtility.HtmlDecode(token)),
            new("Correo", correo), new("Clave", "WebMvc2026"), new("Recordarme", "false")
        ]));
        r.StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    private sealed record Caso(long Periodo, long Planta, long OtraPlanta);

    private sealed class Aplicacion : WebApplicationFactory<Program>
    {
        private string? ruta;
        public HttpClient Cliente() => CreateClient(new WebApplicationFactoryClientOptions
        { AllowAutoRedirect = false, HandleCookies = true });

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            ruta ??= Path.Combine(Path.GetTempPath(), $"control-marcacion-m08-{Guid.NewGuid():N}.db");
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:BaseDatos"] = $"Data Source={ruta}",
                ["Seguridad:AdminCorreo"] = Coordinador, ["Seguridad:AdminClave"] = "WebMvc2026",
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

        public async Task<Caso> SembrarAsync(bool sueldoNocturno)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var planta = await db.Plantas.SingleAsync(x => x.Codigo == "025");
            var otra = await db.Plantas.Where(x => x.Id != planta.Id).OrderBy(x => x.Id).FirstAsync();
            var equipo = await db.EquiposMarcador.SingleAsync(x => x.Codigo == "TUMI-01");
            var puesto = await db.Puestos.Where(x => x.Activo &&
                (x.EmpresaId == null || x.EmpresaId == planta.EmpresaId)).OrderBy(x => x.Id).FirstAsync();
            var periodo = new Periodo { Codigo = "M08-T", Nombre = "M08 temporal",
                FechaInicio = new DateOnly(2026, 11, 23), FechaFin = new DateOnly(2026, 11, 29) };
            db.Periodos.Add(periodo);
            await db.SaveChangesAsync();
            var fechas = new[] { new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 24),
                new DateOnly(2026, 11, 28), new DateOnly(2026, 11, 29) };
            var minutos = new[] { (576, 0, 0, 0, 0), (576, 0, 0, 0, 441),
                (0, 120, 456, 0, 0), (0, 0, 0, 576, 0) };
            for (var i = 0; i < 4; i++)
            {
                var trabajador = new Trabajador
                {
                    TipoDocumentoId = 1, NumeroDocumento = $"4900080{i + 1}",
                    ApellidoPaterno = "FICTICIO", ApellidoMaterno = "M08",
                    Nombres = i == 1 ? "NOCTURNO" : $"TRABAJADOR{i + 1}", Sexo = Sexo.Masculino,
                    EmpresaId = planta.EmpresaId, TipoPlanilla = TipoPlanilla.Obrero,
                    PlantaId = planta.Id, PuestoId = puesto.Id,
                    FechaIngreso = new DateOnly(2026, 1, 1)
                };
                trabajador.AbrirVinculo("m08-fixture");
                db.Trabajadores.Add(trabajador);
                await db.SaveChangesAsync();
                db.AsignacionesMarcador.Add(new AsignacionMarcador
                { TrabajadorId = trabajador.Id, EquipoId = equipo.Id, IdMarcador = $"980{i + 1}",
                    FechaInicio = new DateOnly(2026, 1, 1) });
                if (sueldoNocturno || i != 1)
                    db.AsignacionesSueldo.Add(new AsignacionSueldo
                    { TrabajadorId = trabajador.Id, SueldoBasicoMensual = 1700m,
                      FechaInicio = new DateOnly(2026, 1, 1) });
                var m = minutos[i];
                db.TareosDiarios.Add(new TareoDiario
                {
                    PeriodoId = periodo.Id, TrabajadorId = trabajador.Id, Fecha = fechas[i],
                    EntradaReal = fechas[i].ToDateTime(new TimeOnly(i == 1 ? 19 : 7, 0)),
                    SalidaReal = (i == 1 ? fechas[i].AddDays(1) : fechas[i])
                        .ToDateTime(new TimeOnly(i == 1 ? 5 : 17, 21)),
                    MinutosTrabajados = 576, MinutosOrdinarios = m.Item1,
                    MinutosExtra25 = m.Item2, MinutosExtra35 = m.Item3,
                    MinutosNocturnos = m.Item5, Estado = EstadoTareo.Puntual,
                    TipoDiaNoLaborable = i == 3 ? TipoDiaNoLaborable.DescansoSemanal : TipoDiaNoLaborable.Ninguno,
                    CalculadoEn = DateTime.Now.AddMinutes(1)
                });
                await db.SaveChangesAsync();
            }
            var usuarios = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var restringido = new ApplicationUser
            { UserName = Restringido, Email = Restringido, EmailConfirmed = true,
                NombreCompleto = "Coordinador restringido M08" };
            (await usuarios.CreateAsync(restringido, "WebMvc2026")).Succeeded.ShouldBeTrue();
            (await usuarios.AddToRoleAsync(restringido, RolesSistema.Coordinador)).Succeeded.ShouldBeTrue();
            db.UsuariosPlanta.Add(new UsuarioPlanta { UsuarioId = restringido.Id, PlantaId = planta.Id });
            await db.SaveChangesAsync();
            return new Caso(periodo.Id, planta.Id, otra.Id);
        }

        public async Task<List<TareoDiario>> TareosAsync()
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().TareosDiarios
                .AsNoTracking().OrderBy(x => x.Fecha).ToListAsync();
        }

        public async Task DesactualizarAsync()
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var tareo = await db.TareosDiarios.OrderBy(x => x.Id).FirstAsync();
            tareo.CalculadoEn = new DateTime(2000, 1, 1);
            var asignacion = await db.AsignacionesMarcador.OrderBy(x => x.Id).FirstAsync();
            asignacion.IdMarcador = "9899";
            await db.SaveChangesAsync();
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
