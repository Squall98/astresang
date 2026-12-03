using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Emotes
{
    /// <summary>
    /// <c>.emoteessai &lt;code&gt; &lt;champs&gt;</c> (étape D1b-32) : envoie à toute la carte un message forgé, pour
    /// retrouver à l'essai ce que le jeu attend (quel code fait jouer une attitude, quel champ porte quoi).
    /// Champs : <c>1:29,3:t,4:p</c> ; <c>p</c> = l'id du personnage, <c>c</c> = son compte, <c>t</c> = l'heure (ms),
    /// <c>r1:5|6</c> = champ 1 répété (empaqueté). Réservé à qui pilote le serveur.
    /// </summary>
    internal sealed class EssaiEmotes : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".emoteessai", ".emoteessai", Array.Empty<string>(), CommandHandler.CategorieEssais,
                    ".emoteessai <code> <champ:valeur,…>",
                    "Essai : envoie à toute la carte un message forgé (p = son personnage, c = son compte, t = l'heure).", false, ""),
                "serveur.piloter",
                TraiterAsync);
        }

        private static async Task TraiterAsync(ContexteCommande c)
        {
            string[] a = (c.Arguments ?? "").Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (a.Length < 1 || a[0].Length != 3) { await c.Repondre("Syntaxe : .emoteessai <code> <champ:valeur,…>"); return; }
            var pb = Pb.New();
            if (a.Length > 1)
            {
                foreach (string morceau in a[1].Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var kv = morceau.Split(':', 2);
                    if (kv.Length != 2) continue;
                    if (kv[0].StartsWith("s"))
                    {
                        string texte = kv[1] switch
                        {
                            "t" => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
                            "p" => c.Personnage.ToString(CultureInfo.InvariantCulture),
                            "d" => DateTime.UtcNow.ToString("o"),
                            _ => kv[1],
                        };
                        pb.Str(int.Parse(kv[0][1..], CultureInfo.InvariantCulture), texte);
                        continue;
                    }
                    bool repete = kv[0].StartsWith("r");
                    bool nonPaque = kv[0].StartsWith("u");
                    int champ = int.Parse(kv[0].TrimStart('r', 'u'), CultureInfo.InvariantCulture);
                    var valeurs = new List<long>();
                    foreach (string v in kv[1].Split('|')) valeurs.Add(Valeur(v, c));
                    if (repete) pb.Packed(champ, valeurs);
                    else if (nonPaque) foreach (long v in valeurs) pb.Var(champ, v);
                    else pb.Var(champ, valeurs[0]);
                }
            }
            var session = SessionRegistry.FindByCharacter(c.Personnage);
            if (session == null) { await c.Repondre("Pas en jeu."); return; }
            int n = await SessionRegistry.BroadcastToMapAsync(session.MapId, ConnectionProtocol.Push(a[0], pb.Build()), pourTous: true);
            await c.Repondre($"{a[0]} envoyé à {n} joueur(s).");
        }

        private static long Valeur(string v, ContexteCommande c) => v switch
        {
            "p" => c.Personnage,
            "c" => c.Compte,
            "t" => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            _ => long.Parse(v, CultureInfo.InvariantCulture),
        };
    }
}
