using System;
using System.Collections.Generic;
using System.Globalization;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;

namespace Astresang.Server.Ajouts.Emballage
{
    /// <summary>
    /// <c>.emballer</c> (étape D1b-306), ouverte à tous : emballe un objet du sac dans un papier cadeau, l'étiquette écrite
    /// en option. Remplace l'atelier d'emballage (compétence 209) qu'aucune carte du monde 3.6 ne porte (supposée).
    /// </summary>
    internal sealed class CommandeEmballer : IDeclareCommandes
    {
        internal const string Syntaxe = ".emballer <n° de l'objet> <n° du papier> [quantité] [etiquette]";

        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".emballer", ".emballer", new[] { ".envolver", ".wrap" }, CommandHandler.CategorieJoueurs, Syntaxe,
                    "Emballe un objet du sac dans un papier cadeau (D1b-306) : le cadeau du papier arrive, « Emballé par » son nom ; " +
                    "« etiquette » colle l'étiquette écrite (« Pour : … »). Le cadeau s'ouvre d'un double clic.", false, ""),
                null,
                async c =>
                {
                    var (ok, objet, papier, quantite, etiquette) = Lire(c.Arguments);
                    if (!ok || c.Personnage <= 0) { await c.Repondre(TextesObjets.Get(c.Langue, TextesObjets.EmballageSyntaxe, Syntaxe)); return; }
                    await c.Repondre(await ServiceEmballage.EmballerAsync(c.Stream, c.Langue, objet, papier, quantite, etiquette));
                });
        }

        /// <summary>Les arguments : objet, papier, quantité (1), « etiquette » (mot facultatif, à n'importe quelle place après).</summary>
        internal static (bool Ok, int Objet, int Papier, int Quantite, bool Etiquette) Lire(string? arguments)
        {
            var mots = (arguments ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var nombres = new List<int>();
            bool etiquette = false;
            foreach (string m in mots)
            {
                string bas = m.ToLowerInvariant();
                if (bas is "etiquette" or "étiquette" or "label" or "etiqueta") { etiquette = true; continue; }
                if (!int.TryParse(m, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n <= 0) return default;
                nombres.Add(n);
            }
            if (nombres.Count is < 2 or > 3) return default;
            return (true, nombres[0], nombres[1], nombres.Count == 3 ? nombres[2] : 1, etiquette);
        }
    }
}
