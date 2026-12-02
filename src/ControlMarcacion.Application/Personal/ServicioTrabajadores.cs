using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Personal.Dto;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;

namespace ControlMarcacion.Application.Personal;

/// <summary>
/// Casos de uso del mantenimiento de personal.
/// </summary>
/// <remarks>
/// Es la única puerta de entrada al módulo Personal: ningún otro módulo debe tocar
/// <see cref="ITrabajadorRepository"/> directamente.
///
/// Depende de <see cref="IConsultaCatalogos"/> y de <see cref="IServicioMarcadores"/> —
/// contratos públicos de Application, no las tablas— para comprobar que el número que se
/// asigna es de un aparato de la planta del trabajador, y para darlo de alta en el
/// catálogo cuando la ficha lo pide. Y de <see cref="IServicioPeriodos"/> para no dejar
/// registrar un cambio de turno con fecha dentro de un periodo cerrado.
/// </remarks>
public sealed class ServicioTrabajadores(
    ITrabajadorRepository repositorio,
    IConsultaTrabajadores consulta,
    IConsultaCatalogos catalogos,
    IProveedorAlcancePlantas alcance,
    IServicioMarcadores marcadores,
    IServicioPeriodos periodos)
{
    public Task<ResultadoPaginado<TrabajadorListaDto>> ListarAsync(
        FiltroTrabajadores filtro,
        CancellationToken cancelacion = default) =>
        consulta.ListarAsync(filtro, cancelacion);

    /// <summary>Búsqueda en vivo para el panel flotante. Ver <see cref="IConsultaTrabajadores.BuscarRapidoAsync"/>.</summary>
    public Task<IReadOnlyList<TrabajadorBusquedaRapidaDto>> BuscarRapidoAsync(
        string? texto,
        long? plantaId = null,
        DateOnly? fecha = null,
        CancellationToken cancelacion = default) =>
        consulta.BuscarRapidoAsync(texto, plantaId, fecha, cancelacion);

    public async Task<TrabajadorDetalleDto> ObtenerAsync(long id, CancellationToken cancelacion = default)
    {
        var detalle = await consulta.ObtenerDetalleAsync(id, cancelacion).ConfigureAwait(false);

        return detalle ?? throw new RecursoNoEncontradoException("el trabajador", id);
    }

    /// <summary>Ficha para el panel flotante, con nombres resueltos y sueldo básico vigente.</summary>
    public async Task<TrabajadorPanelDto> ObtenerPanelAsync(long id, CancellationToken cancelacion = default)
    {
        var detalle = await consulta.ObtenerPanelAsync(id, cancelacion).ConfigureAwait(false);

        return detalle ?? throw new RecursoNoEncontradoException("el trabajador", id);
    }

    /// <summary>
    /// Historial por rangos de fecha: vínculos laborales, sueldo, ID de marcador y turno.
    /// </summary>
    public async Task<HistorialTrabajadorDto> ObtenerHistorialAsync(
        long id,
        CancellationToken cancelacion = default)
    {
        var historial = await consulta.ObtenerHistorialAsync(id, cancelacion).ConfigureAwait(false);

        return historial ?? throw new RecursoNoEncontradoException("el trabajador", id);
    }

    /// <summary>Ver <see cref="IConsultaTrabajadores.IntegrantesDeCuadrillaAsync"/>.</summary>
    public Task<IReadOnlyList<IntegranteCuadrillaDto>> IntegrantesDeCuadrillaAsync(
        long cuadrillaId,
        DateOnly fecha,
        CancellationToken cancelacion = default) =>
        consulta.IntegrantesDeCuadrillaAsync(cuadrillaId, fecha, cancelacion);

    /// <summary>Ver <see cref="IConsultaTrabajadores.CandidatosParaCuadrillaAsync"/>.</summary>
    public Task<IReadOnlyList<CandidatoCuadrillaDto>> CandidatosParaCuadrillaAsync(
        long? cuadrillaId,
        long plantaId,
        DateOnly fecha,
        CancellationToken cancelacion = default) =>
        consulta.CandidatosParaCuadrillaAsync(cuadrillaId ?? 0, plantaId, fecha, cancelacion);

    /// <summary>
    /// Suma varios trabajadores a una cuadrilla desde una fecha, de una vez.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Es exactamente lo que hace elegir la cuadrilla con «Turno rige desde» en la ficha de
    /// cada uno (<see cref="ReasignarTurno"/>), con las mismas reglas: la fecha no puede ser
    /// anterior al ingreso ni caer en un periodo cerrado, y una corrección conserva las
    /// asignaciones posteriores.
    /// </para>
    /// <para>
    /// Es <b>todo o nada</b>: si una persona no puede sumarse, no se suma nadie y el mensaje
    /// dice quién y por qué. Media cuadrilla sumada y media no dejaría al grupo rotando
    /// partido sin que la pantalla lo mostrara.
    /// </para>
    /// </remarks>
    /// <returns>Cuántas personas cambiaron de asignación; las que ya la tenían no cuentan.</returns>
    public Task<int> AsignarCuadrillaAsync(
        AsignarCuadrillaRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default) =>
        repositorio.EjecutarCambioLaboralAsync(
            () => AsignarCuadrillaInternoAsync(solicitud, usuario, cancelacion), cancelacion);

    private async Task<int> AsignarCuadrillaInternoAsync(
        AsignarCuadrillaRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default)
    {
        ArgumentNullException.ThrowIfNull(solicitud);

        var cuadrilla = await catalogos.CuadrillaPorIdAsync(solicitud.CuadrillaId, cancelacion).ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("la cuadrilla", solicitud.CuadrillaId);
        await GarantizarAccesoCuadrillaAsync(cuadrilla, cancelacion).ConfigureAwait(false);

        if (solicitud.Desde is not { } desde)
        {
            throw new ReglaNegocioException("Indique desde qué fecha integran la cuadrilla.");
        }

        if (solicitud.TrabajadorIds.Count == 0)
        {
            throw new ReglaNegocioException("Marque al menos un trabajador para sumar a la cuadrilla.");
        }

        var trabajadorIds = solicitud.TrabajadorIds.Distinct().ToList();
        var contextosLaborales = await consulta
            .ContextosLaboralesEnFechaAsync(trabajadorIds, desde, cancelacion)
            .ConfigureAwait(false);

        var trabajadores = new List<(Trabajador Trabajador, ContextoLaboralFechaDto? Laboral)>();
        foreach (var id in trabajadorIds)
        {
            var trabajador = await repositorio.ObtenerPorIdAsync(id, cancelacion).ConfigureAwait(false)
                ?? throw new RecursoNoEncontradoException("el trabajador", id);

            contextosLaborales.TryGetValue(id, out var laboral);
            await GarantizarAccesoTrabajadorAsync(laboral?.PlantaId ?? trabajador.PlantaId, id, cancelacion)
                .ConfigureAwait(false);
            await GarantizarAccesoCuadrillasOrigenAsync(
                    trabajador.AsignacionesTurno.Where(a => a.EstaVigenteEn(desde)), cancelacion)
                .ConfigureAwait(false);
            trabajadores.Add((trabajador, laboral));
        }

        var cambiados = 0;
        var afectados = new List<TramoAfectado>();
        foreach (var (trabajador, laboral) in trabajadores)
        {
            var nombre = $"{trabajador.ApellidoPaterno} {trabajador.ApellidoMaterno}, {trabajador.Nombres}";

            try
            {
                if (laboral is null)
                {
                    throw new ReglaNegocioException(
                        $"no tenía un vínculo laboral vigente el {desde:dd/MM/yyyy}.");
                }

                if (laboral.PlantaId is not { } plantaHistorica)
                {
                    throw new ReglaNegocioException(
                        $"no tenía una unidad laboral definida el {desde:dd/MM/yyyy}.");
                }

                await GarantizarCuadrillaDeLaPlantaAsync(cuadrilla.Id, plantaHistorica, cancelacion)
                    .ConfigureAwait(false);

                var tramo = ReasignarCuadrillaEnVinculo(
                    trabajador, cuadrilla.Id, desde, MenorFin(laboral.FechaCese, laboral.FinPlanta), usuario);
                ValidadorVigencias.GarantizarLineaDeTiempoSana(trabajador.AsignacionesTurno, "turno");

                if (tramo is not null)
                {
                    cambiados++;
                    afectados.Add(tramo);
                    repositorio.Actualizar(trabajador);
                }
            }
            catch (ReglaNegocioException excepcion)
            {
                throw new ReglaNegocioException(
                    $"No se sumó a nadie a la cuadrilla {cuadrilla.Nombre}: {nombre}: {excepcion.Message}");
            }
        }

        await GarantizarPeriodosAbiertosAsync(afectados, cancelacion).ConfigureAwait(false);
        if (cambiados > 0)
        {
            await repositorio.GuardarCambiosAsync(cancelacion).ConfigureAwait(false);
        }

        return cambiados;
    }

    private async Task GarantizarAccesoCuadrillaAsync(
        CuadrillaOpcionDto cuadrilla,
        CancellationToken cancelacion)
    {
        if (!await alcance.PuedeVerPlantaAsync(cuadrilla.PlantaId, cancelacion).ConfigureAwait(false))
        {
            throw new RecursoNoEncontradoException("la cuadrilla", cuadrilla.Id);
        }
    }

    private async Task GarantizarAccesoCuadrillasOrigenAsync(
        IEnumerable<AsignacionTurno> asignaciones,
        CancellationToken cancelacion)
    {
        if (await alcance.PlantasVisiblesAsync(cancelacion).ConfigureAwait(false) is null)
        {
            return;
        }

        var origenes = asignaciones.Where(a => a.CuadrillaId.HasValue).Select(a => a.CuadrillaId!.Value).Distinct();
        foreach (var id in origenes)
        {
            var cuadrilla = await catalogos.CuadrillaPorIdAsync(id, cancelacion).ConfigureAwait(false)
                ?? throw new RecursoNoEncontradoException("la cuadrilla", id);
            await GarantizarAccesoCuadrillaAsync(cuadrilla, cancelacion).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// La cuadrilla existe, está activa y es de la planta del trabajador.
    /// </summary>
    /// <remarks>
    /// Una cuadrilla de otra planta rotaría con turnos que quizá no están habilitados en la
    /// suya, y sus integrantes saldrían en la pantalla de otra planta.
    /// </remarks>
    private async Task GarantizarCuadrillaDeLaPlantaAsync(
        long cuadrillaId,
        long plantaId,
        CancellationToken cancelacion)
    {
        var cuadrilla = await catalogos.CuadrillaPorIdAsync(cuadrillaId, cancelacion).ConfigureAwait(false);

        if (cuadrilla is null || !cuadrilla.Activo)
        {
            throw new ReglaNegocioException("La cuadrilla indicada no existe o está dada de baja.");
        }

        await GarantizarAccesoCuadrillaAsync(cuadrilla, cancelacion).ConfigureAwait(false);

        if (cuadrilla.PlantaId != plantaId)
        {
            throw new ReglaNegocioException(
                $"La cuadrilla {cuadrilla.Nombre} es de {cuadrilla.Planta}: solo pueden integrarla " +
                "trabajadores de esa unidad.");
        }
    }

    public Task<long> CrearAsync(
        GuardarTrabajadorRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default) =>
        repositorio.EjecutarCambioLaboralAsync(() => CrearInternoAsync(solicitud, usuario, cancelacion), cancelacion);

    private async Task<long> CrearInternoAsync(
        GuardarTrabajadorRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default)
    {
        ArgumentNullException.ThrowIfNull(solicitud);

        // Un administrador solo da de alta trabajadores en las plantas que gestiona.
        await GarantizarPlantaAsignableAsync(solicitud.PlantaId, cancelacion).ConfigureAwait(false);

        var equipoAsignado = await ValidarAsync(solicitud, null, solicitud.FechaCese, usuario, cancelacion)
            .ConfigureAwait(false);

        var trabajador = new Trabajador
        {
            TipoDocumentoId = solicitud.TipoDocumentoId,
            NumeroDocumento = solicitud.NumeroDocumento.Trim(),
            ApellidoPaterno = solicitud.ApellidoPaterno.Trim(),
            ApellidoMaterno = solicitud.ApellidoMaterno.Trim(),
            Nombres = solicitud.Nombres.Trim(),
            Sexo = solicitud.Sexo,
            Telefono = solicitud.Telefono?.Trim(),
            Direccion = solicitud.Direccion?.Trim(),
            CorreoElectronico = solicitud.CorreoElectronico?.Trim(),
            TieneHijos = solicitud.TieneHijos,
            EmpresaId = solicitud.EmpresaId,
            Unidad = solicitud.Unidad?.Trim(),
            TipoPlanilla = solicitud.TipoPlanilla,
            PlantaId = solicitud.PlantaId,
            AreaId = solicitud.AreaId,
            SeccionId = solicitud.SeccionId,
            FechaIngreso = solicitud.FechaIngreso,
            FechaCese = solicitud.FechaCese,
            MotivoCese = solicitud.MotivoCese,
            PuestoId = solicitud.PuestoId,
            CentroCostoId = solicitud.CentroCostoId,
            CreadoPor = usuario
        };

        // El área también tiene vigencia por fecha: la primera rige desde el ingreso.
        SincronizarAreaVigente(trabajador, solicitud.AreaId, solicitud.FechaIngreso, usuario);

        // El vínculo laboral se abre junto con la ficha: si se creara recién al primer
        // cese, los trabajadores que nunca cesan no tendrían historial y la pantalla
        // mostraría un padrón a medias.
        trabajador.AbrirVinculo(usuario);

        var turnoAfecta = await AplicarAsignacionesAsync(trabajador, solicitud, equipoAsignado, usuario, cancelacion)
            .ConfigureAwait(false);
        await GarantizarPeriodosAbiertosAsync(turnoAfecta, cancelacion).ConfigureAwait(false);

        // Un alta puede nacer ya cesada —la carga masiva de personal histórico lo hace—, y
        // en ese caso las asignaciones que se acaban de crear tienen que cerrarse en la
        // misma fecha. Si no, el ID de marcador queda ocupado por alguien que ya no está.
        trabajador.CerrarAsignacionesSiNaceCesado(usuario);
        trabajador.ValidarPeriodosLaborales();

        await repositorio.AgregarAsync(trabajador, cancelacion).ConfigureAwait(false);
        await repositorio.GuardarCambiosAsync(cancelacion).ConfigureAwait(false);

        return trabajador.Id;
    }

    public Task ActualizarAsync(
        GuardarTrabajadorRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default) =>
        EjecutarCambioAsync(() => ActualizarInternoAsync(solicitud, usuario, cancelacion), cancelacion);

    private async Task ActualizarInternoAsync(
        GuardarTrabajadorRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default)
    {
        ArgumentNullException.ThrowIfNull(solicitud);

        if (solicitud.Id is not { } id)
        {
            throw new ReglaNegocioException("No se indicó qué trabajador se va a actualizar.");
        }

        var trabajador = await repositorio.ObtenerPorIdAsync(id, cancelacion).ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("el trabajador", id);

        // El administrador no puede tocar la ficha de un trabajador de otra planta (404, no
        // se confirma que exista), ni moverlo a una planta que no gestiona (regla de negocio).
        // Se comprueba la planta ACTUAL antes de aplicar cambios y la DESTINO que trae la
        // solicitud.
        await GarantizarAccesoTrabajadorAsync(trabajador.PlantaId, id, cancelacion).ConfigureAwait(false);
        await GarantizarPlantaAsignableAsync(solicitud.PlantaId, cancelacion).ConfigureAwait(false);

        // El cese no se edita desde este formulario: tiene su propia acción, que exige
        // motivo. Se valida contra la fecha que el trabajador ya tiene registrada.
        var equipoAsignado = await ValidarAsync(solicitud, trabajador, trabajador.FechaCese, usuario, cancelacion)
            .ConfigureAwait(false);

        // Va antes que el resto de asignaciones: si el cambio de empresa es inválido, la
        // actualización completa se rechaza y no queda una ficha a medio modificar.
        trabajador.CambiarEmpresa(solicitud.EmpresaId, usuario);

        trabajador.TipoDocumentoId = solicitud.TipoDocumentoId;
        trabajador.NumeroDocumento = solicitud.NumeroDocumento.Trim();
        trabajador.ApellidoPaterno = solicitud.ApellidoPaterno.Trim();
        trabajador.ApellidoMaterno = solicitud.ApellidoMaterno.Trim();
        trabajador.Nombres = solicitud.Nombres.Trim();
        trabajador.Sexo = solicitud.Sexo;
        trabajador.Telefono = solicitud.Telefono?.Trim();
        trabajador.Direccion = solicitud.Direccion?.Trim();
        trabajador.CorreoElectronico = solicitud.CorreoElectronico?.Trim();
        trabajador.TieneHijos = solicitud.TieneHijos;
        trabajador.Unidad = solicitud.Unidad?.Trim();
        trabajador.TipoPlanilla = solicitud.TipoPlanilla;

        // La planta plana es solo la proyección actual. Si hay un vínculo abierto, el
        // cambio se registra primero en su línea temporal y rige desde hoy (o desde el
        // inicio si se trata de un alta futura). Una ficha legacy sin vínculo se
        // materializa más abajo con la planta solicitada; una persona cesada conserva su
        // historia cerrada y solo actualiza la proyección previa a un eventual reingreso.
        var vinculoAbierto = trabajador.PeriodosLaborales.SingleOrDefault(p => p.EstaAbierto);
        var membresias = trabajador.AsignacionesTurno.Where(a => a.CuadrillaId.HasValue).ToList();
        if (vinculoAbierto is null && trabajador.FechaCese is null
            && trabajador.PlantaId != solicitud.PlantaId && membresias.Count > 0)
        {
            throw new ReglaNegocioException(
                "La ficha tiene membresías sin vínculo laboral abierto. Regularice el historial antes de trasladar.");
        }

        if (vinculoAbierto is not null && solicitud.FechaIngreso > vinculoAbierto.FechaIngreso
            && membresias.Any(a => a.FechaInicio < solicitud.FechaIngreso
                && (a.FechaFin is null || a.FechaFin >= vinculoAbierto.FechaIngreso)))
        {
            throw new ReglaNegocioException(
                "La nueva fecha de ingreso dejaría una membresía fuera del vínculo. Regularice su vigencia primero.");
        }

        DateOnly? trasladoDesde = null;
        if (trabajador.PlantaId != solicitud.PlantaId
            && trabajador.FechaCese is null
            && vinculoAbierto is not null)
        {
            var hoy = DateOnly.FromDateTime(DateTime.Now);
            var desde = hoy < vinculoAbierto.FechaIngreso ? vinculoAbierto.FechaIngreso : hoy;
            await GarantizarPeriodosAbiertosAsync(new TramoAfectado(desde, vinculoAbierto.FechaCese), cancelacion)
                .ConfigureAwait(false);
            await GarantizarAccesoCuadrillasOrigenAsync(
                    trabajador.AsignacionesTurno.Where(a => a.FechaFin is null || a.FechaFin >= desde), cancelacion)
                .ConfigureAwait(false);
            trabajador.CambiarPlanta(solicitud.PlantaId, desde, usuario);
            trasladoDesde = desde;
        }
        else
        {
            trabajador.PlantaId = solicitud.PlantaId;
        }

        // Área y Sección ya no se capturan en el formulario de Personal (Centro y
        // Centro de costo cumplen ese rol). Si la solicitud no las trae, se
        // conserva el valor existente en vez de borrarlo: ServicioReportes las usa
        // todavía como respaldo del tareo final para los trabajadores que aún no
        // tienen Centro de costo asignado.
        if (solicitud.AreaId is { } areaId)
        {
            trabajador.AreaId = areaId;

            // Y se anota en la línea de tiempo, para que un reporte de un mes anterior siga
            // mostrando el área que la persona tenía entonces. Rige desde hoy: no hay campo
            // «área rige desde» porque el formulario de Personal ya no captura el área —entra
            // por la carga masiva del padrón—, así que no hay dónde fecharlo.
            SincronizarAreaVigente(trabajador, areaId, DateOnly.FromDateTime(DateTime.Now), usuario);
        }

        if (solicitud.SeccionId is { } seccionId)
        {
            trabajador.SeccionId = seccionId;
        }

        trabajador.FechaIngreso = solicitud.FechaIngreso;
        trabajador.PuestoId = solicitud.PuestoId;
        trabajador.CentroCostoId = solicitud.CentroCostoId;
        trabajador.ModificadoPor = usuario;

        SincronizarVinculoAbierto(trabajador, usuario);
        var turnoAfecta = await AplicarAsignacionesAsync(trabajador, solicitud, equipoAsignado, usuario, cancelacion)
            .ConfigureAwait(false);
        if (trasladoDesde is { } desdePlanta)
        {
            await CerrarMembresiasDeOtraPlantaAsync(trabajador, solicitud.PlantaId, desdePlanta, usuario, cancelacion)
                .ConfigureAwait(false);
        }

        await GarantizarPeriodosAbiertosAsync(turnoAfecta, cancelacion).ConfigureAwait(false);
        trabajador.ValidarPeriodosLaborales();

        repositorio.Actualizar(trabajador);
        await repositorio.GuardarCambiosAsync(cancelacion).ConfigureAwait(false);
    }

    /// <summary>
    /// Registra la baja: fecha de cese y motivo, los dos obligatorios.
    /// </summary>
    /// <remarks>
    /// Es una acción aparte y no un campo del formulario porque cierra el vínculo
    /// laboral y las asignaciones vigentes de marcador, turno y sueldo. Además es el
    /// único hecho que habilita cambiar al trabajador de razón social: ver
    /// <see cref="Trabajador.CambiarEmpresa"/>.
    /// </remarks>
    public Task DarDeBajaAsync(
        BajaTrabajadorRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default) =>
        EjecutarCambioAsync(() => DarDeBajaInternoAsync(solicitud, usuario, cancelacion), cancelacion);

    private async Task DarDeBajaInternoAsync(
        BajaTrabajadorRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default)
    {
        ArgumentNullException.ThrowIfNull(solicitud);

        if (solicitud.Motivo is not { } motivo)
        {
            throw new ReglaNegocioException(
                "Debe indicar el motivo de la baja: renuncia voluntaria, término de contrato, " +
                "no superó el periodo de prueba, abandono laboral, despido o destitución.");
        }

        var trabajador = await repositorio
            .ObtenerPorIdAsync(solicitud.TrabajadorId, cancelacion)
            .ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("el trabajador", solicitud.TrabajadorId);

        // Dar de baja a alguien de otra planta se responde como 404: un administrador no
        // gestiona ese vínculo.
        await GarantizarAccesoTrabajadorAsync(trabajador.PlantaId, solicitud.TrabajadorId, cancelacion)
            .ConfigureAwait(false);

        var cese = solicitud.FechaCese;
        var membresias = trabajador.AsignacionesTurno
            .Where(a => a.CuadrillaId.HasValue && (a.FechaFin is null || a.FechaFin > cese)).ToList();
        await GarantizarAccesoCuadrillasOrigenAsync(membresias, cancelacion).ConfigureAwait(false);
        if (cese < DateOnly.MaxValue && membresias.Count > 0)
        {
            await GarantizarPeriodosAbiertosAsync(
                    membresias.Select(a => new TramoAfectado(a.FechaInicio > cese ? a.FechaInicio : cese.AddDays(1), a.FechaFin)),
                    cancelacion)
                .ConfigureAwait(false);
        }

        trabajador.DarDeBaja(cese, motivo, solicitud.Observacion, usuario);
        trabajador.ValidarPeriodosLaborales();

        repositorio.Actualizar(trabajador);
        await repositorio.GuardarCambiosAsync(cancelacion).ConfigureAwait(false);
    }

    /// <summary>
    /// Abre un nuevo vínculo laboral para una persona cesada, sin alterar su historia.
    /// </summary>
    /// <remarks>
    /// La regla temporal vive en <see cref="Trabajador.Reingresar"/>. Este caso de uso
    /// solo aplica alcance, valida los catálogos elegidos y persiste el agregado completo
    /// en un único <c>SaveChanges</c>.
    /// </remarks>
    public Task ReingresarAsync(
        ReingresarTrabajadorRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default) =>
        EjecutarCambioAsync(() => ReingresarInternoAsync(solicitud, usuario, cancelacion), cancelacion);

    private async Task ReingresarInternoAsync(
        ReingresarTrabajadorRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default)
    {
        ArgumentNullException.ThrowIfNull(solicitud);

        var trabajador = await repositorio
            .ObtenerPorIdAsync(solicitud.TrabajadorId, cancelacion)
            .ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("el trabajador", solicitud.TrabajadorId);

        // La proyección plana conserva la última planta del vínculo cerrado. Se reutiliza
        // aquí exclusivamente para el control de acceso por id que ya protege el resto de
        // las escrituras de Personal; la disponibilidad del reingreso se decide abajo con
        // PeriodoLaboral, dentro del dominio.
        await GarantizarAccesoTrabajadorAsync(
                trabajador.PlantaId, solicitud.TrabajadorId, cancelacion)
            .ConfigureAwait(false);
        await GarantizarPlantaAsignableAsync(solicitud.PlantaId, cancelacion).ConfigureAwait(false);

        var empresas = await catalogos.EmpresasAsync(cancelacion).ConfigureAwait(false);
        if (!empresas.Any(e => e.Id == solicitud.EmpresaId))
        {
            throw new ReglaNegocioException(
                "La empresa indicada no existe o está dada de baja en el catálogo.");
        }

        var empresaDePlanta = await catalogos
            .EmpresaDePlantaAsync(solicitud.PlantaId, cancelacion)
            .ConfigureAwait(false);
        if (empresaDePlanta is null)
        {
            throw new ReglaNegocioException(
                "La unidad indicada no existe o está dada de baja en el catálogo.");
        }

        if (empresaDePlanta != solicitud.EmpresaId)
        {
            throw new ReglaNegocioException(
                "La unidad indicada no pertenece a la empresa seleccionada.");
        }

        var ultimoCese = trabajador.PeriodosLaborales.Max(p => p.FechaCese);
        if (ultimoCese is { } finAnterior && trabajador.AsignacionesTurno.Any(a =>
                a.CuadrillaId.HasValue && (a.FechaFin is null || a.FechaFin > finAnterior)))
        {
            throw new ReglaNegocioException(
                "Hay membresías posteriores al cese anterior. Regularice esas vigencias antes de reingresar.");
        }

        trabajador.Reingresar(
            solicitud.FechaIngreso,
            solicitud.EmpresaId,
            solicitud.PlantaId,
            usuario);
        trabajador.ValidarPeriodosLaborales();

        repositorio.Actualizar(trabajador);
        await repositorio.GuardarReingresoAsync(cancelacion).ConfigureAwait(false);
    }

    /// <summary>
    /// Comprueba que el administrador gestione la planta de un trabajador existente antes de
    /// tocarlo. Si no, responde como si no existiera (404): no se confirma que exista en otra
    /// planta — filtrar el listado no basta si por id directo se llega igual a la ficha.
    /// </summary>
    private async Task GarantizarAccesoTrabajadorAsync(long plantaId, long id, CancellationToken cancelacion)
    {
        if (!await alcance.PuedeVerPlantaAsync(plantaId, cancelacion).ConfigureAwait(false))
        {
            throw new RecursoNoEncontradoException("el trabajador", id);
        }
    }

    /// <summary>
    /// Un administrador solo puede registrar o mover un trabajador a una planta que gestiona.
    /// A diferencia del acceso por id, aquí es una regla de negocio explícita: la planta
    /// destino la eligió en el formulario, no es un id que adivinó.
    /// </summary>
    private async Task GarantizarPlantaAsignableAsync(long plantaId, CancellationToken cancelacion)
    {
        if (!await alcance.PuedeVerPlantaAsync(plantaId, cancelacion).ConfigureAwait(false))
        {
            throw new ReglaNegocioException(
                "No puede registrar ni asignar un trabajador a una unidad que no gestiona.");
        }
    }

    private async Task<long?> ValidarAsync(
        GuardarTrabajadorRequest solicitud,
        Trabajador? existente,
        DateOnly? fechaCeseVigente,
        string usuario,
        CancellationToken cancelacion)
    {
        var idExistente = existente?.Id;

        if (fechaCeseVigente is { } cese && cese < solicitud.FechaIngreso)
        {
            throw new ReglaNegocioException(
                "La fecha de cese no puede ser anterior a la fecha de ingreso.");
        }

        if ((solicitud.TurnoId is not null || solicitud.CuadrillaId is not null)
            && solicitud.TurnoVigenteDesde is { } turnoDesde
            && turnoDesde < solicitud.FechaIngreso)
        {
            throw new ReglaNegocioException(
                $"El turno no puede regir desde el {turnoDesde:dd/MM/yyyy}: es anterior a la fecha " +
                $"de ingreso ({solicitud.FechaIngreso:dd/MM/yyyy}).");
        }

        if (existente is not null && (solicitud.TurnoId.HasValue || solicitud.CuadrillaId.HasValue))
        {
            var origenes = solicitud.TurnoVigenteDesde is { } fecha
                ? existente.AsignacionesTurno.Where(a => a.EstaVigenteEn(fecha))
                : existente.AsignacionesTurno.Where(a => a.FechaFin is null).Take(1);
            await GarantizarAccesoCuadrillasOrigenAsync(origenes, cancelacion).ConfigureAwait(false);
        }

        var documento = solicitud.NumeroDocumento.Trim();

        await ValidarFormatoDocumentoAsync(solicitud.TipoDocumentoId, documento, cancelacion)
            .ConfigureAwait(false);

        var documentoRepetido = await repositorio
            .ExisteDocumentoAsync(solicitud.TipoDocumentoId, documento, idExistente, cancelacion)
            .ConfigureAwait(false);

        if (documentoRepetido)
        {
            throw new ReglaNegocioException(
                $"Ya existe un trabajador registrado con el documento {documento}.");
        }

        if (string.IsNullOrWhiteSpace(solicitud.IdMarcador))
        {
            return null;
        }

        var idMarcador = solicitud.IdMarcador.Trim();

        if (solicitud.MarcadorVigenteDesde is { } pedido && pedido < solicitud.FechaIngreso)
        {
            throw new ReglaNegocioException(
                $"El número del marcador no puede regir desde el {pedido:dd/MM/yyyy}: es anterior " +
                $"a la fecha de ingreso ({solicitud.FechaIngreso:dd/MM/yyyy}).");
        }

        var (equipoId, faltaEnCatalogo) = await ResolverAparatoDelNumeroAsync(
                idMarcador, solicitud.PlantaId, solicitud.EquipoId, solicitud.RegistrarMarcadorSiFalta,
                cancelacion)
            .ConfigureAwait(false);

        // El ID del marcador se reasigna con el tiempo, pero dos personas no pueden
        // tenerlo a la vez: las marcaciones de ese periodo serían inatribuibles.
        //
        // Se mira desde la fecha en que empezaría a regir para esta persona, no desde su
        // ingreso: un número que otro trabajador dejó al cesar se puede reutilizar.
        //
        // ⚠️ La ocupación se mira DENTRO DEL EQUIPO. El mismo código en dos aparatos son
        // dos identidades distintas, y tratarlas como una sola impediría registrar a la
        // segunda mitad de la planta — que es exactamente el problema que este modelo vino
        // a resolver.
        var marcadorOcupado = await repositorio
            .IdMarcadorEnUsoAsync(
                equipoId,
                idMarcador,
                InicioDelNumero(solicitud, existente, equipoId, idMarcador),
                fechaCeseVigente,
                idExistente,
                cancelacion)
            .ConfigureAwait(false);

        if (marcadorOcupado)
        {
            throw new ReglaNegocioException(
                $"El número '{idMarcador}' de ese aparato ya está asignado a otro trabajador en " +
                "fechas que se cruzan con estas. Revise la ficha de quien lo tiene: si cesó, " +
                "registre su baja; si es un error, corrija su número primero.");
        }

        // Se registra al final, cuando todo lo demás ya pasó: un número dado de alta por
        // una ficha que después se rechaza quedaría en el catálogo sin que nadie lo pidiera.
        if (faltaEnCatalogo)
        {
            await marcadores
                .AsegurarRegistradoAsync(
                    equipoId, idMarcador, "Registrado desde la ficha del trabajador", usuario, cancelacion)
                .ConfigureAwait(false);
        }

        return equipoId;
    }

    /// <summary>
    /// Fecha desde la que el número regiría para esta persona si se guarda la ficha.
    /// </summary>
    /// <remarks>
    /// Tiene que coincidir con lo que hace <see cref="ReasignarMarcador"/>: la fecha pedida
    /// si la hay; si no, el ingreso para la primera asignación, el inicio de la vigente si
    /// el número no cambia, y mañana para un cambio.
    /// </remarks>
    private static DateOnly InicioDelNumero(
        GuardarTrabajadorRequest solicitud,
        Trabajador? existente,
        long equipoId,
        string idMarcador)
    {
        if (solicitud.MarcadorVigenteDesde is { } pedido)
        {
            return pedido;
        }

        var vigente = existente?.AsignacionesMarcador.FirstOrDefault(a => a.FechaFin is null);

        if (vigente is null)
        {
            return solicitud.FechaIngreso;
        }

        return vigente.EquipoId == equipoId && string.Equals(vigente.IdMarcador, idMarcador, StringComparison.Ordinal)
            ? vigente.FechaInicio
            : DateOnly.FromDateTime(DateTime.Now).AddDays(1);
    }

    /// <summary>
    /// Comprueba el número de documento contra las reglas de su tipo en el catálogo.
    /// </summary>
    /// <remarks>
    /// El formulario ya acota el campo con <c>maxlength</c> e <c>inputmode</c>, pero eso
    /// es comodidad para quien escribe, no un control: se desactiva desde las herramientas
    /// del navegador y no interviene en absoluto en la carga masiva por CSV. La regla del
    /// proyecto es explícita —la validación va en Application, no en la vista—, así que
    /// esta es la comprobación que de verdad decide.
    /// </remarks>
    private async Task ValidarFormatoDocumentoAsync(
        long tipoDocumentoId,
        string documento,
        CancellationToken cancelacion)
    {
        var tipo = await catalogos
            .TipoDocumentoPorIdAsync(tipoDocumentoId, cancelacion)
            .ConfigureAwait(false);

        if (tipo is null)
        {
            throw new ReglaNegocioException(
                "El tipo de documento indicado no existe o está dado de baja en el catálogo.");
        }

        var problema = ValidadorDocumentoIdentidad.Validar(
            tipo.Codigo, tipo.LongitudExacta, tipo.LongitudMaxima, tipo.SoloDigitos, documento);

        if (problema is not null)
        {
            throw new ReglaNegocioException(problema);
        }
    }

    /// <summary>
    /// Aparato al que pertenece el número, y si ese número todavía no está en su catálogo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Si la ficha o la fila declaran el aparato, <b>manda</b>, aunque el número exista en
    /// un solo aparato y sea otro: una fila que decía «14 en M-Z», con el catálogo teniendo
    /// solo el 14 de A-L, quedaba asignada al de A-L sin aviso, y sus marcaciones iban a
    /// otra persona.
    /// </para>
    /// <para>
    /// Sin aparato declarado solo se infiere cuando no hay nada entre qué elegir: el número
    /// existe en un único aparato de la planta, o —si hay que registrarlo— la planta tiene
    /// un único aparato. Con dos, elegir por el usuario sería adivinar a cuál de las dos
    /// personas que llevan ese número se le está asignando.
    /// </para>
    /// <para>
    /// Un número que no está en el catálogo se rechaza, salvo que la solicitud pida
    /// registrarlo: la ficha lo pide, porque quien la llena copia el número de la lista de
    /// usuarios del aparato.
    /// </para>
    /// </remarks>
    private async Task<(long EquipoId, bool FaltaEnCatalogo)> ResolverAparatoDelNumeroAsync(
        string idMarcador,
        long plantaId,
        long? equipoPedido,
        bool registrarSiFalta,
        CancellationToken cancelacion)
    {
        var candidatos = await catalogos
            .MarcadoresPorCodigoAsync(idMarcador, plantaId, cancelacion)
            .ConfigureAwait(false);

        if (equipoPedido is { } pedido)
        {
            var enElAparato = candidatos.FirstOrDefault(c => c.EquipoId == pedido);

            if (enElAparato is not null)
            {
                return (GarantizarActivo(enElAparato), false);
            }

            if (!registrarSiFalta)
            {
                throw new ReglaNegocioException(
                    candidatos.Count == 0
                        ? $"El identificador de marcador '{idMarcador}' no está registrado en el equipo " +
                          "indicado. Regístrelo en Catálogos → Marcadores."
                        : $"El identificador de marcador '{idMarcador}' no está registrado en el equipo " +
                          "indicado; en esta unidad existe en " +
                          $"{string.Join(", ", candidatos.Select(c => c.Equipo))}. Regístrelo en el " +
                          "equipo correcto o corrija el equipo de la fila.");
            }

            var aparatos = await AparatosDeLaPlantaAsync(plantaId, cancelacion).ConfigureAwait(false);

            return aparatos.Any(a => a.Id == pedido)
                ? (pedido, true)
                : throw new ReglaNegocioException(
                    "El aparato marcador indicado no pertenece a la unidad del trabajador o está " +
                    "dado de baja.");
        }

        if (candidatos.Count == 1)
        {
            return (GarantizarActivo(candidatos[0]), false);
        }

        if (candidatos.Count > 1)
        {
            throw new ReglaNegocioException(
                $"En esta unidad hay {candidatos.Count} marcadores con el código '{idMarcador}' " +
                $"({string.Join(", ", candidatos.Select(c => c.Equipo))}). Indique de cuál de " +
                "ellos es el trabajador: el código por sí solo identifica a personas distintas " +
                "en cada equipo.");
        }

        if (!registrarSiFalta)
        {
            throw new ReglaNegocioException(
                $"El identificador de marcador '{idMarcador}' no existe en el catálogo de esta " +
                "unidad. Regístrelo primero en Catálogos → Marcadores, indicando a qué equipo " +
                "pertenece.");
        }

        var deLaPlanta = await AparatosDeLaPlantaAsync(plantaId, cancelacion).ConfigureAwait(false);

        return deLaPlanta.Count switch
        {
            1 => (deLaPlanta[0].Id, true),
            0 => throw new ReglaNegocioException(
                "La unidad no tiene ningún aparato marcador registrado. Regístrelo en Equipos."),
            _ => throw new ReglaNegocioException(
                $"Indique en qué aparato está registrado el número '{idMarcador}': la unidad tiene " +
                $"{deLaPlanta.Count} ({string.Join(", ", deLaPlanta.Select(a => a.Nombre))}).")
        };

        long GarantizarActivo(MarcadorCatalogoDto marcador) =>
            marcador.Activo
                ? marcador.EquipoId
                : throw new ReglaNegocioException(
                    $"El marcador '{idMarcador}' del equipo {marcador.Equipo} está dado de baja " +
                    "y no puede asignarse.");
    }

    private async Task<List<EquipoOpcionDto>> AparatosDeLaPlantaAsync(long plantaId, CancellationToken cancelacion) =>
        [.. (await catalogos.EquiposActivosAsync(cancelacion).ConfigureAwait(false)).Where(e => e.PlantaId == plantaId)];

    /// <summary>
    /// Mantiene el vínculo laboral abierto alineado con la ficha.
    /// </summary>
    /// <remarks>
    /// Solo toca el periodo abierto. Los ya cerrados son historia y no se reescriben:
    /// corregir hacia atrás la fecha de ingreso de un vínculo terminado cambiaría el
    /// sustento de tareos ya pagados.
    /// </remarks>
    private static void SincronizarVinculoAbierto(Trabajador trabajador, string usuario)
    {
        var abiertos = trabajador.PeriodosLaborales.Where(p => p.EstaAbierto).ToList();

        if (abiertos.Count > 1)
        {
            throw new ReglaNegocioException(
                "El trabajador tiene más de un periodo laboral abierto.");
        }

        var abierto = abiertos.SingleOrDefault();

        if (abierto is null)
        {
            // Guardar datos administrativos de una persona cesada no es un reingreso.
            // Solo una ficha vigente sin historia (legacy) puede materializar el vínculo
            // que le falta; el reingreso requiere la operación explícita del dominio.
            if (trabajador.FechaCese is not null)
            {
                return;
            }

            trabajador.AbrirVinculo(usuario);
            return;
        }

        if (abierto.FechaIngreso == trabajador.FechaIngreso && abierto.EmpresaId == trabajador.EmpresaId)
        {
            return;
        }

        abierto.CorregirFechaIngreso(trabajador.FechaIngreso, usuario);
        abierto.EmpresaId = trabajador.EmpresaId;
        abierto.ModificadoPor = usuario;
    }

    /// <summary>
    /// Crea las asignaciones de marcador, turno y sueldo básico cuando cambian.
    /// </summary>
    /// <remarks>
    /// Sin fecha, turno y sueldo no se editan: se cierra la vigente y se abre una nueva,
    /// porque reescribirla reinterpretaría días ya ocurridos con datos que no regían
    /// entonces. El número de marcador admite corrección en sitio (ver
    /// <see cref="ReasignarMarcador"/>), y el turno con fecha registra la rotación el día en
    /// que ocurrió (ver <see cref="ReasignarTurno"/>).
    /// </remarks>
    /// <returns>
    /// Los días a los que el cambio de turno con fecha les cambia el turno, o nulo si no
    /// hubo cambio con fecha. Quien llama comprueba que ninguno caiga en un periodo cerrado.
    /// </returns>
    /// <summary>
    /// Deja la línea de tiempo del área consistente con el área que la ficha tiene ahora.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Misma mecánica que las otras vigencias: no se edita, se cierra la vigente y se abre
    /// otra. Sin esto, mover a alguien de área reescribía el pasado — un resumen de julio
    /// emitido en setiembre lo mostraba en el área que tiene ahora, y la columna <c>AREA</c>
    /// del tareo final cambiaba sola en un mes ya entregado a planilla.
    /// </para>
    /// <para>
    /// Una fecha igual o anterior al inicio de la vigente la <b>corrige en sitio</b>: el área
    /// estaba mal desde el principio y abrir otra dejaría una vigencia de cero días. Es el
    /// caso normal cuando se corrige una ficha el mismo día que se creó.
    /// </para>
    /// <para>
    /// ⚠️ No se cierra al cesar, a diferencia del marcador, el turno y el sueldo: aquellos se
    /// cierran para liberar el número y dejar de calcular, y el área no gobierna nada del
    /// cálculo. Dejarla abierta hace que el reporte del mes del cese siga resolviéndola.
    /// </para>
    /// </remarks>
    private static void SincronizarAreaVigente(
        Trabajador trabajador,
        long? areaId,
        DateOnly desde,
        string usuario)
    {
        if (areaId is not { } area)
        {
            return;
        }

        var vigente = trabajador.AsignacionesArea
            .Where(a => a.FechaFin is null)
            .OrderByDescending(a => a.FechaInicio)
            .FirstOrDefault();

        if (vigente is not null && vigente.AreaId == area)
        {
            return;
        }

        if (vigente is not null)
        {
            if (desde <= vigente.FechaInicio)
            {
                vigente.AreaId = area;
                vigente.ModificadoPor = usuario;
                return;
            }

            vigente.FechaFin = desde.AddDays(-1);
            vigente.ModificadoPor = usuario;
        }

        trabajador.AsignacionesArea.Add(new AsignacionArea
        {
            AreaId = area,
            FechaInicio = desde,
            CreadoPor = usuario
        });
    }

    private async Task<TramoAfectado?> AplicarAsignacionesAsync(
        Trabajador trabajador,
        GuardarTrabajadorRequest solicitud,
        long? equipoId,
        string usuario,
        CancellationToken cancelacion)
    {
        var hoy = DateOnly.FromDateTime(DateTime.Now);

        // equipoId lo resuelve ValidarAsync contra el catálogo, no llega del formulario sin
        // comprobar: es el aparato del marcador que se está asignando, y sin él la ingesta
        // no podría atribuir ninguna marcación de esta persona.
        if (!string.IsNullOrWhiteSpace(solicitud.IdMarcador) && equipoId is { } equipo)
        {
            ReasignarMarcador(
                trabajador, equipo, solicitud.IdMarcador.Trim(), solicitud.MarcadorVigenteDesde, hoy, usuario);
        }

        TramoAfectado? turnoAfecta = null;

        // Turno fijo o cuadrilla: van en la misma línea de tiempo, así que pasar de uno a
        // otro es un cambio de asignación como cualquier otro. Si llegan los dos, manda la
        // cuadrilla: el formulario envía siempre el turno fijo que tenía la persona, y exigir
        // vaciarlo para elegir una cuadrilla sería un paso manual que se olvida.
        var cuadrillaId = solicitud.CuadrillaId;
        var turnoId = cuadrillaId is null ? solicitud.TurnoId : null;

        if (cuadrillaId is { } grupo)
        {
            var desde = solicitud.TurnoVigenteDesde ?? InicioAsignacionCuadrilla(trabajador, hoy);
            var vinculo = trabajador.ObtenerPeriodoVigente(desde);
            var planta = vinculo?.AsignacionesPlanta.SingleOrDefault(p => p.EstaVigenteEn(desde));
            if (planta is null)
            {
                throw new ReglaNegocioException("El trabajador no tiene una unidad laboral en la fecha efectiva.");
            }

            await GarantizarAccesoTrabajadorAsync(planta.PlantaId, trabajador.Id, cancelacion).ConfigureAwait(false);
            await GarantizarCuadrillaDeLaPlantaAsync(grupo, planta.PlantaId, cancelacion).ConfigureAwait(false);
            await GarantizarAccesoCuadrillasOrigenAsync(
                    trabajador.AsignacionesTurno.Where(a => a.EstaVigenteEn(desde)), cancelacion)
                .ConfigureAwait(false);
            turnoAfecta = ReasignarCuadrillaEnVinculo(
                trabajador, grupo, desde, MenorFin(vinculo!.FechaCese, planta.FechaFin), usuario);
        }
        else if (turnoId is not null)
        {
            var desde = solicitud.TurnoVigenteDesde;
            if (desde is null && trabajador.AsignacionesTurno.Any(a => a.FechaFin is null && a.CuadrillaId.HasValue))
            {
                desde = InicioAsignacionCuadrilla(trabajador, hoy);
            }

            if (desde is { } turnoDesde)
            {
                turnoAfecta = ReasignarTurno(trabajador, turnoId, cuadrillaId, turnoDesde, usuario);
            }
            else
            {
                var inicioCambio = Reasignar(
                    trabajador,
                    trabajador.AsignacionesTurno,
                    a => a.Asigna(turnoId, cuadrillaId),
                    a =>
                    {
                        a.TurnoId = turnoId;
                        a.CuadrillaId = cuadrillaId;
                    },
                    desde => new AsignacionTurno { TurnoId = turnoId, CuadrillaId = cuadrillaId, FechaInicio = desde },
                    hoy,
                    usuario);
                if (inicioCambio is { } inicio)
                {
                    turnoAfecta = new TramoAfectado(inicio, null);
                }
            }
        }

        var tramoSolicitado = turnoAfecta ?? (turnoId is not null && solicitud.TurnoVigenteDesde is { } dia
            ? new TramoAfectado(dia, dia) : null);
        if (trabajador.Id != 0 && tramoSolicitado is { } tramo)
        {
            var visibles = await alcance.PlantasVisiblesAsync(cancelacion).ConfigureAwait(false);
            var plantas = trabajador.PeriodosLaborales
                .Where(p => p.FechaIngreso <= (tramo.Hasta ?? DateOnly.MaxValue)
                    && (p.FechaCese is null || p.FechaCese >= tramo.Desde))
                .SelectMany(p => p.AsignacionesPlanta)
                .Where(p => p.FechaInicio <= (tramo.Hasta ?? DateOnly.MaxValue)
                    && (p.FechaFin is null || p.FechaFin >= tramo.Desde)).ToList();
            if (visibles is not null && plantas.Any(p => !visibles.Contains(p.PlantaId)))
            {
                throw new ReglaNegocioException("El cambio de turno alcanza fechas fuera de su unidad autorizada.");
            }

            if (await repositorio.HayExcepcionTurnoAutorizadaAsync(
                    trabajador.Id, tramo.Desde, tramo.Hasta, turnoAfecta is null ? turnoId : null, cancelacion)
                .ConfigureAwait(false))
            {
                throw new ReglaNegocioException(
                    "El cambio alcanza una excepción de turno autorizada. Use la operación específica de sustitución de excepciones.");
            }

            if (turnoAfecta is not null)
            {
                await repositorio.ProtegerContinuidadExcepcionesAsync(
                    trabajador.Id, tramo.Desde, tramo.Hasta, turnoId, cuadrillaId, visibles, cancelacion)
                    .ConfigureAwait(false);
            }
        }

        if (solicitud.MontoSueldoBasico is { } sueldoBasico)
        {
            Reasignar(
                trabajador,
                trabajador.AsignacionesSueldo,
                a => a.SueldoBasicoMensual == sueldoBasico,
                a => a.SueldoBasicoMensual = sueldoBasico,
                desde => new AsignacionSueldo { SueldoBasicoMensual = sueldoBasico, FechaInicio = desde },
                hoy,
                usuario);
        }

        // Última palabra antes de guardar. Las tres asignaciones comparten mecánica, así
        // que comparten la comprobación: si alguna quedó solapada o con un rango imposible,
        // la actualización entera se rechaza en vez de dejar al trabajador con dos turnos
        // vigentes el mismo día.
        ValidadorVigencias.GarantizarLineaDeTiempoSana(trabajador.AsignacionesMarcador, "ID de marcador");
        ValidadorVigencias.GarantizarLineaDeTiempoSana(trabajador.AsignacionesTurno, "turno");
        ValidadorVigencias.GarantizarLineaDeTiempoSana(trabajador.AsignacionesSueldo, "sueldo básico");

        return turnoAfecta;
    }

    /// <summary>
    /// Días a los que un cambio les cambia el valor. <see cref="Hasta"/> nulo: de ahí en
    /// adelante.
    /// </summary>
    private sealed record TramoAfectado(DateOnly Desde, DateOnly? Hasta);

    private Task<bool> EjecutarCambioAsync(Func<Task> operacion, CancellationToken cancelacion) =>
        repositorio.EjecutarCambioLaboralAsync(async () =>
        {
            await operacion().ConfigureAwait(false);
            return true;
        }, cancelacion);

    private static DateOnly InicioAsignacionCuadrilla(Trabajador trabajador, DateOnly hoy)
    {
        var abierta = trabajador.AsignacionesTurno.SingleOrDefault(a => a.FechaFin is null);
        if (abierta is not null)
        {
            return abierta.FechaInicio > hoy ? abierta.FechaInicio : hoy.AddDays(1);
        }

        return trabajador.AsignacionesTurno.Count == 0 || trabajador.FechaIngreso > hoy ? trabajador.FechaIngreso : hoy;
    }

    private static DateOnly? MenorFin(DateOnly? primero, DateOnly? segundo) =>
        primero is null || segundo < primero ? segundo : primero;

    private async Task CerrarMembresiasDeOtraPlantaAsync(
        Trabajador trabajador,
        long nuevaPlantaId,
        DateOnly desde,
        string usuario,
        CancellationToken cancelacion)
    {
        foreach (var asignacion in trabajador.AsignacionesTurno.Where(a =>
                     a.CuadrillaId.HasValue && (a.FechaFin is null || a.FechaFin >= desde)))
        {
            var cuadrilla = await catalogos.CuadrillaPorIdAsync(asignacion.CuadrillaId!.Value, cancelacion)
                .ConfigureAwait(false)
                ?? throw new RecursoNoEncontradoException("la cuadrilla", asignacion.CuadrillaId.Value);
            if (cuadrilla.PlantaId == nuevaPlantaId)
            {
                continue;
            }

            if (asignacion.FechaInicio >= desde)
            {
                throw new ReglaNegocioException(
                    $"Hay una membresía incompatible desde el {asignacion.FechaInicio:dd/MM/yyyy}. " +
                    "Reasigne ese tramo en la ficha antes de trasladar al trabajador.");
            }

            asignacion.FechaFin = desde.AddDays(-1);
            asignacion.ModificadoPor = usuario;
        }
    }

    /// <summary>
    /// Asigna una cuadrilla dentro del vínculo que contiene la fecha efectiva, sin tocar una
    /// asignación de un reingreso posterior. El tramo nuevo conserva el final que ya tenía la
    /// asignación reemplazada o, si faltaba, termina con el vínculo histórico.
    /// </summary>
    private static TramoAfectado? ReasignarCuadrillaEnVinculo(
        Trabajador trabajador,
        long cuadrillaId,
        DateOnly desde,
        DateOnly? finMembresia,
        string usuario)
    {
        var asignaciones = trabajador.AsignacionesTurno;
        ValidadorVigencias.GarantizarLineaDeTiempoSana(asignaciones, "turno");
        var aplicable = asignaciones.SingleOrDefault(a => a.EstaVigenteEn(desde));

        if (aplicable is not null)
        {
            var finOriginal = aplicable.FechaFin;
            var fin = MenorFin(finOriginal, finMembresia);
            var hayCola = fin is { } ultimoDia && ultimoDia < DateOnly.MaxValue && fin != finOriginal;
            if (aplicable.Asigna(null, cuadrillaId))
            {
                if (!hayCola)
                {
                    return null;
                }

                aplicable.FechaFin = fin;
                aplicable.ModificadoPor = usuario;
                return new TramoAfectado(fin!.Value.AddDays(1), finOriginal);
            }

            if (aplicable.TurnoId.HasValue && aplicable.FechaInicio == aplicable.FechaFin)
            {
                throw new ReglaNegocioException("Hay una asignación individual de un día. Elija otra fecha para la cuadrilla.");
            }

            // Una asignación fija puede continuar después del límite laboral de la
            // membresía. Una cuadrilla de la planta anterior no se arrastra al otro lado.
            var turnoOriginal = aplicable.TurnoId;
            if (hayCola && turnoOriginal.HasValue)
            {
                asignaciones.Add(new AsignacionTurno
                {
                    TurnoId = turnoOriginal, FechaInicio = fin!.Value.AddDays(1),
                    FechaFin = finOriginal, CreadoPor = usuario
                });
            }

            if (aplicable.FechaInicio == desde)
            {
                aplicable.TurnoId = null;
                aplicable.CuadrillaId = cuadrillaId;
                aplicable.FechaFin = fin;
                aplicable.ModificadoPor = usuario;
            }
            else
            {
                aplicable.FechaFin = desde.AddDays(-1);
                aplicable.ModificadoPor = usuario;
                asignaciones.Add(new AsignacionTurno
                {
                    CuadrillaId = cuadrillaId, FechaInicio = desde, FechaFin = fin, CreadoPor = usuario
                });
            }

            return new TramoAfectado(desde, turnoOriginal.HasValue ? fin : finOriginal);
        }

        var siguiente = asignaciones
            .Where(a => a.FechaInicio > desde)
            .OrderBy(a => a.FechaInicio)
            .FirstOrDefault();
        var hasta = MenorFin(finMembresia, siguiente?.FechaInicio.AddDays(-1));

        asignaciones.Add(new AsignacionTurno
        {
            CuadrillaId = cuadrillaId,
            FechaInicio = desde,
            FechaFin = hasta,
            CreadoPor = usuario
        });
        return new TramoAfectado(desde, hasta);
    }

    /// <summary>
    /// Asigna el turno desde la fecha indicada: la rotación se registra el día en que
    /// ocurrió, aunque se anote después.
    /// </summary>
    /// <remarks>
    /// <para>
    /// La regla de intervalos es la misma de la programación masiva
    /// (<see cref="LineaDeTiempoTurno"/>), y la decisión de negocio también: <b>una corrección
    /// conserva las asignaciones posteriores</b>. «Desde esa fecha, ese turno» vale para el
    /// tramo que cubre la fecha —hasta donde terminaba—, nunca para lo que ya estaba
    /// programado después. Según dónde caiga la fecha:
    /// </para>
    /// <list type="bullet">
    /// <item><b>Dentro de una asignación con otro turno</b> (la vigente o una anterior): se
    /// parte en dos; el primer tramo termina el día previo y el segundo conserva el fin que
    /// tenía. Es la rotación cuando cae dentro de la vigente.</item>
    /// <item><b>En el inicio de una asignación con otro turno</b>: corrección en sitio, y la
    /// auditoría guarda el valor anterior.</item>
    /// <item><b>Con el mismo turno que ya rige ese día</b>: no cambia nada. Antes alargaba la
    /// asignación anterior para «retrasar» la rotación; hoy ese día ya tiene el turno pedido.</item>
    /// <item><b>En un hueco anterior a una asignación futura</b>: se llena solo hasta el día
    /// previo a esa, que no se toca.</item>
    /// </list>
    /// <para>
    /// Si lo que sigue pegado al tramo ya es del turno pedido, se adelanta su inicio en vez de
    /// dejar dos asignaciones consecutivas del mismo turno. Nunca se borra una fila: toda
    /// modificación queda en la bitácora con su valor anterior.
    /// </para>
    /// </remarks>
    /// <returns>Los días cuyo turno cambia, o nulo si no cambia ninguno.</returns>
    private static TramoAfectado? ReasignarTurno(
        Trabajador trabajador,
        long? turnoId,
        long? cuadrillaId,
        DateOnly desde,
        string usuario)
    {
        var asignaciones = trabajador.AsignacionesTurno;

        // Mismo criterio que Reasignar: un cesado sin asignación abierta no recibe una nueva.
        if (trabajador.FechaCese is not null && asignaciones.All(a => a.FechaFin is not null))
        {
            return null;
        }

        var plan = LineaDeTiempoTurno.Planear(asignaciones, turnoId, cuadrillaId, desde, trabajador.FechaIngreso);
        return LineaDeTiempoTurno.Aplicar(asignaciones, plan, turnoId, cuadrillaId, usuario)
            ? new TramoAfectado(plan.Desde, plan.Hasta)
            : null;
    }

    /// <summary>
    /// Rechaza un cambio de turno que alcance días de un periodo cerrado.
    /// </summary>
    /// <remarks>
    /// Un periodo cerrado no admite escrituras, y cambiar el turno de sus días es escribir
    /// en él aunque no se toque ningún tareo: el turno es con lo que se calcularía, y la
    /// ficha pasaría a decir algo distinto de lo que se pagó. Solo se comprueba el cambio
    /// con fecha: sin ella el turno cambia desde mañana, igual que antes.
    /// </remarks>
    private Task GarantizarPeriodosAbiertosAsync(TramoAfectado? tramo, CancellationToken cancelacion) =>
        tramo is null ? Task.CompletedTask : GarantizarPeriodosAbiertosAsync([tramo], cancelacion);

    private async Task GarantizarPeriodosAbiertosAsync(
        IEnumerable<TramoAfectado> cambios,
        CancellationToken cancelacion)
    {
        var tramos = cambios.ToList();
        if (tramos.Count == 0)
        {
            return;
        }

        var cerrados = (await periodos.ListarAsync(incluirInactivos: false, cancelacion).ConfigureAwait(false))
            .Where(p => !p.EstaAbierto
                        && tramos.Any(t => p.FechaFin >= t.Desde
                            && (t.Hasta is null || p.FechaInicio <= t.Hasta.Value)))
            .OrderBy(p => p.FechaInicio)
            .ToList();

        if (cerrados.Count == 0)
        {
            return;
        }

        var cuales = cerrados.Count == 1
            ? $"del periodo {cerrados[0].Codigo}, que está cerrado y no admite cambios"
            : $"de los periodos {string.Join(", ", cerrados.Select(p => p.Codigo))}, que están " +
              "cerrados y no admiten cambios";

        throw new ReglaNegocioException(
            $"El cambio de turno alcanzaría días {cuales}. Elija una fecha " +
            $"posterior al {cerrados[^1].FechaFin:dd/MM/yyyy}. Si debe corregir historia cerrada, siga el procedimiento F5.");
    }

    /// <summary>
    /// Asigna el número del aparato, con la fecha desde la que rige.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Es distinto de turno y sueldo porque el número decide <b>de quién es cada marcación</b>,
    /// y la marcación se atribuye al calcular con la asignación vigente en su fecha. Por eso
    /// la fecha la puede indicar quien llena la ficha, y hay tres casos:
    /// </para>
    /// <list type="bullet">
    /// <item><b>Primera asignación</b>: rige desde la fecha pedida o, sin fecha, desde el
    /// ingreso. Así las marcaciones ya cargadas de alguien que se registró tarde cuentan al
    /// recalcular.</item>
    /// <item><b>Corrección</b> (fecha igual o anterior al inicio del número vigente): el
    /// vigente estaba mal desde que empezó, así que se corrige en sitio —la auditoría guarda
    /// el valor anterior— y al recalcular sus marcaciones pasan a la persona correcta.</item>
    /// <item><b>Cambio</b> (fecha posterior, o sin fecha): el número vigente se cierra el día
    /// anterior y el nuevo rige desde esa fecha; lo anterior sigue siendo del número viejo.
    /// Sin fecha, el corte es hoy, igual que turno y sueldo.</item>
    /// </list>
    /// <para>
    /// Si el número no cambia, una fecha anterior solo adelanta su inicio: ya lo tenía
    /// desde antes. <see cref="ValidadorVigencias"/> rechaza después cualquier resultado que
    /// se cruce con una asignación anterior.
    /// </para>
    /// </remarks>
    private static void ReasignarMarcador(
        Trabajador trabajador,
        long equipoId,
        string idMarcador,
        DateOnly? desde,
        DateOnly hoy,
        string usuario)
    {
        var asignaciones = trabajador.AsignacionesMarcador;
        var vigente = asignaciones.FirstOrDefault(a => a.FechaFin is null);

        if (vigente is null)
        {
            // Mismo criterio que Reasignar: un cesado no recibe asignaciones nuevas.
            if (trabajador.FechaCese is not null)
            {
                return;
            }

            asignaciones.Add(new AsignacionMarcador
            {
                EquipoId = equipoId,
                IdMarcador = idMarcador,
                FechaInicio = desde ?? trabajador.FechaIngreso,
                CreadoPor = usuario
            });

            return;
        }

        if (vigente.EquipoId == equipoId && string.Equals(vigente.IdMarcador, idMarcador, StringComparison.Ordinal))
        {
            if (desde is { } antes && antes < vigente.FechaInicio)
            {
                vigente.FechaInicio = antes;
                vigente.ModificadoPor = usuario;
            }

            return;
        }

        // Sin fecha, un número que todavía no ha regido ni un día se corrige en sitio; si
        // ya rigió, el cambio corta hoy.
        var inicioDelCambio = desde ?? (vigente.FechaInicio > hoy ? vigente.FechaInicio : hoy.AddDays(1));

        if (inicioDelCambio <= vigente.FechaInicio)
        {
            vigente.EquipoId = equipoId;
            vigente.IdMarcador = idMarcador;
            vigente.FechaInicio = inicioDelCambio;
            vigente.ModificadoPor = usuario;
            return;
        }

        vigente.FechaFin = inicioDelCambio.AddDays(-1);
        vigente.ModificadoPor = usuario;

        asignaciones.Add(new AsignacionMarcador
        {
            EquipoId = equipoId,
            IdMarcador = idMarcador,
            FechaInicio = inicioDelCambio,
            CreadoPor = usuario
        });
    }

    /// <summary>
    /// Cierra la asignación vigente y abre una nueva cuando el valor cambia.
    /// </summary>
    /// <remarks>
    /// El corte es <b>hoy</b>: la vigente termina hoy y la nueva empieza mañana. Las
    /// asignaciones no se editan porque reinterpretarían marcaciones ya ocurridas.
    ///
    /// <para>Con una excepción, y es la que arregla un defecto real: una asignación que
    /// empieza <b>después de hoy</b> todavía no ha regido ni un solo día, así que no es
    /// historia y se corrige en sitio. Cerrarla «hoy» la dejaba con fecha de fin anterior a
    /// su fecha de inicio —un rango imposible— y eso es exactamente lo que pasaba al
    /// corregir dos veces el mismo día un turno recién cambiado, que es lo normal cuando
    /// alguien se equivoca de turno al preparar la rotación.</para>
    /// </remarks>
    private static DateOnly? Reasignar<T>(
        Trabajador trabajador,
        ICollection<T> asignaciones,
        Func<T, bool> conservaElMismoValor,
        Action<T> reescribirValor,
        Func<DateOnly, T> abrirDesde,
        DateOnly hoy,
        string usuario)
        where T : EntidadBase, IVigenciaPorFecha
    {
        var vigente = asignaciones.FirstOrDefault(a => a.FechaFin is null);

        if (vigente is null)
        {
            // Un trabajador cesado no recibe asignaciones nuevas: sus vigencias se cerraron
            // el día del cese. Reabrir una desde la fecha de ingreso —que es lo que hacía
            // guardar su ficha— generaba una asignación que solapaba con toda su historia.
            if (trabajador.FechaCese is not null)
            {
                return null;
            }

            var nueva = abrirDesde(trabajador.FechaIngreso);
            nueva.CreadoPor = usuario;
            asignaciones.Add(nueva);
            return nueva.FechaInicio;
        }

        if (conservaElMismoValor(vigente))
        {
            return null;
        }

        if (vigente.FechaInicio > hoy)
        {
            reescribirValor(vigente);
            vigente.ModificadoPor = usuario;
            return vigente.FechaInicio;
        }

        vigente.FechaFin = hoy;
        vigente.ModificadoPor = usuario;

        var siguiente = abrirDesde(hoy.AddDays(1));
        siguiente.CreadoPor = usuario;
        asignaciones.Add(siguiente);
        return siguiente.FechaInicio;
    }
}
