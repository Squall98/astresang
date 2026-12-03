using System;
using System.Diagnostics;
using Avalonia.Threading;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;
using Astresang.Launcher.UI.Options;

namespace Astresang.Launcher.UI.Accueil
{
    /// <summary>
    /// Ce que l'accueil et les options demandent à la fenêtre (étape DL-07) : la source de l'accueil (vitrine du
    /// serveur, actualités du site), les options du joueur, la musique et la façon d'ouvrir un lien. Les tests
    /// donnent des faux ; la vraie fenêtre prend <see cref="Reels"/>.
    /// </summary>
    public sealed class ServicesAccueil
    {
        public required SourceAccueil Source { get; init; }
        public required OptionsJoueur Options { get; init; }
        public required MusiqueLanceur Musique { get; init; }

        /// <summary>Ouvre une adresse dans le navigateur (seulement http et https).</summary>
        public Action<string> Ouvrir { get; init; } = OuvrirDansLeNavigateur;

        /// <summary>Lit l'état des packs HD/4K pour un jeu (hors du fil de l'interface) : (HD installé, 4K installé).</summary>
        public Func<string, (bool Hd, bool QuatreK)> Packs { get; init; } = EtatPacks.Lire;

        public static ServicesAccueil Reels(ReglagesLanceur r, IMagasinPreferences? magasin = null) => new()
        {
            Source = new SourceAccueil(new TransportHttp(), new TransportSite(), r, a => Dispatcher.UIThread.Post(a)),
            Options = new OptionsJoueur(magasin, r),
            Musique = new MusiqueLanceur(r),
        };

        public static void OuvrirDansLeNavigateur(string adresse)
        {
            if (!SourceAccueil.LienSur(adresse)) return;
            try { Process.Start(new ProcessStartInfo { FileName = new Uri(adresse).AbsoluteUri, UseShellExecute = true }); }
            catch (Exception ex) { Console.WriteLine($"[Launcher] Lien non ouvert : {ex.Message}"); }
        }
    }

    /// <summary>L'état des packs HD/4K d'un jeu, lu sur le disque seulement (aucun réseau).</summary>
    public static class EtatPacks
    {
        public static (bool Hd, bool QuatreK) Lire(string cheminDuJeu)
        {
            try
            {
                var s = Launcher.Packs.TexturePackService.ForClient(cheminDuJeu);
                return (s.Status(Launcher.Packs.TexturePack.Hd).State == Launcher.Packs.PackState.Installed,
                        s.Status(Launcher.Packs.TexturePack.FourK).State == Launcher.Packs.PackState.Installed);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Launcher] Packs HD/4K illisibles : {ex.Message}");
                return (false, false);
            }
        }
    }
}
