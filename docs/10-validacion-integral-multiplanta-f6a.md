# F6-A — Validación integral multi-planta

Fecha: 20/11/2026 · Modo: validación y pruebas (sin cambios en código productivo) · Rama de trabajo sin commits.

**Alcance.** Comprobar que Control de Marcación opera con las plantas existentes y con cualquier planta registrada después,
sin depender de identificadores, horarios ni periodos fijos. «Planta Tumi» es un caso más del catálogo.

**Método.** Todo corre sobre una base SQLite **temporal y migrada** (`Database.MigrateAsync`, no `EnsureCreated`: solo así
existen los triggers de inmutabilidad de las versiones), con el contenedor de dependencias **real** de producción
(`AgregarInfraestructura`) y un alcance de plantas intercambiable por operación, que reproduce lo que decide
`ProveedorAlcancePlantasHttp` para cada rol. Cada operación abre su propio ámbito, como una petición HTTP. Las pruebas viven
en `tests/ControlMarcacion.Infrastructure.Tests/F6A/` (42 pruebas). No se tocó la base canónica, `ProgramData`, migraciones ni
código de `src/`. Las corridas se hicieron sobre copias del árbol (el árbol estaba quieto desde el 19/11 22:43).

Ningún identificador está escrito en las pruebas: las plantas existentes se buscan por **código** (`013`, `027`), los aparatos por
código, los turnos por código, y todo lo nuevo se crea con los servicios reales.

---

## 1. Matriz PASS/FAIL por módulo y escenario

| Área | Qué se comprobó | Pruebas | Resultado |
|---|---|---|---|
| Catálogos · plantas | Una planta nueva se crea con `IServicioCatalogos`; ningún código de planta, equipo o turno está cableado en la lógica (revisión estática + dos plantas nuevas con la misma numeración) | `ArnesSmoke`, `C1`, `G1` | **PASS** |
| Catálogos · turnos | Horario, ventana, refrigerio y versión histórica salen de `version_turno` a la fecha; DIU del 3/11 y del 10/11 difieren según el catálogo | `A1`, `G1` | **PASS** |
| Catálogos · turno de otra planta | El servicio de ficha rechaza un turno habilitado solo en otra planta | `G1b` | **FAIL** → defecto D-02 |
| Cuadrillas | Rotación automática, traslado temporal, programación temporal y sustitución se resuelven por vigencia; la otra cuadrilla y la otra planta no cambian | `C1`, `D3`, `D3b` | **PASS** |
| Periodos | Mismo resultado diario con cortes 26→25, 11→10, irregular (1–20 / 21–31/12) y calendario | `E1` ×4 | **PASS** |
| Cierre/reapertura | Un periodo cerrado no se recalcula, el otro sí; reabrir exige motivo; la versión previa queda intacta | `E4` | **PASS** (sin rediseño) |
| Escenario A · planta existente | DIU/NOC, tardanza, domingo, incompleto, falta, noche que cruza el corte | `A1`, `A2` | **PASS** |
| Escenario B · segunda planta | Mismo número de marcador en tres aparatos; padrón y filas separados; acceso denegado | `B1`–`B5` | **PASS** |
| Escenario C · planta nueva | Alta con servicios reales, turnos y cuadrilla propios, importación, cálculo, regularización, versión y Excel | `C1`–`C5` | **PASS** |
| Escenario D · cambios entre plantas | Traslado con vigencia histórica sin duplicar ni perder días; versión por planta | `D1`–`D4` | **PASS** (D4 documenta R3) |
| Escenario E · periodos | Versiones v1/v2 independientes por planta y periodo; la noche del corte consta una sola vez | `E2` | **PASS** |
| Dependencia entre periodos | Una marca del periodo siguiente que completa la noche del corte desactualiza el periodo anterior | `E3` | **FAIL** → defecto D-01 |
| Escenario F · aislamiento | Recalcular y versionar una planta no cambia la otra; alcance efectivo de `RecalcularPeriodoAsync` | `F1`–`F4` | **PASS** (F1 documenta R1) |
| Escenario F · concurrencia | Dos escrituras simultáneas no corrompen nada; la perdedora aborta con mensaje controlado | `F5`, `F6` | **PASS** (F5 documenta R2) |
| Flujo · días especiales | Sábado, domingo, feriado propio y nacional, sobretiempo, por planta | `H1` | **PASS** |
| Flujo · regularizaciones | Autorizada completa el día sin reescribir la marca; solicitada no lo cambia | `C2` | **PASS** |
| Excel · comparación | `TareoDiario` = Excel de trabajo = Excel final, por trabajador y concepto (8 conceptos × 4 trabajadores) | `C5` | **PASS** |
| Excel · estructura | Cuatro hojas principales + Trazabilidad; solo el padrón de la planta y el periodo; incluye a quien no marcó | `C3` | **PASS** |
| Versiones · integridad | Triggers rechazan UPDATE/DELETE; al quitarlos la huella lo delata y no se exporta; la otra planta sigue íntegra | `G4` | **PASS** |
| Esquema migrado | Sin migraciones pendientes, sin cambios de modelo sin migrar, `integrity_check` y `foreign_key_check` limpios | `G3` | **PASS** |
| Duplicación | Reimportar y recalcular dos veces no duplica marcaciones ni jornadas | `G5` | **PASS** |
| Planillas / importes | Ningún flujo escribe `entrega_version_tareo`; las tablas de la versión no tienen columnas de dinero; el Excel final no trae importes | `G6`, `C5` | **PASS** |
| Seguridad · programación, personal, versiones, reportes | Acceso denegado a otra planta (404 o regla de negocio) | `B5`, `C4`, `S1` | **PASS** |
| Seguridad · importación de marcaciones | Un administrador de la planta A no puede cargar marcaciones en un aparato de la B | `S1b` | **FAIL** → defecto D-03 |

Resultado de las 42 pruebas F6-A: **42 correctas**. Las tres marcadas FAIL están escritas como **pruebas de caracterización**:
describen el comportamiento actual (el defecto) y pasan; el día que se corrija el código pasarán a fallar y habrá que invertirlas.

## 2. Defectos demostrados

### D-01 · El control de vigencia no vigila las marcas del día siguiente al periodo — general, severidad media — **CORREGIDO en F6-A2**
> `ServicioReportes` suma al control de vigencia las marcas de `FechaFin + 1` que la jornada del último día puede reclamar: las del trabajador (asignación de ID vigente ese día)
> con turno calculado el último día cuyo fin + `ServicioCalculoTareo.MargenSalida` (6 h) pasa de medianoche, y solo hasta ese límite; también el estado de su carga (anulación/reactivación).
> Regresión: `F6A/NocheDelCorteDeLosPeriodosTests` (7 pruebas; la caracterización `E3` se retiró). Lo que sigue describe el defecto tal como se encontró.

- **Síntoma.** La salida de la última noche de un periodo cae en el día siguiente (ya del periodo siguiente). Si esa marca llega
  después de calcular, el periodo anterior sigue figurando «al día» con la noche **Incompleta**, y se puede congelar así en una versión final.
- **Método.** `E3`: noche 25/11 19:00 con la entrada sola → `Incompleto`; se importa la salida del 26/11 05:21; `EstadoCalculoTareo` del periodo 26/10–25/11 sigue
  `EstaAlDia`; `GenerarVersionAsync` congela el 25/11 como `Incompleto`; recalcular lo cambia a `Puntual`.
- **Causa.** `ServicioCalculoTareo` lee marcaciones hasta `FechaFin + 1` (`hastaVentana`), pero `ServicioReportes` (línea ≈ 589) solo mira `m.FechaHora ≤ rango.Hasta`.
- **Mitigación hasta que se corrija:** después de cargar cualquier archivo que cruce un corte, recalcular **los dos** periodos antes de versionar.

### D-02 · La ficha acepta un turno habilitado solo en otra planta — general, severidad media
- **Síntoma.** Un administrador de la planta Y asigna al alta un turno exclusivo de la planta X y el servicio lo guarda.
- **Método.** `G1b`.
- **Causa.** `ServicioTrabajadores` (alta, edición y, por extensión, carga masiva) no consulta `TurnoPlanta`. Sí lo hacen la programación masiva, las cuadrillas, el cambio de
  turno y el conciliador; en la ficha solo filtra el desplegable (`ConsultaCatalogos`), que no es un control.
- **Alcance real.** En pantalla el desplegable ya se acota por planta, así que por la ficha hace falta un envío manipulado; pero la **carga masiva** indexa *todos* los turnos activos
  por código o nombre (`CatalogosResueltos`, sin filtrar por planta), de modo que un padrón con el turno de otra planta se carga sin aviso por el camino normal.

### D-03 · La importación de marcaciones no se acota por planta — general, severidad media-alta — **CORREGIDO en F6-A1**
> `ServicioImportacion` recibe ahora `IProveedorAlcancePlantas` y valida la planta **real** del aparato (y la declarada) antes de leer el archivo; también acota historial,
> resultado, búsqueda previa, anulación/reactivación y números sin asignar, y no nombra aparatos de unidades ajenas en sus mensajes. Regresión:
> `Seguridad/AislamientoImportacionPorPlantaTests` (11 pruebas; la caracterización `S1b` se retiró). Lo que sigue abajo describe el defecto tal como se encontró.

- **Síntoma.** Un administrador que gestiona solo la planta A carga un archivo en el aparato de la B; sus marcaciones entran al tareo de la B en el siguiente recálculo.
- **Método.** `S1b` (2 filas insertadas en `marcacion_cruda` del aparato de la B; después `RecalcularPeriodoAsync` de la B las muestra como jornada).
- **Causa.** `ServicioImportacion` no recibe `IProveedorAlcancePlantas` y `MarcacionesController` solo exige rol. La importación **provisional** sí está acotada (`SEC_03`).
- **Alcance real.** El desplegable de aparatos de la pantalla sí se acota (`EquiposActivosAsync` aplica el alcance), así que el defecto exige un envío manipulado de un administrador
  autenticado o el uso directo del servicio; por eso es media-alta y no crítica. Pero la regla del proyecto es que el control vive en `Application`, no en la vista.

## 3. Riesgos operativos (no son errores de cálculo)

- **R1 · `RecalcularPeriodoAsync` no recibe planta.** Alcance efectivo = todas las plantas visibles. Un coordinador sin filas en `UsuarioPlanta` recalcula todas, y con ello aplica los cambios pendientes de plantas ajenas (`F1`); un administrador con dos plantas, las dos (`F2`). Es idempotente y no toca versiones congeladas (`F4`), pero no existe «recalcular solo la planta X» para un usuario con alcance amplio.
- **R2 · Dos escrituras simultáneas del mismo periodo se serializan con espera larga.** La que pierde espera el tiempo de espera de SQLite (30 s por omisión: medido 30,2 s con la ganadora terminando en 0,1 s) y aborta con «Otra operación modificó la base… No se guardó nada» (`F5`, `F6`). No hay corrupción: las filas son exactamente las de las operaciones ganadoras y repetir lo perdido completa el resultado.
- **R3 · El traslado de planta desde la ficha rige siempre «desde hoy».** `ServicioTrabajadores.ActualizarInternoAsync` usa `DateTime.Now`; no hay «planta rige desde» (el número de marcador y el turno sí tienen fecha). Un traslado anotado tarde deja los días intermedios en la planta anterior. El dominio (`Trabajador.CambiarPlanta(planta, desde, …)`) sí admite fecha y el cálculo resuelve la planta por día (`D1`, `D2`).

## 4. Hallazgos de configuración y comportamiento documentado

- **Programación de cuadrilla sin `Modalidad`** = `Finita`: un solo pasaje del ciclo; después los días salen `SinHorario` con «La cuadrilla no tiene un ciclo vigente en esa fecha». Hay que elegir `Automática` para rotar de forma indefinida.
- **Tolerancia del turno.** En turno fijo rige tolerancia cero; la tolerancia solo recupera tardanza en jornada de **rotación** y solo si el turno aplica «todos los días» (`CalculadoraTareo.CalcularTardanza`). Un turno de rotación L–S no recupera nada.
- **`MinutosJornadaOrdinaria`** no interviene de lunes a sábado en turno fijo (el ordinario llega al fin teórico del turno); sí en rotación y días no laborables.
- **Turno compartido = acoplamiento entre plantas.** Editar DIU (turno sin plantas habilitadas) desactualiza a todas las plantas que lo usan; editar uno exclusivo solo a la suya (`G2`). Una planta con un horario propio necesita su propio turno con código distinto.
- **Regla de cobertura de aparato** usa el reloj del sistema (`DateTime.Now`): un día pasado sin marcas de un aparato esperado sale `PendienteValidacion` y uno futuro, `Falta`. Las pruebas usan una «ancla» de cobertura para no depender de la fecha de ejecución.
- **Etiquetas por mes.** El nombre de mes del título sale de `FechaInicio` (26/10 → OCTUBRE); el rótulo ya lleva las fechas reales (F5-C3.1). El bono nocturno del Resumen (no del Excel final) usa `DaysInMonth` del día: riesgo económico heredado, fuera de este alcance.
- **Observación de domingo trabajado** menciona «salida anticipada de 141 min» respecto del turno en un día que no es de turno (cosmético).

## 5. Evidencia de aislamiento entre plantas

| Qué | Cómo se demuestra |
|---|---|
| Marcaciones | Mismo número «14» en tres aparatos de dos plantas: cada trabajador recibe solo las suyas (`B1`) |
| Tareo | Un administrador recalcula solo su planta: las filas de la otra conservan `CalculadoEn` y `ModificadoEn` (`B3`, `F2`) |
| Padrón | Sin filas cruzadas; 31 filas por trabajador (`B2`) |
| Versiones | v1/v2 independientes por (planta, periodo); la v1 de una planta no cambia al versionar otra (`F3`, `E2`) |
| Pertenencia histórica | Un trabajador que cambia de planta consta en cada versión solo los días en que estuvo en ella: 15 + 16 = 31 (`D2`) |
| Permisos | Listado, ficha, versión, exportación, programación, reportes: acceso denegado a otra planta; administrador sin plantas, fail-closed (`B4`, `B5`, `C4`, `S1`) |
| Mutación | Quitando el filtro de alcance del recálculo en la copia, **fallan** `B3`, `B4`, `F2` y `D1`: las pruebas detectan la ausencia del control |
| Planta nueva | Su alta, cálculo, versión y Excel no cambian la huella, las filas ni la integridad de la versión de la planta existente (`C3`) |

## 6. Operación de una planta creada dinámicamente (`C1`–`C5`)

Planta `099 «PLANTA NUEVA F6A»`, creada con `IServicioCatalogos`; equipo con `IServicioEquipos`; cuatro turnos propios (`NDIA`, `NNOC`, `RDIA`, `RNOC`)
habilitados solo en ella; cuadrilla rotativa 7×7 automática; cuatro trabajadores dados de alta por un administrador de esa planta; 32 marcas importadas por
`IServicioImportacion`; una regularización autorizada y una solicitada; versión final v1 y exportación.

Resultado: tardanza y recuperación por tolerancia según **los turnos de esa planta** (15 min en `RDIA`, 0 en `RNOC`); la cuadrilla alterna día/noche con el ciclo
programado; el domingo y el sábado de turno fijo se pagan como corresponde; la versión congela 4 trabajadores y 124 días (incluido quien nunca marcó) y **declara** el
incompleto y los días sin marcas como advertencias sin impedir la entrega; el Excel final trae las cuatro hojas principales más Trazabilidad con solo ese padrón; y las
columnas 49–64 (movilidad, reintegros, descuentos) van vacías.

## 7. Comparación `TareoDiario` ↔ Excel de trabajo ↔ Excel final (`C5`)

Para cada uno de los 4 trabajadores y 8 conceptos (faltas, tardanza, ordinarias, extras 25 %, 35 %, 100 %, nocturnas, días trabajados) el valor del tareo diario guardado,
la celda del Excel de trabajo (hoja `Tareo`, columnas 12, 24, 29–33 y 35) y la celda del Excel final (hoja de planta, columnas 12, 24, 40–44, 48) coinciden con tolerancia ≤ 0,005 h.
Los dos libros no tienen el mismo orden de columnas (SUSPENSIÓN en la 13 del de trabajo y en la 15 del final): la prueba lo respeta.

## 8. Clasificación

| Tipo | Elementos |
|---|---|
| **Fallos generales** (afectan a cualquier planta) | D-01, D-02, D-03; R1, R2, R3 |
| **Fallos de configuración** (el sistema es correcto, la configuración lo deja mal) | Programación `Finita` por omisión; tolerancia que solo rige en rotación «todos los días»; turno compartido que acopla plantas; aparato sin archivo cargado (días `PendienteValidacion`, ya cubierto por `FaltaMasivaPorArchivoSinCargarTests`) |
| **Exclusivos de un piloto** | Ninguno en la lógica. Lo específico de las plantas actuales vive en datos: semilla (`DatosSemilla`) y una **lista cerrada de alias** de nombres de unidad y aparato en la carga masiva (`CatalogosResueltos`), que es solo un respaldo: una planta nueva se resuelve por su código o nombre exactos (`CATDYN_02`, `CATDYN_03`) |

## 9. Suites completas (copia fresca del árbol, Release, 20/11/2026 09:50)

| Proyecto | Resultado |
|---|---|
| Domain.Tests | 568 correctas, 14 omitidas, 0 con error |
| Infrastructure.Tests | **1184 correctas, 2 con error** de 1186 (las 42 de F6-A incluidas; los 2 son `CATDATE_08` y `CATDATE_11`, bloqueo externo) |
| Web.Tests | 105 correctas, 0 con error |

Antes de F6-A eran 1142 + 2 en Infrastructure: la diferencia son exactamente las 42 pruebas nuevas. La base principal (2 150 400 bytes, 18/11 08:56:37) y `ProgramData\ControlMarcacion\data`
(vacío) no cambiaron; no se crearon migraciones ni commits, y no se editó nada de `src/`. Verificación de mutación (solo sobre la copia): sin el filtro de alcance del recálculo fallan `B3`, `B4`, `F2` y `D1`.

## 10. Bloqueos externos

`CATDATE_08` y `CATDATE_11` (`ImportadorProgramacionLaboral`) siguen fallando porque leen `artifacts/CAT-DYN-004/programacion-integral.xlsx`, que no existe en el repositorio (`artifacts/` está en `.gitignore`).
Se registran como **bloqueo externo**; no se eliminaron ni se dan por aprobados.

## 11. Conclusión

El **cálculo, el versionado, los Excel y los periodos configurables** son aptos para operar con plantas existentes y futuras: no hay dependencia de ids, códigos ni horarios, y el resultado de cada día no
depende de dónde se corte el periodo. **No** se aprueba todavía la operación multi-planta con varios administradores sin tres condiciones: corregir D-03 (acotar la importación), D-01 (vigilar la ventana
de un día fuera del periodo) y D-02 (validar el turno habilitado en la ficha), o mitigarlos operativamente (un solo coordinador carga y recalcula; recalcular ambos periodos tras cada archivo que cruce un corte;
usar turnos con códigos propios por planta). R1–R3 son de operación y no impiden aprobar.

---

## 12. F6 — Reglas del tareo (validación en minutos)

Pruebas: `F6A/ReglasDelTareoMatrizTests`, `ReglasDelTareoRotacionTests`, `ComparadorDeLibros` (SQLite temporal migrada, servicios reales, planta `013`, periodo 26/10–25/11).
Cada fila es una persona, un día y unas marcas; el esperado está calculado a mano con las reglas documentadas del motor. Formato de minutos: `estado trabajados/ordinarios/HE25/HE35/nocturnos/tardanza/salida anticipada`.
Turno DIU: horario histórico 07:00–17:22 sin refrigerio hasta el 05/11; corregido 07:00–17:21 con 45 min desde el 06/11. NOC: 19:00–05:22 / 19:00–05:21 con 45.

| Id | Escenario | Fecha | Marcas / justificación | Esperado | Calculado | Resultado |
|---|---|---|---|---|---|---|
| A01 | Refrigerio extraordinario: descuento corregido a 30 min | 06/11 | 07:00–17:21 + ajuste 30 | Puntual 591/591/0/0/0/0/0 | Puntual 591/591/0/0/0/0/0 | PASS |
| C01 | Capacitación (licencia con goce) sin marcas | 24/11 | LCG el día completo | AusenciaJustificada 576/576/0/0/0/0/0 | AusenciaJustificada 576/576/0/0/0/0/0 | PASS |
| D01 | DIU puntual | 10/11 | 07:00–17:21 | Puntual 576/576/0/0/0/0/0 | Puntual 576/576/0/0/0/0/0 | PASS |
| D02 | DIU 30 min tarde | 11/11 | 07:30–17:21 | Tardanza 546/546/0/0/0/30/0 | Tardanza 546/546/0/0/0/30/0 | PASS |
| D03 | DIU sale 9 min después (bajo el umbral de HE) | 12/11 | 07:00–17:30 | Puntual 576/576/0/0/0/0/0 | Puntual 576/576/0/0/0/0/0 | PASS |
| D04 | DIU sale 15 min después (umbral de HE) | 13/11 | 07:00–17:36 | Puntual 591/576/15/0/0/0/0 | Puntual 591/576/15/0/0/0/0 | PASS |
| D05 | DIU con 2 h 30 de HE (25 % y 35 %) | 16/11 | 07:00–19:51 | Puntual 726/576/120/30/0/0/0 | Puntual 726/576/120/30/0/0/0 | PASS |
| D06 | DIU sale 81 min antes | 17/11 | 07:00–16:00 | Puntual 495/495/0/0/0/0/81 | Puntual 495/495/0/0/0/0/81 | PASS |
| F01 | Feriado trabajado (miércoles 18/11) | 18/11 | 07:00–17:21 | Puntual 576/576/0/0/0/0/0 [Feriado] | Puntual 576/576/0/0/0/0/0 [Feriado] | PASS |
| H01 | DIU histórico 07:00–17:22 | 03/11 | 07:00–17:22 | Puntual 622/622/0/0/0/0/0 | Puntual 622/622/0/0/0/0/0 | PASS |
| H02 | DIU histórico con 15 min de HE | 04/11 | 07:00–17:37 | Puntual 637/622/15/0/0/0/0 | Puntual 637/622/15/0/0/0/0 | PASS |
| I01 | Solo entrada | 19/11 | 07:00 | Incompleto 0/0/0/0/0/0/0 [SalidaNoRegistrada] | Incompleto 0/0/0/0/0/0/0 [SalidaNoRegistrada] | PASS |
| I02 | Solo salida | 20/11 | 17:21 | Incompleto 0/0/0/0/0/0/0 [IngresoNoRegistrado] | Incompleto 0/0/0/0/0/0/0 [IngresoNoRegistrado] | PASS |
| I03 | Falta real (el aparato sí entregó archivo) | 19/11 | sin marcas | Falta 0/0/0/0/0/0/0 | Falta 0/0/0/0/0/0/0 | PASS |
| L01 | Licencia sin goce | 05/11 | LSG el día completo | AusenciaJustificada 0/0/0/0/0/0/0 | AusenciaJustificada 0/0/0/0/0/0/0 | PASS |
| M01 | Movilidad autorizada 07:00–07:45, entra 07:40 | 23/11 | 07:40–17:21 + permiso 07:00–07:45 | Puntual 536/536/0/0/0/0/0 | Puntual 536/536/0/0/0/0/0 | PASS |
| N01 | NOC puntual cruza medianoche | 09/11 | 19:00–05:21 (+1) | Puntual 576/576/0/0/441/0/0 | Puntual 576/576/0/0/441/0/0 | PASS |
| N02 | NOC con 39 min de HE | 10/11 | 19:00–06:00 (+1) | Puntual 615/576/39/0/480/0/0 | Puntual 615/576/39/0/480/0/0 | PASS |
| N03 | NOC 20 min tarde | 11/11 | 19:20–05:21 (+1) | Tardanza 556/556/0/0/441/20/0 | Tardanza 556/556/0/0/441/20/0 | PASS |
| N04 | NOC que cruza el corte de periodo (25/11→26/11) | 25/11 | 19:00–05:21 (+1) | Puntual 576/576/0/0/441/0/0 | Puntual 576/576/0/0/441/0/0 | PASS |
| N05 | NOC del sábado que entra al domingo | 14/11 | 19:00–05:21 (+1) | Puntual 576/0/120/180/441/0/0 | Puntual 576/0/120/180/441/0/0 | PASS |
| R01 | Regularización autorizada de la salida | 25/11 | 07:00 + salida regularizada 17:21 | Puntual 576/576/0/0/0/0/0 | Puntual 576/576/0/0/0/0/0 | PASS |
| S01 | Sábado de turno fijo: todo sobretiempo | 14/11 | 07:00–15:00 | Puntual 435/0/120/315/0/0/0 | Puntual 435/0/120/315/0/0/0 | PASS |
| S02 | Domingo trabajado: todo al 100 % | 15/11 | 07:00–13:00 | Puntual 315/0/0/0/0/0/0 [DescansoSemanal] | Puntual 315/0/0/0/0/0/261 [DescansoSemanal] | DEFECTO D-04 |

Además (mismas pruebas):

| Escenario | Programación | Resultado |
|---|---|---|
| Rotación semilla 14 DIU / 14 NOC | cuadrilla automática desde 26/10; 31 días | PASS: cada día del tareo = resolvedor = fórmula `(fecha − ancla) mod 28`; 28/10 DIU histórico 622/622; 10/11 NOC 576/576/441; 24/11 DIU 576/576; el domingo dentro del tramo sale `Descanso` (el turno aplica de lunes a sábado) |
| Rotación personalizada 5 DIU / 2 descanso / 5 NOC / 2 descanso | cuatro tramos de descanso de 1 día (el servicio exige descansos de exactamente un día) | PASS: 31 días = resolvedor = fórmula; NOC 3/11 con horario histórico 621/621/441 |
| Excepción autorizada | cambio de turno del 12/11 DIU→NOC, aprobado por otro usuario (separación de funciones) | PASS: el periodo queda desactualizado; tras recalcular el tareo toma el turno del resolvedor (origen Excepción) |
| Día sin archivo del aparato | aparato M-Z de la planta 027 sin archivo el 12/11 | PASS: `PendienteValidacion` / `SinCoberturaDeCarga`, no falta |
| Traslados, sustituciones, traslado de planta | — | Cubiertos por las pruebas de Cuadrillas C4 (`TrasladosTemporales…`, `SustitucionesTemporales…`, `ExcepcionesTurnoB4…`, `ResolvedorProgramacionEfectivaTests`) y por F6-A `D1`–`D3b`; no se duplican |
| TareoDiario = Excel de trabajo = Excel final | 24 personas × 8 conceptos (faltas, tardanza, ordinarias, HE25, HE35, HE100, nocturnas, días trabajados) | PASS (el HE100 incluye el remanente sábado→domingo, derivado como `trabajados − ord − HE25 − HE35`) |
| Modificación efectiva e invalidación | refrigerio del DIU 45→30 desde el 17/11 | PASS: periodo desactualizado, versión rechazada hasta recalcular; v2 cambia 4 días, todos ≥ 17/11 (D06: 495→510); v1 intacta (huella e integridad) |

### Defectos y hallazgos de esta pasada
- **D-04 (menor, general).** En un día de descanso semanal trabajado el motor mide la «salida anticipada» contra el fin del turno (domingo 07:00–13:00 → 261 min). No cambia ningún minuto pagado ni los Excel de tareo, pero aparece en la pantalla de tareo y en el reporte de excepciones. Documentado en la fila `S02`.
- **Ajuste de refrigerio atado a las marcas.** El ajuste solo surte efecto si se registra *después* de calcular el día (guarda las marcas con que se aprobó); registrado antes, se marca «requiere revisión» y se ignora sin avisar. Es diseño, pero es una trampa de orden de operaciones.
- **Ventana y umbral de refrigerio no se configuran por servicio.** `GuardarTurnoRequest` no tiene `HoraInicioRefrigerio`/`HoraFinRefrigerio`/`UmbralSalidaRefrigerio`; el catálogo sembrado no los trae, así que en producción el refrigerio es el descuento fijo del turno. Las reglas de ventana y umbral (F2) solo se ejercitan en pruebas de dominio.
- **Régimen de rotación vs. turno fijo.** Un turno de lunes a sábado en cuadrilla se calcula como turno fijo (ordinario hasta el fin teórico); la jornada ordinaria del catálogo y la recuperación por tolerancia solo rigen en turnos de «todos los días».

## 13. F6 — Conciliación de reglas de negocio (solo lectura y pruebas, 20/11/2026)

Modo: **sin cambios de código productivo**, de Cuadrillas, migraciones, BD principal ni cierres. Pruebas nuevas en
`tests/ControlMarcacion.Infrastructure.Tests/F6A/ConciliacionDeReglasDelTareoTests.cs` (7 pruebas K1–K6, SQLite temporal migrada,
servicios reales, líneas `CONC|…` por la salida estándar). Resultado: **7/7 en verde**: las pruebas fijan el comportamiento
**actual**; lo que no coincide con la regla documentada o está sin confirmar se rotula en la matriz, no se esconde en la prueba.
Calendario: periodo 26/10–25/11/2026, feriado de prueba el 18/11.

### Matriz

| # | Caso | Resultado actual (`TareoDiario`) | Regla configurada | Regla de negocio documentada | Veredicto | Causa precisa | Corrección propuesta |
|---|---|---|---|---|---|---|---|
| 1 | Movilidad autorizada: DIU 07:00–17:21, ingreso 07:40, permiso parcial 07:00–07:45 | 536 trab / 536 ord / tardanza **0** / `Puntual`. Sin permiso: 536 / 536 / tardanza 40. Permiso 07:00–07:30: tardanza 10 | `TipoJustificacion.PermisoParcial` con ventana; DIU vigente 07:00–17:21, refrigerio 45 | `CONTEXT_REGISTER` y CLAUDE.md: el permiso **solo descuenta** tardanza/salida anticipada por solape de intervalos; **no acredita** los minutos de la ventana | **PASS** (comportamiento documentado). Pago de los 40 min cubiertos: **PENDIENTE DE CONFIRMACIÓN** con GCA | Los 536 son minutos realmente marcados (581 brutos − 45). La diferencia se define en `AplicarPermisoParcial` (Domain): solo toca `MinutosTardanza` y `MinutosSalidaAnticipada`, nunca `MinutosTrabajados` ni `MinutosOrdinarios` | Ninguna hasta que GCA diga si la ventana con goce se paga. Si se paga, es **otra** justificación con minutos acreditados (otro rastro), no una excepción dentro del permiso |
| 2 | Sábado de cuadrilla vs turno fijo individual (mismo trabajo, mismas marcas) | **DIU (L–S)**: fijo = cuadrilla = 435 trab / 0 ord / HE25 120 / HE35 315. **Turno «todos los días»** (refrigerio 30): fijo 480 / 0 ord / 120 / 360; cuadrilla 480 / **480 ord** / 0 / 0. Refrigerio idéntico en las dos fuentes | `esRegimenRotativoSemanal = EsTrabajoProgramadoEnRotacion && DiasAplicables == Todos` | VIG-HE-02 (sábado: todo HE, 120 al 25 %, resto al 35 %); ADR 0002: el turno del día lo decide la programación vigente | **PASS** en turnos L–S (la fuente no cambia nada). En turno `Todos` la diferencia es intencional (sábado programado en rotación semanal = ordinario): **PENDIENTE DE CONFIRMACIÓN** de que es la regla de GCA | La diferencia nace de `esRegimenRotativoSemanal`, no de un dato guardado: el mismo turno `Todos` se clasifica distinto según llegue por cuadrilla o por asignación fija | Escribir la regla en el catálogo de reglas (hoy solo está en el código) y pedir a GCA el sí/no para el sábado de cuadrilla con turno `Todos`. Sin cambio de código mientras no responda |
| 3 | NOC sábado→domingo (19:00 → 05:21) | 576 trab = **0 ord / 120 HE25 / 180 HE35 / 276 HE100**; nocturnos 441; fila del domingo 0 min (`Descanso`); viernes→sábado 576 ord sin HE; domingo→lunes 576 todo HE100 | Descuento fijo de refrigerio (45), jornada atribuida al día de inicio | VIG-NOC-WE-02: HE25/35 hasta las 00:00 del domingo y HE100 desde ahí; la jornada se queda en el sábado | **PASS**: 120+180+276 = 576, sin minutos perdidos ni duplicados. Ubicación del refrigerio: **PENDIENTE DE CONFIRMACIÓN** | Con descuento fijo el refrigerio sale del tramo del domingo (300 antes de las 00:00 / 276 después). Con una ventana 21:30–22:15 saldría del tramo del sábado: 120/135/321 y nocturnos 426. La suma sigue en 576 pero el HE100 sube 45 min. `GuardarTurnoRequest` **no permite** configurar ventana/umbral de refrigerio y la semilla no los trae: la variante con ventana solo se probó escribiendo la tabla directamente | Decidir con GCA dónde cae el refrigerio de la NOC y, si es ventana, exponerla en el catálogo (servicio + pantalla) con vigencia por `VersionTurno`. Mientras tanto la regla vigente es el descuento fijo |
| 4 | Feriado trabajado | DIU 07:00–17:21: `tipo=Feriado`, 576 trab / 576 ord / 0 HE en `TareoDiario`; libros: **HE100 9,60 h** y ord/HE25/HE35 en 0. 07:00–19:51: 726 trab = 576 ord + 120 HE25 + 30 HE35; libros: **HE100 12,10 h**. Parcial 07:00–12:00: 255 ord; libros 4,25 h. NOC que inicia el feriado: feriado; NOC que inicia el día previo y cruza: día normal | `TipoDiaNoLaborable`; los exportadores excluyen ordinarios de días no laborables y llevan los trabajados completos a HE100 | FER-NAC-02/08: una sola cantidad física, valorada base + 100 %; el pago ordinario del feriado va aparte. VIG-LIQ-01. FER-NAC-05/06: manda el día de **inicio** de la jornada | **PASS** en clasificación y en los dos libros (`TareoDiario` = Excel de trabajo = Excel final, 0 diferencias). Sin cálculo económico | `TareoDiario` conserva el reparto interno ord/25/35 aun en feriado; los libros lo **reclasifican** a HE100: dos representaciones del mismo hecho, ambas consistentes con la regla pero distintas a la vista | Sin cambio de cálculo. Si se quiere que la pantalla de tareo muestre lo mismo que el Excel, mostrar HE100 derivado en días no laborables (presentación) |
| 5 | Ajuste de refrigerio antes y después del cálculo | **Aprobado antes de calcular**: `Aprobado + REQUIERE REVISIÓN`, no se aplica (576). **Aprobado sobre día ya calculado**: `Aprobado`, pasa a **591** en el acto. **Solicitado**: no cambia el tareo ni con recálculo del periodo; al aprobar otra persona, 591 en el acto. **Marca nueva tras aprobar**: `Aprobado + REQUIERE REVISIÓN`, vuelve a 576 con el descuento automático. Un recálculo completo conserva el ajuste vigente | `AjusteRefrigerio` atado a entrada/salida/turno al aprobar; reemplaza el descuento automático (45→30) | IServicioAjusteRefrigerio: quien registra no aprueba; el ajuste debe corresponder a las marcas aprobadas | **PASS** funcional. Matiz de información al coordinador: **PENDIENTE DE CONFIRMACIÓN** | Aprobar recalcula solo esa jornada (`RecalcularJornadaAsync`), por eso `EstadoCalculoTareo` sigue al día tras aprobar: es correcto, el tareo ya cambió. El coordinador ve `Solicitado/Aprobado/Rechazado/Cancelado` y la marca «requiere revisión» | Mostrar **por qué** un ajuste aprobado quedó en revisión («registrado antes de calcular» vs «cambiaron las marcas»); hoy la marca es la misma. Sin cambio de cálculo |
| 6 | D-04: salida anticipada en descanso semanal | Domingo 07:00–13:00: **261 min** de salida anticipada, 315 trab, 315 HE100. Domingo 09:00–13:00: tardanza 120 + salida anticipada 261. Feriado 09:00–13:00: tardanza 120 + salida anticipada 261. **Sábado de turno fijo**: salida anticipada 0 (regla F2.1), tardanza 120 | `CalcularSalidaAnticipada` mide siempre contra el fin del turno; F2.1 la anula solo en sábado laborable no rotativo | VIG-SAL-01 habla de salida anticipada en jornada de turno; en descanso semanal o feriado no hay turno obligatorio | **FAIL menor** (informativo; no cambia ninguna hora reconocida) | `CalculoTareo.cs` ~1261–1272: la excepción F2.1 cubre solo el sábado laborable fijo; domingo y feriado siguen midiendo contra un horario que ese día no obliga | Mínima: en `Jornada`, junto a F2.1, `if (tipoDiaNoLaborable != TipoDiaNoLaborable.Ninguno) salidaAnticipada = 0;` con un test que fije 261→0 y 315/315 sin cambio. La **tardanza** en esos días (120) tiene el mismo patrón y se decide aparte |
| 7 | Comparación con Excel de trabajo y final | `ComparadorDeLibros` (faltas, tardanza, días trabajados, ordinarias, HE25, HE35, HE100, nocturnas) sobre las cinco personas del feriado: **0 diferencias** | — | — | **PASS** | — | — |

### Hallazgos

1. **D-04 se reproduce** (261 min) y la corrección mínima está identificada; **no se aplicó** (modo solo lectura). Alcance recomendado: descanso semanal **y** feriado, que reproduce los mismos 261.
2. **Refrigerio de la NOC en el cruce a domingo**: hasta 45 min de diferencia en HE100 según sea descuento fijo o ventana; hoy no hay forma de configurarla por servicio.
3. **Sábado de cuadrilla con turno `Todos`** es ordinario y con turno fijo es HE: coherente con el régimen rotativo, pero la confirmación de GCA no está escrita fuera del código.
4. **Ajuste de refrigerio**: sin defecto; solo falta explicar al coordinador el motivo de «requiere revisión».
5. **No se calculó ni comparó ninguna cifra económica.**

### Pendientes de confirmación con GCA

- ¿Se pagan los minutos de la ventana de un permiso con goce (movilidad)? (caso 1)
- ¿El sábado de una cuadrilla con turno de «todos los días» es ordinario, como hoy? (caso 2)
- ¿Dónde cae el refrigerio de la NOC en el cruce sábado→domingo? (caso 3)
- ¿Se informa tardanza o salida anticipada en días de descanso semanal o feriado trabajados? (caso 6)

## 14. F6-R1 — Sábados y refrigerio extraordinario (solo lectura y pruebas, 20/11/2026)

Sin cambios de código productivo, Cuadrillas, cálculos, migraciones ni BD principal. Pruebas en
`tests/ControlMarcacion.Infrastructure.Tests/F6A/SabadoYRefrigerioR1Tests.cs` (R1–R4, SQLite temporal migrada, servicios reales,
`ResolvedorProgramacionEfectiva` para el origen, líneas `R1|…`): **4/4 en verde**, fijan el comportamiento **actual**.
Periodo 26/10–25/11/2026; sábado de prueba 14/11.

### Reglas de referencia de GCA
Sábado trabajado: todo extraordinario (2 h al 25 %, resto al 35 %). Salida ≤ 15:00: no se descuenta refrigerio. Salida > 15:00: se descuentan 45 min.
Turnos, versiones, ventanas y umbrales salen del catálogo; la rotación 14/14 es semilla configurable.

### Matriz actual vs esperado

| # | Caso | Actual | Esperado (GCA) | Veredicto | Causa |
|---|---|---|---|---|---|
| 1 | Mismo sábado 07:00–16:30 por **turno individual, cuadrilla automática, cuadrilla finita y excepción autorizada**, turno de lunes a sábado (07:00–15:45, refrigerio 45) | Las cuatro: 525 trab / 0 ord / **120 HE25 / 405 HE35**, descuento 45. Origen resuelto: `TurnoFijo`, `Cuadrilla`, `Cuadrilla`, `Excepcion` | Todo extraordinario, 120 al 25 %, resto al 35 % | **PASS** (clasificación) | La fuente no cambia nada cuando el turno aplica de lunes a sábado |
| 2 | Mismo sábado con turno **idéntico salvo `DiasAplicables = Todos`** | Individual y excepción: igual que arriba (HE). **Cuadrilla automática y finita: 525 trab / 480 ord / 45 HE25 / 0 HE35** | Sábado trabajado todo extraordinario | **PENDIENTE DE CONFIRMACIÓN** (regla de negocio no representada como dato) | El único parámetro que separa los dos turnos es `Turno.DiasAplicables`: `esRegimenRotativoSemanal = EsTrabajoProgramadoEnRotacion && DiasAplicables == Todos` (`CalculoTareo.cs` ~1170) trata el sábado programado de una cuadrilla de 7 días como jornada ordinaria. Con la excepción autorizada el turno `Todos` vuelve a ser fijo (no hay rotación) |
| 3 | Refrigerio con salida **14:59 / 15:00 / 15:01**, sin `UmbralSalidaRefrigerio` | 14:59 → 434 trab (brutos 479, descuento 45); 15:00 → 435 (descuento 45); 15:01 → 436 (descuento 45) | 14:59 → **479**; 15:00 → **480**; 15:01 → 436 | **FAIL** para 14:59 y 15:00 (descuenta 45 donde GCA no descuenta); PASS en 15:01 | El motor descuenta siempre `MinutosRefrigerio`; no existe regla automática por hora de salida |
| 4 | Lo mismo **con umbral 15:00** (y con umbral + ventana 12:30–13:15) | **Idéntico** al caso 3 en las tres salidas: el umbral no tiene efecto, con o sin ventana | Umbral inclusivo ≤ 15:00 sin refrigerio | **FAIL (regla no representada)** | `CalculoTareo.cs` 1220–1230: `const bool umbralSuprimeRefrigerio = false` (decisión «F2.1.2-cierre»: política pasó a ajuste manual). El campo `UmbralSalidaRefrigerio` y su validación existen pero **nada los lee para calcular**. Las pruebas de dominio `F2_1_*` fijan precisamente que no suprime |
| 5 | ¿Se configuran umbral y ventana desde Turnos? | `GuardarTurnoRequest` y `TurnoListaDto` **no tienen** umbral ni ventana; `Views/Turnos/Editar.cshtml` tampoco. Solo se pueden escribir por BD. Editar un turno desde el servicio (con `RigeDesde`) **no los borra** y la versión nueva los hereda | Catálogo configurable y versionado | **FAIL (configuración faltante)** | `ServicioTurnos.GuardarAsync` (`ServicioTurnos.cs` ~66–77) solo copia los campos del request; `Turno`/`VersionTurno` sí tienen las columnas |
| 6 | Vía manual vigente: `AjusteRefrigerio` aprobado a 0 sobre sábado 14:59 | 434 → **479** trab (120 HE25 / 359 HE35), descuento 0, en el acto | 479 | **PASS** (como excepción por día y con autor) | `IServicioAjusteRefrigerio` reemplaza el descuento automático; es hoy la única forma de cumplir la regla |
| 7 | `TareoDiario` = Excel de trabajo = Excel final, por trabajador (8 trabajadores del caso 1–2) | **0 diferencias** en trabajados, ordinarias, HE25, HE35, HE100, tardanza, nocturnas, faltas, días trabajados | — | **PASS** | — |

### Hallazgo adicional de catálogo
El catálogo rechaza un turno cuya `MinutosJornadaOrdinaria` supere la duración bruta menos el refrigerio
(`ServicioTurnos.cs` ~377: «La jornada ordinaria (480 min) no puede superar la duración efectiva del turno (435 min)»). Por eso un turno
de sábado 07:00–15:00 **no puede** declararse con refrigerio 45 y jornada 480: el sembrado `SAB` lleva refrigerio 0. Cualquier
solución con umbral debe resolver esa tensión (el refrigerio de sábado es condicional a la salida, no un valor fijo del turno).

### Clasificación
- **Defecto del motor:** ninguno en la clasificación del sábado (casos 1, 2, 7 coherentes con lo documentado).
- **Configuración faltante:** umbral y ventana de refrigerio no tienen alta/edición por servicio ni pantalla (caso 5).
- **Regla de negocio no representada:** «sábado con salida ≤ 15:00 no descuenta refrigerio» (casos 3–4): la decisión F2.1.2-cierre la dejó manual; la referencia GCA actual la pide automática.
- **Pendiente de confirmación:** sábado de cuadrilla con turno `Todos` ordinario o extraordinario (caso 2) — la referencia GCA dice «todo extraordinario» sin distinguir el origen.

### Corrección mínima recomendada (no aplicada)
1. **Motor** (`CalculoTareo.cs` ~1220): sustituir la constante `umbralSuprimeRefrigerio = false` por la condición del catálogo: `turno.UmbralSalidaRefrigerio is { } u && salidaReal <= entrada.Fecha.ToDateTime(u)` limitada a **sábado laborable fijo/extraordinario** (el alcance que ya fijan `F2_1_1_AlcanceUmbralRefrigerio` y `F2_1_UmbralSalidaRefrigerioSabado`), conservando la precedencia del `AjusteRefrigerio`. Requiere decidir con GCA el salto 480 → 436 entre 15:00 y 15:01 (advertido en el comentario de `Turno.UmbralSalidaRefrigerio`).
2. **Servicio y pantalla de Turnos:** agregar `HoraInicioRefrigerio`, `HoraFinRefrigerio` y `UmbralSalidaRefrigerio` a `GuardarTurnoRequest`, `TurnoListaDto`, `ServicioTurnos.GuardarAsync` (validar con `Turno.ValidarUmbralSalidaRefrigerio`) y `Views/Turnos/Editar.cshtml`; el versionado ya los hereda.
3. **Catálogo:** decidir cómo declarar el turno de sábado (refrigerio 45 con jornada ≤ duración − 45, o refrigerio 0 + umbral) para no chocar con la validación de jornada.
4. **Sábado con turno `Todos` en cuadrilla:** confirmar con GCA; si debe ser extraordinario, el parámetro a tocar es `esRegimenRotativoSemanal` (o declarar `DiasAplicables = LunesASabado` en el catálogo, que hoy produce el resultado esperado sin cambiar código).

Archivos involucrados: `src/ControlMarcacion.Domain/Asistencia/CalculoTareo.cs`, `src/ControlMarcacion.Domain/Catalogos/Turno.cs`, `VersionTurno.cs`,
`src/ControlMarcacion.Application/Catalogos/Dto/TurnoDtos.cs`, `src/ControlMarcacion.Infrastructure/Persistencia/Servicios/ServicioTurnos.cs`,
`src/ControlMarcacion.Web/Views/Turnos/Editar.cshtml`, `TurnosController.cs`. R2/R3 no se iniciaron.

## 15. F6-R1.1 — Correcciones confirmadas del sábado y el refrigerio (verificación, 20/11/2026)

La sección 14 queda como diagnóstico previo a la corrección: sus pruebas de «comportamiento actual» (`R1`–`R4` originales) fueron
**sustituidas** en `SabadoYRefrigerioR1Tests.cs` por las que fijan el comportamiento corregido. Al abrir esta fase el árbol de trabajo
**ya contenía** la implementación (motor, DTO, servicio, vista y pruebas); en esta pasada se **verificó contra cada punto del
encargo**, se añadió una prueba por fuente de programación y se corrió la suite completa sobre una copia fresca.
Sin migraciones, sin commits, sin tocar Cuadrillas, BD principal ni `ProgramData`.

### Qué hace hoy el sistema
| Punto | Implementación | Prueba |
|---|---|---|
| Umbral de salida desde el catálogo histórico | `CalculoTareo.cs`: `UsaUmbralDeSabado` → con umbral, salida ≤ umbral ⇒ descuento 0; salida > umbral ⇒ `MinutosRefrigerio`. Lee la versión del turno vigente en la fecha (`VersionTurno`). Umbral NULL ⇒ comportamiento anterior | `R1_umbral_inclusivo_conserva_historico_e_invalida_hasta_recalcular` |
| Ajuste manual autorizado tiene prioridad | rama `AjusteRefrigerioMinutos` antes que la del umbral; también al regularizar marcaciones | `R1_ajuste_manual_autorizado_prevalece_sobre_umbral_y_ventana` |
| Umbral y ventana en el catálogo | `GuardarTurnoRequest`, `TurnoListaDto`, `ServicioTurnos.GuardarAsync`, `TurnosController`, `Views/Turnos/Editar.cshtml`; validan `ValidarVentanaRefrigerio` y `ValidarUmbralSalidaRefrigerio`; las versiones nuevas los heredan (edición sin los campos conserva los de la versión vigente; `ActualizarConfiguracionRefrigerio` permite borrarlos) | `R1_catalogo_valida_sab_y_guarda_configuracion_por_vigencia` |
| Turno SAB sin configuración inconsistente | solo para `DiasAplicables == Sabado` con umbral válido, la jornada ordinaria puede igualar la duración bruta aunque haya refrigerio (07:00–15:00, refrigerio 45, jornada 480); en cualquier otro turno sigue rigiendo «jornada ≤ duración − refrigerio» | misma prueba (rechaza `LunesASabado`, ventana a medias y umbral fuera del turno) |
| Sábado de cuadrilla con `Todos` | con umbral configurado el sábado es extraordinario completo (120 HE25 + resto HE35) en cuadrilla automática y finita; **sin umbral** el turno `Todos` en cuadrilla conserva el régimen rotativo (480 ordinarias) | `R1_sabado_con_umbral_es_extraordinario_en_las_cuatro_fuentes_y_coincide_con_los_excels` |
| Domingo y lunes no cambian | con y sin umbral, mismo resultado (495 trab / 480 ord / 15 HE25 en cuadrilla `Todos`) | `R11_las_salidas_de_las_15_horas_…` |
| Invalidación y versiones finales | guardar el turno marca `RequiereRecalculo`; generar una versión final **se rechaza** hasta recalcular; el tareo sigue igual hasta recalcular; tras recalcular cambian solo las fechas desde la vigencia; la versión final anterior conserva su integridad y sus huellas | `R1_umbral_inclusivo_conserva_historico_e_invalida_hasta_recalcular` |

### Resultados obligatorios (entrada 07:00, sábado 14/11, turno con umbral 15:00 y refrigerio 45)
| Salida | Trabajados | HE25 | HE35 | Descuento | Fuentes verificadas |
|---|---|---|---|---|---|
| 14:59 | **479** | 120 | 359 | 0 | individual, cuadrilla automática, cuadrilla finita, excepción autorizada |
| 15:00 | **480** | 120 | 360 | 0 | las cuatro |
| 15:01 | **436** | 120 | 316 | 45 | individual (DIU con umbral) |
| 16:30 | **525** | 120 | 405 | 45 | las cuatro (turno GCA) y DIU |
`TareoDiario` = Excel de trabajo = Excel final: 0 diferencias en ambas pruebas de fuentes y en la de versiones.

### Decisiones técnicas pendientes
1. **El umbral es dato, no semilla.** Ningún turno del catálogo real lo trae (no se creó migración): hasta que el coordinador lo configure en `/Turnos` (p. ej. SAB y el DIU de los sábados de refuerzo), el comportamiento productivo es el anterior. Hay que decidir qué turnos lo reciben y desde qué fecha (`Rige desde`).
2. **Alcance de «sábado extraordinario» = turno con umbral.** Se acotó a turnos que aplican en sábado, diurnos y con umbral dentro del horario, para no imponer la regla a `Todos` sin sustento. Si GCA quiere que **todo** sábado de cuadrilla `Todos` sea extraordinario aunque no tenga umbral, el cambio es un parámetro nuevo del catálogo (no una constante) — pendiente de su confirmación.
3. **`EstadoCalculoTareo` sigue mirando `Turno.ModificadoEn`**: editar un turno marca como desactualizados incluso periodos que la nueva vigencia no toca (sobre-aviso conocido, deliberadamente conservador).
4. Con ventana de refrigerio que no cae íntegra dentro de la jornada, el motor descarta la ventana y descuenta el escalar completo (no reparte parcialmente).

### Cierre de suite de F6-R1.1 (20/11/2026, copia fresca, Release)
Domain.Tests 570 superadas (14 omitidas) · Web.Tests 107 · Infrastructure.Tests 1 231 de 1 233: **las dos fallas son `CATDATE_08` y `CATDATE_11`**, el bloqueo externo ya registrado (archivos de catálogo ajenos), sin relación con R1.1. Con las pruebas de R2 de la sección siguiente, el conjunto `F6A` queda en 67/67.

## 16. F6-R2 — Refrigerio nocturno y horas extraordinarias, sábado → domingo (solo diagnóstico y pruebas, 20/11/2026)

Sin cambios de código productivo, Cuadrillas, motor, detector, reportes, migraciones, BD principal ni cierres. Pruebas en
`tests/ControlMarcacion.Infrastructure.Tests/F6A/NocturnoSabadoDomingoR2Tests.cs` (4 pruebas, SQLite temporal migrada, servicios reales, líneas `R2|…`):
**4/4 en verde** — fijan el comportamiento actual, que coincide con la referencia GCA cuando la ventana está configurada.
Periodos configurables de la prueba: P1 26/10–14/11 y P2 15/11–25/12 (el sábado 14/11 → domingo 15/11 cruza de periodo). La ventana se escribe desde el servicio del catálogo (`GuardarTurnoRequest`), con `RigeDesde`; nada se fija en el motor.

### Cómo reparte el motor (`CalculoTareo.cs`, `Jornada` / `Repartir` / `RefrigerioDeJornada`)
- La jornada se atribuye a la **fecha de inicio** (sábado); el tramo posterior a las 00:00 sigue en esa misma fila y se clasifica como trabajo en descanso semanal (HE100). La fila del domingo queda con 0 minutos y sin marcas (`Descanso`).
- **Con ventana configurada** (`HoraInicioRefrigerio`/`HoraFinRefrigerio` de la versión del turno vigente en la fecha): el descuento es la **intersección real** de la ventana con la jornada trabajada y se resta del tramo donde cae (aquí, el del sábado).
- **Sin ventana**: descuento fijo (`MinutosRefrigerio`) que se resta del **último tramo**, el del domingo; por eso HE25/HE35 salen 120/180 y HE100 276.
- Los nocturnos (22:00–06:00) descuentan solo la parte de la pausa que cae en esa franja.

### Matriz actual / esperado (minutos; turno NOC configurado, entrada 19:00, salida 05:21)

| # | Caso | Trab | Ord | HE25 | HE35 | HE100 | Nocturnos | Esperado GCA | Veredicto | Causa |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | Sin ventana (catálogo real hoy) | 576 | 0 | 120 | **180** | **276** | 441 | 120 / 135 / 321 | **FAIL** (configuración) | Descuento fijo sobre el tramo del domingo; el catálogo sembrado no trae ventana para NOC |
| 2 | Ventana 21:00–21:45 | 576 | 0 | 120 | 135 | 321 | 441 | 576 / 0 / 120 / 135 / 321 | **PASS** | La pausa cae antes de la franja nocturna: no descuenta nocturnos |
| 3 | Ventana 21:30–22:15 (**la de referencia**) | 576 | 0 | 120 | 135 | 321 | 426 | 576 / 0 / 120 / 135 / 321 | **PASS** | 15 min de la pausa caen en 22:00–22:15 |
| 4 | Ventana 22:00–22:45 | 576 | 0 | 120 | 135 | 321 | 396 | igual | **PASS** | La pausa entera cae dentro de la franja nocturna |
| 5 | Individual / cuadrilla automática / finita / excepción autorizada (los cuatro, en cada una de las 4 variantes) | idénticos entre sí | | | | | | iguales | **PASS** | El turno nocturno llega por el resolvedor y no cambia el reparto |
| 6a | Salida anticipada 03:00 | 435 | 0 | 120 | 135 | 180 | 285 | 480 brutos − 45 | **PASS** | Sin «salida anticipada» informada (0): es sábado extraordinario, no hay horario ordinario que contradecir |
| 6b | Salida 05:15 / 05:30 / 05:45 | 570 / 585 / 600 | 0 | 120 | 135 | 315 / 330 / 345 | 420 / 435 / 450 | todo minuto posterior al fin cuenta | **PASS con matiz** | El umbral de 15 min no rige en sábado (VIG-HE-03 es de lunes a viernes): 9 min después de las 05:21 ya se pagan |
| 6c | Entrada tardía 21:50 | 426 | 0 | **105** | 0 | 321 | 426 | tardanza 170; pausa proporcional | **PASS con matiz** | La pausa se descuenta por intersección (25 de 45 min); los 105 min del sábado quedan todos al 25 % porque no alcanzan las 2 h |
| 6d | Salida 21:45 (dentro de la pausa) | 150 | 0 | 120 | 30 | 0 | 0 | — | **PASS** | Intersección de 15 min |
| 6e | Solo entrada / solo salida 05:21 | 0 | | | | | | Incompleto | **PASS** | `Incompleto` con incidencia `SalidaNoRegistrada` / `IngresoNoRegistrado`; la fila del domingo no inventa minutos |
| 7 | Cruce P1→P2 (sáb 14/11 en P1, dom 15/11 en P2) | 576 en P1; **0** en P2 | | 120 | 135 | 321 / 0 | | una sola jornada | **PASS** | Recalcular dos veces ambos periodos es idempotente; suma de los dos = 576 |
| 8 | `TareoDiario` = Excel de trabajo = Excel final | | | | | HE100 **5,35 h** (P1) y 0 (P2) en ambos libros | | 0 diferencias | **PASS** | HE100 se deriva de los trabajados menos ordinarias/25/35 |
| 9 | ¿Ventana configurable desde Catálogo de Turnos? | Sí, vía `GuardarTurnoRequest` / pantalla (R1.1), con `Rige desde`; la versión anterior conserva su valor | | | | | | Sí | **PASS** | Pero solo **intervalo exacto** = refrigerio: «45 min en cualquier momento entre 21:00 y 23:00» se rechaza |
| 10 | Nueva versión final tras cambiar la ventana | Antes del recálculo se rechaza generar; tras recalcular cambia solo desde la nueva vigencia (31/10 y 07/11 intactos); la versión final anterior mantiene integridad y huellas | | | | | | Versión nueva sin tocar la anterior | **PASS** | Vigencia por `VersionTurno` + sellado por huella |

### Diferencias y corrección mínima propuesta
1. **Caso 1 es el único FAIL y es de configuración, no del motor.** La referencia GCA (120/135/321) solo se obtiene si el turno NOC tiene su ventana. Corrección mínima: **cargar la ventana 21:30–22:15 en el turno NOC** desde `/Turnos` con `Rige desde` = fecha acordada (sin migración ni cambio de código). Mientras no se configure, los HE35/HE100 de cada sábado nocturno se reparten 45 min distinto (180/276 vs 135/321) y el Excel final lo reproduce.
2. **La ventana «21:00–23:00» de la regla de referencia no se puede modelar tal cual**: el catálogo exige intervalo exacto. Decidir con GCA si la pausa es **fija** (p. ej. 21:30–22:15, como usa la referencia) o **elegible** por el trabajador dentro de 21:00–23:00. Si es elegible, hace falta un dato nuevo (tramo de ventana permitida) y una regla para ubicar la pausa real — fuera del alcance de este diagnóstico; no hay marcas que digan cuándo se tomó.
3. **Matices a confirmar**: (a) la pausa se descuenta por intersección con lo trabajado (entrada 21:50 ⇒ 25 min), no completa; (b) en sábado no hay umbral de 15 min a la salida; (c) en un nocturno de sábado no se informa salida anticipada.
4. **Versionado**: cualquier corrección futura de ventana debe entrar con `Rige desde` y generar una versión final nueva; el sistema ya lo impone (rechaza generar sin recalcular y conserva las huellas de la anterior).

No se fijó 19:00–05:21 ni la ubicación del refrigerio en el motor: ambos proceden de `VersionTurno`. Archivos involucrados: `Domain/Asistencia/CalculoTareo.cs`, `Domain/Catalogos/Turno.cs`, `VersionTurno.cs`, `Infrastructure/Persistencia/Servicios/ServicioTurnos.cs`, `Web/Views/Turnos/Editar.cshtml`. R3 no se inició.

## 17. F6-R3 — Movilidad empresarial, feriado trabajado y D-04 (implementado, 20/11/2026)

Sin commits, sin despliegue, sin migraciones, sin tocar Cuadrillas ni su resolvedor, la BD principal, los cierres ni cálculos monetarios.
Pruebas nuevas: `tests/ControlMarcacion.Domain.Tests/Asistencia/F1/F6R3_MovilidadFeriadoDescansoTests.cs` (11) y
`tests/ControlMarcacion.Infrastructure.Tests/F6A/MovilidadFeriadoD04R3Tests.cs` (4, SQLite temporal, servicios reales). Los casos «antes» son las
salidas reales de `K1`, `K4` y `K6` (sección 13) corridas contra el código previo.

### Archivos modificados
| Archivo | Cambio |
|---|---|
| `src/ControlMarcacion.Domain/Catalogos/TipoAusencia.cs` | nuevo valor `ComportamientoAusencia.MovilidadEmpresarial = 5` (persistido como texto: sin migración) |
| `src/ControlMarcacion.Domain/Asistencia/CalculoTareo.cs` | `Aplicar`/`AplicarPermisoParcial` reciben la `EntradaCalculo`; nuevo `AcreditarMovilidad`; `Repartir` deja el feriado/descanso trabajado sin ordinarios; D-04 en `Jornada` |
| `src/ControlMarcacion.Infrastructure/Persistencia/Servicios/ServicioTiposAusencia.cs` | la movilidad exige «por horas» |
| `src/ControlMarcacion.Application/Catalogos/Dto/TipoAusenciaDtos.cs`, `src/ControlMarcacion.Web/Views/TiposAusencia/Editar.cshtml` | etiqueta y opción del nuevo comportamiento |
| `CLAUDE.md` | reglas confirmadas |
| Pruebas ajustadas a la nueva representación | `F1_DomingoDescansoFeriado`, `F2_VentanaRefrigerio` (Domain); `FeriadoFechaInicioAcceptanceTests`, `ReglasDelTareoMatrizTests`, `ConciliacionDeReglasDelTareoTests` (Infrastructure) |

`CalculoTareo.cs`, `TipoAusencia.cs` y `TipoAusenciaDtos.cs` ya estaban tocados en el árbol (R1.1 y trabajo previo): las ediciones fueron puntuales (`Edit` sobre texto exacto), sin reescribir el archivo, y no hay cambios concurrentes de C4 en ellos.

### Matriz antes / después (minutos)
| # | Caso | Antes | Después | Esperado GCA | Veredicto |
|---|---|---|---|---|---|
| A1 | DIU 07:00–17:21, entrada 07:40, movilidad 07:00–07:40 | tardanza 0, 536 trab/ord (perdonaba, no acreditaba) | tardanza **0**, **576** trab, **576** ord; `EntradaReal` 07:40 conservada | 576 ordinarios, tardanza 0 | **PASS** |
| A2 | Movilidad 07:00–07:30 (30 de 40) | tardanza 10, 536 | tardanza **10**, **566** | acredita lo autorizado | **PASS** |
| A3 | Retraso sin autorización | tardanza 40, 536 | tardanza 40, 536 (igual) | sin acreditar | **PASS** |
| A4 | Permiso común (no movilidad) 07:00–07:40 | tardanza 0, 536 | tardanza 0, 536 (igual) | no acredita | **PASS** |
| A5 | Cinco trabajadores del mismo incidente | — | los autorizados (40/40 ×3) 576; el de 30/40 566; el no autorizado 536 | cada uno según su autorización | **PASS** |
| A6 | Autorización posterior al cálculo | tareo no cambia | el periodo queda `Desactualizado`, **no deja generar versión final** hasta recalcular; tras recalcular 576; v1 intacta (huellas) y v2 aparte; recalcular dos veces no suma dos veces; una segunda autorización del día se rechaza | recálculo + v2 | **PASS** |
| A7 | Sin marcas falsas | — | 2 marcas crudas del equipo, 1 justificación `PermisoParcial` (tipo movilidad), observación «MOVILIDAD EMPRESARIAL …» | auditoría | **PASS** |
| B1 | Feriado DIU 07:00–17:21 | 576 trab / **576 ord** / 0 / 0 (HE100 derivado 576) | 576 / **0** / 0 / 0 / HE100 **576** | 576 / 0 / 0 / 0 / 576 | **PASS** |
| B2 | Feriado parcial 07:00–12:00 | 255 ord | 255 trab, **0 ord**, HE100 255 | todo HE100 | **PASS** |
| B3 | Feriado con horas adicionales 07:00–19:51 | 726 = 576 ord + 120 HE25 + 30 HE35 | 726, **0/0/0**, HE100 726 | todo HE100 | **PASS** |
| B4 | NOC que inicia en el feriado | feriado, 576 ord | feriado, 576 trab, **0 ord**, HE100 576 | todo HE100 | **PASS** |
| B5 | NOC que inicia el día previo y cruza al feriado | jornada del día previo, 576 ord | **igual** (576 ord, día normal; la fila del feriado queda en 0: sin duplicar) | FER-NAC-05 | **PASS** — la partición a las 00:00 del feriado queda **PENDIENTE DE CONFIRMACIÓN** |
| B6 | Turno fijo / cuadrilla automática / finita / excepción autorizada | iguales entre sí | iguales (576/0/0/0/576) | — | **PASS** |
| B7 | `TareoDiario` = Excel de trabajo = Excel final | libros reclasificaban; el Resumen sumaba ordinarios del feriado | **los tres coinciden**: ord/HE25/HE35 en 0 y HE100 9,60 / 4,25 / 12,10 h; el Resumen ya no suma ordinarios de feriado | coherencia | **PASS** |
| C1 | D-04: domingo 07:00–13:00 | salida anticipada **261**, 315 trab, HE100 315 | salida anticipada **0**, 315 trab, HE100 315 | sin indicador, mismas horas | **PASS** |
| C2 | Domingo 09:00–13:00 | tardanza 120 + salida anticipada 261 | tardanza **120** (se conserva) + salida anticipada 0 | — | **PASS** |
| C3 | Feriado 09:00–13:00 | tardanza 120, salida anticipada 261 | **sin cambio** (120 / 261) | decisión pendiente | **PENDIENTE DE CONFIRMACIÓN** |
| C4 | Lunes 07:00–13:00 y sábado fijo | 261 / 0 | **sin cambio** | no tocar | **PASS** |

### Representación interna y clasificación reportada
Antes el feriado guardaba en `TareoDiario` «ordinario hasta la jornada + 25/35» y **solo los libros** lo reclasificaban a HE100; el Resumen y la pantalla, que suman lo guardado, mostraban ordinarios de feriado. Ahora lo guardado y lo reportado coinciden: ordinarios/HE25/HE35 en 0 y HE100 derivado de los trabajados (no se persiste una columna nueva, no hay duplicación). Las versiones finales ya selladas conservan sus huellas: solo un recálculo de un periodo abierto reescribe sus días.

### Decisiones técnicas pendientes
1. **Alta del tipo de movilidad**: no hay semilla ni migración; el coordinador crea el tipo `MOV` (comportamiento «Movilidad empresarial», por horas) en `/TiposAusencia`. Si GCA lo quiere de fábrica, es una migración de datos aparte.
2. **Carga por incidente**: cada trabajador lleva su propia solicitud (un incidente con N personas son N solicitudes aprobadas); no existe alta masiva. Se puede reutilizar la bandeja de incidencias si se pide.
3. **Una sola justificación por día**: una movilidad y una regularización o permiso común del mismo día se excluyen entre sí (índice único existente).
4. **Alcance de la acreditación**: solo días laborables; en feriado/descanso no hay jornada ordinaria que acreditar. Se acreditan los minutos del cruce ventana ∩ [inicio del turno, entrada], aunque caigan dentro de la tolerancia.
5. **Feriado y tardanza** (C3): se mantienen los indicadores hasta que GCA diga si un feriado trabajado puede tener tardanza/salida anticipada (p. ej. si hubo programación expresa).
6. **NOC que cruza al feriado** (B5): se conserva la regla confirmada FER-NAC-05 (manda el día de inicio); GCA debe decir si «todos los minutos durante el feriado» exige partir la jornada a las 00:00.

## 18. F6-R3.1 — Cierre de regresión y feriados nocturnos (diagnóstico y pruebas, 20/11/2026)

Sin cambios de código productivo, Cuadrillas, resolvedor, migraciones, cierres ni BD principal; sin commits. Pruebas nuevas:
`tests/ControlMarcacion.Infrastructure.Tests/F6A/FeriadosNocturnosYMovilidadR31Tests.cs` (2, SQLite temporal, servicios reales; líneas `R31|…` y `CAL|…`).
Fijan el comportamiento **actual** y el «esperado por día calendario» se imprime y se compara aquí. Calendario de prueba: feriados 18/11 y 19/11 (seguidos) y 22/11 (domingo); NOC 19:00–05:21 con ventana de refrigerio 21:30–22:15 (255 min efectivos antes de las 00:00, 321 después); DIU con ventana 12:30–13:15.

### 1. Feriados que cruzan medianoche (minutos por tramo)
| Caso | Fila del día de inicio (actual) | Esperado por día calendario (regla «lo trabajado dentro del feriado es HE100») | Veredicto | Notas |
|---|---|---|---|---|
| N1 NOC mar 17 → mié 18 (feriado) | 17/11 laborable: 576 trab / **576 ord** / HE100 **0**; fila 18/11: 0 | 17/11: 255 ordinarios · 18/11 (feriado): **321 HE100** | **FAIL** | Hoy manda el día de inicio (FER-NAC-05): los 321 min dentro del feriado salen ordinarios |
| N2 NOC feriado 18 → feriado 19 | 576 trab / 0 ord / **HE100 576** | 255 HE100 + 321 HE100 = 576 | **PASS** | Los dos días son no laborables |
| N3 NOC feriado 19 → laborable 20 | 576 / 0 / **HE100 576** | 255 HE100 (19/11) + 321 del 20/11 como día laborable | **FAIL** contra el calendario; clasificación de los 321 min **PENDIENTE DE CONFIRMACIÓN** | Hoy los 321 min posteriores a las 00:00 también salen HE100 |
| N4 NOC sáb 21 → dom 22 (feriado + descanso) | 576 / 0 / HE25 120 / HE35 135 / **HE100 321** | 255 sábado (HE25/35) + 321 HE100 | **PASS** | Es el reparto por 00:00 del sábado→domingo, que ya existe |
| N5 NOC dom 22 (feriado) → lun 23 | 576 / 0 / **HE100 576** | 255 HE100 + 321 del lunes como día laborable | **FAIL** contra el calendario; 321 **PENDIENTE** | Igual que N3 |
| D1 DIU en feriado que cae domingo | 576 / 0 / HE100 576, coincidencia `FeriadoOrdinario` | 576 HE100 | **PASS** | Sin duplicar por feriado + descanso |
| D2 DIU feriado 07:00–19:51 con ventana y horas adicionales | 726 / 0 / 0 / 0 / HE100 726 | 726 HE100 | **PASS** | Refrigerio descontado del tramo: 771 − 45 |
| Invariantes | En los cinco NOC: suma de filas = 576, fila siguiente = 0; recalcular dos veces da lo mismo | — | **PASS** | No hay minutos duplicados ni perdidos; la jornada sigue atribuida a su fecha inicial |

**Causa de los FAIL (N1, N3, N5):** `Repartir` clasifica toda la jornada con el tipo del día de inicio, salvo el cruce sábado→domingo, que es el único con partición a las 00:00. `EntradaCalculo` solo trae `EsFeriado` del día de inicio, así que el motor no conoce el tipo del día siguiente. La regla escrita en `ACCEPTANCE_RULES` (FER-NAC-05/06, «NEGOCIO CONFIRMADO») es la de fecha de inicio; la regla de esta fase («todos los minutos dentro del feriado») la contradice para N1, N3 y N5. **GCA debe confirmar cuál prevalece.**

### 2. Movilidad
| Caso | Resultado | Veredicto |
|---|---|---|
| 40 de 40 min autorizados | tardanza 0, 576 trab / 576 ord, `EntradaReal` 07:40, justificación #1 | **PASS** |
| 30 de 40 min | tardanza 10, 566 / 566 | **PASS** |
| Autorización posterior al cálculo | tareo sin cambio hasta recalcular, luego 576; recalcular dos veces no suma otra vez | **PASS** |
| Biométrica intacta | las mismas marcas crudas antes y después (sin marcas nuevas) | **PASS** |
| Trazabilidad | justificación `PermisoParcial`/`Aprobada`, 40 min justificados, solicitud de origen, quién la registró, motivo, y el tareo la referencia; la observación dice «MOVILIDAD EMPRESARIAL…» | **PASS** |

### 3. Versiones y Excel
`TareoDiario` = Excel de trabajo = Excel final: **0 diferencias** en las dos pruebas (siete personas de feriados y dos de movilidad). Excel final de la v1 conserva las ordinarias antiguas (**8,93 h**) y el de la v2 lleva las acreditadas (**9,60 h**); la v1 mantiene integridad y huella tras generar la v2. En feriado, ordinarias/HE25/HE35 salen 0 y HE100 coincide con lo guardado.

### Inconsistencias comprobadas
1. **N1/N3/N5**: la clasificación por día de inicio contradice la regla «dentro del feriado» (FAIL arriba). Es de reglas, no de aritmética: ningún minuto se duplica ni se pierde.
2. **Doc vs. regla nueva**: FER-NAC-05/06 siguen «NEGOCIO CONFIRMADO» con la regla de fecha de inicio; hay que reconciliarlos con GCA antes de cambiar el motor.

### Corrección mínima propuesta (no aplicada)
1. **Dato del día siguiente**: añadir a `EntradaCalculo` el tipo del día siguiente (`TipoDiaNoLaborableSiguiente`), que ya puede resolver `ServicioCalculoTareo` con la misma tabla de feriados y el calendario; sin migración.
2. **`Repartir`**: generalizar la rama del sábado (tramo 1 hasta las 00:00 + tramo 2 desde las 00:00), con el refrigerio por ventana ya ubicado, a cualquier jornada que cruce medianoche:
   - N1 (día de inicio laborable, siguiente no laborable): ordinarios = tramo 1 efectivo (255); el tramo 2 (321) queda como remanente que `MinutosExtra100` ya deriva (`trabajados − ord − HE25 − HE35`). **No requiere cambios de esquema.**
   - N3/N5 (día de inicio no laborable, siguiente laborable): hace falta que la fila de inicio pueda guardar los 321 min posteriores como ordinarios o extras; para eso `MinutosExtra100` debe derivarse siempre como `trabajados − ord − HE25 − HE35` (tras R3 es equivalente en los días no laborables) y los libros dejar de excluir ordinarios de filas no laborables. **Decisión de GCA previa:** si esos 321 min son ordinarios o sobretiempo.
3. Pruebas a invertir: las tres pinned `N1`, `N3`, `N5` de esta clase, `K4e` y `B5` de R3.

### 4. Regresión (copia fresca y estable, Release, 20/11/2026, con las correcciones de tests de R3 y las pruebas de R3.1)
| Proyecto | Resultado |
|---|---|
| Domain.Tests | **581 superadas**, 14 omitidas, 0 fallas |
| Web.Tests | **107 superadas**, 0 fallas |
| Infrastructure.Tests | **1 241 superadas, 2 con error de 1 243** |

Las 2 fallas son **`CATDATE_08` y `CATDATE_11`**, clasificadas aparte como **bloqueo externo por fixture ausente** (archivos de catálogo ajenos al repositorio); ninguna toca movilidad, feriados ni descansos. **La suite no queda totalmente aprobada**: pasa todo salvo esos dos casos.

## 19. F6-R3.2 — Corrección de feriados nocturnos (implementado, 23/11/2026)

Sin commits, sin despliegue, **sin migraciones**, sin tocar Cuadrillas ni su resolvedor, cierres, la BD principal ni cálculos monetarios.

### 1. Contraste FER-NAC-05/06 con la regla GCA y decisión

| | FER-NAC-05/06 (antes, «NEGOCIO CONFIRMADO») | Regla GCA de esta fase | Resolución |
|---|---|---|---|
| A qué fila va la jornada | A la fecha de inicio | A la fecha de inicio | **Coinciden: no cambia** |
| Duplicar minutos entre días/periodos | No | No | **Coinciden: no cambia** |
| Tramo posterior a las 00:00 dentro del feriado (NOC laborable→feriado) | No se reclasifica: conserva el día de inicio | HE100 | **Contradicción** → prevalece la regla GCA; FER-NAC-05 queda **modificado** |
| Tramo posterior a las 00:00 fuera del feriado (NOC feriado→día hábil) | Todo es feriado hasta D+1 | Según turno efectivo y régimen | **Contradicción** → prevalece la regla GCA; FER-NAC-06 queda **modificado** |
| Sábado→domingo | VIG-NOC-WE-02 | Se mantiene | Sin cambio |

No quedó una contradicción de negocio sin resolver: la regla de esta fase es la decisión expresa de GCA y sustituye a FER-NAC-05/06 solo en la clasificación de los minutos posteriores a medianoche. El cambio queda documentado en `ACCEPTANCE_RULES.md` (FER-NAC-05/06 y su matriz), `BD_02_HOLIDAY_REST_COINCIDENCE.md`, `BUSINESS_RULES.md` (RN-104), `BUSINESS_RULES_FINAL.md` (FER-004), `ACCEPTANCE_FAILURES.md`, `ROTATION_REST_ACCEPTANCE_SPEC.md`, `CLAUDE.md` y `04-formato-tareo-final.md`.

### 2. Diseño (reutiliza el reparto por tramos calendario del sábado→domingo)

- `EntradaCalculo.EsFeriadoDiaSiguiente` (nuevo): lo resuelve `ServicioCalculoTareo` con la misma tabla de feriados y la planta del día; la consulta de feriados llega un día más allá del periodo (la última jornada de un periodo puede terminar dentro de un feriado del siguiente).
- `CalculadoraTareo.RepartirCruceDeFeriado` (nuevo, privado): parte la jornada a las 00:00 **sin crear filas**. El refrigerio se descuenta del tramo donde cae su ventana (sin ventana, del primero, como el sábado). El tramo fuera del feriado se clasifica con `Repartir` en regla de día hábil (ordinario hasta el fin teórico del turno, sobretiempo después, umbral de 15 min incluido; régimen rotativo conserva la jornada ordinaria programada).
- **El HE100 es siempre el remanente** `trabajados − ordinarios − 25 − 35` (`ResultadoCalculo.MinutosExtra100`). Un feriado completo sigue guardando 0/0/0; un cruce guarda ordinario/25/35 solo del tramo fuera del feriado. **No hay columna nueva.**
- `ProyeccionAl100` (Domain, única regla): la usan el Excel de trabajo (`ServicioReportes`), el Excel final (`ConstructorTareoFinalHistorico`) y la liquidación (`LiquidarPeriodoAsync`).
- Versiones: las nuevas se sellan con `VersionMotor = …/tareo-HE100-v2`; las anteriores (`…v1` o sin marcador) **conservan su proyección** y no se reinterpretan. Una fila vieja que clasificó todo como ordinario (sin remanente) tampoco se toma como cruce.
- Estado del cálculo: un feriado dado de alta el día siguiente al rango marca el tareo como desactualizado.
- La regularización de marcaciones propaga el dato (una salida regularizada se reparte igual que la marca del equipo).

### 3. Archivos modificados

| Archivo | Cambio |
|---|---|
| `src/…/Domain/Asistencia/CalculoTareo.cs` | `EsFeriadoDiaSiguiente`; `MinutosExtra100` = remanente; reparto por tramo en `Jornada`; `RepartirCruceDeFeriado`; `Repartir(reglaDeDiaHabil)`; umbral de 15 min solo fuera del feriado; propagación en `AplicarRegularizacion`; `MinutosEnFranjaNocturna` pasa a `internal` |
| `src/…/Domain/Asistencia/ProyeccionAl100.cs` (nuevo) | proyección del 100 % y sus nocturnos |
| `src/…/Infrastructure/…/ServicioCalculoTareo.cs` | dato del día siguiente; liquidación por concepto |
| `src/…/Infrastructure/…/ServicioReportes.cs` | Excel de trabajo y aviso de «desactualizado» (+1 día) |
| `src/…/Infrastructure/Reportes/ConstructorTareoFinalHistorico.cs`, `HorasExtraCienTareoFinal.cs`, `ServicioVersionesTareo.cs` | Excel final, modo por versión del motor, marcador `v2` |
| Pruebas | `F6R32_FeriadosNocturnosTests` (Domain, 24 casos), `FeriadosNocturnosTramoCalendarioR32Tests` (Infraestructura, 3); ajustadas: `FeriadosEconomiaAcceptanceTests`, `F6R3_…` (B2), `FeriadoFechaInicioAcceptanceTests`, `ConciliacionDeReglasDelTareoTests` (K4), `MovilidadFeriadoD04R3Tests` (B), `FeriadosNocturnosYMovilidadR31Tests`, `ComparadorDeLibros` |

Edición puntual (`Edit`) sobre archivos compartidos; no había cambios concurrentes de Cuadrillas en ellos (mtime sin cambios desde R3).

### 4. Matriz antes / después (minutos exactos)

NOC 19:00–05:21, ventana de refrigerio 21:30–22:15: 255 min efectivos antes de las 00:00 y 321 después. Fila = la de la fecha de inicio.

| # | Caso | Antes (trab / ord / 25 / 35 / **HE100**) | Después (trab / ord / 25 / 35 / **HE100**) | Veredicto |
|---|---|---|---|---|
| 1 | NOC laborable → feriado | 576 / 576 / 0 / 0 / **0** | 576 / **255** / 0 / 0 / **321** | PASS |
| 2 | NOC feriado → laborable | 576 / 0 / 0 / 0 / **576** | 576 / **321** / 0 / 0 / **255** | PASS |
| 3 | Feriado → feriado | 576 / 0 / 0 / 0 / 576 | 576 / 0 / 0 / 0 / 576 | PASS (igual) |
| 4 | Sábado → domingo feriado | 576 / 0 / 120 / 135 / 321 | 576 / 0 / 120 / 135 / 321 | PASS (igual) |
| 5 | Domingo feriado → lunes | 576 / 0 / 0 / 0 / **576** | 576 / **321** / 0 / 0 / **255** | PASS |
| 5b | Sábado feriado → domingo (descanso) | 576 HE100 | 576 HE100 | PASS (igual) |
| 5c | Viernes feriado → sábado | 576 HE100 | 576 / 321 ord / HE100 255 | PASS (la cola se trata como la NOC del viernes) |
| 6a | Laborable → feriado, salida 05:51 (+30 min) | 606 / 576 / 30 / 0 / 0 | 606 / 255 / 0 / 0 / **351** | PASS: dentro del feriado no rige el umbral |
| 6b | Feriado → laborable, salida 05:51 | 606 / 0 / 0 / 0 / 606 | 606 / 321 / **30** / 0 / **255** | PASS: 30 min de HE25 en el día hábil |
| 6c | Feriado → laborable, salida 05:30 (+9 min) | — | 576 / 321 / 0 / 0 / 255 | PASS (umbral de 15 min) |
| 6d | Refrigerio en el segundo tramo (02:00–02:45) | — | N1: 300 ord / 276 HE100; N2: 276 ord / 300 HE100 | PASS |
| 6e | DIU feriado con horas adicionales 07:00–19:51 | 726 HE100 | 726 / 0 / 0 / 0 / 726 | PASS (igual) |
| 7 | Dos periodos (PA 26/10–17/11, PB 18/11–25/12) | — | N1 y N7 viven en PA (la fila del 18/11, primer día de PB, queda en 0 y `Feriado`); sumas por trabajador = minutos de la jornada, sin duplicar | PASS |

Nocturnos físicos (`MinutosNocturnos`) no cambian: 426 min en los casos de 576 min.

### 5. Reportes y versiones (mismas jornadas)

| Salida | N1 (PA) | N3 (PB) | N5 (PB) | N4 (PB) | Veredicto |
|---|---|---|---|---|---|
| `TareoDiario` (h) | 4,25 ord · 5,35 HE100 | 5,35 ord · 4,25 HE100 | 5,35 · 4,25 | 2,00 HE25 · 2,25 HE35 · 5,35 HE100 | — |
| Excel de trabajo | 4,25 / 5,35 | 5,35 / 4,25 | 5,35 / 4,25 | 2,00 / 2,25 / 5,35 | PASS |
| Excel final v1 | 4,25 / 5,35 | 5,35 / 4,25 | 5,35 / 4,25 | 2,00 / 2,25 / 5,35 | PASS |
| Excel final v2 (otra jornada agregada) | — | 5,35 / 4,25 | — | — | PASS |
| Nocturnas al 100 % (Excel final) | — | 1,75 h (105 min) | 1,75 h | — | PASS |

La v1 conserva integridad y huella tras generar la v2; `ComparadorDeLibros` no encuentra diferencias entre `TareoDiario`, Excel de trabajo y Excel final. Recalcular dos veces da el mismo resultado.

Liquidación por concepto (minutos): **PA** ordinarios 510, feriado trabajado 672, descanso 0. **PB** ordinarios 963, HE25 150, HE35 135, descanso semanal trabajado 321 (el sábado→domingo conserva su concepto), feriado trabajado 2 067.

### 6. Efectos sobre FER-NAC-05/06 y pendientes

1. FER-NAC-05/06 quedan **modificados solo en la clasificación posterior a medianoche**; fecha de inicio y no duplicidad se mantienen. Las pruebas `FER_NAC_05/06`, `FER004_01/02`, B2 de R3, K4 y las de R3.1 se reescribieron con el criterio nuevo (no se borró ninguna).
2. **Recálculo obligatorio** tras desplegar en los periodos con feriados trabajados. Las versiones ya selladas no se tocan.
3. **Nocturnos al 100 % en filas mixtas**: no hay columna que los guarde, se derivan de la geometría de la fila. Son exactos si el refrigerio no cae dentro de la cola posterior a las 00:00 que no pasa de las 06:00; fuera de ese supuesto pueden desviarse hasta los minutos del refrigerio. Solución exacta = columna `MinutosExtra100Nocturnos`, que **requiere migración** (no hecha por restricción).
4. **Bono nocturno** (`ServicioReportes`, no se tocó): una NOC laborable→feriado cuenta sus 426 min nocturnos como base del bono, incluidos los 321 dentro del feriado; una NOC feriado→laborable no cuenta ninguno. GCA debe decidir la base antes de pagar el bono en estos cruces.
5. Domingo **no feriado** → lunes y descanso programado con feriado: sin cambio (todo HE100 por el día de inicio); no estaban en el alcance.
6. Tardanza/salida anticipada en feriado (C3 de R3): sin cambio, pendiente de GCA. En pantalla la fila de feriado mixto sigue rotulada «Feriado +100%»; el detalle está en su observación.

### 7. Regresión (copia fresca, Release, 23/11/2026, con las pruebas de esta fase)

| Proyecto | Resultado |
|---|---|
| Domain.Tests | **606 superadas**, 14 omitidas, 0 fallas |
| Web.Tests | **107 superadas**, 0 fallas |
| Infrastructure.Tests | **1 244 superadas, 2 con error de 1 246** |

Las 2 fallas son `CATDATE_08` y `CATDATE_11` (bloqueo externo: fixture ausente, ya clasificadas en R3.1); ninguna toca feriados. **La suite no queda totalmente aprobada**: pasa todo salvo esos dos casos.

## 20. F6-R3.3 — Exactitud de los minutos nocturnos al 100 % (diagnóstico, 23/11/2026)

Solo diagnóstico: sin cambios de código productivo, migraciones, Cuadrillas, cierres ni BD principal. Prueba: `tests/ControlMarcacion.Infrastructure.Tests/F6A/NocturnosHe100ExactitudR33Tests.cs` (conteo minuto a minuto independiente del motor contra `ProyeccionAl100` y el Excel final; líneas `R33|…`).

**Cómo se representa hoy.** `CalculadoraTareo` calcula `MinutosNocturnos` (total físico, sin refrigerio) y los subconjuntos `MinutosExtra25/35Nocturnos`; `TareoDiario` y `DiaTareoCongelado` solo guardan eso. La intersección nocturnos ∩ HE100 **no se guarda**: `ProyeccionAl100` la deriva suponiendo que la cola posterior a las 00:00 cabe entera en la franja 22:00–06:00. La liquidación por concepto usa los nocturnos totales (no la intersección); solo los dos Excel (columna «nocturnas al 100 %») la muestran, y ambos la toman de `ProyeccionAl100`.

| Caso | HE100 total esperado = motor | Nocturnos totales = motor | Nocturnos ∩ HE100 esperado | Proyección = Excel final | Dif. | |
|---|---:|---:|---:|---:|---:|---|
| A laborable→feriado, refrig. 21:30–22:15 | 321 | 426 | 321 | 321 | 0 | PASS |
| B laborable→feriado, refrig. 02:00–02:45 | 276 | 396 | 276 | 276 | 0 | PASS |
| C feriado→laborable, refrig. 21:30–22:15 | 255 | 426 | 105 | 105 | 0 | PASS |
| D feriado→laborable, refrig. 02:00–02:45 | 300 | 396 | 120 | 120 | 0 | PASS |
| E como B, salida 06:30 | 345 | 435 | 315 | 345 | **+30** | FAIL |
| F como D, salida 06:30 | 300 | 435 | 120 | 90 | **−30** | FAIL |
| G turno 20:00–08:00, laborable→feriado, refrig. 02:00–02:45 | 435 | 435 | 315 | 360 | **+45** | FAIL |
| H turno 20:00–08:00, feriado→laborable, refrig. 02:00–02:45 | 240 | 435 | 120 | 75 | **−45** | FAIL |

**Causa.** La derivación mide la cola como un intervalo que arranca a las 00:00 y dura sus minutos *efectivos*; con refrigerio dentro de la cola, la cola física es más larga y, si pasa de las 06:00, el refrigerio ya no «cabe» en la franja. El error es exactamente el refrigerio (o su parte) que queda dentro de la franja nocturna de la cola: ≤ 45 min por jornada, sobrestima en laborable→feriado y subestima en feriado→laborable. Con el refrigerio antes de las 00:00 y la cola dentro de las 06:00 (el caso del turno 19:00–05:21 y 21:30–22:15) es exacto.

**¿Se puede reconstruir desde lo persistido?** No de forma general. Haría falta la hora de inicio del turno, la ventana del refrigerio, el ajuste manual y la gracia/umbral aplicados; la fila no los guarda y la versión sellada solo trae `CodigoTurno`. Recalcular al exportar tampoco sirve: reescribiría el pasado si el horario del turno cambió.

**Impacto en planilla.** Solo la columna «nocturnas al 100 %» (hoja Tareo, trabajo y final) y, por resta, la base ordinaria nocturna; los totales de horas, HE25/35, HE100 total, `MinutosNocturnos` y la liquidación por concepto son exactos. Afecta a turnos cuya cola pasa de las 06:00 con refrigerio dentro de la franja (p. ej. turnos de 12 h) y a toda NOC con el refrigerio programado después de las 00:00 y salida tardía.

**Propuesta mínima (requiere migración; no implementada).**
1. Columna `minutos_extra100_nocturnos INT NULL` en `tareo_diario` y en `version_tareo_dia`. El motor la calcula exacta (conoce los intervalos y el refrigerio) y `ServicioCalculoTareo` la vuelca; `NULL` = fila calculada antes del cambio.
2. `HuellaContenido`: añadir el campo al texto canónico **solo cuando no es nulo**; las huellas de v1/v2 selladas no cambian.
3. Nuevo marcador `VersionMotor …/tareo-HE100-v3` y modo `ProyeccionAl100` «exacto»: usa la columna si existe y, si es `NULL`, conserva la derivación actual. Las versiones v1/v2 siguen proyectándose como hoy; se documenta su margen.
4. La atribución al día de inicio y el cálculo por periodos no cambian (el valor viaja en la misma fila). Requiere recalcular los periodos abiertos con feriados cruzados; los cerrados quedan con la derivación.
5. Justificación de la migración: es la única forma exacta sin reescribir el pasado ni recomputar al exportar. Alternativa sin migración: aceptar el margen documentado (≤ 45 min en los casos de arriba) y exigir que las NOC con refrigerio posterior a las 00:00 no pasen de las 06:00.

## 21. F6-R3.4 — Persistencia exacta de nocturnos HE100 (23/11/2026)

**Resultado:** `MinutosExtra100Nocturnos` (int?, nullable) se calcula en el motor, se persiste en `TareoDiario` y en el
detalle de las versiones finales, y alimenta los dos Excel y la liquidación. Los históricos no cambian.

### Archivos modificados / nuevos
- **Domain:** `Asistencia/CalculoTareo.cs` (`ResultadoCalculo.MinutosExtra100Nocturnos`, `NocturnosAl100`, descanso programado), `Asistencia/ProyeccionAl100.cs` (modo `NocturnosExactos`), `Asistencia/TareoDiario.cs`, `Asistencia/Versiones/{VersionTareo,DiaTareoCongelado,HuellaContenido,ContenidoVersionTareo,ComparadorVersionesTareo}.cs`.
- **Infrastructure:** `Reportes/HorasExtraCienTareoFinal.cs` (marcadores v1/v2/**v3**), `ConstructorTareoFinalHistorico.cs`, `ServicioVersionesTareo.cs` (sella con v3), `ServicioReportes.cs`, `ServicioCalculoTareo.cs`; migración `20261123150140_ExactitudNocturnosHe100` (+ Designer + snapshot).
- **Web:** `Models/VersionesTareoViewModels.cs` (etiqueta «Minutos nocturnos al 100 %»).
- **Docs:** `CLAUDE.md`, `docs/04-formato-tareo-final.md`, esta sección.
- **Pruebas nuevas:** `F6R32_FeriadosNocturnosTests`, `HuellaNocturnosCienR34Tests`, `FeriadosNocturnosTramoCalendarioR32Tests`, `NocturnosHe100ExactitudR33Tests`, `NocturnosHe100ExactosR34Tests`; ajustadas las que fijaban v2 / el esquema anterior.

### Los 8 escenarios de R3.3 contra conteo independiente minuto a minuto
| Escenario | Antes (derivado) | Ahora (v3) |
|---|---|---|
| A–D | 0 | 0 |
| E | +30 | **0** |
| F | −30 | **0** |
| G | +45 | **0** |
| H | −45 | **0** |

Barrido adicional de ~390 combinaciones (turno, refrigerio, hora de salida): diferencia 0 en todas. Las versiones v2 conservan
su proyección derivada (con el margen ya documentado), por diseño.

### Invariantes (verificadas en el barrido y en los escenarios)
nocturnos HE100 ≥ 0; ≤ HE100 total; ≤ nocturnos totales; sin duplicación entre días ni periodos; ordinarias, HE25, HE35 y
HE100 total sin cambio; `TareoDiario` = Excel de trabajo = Excel final.

### Migración
- SQL generado: dos `ALTER TABLE … ADD "minutos_extra100_nocturnos" INTEGER NULL` (`tareo_diario` y `version_tareo_dia`). Aditiva, sin relleno.
- SQLite temporal migrada: 39 migraciones aplicadas, triggers `trg_*_sin_update/sin_delete` intactos.
- BD principal **no tocada**: 2 150 400 bytes, mtime 18/11/2026 08:56:37.428; `C:\ProgramData\ControlMarcacion\data` vacío. No se probó el `Down`.

### Históricos
- La huella añade `|N100:<n>` solo si el valor no es nulo: las huellas de v1/v2 selladas no cambian (hashes de referencia `27fa79c9…` y `83b01820…` iguales).
- Versiones selladas a mano como v1/v2: huella, integridad y Excel derivado idénticos.
- Filas `NULL` conservan la interpretación histórica; nunca se reconstruyen con el catálogo de turnos actual.
- La primera versión v3 tras recalcular difiere de la v2 en las filas con HE100 (esperado).

### Regresión final (snapshot estable, Release)
- Domain: 609 PASS / 0 FAIL (14 omitidas, ya existentes).
- Web: 107 PASS / 0 FAIL.
- Infrastructure: 1 643 PASS / 2 FAIL — únicamente `CATDATE_08` y `CATDATE_11` (fixture externo, bloqueo ya conocido, sin relación con R3.4).

### Notas abiertas
- Comparador de versiones trata `NULL` como 0 al contar diferencias.
- Hay que **recalcular los periodos abiertos** con feriados cruzados para poblar el dato; los cerrados quedan con la derivación.
- La decisión sobre el bono nocturno sigue pendiente de GCA. F6-B no se inició.

## 22. Cierre de integración Cuadrillas (C4/C5) + Tareo F6 (23/11/2026)

**Veredicto: APTO para iniciar F6-B**, con las salvedades de «Pendientes». Sin cambios productivos: solo se agregó una prueba
(`tests/…/F6A/IntegracionCuadrillasTareoF6Tests.cs`). Todo se ejecutó sobre una copia del árbol y SQLite temporal.

### Estado real y conflictos
- El árbol integrado (C4/C5 + F6 + R3.4) compila con 0 advertencias (warnings-as-errors) y su código fuente es idéntico al de la
  regresión de R3.4. No hay commits: todo sigue sin versionar. El modelo no tiene cambios pendientes respecto de las migraciones.
- La BD operativa tiene aplicadas 30 migraciones; **9 pendientes** (F5 versiones, C4/C5 y R3.4). No se abrió ni modificó
  (2 150 400 bytes, mtime 18/11/2026 08:56:37.428; `ProgramData\ControlMarcacion\data` vacío).

### Matriz C4/C5 + F6
| # | Verificación | Resultado | Evidencia |
|---|---|---|---|
| 1 | Rotación configurable (6+1) → turno efectivo en `TareoDiario` | PASS | prueba nueva + C4/C5 existentes |
| 2 | Excepción individual autorizada (DIU→NOC) | PASS | prueba nueva, `ExcepcionesTurnoB4Tests` |
| 3 | Traslado temporal con retorno a la cuadrilla de origen | PASS | prueba nueva, `TrasladosTemporalesCuadrillaTests` |
| 4 | Sustitución parcial sobre un tramo temporal | PASS | prueba nueva, C5, `SustitucionesTemporalesCuadrillaTests` |
| 5 | Feriado laborable→feriado y feriado→laborable con turno efectivo de cuadrilla/excepción/traslado: HE100 total y nocturnos HE100 = conteo minuto a minuto (5 jornadas) | PASS | prueba nueva |
| 6 | Sábado de rotación → domingo de descanso: sin HE100, sin duplicar minutos | PASS | prueba nueva, C4 |
| 7 | Movilidad empresarial + feriado con cuadrillas | PASS | `MovilidadFeriadoD04R3Tests` (existente) |
| 8 | Invariantes N100 (≥0, ≤HE100, ≤nocturnos) en todos los días de los 3 trabajadores | PASS | prueba nueva |
| 9 | Cambio de programación → tareo desactualizado solo para los días/trabajadores afectados; la v2 se rechaza hasta recalcular | PASS | prueba nueva, `DeteccionTareosAfectadosTests` |
| 10 | Recálculo idempotente; v1 → v2 (motor v3); periodo vecino intacto | PASS | prueba nueva |
| 11 | v1 sellada: huella, integridad y cifras del Excel final sin cambio tras la v2 | PASS | prueba nueva |
| 12 | `TareoDiario` = Excel de trabajo = Excel final, por trabajador y concepto, en los dos periodos y en v1 y v2 | PASS | `ComparadorDeLibros` + columnas N100 (38/47) |
| 13 | Triggers de versiones selladas rechazan UPDATE/DELETE sobre la base migrada | PASS | prueba nueva |

### Migraciones (copia de la BD operativa, en el scratchpad)
Se aplicaron las 9 pendientes a una **copia**: 30 → 39 migraciones, 56 → 66 tablas (10 nuevas), 8 columnas nuevas
(`programacion_cuadrilla` ×3, `tareo_diario` ×5), 0 → 23 triggers. Ninguna tabla existente perdió columnas ni filas ni cambió
de contenido. ⚠️ Esa BD es de desarrollo y no tiene filas de tareo ni de programación de cuadrillas, así que los rellenos de datos
de las migraciones C4/C5 los cubren sus pruebas de migración y no este ensayo. `20261117195014_CorreccionTurnosDiuNoc20261106`
(ya aplicada) actualiza turnos semilla e inserta `version_turno` con ids fijos 6 y 7: no es puramente aditiva.

### Regresión final
| Proyecto | PASS | FAIL |
|---|---|---|
| Domain | 609 (14 omitidas) | 0 |
| Web | 107 | 0 |
| Infrastructure | 1 644 | 2 |

**CATDATE_08/11** — bloqueo externo, aparte: leen `artifacts/CAT-DYN-004/programacion-integral.xlsx`, carpeta ignorada por git y
ausente en esta máquina (`DirectoryNotFoundException`). No tienen relación con Cuadrillas, Tareo ni versiones.

### Pendientes (no bloquean F6-B)
1. Recuperar el fixture CAT-DYN-004 o sustituirlo por uno versionado.
2. Desplegar con las 9 migraciones y **recalcular** los periodos abiertos (feriados cruzados, programación efectiva).
3. Revisar los ids fijos 6/7 de `version_turno` en una BD de producción con más versiones.
4. La sustitución parcial solo actúa sobre un tramo temporal vigente (diseño de C5): hay que programar el temporal primero.
