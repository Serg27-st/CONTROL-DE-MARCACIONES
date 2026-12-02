using System.Globalization;
using System.Net;
using ClosedXML.Excel;
using ControlMarcacion.Application.Seguridad;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Marcaciones;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Web.Tests.Asistencia;

public sealed partial class VersionesTareoHttpTests
{
    [Fact]
    public async Task M09_01_version_v1_concilia_excel_de_trabajo_movilidades_y_huellas()
    {
        await using var app = new AplicacionWeb(RolesSistema.Coordinador);
        using var web = app.Cliente();
        var real = await app.SembrarTareoRealAsync();
        await app.CompletarCuatroTrabajadoresAsync(real);
        var tareoAntes = await app.HuellaDeTareoAsync();
        using var trabajo = await LibroAsync(web,
            $"/Reportes/ExportarTareoFinal?Alcance=Periodo&PeriodoId={real.Periodo}&PlantaId={PlantaPropia}");
        (await SeguirAsync(web, await GenerarAsync(web, real.Periodo, PlantaPropia)))
            .ShouldContain("v1");
        var versionId = (await app.VersionesAsync(real.Periodo, PlantaPropia)).Single();
        var version = await app.VersionCompletaAsync(versionId);
        version.IntegridadVerificada().ShouldBeTrue();
        version.MontoMovilidadTotal.ShouldBe(12m);
        using var congelado = await LibroAsync(web,
            $"/Asistencia/DescargarVersion?versionId={versionId}&periodoId={real.Periodo}&plantaId={PlantaPropia}");
        trabajo.Worksheets.Count.ShouldBe(4);
        congelado.Worksheets.Count.ShouldBe(4);
        static double Horas(int minutos) => Math.Round(minutos / 60d, 2, MidpointRounding.AwayFromZero);
        foreach (var libro in new[] { trabajo, congelado })
        {
            libro.Worksheets.Select(x => x.Name).ShouldBe(new[]
                { "Tareo", "Descanso Medico", "Vacaciones-Licencias", "Trazabilidad" });
            var hoja = libro.Worksheet("Tareo");
            hoja.Cell(6, 57).IsEmpty().ShouldBeFalse();
            hoja.Cell(4, 58).IsEmpty().ShouldBeTrue();
            Enumerable.Range(7, 4).Sum(f => hoja.Cell(f, 34).GetDouble()).ShouldBe(12d);
            foreach (var trabajador in version.Trabajadores.OrderBy(x => x.Orden))
            {
                var fila = 6 + trabajador.Orden;
                var dias = version.Dias.Where(x => x.TrabajadorId == trabajador.TrabajadorId).ToList();
                hoja.Cell(fila, 30).GetDouble().ShouldBe(Horas(dias.Sum(x => x.MinutosOrdinarios)));
                hoja.Cell(fila, 31).GetDouble().ShouldBe(Horas(dias.Sum(x => x.MinutosExtra25)));
                hoja.Cell(fila, 32).GetDouble().ShouldBe(Horas(dias.Sum(x => x.MinutosExtra35)));
                hoja.Cell(fila, 33).GetDouble().ShouldBe(Horas(dias.Sum(x =>
                    x.MinutosTrabajados - x.MinutosOrdinarios - x.MinutosExtra25 - x.MinutosExtra35)));
                trabajador.MontoMovilidad.ShouldBe(3m);
                hoja.Cell(fila, 34).GetDouble().ShouldBe((double)trabajador.MontoMovilidad!.Value);
                hoja.Cell(fila, 35).GetDouble().ShouldBe(Horas(dias.Sum(x => x.MinutosNocturnos)));
            }
        }
        var baseHoja = trabajo.Worksheet("Tareo");
        var sellada = congelado.Worksheet("Tareo");
        foreach (var fila in Enumerable.Range(7, 4))
            foreach (var col in Enumerable.Range(30, 5))
                sellada.Cell(fila, col).GetDouble().ShouldBe(baseHoja.Cell(fila, col).GetDouble());
        var traza = congelado.Worksheet("Trazabilidad").CellsUsed().Select(x => x.GetString()).ToList();
        traza.ShouldContain(version.HuellaContenido);
        traza.ShouldContain(version.HuellaSnapshot);
        (await app.HuellaDeTareoAsync()).ShouldBe(tareoAntes);
    }

    [Fact]
    public async Task M09_02_reutiliza_sin_cambios_y_congela_v2_sin_mutar_v1()
    {
        await using var app = new AplicacionWeb();
        using var web = app.Cliente();
        var real = await app.SembrarTareoRealAsync();
        await SeguirAsync(web, await GenerarAsync(web, real.Periodo, PlantaPropia));
        var v1 = (await app.VersionesAsync(real.Periodo, PlantaPropia)).Single();
        var huellasV1 = await app.HuellasAsync(v1);
        var excelV1 = await BytesAsync(web, v1);
        (await SeguirAsync(web, await GenerarAsync(web, real.Periodo, PlantaPropia, "sin cambios")))
            .ShouldContain("se reutiliza");
        (await app.VersionesAsync(real.Periodo, PlantaPropia)).Count.ShouldBe(1);
        await app.AgregarCorreccionSinRecalcularAsync(real);
        var tokenRecalculo = await TokenAsync(web, real.Periodo, PlantaPropia);
        var recalculo = await web.PostAsync("/Asistencia/Recalcular", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["periodoId"] = real.Periodo.ToString(CultureInfo.InvariantCulture),
                ["__RequestVerificationToken"] = tokenRecalculo
            }));
        recalculo.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await SeguirAsync(web, recalculo)).ShouldContain("recalculado");
        (await SeguirAsync(web, await GenerarAsync(web, real.Periodo, PlantaPropia, "marcas corregidas")))
            .ShouldContain("v2");
        (await app.VersionesAsync(real.Periodo, PlantaPropia)).Count.ShouldBe(2);
        (await app.HuellasAsync(v1)).ShouldBe(huellasV1);
        using (var primera = new XLWorkbook(new MemoryStream(excelV1)))
        using (var posterior = new XLWorkbook(new MemoryStream(await BytesAsync(web, v1))))
        {
            var antes = primera.Worksheet("Tareo");
            var despues = posterior.Worksheet("Tareo");
            foreach (var fila in Enumerable.Range(7, 2))
                foreach (var col in Enumerable.Range(30, 5))
                    despues.Cell(fila, col).GetDouble().ShouldBe(antes.Cell(fila, col).GetDouble());
            var traza = posterior.Worksheet("Trazabilidad").CellsUsed()
                .Select(c => c.GetString()).ToList();
            traza.ShouldContain(huellasV1.Item1);
            traza.ShouldContain(huellasV1.Item2);
        }
        var v2 = (await app.VersionesAsync(real.Periodo, PlantaPropia))[1];
        (await app.HuellasAsync(v2)).ShouldNotBe(huellasV1);
        var nueva = await app.VersionCompletaAsync(v2);
        nueva.IntegridadVerificada().ShouldBeTrue();
        using var excelNuevo = await LibroAsync(web, $"/Asistencia/DescargarVersion?versionId={v2}");
        var filaCorregida = 6 + nueva.Trabajadores.Single(x => x.TrabajadorId == real.SinMarcas).Orden;
        excelNuevo.Worksheet("Tareo").Cell(filaCorregida, 30).GetDouble().ShouldBeGreaterThan(0d);
    }

    [Fact]
    public async Task M09_03_legada_sin_movilidad_conserva_huellas_y_nueva_v2_la_congela()
    {
        await using var app = new AplicacionWeb();
        using var web = app.Cliente();
        var real = await app.SembrarTareoRealAsync();
        var v1 = await app.SembrarVersionLegadaAsync(real);
        var huellas = await app.HuellasAsync(v1);
        await app.ReaplicarMigracionMovilidadAsync();
        (await app.HuellasAsync(v1)).ShouldBe(huellas);
        var antigua = await app.VersionCompletaAsync(v1);
        antigua.MontoMovilidadTotal.ShouldBeNull();
        antigua.IntegridadVerificada().ShouldBeTrue();
        using (var libro = await LibroAsync(web, $"/Asistencia/DescargarVersion?versionId={v1}"))
            libro.Worksheet("Tareo").Cell(7, 34).IsEmpty().ShouldBeTrue();
        (await SeguirAsync(web, await GenerarAsync(web, real.Periodo, PlantaPropia, "movilidad congelada")))
            .ShouldContain("v2");
        var versiones = await app.VersionesAsync(real.Periodo, PlantaPropia);
        versiones.Count.ShouldBe(2);
        (await app.HuellasAsync(v1)).ShouldBe(huellas);
        var nueva = await app.VersionCompletaAsync(versiones[1]);
        nueva.MontoMovilidadTotal.ShouldNotBeNull();
        nueva.MontoMovilidadTotal.Value.ShouldBeGreaterThan(0m);
        nueva.IntegridadVerificada().ShouldBeTrue();
        using var libroNuevo = await LibroAsync(web,
            $"/Asistencia/DescargarVersion?versionId={versiones[1]}");
        libroNuevo.Worksheet("Tareo").Cell(7, 34).GetDouble()
            .ShouldBe((double)nueva.Trabajadores.Single(x => x.Orden == 1).MontoMovilidad!.Value);
    }

    [Fact]
    public async Task M09_04_triggers_alcance_integridad_y_tareo_desactualizado()
    {
        await using var app = new AplicacionWeb();
        using var web = app.Cliente();
        var real = await app.SembrarTareoRealAsync();
        await SeguirAsync(web, await GenerarAsync(web, real.Periodo, PlantaPropia));
        var v1 = (await app.VersionesAsync(real.Periodo, PlantaPropia)).Single();
        (await app.ModificacionHistoricaRechazadaAsync(v1)).ShouldBeTrue();
        var ajena = await web.GetAsync($"/Asistencia/DescargarVersion?versionId={v1}&periodoId={real.Periodo}&plantaId={PlantaAjena}");
        // El ID es propio: el parámetro de planta no debe abrir la ajena.
        ajena.StatusCode.ShouldBe(HttpStatusCode.OK);
        await using (var otraBase = new AplicacionWeb())
        {
            using var otroCliente = otraBase.Cliente();
            var versionesAjenas = await otraBase.SembrarAsync();
            var prohibida = await otroCliente.GetAsync(
                $"/Asistencia/DescargarVersion?versionId={versionesAjenas.P2V1}&periodoId={Periodo}&plantaId={PlantaAjena}");
            prohibida.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            prohibida.Content.Headers.ContentType?.MediaType.ShouldNotBe(
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        }
        var token = await TokenAsync(web, real.Periodo, PlantaPropia);
        (await SeguirAsync(web, await GenerarAsync(web, real.Periodo, PlantaAjena,
            "intento ajeno", token))).ShouldContain("No tiene acceso");
        await app.AgregarMarcaSinRecalcularAsync(real);
        (await SeguirAsync(web, await GenerarAsync(web, real.Periodo, PlantaPropia,
            "sin recalcular"))).ShouldContain("no está al día");
        (await app.VersionesAsync(real.Periodo, PlantaPropia)).Count.ShouldBe(1);
        await app.AlterarVersionAsync(v1);
        var alterada = await web.GetAsync($"/Asistencia/DescargarVersion?versionId={v1}&periodoId={real.Periodo}&plantaId={PlantaPropia}");
        alterada.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await SeguirAsync(web, alterada)).ShouldContain("integridad", Case.Insensitive);
    }

    private static async Task<byte[]> BytesAsync(HttpClient web, long id)
    {
        var r = await web.GetAsync($"/Asistencia/DescargarVersion?versionId={id}");
        r.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await r.Content.ReadAsByteArrayAsync();
    }

    private static async Task<XLWorkbook> LibroAsync(HttpClient web, string ruta)
    {
        var r = await web.GetAsync(ruta);
        r.StatusCode.ShouldBe(HttpStatusCode.OK);
        return new XLWorkbook(new MemoryStream(await r.Content.ReadAsByteArrayAsync()));
    }

    private sealed partial class AplicacionWeb
    {
        public async Task AgregarCorreccionSinRecalcularAsync(TareoReal real)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            await Task.Delay(50);
            await AgregarMarcasAsync(db, real, "802", H(6, 7, 0), H(6, 19, 0));
        }

        public async Task CompletarCuatroTrabajadoresAsync(TareoReal real)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var nueve = await db.MarcacionesCrudas.Where(x => x.FechaHora >= H(9, 0, 0)
                && x.FechaHora < H(10, 0, 0)).ToListAsync();
            db.MarcacionesCrudas.RemoveRange(nueve);
            var diu = await db.Turnos.Where(x => x.Codigo == "DIU").Select(x => x.Id).SingleAsync();
            var tercero = NuevoTrabajadorConTurno(PlantaPropia, "91000003", "TERCERO", diu);
            var cuarto = NuevoTrabajadorConTurno(PlantaPropia, "91000004", "CUARTO", diu);
            db.Trabajadores.AddRange(tercero, cuarto);
            await db.SaveChangesAsync();
            db.AsignacionesMarcador.AddRange(
                new AsignacionMarcador { TrabajadorId = tercero.Id, EquipoId = real.Equipo,
                    IdMarcador = "803", FechaInicio = new DateOnly(2020, 1, 1) },
                new AsignacionMarcador { TrabajadorId = cuarto.Id, EquipoId = real.Equipo,
                    IdMarcador = "804", FechaInicio = new DateOnly(2020, 1, 1) });
            await db.SaveChangesAsync();
            await AgregarMarcasAsync(db, real, "802", H(6, 7, 0), H(6, 17, 21));
            await AgregarMarcasAsync(db, real, "803", H(7, 7, 0), H(7, 17, 21));
            await AgregarMarcasAsync(db, real, "804", H(8, 7, 0), H(8, 17, 21));
            await RecalcularAsync(scope);
        }

        public async Task<VersionTareo> VersionCompletaAsync(long id)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().VersionesTareo
                .AsNoTracking().Include(x => x.Trabajadores).Include(x => x.Dias)
                .Include(x => x.Anexos).SingleAsync(x => x.Id == id);
        }

        public async Task<(string, string)> HuellasAsync(long id)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().VersionesTareo
                .AsNoTracking().Where(x => x.Id == id)
                .Select(x => new ValueTuple<string, string>(x.HuellaContenido, x.HuellaSnapshot)).SingleAsync();
        }

        public async Task<long> SembrarVersionLegadaAsync(TareoReal real)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            var persona = await db.Trabajadores.SingleAsync(x => x.Id == real.Marca);
            var version = new VersionTareo
            {
                PlantaId = PlantaPropia, PeriodoId = real.Periodo, Numero = 1,
                PlantaNombre = "PLANTA DETERGENTES LURÍN", PeriodoCodigo = "C1-NOV",
                PeriodoNombre = "Tareo final noviembre 2026",
                FechaInicio = new DateOnly(2026, 11, 1), FechaFin = new DateOnly(2026, 11, 30),
                RazonSocial = "CONSULTING ADVISERS SAC", NombreMes = "NOVIEMBRE",
                ValidadaEn = DateTime.Now, ValidadaPor = "legado", Motivo = "Versión v1 legada",
                VersionMotor = "motor-v1"
            };
            version.Trabajadores.Add(new VersionTareoTrabajador
            {
                TrabajadorId = persona.Id, Orden = 1, Documento = persona.NumeroDocumento,
                ApellidosYNombres = "MARCA, PRUEBA", Empresa = "CONSULTING ADVISERS SAC",
                Planta = version.PlantaNombre, FechaIngreso = persona.FechaIngreso
            });
            version.Dias.Add(new VersionTareoDia
            {
                TrabajadorId = persona.Id, Fecha = new DateOnly(2026, 11, 4),
                Estado = ControlMarcacion.Domain.Asistencia.EstadoTareo.Puntual,
                MinutosTrabajados = 576, MinutosOrdinarios = 576,
                EntradaReal = H(4, 7, 0), SalidaReal = H(4, 17, 21)
            });
            version.Sellar();
            db.VersionesTareo.Add(version);
            await db.SaveChangesAsync();
            return version.Id;
        }

        public async Task<bool> ModificacionHistoricaRechazadaAsync(long id)
        {
            using var scope = Services.CreateScope();
            var conexion = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>().Database.GetDbConnection();
            await conexion.OpenAsync();
            await using var comando = conexion.CreateCommand();
            comando.CommandText = $"UPDATE version_tareo_dia SET minutos_trabajados = minutos_trabajados + 1 WHERE version_tareo_id = {id.ToString(CultureInfo.InvariantCulture)}";
            try { await comando.ExecuteNonQueryAsync(); return false; }
            catch (SqliteException) { return true; }
        }

        public async Task ReaplicarMigracionMovilidadAsync()
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE version_tareo_trabajador DROP COLUMN monto_movilidad");
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE version_tareo DROP COLUMN monto_movilidad_total");
            await db.Database.ExecuteSqlRawAsync("DELETE FROM __EFMigrationsHistory WHERE MigrationId >= '20261125151722_MovilidadCongeladaEnVersionTareo'");
            await db.Database.MigrateAsync();
        }
    }
}
