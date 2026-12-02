using System.Security.Cryptography;
using System.Text;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Marcaciones;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Marcaciones;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Infrastructure.Marcaciones;

internal sealed class ServicioConfirmacionVinculacionBiometrica(
    MarcacionDbContext contexto,
    IServicioConciliacionBiometrica conciliador,
    IProveedorEvidenciaIdentidad evidencias,
    IContextoAutorizacionVinculacionBiometrica autorizacion,
    IProveedorAlcancePlantas alcance,
    IServicioMarcadores marcadores) : IServicioConfirmacionVinculacionBiometrica
{
    private static readonly TimeSpan VigenciaPropuesta = TimeSpan.FromMinutes(30);
    private const int VersionPoliticaIdentidad = 1;

    public async Task<PropuestaConfirmacionBiometricaDto> PrepararAsync(
        PrepararConfirmacionBiometricaRequest solicitud,
        CancellationToken cancelacion = default)
    {
        ArgumentNullException.ThrowIfNull(solicitud);
        ArgumentNullException.ThrowIfNull(solicitud.Lectura);
        ArgumentNullException.ThrowIfNull(solicitud.Evidencias);
        ValidarAutorizacion();
        if (solicitud.FechaInicio == default)
        {
            throw new ReglaNegocioException("Debe indicarse una fecha efectiva explícita.");
        }
        if (solicitud.FechaFin is { } fin && fin < solicitud.FechaInicio)
        {
            throw new ReglaNegocioException("La fecha final no puede ser anterior a la fecha inicial.");
        }
        if (solicitud.Lectura.Estado == EstadoArchivoUsuariosZkteco.Rechazado
            || solicitud.Lectura.Usuarios.Count == 0
            || solicitud.Lectura.FormatoDetectado != "user.u/table=1/fields=1..11"
            || solicitud.Lectura.HuellaContenidoSha256 is not { Length: 64 }
            || !solicitud.Lectura.HuellaContenidoSha256.All(Uri.IsHexDigit)
            || solicitud.Lectura.TamanoBytes <= 0
            || solicitud.Lectura.LeidoEnUtc == default
            || solicitud.Lectura.LeidoEnUtc > DateTime.UtcNow.AddMinutes(5))
        {
            throw new ReglaNegocioException("El respaldo user.u no tiene una lectura íntegra y trazable.");
        }

        var equipo = await ObtenerEquipoAutorizadoAsync(solicitud.EquipoId, cancelacion).ConfigureAwait(false);
        if (solicitud.Lectura.Equipo.EquipoId != equipo.Id
            || !string.Equals(
                solicitud.Lectura.Equipo.Codigo,
                equipo.Codigo,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ReglaNegocioException("La lectura no corresponde al equipo seleccionado.");
        }

        var ahora = DateTime.Now;
        var publico = Guid.NewGuid();
        var referencias = solicitud.Evidencias.GroupBy(e => e.IndiceRegistro)
            .ToDictionary(g => g.Key, g => g.ToArray());
        var lote = new ConciliacionBiometrica
        {
            IdentificadorPublico = publico,
            EquipoId = equipo.Id,
            PlantaId = equipo.PlantaId,
            Version = 1,
            HuellaEstado = string.Empty,
            HuellaRespaldo = solicitud.Lectura.HuellaContenidoSha256,
            TamanoRespaldo = solicitud.Lectura.TamanoBytes,
            FormatoRespaldo = solicitud.Lectura.FormatoDetectado,
            RespaldoLeidoEnUtc = solicitud.Lectura.LeidoEnUtc,
            VersionPoliticaIdentidad = VersionPoliticaIdentidad,
            ExpiraEn = ahora.Add(VigenciaPropuesta),
            Estado = EstadoConciliacionPersistida.Pendiente,
            CreadoPor = autorizacion.Usuario
        };

        foreach (var usuario in solicitud.Lectura.Usuarios.OrderBy(u => u.IndiceRegistro))
        {
            var referencia = referencias.GetValueOrDefault(usuario.IndiceRegistro);
            var decision = await PrepararDecisionAsync(
                    lote,
                    usuario,
                    referencia,
                    solicitud,
                    ahora,
                    cancelacion)
                .ConfigureAwait(false);
            lote.Decisiones.Add(decision);
        }

        lote.HuellaEstado = Hash(string.Join('|', lote.Decisiones.Select(d => d.HuellaEstado)));
        await using var transaccion = await contexto.Database.BeginTransactionAsync(cancelacion).ConfigureAwait(false);
        contexto.ConciliacionesBiometricas.Add(lote);
        await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);
        await transaccion.CommitAsync(cancelacion).ConfigureAwait(false);

        return await ProyectarAsync(lote, cancelacion).ConfigureAwait(false);
    }

    public async Task<PropuestaConfirmacionBiometricaDto> AsignarTrabajadorManualAsync(
        AsignarTrabajadorManualBiometricoRequest solicitud,
        CancellationToken cancelacion = default)
    {
        ArgumentNullException.ThrowIfNull(solicitud);
        ValidarAutorizacion();
        if (solicitud.ConciliacionId == Guid.Empty || solicitud.Version <= 0
            || solicitud.DecisionId <= 0 || solicitud.TrabajadorId <= 0)
        {
            throw new ReglaNegocioException("La selección manual es inválida.");
        }

        await contexto.Database.OpenConnectionAsync(cancelacion).ConfigureAwait(false);
        await using var transaccionSqlite = ((SqliteConnection)contexto.Database.GetDbConnection())
            .BeginTransaction(deferred: false);
        await contexto.Database.UseTransactionAsync(transaccionSqlite, cancelacion).ConfigureAwait(false);
        try
        {
            var lote = await contexto.ConciliacionesBiometricas
                .Include(c => c.Decisiones)
                .SingleOrDefaultAsync(c => c.IdentificadorPublico == solicitud.ConciliacionId, cancelacion)
                .ConfigureAwait(false)
                ?? throw new RecursoNoEncontradoException("la conciliación", solicitud.ConciliacionId);
            await GarantizarPlantaAutorizadaAsync(lote.PlantaId, cancelacion).ConfigureAwait(false);

            if (lote.Version != solicitud.Version)
            {
                throw new ReglaNegocioException("La versión de la conciliación está desactualizada.");
            }
            if (lote.ExpiraEn <= DateTime.Now)
            {
                throw new ReglaNegocioException("La propuesta expiró; ejecute una nueva conciliación.");
            }

            var decision = lote.Decisiones.SingleOrDefault(d => d.Id == solicitud.DecisionId)
                ?? throw new ReglaNegocioException("La decisión no pertenece al lote indicado.");
            if (decision.Resultado != ResultadoDecisionVinculacion.RevisionManual
                || !RequiereIdentificacionManual(decision))
            {
                throw new ReglaNegocioException("La decisión no admite identificación manual.");
            }
            if (string.IsNullOrWhiteSpace(decision.Pin) || decision.Pin.Length > 30
                || lote.Decisiones.Count(d => string.Equals(d.Pin, decision.Pin, StringComparison.Ordinal)) != 1)
            {
                throw new ReglaNegocioException("El PIN es inválido o está duplicado dentro del lote.");
            }
            if (decision.EquipoId != lote.EquipoId
                || !await contexto.EquiposMarcador.AsNoTracking().AnyAsync(e =>
                    e.Id == decision.EquipoId && e.PlantaId == lote.PlantaId && e.Activo, cancelacion)
                    .ConfigureAwait(false))
            {
                throw new ReglaNegocioException("El equipo de la decisión no es válido para el lote.");
            }

            var identidad = await contexto.Trabajadores.AsNoTracking()
                .Where(t => t.Id == solicitud.TrabajadorId)
                .Select(t => new { t.Id, t.TipoDocumentoId, t.NumeroDocumento })
                .SingleOrDefaultAsync(cancelacion)
                .ConfigureAwait(false)
                ?? throw new RecursoNoEncontradoException("el trabajador", solicitud.TrabajadorId);
            if (!await TrabajadorVigenteEnPlantaAsync(
                    identidad.Id, lote.PlantaId, decision.FechaInicio, decision.FechaFin, cancelacion)
                .ConfigureAwait(false))
            {
                throw new ReglaNegocioException(
                    "El trabajador no tiene vigencia laboral y de planta durante todo el intervalo.");
            }
            if (await ExisteSolapamientoAsync(
                    identidad.Id, decision.EquipoId, decision.Pin,
                    decision.FechaInicio, decision.FechaFin, cancelacion).ConfigureAwait(false))
            {
                throw new ReglaNegocioException(
                    "Existe una asignación incompatible o superpuesta. Si el código ya es de otro " +
                    "trabajador, use la reasignación de marcador desde la Ficha de Personal.");
            }
            if (lote.Decisiones.Any(d => d.Id != decision.Id
                    && d.Resultado == ResultadoDecisionVinculacion.Pendiente
                    && (d.TrabajadorId == identidad.Id
                        || (d.EquipoId == decision.EquipoId
                            && string.Equals(d.Pin, decision.Pin, StringComparison.Ordinal)))
                    && IntervalosSeSuperponen(
                        d.FechaInicio, d.FechaFin, decision.FechaInicio, decision.FechaFin)))
            {
                throw new ReglaNegocioException("Otra decisión pendiente del lote es incompatible con la selección.");
            }

            var ahora = DateTime.Now;
            decision.TrabajadorId = identidad.Id;
            decision.BaseConfirmacion = BaseConfirmacionVinculacion.SeleccionManual;
            decision.NaturalezaVigencia = NaturalezaVigenciaVinculacion.Declarada;
            decision.CategoriaEvidencia = BaseConfirmacionVinculacion.SeleccionManual.ToString();
            decision.ReferenciaEvidencia = $"MANUAL:{lote.IdentificadorPublico:N}:{decision.Id}";
            // SQLite conserva los ticks de DateTime, pero no Kind. La selección manual
            // registra hora de pared local, sin convertirla a otra zona.
            decision.EvidenciaVerificadaEn = DateTime.SpecifyKind(ahora, DateTimeKind.Unspecified);
            decision.EvidenciaExpiraEn = lote.ExpiraEn;
            decision.ModificadoPor = autorizacion.Usuario;
            decision.HuellaEvidencia = HuellaSeleccionManual(
                lote, decision, identidad.TipoDocumentoId, identidad.NumeroDocumento);
            decision.Resultado = ResultadoDecisionVinculacion.Pendiente;
            decision.MotivoResultado = null;
            decision.HuellaEstado = await CalcularHuellaEstadoAsync(decision, cancelacion).ConfigureAwait(false);
            decision.ClaveIdempotencia = Hash(
                $"MANUAL|{lote.IdentificadorPublico}|{decision.Id}|{identidad.Id}|{decision.EquipoId}|" +
                $"{decision.Pin}|{decision.FechaInicio:yyyyMMdd}|{decision.FechaFin:yyyyMMdd}");
            lote.Version++;
            lote.ModificadoPor = autorizacion.Usuario;
            lote.HuellaEstado = Hash(string.Join('|', lote.Decisiones
                .OrderBy(d => d.IndiceRegistro).Select(d => d.HuellaEstado)));

            await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);
            var propuesta = await ProyectarAsync(lote, cancelacion).ConfigureAwait(false);
            await transaccionSqlite.CommitAsync(cancelacion).ConfigureAwait(false);
            return propuesta;
        }
        finally
        {
            contexto.Database.UseTransaction(null);
            await contexto.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    public async Task<ResultadoConfirmacionBiometricaLote> ConfirmarLoteAsync(
        ConfirmarVinculacionesBiometricasRequest solicitud,
        CancellationToken cancelacion = default)
    {
        ArgumentNullException.ThrowIfNull(solicitud);
        ValidarAutorizacion();
        var cabecera = await contexto.ConciliacionesBiometricas.AsNoTracking()
            .SingleOrDefaultAsync(c => c.IdentificadorPublico == solicitud.ConciliacionId, cancelacion)
            .ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("la conciliación", solicitud.ConciliacionId);
        await GarantizarPlantaAutorizadaAsync(cabecera.PlantaId, cancelacion).ConfigureAwait(false);

        if (cabecera.Version != solicitud.Version)
        {
            throw new ReglaNegocioException("La versión de la conciliación está desactualizada.");
        }

        var ids = solicitud.Decisiones.Distinct().ToArray();
        var pertenecen = await contexto.DecisionesVinculacionBiometrica.AsNoTracking()
            .CountAsync(d => d.ConciliacionId == cabecera.Id && ids.Contains(d.Id), cancelacion)
            .ConfigureAwait(false);
        if (pertenecen != ids.Length)
        {
            throw new ReglaNegocioException("La solicitud contiene decisiones ajenas o inexistentes.");
        }

        var resultados = new List<ResultadoDecisionConfirmacionBiometrica>(ids.Length);
        foreach (var id in ids)
        {
            try
            {
                resultados.Add(await ConfirmarUnaAsync(cabecera.Id, id, cancelacion).ConfigureAwait(false));
            }
            catch (Exception excepcion) when (excepcion is DbUpdateException or SqliteException)
            {
                contexto.ChangeTracker.Clear();
                resultados.Add(await RegistrarFalloTecnicoAsync(cabecera.Id, id, cancelacion).ConfigureAwait(false));
            }
        }

        await ActualizarEstadoLoteAsync(cabecera.Id, cancelacion).ConfigureAwait(false);
        return new(solicitud.ConciliacionId, solicitud.Version, resultados);
    }

    private async Task<DecisionVinculacionBiometrica> PrepararDecisionAsync(
        ConciliacionBiometrica lote,
        UsuarioZktecoLeido usuario,
        ReferenciaEvidenciaRegistro[]? referencias,
        PrepararConfirmacionBiometricaRequest solicitud,
        DateTime ahora,
        CancellationToken cancelacion)
    {
        var referencia = referencias is { Length: 1 } ? referencias[0] : null;
        var evidencia = referencia is null
            ? null
            : await evidencias.VerificarAsync(referencia.Fuente, referencia.Referencia, cancelacion).ConfigureAwait(false);
        var referenciaPersistida = evidencia?.Referencia
            ?? $"HASH:{Hash(referencia?.Referencia ?? string.Empty)}";
        var decision = new DecisionVinculacionBiometrica
        {
            IndiceRegistro = usuario.IndiceRegistro,
            UidRegistro = usuario.Uid,
            EquipoId = solicitud.EquipoId,
            Pin = usuario.Pin,
            FechaInicio = solicitud.FechaInicio,
            FechaFin = solicitud.FechaFin,
            BaseConfirmacion = BaseConfirmacionVinculacion.Ninguna,
            NaturalezaVigencia = NaturalezaVigenciaVinculacion.NoInformada,
            CategoriaEvidencia = (referencia?.Fuente ?? FuenteEvidenciaDocumento.Ninguna).ToString(),
            ReferenciaEvidencia = referenciaPersistida,
            HuellaEvidencia = evidencia?.Huella ?? Hash(string.Empty),
            EvidenciaVerificadaEn = evidencia?.VerificadaEn ?? ahora,
            EvidenciaExpiraEn = evidencia?.ExpiraEn,
            Resultado = ResultadoDecisionVinculacion.EvidenciaInsuficiente,
            MotivoResultado = "No existe evidencia servidor válida y vigente.",
            HuellaEstado = Hash($"INVALIDA|{usuario.IndiceRegistro}|{usuario.Pin}"),
            ClaveIdempotencia = Hash($"{lote.IdentificadorPublico}|{usuario.IndiceRegistro}|{usuario.Pin}"),
            CreadoPor = autorizacion.Usuario
        };

        if (referencias is null or { Length: 0 })
        {
            return await PrepararDecisionOperativaAsync(
                    lote, decision, usuario, solicitud, ahora, cancelacion)
                .ConfigureAwait(false);
        }

        if (referencia is null)
        {
            decision.MotivoResultado = "Existen varias referencias de evidencia para el mismo registro.";
            return decision;
        }

        if (!EvidenciaValida(evidencia, referencia, solicitud.FechaInicio, solicitud.FechaFin, ahora))
        {
            return decision;
        }

        decision.TrabajadorId = evidencia!.TrabajadorId;
        decision.DocumentoOperativo = evidencia.NumeroDocumento;
        decision.BaseConfirmacion = BaseConfirmacionVinculacion.EvidenciaDocumental;
        decision.NaturalezaVigencia = solicitud.FechaInicio < DateOnly.FromDateTime(ahora)
            ? NaturalezaVigenciaVinculacion.Acreditada
            : NaturalezaVigenciaVinculacion.Declarada;
        decision.CategoriaEvidencia = evidencia.Fuente.ToString();
        decision.ReferenciaEvidencia = evidencia.Referencia;
        decision.HuellaEvidencia = evidencia.Huella;
        decision.EvidenciaVerificadaEn = evidencia.VerificadaEn;
        decision.EvidenciaExpiraEn = evidencia.ExpiraEn;

        var lectura = solicitud.Lectura with { Usuarios = [usuario] };
        var simulacion = await conciliador.ConciliarAsync(
                new SolicitudConciliacionBiometrica(
                    solicitud.EquipoId,
                    lectura,
                    solicitud.FechaInicio,
                    decision.NaturalezaVigencia == NaturalezaVigenciaVinculacion.Acreditada
                        ? NaturalezaVigenciaBiometrica.Acreditada
                        : NaturalezaVigenciaBiometrica.Declarada,
                    [new EvidenciaDocumentoConciliacion(
                        usuario.IndiceRegistro,
                        evidencia.NumeroDocumento,
                        evidencia.TipoDocumentoId,
                        evidencia.Fuente)]),
                cancelacion)
            .ConfigureAwait(false);
        var resultado = simulacion.Registros.Single();
        decision.Diagnosticos = string.Join(',', resultado.Diagnosticos);
        if (resultado.TrabajadorId != evidencia.TrabajadorId)
        {
            decision.Resultado = ResultadoDecisionVinculacion.Rechazada;
            decision.MotivoResultado = "La evidencia no corresponde a un trabajador único de la unidad.";
        }
        else if (resultado.Estado == EstadoConciliacionBiometrica.YaVinculadoCorrectamente)
        {
            decision.Resultado = ResultadoDecisionVinculacion.YaVinculada;
            decision.MotivoResultado = "La vinculación ya existe en la fecha solicitada.";
        }
        else if (resultado.Estado != EstadoConciliacionBiometrica.CoincidenciaVerificable)
        {
            decision.Resultado = ResultadoDecisionVinculacion.ConflictoVigencia;
            decision.MotivoResultado = $"La conciliación no es confirmable: {resultado.Estado}.";
        }
        else if (await ExisteSolapamientoAsync(
                     evidencia.TrabajadorId,
                     solicitud.EquipoId,
                     usuario.Pin,
                     solicitud.FechaInicio,
                     solicitud.FechaFin,
                     cancelacion).ConfigureAwait(false))
        {
            decision.Resultado = ResultadoDecisionVinculacion.ConflictoVigencia;
            decision.MotivoResultado = "Existe una asignación superpuesta en el intervalo solicitado. " +
                "Si el código ya es de otro trabajador, use la reasignación de marcador desde la Ficha de Personal.";
        }
        else
        {
            decision.Resultado = ResultadoDecisionVinculacion.Pendiente;
            decision.MotivoResultado = null;
        }

        decision.HuellaEstado = await CalcularHuellaEstadoAsync(decision, cancelacion).ConfigureAwait(false);
        decision.ClaveIdempotencia = Hash(
            $"{lote.IdentificadorPublico}|{usuario.IndiceRegistro}|{evidencia.TrabajadorId}|" +
            $"{solicitud.EquipoId}|{usuario.Pin}|{solicitud.FechaInicio:yyyyMMdd}|{solicitud.FechaFin:yyyyMMdd}");
        return decision;
    }

    private async Task<DecisionVinculacionBiometrica> PrepararDecisionOperativaAsync(
        ConciliacionBiometrica lote,
        DecisionVinculacionBiometrica decision,
        UsuarioZktecoLeido usuario,
        PrepararConfirmacionBiometricaRequest solicitud,
        DateTime ahora,
        CancellationToken cancelacion)
    {
        decision.BaseConfirmacion = BaseConfirmacionVinculacion.ReglaOperativaUserU;
        decision.NaturalezaVigencia = NaturalezaVigenciaVinculacion.Declarada;
        decision.CategoriaEvidencia = BaseConfirmacionVinculacion.ReglaOperativaUserU.ToString();
        decision.ReferenciaEvidencia = $"USERU:{lote.IdentificadorPublico:N}:{usuario.IndiceRegistro}";
        decision.EvidenciaVerificadaEn = ahora;
        decision.EvidenciaExpiraEn = lote.ExpiraEn;

        var lectura = solicitud.Lectura with { Usuarios = [usuario] };
        var simulacion = await conciliador.ConciliarAsync(
                new SolicitudConciliacionBiometrica(
                    solicitud.EquipoId,
                    lectura,
                    solicitud.FechaInicio,
                    NaturalezaVigenciaBiometrica.Declarada,
                    []),
                cancelacion)
            .ConfigureAwait(false);
        var resultado = simulacion.Registros.Single();
        decision.TrabajadorId = resultado.TrabajadorId;
        decision.DocumentoOperativo = resultado.DocumentoCandidato;
        decision.Diagnosticos = string.Join(',', resultado.Diagnosticos);

        long? tipoDocumentoTrabajador = null;
        if (resultado.TrabajadorId is { } trabajadorId)
        {
            var identidad = await contexto.Trabajadores.AsNoTracking()
                .Where(t => t.Id == trabajadorId)
                .Select(t => new { t.TipoDocumentoId, t.NumeroDocumento })
                .SingleAsync(cancelacion)
                .ConfigureAwait(false);
            tipoDocumentoTrabajador = identidad.TipoDocumentoId;
            decision.HuellaEvidencia = HuellaOperativa(
                lote, decision, usuario, identidad.NumeroDocumento, identidad.TipoDocumentoId);
        }

        var ampliacion = resultado.TrabajadorId is { } trabajadorParaAmpliar
            ? await EvaluarAmpliacionHistoricaAsync(
                    trabajadorParaAmpliar,
                    solicitud.EquipoId,
                    usuario.Pin,
                    solicitud.FechaInicio,
                    solicitud.FechaFin,
                    lote.PlantaId,
                    cancelacion)
                .ConfigureAwait(false)
            : null;
        if (ampliacion is not null)
        {
            decision.FechaFin = ampliacion.FechaFin;
            var diagnostico = ampliacion.YaExiste
                ? DiagnosticoConciliacionBiometrica.AmpliacionHistoricaYaExistente
                : ampliacion.EsValida
                    ? DiagnosticoConciliacionBiometrica.AmpliacionHistoricaPropuesta
                    : DiagnosticoConciliacionBiometrica.AmpliacionHistoricaNoConsecutiva;
            decision.Diagnosticos = AgregarDiagnostico(decision.Diagnosticos, diagnostico.ToString());
            decision.HuellaEvidencia = HuellaOperativa(
                lote,
                decision,
                usuario,
                decision.DocumentoOperativo!,
                tipoDocumentoTrabajador!.Value);
        }

        var marcacionesPendientes = 0;
        if (resultado.TrabajadorId is null
            && resultado.Estado == EstadoConciliacionBiometrica.TrabajadorNoEncontrado
            && decision.DocumentoOperativo is { Length: 8 } documentoPendiente
            && documentoPendiente.All(char.IsAsciiDigit))
        {
            marcacionesPendientes = await ContarPmvNoResueltoAsync(
                    solicitud.EquipoId,
                    usuario.Pin,
                    solicitud.FechaInicio,
                    solicitud.FechaFin,
                    cancelacion)
                .ConfigureAwait(false);
            if (marcacionesPendientes > 0)
            {
                decision.Diagnosticos = AgregarDiagnostico(
                    decision.Diagnosticos,
                    DiagnosticoConciliacionBiometrica.MarcacionesProvisionalesSinTrabajadorCoincidentes.ToString());
                decision.HuellaEvidencia = HuellaOperativaPendiente(lote, decision, usuario, documentoPendiente);
            }
        }

        if (ampliacion is { YaExiste: true })
        {
            decision.Resultado = ResultadoDecisionVinculacion.YaAmpliadaHistoricamente;
            decision.MotivoResultado = "La ampliación histórica solicitada ya existe.";
        }
        else if (ampliacion is { EsValida: true })
        {
            decision.Resultado = ResultadoDecisionVinculacion.Pendiente;
            decision.MotivoResultado = null;
        }
        else if (ampliacion is not null)
        {
            decision.Resultado = ampliacion.EsConflicto
                ? ResultadoDecisionVinculacion.ConflictoVigencia
                : ResultadoDecisionVinculacion.RevisionManual;
            decision.MotivoResultado = ampliacion.Motivo;
        }
        else if (resultado.Estado == EstadoConciliacionBiometrica.YaVinculadoCorrectamente)
        {
            decision.Resultado = ResultadoDecisionVinculacion.YaVinculada;
            decision.MotivoResultado = "La vinculación ya existe en la fecha solicitada.";
        }
        else if (marcacionesPendientes > 0
                 && !await ExisteIdentificacionPendienteConflictivaAsync(
                     solicitud.EquipoId,
                     usuario.Pin,
                     decision.DocumentoOperativo!,
                     solicitud.FechaInicio,
                     solicitud.FechaFin,
                     cancelacion).ConfigureAwait(false))
        {
            decision.Resultado = ResultadoDecisionVinculacion.Pendiente;
            decision.MotivoResultado = null;
        }
        else if (resultado.Estado != EstadoConciliacionBiometrica.CoincidenciaOperativaUserUConfirmable)
        {
            decision.Resultado = EsConflicto(resultado.Estado)
                ? ResultadoDecisionVinculacion.ConflictoVigencia
                : ResultadoDecisionVinculacion.RevisionManual;
            decision.MotivoResultado = $"La coincidencia operativa requiere revisión: {resultado.Estado}.";
        }
        else if (!await TrabajadorVigenteEnPlantaAsync(
                     resultado.TrabajadorId!.Value,
                     lote.PlantaId,
                     solicitud.FechaInicio,
                     solicitud.FechaFin,
                     cancelacion).ConfigureAwait(false))
        {
            decision.Resultado = ResultadoDecisionVinculacion.RevisionManual;
            decision.MotivoResultado =
                "La vigencia laboral o de planta no cubre íntegramente el intervalo declarado.";
        }
        else if (await ExisteSolapamientoAsync(
                     resultado.TrabajadorId!.Value,
                     solicitud.EquipoId,
                     usuario.Pin,
                     solicitud.FechaInicio,
                     solicitud.FechaFin,
                     cancelacion).ConfigureAwait(false))
        {
            decision.Resultado = ResultadoDecisionVinculacion.ConflictoVigencia;
            decision.MotivoResultado = "Existe una asignación superpuesta en el intervalo solicitado. " +
                "Si el código ya es de otro trabajador, use la reasignación de marcador desde la Ficha de Personal.";
        }
        else
        {
            decision.Resultado = ResultadoDecisionVinculacion.Pendiente;
            decision.MotivoResultado = null;
        }

        decision.HuellaEstado = await CalcularHuellaEstadoAsync(decision, cancelacion).ConfigureAwait(false);
        decision.ClaveIdempotencia = Hash(
            $"{lote.IdentificadorPublico}|{usuario.IndiceRegistro}|{decision.TrabajadorId}|{decision.DocumentoOperativo}|" +
            $"{solicitud.EquipoId}|{usuario.Pin}|{decision.FechaInicio:yyyyMMdd}|{decision.FechaFin:yyyyMMdd}");
        return decision;
    }

    private async Task<ResultadoDecisionConfirmacionBiometrica> ConfirmarUnaAsync(
        long conciliacionId,
        long decisionId,
        CancellationToken cancelacion)
    {
        await contexto.Database.OpenConnectionAsync(cancelacion).ConfigureAwait(false);
        await using var transaccionSqlite = ((SqliteConnection)contexto.Database.GetDbConnection())
            .BeginTransaction(deferred: false);
        await contexto.Database.UseTransactionAsync(transaccionSqlite, cancelacion).ConfigureAwait(false);
        try
        {
            var decision = await contexto.DecisionesVinculacionBiometrica
                .Include(d => d.Conciliacion)
                .SingleAsync(d => d.Id == decisionId && d.ConciliacionId == conciliacionId, cancelacion)
                .ConfigureAwait(false);
            if (decision.Resultado != ResultadoDecisionVinculacion.Pendiente)
            {
                await transaccionSqlite.CommitAsync(cancelacion).ConfigureAwait(false);
                return Resultado(decision);
            }

            if (decision.Conciliacion!.ExpiraEn <= DateTime.Now)
            {
                decision.Resultado = ResultadoDecisionVinculacion.PropuestaDesactualizada;
                decision.MotivoResultado = "La propuesta expiró; ejecute una nueva conciliación.";
                await GuardarResultadoAsync(decision, cancelacion).ConfigureAwait(false);
                await transaccionSqlite.CommitAsync(cancelacion).ConfigureAwait(false);
                return Resultado(decision);
            }

            if (decision.TrabajadorId is null)
            {
                var resultadoPendiente = await ConfirmarIdentificacionPendienteAsync(decision, cancelacion)
                    .ConfigureAwait(false);
                await transaccionSqlite.CommitAsync(cancelacion).ConfigureAwait(false);
                return resultadoPendiente;
            }

            var esAmpliacionHistorica = EsAmpliacionHistorica(decision);
            var evidenciaCoincide = decision.BaseConfirmacion switch
            {
                BaseConfirmacionVinculacion.ReglaOperativaUserU => esAmpliacionHistorica
                    ? await EvidenciaOperativaAmpliacionCoincideAsync(decision, cancelacion).ConfigureAwait(false)
                    : await EvidenciaOperativaCoincideAsync(decision, cancelacion).ConfigureAwait(false),
                BaseConfirmacionVinculacion.SeleccionManual =>
                    await SeleccionManualCoincideAsync(decision, cancelacion).ConfigureAwait(false),
                _ => await EvidenciaDocumentalCoincideAsync(decision, cancelacion).ConfigureAwait(false)
            };
            if (!evidenciaCoincide)
            {
                decision.Resultado = ResultadoDecisionVinculacion.EvidenciaInsuficiente;
                decision.MotivoResultado = "La base de confirmación fue retirada, venció o cambió.";
                await GuardarResultadoAsync(decision, cancelacion).ConfigureAwait(false);
                await transaccionSqlite.CommitAsync(cancelacion).ConfigureAwait(false);
                return Resultado(decision);
            }

            if (esAmpliacionHistorica)
            {
                var ampliacionActual = await EvaluarAmpliacionHistoricaAsync(
                        decision.TrabajadorId!.Value,
                        decision.EquipoId,
                        decision.Pin,
                        decision.FechaInicio,
                        decision.FechaFin,
                        decision.Conciliacion.PlantaId,
                        cancelacion)
                    .ConfigureAwait(false);
                if (ampliacionActual is { YaExiste: true })
                {
                    decision.Resultado = ResultadoDecisionVinculacion.YaAmpliadaHistoricamente;
                    decision.MotivoResultado = "La ampliación histórica ya fue aplicada.";
                    await GuardarResultadoAsync(decision, cancelacion).ConfigureAwait(false);
                    await transaccionSqlite.CommitAsync(cancelacion).ConfigureAwait(false);
                    return Resultado(decision);
                }
                if (ampliacionActual is not { EsValida: true }
                    || ampliacionActual.FechaFin != decision.FechaFin)
                {
                    decision.Resultado = ampliacionActual?.EsConflicto == true
                        ? ResultadoDecisionVinculacion.ConflictoVigencia
                        : ResultadoDecisionVinculacion.PropuestaDesactualizada;
                    decision.MotivoResultado = ampliacionActual?.Motivo
                        ?? "La asignación consecutiva cambió desde la previsualización.";
                    await GuardarResultadoAsync(decision, cancelacion).ConfigureAwait(false);
                    await transaccionSqlite.CommitAsync(cancelacion).ConfigureAwait(false);
                    return Resultado(decision);
                }
            }

            var huellaActual = await CalcularHuellaEstadoAsync(decision, cancelacion).ConfigureAwait(false);
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(huellaActual),
                    Encoding.ASCII.GetBytes(decision.HuellaEstado)))
            {
                decision.Resultado = ResultadoDecisionVinculacion.PropuestaDesactualizada;
                decision.MotivoResultado = "Las asignaciones cambiaron desde la conciliación.";
                await GuardarResultadoAsync(decision, cancelacion).ConfigureAwait(false);
                await transaccionSqlite.CommitAsync(cancelacion).ConfigureAwait(false);
                return Resultado(decision);
            }

            if (await ExisteSolapamientoAsync(
                    decision.TrabajadorId!.Value,
                    decision.EquipoId,
                    decision.Pin,
                    decision.FechaInicio,
                    decision.FechaFin,
                    cancelacion).ConfigureAwait(false))
            {
                decision.Resultado = ResultadoDecisionVinculacion.ConflictoVigencia;
                decision.MotivoResultado = "Existe una asignación superpuesta. Si el código ya es de " +
                    "otro trabajador, use la reasignación de marcador desde la Ficha de Personal.";
                await GuardarResultadoAsync(decision, cancelacion).ConfigureAwait(false);
                await transaccionSqlite.CommitAsync(cancelacion).ConfigureAwait(false);
                return Resultado(decision);
            }

            var asignacion = new AsignacionMarcador
            {
                TrabajadorId = decision.TrabajadorId.Value,
                EquipoId = decision.EquipoId,
                IdMarcador = decision.Pin,
                FechaInicio = decision.FechaInicio,
                FechaFin = decision.FechaFin,
                CreadoPor = autorizacion.Usuario
            };
            contexto.AsignacionesMarcador.Add(asignacion);
            decision.Resultado = esAmpliacionHistorica
                ? ResultadoDecisionVinculacion.AmpliacionHistoricaCreada
                : ResultadoDecisionVinculacion.Creada;
            decision.MotivoResultado = null;
            decision.ConfirmadaPor = autorizacion.Usuario;
            decision.ConfirmadaEn = DateTime.Now;

            // Mismo patrón que la ficha de Personal (RegistrarMarcadorSiFalta): se registra
            // al final, cuando todo lo demás ya pasó, para no dejar un código huérfano en el
            // catálogo si la decisión terminaba rechazándose.
            await marcadores
                .AsegurarRegistradoAsync(
                    decision.EquipoId,
                    decision.Pin,
                    "Registrado desde la vinculación biométrica",
                    autorizacion.Usuario,
                    cancelacion)
                .ConfigureAwait(false);

            await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);
            decision.AsignacionMarcadorId = asignacion.Id;
            await ConciliarIdentificacionesPendientesAsync(decision, asignacion, cancelacion).ConfigureAwait(false);
            await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);
            await transaccionSqlite.CommitAsync(cancelacion).ConfigureAwait(false);
            return Resultado(decision);
        }
        finally
        {
            contexto.Database.UseTransaction(null);
            await contexto.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    private async Task<ResultadoDecisionConfirmacionBiometrica> ConfirmarIdentificacionPendienteAsync(
        DecisionVinculacionBiometrica decision,
        CancellationToken cancelacion)
    {
        if (decision.BaseConfirmacion != BaseConfirmacionVinculacion.ReglaOperativaUserU
            || decision.DocumentoOperativo is not { Length: 8 } documento
            || !documento.All(char.IsAsciiDigit)
            || decision.Conciliacion is null
            || decision.Conciliacion.VersionPoliticaIdentidad != VersionPoliticaIdentidad
            || await ContarPmvNoResueltoAsync(
                decision.EquipoId, decision.Pin, decision.FechaInicio, decision.FechaFin, cancelacion)
                .ConfigureAwait(false) == 0)
        {
            decision.Resultado = ResultadoDecisionVinculacion.PropuestaDesactualizada;
            decision.MotivoResultado = "Ya no existen marcaciones provisionales sin resolver para el equipo y PIN.";
            await GuardarResultadoAsync(decision, cancelacion).ConfigureAwait(false);
            return Resultado(decision);
        }

        var huellaEsperada = HuellaOperativaPendiente(
            decision.Conciliacion,
            decision,
            new UsuarioZktecoLeido(
                decision.IndiceRegistro, decision.UidRegistro, decision.Pin, documento,
                false, false, EstadoRegistroUsuarioZkteco.LeidoConAdvertencias,
                EstadoCandidatoIdentidadZkteco.NoVerificado, []),
            documento);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(huellaEsperada),
                Encoding.ASCII.GetBytes(decision.HuellaEvidencia)))
        {
            decision.Resultado = ResultadoDecisionVinculacion.EvidenciaInsuficiente;
            decision.MotivoResultado = "La identificación operativa cambió desde la previsualización.";
            await GuardarResultadoAsync(decision, cancelacion).ConfigureAwait(false);
            return Resultado(decision);
        }

        var existentes = await contexto.IdentificacionesOperativasBiometricas
            .Where(x => x.EquipoId == decision.EquipoId
                && x.Pin == decision.Pin
                && x.Estado == EstadoIdentificacionOperativaBiometrica.Pendiente
                && (decision.FechaFin == null || x.FechaInicio <= decision.FechaFin)
                && (x.FechaFin == null || x.FechaFin >= decision.FechaInicio))
            .ToListAsync(cancelacion).ConfigureAwait(false);
        if (existentes.Any(x => !string.Equals(x.NumeroDocumento, documento, StringComparison.Ordinal)))
        {
            decision.Resultado = ResultadoDecisionVinculacion.ConflictoVigencia;
            decision.MotivoResultado = "Existe otro DNI operativo pendiente para el mismo equipo, PIN y vigencia.";
            await GuardarResultadoAsync(decision, cancelacion).ConfigureAwait(false);
            return Resultado(decision);
        }

        var identificacionIdentica = existentes.Any(x =>
            string.Equals(x.NumeroDocumento, documento, StringComparison.Ordinal)
            && x.FechaInicio == decision.FechaInicio
            && x.FechaFin == decision.FechaFin);
        if (!identificacionIdentica)
        {
            contexto.IdentificacionesOperativasBiometricas.Add(new IdentificacionOperativaBiometrica
            {
                EquipoId = decision.EquipoId,
                Pin = decision.Pin,
                NumeroDocumento = documento,
                FechaInicio = decision.FechaInicio,
                FechaFin = decision.FechaFin,
                HuellaRespaldo = decision.Conciliacion.HuellaRespaldo,
                DecisionOrigenId = decision.Id,
                Estado = EstadoIdentificacionOperativaBiometrica.Pendiente,
                CreadoPor = autorizacion.Usuario
            });
        }

        decision.Resultado = ResultadoDecisionVinculacion.IdentificacionPendienteCreada;
        decision.MotivoResultado = !identificacionIdentica
            ? "DNI operativo pendiente guardado; no se creó ningún trabajador ni asignación."
            : "La identificación operativa pendiente ya existía; no se duplicó.";
        await GuardarResultadoAsync(decision, cancelacion).ConfigureAwait(false);
        return Resultado(decision);
    }

    private async Task<string> CalcularHuellaEstadoAsync(
        DecisionVinculacionBiometrica decision,
        CancellationToken cancelacion)
    {
        var asignaciones = await contexto.AsignacionesMarcador.AsNoTracking()
            .Where(a => (decision.TrabajadorId != null && a.TrabajadorId == decision.TrabajadorId)
                || (a.EquipoId == decision.EquipoId && a.IdMarcador == decision.Pin))
            .OrderBy(a => a.TrabajadorId).ThenBy(a => a.EquipoId).ThenBy(a => a.IdMarcador).ThenBy(a => a.FechaInicio)
            .Select(a => new { a.Id, a.TrabajadorId, a.EquipoId, a.IdMarcador, a.FechaInicio, a.FechaFin })
            .ToArrayAsync(cancelacion)
            .ConfigureAwait(false);
        var estado = asignaciones.Select(a =>
            $"{a.Id}:{a.TrabajadorId}:{a.EquipoId}:{a.IdMarcador}:{a.FechaInicio}:{a.FechaFin}");
        return Hash(
            $"{decision.TrabajadorId}|{decision.EquipoId}|{decision.Pin}|{decision.FechaInicio}|" +
            $"{decision.FechaFin}|{decision.HuellaEvidencia}|{string.Join(';', estado)}");
    }

    private async Task<bool> ExisteSolapamientoAsync(
        long trabajadorId,
        long equipoId,
        string pin,
        DateOnly inicio,
        DateOnly? fin,
        CancellationToken cancelacion) =>
        await contexto.AsignacionesMarcador.AsNoTracking().AnyAsync(a =>
            (a.TrabajadorId == trabajadorId || (a.EquipoId == equipoId && a.IdMarcador == pin))
            && (fin == null || a.FechaInicio <= fin)
            && (a.FechaFin == null || a.FechaFin >= inicio), cancelacion).ConfigureAwait(false);

    private async Task<EvaluacionAmpliacionHistorica?> EvaluarAmpliacionHistoricaAsync(
        long trabajadorId,
        long equipoId,
        string pin,
        DateOnly fechaSolicitada,
        DateOnly? fechaFinSolicitada,
        long plantaId,
        CancellationToken cancelacion)
    {
        var exactas = await contexto.AsignacionesMarcador.AsNoTracking()
            .Where(a => a.TrabajadorId == trabajadorId
                && a.EquipoId == equipoId
                && a.IdMarcador == pin)
            .OrderBy(a => a.FechaInicio)
            .Select(a => new { a.Id, a.FechaInicio, a.FechaFin })
            .ToListAsync(cancelacion).ConfigureAwait(false);
        var existente = exactas.FirstOrDefault(a =>
            a.FechaInicio <= fechaSolicitada
            && (a.FechaFin == null || a.FechaFin >= fechaSolicitada));
        if (existente is not null)
        {
            return new(existente.FechaFin ?? fechaFinSolicitada, true, true, false, null);
        }

        var siguiente = exactas.FirstOrDefault(a => a.FechaInicio > fechaSolicitada);
        if (siguiente is null)
        {
            return null;
        }

        var finDerivado = siguiente.FechaInicio.AddDays(-1);
        if (fechaFinSolicitada is { } finExplicito && finExplicito != finDerivado)
        {
            return new(finDerivado, false, false, false,
                $"El tramo debe terminar el {finDerivado:dd/MM/yyyy} para ser consecutivo.");
        }
        if (!await TrabajadorVigenteEnPlantaAsync(
                trabajadorId, plantaId, fechaSolicitada, finDerivado, cancelacion).ConfigureAwait(false))
        {
            return new(finDerivado, false, false, false,
                "La vigencia laboral o de planta no cubre todo el tramo histórico solicitado.");
        }

        var conflicto = await contexto.AsignacionesMarcador.AsNoTracking().AnyAsync(a =>
            a.Id != siguiente.Id
            && (a.TrabajadorId == trabajadorId || (a.EquipoId == equipoId && a.IdMarcador == pin))
            && a.FechaInicio <= finDerivado
            && (a.FechaFin == null || a.FechaFin >= fechaSolicitada), cancelacion).ConfigureAwait(false);
        return conflicto
            ? new(finDerivado, false, false, true,
                "Otra asignación del trabajador o del equipo y PIN ocupa parte del tramo histórico.")
            : new(finDerivado, false, true, false, null);
    }

    private async Task<int> ContarPmvNoResueltoAsync(
        long equipoId,
        string pin,
        DateOnly inicio,
        DateOnly? fin,
        CancellationToken cancelacion)
    {
        var desde = inicio.ToDateTime(TimeOnly.MinValue);
        var hasta = fin?.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var marcas = await contexto.MarcacionesProvisionales.AsNoTracking()
            .Where(m => m.EquipoId == equipoId
                && m.IdMarcador == pin
                && m.FechaHora >= desde
                && (hasta == null || m.FechaHora < hasta))
            .Select(m => m.FechaHora)
            .ToListAsync(cancelacion).ConfigureAwait(false);
        if (marcas.Count == 0)
        {
            return 0;
        }

        var ultimoDia = DateOnly.FromDateTime(marcas.Max());
        var asignaciones = await contexto.AsignacionesMarcador.AsNoTracking()
            .Where(a => a.EquipoId == equipoId
                && a.IdMarcador == pin
                && a.FechaInicio <= ultimoDia
                && (a.FechaFin == null || a.FechaFin >= inicio))
            .Select(a => new { a.FechaInicio, a.FechaFin })
            .ToListAsync(cancelacion).ConfigureAwait(false);
        return marcas.Count(m =>
        {
            var dia = DateOnly.FromDateTime(m);
            return !asignaciones.Any(a => a.FechaInicio <= dia && (a.FechaFin == null || a.FechaFin >= dia));
        });
    }

    private async Task<bool> ExisteIdentificacionPendienteConflictivaAsync(
        long equipoId,
        string pin,
        string documento,
        DateOnly inicio,
        DateOnly? fin,
        CancellationToken cancelacion)
    {
        var documentos = await contexto.IdentificacionesOperativasBiometricas.AsNoTracking()
            .Where(x => x.EquipoId == equipoId
                && x.Pin == pin
                && x.Estado == EstadoIdentificacionOperativaBiometrica.Pendiente
                && (fin == null || x.FechaInicio <= fin)
                && (x.FechaFin == null || x.FechaFin >= inicio))
            .Select(x => x.NumeroDocumento)
            .ToListAsync(cancelacion).ConfigureAwait(false);
        return documentos.Any(x => !string.Equals(x, documento, StringComparison.Ordinal));
    }

    private async Task ConciliarIdentificacionesPendientesAsync(
        DecisionVinculacionBiometrica decision,
        AsignacionMarcador asignacion,
        CancellationToken cancelacion)
    {
        if (decision.DocumentoOperativo is null)
        {
            return;
        }

        var pendientes = await contexto.IdentificacionesOperativasBiometricas
            .Where(x => x.EquipoId == decision.EquipoId
                && x.Pin == decision.Pin
                && x.NumeroDocumento == decision.DocumentoOperativo
                && x.Estado == EstadoIdentificacionOperativaBiometrica.Pendiente
                && (decision.FechaFin == null || x.FechaInicio <= decision.FechaFin)
                && (x.FechaFin == null || x.FechaFin >= decision.FechaInicio))
            .ToListAsync(cancelacion).ConfigureAwait(false);
        foreach (var pendiente in pendientes)
        {
            pendiente.Estado = EstadoIdentificacionOperativaBiometrica.Conciliada;
            pendiente.TrabajadorId = decision.TrabajadorId;
            pendiente.AsignacionMarcador = asignacion;
            pendiente.ConciliadaEn = DateTime.Now;
        }
    }

    private static string AgregarDiagnostico(string diagnosticos, string nuevo) =>
        string.IsNullOrEmpty(diagnosticos) ? nuevo : $"{diagnosticos},{nuevo}";

    private static bool EsAmpliacionHistorica(DecisionVinculacionBiometrica decision) =>
        decision.Diagnosticos.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Contains(
                DiagnosticoConciliacionBiometrica.AmpliacionHistoricaPropuesta.ToString(),
                StringComparer.Ordinal);

    private static bool EvidenciaValida(
        EvidenciaIdentidadVerificada? evidencia,
        ReferenciaEvidenciaRegistro? referencia,
        DateOnly inicio,
        DateOnly? fin,
        DateTime ahora)
    {
        if (evidencia is null || referencia is null
            || evidencia.Fuente != referencia.Fuente
            || !string.Equals(evidencia.Referencia, referencia.Referencia, StringComparison.Ordinal)
            || evidencia.ExpiraEn is { } vence && vence <= ahora)
        {
            return false;
        }

        if (inicio >= DateOnly.FromDateTime(ahora))
        {
            return true;
        }

        return evidencia.AcreditaHistoriaDesde is { } desde
            && desde <= inicio
            && evidencia.AcreditaHistoriaHasta is { } hasta
            && hasta >= (fin ?? inicio);
    }

    private static bool EvidenciaCoincide(
        DecisionVinculacionBiometrica decision,
        EvidenciaIdentidadVerificada? evidencia) =>
        evidencia is not null
        && evidencia.TrabajadorId == decision.TrabajadorId
        && string.Equals(evidencia.Huella, decision.HuellaEvidencia, StringComparison.Ordinal)
        && EvidenciaValida(
            evidencia,
            new ReferenciaEvidenciaRegistro(
                decision.IndiceRegistro,
                evidencia.Fuente,
                decision.ReferenciaEvidencia),
            decision.FechaInicio,
            decision.FechaFin,
            DateTime.Now);

    private async Task<bool> EvidenciaDocumentalCoincideAsync(
        DecisionVinculacionBiometrica decision,
        CancellationToken cancelacion)
    {
        if (decision.BaseConfirmacion != BaseConfirmacionVinculacion.EvidenciaDocumental
            || !Enum.TryParse<FuenteEvidenciaDocumento>(decision.CategoriaEvidencia, out var fuente))
        {
            return false;
        }

        var evidencia = await evidencias.VerificarAsync(
                fuente, decision.ReferenciaEvidencia, cancelacion)
            .ConfigureAwait(false);
        return EvidenciaCoincide(decision, evidencia);
    }

    private async Task<bool> EvidenciaOperativaCoincideAsync(
        DecisionVinculacionBiometrica decision,
        CancellationToken cancelacion)
    {
        if (decision.BaseConfirmacion != BaseConfirmacionVinculacion.ReglaOperativaUserU
            || decision.NaturalezaVigencia != NaturalezaVigenciaVinculacion.Declarada
            || !string.Equals(
                decision.CategoriaEvidencia,
                BaseConfirmacionVinculacion.ReglaOperativaUserU.ToString(),
                StringComparison.Ordinal)
            || !decision.ReferenciaEvidencia.StartsWith("USERU:", StringComparison.Ordinal)
            || decision.TrabajadorId is not { } trabajadorId
            || decision.Conciliacion is null
            || decision.Conciliacion.VersionPoliticaIdentidad != VersionPoliticaIdentidad)
        {
            return false;
        }

        var identidad = await contexto.Trabajadores.AsNoTracking()
            .Where(t => t.Id == trabajadorId)
            .Join(
                contexto.TiposDocumento.AsNoTracking(),
                t => t.TipoDocumentoId,
                tipo => tipo.Id,
                (t, tipo) => new { t.TipoDocumentoId, t.NumeroDocumento, TipoCodigo = tipo.Codigo })
            .SingleOrDefaultAsync(cancelacion)
            .ConfigureAwait(false);
        if (identidad is null
            || !string.Equals(identidad.TipoCodigo, "DNI", StringComparison.Ordinal)
            || identidad.NumeroDocumento.Length != 8
            || !identidad.NumeroDocumento.All(char.IsAsciiDigit)
            || !await TrabajadorVigenteEnPlantaAsync(
                trabajadorId,
                decision.Conciliacion.PlantaId,
                decision.FechaInicio,
                decision.FechaFin,
                cancelacion).ConfigureAwait(false))
        {
            return false;
        }

        var usuario = new UsuarioZktecoLeido(
            decision.IndiceRegistro,
            decision.UidRegistro,
            decision.Pin,
            identidad.NumeroDocumento,
            false,
            false,
            EstadoRegistroUsuarioZkteco.LeidoConAdvertencias,
            EstadoCandidatoIdentidadZkteco.NoVerificado,
            []);
        var actual = HuellaOperativa(
            decision.Conciliacion,
            decision,
            usuario,
            identidad.NumeroDocumento,
            identidad.TipoDocumentoId);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(actual),
            Encoding.ASCII.GetBytes(decision.HuellaEvidencia));
    }

    private async Task<bool> SeleccionManualCoincideAsync(
        DecisionVinculacionBiometrica decision,
        CancellationToken cancelacion)
    {
        if (decision.BaseConfirmacion != BaseConfirmacionVinculacion.SeleccionManual
            || decision.NaturalezaVigencia != NaturalezaVigenciaVinculacion.Declarada
            || !string.Equals(
                decision.CategoriaEvidencia,
                BaseConfirmacionVinculacion.SeleccionManual.ToString(),
                StringComparison.Ordinal)
            || decision.TrabajadorId is not { } trabajadorId
            || decision.Conciliacion is null
            || decision.Conciliacion.VersionPoliticaIdentidad != VersionPoliticaIdentidad
            || decision.EvidenciaVerificadaEn == default
            || decision.EvidenciaVerificadaEn > DateTime.Now
            || decision.EvidenciaExpiraEn <= DateTime.Now
            || string.IsNullOrWhiteSpace(decision.ModificadoPor)
            || !string.Equals(
                decision.ReferenciaEvidencia,
                $"MANUAL:{decision.Conciliacion.IdentificadorPublico:N}:{decision.Id}",
                StringComparison.Ordinal))
        {
            return false;
        }

        var identidad = await contexto.Trabajadores.AsNoTracking()
            .Where(t => t.Id == trabajadorId)
            .Select(t => new { t.TipoDocumentoId, t.NumeroDocumento })
            .SingleOrDefaultAsync(cancelacion)
            .ConfigureAwait(false);
        if (identidad is null
            || !await contexto.EquiposMarcador.AsNoTracking().AnyAsync(e =>
                e.Id == decision.EquipoId
                && e.PlantaId == decision.Conciliacion.PlantaId
                && e.Activo, cancelacion).ConfigureAwait(false)
            || !await TrabajadorVigenteEnPlantaAsync(
                trabajadorId,
                decision.Conciliacion.PlantaId,
                decision.FechaInicio,
                decision.FechaFin,
                cancelacion).ConfigureAwait(false))
        {
            return false;
        }

        var actual = HuellaSeleccionManual(
            decision.Conciliacion, decision, identidad.TipoDocumentoId, identidad.NumeroDocumento);
        // Las decisiones creadas antes de esta corrección usaban DateTime.Now (Kind.Local)
        // y el formato O incluía el desfase local. Se acepta esa huella ya persistida
        // sin cambiar su evidencia ni relajar el resto de las comprobaciones.
        var anterior = HuellaSeleccionManual(
            decision.Conciliacion, decision, identidad.TipoDocumentoId, identidad.NumeroDocumento,
            formatoAnterior: true);
        var actualCoincide = CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(actual),
            Encoding.ASCII.GetBytes(decision.HuellaEvidencia));
        var anteriorCoincide = CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(anterior),
            Encoding.ASCII.GetBytes(decision.HuellaEvidencia));
        return actualCoincide || anteriorCoincide;
    }

    private async Task<bool> EvidenciaOperativaAmpliacionCoincideAsync(
        DecisionVinculacionBiometrica decision,
        CancellationToken cancelacion)
    {
        if (decision.BaseConfirmacion != BaseConfirmacionVinculacion.ReglaOperativaUserU
            || decision.NaturalezaVigencia != NaturalezaVigenciaVinculacion.Declarada
            || !string.Equals(
                decision.CategoriaEvidencia,
                BaseConfirmacionVinculacion.ReglaOperativaUserU.ToString(),
                StringComparison.Ordinal)
            || !decision.ReferenciaEvidencia.StartsWith("USERU:", StringComparison.Ordinal)
            || decision.TrabajadorId is not { } trabajadorId
            || decision.Conciliacion is null
            || decision.Conciliacion.VersionPoliticaIdentidad != VersionPoliticaIdentidad)
        {
            return false;
        }

        var identidad = await contexto.Trabajadores.AsNoTracking()
            .Where(t => t.Id == trabajadorId)
            .Join(
                contexto.TiposDocumento.AsNoTracking(),
                t => t.TipoDocumentoId,
                tipo => tipo.Id,
                (t, tipo) => new { t.TipoDocumentoId, t.NumeroDocumento, TipoCodigo = tipo.Codigo })
            .SingleOrDefaultAsync(cancelacion).ConfigureAwait(false);
        if (identidad is null
            || !string.Equals(identidad.TipoCodigo, "DNI", StringComparison.Ordinal)
            || !string.Equals(identidad.NumeroDocumento, decision.DocumentoOperativo, StringComparison.Ordinal)
            || identidad.NumeroDocumento.Length != 8
            || !identidad.NumeroDocumento.All(char.IsAsciiDigit)
            || !await TrabajadorVigenteEnPlantaAsync(
                trabajadorId,
                decision.Conciliacion.PlantaId,
                decision.FechaInicio,
                decision.FechaFin,
                cancelacion).ConfigureAwait(false))
        {
            return false;
        }

        var usuario = new UsuarioZktecoLeido(
            decision.IndiceRegistro,
            decision.UidRegistro,
            decision.Pin,
            identidad.NumeroDocumento,
            false,
            false,
            EstadoRegistroUsuarioZkteco.LeidoConAdvertencias,
            EstadoCandidatoIdentidadZkteco.NoVerificado,
            []);
        var actual = HuellaOperativa(
            decision.Conciliacion,
            decision,
            usuario,
            identidad.NumeroDocumento,
            identidad.TipoDocumentoId);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(actual),
            Encoding.ASCII.GetBytes(decision.HuellaEvidencia));
    }

    private async Task<bool> TrabajadorVigenteEnPlantaAsync(
        long trabajadorId,
        long plantaId,
        DateOnly inicio,
        DateOnly? fin,
        CancellationToken cancelacion)
    {
        var limite = fin ?? inicio;
        return await contexto.PeriodosLaborales.AsNoTracking().AnyAsync(p =>
            p.TrabajadorId == trabajadorId
            && p.FechaIngreso <= inicio
            && (p.FechaCese == null || p.FechaCese >= limite)
            && p.AsignacionesPlanta.Any(a =>
                a.PlantaId == plantaId
                && a.FechaInicio <= inicio
                && (a.FechaFin == null || a.FechaFin >= limite)), cancelacion).ConfigureAwait(false);
    }

    private async Task<ResultadoDecisionConfirmacionBiometrica> RegistrarFalloTecnicoAsync(
        long conciliacionId,
        long decisionId,
        CancellationToken cancelacion)
    {
        var decision = await contexto.DecisionesVinculacionBiometrica
            .SingleAsync(d => d.Id == decisionId && d.ConciliacionId == conciliacionId, cancelacion)
            .ConfigureAwait(false);
        if (decision.Resultado == ResultadoDecisionVinculacion.Pendiente)
        {
            decision.Resultado = ResultadoDecisionVinculacion.Rechazada;
            decision.MotivoResultado = "La transacción no pudo completarse; no se creó ninguna asignación.";
            await GuardarResultadoAsync(decision, cancelacion).ConfigureAwait(false);
        }

        return Resultado(decision);
    }

    private async Task<(long Id, long PlantaId, string Codigo)> ObtenerEquipoAutorizadoAsync(
        long equipoId,
        CancellationToken cancelacion)
    {
        var equipo = await contexto.EquiposMarcador.AsNoTracking()
            .Where(e => e.Id == equipoId && e.Activo)
            .Select(e => new { e.Id, e.PlantaId, e.Codigo })
            .SingleOrDefaultAsync(cancelacion)
            .ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("el equipo", equipoId);
        await GarantizarPlantaAutorizadaAsync(equipo.PlantaId, cancelacion).ConfigureAwait(false);
        return (equipo.Id, equipo.PlantaId, equipo.Codigo);
    }

    private async Task GarantizarPlantaAutorizadaAsync(long plantaId, CancellationToken cancelacion)
    {
        var plantas = await alcance.PlantasVisiblesAsync(cancelacion).ConfigureAwait(false);
        if (plantas is { } restringidas && !restringidas.Contains(plantaId))
        {
            throw new RecursoNoEncontradoException("el recurso autorizado", plantaId);
        }
    }

    private void ValidarAutorizacion()
    {
        if (!autorizacion.EstaAutenticado || !autorizacion.EsCoordinador
            || string.IsNullOrWhiteSpace(autorizacion.Usuario)
            || string.Equals(autorizacion.Usuario, "sistema", StringComparison.OrdinalIgnoreCase))
        {
            throw new ReglaNegocioException("Solo un COORDINADOR autenticado puede confirmar vinculaciones biométricas.");
        }
    }

    private async Task GuardarResultadoAsync(
        DecisionVinculacionBiometrica decision,
        CancellationToken cancelacion)
    {
        decision.ConfirmadaPor = autorizacion.Usuario;
        decision.ConfirmadaEn = DateTime.Now;
        await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);
    }

    private async Task ActualizarEstadoLoteAsync(long loteId, CancellationToken cancelacion)
    {
        var lote = await contexto.ConciliacionesBiometricas.Include(c => c.Decisiones)
            .SingleAsync(c => c.Id == loteId, cancelacion).ConfigureAwait(false);
        lote.Estado = lote.Decisiones.All(d => d.Resultado != ResultadoDecisionVinculacion.Pendiente)
            ? EstadoConciliacionPersistida.Completada
            : EstadoConciliacionPersistida.Parcial;
        await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);
        contexto.ChangeTracker.Clear();
    }

    private async Task<PropuestaConfirmacionBiometricaDto> ProyectarAsync(
        ConciliacionBiometrica lote,
        CancellationToken cancelacion)
    {
        var trabajadores = lote.Decisiones
            .Where(d => d.TrabajadorId.HasValue)
            .Select(d => d.TrabajadorId!.Value)
            .Distinct()
            .ToArray();
        var documentos = await contexto.Trabajadores.AsNoTracking()
            .Where(t => trabajadores.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.NumeroDocumento, cancelacion)
            .ConfigureAwait(false);
        var decisiones = new List<PropuestaDecisionBiometricaDto>(lote.Decisiones.Count);
        foreach (var d in lote.Decisiones.OrderBy(x => x.IndiceRegistro))
        {
            var esPendienteOperativa = d.TrabajadorId is null
                && d.Diagnosticos.Contains(
                    DiagnosticoConciliacionBiometrica.MarcacionesProvisionalesSinTrabajadorCoincidentes.ToString(),
                    StringComparison.Ordinal);
            var cantidadPmv = esPendienteOperativa
                ? await ContarPmvNoResueltoAsync(
                    d.EquipoId, d.Pin, d.FechaInicio, d.FechaFin, cancelacion).ConfigureAwait(false)
                : 0;
            decisiones.Add(new PropuestaDecisionBiometricaDto(
                d.Id,
                d.IndiceRegistro,
                d.Pin,
                d.TrabajadorId,
                d.BaseConfirmacion == BaseConfirmacionVinculacion.SeleccionManual
                    ? d.DocumentoOperativo
                    : d.TrabajadorId is { } id ? documentos.GetValueOrDefault(id) : d.DocumentoOperativo,
                (BaseConfirmacionIdentidadBiometrica)(int)d.BaseConfirmacion,
                (NaturalezaVigenciaBiometrica)(int)d.NaturalezaVigencia,
                d.FechaInicio,
                d.FechaFin,
                d.Resultado.ToString(),
                d.MotivoResultado,
                string.IsNullOrWhiteSpace(d.Diagnosticos)
                    ? []
                    : d.Diagnosticos.Split(',', StringSplitOptions.RemoveEmptyEntries),
                esPendienteOperativa
                    ? DireccionConciliacionBiometrica.PinHaciaDniPendiente
                    : DireccionConciliacionBiometrica.DniHaciaPin,
                cantidadPmv,
                d.Diagnosticos.Contains("AmpliacionHistorica", StringComparison.Ordinal)
                    ? TipoOperacionVinculacionBiometrica.AmpliacionHistorica
                    : esPendienteOperativa
                        ? TipoOperacionVinculacionBiometrica.IdentificacionOperativaPendiente
                        : TipoOperacionVinculacionBiometrica.NuevaAsignacion));
        }

        return new(lote.IdentificadorPublico, lote.Version, lote.ExpiraEn, decisiones);
    }

    private static ResultadoDecisionConfirmacionBiometrica Resultado(DecisionVinculacionBiometrica decision) =>
        new(decision.Id, decision.Resultado.ToString(), decision.MotivoResultado, decision.AsignacionMarcadorId);

    private static string Hash(string valor) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(valor)));

    private static string HuellaOperativa(
        ConciliacionBiometrica lote,
        DecisionVinculacionBiometrica decision,
        UsuarioZktecoLeido usuario,
        string documento,
        long tipoDocumentoId) =>
        Hash(
            $"{lote.HuellaRespaldo}|{lote.EquipoId}|{usuario.IndiceRegistro}|{usuario.Uid}|" +
            $"{usuario.Pin}|{documento}|{decision.TrabajadorId}|{tipoDocumentoId}|" +
            $"{decision.FechaInicio:yyyyMMdd}|{decision.FechaFin:yyyyMMdd}|{lote.VersionPoliticaIdentidad}");

    private static string HuellaOperativaPendiente(
        ConciliacionBiometrica lote,
        DecisionVinculacionBiometrica decision,
        UsuarioZktecoLeido usuario,
        string documento) =>
        Hash(
            $"PENDIENTE|{lote.HuellaRespaldo}|{lote.EquipoId}|{usuario.IndiceRegistro}|{usuario.Uid}|" +
            $"{usuario.Pin}|{documento}|{decision.FechaInicio:yyyyMMdd}|{decision.FechaFin:yyyyMMdd}|" +
            $"{lote.VersionPoliticaIdentidad}");

    private static string HuellaSeleccionManual(
        ConciliacionBiometrica lote,
        DecisionVinculacionBiometrica decision,
        long tipoDocumentoId,
        string numeroDocumento,
        bool formatoAnterior = false) =>
        Hash(
            $"MANUAL|{lote.HuellaRespaldo}|{lote.EquipoId}|{decision.IndiceRegistro}|{decision.UidRegistro}|" +
            $"{decision.Pin}|{decision.TrabajadorId}|{tipoDocumentoId}|{numeroDocumento}|" +
            $"{decision.FechaInicio:yyyyMMdd}|{decision.FechaFin:yyyyMMdd}|" +
            $"{DateTime.SpecifyKind(decision.EvidenciaVerificadaEn, formatoAnterior ? DateTimeKind.Local : DateTimeKind.Unspecified):O}|" +
            $"{decision.ModificadoPor}|{lote.VersionPoliticaIdentidad}");

    private static bool RequiereIdentificacionManual(DecisionVinculacionBiometrica decision) =>
        decision.Diagnosticos.Split(',', StringSplitOptions.RemoveEmptyEntries).Any(d =>
            string.Equals(d, DiagnosticoConciliacionBiometrica.TrabajadorNoEncontrado.ToString(), StringComparison.Ordinal)
            || string.Equals(d, DiagnosticoConciliacionBiometrica.DocumentoAusente.ToString(), StringComparison.Ordinal));

    private static bool IntervalosSeSuperponen(
        DateOnly inicioA,
        DateOnly? finA,
        DateOnly inicioB,
        DateOnly? finB) =>
        (finA is null || inicioB <= finA) && (finB is null || inicioA <= finB);

    private static bool EsConflicto(EstadoConciliacionBiometrica estado) => estado is
        EstadoConciliacionBiometrica.PinDuplicadoDentroDelEquipo
        or EstadoConciliacionBiometrica.PinAsignadoAOtroTrabajador
        or EstadoConciliacionBiometrica.TrabajadorAsignadoAOtroEquipo
        or EstadoConciliacionBiometrica.ConflictoDeVigencia;

    private sealed record EvaluacionAmpliacionHistorica(
        DateOnly? FechaFin,
        bool YaExiste,
        bool EsValida,
        bool EsConflicto,
        string? Motivo);
}
