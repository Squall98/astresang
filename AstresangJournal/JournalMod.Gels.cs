using System;
using System.Globalization;
using System.Threading;
using AstresangJournal.Noyau;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace AstresangJournal
{
    /// <summary>
    /// Astresang : le journal du client, étape 2 (cahier 11.3) : les gels. Plus de 5 s sans image →
    /// une ligne « GEL » avec la scène et les derniers messages réseau, puis sa durée quand le jeu
    /// repart. Pas de gel sans le focus (Unity n'affiche plus rien), ni pendant la fermeture.
    /// </summary>
    public partial class JournalMod
    {
        private static readonly VeilleGels _veille = new VeilleGels();
        private static Thread _filVeille;
        private static volatile string _scene = "?";
        private static volatile bool _fermetureEnCours;
        private static Il2CppSystem.Action<bool> _surFocus;

        private void BrancherGels()
        {
            try
            {
                bool fond = Application.runInBackground;
                _veille.SansFocusAussi = fond;
                bool focus = Application.isFocused;
                _veille.Focus(focus, DateTime.Now);
                _j.Ligne(Niveaux.Info, Categories.Gel, $"veille des gels : plus de {_veille.Seuil.TotalSeconds:0} s sans image ; focus {(focus ? "oui" : "non")}, jeu en fond {(fond ? "oui" : "non")}");
            }
            catch (Exception ex) { _j.Ligne(Niveaux.Avert, Categories.Journal, "focus de la fenêtre illisible (" + ex.Message + ")"); }

            try
            {
                _surFocus = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<bool>>(new Action<bool>(SurFocus));
                Application.add_focusChanged(_surFocus);
            }
            catch (Exception ex) { _j.Ligne(Niveaux.Avert, Categories.Journal, "Application.focusChanged : non branché (" + ex.Message + ")"); }

            _filVeille = new Thread(Veiller) { IsBackground = true, Name = "AstresangJournal-gels", Priority = System.Threading.ThreadPriority.AboveNormal };
            _filVeille.Start();
        }

        private static void SurFocus(bool focus)
        {
            try
            {
                if (focus == _veille.AFocus) return;
                _veille.Focus(focus, DateTime.Now);
                _j?.Ligne(Niveaux.Info, Categories.Contexte, focus ? "la fenêtre du jeu reprend le focus" : "la fenêtre du jeu perd le focus");
            }
            catch { }
        }

        /// <summary>Fil de veille (.NET seulement) : ne touche jamais un objet IL2CPP ni Unity.</summary>
        private static void Veiller()
        {
            while (true)
            {
                try
                {
                    Thread.Sleep(500);
                    if (_j == null) continue;
                    if (_fermetureEnCours) return;
                    Gel g = _veille.Verifier(DateTime.Now);
                    if (g == null) continue;
                    string s = g.Secondes.ToString("0.0", CultureInfo.InvariantCulture);
                    string charge = g.PendantChargement ? " pendant un chargement" : "";
                    if (!g.Fin)
                    {
                        _j.Entrer(new Entree
                        {
                            Heure = DateTime.Now, Niveau = Niveaux.Gel, Categorie = Categories.Gel, Carte = _j.Carte,
                            Texte = $"le jeu ne répond plus{charge} : aucune image depuis {s} s (dernière à {g.Debut:HH:mm:ss.fff}), scène « {_scene} »",
                            Messages = 20,
                        });
                    }
                    else
                    {
                        double sec = g.Secondes; bool ch = g.PendantChargement;
                        _j.Entrer(new Entree
                        {
                            Heure = DateTime.Now, Niveau = Niveaux.Avert, Categorie = Categories.Gel, Carte = _j.Carte,
                            Texte = $"fin du gel{charge} : {s} s sans image", Messages = -1,
                            Effet = r => r.NoterGel(sec, ch),
                        });
                    }
                }
                catch { /* le fil ne doit jamais mourir */ }
            }
        }
    }
}
