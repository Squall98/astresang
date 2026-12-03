using System;
using System.Linq;
using System.Collections.Generic;
using Astresang.Server.Reglages;
using Astresang.World.Content;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Ce qu'une condition de butin demande à savoir, sur le joueur et sur ce combat.
    /// </summary>
    public interface IFaitsDuButin
    {
        int Niveau { get; }

        /// <summary>La carte d'où le combat est parti.</summary>
        long Carte { get; }

        int SousZone { get; }

        /// <summary>Le monstre qui lâche est-il un boss (le bit de valeur 4 de ses m_flags) ?</summary>
        bool MonstreBoss { get; }

        bool IssuDUnePierreDAme => false;

        /// <summary>Combien il en a dans son sac, ce qu'il vient de gagner dans ce combat compris.</summary>
        int Quantite(int objet);

        bool QueteFinie(int quete);

        bool QueteEnCours(int quete);

        bool ObjectifFait(int objectif);

        /// <summary>L'objectif attend-il d'être fait, là, à l'étape en cours de sa quête ?</summary>
        bool ObjectifOuvert(int objectif);

        bool SuccesObtenu(int succes);

        int NiveauMetier(int metier);

        /// <summary>Étape D1b-287 : a-t-il l'altération (critère HA) ? Par défaut, le personnage de la session servie.</summary>
        bool? AAlteration(int alteration) => ConditionsDuButin.AlterationDuJoueur?.Invoke(alteration);

        /// <summary>Étape D1b-287 : a-t-il l'état (critère HS) ? Null : on ne sait pas (hors combat).</summary>
        bool? AEtat(int etat) => null;

        /// <summary>A-t-il une arme de chasse en main (effet 795) ?</summary>
        bool ArmeDeChasse { get; }
    }

    /// <summary>
    /// Les conditions de butin, dans la langue du client : ce que le serveur sait répondre, et rien de plus.
    /// Ce qu'il ne sait pas reste « inconnu », et une ligne inconnue ne tombe pas (étape D1a-24).
    /// </summary>
    /// <remarks>
    /// Mesuré sur les 22 734 lignes de world.db, pas supposé :
    /// <list type="bullet">
    /// <item><c>Mt</c> : 1 sur un boss, 0 sur un autre monstre. 419 monstres sur 424 suivent le bit « boss » de leurs
    /// m_flags, et un monstre n'a presque jamais les deux valeurs.</item>
    /// <item><c>Ms</c> : le client a un <c>SoulStoneCriterion</c> ; seule la valeur 0 existe, sur tout ce qui ne doit pas
    /// tomber d'un combat lancé par une âme.</item>
    /// <item><c>Sc</c> : un critère fixé côté Ankama (événements). <c>Sc!629</c> garde 3 854 lignes d'équipement : hors
    /// événement, vrai. <c>Sc=…</c> (Halouine, Nowel…) : inconnu, donc pas de butin d'événement.</item>
    /// <item><c>ST</c>, <c>SC</c> : le type et la communauté du serveur : un serveur classique, 0. Les coefficients
    /// <c>specificDropCoefficient</c> sont tous <c>ST=2</c> : ils ne s'appliquent pas ici.</item>
    /// <item><c>PZ</c> : abonné. Astresang n'a pas d'abonnement : tout le monde l'est.</item>
    /// <item><c>Qo</c> : <c>&gt;</c> objectif fait, <c>&lt;</c> pas encore fait, <c>=</c> ouvert, <c>!</c> pas ouvert :
    /// <c>Qo&gt;4096&amp;Qo&lt;4098</c> veut dire « on en est au 4097 ».</item>
    /// <item><c>Qs</c> : quête commencée, toujours avec un test d'objectif ou d'objet derrière : lue comme en cours.</item>
    /// </list>
    /// <c>HA</c> (altération) et <c>HS</c> (état du combattant) : lus depuis l'étape D1b-287.
    /// Restent inconnus : <c>Sv</c>, <c>DD</c>, <c>WE</c>, <c>OO</c>, les dates et le reste.
    /// </remarks>
    public static class ConditionsDuButin
    {
        /// <summary>Étape D1b-287 : la réponse à « HA » pour le personnage servi ; posée par le module des altérations.</summary>
        public static Func<int, bool?>? AlterationDuJoueur { get; set; }

        public static Answer Repondre(Condition c, IFaitsDuButin f)
        {
            switch (c.Code)
            {
                case "PL": return Criterion.Compare(c.Operator, f.Niveau, c.Value);
                case "Pm": return Criterion.Compare(c.Operator, f.Carte, c.Value);
                case "PB": return Criterion.Compare(c.Operator, f.SousZone, c.Value);
                case "Mt": return Criterion.Compare(c.Operator, f.MonstreBoss ? 1 : 0, c.Value);
                case "Ms": return Criterion.Compare(c.Operator, f.IssuDUnePierreDAme ? 1 : 0, c.Value);
                case "ST": return Criterion.Compare(c.Operator, 0, c.Value);
                case "SC": return Criterion.Compare(c.Operator, 0, c.Value);
                case "PZ": return Criterion.Compare(c.Operator, 1, c.Value);
                case "Sc": return c.Operator == '!' ? Answer.True : Answer.Unknown;
                case "CU": return Criterion.Compare(c.Operator, f.ArmeDeChasse ? 1 : 0, c.Value);

                case "PO": return Objet(c, f);
                case "Pj": return Metier(c, f);
                case "PJ":
                    return Nombre(c, 0, out int metier)
                        ? Vrai(f.NiveauMetier(metier) > 0, c.Operator)
                        : Answer.Unknown;

                case "Qa":
                case "Qs":
                    return Nombre(c, 0, out int enCours) ? Vrai(f.QueteEnCours(enCours), c.Operator) : Answer.Unknown;
                case "Qf":
                case "Qc":
                    return Nombre(c, 0, out int finie) ? Vrai(f.QueteFinie(finie), c.Operator) : Answer.Unknown;
                case "OA":
                    return Nombre(c, 0, out int succes) ? Vrai(f.SuccesObtenu(succes), c.Operator) : Answer.Unknown;
                case "Qo": return Objectif(c, f);

                // Étape D1b-287 : HA = le personnage a l'altération n ; HS = il a l'état n (sur son combattant, à la
                // fin du combat ; inconnu hors combat, comme avant). D1b-274 : les modules (anomalies : HA 50-52,
                // HS 3383-3385) répondent d'abord à leurs propres valeurs.
                case "HA":
                    {
                        var m = EnPlus(c, f);
                        if (m != Answer.Unknown) return m;
                        return Nombre(c, 0, out int alteration) && f.AAlteration(alteration) is bool a ? Vrai(a, c.Operator) : Answer.Unknown;
                    }
                case "HS":
                    {
                        var m = EnPlus(c, f);
                        if (m != Answer.Unknown) return m;
                        return Nombre(c, 0, out int etat) && f.AEtat(etat) is bool e ? Vrai(e, c.Operator) : Answer.Unknown;
                    }

                default: return EnPlus(c, f);
            }
        }

        // D1b-274 : les modules répondent à leurs propres codes (Az, HA, HS des anomalies) sans toucher à ce switch.
        private static Func<Condition, IFaitsDuButin, Answer>[] _enPlus = Array.Empty<Func<Condition, IFaitsDuButin, Answer>>();
        private static readonly object _verrouEnPlus = new();

        /// <summary>Ajoute des réponses : la première qui ne dit pas « inconnu » l'emporte.</summary>
        public static void AjouterReponses(Func<Condition, IFaitsDuButin, Answer> reponses)
        {
            lock (_verrouEnPlus) _enPlus = _enPlus.Append(reponses).ToArray();
        }

        private static Answer EnPlus(Condition c, IFaitsDuButin f)
        {
            foreach (var r in _enPlus)
            {
                var a = r(c, f);
                if (a != Answer.Unknown) return a;
            }
            return Answer.Unknown;
        }

        /// <summary>
        /// <c>PO=7</c> en a, <c>PO!7</c> n'en a pas, <c>PO&lt;7,10</c> en a moins de 10, <c>PO&gt;7,0</c> en a plus de 0.
        /// </summary>
        private static Answer Objet(Condition c, IFaitsDuButin f)
        {
            if (!Nombre(c, 0, out int objet)) return Answer.Unknown;
            int quantite = f.Quantite(objet);
            if (c.Args.Count >= 2) return Nombre(c, 1, out int seuil) ? Criterion.Compare(c.Operator, quantite, seuil) : Answer.Unknown;
            return c.Operator switch
            {
                '=' or '>' => quantite > 0 ? Answer.True : Answer.False,
                '!' or '<' => quantite > 0 ? Answer.False : Answer.True,
                _ => Answer.Unknown,
            };
        }

        /// <summary><c>Pj&gt;41,9</c> : le métier 41 au-dessus du niveau 9.</summary>
        private static Answer Metier(Condition c, IFaitsDuButin f)
        {
            if (c.Args.Count < 2 || !Nombre(c, 0, out int metier) || !Nombre(c, 1, out int niveau)) return Answer.Unknown;
            return Criterion.Compare(c.Operator, f.NiveauMetier(metier), niveau);
        }

        private static Answer Objectif(Condition c, IFaitsDuButin f)
        {
            if (!Nombre(c, 0, out int objectif)) return Answer.Unknown;
            return c.Operator switch
            {
                '>' => f.ObjectifFait(objectif) ? Answer.True : Answer.False,
                '<' => f.ObjectifFait(objectif) ? Answer.False : Answer.True,
                '=' => f.ObjectifOuvert(objectif) ? Answer.True : Answer.False,
                '!' => f.ObjectifOuvert(objectif) ? Answer.False : Answer.True,
                _ => Answer.Unknown,
            };
        }

        private static Answer Vrai(bool oui, char operateur) => operateur switch
        {
            '=' => oui ? Answer.True : Answer.False,
            '!' => oui ? Answer.False : Answer.True,
            _ => Answer.Unknown,
        };

        private static bool Nombre(Condition c, int rang, out int valeur)
        {
            valeur = 0;
            return rang < c.Args.Count && int.TryParse(c.Args[rang], out valeur);
        }
    }

    /// <summary>
    /// Le tirage du butin : une chance par ligne et par monstre, sans rien de la session, pour que le banc de tirage
    /// tourne sur tous les monstres avec le même code que le jeu (étape D1a-24).
    /// </summary>
    public static class TirageButin
    {
        /// <summary>
        /// La chance finale : taux de base × prospection / 100 × taux du serveur, 100 % au plus.
        /// Une ligne « sans modificateur » (équipements, fragments de carte) ignore la prospection, comme chez Ankama,
        /// mais garde le ×1,5 : c'est un taux global, jamais par type d'objet [S4.2].
        /// </summary>
        public static double Chance(RegistreTaux registre, MonsterDrop ligne, ContexteTaux taux, int prospection)
        {
            double base100 = ligne.SansProspection ? ligne.PercentDrop : ligne.PercentDrop * prospection / 100.0;
            return registre.Chance(GainTaux.Butin, taux, base100);
        }

        /// <summary>
        /// Tire une table pour un monstre. <paramref name="de"/> rend un nombre de 0 à 100.
        /// Une ligne peut avoir une limite par joueur et par combat (le champ count : 1 sur les objets de quête).
        /// </summary>
        /// <param name="alteration">Étape D1b-287 : ce qui donne l'altération d'une ligne qui tombe (objet -1 du client) ;
        /// sans lui (percepteur, banc), ces lignes ne se tirent pas.</param>
        public static void Tirer(IEnumerable<MonsterDrop> table, Func<MonsterDrop, bool> recoit,
                                 Func<MonsterDrop, double> chance, Func<double> de, Dictionary<int, int> butin,
                                 Action<MonsterDrop>? alteration = null)
        {
            var donnees = new HashSet<int>();
            foreach (var ligne in table)
            {
                if (ligne.AlterationId > 0)
                {
                    // Une fois par combat et par joueur, comme une ligne d'objet limitée à 1.
                    if (alteration == null || donnees.Contains(ligne.AlterationId) || !recoit(ligne)) continue;
                    if (de() >= chance(ligne)) continue;
                    donnees.Add(ligne.AlterationId);
                    alteration(ligne);
                    continue;
                }
                if (ligne.ObjectId <= 0) continue;
                butin.TryGetValue(ligne.ObjectId, out int deja);
                if (ligne.Limite > 0 && deja >= ligne.Limite) continue;
                if (!recoit(ligne)) continue;
                if (de() >= chance(ligne)) continue;
                butin[ligne.ObjectId] = deja + 1;
            }
        }
    }

    /// <summary>Les interrupteurs du butin, pour revenir en arrière sans toucher au code.</summary>
    internal sealed class ReglagesButin : IDeclareReglages
    {
        internal const string CleProspection = "butin.prospection.active";
        internal const string CleConditions = "butin.lignes_sous_condition.actives";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(CleProspection, "Butin",
                "La prospection du joueur multiplie les chances de butin (éteint : tout le monde à 100).", true);
            yield return Reglage.OuiNon(CleConditions, "Butin",
                "Les lignes de butin à condition tombent : équipements, objets de quête, viandes du chasseur (éteint : seules les lignes sans condition).", true);
        }
    }
}
