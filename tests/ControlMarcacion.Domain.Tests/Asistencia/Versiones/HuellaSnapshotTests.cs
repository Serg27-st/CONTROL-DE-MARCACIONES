using System.Reflection;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia.Versiones;

/// <summary>
/// F5-B2: la huella del snapshot completo cubre todo lo congelado (cabecera, padrón, observaciones,
/// anexos) y deja intacto el contrato de la huella de contenido v1. Puro: sin base de datos.
/// </summary>
public sealed class HuellaSnapshotTests
{
    private const long Ana = 1;
    private const long Beto = 2;

    /// <summary>Una versión con todo poblado (ningún campo opcional vacío), para que cada cambio sea visible.</summary>
    private static VersionTareo Version()
    {
        var version = new VersionTareo
        {
            PlantaId = 3, PeriodoId = 1, Numero = 1,
            PlantaNombre = "PLANTA 1", PeriodoCodigo = "2026-07", PeriodoNombre = "Julio 2026",
            FechaInicio = new DateOnly(2026, 7, 1), FechaFin = new DateOnly(2026, 7, 31),
            RazonSocial = "CA OUTSOURCING SAC", NombreMes = "JULIO",
            ValidadaEn = new DateTime(2026, 8, 3, 10, 15, 30), ValidadaPor = "coordinador", Motivo = "Primera versión",
            CalculoMasAntiguo = new DateTime(2026, 8, 2, 9, 0, 0), PendientesAutorizados = 1,
            MotivoAutorizacion = "Pendiente aceptado", VersionMotor = "motor-2026.11"
        };

        version.Trabajadores.Add(Trabajador(Ana, 1));
        version.Trabajadores.Add(Trabajador(Beto, 2));

        version.Dias.Add(Dia(Ana, 6));
        version.Dias.Add(Dia(Beto, 6));

        version.Anexos.Add(Anexo(1));
        version.Anexos.Add(Anexo(2));

        version.Sellar();
        return version;
    }

    private static VersionTareoTrabajador Trabajador(long id, int orden) => new()
    {
        TrabajadorId = id, Orden = orden, Documento = $"3000000{id}", ApellidosYNombres = $"APELLIDO, NOMBRE{id}",
        Empresa = "CA OUTSOURCING SAC", Planta = "PLANTA 1", Centro = "066G", CentroCosto = "PE21400303",
        DescripcionCeco = "Manufactura", Area = "ENVASADO", FechaIngreso = new DateOnly(2020, 1, 1),
        FechaCese = new DateOnly(2026, 7, 20)
    };

    private static VersionTareoDia Dia(long trabajador, int dia) => new()
    {
        TrabajadorId = trabajador, Fecha = new DateOnly(2026, 7, dia), TurnoId = 1, CodigoTurno = "DIU",
        Estado = EstadoTareo.Puntual, TipoIncidencia = TipoIncidencia.FueraDeTurno, RequiereValidacion = true,
        EntradaReal = new DateTime(2026, 7, dia, 6, 58, 12), SalidaReal = new DateTime(2026, 7, dia, 17, 25, 40),
        MinutosTrabajados = 576, MinutosOrdinarios = 576, MinutosExtra25 = 10, MinutosExtra35 = 11,
        MinutosNocturnos = 12, MinutosExtra25Nocturnos = 13, MinutosExtra35Nocturnos = 14,
        MinutosTardanza = 15, MinutosSalidaAnticipada = 16, TipoDiaNoLaborable = TipoDiaNoLaborable.Feriado,
        EsDescansoProgramado = true, CoincidenciaFeriadoDescanso = TipoCoincidenciaFeriadoDescanso.FeriadoOrdinario,
        MarcacionesFueraVentana = 2, CodigoAusencia = "DM", Observacion = "Entrada 06:58, salida 17:25.",
        CalculadoEn = new DateTime(2026, 8, 2, 9, 0, 0)
    };

    private static VersionTareoAnexo Anexo(int orden) => new()
    {
        Tipo = TipoAnexoTareo.Vacaciones, Orden = orden, TrabajadorId = Ana, Mes = "JULIO", Empresa = "CA OUTSOURCING SAC",
        FechaInicio = new DateOnly(2026, 7, 20), FechaFin = new DateOnly(2026, 7, 30), DiasEnElMes = 11, Dias = 11,
        DiasMesPeriodo = 11, DiasMesSiguiente = 0, FechaRetorno = new DateOnly(2026, 8, 1),
        Contingencia = "ENFERMEDAD COMUN", CentroAtencion = "ESSALUD", Observacion = "VACACIONES"
    };

    // ───────────── cobertura propiedad por propiedad ─────────────

    // La movilidad congelada se verifica en pruebas dedicadas más abajo: `MontoMovilidad` y
    // `MontoMovilidadTotal` están acoplados (todo el padrón o ninguno, y la suma debe cuadrar),
    // así que mutar uno solo con el barrido de reflexión produce un estado inconsistente que
    // la propia versión rechaza antes de hashear.
    private static readonly HashSet<string> NoEsContenido = ["Id", "VersionTareoId", "HuellaContenido", "HuellaSnapshot", "MontoMovilidad", "MontoMovilidadTotal"];

    private static T Copiar<T>(T original) where T : class
    {
        var copia = (T)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(T));
        foreach (var propiedad in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(p => p.GetSetMethod(nonPublic: true) is not null))
        {
            propiedad.SetValue(copia, propiedad.GetValue(original));
        }

        return copia;
    }

    private static void Mutar(object objeto, PropertyInfo propiedad)
    {
        var actual = propiedad.GetValue(objeto);
        var tipo = Nullable.GetUnderlyingType(propiedad.PropertyType) ?? propiedad.PropertyType;

        object nuevo = actual switch
        {
            null when tipo == typeof(string) => "x",
            null when tipo == typeof(DateOnly) => new DateOnly(2026, 1, 1),
            null when tipo == typeof(DateTime) => new DateTime(2026, 1, 1),
            null when tipo == typeof(long) => 99L,
            null when tipo == typeof(int) => 1,
            null when tipo == typeof(decimal) => 1m,
            null when tipo.IsEnum => Enum.GetValues(tipo).GetValue(0)!,
            string texto => texto + "x",
            DateOnly fecha => fecha.AddDays(1),
            DateTime instante => instante.AddTicks(1),
            long numero => numero + 1,
            int numero => numero + 1,
            decimal numero => numero + 1m,
            bool booleano => !booleano,
            Enum valor => Enum.GetValues(valor.GetType()).Cast<object>().First(v => !v.Equals(valor)),
            _ => throw new NotSupportedException($"{propiedad.Name}: {tipo.Name}")
        };

        propiedad.SetValue(objeto, nuevo);
    }

    [Fact]
    public void Cada_valor_congelado_de_la_cabecera_cambia_la_huella_del_snapshot()
    {
        var baseVersion = Version();
        var huellaBase = HuellaSnapshotVersion.De(baseVersion);

        foreach (var propiedad in typeof(VersionTareo)
                     .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(p => p.GetSetMethod(true) is not null && !NoEsContenido.Contains(p.Name)
                                 && !typeof(System.Collections.IEnumerable).IsAssignableFrom(p.PropertyType)
                                 || p.PropertyType == typeof(string) && p.GetSetMethod(true) is not null && !NoEsContenido.Contains(p.Name)))
        {
            var copia = Copiar(baseVersion);
            foreach (var coleccion in new[] { nameof(VersionTareo.Trabajadores), nameof(VersionTareo.Dias), nameof(VersionTareo.Anexos) })
            {
                typeof(VersionTareo).GetProperty(coleccion)!.SetValue(copia, typeof(VersionTareo).GetProperty(coleccion)!.GetValue(baseVersion));
            }

            Mutar(copia, propiedad);

            HuellaSnapshotVersion.De(copia).ShouldNotBe(huellaBase, $"VersionTareo.{propiedad.Name} debe estar en la huella");
        }
    }

    [Theory]
    [InlineData(typeof(VersionTareoTrabajador))]
    [InlineData(typeof(VersionTareoDia))]
    [InlineData(typeof(VersionTareoAnexo))]
    public void Cada_valor_congelado_de_las_filas_hijas_cambia_la_huella_del_snapshot(Type tipo)
    {
        var baseVersion = Version();
        var huellaBase = HuellaSnapshotVersion.De(baseVersion);

        var propiedades = tipo.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetSetMethod(true) is not null && !NoEsContenido.Contains(p.Name))
            .ToList();
        propiedades.ShouldNotBeEmpty();

        foreach (var propiedad in propiedades)
        {
            var version = Version();
            // Se sustituye la primera fila hija por una copia con ese único valor distinto.
            switch (tipo.Name)
            {
                case nameof(VersionTareoTrabajador):
                    Sustituir(version.Trabajadores, propiedad);
                    break;
                case nameof(VersionTareoDia):
                    Sustituir(version.Dias, propiedad);
                    break;
                default:
                    Sustituir(version.Anexos, propiedad);
                    break;
            }

            // Las claves de una fila (el trabajador de un padrón o de un día) también son
            // contenido, pero cambiarlas deja la versión inconsistente: o el día queda sin trabajador en el
            // padrón o se repite con otro. Esa inconsistencia la rechaza el propio contenido antes de llegar a hashear.
            if (EsClave(tipo, propiedad))
            {
                Should.Throw<ControlMarcacion.Domain.Comun.ReglaNegocioException>(() => HuellaSnapshotVersion.De(version),
                    $"{tipo.Name}.{propiedad.Name} es clave: cambiarla debe rechazarse como inconsistente");
                continue;
            }

            HuellaSnapshotVersion.De(version).ShouldNotBe(huellaBase, $"{tipo.Name}.{propiedad.Name} debe estar en la huella");
        }
    }

    private static bool EsClave(Type tipo, PropertyInfo propiedad) =>
        (tipo == typeof(VersionTareoTrabajador) && propiedad.Name == nameof(VersionTareoTrabajador.TrabajadorId))
        || (tipo == typeof(VersionTareoDia) && propiedad.Name == nameof(VersionTareoDia.TrabajadorId));

    private static void Sustituir<T>(ICollection<T> coleccion, PropertyInfo propiedad) where T : class
    {
        var primera = coleccion.First();
        var copia = Copiar(primera);
        Mutar(copia, propiedad);
        var resto = coleccion.Skip(1).ToList();
        coleccion.Clear();
        coleccion.Add(copia);
        foreach (var fila in resto)
        {
            coleccion.Add(fila);
        }
    }

    [Fact]
    public void Lo_que_no_es_contenido_no_cambia_la_huella_del_snapshot()
    {
        var baseVersion = Version();
        var huella = HuellaSnapshotVersion.De(baseVersion);

        // Los identificadores que genera la base y las propias huellas guardadas no son contenido.
        var copia = Copiar(baseVersion);
        foreach (var coleccion in new[] { nameof(VersionTareo.Trabajadores), nameof(VersionTareo.Dias), nameof(VersionTareo.Anexos) })
        {
            typeof(VersionTareo).GetProperty(coleccion)!.SetValue(copia, typeof(VersionTareo).GetProperty(coleccion)!.GetValue(baseVersion));
        }

        typeof(VersionTareo).GetProperty(nameof(VersionTareo.Id))!.SetValue(copia, 12345L);
        typeof(VersionTareo).GetProperty(nameof(VersionTareo.HuellaSnapshot))!.SetValue(copia, "otra");

        HuellaSnapshotVersion.De(copia).ShouldBe(huella);
    }

    // ───────────── contrato, orden, integridad ─────────────

    [Fact]
    public void La_huella_de_contenido_v1_de_una_version_es_la_misma_que_la_del_contenido_puro()
    {
        var version = Version();

        // El contrato de B1 no cambió: la versión guarda exactamente HuellaContenido.De(contenido).
        version.HuellaContenido.ShouldBe(version.Contenido().Huella.Valor);
        HuellaContenido.Formato.ShouldBe("tareo-contenido/v1");
        HuellaSnapshotVersion.Formato.ShouldBe("tareo-snapshot/v1");

        // Y la del snapshot es otra cosa: incluye lo que la de contenido deja fuera.
        version.HuellaSnapshot.ShouldNotBe(version.HuellaContenido);
        HuellaSnapshotVersion.TextoCanonico(version).ShouldContain("\nC|" + version.HuellaContenido);
    }

    [Fact]
    public void Una_observacion_distinta_cambia_la_huella_del_snapshot_pero_no_la_de_contenido()
    {
        var baseVersion = Version();
        var otra = Version();
        var dia = otra.Dias.First();
        var distinto = Copiar(dia);
        typeof(VersionTareoDia).GetProperty(nameof(VersionTareoDia.Observacion))!.SetValue(distinto, "Cuadrilla A: turno DIU.");
        otra.Dias.Remove(dia);
        otra.Dias.Add(distinto);

        otra.Contenido().Huella.ShouldBe(baseVersion.Contenido().Huella, "la observación no es resultado");
        HuellaSnapshotVersion.De(otra).ShouldNotBe(HuellaSnapshotVersion.De(baseVersion), "pero sí se muestra en el Excel");
    }

    [Fact]
    public void El_orden_en_que_se_agregan_las_filas_no_cambia_la_huella()
    {
        var uno = Version();
        var otro = Version();

        otro.Trabajadores.Clear();
        otro.Dias.Clear();
        otro.Anexos.Clear();
        foreach (var t in uno.Trabajadores.Reverse())
        {
            otro.Trabajadores.Add(t);
        }

        foreach (var d in uno.Dias.Reverse())
        {
            otro.Dias.Add(d);
        }

        foreach (var a in uno.Anexos.Reverse())
        {
            otro.Anexos.Add(a);
        }

        HuellaSnapshotVersion.De(otro).ShouldBe(HuellaSnapshotVersion.De(uno));
    }

    [Fact]
    public void La_integridad_se_verifica_y_una_alteracion_posterior_la_rompe()
    {
        var version = Version();
        version.Sellada.ShouldBeTrue();
        version.IntegridadVerificada().ShouldBeTrue();

        // Alguien altera una observación guardada (por ejemplo, saltándose la base): la huella lo delata.
        typeof(VersionTareoDia).GetProperty(nameof(VersionTareoDia.Observacion))!.SetValue(version.Dias.First(), "alterada");

        version.IntegridadVerificada().ShouldBeFalse();
    }

    [Fact]
    public void La_movilidad_congelada_cambia_la_huella_del_snapshot_y_sube_el_formato_a_v2()
    {
        var sinMovilidad = Version();
        var textoBase = HuellaSnapshotVersion.TextoCanonico(sinMovilidad);
        textoBase.ShouldStartWith(HuellaSnapshotVersion.Formato + "\n");
        textoBase.ShouldNotContain("tareo-snapshot/v2");

        var conMovilidad = Version();
        var ana = conMovilidad.Trabajadores.First(t => t.TrabajadorId == Ana);
        var beto = conMovilidad.Trabajadores.First(t => t.TrabajadorId == Beto);
        var nuevos = new VersionTareoTrabajador[]
        {
            Copiar(ana), Copiar(beto)
        };
        typeof(VersionTareoTrabajador).GetProperty(nameof(VersionTareoTrabajador.MontoMovilidad))!.SetValue(nuevos[0], 3m);
        typeof(VersionTareoTrabajador).GetProperty(nameof(VersionTareoTrabajador.MontoMovilidad))!.SetValue(nuevos[1], 3m);
        conMovilidad.Trabajadores.Clear();
        conMovilidad.Trabajadores.Add(nuevos[0]);
        conMovilidad.Trabajadores.Add(nuevos[1]);
        typeof(VersionTareo).GetProperty(nameof(VersionTareo.MontoMovilidadTotal))!.SetValue(conMovilidad, 6m);

        var textoCon = HuellaSnapshotVersion.TextoCanonico(conMovilidad);
        textoCon.ShouldStartWith(HuellaSnapshotVersion.FormatoConMovilidad + "\n");
        HuellaSnapshotVersion.De(conMovilidad).ShouldNotBe(HuellaSnapshotVersion.De(sinMovilidad));
    }

    [Fact]
    public void La_huella_de_un_snapshot_fijo_no_cambia_sin_querer()
    {
        // Si cambia, cambió la fórmula del snapshot y hay que subir HuellaSnapshotVersion.Formato.
        Version().HuellaSnapshot.ShouldBe(HuellaSnapshotReferencia);
    }

    // Calculada aparte (otra herramienta) a partir del texto canónico documentado.
    private const string HuellaSnapshotReferencia = "83b01820b176c0ca9111f11253eb0beff571e38f2fc6fcc31f7490676cb01e25";
}
