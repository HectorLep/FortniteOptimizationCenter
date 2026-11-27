using FOC.Core.Competition;
using FOC.Core.Games;

namespace FOC.Tests;

/// <summary>«Guardar en mi lista» (games.json). Cambia estado estático de la biblioteca y la política: no se paraleliza.</summary>
[TestClass]
[DoNotParallelize]
public sealed class UserListTests
{
    private static string Tmp() => Path.Combine(Path.GetTempPath(), "foc-u-" + Guid.NewGuid().ToString("N"));

    [TestMethod]
    public void SaveGameAndHeavyApp_PersistsAndActivates_AndRemoveRestores()
    {
        var dir = Tmp();
        var file = Path.Combine(dir, "games.json");
        try
        {
            var list = UserAppList.Load(file);
            Assert.IsNull(list.Add("juegoprueba.exe", "Juego de prueba", @"D:\Juegos\juegoprueba.exe", UserListKind.Juego));
            Assert.IsNull(list.Add("longshot", "Longshot", @"D:\apps\longshot.exe", UserListKind.AppPesada));
            Assert.IsTrue(File.Exists(file));

            Assert.IsTrue(GameLibrary.IsGame("juegoprueba"));
            Assert.IsTrue(GameLibrary.IsUserGame("juegoprueba.exe"));
            Assert.IsFalse(GameLibrary.IsBuiltInGame("juegoprueba"));
            Assert.AreEqual("Juego de prueba", GameLibrary.Find("juegoprueba")!.Name);
            Assert.AreEqual(ProcessClass.Conocido, CompetitionPolicy.Classify("longshot", @"D:\apps\longshot.exe", false, 10, false));
            Assert.IsTrue(new FOC.Windows.Execution.RunningApp("longshot", "Longshot", ProcessClass.Conocido, 1, 10, false, null, null).DefaultChecked);
            Assert.IsTrue(CompetitionPolicy.MayForceKill(ProcessClass.Conocido));

            // Otra sesión de la app: lo vuelve a leer del disco.
            var again = UserAppList.Load(file);
            Assert.AreEqual(UserListKind.Juego, again.KindOf("juegoprueba"));
            Assert.AreEqual(UserListKind.AppPesada, again.KindOf("longshot.exe"));

            // Cambiar de lista: deja de ser juego y pasa a app pesada.
            Assert.IsNull(again.Add("juegoprueba", "Juego de prueba", null, UserListKind.AppPesada));
            Assert.IsFalse(GameLibrary.IsGame("juegoprueba"));
            Assert.AreEqual(UserListKind.AppPesada, UserAppList.Load(file).KindOf("juegoprueba"));

            Assert.IsTrue(again.Remove("juegoprueba"));
            Assert.IsTrue(again.Remove("longshot"));
            Assert.IsFalse(CompetitionPolicy.IsKnown("longshot"));
            Assert.AreEqual(ProcessClass.Protegido, CompetitionPolicy.Classify("longshot", @"D:\apps\longshot.exe", false, 10, false));
        }
        finally
        {
            new UserAppList(file).Activate();   // lista vacía: deja la biblioteca y la política como estaban
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [TestMethod]
    public void ProtectedAndBuiltIn_CannotBeSaved_EvenByHandEditedFile()
    {
        var dir = Tmp();
        var file = Path.Combine(dir, "games.json");
        try
        {
            var list = UserAppList.Load(file);
            foreach (var p in new[] { "svchost", "MsMpEng", "EasyAntiCheat_EOS", "EpicGamesLauncher", "FortniteClient-Win64-Shipping", "nvcontainer", "explorer", "WindowsTerminal", "claude", "vmmemWSL" })
            {
                Assert.IsNotNull(list.Add(p, p, null, UserListKind.AppPesada), p);
                Assert.IsNotNull(list.Add(p, p, null, UserListKind.Juego), p);
            }
            Assert.IsNotNull(list.Add("herramienta", "x", @"C:\Windows\System32\herramienta.exe", UserListKind.AppPesada), "carpeta del sistema");
            Assert.IsNotNull(list.Add("..\\x", "x", null, UserListKind.Juego), "nombre no válido");
            Assert.IsNotNull(list.Add("tlou-i", "x", null, UserListKind.Juego), "ya en la biblioteca");
            Assert.IsNotNull(list.Add("chrome", "x", null, UserListKind.AppPesada), "ya en la lista integrada");
            // Un juego instalado por Epic Games sí se puede guardar como juego (nunca se cierra ni se toca)…
            Assert.IsNull(list.Add("RocketLeague", "Rocket League", @"D:\Epic Games\rocketleague\Binaries\Win64\RocketLeague.exe", UserListKind.Juego));
            // …pero no como app pesada que cerrar.
            Assert.IsNotNull(list.Add("RocketLeague", "Rocket League", @"D:\Epic Games\rocketleague\Binaries\Win64\RocketLeague.exe", UserListKind.AppPesada));

            File.WriteAllText(file, """{ "games": [ { "process": "EasyAntiCheat" }, { "process": "juegomanual" } ], "heavyApps": [ { "process": "MsMpEng" }, { "process": "svchost.exe" } ] }""");
            var loaded = UserAppList.Load(file);
            loaded.Activate();
            Assert.AreEqual(1, loaded.Document.Games.Count);
            Assert.AreEqual(0, loaded.Document.HeavyApps.Count);
            Assert.IsTrue(GameLibrary.IsGame("juegomanual"));
            Assert.IsFalse(CompetitionPolicy.IsKnown("MsMpEng"));

            File.WriteAllText(file, "{ esto no es json");
            Assert.AreEqual(0, UserAppList.Load(file).Document.Games.Count, "un archivo roto no impide arrancar");
        }
        finally
        {
            new UserAppList(file).Activate();
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
