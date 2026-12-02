using System.Globalization;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Personal;
using ControlMarcacion.Application.Personal.Dto;
using ControlMarcacion.Application.Programacion.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Auditoria;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Marcaciones;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Auditoria;
using ControlMarcacion.Infrastructure.Persistencia.Consultas;
using ControlMarcacion.Infrastructure.Persistencia.Repositorios;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using ControlMarcacion.Infrastructure.Programacion;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;
using Xunit.Abstractions;

namespace ControlMarcacion.Infrastructure.Tests.Programacion;

/// <summary>
/// Cierre técnico de la Fase 3: la programación masiva por intervalos medida contra el
/// <b>cálculo real del tareo</b> (<see cref="ServicioCalculoTareo"/>) y contra las otras dos
/// rutas de asignación, todo sobre una base SQLite temporal con ruta explícita.
/// </summary>
/// <remarks>
/// El sistema calcula únicamente tareo: minutos, tardanzas, extras, nocturnidad, incidencias.
/// Nada de lo que se ejercita aquí produce remuneraciones; la última prueba lo comprueba.
/// </remarks>
public sealed class CierreFase3TareoRealTests : IDisposable
{
    private const long PlantaP01 = 3;
    private static readonly DateOnly IngresoBase = new(2020, 1, 1);

    private readonly ITestOutputHelper _salida;
    private readonly string _ruta = Path.Combine(
        Path.GetTempPath(), $"control-marcacion-cierre-fase3-{Guid.NewGuid():N}.db");

    private readonly MarcacionDbContext _contexto;
    private readonly ServicioCalculoTareo _calculo;
    private readonly long _diu;
    private readonly long _noc;
    private readonly long _tercero;
    private readonly long _equipo;
    private readonly long _periodoNov;
    private int _documento = 60000000;
    private int _marcador = 500;

    public CierreFase3TareoRealTests(ITestOutputHelper salida)
    {
        _salida = salida;
        var proveedor = Substitute.For<IProveedorUsuarioActual>();
        proveedor.Usuario.Returns("coord");

        _contexto = new MarcacionDbContext(new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseSqlite($"Data Source={_ruta}")
            .AddInterceptors(new InterceptorAuditoria(proveedor))
            .Options);
        _contexto.Database.EnsureCreated();

        _diu = _contexto.Turnos.First(t => t.Codigo == "DIU").Id;
        _noc = _contexto.Turnos.First(t => t.Codigo == "NOC").Id;
        // Un tercer turno activo y distinto de DIU/NOC: los sembrados restantes pueden estar inactivos.
        var tarde = new Turno
        {
            Codigo = "TRD", Nombre = "Tarde de prueba", HoraInicio = new TimeOnly(13, 0), HoraFin = new TimeOnly(21, 0),
            MinutosRefrigerio = 0, MinutosTolerancia = 0, MinutosAnticipacionEntrada = 15,
            MinutosAnticipacionSalida = 5, MinutosGraciaSalida = 0, MinutosJornadaOrdinaria = 480,
            DiasAplicables = DiasSemana.Todos, CreadoPor = "test"
        };
        tarde.Versiones.Add(VersionTurno.De(tarde, VersionTurno.VigenciaOriginal, "test"));
        _contexto.Turnos.Add(tarde);
        _contexto.SaveChanges();
        _tercero = tarde.Id;

        var equipo = new EquipoMarcador { Codigo = "P01-A", Nombre = "Planta 1", PlantaId = PlantaP01, Activo = true };
        _contexto.EquiposMarcador.Add(equipo);
        var noviembre = new Periodo
        {
            Codigo = "2026-11", Nombre = "Noviembre 2026",
            FechaInicio = new DateOnly(2026, 11, 1), FechaFin = new DateOnly(2026, 11, 30),
            Estado = EstadoPeriodo.Abierto
        };
        _contexto.Periodos.Add(noviembre);
        _contexto.SaveChanges();
        _equipo = equipo.Id;
        _periodoNov = noviembre.Id;

        _calculo = new ServicioCalculoTareo(
            _contexto, new AlcanceSinRestriccion(), CoberturaDePrueba.TodoCargado(),
            NullLogger<ServicioCalculoTareo>.Instance);
    }

    public void Dispose()
    {
        _contexto.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var ruta in new[] { _ruta, $"{_ruta}-wal", $"{_ruta}-shm" })
        {
            if (File.Exists(ruta))
            {
                File.Delete(ruta);
            }
        }
    }

    // ───────────── servicios ─────────────

    private ServicioProgramacionMasiva Masiva() =>
        new(_contexto, new AlcanceSinRestriccion(), new ServicioPeriodos(_contexto));

    private ServicioTrabajadores Fichas()
    {
        var alcance = new AlcanceSinRestriccion();
        return new ServicioTrabajadores(
            new TrabajadorRepository(_contexto),
            new ConsultaTrabajadores(_contexto, alcance),
            new ConsultaCatalogos(_contexto, new AlcanceSinRestriccion()),
            alcance,
            new ServicioMarcadores(_contexto),
            new ServicioPeriodos(_contexto));
    }

    /// <summary>
    /// Autoriza el reemplazo de todos los ids recibidos: estos escenarios usan la programación
    /// masiva para preparar el tareo, no para probar la conservación por defecto (eso lo cubre
    /// ProgramacionMasivaTests), así que aquí el cambio siempre debe aplicarse.
    /// </summary>
    private async Task<ResultadoProgramacionMasiva> MasivaAsync(long turno, DateOnly fecha, params long[] ids)
    {
        var servicio = Masiva();
        var solicitud = new SolicitudProgramacionMasiva(PlantaP01, turno, fecha, ids, AutorizarReemplazo: ids);
        var previsualizacion = await servicio.PrevisualizarAsync(solicitud);
        return await servicio.ConfirmarAsync(solicitud, previsualizacion.Hash, "coord");
    }

    private async Task IndividualAsync(long trabajadorId, long? turno, long? cuadrilla, DateOnly desde)
    {
        var fichas = Fichas();
        var ficha = await fichas.ObtenerAsync(trabajadorId, CancellationToken.None);
        await fichas.ActualizarAsync(
            new GuardarTrabajadorRequest
            {
                Id = trabajadorId,
                TipoDocumentoId = ficha.TipoDocumentoId,
                NumeroDocumento = ficha.NumeroDocumento,
                ApellidoPaterno = ficha.ApellidoPaterno,
                ApellidoMaterno = ficha.ApellidoMaterno,
                Nombres = ficha.Nombres,
                Sexo = ficha.Sexo,
                EmpresaId = ficha.EmpresaId,
                TipoPlanilla = ficha.TipoPlanilla,
                PlantaId = ficha.PlantaId,
                PuestoId = ficha.PuestoId,
                FechaIngreso = ficha.FechaIngreso,
                TurnoId = turno,
                CuadrillaId = cuadrilla,
                TurnoVigenteDesde = desde
            },
            "coordinador",
            CancellationToken.None);
    }

    // ───────────── datos ─────────────

    private async Task<Trabajador> TrabajadorAsync(
        DateOnly? ingreso = null,
        bool conMarcador = false,
        params (long? Turno, long? Cuadrilla, DateOnly Inicio, DateOnly? Fin)[] asignaciones)
    {
        var documento = (++_documento).ToString(CultureInfo.InvariantCulture);
        var t = new Trabajador
        {
            TipoDocumentoId = 1,
            NumeroDocumento = documento,
            ApellidoPaterno = "CIERRE",
            ApellidoMaterno = $"F3-{documento}",
            Nombres = "PRUEBA",
            Sexo = Sexo.Masculino,
            EmpresaId = 2,
            TipoPlanilla = TipoPlanilla.Obrero,
            PlantaId = PlantaP01,
            PuestoId = 1,
            FechaIngreso = ingreso ?? IngresoBase
        };
        foreach (var (turno, cuadrilla, inicio, fin) in asignaciones)
        {
            t.AsignacionesTurno.Add(new AsignacionTurno
            {
                TurnoId = turno, CuadrillaId = cuadrilla, FechaInicio = inicio, FechaFin = fin
            });
        }

        t.AbrirVinculo("test");
        _contexto.Trabajadores.Add(t);
        await _contexto.SaveChangesAsync();

        if (conMarcador)
        {
            _contexto.AsignacionesMarcador.Add(new AsignacionMarcador
            {
                TrabajadorId = t.Id, EquipoId = _equipo,
                IdMarcador = (++_marcador).ToString(CultureInfo.InvariantCulture),
                FechaInicio = IngresoBase
            });
            await _contexto.SaveChangesAsync();
        }

        return t;
    }

    private async Task MarcarAsync(long trabajadorId, params DateTime[] momentos)
    {
        var carga = new ImportacionMarcador
        {
            NombreArchivo = "cierre-f3.txt", EquipoId = _equipo,
            HashContenido = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            FechaCarga = new DateTime(2026, 11, 20, 9, 0, 0), CargadoPorUsuario = "test",
            FilasLeidas = momentos.Length, FilasInsertadas = momentos.Length
        };
        _contexto.Importaciones.Add(carga);
        await _contexto.SaveChangesAsync();

        var numero = await _contexto.AsignacionesMarcador
            .Where(a => a.TrabajadorId == trabajadorId).Select(a => a.IdMarcador).FirstAsync();
        foreach (var momento in momentos)
        {
            _contexto.MarcacionesCrudas.Add(new MarcacionCruda
            {
                EquipoId = _equipo, IdMarcador = numero, FechaHora = momento, ImportacionId = carga.Id
            });
        }

        await _contexto.SaveChangesAsync();
    }

    private static DateTime H(int dia, int hora, int minuto, int mes = 11) => new(2026, mes, dia, hora, minuto, 0);

    private static DateOnly D(int mes, int dia) => new(2026, mes, dia);

    // ───────────── fotos ─────────────

    private sealed record Foto(
        DateOnly Fecha, long? TurnoId, EstadoTareo Estado, int Trabajados, int Ordinarios, int Extra25,
        int Extra35, int Nocturnos, int Tardanza, int SalidaAnticipada, DateTime? Entrada, DateTime? Salida,
        string? Observacion)
    {
        public override string ToString() =>
            $"{Fecha:MM-dd} turno={TurnoId?.ToString(CultureInfo.InvariantCulture) ?? "-"} {Estado} trab={Trabajados} ord={Ordinarios} " +
            $"x25={Extra25} x35={Extra35} noct={Nocturnos} tard={Tardanza} sal.ant={SalidaAnticipada} " +
            $"[{Entrada:HH:mm}-{Salida:HH:mm}] {Observacion}";
    }

    private async Task<Dictionary<DateOnly, Foto>> TareoAsync(long trabajadorId) =>
        (await _contexto.TareosDiarios.AsNoTracking()
            .Where(t => t.TrabajadorId == trabajadorId).OrderBy(t => t.Fecha).ToListAsync())
        .ToDictionary(t => t.Fecha, t => new Foto(
            t.Fecha, t.TurnoId, t.Estado, t.MinutosTrabajados, t.MinutosOrdinarios, t.MinutosExtra25,
            t.MinutosExtra35, t.MinutosNocturnos, t.MinutosTardanza, t.MinutosSalidaAnticipada,
            t.EntradaReal, t.SalidaReal, t.Observacion));

    private Task<ResultadoRecalculo> RecalcularAsync() => _calculo.RecalcularPeriodoAsync(_periodoNov, "test", CancellationToken.None);

    private void Mostrar(string titulo, Dictionary<DateOnly, Foto> tareo, params DateOnly[] fechas)
    {
        _salida.WriteLine(titulo);
        foreach (var f in fechas)
        {
            _salida.WriteLine("  " + tareo[f]);
        }
    }

    private async Task<List<AsignacionTurno>> LineaAsync(long trabajadorId) =>
        await _contexto.AsignacionesTurno.AsNoTracking()
            .Where(a => a.TrabajadorId == trabajadorId).OrderBy(a => a.FechaInicio).ToListAsync();

    private static string TurnoEfectivo(IEnumerable<AsignacionTurno> linea, DateOnly fecha)
    {
        var a = linea.SingleOrDefault(x => x.EstaVigenteEn(fecha));
        return a is null ? "·" : a.TurnoId is { } t ? $"T{t}" : $"C{a.CuadrillaId}";
    }

    private async Task<List<(long Id, long Equipo, string Numero, DateTime Hora, long Carga)>> CrudasAsync() =>
        (await _contexto.MarcacionesCrudas.AsNoTracking().OrderBy(m => m.Id).ToListAsync())
        .Select(m => (m.Id, m.EquipoId, m.IdMarcador, m.FechaHora, m.ImportacionId)).ToList();

    // ═════════════════ 2. Tareo real ═════════════════

    [Fact]
    public async Task DIU_a_NOC_con_tareo_real_cambia_desde_la_fecha_y_conserva_las_fechas_anteriores()
    {
        var t = await TrabajadorAsync(null, true, (_diu, null, D(7, 1), null));
        await MarcarAsync(t.Id,
            H(4, 7, 0), H(4, 19, 0),               // miércoles 4: jornada de día
            H(6, 18, 55), H(7, 5, 25),             // viernes 6: noche (fecha efectiva)
            H(9, 18, 55), H(10, 5, 25),            // lunes 9: noche
            H(12, 18, 55), H(13, 5, 25));          // jueves 12: noche
        var crudasAntes = await CrudasAsync();

        await RecalcularAsync();
        var antes = await TareoAsync(t.Id);
        Mostrar("ANTES (asignado a DIU):", antes, D(11, 4), D(11, 6), D(11, 9), D(11, 12));

        var resultado = await MasivaAsync(_noc, D(11, 6), t.Id);
        resultado.Reemplazados.ShouldBe(1);
        resultado.Bloqueados.ShouldBe(0);

        await RecalcularAsync();
        var despues = await TareoAsync(t.Id);
        Mostrar("DESPUÉS (NOC desde 06/11):", despues, D(11, 4), D(11, 6), D(11, 9), D(11, 12));

        // La asignación quedó partida en la fecha efectiva.
        var linea = await LineaAsync(t.Id);
        TurnoEfectivo(linea, D(11, 5)).ShouldBe($"T{_diu}");
        TurnoEfectivo(linea, D(11, 6)).ShouldBe($"T{_noc}");

        // Antes de la fecha efectiva el tareo es idéntico, minuto a minuto.
        despues[D(11, 4)].ShouldBe(antes[D(11, 4)]);
        despues[D(11, 4)].TurnoId.ShouldBe(_diu);

        // Desde la fecha efectiva el motor calcula con NOC: el cambio es visible en el tareo.
        foreach (var dia in new[] { D(11, 6), D(11, 9), D(11, 12) })
        {
            antes[dia].TurnoId.ShouldBe(_diu, $"{dia}: antes se calculaba con DIU");
            despues[dia].TurnoId.ShouldBe(_noc, $"{dia}: ahora se calcula con NOC");
            despues[dia].Estado.ShouldBe(EstadoTareo.Puntual, $"{dia}: la noche marcada es una jornada NOC válida");
            despues[dia].Tardanza.ShouldBe(0);
            despues[dia].Nocturnos.ShouldBeGreaterThan(0);
            despues[dia].ShouldNotBe(antes[dia], $"{dia}: el cálculo cambió");
        }

        // Recalcular otra vez no cambia nada (idempotencia).
        await RecalcularAsync();
        (await TareoAsync(t.Id)).ShouldBe(despues);

        // Las marcaciones crudas no se tocaron.
        (await CrudasAsync()).ShouldBe(crudasAntes);
    }

    [Fact]
    public async Task Un_cambio_dentro_de_un_intervalo_conserva_en_el_tareo_lo_anterior_y_lo_posterior()
    {
        // DIU del 1 al 15 y NOC desde el 16. Se corrige a NOC desde el 10 (dentro del intervalo DIU).
        var t = await TrabajadorAsync(null, true, (_diu, null, D(11, 1), D(11, 15)), (_noc, null, D(11, 16), null));
        await MarcarAsync(t.Id,
            H(3, 7, 0), H(3, 19, 0),               // 3: antes del cambio, DIU
            H(10, 18, 55), H(11, 5, 25),           // 10: dentro del tramo corregido
            H(12, 18, 55), H(13, 5, 25),           // 12: dentro del tramo corregido
            H(17, 18, 55), H(18, 5, 25));          // 17: posterior, ya era NOC
        var crudasAntes = await CrudasAsync();

        await RecalcularAsync();
        var antes = await TareoAsync(t.Id);
        Mostrar("ANTES (DIU 1-15, NOC desde 16):", antes, D(11, 3), D(11, 10), D(11, 12), D(11, 17));

        (await MasivaAsync(_noc, D(11, 10), t.Id)).Reemplazados.ShouldBe(1);
        await RecalcularAsync();
        var despues = await TareoAsync(t.Id);
        Mostrar("DESPUÉS (NOC desde 10/11, tramo 10-15):", despues, D(11, 3), D(11, 10), D(11, 12), D(11, 17));

        // El tramo corregido (10-15) queda pegado a la asignación NOC posterior: en vez de dejar dos
        // filas NOC consecutivas se adelanta el inicio de la posterior (queda auditado).
        var linea = await LineaAsync(t.Id);
        linea.Count.ShouldBe(2);
        TurnoEfectivo(linea, D(11, 9)).ShouldBe($"T{_diu}");
        TurnoEfectivo(linea, D(11, 10)).ShouldBe($"T{_noc}");
        TurnoEfectivo(linea, D(11, 15)).ShouldBe($"T{_noc}");
        TurnoEfectivo(linea, D(11, 16)).ShouldBe($"T{_noc}");
        linea.Single(a => a.TurnoId == _noc).FechaInicio.ShouldBe(D(11, 10));
        linea.Single(a => a.TurnoId == _noc).FechaFin.ShouldBeNull();
        linea.Single(a => a.TurnoId == _diu).FechaFin.ShouldBe(D(11, 9));

        // Todo día fuera del tramo 10-15 queda exactamente igual.
        foreach (var dia in antes.Keys.Where(f => f < D(11, 10) || f > D(11, 15)))
        {
            despues[dia].ShouldBe(antes[dia], $"{dia:MM-dd} está fuera del tramo corregido");
        }

        // Dentro del tramo cambia el turno con que se calcula.
        despues[D(11, 10)].TurnoId.ShouldBe(_noc);
        despues[D(11, 12)].TurnoId.ShouldBe(_noc);
        antes[D(11, 10)].TurnoId.ShouldBe(_diu);
        (await CrudasAsync()).ShouldBe(crudasAntes);
    }

    [Fact]
    public async Task Sustituir_en_la_misma_fecha_de_inicio_conserva_la_evidencia_y_recalcula_desde_ahi()
    {
        var t = await TrabajadorAsync(null, true,
            (_diu, null, D(10, 1), D(11, 5)),
            (_diu, null, D(11, 6), null));
        var objetivo = (await LineaAsync(t.Id)).Single(a => a.FechaInicio == D(11, 6));
        await MarcarAsync(t.Id, H(5, 7, 0), H(5, 19, 0), H(6, 18, 55), H(7, 5, 25), H(9, 18, 55), H(10, 5, 25));
        await RecalcularAsync();
        var antes = await TareoAsync(t.Id);
        var auditoriaPrevia = await _contexto.RegistrosAuditoria.CountAsync();

        (await MasivaAsync(_noc, D(11, 6), t.Id)).Reemplazados.ShouldBe(1);
        await RecalcularAsync();
        var despues = await TareoAsync(t.Id);
        Mostrar("ANTES:", antes, D(11, 5), D(11, 6), D(11, 9));
        Mostrar("DESPUÉS:", despues, D(11, 5), D(11, 6), D(11, 9));

        // Sin filas nuevas ni intervalos vacíos: se sustituyó en sitio.
        var linea = await LineaAsync(t.Id);
        linea.Count.ShouldBe(2);
        linea.Single(a => a.Id == objetivo.Id).TurnoId.ShouldBe(_noc);
        linea.Single(a => a.Id == objetivo.Id).FechaInicio.ShouldBe(D(11, 6));

        // Evidencia: valor anterior, nuevo, operador y fecha.
        var evidencia = await _contexto.RegistrosAuditoria.AsNoTracking()
            .Where(r => r.Id > auditoriaPrevia && r.Tabla == "asignacion_turno"
                        && r.ClaveRegistro == objetivo.Id.ToString(CultureInfo.InvariantCulture))
            .SingleAsync();
        evidencia.Operacion.ShouldBe(OperacionAuditada.Modificacion);
        evidencia.Usuario.ShouldBe("coord");
        evidencia.FechaHora.ShouldNotBe(default);
        evidencia.Detalle.ShouldContain($"\"Anterior\":\"{_diu}\"");
        evidencia.Detalle.ShouldContain($"\"Nuevo\":\"{_noc}\"");
        _salida.WriteLine("AUDITORÍA: " + evidencia.Detalle + " por " + evidencia.Usuario + " en " + evidencia.FechaHora);

        despues[D(11, 5)].ShouldBe(antes[D(11, 5)], "el día previo no cambia");
        despues[D(11, 6)].TurnoId.ShouldBe(_noc);
        despues[D(11, 9)].TurnoId.ShouldBe(_noc);
    }

    [Fact]
    public async Task Reemplazar_una_cuadrilla_por_turno_fijo_advierte_y_solo_cambia_el_tramo_reemplazado()
    {
        var servicioCuadrillas = new ServicioCuadrillas(_contexto, new AlcanceSinRestriccion());
        var cuadrilla = await servicioCuadrillas.GuardarAsync(
            new GuardarCuadrillaRequest { Codigo = "A", Nombre = "Cuadrilla A", PlantaId = PlantaP01 },
            "test", CancellationToken.None);
        // 2-8 DIU, 9-15 NOC, 16-22 DIU, 23-29 NOC.
        await servicioCuadrillas.ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = cuadrilla,
                Desde = D(11, 2),
                Tramos =
                [
                    new TramoProgramadoRequest { TurnoId = _diu, Dias = 7 },
                    new TramoProgramadoRequest { TurnoId = _noc, Dias = 7 }
                ]
            },
            "test", CancellationToken.None);

        var t = await TrabajadorAsync(null, true, (null, cuadrilla, D(10, 1), null));
        await MarcarAsync(t.Id,
            H(5, 7, 0), H(5, 19, 0),               // 5: semana DIU de la cuadrilla
            H(10, 18, 55), H(11, 5, 25));          // 10: semana NOC de la cuadrilla
        await RecalcularAsync();
        var antes = await TareoAsync(t.Id);
        Mostrar("ANTES (cuadrilla A):", antes, D(11, 5), D(11, 10));
        antes[D(11, 5)].TurnoId.ShouldBe(_diu);
        antes[D(11, 10)].TurnoId.ShouldBe(_noc);
        antes[D(11, 10)].Observacion.ShouldStartWith("Cuadrilla A");

        // Previsualización sin autorizar: la cuadrilla es "programación diferente" y se conserva.
        var servicio = Masiva();
        var solicitudSinAutorizar = new SolicitudProgramacionMasiva(PlantaP01, _diu, D(11, 9), [t.Id]);
        var previsualizacionSinAutorizar = await servicio.PrevisualizarAsync(solicitudSinAutorizar);
        previsualizacionSinAutorizar.Conservados.ShouldBe(1);
        previsualizacionSinAutorizar.Filas[0].Estado.ShouldBe(EstadoFilaProgramacionMasiva.Conservado);
        previsualizacionSinAutorizar.Filas[0].Observacion!.ShouldContain("Se conserva");

        // Autorizando el reemplazo, la previsualización lo muestra y la confirmación lo aplica.
        var solicitud = new SolicitudProgramacionMasiva(PlantaP01, _diu, D(11, 9), [t.Id], AutorizarReemplazo: [t.Id]);
        var previsualizacion = await servicio.PrevisualizarAsync(solicitud);
        previsualizacion.Reemplazos.ShouldBe(1);
        previsualizacion.Filas[0].Estado.ShouldBe(EstadoFilaProgramacionMasiva.Reemplazo);
        previsualizacion.Filas[0].Observacion!.ShouldContain("Reemplaza");

        // Confirmación: turno fijo DIU desde el 9 reemplaza a la cuadrilla en [9, ∞).
        (await servicio.ConfirmarAsync(solicitud, previsualizacion.Hash, "coord")).Reemplazados.ShouldBe(1);
        await RecalcularAsync();
        var despues = await TareoAsync(t.Id);
        Mostrar("DESPUÉS (DIU fijo desde 09/11):", despues, D(11, 5), D(11, 10));

        var linea = await LineaAsync(t.Id);
        TurnoEfectivo(linea, D(11, 8)).ShouldBe($"C{cuadrilla}", "antes de la fecha sigue en la cuadrilla");
        TurnoEfectivo(linea, D(11, 9)).ShouldBe($"T{_diu}");

        despues[D(11, 5)].ShouldBe(antes[D(11, 5)], "la semana anterior, de la cuadrilla, no cambia");
        despues[D(11, 10)].TurnoId.ShouldBe(_diu, "desde el 9 el turno fijo manda sobre el ciclo de la cuadrilla");
        despues[D(11, 10)].Observacion!.ShouldNotStartWith("Cuadrilla A");
        despues[D(11, 10)].ShouldNotBe(antes[D(11, 10)]);
    }

    [Fact]
    public async Task El_mismo_turno_efectivo_no_cambia_asignaciones_tareo_ni_auditoria()
    {
        var t = await TrabajadorAsync(null, true, (_diu, null, D(10, 1), null));
        await MarcarAsync(t.Id, H(10, 7, 0), H(10, 19, 0), H(11, 7, 0), H(11, 19, 0));
        await RecalcularAsync();
        var tareoAntes = await TareoAsync(t.Id);
        var lineaAntes = await LineaAsync(t.Id);
        var auditoriaAntes = await _contexto.RegistrosAuditoria.CountAsync();

        var resultado = await MasivaAsync(_diu, D(11, 10), t.Id); // ya tiene DIU en esa fecha

        resultado.Programados.ShouldBe(0);
        resultado.Reemplazados.ShouldBe(0);
        resultado.SinCambio.ShouldBe(1);
        await RecalcularAsync();
        (await TareoAsync(t.Id)).ShouldBe(tareoAntes);
        (await LineaAsync(t.Id)).Select(a => (a.Id, a.TurnoId, a.FechaInicio, a.FechaFin, a.ModificadoPor, a.ModificadoEn))
            .ShouldBe(lineaAntes.Select(a => (a.Id, a.TurnoId, a.FechaInicio, a.FechaFin, a.ModificadoPor, a.ModificadoEn)));
        (await _contexto.RegistrosAuditoria.AsNoTracking()
                .CountAsync(r => r.Id > auditoriaAntes && r.Tabla == "asignacion_turno"))
            .ShouldBe(0, "no hubo cambio, no hay evidencia que registrar");
    }

    // ═════════════════ 5. Marcaciones y economía ═════════════════

    [Fact]
    public async Task La_programacion_y_el_recalculo_no_alteran_marcaciones_ni_tocan_nada_economico()
    {
        var t = await TrabajadorAsync(null, true, (_diu, null, D(7, 1), null));
        await MarcarAsync(t.Id, H(9, 18, 55), H(10, 5, 25), H(12, 18, 55), H(13, 5, 25));
        await RecalcularAsync();
        var crudasAntes = await CrudasAsync();
        var conteosAntes = await ConteosAsync();

        (await MasivaAsync(_noc, D(11, 6), t.Id)).Reemplazados.ShouldBe(1);
        await RecalcularAsync();

        (await CrudasAsync()).ShouldBe(crudasAntes, "las marcaciones crudas son inmutables");

        var conteosDespues = await ConteosAsync();
        var cambiaron = conteosDespues
            .Where(c => conteosAntes.TryGetValue(c.Key, out var antes) && antes != c.Value)
            .Select(c => c.Key).OrderBy(x => x).ToList();
        _salida.WriteLine("Tablas con cambio de filas: " + string.Join(", ", cambiaron));
        cambiaron.ShouldBe(TablasQueDebenCambiar,
            "solo cambia la línea de tiempo del turno y su evidencia; el tareo se reescribe con las mismas filas");

        // El resultado del tareo son minutos y estados: ninguna columna monetaria.
        typeof(TareoDiario).GetProperties()
            .Where(p => p.PropertyType == typeof(decimal) || p.PropertyType == typeof(decimal?)
                        || p.PropertyType == typeof(double) || p.PropertyType == typeof(double?))
            .ShouldBeEmpty("TareoDiario guarda tiempo, nunca dinero");

        // Y el servicio de cálculo no lee sueldos, RMV ni tasas: no hay con qué calcular una remuneración.
        var fuente = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "ControlMarcacion.Infrastructure", "Persistencia", "Servicios", "ServicioCalculoTareo.cs"));
        foreach (var palabra in new[] { "AsignacionesSueldo", "ParametroLegal", "TasaSobretasa", "SueldoBasico", "decimal" })
        {
            fuente.ShouldNotContain(palabra);
        }
    }

    private static readonly List<string> TablasQueDebenCambiar = ["asignacion_turno", "registro_auditoria"];

    private async Task<Dictionary<string, long>> ConteosAsync()
    {
        var resultado = new Dictionary<string, long>();
        var conexion = _contexto.Database.GetDbConnection();
        if (conexion.State != System.Data.ConnectionState.Open)
        {
            await conexion.OpenAsync();
        }

        foreach (var tabla in _contexto.Model.GetEntityTypes()
                     .Select(e => e.GetTableName()).Where(n => n is not null).Distinct())
        {
            await using var comando = conexion.CreateCommand();
            comando.CommandText = $"SELECT COUNT(*) FROM \"{tabla}\"";
            resultado[tabla!] = Convert.ToInt64(await comando.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
        }

        return resultado;
    }

    // ═════════════════ 1. Individual vs masiva (resultado real) ═════════════════

    /// <summary>
    /// Mismo punto de partida y misma corrección retroactiva por la ficha individual y por la
    /// programación masiva. Se compara el turno efectivo de cada día entre el 1/9 y el 31/12.
    /// </summary>
    [Theory]
    // Caso, descripción, diferencia esperada (null = idénticas)
    [InlineData("C1", false)]
    [InlineData("C2", false)]
    [InlineData("C3", false)]
    [InlineData("C4", false)]
    [InlineData("C5", false)]
    [InlineData("C6", false)]
    [InlineData("C7", false)]
    [InlineData("C8", false)]
    public async Task Comparacion_individual_vs_masiva_ante_una_correccion_retroactiva(string caso, bool difieren)
    {
        var cuadrilla = await new ServicioCuadrillas(_contexto, new AlcanceSinRestriccion()).GuardarAsync(
            new GuardarCuadrillaRequest { Codigo = "CMP", Nombre = "Cuadrilla comparación", PlantaId = PlantaP01 },
            "test", CancellationToken.None);
        var (asignaciones, turnoNuevo, desde, descripcion) = Caso(caso, cuadrilla);

        var individual = await TrabajadorAsync(null, false, asignaciones.ToArray());
        var masiva = await TrabajadorAsync(null, false, asignaciones.ToArray());

        await IndividualAsync(individual.Id, turnoNuevo, null, desde);
        (await MasivaAsync(turnoNuevo, desde, masiva.Id)).Bloqueados.ShouldBe(0);

        var li = await LineaAsync(individual.Id);
        var lm = await LineaAsync(masiva.Id);
        var dias = Enumerable.Range(0, 122).Select(i => D(9, 1).AddDays(i)).ToList();
        var distintos = dias.Where(d => TurnoEfectivo(li, d) != TurnoEfectivo(lm, d)).ToList();

        _salida.WriteLine($"{caso}: {descripcion}");
        _salida.WriteLine("  individual: " + string.Join(" | ", li.Select(Fmt)));
        _salida.WriteLine("  masiva    : " + string.Join(" | ", lm.Select(Fmt)));
        _salida.WriteLine(distintos.Count == 0
            ? "  → mismo turno efectivo en todos los días (puede variar solo la forma de las filas)"
            : $"  → difieren {distintos.Count} día(s): {distintos[0]:MM-dd}..{distintos[^1]:MM-dd}; " +
              $"individual={TurnoEfectivo(li, distintos[0])}, masiva={TurnoEfectivo(lm, distintos[0])}");

        (distintos.Count > 0).ShouldBe(difieren, $"{caso}: {descripcion}");

        // Decisión de negocio: las dos rutas dejan exactamente la misma línea de tiempo (no solo el
        // mismo turno efectivo), sin fragmentar el mismo turno en filas consecutivas.
        if (!difieren)
        {
            li.Select(Fmt).ShouldBe(lm.Select(Fmt), $"{caso}: misma forma de filas");
            // C2 es una sustitución en sitio: la fila de la vigente conserva su frontera aunque el turno de
            // la anterior sea el mismo (unirlas obligaría a retirar una fila, y nada se borra).
            for (var i = 1; i < li.Count && caso != "C2"; i++)
            {
                (li[i - 1].FechaFin?.AddDays(1) == li[i].FechaInicio && li[i - 1].Asigna(li[i].TurnoId, li[i].CuadrillaId))
                    .ShouldBeFalse($"{caso}: no debe haber dos tramos consecutivos del mismo turno");
            }
        }

        // Las dos rutas dejan siempre una línea de tiempo sana.
        ValidadorVigencias.GarantizarLineaDeTiempoSana(li, "turno");
        ValidadorVigencias.GarantizarLineaDeTiempoSana(lm, "turno");
    }

    private static string Fmt(AsignacionTurno a) =>
        $"{(a.TurnoId is { } t ? "T" + t : "C" + a.CuadrillaId)}[{a.FechaInicio:MM-dd}..{a.FechaFin?.ToString("MM-dd", CultureInfo.InvariantCulture) ?? "∞"}]";

    // ═════════════════ Periodos cerrados: mismas reglas en ambas rutas ═════════════════

    private async Task CerrarPeriodoAsync(string codigo, DateOnly inicio, DateOnly fin)
    {
        _contexto.Periodos.Add(new Periodo
        {
            Codigo = codigo, Nombre = codigo, FechaInicio = inicio, FechaFin = fin,
            Estado = EstadoPeriodo.Cerrado, CerradoEn = DateTime.Now, CerradoPor = "test"
        });
        await _contexto.SaveChangesAsync();
    }

    [Fact]
    public async Task Un_cambio_sin_fin_que_alcanza_un_periodo_cerrado_se_rechaza_igual_en_ambas_rutas()
    {
        await CerrarPeriodoAsync("2026-12", D(12, 1), D(12, 31));
        var asignaciones = new (long? Turno, long? Cuadrilla, DateOnly Inicio, DateOnly? Fin)[] { (_diu, null, D(7, 1), null) };
        var individual = await TrabajadorAsync(null, false, asignaciones);
        var masiva = await TrabajadorAsync(null, false, asignaciones);

        // NOC desde el 06/11 rige sin fin: llega a diciembre, que está cerrado.
        var ex = await Should.ThrowAsync<ReglaNegocioException>(() => IndividualAsync(individual.Id, _noc, null, D(11, 6)));
        ex.Message.ShouldContain("2026-12");
        var exMasiva = await Should.ThrowAsync<ReglaNegocioException>(() => MasivaAsync(_noc, D(11, 6), masiva.Id));
        exMasiva.Message.ShouldContain("2026-12");

        foreach (var id in new[] { individual.Id, masiva.Id })
        {
            var linea = await LineaAsync(id);
            linea.ShouldHaveSingleItem().FechaFin.ShouldBeNull();
            linea[0].ModificadoPor.ShouldBeNull();
        }
    }

    [Fact]
    public async Task Un_cambio_acotado_que_no_llega_al_periodo_cerrado_conserva_el_futuro_en_ambas_rutas()
    {
        await CerrarPeriodoAsync("2026-12", D(12, 1), D(12, 31));
        // Diciembre ya está programado (y cerrado): DIU desde el 1/12.
        var asignaciones = new (long? Turno, long? Cuadrilla, DateOnly Inicio, DateOnly? Fin)[]
        {
            (_noc, null, D(7, 1), D(11, 30)), (_diu, null, D(12, 1), null)
        };
        var individual = await TrabajadorAsync(null, false, asignaciones);
        var masiva = await TrabajadorAsync(null, false, asignaciones);

        await IndividualAsync(individual.Id, _tercero, null, D(11, 6));
        (await MasivaAsync(_tercero, D(11, 6), masiva.Id)).Reemplazados.ShouldBe(1);

        var li = await LineaAsync(individual.Id);
        var lm = await LineaAsync(masiva.Id);
        li.Select(Fmt).ShouldBe(lm.Select(Fmt));
        foreach (var linea in new[] { li, lm })
        {
            TurnoEfectivo(linea, D(11, 5)).ShouldBe($"T{_noc}");
            TurnoEfectivo(linea, D(11, 6)).ShouldBe($"T{_tercero}");
            TurnoEfectivo(linea, D(11, 30)).ShouldBe($"T{_tercero}");
            TurnoEfectivo(linea, D(12, 1)).ShouldBe($"T{_diu}", "el periodo cerrado y lo ya programado no se tocan");
            linea.Single(a => a.FechaInicio == D(12, 1)).ModificadoPor.ShouldBeNull();
        }
    }

    // ═════════════════ ¿El recálculo persiste TareoDiario? ═════════════════

    [Fact]
    public async Task El_recalculo_persiste_TareoDiario_en_la_base_y_no_solo_en_memoria()
    {
        var t = await TrabajadorAsync(null, true, (_noc, null, D(7, 1), null));
        await MarcarAsync(t.Id, H(9, 18, 55), H(10, 5, 25));

        var resultado = await RecalcularAsync();
        _salida.WriteLine($"ResultadoRecalculo: {resultado}");

        // Un contexto nuevo sobre el mismo archivo: lo que ve es lo que quedó escrito en SQLite.
        await using var otro = new MarcacionDbContext(new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseSqlite($"Data Source={_ruta}").Options);
        var filas = await otro.TareosDiarios.AsNoTracking().Where(x => x.TrabajadorId == t.Id).ToListAsync();

        filas.Count.ShouldBe(30, "una fila por día del periodo (noviembre)");
        filas.ShouldAllBe(x => x.PeriodoId == _periodoNov && x.CalculadoEn != default);
        filas.Single(x => x.Fecha == D(11, 9)).Estado.ShouldBe(EstadoTareo.Puntual);
    }

    private ((long? Turno, long? Cuadrilla, DateOnly Inicio, DateOnly? Fin)[] Asignaciones, long Nuevo, DateOnly Desde, string Descripcion)
        Caso(string id, long cuadrilla) => id switch
        {
            "C1" => ([(_diu, null, D(7, 1), null)], _noc, D(11, 6),
                "vigente DIU abierta; NOC desde el 06/11 (dentro de la vigente)"),
            "C2" => ([(_noc, null, D(7, 1), D(11, 5)), (_diu, null, D(11, 6), null)], _noc, D(11, 6),
                "NOC hasta el 05/11 y DIU desde el 06/11; NOC desde el 06/11 (justo en el inicio de la vigente)"),
            "C3" => ([(_diu, null, D(9, 1), D(10, 31)), (_noc, null, D(11, 1), null)], _noc, D(10, 20),
                "DIU 1/9-31/10 y NOC desde el 1/11; NOC desde el 20/10 (rotación anterior, mismo turno que la vigente)"),
            "C4" => ([(_diu, null, D(9, 1), D(10, 31)), (_noc, null, D(11, 1), null)], _tercero, D(10, 20),
                "DIU 1/9-31/10 y NOC desde el 1/11; un tercer turno desde el 20/10 (anterior a la vigente)"),
            "C5" => ([(_diu, null, D(12, 1), null)], _noc, D(11, 6),
                "solo hay una asignación futura DIU desde el 1/12; NOC desde el 06/11 (hueco antes de lo programado)"),
            "C6" => ([(_noc, null, D(9, 1), D(10, 31)), (_diu, null, D(11, 1), null)], _diu, D(11, 10),
                "NOC 1/9-31/10 y DIU desde el 1/11; DIU desde el 10/11 (la rotación ocurrió después)"),
            "C8" => ([(_diu, null, D(9, 1), D(10, 15)), (_noc, null, D(10, 16), D(10, 31)), (_diu, null, D(11, 1), null)],
                _tercero, D(9, 20),
                "tres tramos; un tercer turno desde el 20/9 dentro del primero: los dos posteriores se conservan"),
            "C7" => ([(null, cuadrilla, D(7, 1), null)], _noc, D(11, 6),
                "integrante de una cuadrilla (abierta); turno fijo NOC desde el 06/11"),
            _ => throw new ArgumentOutOfRangeException(nameof(id))
        };

    [Fact]
    public async Task Fecha_anterior_al_ingreso_se_rechaza_igual_por_ficha_y_por_masiva()
    {
        var ingreso = D(11, 1);
        var individual = await TrabajadorAsync(ingreso, false, (_diu, null, ingreso, null));
        var masiva = await TrabajadorAsync(ingreso, false, (_diu, null, ingreso, null));

        await Should.ThrowAsync<ReglaNegocioException>(() => IndividualAsync(individual.Id, _noc, null, D(10, 20)));
        var resultado = await MasivaAsync(_noc, D(10, 20), masiva.Id);

        resultado.Bloqueados.ShouldBe(1);
        resultado.Detalle.Single().Motivo.ShouldContain("anterior al ingreso");
    }
}
