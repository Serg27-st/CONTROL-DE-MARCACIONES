using System.Globalization;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Solicitudes;
using ControlMarcacion.Application.Solicitudes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Infrastructure.Reportes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// Cierre de integración Cuadrillas (C4/C5) + Tareo (F6). El turno que alimenta el cálculo sale de la programación efectiva
/// —rotación, excepción individual autorizada, traslado temporal y sustitución parcial— y se comprueba, sobre la base
/// migrada completa, que: el turno efectivo llega a <c>TareoDiario</c>; los feriados que cruzan medianoche dan el HE100 y
/// los nocturnos HE100 exactos (conteo minuto a minuto independiente del motor); el cambio de programación marca el tareo
/// como desactualizado; recalcular y generar la v2 conserva la v1 sellada; y <c>TareoDiario</c>, el Excel de trabajo y el
/// Excel final coinciden por trabajador y concepto.
/// </summary>
public sealed class IntegracionCuadrillasTareoF6Tests : IAsyncLifetime
{
    private static readonly TimeOnly RefInicio = new(2, 0);
    private static readonly TimeOnly RefFin = new(2, 45);

    private ArnesMultiPlanta _arnes = null!;
    private long _planta, _equipo, _diu, _noc, _pa, _pb, _ca, _cb;
    private int _numero = 3000;

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _planta = await _arnes.PlantaPorCodigoAsync("013");
        _equipo = await _arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        _diu = await _arnes.TurnoPorCodigoAsync("DIU");
        _pa = await _arnes.CrearPeriodoAsync("F6C-PA", D(10, 26), D(11, 17));
        _pb = await _arnes.CrearPeriodoAsync("F6C-PB", D(11, 18), D(12, 25));
        await _arnes.CoberturaAsync(_planta, _equipo, D(10, 26), D(12, 25), 0);
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioFeriados>().GuardarAsync(
            new GuardarFeriadoRequest { Fecha = D(11, 18), Descripcion = "Feriado 18/11" }, Usuario));

        // Turno nocturno propio: refrigerio 02:00–02:45 (el caso que la derivación no acierta) y salida admitida hasta 3 h
        // después del fin, para que la marca de las 06:30 cuente como tiempo trabajado.
        _noc = await _arnes.CrearTurnoAsync(
            "F6N", "F6 noche 19-05:21", new(19, 0), new(5, 21), 45, 0, 576, null, 15, 180, DiasSemana.Todos);
        var actual = await _arnes.VersionDeTurnoAsync(_noc, D(11, 6));
        var catalogo = (await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTurnos>().ObtenerAsync(_noc))).ShouldNotBeNull();
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTurnos>().GuardarAsync(new GuardarTurnoRequest
        {
            Id = _noc, Codigo = catalogo.Codigo, Nombre = catalogo.Nombre, HoraInicio = actual.HoraInicio, HoraFin = actual.HoraFin,
            MinutosRefrigerio = actual.MinutosRefrigerio, MinutosTolerancia = actual.MinutosTolerancia,
            MinutosAnticipacionEntrada = actual.MinutosAnticipacionEntrada, MinutosAnticipacionSalida = actual.MinutosAnticipacionSalida,
            MinutosGraciaSalida = actual.MinutosGraciaSalida, MinutosJornadaOrdinaria = actual.MinutosJornadaOrdinaria,
            DiasAplicables = actual.DiasAplicables, PlantasHabilitadas = [.. catalogo.PlantasHabilitadasIds],
            HoraInicioRefrigerio = RefInicio, HoraFinRefrigerio = RefFin, ActualizarConfiguracionRefrigerio = true, RigeDesde = D(11, 6)
        }, Usuario));

        _ca = await CuadrillaAsync("F6A", _noc);
        _cb = await CuadrillaAsync("F6B", _diu);
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    private async Task<long> CuadrillaAsync(string codigo, long turno)
    {
        var id = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>().GuardarAsync(
            new GuardarCuadrillaRequest { Codigo = codigo, Nombre = $"Cuadrilla {codigo}", PlantaId = _planta }, Usuario));
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>().ProgramarAsync(Rotacion(id, D(10, 26), turno), Usuario));

        return id;
    }

    private static ProgramarCuadrillaRequest Rotacion(long cuadrilla, DateOnly desde, long turno, DateOnly? hasta = null) => new()
    {
        CuadrillaId = cuadrilla, Desde = desde, Hasta = hasta, Modalidad = ModalidadProgramacionCuadrilla.Automatica,
        TipoVigencia = hasta is null ? TipoVigenciaProgramacionCuadrilla.Habitual : TipoVigenciaProgramacionCuadrilla.Temporal,
        Tramos = [new TramoProgramadoRequest { TurnoId = turno, Dias = 6 },
            new TramoProgramadoRequest { Tipo = TipoTramoRotacion.Descanso, Dias = 1 }]
    };

    private async Task<(long Id, string Numero, string Dni)> PersonaAsync(string apellido, long cuadrilla)
    {
        var numero = (++_numero).ToString(CultureInfo.InvariantCulture);
        var id = await _arnes.CrearTrabajadorAsync(_planta, _equipo, numero, null, apellido, D(10, 26), cuadrillaId: cuadrilla);
        var dni = await _arnes.LeerAsync(c => c.Trabajadores.AsNoTracking().Where(t => t.Id == id).Select(t => t.NumeroDocumento).SingleAsync());

        return (id, numero, dni);
    }

    private async Task MarcarAsync(string numero, params DateTime[] marcas) =>
        await _arnes.ImportarAsync(_planta, _equipo, marcas.Select(m => (numero, m)));

    /// <summary>Conteo minuto a minuto, sin motor: HE100 efectivo y su parte nocturna (22:00–06:00), con refrigerio 02:00–02:45.</summary>
    private static (int Cien, int CienNocturnos) Conteo(DateTime entrada, DateTime salida, bool feriadoPrimero)
    {
        var medianoche = entrada.Date.AddDays(1);
        int cien = 0, cienNoc = 0;

        for (var m = entrada; m < salida; m = m.AddMinutes(1))
        {
            var t = TimeOnly.FromDateTime(m);

            if (t >= RefInicio && t < RefFin)
            {
                continue;
            }

            var noc = t >= new TimeOnly(22, 0) || t < new TimeOnly(6, 0);
            var esCien = feriadoPrimero ? m < medianoche : m >= medianoche;
            cien += esCien ? 1 : 0;
            cienNoc += esCien && noc ? 1 : 0;
        }

        return (cien, cienNoc);
    }

    private static int Cien(TareoDiario d) => d.MinutosTrabajados - d.MinutosOrdinarios - d.MinutosExtra25 - d.MinutosExtra35;

    private static decimal Horas(int minutos) => Math.Round(minutos / 60m, 2, MidpointRounding.AwayFromZero);

    private async Task<List<string>> InvariantesAsync(params long[] trabajadores)
    {
        var fallos = new List<string>();

        foreach (var id in trabajadores)
        {
            foreach (var d in await _arnes.DiasAsync(id))
            {
                var cien = Cien(d);
                var n = d.MinutosExtra100Nocturnos;

                if (cien < 0)
                {
                    fallos.Add($"{id} {d.Fecha}: HE100 negativo ({cien})");
                }

                if (n is { } v && (v < 0 || v > cien || v > d.MinutosNocturnos))
                {
                    fallos.Add($"{id} {d.Fecha}: N100={v} fuera de [0, HE100={cien}] / nocturnos={d.MinutosNocturnos}");
                }

                if (n is not null && cien == 0)
                {
                    fallos.Add($"{id} {d.Fecha}: N100 sin HE100");
                }
            }
        }

        return fallos;
    }

    /// <summary>Foto de las cifras del Excel final de una versión: por DNI, las columnas de horas (40–47) y de días (48).</summary>
    private async Task<Dictionary<string, string>> FotoFinalAsync(long versionId, IEnumerable<string> dnis)
    {
        using var libro = ExcelLector.Abrir(await _arnes.ExcelFinalAsync(versionId));
        var hoja = libro.Worksheet(1);
        var foto = new Dictionary<string, string>();

        foreach (var dni in dnis)
        {
            var fila = ExcelLector.FilaDeDni(hoja, dni, 2, 4).ShouldNotBeNull($"{dni} en el Excel final");
            foto[dni] = string.Join('|', Enumerable.Range(40, 9).Select(c => ExcelLector.Numero(hoja, fila, c).ToString(CultureInfo.InvariantCulture)));
        }

        return foto;
    }

    [Fact]
    public async Task F6C_turno_efectivo_de_cuadrillas_alimenta_tareo_con_feriado_nocturno_exacto_versiones_y_ambos_Excel()
    {
        // ───────── 1. programación efectiva: rotación (P1), excepción individual (P2) y traslado temporal (P3) ─────────
        var p1 = await PersonaAsync("F6C1", _ca);   // rotación NOC; sustitución parcial DIU 23–24/11 más adelante
        var p2 = await PersonaAsync("F6C2", _cb);   // cuadrilla DIU + excepción individual NOC el 17/11
        var p3 = await PersonaAsync("F6C3", _cb);   // cuadrilla DIU, trasladado a la NOC del 17 al 19/11

        var solicitud = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioSolicitudes>().GuardarCambioTurnoAsync(
            new GuardarCambioTurnoRequest { TrabajadorId = p2.Id, FechaEfectiva = D(11, 17), TurnoId = _noc, Motivo = "Cobertura nocturna individual" },
            "solicitante"));
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioSolicitudes>()
            .ResolverCambioTurnoAsync(solicitud, true, "Autorización individual", Usuario));
        var traslado = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>().TrasladarTemporalmenteAsync(
            new TrasladarTemporalmenteCuadrillaRequest(p3.Id, _cb, _ca, D(11, 17), D(11, 19), true, "Refuerzo nocturno"), Usuario));
        traslado.AsignacionRetornoId.ShouldNotBeNull("el retorno a la cuadrilla de origen queda programado");

        // Tramo temporal de la cuadrilla A (23–26/11): sobre él actuará más adelante la sustitución parcial.
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>()
            .ProgramarAsync(Rotacion(_ca, D(11, 23), _noc, D(11, 26)), Usuario));

        // ───────── 2. marcaciones: feriado 18/11 (laborable→feriado y feriado→laborable), sábado rotativo y regreso ─────────
        await MarcarAsync(p1.Numero,
            H(11, 17, 19, 0), H(11, 18, 6, 30),     // laborable → feriado, salida 06:30 con refrigerio 02:00 (caso E de R3.3)
            H(11, 18, 19, 0), H(11, 19, 6, 30),     // feriado → laborable (caso F)
            H(11, 21, 19, 0), H(11, 22, 5, 21),     // sábado → domingo de descanso programado
            H(11, 23, 7, 0), H(11, 23, 17, 21),     // se sustituirá por DIU más adelante
            H(11, 24, 7, 0), H(11, 24, 17, 21));
        await MarcarAsync(p2.Numero, H(11, 17, 19, 0), H(11, 18, 5, 21));
        await MarcarAsync(p3.Numero,
            H(11, 17, 19, 0), H(11, 18, 6, 30), H(11, 18, 19, 0), H(11, 19, 6, 30), H(11, 20, 7, 0), H(11, 20, 17, 21));
        var personas = new[] { p1, p2, p3 };
        var ids = personas.Select(p => p.Id).ToArray();

        foreach (var periodo in new[] { _pa, _pb, _pa, _pb })    // idempotente
        {
            await _arnes.RecalcularAsync(periodo);
        }

        // ───────── 3. el turno efectivo llega a TareoDiario ─────────
        (await _arnes.DiaAsync(p1.Id, D(11, 17))).TurnoId.ShouldBe(_noc, "P1 rotación");
        (await _arnes.DiaAsync(p2.Id, D(11, 16))).TurnoId.ShouldBe(_diu, "P2 cuadrilla DIU");
        (await _arnes.DiaAsync(p2.Id, D(11, 17))).TurnoId.ShouldBe(_noc, "P2 excepción individual");
        (await _arnes.DiaAsync(p3.Id, D(11, 16))).TurnoId.ShouldBe(_diu, "P3 antes del traslado");
        (await _arnes.DiaAsync(p3.Id, D(11, 17))).TurnoId.ShouldBe(_noc, "P3 durante el traslado");
        (await _arnes.DiaAsync(p3.Id, D(11, 18))).TurnoId.ShouldBe(_noc, "P3 durante el traslado");
        (await _arnes.DiaAsync(p3.Id, D(11, 20))).TurnoId.ShouldBe(_diu, "P3 tras el retorno");
        (await _arnes.DiaAsync(p1.Id, D(11, 22))).EsDescansoProgramado.ShouldBeTrue("domingo de descanso de la rotación");

        // ───────── 4. HE100 y nocturnos HE100 exactos contra el conteo independiente ─────────
        var cruces = new (string Quien, long Id, DateOnly Dia, DateTime Entrada, DateTime Salida, bool Primero)[]
        {
            ("P1 lab→fer 17/11", p1.Id, D(11, 17), H(11, 17, 19, 0), H(11, 18, 6, 30), false),
            ("P1 fer→lab 18/11", p1.Id, D(11, 18), H(11, 18, 19, 0), H(11, 19, 6, 30), true),
            ("P2 lab→fer 17/11 (excepción)", p2.Id, D(11, 17), H(11, 17, 19, 0), H(11, 18, 5, 21), false),
            ("P3 lab→fer 17/11 (traslado)", p3.Id, D(11, 17), H(11, 17, 19, 0), H(11, 18, 6, 30), false),
            ("P3 fer→lab 18/11 (traslado)", p3.Id, D(11, 18), H(11, 18, 19, 0), H(11, 19, 6, 30), true),
        };

        foreach (var c in cruces)
        {
            var esperado = Conteo(c.Entrada, c.Salida, c.Primero);
            var dia = await _arnes.DiaAsync(c.Id, c.Dia);
            Cien(dia).ShouldBe(esperado.Cien, $"{c.Quien}: HE100 total");
            dia.MinutosExtra100Nocturnos.ShouldBe(esperado.CienNocturnos, $"{c.Quien}: nocturnos HE100 exactos");
            dia.PeriodoId.ShouldBe(c.Dia < D(11, 18) ? _pa : _pb, $"{c.Quien}: periodo del día de inicio");

            // Sin duplicar minutos: el día siguiente solo trae lo suyo (nada, si no inicia otra jornada).
            if (!cruces.Any(o => o.Id == c.Id && o.Dia == c.Dia.AddDays(1)))
            {
                (await _arnes.DiaAsync(c.Id, c.Dia.AddDays(1))).MinutosExtra100Nocturnos.ShouldBeNull($"{c.Quien}: sin duplicar al día siguiente");
            }
        }

        // Sábado de la rotación → domingo de descanso: sin HE100 ni nocturnos HE100, y el domingo no duplica minutos.
        var sabado = await _arnes.DiaAsync(p1.Id, D(11, 21));
        Cien(sabado).ShouldBe(0);
        sabado.MinutosExtra100Nocturnos.ShouldBeNull();
        (await _arnes.DiaAsync(p1.Id, D(11, 22))).MinutosTrabajados.ShouldBe(0);

        (await InvariantesAsync(ids)).ShouldBeEmpty();

        // Antes de tocar nada, el tareo está al día y no hay afectados.
        (await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCalculoTareo>().DetectarAfectadosAsync(_pb))).Hay.ShouldBeFalse();

        // ───────── 5. v1 de los dos periodos (v3 del motor) y comparación TareoDiario = Excel de trabajo = Excel final ─────────
        var vA = await _arnes.GenerarVersionAsync(_planta, _pa, "F6 cierre PA");
        var vB1 = await _arnes.GenerarVersionAsync(_planta, _pb, "F6 cierre PB");
        vB1.Numero.ShouldBe(1);
        (await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking().Where(v => v.Id == vB1.Id).Select(v => v.VersionMotor).SingleAsync()))
            .ShouldBe(HorasExtraCienTareoFinal.VersionConNocturnosExactos);
        (await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCalculoTareo>().DetectarAfectadosAsync(_pb))).Hay.ShouldBeFalse();
        (await ComparadorDeLibros.CompararAsync(_arnes, _planta, _pa, vA.Id, ids)).ShouldBeEmpty();
        (await ComparadorDeLibros.CompararAsync(_arnes, _planta, _pb, vB1.Id, ids)).ShouldBeEmpty();

        async Task CompararNocturnosCienAsync(long periodo, byte[] trabajo, byte[] final)
        {
            using var lt = ExcelLector.Abrir(trabajo);
            using var lf = ExcelLector.Abrir(final);

            foreach (var p in personas)
            {
                var minutos = (await _arnes.DiasAsync(p.Id, periodo)).Sum(d => d.MinutosExtra100Nocturnos ?? 0);
                var ft = ExcelLector.FilaDeDni(lt.Worksheet("Tareo"), p.Dni, 2, 7).ShouldNotBeNull();
                var ff = ExcelLector.FilaDeDni(lf.Worksheet(1), p.Dni, 2, 4).ShouldNotBeNull();
                ExcelLector.Numero(lt.Worksheet("Tareo"), ft, 38).ShouldBe(Horas(minutos), $"{p.Dni} p{periodo}: Excel de trabajo");
                ExcelLector.Numero(lf.Worksheet(1), ff, 47).ShouldBe(Horas(minutos), $"{p.Dni} p{periodo}: Excel final");
            }
        }

        await CompararNocturnosCienAsync(_pa, (await _arnes.ExcelDeTrabajoAsync(_planta, _pa)).Libro, await _arnes.ExcelFinalAsync(vA.Id));
        await CompararNocturnosCienAsync(_pb, (await _arnes.ExcelDeTrabajoAsync(_planta, _pb)).Libro, await _arnes.ExcelFinalAsync(vB1.Id));

        var huellaB1 = (await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking().Where(v => v.Id == vB1.Id).Select(v => v.HuellaContenido).SingleAsync()));
        var fotoB1 = await FotoFinalAsync(vB1.Id, personas.Select(p => p.Dni));
        var ordinariosP1Antes = (await _arnes.DiaAsync(p1.Id, D(11, 23))).MinutosOrdinarios;

        // ───────── 6. sustitución parcial de la cuadrilla: desactualiza, recalcula y emite la v2 sin tocar la v1 ─────────
        var sustitucion = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCuadrillas>()
            .SustituirTemporalAsync(Rotacion(_ca, D(11, 23), _diu, D(11, 24)), true, Usuario));
        sustitucion.ShouldNotBeNull();

        var afectados = await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCalculoTareo>().DetectarAfectadosAsync(_pb));
        afectados.Hay.ShouldBeTrue("la sustitución desactualiza el tareo");
        afectados.Dias.ShouldContain(d => d.TrabajadorId == p1.Id && d.Fecha == D(11, 23));
        afectados.Dias.ShouldContain(d => d.TrabajadorId == p1.Id && d.Fecha == D(11, 24));
        afectados.Dias.ShouldNotContain(d => d.TrabajadorId == p2.Id || d.TrabajadorId == p3.Id, "la sustitución no alcanza a otras cuadrillas");
        (await Should.ThrowAsync<Exception>(() => _arnes.GenerarVersionAsync(_planta, _pb, "con el tareo desactualizado")))
            .Message.ShouldContain("al día");
        (await _arnes.VersionesAsync(_planta, _pb)).Count.ShouldBe(1);

        await _arnes.RecalcularAsync(_pb);
        (await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCalculoTareo>().DetectarAfectadosAsync(_pb))).Hay.ShouldBeFalse();
        (await _arnes.DiaAsync(p1.Id, D(11, 23))).TurnoId.ShouldBe(_diu, "sustitución parcial");
        (await _arnes.DiaAsync(p1.Id, D(11, 24))).TurnoId.ShouldBe(_diu, "sustitución parcial");
        (await _arnes.DiaAsync(p1.Id, D(11, 25))).TurnoId.ShouldBe(_noc, "retorno a la rotación");
        (await _arnes.DiaAsync(p1.Id, D(11, 23))).MinutosOrdinarios.ShouldNotBe(ordinariosP1Antes, "el DIU sustituido cambia el reparto de esa jornada");

        // Lo anterior a la sustitución no se movió.
        foreach (var c in cruces.Where(c => c.Dia >= D(11, 18)))
        {
            (await _arnes.DiaAsync(c.Id, c.Dia)).MinutosExtra100Nocturnos.ShouldBe(Conteo(c.Entrada, c.Salida, c.Primero).CienNocturnos, c.Quien);
        }

        var vB2 = await _arnes.GenerarVersionAsync(_planta, _pb, "F6 cierre PB tras sustitución");
        vB2.Numero.ShouldBe(2);
        (await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking().Where(v => v.Id == vB2.Id).Select(v => v.VersionMotor).SingleAsync()))
            .ShouldBe(HorasExtraCienTareoFinal.VersionConNocturnosExactos);
        (await _arnes.VersionesAsync(_planta, _pa)).Count.ShouldBe(1, "el periodo A no se tocó");

        // La v1 sellada conserva huella, integridad y las cifras de su Excel final.
        (await _arnes.IntegridadAsync(vA.Id)).ShouldBeTrue();
        (await _arnes.IntegridadAsync(vB1.Id)).ShouldBeTrue();
        (await _arnes.IntegridadAsync(vB2.Id)).ShouldBeTrue();
        (await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking().Where(v => v.Id == vB1.Id).Select(v => v.HuellaContenido).SingleAsync()))
            .ShouldBe(huellaB1);
        (await FotoFinalAsync(vB1.Id, personas.Select(p => p.Dni))).ShouldBe(fotoB1);
        var fotoB2 = await FotoFinalAsync(vB2.Id, personas.Select(p => p.Dni));
        fotoB2[p1.Dni].ShouldNotBe(fotoB1[p1.Dni], "la v2 refleja la sustitución de P1");
        fotoB2[p2.Dni].ShouldBe(fotoB1[p2.Dni]);
        fotoB2[p3.Dni].ShouldBe(fotoB1[p3.Dni]);

        // Tras la sustitución, de nuevo TareoDiario = Excel de trabajo = Excel final v2 = lo exacto.
        (await ComparadorDeLibros.CompararAsync(_arnes, _planta, _pb, vB2.Id, ids)).ShouldBeEmpty();
        await CompararNocturnosCienAsync(_pb, (await _arnes.ExcelDeTrabajoAsync(_planta, _pb)).Libro, await _arnes.ExcelFinalAsync(vB2.Id));
        (await InvariantesAsync(ids)).ShouldBeEmpty();

        // ───────── 7. los triggers de las versiones selladas siguen vigentes sobre la base migrada ─────────
        await Should.ThrowAsync<SqliteException>(() => _arnes.EjecutarAsync("UPDATE version_tareo_dia SET minutos_trabajados = 0"));
        await Should.ThrowAsync<SqliteException>(() => _arnes.EjecutarAsync("DELETE FROM version_tareo_dia"));
        await Should.ThrowAsync<SqliteException>(() => _arnes.EjecutarAsync("UPDATE version_tareo SET motivo = 'x'"));

        // Recalcular de nuevo no cambia nada de lo persistido.
        var antes = (await _arnes.DiasAsync(p1.Id)).Select(d => (d.Fecha, d.TurnoId, d.MinutosTrabajados, d.MinutosOrdinarios, d.MinutosExtra100Nocturnos)).ToList();
        await _arnes.RecalcularAsync(_pa);
        await _arnes.RecalcularAsync(_pb);
        (await _arnes.DiasAsync(p1.Id)).Select(d => (d.Fecha, d.TurnoId, d.MinutosTrabajados, d.MinutosOrdinarios, d.MinutosExtra100Nocturnos))
            .ToList().ShouldBe(antes);
        (await _arnes.VersionesAsync(_planta, _pb)).Count.ShouldBe(2);
    }
}
