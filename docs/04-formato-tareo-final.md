# Formato del tareo final — especificación verificada

Fuente: `TAREO NOVIEMBRE 2024_PLANTA 1.xls` (CA Outsourcing SAC, periodo 01/11/2024–30/11/2024).
Extraído leyendo el libro con Excel COM: valores **y fórmulas**, no a ojo.

## 1. Cómo está armado el libro de GCA

El archivo trae 8 hojas. Solo tres son entregable; el resto es andamiaje manual:

| Hoja | Rol |
|---|---|
| `Plantilla` | **Hoja de trabajo manual.** 247 columnas: la grilla día por día del mes. Es lo que nuestro motor reemplaza. |
| `Tareo` | **Entregable.** 58 columnas (A:BF). No calcula nada. |
| `Descanso Medico` | **Entregable.** Detalle de DM y subsidios. |
| `Vacaciones-Licencias` | **Entregable.** Dos bloques en una hoja. |
| `Ceco` | Catálogo SAP de centros de costo de Intradevco (antiguo → nuevo). |
| `Hoja1`, `Tareo.`, `Practicante` | Restos de versiones anteriores / planilla de practicantes. |

**El hallazgo que define el diseño:** la hoja `Tareo` es una proyección pura por `VLOOKUP`
contra un rango llamado `DATA`, que es `Plantilla` empezando en la columna B (el DNI es la
clave de búsqueda). Cada celda es literalmente:

```
=VLOOKUP(B7, DATA, 193, 0)     → HRS NORMALES
=VLOOKUP(B7, DATA, 194, 0)     → horas extras 25 %
=M7+O7                          → TOTAL FALTAS = FALTAS + FALTAS JUS.
```

Es decir: `Tareo` no resume nada por sí misma, **transcribe** los totales que la persona de
RRHH cuadró a mano en `Plantilla`. Nuestro sistema calcula esos totales directamente, así
que la exportación escribe valores y `Plantilla` desaparece.

## 2. Hoja `Tareo` — estructura exacta

Encabezado:

| Celda | Contenido |
|---|---|
| `A1` | Razón social (`CA OUTSOURCING SAC`) |
| `A2` | `TAREO MENSUAL (OPERARIOS)` |
| `A3` | `MES: NOVIEMBRE` |
| `AG3` / `AH3` | `DEL` / fecha inicio |
| `AJ3` / `AK3` | `AL` / fecha fin |

Los títulos ocupan tres filas (4 = grupo, 5 = subgrupo, 6 = hoja), y los datos arrancan en
la **fila 7**. La última fila lleva totales por columna.

### Bloque identificación (A–K, título en fila 4)

`N°` · `DNI` · `NOMBRE` · `PLANTA` · `CENTRO` · `CENTRO DE COSTO` · `DESCRIP. CECO` ·
`AREA` · `FECHA INGRESO` · `FECHA CESE` · `OBS`

> Son 11 columnas, según el formato vigente de GCA (`RESUMEN FIN DE MES ... - PLANTA ...`).
> El formato anterior traía además `Texto Centro` y `C. Costo`, que ya no existen; por eso
> todo lo que sigue va corrido una columna a la izquierda respecto de aquel archivo.

### Bloque `REPORTE DE MOVIMIENTO DE PERSONAL EN DIAS` (L–X)

| Col | Título | Índice en `DATA` |
|---|---|---|
| M | FALTAS | 166 |
| N | SUSPENSION | 167 |
| O | FALTAS JUS. | 168 |
| P | TOTAL FALTAS | *fórmula* `=M+O` |
| Q | DM | 169 |
| R | VACACI. | 170 |
| S | LIC. S/ GOC | 171 |
| T | LIC. C/ GOC | 172 |
| U | LIC. PAT. | 173 |
| V | SUB. MAT | 174 |
| W | SUB. ENF | 175 |
| X | PERMISOS | 176 |
| Y | TARDANZA | 177 |

Todo en **días**, salvo `TARDANZA`, que viene en horas decimales (`0.55`, `5.40`).

### Columnas sueltas (Z–AD)

`Ausencias` · `Tardanza` · `Dias Efectivas` · `Dias Pendientes` · `Dias Trabajados`.
**Vienen vacías en todo el archivo**: son de llenado manual.

### Bloque `R E S U M E N` (AE–AM) — el corazón del reporte

| Col | Fila 5 | Fila 6 | Índice |
|---|---|---|---|
| AE | HORARIO DIURNO | HRS NORMALES | 193 |
| AF | | 0.25 | 194 |
| AG | | 0.35 | 195 |
| AH | | 1 | 196 |
| AI | MOVIL S/. | | 202 |
| AJ | HORARIO NOCTURNO | B.NOCT. (HORAS) | 197 |
| AK | | 0.25 | 198 |
| AL | | 0.35 | 199 |
| AM | | 1 | 200 |

Los títulos `0.25` / `0.35` / `1` son **números con formato de porcentaje**, no texto.

### Bloques de ajuste (AN–BF)

`ASIG. FAMILIAR` (AN) y `REINTEGROS` (AO–BF). El bloque de reintegros repite la misma
estructura del resumen (normales, 25 %, 35 %, 100 %, movilidad, nocturno ×4) y le agrega
`VIATICO`, `D.M. (DIAS)`, `SUB. MATERNIDAD (DIAS)`, `SUB. X ACCIDENTE (DIAS)`,
`LIC. PATER. (DIAS)`, `LICENCIA CON GOCE`, `REINT. ASIG. FAMILI`, `REINT. AFECTO`,
`DESC. PAGO INDEBIDO`.

Son **correcciones de periodos anteriores y conceptos de dinero**, cargados a mano por
planilla. Vienen en cero en el archivo modelo.

## 3. Hoja `Descanso Medico`

Títulos en la fila 4, datos desde la 5:

`MES` · `RAZÓN SOCIAL` · `EMPRESA` · `DNI / CE` · `APELLIDOS Y NOMBRES` · `FECHA INICIO` ·
`FECHA FIN` · `DIAS EN EL MES` · `CONTINGENCIA` · `DIAGNÓSTICO` · `CENTRO DE ATENCIÓN` ·
`OBSERVACION`

- `DIAS EN EL MES` es fórmula: `=FECHA FIN − FECHA INICIO + 1`.
- `RAZÓN SOCIAL` = la empresa de GCA (`CA OUTSOURCING SAC`).
- `EMPRESA` = cliente y planta (`INTRADEVCO-PLANTA 01`).
- `CONTINGENCIA` ∈ {`ENFERMEDAD COMUN`, `ACCIDENTE LABORAL`}.
- `CENTRO DE ATENCIÓN` ∈ {`ESSALUD`, `PARTICULAR`}.
- `OBSERVACION` ∈ {`DESCANSO MEDICO`, `SUBSIDIO`} — en la muestra, `SUBSIDIO` aparece
  cuando el descanso supera los 20 días.

## 4. Hoja `Vacaciones-Licencias`

Son **dos tablas apiladas** en la misma hoja.

**Bloque `VACACIONES`** (título `A1`, cabecera fila 2, datos fila 3+):

`N°` · `DNI` · `NOMBRE` · `DIAS` · `FEC_INICIO` · `FEC_TERMINO` · `«Mes del periodo»` ·
`«Mes siguiente»` · `RETORNO`

- `FEC_TERMINO` = `FEC_INICIO + DIAS − 1`
- `RETORNO` = `FEC_TERMINO + 1`
- Las dos columnas de mes reparten los días entre el mes del periodo y el siguiente; sus
  títulos son el **nombre del mes**, así que cambian en cada emisión.

**Bloque `LICENCIAS`** (título `A11`, cabecera fila 12, datos fila 13+):

`MES` · `DNI / CE` · `APELLIDOS Y NOMBRES` · `FECHA INICIO` · `FECHA FIN` ·
`DIAS EN EL MES` · `CONTINGENCIA` · `DIAGNÓSTICO` · `CENTRO DE ATENCIÓN` · `OBSERVACION`

Mismas columnas que `Descanso Medico` sin `RAZÓN SOCIAL` ni `EMPRESA`. En la muestra
`CONTINGENCIA` lleva el tipo (`LICENCIA CON GOCE / GESTANTE`) y las tres últimas van vacías.

## 5. Qué puede llenar el sistema hoy

| Columna del modelo | Origen en el sistema | Estado |
|---|---|---|
| N°, DNI, Apellidos y Nombres | `Trabajador` | ✅ |
| Planta | `Planta` | ✅ |
| F. Ingreso, F. Cese | `Trabajador` | ✅ |
| observacion | derivable del cese / estado | ⚠️ hay que definir el vocabulario |
| FALTAS | `TareoDiario.Estado = Falta` | ✅ |
| FALTAS JUS. | `Estado = AusenciaJustificada` | ✅ |
| TOTAL FALTAS | suma de las dos | ✅ |
| DM / VACACI. / LIC. S/ GOC / LIC. C/ GOC / LIC. PAT. / SUB. MAT / SUB. ENF / PERMISOS | `Justificacion.TipoAusenciaId` → `TipoAusencia.Codigo` (`DM`, `VAC`, `LSG`, `LCG`, `LPAT`, `LMAT`, `SUBE`, `PER`) | ✅ el catálogo sembrado calza 1:1 |
| TARDANZA | `MinutosTardanza / 60` | ✅ |
| HRS NORMALES | `MinutosOrdinarios` | ✅ |
| 0.25 / 0.35 diurnas | `MinutosExtra25` / `MinutosExtra35` | ✅ |
| 100 % diurna | remanente `trabajados − ordinarios − 25 − 35` de cada día (`ProyeccionAl100`): un feriado o domingo completo es todo 100 %; una jornada que cruza medianoche con un feriado aporta solo lo trabajado dentro de él (F6-R3.2) | ✅ derivable |
| B.NOCT. (HORAS) | `MinutosNocturnos` | ✅ |
| 0.25 / 0.35 / 1 nocturnas | `MinutosExtra25Nocturnos` / `MinutosExtra35Nocturnos` / derivado | ✅ el motor ya separa la nocturnidad por tramo |
| SUSPENSION | — | ❌ no existe el concepto: la celda sale **vacía**, no en cero |
| AREA | `AsignacionArea` vigente **en el rango**, no `Trabajador.AreaId` | ✅ con vigencia por fecha |
| CENTRO | `Centro.Codigo` — el `CO_AREA` del catálogo de SAP, vía `Trabajador.CentroCostoId` | ✅ real |
| CENTRO DE COSTO | `CentroCosto.Codigo` — el `CO_SECC` del catálogo de SAP | ✅ real |
| DESCRIP. CECO | `CentroCosto.Descripcion` — el `DE_SECC` del catálogo de SAP | ✅ real |
| AREA | `Area.Nombre` (catálogo interno) | ✅ real; **no se deriva del CECO** |
| MOVIL S/. | días asistidos × `ParametroLegal.ValorMovilidadDiaria` vigente | ✅ |
| ASIG. FAMILIAR | 10 % de `ParametroLegal.RemuneracionMinimaVital` vigente, si `Trabajador.TieneHijos` | ✅ monto fijo mensual, no prorrateado |
| REINTEGROS (18 columnas, AO-BF) | `ReintegroTareo`, capturado a mano en su propia pantalla | ✅ el sistema no los calcula; alguien de planilla los carga por trabajador y periodo |
| Ausencias, Dias Efectivas, Dias Pendientes, Dias Trabajados | — | ⬜ vacías también en el modelo original |
| DM: CONTINGENCIA, DIAGNÓSTICO, CENTRO DE ATENCIÓN | `SolicitudAusencia` | ✅ real; obligatorias en los tipos subsidiados |
| Vacaciones: DIAS, fechas, reparto por mes, RETORNO | `SolicitudAusencia` (`VAC`) | ✅ calculable |
| Licencias: fechas y días | `SolicitudAusencia` | ✅ |

✅ **Centro/Ceco ya usan el catálogo real de SAP**, entregado por GCA
(`CENTROS DE COSTO POR EMPRESA.xlsx`, 106 centros de costo bajo 5 centros SAP: 066D/E/F de
CA Outsourcing, 066G/H de Consulting Advisers) — sembrado en `Organizacion/Centro` y
`Organizacion/CentroCosto`. Se asigna por trabajador en Personal (cascada Empresa → Centro →
Centro de costo, igual que Empresa → Planta → Área → Sección) y queda en
`Trabajador.CentroCostoId` — campo plano, sin vigencia por fecha, igual que Área/Sección hoy.

**Sin aproximación con Área/Sección.** Si el trabajador todavía no tiene `CentroCostoId`
asignado, las tres columnas de CECO salen **vacías**. Rellenarlas con la jerarquía interna
—como se hacía antes de tener el catálogo— produciría un código de centro de costo que no
existe en SAP, y planilla no tiene cómo distinguirlo de uno real. El dato falta y así se ve.

**`AREA` es una columna propia y no se deriva del CECO.** En el archivo de GCA el CECO
`PE21420300` aparece con tres áreas distintas (`COORD. RRHH`, `SUP. PRODUCCION`,
`VOLANTES`), así que es un atributo por trabajador. Área sigue existiendo en Personal y
**convive** con el CECO en vez de haber quedado reemplazada por él.

**`Texto Centro` y `C. Costo` ya no existen.** Eran columnas del archivo modelo anterior
(`TAREO NOVIEMBRE 2024_PLANTA 1.xls`), donde además venían vacías en las 183 filas. El
formato vigente (`RESUMEN FIN DE MES ... - PLANTA ...`) las reemplazó por `CENTRO DE COSTO`
y `AREA`. Al quitarlas, el bloque de identificación pasó de 12 a 11 columnas y el resto de
la hoja corrió una posición a la izquierda: el ancho total es ahora **57 columnas (A-BE)**.

El bono nocturno en soles (D.S. 007-2002-TR, art. 8) **no está en esta hoja**: las 58
columnas de `Tareo` ya están verificadas celda por celda contra el archivo real de GCA, y el
bloque `HORARIO NOCTURNO` (AJ-AM) son horas, sin ninguna celda pensada para soles. Vive en el
**Resumen mensual** (`ResumenTareoDto.MontoBonoNocturno`), que sí es un reporte nuevo, sin la
restricción de calzar con un archivo modelo ya cerrado.

### Brechas de datos: ninguna abierta

Las dos que había están cerradas.

**Detalle clínico del descanso médico** — `SolicitudAusencia` ya guarda contingencia,
diagnóstico y centro de atención, y son **obligatorios** en los tipos cuyo comportamiento es
`Subsidiada` (hoy `DM`, `SUBE` y `SUBA`). La obligatoriedad la decide el comportamiento del
catálogo y no una lista de códigos, así que un tipo subsidiado nuevo la hereda sin tocar
código. Contingencia y centro de atención son enums (`ENFERMEDAD COMUN` / `ACCIDENTE
LABORAL`, `ESSALUD` / `PARTICULAR`) y se escriben en la hoja con el texto exacto del archivo
de GCA, no con el `ToString()` del enum.

> **El diagnóstico es un dato sensible de salud** (Ley 29733, art. 2.5), con protección más
> estricta que un dato personal común. Por eso: la bitácora de auditoría registra que alguien
> lo cambió pero nunca su valor; el listado de solicitudes muestra contingencia y centro de
> atención pero **no** el diagnóstico; y cambiar el tipo de una solicitud a uno no subsidiado
> borra los tres campos, para que no sobreviva un diagnóstico sin causa que lo justifique.

**CECO real** — catálogo `Centro`/`CentroCosto` sembrado desde el archivo que entregó GCA,
asignable por trabajador en Personal.

## Excel histórico de una versión final (F5-B4)

`IServicioExportacionTareoHistorico.ExportarVersionAsync(versionId, usuario)` reproduce el libro de
una versión congelada **leyendo solo `version_tareo` y sus tres tablas hijas** — nunca el padrón, el
CECO, los turnos, las cuadrillas, las incidencias, las solicitudes ni los parámetros vigentes. Antes de
escribir recalcula las dos huellas (`IntegridadVerificada`); si no coinciden con las guardadas no se
entrega nada. Es otra emisión de `ExportadorReportesExcel` (`ExportarTareoHistorico`): la exportación
ordinaria no cambió.

Hojas, según `ejemplo de tareo final detergentes.xlsx`: la de la planta (títulos en la fila 3, datos
desde la 4, más una fila `TOTAL`), `VACACIONES`, `DESCANSO MEDICO`, `LICENCIA` y, al final,
`Trazabilidad`.

- **Horas**: horas decimales = minutos / 60 con dos decimales (`FilaTareoFinalDto.MinutosAHoras`):
  90 min = `1.50`, no `1.30`. La fila `TOTAL` convierte la **suma de minutos**; sumar a mano las horas
  ya redondeadas de cada fila puede diferir en centésimas.
- **Sin dinero**: las columnas monetarias del archivo de referencia (`MOVILIDAD`, reintegros,
  descuentos) conservan su título y van **vacías**. `SUSPENSION` y el segundo bloque `DIAS … TARDANZA`
  (columnas Y:AM) también van vacíos: el sistema no tiene ese dato.
- **Sin diagnóstico**: la versión no lo guarda y la hoja `DESCANSO MEDICO` no tiene esa columna. El
  `DETALLE` de `LICENCIA` es el tipo de licencia; el sustento libre de la solicitud no se exporta.
- **`DIA` (días trabajados)**: días con jornada acreditada por el motor —Puntual o Tardanza con minutos
  trabajados—, tanto si salió de las dos marcas del aparato como de una regularización autorizada (en esos
  días la entrada y la salida reales del aparato pueden ser nulas: la regularización no las reemplaza). No
  cuentan las ausencias justificadas, aunque lleven minutos. ⚠️ No es el «día asistido» de la movilidad del
  tareo ordinario, que exige marca real; si planilla paga movilidad sobre días regularizados es una regla
  de negocio **sin definir**, y este libro no calcula dinero.
- **`OBS`**: solo `CESE` (de la fecha de cese congelada). Las observaciones de cada día (qué marcas hubo, qué se
  regularizó y por qué) están congeladas en `version_tareo_dia` pero no se exportan: el archivo de
  referencia no tiene detalle diario y el motivo de una regularización es texto libre.
- Presentación: anchos fijos por columna (los del archivo de referencia), títulos y tres primeras columnas
  congelados, y celdas sin dato **vacías** (no texto de largo cero).
- No es la huella de las **entradas** del cálculo (programación, horarios, marcaciones,
  justificaciones): esa sigue sin existir.

### Generar el Excel final desde la Web (F5-C1)

- `Tareo → «Generar Excel final»` lleva a `/Asistencia/Versiones`, donde se elige periodo y planta y se envía por
  **POST** (`/Asistencia/GenerarExcelFinal`, con antifalsificación y control de planta). Congela el tareo **ya
  calculado**: no recalcula. Si no está al día, lo rechaza y pide recalcular.
- **Los pendientes ya no bloquean.** Días por validar, incompletos, con incidencia, faltas y trabajadores sin
  marcaciones se congelan tal como están y se informan como advertencia. `PendientesAutorizados` solo es mayor que
  cero si alguien los **autorizó** (`AutorizarPendientes` con responsable y motivo); sin autorización queda en 0 y el
  Excel lo dice. Un día pendiente no es una falta confirmada.
- Sin cambios materiales desde la última versión se **reutiliza** esa (no se duplica); con cambios nace la siguiente y
  se conservan las anteriores. La v2 en adelante exige un motivo («qué cambió»).
- La hoja `Trazabilidad` agrega, **al final**, la sección «Situación de los días al validar» (conteos desde la versión
  congelada). Ninguna fila anterior se movió.

### Validación funcional Trabajo vs Final (F5-C2)

`ValidacionTrabajoVsFinalTests` genera, sobre una misma base SQLite temporal y con el motor real, el libro de trabajo
(`ExportarTareoFinal`) y el libro final (v1, formato Detergentes) con siete casos: DIU con extras y tardanza, NOC,
sábado y domingo trabajados, ausencias justificadas (DM, VAC, LCG, LSG, LPAT, PER), día incompleto, regularización
autorizada junto a una solo solicitada, y un trabajador sin ninguna marcación; más un día en que el aparato no entregó
su archivo (pendiente, no falta).

- Cada cifra (días, horas, tramos, nocturnidad) se compara contra `tareo_diario` sumado aparte, en los dos libros y en
  las celdas. Resultado: 147 comparaciones iguales, 0 diferencias.
- **Fila TOTAL (defecto corregido):** el libro de trabajo sumaba las horas ya redondeadas de cada fila y el final
  convierte la suma de minutos (0.34 vs 0.33 en tardanza, 6.89 vs 6.90 en HE 25 %). El libro de trabajo ahora
  convierte también la suma de minutos.
- **Días trabajados:** en F5-C2 solo el libro final los calculaba; corregido en F5-C2.1 (abajo).
- **Anexos:** vacaciones, descansos médicos y licencias son las mismas filas en ambos; el diagnóstico sale en el libro
  de trabajo y nunca en el final.
- **Diferencias con el archivo de referencia (no corregidas, decisión pendiente):** la hoja `DESCANSO MEDICO` y la hoja
  `LICENCIA` no traen la columna `EMPRESA` (el cliente, «INTRADEVCO») —la versión congelada no guarda el cliente— ni
  `DIAGNÓSTICO` (dato de salud, a propósito); el título de la columna 40 es «HRS ORDINARIAS» y el de la referencia
  «HORAS TRABAJADAS»; la columna E se titula «CENTRO».
- **Control de desactualización** (`EstadoCalculoTareo`): avisa correctamente ante marcaciones cargadas, justificaciones
  aprobadas y regularizaciones aprobadas después del cálculo, y no avisa por una justificación solo solicitada ni por
  generar o exportar. **Falsos positivos conocidos:** renombrar un turno en uso y un cese posterior al periodo marcan
  el tareo como desactualizado sin cambiar ningún día; con el periodo abierto basta recalcular, con el periodo
  **cerrado** no se puede recalcular y la v1 no se puede generar.
- La interfaz ya no muestra «Entregada» / «No entregada» (módulo B6 descartado); las tablas no se tocaron.

### Cierre de coherencia del libro de trabajo (F5-C2.1)

- **`Dias Trabajados` (columna AC) del libro de trabajo ya no va vacía.** Los dos libros usan la misma regla,
  `Domain.Asistencia.DiaTrabajado.Cuenta(estado, minutosTrabajados)`: Puntual o Tardanza con minutos trabajados
  (incluye la jornada acreditada por regularización autorizada). Quedan fuera faltas, pendientes de validar,
  incompletos, descansos y ausencias justificadas (vacaciones, licencias, descanso médico). La calculan
  `ServicioReportes.ArmarFilasTareoAsync` y `ConstructorTareoFinalHistorico` a partir de los resultados del motor;
  hay una sola definición. La fila `TOTAL` del libro de trabajo suma esa columna. Antes/después en el caso de prueba:
  8 días trabajados en total, columna vacía → 8 en ambos libros (3 DIU, 2 NOC, 2 sábado+domingo, 1 regularizado).
  Las otras cuatro columnas manuales (`Ausencias`, `Tardanza`, `Dias Efectivas`, `Dias Pendientes`) siguen vacías.
- **Pantalla `Versiones`:** la columna «Pendientes autorizados / Ninguno» pasa a «Autorización de pendientes /
  Sin autorizar», con la aclaración de que no significa que no haya incidencias (las advertencias y la hoja
  `Trazabilidad` las cuentan). Solo presentación: el contrato y el modelo no cambian.
- **Datos clínicos del libro de trabajo — se conserva el diagnóstico.** Aparece únicamente en la columna
  `DIAGNÓSTICO` de la hoja `Descanso Medico`, que es un requisito vigente (detalle clínico obligatorio de DM, SUBE y
  SUBA; ver «Brechas de datos») y existe en el archivo de referencia de GCA. Quitarlo exigiría decidir antes si
  planilla lo sigue necesitando, así que no se tocó. El libro lo exportan solo `COORDINADOR` y `GERENCIA`. Las columnas
  clínicas de `Vacaciones-Licencias` van vacías y el libro final no lleva ninguna. ⚠️ Pendiente: el `Sustento` de
  una licencia (texto libre de la solicitud) sale en la columna `Observacion` del libro de trabajo; no es clínico por
  diseño pero puede contener texto sensible.

### Rótulos con las fechas reales del periodo (F5-C3.1)

Los periodos son configurables (`FechaInicio`/`FechaFin` del catálogo, p. ej. 26/10–25/11): el nombre del mes (`OCTUBRE`,
que sale de la fecha de inicio) no dice qué días cubre. Solo cambian **rótulos** del libro de trabajo; ninguna columna se
mueve y ningún dato cambia:

- `Tareo!A3`: `MES: OCTUBRE (PERIODO DEL 26/10/2026 AL 25/11/2026)`. Se escribe después del autoajuste de columnas para no
  ensanchar `N°`. Las fechas de `AG3`/`AJ3` siguen donde estaban.
- `Vacaciones-Licencias!G2`/`H2` (antes el nombre del mes y el siguiente): `DIAS EN EL PERIODO (26/10–25/11)` y
  `DIAS FUERA DEL PERIODO`. G sigue siendo «dentro del periodo» y H «el resto de la duración», que incluye los días
  **anteriores** al inicio, no solo «el mes siguiente».
- `Descanso Medico!A2` y la nota junto al título `LICENCIAS`: aclaran que «DIAS EN EL MES» cuenta los días dentro del
  periodo. Los encabezados de esas hojas no se tocan porque se pegan en la plantilla de planilla.
- El **Excel final** (formato Detergentes): ver F5-C3.2 abajo.

### Control de desactualización tras F5-B3.2 (verificado en F5-C3.1)

Con el contexto de programación guardado en cada fila, `EstadoCalculoTareo` compara los parámetros que el cálculo usó
(horario, ventanas, refrigerio, tolerancia, gracia, jornada ordinaria), no `Turno.ModificadoEn`. Renombrar un turno **ya no**
desactualiza el tareo ni, en un periodo cerrado, bloquea generar o reutilizar la v1. Siguen invalidando: marcaciones
cargadas o anuladas, justificaciones aprobadas, un cambio efectivo de cualquiera de esos parámetros (solo desde su fecha
«rige desde»), el turno efectivo de un día y la programación de cuadrillas. Las filas calculadas **antes** de la captura
(sin contexto) siguen avisando por `Turno.ModificadoEn`. El cese registrado después del periodo ya no avisa (F5-C3.2, abajo).

### Excel final: vacaciones por periodo y cese posterior (F5-C3.2)

- **Hoja `VACACIONES` del Excel final.** El título pasa de `VACACIONES OCTUBRE` a
  `VACACIONES OCTUBRE (PERIODO DEL 26/10/2026 AL 25/11/2026)` y la columna H, antes `DIAS EN {mes}`, a
  `DIAS EN EL PERIODO (26/10–25/11)`. G sigue siendo `DIAS FUERA DEL PERIODO`. Posiciones, estructura y cifras no cambian
  (G fuera + H dentro = `Nro dias`); ningún rótulo de esas columnas es ya un nombre de mes. Las hojas `DESCANSO MEDICO` y
  `LICENCIA` conservan sus encabezados `DIAS  EN EL MES` (el formato de GCA): siguen contando solo días dentro del
  periodo, pero su rótulo no lo dice.
- **Cese posterior al periodo.** `EstadoCalculoTareo` descarta una fila de vigencia (vínculo laboral, asignación de planta,
  asignación de ID de marcador) o un evento de la ficha **solo si la bitácora demuestra** que todo lo hecho después del
  cálculo fue mover su fin de vigencia (`FechaCese`/`FechaFin`, y el motivo del cese) y que la fecha anterior y la nueva
  caen **después del último día del rango** (o no existían). El día siguiente al último sigue vigente, así que ni el
  último día ni su continuidad nocturna cambian. Siguen avisando: un cese dentro del rango (incluido su último día), mover
  un cese de fuera a dentro, cambiar el ingreso o la planta, cualquier fila tocada **sin rastro** en la bitácora y un
  detalle ilegible. Lo fijan `CeseYVigenciaDelTareoTests` (con el interceptor de auditoría real) y la prueba central
  compara el tareo recalculado: si recalcular no cambia ni un minuto, el aviso era un falso positivo.
