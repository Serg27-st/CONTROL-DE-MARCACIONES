using ControlMarcacion.Domain.Comun;

namespace ControlMarcacion.Domain.Asistencia.Versiones;

/// <summary>
/// El contenido de una versión final del tareo de una planta y un periodo: el padrón y los días
/// calculados de cada trabajador. Una vez creado no cambia.
/// </summary>
/// <remarks>
/// <para>
/// El <b>padrón se declara aparte</b> de los días a propósito: un trabajador sin marcaciones
/// tiene igualmente sus días (falta, pendiente de validación, sin horario…) y por eso consta; y
/// uno que está en el padrón sin ningún día es una anomalía que se puede detectar
/// (<see cref="TrabajadoresSinDias"/>) en vez de pasar inadvertida.
/// </para>
/// <para>
/// Se rechaza al crear lo que dejaría el contenido ambiguo: un día repetido para el mismo
/// trabajador y fecha, o un día de alguien que no está en el padrón. La colección queda copiada y
/// ordenada de forma canónica (trabajador y luego fecha), así que ni el orden de entrada ni
/// modificar la lista original afectan al resultado.
/// </para>
/// </remarks>
public sealed record MovilidadTareoCongelada(long TrabajadorId, decimal Monto);

public sealed class ContenidoVersionTareo
{
    private ContenidoVersionTareo(
        IReadOnlyList<long> trabajadores,
        IReadOnlyList<DiaTareoCongelado> dias,
        IReadOnlyList<MovilidadTareoCongelada> movilidad,
        decimal? montoMovilidadTotal)
    {
        Trabajadores = trabajadores;
        Dias = dias;
        Movilidad = movilidad;
        MontoMovilidadTotal = montoMovilidadTotal;
    }

    /// <summary>Los trabajadores de la versión, sin repetir, ordenados por identificador.</summary>
    public IReadOnlyList<long> Trabajadores { get; }

    /// <summary>Los días congelados, ordenados por trabajador y fecha.</summary>
    public IReadOnlyList<DiaTareoCongelado> Dias { get; }

    public IReadOnlyList<MovilidadTareoCongelada> Movilidad { get; }

    public decimal? MontoMovilidadTotal { get; }

    public bool TieneMovilidadCongelada => MontoMovilidadTotal is not null;

    /// <summary>Miembros del padrón que no tienen ni un día: un tareo incompleto.</summary>
    public IReadOnlyList<long> TrabajadoresSinDias =>
        [.. Trabajadores.Except(Dias.Select(d => d.TrabajadorId))];

    /// <summary>Huella del contenido (ver <see cref="HuellaContenido"/>).</summary>
    public HuellaContenido Huella => HuellaContenido.De(this);

    /// <exception cref="ReglaNegocioException">Día repetido o día de un trabajador fuera del padrón.</exception>
    public static ContenidoVersionTareo Crear(
        IEnumerable<long> trabajadores,
        IEnumerable<DiaTareoCongelado> dias,
        IEnumerable<MovilidadTareoCongelada>? movilidad = null,
        decimal? montoMovilidadTotal = null)
    {
        ArgumentNullException.ThrowIfNull(trabajadores);
        ArgumentNullException.ThrowIfNull(dias);

        var padron = trabajadores.Distinct().Order().ToArray();
        var enPadron = padron.ToHashSet();

        var movilidadOrdenada = movilidad?.OrderBy(m => m.TrabajadorId).ToArray() ?? [];
        if ((movilidadOrdenada.Length == 0) != (montoMovilidadTotal is null))
        {
            throw new ReglaNegocioException(
                "La movilidad congelada exige importes por trabajador y total, o ninguno de ambos.");
        }

        if (movilidadOrdenada.Length > 0)
        {
            if (movilidadOrdenada.Length != padron.Length
                || movilidadOrdenada.Select(m => m.TrabajadorId).Distinct().Count() != padron.Length
                || movilidadOrdenada.Any(m => !enPadron.Contains(m.TrabajadorId)))
            {
                throw new ReglaNegocioException(
                    "La movilidad congelada debe contener exactamente un importe por trabajador del padrón.");
            }

            if (movilidadOrdenada.Any(m => m.Monto < 0m)
                || movilidadOrdenada.Sum(m => m.Monto) != montoMovilidadTotal)
            {
                throw new ReglaNegocioException(
                    "La movilidad congelada contiene importes negativos o no coincide con su total.");
            }
        }

        var ordenados = dias
            .OrderBy(d => d.TrabajadorId)
            .ThenBy(d => d.Fecha)
            .ToArray();

        for (var i = 0; i < ordenados.Length; i++)
        {
            var dia = ordenados[i];

            if (!enPadron.Contains(dia.TrabajadorId))
            {
                throw new ReglaNegocioException(
                    $"El día {dia.Fecha:dd/MM/yyyy} es de un trabajador que no está en el padrón de la versión.");
            }

            if (i > 0 && ordenados[i - 1].TrabajadorId == dia.TrabajadorId && ordenados[i - 1].Fecha == dia.Fecha)
            {
                throw new ReglaNegocioException(
                    $"El día {dia.Fecha:dd/MM/yyyy} aparece más de una vez para el mismo trabajador.");
            }

            if (dia.MinutosTrabajados < 0 || dia.MinutosOrdinarios < 0 || dia.MinutosExtra25 < 0
                || dia.MinutosExtra35 < 0 || dia.MinutosNocturnos < 0 || dia.MinutosExtra25Nocturnos < 0
                || dia.MinutosExtra35Nocturnos < 0 || dia.MinutosTardanza < 0 || dia.MinutosSalidaAnticipada < 0
                || dia.MarcacionesFueraVentana < 0 || dia.MinutosExtra100Nocturnos < 0)
            {
                throw new ReglaNegocioException(
                    $"El día {dia.Fecha:dd/MM/yyyy} trae minutos o conteos negativos.");
            }

            // Los nocturnos al 100 % son parte del tiempo trabajado (el motor además los acota a los nocturnos totales).
            if (dia.MinutosExtra100Nocturnos is { } cienNocturnos && cienNocturnos > dia.MinutosTrabajados)
            {
                throw new ReglaNegocioException(
                    $"El día {dia.Fecha:dd/MM/yyyy} trae más nocturnos al 100 % que minutos trabajados.");
            }
        }

        return new ContenidoVersionTareo(
            Array.AsReadOnly(padron),
            Array.AsReadOnly(ordenados),
            Array.AsReadOnly(movilidadOrdenada),
            montoMovilidadTotal);
    }
}
