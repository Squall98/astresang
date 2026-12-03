using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.XpGuilde;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Le poids maximal (pods) d'un personnage, calculé en UN seul endroit (étape D1b-86) :
    /// la base, plus tant de pods par point de force (règle officielle : 1000 + 5 × force), plus le
    /// bonus du niveau de sa guilde (<see cref="EffetsNiveauGuilde.BonusPodsDe"/> : 1000 / 2000 / 3000
    /// aux niveaux 5, 12, 19).
    ///
    /// Avant, « 1000 + 5 × force » était recopié dans une vingtaine de fichiers (iun, isf, la
    /// caractéristique 40, l'échange…) et le bonus de guilde n'était ajouté nulle part.
    /// Tout ce qui envoie ou compare un poids maximal passe par ici.
    ///
    /// Réglages : <c>pods.base</c> (1000) et <c>pods.par_force</c> (5) ; repli sur ces valeurs.
    ///
    /// Étape D1b-91 : les pods donnés par l'équipement porté (effet 158 « +pods », panoplies
    /// comprises ; effet 159 « -pods » retiré) s'ajoutent au maximum. Les numéros d'effets sont des
    /// réglages (<c>pods.effets_ajout</c>, <c>pods.effets_retrait</c>). La fiche (caractéristique 40)
    /// garde le maximum SANS l'équipement : l'équipement y voyage à part, dans son champ 7.
    ///
    /// Étape D1b-133 : seul l'ajout voyage vraiment à part. Dans les données du jeu l'effet 159 n'a pas de
    /// caractéristique (0), le champ 7 ne le reçoit donc jamais : le retrait entre dans la valeur de base, et le
    /// total de la fiche redevient celui de la jauge.
    /// </summary>
    public static class PodsPersonnage
    {
        public const string ReglageBase = "pods.base";
        public const string ReglageParForce = "pods.par_force";
        public const string ReglageEffetsAjout = "pods.effets_ajout";
        public const string ReglageEffetsRetrait = "pods.effets_retrait";
        public const string Module = "Pods";

        /// <summary>Repli des effets d'objets (données du jeu : 158 « +pods », 159 « -pods »).</summary>
        public const string EffetsAjoutOfficiels = "158";
        public const string EffetsRetraitOfficiels = "159";

        /// <summary>Valeurs de repli (officielles).</summary>
        public const long BaseOfficielle = 1000;
        public const long ParForceOfficiel = 5;

        /// <summary>Le poids maximal de ce personnage (session donnée), équipement porté compris.</summary>
        public static long Max(SessionState etat)
            => etat == null ? Calculer(0, 0)
                            : Max(etat.TotalStrength, etat.CharacterId, Equipement(etat), etat.CharacterLevel);

        /// <summary>
        /// La valeur de base de la caractéristique 40 de la fiche : le maximum moins ce qui y voyage à part
        /// (champ 7, les pods AJOUTÉS par l'équipement), que le client additionne lui-même. Un « -pods » porté
        /// est donc dedans (étape D1b-133).
        /// </summary>
        public static long MaxSansEquipement(SessionState etat)
            => etat == null ? Calculer(0, 0) : Max(etat) - AjoutsEquipement(etat);

        /// <summary>Les seuls pods ajoutés par l'équipement porté et ses panoplies : le champ 7 de la fiche.</summary>
        public static long AjoutsEquipement(SessionState etat) => Equipement(etat, avecRetraits: false);

        /// <summary>Le même, pour le personnage de la session en cours.</summary>
        public static long MaxSansEquipement() => MaxSansEquipement(SessionContext.State);

        /// <summary>Le poids maximal du personnage de la session en cours.</summary>
        public static long Max() => Max(SessionContext.State);

        /// <summary>
        /// Le poids maximal d'un personnage de cette force (avec le bonus de sa guilde et de son équipement).
        /// Étape D1b-216 : plus les pods de ses niveaux Oméga (<see cref="NiveauxOmega.Pods"/>, 5 par niveau
        /// au-delà du 200) quand son niveau est donné.
        /// </summary>
        public static long Max(long force, long personnage, long bonusEquipement = 0, int niveau = 0)
            => Calculer(force, personnage > 0 ? EffetsNiveauGuilde.BonusPodsDe(personnage) : 0,
                        bonusEquipement: bonusEquipement + NiveauxOmega.Pods(niveau));

        /// <summary>
        /// Le calcul seul : base + par point de force × force + bonus de guilde + équipement.
        /// L'équipement peut retirer (effet « -pods ») ; le total, lui, n'est jamais négatif.
        /// </summary>
        public static long Calculer(long force, long bonusGuilde, long? baseDePods = null, long? parForce = null,
                                    long bonusEquipement = 0)
            => Math.Max(0, Math.Max(0, baseDePods ?? Base()) + Math.Max(0, parForce ?? ParForce()) * Math.Max(0, force)
                           + Math.Max(0, bonusGuilde) + bonusEquipement);

        /// <summary>
        /// Les pods donnés par ce que le personnage porte : chaque effet « ajout » des objets portés
        /// (valeur de la fiche, comme <see cref="Equipment.Bonuses"/>), moins chaque effet « retrait »,
        /// plus les bonus de panoplie de ces mêmes effets. Lu dans l'état de la session donnée, pas
        /// dans la session en cours : on calcule aussi les pods d'un autre (échange, panel).
        /// </summary>
        public static long Equipement(SessionState etat) => Equipement(etat, avecRetraits: true);

        private static long Equipement(SessionState etat, bool avecRetraits)
        {
            if (etat == null) return 0;
            List<Equipment.Item> portes;
            try { portes = etat.EquipmentItems.Values.Where(i => Equipment.IsWorn(i.Position)).ToList(); }
            catch (InvalidOperationException) { return 0; }   // changé pendant la lecture : le prochain envoi corrige
            if (portes.Count == 0) return 0;

            var ajout = Effets(ReglageEffetsAjout, EffetsAjoutOfficiels);
            var retrait = avecRetraits ? Effets(ReglageEffetsRetrait, EffetsRetraitOfficiels) : new HashSet<int>();
            long total = 0;
            foreach (var objet in portes)
                foreach (var effet in objet.Effects)
                    total += Signe(effet.Effect, ajout, retrait) * effet.Sheet;

            try
            {
                foreach (var (effet, valeur) in ItemSets.BonusesFor(portes.Select(i => i.Template)))
                    total += Signe(effet, ajout, retrait) * valeur;
            }
            catch (Exception ex) { Console.WriteLine($"[Pods] Panoplies illisibles : {ex.Message}"); }
            return total;
        }

        private static int Signe(int effet, HashSet<int> ajout, HashSet<int> retrait)
            => ajout.Contains(effet) ? 1 : retrait.Contains(effet) ? -1 : 0;

        /// <summary>Une liste de numéros d'effets (« 158 » ou « 158, 1081 ») lue dans un réglage.</summary>
        internal static HashSet<int> Effets(string cle, string repli)
        {
            string texte;
            try { texte = ReglagesServeur.Valeur(cle); }
            catch { texte = repli; }
            return Lister(texte);
        }

        internal static HashSet<int> Lister(string texte)
        {
            var ids = new HashSet<int>();
            foreach (var morceau in (texte ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                if (int.TryParse(morceau, out int id) && id > 0) ids.Add(id);
            return ids;
        }

        /// <summary>
        /// Le message des pods (<c>iun</c>) de cette session : ce qu'elle porte et ce qu'elle peut porter.
        /// Ce qu'elle porte se lit dans son propre inventaire, même envoyé depuis la connexion d'un autre.
        /// </summary>
        public static byte[] Iun(GameSession session)
        {
            using (SessionContext.Push(session))
                return ConnectionProtocol.Push(Op.Iun, Contenu());
        }

        /// <summary>
        /// Envoie tout de suite à ce joueur son nouveau poids maximal : <c>iun</c> (la jauge du sac)
        /// puis <c>isf</c> (le poids de l'inventaire), comme après un changement de caractéristiques.
        /// Pour ce qui change le maximum sans geste d'inventaire : entrer dans une guilde, la quitter,
        /// en être exclu, la dissoudre (étape D1b-91). Rien si le joueur n'est pas connecté.
        /// </summary>
        public static async Task EnvoyerAsync(GameSession session)
        {
            if (session == null) return;
            byte[] iun, isf;
            long max;
            using (SessionContext.Push(session))
            {
                max = Max();
                iun = ConnectionProtocol.Push(Op.Iun, Contenu());
                isf = Handlers.StatsHandler.BuildIsfPacket();
            }
            Console.WriteLine($"[Pods] Personnage {session.State.CharacterId} : nouveau maximum envoyé ({max}).");
            await session.SendAsync(iun);
            await session.SendAsync(isf);
        }

        /// <summary>Le même, pour un personnage, s'il est en ligne.</summary>
        public static Task EnvoyerAsync(long personnage)
            => personnage > 0 && SessionRegistry.FindByCharacter(personnage) is { } session
                ? EnvoyerAsync(session) : Task.CompletedTask;

        /// <summary>Le corps de <c>iun</c> pour la session en cours.</summary>
        public static byte[] Contenu() => ConnectionProtocol.BuildPods(0, Max());

        private static long Base() => Lire(ReglageBase, BaseOfficielle);
        private static long ParForce() => Lire(ReglageParForce, ParForceOfficiel);

        private static long Lire(string cle, long repli)
        {
            try { return ReglagesServeur.Entier(cle); }
            catch { return repli; }
        }
    }

    /// <summary>Les réglages du poids maximal (étape D1b-86).</summary>
    internal sealed class ReglagesPodsPersonnage : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(PodsPersonnage.ReglageBase, PodsPersonnage.Module,
                "Pods de base de chaque personnage (officiel : 1000), avant la force et le bonus de guilde.",
                PodsPersonnage.BaseOfficielle, 0, 1_000_000);
            yield return Reglage.Nombre(PodsPersonnage.ReglageParForce, PodsPersonnage.Module,
                "Pods gagnés par point de force (officiel : 5).",
                PodsPersonnage.ParForceOfficiel, 0, 1000);
            yield return Reglage.Texte(PodsPersonnage.ReglageEffetsAjout, PodsPersonnage.Module,
                "Effets d'objets qui ajoutent des pods au maximum quand l'objet est porté (numéros séparés par des virgules ; officiel : 158).",
                PodsPersonnage.EffetsAjoutOfficiels);
            yield return Reglage.Texte(PodsPersonnage.ReglageEffetsRetrait, PodsPersonnage.Module,
                "Effets d'objets qui retirent des pods au maximum quand l'objet est porté (numéros séparés par des virgules ; officiel : 159).",
                PodsPersonnage.EffetsRetraitOfficiels);
        }
    }
}
