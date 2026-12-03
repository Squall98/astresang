using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Ajouts.Alterations
{
    /// <summary>Le module des altérations (étape D1b-286) : table, entrée dans le monde, combats, taux, tournée.</summary>
    internal sealed class ModuleAlterations : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Alterations",
                "les altérations des personnages : magasin, expiration, liste à l'entrée, effets (D1b-286) ; objets, oracles, butin (D1b-287)",
                Demarrer) { Apres = new[] { "Database" } };
        }

        internal static void Demarrer()
        {
            MagasinAlterations.Actuel.CreerTables();
            Accroches.EntreeDansLeMonde -= ServiceAlterations.AEntree;
            Accroches.EntreeDansLeMonde += ServiceAlterations.AEntree;
            FightEvents.Empieza -= EffetsAlterations.AuDebut;
            FightEvents.Empieza += EffetsAlterations.AuDebut;
            FightEvents.Acaba -= EffetsAlterations.AuFin;
            FightEvents.Acaba += EffetsAlterations.AuFin;
            RegistreTaux.Actuel.Inscrire(EffetsAlterations.Source());
            // Étape D1b-287 : le critère HA des objets (bonbons) et du butin.
            Objets.Criteres.Alteration = UsageAlterations.AAlteration;
            Objets.Criteres.CategorieAlteration = UsageAlterations.ACategorie;
            ConditionsDuButin.AlterationDuJoueur = UsageAlterations.AAlteration;
            int secondes = (int)Math.Clamp(ReglagesServeur.Entier(ServiceAlterations.CleSecondes), 1, 600);
            ServiceAlterations.DemarrerMinuterie(secondes);
            Console.WriteLine($"[Alterations] Catalogue : {CatalogueAlterations.Nombre} altérations, " +
                              $"{CatalogueAlterations.NombreCategories} catégories ; tournée toutes les {secondes} s.");
        }
    }

    internal sealed class ReglagesAlterations : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(ServiceAlterations.CleActif, "Personnages",
                "Altérations : effets (caractéristiques, XP, butin) et nouvelles poses. Non : plus d'effets ni de pose " +
                "(le malus des sanctions reste affiché).", true);
            yield return Reglage.Texte(ServiceAlterations.ClePlafonds, "Personnages",
                "Altérations : combien à la fois par catégorie du client, « catégorie:nombre » séparés par « ; » " +
                "(supposé : 39 bonbons, 40 perlequins, 62 shigekax, 64 brandades, une seule). La plus ancienne part.",
                ServiceAlterations.PlafondsDefaut);
            yield return Reglage.Nombre(ServiceAlterations.CleSecondes, "Personnages",
                "Altérations : toutes les combien de secondes on retire celles dont l'heure est passée.", 10, 1, 600);
        }
    }

    /// <summary>
    /// <c>.alteration</c> (staff, étape D1b-286) : <c>donner &lt;id&gt; [&lt;n&gt; minutes|combats|victoires|defaites | permanente]</c>,
    /// <c>retirer &lt;id&gt;</c>, <c>liste</c>, <c>voir &lt;id&gt;</c>. Sur son propre personnage.
    /// </summary>
    internal sealed class CommandeAlteration : IDeclareCommandes
    {
        internal const string Syntaxe = ".alteration [liste | voir <id> | donner <id> [<n> minutes|combats|victoires|defaites | permanente] | retirer <id>]";

        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".alteration", ".alteration", new[] { ".alter" }, CommandHandler.CategorieProgression, Syntaxe,
                    "Staff : les altérations de son personnage (D1b-286) : la liste, une fiche du catalogue, en donner une " +
                    "(durée du client, ou celle donnée), en retirer une.", false, ""),
                "progression.modifier",
                async c => { foreach (string l in Lignes(c.Personnage, c.Arguments)) await c.Repondre(l); });
        }

        /// <summary>Le cœur de la commande, sans réseau (testé tel quel).</summary>
        internal static List<string> Lignes(long personnage, string? arguments)
        {
            var mots = (arguments ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string verbe = mots.Length > 0 ? mots[0].ToLowerInvariant() : "liste";
            var r = new List<string>();
            if (personnage <= 0) { r.Add("Pas de personnage en jeu."); return r; }
            switch (verbe)
            {
                case "liste":
                case "list":
                {
                    var l = ServiceAlterations.De(personnage);
                    long maintenant = ServiceAlterations.Maintenant;
                    r.Add($"{l.Count} altération(s) en cours.");
                    foreach (var a in l)
                        r.Add($"- {a.Alteration} (catégorie {CatalogueAlterations.De(a.Alteration)?.Categorie ?? 0}) : " +
                              $"{ServiceAlterations.Decrire(a, maintenant)}, source {a.Source}");
                    return r;
                }
                case "voir":
                {
                    if (mots.Length < 2 || !int.TryParse(mots[1], out int id) || CatalogueAlterations.De(id) is not { } f)
                    { r.Add("Syntaxe : .alteration voir <id> (une altération du client)."); return r; }
                    var (s, v) = CatalogueAlterations.DureeParDefaut(f);
                    r.Add($"Altération {f.Id} : catégorie {f.Categorie} (parent {CatalogueAlterations.Parent(f.Categorie)}), " +
                          $"{(f.Visible ? "visible" : "cachée")}, durée du client {s} {v}.");
                    r.Add("Effets : " + (f.Effets.Count == 0 ? "aucun" : string.Join(", ", f.Effets.Select(e => $"{e.Effet}({e.Des},{e.Faces},{e.Valeur})"))));
                    return r;
                }
                case "donner":
                case "give":
                {
                    if (mots.Length < 2 || !int.TryParse(mots[1], out int id)) { r.Add("Syntaxe : " + Syntaxe); return r; }
                    SorteDuree? sorte = null;
                    long? valeur = null;
                    if (mots.Length >= 3)
                    {
                        if (mots[2].StartsWith("perm", StringComparison.OrdinalIgnoreCase)) sorte = SorteDuree.Permanente;
                        else if (mots.Length >= 4 && long.TryParse(mots[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long n)
                                 && LireSorte(mots[3]) is { } so)
                        { sorte = so; valeur = n; }
                        else { r.Add("Syntaxe : " + Syntaxe); return r; }
                    }
                    var res = ServiceAlterations.Donner(personnage, id, sorte, valeur, ServiceAlterations.SourceStaff);
                    if (!res.Ok)
                    {
                        r.Add(res.Raison switch
                        {
                            "inconnue" => $"L'altération {id} n'existe pas dans le client.",
                            "coupees" => "Les altérations sont coupées (réglage alterations.actif).",
                            "duree" => "Durée invalide.",
                            _ => "Refusé : " + res.Raison,
                        });
                        return r;
                    }
                    r.Add($"Altération {id} donnée : {ServiceAlterations.Decrire(res.Posee!, ServiceAlterations.Maintenant)}.");
                    foreach (var p in res.Remplacees) r.Add($"Altération {p.Alteration} retirée (plafond de la catégorie).");
                    return r;
                }
                case "retirer":
                case "remove":
                {
                    if (mots.Length < 2 || !int.TryParse(mots[1], out int id)) { r.Add("Syntaxe : .alteration retirer <id>"); return r; }
                    r.Add(ServiceAlterations.Retirer(personnage, id, "staff") ? $"Altération {id} retirée." : $"Pas d'altération {id} sur ce personnage.");
                    return r;
                }
                default:
                    r.Add("Syntaxe : " + Syntaxe);
                    return r;
            }
        }

        internal static SorteDuree? LireSorte(string mot) => mot.ToLowerInvariant() switch
        {
            "min" or "minute" or "minutes" => SorteDuree.Heure,
            "combat" or "combats" => SorteDuree.Combats,
            "victoire" or "victoires" => SorteDuree.Victoires,
            "defaite" or "defaites" or "défaite" or "défaites" => SorteDuree.Defaites,
            _ => null,
        };
    }
}
