# Guía de adaptación para un asistente de IA (Claude Code u otro)

> **Para la persona:** clone el repositorio, abra Claude Code en esta carpeta y escriba:
> *"Adapta este proyecto a mi hardware siguiendo GUIA_ADAPTACION_IA.md"*.
> El asistente leerá esta guía, medirá su equipo con las sondas (solo lectura) y le propondrá los cambios antes de hacerlos.

---

## 0. Contexto para el asistente

Fortnite Optimization Center es una app WPF (.NET 10) creada para **un PC concreto**: i5-9400F (6 núcleos / 6 hilos), RTX 3060 12 GB, 32 GB de RAM y monitor de 100 Hz con G-SYNC Compatible (48-100 Hz). Al principio ese PC tenía una RX 580; parte del catálogo y del historial del README la mencionan.

**Qué es genérico y qué es del equipo original:**

| Genérico (funciona en cualquier PC) | Específico del equipo original (hay que adaptarlo) |
|---|---|
| Sondas de `src/FOC.Windows/Probes`: leen el hardware real | Textos de `catalog/catalogo.json`: `description`, `evidence.summary`, `expectedImpact`, `riskNotes`, `steps` citan cifras, fechas y modelos del PC original |
| Motor transaccional (`ChangeEngine`), validador y allowlists | Condiciones de compatibilidad y perfiles de `catalogo.json` pensados para esa CPU, GPU y monitor |
| Unidades: se detectan con `DriveInfo` (sistema, Fortnite, respaldos) | `GpuDatabase.cs`: solo conoce algunas GPU de AMD y NVIDIA |
| Rutas: `%LOCALAPPDATA%`, `Environment.GetFolderPath(...)` | Guías por juego de `src/FOC.Core/Games/GameLibrary.cs` (i5-9400F + RTX 3060) |
| | Textos fijos de la interfaz que nombran el hardware (ver §3.5) |

**Reglas de seguridad que NO debe romper al adaptar** (están codificadas y las comprueban las pruebas):

1. Nada de PowerShell, `.bat`, `cmd` ni texto del catálogo ejecutado como comando. Solo API nativas: `Microsoft.Win32.Registry`, `powrprof`, Programador de tareas (COM), edición estructurada de `GameUserSettings.ini` y JSON.
2. No tocar Defender, el Firewall, SmartScreen, Windows Update, BCD, la BIOS/UEFI, voltajes ni frecuencias, ni la prioridad o afinidad del proceso de Fortnite (Easy Anti-Cheat). Tampoco ningún archivo del juego salvo `GameUserSettings.ini` con el juego cerrado.
3. Cada cambio automatizable debe ser un manifiesto con acciones tipadas y respetar las allowlists de `src/FOC.Core/Catalog/ManifestValidator.cs`: `AllowedHklmValues`, `AllowedRegistryPrefixes`, `AllowedServices`, `AllowedTasks` y `AllowedJsonSettings`. Ampliarlas solo con evidencia documentada y con una prueba.
4. Nada de FPS inventados: el impacto es "Desconocido" si no se ha medido, y los ajustes dudosos se marcan como experimentales (`requiresAbTest: true`).
5. No incluya ajustes experimentales ni de seguridad en los perfiles automáticos.

---

## 1. Medir el equipo nuevo (solo lectura)

```powershell
dotnet build tools\FOC.Probe\FOC.Probe.csproj -c Release
$sondas = "tools\FOC.Probe\bin\Release\net10.0-windows\foc-sondas.exe"
& $sondas --hechos --inventario   # CPU, GPU (PCI VEN/DEV), RAM, discos, monitor (EDID), Windows, Fortnite…
& $sondas --evaluar               # cómo queda cada manifiesto en este PC (aplicado, disponible, no compatible…)
& $sondas --apps --v05            # apps en segundo plano, tareas, paquetes AppX y selector en vivo
```

Anote en especial estos hechos:
- `cpu.name`, `cpu.cores` y `cpu.threads`;
- `gpu.vendorId`, `gpu.deviceId`, `gpu.vramMB` y `gpu.isNvidia`;
- `display.maxRefreshHz` y el rango VRR del EDID;
- `disk.*` y `disk.system.letter`;
- `fortnite.installPath` y `fortnite.diskFreeGB`.

Si una sonda falla, el error aparece en la lista de avisos: corríjalo en su sonda, sin desactivarla.

## 2. Pruebas de partida

```powershell
$env:TESTINGPLATFORM_TELEMETRY_OPTOUT = '1'
dotnet test tests\FOC.Tests\FOC.Tests.csproj
```

Deben pasar todas antes de empezar. Algunas fijan datos del catálogo original y habrá que actualizarlas si cambia ese dato:
- `CatalogAndValidatorTests`: número de perfiles (9);
- `TaxonomyTests`: 12 categorías;
- `DebloatTests`: 10 claves de FN-COMP-01;
- `ExtremeCpuTests` y `DebloatTests`: lista de IDs nuevos.

## 3. Archivos que hay que revisar, en este orden

### 3.1 `src/FOC.Core/Hardware/GpuDatabase.cs`
Añada la GPU del equipo, con su Device ID PCI de `gpu.deviceId`, su nombre y su nivel o familia. Así la evaluación de compatibilidad sabe qué funciones admite: Reflex, DLSS, HAGS, Resizable BAR; en AMD, Anti-Lag 2, AFMF y SAM. Añada una prueba en `EvaluationTests`.

### 3.2 `catalog/catalogo.json` (lo más importante)
Por cada manifiesto, decida si mantenerlo, adaptarlo o marcarlo como no aplicable:
- **`compatibility`**: condiciones sobre hechos reales. Use hechos dinámicos (`fortnite.diskFreeGB`, `disk.backup.freeGB`, `disk.system.letter`) en lugar de letras de unidad fijas. WIN-VM-02 (archivo de paginación en `E:`) es del equipo original y no se recomienda.
- **Textos** (`description`, `evidence.summary`, `expectedImpact`, `riskNotes`): reescriba las cifras y menciones del PC original, como "i5-9400F al 95-100 %", "4 bloqueos de GPU", "RX 580", "D: HDD" o fechas de noviembre de 2026. Si no hay medición del equipo nuevo, dígalo; no invente.
- **Por fabricante**:
  - GPU NVIDIA: mantenga los `NV-*` y FN-NV-01 (Reflex).
  - GPU AMD: los manifiestos `AMD-*` se retiraron del catálogo en la v0.3, cuando el PC original pasó a NVIDIA. Las sondas siguen leyendo Adrenalin y `GpuDatabase` conserva GPU AMD, pero los ajustes de Adrenalin habría que volver a escribirlos como manifiestos manuales.
- **CPU**: con 8 núcleos o más, WIN-PARK-01, SEC-VBS-01 y el Modo Competición aportan aún menos; ajuste `expectedImpact`.
- **Monitor**: WIN-DISP-01 usa `"hz": "max"` y es genérico. Revise los textos que dicen "100 Hz" y FN-FPS-01 (límite por debajo del refresco).
- **Perfiles** (`profiles`): revise los ítems, sobre todo `competicion`, el que usa el Modo Competición. Nunca incluya ajustes `NoRecomendado`: el validador lo impide.
- Tras editar, regenere la clasificación:
  `& $sondas --clasificacion docs\CLASIFICACION_CATALOGO.md`

### 3.3 `src/FOC.Core/Games/GameLibrary.cs`
- `Games`: ejecutables y guías por juego. Reescriba las guías para la CPU y GPU nuevas y añada los juegos del usuario (nombre del proceso sin `.exe`).
- `Apps`: apps de fondo que se pueden aligerar.
- `AppxCatalog`: paquetes que se pueden quitar. Nunca añada la Tienda, Xbox ni apps del sistema.

### 3.4 `src/FOC.Core/Competition/CompetitionMode.cs`
- `Known`: apps conocidas que el Modo Competición ofrece cerrar.
- `ProtectedNames`: nunca se cierran (sistema, seguridad, controlador de la GPU, launcher y antitrampas). Si la GPU es AMD, añada sus procesos (p. ej. `RadeonSoftware`, `AMDRSServ`).
- `HeavyCpuPercent` / `HeavyRamMB` (10 % y 500 MB): umbral de consumo real que marca por defecto una app no reconocida. Con mucha RAM (64 GB) o muchos núcleos puede tener sentido subirlos; no los baje tanto que se marquen apps ligeras.
- `DevTools`: editores, IDE y entornos de desarrollo que nunca se marcan por consumo. Añada los que use el usuario.
- Los juegos y apps pesadas propios del usuario no se escriben en el código: se guardan desde la app («Guardar en mi lista», archivo `games.json` en `%LOCALAPPDATA%\FortniteOptimizationCenter`).

### 3.5 Textos de la interfaz que nombran el hardware
Busque `i5-9400F`, `RTX 3060`, `100 Hz`, `32 GB` y `6 hilos`:
- `src/FOC.App/Views/Pages.xaml`: cabecera de Optimizaciones, tarjeta del Modo Competición y perfil competitivo de Fortnite.
- `src/FOC.App/ViewModels/LiveFlow.cs`: `GuideTitle`.
- `src/FOC.App/ViewModels/CompetitionFlow.cs`: `AppsHeader`.

Lo ideal es construirlos con los hechos de la instantánea (`cpu.name`, `gpu.model`, `display.maxRefreshHz`).

### 3.6 Opcional
- Las carpetas `%USERPROFILE%\PC_OPTIMIZACION_AUDITORIA` (auditoría original, con sus mediciones) y `<unidad>:\PC_RESPALDOS` no existirán; la app lo indica como "No encontrado" y sigue funcionando.
- Para otra ubicación: variables de entorno `FOC_AUDIT_DIR` y `FOC_BACKUPS_DIR`.
- `FOC_DATA_DIR` redirige los datos de la app (útil para pruebas).

## 4. Validación final

1. `dotnet test`: todo en verde.
2. `& $sondas --evaluar`: ningún manifiesto "Compatible" sin hecho verificado.
3. `installer\publicar.ps1` y abrir `publicado\FortniteOptimizationCenter.exe`.
4. Comprobación visual sin tocar nada: `publicado\FortniteOptimizationCenter.exe --captura <carpeta>` recorre las páginas, guarda capturas PNG y se cierra.
5. Explique al usuario qué cambió, qué no se pudo verificar, y que debe medir con PresentMon antes y después de aplicar ajustes experimentales.

## 5. Lo que el asistente no debe hacer sin permiso explícito del usuario

- Aplicar ajustes en el sistema real: la app lo hace con vista previa y la decisión es del usuario.
- Descargar o instalar software (PresentMon, controladores…).
- Reiniciar el equipo o tocar la BIOS.
- Leer contraseñas, cookies, tokens o datos personales.
