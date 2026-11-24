# Prompt — Sesión de setup (antes de la Fase 0)

## Antes de lanzar la sesión (manual, una vez)
1. Crea el repo privado en GitHub **con un commit inicial** (por ejemplo, marcando "Add a README"): las sesiones cloud necesitan algo que clonar.
2. Descomprime el paquete en el repo (`CLAUDE.md`, `.claude/`, `docs/`), haz commit y push a `main`.
3. Instala la GitHub App de Claude en el repo.
4. En la configuración del entorno cloud:
   - Acceso de red **Trusted**.
   - Pega el contenido de `docs/setup/cloud-setup.sh` en **Setup script**.
   - Ponle un nombre al entorno, por ejemplo `devicecloud-dotnet`.

## Prompt para la sesión (en ese entorno, sobre `main`)

---

Esta es una sesión de **setup y verificación del entorno**. No especifiques ni implementes nada del producto.

Comprueba y documenta:
1. `dotnet --info` muestra el SDK 10, y `dotnet new console` + `dotnet build` funcionan en un directorio temporal.
2. `ng version` funciona con Node 22.
3. Docker está operativo: `docker run --rm hello-world`. Las imágenes de `docs/setup/cloud-setup.sh` están ya descargadas; si no, indica por qué.
4. Testcontainers funciona: en un proyecto temporal de xUnit, un test que levante `postgres:17-alpine` y ejecute `SELECT 1`. No lo añadas al repo.
5. Arranca SeaweedFS y RustFS con `docker run`, crea un contenedor del motor y haz PUT/GET de un objeto con la CLI de AWS o con `curl` firmado. Así sabemos que ambos funcionan en este entorno para el spike S1.
6. Todos los enlaces internos de `docs/` resuelven.
7. El agente `especificador` aparece disponible.

Si algo falla, propón el cambio en `docs/setup/cloud-setup.sh` o en `CLAUDE.md`. Recuerda que el setup script del entorno lo actualizo yo a mano.

Entrega en una rama `chore/environment-check` un PR con:
- `docs/setup/verificacion-entorno.md`: resultado de cada comprobación, versiones exactas y tiempos (incluido cuánto tarda el setup script, que debe quedar por debajo de unos 5 minutos para que se cachee).
- Los ajustes propuestos al script, si los hay.

Cuando apruebe el PR, la siguiente sesión será la Fase 0 con `docs/prompts/fase-0.md`.
