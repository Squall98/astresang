using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Content;

namespace Astresang.Server.Ajouts.ZonesQuetes
{
    /// <summary>Une zone fermée : une sous-zone, ou une région entière, et ce qu'il faut pour y entrer.</summary>
    public sealed record Verrou(bool Region, int Id, string Condition)
    {
        public override string ToString()
            => (Region ? "r" : "") + Id.ToString(CultureInfo.InvariantCulture) + ":" + Condition;
    }

    /// <summary>Où tombe une carte : sa sous-zone et sa région (0 = inconnue).</summary>
    public readonly record struct Lieu(int SousZone, int Region);

    /// <summary>La réponse de la garde : ouvert, ou fermé par ce verrou.</summary>
    public sealed record Verdict(bool Ouvert, Verrou? Ferme = null, string Note = "")
    {
        public static readonly Verdict Libre = new(true);
    }

    /// <summary>
    /// Le cœur des zones fermées, sans rien de la session : lire la liste du réglage, et juger un
    /// passage d'une carte à une autre (étape D1b-09). La session est ajoutée par <see cref="GardeZones"/>.
    /// </summary>
    public static class VerrousDeZones
    {
        /// <summary>
        /// Les lettres que le serveur sait vraiment répondre (<see cref="ConditionsDuButin"/>) : une
        /// condition avec une autre lettre est refusée à l'écriture plutôt que d'être « inconnue » en jeu.
        /// </summary>
        public static readonly IReadOnlySet<string> LettresComprises = new HashSet<string>(StringComparer.Ordinal)
        {
            "PL", "Pm", "PB", "PZ", "PO", "Pj", "PJ", "Qa", "Qs", "Qf", "Qc", "Qo", "OA",
        };

        /// <summary>Lit la liste ; les entrées illisibles sont dites dans <paramref name="erreur"/>.</summary>
        public static bool Lire(string? texte, out List<Verrou> verrous, out string erreur)
        {
            verrous = new List<Verrou>();
            erreur = "";
            if (string.IsNullOrWhiteSpace(texte)) return true;

            foreach (string brute in texte.Split(';'))
            {
                string entree = brute.Trim();
                if (entree.Length == 0) continue;

                int deuxPoints = entree.IndexOf(':');
                if (deuxPoints <= 0 || deuxPoints == entree.Length - 1)
                {
                    erreur = $"« {entree} » : il manque « zone:condition »";
                    return false;
                }

                string zone = entree.Substring(0, deuxPoints).Trim();
                string condition = new string(entree.Substring(deuxPoints + 1).Where(c => !char.IsWhiteSpace(c)).ToArray());

                bool region = zone.StartsWith("r", StringComparison.OrdinalIgnoreCase);
                string chiffres = region ? zone.Substring(1).Trim() : zone;
                if (!int.TryParse(chiffres, NumberStyles.None, CultureInfo.InvariantCulture, out int id) || id <= 0)
                {
                    erreur = $"« {zone} » n'est pas un numéro de sous-zone (ou « r » et un numéro de région)";
                    return false;
                }

                if (!Comprise(condition))
                {
                    erreur = $"« {condition} » : condition que le serveur ne sait pas lire";
                    return false;
                }

                verrous.Add(new Verrou(region, id, condition));
            }
            return true;
        }

        /// <summary>Le vérificateur du réglage : remet la liste en forme, ou null si elle ne va pas.</summary>
        public static string? Normaliser(string texte)
            => Lire(texte, out var verrous, out _) ? string.Join(" ; ", verrous.Select(v => v.ToString())) : null;

        /// <summary>
        /// Une condition que le serveur saura juger : chaque lettre connue, chaque argument un nombre,
        /// et la phrase entière lue jusqu'au bout.
        /// </summary>
        public static bool Comprise(string condition)
        {
            if (string.IsNullOrWhiteSpace(condition)) return false;
            return Criterion.Evaluate(condition, c =>
                LettresComprises.Contains(c.Code) && c.Args.Count > 0 &&
                c.Args.All(a => long.TryParse(a, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                    ? Answer.True
                    : Answer.Unknown) == Answer.True;
        }

        /// <summary>Le verrou vaut-il pour ce lieu ?</summary>
        public static bool Couvre(Verrou v, Lieu lieu)
            => v.Region ? lieu.Region != 0 && lieu.Region == v.Id : lieu.SousZone != 0 && lieu.SousZone == v.Id;

        /// <summary>
        /// Peut-on passer de <paramref name="depuis"/> à <paramref name="vers"/> ?
        ///
        /// Trois règles, dans cet ordre :
        ///   1. un verrou qui couvre aussi la carte d'où l'on part ne compte pas : on est déjà dedans
        ///      (on se promène dans une zone fermée où l'on a pu entrer avant qu'elle ferme) ;
        ///   2. un verrou dont la condition n'est pas remplie ferme le passage ;
        ///   3. sauf si l'on est soi-même dans une zone fermée pour soi : on ne bloque jamais quelqu'un
        ///      dans une zone d'où il ne pourrait plus sortir (fermée après son arrivée, ou staff).
        /// Une condition « inconnue » ferme : le staff a voulu fermer, et la liste refuse déjà les
        /// lettres que le serveur ne comprend pas.
        /// </summary>
        public static Verdict Juger(Lieu depuis, Lieu vers, IReadOnlyList<Verrou> verrous,
                                    Criterion.Resolver repondre)
        {
            if (verrous.Count == 0) return Verdict.Libre;

            Verrou? ferme = null;
            foreach (var v in verrous)
            {
                if (!Couvre(v, vers) || Couvre(v, depuis)) continue;
                if (Criterion.Evaluate(v.Condition, repondre) == Answer.True) continue;
                ferme = v;
                break;
            }
            if (ferme == null) return Verdict.Libre;

            foreach (var v in verrous)
            {
                if (!Couvre(v, depuis)) continue;
                if (Criterion.Evaluate(v.Condition, repondre) != Answer.True)
                    return new Verdict(true, null, $"parti d'une zone fermée pour lui ({v}) : laissé passer");
            }

            return new Verdict(false, ferme);
        }

        /// <summary>Les quêtes à finir qu'une condition nomme (« Qf=489 »), pour le dire au joueur.</summary>
        public static List<int> QuetesAFinir(string condition)
        {
            var quetes = new List<int>();
            Criterion.Evaluate(condition, c =>
            {
                if ((c.Code == "Qf" || c.Code == "Qc") && c.Operator == '=' && c.Value > 0 && !quetes.Contains((int)c.Value))
                    quetes.Add((int)c.Value);
                return Answer.True;
            });
            return quetes;
        }

        /// <summary>Le niveau minimum qu'une condition demande (« PL>59 » = 60), ou 0.</summary>
        public static int NiveauDemande(string condition)
        {
            int niveau = 0;
            Criterion.Evaluate(condition, c =>
            {
                if (c.Code == "PL" && c.Operator == '>') niveau = Math.Max(niveau, (int)c.Value + 1);
                if (c.Code == "PL" && c.Operator == '=') niveau = Math.Max(niveau, (int)c.Value);
                return Answer.True;
            });
            return niveau;
        }
    }
}
