using System.Linq;
using System.Text;
using Astresang.Protocol;
using Astresang.Server.Network;
using Xunit;
using Requete = Astresang.Server.Network.GameNodeProxy.RequeteClient;

namespace Astresang.Tests.Network;

public class RequetesClientTests
{
    [Fact]
    public void Ijm_demande_le_plateau_de_combat()
        => Assert.Equal(Requete.PlateauCombat, Classer(TrameClient("ijm")));

    [Fact]
    public void Kmr_demande_le_bloc_de_carte()
        => Assert.Equal(Requete.BlocCarte, Classer(TrameClient("kmr")));

    [Theory]
    [InlineData("ivp")]
    [InlineData("lzh")]
    [InlineData("jew")]
    public void Les_requetes_vides_non_identifiees_sont_relevees_en_silence(string opcode)
        => Assert.Equal(Requete.IgnorerEtRelever, Classer(TrameClient(opcode)));

    [Fact]
    public void Krv_est_releve_en_silence_meme_si_son_champ_texte_contient_une_url_de_type()
    {
        byte[] corps = Pb.New().Str(1, Op.Uri("ijm")).Build();
        Assert.Equal(Requete.IgnorerEtRelever, Classer(TrameClient("krv", corps, 7)));
    }

    [Theory]
    [InlineData("ivp")]
    [InlineData("lzh")]
    [InlineData("krv")]
    [InlineData("jew")]
    [InlineData("ijm")]
    [InlineData("kmr")]
    public void Une_url_dans_le_corps_dune_autre_requete_ne_change_pas_sa_route(string opcode)
    {
        byte[] corps = Pb.New().Str(1, Op.Uri(opcode)).Build();
        Assert.Equal(Requete.Autre, Classer(TrameClient("xyz", corps)));
    }

    [Fact]
    public void Un_message_du_serveur_et_un_type_plus_long_ne_correspondent_pas()
    {
        Assert.Equal(Requete.Autre, Classer(ConnectionProtocol.Push("kmr")));
        Assert.Equal(Requete.Autre, Classer(TrameClient("kmrx")));
    }

    [Theory]
    [InlineData("lrd")]
    [InlineData("jha")]
    [InlineData("hos")]
    [InlineData("hom")]
    [InlineData("kez")]
    [InlineData("kus")]
    [InlineData("idt")]
    [InlineData("jqe")]
    [InlineData("kge")]
    public void Les_requetes_163b_sont_relevees_en_silence_si_aucun_gestionnaire_ne_les_prend(string opcode)
    {
        byte[] frame = TrameClient(opcode);
        Assert.Equal(Requete.Autre, Classer(frame));
        Assert.True(GameNodeProxy.RequeteSansGestionnaireARelever(frame));
    }

    [Fact]
    public void Le_repli_ne_prend_que_le_type_exact_de_la_requete_client()
    {
        byte[] corps = Pb.New().Str(1, Op.Uri("lrd")).Build();
        Assert.False(GameNodeProxy.RequeteSansGestionnaireARelever(TrameClient("xyz", corps)));
        Assert.False(GameNodeProxy.RequeteSansGestionnaireARelever(TrameClient("lrdx")));
        Assert.False(GameNodeProxy.RequeteSansGestionnaireARelever(ConnectionProtocol.Push("lrd")));
    }

    // Étape D1b-233u : les quinze messages que le Socle voyait « ni traités ni ignorés exprès »,
    // tels que le bot les envoie (vides, id de demande -1) : chacun a une route ou une raison écrite.
    [Theory]
    [InlineData("ivp")]
    [InlineData("lzh")]
    [InlineData("ijm")]
    [InlineData("krv")]
    [InlineData("jew")]
    [InlineData("kmr")]
    [InlineData("lrd")]
    [InlineData("jha")]
    [InlineData("hos")]
    [InlineData("hom")]
    [InlineData("kez")]
    [InlineData("kus")]
    [InlineData("idt")]
    [InlineData("jqe")]
    [InlineData("kge")]
    public void Les_quinze_messages_du_Socle_sont_traites_ou_ignores_expres_avec_une_raison(string opcode)
    {
        byte[] frame = TrameClient(opcode);
        var requete = Classer(frame);
        if (requete is Requete.PlateauCombat or Requete.BlocCarte) return;   // ijm, kmr : traités

        string? raison = requete == Requete.IgnorerEtRelever
            ? GameNodeProxy.IgnoresExpres.GetValueOrDefault(opcode)
            : GameNodeProxy.RequeteSansGestionnaireARelever(frame) ? GameNodeProxy.IgnoresAuRepli.GetValueOrDefault(opcode) : null;
        Assert.False(string.IsNullOrWhiteSpace(raison), $"{opcode} n'a ni route ni raison d'être ignoré");
    }

    [Fact]
    public void Un_message_ignore_toujours_ne_figure_pas_aussi_au_repli_et_chaque_raison_tient_sur_une_ligne()
    {
        Assert.Empty(GameNodeProxy.IgnoresExpres.Keys.Intersect(GameNodeProxy.IgnoresAuRepli.Keys));
        Assert.All(GameNodeProxy.IgnoresExpres.Concat(GameNodeProxy.IgnoresAuRepli), r =>
        {
            Assert.False(string.IsNullOrWhiteSpace(r.Value), r.Key);
            Assert.DoesNotContain("\n", r.Value);
        });
    }

    [Fact]
    public void Kmr_et_ijm_ne_sont_pas_dans_les_listes_d_ignores()
    {
        Assert.False(GameNodeProxy.IgnoresExpres.ContainsKey("ijm"));
        Assert.False(GameNodeProxy.IgnoresExpres.ContainsKey("kmr"));
        Assert.False(GameNodeProxy.IgnoresAuRepli.ContainsKey("ijm"));
        Assert.False(GameNodeProxy.IgnoresAuRepli.ContainsKey("kmr"));
    }

    private static Requete Classer(byte[] frame)
        => GameNodeProxy.ClasserRequeteClient(frame, Encoding.UTF8.GetString(frame));

    private static byte[] TrameClient(string opcode, byte[]? corps = null, long id = -1)
    {
        var any = Pb.New().Str(1, Op.Uri(opcode));
        if (corps != null) any.Bytes(2, corps);
        return Pb.New().Msg(2, Pb.New().Msg(1, any).Var(2, id)).Build();
    }
}
