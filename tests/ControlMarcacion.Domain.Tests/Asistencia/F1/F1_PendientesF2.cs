using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia.F1;

/// <summary>
/// F1 — Contratos documentados que todavía no se pueden ejecutar porque el motor o el modelo
/// no tienen el soporte necesario. Cada prueba lleva en <c>Skip</c> el requisito y la fase
/// que la habilitará.
/// </summary>
/// <remarks>
/// <para>
/// No se crean mocks que simulen funcionalidades inexistentes. Cada aserción queda descrita
/// en el <c>Skip</c> y el cuerpo deja constancia escrita de la expectativa, para que el día
/// que se habilite la fase F2–F5 la prueba se active quitando el <c>Skip</c> y reemplazando
/// el cuerpo con la aserción real.
/// </para>
/// <para>
/// La convención del <c>Skip</c> cita la brecha (A–G del informe F0) y la fase donde se
/// cerrará, para que el motivo quede rastreable sin salir del archivo.
/// </para>
/// </remarks>
public class F1_PendientesF2
{
    // Brecha "Movilidad empresarial" -----------------------------------

    [Fact(Skip = "Brecha movilidad (F3 AutorizacionSobretiempo o F2 política de acreditación): " +
                 "el motor debe acreditar los 40 min de la ventana de permiso como ordinarios " +
                 "y dejar MinutosOrdinarios en 576. Hoy devuelve 536.")]
    public void F1_DIU_04b_movilidad_acredita_la_jornada_ordinaria_completa()
    {
        // ESPERADO cuando la fase se habilite:
        // r.MinutosOrdinarios.ShouldBe(576);
        // r.MinutosTardanza.ShouldBe(0);
        // r.MinutosExtra25.ShouldBe(0);
    }

    // Brecha F — resuelta por F2. Las expectativas DIU-06b, DIU-07b y SAB-04 están ahora
    // implementadas en F2_VentanaRefrigerio como F2-02, F2-03 y F2-04 respectivamente.
    // Se eliminan de los pendientes en lugar de ocultarlas con Skip.

    // Brecha "Recuperación autorizada" ---------------------------------

    [Fact(Skip = "Brecha A/B (F4 AutorizacionRecuperacion): déficit válido de 480 min + " +
                 "autorización de 480 + acreditados 480 el sábado. Expectativa: " +
                 "MinutosOrdinarios=480, MinutosExtra25=0, MinutosExtra35=0.")]
    public void F1_REC_01_sabado_recuperativo_480_ordinarios_sin_HE()
    {
    }

    [Fact(Skip = "Brecha A/B (F4 AutorizacionRecuperacion): déficit 480 + autorización 480 + " +
                 "acreditados 360. Expectativa: MinutosOrdinarios=360, MinutosExtra=0. Sin " +
                 "forzar 480 cuando el trabajador sólo acreditó 360.")]
    public void F1_REC_02_sabado_recuperativo_360_acreditados_no_fuerza_480()
    {
    }

    [Fact(Skip = "Brecha A/B (F4 AutorizacionRecuperacion) + decisión P-03/P-04: déficit 240 " +
                 "+ autorización 480 + acreditados 480. Expectativa provisional: " +
                 "MinutosOrdinarios=240, MinutosExtra25=120, MinutosExtra35=120. Confirmar " +
                 "partición con Planillas antes de activar.")]
    public void F1_REC_03_sabado_recuperativo_240_ordinarios_mas_240_HE_25_35()
    {
    }

    // Brecha E — EstadoSobretiempo -------------------------------------

    [Fact(Skip = "Brecha E (F3 AutorizacionSobretiempo): sin autorización, los 99 min extras " +
                 "deben persistir como MinutosExtra25=99 con EstadoSobretiempo=PendienteValidacion. " +
                 "El motor hoy no tiene EstadoSobretiempo.")]
    public void F1_AUT_01_sin_autorizacion_99_min_quedan_pendiente_validacion()
    {
    }

    [Fact(Skip = "Brecha E (F3): autorización por 90 → MinutosExtraAutorizados=90, 9 min " +
                 "pendientes de validación. No se descartan minutos físicos.")]
    public void F1_AUT_02_autorizacion_90_de_99_deja_9_pendientes()
    {
    }

    [Fact(Skip = "Brecha E (F3): autorización por 120 cubre los 99 → EstadoSobretiempo=Autorizado.")]
    public void F1_AUT_03_autorizacion_120_cubre_los_99_min()
    {
    }

    [Fact(Skip = "Brecha E (F3): coordinador marca DescartadoConEvidencia con motivo; los 99 " +
                 "min físicos se conservan en MinutosExtra25, pero no se liquidan.")]
    public void F1_AUT_04_descartado_con_evidencia_conserva_minutos_fisicos()
    {
    }

    // Brecha C — Resumen semanal derivado ------------------------------

    [Fact(Skip = "Brecha C (F4 IServicioResumenSemanal): semana DIU completa da " +
                 "Programado=2880, Trabajado=2880, Acreditado=0, Deficit=0.")]
    public void F1_SEM_01_semana_DIU_completa_sin_deficit()
    {
    }

    [Fact(Skip = "Brecha C (F4): semana con jueves de LSG. Programado=2880, Trabajado=2304, " +
                 "Acreditado=0, Deficit=576.")]
    public void F1_SEM_02_semana_con_licencia_sin_goce_tiene_deficit_576()
    {
    }

    [Fact(Skip = "Brecha C (F4): semana con jueves de LCG (remunerada). Programado=2880, " +
                 "Trabajado=2304, Acreditado=576, Deficit=0.")]
    public void F1_SEM_03_semana_con_licencia_con_goce_acredita_576()
    {
    }

    // Brecha D — Descanso semanal del trabajador -----------------------

    [Fact(Skip = "Brecha D (F5 DescansoSemanalAsignacion): trabajador con descanso los " +
                 "miércoles. El miércoles debe clasificarse DescansoSemanal; el domingo, " +
                 "jornada ordinaria. Hoy el motor presume domingo.")]
    public void F1_DESC_01_descanso_configurado_distinto_del_domingo()
    {
    }

    // PMV (nota de regresión) ------------------------------------------

    [Fact(Skip = "Regresión PMV: ya cubierta por AislamientoPmvAcceptanceTests en " +
                 "Infrastructure.Tests. Se mantiene aquí como recordatorio de que ningún test " +
                 "de F1 debe tocar entidades de MarcacionesProvisionales.")]
    public void F1_PMV_01_motor_de_tareo_no_toca_entidades_provisionales()
    {
    }
}
