using ControlMarcacion.Domain.Comun;

namespace ControlMarcacion.Domain.Catalogos;

public enum TipoDerivacionCuadrilla
{
    PorcionConservada = 1,
    Sustituye = 2,
    RetornoReconstruido = 3
}

public sealed class SustitucionTemporalCuadrilla : EntidadBase
{
    public long CuadrillaId { get; set; }
    public DateOnly Desde { get; set; }
    public DateOnly Hasta { get; set; }
    public List<DerivacionProgramacionCuadrilla> Derivaciones { get; set; } = [];
    public List<ImpactoSustitucionCuadrilla> Impactos { get; set; } = [];
}

public sealed class DerivacionProgramacionCuadrilla
{
    public long SustitucionId { get; set; }
    public SustitucionTemporalCuadrilla Sustitucion { get; set; } = null!;
    public long FuenteId { get; set; }
    public ProgramacionCuadrilla Fuente { get; set; } = null!;
    public long ResultanteId { get; set; }
    public ProgramacionCuadrilla Resultante { get; set; } = null!;
    public TipoDerivacionCuadrilla Tipo { get; set; }
    public DateTime? UltimoCambioOrdinarioFuente { get; set; }
}

public sealed class ImpactoSustitucionCuadrilla
{
    public long SustitucionId { get; set; }
    public SustitucionTemporalCuadrilla Sustitucion { get; set; } = null!;
    public long TrabajadorId { get; set; }
    public DateOnly Desde { get; set; }
    public DateOnly Hasta { get; set; }
    public string Antes { get; set; } = null!;
    public string Despues { get; set; } = null!;
    public bool PorContinuidad { get; set; }
}
