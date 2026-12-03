
namespace Astresang.Server.Securite.ListesIp;

/// <summary>Une seule boucle ; un échec est journalisé et n'empêche pas le prochain passage.</summary>
public sealed class PlanificateurListesIp : IDisposable
{
    private readonly ListesIp listes;
    private readonly MiseAJourListes miseAJour;
    private readonly Action<string> journal;
    private readonly Func<TimeSpan,CancellationToken,Task> attendre;
    private readonly object verrou = new();
    private CancellationTokenSource? annulation;
    private Task? boucle;
    private bool detruit;

    public PlanificateurListesIp(ListesIp listes, MiseAJourListes miseAJour, Action<string> journal)
        : this(listes,miseAJour,journal,(delai,ct) => Task.Delay(delai,ct)) { }
    internal PlanificateurListesIp(ListesIp listes, MiseAJourListes miseAJour, Action<string> journal, Func<TimeSpan,CancellationToken,Task> attendre)
    { this.listes = listes; this.miseAJour = miseAJour; this.journal = journal; this.attendre = attendre; }

    public void Demarrer()
    {
        lock (verrou)
        {
            ObjectDisposedException.ThrowIf(detruit,this);
            if (boucle is { IsCompleted: false }) return;
            annulation?.Dispose(); annulation = new();
            var ct = annulation.Token;
            boucle = Task.Run(() => Executer(ct),CancellationToken.None);
        }
    }

    public void Arreter()
    {
        Task? tache;
        lock (verrou) { annulation?.Cancel(); tache = boucle; }
        tache?.GetAwaiter().GetResult();
    }

    private void Noter(string ligne) { try { journal("[ListesIp] "+ligne); } catch (Exception) { /* Un journal défaillant ne doit pas tuer la boucle. */ } }
    private async Task Executer(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            int jours = 7;
            try
            {
                jours = listes.Reglages.JoursEntreMisesAJour;
                var rapport = await miseAJour.MettreAJourAsync(DateTime.UtcNow,ct).ConfigureAwait(false);
                foreach (var source in rapport.Sources) Noter($"{source.Nom} : {source.Statut} ({source.Taille} octets, {source.Duree.TotalMilliseconds:F0} ms) {source.Erreur}");
                if (rapport.AChange) { listes.Recharger(); Noter("Instantané rechargé."); }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e) { Noter("Erreur : "+e.Message); }
            try { await attendre(TimeSpan.FromDays(jours),ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e) { Noter("Attente en erreur : "+e.Message); await Task.Delay(TimeSpan.FromSeconds(1),CancellationToken.None).ConfigureAwait(false); }
        }
    }

    public void Dispose()
    {
        lock (verrou) detruit = true;
        Arreter();
        lock (verrou) { annulation?.Dispose(); annulation = null; }
    }
}
