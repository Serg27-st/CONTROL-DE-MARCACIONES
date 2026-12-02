# ADR 0003 — Tareo de trabajo y versión final inmutable

- **Estado:** propuesta (Fase 4 la prepara; Fase 5 la implementa)
- **Fecha:** 18/11/2026
- **Migración:** ninguna todavía

## Contexto

El sistema calcula **únicamente tareo**: minutos ordinarios, extras, nocturnos, tardanzas,
incidencias y estados. Nunca sueldos ni pagos. Hoy hay una sola copia del tareo
(`TareoDiario`), y el recálculo la reescribe en sitio. Eso es lo correcto mientras el periodo
está abierto, y por eso un periodo cerrado se bloquea entero: nada se escribe, tampoco una
corrección de programación.

Las correcciones retroactivas de programación (`LineaDeTiempoTurno`, Fase 3) ya se pueden hacer
en periodos abiertos sin pisar lo posterior. Falta decidir qué pasa cuando hay que corregir un
periodo que ya se entregó.

## Decisión (a implementar en Fase 5)

Se separan dos cosas que hoy comparten tabla:

| | **Tareo de trabajo** | **Versión final** |
|---|---|---|
| Qué es | El resultado vivo de `RecalcularPeriodoAsync`. | Una fotografía del tareo de un periodo, con número de versión. |
| Mutable | Sí, mientras el periodo esté abierto. | **No**, nunca. |
| Quién lo cambia | El recálculo. | Nadie: una corrección crea la **versión siguiente**. |
| Vigencia | Puede estar desactualizado (ver abajo). | No se invalida: lo posterior se corrige con una versión nueva. |

El bloqueo de periodos cerrados se mantiene tal cual hasta que existan las versiones finales:
solo entonces se podrá corregir un periodo cerrado, y será generando una versión, no
reescribiendo una.

## Lo que Fase 4 deja preparado (sin implementar la versión final)

- `TareosAfectados` / `DetectorTareosAfectados` solo describen **el tareo de trabajo**: qué
  trabajador y qué fecha tienen un turno calculado distinto del que la programación da hoy.
  No escriben nada.
- `EstadoCalculoTareo.RequiereRecalculo` es un estado **derivado** del tareo de trabajo. Una
  versión final no lo tendrá: es inmutable por definición.
- El detector devuelve trabajador, fecha, turno calculado y turno vigente por día: es lo que
  una versión nueva necesitará para saber **qué cambió respecto de la versión anterior**.

## Riesgos para el versionado

1. **Granularidad de la versión.** Hoy el recálculo es por periodo. Una versión por periodo es lo
   más simple, pero un cambio de un trabajador obligaría a fotografiar a todos. Decidir si la
   versión guarda el periodo entero o solo las filas que cambiaron.
2. **Días vecinos entre periodos.** Un turno nocturno del último día de un periodo reparte sus
   marcaciones con el primero del siguiente (el detector ya lo marca por continuidad). Corregir
   una versión cerrada puede alterar el primer día del periodo siguiente: la regla de qué
   versión absorbe ese día tiene que ser explícita.
3. **Qué se compara.** El detector compara **solo el turno resuelto**. Cambios que no pasan por el
   turno (marcaciones cargadas tarde, justificaciones, feriados, versiones de horario) siguen
   detectándose con el criterio por marca de tiempo de `EstadoCalculoTareo`. La versión final
   necesitará una huella de todas las entradas del cálculo, no solo del turno.
4. **Cuadrilla frente a turno fijo con el mismo turno.** Cambia la observación («Cuadrilla A: …»)
   pero no el turno, así que el detector no lo marca. Si la observación pasa a ser parte de lo
   que se congela, hay que decidirlo.
5. **Alcance por planta.** El detector evalúa la misma población que el recálculo. Un
   ADMINISTRADOR con plantas acotadas no ve días de otras plantas; una versión final por periodo
   necesita decidir quién la emite.
