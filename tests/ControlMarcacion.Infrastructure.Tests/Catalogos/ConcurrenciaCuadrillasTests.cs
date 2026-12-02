using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Personal;
using ControlMarcacion.Application.Personal.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Consultas;
using ControlMarcacion.Infrastructure.Persistencia.Repositorios;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Catalogos;

public sealed class ConcurrenciaCuadrillasTests : IAsyncLifetime
{
    private static readonly DateOnly Inicio = new(2031, 7, 7);
    private static readonly DateOnly Fin = Inicio.AddDays(13);
    private static readonly DateOnly Cambio = Inicio.AddDays(7);
    private readonly string ruta = Path.Combine(Path.GetTempPath(), $"cuadrillas-{Guid.NewGuid():N}.db");
    private long cuadrillaId;
    private long periodoId;

    public async Task InitializeAsync()
    {
        await using var contexto = CrearContexto();
        await contexto.Database.EnsureCreatedAsync();
        // Con WAL el segundo contexto puede confirmar mientras el primero conserva
        // su instantánea. Las señales de la prueba fijan ese orden sin dormir.
        await contexto.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL");

        var cuadrilla = new Cuadrilla { Codigo = "C1B", Nombre = "Concurrencia", PlantaId = 1 };
        var periodo = new Periodo
        {
            Codigo = "C1B",
            Nombre = "Julio 2031",
            FechaInicio = new DateOnly(2031, 7, 1),
            FechaFin = new DateOnly(2031, 7, 31)
        };
        contexto.AddRange(cuadrilla, periodo);
        await contexto.SaveChangesAsync();
        cuadrillaId = cuadrilla.Id;
        periodoId = periodo.Id;
    }

    public Task DisposeAsync()
    {
        File.Delete(ruta);
        File.Delete(ruta + "-wal");
        File.Delete(ruta + "-shm");
        return Task.CompletedTask;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cierre_y_rotacion_respetan_el_orden_de_confirmacion(bool cierrePrimero)
    {
        await SembrarSecuenciaAsync();
        var pausa = new PausaAntesDeGuardar();
        await using var pausado = CrearContexto(pausa);
        await using var ganador = CrearContexto();
        var mover = new CorrerRotacionRequest { CuadrillaId = cuadrillaId, Desde = Cambio, Dias = -1 };

        var pendiente = cierrePrimero
            ? Servicio(pausado).CorrerRotacionAsync(mover, "coordinador")
            : new ServicioPeriodos(pausado).CerrarAsync(periodoId, "cierre");
        try
        {
            await pausa.EsperarAsync();
            if (cierrePrimero)
            {
                await new ServicioPeriodos(ganador).CerrarAsync(periodoId, "cierre");
            }
            else
            {
                await Servicio(ganador).CorrerRotacionAsync(mover, "coordinador");
            }
        }
        finally
        {
            pausa.Continuar();
        }

        if (cierrePrimero)
        {
            var error = await Should.ThrowAsync<ReglaNegocioException>(() => pendiente);
            error.Message.ShouldContain("No se guardó nada");
            (await pausado.SaveChangesAsync()).ShouldBe(0);
        }
        else
        {
            // Si la rotación gana, el cierre no puede acreditar vigencia con la instantánea anterior.
            var rechazo = await Should.ThrowAsync<ReglaNegocioException>(() => pendiente);
            rechazo.Message.ShouldContain("No se guardó nada");
            await using var nuevoCierre = CrearContexto();
            var abierto = await nuevoCierre.Periodos.AsNoTracking().SingleAsync(p => p.Id == periodoId);
            abierto.Estado.ShouldBe(EstadoPeriodo.Abierto);
            await new ServicioPeriodos(nuevoCierre).CerrarAsync(periodoId, "cierre");
        }

        await using var verificador = CrearContexto();
        var periodo = await verificador.Periodos.SingleAsync(p => p.Id == periodoId);
        periodo.Estado.ShouldBe(EstadoPeriodo.Cerrado);
        periodo.Version.ShouldBe(1);
        var secuencias = await SecuenciasAsync(verificador);
        secuencias.Count.ShouldBe(cierrePrimero ? 1 : 2);
        secuencias[0].FechaFin.ShouldBe(cierrePrimero ? Fin : Cambio.AddDays(-1));
        if (!cierrePrimero)
        {
            secuencias[1].FechaAncla.ShouldBe(Inicio.AddDays(-1));
            secuencias[1].FechaFin.ShouldBe(Fin.AddDays(-1));
        }

        var errorCerrado = await Should.ThrowAsync<ReglaNegocioException>(
            () => Servicio(verificador).ProgramarAsync(Secuencia(Cambio, 2), "coordinador"));
        errorCerrado.Message.ShouldContain("está cerrado");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dos_coordinadores_no_pueden_confirmar_la_misma_instantanea(bool conSecuencia)
    {
        if (conSecuencia)
        {
            await SembrarSecuenciaAsync();
        }

        var pausa = new PausaAntesDeGuardar();
        await using var pausado = CrearContexto(pausa);
        await using var ganador = CrearContexto();
        var pendiente = Servicio(pausado).ProgramarAsync(Secuencia(Cambio, 1), "primero");
        try
        {
            await pausa.EsperarAsync();
            await Servicio(ganador).ProgramarAsync(Secuencia(Cambio, 2), "segundo");
        }
        finally
        {
            pausa.Continuar();
        }

        var error = await Should.ThrowAsync<ReglaNegocioException>(() => pendiente);
        error.Message.ShouldContain("No se guardó nada");
        (await pausado.SaveChangesAsync()).ShouldBe(0);

        await using var verificador = CrearContexto();
        var secuencias = await SecuenciasAsync(verificador);
        secuencias.Count.ShouldBe(conSecuencia ? 2 : 1);
        if (conSecuencia)
        {
            secuencias[0].FechaFin.ShouldBe(Cambio.AddDays(-1));
        }

        secuencias[^1].Tramos.Single().TurnoId.ShouldBe(2);
        secuencias[^1].CreadoPor.ShouldBe("segundo");
        (await verificador.Periodos.SingleAsync(p => p.Id == periodoId)).Version.ShouldBe(0);
    }

    [Fact]
    public async Task La_baja_concurrente_impide_confirmar_una_programacion_que_leyo_la_cuadrilla_activa()
    {
        var pausa = new PausaAntesDeGuardar();
        await using var pausado = CrearContexto(pausa);
        await using var ganador = CrearContexto();
        var pendiente = Servicio(pausado).ProgramarAsync(Secuencia(Cambio, 1), "programación");
        try
        {
            await pausa.EsperarAsync();
            await Servicio(ganador).CambiarEstadoAsync(cuadrillaId, false, "baja");
        }
        finally
        {
            pausa.Continuar();
        }

        var error = await Should.ThrowAsync<ReglaNegocioException>(() => pendiente);
        error.Message.ShouldContain("No se guardó nada");
        (await SecuenciasAsync(ganador)).ShouldBeEmpty();
        (await ganador.Cuadrillas.AsNoTracking().SingleAsync(c => c.Id == cuadrillaId)).Activo.ShouldBeFalse();
    }

    [Fact]
    public async Task Sin_WAL_un_escritor_existente_produce_un_rechazo_recuperable()
    {
        await using var escritor = CrearContexto();
        await escritor.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=DELETE");
        await escritor.Database.OpenConnectionAsync();
        await using (var bloqueo = ((SqliteConnection)escritor.Database.GetDbConnection())
            .BeginTransaction(deferred: false))
        {
            await using var lector = CrearContexto();
            var error = await Should.ThrowAsync<ReglaNegocioException>(
                () => Servicio(lector).ProgramarAsync(Secuencia(Cambio, 2), "coordinador"));
            error.Message.ShouldContain("No se guardó nada");
        }

        (await SecuenciasAsync(escritor)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Incorporacion_no_confirma_si_gana_el_cierre_o_la_baja(bool cerrarPeriodo)
    {
        await using var ganador = CrearContexto();
        var trabajador = new Trabajador
        {
            TipoDocumentoId = 1, NumeroDocumento = "41300991", ApellidoPaterno = "CUADRILLAS",
            ApellidoMaterno = "CONCURRENCIA", Nombres = "PRUEBA", EmpresaId = 1, PlantaId = 1,
            PuestoId = 1, FechaIngreso = Inicio, Sexo = Sexo.Femenino, TipoPlanilla = TipoPlanilla.Obrero
        };
        trabajador.AbrirVinculo("tester");
        ganador.Trabajadores.Add(trabajador);
        await ganador.SaveChangesAsync();

        var pausa = new PausaAntesDeGuardar();
        await using var pausado = CrearContexto(pausa);
        var alcance = new AlcanceSinRestriccion();
        var personal = new ServicioTrabajadores(
            new TrabajadorRepository(pausado), new ConsultaTrabajadores(pausado, alcance),
            new ConsultaCatalogos(pausado, alcance), alcance, new ServicioMarcadores(pausado),
            new ServicioPeriodos(pausado));
        var pendiente = personal.AsignarCuadrillaAsync(new AsignarCuadrillaRequest
        {
            CuadrillaId = cuadrillaId, Desde = Inicio, TrabajadorIds = [trabajador.Id]
        }, "coordinador");

        try
        {
            await pausa.EsperarAsync();
            if (cerrarPeriodo)
            {
                await new ServicioPeriodos(ganador).CerrarAsync(periodoId, "cierre");
            }
            else
            {
                await Servicio(ganador).CambiarEstadoAsync(cuadrillaId, false, "baja");
            }
        }
        finally
        {
            pausa.Continuar();
        }

        var error = await Should.ThrowAsync<ReglaNegocioException>(() => pendiente);
        error.Message.ShouldContain("No se guardó nada");
        (await ganador.AsignacionesTurno.AnyAsync(a => a.TrabajadorId == trabajador.Id)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Vigencias_invalidas_o_superpuestas_impiden_reprogramar(bool invertida)
    {
        await SembrarSecuenciaAsync();
        await using var contexto = CrearContexto();
        contexto.ProgramacionesCuadrilla.Add(new ProgramacionCuadrilla
        {
            CuadrillaId = cuadrillaId,
            FechaInicio = Cambio,
            FechaAncla = Cambio,
            FechaFin = invertida ? Cambio.AddDays(-1) : Fin
        });
        await contexto.SaveChangesAsync();

        var error = await Should.ThrowAsync<ReglaNegocioException>(
            () => Servicio(contexto).ProgramarAsync(Secuencia(Cambio, 2), "coordinador"));
        error.Message.ShouldContain("inválidas o solapadas");
        var secuencias = await SecuenciasAsync(contexto);
        secuencias.Count.ShouldBe(2);
        secuencias.ShouldAllBe(s => s.Activo);
        secuencias[0].FechaFin.ShouldBe(Fin);
    }

    [Fact]
    public async Task Adelantar_desde_el_ultimo_dia_rechaza_fin_invertido_sin_recortar_la_secuencia()
    {
        await SembrarSecuenciaAsync();
        await using var contexto = CrearContexto();
        var error = await Should.ThrowAsync<ReglaNegocioException>(() => Servicio(contexto).CorrerRotacionAsync(
            new CorrerRotacionRequest { CuadrillaId = cuadrillaId, Desde = Fin, Dias = -1 }, "coordinador"));
        error.Message.ShouldContain("antes de su inicio");
        var original = (await SecuenciasAsync(contexto)).Single();
        original.Activo.ShouldBeTrue();
        original.FechaFin.ShouldBe(Fin);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Continuidad_automatica_rechaza_cierre_concurrente_y_periodo_ya_cerrado(bool temporal)
    {
        await using var ganador = CrearContexto();
        await Servicio(ganador).ProgramarAsync(Secuencia(Inicio, 1) with
        {
            Modalidad = ModalidadProgramacionCuadrilla.Automatica
        }, "origen");
        var solicitud = Secuencia(Cambio, 2) with
        {
            Modalidad = ModalidadProgramacionCuadrilla.Automatica,
            TipoVigencia = temporal ? TipoVigenciaProgramacionCuadrilla.Temporal : TipoVigenciaProgramacionCuadrilla.Habitual,
            Hasta = temporal ? Cambio.AddDays(2) : null
        };

        var pausa = new PausaAntesDeGuardar();
        await using var pausado = CrearContexto(pausa);
        var pendiente = Servicio(pausado).ProgramarAsync(solicitud, "coordinador");
        try
        {
            await pausa.EsperarAsync();
            await new ServicioPeriodos(ganador).CerrarAsync(periodoId, "cierre");
        }
        finally
        {
            pausa.Continuar();
        }

        var concurrente = await Should.ThrowAsync<ReglaNegocioException>(() => pendiente);
        concurrente.Message.ShouldContain("No se guardó nada");
        (await pausado.SaveChangesAsync()).ShouldBe(0);
        await using var verificador = CrearContexto();
        var cerrado = await Should.ThrowAsync<ReglaNegocioException>(
            () => Servicio(verificador).ProgramarAsync(solicitud, "coordinador"));
        cerrado.Message.ShouldContain("está cerrado");
        var original = (await SecuenciasAsync(verificador)).Single();
        original.FechaAncla.ShouldBe(Inicio);
        original.FechaFin.ShouldBeNull();
        original.TurnoEn(Cambio).ShouldBe(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sustitucion_concurrente_o_cierre_revierte_toda_la_operacion(bool cerrar)
    {
        await using var ganador = CrearContexto();
        var habitual = Secuencia(Inicio, 1) with { Modalidad = ModalidadProgramacionCuadrilla.Automatica };
        await Servicio(ganador).ProgramarAsync(habitual, "habitual");
        var temporal = Secuencia(Cambio, 2) with
        {
            Modalidad = habitual.Modalidad, TipoVigencia = TipoVigenciaProgramacionCuadrilla.Temporal,
            Hasta = Cambio.AddDays(3)
        };
        await Servicio(ganador).ProgramarAsync(temporal, "temporal");
        var reemplazo = temporal with { Desde = Cambio.AddDays(1), Hasta = Cambio.AddDays(4) };

        var pausa = new PausaAntesDeGuardar();
        await using var pausado = CrearContexto(pausa);
        var pendiente = Servicio(pausado).SustituirTemporalAsync(reemplazo, true, "segundo");
        try
        {
            await pausa.EsperarAsync();
            if (cerrar)
            {
                await new ServicioPeriodos(ganador).CerrarAsync(periodoId, "cierre");
            }
            else
            {
                await Servicio(ganador).SustituirTemporalAsync(reemplazo, true, "primero");
            }
        }
        finally
        {
            pausa.Continuar();
        }

        var error = await Should.ThrowAsync<ReglaNegocioException>(() => pendiente);
        error.Message.ShouldContain("No se guardó nada");
        (await pausado.SaveChangesAsync()).ShouldBe(0);
        await using var verificador = CrearContexto();
        (await verificador.SustitucionesTemporalesCuadrilla.CountAsync()).ShouldBe(cerrar ? 0 : 1);
        var secuencias = await SecuenciasAsync(verificador);
        secuencias.ShouldNotContain(p => p.CreadoPor == "segundo");
        if (cerrar)
        {
            await Should.ThrowAsync<ReglaNegocioException>(() => Servicio(verificador)
                .SustituirTemporalAsync(reemplazo, true, "cerrado"));
            secuencias.Count.ShouldBe(3);
            (await verificador.DerivacionesProgramacionCuadrilla.CountAsync()).ShouldBe(0);
        }
    }

    private async Task SembrarSecuenciaAsync()
    {
        await using var contexto = CrearContexto();
        await Servicio(contexto).ProgramarAsync(Secuencia(Inicio, 1), "origen");
    }

    private ProgramarCuadrillaRequest Secuencia(DateOnly desde, long turno) => new()
    {
        CuadrillaId = cuadrillaId,
        Desde = desde,
        Tramos = [new TramoProgramadoRequest { TurnoId = turno, Dias = 14 }]
    };

    private Task<List<ProgramacionCuadrilla>> SecuenciasAsync(MarcacionDbContext contexto) =>
        contexto.ProgramacionesCuadrilla.AsNoTracking().Include(p => p.Tramos)
            .Where(p => p.CuadrillaId == cuadrillaId).OrderBy(p => p.FechaInicio).ToListAsync();

    private MarcacionDbContext CrearContexto(params IInterceptor[] interceptores)
    {
        var conexion = new SqliteConnectionStringBuilder { DataSource = ruta, Pooling = false, DefaultTimeout = 1 };
        return new MarcacionDbContext(new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseSqlite(conexion.ToString(), opciones => opciones.CommandTimeout(1))
            .AddInterceptors(interceptores)
            .Options);
    }

    private static ServicioCuadrillas Servicio(MarcacionDbContext contexto) =>
        new(contexto, new AlcanceSinRestriccion());

    private sealed class PausaAntesDeGuardar : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource leyo = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource continuar = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task EsperarAsync() => leyo.Task.WaitAsync(TimeSpan.FromSeconds(15));

        public void Continuar() => continuar.TrySetResult();

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            leyo.TrySetResult();
            await continuar.Task.WaitAsync(cancellationToken);
            return result;
        }
    }
}
