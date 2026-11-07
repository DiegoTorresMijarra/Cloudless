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
- Cliente OIDC de la PWA (Authorization Code + PKCE, refresh rotatorio, logout) con `angular-auth-oidc-client` (dependencia aprobada en [Q22](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta); access token en memoria; interceptor HTTP que añade el bearer y reintenta una vez tras refrescar.
- Refresco coordinado entre pestañas con **Web Locks** (`navigator.locks`): solo una pestaña canjea el refresh token a la vez y las demás reutilizan el resultado, porque `RefreshReuseLeeway` es 0 s para las Sesiones `Pwa` ([Q33](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta).
- El Host sirve la salida de `ng build` en el mismo origen que la API, con *fallback* a `index.html` y CSP estricta (decisión del usuario en [Q30](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta: desde E1; el contenedor nginx de 0014 queda solo como alternativa de pruebas).
- Rutas y pantallas: `/setup` (asistente de primer arranque, solo si `setupRequired`, con el campo del código de instalación que imprime el contenedor, [Q23](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)), `/login`, `/auth/callback`, `/invitation` (lee el token del fragmento; activación y restablecimiento), `/account` (perfil, cambio de contraseña, Sesiones propias con revocación), cierre de sesión.
- *Guards*: sin sesión → `/login`; con `setupRequired` → `/setup`; menú de administración visible según `role` de `GET /api/me` (la autorización real la hace el servidor).
- Mensajes de error a partir del `code` de Problem Details, en español; las reglas incumplidas de la política se muestran en la pantalla.

## Fuera de alcance
- Administración de usuarios (0036), Dispositivos y Tokens (0037), clientes OAuth y consentimiento (0038). Explorador y resto de la PWA (E5).

## Criterios de aceptación
```gherkin
Escenario: primer arranque desde la PWA
  Dado un servidor sin usuarios
  Cuando se abre la PWA
  Entonces se muestra el asistente; al completarlo con el código de instalación de los logs del contenedor se llega al login y el asistente ya no es accesible

Escenario: código de instalación incorrecto en el asistente
  Dado un servidor sin usuarios
  Cuando se completa el asistente con un código de instalación que no coincide
  Entonces se muestra "El código de instalación no es válido" y no se crea ningún usuario

Escenario: varias pestañas refrescan a la vez
  Dado dos pestañas de la PWA con la misma sesión y el access token caducado
  Cuando ambas hacen una petición a la vez
  Entonces solo se canjea el refresh token una vez, ambas peticiones terminan bien y la sesión no se revoca por reutilización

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
- **Tecnología de UI** (decisión del usuario para E5, [ADR-0027](../../docs/adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md)): Tailwind CSS sin librería de componentes, con el Angular CDK. Si este issue se implementa antes que [0152](../05-pwa/0152-crear-la-base-de-la-interfaz-con-tailwind-cdk-i18n-y-accesibilidad.md), instala Tailwind y el CDK con la configuración mínima; 0152 añade los temas, la i18n y los componentes compartidos. El alcance de este issue no cambia.
- **Dependencia nueva** `angular-auth-oidc-client`, aprobada por el usuario en Q22.
- Los textos de la PWA en español.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
