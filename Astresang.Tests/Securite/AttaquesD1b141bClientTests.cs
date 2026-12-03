using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Launcher.Controle;
using Xunit;

namespace Astresang.Tests.Securite
{
    /// <summary>
    /// Étape D1b-141b, faille 19 de <c>FAILLES.md</c> (client modifié : BepInEx, Harmony, MelonLoader, injecteur) : ce que
    /// le relevé des modules du jeu (<see cref="JugeModules.Juger"/>, lot L01) signale au staff une fois le jeu lancé,
    /// pour les chargeurs connus posés à côté de <c>Dofus.exe</c>. Le refus au lancement des DLL de <c>Mods</c> et
    /// <c>Plugins</c> et des fichiers modifiés a ses tests (<c>ControleDuJeuLanceurTests</c>, <c>MisesAJourTests</c>).
    /// </summary>
    /// <remarks>
    /// C'est une détection, pas une barrière : un tricheur qui modifie aussi le launcher passe. La vraie barrière, ce
    /// sont les contrôles du serveur (combat, économie, déplacement : <c>AttaquesD1b141*Tests</c>).
    /// </remarks>
    public sealed class AttaquesD1b141bClientTests : IDisposable
    {
        private readonly string _jeu = Path.Combine(Path.GetTempPath(), "d141b-jeu-" + Guid.NewGuid().ToString("N"));
        private readonly string _etat = Path.Combine(Path.GetTempPath(), "d141b-etat-" + Guid.NewGuid().ToString("N"));

        public AttaquesD1b141bClientTests() => Directory.CreateDirectory(_jeu);

        public void Dispose()
        {
            try { Directory.Delete(_jeu, true); } catch (Exception) { }
            try { Directory.Delete(_etat, true); } catch (Exception) { }
        }

        private string Ici(string relatif)
        {
            string chemin = Path.Combine(_jeu, relatif.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(chemin)!);
            File.WriteAllBytes(chemin, new byte[] { 1, 2, 3, (byte)relatif.Length });
            return chemin;
        }

        /// <summary>Les fichiers du jeu propre (liste signée du client et du chargeur MelonLoader).</summary>
        private static readonly HashSet<string> DuJeu = new(new[]
        {
            "DOFUS.EXE", "UNITYPLAYER.DLL", "GAMEASSEMBLY.DLL", "VERSION.DLL",
            "MELONLOADER/NET6/MELONLOADER.NATIVEHOST.DLL", "DOTNET/HOST/FXR/6.0.36/HOSTFXR.DLL",
        }, StringComparer.Ordinal);

        private string[] ModulesPropres() => new[]
        {
            Ici("Dofus.exe"), Ici("UnityPlayer.dll"), Ici("GameAssembly.dll"), Ici("version.dll"),
            Ici("MelonLoader/net6/MelonLoader.NativeHost.dll"), Ici("dotnet/host/fxr/6.0.36/hostfxr.dll"),
            @"C:\WINDOWS\SYSTEM32\ntdll.dll", @"C:\WINDOWS\System32\KERNEL32.DLL",
        };

        private ReglagesControle Reglages()
            => ReglagesControle.Depuis("{ \"etat\": { \"dossier\": " + System.Text.Json.JsonSerializer.Serialize(_etat) + " } }");

        private static ListesRecues Listes() => new()
        {
            Revision = "r-d141b",
            FichiersInterdits = new[] { new LigneControle("speedhack*.dll", ""), new LigneControle("*cheatengine*", "") },
        };

        private List<string> Signales(params string[] enPlus)
            => JugeModules.Juger(ModulesPropres().Concat(enPlus), _jeu, Listes(), Reglages(), DuJeu, CacheEmpreintes.EnMemoire())
                          .Select(f => f.Nom).ToList();

        [Fact]
        public void Temoin_le_jeu_propre_avec_MelonLoader_ne_signale_rien()
            => Assert.Empty(Signales());

        [Fact]
        public void BepInEx_pose_a_cote_du_jeu_est_signale()
        {
            // L'installation type de BepInEx 6 pour un jeu IL2CPP : le « doorstop » winhttp.dll, puis son noyau et un plugin.
            var signales = Signales(Ici("winhttp.dll"), Ici("BepInEx/core/BepInEx.Unity.IL2CPP.dll"),
                                    Ici("BepInEx/core/0Harmony.dll"), Ici("BepInEx/plugins/Triche.dll"));
            Assert.Equal(new[] { "winhttp.dll", "BepInEx.Unity.IL2CPP.dll", "0Harmony.dll", "Triche.dll" }, signales);
        }

        [Fact]
        public void Une_bibliotheque_MelonLoader_hors_de_Mods_est_signalee()
        {
            // UserLibs et Plugins de MelonLoader se chargent aussi : seul Mods est jugé au lancement par la liste des mods.
            var signales = Signales(Ici("UserLibs/Injecteur.dll"), Ici("MelonLoader/net6/Faux.Harmony.dll"));
            Assert.Equal(new[] { "Injecteur.dll", "Faux.Harmony.dll" }, signales);
        }

        [Fact]
        public void Un_outil_interdit_est_signale_meme_hors_du_dossier_du_jeu_et_renomme_par_sa_casse()
        {
            var signales = Signales(@"C:\Outils\CE\SpeedHack-x86_64.DLL", @"D:\x\CheatEngine-i386.dll");
            Assert.Equal(new[] { "SpeedHack-x86_64.DLL", "CheatEngine-i386.dll" }, signales);
        }

        [Fact]
        public void Un_chemin_qui_remonte_hors_du_jeu_ne_trompe_pas_le_juge()
        {
            // « jeu\..\autre\x.dll » n'est pas dans le jeu : hors du dossier, seule la liste des interdits juge.
            string dehors = Path.Combine(_jeu, "..", Path.GetFileName(_jeu) + "-voisin", "greffe.dll");
            Assert.Empty(Signales(dehors));
            // Et un chemin du jeu écrit avec « .. » reste jugé comme un fichier du jeu.
            string dedans = Path.Combine(_jeu, "Dofus_Data", "..", "greffe.dll");
            Assert.Equal(new[] { "greffe.dll" }, Signales(dedans));
        }
    }
}
