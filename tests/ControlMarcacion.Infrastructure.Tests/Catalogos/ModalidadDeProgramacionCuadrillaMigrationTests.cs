using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Catalogos;

public sealed class ModalidadDeProgramacionCuadrillaMigrationTests
{
    private const string Anterior = "20261119022325_ContextoDeTurnosVecinos";
    private const string Nueva = "20261119030146_ModalidadDeProgramacionCuadrilla";
    private const string VigenciasTemporales = "20261119134752_VigenciasTemporalesDeCuadrilla";
    private const string SustitucionesTemporales = "20261119144751_SustitucionesTemporalesDeCuadrilla";

    [Fact]
    public async Task Migracion_aditiva_conserva_secuencia_de_fin_nulo_e_importacion_y_valida_la_modalidad()
    {
        await using var conexion = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await conexion.OpenAsync();
        await using var contexto = new MarcacionDbContext(
            new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite(conexion).Options);
        var migrador = contexto.GetService<IMigrator>();
        await migrador.MigrateAsync(Anterior);
        var tablaOriginal = await RaizDeTablaAsync(conexion);

        await contexto.Database.ExecuteSqlRawAsync("""
            INSERT INTO cuadrilla (id, codigo, nombre, planta_id, creado_en, activo) VALUES
                (9981, 'C2-LEG', 'Secuencia histórica', 1, '2026-11-30 09:00:00', 1),
                (9982, 'IMP-9982', 'Importación histórica', 1, '2026-11-30 09:00:00', 1);
            INSERT INTO programacion_cuadrilla
                (id, cuadrilla_id, fecha_inicio, fecha_fin, fecha_ancla, creado_en, creado_por, activo) VALUES
                (9981, 9981, '2026-12-01', NULL, '2026-12-01', '2026-11-30 09:00:00', 'legado', 1),
                (9982, 9982, '2026-12-03', '2026-12-04', '2026-12-03', '2026-11-30 09:00:00', 'importación', 1);
            INSERT INTO tramo_rotacion (id, programacion_id, orden, tipo, turno_id, dias, creado_en, activo) VALUES
                (9981, 9981, 1, 'Trabajo', 1, 2, '2026-11-30 09:00:00', 1),
                (9982, 9982, 1, 'Trabajo', 2, 1, '2026-11-30 09:00:00', 1),
                (9983, 9982, 2, 'Descanso', NULL, 1, '2026-11-30 09:00:00', 1);
            """);

        var trabajador = new Trabajador
        {
            TipoDocumentoId = 1, NumeroDocumento = "41309982", ApellidoPaterno = "LEGADO", ApellidoMaterno = "C2",
            Nombres = "PRUEBA", Sexo = Sexo.Femenino, EmpresaId = 1, PlantaId = 1, PuestoId = 1,
            FechaIngreso = new DateOnly(2026, 12, 1), TipoPlanilla = TipoPlanilla.Obrero
        };
        trabajador.AsignacionesTurno.Add(new AsignacionTurno
        {
            CuadrillaId = 9981, FechaInicio = trabajador.FechaIngreso, FechaFin = new DateOnly(2026, 12, 2)
        });
        trabajador.AsignacionesTurno.Add(new AsignacionTurno
        {
            CuadrillaId = 9982, FechaInicio = new DateOnly(2026, 12, 3), FechaFin = new DateOnly(2026, 12, 4)
        });
        contexto.Trabajadores.Add(trabajador);
        await contexto.SaveChangesAsync();

        await migrador.MigrateAsync(Nueva);
        await migrador.MigrateAsync(VigenciasTemporales);
        (await RaizDeTablaAsync(conexion)).ShouldBe(tablaOriginal);
        contexto.Database.HasPendingModelChanges().ShouldBeFalse();
        var secuencias = await contexto.ProgramacionesCuadrilla.AsNoTracking().Include(p => p.Tramos)
            .Include(p => p.Cuadrilla).OrderBy(p => p.Id).ToListAsync();
        secuencias.Count.ShouldBe(2);
        secuencias.ShouldAllBe(p => p.Modalidad == ModalidadProgramacionCuadrilla.Finita);
        secuencias.ShouldAllBe(p => p.TipoVigencia == TipoVigenciaProgramacionCuadrilla.Habitual
            && p.ProgramacionOrigenId == null);
        var legado = secuencias[0];
        legado.FechaFin.ShouldBeNull();
        legado.CreadoPor.ShouldBe("legado");
        legado.TurnoEn(new DateOnly(2026, 12, 2)).ShouldBe(1);
        legado.ResolverEn(new DateOnly(2026, 12, 3)).Estado.ShouldBe(EstadoProgramacionDiaria.SinProgramacion);
        var importado = secuencias[1];
        importado.Cuadrilla!.Codigo.ShouldBe("IMP-9982");
        importado.FechaFin.ShouldBe(new DateOnly(2026, 12, 4));
        importado.TurnoEn(new DateOnly(2026, 12, 3)).ShouldBe(2);
        importado.ResolverEn(new DateOnly(2026, 12, 4)).Estado.ShouldBe(EstadoProgramacionDiaria.DescansoProgramado);
        importado.ResolverEn(new DateOnly(2026, 12, 5)).Estado.ShouldBe(EstadoProgramacionDiaria.SinProgramacion);
        (await contexto.AsignacionesTurno.AsNoTracking().Where(a => a.TrabajadorId == trabajador.Id)
            .OrderBy(a => a.FechaInicio).Select(a => a.CuadrillaId).ToListAsync()).ShouldBe([9981L, 9982L]);

        await contexto.Database.ExecuteSqlRawAsync("""
            INSERT INTO programacion_cuadrilla (id, cuadrilla_id, fecha_inicio, fecha_ancla, creado_en, activo)
            VALUES (9983, 9981, '2026-10-01', '2026-10-01', '2026-09-30 09:00:00', 0);
            """);
        (await contexto.ProgramacionesCuadrilla.AsNoTracking().SingleAsync(p => p.Id == 9983))
            .Modalidad.ShouldBe(ModalidadProgramacionCuadrilla.Finita);
        var invalida = await Should.ThrowAsync<SqliteException>(() => contexto.Database.ExecuteSqlRawAsync(
            "UPDATE programacion_cuadrilla SET modalidad = 2 WHERE id = 9983"));
        invalida.SqliteExtendedErrorCode.ShouldBe(275); // SQLITE_CONSTRAINT_CHECK
        var nula = await Should.ThrowAsync<SqliteException>(() => contexto.Database.ExecuteSqlRawAsync(
            "UPDATE programacion_cuadrilla SET modalidad = NULL WHERE id = 9983"));
        nula.SqliteExtendedErrorCode.ShouldBe(1299); // SQLITE_CONSTRAINT_NOTNULL

        await contexto.Database.ExecuteSqlRawAsync("UPDATE programacion_cuadrilla SET modalidad = 1 WHERE id = 9983");
        var reversion = await Should.ThrowAsync<SqliteException>(() => migrador.MigrateAsync(Anterior));
        reversion.Message.ShouldContain("CK_reversion_sin_rotaciones_automaticas");
        await contexto.Database.ExecuteSqlRawAsync("DELETE FROM programacion_cuadrilla WHERE id = 9983");
        await migrador.MigrateAsync(Anterior);
        (await RaizDeTablaAsync(conexion)).ShouldBe(tablaOriginal);
        await migrador.MigrateAsync(Nueva);
        await migrador.MigrateAsync(VigenciasTemporales);
        (await contexto.ProgramacionesCuadrilla.CountAsync()).ShouldBe(2);

        await new ServicioCuadrillas(contexto, new AlcanceSinRestriccion()).ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = 9981, Desde = new DateOnly(2026, 12, 1), Hasta = new DateOnly(2026, 12, 1),
                TipoVigencia = TipoVigenciaProgramacionCuadrilla.Temporal,
                Tramos = [new TramoProgramadoRequest { TurnoId = 2, Dias = 2 }]
            }, "temporal");
        var derivadas = await contexto.ProgramacionesCuadrilla.AsNoTracking()
            .Where(p => p.CuadrillaId == 9981 && p.Activo).OrderBy(p => p.FechaInicio).ToListAsync();
        derivadas.Count.ShouldBe(2);
        derivadas[0].ProgramacionOrigenId.ShouldBe(9981);
        derivadas[1].ProgramacionOrigenId.ShouldBe(derivadas[0].Id);
        derivadas[1].FechaFin.ShouldBe(new DateOnly(2026, 12, 2));

        foreach (var (cuadrilla, tipo, origen) in new[] { (9982, 1, 9981L), (9981, 2, 9981L), (9981, 1, 99999L) })
        {
            var error = await Should.ThrowAsync<SqliteException>(() => contexto.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO programacion_cuadrilla
                    (cuadrilla_id, fecha_inicio, fecha_fin, fecha_ancla, creado_en, activo, tipo_vigencia, programacion_origen_id)
                VALUES ({cuadrilla}, '2027-01-01', '2027-01-01', '2027-01-01', '2026-12-31 09:00:00', 1, {tipo}, {origen});
                """));
            error.Message.ShouldContain("origen incompatible");
        }

        var cambioOrigen = await Should.ThrowAsync<SqliteException>(() => contexto.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE programacion_cuadrilla SET programacion_origen_id = 9982 WHERE id = {derivadas[0].Id}"));
        cambioOrigen.Message.ShouldContain("procedencia inmutable");
        // Se quitan los tramos en la misma transacción para aislar la restricción del
        // origen. La excepción revierte también esa eliminación.
        await using (var transaccion = await contexto.Database.BeginTransactionAsync())
        {
            await contexto.Database.ExecuteSqlRawAsync("DELETE FROM tramo_rotacion WHERE programacion_id = 9981");
            var eliminar = await Should.ThrowAsync<SqliteException>(() => contexto.Database.ExecuteSqlRawAsync(
                "DELETE FROM programacion_cuadrilla WHERE id = 9981"));
            eliminar.SqliteErrorCode.ShouldBe(19);
            await transaccion.RollbackAsync();
        }

        var perdidas = await Should.ThrowAsync<SqliteException>(() => migrador.MigrateAsync(Nueva));
        perdidas.Message.ShouldContain("CK_reversion_sin_vigencias_derivadas");
        (await contexto.ProgramacionesCuadrilla.CountAsync()).ShouldBe(4);

        await migrador.MigrateAsync(SustitucionesTemporales);
        (await RaizDeTablaAsync(conexion)).ShouldBe(tablaOriginal);
        (await contexto.ProgramacionesCuadrilla.CountAsync()).ShouldBe(4);
        (await contexto.ProgramacionesCuadrilla.AsNoTracking().SingleAsync(p => p.Id == 9982)).FechaFin
            .ShouldBe(new DateOnly(2026, 12, 4));
        // El servicio actual compara con el selector B3A y requiere también la tabla B2.
        await migrador.MigrateAsync();
        var sustitucion = await new ServicioCuadrillas(contexto, new AlcanceSinRestriccion()).SustituirTemporalAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = 9981, Desde = new DateOnly(2026, 12, 1), Hasta = new DateOnly(2026, 12, 1),
                TipoVigencia = TipoVigenciaProgramacionCuadrilla.Temporal,
                Tramos = [new TramoProgramadoRequest { TurnoId = 1, Dias = 2 }]
            }, true, "sustitución");
        (await contexto.DerivacionesProgramacionCuadrilla.CountAsync()).ShouldBe(2);
        (await contexto.ProgramacionesCuadrilla.AsNoTracking().SingleAsync(p => p.Id == derivadas[0].Id))
            .Activo.ShouldBeFalse();
        var retorno = await contexto.ProgramacionesCuadrilla.AsNoTracking().SingleAsync(p => p.Id == sustitucion.Retornos.Single().ProgramacionId);
        retorno.FechaFin.ShouldBe(new DateOnly(2026, 12, 2));
        retorno.ProgramacionOrigenId.ShouldBe(sustitucion.Reemplazo.ProgramacionId);

        foreach (var (fuente, resultante) in new[]
        {
            (9982L, sustitucion.Reemplazo.ProgramacionId), (sustitucion.Reemplazo.ProgramacionId, derivadas[0].Id)
        })
        {
            var error = await Should.ThrowAsync<SqliteException>(() => contexto.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO derivacion_programacion_cuadrilla (sustitucion_id, fuente_id, resultante_id, tipo)
                VALUES ({sustitucion.SustitucionId}, {fuente}, {resultante}, 2)
                """));
            error.Message.ShouldContain("fuente incompatible o ciclo");
        }

        var reversionSustitucion = await Should.ThrowAsync<SqliteException>(() => migrador.MigrateAsync(VigenciasTemporales));
        reversionSustitucion.Message.ShouldContain("CK_reversion_sin_sustituciones");
        (await contexto.SustitucionesTemporalesCuadrilla.CountAsync()).ShouldBe(1);
        await using var fks = conexion.CreateCommand();
        fks.CommandText = "PRAGMA foreign_key_check";
        (await fks.ExecuteScalarAsync()).ShouldBeNull();
    }

    private static async Task<long> RaizDeTablaAsync(SqliteConnection conexion)
    {
        await using var consulta = conexion.CreateCommand();
        consulta.CommandText = "SELECT rootpage FROM sqlite_schema WHERE name = 'programacion_cuadrilla'";
        return (long)(await consulta.ExecuteScalarAsync())!;
    }
}
