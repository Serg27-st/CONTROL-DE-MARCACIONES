using ControlMarcacion.Application.Solicitudes.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Domain.Solicitudes;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Programacion;

public sealed class ExcepcionTurnoMigrationTests
{
    private const string EsquemaAnterior = "20261119144751_SustitucionesTemporalesDeCuadrilla";
    private const string EsquemaB2 = "20261119180546_ExcepcionesAutorizadasDeTurno";
    private static readonly DateOnly Inicio = new(2026, 7, 6);

    [Fact]
    public async Task Migracion_aditiva_conserva_legados_y_protege_integridad_y_concurrencia()
    {
        await using var conexion = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await conexion.OpenAsync();
        var opciones = new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite(conexion).Options;
        await using var contexto = new MarcacionDbContext(opciones);
        var migrador = contexto.GetService<IMigrator>();
        await migrador.MigrateAsync(EsquemaAnterior);
        var trabajador = CrearTrabajador("71000021");
        trabajador.AsignacionesTurno.Add(new AsignacionTurno { TurnoId = 1, FechaInicio = Inicio });
        var importado = CrearTrabajador("71000022");
        var cuadrilla = new Cuadrilla { Codigo = "IMP-B2", Nombre = "Legado de importación", PlantaId = 1 };
        importado.AsignacionesTurno.Add(new AsignacionTurno { Cuadrilla = cuadrilla, FechaInicio = Inicio, FechaFin = Inicio.AddDays(1) });
        contexto.AddRange(trabajador, importado, new ProgramacionCuadrilla
        {
            Cuadrilla = cuadrilla, FechaInicio = Inicio, FechaFin = Inicio.AddDays(1), FechaAncla = Inicio,
            Tramos = [new TramoRotacion { Orden = 1, TurnoId = 2, Dias = 2 }]
        });
        await contexto.SaveChangesAsync();

        var diaLegado = Inicio.AddDays(1);
        var solicitud = new SolicitudCambioTurno
        {
            TrabajadorId = trabajador.Id, FechaEfectiva = diaLegado, TurnoSolicitadoId = 2, TurnoAnteriorId = 1,
            Estado = EstadoSolicitud.Aprobada, Motivo = "Aprobación histórica", SolicitadoPorUsuario = "solicitante",
            SolicitadoEn = Inicio.ToDateTime(TimeOnly.MinValue), ResueltoPorUsuario = "coordinador",
            ResueltoEn = Inicio.ToDateTime(TimeOnly.MinValue), Version = 1
        };
        trabajador.AsignacionesTurno.Single().FechaFin = Inicio;
        trabajador.AsignacionesTurno.Add(new AsignacionTurno { TurnoId = 2, FechaInicio = diaLegado, FechaFin = diaLegado });
        trabajador.AsignacionesTurno.Add(new AsignacionTurno { TurnoId = 1, FechaInicio = diaLegado.AddDays(1) });
        contexto.Add(solicitud);
        await contexto.SaveChangesAsync();
        var solicitudLegada = solicitud.Id;
        var antes = await FotografiarAsignacionesAsync(contexto);
        var calculo = new ServicioCalculoTareo(contexto, new AlcanceSinRestriccion(),
            CoberturaDePrueba.TodoCargado(), NullLogger<ServicioCalculoTareo>.Instance);
        var periodo = await contexto.Periodos.AsNoTracking().SingleAsync(p => p.Id == 1);
        await migrador.MigrateAsync(EsquemaB2);
        await contexto.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tareo_diario (periodo_id, trabajador_id, fecha, turno_id, minutos_trabajados,
                minutos_ordinarios, minutos_extra25, minutos_extra35, minutos_nocturnos, minutos_extra25_nocturnos,
                minutos_extra35_nocturnos, minutos_tardanza, minutos_salida_anticipada, tipo_dia_no_laborable,
                estado, calculado_en, creado_en, activo)
            VALUES ({periodo.Id}, {trabajador.Id}, {Inicio.AddDays(1)}, 2, 480, 480, 0, 0, 360, 0,
                0, 0, 0, 'Ninguno', 'Puntual', '2026-07-31 20:00:00', '2026-07-31 20:00:00', 1)
            """);

        await migrador.MigrateAsync();
        contexto.Database.HasPendingModelChanges().ShouldBeFalse();
        (await contexto.ExcepcionesTurno.CountAsync()).ShouldBe(0);
        (await FotografiarAsignacionesAsync(contexto)).ShouldBe(antes);
        var tareoLegado = await contexto.TareosDiarios.AsNoTracking().SingleAsync();
        tareoLegado.MinutosOrdinarios.ShouldBe(480);
        tareoLegado.MinutosNocturnos.ShouldBe(360);
        tareoLegado.ContextoProgramacionJson.ShouldBeNull();
        await calculo.RecalcularPeriodoAsync(periodo.Id, "prueba");
        var tareoDespues = await contexto.TareosDiarios.AsNoTracking().SingleAsync(t => t.Id == tareoLegado.Id);
        tareoDespues.TurnoId.ShouldBe(2);
        ContextoProgramacionTareo.Leer(tareoDespues.ContextoProgramacionJson).ShouldNotBeNull();
        var selector = new ResolvedorProgramacionEfectiva(contexto);
        var historial = await selector.ResolverAsync(trabajador.Id, Inicio.AddDays(1), 1);
        historial.Origen.ShouldBe(OrigenProgramacionEfectiva.TurnoFijo);
        historial.ExcepcionId.ShouldBeNull();
        historial.TurnoId.ShouldBe(2);
        (await selector.ResolverAsync(trabajador.Id, Inicio.AddDays(2), 1)).TurnoId.ShouldBe(1);
        var cicloImportado = await selector.ResolverAsync(importado.Id, Inicio.AddDays(1), 1);
        cicloImportado.AsignacionBase!.CuadrillaId.ShouldBe(cuadrilla.Id);
        cicloImportado.TurnoId.ShouldBe(2);
        cicloImportado.DiaDentroDelTramo.ShouldBe(1);
        (await contexto.SolicitudesCambioTurno.AsNoTracking().SingleAsync(s => s.Id == solicitudLegada)).Estado.ShouldBe(EstadoSolicitud.Aprobada);

        var desde = Inicio.AddDays(3);
        var hasta = desde.AddDays(1);
        var origen = ResolvedorProgramacionEfectivaTests.CrearExcepcion(trabajador, desde, hasta, 2);
        contexto.ExcepcionesTurno.Add(origen);
        await contexto.SaveChangesAsync();
        await RechazarAsync(InsertarAsync(contexto, trabajador, hasta, hasta.AddDays(1)), "solape autorizado");
        await RechazarAsync(InsertarAsync(contexto, trabajador, hasta.AddDays(2), hasta.AddDays(1)), "CK_excepcion_turno_fechas");
        await RechazarAsync(InsertarAsync(contexto, trabajador, hasta.AddDays(1), hasta.AddDays(1), turno: 9999), "FOREIGN KEY");
        await RechazarAsync(InsertarAsync(contexto, trabajador, hasta.AddDays(1), hasta.AddDays(1), planta: 2), "vinculo o planta incompatibles");
        await RechazarAsync(InsertarAsync(contexto, trabajador, hasta.AddDays(1), hasta.AddDays(1), solicitud: solicitudLegada), "solicitud incompatible");
        await RechazarAsync(InsertarAsync(contexto, trabajador, desde, hasta, reemplaza: origen.Id), "reemplazo incompatible");

        var solicitudNueva = new SolicitudCambioTurno
        {
            TrabajadorId = trabajador.Id, FechaEfectiva = hasta.AddDays(2), TurnoSolicitadoId = 2, Estado = EstadoSolicitud.Aprobada,
            Motivo = "Prueba de FK", SolicitadoPorUsuario = "solicitante", SolicitadoEn = DateTime.Now,
            ResueltoPorUsuario = "coordinador", ResueltoEn = DateTime.Now
        };
        contexto.Add(solicitudNueva);
        await contexto.SaveChangesAsync();
        await InsertarAsync(contexto, trabajador, solicitudNueva.FechaEfectiva, solicitudNueva.FechaEfectiva, solicitud: solicitudNueva.Id);
        var conSolicitud = await contexto.ExcepcionesTurno.SingleAsync(e => e.SolicitudOrigenId == solicitudNueva.Id);
        (await selector.ResolverAsync(trabajador.Id, solicitudNueva.FechaEfectiva, 1)).SolicitudOrigenId.ShouldBe(solicitudNueva.Id);
        var fk = await Should.ThrowAsync<SqliteException>(() => contexto.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM solicitud_cambio_turno WHERE id = {solicitudNueva.Id}"));
        fk.SqliteErrorCode.ShouldBe(19);
        conSolicitud.Estado = EstadoExcepcionTurno.Anulada;
        conSolicitud.Version++;
        await contexto.SaveChangesAsync();
        await RechazarAsync(InsertarAsync(contexto, trabajador, solicitudNueva.FechaEfectiva, solicitudNueva.FechaEfectiva,
            solicitud: solicitudNueva.Id), "UNIQUE");

        await using (var transaccion = await contexto.Database.BeginTransactionAsync())
        {
            origen.Estado = EstadoExcepcionTurno.Sustituida;
            origen.Version++;
            await contexto.SaveChangesAsync();
            await RechazarAsync(InsertarAsync(contexto, trabajador, desde, hasta.AddDays(1), reemplaza: origen.Id), "reemplazo incompatible");
            await transaccion.RollbackAsync();
        }

        contexto.ChangeTracker.Clear();
        origen = await contexto.ExcepcionesTurno.SingleAsync(e => e.Id == origen.Id);
        origen.Estado.ShouldBe(EstadoExcepcionTurno.Autorizada);
        origen.Version.ShouldBe(0);
        (await contexto.ExcepcionesTurno.CountAsync()).ShouldBe(2);
        await using (var transaccion = await contexto.Database.BeginTransactionAsync())
        {
            origen.Estado = EstadoExcepcionTurno.Sustituida;
            origen.Version++;
            await contexto.SaveChangesAsync();
            await InsertarAsync(contexto, trabajador, desde, hasta, turno: 1, reemplaza: origen.Id);
            await transaccion.CommitAsync();
        }

        var sucesora = await contexto.ExcepcionesTurno.SingleAsync(e => e.ReemplazaExcepcionId == origen.Id);
        (await selector.ResolverAsync(trabajador.Id, desde, 1)).ExcepcionId.ShouldBe(sucesora.Id);
        await RechazarAsync(contexto.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE excepcion_turno SET reemplaza_excepcion_id = {sucesora.Id} WHERE id = {origen.Id}"), "identidad inmutable");
        await RechazarAsync(contexto.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM excepcion_turno WHERE id = {origen.Id}"), "historial inmutable");

        await using var segundo = new MarcacionDbContext(opciones);
        var copia = await segundo.ExcepcionesTurno.SingleAsync(e => e.Id == sucesora.Id);
        sucesora.Estado = EstadoExcepcionTurno.Anulada;
        sucesora.Version++;
        await contexto.SaveChangesAsync();
        copia.Estado = EstadoExcepcionTurno.Sustituida;
        copia.Version++;
        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => segundo.SaveChangesAsync());
        (await selector.ResolverAsync(trabajador.Id, desde, 1)).Origen.ShouldBe(OrigenProgramacionEfectiva.TurnoFijo);
        (await FotografiarAsignacionesAsync(contexto)).ShouldBe(antes);
    }

    private static async Task RechazarAsync(Task<int> escritura, string motivo)
    {
        var error = await Should.ThrowAsync<SqliteException>(() => escritura);
        error.Message.ShouldContain(motivo);
    }

    private static Task<int> InsertarAsync(MarcacionDbContext contexto, Trabajador trabajador, DateOnly desde, DateOnly hasta,
        long turno = 2, long planta = 1, long? solicitud = null, long? reemplaza = null) =>
        contexto.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO excepcion_turno (trabajador_id, periodo_laboral_id, planta_id, fecha_inicio, fecha_fin,
                turno_id, solicitud_origen_id, autorizado_por_usuario, autorizado_en, motivo_autorizacion, estado,
                version, reemplaza_excepcion_id, creado_en)
            VALUES ({trabajador.Id}, {trabajador.PeriodosLaborales.Single().Id}, {planta}, {desde}, {hasta},
                {turno}, {solicitud}, 'coordinador', '2026-07-01', 'prueba', 1, 0, {reemplaza}, '2026-07-01')
            """);

    private static Task<List<(long Id, long? Turno, long? Cuadrilla, DateOnly Desde, DateOnly? Hasta)>> FotografiarAsignacionesAsync(MarcacionDbContext contexto) =>
        contexto.AsignacionesTurno.AsNoTracking().OrderBy(a => a.Id)
            .Select(a => new ValueTuple<long, long?, long?, DateOnly, DateOnly?>(a.Id, a.TurnoId, a.CuadrillaId, a.FechaInicio, a.FechaFin)).ToListAsync();

    private static Trabajador CrearTrabajador(string documento)
    {
        var trabajador = new Trabajador
        {
            NumeroDocumento = documento, TipoDocumentoId = 1, Nombres = "Prueba", ApellidoPaterno = "Migración",
            ApellidoMaterno = "B2", Sexo = Sexo.Masculino, EmpresaId = 1, PlantaId = 1, PuestoId = 1,
            TipoPlanilla = TipoPlanilla.Obrero, FechaIngreso = Inicio
        };
        trabajador.AbrirVinculo("prueba");
        return trabajador;
    }
}
