using System.Security.Cryptography;
using System.Text;
using static ControlMarcacion.Domain.Asistencia.Versiones.FormatoCanonico;

namespace ControlMarcacion.Domain.Asistencia.Versiones;

/// <summary>
/// Huella SHA-256 de <b>todo lo congelado</b> en una versión: cabecera, padrón, días y anexos.
/// </summary>
/// <remarks>
/// <para>
/// A diferencia de <see cref="HuellaContenido"/> —que cubre solo los resultados y es el contrato que
/// usa el comparador—, esta cubre cualquier valor guardado que el Excel histórico pueda mostrar:
/// los datos del padrón (documento, nombre, centro de costo, área…), las observaciones, el instante de
/// cálculo, los anexos y el alcance. Sirve para verificar que una versión guardada no cambió ni una
/// celda del libro que reproduce.
/// </para>
/// <para>
/// Incluye la <see cref="HuellaContenido"/> v1 (línea <c>C</c>) en vez de repetir sus campos: así el
/// contrato de aquella no se toca, y todo lo que ella ya cubre queda cubierto aquí.
/// No incluye los identificadores generados por la base ni las propias huellas guardadas.
/// </para>
/// <para>
/// ⚠️ Tampoco es la huella de las <b>entradas</b> del cálculo (programación, horarios, marcaciones,
/// justificaciones…): esa sigue sin existir hasta B3/F5-C.
/// </para>
/// <para>
/// Mismo formato que <see cref="HuellaContenido"/> (texto canónico UTF-8, campos separados por <c>|</c>,
/// ver <see cref="FormatoCanonico"/>); la primera línea es <see cref="Formato"/>.
/// </para>
/// </remarks>
public readonly record struct HuellaSnapshotVersion
{
    public const string Formato = "tareo-snapshot/v1";
    public const string FormatoConMovilidad = "tareo-snapshot/v2";

    private HuellaSnapshotVersion(string valor) => Valor = valor;

    /// <summary>SHA-256 en hexadecimal minúscula (64 caracteres).</summary>
    public string Valor { get; }

    public static HuellaSnapshotVersion De(VersionTareo version)
    {
        ArgumentNullException.ThrowIfNull(version);

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(TextoCanonico(version)));
        return new HuellaSnapshotVersion(Convert.ToHexStringLower(bytes));
    }

    public static string TextoCanonico(VersionTareo v)
    {
        ArgumentNullException.ThrowIfNull(v);

        var contenido = v.Contenido();
        var formato = contenido.TieneMovilidadCongelada ? FormatoConMovilidad : Formato;
        var texto = new StringBuilder(formato);

        // Cabecera: alcance, quién, cuándo y por qué.
        texto.Append("\nH|")
            .Append(Numero(v.PlantaId)).Append('|')
            .Append(Numero(v.PeriodoId)).Append('|')
            .Append(Numero(v.Numero)).Append('|')
            .Append(Texto(v.PlantaNombre)).Append('|')
            .Append(Texto(v.PeriodoCodigo)).Append('|')
            .Append(Texto(v.PeriodoNombre)).Append('|')
            .Append(Fecha(v.FechaInicio)).Append('|')
            .Append(Fecha(v.FechaFin)).Append('|')
            .Append(Texto(v.RazonSocial)).Append('|')
            .Append(Texto(v.NombreMes)).Append('|')
            .Append(Instante(v.ValidadaEn)).Append('|')
            .Append(Texto(v.ValidadaPor)).Append('|')
            .Append(Texto(v.Motivo)).Append('|')
            .Append(Instante(v.CalculoMasAntiguo)).Append('|')
            .Append(Numero(v.PendientesAutorizados)).Append('|')
            .Append(Texto(v.MotivoAutorizacion)).Append('|')
            .Append(Texto(v.VersionMotor));

        if (v.MontoMovilidadTotal is { } totalMovilidad)
        {
            texto.Append('|').Append(Importe(totalMovilidad));
        }

        // Los resultados: la huella de contenido v1, tal cual.
        texto.Append("\nC|").Append(contenido.Huella.Valor);

        // Padrón con los datos que muestra el Excel.
        foreach (var t in v.Trabajadores.OrderBy(t => t.TrabajadorId))
        {
            texto.Append("\nT|")
                .Append(Numero(t.TrabajadorId)).Append('|')
                .Append(Numero(t.Orden)).Append('|')
                .Append(Texto(t.Documento)).Append('|')
                .Append(Texto(t.ApellidosYNombres)).Append('|')
                .Append(Texto(t.Empresa)).Append('|')
                .Append(Texto(t.Planta)).Append('|')
                .Append(Texto(t.Centro)).Append('|')
                .Append(Texto(t.CentroCosto)).Append('|')
                .Append(Texto(t.DescripcionCeco)).Append('|')
                .Append(Texto(t.Area)).Append('|')
                .Append(Fecha(t.FechaIngreso)).Append('|')
                .Append(Fecha(t.FechaCese));

            if (t.MontoMovilidad is { } montoMovilidad)
            {
                texto.Append('|').Append(Importe(montoMovilidad));
            }
        }

        // Lo de cada día que NO es resultado: la explicación y cuándo se calculó.
        foreach (var d in v.Dias.OrderBy(d => d.TrabajadorId).ThenBy(d => d.Fecha))
        {
            texto.Append("\nO|")
                .Append(Numero(d.TrabajadorId)).Append('|')
                .Append(Fecha(d.Fecha)).Append('|')
                .Append(Texto(d.Observacion)).Append('|')
                .Append(Instante(d.CalculadoEn));
        }

        foreach (var a in v.Anexos.OrderBy(a => a.Tipo).ThenBy(a => a.Orden))
        {
            texto.Append("\nA|")
                .Append(Numero((int)a.Tipo)).Append('|')
                .Append(Numero(a.Orden)).Append('|')
                .Append(Numero(a.TrabajadorId)).Append('|')
                .Append(Texto(a.Mes)).Append('|')
                .Append(Texto(a.Empresa)).Append('|')
                .Append(Fecha(a.FechaInicio)).Append('|')
                .Append(Fecha(a.FechaFin)).Append('|')
                .Append(Numero(a.DiasEnElMes)).Append('|')
                .Append(Numero(a.Dias)).Append('|')
                .Append(Numero(a.DiasMesPeriodo)).Append('|')
                .Append(Numero(a.DiasMesSiguiente)).Append('|')
                .Append(Fecha(a.FechaRetorno)).Append('|')
                .Append(Texto(a.Contingencia)).Append('|')
                .Append(Texto(a.CentroAtencion)).Append('|')
                .Append(Texto(a.Observacion));
        }

        return texto.ToString();
    }

    public override string ToString() => Valor;
}
