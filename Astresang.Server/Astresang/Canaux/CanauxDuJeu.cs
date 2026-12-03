using System;
using System.Collections.Generic;
using System.Linq;

namespace Astresang.Server.Ajouts.Canaux
{
    /// <summary>
    /// Qui entend une ligne de chat des canaux fermés : équipe, guilde, groupe (étape D1b-30).
    /// </summary>
    /// <remarks>
    /// Les numéros des canaux viennent des captures du vrai jeu (table des messages,
    /// <c>datos/anclas_3.6.10.10.tsv</c>, ligne <c>kti</c> : « 0 general, 1 equipo, 2 gremio,
    /// 3 alianza, 4 grupo, 5 comercio, 6 reclutamiento ») ; le canal arrive dans le champ 3 de
    /// <c>ktm</c> et repart dans le champ 9 de <c>kti</c>.
    ///
    /// Ce fichier ne parle pas au réseau : il dit QUI reçoit la ligne. <c>ChatHandler</c> envoie.
    /// Les règles, comme le jeu officiel :
    /// - <b>équipe (1)</b> : les joueurs du même camp, dans le même combat ; hors combat, personne
    ///   (le joueur lit pourquoi) ;
    /// - <b>guilde (2)</b> : les membres de sa guilde connectés, où qu'ils soient ; sans guilde,
    ///   personne ;
    /// - <b>alliance (3)</b> : les alliances n'existent pas sur ce serveur : la ligne ne part pas ;
    /// - <b>groupe (4)</b> : les membres de son groupe (pas les invités qui n'ont pas encore
    ///   accepté), où qu'ils soient ; sans groupe, personne.
    /// Celui qui parle n'est jamais dans la liste : il reçoit son propre écho à part.
    /// </remarks>
    public static class CanauxDuJeu
    {
        public const int Equipe = 1;
        public const int Guilde = 2;
        public const int Alliance = 3;
        public const int Groupe = 4;

        /// <summary>Les canaux servis ici (les autres : carte, serveur, privé… restent à ChatHandler).</summary>
        public static bool EstFerme(int canal) => canal is Equipe or Guilde or Alliance or Groupe;

        /// <summary>Pourquoi une ligne d'un canal fermé ne part pas.</summary>
        public enum Refus
        {
            Aucun,
            PasEnCombat,
            SansGuilde,
            SansAlliance,
            SansGroupe,
        }

        /// <summary>Le verdict : à qui l'envoyer, ou pourquoi personne.</summary>
        public sealed record Destination(Refus Refus, IReadOnlyList<long> Personnages)
        {
            public bool Part => Refus == Refus.Aucun;

            public static Destination Non(Refus refus) => new(refus, Array.Empty<long>());
        }

        /// <summary>Ce que le serveur sait des membres (le vrai : <see cref="SourceCanauxServeur"/> ; les tests : un faux).</summary>
        public interface ISource
        {
            /// <summary>Les personnages du même camp, dans le combat de celui qui parle (lui compris), ou null s'il n'est pas en combat.</summary>
            IReadOnlyList<long>? AlliesEnCombat(long personnage);

            /// <summary>Les membres de sa guilde (lui compris), ou null s'il n'en a pas.</summary>
            IReadOnlyList<long>? MembresDeGuilde(long personnage);

            /// <summary>Les membres de son groupe (lui compris, sans les invités), ou null s'il n'est dans aucun groupe.</summary>
            IReadOnlyList<long>? MembresDuGroupe(long personnage);
        }

        /// <summary>
        /// À qui envoyer une ligne de <paramref name="canal"/> dite par <paramref name="auteur"/>.
        /// Un canal qui n'est pas fermé rend une liste vide sans refus : ce n'est pas à ce fichier.
        /// </summary>
        public static Destination Destinataires(int canal, long auteur, ISource source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            IReadOnlyList<long>? membres;
            switch (canal)
            {
                case Equipe:
                    membres = source.AlliesEnCombat(auteur);
                    if (membres == null) return Destination.Non(Refus.PasEnCombat);
                    break;
                case Guilde:
                    membres = source.MembresDeGuilde(auteur);
                    if (membres == null) return Destination.Non(Refus.SansGuilde);
                    break;
                case Groupe:
                    membres = source.MembresDuGroupe(auteur);
                    if (membres == null) return Destination.Non(Refus.SansGroupe);
                    break;
                case Alliance:
                    return Destination.Non(Refus.SansAlliance);
                default:
                    return new Destination(Refus.Aucun, Array.Empty<long>());
            }
            var autres = membres.Where(id => id != 0 && id != auteur).Distinct().ToList();
            return new Destination(Refus.Aucun, autres);
        }

        /// <summary>Ce que lit le joueur quand sa ligne ne part pas (message d'information, lui seul le voit).</summary>
        public static string Texte(Refus refus, string? langue) => (refus, langue) switch
        {
            (Refus.PasEnCombat, "es") => "El canal de equipo solo funciona en combate.",
            (Refus.PasEnCombat, "en") => "The team channel only works during a fight.",
            (Refus.PasEnCombat, _) => "Le canal d'équipe ne sert qu'en combat.",
            (Refus.SansGuilde, "es") => "No perteneces a ningún gremio.",
            (Refus.SansGuilde, "en") => "You are not in a guild.",
            (Refus.SansGuilde, _) => "Vous ne faites partie d'aucune guilde.",
            (Refus.SansAlliance, "es") => "No perteneces a ninguna alianza.",
            (Refus.SansAlliance, "en") => "You are not in an alliance.",
            (Refus.SansAlliance, _) => "Vous ne faites partie d'aucune alliance.",
            (Refus.SansGroupe, "es") => "No estás en ningún grupo.",
            (Refus.SansGroupe, "en") => "You are not in a group.",
            (Refus.SansGroupe, _) => "Vous ne faites partie d'aucun groupe.",
            _ => "",
        };
    }
}
