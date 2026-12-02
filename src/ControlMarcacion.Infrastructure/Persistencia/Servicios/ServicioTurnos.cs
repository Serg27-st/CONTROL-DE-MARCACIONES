using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Infrastructure.Persistencia.Servicios;

internal sealed class ServicioTurnos(MarcacionDbContext contexto) : IServicioTurnos
{
    public async Task<IReadOnlyList<TurnoListaDto>> ListarAsync(
        bool incluirInactivos,
        CancellationToken cancelacion = default) =>
        await Proyectar(
                contexto.Turnos.AsNoTracking()
                    .Where(t => incluirInactivos || t.Activo)
                    .OrderBy(t => t.Codigo))
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);

    public async Task<TurnoListaDto?> ObtenerAsync(long id, CancellationToken cancelacion = default) =>
        await Proyectar(contexto.Turnos.AsNoTracking().Where(t => t.Id == id))
            .FirstOrDefaultAsync(cancelacion)
            .ConfigureAwait(false);

    public Task<long> GuardarAsync(
        GuardarTurnoRequest solicitud,
        string usuario,
        CancellationToken cancelacion = default) =>
        contexto.EjecutarEscrituraSqliteAsync(
            () => GuardarEnTransaccionAsync(solicitud, usuario, cancelacion),
            "guardaba el turno", cancelacion);

    private async Task<long> GuardarEnTransaccionAsync(
        GuardarTurnoRequest solicitud,
        string usuario,
        CancellationToken cancelacion)
    {
        ArgumentNullException.ThrowIfNull(solicitud);

        var codigo = solicitud.Codigo.Trim().ToUpperInvariant();
        var nombre = solicitud.Nombre.Trim();

        var repetido = await contexto.Turnos
            .AnyAsync(t => t.Codigo == codigo && t.Id != solicitud.Id, cancelacion)
            .ConfigureAwait(false);

        if (repetido)
        {
            throw new ReglaNegocioException($"Ya existe un turno con el código '{codigo}'.");
        }

        Turno turno;

        if (solicitud.Id is { } id)
        {
            turno = await contexto.Turnos
                .Include(t => t.PlantasHabilitadas)
                .FirstOrDefaultAsync(t => t.Id == id, cancelacion)
                .ConfigureAwait(false)
                ?? throw new RecursoNoEncontradoException("el turno", id);

            if (!solicitud.ActualizarConfiguracionRefrigerio
                && solicitud.HoraInicioRefrigerio is null && solicitud.HoraFinRefrigerio is null
                && solicitud.UmbralSalidaRefrigerio is null)
            {
                var desde = solicitud.RigeDesde ?? DateOnly.FromDateTime(DateTime.Now);
                var vigente = await contexto.VersionesTurno.AsNoTracking()
                    .Where(v => v.TurnoId == id && v.Activo && v.FechaInicio <= desde
                        && (v.FechaFin == null || v.FechaFin >= desde))
                    .OrderByDescending(v => v.FechaInicio)
                    .FirstOrDefaultAsync(cancelacion)
                    .ConfigureAwait(false);
                solicitud = solicitud with
                {
                    HoraInicioRefrigerio = vigente is null ? turno.HoraInicioRefrigerio : vigente.HoraInicioRefrigerio,
                    HoraFinRefrigerio = vigente is null ? turno.HoraFinRefrigerio : vigente.HoraFinRefrigerio,
                    UmbralSalidaRefrigerio = vigente is null ? turno.UmbralSalidaRefrigerio : vigente.UmbralSalidaRefrigerio
                };
            }

            turno.ModificadoPor = usuario;
        }
        else
        {
            turno = new Turno { CreadoPor = usuario };
            await contexto.Turnos.AddAsync(turno, cancelacion).ConfigureAwait(false);
        }

        Validar(solicitud);
        turno.Codigo = codigo;
        turno.Nombre = nombre;
        turno.HoraInicio = solicitud.HoraInicio;
        turno.HoraFin = solicitud.HoraFin;
        turno.MinutosRefrigerio = solicitud.MinutosRefrigerio;
        turno.HoraInicioRefrigerio = solicitud.HoraInicioRefrigerio;
        turno.HoraFinRefrigerio = solicitud.HoraFinRefrigerio;
        turno.UmbralSalidaRefrigerio = solicitud.UmbralSalidaRefrigerio;
        turno.MinutosTolerancia = solicitud.MinutosTolerancia;
        turno.MinutosAnticipacionEntrada = solicitud.MinutosAnticipacionEntrada;
        turno.MinutosAnticipacionSalida = solicitud.MinutosAnticipacionSalida;
        turno.MinutosGraciaSalida = solicitud.MinutosGraciaSalida;
        turno.MinutosJornadaOrdinaria = solicitud.MinutosJornadaOrdinaria;
        turno.DiasAplicables = solicitud.DiasAplicables;
        turno.Activo = solicitud.Activo;

        SincronizarPlantas(turno, solicitud.PlantasHabilitadas, usuario);

        await AjustarVigenciaDelHorarioAsync(turno, solicitud.RigeDesde, usuario, cancelacion)
            .ConfigureAwait(false);

        await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);

        return turno.Id;
    }

    /// <summary>
    /// Deja el historial de horarios del turno consistente con lo que se acaba de guardar,
    /// soportando correcciones retroactivas sobre vigencias históricas.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Es lo que impide que editar un turno reescriba el pasado. Antes, cambiar el horario de
    /// DIU en octubre y recalcular julio —por una justificación tardía, por un archivo que
    /// faltaba— recalculaba julio con el horario de octubre.
    /// </para>
    /// <para>
    /// El algoritmo busca la versión que <b>cubre</b> <c>rigeDesde</c> (no la que tiene
    /// <c>FechaFin == null</c>), de modo que una corrección retroactiva parta la vigencia
    /// histórica sin alterar los tramos anteriores ni las versiones posteriores:
    /// </para>
    /// <list type="bullet">
    ///   <item><c>rigeDesde == cubre.FechaInicio</c>: se corrige en sitio, sin partir nada.</item>
    ///   <item><c>rigeDesde &gt; cubre.FechaInicio</c>: se parte la vigencia — la cubre se cierra
    ///     el día previo y se inserta una nueva con el horario nuevo, conservando la
    ///     <c>FechaFin</c> original para no alterar lo que venía después.</item>
    /// </list>
    /// <para>
    /// Si la vigencia afectada abarca días de un periodo cerrado, se rechaza; si <c>rigeDesde</c>
    /// cae en el futuro o en el pasado y no reemplaza a la vigencia aplicable <b>hoy</b>, el
    /// contenido del <see cref="Turno"/> se restaura al horario de la versión vigente a la
    /// fecha de hoy, para que «lo que se edita en el catálogo» siga mostrando los valores en
    /// vigor y no una configuración histórica o futura.
    /// </para>
    /// </remarks>
    private async Task AjustarVigenciaDelHorarioAsync(
        Turno turno,
        DateOnly? rigeDesde,
        string usuario,
        CancellationToken cancelacion)
    {
        // Un turno recién creado no tiene pasado que proteger: su horario es el único que
        // tuvo, y se abre desde el origen para que valga también si se le asigna a alguien
        // con fecha retroactiva.
        if (turno.Id == 0)
        {
            turno.Versiones.Add(VersionTurno.De(turno, VersionTurno.VigenciaOriginal, usuario));
            return;
        }

        var versiones = await contexto.VersionesTurno
            .Where(v => v.TurnoId == turno.Id && v.Activo)
            .OrderBy(v => v.FechaInicio)
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);

        if (versiones.Count == 0)
        {
            // No había historial: se abre desde el origen con el horario que se acaba de
            // guardar, igual que para un turno nuevo.
            turno.Versiones.Add(VersionTurno.De(turno, VersionTurno.VigenciaOriginal, usuario));
            return;
        }

        var hoy = DateOnly.FromDateTime(DateTime.Now);
        var desde = rigeDesde ?? hoy;

        var cubre = versiones.FirstOrDefault(v =>
            v.FechaInicio <= desde && (v.FechaFin is null || v.FechaFin.Value >= desde));

        // Nada que cambiar en la versión que ya rige en 'desde'.
        if (cubre is not null && cubre.MismoHorarioQue(turno))
        {
            await SincronizarTurnoConVigenteHoyAsync(turno, versiones, hoy, cancelacion).ConfigureAwait(false);
            return;
        }

        await GarantizarPeriodosAbiertosAsync(desde, cancelacion).ConfigureAwait(false);

        if (cubre is null)
        {
            // Hueco (no debería ocurrir con contigüidad, pero si pasara, se abre desde allí
            // hasta donde empiece la siguiente — o sin cierre, si no hay siguiente).
            var siguiente = versiones.FirstOrDefault(v => v.FechaInicio > desde);
            var nueva = VersionTurno.De(turno, desde, usuario);
            nueva.FechaFin = siguiente is null ? null : siguiente.FechaInicio.AddDays(-1);
            turno.Versiones.Add(nueva);
        }
        else if (desde == cubre.FechaInicio)
        {
            // La corrección arranca exactamente donde arranca la vigencia: se reescribe
            // en sitio para no dejar una vigencia de cero días huérfana.
            cubre.TomarHorarioDe(turno);
            cubre.ModificadoPor = usuario;
        }
        else
        {
            // División de vigencia: el prefijo conserva el horario anterior, el sufijo pasa
            // a usar el nuevo. La FechaFin del sufijo preserva la de la vigencia original,
            // así que todo lo posterior (incluida la siguiente versión) queda intacto.
            var fechaFinOriginal = cubre.FechaFin;
            cubre.FechaFin = desde.AddDays(-1);
            cubre.ModificadoPor = usuario;

            var nueva = VersionTurno.De(turno, desde, usuario);
            nueva.FechaFin = fechaFinOriginal;
            turno.Versiones.Add(nueva);
        }

        await SincronizarTurnoConVigenteHoyAsync(turno, versiones, hoy, cancelacion).ConfigureAwait(false);
    }

    /// <summary>
    /// Deja el <see cref="Turno"/> (los valores "de hoy" que /Turnos muestra) consistente con
    /// la versión que cubre la fecha de hoy. Una edición retroactiva —o futura— no debe
    /// sobrescribir la configuración vigente hoy con una histórica.
    /// </summary>
    private static async Task SincronizarTurnoConVigenteHoyAsync(
        Turno turno,
        IReadOnlyList<VersionTurno> versionesPrevias,
        DateOnly hoy,
        CancellationToken cancelacion)
    {
        // Las recién añadidas aún no están en 'versionesPrevias' (están en turno.Versiones).
        // Se recalcula la vigente de hoy mirando ambas colecciones juntas.
        var todas = turno.Versiones
            .Concat(versionesPrevias.Where(v => !turno.Versiones.Contains(v)))
            .Where(v => v.Activo)
            .ToList();

        var vigenteHoy = todas.FirstOrDefault(v =>
            v.FechaInicio <= hoy && (v.FechaFin is null || v.FechaFin.Value >= hoy));

        if (vigenteHoy is null || vigenteHoy.MismoHorarioQue(turno))
        {
            return;
        }

        // La versión que rige hoy difiere de lo que acaba de quedar en Turno: se copia su
        // horario al Turno para preservar el invariante «Turno == versión abierta de hoy».
        turno.HoraInicio = vigenteHoy.HoraInicio;
        turno.HoraFin = vigenteHoy.HoraFin;
        turno.MinutosRefrigerio = vigenteHoy.MinutosRefrigerio;
        turno.HoraInicioRefrigerio = vigenteHoy.HoraInicioRefrigerio;
        turno.HoraFinRefrigerio = vigenteHoy.HoraFinRefrigerio;
        turno.UmbralSalidaRefrigerio = vigenteHoy.UmbralSalidaRefrigerio;
        turno.MinutosTolerancia = vigenteHoy.MinutosTolerancia;
        turno.MinutosAnticipacionEntrada = vigenteHoy.MinutosAnticipacionEntrada;
        turno.MinutosAnticipacionSalida = vigenteHoy.MinutosAnticipacionSalida;
        turno.MinutosGraciaSalida = vigenteHoy.MinutosGraciaSalida;
        turno.MinutosJornadaOrdinaria = vigenteHoy.MinutosJornadaOrdinaria;
        turno.DiasAplicables = vigenteHoy.DiasAplicables;

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <summary>
    /// Ningún periodo cerrado alcanza esa fecha. Cambiar el horario que rige en días ya
    /// cerrados los cambiaría al siguiente recálculo.
    /// </summary>
    private async Task GarantizarPeriodosAbiertosAsync(DateOnly desde, CancellationToken cancelacion)
    {
        var cerrados = await contexto.Periodos
            .AsNoTracking()
            .Where(p => p.Activo && p.Estado == EstadoPeriodo.Cerrado && p.FechaFin >= desde)
            .OrderBy(p => p.FechaInicio)
            .Select(p => new { p.Codigo, p.FechaFin })
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);

        if (cerrados.Count == 0)
        {
            return;
        }

        var cuales = cerrados.Count == 1
            ? $"del periodo {cerrados[0].Codigo}, que está cerrado y no admite cambios"
            : $"de los periodos {string.Join(", ", cerrados.Select(p => p.Codigo))}, que están " +
              "cerrados y no admiten cambios";

        throw new ReglaNegocioException(
            $"El cambio de horario alcanzaría días {cuales}. Indique que rige desde una fecha " +
            $"posterior al {cerrados[^1].FechaFin:dd/MM/yyyy}, o reabra el periodo indicando el motivo.");
    }

    public async Task CambiarEstadoAsync(
        long id,
        bool activo,
        string usuario,
        CancellationToken cancelacion = default)
    {
        var turno = await contexto.Turnos
            .FirstOrDefaultAsync(t => t.Id == id, cancelacion)
            .ConfigureAwait(false)
            ?? throw new RecursoNoEncontradoException("el turno", id);

        if (!activo)
        {
            // Desactivar un turno con asignaciones vigentes dejaría a esos trabajadores
            // sin horario contra el cual calcular, y el motor los reportaría como
            // "sin horario" el resto del periodo.
            var asignados = await contexto.AsignacionesTurno
                .CountAsync(a => a.TurnoId == id && a.FechaFin == null, cancelacion)
                .ConfigureAwait(false);

            if (asignados > 0)
            {
                throw new ReglaNegocioException(
                    $"No se puede desactivar el turno: hay {asignados} trabajador(es) con " +
                    "asignación vigente. Reasígnelos a otro turno primero.");
            }

            // Lo mismo para las cuadrillas: su ciclo seguiría asignando este turno.
            var cuadrillas = await contexto.TramosRotacion
                .Where(t => t.TurnoId == id && t.Programacion!.Activo && t.Programacion.FechaFin == null)
                .Select(t => t.Programacion!.Cuadrilla!.Nombre)
                .Distinct()
                .ToListAsync(cancelacion)
                .ConfigureAwait(false);

            if (cuadrillas.Count > 0)
            {
                throw new ReglaNegocioException(
                    $"No se puede desactivar el turno: forma parte del ciclo vigente de " +
                    $"{string.Join(", ", cuadrillas)}. Programe esas cuadrillas sin él primero.");
            }
        }

        turno.Activo = activo;
        turno.ModificadoPor = usuario;

        await contexto.SaveChangesAsync(cancelacion).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OpcionDto>> PlantasAsync(CancellationToken cancelacion = default) =>
        await contexto.Plantas.AsNoTracking()
            .Where(p => p.Activo)
            .OrderBy(p => p.Empresa!.RazonSocial).ThenBy(p => p.Nombre)
            .Select(p => new OpcionDto(p.Id, p.Empresa!.RazonSocial + " · " + p.Nombre))
            .ToListAsync(cancelacion)
            .ConfigureAwait(false);

    // ------------------------------------------------------------------

    /// <summary>
    /// Proyecta a DTO.
    /// </summary>
    /// <remarks>
    /// El filtrado y el ordenamiento van <b>antes</b> de llamar aquí, sobre la entidad.
    /// Ordenar sobre el DTO ya proyectado revienta la traducción a SQL, porque el DTO
    /// lleva colecciones materializadas con <c>ToList()</c> y EF no sabe ordenar eso.
    /// </remarks>
    private IQueryable<TurnoListaDto> Proyectar(IQueryable<Turno> consulta) =>
        consulta
            .Select(t => new TurnoListaDto(
                t.Id,
                t.Codigo,
                t.Nombre,
                t.HoraInicio,
                t.HoraFin,
                t.HoraFin <= t.HoraInicio,
                t.MinutosRefrigerio,
                t.MinutosTolerancia,
                t.MinutosAnticipacionEntrada,
                t.MinutosAnticipacionSalida,
                t.MinutosGraciaSalida,
                t.MinutosJornadaOrdinaria,
                t.DiasAplicables,
                t.PlantasHabilitadas.Select(tp => tp.Planta!.Nombre).ToList(),
                t.PlantasHabilitadas.Select(tp => tp.PlantaId).ToList(),
                t.Activo,
                contexto.AsignacionesTurno.Count(a => a.TurnoId == t.Id && a.FechaFin == null),
                t.HoraInicioRefrigerio,
                t.HoraFinRefrigerio,
                t.UmbralSalidaRefrigerio));

    private static void Validar(GuardarTurnoRequest solicitud)
    {
        if (solicitud.HoraInicio == solicitud.HoraFin)
        {
            throw new ReglaNegocioException(
                "La hora de inicio y la de fin no pueden ser iguales: el turno duraría cero minutos.");
        }

        var horario = new Turno
        {
            HoraInicio = solicitud.HoraInicio,
            HoraFin = solicitud.HoraFin,
            DiasAplicables = solicitud.DiasAplicables,
            MinutosRefrigerio = solicitud.MinutosRefrigerio,
            HoraInicioRefrigerio = solicitud.HoraInicioRefrigerio,
            HoraFinRefrigerio = solicitud.HoraFinRefrigerio,
            UmbralSalidaRefrigerio = solicitud.UmbralSalidaRefrigerio
        };
        var duracionBruta = horario.DuracionBrutaMinutos;
        if ((horario.ValidarVentanaRefrigerio() ?? horario.ValidarUmbralSalidaRefrigerio()) is { } errorRefrigerio)
        {
            throw new ReglaNegocioException(errorRefrigerio);
        }

        if (solicitud.MinutosRefrigerio >= duracionBruta)
        {
            throw new ReglaNegocioException(
                $"El refrigerio ({solicitud.MinutosRefrigerio} min) no puede ser mayor o igual " +
                $"que la duración del turno ({duracionBruta} min).");
        }

        // En un SAB con umbral, el refrigerio puede ser cero al completar el horario.
        var maximoJornada = solicitud.DiasAplicables == DiasSemana.Sabado && horario.AplicaUmbralRefrigerioSabado()
            ? duracionBruta
            : horario.DuracionEfectivaMinutos;
        if (solicitud.MinutosJornadaOrdinaria > maximoJornada)
        {
            throw new ReglaNegocioException(
                $"La jornada ordinaria ({solicitud.MinutosJornadaOrdinaria} min) no puede superar " +
                $"la duración efectiva del turno ({maximoJornada} min).");
        }

        // Si la ventana de entrada se estira más allá del punto medio, empieza a solaparse
        // con la ventana de salida y una misma marca podría clasificarse de dos formas.
        // Con turnos de 12 h esto solo salta con ventanas absurdas, pero en un turno corto
        // de 4 h una ventana de 2 h ya rompe el emparejamiento.
        var mitad = duracionBruta / 2;

        if (solicitud.MinutosAnticipacionEntrada >= mitad)
        {
            throw new ReglaNegocioException(
                $"La anticipación de entrada ({solicitud.MinutosAnticipacionEntrada} min) es demasiado " +
                $"amplia para un turno de {duracionBruta} min: se solaparía con la ventana de salida " +
                $"y una misma marcación podría tomarse como entrada o como salida. " +
                $"El máximo para este turno es {mitad - 1} min.");
        }

        if (solicitud.MinutosAnticipacionSalida >= mitad)
        {
            throw new ReglaNegocioException(
                $"La anticipación de salida ({solicitud.MinutosAnticipacionSalida} min) es demasiado " +
                $"amplia para un turno de {duracionBruta} min. El máximo para este turno es {mitad - 1} min.");
        }

        if (solicitud.DiasAplicables == DiasSemana.Ninguno)
        {
            throw new ReglaNegocioException("Debe indicar al menos un día en que aplica el turno.");
        }
    }

    /// <summary>
    /// Deja las plantas habilitadas igual a lo enviado: agrega las nuevas y quita las que
    /// ya no vienen. Una lista vacía significa que el turno aplica a todas las plantas.
    /// </summary>
    private void SincronizarPlantas(Turno turno, IReadOnlyList<long> plantas, string usuario)
    {
        var deseadas = plantas.Distinct().ToHashSet();

        var sobrantes = turno.PlantasHabilitadas
            .Where(tp => !deseadas.Contains(tp.PlantaId))
            .ToList();

        foreach (var sobrante in sobrantes)
        {
            turno.PlantasHabilitadas.Remove(sobrante);
            contexto.Remove(sobrante);
        }

        var existentes = turno.PlantasHabilitadas.Select(tp => tp.PlantaId).ToHashSet();

        foreach (var plantaId in deseadas.Where(p => !existentes.Contains(p)))
        {
            turno.PlantasHabilitadas.Add(new TurnoPlanta
            {
                PlantaId = plantaId,
                Activo = true,
                CreadoPor = usuario
            });
        }
    }
}
