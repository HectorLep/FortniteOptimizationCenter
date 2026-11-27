# Fortnite Optimization Center: arquitectura

**Versión:** 0.1.0 (primera entrega, solo lectura) · **Fecha:** 9-nov-2026
**Fuente técnica:** `%USERPROFILE%\PC_OPTIMIZACION_AUDITORIA` (opcional) (documentos y mediciones de la auditoría).

---

## 1. Elección de tecnología

| Opción | Rendimiento y memoria | Acceso a Windows (WMI, registro, D3DKMT, eventos) | Mantenimiento | Distribución | Veredicto |
|---|---|---|---|---|---|
| **.NET 10 + WPF** | Nativo; ~70 MB de RAM en uso | Directo desde C# (P/Invoke, COM, EventLog, PerformanceCounter) | Maduro y estable; tema Fluent oscuro integrado | Un ejecutable de 0,8 MB (necesita el runtime de .NET 10) | **Elegida** |
| WinUI 3 (Windows App SDK) | Nativo | Igual que WPF | Más joven; empaquetado MSIX/Windows App SDK más complejo | Requiere distribuir el Windows App SDK | Buena, pero más fricción hoy |
| Tauri (Rust + WebView2) | Ligero | Las sondas tendrían que escribirse en Rust o como procesos auxiliares | Dos lenguajes y dos cadenas de compilación | Instalador pequeño | Más complejidad sin ventaja aquí |
| Electron | Pesado (Chromium completo, cientos de MB) | Mediante módulos nativos | — | Grande | **Descartada** por sus requisitos |

**Por qué WPF:** las sondas de hardware necesitan muchas API nativas de Windows y WPF las usa sin capas intermedias. Además no necesita paquetes de terceros y el tema Fluent oscuro viene incluido en .NET.

## 2. Estructura de la solución

```
FortniteOptimizationCenter\
├─ src\FOC.Core       (net10.0)          Lógica pura, sin API de Windows: catálogo, validador, evaluación,
│                                         simulación, registro de auditoría, analizadores (CSV, INI, EDID, SMBIOS),
│                                         estadísticas de frametime, tirones y comparación de sesiones.
├─ src\FOC.Windows    (net10.0-windows)  Sondas de SOLO LECTURA (registro, SMBIOS, D3DKMT, EDID, WMI vía COM,
│                                         registros de eventos, procesos, red), muestreo en vivo y ShellLauncher.
├─ src\FOC.App        (WPF)              Interfaz: 9 páginas, gráficas propias, MVVM sin bibliotecas externas.
├─ tests\FOC.Tests    (MSTest)           49 pruebas de FOC.Core.
├─ tools\FOC.Probe    (consola)          foc-sondas.exe: ejecuta las sondas y la evaluación sin interfaz.
├─ catalog\catalogo.json                  Manifiestos (90), perfiles (6), controladores conocidos y cambios de la auditoría.
├─ installer\publicar.ps1                 Genera la versión Release en .\publicado.
└─ scripts\ejecutar_pruebas.ps1           Pruebas sin telemetría.
```

**Ningún proyecto de la aplicación usa paquetes NuGet.** WMI se consulta con el componente COM de Windows `WbemScripting.SWbemLocator`, y los contadores y eventos con el marco de escritorio de .NET. Solo las pruebas usan paquetes: MSTest, de Microsoft.

## 3. Flujo de datos

```
Sondas (FOC.Windows, solo lectura) ──► FactStore (hechos con origen)
                                       │  + DerivedFacts (cálculos puros: Modo Rendimiento, límite vs. refresco, soporte de Windows…)
                                       ▼
Catálogo JSON ─► ManifestValidator ─► CompatibilityEvaluator ─► EvaluationResult (compatibilidad + estado + motivo)
                                                                   │
                                     ┌─────────────────────────────┼─────────────────────────┐
                                     ▼                             ▼                         ▼
                              Páginas WPF                 SimulationEngine (plan)     AuditLog (JSONL encadenado)
LiveSampler (1 s, solo con el Panel o AMD visibles) ─► Panel y telemetría de AMD
BenchmarkStore ─► CSV del monitor de la auditoría, CSV de tirones, logs de Fortnite y CSV de PresentMon importados
```

- Una lectura completa del sistema tarda 0,8-1,7 s y obtiene unos 204 datos.
- Cada sonda está aislada: si falla, sus datos quedan como "Sin verificar" y las demás siguen.

## 4. Modelo de seguridad

| Requisito | Cómo se cumple |
|---|---|
| Solo lectura en la v0.1 | No hay código que escriba configuración del sistema. Las únicas escrituras son en `%LOCALAPPDATA%\FortniteOptimizationCenter`: registros, auditoría e informes. |
| Sin administrador | `app.manifest` con `asInvoker`. Lo que necesita administrador (SMART, SFC, puntos de restauración, exclusiones de Defender) se marca como no disponible y remite a los resultados de la auditoría. |
| Sin ejecución de comandos arbitrarios | Las acciones del catálogo son datos tipados de una **lista cerrada**: `RegistryValue` (solo HKCU y claves permitidas), `PowerSetting`, `WslConfig`, `PageFile` (nunca C:) y `OptionalFeature`. No existe ningún tipo "comando" o "script". El validador rechaza metacaracteres de shell. `ShellLauncher` es el único punto que inicia otro programa, y solo para tres cosas: páginas `ms-settings:`/`windowsdefender:`, carpetas permitidas en el Explorador y páginas oficiales de una lista de dominios. |
| Easy Anti-Cheat y archivos del juego | No se abre el proceso del juego (los nombres de proceso salen de la instantánea del sistema). Del juego solo se leen `GameUserSettings.ini` (claves de una lista permitida), `LauncherInstalled.dat` y las líneas técnicas de los logs. La configuración del launcher **no se lee** porque contiene datos de sesión. |
| Sin telemetría | No hay ninguna conexión de red. Las pruebas se ejecutan con `TESTINGPLATFORM_TELEMETRY_OPTOUT=1` y `DOTNET_CLI_TELEMETRY_OPTOUT=1`. |
| Paquetes verificados | `nuget.config` con `signatureValidationMode=require`. Firmantes de confianza: el certificado de repositorio de nuget.org (actual y anterior). Propietarios permitidos: `Microsoft` y `dotnetfoundation`. Los 20 paquetes de las pruebas se verificaron. |
| Nunca "compatible" sin verificar | Lógica de tres valores: si falta un dato, el resultado es "Sin verificar", nunca "Compatible". Hay una prueba que lo exige para todo el catálogo. |
| Privacidad | Sin números de serie (SMBIOS, EDID), sin direcciones IP ni MAC, sin contenido de cuentas. |

## 5. Manifiesto de optimización

Campos:

- `id`, `name`, `description`, `category` (módulo), `section`, `auditRef`.
- `compatibility` (condiciones).
- `detection` (método, hechos mostrados, condiciones de "aplicado", `manual`).
- `application` / `reversion` (modo `Manual`/`Automatizable`/`NoAplica`, pasos, `settingsUri`, acción tipada).
- `risk`, `riskNotes`, `requiresAdmin`, `requiresReboot`.
- `evidence` (nivel, resumen, fuentes).
- `recommendedTest`, `expectedImpact`, `proposedState`.
- `recommendation`, `recommendationReason`, `requiresAbTest`, `conflictsWith`, `backup`.

Operadores de condición: `eq ne gt gte lt lte in notIn contains notContains isTrue isFalse exists missing versionGte versionLt`.

**Estados.** Se aplica el primero que se cumpla:

1. **No recomendado**
2. **No compatible**
3. **Aplicado**
4. **Pendiente de prueba** (necesita una prueba A/B)
5. **Requiere intervención manual** (se hace a mano, o no se pudo verificar la compatibilidad o leer el estado)
6. **Disponible** (compatible, estado leído y con una API oficial; se aplicaría en la 2.ª entrega)

La compatibilidad se muestra aparte: **Compatible / No compatible / Sin verificar**.

**Catálogo actual en este equipo** (9-nov):

| Estado | Ajustes |
|---|---|
| Aplicado | 21 |
| Pendiente de prueba | 10 |
| Requiere intervención manual | 30 |
| Disponible | 1 |
| No compatible | 5 |
| No recomendado | 23 |

## 6. Módulos → páginas

| Módulo pedido | Página | Contenido en la v0.1 |
|---|---|---|
| 1 Dashboard | Panel | CPU, GPU, RAM, VRAM, disco y Fortnite en vivo; 4 gráficas; equipo y controlador; estabilidad y seguridad; Fortnite; último benchmark; recuento del catálogo; consumo de la propia app |
| — | Inventario | Todas las secciones de las sondas, aplicaciones de inicio, procesos, datos no disponibles y tiempos de lectura |
| 2 Fortnite | Fortnite | 23 manifiestos (modo, DX11/DX12, resolución, escalado, FPS, V-Sync, texturas, sombras, efectos, distancia, caché de shaders, descargas, launcher, superposiciones) |
| 3 Windows | Windows | 32 manifiestos (inicio, procesos, Game Mode, capturas, energía, HAGS, pantalla, almacenamiento, memoria virtual, servicios, DPC, red, sincronización) |
| 4 AMD Radeon | AMD Radeon | Identificación PCI exacta, controlador, estabilidad, telemetría en vivo, FreeSync del EDID y 15 manifiestos, entre ellos las funciones **no disponibles en Polaris** |
| 5 Benchmarks | Benchmarks | Sesiones del monitor con gráficas, comparación A/B con exportación, tirones de Fortnite (CSV de la auditoría o logs actuales) e importación de PresentMon |
| 6 Perfiles | Perfiles | Los 6 perfiles pedidos; simulación de cada uno; "Restaurar" muestra el historial y la reversión |
| 7 Seguridad y reversión | Seguridad y reversión | 16 manifiestos, historial de auditoría con verificación de integridad, cambios de la auditoría con su reversión y respaldos |
| 8 Mantenimiento | Mantenimiento | 10 diagnósticos bajo demanda, incluida la verificación de huellas del respaldo, y 4 tareas |

Cada ajuste muestra una ficha con:

- estado actual (con el origen de cada dato) y estado propuesto;
- impacto esperado, evidencia y compatibilidad (cada condición con ✓/✗/?);
- riesgo, privilegios y si necesita reiniciar;
- cómo medirlo, cómo aplicarlo y cómo revertirlo.

## 7. Datos locales

`%LOCALAPPDATA%\FortniteOptimizationCenter\`:

- `logs\foc-AAAAMMDD.log`: se conservan 14 días.
- `auditoria\auditoria.jsonl`: cadena SHA-256.
- `informes\`: simulaciones y comparaciones en Markdown.

La carpeta de la auditoría y la carpeta de respaldos (`<unidad>:\PC_RESPALDOS` o `FOC_BACKUPS_DIR`) solo se leen.

## 8. Diseño visual

- Tema Fluent oscuro de WPF.
- Superficie `#1A1A19`, tinta `#F0EFEC` / `#C3C2B7` / `#898781`.
- Gráficas:
  - una serie y un eje por gráfica, línea de 2 px en `#3987E5` y rejilla discreta;
  - cruceta con el valor al pasar el ratón;
  - envolvente mín./máx. en las series largas, para no ocultar picos.
- Colores de estado reservados, siempre con icono y texto:

| Color | Estado |
|---|---|
| verde `#0CA30C` | Aplicado |
| ámbar `#FAB219` | Pendiente de prueba |
| violeta `#9085E9` | Requiere intervención manual |
| naranja `#EC835A` | No recomendado |
| gris | No compatible |
| azul | Disponible |

## 9. Próximas entregas

- **2.ª entrega (con su aprobación):**
  - ejecutor de acciones tipadas, empezando por las automatizables (WIN-USB-01, WIN-VM-02);
  - respaldo automático antes de cada cambio y reversión con un clic;
  - autorización específica de administrador por cambio (proceso elevado mínimo y separado);
  - medición obligatoria entre cambios;
  - PresentMon integrado tras verificar su firma;
  - perfiles personalizados.
- **3.ª entrega:**
  - comparativas de 3 ejecuciones con desviación;
  - instalador firmado (MSIX o WiX, con su aprobación para descargar las herramientas);
  - pruebas de la interfaz y de las sondas.
