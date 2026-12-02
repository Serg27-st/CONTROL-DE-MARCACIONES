using System.Globalization;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Reportes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Reportes;
using ControlMarcacion.Infrastructure.Reportes;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Infrastructure.Persistencia.Servicios;

/// <summary>
/// Congela versiones finales inmutables del tareo por planta y periodo.
/// </summary>
/// <remarks>
/// <para>
/// <b>Qué copia.</b> Solo lo que ya está calculado y guardado: las filas de <c>TareoDiario</c> de
/// los trabajadores de la planta (con el mismo padrón y el mismo criterio por día que el Excel del
/// tareo final), el padrón con los datos que el Excel muestra y los anexos (descansos médicos,
/// vacaciones y licencias) sin diagnóstico. No calcula minutos ni recalcula el tareo. Congela
/// únicamente la movilidad usando la misma regla y tarifa del reporte de trabajo.
/// </para>
/// <para>
/// <b>Transacción.</b> Todo ocurre dentro de un <c>CreateExecutionStrategy().ExecuteAsync</c> con una
/// sola transacción: las compuertas y la lectura del tareo ven la misma instantánea, el número
/// siguiente se calcula ahí mismo y cabecera, padrón, días y anexos se insertan juntos. Antes de
/// confirmar se vuelve a leer lo insertado y se verifican las dos huellas; si algo falla, la
/// transacción se deshace entera y no queda una versión parcial. Un semáforo del proceso serializa
/// las generaciones (la aplicación corre en una sola PC) y el índice único
/// <c>(planta, periodo, número)</c> es la segunda defensa. En un periodo abierto, además, la escritura
/// se ata a su versión (<c>AfirmarAbierto</c>): si alguien lo cierra mientras tanto, no se guarda nada.
/// </para>
/// <para>
/// <b>Compuertas</b> (en este orden): acceso a la planta; periodo activo; tareo calculado y al día
/// (<see cref="EstadoCalculoTareo"/>, que ya incluye el detector de turnos de la Fase 4 con los días
/// vecinos de turnos nocturnos); vigencia determinada; padrón completo (todo trabajador tiene todos sus días);
/// y que haya cambios materiales respecto de la versión anterior. Los pendientes operativos se informan
/// como advertencias. Su autorización, cuando se declara, exige responsable y motivo.
/// </para>
/// <para>
/// <b>Cambio material.</b> <c>CalculadoEn</c> cambia en cada recálculo y entra en
/// <see cref="HuellaSnapshotVersion"/>, así que esa huella no sirve para detectar duplicados. Se
/// comparan los resultados (<see cref="HuellaContenido"/>), los datos del padrón y de los anexos que
/// el Excel muestra y el alcance. No son cambios materiales: las observaciones, <c>CalculadoEn</c>, el
/// motivo, quién valida y la autorización de pendientes.
/// </para>
/// </remarks>
internal sealed class ServicioVersionesTareo(
    MarcacionDbContext contexto,
    IProveedorAlcancePlantas alcance) : IServicioVersionesTareo
{
    /// <summary>
    /// ⚠️ El motor de cálculo no tiene un identificador de versión: dos cambios de reglas darían el mismo
    /// valor. Queda declarado así, sin inventar uno, hasta que exista.
    /// </summary>
    internal const string VersionMotorNoVersionado = "motor-no-versionado";

    private const int LargoMotivo = 500;

    private static readonly SemaphoreSlim Exclusividad = new(1, 1);

    public async Task<VersionTareoResumen> GenerarVersionAsync(
        GenerarVersionTareoRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default) =>
        (await GenerarAsync(solicitud, usuario, reutilizar: false, cancelacion).ConfigureAwait(false)).Version;

    public Task<ResultadoGeneracionVersionTareo> GenerarOReutilizarAsync(
        GenerarVersionTareoRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default) =>
        GenerarAsync(solicitud, usuario, reutilizar: true, cancelacion);

    public async Task<AdvertenciasVersionTareo> AdvertenciasAsync(long versionId, CancellationToken cancelacion = default)
    {
        var cabecera = await contexto.VersionesTareo.AsNoTracking()
            .Where(v => v.Id == versionId).Select(v => new { v.PlantaId }).SingleOrDefaultAsync(cancelacion)
            .ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("la versión de tareo", versionId);

        if (!await alcance.PuedeVerPlantaAsync(cabecera.PlantaId, cancelacion).ConfigureAwait(false))
        {
            throw new ReglaNegocioException("No tiene acceso a la unidad de esta versión.");
        }

        var version = await CargarAsync(contexto.VersionesTareo.AsNoTracking().Where(v => v.Id == versionId), cancelacion)
            .ConfigureAwait(false);

        return AdvertenciasVersionTareo.De(version);
    }

    private async Task<ResultadoGeneracionVersionTareo> GenerarAsync(
        GenerarVersionTareoRequest solicitud,
        string usuario,
        bool reutilizar,
        CancellationToken cancelacion)
    {
        ArgumentNullException.ThrowIfNull(solicitud);

        if (string.IsNullOrWhiteSpace(usuario))
        {
            throw new ReglaNegocioException("Falta el usuario que valida la versión.");
        }

        if (string.IsNullOrWhiteSpace(solicitud.Motivo))
        {
            throw new ReglaNegocioException("Indique el motivo de la versión: es información de auditoría.");
        }

        if (solicitud.AutorizarPendientes
            && (string.IsNullOrWhiteSpace(solicitud.AutorizadoPor) || string.IsNullOrWhiteSpace(solicitud.MotivoAutorizacion)))
        {
            throw new ReglaNegocioException(
                "Autorizar pendientes exige indicar quién los autoriza y por qué.");
        }

        if (!await alcance.PuedeVerPlantaAsync(solicitud.PlantaId, cancelacion).ConfigureAwait(false))
        {
            throw new ReglaNegocioException("No tiene acceso a la unidad seleccionada.");
        }

        await Exclusividad.WaitAsync(cancelacion).ConfigureAwait(false);
        try
        {
            return await contexto.Database.CreateExecutionStrategy().ExecuteAsync(
                async ct =>
                {
                    // El bloque puede reejecutarse completo: se parte de un rastreador limpio.
                    contexto.ChangeTracker.Clear();

                    await using var transaccion = await contexto.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                    var resultado = await GenerarEnTransaccionAsync(solicitud, usuario.Trim(), reutilizar, ct).ConfigureAwait(false);
                    await transaccion.CommitAsync(ct).ConfigureAwait(false);
                    return resultado;
                },
                cancelacion).ConfigureAwait(false);
        }
        finally
        {
            Exclusividad.Release();
        }
    }

    private async Task<ResultadoGeneracionVersionTareo> GenerarEnTransaccionAsync(
        GenerarVersionTareoRequest solicitud,
        string usuario,
        bool reutilizar,
        CancellationToken cancelacion)
    {
        // El periodo llega seguido por el contexto: es lo que permite atar la escritura a su versión.
        var periodo = await contexto.Periodos
            .FirstOrDefaultAsync(p => p.Id == solicitud.PeriodoId, cancelacion).ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("el periodo", solicitud.PeriodoId);

        var planta = await contexto.Plantas.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == solicitud.PlantaId, cancelacion).ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("la unidad", solicitud.PlantaId);

        if (!periodo.Activo)
        {
            throw new ReglaNegocioException(
                $"El periodo '{periodo.Codigo}' está dado de baja: no admite versiones.");
        }

        var ultimaNumero = await contexto.VersionesTareo.AsNoTracking()
            .Where(v => v.PlantaId == planta.Id && v.PeriodoId == periodo.Id)
            .MaxAsync(v => (int?)v.Numero, cancelacion).ConfigureAwait(false) ?? 0;

        // La corrección de un periodo cerrado se habilitará cuando exista un mecanismo seguro. Una primera
        // versión de uno ya cerrado no corrige nada —el tareo está congelado y no se puede recalcular—.
        // Con «reutilizar» el rechazo se aplaza hasta saber si hay algo que corregir: devolver la versión existente
        // de un periodo cerrado no corrige nada.
        static ReglaNegocioException CerradoConVersion(Domain.Catalogos.Periodo periodo, int ultimaNumero) => new(
            $"El periodo '{periodo.Codigo}' está cerrado y ya tiene la versión {ultimaNumero}: " +
            "corregir un periodo cerrado todavía no está habilitado.");

        if (!periodo.EstaAbierto && ultimaNumero > 0 && !reutilizar)
        {
            throw CerradoConVersion(periodo, ultimaNumero);
        }

        var filtro = new FiltroReporte { Alcance = AlcanceReporte.Periodo, PeriodoId = periodo.Id, PlantaId = planta.Id };
        var reportes = new ServicioReportes(contexto, alcance);

        // Compuerta: tareo calculado y al día. Ninguna autorización lo salva: recalcular es barato.
        var calculo = (await reportes.ObtenerMetadatosAsync(filtro, usuario, cancelacion).ConfigureAwait(false)).Calculo;
        if (calculo.SinCalcular)
        {
            throw new ReglaNegocioException(
                $"La unidad '{planta.Nombre}' no tiene tareo calculado en el periodo '{periodo.Codigo}': " +
                "calcule el periodo antes de validar una versión.");
        }

        if (calculo.Desactualizado)
        {
            throw new ReglaNegocioException(
                $"El tareo de '{planta.Nombre}' no está al día y no se puede congelar. {calculo.Advertencia}");
        }

        if (calculo.VigenciaIndeterminada)
        {
            throw new ReglaNegocioException(
                "La vigencia del tareo es indeterminada: revise la programación y los contextos de cálculo antes de generar el Excel final.");
        }

        var rango = ResolutorRangoReporte.DePeriodo(periodo.Id, periodo.Codigo, periodo.FechaInicio, periodo.FechaFin);
        var trabajadores = await reportes.ResolverTrabajadoresAsync(filtro, rango, cancelacion).ConfigureAwait(false);

        if (trabajadores.Count == 0)
        {
            throw new ReglaNegocioException(
                $"La unidad '{planta.Nombre}' no tiene trabajadores con vínculo en el periodo '{periodo.Codigo}'.");
        }

        var ids = trabajadores.ConvertAll(t => t.Id);
        var porTrabajador = trabajadores.ToDictionary(t => t.Id);

        var filas = (await contexto.TareosDiarios.AsNoTracking()
                .Where(t => t.Fecha >= periodo.FechaInicio && t.Fecha <= periodo.FechaFin && ids.Contains(t.TrabajadorId))
                .ToListAsync(cancelacion).ConfigureAwait(false))
            .Where(t => porTrabajador[t.TrabajadorId].IncluyeFecha(t.Fecha))
            .ToList();

        // Compuerta: padrón completo. Todo trabajador del padrón tiene todos sus días del periodo.
        var presentes = filas.Select(t => (t.TrabajadorId, t.Fecha)).ToHashSet();
        var faltantes = trabajadores
            .Select(t => (Trabajador: t, Dias: DiasDelPeriodo(periodo).Count(f => t.IncluyeFecha(f) && !presentes.Contains((t.Id, f)))))
            .Where(x => x.Dias > 0)
            .ToList();
        if (faltantes.Count > 0)
        {
            throw new ReglaNegocioException(
                $"El tareo está incompleto: {faltantes.Count} trabajador(es) no tienen calculados " +
                $"{faltantes.Sum(x => x.Dias)} día(s) del periodo '{periodo.Codigo}'. Recalcule el periodo.");
        }

        // Pendientes: ya NO bloquean. Se congelan tal como están (el Excel conserva la situación real de cada día)
        // y se declaran como advertencia. Solo hay «pendientes autorizados» si alguien los autorizó de verdad:
        // sin autorización la versión no finge que lo estén.
        var pendientes = filas.Count(t =>
            t.RequiereValidacion || t.Estado is EstadoTareo.PendienteValidacion or EstadoTareo.Incompleto);
        var autorizados = pendientes > 0 && solicitud.AutorizarPendientes;

        var turnos = await contexto.Turnos.AsNoTracking()
            .ToDictionaryAsync(t => t.Id, t => t.Codigo, cancelacion).ConfigureAwait(false);

        var justificaciones = filas.Where(t => t.JustificacionId is not null).Select(t => t.JustificacionId!.Value).Distinct().ToList();
        var codigoDeAusencia = await (
                from j in contexto.Justificaciones.AsNoTracking()
                join ta in contexto.TiposAusencia.AsNoTracking() on j.TipoAusenciaId equals ta.Id
                where justificaciones.Contains(j.Id)
                select new { j.Id, ta.Codigo })
            .ToDictionaryAsync(x => x.Id, x => x.Codigo, cancelacion).ConfigureAwait(false);

        var razonSocial = trabajadores.Select(t => t.Empresa).Distinct().Count() == 1
            ? trabajadores[0].Empresa
            : "TODAS LAS EMPRESAS";
        var nombreMes = CultureInfo.GetCultureInfo("es-PE")
            .DateTimeFormat.GetMonthName(periodo.FechaInicio.Month).ToUpperInvariant();

        var valorMovilidadDiaria = await reportes
            .ResolverValorMovilidadDiariaAsync(periodo.FechaFin, cancelacion)
            .ConfigureAwait(false);
        var movilidadPorTrabajador = trabajadores.ToDictionary(
            t => t.Id,
            t => ServicioReportes.CalcularMontoMovilidad(
                filas.Where(f => f.TrabajadorId == t.Id)
                    .Select(f => (f.EntradaReal, f.SalidaReal, f.Estado)),
                valorMovilidadDiaria));

        var version = new VersionTareo
        {
            PlantaId = planta.Id,
            PeriodoId = periodo.Id,
            Numero = ultimaNumero + 1,
            PlantaNombre = planta.Nombre,
            PeriodoCodigo = periodo.Codigo,
            PeriodoNombre = periodo.Nombre,
            FechaInicio = periodo.FechaInicio,
            FechaFin = periodo.FechaFin,
            RazonSocial = razonSocial,
            NombreMes = nombreMes,
            ValidadaEn = DateTime.Now,
            ValidadaPor = usuario,
            Motivo = Truncar(solicitud.Motivo.Trim(), LargoMotivo)!,
            CalculoMasAntiguo = filas.Min(t => (DateTime?)t.CalculadoEn),
            PendientesAutorizados = autorizados ? pendientes : 0,
            MotivoAutorizacion = !autorizados
                ? null
                : Truncar($"Autorizado por {solicitud.AutorizadoPor!.Trim()}: {solicitud.MotivoAutorizacion!.Trim()}", LargoMotivo),
            VersionMotor = HorasExtraCienTareoFinal.VersionConNocturnosExactos,
            MontoMovilidadTotal = movilidadPorTrabajador.Values.Sum()
        };

        var orden = 0;
        foreach (var t in trabajadores)
        {
            version.Trabajadores.Add(new VersionTareoTrabajador
            {
                TrabajadorId = t.Id,
                Orden = ++orden,
                Documento = t.Dni,
                ApellidosYNombres = t.Nombre,
                Empresa = t.Empresa,
                Planta = t.Planta,
                Centro = t.CentroCodigo,
                CentroCosto = t.CentroCostoCodigo,
                DescripcionCeco = t.CentroCostoDescripcion,
                Area = t.Area,
                FechaIngreso = t.FechaIngreso,
                FechaCese = t.FechaCese,
                MontoMovilidad = movilidadPorTrabajador[t.Id]
            });
        }

        foreach (var fila in filas)
        {
            var codigoTurno = fila.TurnoId is { } turnoId ? turnos.GetValueOrDefault(turnoId) : null;
            var codigoAusencia = fila.JustificacionId is { } justificacionId
                ? codigoDeAusencia.GetValueOrDefault(justificacionId)
                : null;

            version.Dias.Add(VersionTareoDia.Desde(DiaTareoCongelado.Desde(fila, codigoTurno, codigoAusencia)));
        }

        await AgregarAnexosAsync(version, reportes, periodo, trabajadores, ids, razonSocial, nombreMes, cancelacion)
            .ConfigureAwait(false);

        // Calcula las dos huellas. Si el contenido es inconsistente, aquí lo rechaza el dominio.
        version.Sellar();

        // Compuerta: no repetir lo que ya está congelado.
        if (ultimaNumero > 0)
        {
            var anterior = await CargarAsync(
                contexto.VersionesTareo.AsNoTracking().Where(v =>
                    v.PlantaId == planta.Id && v.PeriodoId == periodo.Id && v.Numero == ultimaNumero),
                cancelacion).ConfigureAwait(false);

            if (SinCambiosMateriales(anterior, version)
                && (!periodo.EstaAbierto || !HorasExtraCienTareoFinal.CorrigeProyeccionDe(anterior)))
            {
                if (!reutilizar)
                {
                    throw new ReglaNegocioException(
                        $"El tareo no cambió desde la versión {anterior.Numero} (validada el " +
                        $"{anterior.ValidadaEn:dd/MM/yyyy HH:mm}): no hay nada nuevo que congelar.");
                }

                // Reutilizar solo una versión íntegra: una dañada no se entrega como si estuviera bien.
                if (!anterior.IntegridadVerificada())
                {
                    throw new ReglaNegocioException(
                        $"La versión {anterior.Numero} no supera la verificación de integridad: no se reutiliza.");
                }

                return new ResultadoGeneracionVersionTareo(Resumir(anterior), false, AdvertenciasVersionTareo.De(anterior));
            }

            if (!periodo.EstaAbierto)
            {
                throw CerradoConVersion(periodo, ultimaNumero);
            }
        }

        contexto.VersionesTareo.Add(version);

        if (periodo.EstaAbierto)
        {
            // Si alguien cierra el periodo mientras se guarda, el cierre gana y no se escribe nada.
            contexto.AfirmarAbierto(periodo);
        }

        try
        {
            await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ReglaNegocioException(
                $"El periodo '{periodo.Codigo}' cambió de estado mientras se guardaba la versión. No se guardó nada; reintente.");
        }
        catch (DbUpdateException excepcion) when (EsRestriccionUnica(excepcion))
        {
            throw new ReglaNegocioException(
                $"Otra operación generó la versión {version.Numero} de esta unidad y periodo al mismo tiempo. " +
                "No se guardó nada; reintente.");
        }

        // Verificación antes de confirmar: lo que quedó en la base, releído, tiene que dar las mismas huellas.
        var id = version.Id;
        contexto.ChangeTracker.Clear();
        var guardada = await CargarAsync(contexto.VersionesTareo.AsNoTracking().Where(v => v.Id == id), cancelacion)
            .ConfigureAwait(false);

        if (!guardada.IntegridadVerificada())
        {
            throw new InvalidOperationException(
                "La versión recién guardada no coincide con sus huellas; se deshace la transacción.");
        }

        return new ResultadoGeneracionVersionTareo(Resumir(guardada), true, AdvertenciasVersionTareo.De(guardada));
    }

    public async Task<IReadOnlyList<VersionTareoResumen>> ListarAsync(
        long plantaId,
        long periodoId,
        CancellationToken cancelacion = default)
    {
        if (!await alcance.PuedeVerPlantaAsync(plantaId, cancelacion).ConfigureAwait(false))
        {
            throw new ReglaNegocioException("No tiene acceso a la unidad seleccionada.");
        }

        // Solo la cabecera y sus conteos: nada de datos vivos.
        return await contexto.VersionesTareo.AsNoTracking()
            .Where(v => v.PlantaId == plantaId && v.PeriodoId == periodoId)
            .OrderByDescending(v => v.Numero)
            .Select(v => new VersionTareoResumen(
                v.Id, v.PlantaId, v.PeriodoId, v.Numero, v.PlantaNombre, v.PeriodoCodigo, v.ValidadaEn,
                v.ValidadaPor, v.Motivo, v.Trabajadores.Count, v.Dias.Count, v.PendientesAutorizados,
                v.MotivoAutorizacion, v.HuellaContenido, v.HuellaSnapshot,
                // «Validada» y «entregada» son hechos distintos: la entrega la registrará F5-B6.
                contexto.EntregasVersionTareo.Any(e => e.VersionTareoId == v.Id),
                contexto.EntregasVersionTareo.Where(e => e.VersionTareoId == v.Id)
                    .OrderByDescending(e => e.EntregadaEn).Select(e => (DateTime?)e.EntregadaEn).FirstOrDefault(),
                contexto.EntregasVersionTareo.Where(e => e.VersionTareoId == v.Id)
                    .OrderByDescending(e => e.EntregadaEn).Select(e => e.EntregadaPor).FirstOrDefault()))
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);
    }

    public async Task<ComparacionVersionesDto> CompararAsync(
        long versionAId,
        long versionBId,
        CancellationToken cancelacion = default)
    {
        if (versionAId == versionBId)
        {
            throw new ReglaNegocioException("Elija dos versiones distintas para compararlas.");
        }

        // Primero el alcance, con solo la cabecera: no se carga el contenido de una versión que no se puede ver.
        var cabeceras = await contexto.VersionesTareo.AsNoTracking()
            .Where(v => v.Id == versionAId || v.Id == versionBId)
            .Select(v => new { v.Id, v.PlantaId, v.PeriodoId })
            .ToListAsync(cancelacion).ConfigureAwait(false);

        foreach (var id in new[] { versionAId, versionBId })
        {
            if (cabeceras.All(c => c.Id != id))
            {
                throw new RecursoNoEncontradoException("la versión de tareo", id);
            }
        }

        foreach (var planta in cabeceras.Select(c => c.PlantaId).Distinct())
        {
            if (!await alcance.PuedeVerPlantaAsync(planta, cancelacion).ConfigureAwait(false))
            {
                throw new ReglaNegocioException("No tiene acceso a la unidad de una de las versiones.");
            }
        }

        if (cabeceras.Select(c => c.PlantaId).Distinct().Count() > 1
            || cabeceras.Select(c => c.PeriodoId).Distinct().Count() > 1)
        {
            throw new ReglaNegocioException("Solo se pueden comparar versiones de la misma planta y el mismo periodo.");
        }

        var a = await CargarAsync(contexto.VersionesTareo.AsNoTracking().Where(v => v.Id == versionAId), cancelacion)
            .ConfigureAwait(false);
        var b = await CargarAsync(contexto.VersionesTareo.AsNoTracking().Where(v => v.Id == versionBId), cancelacion)
            .ConfigureAwait(false);

        foreach (var version in new[] { a, b })
        {
            if (!version.IntegridadVerificada())
            {
                throw new ReglaNegocioException(
                    $"La versión {version.Numero} no supera la verificación de integridad: lo guardado no coincide " +
                    "con sus huellas y no se compara.");
            }
        }

        var (anterior, nueva) = a.Numero < b.Numero ? (a, b) : (b, a);

        var trabajadores = anterior.Trabajadores
            .Concat(nueva.Trabajadores)
            .GroupBy(t => t.TrabajadorId)
            .ToDictionary(
                g => g.Key,
                g => g.Last()) // la versión nueva manda; la baja solo consta en la anterior
            .ToDictionary(
                par => par.Key,
                par => new TrabajadorDeVersion(par.Key, par.Value.Documento, par.Value.ApellidosYNombres));

        return new ComparacionVersionesDto(
            Resumir(anterior),
            Resumir(nueva),
            ComparadorVersionesTareo.Comparar(anterior.Contenido(), nueva.Contenido()),
            trabajadores);
    }

    public async Task<bool> VerificarIntegridadAsync(long versionId, CancellationToken cancelacion = default)
    {
        var version = await CargarAsync(contexto.VersionesTareo.AsNoTracking().Where(v => v.Id == versionId), cancelacion)
            .ConfigureAwait(false);

        if (!await alcance.PuedeVerPlantaAsync(version.PlantaId, cancelacion).ConfigureAwait(false))
        {
            throw new ReglaNegocioException("No tiene acceso a la unidad de esta versión.");
        }

        return version.IntegridadVerificada();
    }

    // ------------------------------------------------------------------

    private static async Task<VersionTareo> CargarAsync(IQueryable<VersionTareo> consulta, CancellationToken cancelacion) =>
        await consulta
            .Include(v => v.Trabajadores).Include(v => v.Dias).Include(v => v.Anexos)
            .AsSplitQuery()
            .SingleOrDefaultAsync(cancelacion).ConfigureAwait(false)
        ?? throw new RecursoNoEncontradoException("la versión de tareo", "solicitada");

    private static VersionTareoResumen Resumir(VersionTareo v) => new(
        v.Id, v.PlantaId, v.PeriodoId, v.Numero, v.PlantaNombre, v.PeriodoCodigo, v.ValidadaEn, v.ValidadaPor,
        v.Motivo, v.Trabajadores.Count, v.Dias.Count, v.PendientesAutorizados, v.MotivoAutorizacion,
        v.HuellaContenido, v.HuellaSnapshot);

    private static IEnumerable<DateOnly> DiasDelPeriodo(Domain.Catalogos.Periodo periodo)
    {
        for (var dia = periodo.FechaInicio; dia <= periodo.FechaFin; dia = dia.AddDays(1))
        {
            yield return dia;
        }
    }

    private static string? Truncar(string? texto, int largo) =>
        texto is null || texto.Length <= largo ? texto : texto[..largo];

    private static bool EsRestriccionUnica(DbUpdateException excepcion) =>
        excepcion.InnerException?.Message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Verdadero si la candidata dice lo mismo que la anterior en todo lo que importa: resultados, padrón
    /// (con sus datos), anexos y alcance. Ver la nota de la clase sobre qué no es un cambio material.
    /// </summary>
    private static bool SinCambiosMateriales(VersionTareo anterior, VersionTareo candidata)
    {
        static (string, string, string, DateOnly, DateOnly, string, string) Alcance(VersionTareo v) =>
            (v.PlantaNombre, v.PeriodoCodigo, v.PeriodoNombre, v.FechaInicio, v.FechaFin, v.RazonSocial, v.NombreMes);

        static string[] Lineas(VersionTareo v, params string[] prefijos) =>
            [.. HuellaSnapshotVersion.TextoCanonico(v).Split('\n')
                .Where(linea => prefijos.Any(p => linea.StartsWith(p, StringComparison.Ordinal)))];

        return anterior.HuellaContenido == candidata.HuellaContenido
            && Alcance(anterior) == Alcance(candidata)
            && Lineas(anterior, "T|", "A|").SequenceEqual(Lineas(candidata, "T|", "A|"), StringComparer.Ordinal);
    }

    /// <summary>
    /// Copia los anexos del Excel. El diagnóstico clínico se descarta aquí: nunca llega a la versión.
    /// </summary>
    private static async Task AgregarAnexosAsync(
        VersionTareo version,
        ServicioReportes reportes,
        Domain.Catalogos.Periodo periodo,
        List<ServicioReportes.TrabajadorResuelto> trabajadores,
        List<long> ids,
        string razonSocial,
        string nombreMes,
        CancellationToken cancelacion)
    {
        var (descansos, vacaciones, licencias) = await reportes
            .ArmarAnexosAsync(periodo, trabajadores, ids, razonSocial, nombreMes, cancelacion)
            .ConfigureAwait(false);

        var porDocumento = trabajadores
            .GroupBy(t => t.Dni, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);

        long Trabajador(string dni) => porDocumento.TryGetValue(dni, out var id)
            ? id
            : throw new InvalidOperationException("Un anexo apunta a un trabajador que no está en el padrón de la versión.");

        var orden = 0;
        foreach (var d in descansos)
        {
            version.Anexos.Add(new VersionTareoAnexo
            {
                Tipo = TipoAnexoTareo.DescansoMedico,
                Orden = ++orden,
                TrabajadorId = Trabajador(d.Dni),
                Mes = d.Mes,
                Empresa = d.Empresa,
                FechaInicio = d.FechaInicio,
                FechaFin = d.FechaFin,
                DiasEnElMes = d.DiasEnElMes,
                Contingencia = Truncar(d.Contingencia, 60),
                CentroAtencion = Truncar(d.CentroAtencion, 60),
                Observacion = Truncar(d.Observacion, 500)
                // d.Diagnostico: dato de salud (Ley 29733). No se guarda.
            });
        }

        orden = 0;
        foreach (var v in vacaciones)
        {
            version.Anexos.Add(new VersionTareoAnexo
            {
                Tipo = TipoAnexoTareo.Vacaciones,
                Orden = ++orden,
                TrabajadorId = Trabajador(v.Dni),
                FechaInicio = v.FechaInicio,
                FechaFin = v.FechaTermino,
                Dias = v.Dias,
                DiasMesPeriodo = v.DiasMesPeriodo,
                DiasMesSiguiente = v.DiasMesSiguiente,
                FechaRetorno = v.FechaRetorno
            });
        }

        orden = 0;
        foreach (var l in licencias)
        {
            version.Anexos.Add(new VersionTareoAnexo
            {
                Tipo = TipoAnexoTareo.Licencia,
                Orden = ++orden,
                TrabajadorId = Trabajador(l.Dni),
                Mes = l.Mes,
                FechaInicio = l.FechaInicio,
                FechaFin = l.FechaFin,
                DiasEnElMes = l.DiasEnElMes,
                Contingencia = Truncar(l.Contingencia, 60),
                Observacion = Truncar(l.Observacion, 500)
                // l.Diagnostico / l.CentroAtencion: las licencias no los llevan.
            });
        }
    }
}
