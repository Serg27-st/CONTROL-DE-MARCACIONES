# Auditoría Fase 0 — Interfaz y Arquitectura Funcional

**Fecha:** 02/12/2026
**Alcance:** solo lectura. No se modificó ningún archivo de `src/`, no se tocó base de
datos, no se ejecutaron migraciones. Esta auditoría cubre los 28 controladores de
`ControlMarcacion.Web`, las ~80 vistas Razor y el layout/CSS compartido, tal como existen
hoy en la rama `sergio4`.

**Cómo leer este documento:** cada hallazgo está etiquetado como **HECHO** (verificado
directamente en el código), **PROBLEMA** (una inconsistencia real, no solo apariencia),
**HIPÓTESIS** (algo que parece un problema pero no se pudo confirmar sin hablar con GCA o
sin leer capas no auditadas en esta fase) o **RECOMENDACIÓN** (una propuesta, no un hecho).
Ningún punto de este documento debe leerse como una decisión ya tomada.

**Importante sobre `CLAUDE.md`:** la sección "Estado actual" del `CLAUDE.md` del
repositorio describe el sistema con mucho más detalle que `docs/03-roadmap.md` (que quedó
desactualizado desde la Fase 6). Esta auditoría usa el código como fuente de verdad y señala
explícitamente dónde ni siquiera `CLAUDE.md` alcanza a describir lo que existe.

---

## 1. Inventario funcional completo

### 1.1 Los 28 controladores, agrupados por módulo de negocio

| Controlador | Módulo (CLAUDE.md) | Roles | # acciones | Nota |
|---|---|---|---|---|
| `CuentaController` | Seguridad | Anónimo | 4 | Login/logout/403 |
| `ConfiguracionInicialController` | Seguridad | Anónimo (`/setup`) | 2 | Wizard de un solo uso, autoprotegido |
| `UsuariosController` | Seguridad | COORDINADOR | 5 | Alta de cuentas; **sin acción de edición visible** (ver §4) |
| `AuditoriaController` | Seguridad | COORDINADOR | 1 | Solo lectura por diseño |
| `TrabajadoresController` | Personal | COORD+ADMIN | 23 | El controlador más grande del sistema |
| `CatalogosController` | Catalogos | COORD+ADMIN | 6 | Motor genérico por clave (empresa, planta, área, sección, tipo doc.) |
| `TurnosController` | Catalogos | COORD+ADMIN | 4 | Reglas propias, fuera del motor genérico |
| `TiposAusenciaController` | Catalogos | COORD+ADMIN | 4 | Idem |
| `PeriodosController` | Catalogos/Asistencia | COORD+ADMIN | 6 | Excluye explícitamente GERENCIA y TRABAJADOR_SOCIAL |
| `FeriadosController` | Catalogos | COORDINADOR | 6 | Sync automático + alta manual |
| `CuadrillasController` | Catalogos | COORD+ADMIN | 9 | El 2º más complejo; flujo con comprobante firmado (HMAC) |
| `EquiposController` | Marcaciones | COORD+ADMIN | 4 | Catálogo raíz de aparatos ZKTeco |
| `MarcadoresController` | Marcaciones | COORD+ADMIN | 4 | Catálogo de IDs de marcador |
| `MarcacionesController` | Marcaciones | COORD+ADMIN (Anular/Reactivar: COORD) | 5 | Carga "oficial" del TXT del ZKTeco |
| `MarcacionesProvisionalesController` | **No documentado** | COORD+ADMIN | 6 | Importación paralela a Marcaciones (ver §5.1) |
| `VinculacionesBiometricasController` | **No documentado** | COORDINADOR | 6 | Conciliación contra respaldo `user.u` |
| `ProgramacionLaboralController` | **No documentado** | COORD+ADMIN | 5 | Importación masiva de programación vía Excel |
| `ProgramacionMasivaController` | **No documentado** | COORD+ADMIN | 8 | 3er camino para asignar turno (ver §5.2) |
| `IncidenciasController` | Asistencia | COORD+ADMIN (Resolver: COORD) | 3 | Bandeja de días no resueltos |
| `JustificacionesController` | Justificaciones | COORD+ADMIN (Resolver: COORD) | 6 | — |
| `DescansosSustitutoriosController` | Asistencia | COORD+ADMIN | 4 | — |
| `AjustesRefrigerioController` | Asistencia | COORD+ADMIN (Resolver: COORD) | 4 | **Sin vista de listado propia** (ver §3) |
| `PreparacionTareoController` | Asistencia | COORD+ADMIN | 1 | Pantalla puramente diagnóstica |
| `AsistenciaController` | Asistencia | COORD+ADMIN | 5 | Núcleo del sistema |
| `ReintegrosController` | Reportes | COORD+ADMIN | 3 | Formulario puntual trabajador+periodo |
| `ReportesController` | Reportes | **COORD+GERENCIA** | 6 | Único controlador que excluye ADMINISTRADOR |
| `SolicitudesController` | Solicitudes | COORD+ADMIN+TRAB.SOCIAL (variable) | 20 | Mezcla 3 sub-flujos no relacionados (ver §5.3) |
| `InicioController` | *(dashboard transversal)* | Autenticado | 2 | Portada |

**HECHO:** 4 controladores activos y con acciones completas —
`ProgramacionLaboralController`, `MarcacionesProvisionalesController`,
`ProgramacionMasivaController`, `VinculacionesBiometricasController` — no aparecen en la
sección "Funciona hoy" de `CLAUDE.md`. La documentación del proyecto está desfasada
respecto del código real en al menos estos cuatro módulos.

### 1.2 Vistas por módulo (inventario)

| Módulo | Pantallas (`.cshtml`) |
|---|---|
| Trabajadores | Index, Crear, Editar, `_PanelTrabajador`, Baja, Historial, Reingresar, CargaMasiva, ReasignarMarcador |
| Marcaciones | Index, Resultado |
| MarcacionesProvisionales | Index |
| Asistencia | Index, Versiones |
| Incidencias | Index |
| PreparacionTareo | Index |
| Reportes | Index, Resumen, Excepciones, `_FiltroReporte` |
| Solicitudes | Index, Crear, Anular, Rechazar, RegistrarSustento, CambiosTurno, CrearCambioTurno, JustificarGrupal, ConfirmarJustificacionGrupal |
| Justificaciones | Index, Crear |
| Cuadrillas | Index, Detalle, Editar, Programar, `_CamposRotacion`, `_RevisionOperacion`, `_ErroresOperacion` |
| Turnos | Index, Editar |
| Marcadores | Index, Editar |
| Equipos | Index, Editar |
| TiposAusencia | Index, Editar |
| Periodos | Index, Editar, Reabrir |
| Feriados | Index, Editar |
| Usuarios | Index, Crear |
| Auditoria | Index |
| Catalogos | Index, Lista, Editar |
| Reintegros | Index, Editar |
| DescansosSustitutorios | Index, Crear |
| AjustesRefrigerio | Index *(sin listado propio dedicado)* |
| ProgramacionMasiva | Index, Seleccion, Previsualizar, Resultado |
| ProgramacionLaboral | Index |
| VinculacionesBiometricas | Index, Previsualizar, Confirmar, Resultado |
| ConfiguracionInicial | Index |
| Cuenta | Ingresar, AccesoDenegado |
| Inicio | Index, Error |

Parciales compartidos: `_Layout.cshtml`, `_LayoutCuenta.cshtml`, `_FiltroTabla.cshtml`,
`_Paginacion.cshtml`, `_GuiaPreparacionTareo.cshtml`.

---

## 2. Mapa de navegación actual

### 2.1 Árbol del menú (`_Layout.cshtml`), por sección visual y rol

```
Inicio                                                    [todo rol autenticado]

Personal y dispositivos                                   [COORD | ADMIN]
 ├─ Personal                      → Trabajadores
 ├─ Vinculación biométrica        → VinculacionesBiometricas      (solo COORD)
 ├─ Equipos marcadores            → Equipos
 └─ Códigos de marcador           → Marcadores

Planificación                                              [COORD | ADMIN]
 ├─ Turnos                        → Turnos
 ├─ Cuadrillas                    → Cuadrillas
 ├─ Importar programación        → ProgramacionLaboral
 ├─ Programación masiva           → ProgramacionMasiva
 └─ Feriados                      → Feriados                      (solo COORD)

Control de asistencia                        [COORD | ADMIN | + TRAB.SOCIAL en Solicitudes]
 ├─ Marcaciones oficiales         → Marcaciones                   (COORD/ADMIN)
 ├─ Incidencias                   → Incidencias                  (COORD/ADMIN)
 ├─ Justificaciones               → Justificaciones               (COORD/ADMIN)
 ├─ Descansos sustitutorios       → DescansosSustitutorios        (COORD/ADMIN)
 └─ Solicitudes                   → Solicitudes                   (COORD/ADMIN/TRAB.SOCIAL)

Tareo y Planillas                                          [COORD | ADMIN]
 ├─ Preparación para tareo        → PreparacionTareo
 ├─ Tareo diario                  → Asistencia
 ├─ Periodos                      → Periodos
 └─ Reintegros y descuentos       → Reintegros

Reportes                                                    [COORD | GERENCIA]
 └─ Reportes y exportaciones      → Reportes

Administración                                              [COORD | ADMIN, algunas solo COORD]
 ├─ Catálogos                     → Catalogos (agrupa visualmente a TiposAusencia)
 ├─ Usuarios                      → Usuarios                      (solo COORD)
 └─ Auditoría                     → Auditoria                     (solo COORD)

Entorno provisional                                         [COORD | ADMIN]
 └─ Marcaciones PMV               → MarcacionesProvisionales
```

**Fuera del menú, por diseño:**
- `CuentaController` — correcto (anónimo, es login).
- `ConfiguracionInicialController` — correcto (wizard de arranque, ruta fija `/setup`, se
  autodesactiva tras usarse).

**PROBLEMA — módulo sin entrada en el menú:** `AjustesRefrigerioController` no tiene ningún
enlace en `_Layout.cshtml` ni vista de listado propia. Solo se llega desde una fila
específica de `Asistencia/Index` o desde `Feriados/Editar`. Un ADMINISTRADOR o COORDINADOR
que no sepa que existe no puede encontrarlo por su cuenta navegando el menú.

### 2.2 Portada (`Inicio/Index`)

**HECHO:** `InicioController` calcula las mismas tres banderas de rol que el layout
(`gestionaTareo`, `veSolicitudes`, `veReportes`) y muestra tarjetas condicionadas:

| Tarjeta | Destino | Visible para |
|---|---|---|
| Marcaciones del periodo | Marcaciones/Index | gestionaTareo |
| Tareo | Asistencia/Index | gestionaTareo |
| Excepciones del periodo | Asistencia/Index?estado=Falta | gestionaTareo |
| Incidencias sin resolver | Incidencias/Index | gestionaTareo |
| Solicitudes de ausencia | Solicitudes/Index?estado=Pendiente | veSolicitudes |
| Reportes | Reportes/Index | veReportes |

**PROBLEMA:** el rol `GERENCIA` solo ve una tarjeta (Reportes) en toda la portada, y
`TRABAJADOR_SOCIAL` solo ve una (Solicitudes). No es un error de código — es coherente con
sus permisos — pero es una portada muy pobre para esos dos roles, que quedan sin ningún
indicador de estado del sistema propio de su trabajo.

**PROBLEMA — navegación paralela duplicada:** `_GuiaPreparacionTareo.cshtml` (incluida en
Inicio y en PreparacionTareo) reconstruye, como una guía paso a paso en `<details>`,
prácticamente el árbol completo del menú (enlaza en cascada a 21 de los 28 controladores).
Es un segundo mapa de navegación que hay que mantener sincronizado a mano con el menú cada
vez que se agrega o reorganiza un módulo — y nada en el código fuerza esa sincronización.

### 2.3 Navegación secundaria (fuera del menú, entre pantallas)

Hechos verificados por grep de `asp-controller`/`asp-action`: el tareo diario
(`Asistencia/Index`) es el hub operativo real del sistema — enlaza a PreparacionTareo,
Periodos, AjustesRefrigerio e Incidencias. Otros cruces relevantes: Marcaciones ↔
Marcadores/Trabajadores (completar padrón), Reportes ↔ Asistencia/Trabajadores/Reintegros,
Cuadrillas/Detalle ↔ Trabajadores, VinculacionesBiometricas ↔
MarcacionesProvisionales/Trabajadores.

**HIPÓTESIS sin confirmar en runtime:** `Solicitudes/JustificarGrupal.cshtml` enlaza a
`TiposAusencia`, pero `TiposAusenciaController` exige rol `Coordinador,Administrador`. Un
usuario `TRABAJADOR_SOCIAL` (que sí puede abrir `JustificarGrupal` si tuviera acceso a esa
acción — a confirmar también si esa acción específica lo permite) podría recibir un 403 al
seguir ese enlace. Se recomienda verificarlo manualmente antes del rediseño, porque si es
real es un defecto a corregir independientemente del rediseño visual.

### 2.4 Matriz de roles → controladores (resumen)

| Rol | Ve en el menú |
|---|---|
| `COORDINADOR` | Los 28 controladores (acceso total) |
| `ADMINISTRADOR` | Todo excepto Feriados, VinculacionesBiometricas, Usuarios, Auditoria (exclusivos de COORDINADOR) y las acciones de Anular/Reactivar/Resolver reservadas a COORDINADOR dentro de otros controladores |
| `GERENCIA` | Solo Inicio y Reportes |
| `TRABAJADOR_SOCIAL` | Solo Inicio y Solicitudes (parcial) |

No se encontraron dos entradas del menú que apunten al mismo controlador/acción (no hay
duplicidad de *ruta* dentro del menú). La duplicidad real, cuando existe, es de
*funcionalidad entre controladores distintos* — ver §5.

---

## 3. Auditoría visual (layout, tablas, formularios, confirmaciones)

### 3.1 Sistema de diseño base

**HECHO:** un único `sitio.css` (2333 líneas), sin frameworks externos ni CDN (justificado
en el propio archivo: la planta puede no tener salida a internet), con variables CSS para
color y 8 pares de colores por turno asignados por hash. `panel-flotante.css` y
`searchable-select.css` son los únicos otros archivos de estilos, ambos acotados a su
componente.

**HECHO:** el encabezado es de dos niveles (identidad / navegación). El propio comentario
del CSS documenta que el menú **ya migró** de "doce enlaces que se apilaban en dos filas" a
una barra con `overflow-x: auto` que se desplaza horizontalmente cuando no caben. Hoy el
menú agrupa 28 controladores en 7 secciones — el propio código reconoce que la navegación
plana dejó de escalar antes de esta auditoría.

### 3.2 Patrones de tabla

**HECHO — paginación "fantasma" en 3 catálogos:** `Turnos/Index`, `Marcadores/Index` y
`Equipos/Index` usan las clases `.paginacion`/`.conteo` (idénticas a las de
`_Paginacion.cshtml`) pero **sin los controles reales de Anterior/Siguiente**, porque estos
catálogos cargan toda la tabla sin paginar. Visualmente es indistinguible de una paginación
real hasta que se intenta pasar de página. Es un **PROBLEMA**, no una hipótesis: el
vocabulario visual miente sobre el comportamiento.

**HECHO:** `TiposAusencia`, `Periodos`, `Feriados`, `Usuarios`, `Catalogos` usan
`_FiltroTabla` (filtro en vivo, correcto para catálogos chicos). `Auditoria` usa
`_Paginacion` real. `Trabajadores`, `Asistencia`, `Incidencias`, `Solicitudes`,
`Justificaciones`, `Reportes` usan `_Paginacion` real server-side.

**HECHO — unidad de paginación correcta en Asistencia:** `Asistencia/Index` pagina por
**trabajador** (no por fila), documentado y verificado como invariante necesario para que
los totales de cabecera sean correctos sin consultas extra.

### 3.3 Patrones de formulario

**PROBLEMA — edición duplicada en Trabajadores:** `Ver`/`Editar` abren un panel flotante
lateral (`_PanelTrabajador.cshtml`) con los mismos campos que la página completa
`Editar.cshtml`. Son dos implementaciones de UI para el mismo CRUD, que hay que mantener
sincronizadas a mano. Ningún otro módulo del sistema duplica así su formulario de edición,
pese a que varios (Cuadrillas, Solicitudes) tienen formularios igual de pesados.

**PROBLEMA — tres mecanismos de búsqueda en una sola pantalla (Trabajadores/Index):** el
filtro "Trabajador" del formulario principal (recarga de página), el bloque "Más filtros"
(recarga), y "Búsqueda rápida" (`#BuscarRapidoInput`, AJAX inline) cubren parcialmente el
mismo objetivo (encontrar a una persona por documento/nombre) con tres mecanismos de
interacción distintos en la misma pantalla.

**HECHO — wizard mejor resuelto:** `ProgramacionMasiva` es el único módulo con un indicador
de progreso explícito y accesible (`<ol class="pmass-pasos">` con `aria-current="step"`).
`Trabajadores/CargaMasiva` y `Solicitudes/JustificarGrupal` numeran sus secciones solo con
`<h2>1. ...</h2>`, sin indicador de paso activo — mismo propósito (wizard multi-paso),
calidad de implementación distinta.

### 3.4 Confirmaciones de acciones destructivas o sensibles

**PROBLEMA — cuatro mecanismos de confirmación coexistiendo sin razón funcional visible:**

| Mecanismo | Dónde |
|---|---|
| `data-confirmar` + `confirmar-accion.js` (diálogo nativo) | Trabajadores, DescansosSustitutorios, Turnos, Marcadores, Equipos, Catálogos — la mayoría |
| `<details>` + checkbox literal "Confirmo el cambio de estado" | Cuadrillas (CambiarEstado) |
| `onsubmit="return confirm(...)"` inline en JS | AjustesRefrigerio (Aprobar/Rechazar/Retirar) |
| Página dedicada de previsualizar → confirmar | ReasignarMarcador, ProgramacionLaboral, VinculacionesBiometricas, Cuadrillas (CorrerRotacion/SumarIntegrantes), ProgramacionMasiva |

El cuarto patrón (previsualizar→confirmar) tiene sentido propio para operaciones masivas o
irreversibles — no es el problema. El problema son los primeros tres: tres formas
distintas de pedir "¿estás seguro?" para operaciones de la misma naturaleza (cambiar
estado, aprobar/rechazar un registro puntual), sin que el dominio explique la diferencia.

### 3.5 Discontinuidad visual deliberada: PMV

**HECHO:** `MarcacionesProvisionales` usa un vocabulario CSS completo y aislado (`pmv-*`),
con su propio filtro en vivo reimplementado en JS en vez de reutilizar `_FiltroTabla.js`.
El propio CLAUDE.md lo documenta como "módulo independiente" a propósito. Es la mayor
discontinuidad visual del sistema, pero está señalada como intencional — se incluye aquí
para que la decisión de mantenerla o integrarla se tome con el dato completo, no porque sea
un defecto no reconocido.

### 3.6 Tabla resumen de auditoría visual

| Módulo | Patrón de tabla | Confirmación usada | Problema principal |
|---|---|---|---|
| Trabajadores | Paginación real | `data-confirmar` | Formulario duplicado; 3 buscadores |
| Marcaciones | Calendario + `<details>` | `data-confirmar` | — |
| MarcacionesProvisionales | Filtro JS propio (`pmv-*`) | — | Vocabulario aislado (intencional) |
| Asistencia | Paginación por persona | — | Versiones debería ser pestaña, no página aparte |
| Cuadrillas | Sin paginar (chico) | Checkbox en `<details>` | Confirmación distinta al resto |
| Turnos / Marcadores / Equipos | **Paginación falsa** | `data-confirmar` | Clases `.paginacion` sin controles reales |
| AjustesRefrigerio | Sin paginar | `confirm()` inline | 3er patrón de confirmación; sin entrada en menú |
| ProgramacionMasiva | — | Previsualizar→Confirmar | Mejor wizard del sistema (ejemplar) |
| Solicitudes | Paginación real | Mixto | 3 sub-flujos sin relación de UI entre sí |

---

## 4. Matriz de problemas UX/UI

| # | Hallazgo | Tipo | Módulo(s) | Severidad aparente |
|---|---|---|---|---|
| 1 | Paginación visual sin controles reales | PROBLEMA | Turnos, Marcadores, Equipos | Media — confunde, no rompe |
| 2 | Formulario de edición duplicado (panel + página) | PROBLEMA | Trabajadores | Media — costo de mantenimiento |
| 3 | Tres buscadores superpuestos en una pantalla | PROBLEMA | Trabajadores | Media — confusión de usuario |
| 4 | Cuatro mecanismos de confirmación distintos | PROBLEMA | Transversal (Cuadrillas, AjustesRefrigerio, resto) | Media — inconsistencia de aprendizaje |
| 5 | Módulo sin entrada en el menú | PROBLEMA | AjustesRefrigerio | Alta — funcionalidad invisible |
| 6 | Guía de navegación paralela al menú, sin sincronización forzada | PROBLEMA | `_GuiaPreparacionTareo` | Media — riesgo de desincronía futura |
| 7 | Posible 403 al seguir un enlace legítimo de la UI | HIPÓTESIS | Solicitudes → TiposAusencia | Alta si se confirma |
| 8 | Portada pobre para GERENCIA y TRABAJADOR_SOCIAL (1 tarjeta) | PROBLEMA | Inicio | Baja — no rompe nada, pero desaprovecha la pantalla |
| 9 | `Usuarios/Index` sin acción visible de editar un usuario existente | HIPÓTESIS | Usuarios | Media si se confirma — obligaría a dar de baja y recrear |
| 10 | Documentación (`CLAUDE.md`) no describe 4 módulos activos | PROBLEMA (de documentación, no de UI) | Transversal | Alta para cualquier rediseño — se podría planear sin saber que existen |
| 11 | Wizard sin indicador de progreso en 2 de 3 flujos multi-paso | PROBLEMA | CargaMasiva, JustificarGrupal | Baja — cosmético, pero afecta confianza del usuario en pasos largos |

---

## 5. Matriz de funcionalidades duplicadas o fragmentadas

Ninguno de estos puntos se declara "duplicado" solo por el nombre: cada uno fue verificado
leyendo qué hace el código, como pide el encargo.

### 5.1 Dos caminos para cargar marcaciones del ZKTeco

`MarcacionesController` (flujo "oficial": carga del TXT definitivo, con anulación y
verificación de origen por serie) y `MarcacionesProvisionalesController` (importación
paralela, con su propio historial y exportación, bajo el rótulo "entorno provisional" en el
menú). **HIPÓTESIS, no hecho:** no se leyó `IServicioImportacionProvisional` vs.
`IServicioImportacion` en esta pasada, así que no se puede afirmar que resuelvan la misma
necesidad de negocio — solo que **desde la UI** son dos pantallas de "cargar marcaciones"
con apariencia y flujo distintos. Confirmar con GCA si PMV es un flujo de borrador/prueba
antes de oficializar, o si es redundante.

### 5.2 Tres caminos para asignar el turno de un trabajador

| Camino | Dónde | Caso de uso aparente |
|---|---|---|
| Ficha individual | `TrabajadoresController` (panel de asignación) | Un trabajador, un cambio puntual |
| Rotación por cuadrilla | `CuadrillasController.Programar` | Un grupo que rota junto, de forma recurrente |
| Asignación masiva directa | `ProgramacionMasivaController` | Un grupo puntual, no necesariamente una cuadrilla formal |

**HECHO:** los tres existen y los tres están activos. **PROBLEMA:** ninguna pantalla
explica cuál usar cuándo — un operador nuevo tiene que conocer el dominio para saber que
"cuadrilla" es para rotación recurrente y "programación masiva" es para un cambio puntual a
varios. Es un candidato fuerte para unificarse bajo una sola entrada "Asignar turno" con
tres modos explícitos, en vez de tres módulos separados del menú.

### 5.3 `SolicitudesController` mezcla tres sub-flujos sin relación de UI

El mismo controlador (20 acciones) implementa: (a) solicitudes de ausencia individuales
(crear/aprobar/rechazar/anular/sustento), (b) cambios de turno puntuales con su propia
aprobación, y (c) justificación grupal por movilidad empresarial (wizard de 4 secciones,
estructuralmente parecido al de ProgramacionMasiva). Son tres necesidades de negocio
relacionadas (todas tocan la asistencia de alguien) pero sin ningún punto de entrada común
en la UI — hoy conviven porque comparten controlador, no porque el usuario las perciba como
una sola cosa.

### 5.4 Patrón de aprobación "registrar pendiente → resolver" implementado 3 veces

`IncidenciasController.Regularizar/.Resolver`, `JustificacionesController` (alta manual +
`.Resolver`) y `AjustesRefrigerioController.Registrar/.Resolver` implementan, cada uno por
su cuenta, el mismo flujo: el ADMINISTRADOR registra algo pendiente y el COORDINADOR lo
aprueba o rechaza. **HECHO:** cada uno ataca un dato distinto (regularización de jornada,
justificación manual, ajuste de refrigerio), así que no es necesariamente un error de
diseño — pero desde la experiencia del COORDINADOR son tres bandejas de aprobación con la
misma forma, en tres pantallas distintas, sin un "centro de aprobaciones" único donde ver
las tres pendientes a la vez.

### 5.5 Cuatro implementaciones distintas de "operación multi-paso con confirmación"

Cuadrillas (comprobante firmado con HMAC/DataProtection), ProgramacionMasiva (caché de
selección + hash), VinculacionesBiometricas (revisar→confirmar simple) y
Trabajadores.ReasignarMarcador (su propia huella) resuelven el mismo problema técnico —no
perder lo que el usuario ya revisó entre el paso de previsualización y el de confirmación—
con cuatro mecanismos distintos. Es deuda técnica más que un problema de UX visible, pero
afecta directamente cuánto cuesta mantener o extender cualquiera de estos flujos.

### 5.6 Endpoint JSON de cascada duplicado literalmente

`UsuariosController.PlantasDeEmpresa` y `TrabajadoresController.PlantasDeEmpresa` son
lógica repetida verbatim en dos controladores (justificado en el propio código por tener
matrices de permisos distintas). Candidato a extraer a un controlador de "cascadas"
compartido sin tocar los permisos de cada uno.

---

## 6. Propuesta de arquitectura funcional (para aprobar antes de construir)

Esta sección es una **propuesta**, no una decisión. Reorganiza lo que ya existe —no inventa
funcionalidades ni elimina ninguna— y respeta exactamente la restricción del encargo.

### 6.1 Principio general

El menú actual ya agrupa por fase operativa (Personal → Planificación → Asistencia → Tareo
→ Reportes → Administración), que es una base correcta. La propuesta no cambia esa
columna vertebral: la refina para que cada grupo tenga **un punto de entrada por
necesidad de negocio**, no uno por controlador.

### 6.2 Reagrupación propuesta (controladores existentes, sin tocar código)

```
Inicio

Personal
 └─ Trabajadores (incluye como acciones contextuales: Baja, Reingreso, Historial,
    Reasignar marcador — ya no como pantallas aparte del menú, sino desde la ficha)
    ├─ Vinculación biométrica            (sub-pantalla de Personal, no ítem propio del menú)
    └─ Carga masiva                      (acción de Trabajadores, ya lo es)

Dispositivos y marcación
 ├─ Equipos marcadores
 ├─ Códigos de marcador
 ├─ Marcaciones oficiales
 └─ Marcaciones provisionales            (seguir separado, PERO con una nota visible
                                           "para pruebas, no afecta el tareo oficial" —
                                           si GCA confirma que es borrador/prueba)

Asignación de turno                      (unifica los 3 caminos del §5.2 bajo pestañas)
 ├─ Individual   → lo que hoy hace Trabajadores
 ├─ Por cuadrilla → CuadrillasController
 └─ Masiva       → ProgramacionMasivaController
 (Turnos y Feriados quedan como catálogos de apoyo, ver abajo)

Asistencia y excepciones
 ├─ Preparación para tareo
 ├─ Tareo diario (con "Versiones" como pestaña, no página aparte)
 ├─ Incidencias
 ├─ Justificaciones
 ├─ Descansos sustitutorios
 └─ Ajustes de refrigerio                (gana entrada propia en el menú — hoy no la tiene)

Solicitudes                              (separar sus 3 sub-flujos en pestañas visibles)
 ├─ Solicitudes de ausencia
 ├─ Cambios de turno
 └─ Justificación grupal (movilidad)

Periodos y cierre
 ├─ Periodos
 └─ Reintegros y descuentos

Reportes
 └─ (sin cambios)

Catálogos y configuración
 ├─ Catálogos generales (empresa, planta, área, sección, tipo doc.)
 ├─ Turnos
 ├─ Tipos de ausencia
 ├─ Feriados
 ├─ Usuarios                              (solo COORDINADOR)
 └─ Auditoría                             (solo COORDINADOR)

Importación de programación               (ProgramacionLaboral — aclarar su relación con
                                            Asignación de turno antes de decidir si se
                                            fusiona o queda aparte; ver riesgo en §9)
```

### 6.3 Funcionalidades que deben permanecer independientes

- **`MarcacionesProvisionales`** — si GCA confirma que es un entorno de prueba
  deliberadamente distinto del oficial, debe seguir separado (y decirlo en pantalla, no
  solo en el código).
- **`PreparacionTareo`** — es puramente diagnóstica (sin acciones), y mezclarla dentro de
  `Asistencia` le quitaría su valor de "mirar antes de tocar nada".
- **`Auditoria`** — debe seguir siendo de solo lectura y sin acciones, por diseño de
  seguridad; no es candidata a ninguna fusión.
- **`ConfiguracionInicial`** — correctamente fuera de todo menú; no se toca.

### 6.4 Acciones que deberían volverse contextuales (no pantallas aparte)

- `ReasignarMarcador` → acción dentro de la ficha del trabajador, no una ruta de menú
  propia (su flujo de previsualizar→confirmar se conserva, solo cambia dónde se entra).
- `Baja` y `Reingresar` → ya lo son parcialmente; confirmarlas como acciones del panel de
  Trabajadores y no como enlaces de navegación de primer nivel.
- `AjustesRefrigerio` → acceso desde la fila del tareo (como ya es) **más** una entrada en
  el menú para quien necesite ver todos los ajustes pendientes sin pasar por Asistencia.

---

## 7. Evaluación y priorización por módulo

| Módulo | Complejidad actual | Problemas UX | Importancia operativa | Prioridad de rediseño | Riesgo de tocarlo |
|---|---|---|---|---|---|
| Trabajadores | Muy alta (23 acciones) | Alta (duplicación, 3 buscadores) | Muy alta (padrón base de todo) | **Alta** | Alto — toca el módulo más usado |
| Asistencia | Alta | Media (Versiones separado) | Muy alta (núcleo de cálculo) | Media | Alto — tocar la UI sin tocar el motor exige cuidado |
| Solicitudes | Alta (3 sub-flujos) | Media-alta | Alta | **Alta** | Medio — separar en pestañas es solo UI |
| Asignación de turno (3 módulos) | Alta (fragmentada) | Alta (sin guía de cuál usar) | Alta | **Alta** | Medio — unificar navegación, no lógica |
| AjustesRefrigerio | Baja | Alta (invisible) | Media | **Alta** (es barata de arreglar) | Bajo |
| Turnos/Marcadores/Equipos | Media | Media (paginación falsa) | Media | Media | Bajo — arreglo cosmético |
| Catálogos genéricos | Baja | Baja | Media | Baja | Bajo |
| Reportes | Media | Baja | Alta (va a planilla) | Baja | Medio — es la salida formal, tocar con cuidado |
| Cuadrillas | Alta | Media (confirmación distinta) | Media-alta | Media | Medio |
| MarcacionesProvisionales | Media | Baja (aislamiento intencional) | Por confirmar con GCA | Baja hasta confirmar | Bajo |
| Seguridad (Usuarios/Auditoria) | Baja | Media (posible falta de edición) | Alta (control de acceso) | Media | Bajo |

**Lectura de la tabla:** las prioridades "Alta" no son las de mayor complejidad técnica,
sino las de mayor costo de confusión diaria para quien usa el sistema (Trabajadores,
Solicitudes, Asignación de turno) o las más baratas de arreglar con alto impacto
(AjustesRefrigerio, visible en el menú).

---

## 8. Recomendaciones de diseño (no vinculantes, para discutir)

1. **Unificar los 4 mecanismos de confirmación** en el `data-confirmar` ya existente —es el
   más usado y el único reutilizable sin JS por pantalla.
2. **Quitar las clases `.paginacion`/`.conteo` de las pantallas que no paginan** (Turnos,
   Marcadores, Equipos) o migrarlas a paginación real si la lista puede crecer más allá del
   umbral de 12 filas que ya gobierna `_FiltroTabla`.
3. **Resolver la duplicación de formulario en Trabajadores**: decidir si el panel lateral
   reemplaza a la página completa de edición, o viceversa — mantener los dos cuesta doble
   en cada cambio de campo futuro.
4. **Generalizar el patrón de wizard con indicador de pasos** de `ProgramacionMasiva`
   (`aria-current="step"`) a `CargaMasiva` y `JustificarGrupal`.
5. **Dar entrada de menú a `AjustesRefrigerio`** — es el arreglo de más bajo riesgo y mayor
   impacto de visibilidad de esta lista.
6. **Sincronizar `_GuiaPreparacionTareo` con el menú real** mediante un solo origen de datos
   (por ejemplo, que ambos lean la misma lista de módulos con sus roles), para que agregar
   un módulo no obligue a actualizar dos lugares a mano.
7. **Confirmar y, si corresponde, corregir** el posible 403 de `TRABAJADOR_SOCIAL` hacia
   `TiposAusencia` (§2.3) — es una corrección de código, no de diseño, pero se encontró en
   esta auditoría.
8. **Antes de fusionar cualquier pantalla**, confirmar con GCA las dos hipótesis abiertas:
   si `MarcacionesProvisionales` es un entorno de pruebas deliberado, y si
   `Usuarios/Index` realmente no permite editar un usuario existente.

---

## 9. Riesgos y restricciones para futuras implementaciones

- **No hay filtrado por planta gestionada (`UsuarioPlanta`)** en ningún listado todavía
  (confirmado también en `CLAUDE.md`). Cualquier rediseño de Personal/Solicitudes/Reportes
  debe dejar espacio para esa fase futura, aunque hoy no se implemente.
- **El motor de cálculo (`CalculadoraTareo`) y la capa de `Application` no deben tocarse**
  en un rediseño de interfaz — toda la complejidad de negocio (vigencias por fecha, periodo
  cerrado, atribución de marcaciones) vive fuera de las vistas, y el riesgo real de romper
  algo está en tocar controladores, no vistas puras.
- **`Asistencia/Index` pagina por trabajador, no por fila** — cualquier rediseño que
  cambie esa unidad de paginación debe recalcular los totales de cabecera en el servidor,
  nunca sumando lo que llegó a la página (es un invariante ya documentado y testeado).
- **Los 4 controladores no documentados** (`ProgramacionLaboral`,
  `MarcacionesProvisionales`, `ProgramacionMasiva`, `VinculacionesBiometricas`) deben
  incorporarse a `CLAUDE.md` antes o durante el rediseño, para que la siguiente persona que
  trabaje en el sistema no repita este trabajo de descubrimiento.
- **El rol `GERENCIA` y `TRABAJADOR_SOCIAL` tienen superficies de UI muy pequeñas** — un
  rediseño agresivo del menú principal (pensado para COORDINADOR/ADMINISTRADOR) no debe
  degradar aún más esas dos experiencias ya mínimas.
- **Nada de esto se implementa en esta fase.** Esta auditoría es el insumo para aprobar un
  diseño; ningún archivo fue tocado para producirla.

---

## 10. Resumen de lo que falta confirmar antes de diseñar

| Pregunta abierta | A quién preguntar | Bloquea |
|---|---|---|
| ¿`MarcacionesProvisionales` es un entorno de prueba deliberado o una necesidad real distinta de `Marcaciones`? | GCA / dueño de producto | Decisión de fusionar o no (§5.1) |
| ¿Hay alguna forma de editar un usuario ya creado en `/Usuarios`? | Revisar código de `UsuariosController`/vista con más profundidad (fuera de esta pasada) | Prioridad de arreglo en Seguridad |
| ¿El enlace de `JustificarGrupal` a `TiposAusencia` falla con 403 para `TRABAJADOR_SOCIAL`? | Prueba manual en la app | Corrección de código independiente del rediseño |
| ¿`ProgramacionLaboral` (importación de programación) debe fusionarse con "Asignación de turno" o es un proceso de entrada de datos aparte (ej. desde SAP)? | GCA | Forma final de la sección "Asignación de turno" |

---

**Fin del dossier de la Fase 0.** No se ha implementado ninguna arquitectura nueva; este
documento existe para discutirse y aprobarse antes de tocar una sola vista.
