using ControlMarcacion.Domain.Comun;

namespace ControlMarcacion.Domain.Catalogos;

public enum ModalidadProgramacionCuadrilla
{
    Finita = 0,
    Automatica = 1
}

public enum TipoVigenciaProgramacionCuadrilla
{
    Habitual = 0,
    Temporal = 1,
    Retorno = 2
}

public enum TipoTramoRotacion
{
    Trabajo = 1,
    Descanso = 2
}

public enum EstadoProgramacionDiaria
{
    Trabajo = 1,
    DescansoProgramado = 2,
    SinProgramacion = 3,
    ErrorConfiguracion = 4
}

/// <summary>Resultado explícito de resolver una programación para un día.</summary>
public sealed record ResultadoProgramacionDiaria(
    EstadoProgramacionDiaria Estado,
    long? TurnoId,
    long? ProgramacionId,
    long? TramoId,
    int? DiaDentroDelTramo,
    string? Error = null);

/// <summary>Secuencia de trabajo y descansos de una cuadrilla.</summary>
public class ProgramacionCuadrilla : EntidadBase, IVigenciaPorFecha
{
    public long CuadrillaId { get; set; }

    public Cuadrilla? Cuadrilla { get; set; }

    public DateOnly FechaInicio { get; set; }

    /// <summary>Último día de vigencia, si se establece.</summary>
    public DateOnly? FechaFin { get; set; }

    public ModalidadProgramacionCuadrilla Modalidad { get; set; }

    public TipoVigenciaProgramacionCuadrilla TipoVigencia { get; set; }

    public long? ProgramacionOrigenId { get; set; }

    public ProgramacionCuadrilla? ProgramacionOrigen { get; set; }

    /// <summary>Día en que empieza el primer tramo.</summary>
    public DateOnly FechaAncla { get; set; }

    public ICollection<TramoRotacion> Tramos { get; set; } = [];

    public int DiasDelCiclo => Tramos.Sum(t => t.Dias);

    public bool EstaVigenteEn(DateOnly fecha) =>
        Activo && fecha >= FechaInicio && (FechaFin is null || fecha <= FechaFin.Value);

    public IReadOnlyList<TramoRotacion> TramosOrdenados() => [.. Tramos.OrderBy(t => t.Orden)];

    /// <summary>Determina si cada posición del patrón representa el mismo tipo de tramo.</summary>
    public bool TieneMismaEstructura(ProgramacionCuadrilla otra) =>
        Modalidad == otra.Modalidad
        && TramosOrdenados().Select(t => (t.Tipo, t.Dias))
            .SequenceEqual(otra.TramosOrdenados().Select(t => (t.Tipo, t.Dias)));

    /// <summary>Valida la estructura completa sin degradar combinaciones inválidas.</summary>
    public string? ErrorDeConfiguracion()
    {
        if (Modalidad is not (ModalidadProgramacionCuadrilla.Finita or ModalidadProgramacionCuadrilla.Automatica))
        {
            return "La modalidad de programación no es válida.";
        }

        var tramos = TramosOrdenados();

        if (tramos.Count == 0)
        {
            return "La programación no contiene tramos.";
        }

        if (tramos.Any(t => t.Orden <= 0)
            || tramos.Select(t => t.Orden).Distinct().Count() != tramos.Count)
        {
            return "Los tramos deben tener un orden positivo y único.";
        }

        foreach (var tramo in tramos)
        {
            if (tramo.ErrorDeConfiguracion() is { } error)
            {
                return $"Tramo {tramo.Orden}: {error}";
            }
        }

        var finEsperado = (long)FechaAncla.DayNumber + DiasDelCiclo - 1;
        if (Modalidad == ModalidadProgramacionCuadrilla.Finita
            && FechaFin is { } fechaFin && fechaFin.DayNumber > finEsperado)
        {
            return $"La fecha fin no puede superar {DateOnly.FromDayNumber((int)finEsperado):dd/MM/yyyy}, " +
                "último día de la secuencia.";
        }

        return null;
    }

    public ResultadoProgramacionDiaria ResolverEn(DateOnly fecha)
    {
        if (ErrorDeConfiguracion() is { } error)
        {
            return new(EstadoProgramacionDiaria.ErrorConfiguracion, null, Id, null, null, error);
        }

        var tramos = TramosOrdenados();
        if (TramoEnVigencia(fecha, tramos, DiasDelCiclo) is { } resuelto)
        {
            var (tramo, posicion) = resuelto;
            return tramo.Tipo == TipoTramoRotacion.Descanso
                ? new(EstadoProgramacionDiaria.DescansoProgramado, null, Id, tramo.Id, posicion)
                : new(EstadoProgramacionDiaria.Trabajo, tramo.TurnoId, Id, tramo.Id, posicion);
        }

        return new(EstadoProgramacionDiaria.SinProgramacion, null, Id, null, null);
    }

    /// <summary>Compatibilidad para consumidores que requieren el tramo material.</summary>
    public (TramoRotacion Tramo, int DiaDentroDelTramo) TramoEn(DateOnly fecha)
    {
        if (ErrorDeConfiguracion() is { } error)
        {
            throw new ReglaNegocioException(error);
        }

        return TramoEnVigencia(fecha, TramosOrdenados(), DiasDelCiclo)
            ?? throw new ReglaNegocioException("La fecha está fuera de la secuencia programada.");
    }

    private (TramoRotacion Tramo, int DiaDentroDelTramo)? TramoEnVigencia(
        DateOnly fecha, IReadOnlyList<TramoRotacion> tramos, int diasDelCiclo)
    {
        var posicion = fecha.DayNumber - FechaAncla.DayNumber;
        if (!EstaVigenteEn(fecha) || posicion < 0
            || (Modalidad == ModalidadProgramacionCuadrilla.Finita && posicion >= diasDelCiclo))
        {
            return null;
        }

        posicion %= diasDelCiclo;
        foreach (var tramo in tramos)
        {
            if (posicion < tramo.Dias)
            {
                return (tramo, posicion);
            }

            posicion -= tramo.Dias;
        }

        throw new InvalidOperationException("No se encontró el tramo resuelto.");
    }

    /// <summary>Turno laboral del día; nulo para descanso o fuera de programación.</summary>
    public long? TurnoEn(DateOnly fecha)
    {
        var resultado = ResolverEn(fecha);
        return resultado.Estado switch
        {
            EstadoProgramacionDiaria.Trabajo => resultado.TurnoId,
            EstadoProgramacionDiaria.DescansoProgramado or EstadoProgramacionDiaria.SinProgramacion => null,
            _ => throw new ReglaNegocioException(resultado.Error ?? "La programación es inválida.")
        };
    }

    public IReadOnlyList<(DateOnly Fecha, long TurnoId)> ProximosCambios(DateOnly desde, int cantidad)
    {
        var cambios = new List<(DateOnly, long)>();
        if (!Activo || cantidad <= 0 || ErrorDeConfiguracion() is not null)
        {
            return cambios;
        }

        var tramos = TramosOrdenados();
        var dias = DiasDelCiclo;
        var anterior = TramoEnVigencia(desde, tramos, dias)?.Tramo.TurnoId;
        var inicio = Math.Max(desde.DayNumber + 1, Math.Max(FechaInicio.DayNumber, FechaAncla.DayNumber));
        long fin = (FechaFin ?? DateOnly.MaxValue).DayNumber;
        if (Modalidad == ModalidadProgramacionCuadrilla.Finita)
        {
            fin = Math.Min(fin, (long)FechaAncla.DayNumber + dias - 1);
        }
        else if (tramos.All(t => t.TurnoId == tramos[0].TurnoId))
        {
            // Una secuencia constante puede empezar, pero no cambia al repetirse.
            fin = Math.Min(fin, inicio);
        }

        for (long dia = inicio; dia <= fin && cambios.Count < cantidad;)
        {
            var fecha = DateOnly.FromDayNumber((int)dia);
            var (tramo, posicion) = TramoEnVigencia(fecha, tramos, dias)!.Value;
            if (tramo.TurnoId is { } turno && turno != anterior)
            {
                cambios.Add((fecha, turno));
            }

            anterior = tramo.TurnoId;
            dia += tramo.Dias - posicion;
        }

        return cambios;
    }
}

/// <summary>Tramo laboral o descanso explícito dentro de una secuencia.</summary>
public class TramoRotacion : EntidadBase
{
    public long ProgramacionId { get; set; }

    public ProgramacionCuadrilla? Programacion { get; set; }

    public int Orden { get; set; }

    public TipoTramoRotacion Tipo { get; set; } = TipoTramoRotacion.Trabajo;

    public long? TurnoId { get; set; }

    public Turno? Turno { get; set; }

    public int Dias { get; set; }

    public string? ErrorDeConfiguracion()
    {
        if (Dias <= 0)
        {
            return "la duración debe ser mayor que cero.";
        }

        return Tipo switch
        {
            TipoTramoRotacion.Trabajo when TurnoId is null => "un tramo de trabajo requiere turno.",
            TipoTramoRotacion.Descanso when TurnoId is not null => "un descanso no puede tener turno.",
            TipoTramoRotacion.Descanso when Dias != 1 =>
                "un descanso programado debe durar exactamente un día.",
            TipoTramoRotacion.Trabajo or TipoTramoRotacion.Descanso => null,
            _ => "el tipo de tramo no es válido."
        };
    }

    public void Validar()
    {
        if (Orden <= 0)
        {
            throw new ReglaNegocioException("El orden del tramo debe ser positivo.");
        }

        if (ErrorDeConfiguracion() is { } error)
        {
            throw new ReglaNegocioException($"Tramo {Orden}: {error}");
        }
    }
}
