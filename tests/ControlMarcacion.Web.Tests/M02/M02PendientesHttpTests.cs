using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Marcaciones;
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

namespace ControlMarcacion.Web.Tests.M02;

public sealed partial class M02PendientesHttpTests
{
    private static readonly DateOnly Dia = new(2026, 11, 27);
    private const string Fecha = "2026-11-27";

    [Fact]
    public async Task M02_03_traslado_programacion_importacion_y_tareo_por_http()
    {
        await using var app = new Aplicacion();
        using var cliente = app.Cliente();
        var estado = await app.PrepararAsync(traslado: true);
        await IngresarAsync(cliente);
        await ProgramarAsync(cliente, estado.Planta, estado.Turno);
        await ImportarAsync(cliente, estado.Planta, estado.Equipo, estado.Pin);
        await RecalcularAsync(cliente, estado.Periodo);
        await app.VerificarAsync(estado, traslado: true);
    }

    [Fact]
    public async Task M02_04_marcaciones_ya_vinculadas_y_tareo_por_http()
    {
        await using var app = new Aplicacion();
        using var cliente = app.Cliente();
        var estado = await app.PrepararAsync(traslado: false);
        await IngresarAsync(cliente);
        await ImportarAsync(cliente, estado.Planta, estado.Equipo, estado.Pin);
        await VincularManualAsync(cliente, app, estado);
        await ProgramarAsync(cliente, estado.Planta, estado.Turno);
        await RecalcularAsync(cliente, estado.Periodo);
        await app.VerificarAsync(estado, traslado: false);
    }

    private static async Task IngresarAsync(HttpClient cliente)
    {
        var token = Token(await cliente.GetStringAsync("/Cuenta/Ingresar"));
        var respuesta = await cliente.PostAsync("/Cuenta/Ingresar", new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", token),
            new("Correo", "coordinador.m02@gca.local"),
            new("Clave", "WebMvc2026"),
            new("Recordarme", "false")
        ]));
        respuesta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    private static async Task ProgramarAsync(HttpClient cliente, long planta, long turno)
    {
        var inicio = await PostAsync(cliente, "/ProgramacionMasiva/IniciarSeleccion",
            ("plantaId", planta.ToString(CultureInfo.InvariantCulture)),
            ("turnoId", turno.ToString(CultureInfo.InvariantCulture)),
            ("fechaEfectiva", Fecha));
        inicio.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var op = Regex.Match(inicio.Headers.Location!.OriginalString, "op=([0-9a-f]{32})").Groups[1].Value;
        op.ShouldNotBeNullOrWhiteSpace();
        var comunes = new (string, string)[]
        {
            ("op", op), ("plantaId", planta.ToString(CultureInfo.InvariantCulture)),
            ("turnoId", turno.ToString(CultureInfo.InvariantCulture)), ("fechaEfectiva", Fecha)
        };
        var seleccion = await PostAsync(cliente, "/ProgramacionMasiva/SeleccionarTodos", comunes);
        seleccion.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var previa = await PostAsync(cliente, "/ProgramacionMasiva/Previsualizar",
            [.. comunes, ("paginaOrigen", "1")]);
        previa.StatusCode.ShouldBe(HttpStatusCode.OK);
        var html = await previa.Content.ReadAsStringAsync();
        var hash = Regex.Match(html, "name=\"hash\" value=\"([^\"]+)\"").Groups[1].Value;
        hash.ShouldNotBeNullOrWhiteSpace();
        var confirmacion = await PostAsync(cliente, "/ProgramacionMasiva/Confirmar", [.. comunes, ("hash", hash)]);
        confirmacion.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await confirmacion.Content.ReadAsStringAsync()).ShouldContain("resultado", Case.Insensitive);
    }

    private static async Task ImportarAsync(HttpClient cliente, long planta, long equipo, string pin)
    {
        var token = Token(await cliente.GetStringAsync("/Marcaciones"));
        var contenido = $"{pin,6}\t{Fecha} 07:00:00\t1\t0\t0\t0\r\n{pin,6}\t{Fecha} 17:21:00\t1\t0\t0\t0\r\n";
        using var formulario = new MultipartFormDataContent();
        formulario.Add(new StringContent(token), "__RequestVerificationToken");
        formulario.Add(new StringContent(planta.ToString(CultureInfo.InvariantCulture)), "plantaId");
        formulario.Add(new StringContent(equipo.ToString(CultureInfo.InvariantCulture)), "equipoId");
        formulario.Add(new ByteArrayContent(Encoding.ASCII.GetBytes(contenido)), "archivo", "m02-pendiente.txt");
        var respuesta = await cliente.PostAsync("/Marcaciones/Cargar", formulario);
        respuesta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        respuesta.Headers.Location!.OriginalString.ShouldContain("/Marcaciones/Resultado");
    }

    private static async Task RecalcularAsync(HttpClient cliente, long periodo)
    {
        var respuesta = await PostAsync(cliente, "/Asistencia/Recalcular",
            ("periodoId", periodo.ToString(CultureInfo.InvariantCulture)));
        respuesta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var pagina = await cliente.GetAsync(respuesta.Headers.Location);
        pagina.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await pagina.Content.ReadAsStringAsync()).ShouldContain("recalculado");
    }

    private static async Task VincularManualAsync(HttpClient cliente, Aplicacion app, Estado estado)
    {
        var ruta = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "ControlMarcacion.Infrastructure.Tests", "Recursos", "user-u-anonimizado.b64"));
        var archivo = Convert.FromBase64String((await File.ReadAllTextAsync(ruta)).Trim());
        var token = Token(await cliente.GetStringAsync("/VinculacionesBiometricas"));
        using var formulario = new MultipartFormDataContent();
        formulario.Add(new StringContent(token), "__RequestVerificationToken");
        formulario.Add(new StringContent(estado.Planta.ToString(CultureInfo.InvariantCulture)), "PlantaId");
        formulario.Add(new StringContent(estado.Equipo.ToString(CultureInfo.InvariantCulture)), "EquipoId");
        formulario.Add(new StringContent(Fecha), "FechaInicio");
        formulario.Add(new ByteArrayContent(archivo), "Archivo", "user.u");
        var previa = await cliente.PostAsync("/VinculacionesBiometricas/Previsualizar", formulario);
        previa.StatusCode.ShouldBe(HttpStatusCode.OK);
        var html = await previa.Content.ReadAsStringAsync();
        html.ShouldContain("Revisión manual");
        var conciliacion = Regex.Match(html, "name=\"ConciliacionId\" value=\"([^\"]+)\"").Groups[1].Value;
        var version = Regex.Match(html, "name=\"Version\" value=\"([^\"]+)\"").Groups[1].Value;
        var decision = Regex.Match(html, "data-fila-decision=\"([^\"]+)\"").Groups[1].Value;
        conciliacion.ShouldNotBeNullOrWhiteSpace();
        decision.ShouldNotBeNullOrWhiteSpace();
        var manual = await PostAsync(cliente, "/VinculacionesBiometricas/AsignarManual",
            ("ConciliacionId", conciliacion), ("Version", version),
            ("DecisionId", decision), ("TrabajadorId", estado.Trabajador.ToString(CultureInfo.InvariantCulture)));
        manual.StatusCode.ShouldBe(HttpStatusCode.OK);
        var respuesta = await manual.Content.ReadAsStringAsync();
        respuesta.ShouldContain("SeleccionManual");
        var nuevaVersion = Regex.Match(respuesta, "\"version\":(\\d+)").Groups[1].Value;
        nuevaVersion.ShouldNotBeNullOrWhiteSpace();
        await app.VerificarHuellaManualPersistidaAsync();
        var revisar = await PostAsync(cliente, "/VinculacionesBiometricas/Revisar",
            ("ConciliacionId", conciliacion), ("Version", nuevaVersion), ("Decisiones", decision));
        revisar.StatusCode.ShouldBe(HttpStatusCode.OK);
        var confirmar = await PostAsync(cliente, "/VinculacionesBiometricas/Confirmar",
            ("ConciliacionId", conciliacion), ("Version", nuevaVersion), ("Decisiones", decision));
        confirmar.StatusCode.ShouldBe(HttpStatusCode.OK);
        var resultado = await confirmar.Content.ReadAsStringAsync();
        var cuerpo = Regex.Match(resultado, "<tbody>.*?</tbody>", RegexOptions.Singleline).Value;
        cuerpo.ShouldContain("<td>Creada</td>");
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

    private sealed record Estado(long Trabajador, long Planta, long PlantaAnterior, long Equipo,
        long Turno, long Periodo, string Pin);

    private sealed class Aplicacion : WebApplicationFactory<Program>
    {
        private string? ruta;

        public HttpClient Cliente() => CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false, HandleCookies = true
        });

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            ruta ??= Path.Combine(Path.GetTempPath(), $"control-marcacion-m02-pendientes-{Guid.NewGuid():N}.db");
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuracion) => configuracion.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:BaseDatos"] = $"Data Source={ruta}",
                    ["Seguridad:AdminCorreo"] = "coordinador.m02@gca.local",
                    ["Seguridad:AdminClave"] = "WebMvc2026",
                    ["Despliegue:HostingLocal"] = "false",
                    ["Despliegue:AbrirNavegador"] = "false",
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

        public async Task<Estado> PrepararAsync(bool traslado)
        {
            using var ambito = Services.CreateScope();
            var db = ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var destino = await db.Plantas.SingleAsync(p => p.Codigo == "025");
            var origen = await db.Plantas.SingleAsync(p => p.Codigo == "013");
            var turno = await db.Turnos.SingleAsync(t => t.Codigo == "DIU");
            var puesto = await db.Puestos.Where(p => p.Activo && (p.EmpresaId == null || p.EmpresaId == destino.EmpresaId))
                .OrderBy(p => p.Id).FirstAsync();
            var equipo = new EquipoMarcador
            {
                Codigo = traslado ? "M02-03" : "M02-04", Nombre = "Equipo temporal M02",
                PlantaId = destino.Id, Activo = true
            };
            db.EquiposMarcador.Add(equipo);
            var periodo = new Periodo { Codigo = traslado ? "M02-03" : "M02-04", Nombre = "M02 temporal",
                FechaInicio = Dia, FechaFin = Dia };
            db.Periodos.Add(periodo);
            var trabajador = new Trabajador
            {
                TipoDocumentoId = 1, NumeroDocumento = traslado ? "49000303" : "49000304",
                ApellidoPaterno = "FICTICIO", ApellidoMaterno = "M02", Nombres = traslado ? "TRASLADO" : "VINCULO",
                Sexo = Sexo.Masculino, EmpresaId = destino.EmpresaId,
                TipoPlanilla = TipoPlanilla.Obrero, PlantaId = traslado ? origen.Id : destino.Id,
                PuestoId = puesto.Id, FechaIngreso = new DateOnly(2026, 1, 1)
            };
            trabajador.AbrirVinculo("m02-fixture");
            if (traslado) trabajador.CambiarPlanta(destino.Id, Dia, "m02-fixture");
            db.Trabajadores.Add(trabajador);
            await db.SaveChangesAsync();
            var pin = traslado ? "9303" : "00001234";
            if (traslado)
            {
                db.AsignacionesMarcador.Add(new AsignacionMarcador
                {
                    TrabajadorId = trabajador.Id, EquipoId = equipo.Id, IdMarcador = pin, FechaInicio = Dia
                });
                await db.SaveChangesAsync();
            }
            return new Estado(trabajador.Id, destino.Id, origen.Id, equipo.Id, turno.Id, periodo.Id, pin);
        }

        public async Task VerificarAsync(Estado estado, bool traslado)
        {
            using var ambito = Services.CreateScope();
            var db = ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var trabajador = await db.Trabajadores.Include(t => t.PeriodosLaborales)
                .ThenInclude(p => p.AsignacionesPlanta).SingleAsync(t => t.Id == estado.Trabajador);
            trabajador.PlantaEn(Dia).ShouldBe(estado.Planta);
            if (traslado) trabajador.PlantaEn(Dia.AddDays(-1)).ShouldBe(estado.PlantaAnterior);
            var marcas = await db.MarcacionesCrudas.Where(m => m.EquipoId == estado.Equipo && m.IdMarcador == estado.Pin)
                .OrderBy(m => m.FechaHora).ToListAsync();
            marcas.Count.ShouldBe(2);
            marcas[0].FechaHora.ShouldBe(new DateTime(2026, 11, 27, 7, 0, 0));
            marcas[1].FechaHora.ShouldBe(new DateTime(2026, 11, 27, 17, 21, 0));
            var dia = await db.TareosDiarios.SingleAsync(t => t.TrabajadorId == estado.Trabajador && t.Fecha == Dia);
            (await db.AsignacionesTurno.CountAsync(a => a.TrabajadorId == estado.Trabajador && a.TurnoId == estado.Turno)).ShouldBe(1);
            var asignaciones = await db.AsignacionesMarcador.Where(a => a.TrabajadorId == estado.Trabajador).ToListAsync();
            asignaciones.Count.ShouldBe(1);
            asignaciones[0].EquipoId.ShouldBe(estado.Equipo);
            asignaciones[0].IdMarcador.ShouldBe(estado.Pin);
            asignaciones[0].FechaInicio.ShouldBe(Dia);
            dia.Estado.ShouldBe(EstadoTareo.Puntual);
            dia.MinutosOrdinarios.ShouldBe(576);
            dia.MinutosTrabajados.ShouldBe(576);
            dia.EntradaReal.ShouldBe(marcas[0].FechaHora);
            dia.SalidaReal.ShouldBe(marcas[1].FechaHora);
            (await db.MarcacionesCrudas.CountAsync(m => m.EquipoId == estado.Equipo && m.IdMarcador != estado.Pin)).ShouldBe(0);
        }

        public async Task VerificarHuellaManualPersistidaAsync()
        {
            using var ambito = Services.CreateScope();
            var db = ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var decision = await db.DecisionesVinculacionBiometrica.Include(d => d.Conciliacion).SingleAsync();
            var trabajador = await db.Trabajadores.SingleAsync(t => t.Id == decision.TrabajadorId);
            var lote = decision.Conciliacion!;
            var texto = $"MANUAL|{lote.HuellaRespaldo}|{lote.EquipoId}|{decision.IndiceRegistro}|{decision.UidRegistro}|" +
                $"{decision.Pin}|{decision.TrabajadorId}|{trabajador.TipoDocumentoId}|{trabajador.NumeroDocumento}|" +
                $"{decision.FechaInicio:yyyyMMdd}|{decision.FechaFin:yyyyMMdd}|" +
                $"{decision.EvidenciaVerificadaEn:O}|{decision.ModificadoPor}|{lote.VersionPoliticaIdentidad}";
            var esperado = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(texto)));
            if (esperado != decision.HuellaEvidencia)
            {
                var conKindLocal = texto.Replace($"{decision.EvidenciaVerificadaEn:O}",
                    $"{DateTime.SpecifyKind(decision.EvidenciaVerificadaEn, DateTimeKind.Local):O}", StringComparison.Ordinal);
                var huellaLocal = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(conKindLocal)));
                throw new Xunit.Sdk.XunitException($"Huella manual distinta tras releer SQLite; Kind={decision.EvidenciaVerificadaEn.Kind}, coincide al restaurar Kind.Local={huellaLocal == decision.HuellaEvidencia}");
            }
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
