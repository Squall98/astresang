using System;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Alignements
{
    internal static class DialoguesAlignement
    {
        internal sealed record Ligne(long Phrase, params long[] Reponses);

        internal static Ligne? Ouvrir(SessionState etat, int pnj, long carte)
        {
            var data = ServiceAlignement.Donnees;
            if (data == null || etat.IsInFight) return null;
            int camp = etat.Alignement.Camp;
            var milice = data.Milices.FirstOrDefault(m => m.Pnj == pnj && m.Carte == carte);
            if (milice != null)
            {
                if (camp == 0)
                {
                    bool aLesArmes = Equipment.All.Where(i => i.Template == milice.Objet && i.Position == Equipment.Bag)
                        .Sum(i => (long)i.Quantity) >= milice.Quantite;
                    return aLesArmes
                        ? new(milice.Recrutement, milice.Donner, milice.Partir)
                        : new(milice.Recrutement, milice.Partir);
                }
                if (camp != milice.Camp) return new(milice.Refus, milice.Partir);
                return null;
            }

            if (data.Resiliation is { } bureau && pnj == bureau.Pnj && carte == bureau.Carte)
            {
                if (camp == 0) return new(bureau.Entree, bureau.Partir);
                return PeutChanger(etat) ? new(bureau.Entree, bureau.Demander, bureau.Partir)
                    : new(bureau.Delai, bureau.Partir);
            }

            if (data.Mutation is { } mutation && pnj == mutation.Pnj && carte == mutation.Carte)
            {
                var vers = VersCampMinoritaire(mutation, camp);
                if (vers == null) return new(mutation.Refus, mutation.Partir);
                return PeutChanger(etat) ? new(mutation.Entree, vers.Demander, mutation.Partir)
                    : new(mutation.Delai, mutation.Partir);
            }
            return null;
        }

        internal static async Task<Ligne?> RepondreAsync(NetworkStream stream, SessionState etat, long reponse)
        {
            var data = ServiceAlignement.Donnees;
            if (data == null || etat.IsInFight || etat.OpenDialogueMapId != etat.MapId
                || !etat.ReponsesDialogue.Contains(reponse)) return null;

            int camp = etat.Alignement.Camp;
            int pnj = etat.OpenDialogueNpcId;
            long carte = etat.MapId;
            long phrase = etat.OpenDialogueMessage;
            var milice = data.Milices.FirstOrDefault(m => m.Pnj == pnj && m.Carte == carte);
            if (milice != null && camp == 0 && phrase == milice.Recrutement && reponse == milice.Donner)
            {
                return await ServiceAlignement.ChangerAsync(stream, milice.Camp, milice)
                    ? new(milice.Recrute, milice.Continuer)
                    : new(milice.Recrutement, milice.Partir);
            }

            if (data.Resiliation is { } bureau && pnj == bureau.Pnj && carte == bureau.Carte
                && data.DuCamp(camp) != null && data.TarifDe(etat.Alignement.Niveau) is { } tarif)
            {
                if (phrase == bureau.Entree && reponse == bureau.Demander)
                    return PeutChanger(etat) ? new(bureau.Confirmation, bureau.Confirmer, bureau.Partir)
                        : new(bureau.Delai, bureau.Partir);
                long payer = camp == 1 ? tarif.Bonta : tarif.Brakmar;
                if (phrase == bureau.Confirmation && reponse == bureau.Confirmer)
                    return new(tarif.Phrase, payer, bureau.Partir);
                if (phrase == tarif.Phrase && reponse == payer)
                {
                    if (!PeutChanger(etat)) return new(bureau.Delai, bureau.Partir);
                    return await ServiceAlignement.ChangerAsync(stream, 0, prix: tarif.Prix)
                        ? new(camp == 1 ? tarif.FinBonta : tarif.FinBrakmar, bureau.Partir)
                        : new(bureau.SansFonds, bureau.Partir);
                }
            }

            if (data.Mutation is { } mutation && pnj == mutation.Pnj && carte == mutation.Carte
                && VersCampMinoritaire(mutation, camp) is { } vers)
            {
                if (phrase == mutation.Entree && reponse == vers.Demander)
                    return PeutChanger(etat) ? new(vers.Phrase, vers.Confirmer, vers.Partir)
                        : new(mutation.Delai, vers.Partir);
                if (phrase == vers.Phrase && reponse == vers.Confirmer)
                    return await ServiceAlignement.ChangerAsync(stream, vers.Camp)
                        ? new(vers.Fin, vers.Partir) : new(mutation.Delai, vers.Partir);
            }
            return null;
        }

        /// <summary>
        /// Étape D1b-203 : « Demander votre première vraie mission » (réponse Continuer, juste après la phrase
        /// Recrute) chez la milice de son camp. Avant, elle fermait le dialogue sans rien donner.
        /// </summary>
        internal static DonneesAlignement.Milice? PremiereMission(SessionState etat, long reponse)
        {
            var data = ServiceAlignement.Donnees;
            if (data == null || etat.IsInFight || etat.OpenDialogueMapId != etat.MapId) return null;
            var milice = data.DuCamp(etat.Alignement.Camp);
            return milice != null && milice.Pnj == etat.OpenDialogueNpcId && milice.Carte == etat.MapId
                && etat.OpenDialogueMessage == milice.Recrute && reponse == milice.Continuer ? milice : null;
        }

        private static DonneesAlignement.Adhesion? VersCampMinoritaire(DonneesAlignement.Passage mutation, int camp)
        {
            long minoritaire = ReglagesServeur.Entier(ReglagesAlignement.CampMinoritaire);
            return camp == 0 || camp == minoritaire ? null : mutation.Adhesions.FirstOrDefault(m => m.Camp == minoritaire);
        }

        private static bool PeutChanger(SessionState etat)
            => etat.Alignement.PeutQuitter(DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                (int)ReglagesServeur.Entier(ReglagesAlignement.Delai));
    }
}
