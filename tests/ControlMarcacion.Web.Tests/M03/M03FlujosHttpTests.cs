using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Auditoria;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Web.Tests.M03;

public sealed class M03FlujosHttpTests
{
    private static readonly DateOnly Dia = new(2026, 11, 27);
    private const string Fecha = "2026-11-27";

    [Fact]
    public async Task M03_01_periodo_invalido_solapado_corregido_y_tareo_http()
    {
        await using var app = new Aplicacion();
        using var cliente = app.Cliente();
        var baseCaso = await app.SembrarAsync("M03-01", conPeriodo: false);
        await IngresarAsync(cliente);

        var invalido = await GuardarPeriodoAsync(cliente, null, "M03-01", "Periodo M03-01", "2026-11-28", Fecha);
        invalido.StatusCode.ShouldBe(HttpStatusCode.OK);
        TextoError(await invalido.Content.ReadAsStringAsync()).ShouldContain("fecha de fin no puede ser anterior");
        (await app.ContarPeriodosAsync()).ShouldBe(0);

        var corregido = await GuardarPeriodoAsync(cliente, null, "M03-01", "Periodo M03-01", Fecha, Fecha);
        corregido.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var periodo = await app.PeriodoAsync("M03-01");
        periodo.ShouldBeGreaterThan(0);
        var solapado = await GuardarPeriodoAsync(cliente, null, "M03-01B", "Periodo superpuesto", Fecha, Fecha);
        solapado.StatusCode.ShouldBe(HttpStatusCode.OK);
        TextoError(await solapado.Content.ReadAsStringAsync()).ShouldContain("se solapa con otro periodo activo");
        (await app.ContarPeriodosAsync()).ShouldBe(1);

        await ProgramarAsync(cliente, baseCaso.Planta, baseCaso.Diu);
        await CargarAsync(cliente, baseCaso, nocturno: false);
        await RecalcularAsync(cliente, periodo);
        await app.VerificarTareoAsync(baseCaso.Trabajador, periodo, baseCaso.Diu, nocturno: false);
    }

    [Fact]
    public async Task M03_02_turno_invalido_corregido_y_tareo_diu_http()
    {
        await using var app = new Aplicacion();
        using var cliente = app.Cliente();
        var caso = await app.SembrarAsync("M03-02", conPeriodo: true);
        await IngresarAsync(cliente);

        var horarioInvalido = await GuardarTurnoAsync(cliente, caso.Planta, "07:00", "07:00", 45);
        horarioInvalido.StatusCode.ShouldBe(HttpStatusCode.OK);
        TextoError(await horarioInvalido.Content.ReadAsStringAsync()).ShouldContain("no pueden ser iguales");
        (await app.ContarTurnosAsync("M3D2")).ShouldBe(0);
        var refrigerioInvalido = await GuardarTurnoAsync(cliente, caso.Planta, "07:00", "17:21", 241);
        refrigerioInvalido.StatusCode.ShouldBe(HttpStatusCode.OK);
        TextoError(await refrigerioInvalido.Content.ReadAsStringAsync()).ShouldContain("refrigerio debe estar entre 0 y 240");
        (await app.ContarTurnosAsync("M3D2")).ShouldBe(0);

        var corregido = await GuardarTurnoAsync(cliente, caso.Planta, "07:00", "17:21", 45);
        corregido.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var turno = await app.TurnoAsync("M3D2");
        turno.ShouldBeGreaterThan(0);
        await ProgramarAsync(cliente, caso.Planta, turno);
        await CargarAsync(cliente, caso, nocturno: false);
        await RecalcularAsync(cliente, caso.Periodo);
        await app.VerificarTareoAsync(caso.Trabajador, caso.Periodo, turno, nocturno: false);
    }

    [Fact]
    public async Task M03_03_noc_cruza_medianoche_sin_duplicar_http()
    {
        await using var app = new Aplicacion();
        using var cliente = app.Cliente();
        var caso = await app.SembrarAsync("M03-03", conPeriodo: true);
        await IngresarAsync(cliente);
        await app.VerificarNocVigenteAsync(caso.Noc);

        await ProgramarAsync(cliente, caso.Planta, caso.Noc);
        await CargarAsync(cliente, caso, nocturno: true);
        await RecalcularAsync(cliente, caso.Periodo);
        await app.VerificarTareoAsync(caso.Trabajador, caso.Periodo, caso.Noc, nocturno: true);
    }

    [Fact]
    public async Task M03_04_cerrado_bloquea_reapertura_autorizada_y_recalculo_http()
    {
        await using var app = new Aplicacion();
        using var cliente = app.Cliente();
        var caso = await app.SembrarAsync("M03-04", conPeriodo: true);
        await IngresarAsync(cliente);
        await ProgramarAsync(cliente, caso.Planta, caso.Diu);
        await CargarAsync(cliente, caso, nocturno: false);
        await RecalcularAsync(cliente, caso.Periodo);
        await app.VerificarTareoAsync(caso.Trabajador, caso.Periodo, caso.Diu, nocturno: false);

        var cierre = await PostAsync(cliente, "/Periodos/Cerrar", ("id", caso.Periodo.ToString(CultureInfo.InvariantCulture)));
        cierre.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await app.VerificarEstadoPeriodoAsync(caso.Periodo, EstadoPeriodo.Cerrado, version: 1);
        var edicionCerrada = await GuardarPeriodoAsync(cliente, caso.Periodo, "M03-04", "Nombre cambiado", Fecha, Fecha);
        edicionCerrada.StatusCode.ShouldBe(HttpStatusCode.OK);
        TextoError(await edicionCerrada.Content.ReadAsStringAsync()).ShouldContain("está cerrado y no admite modificaciones");
        (await app.NombrePeriodoAsync(caso.Periodo)).ShouldBe("M03-04");
        var calculoCerrado = await PostAsync(cliente, "/Asistencia/Recalcular",
            ("periodoId", caso.Periodo.ToString(CultureInfo.InvariantCulture)));
        calculoCerrado.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await cliente.GetStringAsync(calculoCerrado.Headers.Location)).ShouldContain("cerrado");

        (await cliente.GetAsync($"/Periodos/Reabrir/{caso.Periodo}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var reapertura = await PostAsync(cliente, "/Periodos/Reabrir",
            ("Id", caso.Periodo.ToString(CultureInfo.InvariantCulture)),
            ("Motivo", "Corrección auditada M03-04"));
        reapertura.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await app.VerificarEstadoPeriodoAsync(caso.Periodo, EstadoPeriodo.Abierto, version: 2);
        var corregido = await GuardarPeriodoAsync(cliente, caso.Periodo, "M03-04", "M03-04 corregido", Fecha, Fecha);
        corregido.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await RecalcularAsync(cliente, caso.Periodo);
        await app.VerificarTareoAsync(caso.Trabajador, caso.Periodo, caso.Diu, nocturno: false);
        await app.VerificarReaperturaAsync(caso.Periodo);
    }

    private static async Task IngresarAsync(HttpClient cliente)
    {
        var token = Token(await cliente.GetStringAsync("/Cuenta/Ingresar"));
        var respuesta = await cliente.PostAsync("/Cuenta/Ingresar", new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", token), new("Correo", "coordinador.m03@gca.local"),
            new("Clave", "WebMvc2026"), new("Recordarme", "false")
        ]));
        respuesta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    private static async Task<HttpResponseMessage> GuardarPeriodoAsync(HttpClient cliente, long? id,
        string codigo, string nombre, string inicio, string fin)
    {
        (await cliente.GetAsync(id is null ? "/Periodos/Editar" : $"/Periodos/Editar/{id}"))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var campos = new List<(string, string)>
        {
            ("Datos.Codigo", codigo), ("Datos.Nombre", nombre),
            ("Datos.FechaInicio", inicio), ("Datos.FechaFin", fin), ("Datos.Activo", "true")
        };
        if (id is { } valor) campos.Add(("Datos.Id", valor.ToString(CultureInfo.InvariantCulture)));
        return await PostAsync(cliente, "/Periodos/Guardar", [.. campos]);
    }

    private static async Task<HttpResponseMessage> GuardarTurnoAsync(HttpClient cliente,
        long planta, string inicio, string fin, int refrigerio)
    {
        (await cliente.GetAsync("/Turnos/Editar")).StatusCode.ShouldBe(HttpStatusCode.OK);
        return await PostAsync(cliente, "/Turnos/Guardar",
            ("Datos.Codigo", "M3D2"), ("Datos.Nombre", "Diurno M03"),
            ("Datos.HoraInicio", inicio), ("Datos.HoraFin", fin),
            ("Datos.MinutosRefrigerio", refrigerio.ToString(CultureInfo.InvariantCulture)),
            ("Datos.MinutosTolerancia", "0"), ("Datos.MinutosAnticipacionEntrada", "15"),
            ("Datos.MinutosAnticipacionSalida", "5"), ("Datos.MinutosGraciaSalida", "0"),
            ("Datos.MinutosJornadaOrdinaria", "576"),
            ("Datos.DiasAplicables", ((int)DiasSemana.Viernes).ToString(CultureInfo.InvariantCulture)),
            ("Datos.PlantasHabilitadas", planta.ToString(CultureInfo.InvariantCulture)),
            ("Datos.Activo", "true"));
    }

    private static async Task ProgramarAsync(HttpClient cliente, long planta, long turno)
    {
        var inicio = await PostAsync(cliente, "/ProgramacionMasiva/IniciarSeleccion",
            ("plantaId", planta.ToString(CultureInfo.InvariantCulture)),
            ("turnoId", turno.ToString(CultureInfo.InvariantCulture)), ("fechaEfectiva", Fecha));
        inicio.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var op = Regex.Match(inicio.Headers.Location!.OriginalString, "op=([0-9a-f]{32})").Groups[1].Value;
        op.ShouldNotBeNullOrWhiteSpace();
        var comun = new (string, string)[]
        {
            ("op", op), ("plantaId", planta.ToString(CultureInfo.InvariantCulture)),
            ("turnoId", turno.ToString(CultureInfo.InvariantCulture)), ("fechaEfectiva", Fecha)
        };
        (await PostAsync(cliente, "/ProgramacionMasiva/SeleccionarTodos", comun))
            .StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var previa = await PostAsync(cliente, "/ProgramacionMasiva/Previsualizar", [.. comun, ("paginaOrigen", "1")]);
        previa.StatusCode.ShouldBe(HttpStatusCode.OK);
        var hash = Regex.Match(await previa.Content.ReadAsStringAsync(),
            "name=\"hash\" value=\"([^\"]+)\"").Groups[1].Value;
        hash.ShouldNotBeNullOrWhiteSpace();
        var confirmar = await PostAsync(cliente, "/ProgramacionMasiva/Confirmar", [.. comun, ("hash", hash)]);
        confirmar.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await confirmar.Content.ReadAsStringAsync()).ShouldContain("resultado", Case.Insensitive);
    }

    private static async Task CargarAsync(HttpClient cliente, Caso caso, bool nocturno)
    {
        var token = Token(await cliente.GetStringAsync("/Marcaciones"));
        var marcas = nocturno
            ? new[] { ("2026-11-27", "19:00:00"), ("2026-11-28", "05:21:00") }
            : new[] { (Fecha, "07:00:00"), (Fecha, "17:21:00") };
        var contenido = new StringBuilder();
        foreach (var (fecha, hora) in marcas)
            contenido.Append(CultureInfo.InvariantCulture,
                $"{caso.Pin,6}\t{fecha} {hora}\t1\t0\t0\t0\r\n");
        using var formulario = new MultipartFormDataContent();
        formulario.Add(new StringContent(token), "__RequestVerificationToken");
        formulario.Add(new StringContent(caso.Planta.ToString(CultureInfo.InvariantCulture)), "plantaId");
        formulario.Add(new StringContent(caso.Equipo.ToString(CultureInfo.InvariantCulture)), "equipoId");
        formulario.Add(new ByteArrayContent(Encoding.ASCII.GetBytes(contenido.ToString())), "archivo", "m03.txt");
        var respuesta = await cliente.PostAsync("/Marcaciones/Cargar", formulario);
        respuesta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        respuesta.Headers.Location!.OriginalString.ShouldContain("/Marcaciones/Resultado");
    }

    private static async Task RecalcularAsync(HttpClient cliente, long periodo)
    {
        var resultado = await PostAsync(cliente, "/Asistencia/Recalcular",
            ("periodoId", periodo.ToString(CultureInfo.InvariantCulture)));
        resultado.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await cliente.GetStringAsync(resultado.Headers.Location)).ShouldContain("recalculado");
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient cliente, string ruta,
        params (string Nombre, string Valor)[] campos)
    {
        var token = Token(await cliente.GetStringAsync("/ProgramacionMasiva"));
        return await cliente.PostAsync(ruta, new FormUrlEncodedContent(
            new[] { new KeyValuePair<string, string>("__RequestVerificationToken", token) }
                .Concat(campos.Select(c => new KeyValuePair<string, string>(c.Nombre, c.Valor)))));
    }

    private static string Token(string html)
    {
        var valor = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        valor.ShouldNotBeNullOrWhiteSpace();
        return WebUtility.HtmlDecode(valor);
    }

    private static string TextoError(string html)
    {
        var bloque = Regex.Match(html, "<div class=\"aviso aviso-error\".*?</div>", RegexOptions.Singleline).Value;
        bloque.ShouldNotBeNullOrWhiteSpace();
        return WebUtility.HtmlDecode(Regex.Replace(bloque, "<[^>]+>", " "));
    }

    private sealed record Caso(long Trabajador, long Planta, long Equipo, long Diu,
        long Noc, long Periodo, string Pin);

    private sealed class Aplicacion : WebApplicationFactory<Program>
    {
        private string? ruta;

        public HttpClient Cliente() => CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false, HandleCookies = true
        });

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            ruta ??= Path.Combine(Path.GetTempPath(), $"control-marcacion-m03-{Guid.NewGuid():N}.db");
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:BaseDatos"] = $"Data Source={ruta}",
                    ["Seguridad:AdminCorreo"] = "coordinador.m03@gca.local",
                    ["Seguridad:AdminClave"] = "WebMvc2026",
                    ["Despliegue:HostingLocal"] = "false", ["Despliegue:AbrirNavegador"] = "false",
                    ["Operaciones:AplicarMigracionesAlArranque"] = "true",
                    ["Logging:LogLevel:Default"] = "Warning"
                }));
            builder.ConfigureServices(servicios =>
            {
                servicios.RemoveAll<DbContextOptions<MarcacionDbContext>>();
                servicios.AddDbContext<MarcacionDbContext>((proveedor, opciones) => opciones
                    .UseSqlite($"Data Source={ruta}")
                    .AddInterceptors(proveedor.GetRequiredService<InterceptorAuditoria>()));
            });
        }

        public async Task<Caso> SembrarAsync(string codigo, bool conPeriodo)
        {
            using var ambito = Services.CreateScope();
            var db = ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var planta = await db.Plantas.SingleAsync(p => p.Codigo == "025");
            var equipo = await db.EquiposMarcador.SingleAsync(e => e.Codigo == "TUMI-01");
            var diu = await db.Turnos.SingleAsync(t => t.Codigo == "DIU");
            var noc = await db.Turnos.SingleAsync(t => t.Codigo == "NOC");
            var puesto = await db.Puestos.Where(p => p.Activo && (p.EmpresaId == null || p.EmpresaId == planta.EmpresaId))
                .OrderBy(p => p.Id).FirstAsync();
            var trabajador = new Trabajador
            {
                TipoDocumentoId = 1, NumeroDocumento = codigo switch
                {
                    "M03-01" => "49000301", "M03-02" => "49000302",
                    "M03-03" => "49000303", _ => "49000304"
                },
                ApellidoPaterno = "FICTICIO", ApellidoMaterno = "M03", Nombres = codigo,
                Sexo = Sexo.Masculino, EmpresaId = planta.EmpresaId,
                TipoPlanilla = TipoPlanilla.Obrero, PlantaId = planta.Id,
                PuestoId = puesto.Id, FechaIngreso = new DateOnly(2026, 1, 1)
            };
            trabajador.AbrirVinculo("m03-fixture");
            db.Trabajadores.Add(trabajador);
            Periodo? periodo = null;
            if (conPeriodo)
            {
                periodo = new Periodo { Codigo = codigo, Nombre = codigo, FechaInicio = Dia, FechaFin = Dia };
                db.Periodos.Add(periodo);
            }
            await db.SaveChangesAsync();
            var pin = codigo switch { "M03-01" => "9301", "M03-02" => "9302", "M03-03" => "9303", _ => "9304" };
            db.AsignacionesMarcador.Add(new AsignacionMarcador
            {
                TrabajadorId = trabajador.Id, EquipoId = equipo.Id, IdMarcador = pin,
                FechaInicio = new DateOnly(2026, 1, 1)
            });
            await db.SaveChangesAsync();
            return new Caso(trabajador.Id, planta.Id, equipo.Id, diu.Id, noc.Id, periodo?.Id ?? 0, pin);
        }

        public async Task<long> PeriodoAsync(string codigo)
        {
            using var ambito = Services.CreateScope();
            var db = ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            return await db.Periodos.Where(p => p.Codigo == codigo).Select(p => p.Id).SingleAsync();
        }

        public async Task<int> ContarPeriodosAsync()
        {
            using var ambito = Services.CreateScope();
            return await ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>().Periodos.CountAsync();
        }

        public async Task<int> ContarTurnosAsync(string codigo)
        {
            using var ambito = Services.CreateScope();
            return await ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>()
                .Turnos.CountAsync(t => t.Codigo == codigo);
        }

        public async Task<long> TurnoAsync(string codigo)
        {
            using var ambito = Services.CreateScope();
            var db = ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var turno = await db.Turnos.SingleAsync(t => t.Codigo == codigo);
            turno.HoraInicio.ShouldBe(new TimeOnly(7, 0));
            turno.HoraFin.ShouldBe(new TimeOnly(17, 21));
            turno.MinutosRefrigerio.ShouldBe(45);
            return turno.Id;
        }

        public async Task VerificarNocVigenteAsync(long turnoId)
        {
            using var ambito = Services.CreateScope();
            var db = ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var version = await db.VersionesTurno.Where(v => v.TurnoId == turnoId && v.Activo
                && v.FechaInicio <= Dia && (v.FechaFin == null || v.FechaFin >= Dia)).SingleAsync();
            version.HoraInicio.ShouldBe(new TimeOnly(19, 0));
            version.HoraFin.ShouldBe(new TimeOnly(5, 21));
            version.MinutosRefrigerio.ShouldBe(45);
        }

        public async Task VerificarTareoAsync(long trabajadorId, long periodoId, long turnoId, bool nocturno)
        {
            using var ambito = Services.CreateScope();
            var db = ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var marcas = await db.MarcacionesCrudas.OrderBy(m => m.FechaHora).ToListAsync();
            marcas.Count.ShouldBe(2);
            marcas.Select(m => m.FechaHora).ToArray().ShouldBe(nocturno
                ? [new DateTime(2026, 11, 27, 19, 0, 0), new DateTime(2026, 11, 28, 5, 21, 0)]
                : [new DateTime(2026, 11, 27, 7, 0, 0), new DateTime(2026, 11, 27, 17, 21, 0)]);
            var tareos = await db.TareosDiarios.ToListAsync();
            tareos.Count.ShouldBe(1);
            var tareo = tareos.Single();
            tareo.TrabajadorId.ShouldBe(trabajadorId);
            tareo.PeriodoId.ShouldBe(periodoId);
            tareo.Fecha.ShouldBe(Dia);
            tareo.TurnoId.ShouldBe(turnoId);
            tareo.Estado.ShouldBe(EstadoTareo.Puntual);
            tareo.EntradaReal.ShouldBe(marcas[0].FechaHora);
            tareo.SalidaReal.ShouldBe(marcas[1].FechaHora);
            // Cálculo independiente: 10 h 21 min = 621 min brutos; refrigerio 45 min.
            (621 - 45).ShouldBe(576);
            tareo.MinutosTrabajados.ShouldBe(576);
            tareo.MinutosOrdinarios.ShouldBe(576);
        }

        public async Task VerificarEstadoPeriodoAsync(long id, EstadoPeriodo estado, int version)
        {
            using var ambito = Services.CreateScope();
            var p = await ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>()
                .Periodos.SingleAsync(p => p.Id == id);
            p.Estado.ShouldBe(estado);
            p.Version.ShouldBe(version);
        }

        public async Task<string> NombrePeriodoAsync(long id)
        {
            using var ambito = Services.CreateScope();
            return await ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>()
                .Periodos.Where(p => p.Id == id).Select(p => p.Nombre).SingleAsync();
        }

        public async Task VerificarReaperturaAsync(long id)
        {
            using var ambito = Services.CreateScope();
            var db = ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var p = await db.Periodos.SingleAsync(p => p.Id == id);
            p.Nombre.ShouldBe("M03-04 corregido");
            p.CerradoEn.ShouldNotBeNull();
            p.CerradoPor.ShouldNotBeNullOrWhiteSpace();
            p.ReabiertoEn.ShouldNotBeNull();
            p.ReabiertoPor.ShouldNotBeNullOrWhiteSpace();
            p.MotivoReapertura.ShouldBe("Corrección auditada M03-04");
            var registro = await db.RegistrosAuditoria.Where(a => a.Tabla == "periodo"
                && a.ClaveRegistro == id.ToString(CultureInfo.InvariantCulture)).ToListAsync();
            registro.Count.ShouldBeGreaterThanOrEqualTo(2);
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            SqliteConnection.ClearAllPools();
            if (ruta is null) return;
            foreach (var archivo in new[] { ruta, $"{ruta}-wal", $"{ruta}-shm" })
                if (File.Exists(archivo)) File.Delete(archivo);
        }
    }
}
