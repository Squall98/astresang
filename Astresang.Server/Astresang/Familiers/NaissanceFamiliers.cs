using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Familiers
{
    /// <summary>
    /// Les familiers neufs au niveau de départ (étape D1b-68, décisions S5.34 et DV.105) : un familier ou
    /// montilier évolutif qui vient d'être créé pour un joueur (butin, achat au PNJ, fabrication,
    /// récompense, loterie : tout ce qui passe par <see cref="Accroches.ObjetAjoute"/>) est réécrit au
    /// niveau <c>familiers.niveau_depart</c> (0 au départ, comme l'officiel : il monte ensuite avec l'XP).
    /// </summary>
    /// <remarks>
    /// Les familiers déjà possédés ne changent pas : rien ne relit la base, seule une ligne qui vient de
    /// naître est touchée (une pile qui grossit garde ses effets), et un objet qui porte déjà son niveau
    /// ou son XP (2821/2819) n'est jamais réécrit. Ce qui déplace un objet existant (banque, échange,
    /// HDV, coffre de guilde, havre-sac) n'annonce pas d'objet ajouté : un familier complet échangé reste
    /// complet. La base est réécrite tout de suite ; la mémoire de la session et ce qui part au client
    /// prennent les mêmes effets par <see cref="EffetsEnMemoire"/> (appelé par <c>Equipment.Add</c>).
    /// </remarks>
    public static class NaissanceFamiliers
    {
        /// <summary>Les tests passent leur propre base (null : world.db du serveur).</summary>
        internal static string? ConnexionPourTests { get; set; }

        /// <summary>Les effets réécrits en base, en attente de la mémoire de la session (uid → effets).</summary>
        private static readonly ConcurrentDictionary<long, string> EnAttente = new();

        /// <summary>Au-delà, la plus ancienne attente est oubliée (un objet créé hors session n'est jamais lu).</summary>
        private const int AttentesMax = 4096;

        /// <summary>Ce qu'il faut savoir d'une ligne de <c>CharacterItems</c> qui vient d'être écrite.</summary>
        internal readonly record struct Ligne(int Quantite, string? Effets);

        /// <summary>Ce que la naissance a décidé (pour le journal et les tests).</summary>
        internal readonly record struct Decision(bool Reecrit, string Raison, string? Effets);

        /// <summary>
        /// La règle, sans base : la ligne qui vient d'arriver est-elle un familier neuf à mettre au niveau
        /// de départ, et avec quels effets ?
        /// </summary>
        /// <param name="ajout">L'annonce (personnage, uid, modèle, quantité arrivée).</param>
        /// <param name="ligne">La ligne en base après l'ajout (null : introuvable).</param>
        /// <param name="type">Le type du modèle (18 familier, 121 montilier), null s'il est inconnu.</param>
        /// <param name="effetsModele">Les effets du modèle, pour une ligne écrite sans effets (butin).</param>
        internal static Decision Decider(ObjetAjoute ajout, Ligne? ligne, int? type, Func<string?> effetsModele,
                                         ReglesFamiliers regles)
        {
            if (regles.NiveauDepart >= ReglesFamiliers.NiveauMax) return new(false, "réglage : complet", null);
            if (type == null || !ReglesFamiliers.EstEvolutif(ajout.Gid, type.Value)) return new(false, "pas évolutif", null);
            if (ligne == null) return new(false, "ligne introuvable", null);
            // Une pile qui grossit (le même modèle déjà dans le sac) : ce n'est pas un objet neuf.
            if (ligne.Value.Quantite != ajout.Quantite) return new(false, "pile existante", null);

            var effets = Equipment.ParseEffects(ligne.Value.Effets);
            if (effets.Count == 0) effets = Equipment.ParseEffects(effetsModele());
            var neufs = regles.EffetsNeuf(ajout.Gid, type.Value, effets);
            if (neufs == null) return new(false, "niveau déjà écrit", null);
            return new(true, "neuf", Forgemagic.Serialize(neufs));
        }

        /// <summary>Accroches.ObjetAjoute : la base d'abord, la mémoire ensuite (<see cref="EffetsEnMemoire"/>).</summary>
        internal static void SurObjetAjoute(ObjetAjoute ajout)
        {
            var regles = ReglagesFamiliers.Actuelles();
            if (regles.NiveauDepart >= ReglesFamiliers.NiveauMax) return;
            // Le modèle d'abord (en mémoire) : la plupart des objets ne sont pas des familiers.
            if (DonneesFamiliers.ProgressionsDe(ajout.Gid).Count == 0) return;

            using var c = new SqliteConnection(ConnexionPourTests ?? DatabaseManager.WorldConnectionString);
            c.Open();
            var d = Decider(ajout, LireLigne(c, ajout), TypeDe(ajout.Gid),
                            () => DatabaseManager.TryGetItemTemplateEffects(ajout.Gid, out string e) ? e : null, regles);
            if (!d.Reecrit)
            {
                if (d.Raison == "pile existante")
                    Console.WriteLine($"[Familiers] Familier {ajout.Gid} (objet {ajout.Uid}) ajouté à une pile du personnage {ajout.Personnage} : gardé tel quel.");
                return;
            }

            var maj = c.CreateCommand();
            maj.CommandText = "UPDATE CharacterItems SET Effects = $e WHERE Uid = $u AND CharacterId = $p;";
            maj.Parameters.AddWithValue("$e", d.Effets);
            maj.Parameters.AddWithValue("$u", ajout.Uid);
            maj.Parameters.AddWithValue("$p", ajout.Personnage);
            if (maj.ExecuteNonQuery() == 0) return;

            Retenir(ajout.Uid, d.Effets!);
            Console.WriteLine($"[Familiers] Familier neuf {ajout.Gid} (objet {ajout.Uid}) du personnage {ajout.Personnage} : niveau {Math.Clamp(regles.NiveauDepart, 0, ReglesFamiliers.NiveauMax)}.");
        }

        /// <summary>
        /// Les effets à garder en mémoire pour un objet qui arrive : ceux du familier neuf si la base vient
        /// d'être réécrite pour lui (l'attente est alors levée), sinon ceux qu'on donne.
        /// </summary>
        public static string? EffetsEnMemoire(long uid, string? effets)
            => EnAttente.TryRemove(uid, out var neufs) ? neufs : effets;

        /// <summary>Comme <see cref="EffetsEnMemoire"/>, sans lever l'attente (pour ce qui part au client avant).</summary>
        public static string? EffetsAJour(long uid, string? effets)
            => EnAttente.TryGetValue(uid, out var neufs) ? neufs : effets;

        internal static void Retenir(long uid, string effets)
        {
            if (EnAttente.Count >= AttentesMax)
            {
                foreach (var vieux in EnAttente.Keys.OrderBy(k => k).Take(EnAttente.Count - AttentesMax + 1).ToList())
                    EnAttente.TryRemove(vieux, out _);
            }
            EnAttente[uid] = effets;
        }

        private static Ligne? LireLigne(SqliteConnection c, ObjetAjoute ajout)
        {
            var q = c.CreateCommand();
            q.CommandText = "SELECT Quantity, Effects FROM CharacterItems WHERE Uid = $u AND CharacterId = $p;";
            q.Parameters.AddWithValue("$u", ajout.Uid);
            q.Parameters.AddWithValue("$p", ajout.Personnage);
            using var r = q.ExecuteReader();
            if (!r.Read()) return null;
            return new Ligne(r.IsDBNull(0) ? 1 : r.GetInt32(0), r.IsDBNull(1) ? null : r.GetString(1));
        }

        /// <summary>
        /// Les effets d'un familier neuf donné hors de toute session (panel du staff, personnage déconnecté :
        /// aucune annonce <see cref="Accroches.ObjetAjoute"/>), au niveau de départ (étape D1b-80) ; null s'il
        /// n'y a rien à changer (objet ordinaire, réglage à 100, niveau déjà écrit).
        /// </summary>
        public static string? EffetsNeufs(int gid, string? effets, ReglesFamiliers? regles = null)
        {
            if (DonneesFamiliers.ProgressionsDe(gid).Count == 0) return null;
            var type = TypeDe(gid);
            if (type == null) return null;
            var neufs = (regles ?? ReglagesFamiliers.Actuelles()).EffetsNeuf(gid, type.Value, Equipment.ParseEffects(effets));
            return neufs == null ? null : Forgemagic.Serialize(neufs);
        }

        /// <summary>Le type du modèle ; pour les tests, une table donnée remplace la base.</summary>
        internal static Func<int, int?>? TypePourTests { get; set; }

        private static int? TypeDe(int gid)
        {
            if (TypePourTests != null) return TypePourTests(gid);
            try { return Forgemagic.TemplateOf(gid)?.Type; }
            catch { return null; }
        }
    }
}
