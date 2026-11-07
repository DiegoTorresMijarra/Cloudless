---
id: 0140
titulo: Buscar Nodos por nombre dentro de un Espacio o una carpeta con índice trigram
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0006, ADR-0007]
depende_de: [0138, 0139]
estado: pendiente
---

## Contexto
Decisión del usuario: búsqueda por nombre («contiene») dentro de un Espacio o de una carpeta, con un índice trigram de PostgreSQL y resultados filtrados por `read`; sin búsqueda de contenido. Ver [storage.md §12.3](../../docs/modules/storage.md#123-búsqueda-por-nombre).

## Alcance
- Migración del esquema `storage`: `CREATE EXTENSION IF NOT EXISTS pg_trgm` e índice GIN `gin_trgm_ops` sobre `Node.NormalizedName`, parcial para `State = Active`.
- Caso de uso `SearchNodes` y `GET /api/nodes/{id}/search?q=&cursor=&limit=`: normalización de `q` como `NormalizedName`, escape de los comodines de `LIKE`, longitud de 3 a 100 caracteres, descendientes activos por `NodeClosure`, orden por (`NormalizedName`, `Id`) con cursor, `limit` ≤ 100, filtro por `read` con el atajo de 0139 y `SearchMaxScan`.
- Cada resultado con su `path` recortado desde el Nodo de búsqueda.
- Ajustes de configuración `Storage:SearchMaxScan` (2000) y `Storage:SearchMinChars` (3, rango 3–10; revisión del PR #12, N10).
- `GET /api/storage/limits` (Sesión `Pwa`): `{searchMinChars, zipMaxFiles, zipMaxBytes}`, para que la PWA no fije esos valores en su código (N10); `400 search_query_too_short` incluye `minChars`.
- Cursor opaco con `IDataProtector` (propósito `Storage.Cursor.Search`), con el traductor de 0139 (B1).

## Fuera de alcance
- Búsqueda de contenido o por metadatos (fuera del MVP). Pantalla (0156). Medición con árboles grandes (0176).

## Criterios de aceptación
```gherkin
Escenario: buscar en una carpeta
  Dado "Viajes" con "Playa 2023.jpg", "playa-2024.png" y "Montaña.jpg", y "Viajes/Fotos/PLAYA.heic"
  Cuando "lucia" llama a GET /api/nodes/{Viajes}/search?q=playa
  Entonces obtiene los tres ficheros que contienen "playa" sin distinguir mayúsculas, cada uno con su path desde "Viajes"

Escenario: comodines tratados como texto
  Dado un fichero "50%_descuento.pdf" y otro "50 descuento.pdf"
  Cuando busca q=50%_
  Entonces solo obtiene "50%_descuento.pdf"

Escenario: resultados filtrados por read y ruta recortada
  Dado "pablo" con read en "Viajes" y Deny = read en "Viajes/Privado", que contiene "playa-secreta.jpg"
  Cuando "pablo" busca q=playa en "Viajes"
  Entonces "playa-secreta.jpg" no aparece

Escenario: error, consulta demasiado corta
  Dado "lucia"
  Cuando busca q=ab
  Entonces responde 400 search_query_too_short

Escenario: el índice se usa
  Dado un Espacio con 100 000 Nodos
  Cuando se ejecuta EXPLAIN de la consulta de búsqueda
  Entonces el plan usa el índice trigram

Escenario: el cursor no contiene el nombre de un hijo oculto
  Dado una búsqueda "playa" de "pablo" cuya primera página termina tras examinar "playa-secreta.jpg", que "pablo" no puede leer
  Cuando se decodifica el cursor devuelto
  Entonces no contiene "playa-secreta" ni su forma normalizada, y la página siguiente se obtiene con él

Escenario: límites para la PWA
  Dado Storage:SearchMinChars = 4
  Cuando "lucia" llama a GET /api/storage/limits y después busca q=pla
  Entonces obtiene searchMinChars 4 y la búsqueda responde 400 search_query_too_short con minChars 4

Escenario: permiso denegado sobre el Nodo de búsqueda
  Dado "pablo" sin read sobre "Lucía/Privado"
  Cuando busca en "Lucía/Privado"
  Entonces responde 404 node_not_found y se audita storage.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Normalización y escape de `q` (tabla: mayúsculas, NFC, `%`, `_`, `\`) |
| Integración | Los escenarios con PostgreSQL; paginación por cursor; Nodos en la papelera excluidos; `EXPLAIN` con el índice |

## Notas de diseño
- `pg_trgm` es una extensión de confianza desde PostgreSQL 13: la crea el propietario de la base sin superusuario y viene en la imagen oficial.
- Las búsquedas no se auditan (lecturas), salvo el acceso del superadmin a Espacios ajenos.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
