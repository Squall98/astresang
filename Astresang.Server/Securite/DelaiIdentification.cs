using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Reglages;

namespace Astresang.Server.Securite;

/// <summary>
/// Étape D1b-141b, faille 33 de <c>FAILLES.md</c> (connexions qui ne disent rien) : une connexion de jeu
/// qui ne s'est pas identifiée (ticket du jeu, ou jeton à la connexion) dans le délai réglé est coupée.
/// </summary>
/// <remarks>
/// Trouvé en attaquant une copie locale : la session de jeu prend sa place parmi les
/// <see cref="Contract.ClientesEnTotal"/> du serveur AVANT de présenter son ticket (<c>SessionRegistry.Register</c>),
/// et rien ne la coupait ensuite tant qu'elle envoyait autre chose qu'un ticket, ou rien du tout. Le
/// terminal TLS borne à <c>tls.connexions_par_adresse</c> (64) les connexions d'une adresse, mais
/// quelques adresses suffisaient à remplir le serveur : plus personne ne pouvait entrer.
///
/// Un vrai jeu présente son ticket dans la première seconde (kqz est son premier message) ; à la
/// connexion, le jeton part avec le premier message. Le choix du serveur, lui, peut prendre son temps :
/// il vient APRÈS l'identification et n'est pas compté.
/// </remarks>
public static class DelaiIdentification
{
    public const string Cle = "reseau.delai_identification_secondes";
    public const string CleParAdresse = "reseau.sans_ticket_par_adresse";

    /// <summary>
    /// Le plafond de connexions de jeu SANS TICKET venant d'une même adresse (celle-ci comprise). Le
    /// délai seul ne suffit pas : un attaquant qui se reconnecte toutes les 30 s garderait les places.
    /// Une adresse inconnue (vide) n'est pas plafonnée ici : le terminal TLS borne déjà chaque adresse.
    /// </summary>
    public static bool TropSansTicket(string? adresse, int sansTicketDeCetteAdresse)
    {
        if (string.IsNullOrEmpty(adresse)) return false;
        long plafond;
        try { plafond = ReglagesServeur.Entier(CleParAdresse); }
        catch (Exception) { plafond = ReglagesDelaiIdentification.ParAdresseParDefaut; }
        return plafond > 0 && sansTicketDeCetteAdresse > plafond;
    }

    /// <summary>Le délai réglé ; 0 = ne jamais couper.</summary>
    public static TimeSpan Delai()
    {
        long s;
        try { s = ReglagesServeur.Entier(Cle); }
        catch (Exception) { s = ReglagesDelaiIdentification.ParDefaut; }   // réglages pas encore lus
        return s <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(s);
    }

    /// <summary>
    /// Surveille une connexion : si <paramref name="identifiee"/> est encore faux quand le délai est
    /// passé, la connexion est fermée (la lecture en cours finit, le gestionnaire sort et libère sa
    /// place). À disposer à la fin de la connexion, ou dès qu'elle s'est identifiée.
    /// </summary>
    public static IDisposable Surveiller(Socket? socket, Func<bool> identifiee, string qui, TimeSpan? delai = null)
    {
        TimeSpan d = delai ?? Delai();
        if (socket == null || d <= TimeSpan.Zero) return Rien.Instance;

        var fin = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(d, fin.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }

            bool ok;
            try { ok = identifiee(); }
            catch (Exception) { ok = false; }
            if (ok) return;

            Console.WriteLine($"[Sécurité] {qui} : pas identifiée en {d.TotalSeconds:0} s, connexion fermée.");
            try { socket.Shutdown(SocketShutdown.Both); } catch (Exception) { }
            try { socket.Close(); } catch (Exception) { }
        });
        return new Arret(fin);
    }

    private sealed class Arret : IDisposable
    {
        private CancellationTokenSource? _fin;
        public Arret(CancellationTokenSource fin) => _fin = fin;

        public void Dispose()
        {
            var fin = Interlocked.Exchange(ref _fin, null);
            if (fin == null) return;
            try { fin.Cancel(); } catch (ObjectDisposedException) { }
            fin.Dispose();
        }
    }

    private sealed class Rien : IDisposable
    {
        public static readonly Rien Instance = new();
        public void Dispose() { }
    }
}

/// <summary>Le réglage du délai d'identification.</summary>
internal sealed class ReglagesDelaiIdentification : IDeclareReglages
{
    public const long ParDefaut = 30;
    public const long ParAdresseParDefaut = 8;

    public IEnumerable<Reglage> Declarer()
    {
        yield return Reglage.Nombre(DelaiIdentification.Cle, "Lien chiffré",
            "Secondes laissées à une connexion de jeu pour présenter son ticket (ou son jeton) avant d'être coupée " +
            "(0 = ne jamais couper). Un vrai jeu le présente dans la première seconde.",
            ParDefaut, 0, 600) with
        {
            Dangereux = v => long.Parse(v) == 0,
            PourquoiDangereux = "sans ce délai, des connexions qui ne s'identifient jamais gardent leur place et peuvent remplir le serveur",
        };
        yield return Reglage.Nombre(DelaiIdentification.CleParAdresse, "Lien chiffré",
            "Connexions de jeu qui n'ont pas encore présenté leur ticket, en même temps, depuis une même adresse " +
            "(un jeu le présente en moins d'une seconde ; 8 jeux par PC).",
            ParAdresseParDefaut, 1, 64);
    }
}
