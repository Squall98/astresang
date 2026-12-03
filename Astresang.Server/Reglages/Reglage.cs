using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Astresang.Server.Reglages
{
    /// <summary>Ce que contient un réglage.</summary>
    public enum TypeReglage { Booleen, Entier, Texte, Choix }

    /// <summary>Quand un changement prend effet.</summary>
    public enum PriseEffet
    {
        /// <summary>Tout de suite, sans rien relancer [3.6].</summary>
        Immediate,

        /// <summary>
        /// Au prochain démarrage : la valeur est enregistrée tout de suite (historique compris), mais
        /// le serveur garde l'ancienne jusqu'au redémarrage, qu'on planifie avec ses annonces [3.6].
        /// </summary>
        AuRedemarrage,
    }

    /// <summary>
    /// Un réglage du serveur, déclaré par son module (une classe <see cref="IDeclareReglages"/>).
    ///
    /// Les valeurs voyagent en texte invariant (« true », « 1000 », « officiel ») : c'est ce qui est
    /// écrit dans la base, dans l'historique et dans le panel, et ce que les commandes tapent.
    /// La valeur de départ est l'officielle quand elle existe (« l'officiel d'abord », DV.37).
    /// </summary>
    public sealed record Reglage
    {
        /// <summary>La clé, unique : « module.nom » en minuscules (ex. « depart.kamas »).</summary>
        public string Cle { get; }

        /// <summary>Le module qui le déclare, pour ranger les réglages dans le panel.</summary>
        public string Module { get; }

        /// <summary>Ce qu'il règle, en une phrase simple (montrée au staff).</summary>
        public string Libelle { get; }

        public TypeReglage Type { get; }

        /// <summary>La valeur de départ (officielle, sinon Altérya, sinon prudente).</summary>
        public string Defaut { get; init; }

        /// <summary>
        /// La valeur de départ d'un serveur en production, quand elle n'est pas <see cref="Defaut"/> (relecture
        /// D1b-184) : l'ancien chemin du launcher reste ouvert au départ en développement (l'ancienne fenêtre
        /// reste disponible) et fermé en production. Null = la même partout. Le service des réglages la met à la
        /// place de <see cref="Defaut"/> quand son profil est la production.
        /// </summary>
        public string? DefautEnProduction { get; init; }

        public PriseEffet PriseEffet { get; init; } = PriseEffet.Immediate;

        /// <summary>Les valeurs permises d'un réglage <see cref="TypeReglage.Choix"/>.</summary>
        public IReadOnlyList<string> Choix { get; init; } = Array.Empty<string>();

        public long Min { get; init; } = long.MinValue;
        public long Max { get; init; } = long.MaxValue;

        /// <summary>
        /// Dit si une valeur est dangereuse en production [S9.16] : le serveur en production refuse
        /// de démarrer avec elle, et refuse qu'on la mette. Null = jamais dangereux.
        /// </summary>
        public Func<string, bool>? Dangereux { get; init; }

        /// <summary>Pourquoi c'est dangereux, dit au staff quand le serveur refuse.</summary>
        public string PourquoiDangereux { get; init; } = "";

        /// <summary>
        /// Faux tant que le code qui doit le lire n'existe pas encore : le réglage est déclaré (on
        /// le voit, on le change, il a son historique), mais rien ne le lit. Dit dans la liste.
        /// </summary>
        public bool Branche { get; init; } = true;

        /// <summary>
        /// Pour un texte : remet la valeur en forme, ou rend null si elle ne va pas (l'erreur dit
        /// alors <see cref="Attendu"/>).
        /// </summary>
        public Func<string, string?>? Verifier { get; init; }

        /// <summary>Ce qu'on attend d'un texte vérifié, dit quand il est refusé.</summary>
        public string Attendu { get; init; } = "";

        public Reglage(string cle, string module, string libelle, TypeReglage type, string defaut)
        {
            if (string.IsNullOrWhiteSpace(cle)) throw new ArgumentException("Réglage sans clé.");
            Cle = cle.Trim().ToLowerInvariant();
            Module = module;
            Libelle = libelle;
            Type = type;
            Defaut = defaut;
        }

        /// <summary>Un oui/non.</summary>
        public static Reglage OuiNon(string cle, string module, string libelle, bool defaut)
            => new Reglage(cle, module, libelle, TypeReglage.Booleen, defaut ? "true" : "false");

        /// <summary>Un nombre entier, entre deux bornes.</summary>
        public static Reglage Nombre(string cle, string module, string libelle, long defaut,
                                     long min = long.MinValue, long max = long.MaxValue)
            => new Reglage(cle, module, libelle, TypeReglage.Entier,
                           defaut.ToString(CultureInfo.InvariantCulture)) { Min = min, Max = max };

        /// <summary>Un texte libre.</summary>
        public static Reglage Texte(string cle, string module, string libelle, string defaut)
            => new Reglage(cle, module, libelle, TypeReglage.Texte, defaut);

        /// <summary>Une valeur parmi une liste.</summary>
        public static Reglage UnParmi(string cle, string module, string libelle, string defaut,
                                      params string[] choix)
            => new Reglage(cle, module, libelle, TypeReglage.Choix, defaut) { Choix = choix };

        /// <summary>
        /// Remet une valeur tapée sous sa forme écrite (« Oui » → « true », « 1 000 » → « 1000 »),
        /// ou dit pourquoi elle ne va pas.
        /// </summary>
        public bool Normaliser(string? brute, out string valeur, out string erreur)
        {
            valeur = "";
            erreur = "";
            string texte = (brute ?? "").Trim();

            switch (Type)
            {
                case TypeReglage.Booleen:
                    switch (texte.ToLowerInvariant())
                    {
                        case "true": case "oui": case "vrai": case "1": case "on": case "si": case "sí": case "yes":
                        case "actif": case "active": case "allume":
                            valeur = "true"; return true;
                        case "false": case "non": case "faux": case "0": case "off": case "no":
                        case "coupe": case "coupé": case "eteint":
                            valeur = "false"; return true;
                    }
                    erreur = "oui ou non";
                    return false;

                case TypeReglage.Entier:
                    string chiffres = new string(texte.Where(c => !char.IsWhiteSpace(c) && c != ' '
                                                                  && c != ' ' && c != '_').ToArray());
                    if (!long.TryParse(chiffres, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n))
                    {
                        erreur = "un nombre entier";
                        return false;
                    }
                    if (n < Min || n > Max)
                    {
                        erreur = $"un nombre entre {Min.ToString(CultureInfo.InvariantCulture)} " +
                                 $"et {Max.ToString(CultureInfo.InvariantCulture)}";
                        return false;
                    }
                    valeur = n.ToString(CultureInfo.InvariantCulture);
                    return true;

                case TypeReglage.Choix:
                    string? trouve = Choix.FirstOrDefault(c => string.Equals(c, texte, StringComparison.OrdinalIgnoreCase));
                    if (trouve == null)
                    {
                        erreur = "une de ces valeurs : " + string.Join(", ", Choix);
                        return false;
                    }
                    valeur = trouve;
                    return true;

                default:
                    if (Verifier != null)
                    {
                        string? propre = Verifier(texte);
                        if (propre == null)
                        {
                            erreur = Attendu;
                            return false;
                        }
                        valeur = propre;
                        return true;
                    }
                    valeur = brute ?? "";
                    return true;
            }
        }

        /// <summary>Si cette valeur est dangereuse en production.</summary>
        public bool EstDangereux(string valeur) => Dangereux != null && Dangereux(valeur);
    }

    /// <summary>
    /// Un module qui déclare ses réglages. Il suffit d'écrire la classe (publique ou interne, avec
    /// un constructeur sans paramètre) : le catalogue la trouve tout seul au démarrage, personne
    /// n'a de liste commune à retoucher.
    /// </summary>
    public interface IDeclareReglages
    {
        IEnumerable<Reglage> Declarer();
    }
}
