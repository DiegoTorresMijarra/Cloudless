# ADR-0001: Registrar decisiones con MADR

- Estado: Aceptado
- Fecha: 2026-11-04

## Contexto y problema
El proyecto lo va a especificar e implementar, en parte, un agente de IA. Necesitamos que las decisiones de arquitectura queden explícitas, versionadas con el código y con su motivación, para que ni el agente ni las personas las reabran sin contexto.

## Decisión
Usar ADRs en formato **MADR** dentro de `docs/adr/`, numerados `NNNN-titulo-en-kebab.md`, en español.

Estados: `Propuesto` → `Aceptado` | `Rechazado` | `Sustituido por ADR-XXXX`. Un ADR aceptado no se edita para cambiar la decisión: se crea uno nuevo que lo sustituye.

## Consecuencias
- Positivas: trazabilidad; el especificador puede enlazar issues a ADRs.
- Negativas: disciplina de mantenerlos al día.
