---
id: 0394
titulo: Probar de extremo a extremo el export en el PC con el agente real
epica: E10 Export a disco externo
tipo: test
tamaño: M
adrs: [ADR-0041, ADR-0017, ADR-0031]
depende_de: [0212, 0382]
estado: pendiente
---

## Contexto
ADR-0017, capa «Agentes»: export a disco simulado. Amplía el E2E del agente en Linux (0212).

## Alcance
- Agente real (adaptadores de Linux) contra la imagen del servidor en contenedor, con un `tmpfs` (o un directorio montado) como disco: registro desde la API como lo haría la PWA, marcador, primer export, incremental, borrado en el servidor (papelera del disco), pérdida de `read`, desconexión a mitad y reanudación, disparo «al conectar», CLI `export run --wait`, revocación.

## Fuera de alcance
- Windows (0393), disco USB real (0397).

## Criterios de aceptación
```gherkin
Escenario: ciclo completo
  Dado un agente vinculado y un Destino registrado sobre el disco simulado
  Cuando se conecta el disco
  Entonces se escribe el marcador, se exporta y el árbol del disco coincide con lo legible del alcance

Escenario: reanudación
  Cuando se desmonta el disco a mitad y se vuelve a montar
  Entonces la siguiente Ejecución termina sin volver a escribir lo ya escrito

Escenario: permiso denegado, revocación
  Cuando se revoca el Dispositivo durante un export
  Entonces el agente para, el Destino queda Disabled(device_revoked) y no se escribe nada más

Escenario: error, servidor caído
  Cuando el servidor se detiene a mitad
  Entonces el agente reintenta con backoff y, al volver, la Ejecución acaba Interrupted y la siguiente sigue por hash
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| E2E (Agentes) | Los escenarios en Linux con contenedores |

## Notas de diseño
- Desmontar a mitad necesita privilegios: si no los hay, se simula borrando el disco y se marca.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
