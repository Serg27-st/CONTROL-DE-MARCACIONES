using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Asistencia.Dto;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Justificaciones;
using ControlMarcacion.Application.Reportes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// F6-A, escenario C: una planta que no existía, creada con los servicios reales (catálogo, aparato, turnos propios,
/// cuadrilla, trabajadores, importación), calculada y entregada en versión final y Excel, sin tocar lo ya congelado
/// de las plantas existentes.
/// </summary>
public sealed class EscenarioCPlantaNuevaTests : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private long _plantaA;
    private long _equipoA;
    private long _diu;
    private long _p1;
    private long _p2;
    private long _trabajadorA;

    // ── La planta nueva ──
    private long _pn;
    private long _equipoN;
    private long _turnoDia;
    private long _turnoNoche;
    private long _turnoRotDia;
    private long _turnoRotNoche;
    private long _cuadrilla;
    private long _fijo;
    private long _nocturno;
    private long _rotativo;
    private long _sinMarcas;

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _plantaA = await _arnes.PlantaPorCodigoAsync("013");
        _equipoA = await _arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        _diu = await _arnes.TurnoPorCodigoAsync("DIU");
        _p1 = await _arnes.CrearPeriodoAsync("F6A-P1", D(10, 26), D(11, 25));
        _p2 = await _arnes.CrearPeriodoAsync("F6A-P2", D(11, 26), D(12, 25));

        // Una planta existente con su tareo ya calculado y su versión final ya congelada.
        _trabajadorA = await _arnes.CrearTrabajadorAsync(_plantaA, _equipoA, "14", _diu, "EXISTENTE");
        await _arnes.CoberturaAsync(_plantaA, _equipoA, D(10, 26), D(12, 25), 0);
        await _arnes.ImportarAsync(_plantaA, _equipoA, [("14", H(11, 10, 7, 0)), ("14", H(11, 10, 17, 21))]);
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    /// <summary>Crea la planta 099 entera con los servicios reales y la deja con tareo calculado (P1).</summary>
    private async Task CrearPlantaNuevaAsync()
    {
        var empresa = await _arnes.EmpresaDeAsync(_plantaA);
        _pn = await _arnes.CrearPlantaAsync(empresa, "099", "PLANTA NUEVA F6A");
        _equipoN = await _arnes.CrearEquipoAsync(_pn, "NUEVA-01", "Aparato planta nueva");

        // Turnos propios de la planta (habilitados solo en ella), con horarios que ninguna otra planta tiene.
        _turnoDia = await _arnes.CrearTurnoAsync(
            "NDIA", "Día planta nueva", new TimeOnly(6, 0), new TimeOnly(14, 0), 0, 15, 480, [_pn]);
        _turnoNoche = await _arnes.CrearTurnoAsync(
            "NNOC", "Noche planta nueva", new TimeOnly(22, 0), new TimeOnly(6, 0), 30, 0, 450, [_pn]);

        // La operación rotativa de 7 días (incluye domingo) usa turnos propios con «todos los días» y su propia tolerancia.
        _turnoRotDia = await _arnes.CrearTurnoAsync(
            "RDIA", "Rotativo día", new TimeOnly(6, 0), new TimeOnly(14, 0), 0, 15, 480, [_pn], dias: DiasSemana.Todos);
        _turnoRotNoche = await _arnes.CrearTurnoAsync(
            "RNOC", "Rotativo noche", new TimeOnly(22, 0), new TimeOnly(6, 0), 0, 0, 480, [_pn], dias: DiasSemana.Todos);

        _cuadrilla = await _arnes.ComoAsync([_pn], sp => sp.GetRequiredService<IServicioCuadrillas>().GuardarAsync(
            new GuardarCuadrillaRequest { Codigo = "CNUEVA", Nombre = "Cuadrilla planta nueva", PlantaId = _pn }, Usuario));
        await _arnes.ComoAsync([_pn], sp => sp.GetRequiredService<IServicioCuadrillas>().ProgramarAsync(
            new ProgramarCuadrillaRequest
            {
                CuadrillaId = _cuadrilla, Desde = D(10, 26), Modalidad = ModalidadProgramacionCuadrilla.Automatica,
                Tramos =
                [
                    new TramoProgramadoRequest { TurnoId = _turnoRotDia, Dias = 7 },
                    new TramoProgramadoRequest { TurnoId = _turnoRotNoche, Dias = 7 }
                ]
            },
            Usuario));

        // El padrón lo da de alta un administrador de la planta nueva.
        var ingreso = D(10, 26);
        _fijo = await _arnes.CrearTrabajadorAsync(_pn, _equipoN, "1", _turnoDia, "FIJO", ingreso, comoPlantas: [_pn]);
        _nocturno = await _arnes.CrearTrabajadorAsync(_pn, _equipoN, "2", _turnoNoche, "NOCTURNO", ingreso, comoPlantas: [_pn]);
        _rotativo = await _arnes.CrearTrabajadorAsync(
            _pn, _equipoN, "3", null, "ROTATIVO", ingreso, cuadrillaId: _cuadrilla, comoPlantas: [_pn]);
        _sinMarcas = await _arnes.CrearTrabajadorAsync(_pn, _equipoN, "4", _turnoDia, "SINMARCAS", ingreso, comoPlantas: [_pn]);

        await _arnes.CoberturaAsync(_pn, _equipoN, D(10, 26), D(12, 25), 3, [_pn]);

        await _arnes.ImportarAsync(_pn, _equipoN,
        [
            // Fijo de día: puntual, dentro de la tolerancia del catálogo (15), fuera de ella, sábado, domingo y sobretiempo.
            ("1", H(10, 27, 6, 0)), ("1", H(10, 27, 14, 0)),
            ("1", H(10, 28, 6, 10)), ("1", H(10, 28, 14, 0)),
            ("1", H(10, 29, 6, 20)), ("1", H(10, 29, 14, 0)),
            ("1", H(10, 30, 6, 0)),                                  // una sola marca: incompleto, se regulariza
            ("1", H(10, 31, 6, 0)), ("1", H(10, 31, 14, 0)),         // sábado
            ("1", H(11, 1, 6, 0)), ("1", H(11, 1, 12, 0)),           // domingo
            ("1", H(11, 3, 6, 0)),                                   // una sola marca: queda pendiente
            ("1", H(11, 4, 6, 0)), ("1", H(11, 4, 16, 0)),           // dos horas más allá del turno
            // Nocturno: dos noches normales y la que cruza el corte de periodo.
            ("2", H(10, 27, 22, 0)), ("2", H(10, 28, 6, 0)),
            ("2", H(11, 10, 22, 0)), ("2", H(11, 11, 6, 0)),
            ("2", H(11, 25, 22, 0)), ("2", H(11, 26, 6, 0)),
            ("2", H(11, 26, 22, 0)), ("2", H(11, 27, 6, 0)),
            // Rotativo: tramo de día (26/10–1/11) y tramo de noche (2/11–8/11).
            ("3", H(10, 26, 6, 0)), ("3", H(10, 26, 14, 0)),
            ("3", H(11, 1, 6, 0)), ("3", H(11, 1, 14, 0)),
            ("3", H(10, 27, 6, 10)), ("3", H(10, 27, 14, 10)),         // rotación día: llega 10 tarde, sale 10 después (tolerancia 15)
            ("3", H(11, 2, 22, 0)), ("3", H(11, 3, 6, 0)),
            ("3", H(11, 3, 22, 10)), ("3", H(11, 4, 6, 10))              // rotación noche: tolerancia 0, no recupera nada
        ], [_pn]);

        // La jornada incompleta del 30/10 se regulariza y se aprueba; la del 3/11 queda sin tocar.
        var regularizacion = await _arnes.ComoAsync([_pn], sp => sp.GetRequiredService<IServicioJustificaciones>()
            .RegularizarAsync(new RegistrarRegularizacionRequest
            {
                TrabajadorId = _fijo, Fecha = D(10, 30), SalidaRegularizada = H(10, 30, 14, 0),
                TipoIncidencia = TipoIncidencia.SalidaNoRegistrada, Motivo = "Olvidó marcar la salida; verificado con su jefe"
            }, Usuario, apruebaDirectamente: true));
        regularizacion.ShouldBeGreaterThan(0);

        await _arnes.RecalcularAsync(_p1, [_pn]);
    }

    [Fact]
    public async Task C1_la_planta_nueva_se_calcula_con_sus_propios_turnos_tolerancia_y_cuadrilla()
    {
        await CrearPlantaNuevaAsync();

        // Nada de la planta nueva depende de ids ni horarios de otras plantas: el turno es el suyo.
        var turnosHabilitados = await _arnes.LeerAsync(c => c.Turnos.AsNoTracking()
            .Where(t => t.PlantasHabilitadas.Any(p => p.PlantaId == _pn)).Select(t => t.Codigo).OrderBy(x => x).ToListAsync());
        turnosHabilitados.ShouldBe(["NDIA", "NNOC", "RDIA", "RNOC"]);

        // Tolerancia del catálogo. En turno fijo rige la regla legacy (tolerancia cero: CalculadoraTareo.CalcularTardanza),
        // así que los 10 minutos tarde del 28/10 cuentan aunque el turno diga 15.
        var fijoTarde = await _arnes.DiaAsync(_fijo, D(10, 28));
        fijoTarde.Estado.ShouldBe(EstadoTareo.Tardanza);
        fijoTarde.MinutosTardanza.ShouldBe(10);
        (await _arnes.DiaAsync(_fijo, D(10, 29))).MinutosTardanza.ShouldBe(20);

        // En rotación, la tolerancia del turno de ESTA planta (15 en NDIA, 0 en NNOC) fija cuánto se recupera
        // quedándose después del fin: llega 10 tarde y sale 10 después → 0 de tardanza; en la noche (tolerancia 0), 10.
        var recupera = await _arnes.DiaAsync(_rotativo, D(10, 27));
        recupera.TurnoId.ShouldBe(_turnoRotDia);
        recupera.MinutosTardanza.ShouldBe(0);
        recupera.Estado.ShouldBe(EstadoTareo.Puntual);
        var sinRecuperar = await _arnes.DiaAsync(_rotativo, D(11, 3));
        sinRecuperar.TurnoId.ShouldBe(_turnoRotNoche);
        sinRecuperar.MinutosTardanza.ShouldBe(10);

        // Jornada del turno propio: 6–14 = 480 minutos; el nocturno descuenta su refrigerio de 30.
        var puntual = await _arnes.DiaAsync(_fijo, D(10, 27));
        puntual.TurnoId.ShouldBe(_turnoDia);
        puntual.MinutosTrabajados.ShouldBe(480);
        var noche = await _arnes.DiaAsync(_nocturno, D(10, 27));
        noche.TurnoId.ShouldBe(_turnoNoche);
        noche.EntradaReal.ShouldBe(H(10, 27, 22, 0));
        noche.SalidaReal.ShouldBe(H(10, 28, 6, 0));
        noche.MinutosTrabajados.ShouldBe(480 - 30);
        noche.MinutosNocturnos.ShouldBeGreaterThan(0);

        // Sobretiempo: dos horas pasado el fin del turno.
        var sobretiempo = await _arnes.DiaAsync(_fijo, D(11, 4));
        (sobretiempo.MinutosExtra25 + sobretiempo.MinutosExtra35).ShouldBe(120);

        // Domingo trabajado por un fijo: al 100 %.
        (await _arnes.DiaAsync(_fijo, D(11, 1))).TipoDiaNoLaborable.ShouldBe(TipoDiaNoLaborable.DescansoSemanal);

        // La cuadrilla rota: 7 días de día, 7 de noche, desde el 26/10, y cada día sale con el turno de su tramo.
        var turnoEsperado = new Func<DateOnly, long>(d => ((d.DayNumber - D(10, 26).DayNumber) / 7) % 2 == 0 ? _turnoRotDia : _turnoRotNoche);
        var diasRotativo = await _arnes.DiasAsync(_rotativo, _p1);
        diasRotativo.Count.ShouldBe(31);

        diasRotativo.ShouldAllBe(d => d.TurnoId == turnoEsperado(d.Fecha), "el turno de cada día sale del ciclo de la cuadrilla");
        (await _arnes.DiaAsync(_rotativo, D(11, 2))).EntradaReal.ShouldBe(H(11, 2, 22, 0));
        (await _arnes.DiaAsync(_rotativo, D(11, 2))).TurnoId.ShouldBe(_turnoRotNoche);
        (await _arnes.DiaAsync(_rotativo, D(11, 1))).TurnoId.ShouldBe(_turnoRotDia, "el domingo del tramo de día se trabaja en rotación");

        // Quien no marcó nunca igual consta, con falta en sus días de turno.
        var sin = await _arnes.DiasAsync(_sinMarcas, _p1);
        sin.Count.ShouldBe(31);
        sin.Count(d => d.Estado == EstadoTareo.Falta).ShouldBe(sin.Count(d => d.Fecha.DayOfWeek != DayOfWeek.Sunday));
    }

    [Fact]
    public async Task C2_regularizacion_autorizada_completa_el_dia_y_la_pendiente_sigue_siendo_incompleta()
    {
        await CrearPlantaNuevaAsync();

        var regularizado = await _arnes.DiaAsync(_fijo, D(10, 30));
        regularizado.Estado.ShouldBeOneOf(EstadoTareo.Puntual, EstadoTareo.Tardanza);
        regularizado.MinutosTrabajados.ShouldBe(480);
        regularizado.JustificacionId.ShouldNotBeNull("el día queda ligado a la regularización que lo completó");
        regularizado.EntradaReal.ShouldBe(H(10, 30, 6, 0));
        regularizado.SalidaReal.ShouldBeNull("la regularización completa la jornada pero no reescribe la marca del aparato");

        var pendiente = await _arnes.DiaAsync(_fijo, D(11, 3));
        pendiente.Estado.ShouldBe(EstadoTareo.Incompleto);
        pendiente.RequiereValidacion.ShouldBeTrue();
        pendiente.MinutosTrabajados.ShouldBe(0);

        // Una regularización solicitada y no autorizada no modifica el tareo.
        var solicitada = await _arnes.ComoAsync([_pn], sp => sp.GetRequiredService<IServicioJustificaciones>()
            .RegularizarAsync(new RegistrarRegularizacionRequest
            {
                TrabajadorId = _fijo, Fecha = D(11, 3), SalidaRegularizada = H(11, 3, 14, 0),
                TipoIncidencia = TipoIncidencia.SalidaNoRegistrada, Motivo = "Pendiente de autorizar por el coordinador"
            }, Usuario, apruebaDirectamente: false));
        await _arnes.RecalcularAsync(_p1, [_pn]);
        (await _arnes.DiaAsync(_fijo, D(11, 3))).Estado.ShouldBe(EstadoTareo.Incompleto);

        // Al autorizarla y recalcular, se completa.
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioJustificaciones>()
            .ResolverAsync(solicitada, true, null, "coordinador"));
        await _arnes.RecalcularAsync(_p1, [_pn]);
        (await _arnes.DiaAsync(_fijo, D(11, 3))).MinutosTrabajados.ShouldBe(480);
    }

    [Fact]
    public async Task C3_la_version_final_y_el_excel_de_la_planta_nueva_no_tocan_lo_congelado_de_las_existentes()
    {
        // La planta existente ya tiene tareo calculado y su v1.
        await _arnes.RecalcularAsync(_p1, [_plantaA]);
        var vA = await _arnes.GenerarVersionAsync(_plantaA, _p1, "Primera de la planta existente");
        var fotoA = await FotoAsync(vA.Id);
        var filasA = await _arnes.EscalarAsync($"SELECT COUNT(*) FROM tareo_diario WHERE trabajador_id = {_trabajadorA}");

        await CrearPlantaNuevaAsync();

        // Pendientes (incompleto del 3/11, días sin marcas) no bloquean la entrega: se congelan y se advierten.
        var vN = await _arnes.GenerarVersionAsync(_pn, _p1, "Primera de la planta nueva", [_pn]);
        vN.Numero.ShouldBe(1);
        vN.Trabajadores.ShouldBe(4, "el padrón del periodo, también quien no marcó");
        vN.Dias.ShouldBe(4 * 31);
        (await _arnes.IntegridadAsync(vN.Id)).ShouldBeTrue();
        var advertencias = await _arnes.ComoAsync([_pn], sp => sp.GetRequiredService<IServicioVersionesTareo>().AdvertenciasAsync(vN.Id));
        advertencias.Hay.ShouldBeTrue("la versión declara lo pendiente en vez de callarlo");
        advertencias.DiasIncompletos.ShouldBe(1, "el 3/11 del fijo quedó con una sola marca");
        advertencias.TrabajadoresSinMarcaciones.ShouldBe(1, "quien no marcó nunca");
        advertencias.DiasFalta.ShouldBeGreaterThan(0);

        // Excel final: cuatro hojas principales y trazabilidad, solo con los trabajadores de la planta y el periodo pedidos.
        var libroFinal = ExcelLector.Abrir(await _arnes.ExcelFinalAsync(vN.Id, [_pn]));
        var hojas = ExcelLector.NombresDeHojas(libroFinal);
        hojas.Count.ShouldBe(5);
        hojas[0].ShouldBe(ExportadorReportesExcelNombre("PLANTA NUEVA F6A"));
        hojas.Skip(1).ShouldBe(["VACACIONES", "DESCANSO MEDICO", "LICENCIA", "Trazabilidad"]);
        var principal = libroFinal.Worksheet(1);
        var dnis = await _arnes.LeerAsync(c => c.Trabajadores.AsNoTracking().Where(t => t.PlantaId == _pn)
            .Select(t => t.NumeroDocumento).OrderBy(x => x).ToListAsync());
        var enHoja = Enumerable.Range(4, 4).Select(f => principal.Cell(f, 2).GetString()).Order().ToList();
        enHoja.ShouldBe(dnis, "los cuatro del padrón, ninguno de otra planta");
        principal.Cell(4 + 4, 3).GetString().ShouldBe("TOTAL");

        // Nada de lo congelado de la planta existente cambió: ni su versión, ni su integridad, ni sus filas.
        (await FotoAsync(vA.Id)).ShouldBe(fotoA);
        (await _arnes.IntegridadAsync(vA.Id)).ShouldBeTrue();
        (await _arnes.VersionesAsync(_plantaA, _p1)).Select(v => v.Numero).ShouldBe([1]);
        (await _arnes.EscalarAsync($"SELECT COUNT(*) FROM tareo_diario WHERE trabajador_id = {_trabajadorA}")).ShouldBe(filasA);

        // La versión de la planta nueva no contiene a nadie de otra planta (ni al revés).
        var versionN = await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking().Where(v => v.Id == vN.Id)
            .SelectMany(v => v.Trabajadores).Select(t => t.TrabajadorId).ToListAsync());
        versionN.ShouldNotContain(_trabajadorA);
    }

    [Fact]
    public async Task C4_el_administrador_de_otra_planta_no_puede_dar_de_alta_ni_versionar_la_planta_nueva()
    {
        await CrearPlantaNuevaAsync();

        // Alta de personal en la planta nueva por quien solo gestiona la existente: regla de negocio, no se confirma nada.
        await Should.ThrowAsync<ReglaNegocioException>(() =>
            _arnes.CrearTrabajadorAsync(_pn, _equipoN, "5", _turnoDia, "INTRUSO", D(10, 26), comoPlantas: [_plantaA]));
        (await _arnes.LeerAsync(c => c.Trabajadores.CountAsync(t => t.PlantaId == _pn))).ShouldBe(4);

        await Should.ThrowAsync<ReglaNegocioException>(() =>
            _arnes.GenerarVersionAsync(_pn, _p1, "No autorizado", [_plantaA]));
        (await _arnes.VersionesAsync(_pn, _p1)).ShouldBeEmpty();
    }

    /// <summary>
    /// Mismo periodo, misma planta, tres lecturas: el tareo diario guardado, el Excel de trabajo y el Excel final de la
    /// versión congelada. Por trabajador y por concepto deben decir lo mismo. Las columnas de cada libro son las de su
    /// formato (el de trabajo y el final no tienen el mismo orden).
    /// </summary>
    [Fact]
    public async Task C5_tareo_diario_excel_de_trabajo_y_excel_final_coinciden_por_trabajador_y_concepto_y_el_final_no_trae_importes()
    {
        await CrearPlantaNuevaAsync();
        var version = await _arnes.GenerarVersionAsync(_pn, _p1, "Comparación", [_pn]);
        var trabajo = await _arnes.ExcelDeTrabajoAsync(_pn, _p1, [_pn]);
        using var libroTrabajo = ExcelLector.Abrir(trabajo.Libro);
        using var libroFinal = ExcelLector.Abrir(await _arnes.ExcelFinalAsync(version.Id, [_pn]));
        var hojaTrabajo = libroTrabajo.Worksheet("Tareo");
        var hojaFinal = libroFinal.Worksheet(1);

        foreach (var trabajadorId in new[] { _fijo, _nocturno, _rotativo, _sinMarcas })
        {
            var dni = await _arnes.LeerAsync(c => c.Trabajadores.AsNoTracking().Where(t => t.Id == trabajadorId)
                .Select(t => t.NumeroDocumento).SingleAsync());
            var dias = await _arnes.DiasAsync(trabajadorId, _p1);
            var laborables = dias.Where(d => d.TipoDiaNoLaborable == TipoDiaNoLaborable.Ninguno).ToList();
            var noLaborables = dias.Where(d => d.TipoDiaNoLaborable != TipoDiaNoLaborable.Ninguno && d.MinutosTrabajados > 0).ToList();

            // Lo que dice el tareo diario, por concepto.
            var esperado = new Dictionary<string, decimal>
            {
                ["faltas"] = dias.Count(d => d.Estado == EstadoTareo.Falta),
                ["tardanza"] = Horas(dias.Sum(d => d.MinutosTardanza)),
                ["ordinarias"] = Horas(laborables.Sum(d => d.MinutosOrdinarios)),
                ["extra25"] = Horas(laborables.Sum(d => d.MinutosExtra25)),
                ["extra35"] = Horas(laborables.Sum(d => d.MinutosExtra35)),
                ["extra100"] = Horas(noLaborables.Sum(d => d.MinutosTrabajados)),
                ["nocturnas"] = Horas(dias.Sum(d => d.MinutosNocturnos)),
                ["diasTrabajados"] = dias.Count(d => DiaTrabajado.Cuenta(d.Estado, d.MinutosTrabajados))
            };

            var filaTrabajo = ExcelLector.FilaDeDni(hojaTrabajo, dni, 2, 7).ShouldNotBeNull($"{dni} en el Excel de trabajo");
            var filaFinal = ExcelLector.FilaDeDni(hojaFinal, dni, 2, 4).ShouldNotBeNull($"{dni} en el Excel final");

            // Excel de trabajo: 12 faltas, 24 tardanza, 29 días trabajados, 30–33 diurno, 35 nocturno.
            var enTrabajo = new Dictionary<string, decimal>
            {
                ["faltas"] = ExcelLector.Numero(hojaTrabajo, filaTrabajo, 12),
                ["tardanza"] = ExcelLector.Numero(hojaTrabajo, filaTrabajo, 24),
                ["ordinarias"] = ExcelLector.Numero(hojaTrabajo, filaTrabajo, 30),
                ["extra25"] = ExcelLector.Numero(hojaTrabajo, filaTrabajo, 31),
                ["extra35"] = ExcelLector.Numero(hojaTrabajo, filaTrabajo, 32),
                ["extra100"] = ExcelLector.Numero(hojaTrabajo, filaTrabajo, 33),
                ["nocturnas"] = ExcelLector.Numero(hojaTrabajo, filaTrabajo, 35),
                ["diasTrabajados"] = ExcelLector.Numero(hojaTrabajo, filaTrabajo, 29)
            };

            // Excel final: 12 faltas, 24 tardanza, 40–43 diurno, 44 nocturno, 48 días trabajados.
            var enFinal = new Dictionary<string, decimal>
            {
                ["faltas"] = ExcelLector.Numero(hojaFinal, filaFinal, 12),
                ["tardanza"] = ExcelLector.Numero(hojaFinal, filaFinal, 24),
                ["ordinarias"] = ExcelLector.Numero(hojaFinal, filaFinal, 40),
                ["extra25"] = ExcelLector.Numero(hojaFinal, filaFinal, 41),
                ["extra35"] = ExcelLector.Numero(hojaFinal, filaFinal, 42),
                ["extra100"] = ExcelLector.Numero(hojaFinal, filaFinal, 43),
                ["nocturnas"] = ExcelLector.Numero(hojaFinal, filaFinal, 44),
                ["diasTrabajados"] = ExcelLector.Numero(hojaFinal, filaFinal, 48)
            };

            foreach (var concepto in esperado.Keys)
            {
                Math.Abs(enTrabajo[concepto] - esperado[concepto]).ShouldBeLessThanOrEqualTo(
                    0.005m, $"{dni} · {concepto}: Excel de trabajo {enTrabajo[concepto]} ≠ tareo diario {esperado[concepto]}");
                Math.Abs(enFinal[concepto] - esperado[concepto]).ShouldBeLessThanOrEqualTo(
                    0.005m, $"{dni} · {concepto}: Excel final {enFinal[concepto]} ≠ tareo diario {esperado[concepto]}");
            }
        }

        // Este libro no lleva importes: las columnas 49–64 del Excel final (movilidad, reintegros, descuentos) van vacías.
        var ultimaFila = hojaFinal.LastRowUsed()!.RowNumber();
        for (var fila = 4; fila <= ultimaFila; fila++)
        {
            for (var columna = 49; columna <= 64; columna++)
            {
                ExcelLector.Vacia(hojaFinal, fila, columna).ShouldBeTrue($"fila {fila}, columna {columna}: el Excel final no lleva importes");
            }
        }

        // La versión y el Excel de trabajo hablan del mismo padrón: cuatro personas, las mismas.
        trabajo.Tareo.Tareo.Count.ShouldBe(4);
        trabajo.Tareo.Tareo.Select(f => f.Dni).Order().ShouldBe(
            Enumerable.Range(4, 4).Select(f => hojaFinal.Cell(f, 2).GetString()).Order());
    }

    // ───────────────────────── ayudas ─────────────────────────

    private static decimal Horas(int minutos) =>
        ControlMarcacion.Application.Reportes.Dto.FilaTareoFinalDto.MinutosAHoras(minutos);

    private static string ExportadorReportesExcelNombre(string planta) =>
        ControlMarcacion.Infrastructure.Reportes.ExportadorReportesExcel.NombreHojaPlanta(planta);

    private async Task<string> FotoAsync(long versionId)
    {
        var v = await _arnes.LeerAsync(c => c.VersionesTareo.AsNoTracking()
            .Include(x => x.Trabajadores).Include(x => x.Dias).AsSplitQuery().SingleAsync(x => x.Id == versionId));

        return $"{v.Numero}|{v.HuellaContenido}|{v.HuellaSnapshot}|{v.Trabajadores.Count}|{v.Dias.Count}|" +
               string.Join(",", v.Dias.OrderBy(d => d.TrabajadorId).ThenBy(d => d.Fecha)
                   .Select(d => $"{d.TrabajadorId}:{d.Fecha:MMdd}:{d.Estado}:{d.MinutosTrabajados}"));
    }
}
