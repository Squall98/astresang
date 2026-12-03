using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Familiers
{
    /// <summary>
    /// Nourrir le familier (étape D1b-63, reprise de D1b-10) : l'effet 2820 « + point d'expérience »
    /// d'un objet utilisé donne son XP au familier ou au montilier évolutif porté.
    /// </summary>
    /// <remarks>
    /// Officiel (base de référence 3.7) : Croquette enrichie (20125, nourriture pour familier) +500 XP,
    /// Potion d'expérience pour monture (28294) +4 000 XP. Rien n'est donné sans familier évolutif porté
    /// ni à un familier complet (niveau 100, ou ancien familier sans niveau) : l'objet reste dans le sac.
    /// Près du niveau 100, le familier ne prend que ce qui lui manque (le reste de l'objet est perdu,
    /// comme une croquette mangée). Coupé par <c>familiers_xp.nourriture</c>.
    /// </remarks>
    internal sealed class NourritureFamiliers : IDeclareEffetsUsage
    {
        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(ReglesFamiliers.EffetNourriture, "nourrit le familier porté",
                (e, etat, tirage) =>
                {
                    var familier = ServiceFamiliers.FamilierPorte();
                    if (familier == null) return Prevision.Rien(MessageJeu.PasLesConditions);
                    var d = ServiceFamiliers.Nourrir(familier.Template, familier.Effects.ToList(),
                                                     UsageObjets.Jet(e, tirage), ReglagesFamiliers.Actuelles());
                    return d is { } don ? new Prevision(don.Recu) : Prevision.Rien(MessageJeu.PasLesConditions);
                },
                AppliquerAsync);
        }

        private static async Task AppliquerAsync(ContexteUsage c, Equipment.ItemEffect e, long montant)
        {
            var familier = ServiceFamiliers.FamilierPorte();
            if (familier == null) return;
            var d = ServiceFamiliers.Nourrir(familier.Template, familier.Effects.ToList(), montant, ReglagesFamiliers.Actuelles());
            if (d is not { } don) return;
            if (!Equipment.Rewrite(familier, familier.Quantity, don.Effets)) return;
            Equipment.RememberWorn(familier.Uid, familier.Position, don.Effets);
            c.FicheChangee = true;

            Console.WriteLine($"[Familiers] Nourriture : l'objet {c.Objet.Template} donne {don.Recu} XP au familier {familier.Template} " +
                              $"(objet {familier.Uid}) : {don.XpApres} XP, niveau {don.NiveauAvant} → {don.NiveauApres}.");

            string? langue = c.Session?.State.Language;
            await EnvoyerAsync(c, ConnectionProtocol.Push(ServiceFamiliers.MessageObjetModifie, ServiceFamiliers.ObjetModifie(familier)));
            // L'avis part avec les messages de l'usage : regroupé en un seul si on en mange plusieurs (G170).
            c.Avis.Add(new AvisUsage("familier:" + familier.Uid, don.Recu, don.NiveauAvant, don.NiveauApres,
                                     (recu, avant, apres) => ServiceFamiliers.TexteGain(langue, recu, (int)avant, (int)apres)));
        }

        private static Task EnvoyerAsync(ContexteUsage c, byte[] trame)
        {
            if (c.Stream != null) return Astresang.Protocol.NetworkMessage.WriteFrameAsync(c.Stream, trame);
            return c.Session != null ? c.Session.SendAsync(trame) : Task.CompletedTask;
        }
    }
}
