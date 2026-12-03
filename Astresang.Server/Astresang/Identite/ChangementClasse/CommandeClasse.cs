using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Identite.ChangementClasse
{
    /// <summary>
    /// <c>.classe &lt;n° ou nom&gt;</c> (étape D1b-295) : le staff change la classe de son personnage, pour essayer le
    /// moteur sans la potion. Même droit que <c>.niveau</c> et <c>.capital</c> (<c>progression.modifier</c>) ; la porte
    /// des commandes le vérifie et note chaque usage au journal du staff. Textes : <c>datos/textes_changement_classe.json</c>.
    /// </summary>
    internal sealed class CommandeClasse : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new CommandeDeclaree(
                new CommandeCatalogue(TextesChangementClasse.Get(TextesChangementClasse.Nom), ".classe",
                    TextesChangementClasse.LesAlias(), CommandHandler.CategorieProgression,
                    TextesChangementClasse.Get(TextesChangementClasse.Syntaxe),
                    TextesChangementClasse.Get(TextesChangementClasse.Description), true, ""),
                Admin.Socle.DroitsStaff.ProgressionModifier, TraiterAsync);
        }

        /// <summary>La classe demandée, ou le texte du refus (sans réseau, testé tel quel).</summary>
        internal static (int Classe, string? Refus) Lire(string? arguments)
        {
            string a = (arguments ?? "").Trim();
            if (a.Length == 0) return (0, TextesChangementClasse.Get(TextesChangementClasse.Usage, TextesChangementClasse.Liste()));
            int classe = TextesChangementClasse.Trouver(a);
            if (classe <= 0 || System.Array.IndexOf(TextesChangementClasse.Classes, classe) < 0)
                return (0, TextesChangementClasse.Get(TextesChangementClasse.Inconnue, a, TextesChangementClasse.Liste()));
            return (classe, null);
        }

        /// <summary>La phrase rendue au staff pour un résultat du service.</summary>
        internal static string Reponse(ResultatChangementClasse r)
        {
            if (r.Fait)
            {
                string texte = TextesChangementClasse.Get(TextesChangementClasse.Fait,
                    TextesChangementClasse.NomDe(r.Ancienne), TextesChangementClasse.NomDe(r.Nouvelle), r.Capital);
                if (r.ObjetsAuSac.Count > 0)
                    texte += " " + TextesChangementClasse.Get(TextesChangementClasse.ObjetsAuSac, r.ObjetsAuSac.Count);
                return texte;
            }
            return r.Refus switch
            {
                "en_combat" => TextesChangementClasse.Get(TextesChangementClasse.EnCombat),
                "meme_classe" => TextesChangementClasse.Get(TextesChangementClasse.MemeClasse, TextesChangementClasse.NomDe(r.Nouvelle)),
                "classe_invalide" => TextesChangementClasse.Get(TextesChangementClasse.Invalide, r.Nouvelle),
                "pas_de_personnage" or "inconnu" => TextesChangementClasse.Get(TextesChangementClasse.PasDePersonnage),
                _ => TextesChangementClasse.Get(TextesChangementClasse.Erreur),
            };
        }

        private static async Task TraiterAsync(ContexteCommande c)
        {
            var (classe, refus) = Lire(c.Arguments);
            if (refus != null)
            {
                await c.Repondre(refus);
                return;
            }
            var r = await ServiceChangementClasse.ChangerAsync(c.Stream, c.Compte, classe);
            await c.Repondre(Reponse(r));
        }
    }
}
