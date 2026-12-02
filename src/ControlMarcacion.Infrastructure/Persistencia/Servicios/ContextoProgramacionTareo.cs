using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using ControlMarcacion.Domain.Catalogos;

namespace ControlMarcacion.Infrastructure.Persistencia.Servicios;

internal sealed record ContextoProgramacionTareo(
    int Formato, DateTime CalculadoEn, string CalculadoPor,
    ContextoJornadaTareo Propio, ContextoJornadaTareo Anterior, ContextoJornadaTareo Siguiente)
{
    private const int FormatoActual = 1;

    internal static ContextoProgramacionTareo Capturar(
        ProgramacionEfectiva propio, ProgramacionEfectiva anterior, ProgramacionEfectiva siguiente,
        DateTime calculadoEn = default, string usuario = "") => new(FormatoActual, calculadoEn, usuario,
            ContextoJornadaTareo.Capturar(propio), ContextoJornadaTareo.Capturar(anterior), ContextoJornadaTareo.Capturar(siguiente));

    internal string Serializar() => JsonSerializer.Serialize(this);

    internal static ContextoProgramacionTareo? Leer(string? json)
    {
        if (json is null)
        {
            return null;
        }

        try
        {
            var contexto = JsonSerializer.Deserialize<ContextoProgramacionTareo>(json);
            return contexto is { Formato: FormatoActual, Propio: not null, Anterior: not null, Siguiente: not null }
                ? contexto : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal bool CambioPropio(ContextoProgramacionTareo actual) => Propio.Firma != actual.Propio.Firma
        || Propio.EsRegimenRotativo != actual.Propio.EsRegimenRotativo
        || Propio.UmbralSabadoActivo != actual.Propio.UmbralSabadoActivo;

    internal bool CambioVecino(ContextoProgramacionTareo actual) =>
        (Anterior.Ventana != actual.Anterior.Ventana && (DependeDelAnterior() || actual.DependeDelAnterior()))
        || (Siguiente.Ventana != actual.Siguiente.Ventana && (DependeDelSiguiente() || actual.DependeDelSiguiente()));

    internal string FirmaEfectiva() => Huella(new
    {
        Formato, Propio.Firma,
        Anterior = DependeDelAnterior() ? Anterior.Ventana : null,
        Siguiente = DependeDelSiguiente() ? Siguiente.Ventana : null
    });

    private bool DependeDelAnterior() => DetectorTareosAfectados.DependeDelPrevio(
        Anterior.Parametros?.ComoTurno(), null, Propio.Parametros?.ComoTurno(), Anterior.Fecha);

    private bool DependeDelSiguiente() => DetectorTareosAfectados.DependeDelSiguiente(
        Propio.Parametros?.ComoTurno(), Siguiente.Parametros?.ComoTurno(), null, Siguiente.Fecha)
        || (Propio.Estado == EstadoProgramacionDiaria.DescansoProgramado
            && (Siguiente.Parametros is not null || Siguiente.Estado == EstadoProgramacionDiaria.ErrorConfiguracion));

    internal static string Huella<T>(T valor) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(valor)));
}

internal sealed record ContextoJornadaTareo(
    DateOnly Fecha, EstadoProgramacionDiaria Estado, bool Descanso, OrigenProgramacionEfectiva Origen,
    long? TurnoId, long? VersionId, long? AsignacionId, long? CuadrillaId, long? ProgramacionId, long? TramoId,
    long? ExcepcionId, long? SolicitudOrigenId, long? PeriodoLaboralId, long PlantaId, int? DiaDentroDelTramo,
    VigenciaProgramacionEfectiva? Vigencia, ParametrosJornadaTareo? Parametros, string Firma)
{
    internal VentanaJornadaTareo Ventana => new(Estado, Parametros?.HoraInicio, Parametros?.HoraFin, Parametros?.AnticipacionEntrada);

    // Los contextos guardados antes de F6 carecen de este campo y conservan false.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UmbralSabadoActivo { get; init; }

    // Origen y días aplicables ya están en los contextos persistidos. Compararlos con
    // la misma condición que usa el cálculo también cubre sábados y recuperación L–V.
    internal bool EsRegimenRotativo => Estado == EstadoProgramacionDiaria.Trabajo
        && Origen == OrigenProgramacionEfectiva.Cuadrilla && Parametros?.Dias == DiasSemana.Todos && !UmbralSabadoActivo;

    internal static ContextoJornadaTareo Capturar(ProgramacionEfectiva programa)
    {
        var parametros = programa.Turno is { } turno ? ParametrosJornadaTareo.De(turno) : null;
        var umbralSabadoActivo = programa.FechaJornada.DayOfWeek == DayOfWeek.Saturday
            && programa.Turno?.AplicaUmbralRefrigerioSabado() == true;
        var firma = ContextoProgramacionTareo.Huella(new
        {
            programa.Estado, programa.EsDescanso, programa.TurnoId,
            // Conserva la firma persistida. CambioPropio compara además el régimen de los otros días.
            DomingoRotativo = programa.FechaJornada.DayOfWeek == DayOfWeek.Sunday
                && programa.Origen == OrigenProgramacionEfectiva.Cuadrilla && parametros?.Dias == DiasSemana.Todos,
            Parametros = parametros is null ? null : parametros with
                { Dias = DiasSemana.Ninguno, UmbralRefrigerio = umbralSabadoActivo ? parametros.UmbralRefrigerio : null }
        });
        return new(programa.FechaJornada, programa.Estado, programa.EsDescanso, programa.Origen, programa.TurnoId,
            programa.VersionTurnoId, programa.AsignacionBase?.Id, programa.AsignacionBase?.CuadrillaId,
            programa.ProgramacionCuadrillaId, programa.TramoId, programa.ExcepcionId, programa.SolicitudOrigenId,
            programa.PeriodoLaboralId, programa.PlantaId, programa.DiaDentroDelTramo, programa.Vigencia, parametros, firma)
        {
            UmbralSabadoActivo = umbralSabadoActivo
        };
    }
}

internal sealed record VentanaJornadaTareo(EstadoProgramacionDiaria Estado, TimeOnly? Inicio, TimeOnly? Fin, int? Anticipacion);

internal sealed record ParametrosJornadaTareo(
    TimeOnly HoraInicio, TimeOnly HoraFin, int Refrigerio, TimeOnly? InicioRefrigerio, TimeOnly? FinRefrigerio,
    TimeOnly? UmbralRefrigerio, int Tolerancia, int AnticipacionEntrada, int AnticipacionSalida, int GraciaSalida,
    int JornadaOrdinaria, DiasSemana Dias)
{
    internal static ParametrosJornadaTareo De(Turno t) => new(t.HoraInicio, t.HoraFin, t.MinutosRefrigerio,
        t.HoraInicioRefrigerio, t.HoraFinRefrigerio, t.UmbralSalidaRefrigerio, t.MinutosTolerancia,
        t.MinutosAnticipacionEntrada, t.MinutosAnticipacionSalida, t.MinutosGraciaSalida, t.MinutosJornadaOrdinaria, t.DiasAplicables);

    internal Turno ComoTurno() => new()
    {
        HoraInicio = HoraInicio, HoraFin = HoraFin, MinutosAnticipacionEntrada = AnticipacionEntrada
    };
}
