using System;
using System.Globalization;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Objets;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Succes
{
    /// <summary>
    /// Une part de récompense remise jamais deux fois et jamais perdue (étape D1b-135). Avant, le succès
    /// était noté « payé » avant le paiement : un objet refusé ou une coupure au milieu perdait le reste.
    /// </summary>
    /// <remarks>
    /// Chaque remise et sa marque occupent la même transaction. Pour les familiers, il y a une
    /// transaction par unité. Les notifications suivent la validation.
    /// </remarks>
    internal static class PaiementSucces
    {
        internal static string PartObjet(int ligne, int rang)
            => string.Create(CultureInfo.InvariantCulture, $"objet:{ligne}:{rang}");

        internal const string PartGains = "gains";

        /// <summary>Remet ce qui manque. Vrai : la part est entière.</summary>
        internal static async Task<bool> RemettreObjetAsync(MagasinSucces magasin, long personnage, int succes,
                                                            string part, int objet, int quantite,
                                                            string effets, bool empilable, bool regrouper,
                                                            Func<long> prochainUid,
                                                            Func<RegroupementPiles.Arrivee, int, Task> annoncer)
        {
            if (quantite <= 0) return true;
            while (true)
            {
                // L'allocateur d'uid peut lui-même lire la base au premier appel.
                long uid = prochainUid();
                RegroupementPiles.Arrivee arrivee;
                int unites;
                bool finie;
                using (var c = magasin.Ouvrir())
                using (var t = c.BeginTransaction())
                {
                    var etat = Reprendre(c, t, personnage, succes, part, objet, quantite);
                    if (etat.Finie) { t.Commit(); return true; }

                    int manque = quantite - etat.Donne;
                    unites = empilable ? manque : 1;
                    arrivee = RegroupementPiles.DansLeSac(c, t, personnage, uid, objet, unites, effets, regrouper && empilable);
                    finie = unites == manque;
                    MagasinSucces.NoterPart(c, t, personnage, succes, part,
                        new PartDePaiement(etat.Donne + unites, 0, false, finie));
                    t.Commit();
                }
                await annoncer(arrivee, unites);
                if (finie) return true;
            }
        }

        /// <summary>Reprend uniquement les anciennes parts interrompues avant la mise à jour.</summary>
        internal static PartDePaiement Reprendre(MagasinSucces magasin, long personnage, int succes, string part,
                                                 int objet, int quantite)
        {
            var etat = magasin.Part(personnage, succes, part);
            if (!etat.EnCours) return etat;
            using var c = magasin.Ouvrir();
            using var t = c.BeginTransaction();
            etat = Reprendre(c, t, personnage, succes, part, objet, quantite);
            t.Commit();
            return etat;
        }

        private static PartDePaiement Reprendre(SqliteConnection c, SqliteTransaction t, long personnage, int succes,
                                                string part, int objet, int quantite)
        {
            var etat = MagasinSucces.Part(c, t, personnage, succes, part);
            if (!etat.EnCours) return etat;

            long arrive = Math.Clamp(MagasinSucces.Possede(c, t, personnage, objet) - etat.Avant, 0, quantite - etat.Donne);
            int donne = etat.Donne + (int)arrive;
            etat = new PartDePaiement(donne, 0, false, donne >= quantite);
            MagasinSucces.NoterPart(c, t, personnage, succes, part, etat);
            return etat;
        }
    }
}
