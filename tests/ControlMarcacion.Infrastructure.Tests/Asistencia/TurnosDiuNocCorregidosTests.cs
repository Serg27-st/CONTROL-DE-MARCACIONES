using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Infrastructure.Persistencia;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Asistencia;

/// <summary>
/// Configuración definitiva de DIU y NOC aprobada por GCA el 06/11/2026: horarios
/// 07:00–17:21 / 19:00–05:21, refrigerio 45 min, jornada ordinaria 576 min, tolerancia 0.
/// </summary>
/// <remarks>
/// <para>
/// Se verifica contra la semilla real (SQLite en memoria con <c>EnsureCreated</c>): la
/// versión corregida de los dos turnos debe estar abierta desde 06/11/2026, la versión
/// histórica cerrada el 05/11/2026 y los resultados del motor coincidir con los límites
/// aprobados (jornada neta 576, umbral HE de 15 min inclusive, nada de redondeo).
/// </para>
/// <para>
/// Las asserciones usan fechas 06/11/2026 y siguientes para forzar el uso de la versión
/// corregida; la versión histórica, con otro horario y 480 min de jornada, se prueba
/// aparte para dejar explícito que el pasado no cambió.
/// </para>
/// </remarks>
public sealed class TurnosDiuNocCorregidosTests : IDisposable
{
    private readonly SqliteConnection conexion;
    private readonly MarcacionDbContext contexto;

    public TurnosDiuNocCorregidosTests()
    {
        conexion = new SqliteConnection("DataSource=:memory:");
        conexion.Open();
        contexto = new MarcacionDbContext(new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseSqlite(conexion).Options);
        contexto.Database.EnsureCreated();
    }

    public void Dispose()
    {
        contexto.Dispose();
        conexion.Dispose();
    }

    // DIU_01 ----------------------------------------------------------

    [Fact]
    public void DIU_01_la_version_corregida_rige_desde_06_11_2026()
    {
        var diu = ResolverVigente(turnoId: 1, fecha: new DateOnly(2026, 11, 6));

        diu.HoraInicio.ShouldBe(new TimeOnly(7, 0));
        diu.HoraFin.ShouldBe(new TimeOnly(17, 21));
        diu.MinutosRefrigerio.ShouldBe(45);
        diu.MinutosJornadaOrdinaria.ShouldBe(576);
        diu.MinutosTolerancia.ShouldBe(0);
        diu.DiasAplicables.ShouldBe(DiasSemana.LunesASabado);
    }

    // DIU_02 ----------------------------------------------------------

    [Fact]
    public void DIU_02_la_version_historica_queda_cerrada_el_05_11_2026()
    {
        var historico = ResolverVigente(turnoId: 1, fecha: new DateOnly(2026, 7, 1));

        historico.HoraFin.ShouldBe(new TimeOnly(17, 22));
        historico.MinutosJornadaOrdinaria.ShouldBe(480);
        historico.MinutosRefrigerio.ShouldBe(0);
    }

    // DIU_03 ----------------------------------------------------------

    /// <summary>
    /// La jornada declarada 07:00–17:21 con 45 min de refrigerio = 621 brutos − 45 = 576
    /// minutos efectivos, justo <see cref="VersionTurno.MinutosJornadaOrdinaria"/>. El reparto
    /// no reconoce HE: el exceso sobre el fin teórico es cero.
    /// </summary>
    [Fact]
    public void DIU_03_la_jornada_declarada_rinde_576_minutos_sin_sobretiempo()
    {
        var diu = ResolverVigente(1, new DateOnly(2026, 11, 6));
        var fecha = new DateOnly(2026, 11, 6);   // viernes
        var resultado = CalcularJornada(
            fecha, diu,
            fecha.ToDateTime(new TimeOnly(7, 0)),
            fecha.ToDateTime(new TimeOnly(17, 21)));

        resultado.MinutosTrabajados.ShouldBe(576);
        resultado.MinutosOrdinarios.ShouldBe(576);
        resultado.MinutosExtra25.ShouldBe(0);
        resultado.MinutosExtra35.ShouldBe(0);
        resultado.MinutosTardanza.ShouldBe(0);
        resultado.MinutosSalidaAnticipada.ShouldBe(0);
        resultado.Estado.ShouldBe(EstadoTareo.Puntual);
    }

    // DIU_04 ----------------------------------------------------------

    /// <summary>
    /// GCA aprobó ampliar la ventana de entrada DIU a 45 min desde el 06/11/2026
    /// (06:15–07:00). Una marcación dentro de la ventana no genera HE y la jornada se
    /// computa desde 07:00. La versión histórica conserva 15 min para no reescribir el
    /// pasado.
    /// </summary>
    [Fact]
    public void DIU_04_entrada_dentro_de_la_ventana_de_45_min_no_genera_HE()
    {
        var diu = ResolverVigente(1, new DateOnly(2026, 11, 6));
        diu.MinutosAnticipacionEntrada.ShouldBe(45);
        diu.InicioVentanaEntrada.ShouldBe(new TimeOnly(6, 15));

        var fecha = new DateOnly(2026, 11, 6);
        var resultado = CalcularJornada(
            fecha, diu,
            fecha.ToDateTime(new TimeOnly(6, 20)),
            fecha.ToDateTime(new TimeOnly(17, 21)));

        resultado.EntradaReal.ShouldBe(fecha.ToDateTime(new TimeOnly(6, 20)));
        resultado.MinutosExtra25.ShouldBe(0);
        resultado.MinutosExtra35.ShouldBe(0);
        resultado.MinutosOrdinarios.ShouldBe(576);
        resultado.Observacion.ShouldContain("se computa desde la hora del turno");
    }

    /// <summary>
    /// La versión histórica de DIU (&lt; 06/11/2026) conserva la ventana de 15 min: 06:30
    /// cae fuera y entrar a esa hora en octubre de 2026 no era una entrada anticipada.
    /// </summary>
    [Fact]
    public void DIU_04b_la_version_historica_conserva_15_min_de_anticipacion()
    {
        var historico = ResolverVigente(1, new DateOnly(2026, 10, 1));
        historico.MinutosAnticipacionEntrada.ShouldBe(15);
        historico.InicioVentanaEntrada.ShouldBe(new TimeOnly(6, 45));
    }

    /// <summary>
    /// NOC mantiene 15 min de anticipación tanto en su versión histórica como en la
    /// corregida: ampliar DIU no debe propagarse al nocturno.
    /// </summary>
    [Fact]
    public void DIU_04c_NOC_conserva_su_ventana_de_15_min_tras_la_ampliacion_de_DIU()
    {
        var nocCorregido = ResolverVigente(2, new DateOnly(2026, 11, 6));
        var nocHistorico = ResolverVigente(2, new DateOnly(2026, 7, 1));

        nocCorregido.MinutosAnticipacionEntrada.ShouldBe(15);
        nocHistorico.MinutosAnticipacionEntrada.ShouldBe(15);
    }

    // DIU_VENTANA_01..07 ---------------------------------------------
    // Barrido completo de la nueva ventana ampliada. Cada punto cumple exactamente lo que
    // el requisito pide: fuera antes de 06:15, dentro desde 06:15 y tolerancia 0 para
    // 07:01 (truncación a minuto entero, misma precisión que usa el motor).

    public static TheoryData<TimeOnly, bool, int, int> PuntosVentanaDiu => new()
    {
        // Hora de la marca, ¿cae dentro de la ventana?, tardanza esperada, HE esperada.
        { new TimeOnly(6, 14, 59), false, 0, 0 },
        { new TimeOnly(6, 15,  0), true,  0, 0 },
        { new TimeOnly(6, 24, 25), true,  0, 0 },
        { new TimeOnly(6, 33, 38), true,  0, 0 },
        { new TimeOnly(6, 59, 59), true,  0, 0 },
        { new TimeOnly(7,  0,  0), true,  0, 0 },
        { new TimeOnly(7,  1,  0), true,  1, 0 },
    };

    [Theory]
    [MemberData(nameof(PuntosVentanaDiu))]
    public void DIU_VENTANA_la_marca_mantiene_su_precision_y_el_computo_arranca_a_las_0700(
        TimeOnly horaDeLaMarca, bool dentroDeLaVentana, int tardanzaEsperada, int heEsperada)
    {
        var diu = ResolverVigente(1, new DateOnly(2026, 11, 6));

        // Clasificación por ventana: lo que decide la atribución y la bandera "fuera de
        // turno" en ServicioCalculoTareo. 06:14:59 queda fuera, 06:15:00 queda dentro.
        var inicioVentana = diu.InicioVentanaEntrada;                // 06:15:00
        (horaDeLaMarca >= inicioVentana).ShouldBe(dentroDeLaVentana);

        var fecha = new DateOnly(2026, 11, 6);                        // viernes L–S
        var entrada = fecha.ToDateTime(horaDeLaMarca);
        var resultado = CalcularJornada(
            fecha, diu, entrada, fecha.ToDateTime(new TimeOnly(17, 21)));

        // 1) La hora original del marcador se conserva, incluidos los segundos.
        resultado.EntradaReal.ShouldBe(entrada);
        resultado.EntradaReal!.Value.Second.ShouldBe(horaDeLaMarca.Second);

        // 2) Dentro de la ventana no se genera HE: el cómputo arranca a las 07:00.
        resultado.MinutosExtra25.ShouldBe(heEsperada);
        resultado.MinutosExtra35.ShouldBe(0);

        // 3) Tardanza según la precisión del motor (minuto entero, truncado). 07:01 → 1.
        resultado.MinutosTardanza.ShouldBe(tardanzaEsperada);

        // 4) Ordinarios: 576 cuando la jornada arranca en 07:00; 575 cuando 07:01 recorta
        //    el inicio del cómputo en 1 minuto (sigue sin HE). El refrigerio escalar se
        //    descuenta una sola vez; no se inventa sobretiempo por los 45 min previos.
        if (tardanzaEsperada == 0)
        {
            resultado.MinutosOrdinarios.ShouldBe(576);
        }
        else
        {
            resultado.MinutosOrdinarios.ShouldBe(575);
        }
    }

    // DIU_05 ----------------------------------------------------------

    /// <summary>
    /// Umbral de reconocimiento HE: 14 min sobre el fin teórico (17:21 → 17:35) <b>no</b> se
    /// reconocen; 15 min (17:36) sí, y se separan limpiamente desde la salida teórica.
    /// </summary>
    [Fact]
    public void DIU_05_umbral_HE_14_min_no_reconoce_15_si()
    {
        var diu = ResolverVigente(1, new DateOnly(2026, 11, 6));
        var fecha = new DateOnly(2026, 11, 6);
        var inicio = fecha.ToDateTime(new TimeOnly(7, 0));

        var bajoUmbral = CalcularJornada(
            fecha, diu, inicio, fecha.ToDateTime(new TimeOnly(17, 35)));
        bajoUmbral.MinutosTrabajados.ShouldBe(576);
        bajoUmbral.MinutosOrdinarios.ShouldBe(576);
        bajoUmbral.MinutosExtra25.ShouldBe(0);
        bajoUmbral.MinutosExtra35.ShouldBe(0);
        bajoUmbral.Observacion.ShouldContain("no se computan");

        var alcanzaUmbral = CalcularJornada(
            fecha, diu, inicio, fecha.ToDateTime(new TimeOnly(17, 36)));
        // 07:00–17:36 = 636 brutos − 45 refrigerio = 591 trabajados. El refrigerio escalar
        // se resta del tramo ordinario (antesDelCorteFisico = 621 − 45 = 576), así que
        // ordinarios = 576 y los 15 min posteriores a 17:21 son HE25.
        alcanzaUmbral.MinutosTrabajados.ShouldBe(591);
        alcanzaUmbral.MinutosOrdinarios.ShouldBe(576);
        alcanzaUmbral.MinutosExtra25.ShouldBe(15);
        alcanzaUmbral.MinutosExtra35.ShouldBe(0);
    }

    // DIU_06 ----------------------------------------------------------

    /// <summary>
    /// 18:57 produce 96 min físicos sobre 17:21: entran al cálculo sin redondeo. Ordinarios
    /// 576 (jornada legal), HE25 96 (dentro de las dos primeras horas).
    /// </summary>
    [Fact]
    public void DIU_06_salida_1857_reconoce_96_min_de_HE()
    {
        var diu = ResolverVigente(1, new DateOnly(2026, 11, 6));
        var fecha = new DateOnly(2026, 11, 6);
        var resultado = CalcularJornada(
            fecha, diu,
            fecha.ToDateTime(new TimeOnly(7, 0)),
            fecha.ToDateTime(new TimeOnly(18, 57)));

        // 07:00–18:57 = 717 brutos − 45 refrigerio = 672 trabajados.
        // antesDelCorteEfectivo = 621 − 45 = 576. ordinarios = 576. extras = 96, todos HE25.
        resultado.MinutosTrabajados.ShouldBe(672);
        resultado.MinutosOrdinarios.ShouldBe(576);
        resultado.MinutosExtra25.ShouldBe(96);
        resultado.MinutosExtra35.ShouldBe(0);
        resultado.SalidaReal!.Value.Minute.ShouldBe(57);
    }

    // DIU_07 ----------------------------------------------------------

    /// <summary>
    /// 19:00 produce 99 min físicos sobre 17:21: ordinarios 576, HE25 99 (todo ≤ 120).
    /// </summary>
    [Fact]
    public void DIU_07_salida_1900_reconoce_99_min_de_HE25()
    {
        var diu = ResolverVigente(1, new DateOnly(2026, 11, 6));
        var fecha = new DateOnly(2026, 11, 6);
        var resultado = CalcularJornada(
            fecha, diu,
            fecha.ToDateTime(new TimeOnly(7, 0)),
            fecha.ToDateTime(new TimeOnly(19, 0)));

        resultado.MinutosTrabajados.ShouldBe(675);
        resultado.MinutosOrdinarios.ShouldBe(576);
        resultado.MinutosExtra25.ShouldBe(99);
        resultado.MinutosExtra35.ShouldBe(0);
    }

    // DIU_08 ----------------------------------------------------------

    /// <summary>
    /// Ingreso tardío 07:40: la jornada arranca a las 07:40 (recorta inicio). Hasta 17:21
    /// hay 581 min físicos; menos 45 refrigerio = 536 ordinarios. Tardanza 40 min.
    /// </summary>
    [Fact]
    public void DIU_08_ingreso_tardio_0740_recorta_ordinario_y_cuenta_tardanza()
    {
        var diu = ResolverVigente(1, new DateOnly(2026, 11, 6));
        var fecha = new DateOnly(2026, 11, 6);
        var resultado = CalcularJornada(
            fecha, diu,
            fecha.ToDateTime(new TimeOnly(7, 40)),
            fecha.ToDateTime(new TimeOnly(17, 21)));

        resultado.MinutosTardanza.ShouldBe(40);
        resultado.MinutosTrabajados.ShouldBe(536);
        resultado.MinutosOrdinarios.ShouldBe(536);
        resultado.MinutosExtra25.ShouldBe(0);
    }

    // DIU_09 ----------------------------------------------------------

    /// <summary>
    /// Salida anticipada 17:00: ordinarios 555 (600 brutos − 45 refrigerio), SA 21 min.
    /// El refrigerio escalar se resta del tramo ordinario sin crear HE artificial.
    /// </summary>
    [Fact]
    public void DIU_09_salida_anticipada_1700()
    {
        var diu = ResolverVigente(1, new DateOnly(2026, 11, 6));
        var fecha = new DateOnly(2026, 11, 6);
        var resultado = CalcularJornada(
            fecha, diu,
            fecha.ToDateTime(new TimeOnly(7, 0)),
            fecha.ToDateTime(new TimeOnly(17, 0)));

        resultado.MinutosSalidaAnticipada.ShouldBe(21);
        resultado.MinutosTrabajados.ShouldBe(555);
        resultado.MinutosOrdinarios.ShouldBe(555);
        resultado.MinutosExtra25.ShouldBe(0);
    }

    // DIU_10 ----------------------------------------------------------

    /// <summary>
    /// Ajuste manual de refrigerio = 0 (coordinador autoriza que ese día el refrigerio se
    /// pague): trabajados = 621, ordinarios = 621 (no inventa HE por los 45 min "regalados"
    /// por el ajuste). El tope del ordinario físico es el fin teórico del turno.
    /// </summary>
    [Fact]
    public void DIU_10_ajuste_manual_a_cero_no_inventa_HE()
    {
        var diu = ResolverVigente(1, new DateOnly(2026, 11, 6));
        var fecha = new DateOnly(2026, 11, 6);
        var resultado = CalcularJornada(
            fecha, diu,
            fecha.ToDateTime(new TimeOnly(7, 0)),
            fecha.ToDateTime(new TimeOnly(17, 21)),
            ajusteRefrigerio: 0);

        resultado.MinutosTrabajados.ShouldBe(621);
        resultado.MinutosOrdinarios.ShouldBe(621);
        resultado.MinutosExtra25.ShouldBe(0);
        resultado.MinutosExtra35.ShouldBe(0);
    }

    // NOC_01 ----------------------------------------------------------

    [Fact]
    public void NOC_01_la_version_corregida_rige_desde_06_11_2026()
    {
        var noc = ResolverVigente(turnoId: 2, fecha: new DateOnly(2026, 11, 6));

        noc.HoraInicio.ShouldBe(new TimeOnly(19, 0));
        noc.HoraFin.ShouldBe(new TimeOnly(5, 21));
        noc.MinutosRefrigerio.ShouldBe(45);
        noc.MinutosJornadaOrdinaria.ShouldBe(576);
        noc.MinutosTolerancia.ShouldBe(0);
        noc.CruzaMedianoche.ShouldBeTrue();
    }

    // NOC_02 ----------------------------------------------------------

    /// <summary>
    /// 19:00 → 05:21 del día siguiente: 621 brutos − 45 refrigerio = 576 efectivos, sin
    /// sobretiempo. La jornada se imputa al día en que inicia.
    /// </summary>
    [Fact]
    public void NOC_02_la_jornada_declarada_rinde_576_minutos_sin_sobretiempo()
    {
        var noc = ResolverVigente(2, new DateOnly(2026, 11, 6));
        var fecha = new DateOnly(2026, 11, 6);   // viernes
        var resultado = CalcularJornada(
            fecha, noc,
            fecha.ToDateTime(new TimeOnly(19, 0)),
            fecha.AddDays(1).ToDateTime(new TimeOnly(5, 21)));

        resultado.MinutosTrabajados.ShouldBe(576);
        resultado.MinutosOrdinarios.ShouldBe(576);
        resultado.MinutosExtra25.ShouldBe(0);
        resultado.MinutosExtra35.ShouldBe(0);
        // Franja nocturna 22:00–06:00: 22:00 a 05:21 (+1) = 7 h 21 min, menos refrigerio
        // en franja. Como el motor sólo descuenta nocturno si hay ventana de refrigerio
        // declarada, y aquí el refrigerio es escalar, los nocturnos físicos son 441.
        resultado.MinutosNocturnos.ShouldBe(441);
    }

    // NOC_03 ----------------------------------------------------------

    /// <summary>
    /// Viernes NOC → sábado: el motor ancla la jornada al viernes (día de inicio). El
    /// cruce del sábado al domingo lo decide la lógica de sábado laborable, pero aquí la
    /// salida es 05:21 del sábado, dentro del mismo día de imputación.
    /// </summary>
    [Fact]
    public void NOC_03_viernes_noc_a_sabado_mantiene_576_ordinarios()
    {
        var noc = ResolverVigente(2, new DateOnly(2026, 11, 6));
        var viernes = new DateOnly(2026, 11, 6);

        var resultado = CalcularJornada(
            viernes, noc,
            viernes.ToDateTime(new TimeOnly(19, 0)),
            viernes.AddDays(1).ToDateTime(new TimeOnly(5, 21)));

        resultado.MinutosOrdinarios.ShouldBe(576);
        resultado.MinutosExtra25.ShouldBe(0);
        resultado.MinutosExtra35.ShouldBe(0);
        resultado.EntradaReal.ShouldNotBeNull();
        resultado.SalidaReal.ShouldNotBeNull();
        // La precisión de la marca se conserva: 05:21:00, no 05:21 redondeado ni 05:00.
        resultado.SalidaReal!.Value.Minute.ShouldBe(21);
    }

    // NOC_04 ----------------------------------------------------------

    /// <summary>
    /// Umbral HE al salir del NOC: 05:35 (14 min sobre 05:21) no reconoce; 05:36 separa
    /// limpiamente 15 min desde la salida teórica. El cálculo es simétrico al DIU.
    /// </summary>
    [Fact]
    public void NOC_04_umbral_HE_viernes_a_sabado_respeta_14_15()
    {
        var noc = ResolverVigente(2, new DateOnly(2026, 11, 6));
        var viernes = new DateOnly(2026, 11, 6);
        var entrada = viernes.ToDateTime(new TimeOnly(19, 0));

        var bajoUmbral = CalcularJornada(
            viernes, noc, entrada, viernes.AddDays(1).ToDateTime(new TimeOnly(5, 35)));
        bajoUmbral.MinutosTrabajados.ShouldBe(576);
        bajoUmbral.MinutosOrdinarios.ShouldBe(576);
        bajoUmbral.MinutosExtra25.ShouldBe(0);
        bajoUmbral.MinutosExtra35.ShouldBe(0);

        var alcanzaUmbral = CalcularJornada(
            viernes, noc, entrada, viernes.AddDays(1).ToDateTime(new TimeOnly(5, 36)));
        alcanzaUmbral.MinutosTrabajados.ShouldBe(591);
        alcanzaUmbral.MinutosOrdinarios.ShouldBe(576);
        alcanzaUmbral.MinutosExtra25.ShouldBe(15);
        alcanzaUmbral.MinutosExtra35.ShouldBe(0);
    }

    // NOC_06 ----------------------------------------------------------

    /// <summary>
    /// 07:00 del sábado tras NOC del viernes: ordinarios 576, HE25 99. El reparto especial
    /// de sábado solo aplica cuando la fecha de imputación ES sábado; aquí la fecha es
    /// viernes (NOC se imputa al día de inicio), así que el reparto L–V manda.
    /// </summary>
    [Fact]
    public void NOC_06_salida_sabado_0700_reconoce_99_min_de_HE25()
    {
        var noc = ResolverVigente(2, new DateOnly(2026, 11, 6));
        var viernes = new DateOnly(2026, 11, 6);
        var entrada = viernes.ToDateTime(new TimeOnly(19, 0));

        var resultado = CalcularJornada(
            viernes, noc, entrada, viernes.AddDays(1).ToDateTime(new TimeOnly(7, 0)));

        resultado.MinutosTrabajados.ShouldBe(675);
        resultado.MinutosOrdinarios.ShouldBe(576);
        resultado.MinutosExtra25.ShouldBe(99);
        resultado.MinutosExtra35.ShouldBe(0);
    }

    // NOC_05 ----------------------------------------------------------

    /// <summary>
    /// Entrada 18:50 (10 min antes del turno, dentro de la ventana de 15 min) no genera HE
    /// a pesar de ser anterior. Las marcas conservan su precisión original.
    /// </summary>
    [Fact]
    public void NOC_05_entrada_1850_no_genera_HE_y_conserva_la_marca()
    {
        var noc = ResolverVigente(2, new DateOnly(2026, 11, 6));
        var viernes = new DateOnly(2026, 11, 6);
        var entrada = viernes.ToDateTime(new TimeOnly(18, 50));

        var resultado = CalcularJornada(
            viernes, noc, entrada, viernes.AddDays(1).ToDateTime(new TimeOnly(5, 21)));

        resultado.EntradaReal.ShouldBe(entrada);
        resultado.EntradaReal!.Value.Minute.ShouldBe(50);
        resultado.MinutosExtra25.ShouldBe(0);
        resultado.MinutosExtra35.ShouldBe(0);
        resultado.MinutosOrdinarios.ShouldBe(576);
    }

    // ----------------------------------------------------------------

    private Turno ResolverVigente(long turnoId, DateOnly fecha)
    {
        var turno = contexto.Turnos
            .AsNoTracking()
            .Single(t => t.Id == turnoId);
        var version = contexto.VersionesTurno
            .AsNoTracking()
            .Where(v => v.TurnoId == turnoId && v.Activo && v.FechaInicio <= fecha
                && (v.FechaFin == null || v.FechaFin >= fecha))
            .OrderByDescending(v => v.FechaInicio)
            .First();
        return version.AplicarA(turno);
    }

    private static ResultadoCalculo CalcularJornada(
        DateOnly fecha, Turno turno, DateTime entrada, DateTime salida,
        int? ajusteRefrigerio = null) =>
        CalculadoraTareo.Calcular(new EntradaCalculo
        {
            Fecha = fecha,
            Turno = turno,
            Marcaciones = [entrada, salida],
            AjusteRefrigerioMinutos = ajusteRefrigerio,
        });
}
