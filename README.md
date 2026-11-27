# Fortnite Optimization Center

Aplicación de escritorio para Windows (WPF, .NET 10) que diagnostica un PC para jugar a Fortnite (y otros juegos) y aplica optimizaciones de Windows, NVIDIA y Fortnite **de forma transaccional y reversible**:

- Antes de cambiar nada muestra una vista previa con el valor actual y el propuesto.
- Guarda el valor original y verifica el cambio.
- Permite restaurarlo con un clic.

Nunca toca Defender, el Firewall, Windows Update, la BIOS, los archivos del juego ni Easy Anti-Cheat. No ejecuta scripts: solo usa API nativas de Windows.

> **Hecha a medida para un equipo concreto** (i5-9400F · RTX 3060 12 GB · 32 GB · monitor 100 Hz). Las sondas leen el hardware real de cualquier PC. El catálogo de ajustes, sus textos de evidencia y los perfiles describen el equipo original. Para adaptarla a otro PC, siga [`GUIA_ADAPTACION_IA.md`](GUIA_ADAPTACION_IA.md).

## Requisitos

- Windows 10 (22H2) u 11, x64.
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), para compilar y para el runtime de escritorio.
- Git, y opcionalmente GitHub CLI.

## Inicio rápido

```powershell
git clone https://github.com/HectorLep/FortniteOptimizationCenter.git
cd FortniteOptimizationCenter

# Pruebas (sin telemetría de la plataforma de pruebas)
$env:TESTINGPLATFORM_TELEMETRY_OPTOUT = '1'
dotnet test tests\FOC.Tests\FOC.Tests.csproj

# Compilación Release lista para usar en .\publicado
powershell -ExecutionPolicy Bypass -File installer\publicar.ps1
.\publicado\FortniteOptimizationCenter.exe
```

- La app arranca como usuario estándar y solo pide administrador (UAC) para los cambios que lo necesitan.
- Los datos (registro de reversión, auditoría, logs) se guardan en `%LOCALAPPDATA%\FortniteOptimizationCenter`.
- Las carpetas de la auditoría original (`%USERPROFILE%\PC_OPTIMIZACION_AUDITORIA`) y de respaldos (`<unidad>:\PC_RESPALDOS`, o la variable `FOC_BACKUPS_DIR`) son **opcionales**. Sin ellas, las secciones que dependen de ellas muestran "No encontrado".

## Adaptarla a otro hardware

Abra Claude Code en la carpeta del repositorio y pida: *"Adapta este proyecto a mi hardware siguiendo GUIA_ADAPTACION_IA.md"*. La guía indica:

- qué sondas ejecutar para leer el equipo;
- qué archivos revisar (`catalog/catalogo.json`, `GpuDatabase.cs`, la biblioteca de juegos, los textos de perfil);
- qué reglas de seguridad no se deben romper.

## Estructura

| Carpeta | Contenido |
|---|---|
| `src/FOC.Core` | Lógica pura: catálogo, validador, motor de cambios, evaluación, benchmarks |
| `src/FOC.Windows` | Sondas de solo lectura y el acceso real al sistema (registro, energía, tareas, ini) |
| `src/FOC.App` | Interfaz WPF (MVVM) |
| `catalog/catalogo.json` | Catálogo de optimizaciones (manifiestos validados) |
| `tools/FOC.Probe` | `foc-sondas.exe`: sondas y evaluación en consola (solo lectura) |
| `tests/FOC.Tests` | Pruebas MSTest |

---

# Historial de desarrollo (equipo original)

Las secciones siguientes documentan la evolución del proyecto en el PC para el que se hizo. Las cifras y los modelos de hardware son de ese equipo. Al principio tenía una RX 580; en la v0.3 se cambió a una RTX 3060.
## v0.1: estado (9-nov-2026) (9-nov-2026)

### Funciona (comprobado con los datos reales de este PC)

- **Panel**
  - CPU, GPU, RAM, VRAM, disco y Fortnite en vivo cada segundo, con 4 gráficas.
  - La app consume ~1 % de CPU y ~70 MB, y el muestreo se detiene al cambiar de página o al minimizar.
- **Inventario**
  - Identifica la RX 580 2048SP por PCI (`DEV_6FDF REV_EF`, Polaris 20 XL) y el controlador 26.5.2 (31.0.21925.1001).
  - Memoria Kingston 2×8 GB a 2667 en doble canal, placa y BIOS 1.30.
  - EDID: FreeSync 48-100 Hz por HDMI.
  - Discos: C: Lexar SSD, D: Seagate HDD y E: Dahua SSD, en **tres discos físicos distintos (comprobado)**.
  - Seguridad, red, inicio y procesos.
- **Catálogo**
  - 90 manifiestos validados, repartidos en Fortnite, Windows, AMD, Seguridad y Mantenimiento.
  - Cada uno con su ficha completa: estado actual con su origen, estado propuesto, evidencia, compatibilidad condición a condición, riesgo, privilegios, reinicio, medición, aplicación y reversión.
  - Botón para abrir la página oficial de Configuración correspondiente.
- **Compatibilidad**
  - Detecta como **no compatibles** en Polaris: Anti-Lag 2, RSR, AFMF, SAM y HAGS.
  - Resultado actual: 21 aplicados, 10 pendientes de prueba A/B, 30 de intervención manual, 1 disponible, 5 no compatibles y 23 descartados.
  - Nada se muestra como compatible sin haberse verificado.
- **Benchmarks**
  - Sesiones del monitor de la auditoría con gráficas: la prueba con 26.5.2 da 62,4 °C, 82 % de GPU y 86 % de CPU.
  - Comparación A/B (25.8.1 frente a 26.5.2) con exportación a Markdown.
  - Tirones del CSV de la auditoría o de los logs actuales de Fortnite.
  - Importación de CSV de PresentMon (FPS, 1 % y 0,1 % low, percentiles, picos, GPUBusy).
- **Perfiles:** los 6 pedidos, cada uno con su simulación paso a paso.
- **Simulación:** ordena los cambios, excluye los aplicados, descartados, no compatibles y en conflicto, y describe el respaldo, la medición y la reversión de cada paso. No cambia nada.
- **Seguridad y reversión**
  - Historial de auditoría encadenado con SHA-256, con verificación de integridad.
  - Cambios de la auditoría con su reversión.
  - Estado de los respaldos.
- **Mantenimiento:** 10 diagnósticos bajo demanda.
  - Espacio, estado de los discos, integridad (último resultado), errores de GPU, eventos críticos, historial de congelamientos (los 4 bloqueos, cada uno seguido de un reinicio forzado en 1-7 min), inicio, controladores y memoria comprometida.
  - **Verificación de las 201 huellas del respaldo en D:**.
- **Calidad**
  - 49 pruebas automáticas superadas.
  - Compilación Release sin errores ni advertencias.
  - Registro local en `%LOCALAPPDATA%\FortniteOptimizationCenter\logs`.

### Pendiente (próximas entregas, con su aprobación)

- **Aplicar ajustes:** el ejecutor de acciones, los respaldos automáticos, la reversión con un clic y la elevación por cambio están diseñados, pero **deliberadamente no implementados**.
- **FPS en vivo y PresentMon integrado:** requiere su autorización para descargarlo. Hoy solo se importan CSV.
- **Fuera de la v0.1:**
  - perfiles personalizados;
  - comparativas de 3 ejecuciones con desviación típica;
  - instalador firmado (hoy: `installer\publicar.ps1` genera una carpeta lista para usar);
  - pruebas automáticas de la interfaz y de las sondas (hoy se prueban con `tools\FOC.Probe` y capturas).

### Problemas encontrados y cómo se resolvieron

| Problema | Solución |
|---|---|
| Windows Error Reporting registra cientos de eventos 1001 "LiveKernelEvent" para solo 4 bloqueos (reintentos de envío). Contarlos daba 77 bloqueos en 30 días. | Se cuentan las carpetas de informe `Kernel_141` de la cola de WER, agrupadas a 5 min. Resultado: 4, que coincide con la auditoría. |
| El controlador de AMD no expone las frecuencias de GPU ni de memoria por D3DKMT, y el sensor del ventilador marca 0 RPM. | Se muestran como "no expuestas" en vez de inventar un valor. |
| El valor de potencia de D3DKMT no tiene una unidad documentada. | Se muestra como "valor del controlador"; se comporta como vatios (32 en reposo, 106 en juego). |
| El estado de FreeSync, Anti-Lag y ReLive en la interfaz de Adrenalin no es legible de forma fiable. | Esos ajustes quedan como "Requiere intervención manual". ReLive sí se lee del registro. |
| MSTest arrastra un paquete de telemetría de la plataforma de pruebas (Microsoft.ApplicationInsights). | Solo afecta al proyecto de pruebas, y se desactiva con `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`. La aplicación no lo incluye. |
| Con la validación de firmas obligatoria, `dotnet nuget verify` fallaba con NU3034 (faltaban firmantes de confianza). | Se añadió nuget.org como repositorio de confianza (certificado actual y anterior), con los propietarios limitados a Microsoft y .NET Foundation. Los 20 paquetes se verificaron. La validación sigue siendo obligatoria. |
| Algunos datos necesitan administrador: SMART detallado, SFC/DISM, puntos de restauración y exclusiones de Defender. | Se marcan como "no disponible" y se remite al último resultado de la auditoría. La app nunca pide elevación. |

## Compilar y probar

```powershell
powershell -ExecutionPolicy Bypass -File scripts\ejecutar_pruebas.ps1   # 49 pruebas, sin telemetría
powershell -ExecutionPolicy Bypass -File installer\publicar.ps1         # genera .\publicado
tools\FOC.Probe\bin\Release\net10.0-windows\foc-sondas.exe --evaluar    # sondas y catálogo en consola
```

La arquitectura completa está en [`docs/ARQUITECTURA.md`](docs/ARQUITECTURA.md).

## v0.2A (9-nov-2026): rediseño visual, sin cambios en Windows

- Nueva página principal **Optimizaciones**: 90 tarjetas en cuadrícula, buscador instantáneo, 12 categorías con contador, filtros por estado y por clase A-F, y panel de detalle con la ficha completa.
- Cada tarjeta muestra el estado real, el impacto (Alto solo con evidencia alta; sin medición, Desconocido), la compatibilidad y la clase.
- Tema oscuro con acentos naranja y azul; animaciones ligeras en las tarjetas y los interruptores.
- Los interruptores muestran el estado real detectado y están deshabilitados: activarlos llegará en 0.2B.
- Al volver a la ventana, si la última lectura tiene más de 60 s, se vuelve a leer el sistema para detectar cambios externos.
- Clasificación revisada de las 90 entradas en [`docs/CLASIFICACION_CATALOGO.md`](docs/CLASIFICACION_CATALOGO.md): A 0 · B 1 · C 49 · D 12 · E 5 · F 23.
- Pruebas: 53 de 53 superadas.
- Corregido un fallo que cerraba la app: una referencia adelantada en XAML producía una excepción, y el aviso de error la repetía hasta desbordar la pila. El manejador ya no vuelve a entrar en sí mismo.

## v0.3 (23-nov-2026): hardware nuevo y motor real de cambios

**Hardware detectado por las sondas (no supuesto):** i5-9400F · RTX 3060 12 GB (10DE:2504, Ampere, controlador NVIDIA 621.24) · 32 GB DDR4-2667 en 4 módulos · E: = SSD HS-SSD-E100 de 1 TB nuevo · monitor 1920×1080 que admite 100 Hz pero está a **60 Hz**.

**Hallazgos de la lectura del 23-nov:**
- **Fortnite no está instalado:** estaba en el SSD Dahua retirado. Los ajustes que dependen del juego aparecen como no evaluables hasta que se reinstale (recomendado en E:, el SSD nuevo).
- **Pantalla a 60 Hz** con 100 Hz disponibles: es el ajuste automatizable de mayor impacto (WIN-DISP-01).
- **HAGS ya activo** según el propio controlador. **Resizable BAR inactivo** (BAR1 de 256 MB): activarlo requiere una BIOS beta y no se automatiza.
- **Nuevo bloqueo de GPU el 14-nov** con la RX 580 y el controlador 26.5.2. La RTX 3060 no tiene ninguno desde su instalación (21-nov).

**Motor transaccional** (`FOC.Core/Execution/ChangeEngine.cs` y `FOC.Windows/Execution/WindowsSystemAccess.cs`). Cada cambio sigue 9 pasos:
1. Lee el estado real.
2. Comprueba la compatibilidad y los bloqueos (por ejemplo, Fortnite abierto).
3. Guarda el valor original, o la marca "no existía", en `%LOCALAPPDATA%\FortniteOptimizationCenter\Revert\<id>.json` y lo relee antes de tocar nada.
4. Muestra una vista previa con el valor antes → después.
5. Pide confirmación.
6. Aplica el cambio.
7. Vuelve a leer para verificar; si algo falla a medias, deshace lo parcial.
8. Lo registra en la auditoría encadenada.
9. Permite restaurarlo exactamente. Si otro programa cambió el valor después, avisa del conflicto antes de restaurar.

Lo que requiere administrador se ejecuta en un proceso auxiliar elevado, con un solo aviso de UAC, que solo acepta identificadores del catálogo. Solo usa API nativas: registro (con lista cerrada de destinos y bloqueo explícito de Defender, Firewall, Windows Update, BCD, etc.), `ChangeDisplaySettingsEx`, `PowerWriteACValueIndex` y la edición estructurada de `GameUserSettings.ini`. No hay PowerShell ni scripts.

**Ajustes automatizables:**

| Ajuste | Clase | Qué hace | Evidencia |
|---|---|---|---|
| WIN-DISP-01 | A | Pantalla a 100 Hz | Alta (medido) |
| FN-NV-01 | A | Reflex Activado + Boost (`LatencyTweak2=2`) | Media (correspondencia deducida del ini; se confirma en el menú del juego) |
| WIN-CAP-01 | A | Capturas de Game Bar desactivadas | Media |
| WIN-START-01 | A | Roblox fuera del inicio | Alta |
| WIN-FX-01 | A | Transparencias desactivadas | Baja |
| WIN-GPU-01 | B | HAGS (ya activo) | Media |
| WIN-AI-01 | B | Copilot y Recall por directiva | Media |
| WIN-WIDGETS-01 | B | Widgets por directiva | Media |
| WIN-MMCSS-01 | D | MMCSS | Baja |
| WIN-PTHR-01 | D | Power Throttling | Baja |
| WIN-SVCHOST-01 | D | Agrupación de svchost | Baja |
| WIN-HID-01 | D | Cola de teclado y ratón | Baja |
| WIN-USB-01 | D | Suspensión selectiva de USB | Baja |

- **Clase D:** experimentos con prueba A/B. La auditoría tenía MMCSS como descartado; se ofrece a petición suya, con su riesgo explicado.
- **Gestor de inicio** (Mantenimiento → Inicio de Windows): deshabilita y restaura las entradas de usuario.
- **Interfaz:**
  - interruptores reales en cada tarjeta y en la ficha, con "Restaurar el estado original";
  - "Aplicar selección" (perfil personalizado);
  - "Aplicar perfil" en Perfiles, con los experimentos desmarcados por defecto;
  - "Revertir todos los cambios de esta aplicación" en Seguridad y reversión.
- **Perfil maestro "i5-9400F + RTX 3060 Competitivo"** y 8 perfiles en total.
- **Catálogo:** 91 entradas.
  - Se retiraron las 15 entradas exclusivas de AMD/Polaris y se añadieron las de NVIDIA (G-SYNC Compatible, perfil del panel de NVIDIA, Resizable BAR, DLSS, Reflex frente al modo de baja latencia del controlador).
  - WIN-VM-02 (segundo archivo de paginación) pasa a no recomendado con 32 GB.
- **Pruebas:** 64 de 64.
  - El motor se prueba sobre un sistema simulado (aplicar, verificar, revertir exacto, deshacer cambios parciales, conflictos y bloqueos).
  - También sobre el registro real en una clave aislada (`HKCU\Software\FortniteOptimizationCenter\Pruebas`), que se borra al terminar.

**Pendiente o límites:**
- Los perfiles del panel de NVIDIA y G-SYNC Compatible son manuales: la API de NVIDIA para esos perfiles no es pública.
- PresentMon no se descarga ni se ejecuta: se importan sus CSV (FPS medio, 1 % y 0,1 % low, frametime).
- La latencia de entrada real no se mide sin hardware dedicado.

## v0.3.1 (24-nov-2026): Modo Competición

- **Botón "Activar Modo Competición"** en el Panel y en Perfiles. Una vista previa y una confirmación para:
  - aplicar en lote el perfil `competicion` (WIN-DISP-01, WIN-CAP-01, WIN-AI-01, WIN-WIDGETS-01, WIN-FX-01, WIN-START-01, WIN-GAME-01, FN-RENDER-01, FN-NV-01) con el motor transaccional; los ajustes que ya están como se proponen aparecen desmarcados y no se reescriben;
  - cerrar las aplicaciones pesadas elegidas: `CloseMainWindow`, espera de 3 s y `Kill` solo para las conocidas.
- **Cierre de aplicaciones:**
  - Las aplicaciones no reconocidas, como Word, aparecen desmarcadas y nunca se fuerzan.
  - Nunca se tocan: procesos de otra sesión, del sistema, de Defender, de NVIDIA, de Epic o Easy Anti-Cheat, terminales ni esta app (`CompetitionPolicy`).
  - `vmmem` se muestra solo como información.
  - Lo cerrado se guarda en `%LOCALAPPDATA%\FortniteOptimizationCenter\Competicion\session_closed_apps.json`.
- **"Salir del Modo Competición / Restaurar":**
  - Elige qué ajustes vuelven a su valor original. 100 Hz y las capturas se proponen conservados.
  - Reabre las aplicaciones cerradas.
- **Detección de Fortnite:**
  - Además de `LauncherInstalled.dat`, lee los manifiestos `.item` del Epic Games Launcher.
  - Solo acepta una ruta si existe `FortniteClient-Win64-Shipping.exe`, así que una letra de unidad antigua ya no da un falso "no instalado".
- **Ajustes ahora automatizables:**
  - FN-RENDER-01: `[D3DRHIPreference] PreferredFeatureLevel=es31`.
  - WIN-GAME-01: `AutoGameModeEnabled=1`.
  - WIN-FX-01: ahora también desactiva las animaciones (`MinAnimate`, `TaskbarAnimations`; tienen efecto al cerrar sesión).
- **Diagnóstico:** `foc-sondas --apps` lista, sin cerrar nada, qué ofrecería cerrar el modo.

## v0.4.0 (24-nov-2026): Rendimiento extremo de CPU, "Aplicar todas las recomendadas" y Boost Up

**Ajustes nuevos**

Todos usan el motor transaccional: se guarda el valor original en `Revert\<id>.json` y se pueden revertir con un clic.

- **WIN-PARK-01:** "Núcleos mínimos sin aparcar" al 100 % (`PowerWriteACValueIndex` + `PowerSetActiveScheme`). En este equipo ya estaba al 100 %. Solo se toca el valor con corriente (AC); un sobremesa no usa el de batería (DC).
- **WIN-PCIE-01:** ASPM de PCI Express desactivado. Ya estaba así.
- **WIN-SVC-02:** DiagTrack, dmwappushservice, MapsBroker, RetailDemo y Fax pasan a Deshabilitado.
  - Usa la acción nueva `ServiceStartMode`: guarda el `Start` original y nunca crea un servicio que no exista.
  - Lista cerrada de servicios en `ManifestValidator.AllowedServices`.
- **WIN-SVC-03:** experimento con SysMain.
- **WIN-SVC-04:** WerSvc, marcado como no recomendado. Está detenido (no consume CPU) y es lo que guarda los informes de bloqueos de la GPU.
- **WIN-NETTHR-01:** experimento con `NetworkThrottlingIndex = 0xFFFFFFFF`. `SystemResponsiveness = 10` sigue en WIN-MMCSS-01.
- **SEC-VBS-01:** experimento con advertencia que desactiva VBS y la integridad de memoria (HVCI).
  - Las dos únicas claves de DeviceGuard permitidas están en `SecurityTradeoffValues`. El validador exige que el ajuste sea experimental, de riesgo Medio o superior, con administrador, reinicio y `riskNotes`.
  - Pide una segunda confirmación y no está en ningún perfil.
  - En este equipo HVCI ya está desactivada.

**Interfaz**

- **"Aplicar todas las recomendadas"** (página Optimizaciones): una sola vista previa con todos los ajustes automatizables pendientes y un solo aviso de UAC. Los experimentales aparecen desmarcados.
- **Mantenimiento → "Limpieza rápida (Boost Up)"**: limpia `%TEMP%`, `C:\Windows\Temp`, `Prefetch` (`*.pf`) y `D3DSCache`.
  - Prefetch y D3DSCache solo se limpian si se marcan.
  - Las carpetas son fijas. En las temporales solo se borra lo que lleva más de 24 h sin modificarse; no se siguen enlaces y se saltan los archivos en uso.
  - Las carpetas de Windows se limpian en el proceso elevado (modo `limpiar`, identificadores del enum, nunca rutas).

**Fuera de la app:** el modo de energía de NVIDIA ("Preferir rendimiento máximo") se guarda en el perfil del controlador y no tiene una API pública de escritura. Sigue siendo manual en NV-PROFILE-01.

## v0.5.0 (26-nov-2026): selector de juego en vivo, debloat (referencia winutil) y aligerar apps

**Referencia winutil** (`referencias\winutil` fuera del repositorio, solo lectura). No se copia ni se ejecuta su PowerShell: cada clave de registro y tarea programada se tradujo a un manifiesto propio con copia del valor original y reversión.

- **Nuevos tipos de acción del motor**:
  - `ScheduledTask`: usa la API COM del Programador de tareas, sin schtasks. La lista de rutas exactas es cerrada; las tareas que no existen se omiten.
  - `JsonSetting`: preferencias de primer nivel de una app (solo `enableHardwareAcceleration` de Discord). Se copia el archivo antes y se bloquea con Discord abierto.
- **Debloat (sección «Debloat (referencia winutil)»)**:
  - WIN-BGAPPS-01: apps de la Tienda sin ejecución en segundo plano (`GlobalUserDisabled`).
  - WIN-CONTENT-01: sin sugerencias ni apps promocionadas. La directiva `DisableWindowsConsumerFeatures` de winutil no se usa porque Windows Pro la ignora.
  - WIN-TELEM-02: telemetría de usuario.
  - WIN-ACT-01: historial de actividades.
  - WIN-TASKS-01: tareas CEIP, Compatibility Appraiser y SIUF. Se deshabilitan, no se borran.
  - WIN-DO-01: Optimización de distribución solo HTTP.
  - WIN-SEARCH-01: búsqueda sin Bing.
  - WIN-MENU-01: MenuShowDelay y tipo de carpeta genérico.
  - WIN-WIDGETS-01 añade la directiva `EnableFeeds = 0`.
- **Quitar apps preinstaladas** (Mantenimiento):
  - Lista cerrada de AppX (El Tiempo, Noticias, Bing, Microsoft Start, Clipchamp…).
  - Usa `PackageManager.RemovePackageAsync`, activado con WinRT nativo (sin PowerShell ni NuGet) y solo para el usuario actual.
  - No se deshace restaurando un valor: se guarda la lista y se reinstala desde Microsoft Store.
- **Restos de Windows Update** en Boost Up: `SoftwareDistribution\Download`, solo archivos de más de 10 días y nunca mientras Windows instala.
- **Selector en vivo** (Panel y Perfiles):
  - ComboBox con icono, CPU % y RAM de las apps con ventana, de los juegos de la biblioteca y de las apps pesadas conocidas. Se actualiza cada 3 s y detecta automáticamente los juegos.
  - En un juego, «Optimizar para este juego» abre el Modo Juego con su guía. Nunca ofrece cerrar un juego.
  - En una app, «Optimizar / aligerar app» (APP-EDGE-01, APP-CHROME-01, APP-HWACC-01, APP-DISCORD-01) y «Cerrar limpiamente».
- **Fortnite → Perfil competitivo** (FN-COMP-01): diez claves del ini, con Fortnite cerrado y copia exacta del archivo, más una tarjeta con los pasos del Epic Games Launcher para las texturas HD y el streaming de cosméticos.
- **No implementado, y por qué**:
  - Suspender procesos: una app suspendida (Discord en llamada, navegador) se cuelga o corta el audio.
  - Purgar la memoria en espera: con 32 GB es caché útil (WIN-RAM-01 sigue como no recomendado).
  - Limpieza DISM `/ResetBase`: impide desinstalar actualizaciones.
  - Desactivar la aceleración por hardware de Spotify: no está instalado y su archivo de preferencias no es estable.

## v0.6.0 (26-nov-2026): detección por consumo real, «Forzar cierre» y «Guardar en mi lista»

- **Detección por consumo real** (Modo Competición / Modo Juego): cualquier app de usuario no reconocida que consuma **más de 10 % de CPU o más de 500 MB de RAM** aparece **marcada por defecto** (clase `Pesado`). La CPU se mide de verdad: dos lecturas de `TotalProcessorTime` separadas 0,7 s, en % del total de hilos.
  - Nunca entran: procesos protegidos (sistema, seguridad, NVIDIA, Epic, Easy Anti-Cheat, Fortnite, terminales), juegos, ni editores, IDE y entornos de desarrollo (VS, Rider, Cursor, `dotnet`, `python`…), que se muestran desmarcados.
  - Con ventana se pide cerrar como la X y no se fuerza (podría estar pidiendo guardar); sin ventana, se fuerza tras 3 s.
  - Caso real: `longshot.exe` (2 procesos, ~3.300 MB, 17-93 % de CPU) ahora sale marcado.
- **«Forzar cierre»** en el selector en vivo, para cualquier app no protegida (reconocida o no), con confirmación: `Kill(entireProcessTree: true)`. Antes se recorre el árbol de procesos (Toolhelp32): si algún hijo es protegido (p. ej. Easy Anti-Cheat o una terminal), no se usa el árbol completo y se cierran uno a uno solo los no protegidos.
- **El selector en vivo** lista también las apps de fondo sin ventana que superan el umbral («sin ventana», etiqueta «Consumo alto»).
- **«Guardar en mi lista»**: un clic guarda cualquier `.exe` no reconocido en `games.json` (carpeta de datos de la app, nunca en el repositorio):
  - como **juego**: lo detecta el selector y ofrece el Modo Juego, y nunca se cierra;
  - como **app pesada**: siempre entra marcada en el cierre automático y se fuerza si no responde en 3 s.
  - Solo se guardan nombres de proceso, nunca rutas ni comandos. Los procesos protegidos no se pueden guardar, tampoco editando el archivo a mano: se revalida al cargar.
