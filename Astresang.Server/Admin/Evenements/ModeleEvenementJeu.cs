using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;

namespace Astresang.Server.Admin.Evenements
{
    /// <summary>
    /// Le modèle « événement du jeu » du socle des événements (étape D1b-272) : programmé dans le panel comme le bonus de
    /// taux, il ouvre un événement du jeu (<see cref="EvenementsDuJeu"/>) pendant sa durée, en dehors de son calendrier, puis le
    /// rend à son calendrier. Les annonces du socle (compte à rebours, Discord) le suivent comme les autres.
    /// </summary>
    public sealed class ModeleEvenementJeu : IModeleEvenement
    {
        public const string CleModele = "evenement_jeu";
        public const string Champ = "evenement";

        public string Cle => CleModele;
        public string Droit => "evenements.gerer";
        public bool UnSeulALaFois => false;

        public string Nom(string? langue) => TextesEvenements.Get(langue, "modele.evenement_jeu.nom");
        public string Description(string? langue) => TextesEvenements.Get(langue, "modele.evenement_jeu.description");
        public string TitreParDefaut(string? langue) => TextesEvenements.Get(langue, "modele.evenement_jeu.titre");

        public IReadOnlyList<ChampModele> Champs()
            => new[] { new ChampModele(Champ, TextesEvenements.Fr("evenement_jeu.champ.evenement"), "texte",
                                       EvenementsDuJeu.Catalogue.FirstOrDefault()?.Cle ?? "vulkania", 0, 0,
                                       string.Join(", ", EvenementsDuJeu.Catalogue.Select(e => e.Cle))) };

        public (Dictionary<string, string>? Propres, string Erreur) Verifier(IReadOnlyDictionary<string, string> parametres)
        {
            string cle = parametres.TryGetValue(Champ, out var v) ? v.Trim() : "";
            var e = EvenementsDuJeu.Trouver(cle);
            if (e == null)
                return (null, TextesEvenements.Fr("evenement_jeu.inconnu", cle, string.Join(", ", EvenementsDuJeu.Catalogue.Select(x => x.Cle))));
            return (new Dictionary<string, string>(StringComparer.Ordinal) { [Champ] = e.Cle }, "");
        }

        public string Resume(string? langue, IReadOnlyDictionary<string, string> parametres)
        {
            var e = EvenementsDuJeu.Trouver(parametres.TryGetValue(Champ, out var v) ? v : "");
            return TextesEvenements.Get(langue, "evenement_jeu.resume", e?.Nom(langue) ?? v ?? "");
        }

        public void Commencer(EvenementServeur e, DateTime maintenantUtc, string qui)
        {
            string erreur = EvenementsDuJeu.Forcer(e.LesParametres().GetValueOrDefault(Champ), "ouvrir", qui, $"événement n° {e.Id}");
            if (erreur.Length > 0) Console.WriteLine($"[Événements] N° {e.Id} : {erreur}");
        }

        public void Terminer(EvenementServeur e, DateTime maintenantUtc, string qui)
        {
            string erreur = EvenementsDuJeu.Forcer(e.LesParametres().GetValueOrDefault(Champ), "auto", qui, $"fin de l'événement n° {e.Id}");
            if (erreur.Length > 0) Console.WriteLine($"[Événements] N° {e.Id} : {erreur}");
        }
    }

    /// <summary>
    /// <c>.evenement [ouvrir|fermer|auto] &lt;clé&gt;</c> (étape D1b-272) : sans rien, l'état de chaque événement du jeu ; ouvrir
    /// ou fermer force l'état (annonce et renvoi tout de suite) ; auto le rend à son calendrier.
    /// </summary>
    internal sealed class CommandeEvenement : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new(new CommandeCatalogue(".evenement", ".evenement", [".event"], CommandHandler.CategorieServeur,
                ".evenement [ouvrir|fermer|auto] <clé>", "État des événements du jeu (Vulkania, saisons d'Osavora) ; ouvrir ou fermer l'un d'eux, ou le rendre à son calendrier.",
                false, ""), "evenements.gerer", TraiterAsync);
        }

        internal static async Task TraiterAsync(ContexteCommande c)
        {
            var mots = c.Arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (mots.Length == 0)
            {
                await c.Repondre(Liste(c.Langue));
                return;
            }
            if (mots.Length != 2)
            {
                await c.Repondre(TextesEvenements.Get(c.Langue, "evenement_jeu.cmd.aide"));
                return;
            }
            string qui = SessionContext.Actual?.State.CharacterName is { Length: > 0 } nom ? nom : $"compte {c.Compte}";
            string erreur = await EvenementsDuJeu.ChangerAsync(mots[1], mots[0], qui);
            if (erreur.Length > 0)
            {
                await c.Repondre(TextesEvenements.Get(c.Langue, "evenement_jeu.cmd.refus", erreur));
                return;
            }
            var e = EvenementsDuJeu.Trouver(mots[1])!;
            await c.Repondre(Ligne(c.Langue, e));
            if (!EvenementsDuJeu.Actif) await c.Repondre(TextesEvenements.Get(c.Langue, "evenement_jeu.cmd.coupe"));
        }

        internal static string Liste(string? langue)
        {
            var lignes = new List<string> { TextesEvenements.Get(langue, "evenement_jeu.cmd.aide") };
            lignes.AddRange(EvenementsDuJeu.Catalogue.Select(e => Ligne(langue, e)));
            if (!EvenementsDuJeu.Actif) lignes.Add(TextesEvenements.Get(langue, "evenement_jeu.cmd.coupe"));
            return string.Join("\n", lignes);
        }

        internal static string Ligne(string? langue, EvenementJeu e)
        {
            var etat = EvenementsDuJeu.Etat(e, ServiceEvenements.Maintenant);
            return TextesEvenements.Get(langue, "evenement_jeu.cmd.ligne", e.Nom(langue), e.Cle,
                TextesEvenements.Get(langue, etat.Ouvert ? "evenement_jeu.cmd.ouvert" : "evenement_jeu.cmd.ferme"),
                etat.Force ? TextesEvenements.Get(langue, "evenement_jeu.cmd.par_staff")
                           : TextesEvenements.Get(langue, "evenement_jeu.cmd.par_calendrier", etat.Calendrier.Length == 0 ? "jamais" : etat.Calendrier));
        }
    }
}
