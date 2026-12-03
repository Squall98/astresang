using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Objets;

/// <summary>
/// L'effet 194 « + #1 à #2 kamas » (étape D1b-134) : bourses de quêtes et de succès, coffres.
/// </summary>
/// <remarks>
/// Les nombres sont ceux du client, sur chaque objet (Bourse de 1 000 kamas : 1000 ; coffre : 2001 à 4000).
/// Avant, une bourse restait sans effet et un coffre s'ouvrait en perdant ses kamas sans rien dire.
/// Un coffre dont le contenu n'est pas dans les tables du client reste entier dans le sac (D1b-49).
/// Livré éteint par D1b-134 (la seule source servie se répète à volonté : le Trésor 11307, 5 001 à 20 000 kamas,
/// butin à 5,1 % du monstre 2918) ; allumé au départ par D1b-242 : à l'officiel, une bourse donne ses kamas, et le
/// responsable du projet a demandé que les bourses marchent (choix D1b-237). <c>objets.kamas</c> reste au panel.
/// </remarks>
internal sealed class EffetKamas : IDeclareEffetsUsage, IDeclareReglages
{
    public const int DonneKamas = 194;
    public const string Cle = "objets.kamas";

    public IEnumerable<Reglage> Declarer()
    {
        yield return Reglage.OuiNon(Cle, "Objets",
            "Les bourses et les coffres donnent les kamas écrits dans leur fiche (effet 194), comme l'officiel (oui au départ). Le Trésor 11307 (5 001 à 20 000 kamas, butin d'un monstre de niveau 200) est alors une source de kamas. Non : ils ne donnent pas de kamas (une bourse reste dans le sac).",
            true);
    }

    public IEnumerable<EffetUsage> Effets()
    {
        yield return new EffetUsage(DonneKamas, "donne des kamas (bourse, coffre)",
            (e, etat, tirage) => Actif() ? new Prevision(UsageObjets.Jet(e, tirage)) : Prevision.Rien(MessageJeu.PasLesConditions),
            AppliquerAsync);
    }

    /// <summary>Pour les tests : une valeur qui remplace le réglage.</summary>
    internal static System.Func<bool>? ActifPourTests { get; set; }

    private static bool Actif()
    {
        if (ActifPourTests != null) return ActifPourTests();
        try { return ReglagesServeur.Booleen(Cle); } catch { return false; }
    }

    /// <summary>Un coffre qui ne peut donner que ses kamas, son contenu étant inconnu : il ne s'ouvre pas.</summary>
    internal static bool CoffreIncomplet(IReadOnlyList<Equipment.ItemEffect> effets, PlanUsage plan)
        => plan.Actions.Any(a => a.Effet.Effect == DonneKamas)
           && effets.Any(e => e.Effect == EffetsSuite.Boite)
           && !plan.Actions.Any(a => a.Effet.Effect == EffetsSuite.Boite);

    private static Task AppliquerAsync(ContexteUsage c, Equipment.ItemEffect e, long montant) => DonnerKamasAsync(c, montant);

    /// <summary>Ajoute les kamas, le dit au joueur (message et total du sac) ; aussi pour le kit de départ (D1b-242).</summary>
    internal static async Task DonnerKamasAsync(ContexteUsage c, long montant)
    {
        if (montant <= 0) return;
        var moi = SessionContext.State;
        moi.Kamas += montant;
        c.Messages.Add(new MessageJeu(0, InfoMessages.KamasGained, new[] { montant.ToString(System.Globalization.CultureInfo.InvariantCulture) }));

        byte[] total = ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(moi.Kamas));
        if (c.Stream != null) await Astresang.Protocol.NetworkMessage.WriteFrameAsync(c.Stream, total);
        else if (c.Session != null) await c.Session.SendAsync(total);
        System.Console.WriteLine($"[Objets] L'objet {c.Objet.Template} donne {montant} kamas (total {moi.Kamas}).");
    }
}
