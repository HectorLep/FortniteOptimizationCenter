namespace FOC.Core.Games;

/// <summary>Juego de la biblioteca: ejecutable, nombre y guía de ajustes como punto de partida (no son FPS prometidos).</summary>
public sealed record GameProfile(string Process, string Name, string Engine, IReadOnlyList<string> Guide, bool AntiCheat);

/// <summary>Opciones para aligerar una app de fondo: ajustes del catálogo (reversibles) y pasos manuales.</summary>
public sealed record AppLightenInfo(string Display, IReadOnlyList<string> ManifestIds, IReadOnlyList<string> ManualTips, bool MayClose, string? CloseNote);

/// <summary>
/// Biblioteca de juegos conocidos y perfiles de aligeramiento de apps. Las guías son para i5-9400F (6 núcleos /
/// 6 hilos) + RTX 3060 12 GB: con esa CPU el límite suele ser el procesador, así que se priorizan los ajustes que
/// la descargan (distancia de dibujado, densidad de multitudes y vegetación, física) y se aprovechan los 12 GB de
/// VRAM para las texturas. Ningún ajuste del juego se cambia desde aquí salvo los de Fortnite (sección Fortnite).
/// </summary>
public static class GameLibrary
{
    private const string Measure = "Mida antes y después (Benchmarks / PresentMon): 1 % low y frametime P99 importan más que la media.";

    public static readonly IReadOnlyList<GameProfile> Games =
    [
        new("FortniteClient-Win64-Shipping", "Fortnite", "Unreal Engine 5",
        [
            "Use la tarjeta «Perfil competitivo» de la sección Fortnite: Modo Rendimiento (DX12), calidades a 0, sin V-Sync ni resolución dinámica y Reflex Activado + Boost.",
            "Límite de FPS: el valor que el i5-9400F sostenga sin caídas (por encima de 100 Hz solo si los 1 % low aguantan).",
            "Texturas de alta resolución y streaming de cosméticos: ver la nota del Epic Games Launcher en la sección Fortnite.",
            Measure,
        ], AntiCheat: true),
        new("tlou-i", "The Last of Us Part I", "Naughty Dog (DX12)",
        [
            "Deje terminar la compilación de sombreadores en el menú antes de jugar: si no, la CPU va al 100 % y hay tirones.",
            "Texturas en Alta: caben en los 12 GB de VRAM y apenas cargan la CPU.",
            "Baje primero lo que pesa en CPU: distancia de dibujado/nivel de detalle de objetos y la calidad de la física y de animaciones.",
            "DLSS Calidad si el límite pasa a ser la GPU; un límite de FPS estable (p. ej. 60) da tiempos de fotograma más uniformes en 6 hilos.",
            Measure,
        ], AntiCheat: false),
        new("GhostOfTsushima", "Ghost of Tsushima", "Sucker Punch (DX12)",
        [
            "Preajuste Alto como base; texturas en Muy alto caben en 12 GB.",
            "Densidad de multitudes y nivel de detalle son los ajustes con más carga de CPU: bájelos un paso si hay caídas en ciudades.",
            "DLSS Calidad y NVIDIA Reflex Activado (el juego lo incluye).",
            Measure,
        ], AntiCheat: false),
        new("b1-Win64-Shipping", "Black Myth: Wukong", "Unreal Engine 5",
        [
            "Preajuste Medio como base; sin trazado de rayos completo (la RTX 3060 no da para ello con fluidez).",
            "DLSS Calidad o Equilibrado. La generación de fotogramas de DLSS 3 no existe en la serie 30; la de FSR sí funciona, pero añade latencia: úsela solo si los FPS base son estables.",
            "Vegetación y distancia de visión en Medio reducen la carga de CPU en zonas abiertas.",
            Measure,
        ], AntiCheat: false),
        new("GoWR", "God of War Ragnarök", "Santa Monica (DX12)",
        [
            "Preajuste Alto como base; texturas en Ultra caben en 12 GB.",
            "DLSS Calidad y NVIDIA Reflex Activado + Boost.",
            "Si hay caídas en zonas con muchos enemigos, baje un paso el nivel de detalle: es el ajuste que más usa la CPU.",
            Measure,
        ], AntiCheat: false),
        new("GoW", "God of War (2018)", "Santa Monica (DX11)",
        [
            "Preajuste Alto; DLSS Calidad y Reflex Activado.",
            Measure,
        ], AntiCheat: false),
        new("RobloxPlayerBeta", "Roblox", "Roblox",
        [
            "Calidad de gráficos manual; el límite de FPS de Roblox se cambia en su menú (no se editan archivos del cliente: tiene antitrampas Hyperion).",
            Measure,
        ], AntiCheat: true),
    ];

    private static readonly Dictionary<string, GameProfile> ByProcess = Games.ToDictionary(g => g.Process, StringComparer.OrdinalIgnoreCase);

    /// <summary>Juegos que el usuario guardó en su lista (games.json). Se sustituye entera, nunca se edita en sitio.</summary>
    private static volatile IReadOnlyDictionary<string, GameProfile> _user = new Dictionary<string, GameProfile>(StringComparer.OrdinalIgnoreCase);

    public static void SetUserGames(IEnumerable<(string Process, string Name)> games) =>
        _user = games.Where(g => !ByProcess.ContainsKey(g.Process)).GroupBy(g => g.Process, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => UserGame(g.Key, g.First().Name), StringComparer.OrdinalIgnoreCase);

    private static GameProfile UserGame(string process, string name) => new(process, name, "añadido a su lista",
    [
        "Juego guardado en su lista: la aplicación no conoce su motor ni sus ajustes, así que no propone valores concretos.",
        "El Modo Juego cierra las apps de fondo y aplica los ajustes seguros de Windows; el juego, su prioridad y su antitrampas no se tocan.",
        "Dentro del juego, empiece por un límite de FPS estable y baje primero lo que más carga la CPU (distancia de dibujado, multitudes, física).",
        Measure,
    ], AntiCheat: true);

    public static bool IsBuiltInGame(string processName) => ByProcess.ContainsKey(Strip(processName));
    public static bool IsUserGame(string processName) => _user.ContainsKey(Strip(processName));
    public static bool IsGame(string processName) => IsBuiltInGame(processName) || IsUserGame(processName);
    public static GameProfile? Find(string processName) => ByProcess.GetValueOrDefault(Strip(processName)) ?? _user.GetValueOrDefault(Strip(processName));

    private static string Strip(string n) => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;

    public static readonly IReadOnlyDictionary<string, AppLightenInfo> Apps = new Dictionary<string, AppLightenInfo>(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = new("Google Chrome", ["APP-CHROME-01", "APP-HWACC-01"],
            ["Cierre las pestañas con vídeo o animaciones mientras juega: es lo que más CPU usa en segundo plano."], true, null),
        ["msedge"] = new("Microsoft Edge", ["APP-EDGE-01", "APP-HWACC-01"],
            ["Edge sigue cargado tras cerrarlo por el Impulso de inicio: el ajuste APP-EDGE-01 lo desactiva."], true, null),
        ["Discord"] = new("Discord", ["APP-DISCORD-01"],
            ["Superposición de Discord desactivada en Fortnite (FN-OVL-01).", "Si usa el chat de voz mientras juega, no cierre Discord: aplique solo sus ajustes."], true,
            "Si está en una llamada de voz, se cortará."),
        ["Spotify"] = new("Spotify", [],
            ["Spotify → Configuración → Compatibilidad → desactivar «Aceleración por hardware»; la aplicación no edita su archivo de preferencias."], true, null),
        ["steamwebhelper"] = new("Steam (navegador interno)", [],
            ["Steam → Configuración → Interfaz → desactivar «Aceleración por GPU en vistas web» y «Iniciar Steam al encender»."], false,
            "steamwebhelper lo gestiona Steam: cierre Steam entero."),
        ["steam"] = new("Steam", [],
            ["Steam → Configuración → Interfaz → desactivar «Aceleración por GPU en vistas web» (reduce procesos de steamwebhelper).", "Si juega a Fortnite, Steam no hace falta: se puede cerrar."], true, null),
        ["EpicGamesLauncher"] = new("Epic Games Launcher", [],
            ["No lo cierre con Fortnite abierto: lo usan el inicio de sesión y Easy Anti-Cheat.", "Epic Games Launcher → Configuración → desactivar «Ejecutar al iniciar el equipo» si no quiere que arranque siempre."], false,
            "Protegido: forma parte del inicio de Fortnite."),
    };
}

/// <summary>Paquete AppX de la lista permitida para quitar (aplicaciones preinstaladas de Microsoft).</summary>
public sealed record AppxEntry(string Name, string Display, bool DefaultChecked, string Note);

/// <summary>
/// Paquetes que se pueden quitar desde la aplicación (solo para el usuario actual). Quitar un paquete NO se puede
/// deshacer restaurando un valor: se reinstala desde Microsoft Store (la app guarda la lista y abre su página).
/// No incluye la Tienda, Xbox, Terminal, la Calculadora, Fotos, el Bloc de notas ni nada del sistema.
/// </summary>
public static class AppxCatalog
{
    public static readonly IReadOnlyList<AppxEntry> Entries =
    [
        new("Microsoft.BingWeather", "El Tiempo (MSN)", true, "Actualiza en segundo plano el tiempo e iconos de la barra de tareas."),
        new("Microsoft.BingNews", "Noticias (MSN)", true, "Feed de noticias de MSN."),
        new("Microsoft.BingSearch", "Búsqueda de Bing", true, "Resultados web de Bing en la búsqueda de Windows."),
        new("Microsoft.StartExperiencesApp", "Microsoft Start (contenido de Widgets)", true, "Proveedor de noticias y feeds del panel de Widgets."),
        new("Clipchamp.Clipchamp", "Clipchamp", true, "Editor de vídeo preinstalado."),
        new("Microsoft.MicrosoftSolitaireCollection", "Microsoft Solitaire Collection", false, "Juego preinstalado con anuncios."),
        new("Microsoft.GetHelp", "Obtener ayuda", false, "Asistente de soporte de Microsoft."),
        new("Microsoft.WindowsFeedbackHub", "Centro de opiniones", false, "Envío de comentarios a Microsoft."),
        new("Microsoft.PowerAutomateDesktop", "Power Automate", false, "Automatización de escritorio."),
        new("Microsoft.Todos", "Microsoft To Do", false, "Quítelo solo si no lo usa."),
        new("Microsoft.MicrosoftOfficeHub", "Microsoft 365 (Office)", false, "Lanzador de Office; no desinstala Word ni Excel."),
        new("MicrosoftWindows.Client.WebExperience", "Paquete de experiencia web (Widgets)", false,
            "Es el panel de Widgets. Con la directiva WIN-WIDGETS-01 ya no se ejecuta; quitarlo solo libera disco."),
    ];

    private static readonly HashSet<string> Names = Entries.Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
    public static bool IsAllowed(string packageName) => Names.Contains(packageName);
}
