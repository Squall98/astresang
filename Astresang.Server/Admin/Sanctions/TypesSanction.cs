using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;

namespace Astresang.Server.Admin.SanctionsDuJeu
{
    /// <summary>
    /// Un type de sanction : ce qu'il fait au compte et sa place dans l'échelle (son niveau). Le staff
    /// en crée de nouveaux dans le panel [2.6, S5.68] ; ceux de base viennent de l'échelle validée.
    /// </summary>
    /// <remarks>
    /// Une sanction prend une <b>copie</b> de son type au moment où on la pose : changer un type plus
    /// tard ne change pas les sanctions déjà données (ni leur durée, ni leur malus).
    /// </remarks>
    public sealed record TypeSanction
    {
        /// <summary>L'identifiant stable (lettres, chiffres, tirets bas), jamais montré au joueur.</summary>
        public string Code { get; init; } = "";

        public string Nom { get; init; } = "";

        /// <summary>Pour le staff : quand la donner.</summary>
        public string Explication { get; init; } = "";

        /// <summary>La marche dans l'échelle : le barème propose le niveau au-dessus du plus haut déjà reçu.</summary>
        public int Niveau { get; init; }

        /// <summary>Muet dans les canaux publics, en minutes (0 : rien).</summary>
        public int MuetPublicMinutes { get; init; }

        /// <summary>Muet partout, en minutes (0 : rien).</summary>
        public int MuetMinutes { get; init; }

        /// <summary>La part des gains gardée pendant le malus, en pour cent : 50 = divisés par 2 ; 100 = pas de malus.</summary>
        public int GainsGardes { get; init; } = 100;

        /// <summary>Combien de combats gagnés contre des monstres dure le malus.</summary>
        public int MalusCombats { get; init; }

        /// <summary>Ce que le malus touche, séparé par des virgules : xp, butin, kamas, metiers.</summary>
        public string MalusGains { get; init; } = "";

        /// <summary>Interdit de la prochaine venue de l'Émissaire [S5.68].</summary>
        public bool InterditEmissaire { get; init; }

        /// <summary>Bannissement : 0 aucun, un nombre de jours, -1 définitif (posé par <see cref="ServiceBannissements"/>, DP-21b).</summary>
        public int BanJours { get; init; }

        /// <summary>Un type éteint n'est plus proposé ni donné ; ses sanctions passées restent.</summary>
        public bool Actif { get; init; } = true;

        /// <summary>Un type de l'échelle validée : on le modifie, on l'éteint, on ne le supprime pas.</summary>
        public bool DeBase { get; init; }

        public bool AUnMalus => GainsGardes < 100 && MalusCombats > 0 && Gains(MalusGains).Count > 0;

        public bool EstUnBannissement => BanJours != 0;

        /// <summary>Le facteur des gains touchés : 0,5 pour 50 %.</summary>
        public decimal Facteur => Math.Clamp(GainsGardes, 0, 100) / 100m;

        /// <summary>« xp, butin, kamas » → les gains du registre des taux. Un mot inconnu est ignoré.</summary>
        public static HashSet<GainTaux> Gains(string? texte)
        {
            var gains = new HashSet<GainTaux>();
            foreach (string mot in (texte ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                switch (mot.Trim().ToLowerInvariant())
                {
                    case "xp": case "experience": gains.Add(GainTaux.Xp); break;
                    case "butin": gains.Add(GainTaux.Butin); break;
                    case "kamas": gains.Add(GainTaux.Kamas); break;
                    case "metiers": case "métiers": gains.Add(GainTaux.XpMetier); break;
                }
            }
            return gains;
        }

        /// <summary>Ce que fait le type, en une ligne pour le staff.</summary>
        public string Effets()
        {
            var e = new List<string>();
            if (MuetPublicMinutes > 0) e.Add("muet dans les canaux publics " + Duree(MuetPublicMinutes));
            if (MuetMinutes > 0) e.Add("muet partout " + Duree(MuetMinutes));
            if (AUnMalus) e.Add($"{string.Join(", ", NomsGains(MalusGains))} à {GainsGardes} % pendant {MalusCombats} combats");
            if (InterditEmissaire) e.Add("interdit du prochain Émissaire");
            if (BanJours < 0) e.Add("bannissement définitif");
            else if (BanJours > 0) e.Add($"bannissement {BanJours} jour(s)");
            return e.Count == 0 ? "aucun effet" : string.Join(" ; ", e);
        }

        public static IEnumerable<string> NomsGains(string? texte)
            => Gains(texte).OrderBy(g => g).Select(g => g switch
            {
                GainTaux.Xp => "XP",
                GainTaux.Butin => "butin",
                GainTaux.Kamas => "kamas",
                GainTaux.XpMetier => "XP des métiers",
                _ => g.ToString(),
            });

        public static string Duree(int minutes)
        {
            if (minutes % 1440 == 0) return minutes / 1440 + " j";
            if (minutes % 60 == 0) return minutes / 60 + " h";
            return minutes + " min";
        }

        /// <summary>Ce qui ne va pas dans ce type, ou vide.</summary>
        public string Erreur()
        {
            if (Code.Length is 0 or > 40 || Code.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_')))
                return "Le code s'écrit en lettres, chiffres et tirets bas (40 au plus).";
            if (Nom.Trim().Length is 0 or > 80) return "Le nom est obligatoire (80 caractères au plus).";
            if (Explication.Length > 500) return "L'explication fait 500 caractères au plus.";
            if (Niveau is < 1 or > 99) return "Le niveau va de 1 à 99.";
            if (MuetPublicMinutes is < 0 or > 525600 || MuetMinutes is < 0 or > 525600) return "Un muet dure au plus un an.";
            if (GainsGardes is < 0 or > 100) return "La part des gains gardée va de 0 à 100 %.";
            if (MalusCombats is < 0 or > 10000) return "Le malus dure de 0 à 10 000 combats.";
            if (GainsGardes < 100 && MalusCombats > 0 && Gains(MalusGains).Count == 0)
                return "Dites ce que le malus touche : xp, butin, kamas ou metiers.";
            if (BanJours < -1 || BanJours > 3650) return "Bannissement : -1 (définitif), 0 (aucun) ou un nombre de jours.";
            if (MuetPublicMinutes == 0 && MuetMinutes == 0 && !AUnMalus && !InterditEmissaire && BanJours == 0)
                return "Ce type ne fait rien : donnez-lui au moins un effet.";
            return "";
        }

        /// <summary>
        /// L'échelle validée, du plus léger au plus lourd [S5.68, cahier 5.6]. Les durées des bannissements ne sont
        /// pas dans le cahier : 7 jours au départ (réglable dans le panel), puis définitif.
        /// </summary>
        public static IReadOnlyList<TypeSanction> DeDepart { get; } = new[]
        {
            new TypeSanction
            {
                Code = "muet_public", Nom = "Muet dans les canaux publics", Niveau = 1, MuetPublicMinutes = 60, DeBase = true,
                Explication = "Flood ou propos déplacés dans les canaux publics. Messages privés, guilde et groupe restent ouverts.",
            },
            new TypeSanction
            {
                Code = "muet_partout", Nom = "Muet partout", Niveau = 2, MuetMinutes = 1440, DeBase = true,
                Explication = "Récidive dans le chat, insultes, harcèlement en messages privés.",
            },
            new TypeSanction
            {
                Code = "malus_gains", Nom = "XP et butin divisés par 2", Niveau = 3, GainsGardes = 50, MalusCombats = 50,
                MalusGains = "xp, butin, kamas", DeBase = true,
                Explication = "Entrer en combat sans jouer (se faire porter). Compte 50 combats gagnés contre des monstres.",
            },
            new TypeSanction
            {
                Code = "malus_emissaire", Nom = "XP et butin divisés par 2, et interdit du prochain Émissaire", Niveau = 4,
                GainsGardes = 50, MalusCombats = 50, MalusGains = "xp, butin, kamas", InterditEmissaire = true, DeBase = true,
                Explication = "Comme le précédent, quand c'est arrivé pendant l'Émissaire, ou en récidive.",
            },
            new TypeSanction
            {
                Code = "ban_temporaire", Nom = "Bannissement temporaire", Niveau = 5, BanJours = 7, DeBase = true,
                Explication = "Faute grave ou récidive après un malus.",
            },
            new TypeSanction
            {
                Code = "ban_definitif", Nom = "Bannissement définitif", Niveau = 6, BanJours = -1, DeBase = true,
                Explication = "Triche, vol de compte, faille exploitée, récidive après un bannissement.",
            },
        };
    }

    /// <summary>Une sanction donnée à un compte : la copie de son type, son décompte, et qui l'a posée ou levée.</summary>
    public sealed record Sanction
    {
        public long Id { get; init; }
        public long Compte { get; init; }
        public string Type { get; init; } = "";
        public string Nom { get; init; } = "";
        public int Niveau { get; init; }
        public DateTime Debut { get; init; }

        /// <summary>La fin du muet, s'il y en a un.</summary>
        public DateTime? FinMuet { get; init; }

        public int GainsGardes { get; init; } = 100;
        public string Gains { get; init; } = "";
        public int CombatsTotal { get; init; }
        public int CombatsRestants { get; init; }

        /// <summary>Encore interdit de la prochaine venue de l'Émissaire.</summary>
        public bool Emissaire { get; init; }

        /// <summary>Bannissement : 0 aucun, -1 définitif, sinon sa durée arrondie au jour (la vraie fin est <see cref="FinBan"/>).</summary>
        public int BanJours { get; init; }

        /// <summary>La fin du bannissement du compte (DP-21b) ; vide : définitif si <see cref="BanJours"/> vaut -1.</summary>
        public DateTime? FinBan { get; init; }

        public string Motif { get; init; } = "";
        public long ParCompte { get; init; }
        public string ParNom { get; init; } = "";

        /// <summary>Le combat qui a valu la sanction (son numéro du journal des combats), ou 0.</summary>
        public long Combat { get; init; }

        /// <summary>Le personnage en cause, ou 0.</summary>
        public long Personnage { get; init; }

        public DateTime? LeveeLe { get; init; }
        public string LeveePar { get; init; } = "";
        public string MotifLevee { get; init; } = "";

        /// <summary>Levée parce qu'elle était une erreur : elle ne compte plus dans le barème.</summary>
        public bool Annulee { get; init; }

        public bool MalusActif => LeveeLe == null && CombatsRestants > 0 && GainsGardes < 100;

        public decimal Facteur => Math.Clamp(GainsGardes, 0, 100) / 100m;

        /// <summary>Le bannissement du compte pèse encore (définitif, ou pas encore fini).</summary>
        public bool BanActif(DateTime maintenant) => LeveeLe == null && (BanJours < 0 || (FinBan is { } b && b > maintenant));

        public bool EnCours(DateTime maintenant)
            => LeveeLe == null && ((FinMuet is { } f && f > maintenant) || MalusActif || Emissaire || BanActif(maintenant));

        /// <summary>Ce qui pèse encore, en une ligne pour le staff.</summary>
        public string Reste(DateTime maintenant)
        {
            if (LeveeLe != null) return Annulee ? "annulée" : "levée";
            var e = new List<string>();
            if (BanJours < 0) e.Add("banni définitivement");
            else if (FinBan is { } b && b > maintenant) e.Add("banni jusqu'au " + b.ToLocalTime().ToString("dd/MM HH:mm"));
            if (FinMuet is { } f && f > maintenant) e.Add("muet jusqu'au " + f.ToLocalTime().ToString("dd/MM HH:mm"));
            if (MalusActif) e.Add($"malus encore {CombatsRestants} combat(s) sur {CombatsTotal}");
            if (Emissaire) e.Add("interdit du prochain Émissaire");
            return e.Count == 0 ? "finie" : string.Join(" ; ", e);
        }
    }
}
