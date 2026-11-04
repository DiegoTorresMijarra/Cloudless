---
id: 0035
titulo: Crear el armazón de autenticación de la PWA con asistente, login, invitación y cambio de contraseña
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0003, ADR-0008, ADR-0017, ADR-0018]
depende_de: [0014, 0021, 0023, 0024, 0025, 0027]
estado: pendiente
---

## Contexto
La PWA Angular (`src/Web/devicecloud-pwa`) está vacía. Este issue añade lo mínimo para autenticarse y las pantallas públicas de identidad; el resto de pantallas de E1 se apoya en él y E5 reutiliza el armazón. Ver [identity.md §6.2–§6.5](../../docs/modules/identity.md#6-flujos).

## Alcance
- Cliente OIDC de la PWA (Authorization Code + PKCE, refresh rotatorio, logout) con la biblioteca que se decida en [Q22](../../docs/research/04-handoff-especificador.md#preguntas-abiertas); access token en memoria; interceptor HTTP que añade el bearer y reintenta una vez tras refrescar.
- El Host sirve la salida de `ng build` en el mismo origen que la API, con *fallback* a `index.html` y CSP estricta ([Q30](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).
- Rutas y pantallas: `/setup` (asistente de primer arranque, solo si `setupRequired`), `/login`, `/auth/callback`, `/invitation` (lee el token del fragmento; activación y restablecimiento), `/account` (perfil, cambio de contraseña, Sesiones propias con revocación), cierre de sesión.
- *Guards*: sin sesión → `/login`; con `setupRequired` → `/setup`; menú de administración visible según `role` de `GET /api/me` (la autorización real la hace el servidor).
- Mensajes de error a partir del `code` de Problem Details, en español; las reglas incumplidas de la política se muestran en la pantalla.

## Fuera de alcance
- Administración de usuarios (0036), Dispositivos y Tokens (0037), clientes OAuth y consentimiento (0038). Explorador y resto de la PWA (E5).

## Criterios de aceptación
```gherkin
Escenario: primer arranque desde la PWA
  Dado un servidor sin usuarios
  Cuando se abre la PWA
  Entonces se muestra el asistente; al completarlo se llega al login y el asistente ya no es accesible

Escenario: login y cierre de sesión
  Dado un usuario Active
  Cuando inicia sesión en /login
  Entonces llega a la página de inicio con su nombre visible; al cerrar sesión vuelve a /login y el botón "atrás" no muestra datos

Escenario: credenciales incorrectas
  Dado un usuario Active
  Cuando introduce una contraseña incorrecta
  Entonces ve "Usuario o contraseña incorrectos" sin indicar cuál de los dos falla

Escenario: ruta protegida sin sesión
  Dado un navegador sin sesión
  Cuando navega a /account
  Entonces se redirige a /login y, tras iniciar sesión, vuelve a /account

Escenario: aceptar una invitación
  Dado un enlace de invitación vigente
  Cuando el invitado lo abre y fija una contraseña válida
  Entonces ve la confirmación y puede iniciar sesión

Escenario: enlace inválido
  Dado un enlace caducado o usado
  Cuando se abre
  Entonces se muestra "El enlace no es válido o ha caducado" y no se pide contraseña

Escenario: un user no ve la administración
  Dado un usuario con rol user
  Cuando abre la PWA
  Entonces el menú no muestra administración y navegar a /admin redirige a inicio con aviso de permiso denegado

Escenario: refresco transparente
  Dado una sesión con el access token caducado
  Cuando la PWA hace una petición
  Entonces refresca el token y repite la petición sin intervención del usuario
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Servicio de autenticación, interceptor, guards, mapeo de errores |
| E2E (Playwright, base de 0014) | Todos los escenarios anteriores contra el stack en contenedores |

## Notas de diseño
- **Dependencia nueva** pendiente de Q22 (propuesta por defecto: `angular-auth-oidc-client`).
- Los textos de la PWA en español.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
