using ControlMarcacion.Application.MarcacionesProvisionales;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.MarcacionesProvisionales;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.MarcacionesProvisionales;
using ControlMarcacion.Infrastructure.Persistencia;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.MarcacionesProvisionales;

/// <summary>
/// Fase 1 del PMV: consulta por planta completa.
/// Verifica que el padrón venga de <see cref="Trabajador"/> / <see cref="PeriodoLaboral"/>
/// y no solo de <see cref="AsignacionMarcador"/>; que los IDs de equipos distintos no
/// se mezclen; que las altas/ceses dentro del rango se respeten; y que el aislamiento
/// por planta siga cerrando el acceso.
/// </summary>
public sealed class ConsultaProvisionalPorPlantaTests : IDisposable
{
    private const long PlantaDetergentes = 1;
    private const long EmpresaConsulting = 1;
    private const long PuestoOperario = 1;
    private const long TipoDocumentoDni = 1;

    private static readonly DateOnly Dia1 = new(2026, 7, 15);
    private static readonly DateOnly Dia2 = new(2026, 7, 16);
    private static readonly DateOnly Dia3 = new(2026, 7, 17);

    private readonly SqliteConnection _conexion;
    private readonly MarcacionDbContext _contexto;
    private readonly long _aparatoAL;
    private readonly long _aparatoMZ;
    private readonly long _otraPlantaId;
    private readonly long _aparatoOtraPlanta;
    private readonly Dictionary<long, long> _importacionPorEquipo = new();

    public ConsultaProvisionalPorPlantaTests()
    {
        _conexion = new SqliteConnection("DataSource=:memory:");
        _conexion.Open();

        _contexto = new MarcacionDbContext(
            new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite(_conexion).Options);
        _contexto.Database.EnsureCreated();

        _otraPlantaId = _contexto.Plantas
            .Where(p => p.Id != PlantaDetergentes)
            .Select(p => p.Id)
            .First();

        var al = new EquipoMarcador { Codigo = "DET-AL", Nombre = "A-L", PlantaId = PlantaDetergentes, Activo = true };
        var mz = new EquipoMarcador { Codigo = "DET-MZ", Nombre = "M-Z", PlantaId = PlantaDetergentes, Activo = true };
        var otro = new EquipoMarcador { Codigo = "OTRO", Nombre = "Otro", PlantaId = _otraPlantaId, Activo = true };

        _contexto.EquiposMarcador.AddRange(al, mz, otro);
        _contexto.SaveChanges();

        _aparatoAL = al.Id;
        _aparatoMZ = mz.Id;
        _aparatoOtraPlanta = otro.Id;
    }

    public void Dispose()
    {
        _contexto.Dispose();
        _conexion.Dispose();
    }

    [Fact]
    public async Task Trabajador_con_ID_aparece_con_su_marcacion_y_ID_separado_por_equipo()
    {
        var t1 = await CrearTrabajadorAsync("DOC00001", "LOPEZ", PlantaDetergentes, _aparatoAL, "14",
            new DateOnly(2020, 1, 1), null);
        await MarcarAsync(_aparatoAL, "14", Dia1, new TimeOnly(7, 0));
        await MarcarAsync(_aparatoAL, "14", Dia1, new TimeOnly(19, 0));
        // Mismo IdMarcador "14" en otro equipo, otro trabajador: no debe mezclarse.
        var t2 = await CrearTrabajadorAsync("DOC00002", "GARCIA", PlantaDetergentes, _aparatoMZ, "14",
            new DateOnly(2020, 1, 1), null);

        var servicio = new ServicioConsultaMarcacionProvisional(_contexto, new AlcanceSinRestriccion());
        var r = await servicio.ConsultarPorPlantaAsync(PlantaDetergentes, Dia1, Dia1);

        var fila1 = r.Jornadas.Single(j => j.TrabajadorId == t1 && j.Fecha == Dia1);
        fila1.IdMarcador.ShouldBe("14");
        fila1.EquipoId.ShouldBe(_aparatoAL);
        fila1.HoraIngreso.ShouldBe(new TimeOnly(7, 0));
        fila1.HoraSalida.ShouldBe(new TimeOnly(19, 0));

        var fila2 = r.Jornadas.Single(j => j.TrabajadorId == t2 && j.Fecha == Dia1);
        fila2.IdMarcador.ShouldBe("14");
        fila2.EquipoId.ShouldBe(_aparatoMZ);
        fila2.CantidadMarcaciones.ShouldBe(0);
    }

    [Fact]
    public async Task Trabajador_con_solo_DNI_y_sin_asignacion_aparece_con_IdMarcador_vacio()
    {
        var t = await CrearTrabajadorAsync("DOC99999", "SOLO", PlantaDetergentes, equipoId: null, numero: null,
            new DateOnly(2020, 1, 1), null);

        var servicio = new ServicioConsultaMarcacionProvisional(_contexto, new AlcanceSinRestriccion());
        var r = await servicio.ConsultarPorPlantaAsync(PlantaDetergentes, Dia1, Dia1);

        var fila = r.Jornadas.Single(j => j.TrabajadorId == t);
        fila.IdMarcador.ShouldBe(string.Empty);
        fila.EquipoId.ShouldBe(0);
        fila.NumeroDocumento.ShouldBe("DOC99999");
        fila.HoraIngreso.ShouldBeNull();
        fila.HoraSalida.ShouldBeNull();
        fila.Observacion.ShouldBe("Sin marcaciones registradas");
    }

    [Fact]
    public async Task Alta_y_cese_dentro_del_rango_no_generan_filas_fuera_de_vigencia()
    {
        // Ingresa el día 2 y cesa el día 2 (un solo día vigente).
        var t = await CrearTrabajadorAsync("DOC12345", "NUEVO", PlantaDetergentes, _aparatoAL, "77",
            ingreso: Dia2, cese: Dia2);

        var servicio = new ServicioConsultaMarcacionProvisional(_contexto, new AlcanceSinRestriccion());
        var r = await servicio.ConsultarPorPlantaAsync(PlantaDetergentes, Dia1, Dia3);

        var dias = r.Jornadas.Where(j => j.TrabajadorId == t).Select(j => j.Fecha).ToList();
        dias.ShouldBe([Dia2]);
    }

    [Fact]
    public async Task Multiples_asignaciones_no_duplican_al_mismo_trabajador_en_una_fecha()
    {
        // Mismo trabajador rota de A-L a M-Z el día 2.
        var t = await CrearTrabajadorAsync("DOC00010", "ROTACION", PlantaDetergentes, _aparatoAL, "5",
            new DateOnly(2020, 1, 1), null);

        var trabajador = await _contexto.Trabajadores
            .Include(x => x.AsignacionesMarcador)
            .FirstAsync(x => x.Id == t);
        trabajador.AsignacionesMarcador.First().FechaFin = Dia1;
        trabajador.AsignacionesMarcador.Add(new AsignacionMarcador
        {
            EquipoId = _aparatoMZ,
            IdMarcador = "5",
            FechaInicio = Dia2
        });
        await _contexto.SaveChangesAsync();

        var servicio = new ServicioConsultaMarcacionProvisional(_contexto, new AlcanceSinRestriccion());
        var r = await servicio.ConsultarPorPlantaAsync(PlantaDetergentes, Dia1, Dia3);

        r.Jornadas.Count(j => j.TrabajadorId == t && j.Fecha == Dia1).ShouldBe(1);
        r.Jornadas.Count(j => j.TrabajadorId == t && j.Fecha == Dia2).ShouldBe(1);
        r.Jornadas.Count(j => j.TrabajadorId == t && j.Fecha == Dia3).ShouldBe(1);

        // El día 1 toma la asignación A-L; el día 2 y 3, la M-Z.
        r.Jornadas.Single(j => j.TrabajadorId == t && j.Fecha == Dia1).EquipoId.ShouldBe(_aparatoAL);
        r.Jornadas.Single(j => j.TrabajadorId == t && j.Fecha == Dia2).EquipoId.ShouldBe(_aparatoMZ);
    }

    [Fact]
    public async Task Modo_por_equipo_no_emite_fila_sin_marcacion_posterior_al_cese()
    {
        // Trabajador cesa el día 1 pero su AsignacionMarcador quedó sin cerrar
        // (regresión H03). En el modo A, el día 2 no debe salir como fila vacía.
        var t = await CrearTrabajadorAsync("DOCCESE", "CESADO", PlantaDetergentes, _aparatoAL, "9",
            ingreso: new DateOnly(2020, 1, 1), cese: Dia1);

        var trabajador = await _contexto.Trabajadores
            .Include(x => x.AsignacionesMarcador)
            .FirstAsync(x => x.Id == t);
        trabajador.AsignacionesMarcador.First().FechaFin = null;
        await _contexto.SaveChangesAsync();

        var servicio = new ServicioConsultaMarcacionProvisional(_contexto, new AlcanceSinRestriccion());
        var r = await servicio.ConsultarAsync(_aparatoAL, Dia1, Dia3);

        var fechas = r.Jornadas.Where(j => j.TrabajadorId == t).Select(j => j.Fecha).ToList();
        fechas.ShouldNotContain(Dia2);
        fechas.ShouldNotContain(Dia3);
    }

    [Fact]
    public async Task Modo_por_planta_conserva_marcaciones_de_equipos_inactivos()
    {
        // Equipo A-L se da de baja HOY, pero tiene marcaciones históricas en el rango.
        var alActivo = await _contexto.EquiposMarcador.FirstAsync(e => e.Id == _aparatoAL);
        alActivo.Activo = false;
        await _contexto.SaveChangesAsync();

        var t = await CrearTrabajadorAsync("DOCINAC", "HIST", PlantaDetergentes, _aparatoAL, "33",
            new DateOnly(2020, 1, 1), null);
        await MarcarAsync(_aparatoAL, "33", Dia1, new TimeOnly(7, 0));

        var servicio = new ServicioConsultaMarcacionProvisional(_contexto, new AlcanceSinRestriccion());
        var r = await servicio.ConsultarPorPlantaAsync(PlantaDetergentes, Dia1, Dia1);

        var fila = r.Jornadas.Single(j => j.TrabajadorId == t && j.Fecha == Dia1);
        fila.EquipoId.ShouldBe(_aparatoAL);
        fila.CantidadMarcaciones.ShouldBe(1);
    }

    [Fact]
    public async Task Alcance_bloquea_consulta_sobre_planta_no_visible()
    {
        await CrearTrabajadorAsync("DOCZZZ", "FUERA", _otraPlantaId, _aparatoOtraPlanta, "1",
            new DateOnly(2020, 1, 1), null);

        var servicio = new ServicioConsultaMarcacionProvisional(
            _contexto, new AlcanceDePlantas(PlantaDetergentes));

        var ex = await Should.ThrowAsync<ReglaNegocioException>(
            () => servicio.ConsultarPorPlantaAsync(_otraPlantaId, Dia1, Dia1));

        ex.Message.ShouldContain("unidad");
    }

    // ------------------------------------------------------------------

    private async Task<long> CrearTrabajadorAsync(
        string documento,
        string apellido,
        long plantaId,
        long? equipoId,
        string? numero,
        DateOnly ingreso,
        DateOnly? cese)
    {
        var trabajador = new Trabajador
        {
            TipoDocumentoId = TipoDocumentoDni,
            NumeroDocumento = documento,
            ApellidoPaterno = apellido,
            ApellidoMaterno = "PRUEBA",
            Nombres = "PMV",
            Sexo = Sexo.Masculino,
            EmpresaId = EmpresaConsulting,
            TipoPlanilla = TipoPlanilla.Obrero,
            PlantaId = plantaId,
            PuestoId = PuestoOperario,
            FechaIngreso = ingreso,
            FechaCese = cese
        };

        if (equipoId.HasValue && numero is not null)
        {
            trabajador.AsignacionesMarcador.Add(new AsignacionMarcador
            {
                EquipoId = equipoId.Value,
                IdMarcador = numero,
                FechaInicio = ingreso,
                FechaFin = cese
            });
        }

        trabajador.AbrirVinculo("prueba");
        _contexto.Trabajadores.Add(trabajador);
        await _contexto.SaveChangesAsync(CancellationToken.None);
        return trabajador.Id;
    }

    private async Task MarcarAsync(long equipoId, string numero, DateOnly fecha, TimeOnly hora)
    {
        if (!_importacionPorEquipo.TryGetValue(equipoId, out var importacionId))
        {
            var importacion = new ImportacionProvisional
            {
                NombreArchivo = $"prov-{equipoId}.dat",
                EquipoId = equipoId,
                HashContenido = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
                FechaCarga = new DateTime(2026, 7, 10, 9, 0, 0),
                CargadoPorUsuario = "test",
                FilasLeidas = 0,
                FilasInsertadas = 0,
                FilasRechazadas = 0
            };
            _contexto.ImportacionesProvisionales.Add(importacion);
            await _contexto.SaveChangesAsync(CancellationToken.None);
            importacionId = importacion.Id;
            _importacionPorEquipo[equipoId] = importacionId;
        }

        _contexto.MarcacionesProvisionales.Add(new MarcacionProvisional
        {
            EquipoId = equipoId,
            IdMarcador = numero,
            FechaHora = fecha.ToDateTime(hora),
            ImportacionProvisionalId = importacionId
        });
        await _contexto.SaveChangesAsync(CancellationToken.None);
    }
}
