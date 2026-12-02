using System.Globalization;
using System.Reflection;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Comun;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia.Versiones;

/// <summary>
/// F5-B1: el contenido congelado de una versión de tareo, su huella de contenido y la comparación
/// entre versiones. Todo puro: sin base de datos ni dependencia de rotaciones o cuadrillas.
/// </summary>
public sealed class VersionesTareoTests
{
    private const long Ana = 1;
    private const long Beto = 2;
    private const long Carla = 3;
    private const long Dario = 4;

    private static DateOnly D(int dia) => new(2026, 11, dia);

    /// <summary>Un día puntual de jornada completa: lo que se modifica en cada prueba.</summary>
    private static DiaTareoCongelado Dia(long trabajador, int dia) => new()
    {
        TrabajadorId = trabajador,
        Fecha = D(dia),
        TurnoId = 1,
        CodigoTurno = "DIU",
        Estado = EstadoTareo.Puntual,
        EntradaReal = new DateTime(2026, 11, dia, 6, 58, 12),
        SalidaReal = new DateTime(2026, 11, dia, 17, 25, 40),
        MinutosTrabajados = 576,
        MinutosOrdinarios = 576,
        Observacion = "Entrada 06:58, salida 17:25.",
        CalculadoEn = new DateTime(2026, 11, 20, 9, 0, 0)
    };

    /// <summary>Un día sin marcaciones: el trabajador consta en la versión aunque no marcó.</summary>
    private static DiaTareoCongelado SinMarcaciones(long trabajador, int dia, EstadoTareo estado = EstadoTareo.Falta) => new()
    {
        TrabajadorId = trabajador,
        Fecha = D(dia),
        TurnoId = 1,
        CodigoTurno = "DIU",
        Estado = estado,
        Observacion = "No registró marcaciones."
    };

    private static ContenidoVersionTareo Version(IEnumerable<long> padron, params DiaTareoCongelado[] dias) =>
        ContenidoVersionTareo.Crear(padron, dias);

    /// <summary>La versión base: tres trabajadores, tres días cada uno; Carla no marcó nunca.</summary>
    private static ContenidoVersionTareo Base(Func<DiaTareoCongelado, DiaTareoCongelado>? cambio = null)
    {
        var dias = new List<DiaTareoCongelado>();
        foreach (var dia in new[] { 2, 3, 4 })
        {
            dias.Add(Dia(Ana, dia));
            dias.Add(Dia(Beto, dia));
            dias.Add(SinMarcaciones(Carla, dia));
        }

        return Version([Ana, Beto, Carla], [.. dias.Select(d => cambio?.Invoke(d) ?? d)]);
    }

    // ───────────── huella de contenido ─────────────

    [Fact]
    public void Resultados_identicos_dan_la_misma_huella_de_64_hexadecimales_minusculas()
    {
        var a = Base();
        var b = Base();

        a.Huella.ShouldBe(b.Huella);
        a.Huella.Valor.Length.ShouldBe(64);
        a.Huella.Valor.ShouldMatch("^[0-9a-f]{64}$");
        HuellaContenido.TextoCanonico(a).ShouldStartWith(HuellaContenido.Formato + "\nP|1");
    }

    [Fact]
    public void Movilidad_activa_contrato_v2_y_cambia_ambas_huellas_sin_alterar_el_contrato_v1()
    {
        var legado = Version([Ana, Beto], Dia(Ana, 2), Dia(Beto, 2));
        var conMovilidad = ContenidoVersionTareo.Crear(
            [Ana, Beto],
            [Dia(Ana, 2), Dia(Beto, 2)],
            [new MovilidadTareoCongelada(Ana, 3m), new MovilidadTareoCongelada(Beto, 3m)],
            6m);
        var otraTarifa = ContenidoVersionTareo.Crear(
            [Ana, Beto],
            [Dia(Ana, 2), Dia(Beto, 2)],
            [new MovilidadTareoCongelada(Ana, 5m), new MovilidadTareoCongelada(Beto, 5m)],
            10m);

        HuellaContenido.TextoCanonico(legado).ShouldStartWith(HuellaContenido.Formato + "\n");
        HuellaContenido.TextoCanonico(conMovilidad).ShouldStartWith(HuellaContenido.FormatoConMovilidad + "\n");
        conMovilidad.Huella.ShouldNotBe(legado.Huella);
        otraTarifa.Huella.ShouldNotBe(conMovilidad.Huella);
        Should.Throw<ReglaNegocioException>(() => ContenidoVersionTareo.Crear(
            [Ana, Beto], [Dia(Ana, 2), Dia(Beto, 2)], [new MovilidadTareoCongelada(Ana, 3m)], 3m));
    }

    [Fact]
    public void El_orden_de_las_filas_y_del_padron_no_cambia_la_huella()
    {
        var dias = new[]
        {
            Dia(Ana, 2), Dia(Beto, 2), SinMarcaciones(Carla, 2),
            Dia(Ana, 3), Dia(Beto, 3), SinMarcaciones(Carla, 3)
        };

        var ordenada = Version([Ana, Beto, Carla], dias);
        var alReves = Version([Carla, Beto, Ana, Ana], dias.Reverse().ToArray());
        var barajada = Version([Beto, Carla, Ana], [dias[3], dias[0], dias[5], dias[2], dias[4], dias[1]]);

        alReves.Huella.ShouldBe(ordenada.Huella);
        barajada.Huella.ShouldBe(ordenada.Huella);
        alReves.Trabajadores.ShouldBe([Ana, Beto, Carla], "el padrón queda sin repetidos y ordenado");
    }

    [Theory]
    [InlineData("es-PE")]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    public void La_huella_no_depende_de_la_cultura_del_equipo(string cultura)
    {
        var referencia = Base().Huella;
        var anterior = CultureInfo.CurrentCulture;
        var anteriorUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultura);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(cultura);

            Base().Huella.ShouldBe(referencia);
        }
        finally
        {
            CultureInfo.CurrentCulture = anterior;
            CultureInfo.CurrentUICulture = anteriorUi;
        }
    }

    [Fact]
    public void La_huella_de_un_contenido_fijo_no_cambia_sin_querer()
    {
        // Huella de referencia: si cambia, cambió la fórmula y hay que subir HuellaContenido.Formato.
        var contenido = Version([Ana, Carla], Dia(Ana, 2), SinMarcaciones(Carla, 2));

        // El texto canónico documentado (una línea por padrón y por día) y su SHA-256, calculado
        // aparte con otra herramienta: la huella no es solo «lo que salió», es lo que dice el formato.
        HuellaContenido.TextoCanonico(contenido).ShouldBe(
            "tareo-contenido/v1\n"
            + "P|1\nP|3\n"
            + "D|1|2026-11-02|1|=DIU|1|~|0|2026-11-02T06:58:12.0000000|2026-11-02T17:25:40.0000000|576|576|0|0|0|0|0|0|0|0|0|0|0|~\n"
            + "D|3|2026-11-02|1|=DIU|3|~|0|~|~|0|0|0|0|0|0|0|0|0|0|0|0|0|~");
        contenido.Huella.Valor.ShouldBe(HuellaReferencia);
    }

    private const string HuellaReferencia = "27fa79c96ea423c2692eb16012f3e7ea314e136def712f6803bd33f49c328f9b";

    [Fact]
    public void Un_texto_con_separadores_no_se_confunde_con_otro_campo()
    {
        var uno = Version([Ana], Dia(Ana, 2) with { CodigoAusencia = "DM|1" });
        var otro = Version([Ana], Dia(Ana, 2) with { CodigoAusencia = "DM", MarcacionesFueraVentana = 1 });
        var saltos = Version([Ana], Dia(Ana, 2) with { CodigoAusencia = "a\nD|9" });

        uno.Huella.ShouldNotBe(otro.Huella);
        HuellaContenido.TextoCanonico(saltos).Split('\n').Length.ShouldBe(3, "formato + padrón + un día: el texto no inyecta líneas");
    }

    // ───────────── qué entra y qué no entra en la huella ─────────────

    /// <summary>Cambia exactamente un concepto del primer día de Ana.</summary>
    private static DiaTareoCongelado Cambiar(DiaTareoCongelado d, ConceptoTareo concepto) => concepto switch
    {
        ConceptoTareo.MinutosTrabajados => d with { MinutosTrabajados = d.MinutosTrabajados + 7 },
        ConceptoTareo.MinutosOrdinarios => d with { MinutosOrdinarios = d.MinutosOrdinarios + 7 },
        ConceptoTareo.MinutosExtra25 => d with { MinutosExtra25 = 30 },
        ConceptoTareo.MinutosExtra35 => d with { MinutosExtra35 = 30 },
        ConceptoTareo.MinutosNocturnos => d with { MinutosNocturnos = 60 },
        ConceptoTareo.MinutosExtra25Nocturnos => d with { MinutosExtra25Nocturnos = 15 },
        ConceptoTareo.MinutosExtra35Nocturnos => d with { MinutosExtra35Nocturnos = 15 },
        ConceptoTareo.MinutosExtra100Nocturnos => d with { MinutosExtra100Nocturnos = 30 },
        ConceptoTareo.MinutosTardanza => d with { MinutosTardanza = 12 },
        ConceptoTareo.MinutosSalidaAnticipada => d with { MinutosSalidaAnticipada = 9 },
        ConceptoTareo.MarcacionesFueraVentana => d with { MarcacionesFueraVentana = 2 },
        ConceptoTareo.Estado => d with { Estado = EstadoTareo.Tardanza },
        ConceptoTareo.Turno => d with { TurnoId = 2, CodigoTurno = "NOC" },
        ConceptoTareo.TipoIncidencia => d with { TipoIncidencia = TipoIncidencia.FueraDeTurno },
        ConceptoTareo.RequiereValidacion => d with { RequiereValidacion = true },
        ConceptoTareo.EntradaReal => d with { EntradaReal = d.EntradaReal!.Value.AddSeconds(1) },
        ConceptoTareo.SalidaReal => d with { SalidaReal = null },
        ConceptoTareo.TipoDiaNoLaborable => d with { TipoDiaNoLaborable = TipoDiaNoLaborable.Feriado },
        ConceptoTareo.EsDescansoProgramado => d with { EsDescansoProgramado = true },
        ConceptoTareo.CoincidenciaFeriadoDescanso => d with { CoincidenciaFeriadoDescanso = TipoCoincidenciaFeriadoDescanso.PrimeroDeMayo },
        ConceptoTareo.CodigoAusencia => d with { CodigoAusencia = "DM" },
        _ => throw new ArgumentOutOfRangeException(nameof(concepto))
    };

    [Fact]
    public void Cada_concepto_comparado_cambia_la_huella_y_se_informa_solo_ese_concepto()
    {
        var baseVersion = Base();

        foreach (var concepto in ComparadorVersionesTareo.Conceptos)
        {
            var cambiada = Base(d => d.TrabajadorId == Ana && d.Fecha == D(2) ? Cambiar(d, concepto) : d);

            cambiada.Huella.ShouldNotBe(baseVersion.Huella, $"{concepto} debe cambiar la huella");

            var comparacion = ComparadorVersionesTareo.Comparar(baseVersion, cambiada);
            comparacion.SinDiferencias.ShouldBeFalse(concepto.ToString());
            var diferencia = comparacion.Diferencias.ShouldHaveSingleItem(concepto.ToString());
            diferencia.Concepto.ShouldBe(concepto);
            diferencia.TrabajadorId.ShouldBe(Ana);
            diferencia.Fecha.ShouldBe(D(2));
        }
    }

    [Fact]
    public void Todos_los_conceptos_del_dia_estan_en_el_comparador()
    {
        // Si alguien agrega una propiedad de resultado a DiaTareoCongelado sin compararla ni hashearla,
        // este test lo señala: solo Observacion y CalculadoEn quedan fuera a propósito.
        var propiedades = typeof(DiaTareoCongelado).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .Except(["TrabajadorId", "Fecha", "CodigoTurno", "Observacion", "CalculadoEn"])
            .Order()
            .ToList();

        var comparados = ComparadorVersionesTareo.Conceptos
            .Select(c => c == ConceptoTareo.Turno ? "TurnoId" : c.ToString())
            .Order()
            .ToList();

        comparados.ShouldBe(propiedades);
    }

    [Fact]
    public void La_observacion_y_la_fecha_de_calculo_no_son_resultado_y_no_cambian_la_huella()
    {
        var baseVersion = Base();
        var recalculada = Base(d => d with
        {
            Observacion = "Otro texto: Cuadrilla A, turno DIU.",
            CalculadoEn = new DateTime(2027, 1, 5, 8, 0, 0)
        });

        recalculada.Huella.ShouldBe(baseVersion.Huella);
        ComparadorVersionesTareo.Comparar(baseVersion, recalculada).SinDiferencias.ShouldBeTrue();
        recalculada.Dias[0].Observacion.ShouldBe("Otro texto: Cuadrilla A, turno DIU.", "se conserva, aunque no entre en la huella");
    }

    [Fact]
    public void Sin_diferencias_equivale_a_misma_huella_en_variaciones_al_azar()
    {
        var azar = new Random(20261118);
        var conceptos = ComparadorVersionesTareo.Conceptos.ToArray();
        var baseVersion = Base();

        for (var i = 0; i < 200; i++)
        {
            var elegidos = Enumerable.Range(0, azar.Next(0, 4)).Select(_ => conceptos[azar.Next(conceptos.Length)]).ToArray();
            var dia = azar.Next(2, 5);
            var cambiada = Base(d => d.TrabajadorId == Beto && d.Fecha == D(dia)
                ? elegidos.Aggregate(d, Cambiar)
                : d);

            var comparacion = ComparadorVersionesTareo.Comparar(baseVersion, cambiada);

            (cambiada.Huella == baseVersion.Huella).ShouldBe(comparacion.SinDiferencias,
                $"iteración {i}: [{string.Join(", ", elegidos)}]");
        }
    }

    // ───────────── padrón, altas, bajas y trabajadores sin marcaciones ─────────────

    [Fact]
    public void Un_trabajador_sin_marcaciones_consta_en_la_version_con_sus_dias()
    {
        var version = Base();

        version.Trabajadores.ShouldContain(Carla);
        version.Dias.Count(d => d.TrabajadorId == Carla).ShouldBe(3);
        version.Dias.Where(d => d.TrabajadorId == Carla).ShouldAllBe(d => d.Estado == EstadoTareo.Falta && d.EntradaReal == null);
        version.TrabajadoresSinDias.ShouldBeEmpty();
    }

    [Fact]
    public void Un_miembro_del_padron_sin_ningun_dia_se_detecta_como_tareo_incompleto()
    {
        var version = Version([Ana, Beto], Dia(Ana, 2));

        version.TrabajadoresSinDias.ShouldBe([Beto]);
    }

    [Fact]
    public void Una_alta_o_una_baja_del_padron_cambia_la_huella_aunque_no_cambie_ningun_dia()
    {
        var conBeto = Version([Ana, Beto], Dia(Ana, 2));
        var sinBeto = Version([Ana], Dia(Ana, 2));

        conBeto.Huella.ShouldNotBe(sinBeto.Huella);
        ComparadorVersionesTareo.Comparar(conBeto, sinBeto).Bajas.ShouldBe([Beto]);
        ComparadorVersionesTareo.Comparar(sinBeto, conBeto).Altas.ShouldBe([Beto]);
    }

    // ───────────── comparación v1 / v2 con diferencias exactas ─────────────

    [Fact]
    public void La_comparacion_v1_v2_muestra_exactamente_lo_que_cambio()
    {
        var v1 = Version(
            [Ana, Beto, Carla],
            Dia(Ana, 2), Dia(Ana, 3),
            Dia(Beto, 2), Dia(Beto, 3),
            SinMarcaciones(Carla, 2), SinMarcaciones(Carla, 3));

        var v2 = Version(
            [Ana, Carla, Dario],
            // Ana: el día 3 sale con tardanza y 30 minutos de sobretiempo al 25 %.
            Dia(Ana, 2),
            Dia(Ana, 3) with { Estado = EstadoTareo.Tardanza, MinutosTardanza = 20, MinutosExtra25 = 30, MinutosOrdinarios = 546 },
            // Beto ya no está en el padrón (baja). Carla: el día 2 se justificó con descanso médico,
            // el 3 se retira y aparece el 4.
            SinMarcaciones(Carla, 2, EstadoTareo.AusenciaJustificada) with { CodigoAusencia = "DM" },
            SinMarcaciones(Carla, 4),
            // Darío es una alta.
            Dia(Dario, 2));

        var comparacion = ComparadorVersionesTareo.Comparar(v1, v2);

        comparacion.Altas.ShouldBe([Dario]);
        comparacion.Bajas.ShouldBe([Beto]);
        comparacion.DiasAgregados.ShouldBe([new DiaDeTrabajador(Carla, D(4))]);
        comparacion.DiasRetirados.ShouldBe([new DiaDeTrabajador(Carla, D(3))]);

        var esperadas = new (long Trabajador, int Dia, ConceptoTareo Concepto, string? Antes, string? Despues, int? Delta, UnidadTareo? Unidad)[]
        {
            (Ana, 3, ConceptoTareo.MinutosOrdinarios, "576", "546", -30, UnidadTareo.Minutos),
            (Ana, 3, ConceptoTareo.MinutosExtra25, "0", "30", 30, UnidadTareo.Minutos),
            (Ana, 3, ConceptoTareo.MinutosTardanza, "0", "20", 20, UnidadTareo.Minutos),
            (Ana, 3, ConceptoTareo.Estado, "Puntual", "Tardanza", null, null),
            (Carla, 2, ConceptoTareo.Estado, "Falta", "AusenciaJustificada", null, null),
            (Carla, 2, ConceptoTareo.CodigoAusencia, null, "DM", null, null)
        };

        comparacion.Diferencias
            .Select(d => (d.TrabajadorId, d.Fecha.Day, d.Concepto, d.Antes, d.Despues, d.Delta, d.Unidad))
            .ShouldBe(esperadas);

        // Acumulado por trabajador, en minutos y en días.
        comparacion.Acumuladas
            .Select(a => (a.TrabajadorId, a.Concepto, a.Unidad, a.Antes, a.Despues, a.Delta))
            .ShouldBe(
            [
                (Ana, "Dias:Puntual", UnidadTareo.Dias, 2, 1, -1),
                (Ana, "Dias:Tardanza", UnidadTareo.Dias, 0, 1, 1),
                (Ana, "MinutosExtra25", UnidadTareo.Minutos, 0, 30, 30),
                (Ana, "MinutosOrdinarios", UnidadTareo.Minutos, 1152, 1122, -30),
                (Ana, "MinutosTardanza", UnidadTareo.Minutos, 0, 20, 20),
                (Beto, "Dias:Puntual", UnidadTareo.Dias, 2, 0, -2),
                (Beto, "MinutosOrdinarios", UnidadTareo.Minutos, 1152, 0, -1152),
                (Beto, "MinutosTrabajados", UnidadTareo.Minutos, 1152, 0, -1152),
                (Carla, "Dias:AusenciaJustificada", UnidadTareo.Dias, 0, 1, 1),
                (Carla, "Dias:Falta", UnidadTareo.Dias, 2, 1, -1),
                (Carla, "DiasAusencia:DM", UnidadTareo.Dias, 0, 1, 1),
                (Dario, "Dias:Puntual", UnidadTareo.Dias, 0, 1, 1),
                (Dario, "MinutosOrdinarios", UnidadTareo.Minutos, 0, 576, 576),
                (Dario, "MinutosTrabajados", UnidadTareo.Minutos, 0, 576, 576)
            ]);
    }

    [Fact]
    public void Comparar_una_version_consigo_misma_no_encuentra_nada()
    {
        var version = Base();

        var comparacion = ComparadorVersionesTareo.Comparar(version, Base());

        comparacion.SinDiferencias.ShouldBeTrue();
        comparacion.Acumuladas.ShouldBeEmpty();
    }

    [Fact]
    public void Las_diferencias_salen_ordenadas_por_trabajador_fecha_y_concepto_sin_importar_el_orden_de_entrada()
    {
        var v1 = Base();
        var v2 = Base(d => d with { MinutosTardanza = 5, MinutosExtra25 = 10 });

        var normal = ComparadorVersionesTareo.Comparar(v1, v2);
        var alReves = ComparadorVersionesTareo.Comparar(
            Version([Carla, Beto, Ana], v1.Dias.Reverse().ToArray()),
            Version([Carla, Beto, Ana], v2.Dias.Reverse().ToArray()));

        alReves.Diferencias.ShouldBe(normal.Diferencias);
        normal.Diferencias.Select(d => (d.TrabajadorId, d.Fecha)).ShouldBe(
            normal.Diferencias.Select(d => (d.TrabajadorId, d.Fecha)).Order());
    }

    // ───────────── integridad del contenido ─────────────

    [Fact]
    public void Un_dia_repetido_un_trabajador_fuera_del_padron_o_minutos_negativos_se_rechazan()
    {
        Should.Throw<ReglaNegocioException>(() => Version([Ana], Dia(Ana, 2), Dia(Ana, 2)))
            .Message.ShouldContain("más de una vez");
        Should.Throw<ReglaNegocioException>(() => Version([Ana], Dia(Beto, 2)))
            .Message.ShouldContain("no está en el padrón");
        Should.Throw<ReglaNegocioException>(() => Version([Ana], Dia(Ana, 2) with { MinutosTardanza = -1 }))
            .Message.ShouldContain("negativos");
    }

    [Fact]
    public void El_contenido_es_inmutable_modificar_la_lista_original_no_lo_cambia()
    {
        var padron = new List<long> { Ana };
        var dias = new List<DiaTareoCongelado> { Dia(Ana, 2) };
        var version = ContenidoVersionTareo.Crear(padron, dias);
        var huella = version.Huella;

        padron.Add(Beto);
        dias.Add(Dia(Ana, 3));
        dias[0] = dias[0] with { MinutosTardanza = 99 };

        version.Huella.ShouldBe(huella);
        version.Dias.Count.ShouldBe(1);
        version.Trabajadores.ShouldBe([Ana]);
        ((IList<DiaTareoCongelado>)version.Dias).IsReadOnly.ShouldBeTrue();
        ((IList<long>)version.Trabajadores).IsReadOnly.ShouldBeTrue();
    }

    [Fact]
    public void Congelar_un_TareoDiario_copia_el_resultado_y_deja_fuera_lo_que_no_es_de_tareo()
    {
        var tareo = new TareoDiario
        {
            PeriodoId = 9, TrabajadorId = Ana, Fecha = D(5), TurnoId = 2, Estado = EstadoTareo.Tardanza,
            EntradaReal = new DateTime(2026, 11, 5, 19, 10, 0), SalidaReal = new DateTime(2026, 11, 6, 5, 21, 0),
            MinutosTrabajados = 540, MinutosOrdinarios = 540, MinutosNocturnos = 441, MinutosTardanza = 10,
            TipoIncidencia = TipoIncidencia.FueraDeTurno, RequiereValidacion = true, MarcacionesFueraVentana = 1,
            Observacion = "explicación", CalculadoEn = new DateTime(2026, 11, 20, 8, 0, 0)
        };

        var dia = DiaTareoCongelado.Desde(tareo, "NOC", "DM");

        dia.TrabajadorId.ShouldBe(Ana);
        dia.TurnoId.ShouldBe(2);
        dia.CodigoTurno.ShouldBe("NOC");
        dia.CodigoAusencia.ShouldBe("DM");
        dia.Estado.ShouldBe(EstadoTareo.Tardanza);
        dia.MinutosNocturnos.ShouldBe(441);
        dia.TipoIncidencia.ShouldBe(TipoIncidencia.FueraDeTurno);
        dia.RequiereValidacion.ShouldBeTrue();
        dia.Observacion.ShouldBe("explicación");

        DiaTareoCongelado.Desde(new TareoDiario { TrabajadorId = Ana, Fecha = D(5), TurnoId = null, Estado = EstadoTareo.SinHorario }, "NOC", null)
            .CodigoTurno.ShouldBeNull("sin turno no hay código de turno");
    }

    // ───────────── solo movilidad autorizada; sin otros importes ni datos clínicos ─────────────

    [Fact]
    public void Solo_la_movilidad_congelada_puede_ser_monetaria_y_no_hay_datos_clinicos()
    {
        var tipos = typeof(DiaTareoCongelado).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(DiaTareoCongelado).Namespace && t.IsPublic)
            .ToList();
        tipos.ShouldNotBeEmpty();

        // «Contingencia» (enfermedad común o accidente) y el centro de atención son clasificaciones que el anexo de
        // descansos médicos del Excel necesita; el diagnóstico es el dato de salud y no se guarda.
        var prohibidos = new[] { "Monto", "Sueldo", "Importe", "Pago", "Remuner", "Salario", "Diagnostico", "Tasa", "Soles" };
        var movilidadAutorizada = new HashSet<(Type Tipo, string Propiedad)>
        {
            (typeof(VersionTareo), nameof(VersionTareo.MontoMovilidadTotal)),
            (typeof(VersionTareoTrabajador), nameof(VersionTareoTrabajador.MontoMovilidad)),
            (typeof(ContenidoVersionTareo), nameof(ContenidoVersionTareo.MontoMovilidadTotal)),
            (typeof(MovilidadTareoCongelada), nameof(MovilidadTareoCongelada.Monto))
        };

        foreach (var tipo in tipos)
        {
            foreach (var propiedad in tipo.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
            {
                if (movilidadAutorizada.Contains((tipo, propiedad.Name)))
                {
                    continue;
                }

                var t = Nullable.GetUnderlyingType(propiedad.PropertyType) ?? propiedad.PropertyType;
                (t == typeof(decimal) || t == typeof(double) || t == typeof(float))
                    .ShouldBeFalse($"{tipo.Name}.{propiedad.Name} no puede ser numérica con decimales");

                prohibidos.Any(p => propiedad.Name.Contains(p, StringComparison.OrdinalIgnoreCase))
                    .ShouldBeFalse($"{tipo.Name}.{propiedad.Name} sugiere dinero o dato clínico");
            }
        }
    }
}
